using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Schema 12: monster data measured while the own character was alone in the room (<see cref="CapturedMonster.SoloRespawn"/>,
/// <see cref="CapturedMonster.SoloCombat"/>…), beside the totals that count every sample.
/// <para>
/// Alone is proven, never assumed. The proof starts at a read of Skua's <c>Map.PlayerCount</c> that says 1 and ends at the
/// first sign of anybody else: a read above 1, or a packet that shows another player (listed in <c>moveToArea.uoBranch</c>,
/// entering or leaving with <c>uER</c> / <c>initUserData</c> / <c>exitArea</c>, updated by <c>uotls</c>, or acting or being
/// hit in <c>ct</c>). The packets matter because the count is read seconds apart. An interval counts only when the proof
/// was already standing at its start. Only a time is kept, in RAM; no name and no count of players.
/// </para>
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>
    /// The client's player list follows the packets a little later (<c>uER</c> comes before the new player's data), and a read
    /// can still show the room just left: after a sign of somebody else, a count of 1 proves nothing for this long.
    /// </summary>
    private static readonly TimeSpan AloneSettle = TimeSpan.FromSeconds(2);

    private DateTime? _aloneSinceUtc;    // null = not proven
    private DateTime? _othersSeenUtc;    // the last sign of somebody else

    public long SessionSoloRespawnSamples { get; private set; }

    /// <summary>The character is alone now and was at every moment since <paramref name="fromUtc"/>.</summary>
    private bool AloneSinceLocked(DateTime fromUtc) => _aloneSinceUtc is { } since && fromUtc >= since;

    private void EndAloneLocked()
    {
        _aloneSinceUtc = null;
        _othersSeenUtc = CombatClockUtc();
    }

    /// <summary>One read of <c>Map.PlayerCount</c>, which counts the own character; 0 = not read.</summary>
    private void NoteAloneReadLocked(int playerCount)
    {
        if (playerCount > 1)
        {
            EndAloneLocked();
            return;
        }
        var now = CombatClockUtc();
        if (playerCount == 1 && _aloneSinceUtc == null && !(now - _othersSeenUtc < AloneSettle))
            _aloneSinceUtc = now;
    }

    /// <summary>The plugin did not read packets for a while (paused): somebody may have come and gone.</summary>
    public void NotePacketsMissed()
    {
        lock (_sync)
        {
            EndAloneLocked();
            EndFightLocked("gap");
        }
    }

    private bool IsOwnName(JToken? name) =>
        _selfUsername.Length > 0 && string.Equals(name?.ToString(), _selfUsername, StringComparison.OrdinalIgnoreCase);

    /// <summary>Called before the packet is handled, so what it brings is judged with the players it shows.</summary>
    private void NoteOtherPlayersLocked(string cmd, JObject dataObj)
    {
        bool others;
        switch (cmd)
        {
            case "moveToArea":
                // Another room: its own list says who is in it. Without a list nobody is ruled out.
                _aloneSinceUtc = null;
                _othersSeenUtc = null;
                others = dataObj["uoBranch"] is not JArray present ||
                         present.OfType<JObject>().Any(p => !IsOwnName(p["strUsername"] ?? p["uoName"]));
                break;
            case "initUserData":
                others = !IsOwnUidLocked(dataObj) && !IsOwnName(dataObj["data"]?["strUsername"]);
                break;
            case "initUserDatas":
                others = Objects(dataObj["a"]).Any(e => !IsOwnUidLocked(e) && !IsOwnName(e["data"]?["strUsername"]));
                break;
            case "uotls":
                others = !IsOwnName(dataObj["unm"]);
                break;
            case "ct":
            case "sar":
            case "sars":
                // Not the casterId of an aura: the own pets have another one (sample ct_sarsa_sample, "Madness").
                others = dataObj["p"] is JObject states && states.Properties().Any(p => !IsOwnName(p.Name)) ||
                         dataObj.Descendants().OfType<JProperty>().Where(p => p.Name is "cInf" or "tInf")
                             .SelectMany(p => SplitEntityRefs(p.Value.ToString()))
                             .Any(r => r.StartsWith("p:", StringComparison.OrdinalIgnoreCase) && !IsSelfEntityRef(r));
                break;
            default:
                return;
        }
        if (others)
            EndAloneLocked();
    }

    /// <summary><c>uotls</c> [cmd, room, name, fields] and <c>exitArea</c> [cmd, room, id, name] (census "args=2:is").</summary>
    private void NoteOtherPlayersOfStringLocked(JArray parts)
    {
        var name = parts[0]!.ToString() switch { "uotls" => 2, "exitArea" => 3, _ => -1 };
        if (name > 0 && !IsOwnName(parts.Count > name ? parts[name] : null))
            EndAloneLocked();
    }

    /// <summary>Records in the monster's totals and, while alone, in its solo data.</summary>
    private void RecordMonsterCombatLocked(CapturedMonster monster, Action<CapturedCombatStats> record)
    {
        record(monster.Combat);
        if (_aloneSinceUtc != null)
            record(monster.SoloCombat ??= new CapturedCombatStats());
    }

    /// <summary>The time since the monster's previous attack; solo only when the character was alone at both.</summary>
    private void RecordMonsterAttackGapLocked(CapturedMonster monster, ActiveMonsterState active, DateTime now)
    {
        var last = active.LastAttackUtc;
        var elapsedMs = last == DateTime.MinValue ? -1 : (long)(now - last).TotalMilliseconds;
        // Ignore multi-target splash hits from the same swing (< 250ms) and out-of-combat gaps (> 30s)
        if (elapsedMs is >= 250 and <= 30_000)
        {
            monster.Combat.AddAttackInterval(elapsedMs);
            if (AloneSinceLocked(last))
                (monster.SoloCombat ??= new CapturedCombatStats()).AddAttackInterval(elapsedMs);
        }
        if (last == DateTime.MinValue || elapsedMs >= 250)
            active.LastAttackUtc = now;
    }
}
