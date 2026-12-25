using System.Globalization;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Entry points of <see cref="CapturedCombatWorld"/>: own character state, maps and the commands no other handler reads.
/// Called under <c>_sync</c> after the older handlers, so it sees the state they left.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private int _worldSelfState = -1;
    private int _worldSelfMp = -1;
    private DateTime? _ownDeathUtc, _lastMoveUtc, _lastOwnActionUtc;
    private bool _ownDead; // from the fall to 0 HP until the own HP is above 0 again
    private string _worldPosition = string.Empty;
    private readonly HashSet<string> _activeBoosts = new(StringComparer.Ordinal);

    private CharacterStateDetail CharacterState => _delta.CombatWorld.Character;

    private MapDetail MapDetailFor(string map) => CapturedCombatWorld.Row(_delta.CombatWorld.Maps, map, CapturedCombatWorld.MaxMaps);

    /// <summary>Null without a known map and in a house, which belongs to one player.</summary>
    private MapDetail? CurrentMapDetail() =>
        string.IsNullOrEmpty(_currentMapName) || _currentMapName == "house" ? null : MapDetailFor(_currentMapName);

    /// <summary>A fact of the room's map, recorded once among the collectors in it.</summary>
    private void RecordMapFactLocked(Action<MapDetail> record)
    {
        var map = _currentMapName;
        if (!string.IsNullOrEmpty(map) && map != "house")
            RecordRoomFactLocked(RoomFact.Room, () => record(MapDetailFor(map)));
    }

    private void HandleCombatWorldPacketLocked(string cmd, JObject dataObj)
    {
        var now = CombatClockUtc();
        RenewPresenceLocked();
        if (!CollectCombatDetails)
            return;
        if (cmd == "updateClass" && IsOwnUidLocked(dataObj))
            DropStaleHeldClassPacketsLocked(now); // before they are settled under the new class name
        SettleHeldClassPacketsLocked(now);
        SettleHeldOwnPassivesLocked(now);
        SettleStatChangesLocked(now);

        switch (cmd)
        {
            case "ct":
                RecordOwnTickStateLocked(dataObj, now);
                RecordMonsterSwingsLocked(dataObj, now);
                foreach (var act in Objects(dataObj["a"]))
                    RecordAuraCommandLocked(act, dataObj, now);
                break;
            case "aura+" or "aura++" or "aura+p" or "aura-" or "aura=":
                RecordAuraCommandLocked(dataObj, dataObj, now);
                break;
            case "cb":
                HandleCombatStateLocked(dataObj, now);
                break;
            case "mtls":
                HandleMonsterStateLocked(dataObj);
                break;
            case "uotls":
                HandleOwnStateLocked(dataObj, now);
                break;
            case "stu":
                NoteOwnStatChangesLocked(dataObj, now);
                break;
            case "sAct":
                _heldClassPackets["sAct"] = (dataObj, now);
                break;
            case "seia":
                if (dataObj["o"] is JObject item && ParseInt(item["id"]) > 0)
                {
                    RecordSkillDefinition(_delta.CombatWorld.Consumables, CapturedCombatWorld.MaxConsumables,
                        Text(ParseInt(item["id"])), item, "seia", new[] { "o" }, rank: 0);
                    NoteConsumableLocked(ParseInt(item["id"]));
                }
                break;
            case "updateClass":
                HandleClassTextsLocked(dataObj);
                break;
            case "equipItem":
                RecordItemMetaLocked(dataObj);
                break;
            case "unequipItem":
                HandleUnequipLocked(dataObj);
                break;
            case "playerDeath":
                HandlePlayerDeathLocked(dataObj, now);
                break;
            case "sar":
                if (dataObj["actionResult"] is JObject result)
                    CharacterState.LooseResults.Add($"sar|{ResultShape(result, null)}|iRes={ParseInt(dataObj["iRes"], -1)}");
                break;
            case "sars":
                var caster = dataObj["cInf"]?.ToString();
                var any = dataObj["a"] is JArray { Count: > 0 };
                CharacterState.LooseResults.Add($"sars|{EntityKind(caster)}|iRes={ParseInt(dataObj["iRes"], -1)}|{(any ? "results" : "empty")}");
                foreach (var act in Objects(dataObj["a"]))
                    CharacterState.LooseResults.Add("sars.a|" + ResultShape(act, caster));
                break;
            case "auSnap":
                HandleAuraSnapshotLocked(dataObj);
                break;
            case "moveToArea":
                HandleMapDetailsLocked(dataObj);
                break;
            case "event":
                foreach (var name in (dataObj["args"] as JObject)?.Properties().Select(p => p.Name).Where(n => EffectCode.IsMatch(n)) ?? Enumerable.Empty<string>())
                    RecordMapFactLocked(map => map.EventArgs.Add(name));
                break;
            case "loadWarVars":
                RecordWarCountersLocked(dataObj, now);
                break;
            case "castWait":
                if (CurrentMapDetail() is { } fishing)
                {
                    AddNumber(fishing.CastWait, dataObj["wait"]);
                    AddWord(fishing.CastWaitDerp, dataObj["derp"], string.Empty);
                }
                break;
            case "setAchievement":
                if (dataObj["field"]?.ToString() is { } field && EffectCode.IsMatch(field))
                    CurrentMapDetail()?.Achievements.Add($"{field}|{ParseInt(dataObj["index"], -1)}");
                break;
            case "PVPA":
                RecordMapFactLocked(map => map.PvpA++);
                break;
            case "xpboost" or "gboost" or "repboost" or "cpboost":
                HandleBoostLocked(cmd, dataObj);
                break;
            case "addGoldExp":
                RecordBoostedRewardLocked(dataObj);
                break;
        }
    }

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);

    /// <summary>String packets: sampled arguments are ["cmd", room, …] (samples "proto_str_*").</summary>
    private void HandleCombatWorldStringLocked(JArray parts)
    {
        var now = CombatClockUtc();
        RenewPresenceLocked();
        if (!CollectCombatDetails)
            return;
        var hasNumber = int.TryParse(parts.Count > 2 ? parts[2]?.ToString() : null, out var number);
        switch (parts[0]!.ToString())
        {
            case "respawnMon" when hasNumber:
                _lastSwingUtc.Remove(number);
                _monsterStates.Remove(number);
                break;
            case "resTimed":
                if (_ownDeathUtc is { } died)
                    CharacterState.DeathToReturnMs.Add(WorldBins.Delay((now - died).TotalMilliseconds));
                _ownDeathUtc = null;
                break;
            case "mtcid" when hasNumber:
                CurrentMapDetail()?.CellMoves.Add(number);
                break;
            case "dungeonCompleted":
                RecordMapFactLocked(map => map.DungeonsCompleted++);
                break;
        }
    }

    /// <summary>The own character is in another cell or room: who sees what changes, and every swing series restarts.</summary>
    private void NotePositionChangeLocked()
    {
        var position = _currentMapName + "|" + _currentRoom + "|" + _currentCell;
        if (position == _worldPosition)
            return;
        _worldPosition = position;
        _lastMoveUtc = CombatClockUtc();
        RestartSwingSeriesLocked();
        RenewPresenceLocked();
        NoteFightPositionLocked();
    }

    private void ResetWorldCharacterLocked()
    {
        _worldSelfState = _worldSelfMp = -1;
        _ownDeathUtc = _lastMoveUtc = _lastOwnActionUtc = null;
        _ownDead = false;
        _activeBoosts.Clear();
        _heldClassPackets.Clear();
        _heldOwnPassives.Clear();
        _currentConsumableId = 0;
        _ownAuraChanges.Clear();
        _ownStatChanges.Clear();
        _staBefore.Clear();
    }

    private bool IsOwnUidLocked(JObject dataObj) =>
        _selfPlayerEntityId > 0 && ParseInt(dataObj["uid"], -1) == _selfPlayerEntityId;

    private string EntityKind(string? entityRef) =>
        string.IsNullOrEmpty(entityRef) ? "none"
        : IsSelfEntityRef(entityRef) ? "self"
        : entityRef.StartsWith("p:", StringComparison.OrdinalIgnoreCase) ? "player"
        : entityRef.StartsWith("m:", StringComparison.OrdinalIgnoreCase) ? "monster" : "other";

    private string ResultShape(JObject act, string? outerCaster)
    {
        static string Code(JToken? t) => t?.ToString() is { Length: > 0 } s && EffectCode.IsMatch(s) ? s : "-";
        var hp = ParseInt(act["hp"]);
        return $"{EntityKind(act["cInf"]?.ToString() ?? outerCaster)}>{EntityKind(SplitEntityRefs(act["tInf"]?.ToString()).FirstOrDefault())}" +
               $"|{Code(act["type"])}|{Code(act["typ"])}|{(hp > 0 ? "+" : hp < 0 ? "-" : "0")}";
    }

    // ---- own character ----

    private void RecordOwnTickStateLocked(JObject dataObj, DateTime now)
    {
        foreach (var entry in Objects(dataObj["sarsa"]))
        {
            if (!IsSelfEntityRef(entry["cInf"]?.ToString() ?? string.Empty))
                continue;
            var any = entry["a"] is JArray { Count: > 0 };
            CharacterState.Results.Add($"sarsa|{ParseInt(entry["iRes"], -1)}|{(any ? "results" : "empty")}");
            if (any)
                _lastOwnActionUtc = now;
        }
        foreach (var entry in Objects(dataObj["sara"]))
        {
            var act = entry["actionResult"] as JObject ?? entry;
            if (!SplitEntityRefs(act["tInf"]?.ToString()).Any(IsSelfEntityRef))
                continue;
            CharacterState.Results.Add($"sara|{ParseInt(entry["iRes"], -1)}");
            if (act["type"] != null)
                _lastOwnActionUtc = now;
            var mana = ParseInt(act["mp"]);
            if (mana != 0)
                CharacterState.TickMana.Add(mana);
        }

        if (FindSelfPlayerState(dataObj) is not { } self)
            return;
        if (self["dLeaf"] != null)
        {
            var leaf = ParseInt(self["dLeaf"], -1);
            if (self["intMP"] != null)
                CharacterState.Leaf.Add(leaf == ParseInt(self["intMP"], -2) ? "with_mp_equal" : "with_mp_different");
            else if (_worldSelfMp >= 0)
                CharacterState.Leaf.Add(leaf == _worldSelfMp ? "alone_equal" : "alone_different");
        }
        var monsterDied = (dataObj["m"] as JObject)?.Properties()
            .Any(p => p.Value is JObject m && m["intHP"] != null && ParseInt(m["intHP"], -1) == 0) == true;
        NoteOwnStateLocked("ct", self, now, monsterDied);
    }

    /// <summary><c>uotls</c> { unm, o } for the own player (samples "proto_uotls_self").</summary>
    private void HandleOwnStateLocked(JObject dataObj, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(_selfUsername) || dataObj["o"] is not JObject o ||
            !string.Equals(dataObj["unm"]?.ToString(), _selfUsername, StringComparison.OrdinalIgnoreCase))
            return;
        NoteOwnStateLocked("uotls", o, now, monsterDied: false);
        if (o["strFrame"]?.ToString() is { Length: > 0 and <= 60 } cell && o["strPad"]?.ToString() is { Length: > 0 and <= 60 } pad)
            RecordCellVisit(_currentMapName, cell, pad);
    }

    /// <summary>
    /// <c>cb</c> { p: { name: { intState } }, m: { id: { intState } } } ("skeleton_cb", 55 million seen): only changes are
    /// recorded, and other players' names are skipped without being kept.
    /// </summary>
    private void HandleCombatStateLocked(JObject dataObj, DateTime now)
    {
        if (FindSelfPlayerState(dataObj) is { } self)
            NoteOwnStateLocked("cb", self, now, monsterDied: false);
        if (dataObj["m"] is JObject monsters)
            foreach (var p in monsters.Properties())
                if (p.Value is JObject state && int.TryParse(p.Name, out var id) && _mapMonsters.TryGetValue(id, out var active))
                    NoteMonsterStateLocked("cb", id, active.Key, state["intState"]);
    }

    private void NoteOwnStateLocked(string source, JObject self, DateTime now, bool monsterDied)
    {
        if (self["intMP"] != null)
            _worldSelfMp = ParseInt(self["intMP"], -1);
        var stamina = ParseInt(self["intSP"], -1);
        if (stamina is >= 0 and <= 1000)
            CharacterState.Stamina.Add(stamina);
        var state = ParseInt(self["intState"], -1);
        var hp = ParseInt(self["intHP"], -1);
        if (state == 0 || hp == 0)
        {
            _ownDeathUtc ??= now;
            if (!_ownDead) // the ct with the fall to 0 is followed by a uotls that repeats it
                NoteSamplerOwnDeathLocked(now);
            _ownDead = true;
        }
        else
        {
            if (state == 2)
                _ownDeathUtc = null; // fighting again: its return was missed
            if (hp > 0)
                _ownDead = false;
        }
        if (state is < 0 or > 9 || state == _worldSelfState)
            return;
        if (_worldSelfState >= 0)
            CharacterState.States.Add($"{source}:{_worldSelfState}>{state}");
        if (_worldSelfState == 2 && state == 1)
        {
            void Exit(string cause, double ms) =>
                CapturedCombatWorld.Row(CharacterState.CombatExitMs, cause, 8).Add(WorldBins.Delay(ms));
            if (monsterDied)
                Exit("kill", 0);
            else if (_lastMoveUtc is { } moved && (_lastOwnActionUtc is not { } acted || moved >= acted))
                Exit("move", (now - moved).TotalMilliseconds);
            else if (_lastOwnActionUtc is { } last)
                Exit("quiet", (now - last).TotalMilliseconds);
        }
        _worldSelfState = state;
    }

    private void NoteOwnDeathInTickLocked(JObject dataObj, Dictionary<int, Swing>? swings)
    {
        if (swings == null || FindSelfPlayerState(dataObj) is not { } self || ParseInt(self["intHP"], -1) != 0)
            return;
        var killers = swings.Values.Where(s => s.HitSelf).ToList();
        if (killers.Count == 1)
            MonsterDetail(killers[0].MonsterKey).OwnKills++;
    }

    /// <summary>
    /// <c>playerDeath</c> { entType, did, kid, monPad, userID }: only names and types are known (two skeletons), and an ID
    /// can be a player's. Kept: what each ID turned out to be. The relation tells later which one names the killer.
    /// <c>userID</c> was never the own entity ID in 6,856 own deaths that ended with a return (2026-12-23), so an
    /// own death is read from the own HP (<see cref="NoteOwnStateLocked"/>), and the client (Game4000r9) only hands this packet to the map.
    /// </summary>
    private void HandlePlayerDeathLocked(JObject dataObj, DateTime now)
    {
        string Relation(string field)
        {
            if (dataObj[field] is not { } token)
                return "absent";
            var id = ParseInt(token, -1);
            if (id <= 0)
                return "none";
            if (id == _selfPlayerEntityId)
                return "self";
            return !_mapMonsters.TryGetValue(id, out var m) ? "other"
                : string.Equals(m.Cell, _currentCell, StringComparison.OrdinalIgnoreCase) ? "monster_cell" : "monster_map";
        }
        var own = Relation("userID") == "self";
        var type = dataObj["entType"]?.ToString() is { } t && EffectCode.IsMatch(t) ? t : "-";
        var key = $"{(own ? "own" : "other")}|{type}|did={Relation("did")}|kid={Relation("kid")}|monPad={Relation("monPad")}";
        if (own)
        {
            CharacterState.Deaths.Add(key);
            _ownDeathUtc ??= now;
        }
        else
            RecordRoomFactLocked(RoomFact.Alone, () => CharacterState.Deaths.Add(key));
    }

    /// <summary>The texts belong to the class, whoever wears it.</summary>
    private void HandleClassTextsLocked(JObject dataObj)
    {
        if (dataObj["sClassName"]?.ToString().Trim() is not { Length: > 0 and <= 80 } name)
            return;
        var rules = (dataObj["aMRM"] as JArray)?.Where(t => t.Type == JTokenType.String).Select(t => t.ToString().Trim())
            .Where(t => t.Length is > 0 and <= 600).Take(16).ToList();
        var text = dataObj["sDesc"]?.ToString().Trim();
        if (rules is not { Count: > 0 } && string.IsNullOrEmpty(text))
            return;
        var cls = ClassDetailFor(name);
        if (rules is { Count: > 0 })
            cls.ManaRules = rules;
        if (!string.IsNullOrEmpty(text))
            cls.Description = text.Length > 2000 ? text[..2000] : text;
    }

    private void RecordItemMetaLocked(JObject dataObj)
    {
        var itemId = ParseInt(dataObj["ItemID"]);
        var metas = _delta.CombatWorld.ItemMeta;
        if (itemId > 0 && IsOwnUidLocked(dataObj) && metas.Count < CapturedCombatWorld.MaxItems &&
            dataObj["sMeta"]?.ToString().Trim() is { Length: > 0 and <= 80 } meta)
            metas[Text(itemId)] = meta;
    }

    /// <summary><c>unequipItem</c> { ItemID, strES, uid, bUnload } ("skeleton_unequipItem").</summary>
    private void HandleUnequipLocked(JObject dataObj)
    {
        var slot = dataObj["strES"]?.ToString() ?? string.Empty;
        if (!IsOwnUidLocked(dataObj) || !IsStatGearSlot(slot))
            return;
        _awaitingStatPacket = true;
        _awaitingGearContext = true;
        _wDps = null;
        _selfMaxHp = 0;
        if (slot.Equals("Weapon", StringComparison.OrdinalIgnoreCase))
        {
            _weaponItemId = 0;
            _weaponType = string.Empty;
        }
    }

    /// <summary>
    /// <c>auSnap</c> { unm, au: [[name, text, seconds left, stacks, 0, duration]…] } (samples "proto_auSnap"; the meaning of
    /// the numbers is read from their values). Only known aura names are used; the player is never read.
    /// </summary>
    private void HandleAuraSnapshotLocked(JObject dataObj)
    {
        foreach (var row in (dataObj["au"] as JArray)?.OfType<JArray>() ?? Enumerable.Empty<JArray>())
        {
            if (row.Count < 6 || row[0]?.ToString() is not { } name || !_auraNamesSeen.Contains(name))
                continue;
            var (stacks, seconds) = (row[3], row[5]);
            RecordRoomFactLocked(RoomFact.Room, () =>
            {
                var aura = AuraRow(name + "@snapshot");
                aura.Applied.Add("auSnap");
                AddNumber(aura.Stacks, stacks);
                AddNumber(aura.Seconds, seconds);
            });
        }
    }

    // ---- maps ----

    private void RecordWarCountersLocked(JObject dataObj, DateTime now)
    {
        if (CurrentMapDetail() is not { } map)
            return;
        foreach (var p in dataObj.Properties())
            if (p.Name.StartsWith("intWar", StringComparison.Ordinal) && p.Value.Type == JTokenType.Integer &&
                ProtocolRegistry.Classify(PacketDirection.Inbound, "loadWarVars", new[] { p.Name }) == DataVerdict.Game)
                CapturedCombatWorld.Row(map.War, p.Name, 16).Add(p.Value.Value<long>(), now);
    }

    private void HandleMapDetailsLocked(JObject dataObj)
    {
        _monsterStates.Clear();
        // MonMapIDs are reused by every map, so a join always restarts the series, the same room included.
        _worldPosition = string.Empty;
        NotePositionChangeLocked();
        // Names of the players already in the room, RAM only: they are masked in game texts and server messages.
        foreach (var player in Objects(dataObj["uoBranch"]))
        {
            NotePlayerNameLocked(player["uoName"]?.ToString());
            NotePlayerNameLocked(player["strUsername"]?.ToString());
        }
        if (CurrentMapDetail() is not { } map)
            return;
        foreach (var token in (dataObj["sExtra"]?.ToString() ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (token.Length <= 60)
                map.Extra.Add(token);
        AddWord(map.IntType, dataObj["intType"], string.Empty);
        AddWord(map.PvpTeams, dataObj["pvpTeam"], string.Empty);
        foreach (var faction in Objects(dataObj["PVPFactions"]))
            if (ParseInt(faction["id"]) > 0 && faction["sName"]?.ToString() is { Length: > 0 and <= 60 } name && map.PvpFactions.Count < 16)
                map.PvpFactions[Text(ParseInt(faction["id"]))] = name;

        SpawnDetail? Spawn(JObject row) => ParseInt(row["MonMapID"]) is var id && id > 0
            ? CapturedCombatWorld.Row(map.Spawns, Text(id), MapDetail.MaxSpawns)
            : null;
        foreach (var row in Objects(GetArrayIgnoreCase(dataObj, "monmap")))
        {
            if (Spawn(row) is not { } spawn)
                continue;
            if (row["bRed"] != null)
                spawn.Red = ParseBool(row["bRed"]);
            if (row["intRSS"] != null)
                spawn.Rss = ParseInt(row["intRSS"]);
        }
        foreach (var row in Objects(GetArrayIgnoreCase(dataObj, "monBranch")))
        {
            if (Spawn(row) is not { } spawn)
                continue;
            if (row["bRed"] != null)
                spawn.Red = spawn.Red == true || ParseBool(row["bRed"]);
            if (row["intMPMax"] != null)
                spawn.MaxMana = ParseInt(row["intMPMax"]);
            if (row["react"] is JArray { Count: <= 8 } react && react.All(t => t.Type == JTokenType.Integer))
                spawn.React = string.Join(",", react.Select(t => t.ToString()));
        }
        foreach (var definition in Objects(GetArrayIgnoreCase(dataObj, "mondef")))
        {
            var monId = ParseInt(definition["MonID"]);
            if (monId <= 0)
                continue;
            var detail = MonsterDetail(GameDatabase.GetMonsterKey(monId, null));
            if (definition["strLinkage"]?.ToString() is { Length: > 0 and <= 120 } linkage)
                detail.Linkage = linkage;
            if (definition["strBehave"]?.ToString() is { Length: > 0 and <= 40 } behave)
                detail.Behave = behave;
        }
    }

    // ---- boosts ----

    /// <summary><c>xpboost</c>… { op "+" / "-", bShowShop } (Game.as:4920-4931); the time left is the account's and not read.</summary>
    private void HandleBoostLocked(string cmd, JObject dataObj)
    {
        var op = dataObj["op"]?.ToString();
        if (op is not ("+" or "-"))
            return;
        if (op == "+")
            _activeBoosts.Add(cmd);
        else
            _activeBoosts.Remove(cmd);
        CapturedCombatWorld.Row(_delta.CombatWorld.Boosts, cmd, 16).Ops.Add(op);
    }

    private void RecordBoostedRewardLocked(JObject dataObj)
    {
        if (_activeBoosts.Count == 0 || !string.Equals(dataObj["typ"]?.ToString(), "m", StringComparison.OrdinalIgnoreCase))
            return;
        void Ratio(string boost, string totalKey, string bonusKey)
        {
            var bonus = ParseInt(dataObj[bonusKey]);
            var rest = ParseInt(dataObj[totalKey]) - bonus;
            if (_activeBoosts.Contains(boost) && rest > 0 && bonus >= 0)
                CapturedCombatWorld.Row(_delta.CombatWorld.Boosts, boost, 16).BonusRatioWhileOn.Add(WorldBins.Number(Math.Round((double)bonus / rest, 2)));
        }
        Ratio("xpboost", "intExp", "bonusExp");
        Ratio("gboost", "intGold", "bonusGold");
        Ratio("repboost", "iRep", "bonusRep");
        Ratio("cpboost", "iCP", "bonusCP");
    }

    // ---- game texts ----

    /// <summary>
    /// A monster's or aura's text with every known player name masked by the same replacement as server messages
    /// (<see cref="MaskPlayerNames"/>). Quotes and numbers stay: boss lines are quoted speech, and masking quotes would erase
    /// them. A name that is part of a monster's name here is the game's word, not a player.
    /// </summary>
    private string MaskGameTextLocked(string text, JObject? packet, string? monsterName = null)
    {
        if (packet != null)
            NotePacketPlayersLocked(packet);
        bool GameWord(string name) =>
            monsterName?.Contains(name, StringComparison.OrdinalIgnoreCase) == true ||
            _mapMonsters.Values.Any(m => m.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
        return MaskPlayerNames(text, _selfUsername,
            _knownPlayerNames.Where(n => text.Contains(n, StringComparison.OrdinalIgnoreCase) && !GameWord(n)));
    }

    /// <summary>Player names a combat packet carries (RAM only).</summary>
    private void NotePacketPlayersLocked(JObject packet)
    {
        if (packet["p"] is JObject players)
            foreach (var p in players.Properties())
                NotePlayerNameLocked(p.Name);
        if (packet["m"] is JObject monsters)
            foreach (var p in monsters.Properties())
                foreach (var name in (p.Value as JObject)?["targets"] as JArray ?? new JArray())
                    NotePlayerNameLocked(name.ToString());
    }

    /// <summary>For texts already stored (<see cref="Storage.GameDatabaseStore.GameTextMask"/>): text, monster name → masked text.</summary>
    public string MaskGameText(string text, string monsterName)
    {
        lock (_sync)
            return MaskGameTextLocked(text, null, monsterName);
    }

    // Roles seen in PVPE "val" that are not a monster's full name (gamedata.json Pvp: bludrutbrawl, dagepvp).
    private static readonly HashSet<string> PvpRoles = new(StringComparer.OrdinalIgnoreCase) { "Restorer", "Brawler", "Captain" };

    /// <summary><c>PVPE.val</c> is free text: kept only when it names a monster or a known role.</summary>
    private string MaskPvpValueLocked(string val) =>
        val.Length == 0 || PvpRoles.Contains(val) || _mapMonsters.Values.Any(m => string.Equals(m.Name, val, StringComparison.OrdinalIgnoreCase))
            ? val
            : "<other>";
}
