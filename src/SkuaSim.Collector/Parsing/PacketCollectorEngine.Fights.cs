using System.Globalization;
using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Protocol;
using SkuaSim.Collector.Storage;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Fight recordings: from the first sign of a fight with a monster of the own cell to its end, the allowed fields
/// (<see cref="FightPacketFilter"/>) of the packets this client received, in order and with their times. Record first,
/// interpret later: nothing here says what an attack means. Called under <c>_sync</c> on the Collector's worker; a
/// fight stays compressed in RAM and is written by <see cref="FightRecordingStore.Flush"/> after it ended.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>What still belongs to a fight that is over: the last results and messages come in the packets right after it.</summary>
    private static readonly TimeSpan FightTail = TimeSpan.FromMilliseconds(1500);

    /// <summary>No sign of the monsters for this long: the character is somewhere else, or everybody left.</summary>
    private static readonly TimeSpan FightQuiet = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FightLimit = TimeSpan.FromMinutes(30);
    private const long FightLimitBytes = 4 * 1024 * 1024;
    private const int MaxDroppedNames = 100;

    /// <summary>Where finished fights go (null = none are recorded, as in tests and replays).</summary>
    public FightRecordingStore? Fights { get; set; }

    private ActiveFight? _fight;

    // The players of the room, RAM only: refs name them by entity ID, states and targets by name.
    private readonly Dictionary<int, string> _roomNamesById = new();
    private readonly Dictionary<string, RoomPlayer> _roomPlayersByName = new(StringComparer.OrdinalIgnoreCase);

    private sealed class RoomPlayer
    {
        public string Class = string.Empty;
        public int Level, Rank;
    }

    private sealed class FightTarget
    {
        public required FightMonster Monster { get; init; }
        public bool Boss { get; init; }
        public int Hp;
        public int State = 2;
        public bool Dead;
        public bool Idle => !Dead && State == 1 && Hp >= Monster.MaxHp;
    }

    private sealed class ActiveFight(PacketCollectorEngine engine, DateTime startedUtc, string map, string cell, int roomPlayers) : IFightContext
    {
        private readonly List<(string Key, string? SameAs)> _players = new() { (OwnKey, null) };
        private readonly MemoryStream _bytes = new();
        private GZipStream? _zip;

        private const string OwnKey = "own";

        public DateTime StartedUtc { get; } = startedUtc;
        public string Map { get; } = map;
        public string Cell { get; } = cell;
        public Dictionary<int, FightTarget> Targets { get; } = new();
        public HashSet<string> Party { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> DroppedFields { get; } = new(StringComparer.Ordinal);
        public JObject? Packet { get; set; }
        public bool MonsterActed { get; set; }
        public DateTime LastSignUtc { get; set; } = startedUtc;
        public DateTime? EndsUtc { get; set; }
        public string EndReason { get; set; } = string.Empty;
        public long LastMs { get; private set; }
        public long Bytes => _bytes.Length;

        /// <summary>The monster the recording is filed under: the strongest that took part.</summary>
        public IEnumerable<FightTarget> ByStrength => Targets.Values.OrderByDescending(t => t.Boss).ThenByDescending(t => t.Monster.MaxHp).ThenBy(t => t.Monster.Slot);

        public void WriteHeader(IEnumerable<FightMonster> monsters) => Write(new JObject
        {
            ["format"] = FightRecordingStore.FormatVersion,
            ["collector"] = CollectorInfo.Version,
            ["startedUtc"] = StartedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["map"] = Map,
            ["cell"] = Cell,
            ["roomPlayers"] = roomPlayers,
            ["monsters"] = JArray.FromObject(monsters)
        });

        public void Event(DateTime utc, string command, JObject payload)
        {
            // The PC clock can be set back in the middle of a fight; the order is what counts.
            LastMs = Math.Max(LastMs, (long)(utc - StartedUtc).TotalMilliseconds);
            Write(new JObject { ["t"] = LastMs, ["c"] = command, ["p"] = payload });
        }

        public byte[] Finish(string end, int monsterId, long? pingMs)
        {
            Write(new JObject
            {
                ["end"] = end,
                ["t"] = LastMs,
                ["monsterId"] = monsterId,
                ["partySize"] = Party.Count,
                ["pingMs"] = pingMs,
                ["players"] = JArray.FromObject(_players.Select(Describe), JsonSerializer.Create(new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore })),
                ["dropped"] = JObject.FromObject(DroppedFields)
            });
            _zip!.Dispose();
            return _bytes.ToArray();
        }

        private void Write(JObject line)
        {
            _zip ??= new GZipStream(_bytes, CompressionLevel.Optimal, leaveOpen: true);
            _zip.Write(Encoding.UTF8.GetBytes(line.ToString(Formatting.None) + "\n"));
        }

        private FightPlayer Describe((string Key, string? SameAs) player, int index)
        {
            var number = "p" + (index + 1).ToString(CultureInfo.InvariantCulture);
            if (index == 0)
            {
                var rank = engine._currentClassCp >= 0 ? ClassRankForCp(engine._currentClassCp) : engine._classRankHint;
                return new FightPlayer(number, true, FightPacketFilter.GameWord(engine._currentClassName) ?? string.Empty, engine._currentLevel, rank);
            }
            var known = player.Key.StartsWith("name:", StringComparison.Ordinal) ? engine._roomPlayersByName.GetValueOrDefault(player.Key[5..]) : null;
            return new FightPlayer(number, false, known?.Class ?? string.Empty, known?.Level ?? 0, known?.Rank ?? 0, player.SameAs);
        }

        private string Number(string key)
        {
            var index = _players.FindIndex(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                index = _players.Count;
                _players.Add((key, null));
            }
            return "p" + (index + 1).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>An ID got its name: what was written under the ID alone is the same player.</summary>
        public void Link(int entityId, string name)
        {
            var index = _players.FindIndex(p => p.Key == "id:" + entityId.ToString(CultureInfo.InvariantCulture));
            if (index < 0)
                return;
            var known = _players.FindIndex(p => string.Equals(p.Key, "name:" + name, StringComparison.OrdinalIgnoreCase));
            _players[index] = known < 0 ? ("name:" + name, null) : (string.Empty, "p" + (known + 1).ToString(CultureInfo.InvariantCulture));
        }

        public string PlayerByName(string name) => engine.IsOwnName(name) ? "p1" : Number("name:" + name.Trim());

        public string PlayerById(int entityId) =>
            entityId == engine._selfPlayerEntityId ? "p1"
            : engine._roomNamesById.TryGetValue(entityId, out var name) ? PlayerByName(name)
            : Number("id:" + entityId.ToString(CultureInfo.InvariantCulture));

        public bool IsPlayer(int entityId) => entityId == engine._selfPlayerEntityId || engine._roomNamesById.ContainsKey(entityId);

        public string MaskText(string text) => engine.MaskGameTextLocked(text, Packet);

        public void Dropped(string path)
        {
            // Only field names come here; a key that is a known player's name is still not written.
            var key = path[(path.LastIndexOf('.') + 1)..];
            key = key[(key.LastIndexOf(':') + 1)..];
            if (engine.IsOwnName(key) || engine._knownPlayerNames.Contains(key))
                path = path[..^key.Length] + ProtocolRegistry.DynamicKey;
            if (DroppedFields.ContainsKey(path) || DroppedFields.Count < MaxDroppedNames)
                DroppedFields[path] = DroppedFields.GetValueOrDefault(path) + 1;
        }
    }

    /// <summary>Called by the plugin before it writes: ends the fight whose time is over, or drops it when the option was turned off.</summary>
    public void SettleFights()
    {
        lock (_sync)
        {
            if (Fights is not { Enabled: true })
                _fight = null;
            else
                EndDueFightLocked(PacketTimeUtc);
        }
    }

    private void RecordFightPacketLocked(string cmd, JObject dataObj) => GuardFight(cmd, () => RecordFightPacket(cmd, dataObj));

    private void RecordFightStringLocked(JArray parts) => GuardFight("str", () => RecordFightString(parts));

    /// <summary>A packet of an unexpected shape costs the recording that packet, never the collection its data.</summary>
    private void GuardFight(string cmd, Action record)
    {
        try
        {
            record();
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException or ArgumentException or FormatException or OverflowException or NullReferenceException)
        {
            _fight?.Dropped(ProtocolNames.Safe(cmd) + ":<unreadable>");
        }
    }

    private void RecordFightPacket(string cmd, JObject dataObj)
    {
        if (cmd is "moveToArea" or "loadInventoryBig")
        {
            EndFightLocked("left");
            _roomNamesById.Clear();
            _roomPlayersByName.Clear();
        }
        NoteRoomPlayersLocked(cmd, dataObj);
        if (!FightsCanBeRecordedLocked())
        {
            _fight = null;
            return;
        }
        var now = PacketTimeUtc;
        EndDueFightLocked(now);
        if (cmd == "umsg")
        {
            RecordFightMessageLocked(cmd, dataObj["s"]?.ToString());
            return;
        }
        if (!FightPacketFilter.Accepts(cmd))
            return;

        if (cmd == "mtls" && _fight != null && ParseInt(dataObj["o"]?["intHP"]) > 0 && EndedByReturnLocked(_fight, ParseInt(dataObj["id"])))
            return;

        var fighting = FightingSlots(cmd, dataObj).Distinct().ToList();
        // The character went on to fight in another cell: that is another fight.
        if (_fight != null && !SameCell(_fight.Cell, _currentCell) && fighting.Any(IsNewFightLocked))
            EndFightLocked("left");
        if (_fight == null)
        {
            if (!fighting.Any(IsNewFightLocked))
                return;
            StartFightLocked(now);
        }

        var fight = _fight!;
        foreach (var slot in fighting)
            EngageLocked(fight, slot, now);
        fight.Packet = dataObj;
        var kept = FightPacketFilter.Filter(cmd, dataObj, fight);
        fight.Packet = null;
        if (kept == null || !KeepOwnCellLocked(fight, cmd, kept))
            return;
        fight.Event(now, cmd, kept);
        NoteFightResults(fight, cmd, kept);
        NoteFightStates(fight, cmd, kept, now);
        if (now - fight.StartedUtc >= FightLimit || fight.Bytes >= FightLimitBytes)
            EndFightLocked("limit");
    }

    /// <summary>String packets: ["cmd", room, arguments…] (samples "proto_str_*"); only what is listed here is kept.</summary>
    private void RecordFightString(JArray parts)
    {
        if (_fight == null || !FightsCanBeRecordedLocked())
            return;
        var now = PacketTimeUtc;
        EndDueFightLocked(now);
        if (_fight is not { } fight)
            return;
        var cmd = parts[0]!.ToString();
        int? Argument(int i) => parts.Count > i + 2 && int.TryParse(parts[i + 2]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        switch (cmd)
        {
            case "respawnMon" when Argument(0) is { } slot:
                if (!EndedByReturnLocked(fight, slot) && IsFightSlot(fight, slot))
                    fight.Event(now, cmd, new JObject { ["slot"] = slot });
                break;
            case "spcs" when Argument(0) is { } slot && Argument(1) is { } monsterId:
                if (IsFightSlot(fight, slot))
                    fight.Event(now, cmd, new JObject { ["slot"] = slot, ["monsterId"] = monsterId });
                break;
            case "mtcid" or "gsupdate" when Argument(0) is { } number:
                fight.Event(now, cmd, new JObject { ["number"] = number });
                break;
            case "resTimed" or "dungeonCompleted":
                fight.Event(now, cmd, new JObject());
                break;
            case "exitArea" when parts.Count > 3 && parts[3]?.ToString() is { Length: > 0 } name:
                fight.Event(now, cmd, new JObject { ["player"] = fight.PlayerByName(name) });
                break;
            case "logoutWarning":
                break; // about the account
            default:
                if (StringMessageCommands.Contains(cmd))
                    RecordFightMessageLocked(cmd, StringMessageText(cmd, parts));
                break;
        }
    }

    /// <summary>A line of the server, under the strictest of the rules for stored messages: any of them could be about a player.</summary>
    private void RecordFightMessageLocked(string cmd, string? text)
    {
        if (_fight is not { } fight || string.IsNullOrWhiteSpace(text))
            return;
        if (CleanServerMessageLocked(text, broadcast: true, out _, out _) is { } clean)
            fight.Event(PacketTimeUtc, cmd, new JObject { ["text"] = clean });
        else
            fight.Dropped(cmd + ":text");
    }

    /// <summary>
    /// A dead monster is back ("respawnMon", or an <c>mtls</c> with health). When it is the one the fight was about, its new life is a
    /// new fight, even while others still stand; otherwise it can join this fight again.
    /// </summary>
    private bool EndedByReturnLocked(ActiveFight fight, int slot)
    {
        if (!fight.Targets.TryGetValue(slot, out var target) || !target.Dead)
            return false;
        if (fight.ByStrength.First() == target)
        {
            EndFightLocked("killed");
            return true;
        }
        fight.Targets.Remove(slot);
        fight.Targets[-slot] = target; // still one of the monsters of this fight
        return false;
    }

    /// <summary>The own character is in another cell or room.</summary>
    private void NoteFightPositionLocked()
    {
        if (_fight is not { } fight)
            return;
        if (!string.Equals(fight.Map, _currentMapName, StringComparison.OrdinalIgnoreCase))
            EndFightLocked("left");
        else if (FightPacketFilter.GameWord(_currentCell) is { } cell)
            fight.Event(PacketTimeUtc, "cell", new JObject { ["player"] = "p1", ["cell"] = cell, ["pad"] = FightPacketFilter.GameWord(_currentPad) ?? string.Empty });
    }

    private bool FightsCanBeRecordedLocked() =>
        Fights is { Enabled: true } && _selfPlayerEntityId > 0 && _selfUsername.Length > 0 && _currentMapName is not ("" or "house");

    private static bool SameCell(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>A living monster of the own cell, worth a recording.</summary>
    private bool IsNewFightLocked(int slot) =>
        _mapMonsters.TryGetValue(slot, out var monster) && monster is { MonsterID: > 0, MaxHP: > 0, CurrentHP: > 0 } &&
        (monster.Cell.Length == 0 || SameCell(monster.Cell, _currentCell)) &&
        (FightRecordingStore.IsBoss(monster.Level, monster.MaxHP) || Fights!.NeedsOrdinary(monster.MonsterID));

    private void StartFightLocked(DateTime now)
    {
        _fight = new ActiveFight(this, now, _currentMapName, FightPacketFilter.GameWord(_currentCell) ?? string.Empty, _roomPlayers > 0 ? _roomPlayers : _roomPlayersByName.Count);
        _fight.WriteHeader(_mapMonsters.Values.Where(m => SameCell(m.Cell, _currentCell) || m.Cell.Length == 0).OrderBy(m => m.MapID).Select(Snapshot));
    }

    private static FightMonster Snapshot(ActiveMonsterState m) => new(m.MapID, m.MonsterID, m.Name, m.Level, m.MaxHP, m.CurrentHP);

    /// <summary>The monsters a packet shows fighting: they act, are acted on, or are in combat (intState 2).</summary>
    private static IEnumerable<int> FightingSlots(string cmd, JObject dataObj)
    {
        static IEnumerable<int> Slots(JObject? entry)
        {
            foreach (var field in new[] { "cInf", "tInf" })
                foreach (var part in SplitEntityRefs(entry?[field]?.ToString()))
                    if (TryMonsterRef(part, out var id))
                        yield return id;
        }

        IEnumerable<int> InCombat() => (dataObj["m"] as JObject)?.Properties()
            .Where(p => p.Value is JObject state && ParseInt(state["intState"], -1) == 2)
            .Select(p => int.TryParse(p.Name, out var id) ? id : 0) ?? Enumerable.Empty<int>();

        return cmd switch
        {
            "ct" => Objects(dataObj["anims"]).SelectMany(Slots)
                .Concat(Objects(dataObj["sara"]).SelectMany(e => Slots(e["actionResult"] as JObject ?? e)))
                .Concat(Objects(dataObj["sarsa"]).SelectMany(e => Slots(e).Concat(Objects(e["a"]).SelectMany(Slots))))
                .Concat(InCombat()),
            "cb" => InCombat(),
            "sar" => Slots(dataObj["actionResult"] as JObject),
            "mtls" when ParseInt(dataObj["o"]?["intState"], -1) == 2 => new[] { ParseInt(dataObj["id"]) },
            _ => Enumerable.Empty<int>()
        };
    }

    private void EngageLocked(ActiveFight fight, int slot, DateTime now)
    {
        if (fight.Targets.TryGetValue(slot, out var target))
        {
            if (target.Dead)
                return; // the last ticks on a dead monster
            target.State = 2;
        }
        else if (_mapMonsters.TryGetValue(slot, out var monster) && monster is { MonsterID: > 0, CurrentHP: > 0 } &&
                 (monster.Cell.Length == 0 || SameCell(monster.Cell, fight.Cell)))
            fight.Targets[slot] = new FightTarget { Monster = Snapshot(monster), Boss = FightRecordingStore.IsBoss(monster.Level, monster.MaxHP), Hp = monster.CurrentHP };
        else
            return;
        fight.LastSignUtc = now;
        fight.EndsUtc = null;
    }

    private bool IsFightSlot(ActiveFight fight, int slot) =>
        fight.Targets.ContainsKey(slot) || !_mapMonsters.TryGetValue(slot, out var monster) || monster.Cell.Length == 0 || SameCell(monster.Cell, fight.Cell);

    /// <summary>
    /// Takes out what belongs to other cells of the room: entries that name monsters, none of them of this fight, unless the
    /// own character is in them too. False when nothing is left.
    /// </summary>
    private bool KeepOwnCellLocked(ActiveFight fight, string cmd, JObject kept)
    {
        bool Belongs(JObject entry)
        {
            var refs = entry.DescendantsAndSelf().OfType<JProperty>().Where(p => p.Name is "cInf" or "tInf").SelectMany(p => p.Value.ToString().Split(',')).ToList();
            return refs.All(r => !r.StartsWith("m:", StringComparison.Ordinal)) || refs.Contains("p1") ||
                   refs.Any(r => TryMonsterRef(r, out var slot) && IsFightSlot(fight, slot));
        }

        if (cmd == "mtls")
            return IsFightSlot(fight, ParseInt(kept["id"]));
        if (cmd is not ("ct" or "cb"))
            return !kept.HasValues || Belongs(kept);
        foreach (var list in kept.Properties().Where(p => p.Value is JArray).ToList())
        {
            var entries = (JArray)list.Value;
            foreach (var entry in entries.OfType<JObject>().Where(e => !Belongs(e)).ToList())
                entry.Remove();
            if (entries.Count == 0)
                list.Remove();
        }
        if (kept["m"] is JObject monsters)
        {
            foreach (var other in monsters.Properties().Where(p => !IsFightSlot(fight, ParseInt(p.Name))).ToList())
                other.Remove();
            if (!monsters.HasValues)
                kept.Remove("m");
        }
        return kept.HasValues;
    }

    /// <summary>Who takes part: players who act on the fight's monsters, are acted on by them or are on their target lists.</summary>
    private static void NoteFightResults(ActiveFight fight, string cmd, JObject kept)
    {
        void Result(JObject entry, string? outerCaster)
        {
            var caster = entry["cInf"]?.ToString() ?? outerCaster ?? string.Empty;
            var targets = SplitEntityRefs(entry["tInf"]?.ToString());
            if (TryMonsterRef(caster, out _))
            {
                foreach (var player in targets.Where(t => t[0] == 'p'))
                {
                    fight.Party.Add(player);
                    fight.MonsterActed = true;
                }
            }
            else if (caster.StartsWith('p') && targets.Any(t => t.StartsWith("m:", StringComparison.Ordinal)))
                fight.Party.Add(caster);
        }

        if (cmd == "sar" && kept["actionResult"] is JObject loose)
            Result(loose, null);
        if (cmd != "ct")
            return;
        foreach (var anim in Objects(kept["anims"]))
            Result(anim, null);
        foreach (var entry in Objects(kept["sara"]))
            Result(entry["actionResult"] as JObject ?? entry, entry["cInf"]?.ToString());
        foreach (var entry in Objects(kept["sarsa"]))
            foreach (var result in Objects(entry["a"]))
                Result(result, entry["cInf"]?.ToString());
        foreach (var state in (kept["m"] as JObject)?.Properties().Select(p => p.Value["targets"]).OfType<JArray>() ?? Enumerable.Empty<JArray>())
            fight.Party.UnionWith(state.Select(t => t.ToString()));
    }

    /// <summary>Follows the health and state of the fight's monsters; when none of them fights any more, the fight ends after its tail.</summary>
    private static void NoteFightStates(ActiveFight fight, string cmd, JObject kept, DateTime now)
    {
        void State(int slot, JObject? state)
        {
            if (state == null || !fight.Targets.TryGetValue(slot, out var target))
                return;
            fight.LastSignUtc = now;
            if (state["intHP"] != null)
            {
                target.Hp = ParseInt(state["intHP"], target.Hp);
                target.Dead = target.Hp <= 0;
            }
            if (state["intState"] != null)
                target.State = ParseInt(state["intState"], target.State);
        }

        if (cmd is "ct" or "cb" && kept["m"] is JObject monsters)
            foreach (var p in monsters.Properties())
                State(ParseInt(p.Name), p.Value as JObject);
        else if (cmd == "mtls")
            State(ParseInt(kept["id"]), kept["o"] as JObject);
        else
            return;
        var over = fight.Targets.Count > 0 && fight.Targets.Values.All(t => t.Dead || t.Idle);
        if (!over)
            fight.EndsUtc = null;
        else if (fight.EndsUtc == null)
        {
            fight.EndsUtc = now + FightTail;
            fight.EndReason = fight.Targets.Values.Any(t => t.Idle) ? "reset" : "killed";
        }
    }

    private void EndDueFightLocked(DateTime now)
    {
        if (_fight is not { } fight)
            return;
        if (fight.EndsUtc is { } ends && now >= ends)
            EndFightLocked(fight.EndReason);
        else if (now - fight.LastSignUtc >= FightQuiet)
            EndFightLocked("quiet");
    }

    /// <summary>Closes the recording and hands it over; one in which no monster did anything says nothing and is dropped.</summary>
    private void EndFightLocked(string reason)
    {
        if (_fight is not { } fight)
            return;
        _fight = null;
        if (Fights is not { Enabled: true } store || !fight.MonsterActed ||
            fight.ByStrength.FirstOrDefault(t => t.Boss || store.NeedsOrdinary(t.Monster.Id)) is not { } main)
            return;
        // Whatever cut it short, a fight whose monsters were all dead is a finished one.
        if (fight.EndsUtc != null)
            reason = fight.EndReason;
        store.Add(new FinishedFight(fight.StartedUtc, main.Monster.Id, main.Boss, fight.Party.Count, fight.Finish(reason, main.Monster.Id, CurrentPingMs)));
    }

    /// <summary>
    /// Who is in the room, from the packets that show players: <c>moveToArea.uoBranch</c>[] { strUsername, entID, intLevel },
    /// <c>initUserData(s)</c> { uid, data { strUsername, strClassName, intLevel, iRank } }, <c>uotls</c> { unm, o { entID, intLevel } }
    /// and <c>updateClass</c> { uid, sClassName, iCP } (key names from the field register of packet_schemas.json). Kept in RAM until the next room.
    /// </summary>
    private void NoteRoomPlayersLocked(string cmd, JObject dataObj)
    {
        void Player(string? name, JToken? id, JToken? level, string? className, int rank)
        {
            name = name?.Trim();
            if (ParseInt(id) is > 0 and var entityId)
            {
                if (string.IsNullOrEmpty(name))
                    _roomNamesById.TryGetValue(entityId, out name);
                else
                {
                    _roomNamesById[entityId] = name;
                    _fight?.Link(entityId, name);
                }
            }
            if (string.IsNullOrEmpty(name))
                return;
            if (!_roomPlayersByName.TryGetValue(name, out var player))
                _roomPlayersByName[name] = player = new RoomPlayer();
            if (ParseInt(level) is > 0 and <= 255 and var known)
                player.Level = known;
            if (FightPacketFilter.GameWord(className?.Trim()) is { } cls)
            {
                if (!string.Equals(cls, player.Class, StringComparison.OrdinalIgnoreCase))
                    player.Rank = 0; // another class has its own rank
                player.Class = cls;
            }
            if (rank is >= 1 and <= 10)
                player.Rank = rank;
        }

        void Data(JObject entry)
        {
            if (entry["data"] is JObject data)
                Player(data["strUsername"]?.ToString(), entry["uid"], data["intLevel"], data["strClassName"]?.ToString(), ParseInt(data["iRank"]));
        }

        switch (cmd)
        {
            case "moveToArea":
                foreach (var player in Objects(dataObj["uoBranch"]))
                    Player((player["strUsername"] ?? player["uoName"])?.ToString(), player["entID"], player["intLevel"], null, 0);
                break;
            case "initUserData":
                Data(dataObj);
                break;
            case "initUserDatas":
                foreach (var entry in Objects(dataObj["a"]))
                    Data(entry);
                break;
            case "uotls":
                Player(dataObj["unm"]?.ToString(), dataObj["o"]?["entID"], dataObj["o"]?["intLevel"], null, 0);
                break;
            case "updateClass":
                Player(null, dataObj["uid"], null, dataObj["sClassName"]?.ToString(), dataObj["iCP"] != null ? ClassRankForCp(ParseInt(dataObj["iCP"])) : 0);
                break;
        }
    }
}
