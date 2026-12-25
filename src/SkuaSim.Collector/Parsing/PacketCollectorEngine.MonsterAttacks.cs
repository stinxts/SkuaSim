using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Monster attacks from <c>ct</c> (real samples "ct_monster_attack", "ct_boss_msg"): one swing per monster and packet with
/// its results on the own character and on others, its interval to the previous swing, its aggro and the own deaths.
/// Replaces nothing: the older <see cref="CapturedCombatStats"/> averages mix every target and stay as they are.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private const int MaxAnimationLength = 40;

    /// <summary>Shorter gaps are the same swing sent in two packets.</summary>
    private const double MinSwingGapMs = 250;

    /// <summary>Longer gaps are a fight left and resumed, not an attack interval.</summary>
    private const double MaxSwingGapMs = 60_000;

    private readonly Dictionary<int, DateTime> _lastSwingUtc = new();
    private readonly Dictionary<int, int> _monsterStates = new();

    private void RestartSwingSeriesLocked() => _lastSwingUtc.Clear();

    private MonsterCombatDetail MonsterDetail(string key) =>
        CapturedCombatWorld.Row(_delta.CombatWorld.Monsters, key, CapturedCombatWorld.MaxMonsters);

    private static bool TryMonsterRef(string? entityRef, out int monMapId)
    {
        monMapId = 0;
        return entityRef != null && entityRef.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && int.TryParse(entityRef.AsSpan(2), out monMapId);
    }

    private sealed class Swing
    {
        public string MonsterKey = string.Empty;
        public string Cell = string.Empty;
        public string Anim = string.Empty;
        public bool Attack, Cast, HitSelf;
        public readonly HashSet<string> Targets = new(StringComparer.Ordinal);
    }

    private void RecordMonsterSwingsLocked(JObject dataObj, DateTime now)
    {
        Dictionary<int, Swing>? swings = null;

        void Result(JObject act, string? outerCaster)
        {
            if (!TryMonsterRef(act["cInf"]?.ToString() ?? outerCaster, out var monMapId) ||
                !_mapMonsters.TryGetValue(monMapId, out var active) || IsAuraOnlyAction(act))
                return;
            var type = (act["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
            var tick = type.Length == 0 && string.Equals(act["typ"]?.ToString(), "d", StringComparison.OrdinalIgnoreCase);
            var hp = ParseInt(act["hp"]);
            if (type == "none" && hp == 0)
                return;
            swings ??= new();
            if (!swings.TryGetValue(monMapId, out var swing))
                swings[monMapId] = swing = new Swing { MonsterKey = active.Key, Cell = active.Cell, Anim = AnimationOf(dataObj, monMapId) };
            var key = swing.MonsterKey;
            foreach (var target in SplitEntityRefs(act["tInf"]?.ToString()))
            {
                if (!target.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
                    continue;
                var own = IsSelfEntityRef(target);
                if (tick)
                {
                    if (hp <= 0)
                        continue;
                    if (own)
                    {
                        swing.HitSelf = true;
                        MonsterDetail(key).OwnDotTicks.Add(WorldBins.Damage(hp));
                    }
                    else
                        RecordRoomFactLocked(RoomFact.Alone, () => MonsterDetail(key).OtherDotTicks.Add(WorldBins.Damage(hp)));
                    continue;
                }

                swing.Targets.Add(target);
                swing.Cast |= type == "cast";
                swing.Attack |= type != "cast";
                if (own)
                {
                    swing.HitSelf |= hp > 0;
                    var bucket = HitBucket(key, OwnTargetBand(), swing.Anim);
                    AddHit(bucket, type, hp);
                    if (type != "cast" && _sta.TryGetValue("$tdo", out var dodge))
                    {
                        bucket.DodgeChanceSum += dodge;
                        bucket.DodgeChanceSamples++;
                    }
                    if (type == "hit" && hp > 0 && _sta.TryGetValue("$cai", out var taken))
                    {
                        var context = WorldBins.Number(Math.Round(taken, 2));
                        bucket.HitsByCai.Add(context);
                        bucket.HitDamageByCai.Add(context, hp);
                        if (_aloneSinceUtc != null)
                            MonsterDetail(key).SoloHitsByCai.Add(context);
                    }
                }
                else
                {
                    var anim = swing.Anim;
                    RecordRoomFactLocked(RoomFact.Alone, () => AddHit(HitBucket(key, MonsterCombatDetail.OtherTarget, anim), type, hp));
                }
            }
            if (type == "cast" && act["ct"] != null && ParseInt(act["ct"], -1) is >= 0 and var castMs)
                RecordRoomFactLocked(RoomFact.Cell, () => MonsterDetail(key).CastMs.Add(castMs));
        }

        foreach (var entry in Objects(dataObj["sara"]))
            Result(entry["actionResult"] as JObject ?? entry, entry["cInf"]?.ToString());
        foreach (var entry in Objects(dataObj["sarsa"]))
            foreach (var act in Objects(entry["a"]))
                Result(act, entry["cInf"]?.ToString());
        foreach (var act in Objects(dataObj["a"]))
            Result(act, null);

        if (swings != null)
            foreach (var (monMapId, swing) in swings)
                RecordSwingLocked(monMapId, swing, now);

        NoteOwnDeathInTickLocked(dataObj, swings);
        RecordMonsterStatesOfTickLocked(dataObj);
    }

    private void RecordSwingLocked(int monMapId, Swing swing, DateTime now)
    {
        if (!swing.Attack && !swing.Cast)
            return;
        var interval = -1.0;
        var alone = false; // at both swings
        if (swing.Cast)
            _lastSwingUtc.Remove(monMapId); // the time after an announced cast is not its normal attack interval
        else if (!_lastSwingUtc.TryGetValue(monMapId, out var last))
            _lastSwingUtc[monMapId] = now;
        else if ((now - last).TotalMilliseconds is var gap && gap >= MinSwingGapMs)
        {
            _lastSwingUtc[monMapId] = now;
            if (swing.Cell == _currentCell)
                NoteMonsterGapLocked(monMapId, gap, now);
            if (gap <= MaxSwingGapMs)
                interval = gap;
            alone = AloneSinceLocked(last);
        }
        else
            return; // the same swing again

        // Another cell's fight is only partly visible: the client of that cell records it.
        if (!string.Equals(swing.Cell, _currentCell, StringComparison.OrdinalIgnoreCase))
            return;
        var (key, anim, targets) = (swing.MonsterKey, swing.Anim, swing.Targets.Count);
        RecordRoomFactLocked(RoomFact.Cell, () =>
        {
            var detail = MonsterDetail(key);
            detail.Swings.Add(anim);
            if (targets > 0)
                detail.TargetsPerSwing.Add(targets);
            if (interval >= 0)
            {
                detail.Intervals.Add(WorldBins.Delay(interval));
                detail.IntervalMsSum += (long)interval;
                if (alone)
                {
                    detail.SoloIntervals.Add(WorldBins.Delay(interval));
                    detail.SoloIntervalMsSum += (long)interval;
                }
            }
        });
    }

    private MonsterHitBucket HitBucket(string monsterKey, string target, string anim) =>
        CapturedCombatWorld.Row(MonsterDetail(monsterKey).Hits, target + "|" + anim, MonsterCombatDetail.MaxHitBuckets);

    private string OwnTargetBand() => _currentLevel > 0 ? ClassProfileKeys.Band(_currentLevel) : "L?";

    private static void AddHit(MonsterHitBucket bucket, string type, int hp)
    {
        switch (type)
        {
            case "cast":
                bucket.Casts++;
                break;
            case "miss" or "m":
                bucket.Misses++;
                break;
            case "dodge" or "d":
                bucket.Dodges++;
                break;
            case "crit":
                bucket.Crits++;
                bucket.CritDamage += Math.Max(0, hp);
                bucket.CritBins.Add(WorldBins.Damage(hp));
                break;
            case "hit":
                bucket.Hits++;
                bucket.HitDamage += Math.Max(0, hp);
                bucket.HitBins.Add(WorldBins.Damage(hp));
                break;
            default:
                bucket.OtherTypes.Add(type.Length == 0 ? "(none)" : type);
                break;
        }
    }

    private static string AnimationOf(JObject dataObj, int monMapId)
    {
        foreach (var anim in Objects(dataObj["anims"]))
        {
            if (!TryMonsterRef(anim["cInf"]?.ToString(), out var id) || id != monMapId)
                continue;
            var name = anim["animStr"]?.ToString().Trim() ?? string.Empty;
            return name.Length > MaxAnimationLength ? name[..MaxAnimationLength] : name;
        }
        return string.Empty;
    }

    private static IEnumerable<JObject> Objects(JToken? list) => (list as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>();

    /// <summary><c>ct.m</c>: aggro size (names are only counted), state changes, end of the swing series of a dead monster.</summary>
    private void RecordMonsterStatesOfTickLocked(JObject dataObj)
    {
        if (dataObj["m"] is JObject monsters)
        {
            foreach (var p in monsters.Properties())
            {
                if (!int.TryParse(p.Name, out var monMapId) || p.Value is not JObject state || !_mapMonsters.TryGetValue(monMapId, out var active))
                    continue;
                var dead = state["intHP"] != null && ParseInt(state["intHP"], -1) == 0;
                if (dead)
                    _lastSwingUtc.Remove(monMapId);
                if (state["targets"] is JArray targets)
                {
                    var (key, count) = (active.Key, targets.Count);
                    RecordRoomFactLocked(RoomFact.Room, () => (dead ? MonsterDetail(key).AggroAtDeath : MonsterDetail(key).AggroAlive).Add(count));
                }
                NoteMonsterStateLocked("ct", monMapId, active.Key, state["intState"]);
            }
        }
        // A control aura (stun, stone…) delays the next swing.
        foreach (var act in Objects(dataObj["a"]))
        {
            if (act["cmd"]?.ToString() == "aura-" || !Objects(act["auras"]).Concat(Objects(act["aura"] is JObject one ? new JArray(one) : null))
                    .Any(a => !string.IsNullOrEmpty(a["cat"]?.ToString())))
                continue;
            foreach (var target in SplitEntityRefs(act["tInf"]?.ToString()))
                if (TryMonsterRef(target, out var id))
                    _lastSwingUtc.Remove(id);
        }
    }

    private void NoteMonsterStateLocked(string source, int monMapId, string key, JToken? stateToken)
    {
        if (stateToken == null || ParseInt(stateToken, -1) is not (>= 0 and <= 9 and var state))
            return;
        var known = _monsterStates.TryGetValue(monMapId, out var before);
        if (known && before == state)
            return;
        _monsterStates[monMapId] = state;
        if (known)
            RecordRoomFactLocked(RoomFact.Room, () => MonsterDetail(key).States.Add($"{source}:{before}>{state}"));
    }

    /// <summary><c>mtls</c> { id, o { intHP, intMP, intState, intSG, intAct } } (samples "proto_mtls").</summary>
    private void HandleMonsterStateLocked(JObject dataObj)
    {
        if (dataObj["o"] is not JObject o || !_mapMonsters.TryGetValue(ParseInt(dataObj["id"]), out var active))
            return;
        if (ParseInt(o["intHP"], -1) > 0)
            ApplyMonsterSwapLocked(active.MapID);
        var key = active.Key;
        if (o["intHP"] != null && ParseInt(o["intHP"], -1) is > 0 and var hp)
        {
            if (active.CurrentHP > 0 && active.CurrentHP < active.MaxHP && hp == active.MaxHP && active.PendingRespawnSinceUtc == DateTime.MinValue)
            {
                _lastSwingUtc.Remove(active.MapID);
                RecordRoomFactLocked(RoomFact.Room, () => MonsterDetail(key).HpResets++);
            }
            active.CurrentHP = hp;
        }
        if (o["intSG"] != null && ParseInt(o["intSG"], -1) is >= 0 and var shield)
            RecordRoomFactLocked(RoomFact.Room, () => MonsterDetail(key).Shield.Add(shield));
        if (o["intAct"] != null && ParseInt(o["intAct"], -1) is >= 0 and var act)
            RecordRoomFactLocked(RoomFact.Room, () => MonsterDetail(key).Act.Add(act));
        NoteMonsterStateLocked("mtls", active.MapID, key, o["intState"]);
    }
}
