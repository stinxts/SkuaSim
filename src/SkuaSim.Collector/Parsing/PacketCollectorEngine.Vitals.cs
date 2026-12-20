using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// PLAN §3.2 item 10: the own HP by cause, the quiet HP/MP timeline with its context (last own cast, hit taken, ally action,
/// restRequest, players in the room) and the test-map rooms (<see cref="CapturedVitals"/>, <see cref="CapturedBenchRoom"/>).
/// RAM only, names nobody, and only watches: the restRequest is one the client or Skua sent. Called under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private const int Unknown = -1;

    // The series has its own last values: the mana series and the combat fallback keep (and reset) theirs.
    private string _vitalsClass = string.Empty;
    private int _vitalsMp = Unknown, _vitalsHp = Unknown;
    private DateTime _vitalsMpUtc, _vitalsHpUtc;
    private int _vitalsSegment;
    private DateTime _vitalsSegmentStart;
    private long _explainedHp;
    private DateTime? _lastOwnCastUtc, _lastHitTakenUtc, _lastAllyActionUtc, _lastRestRequestUtc;
    private readonly Dictionary<string, DateTime> _lastQuietStepUtc = new(StringComparer.Ordinal);
    private int _selfMaxHp;
    private int _roomPlayers = Unknown;

    /// <summary>Picks the random number of a timeline stretch (<c>seg</c>); replaceable by tests. Not derived from anything.</summary>
    public Func<int> TimelineSegmentId { get; set; } = () => Random.Shared.Next(1, int.MaxValue);

    /// <summary>Quiet timeline rows recorded this session.</summary>
    public int SessionQuietRows { get; private set; }

    /// <summary>Ends the unbroken stretch (class, map or login change, death). The restRequest time stays: it is the client's.</summary>
    private void ResetVitalsSeriesLocked()
    {
        _vitalsMp = _vitalsHp = Unknown;
        _vitalsSegment = 0;
        _explainedHp = 0;
        _lastOwnCastUtc = _lastHitTakenUtc = _lastAllyActionUtc = null;
        _lastQuietStepUtc.Clear();
    }

    /// <summary>A client packet <c>%xt%zm%restRequest%…</c> (seen, never sent by the collector).</summary>
    private void NoteRestRequestLocked()
    {
        _lastRestRequestUtc = CombatClockUtc();
        if (CollectCombatDetails && !string.IsNullOrWhiteSpace(_currentClassName) && !IsClassSyncPending())
            VitalsFor(GetOrCreateClassDelta(_currentClassName)).RestRequests++;
    }

    private static CapturedVitals VitalsFor(CapturedClassProfile cls) => cls.Vitals ??= new CapturedVitals();

    /// <summary>What one <c>ct</c> packet holds for the own player. <see cref="Explained"/> = heals − damage on self.</summary>
    private struct SelfActions
    {
        public bool Cast, OwnTick, Taken, Dot, SelfDamage, HealOwn, Ally, Hot, Aura;
        public long Explained;

        /// <summary>The own actRefs of the packet's own results (v10, G3); null when none.</summary>
        public HashSet<string>? CastRefs;

        /// <summary>The single own actRef of a cast / own-heal cause, else null.</summary>
        public readonly string? SingleCastRef => CastRefs is { Count: 1 } ? CastRefs.First() : null;

        public readonly bool Quiet => !(Cast || OwnTick || Taken || Dot || SelfDamage || HealOwn || Ally || Hot || Aura);

        /// <summary>The HP cause (see <see cref="HpCauses"/>); null when quiet.</summary>
        public readonly string? Cause()
        {
            string? cause = null;
            var kinds = 0;
            void Kind(bool present, string key)
            {
                if (!present) return;
                kinds++;
                cause = key;
            }
            Kind(Taken, HpCauses.Taken);
            Kind(Dot, HpCauses.Dot);
            Kind(SelfDamage, HpCauses.SelfDamage);
            Kind(HealOwn, HpCauses.HealOwn);
            Kind(Ally, HpCauses.Ally);
            Kind(Hot, HpCauses.Hot);
            return kinds > 1 ? HpCauses.Mixed : kinds == 1 ? cause : Cast || OwnTick ? HpCauses.Cast : Aura ? HpCauses.Aura : null;
        }
    }

    private SelfActions ReadSelfActions(JObject dataObj)
    {
        var s = new SelfActions();

        void Action(JObject act, string? outerCaster)
        {
            var caster = act["cInf"]?.ToString() ?? outerCaster ?? string.Empty;
            var bySelf = IsSelfEntityRef(caster);
            var onSelf = SplitEntityRefs(act["tInf"]?.ToString()).Any(IsSelfEntityRef);
            if (IsAuraOnlyAction(act))
            {
                s.Aura |= onSelf || bySelf;
                return;
            }
            var hp = ParseInt(act["hp"], 0);
            var type = (act["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
            if (type.Length == 0 && string.Equals(act["typ"]?.ToString(), "d", StringComparison.OrdinalIgnoreCase))
            {
                if (onSelf)
                {
                    s.Hot |= hp < 0;
                    s.Dot |= hp >= 0;
                    s.Explained -= hp;
                }
                else if (bySelf)
                {
                    s.OwnTick = true; // an own DoT/HoT on another entity: not a new cast
                }
                return;
            }
            if (bySelf)
            {
                if (act["actRef"]?.ToString() is { Length: > 0 and <= 8 } actRef)
                    (s.CastRefs ??= new HashSet<string>(StringComparer.Ordinal)).Add(actRef);
                if (!onSelf || hp == 0)
                    s.Cast = true;
                else if (hp < 0)
                    s.HealOwn = true;
                else
                    s.SelfDamage = true;
                if (onSelf)
                    s.Explained -= hp;
                return;
            }
            if (!onSelf)
                return;
            if (caster.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
            {
                s.Taken = true;
                if (!IsAvoidedType(type))
                    s.Explained -= hp;
            }
            else if (caster.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
            {
                s.Ally = true;
                s.Explained -= hp;
            }
        }

        foreach (var entry in (dataObj["sarsa"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
        {
            var caster = entry["cInf"]?.ToString();
            var results = (entry["a"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            foreach (var result in results)
                Action(result, caster);
            // iRes 0 with no result is a refused action, not a cast (real sample in "ct_sarsa_sample").
            if (results.Count == 0 && ParseInt(entry["iRes"], 1) != 0 && IsSelfEntityRef(caster ?? string.Empty))
                s.Cast = true;
        }
        foreach (var entry in (dataObj["sara"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            Action(entry["actionResult"] as JObject ?? entry, entry["cInf"]?.ToString());
        foreach (var entry in (dataObj["a"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            Action(entry, null);
        return s;
    }

    /// <summary>Own HP/MP of a <c>ct</c> packet. Runs after the mana series, which keeps <c>_selfIntState</c> and the pool maximum.</summary>
    private void RecordVitalsFromCombatTick(JObject dataObj, CapturedClassProfile cls)
    {
        var actions = ReadSelfActions(dataObj);
        _explainedHp += actions.Explained;
        if (FindSelfPlayerState(dataObj) is { } self)
            RecordOwnVitals(self, cls, actions.Cause(), actions.Quiet, actions.SingleCastRef);

        var now = CombatClockUtc();
        if (actions.Cast || actions.HealOwn || actions.SelfDamage)
            _lastOwnCastUtc = now;
        if (actions.Taken)
            _lastHitTakenUtc = now;
        if (actions.Ally)
            _lastAllyActionUtc = now;
    }

    private void RecordOwnVitals(JObject self, CapturedClassProfile cls, string? cause, bool quiet, string? castRef = null)
    {
        var now = CombatClockUtc();
        if (!string.Equals(_vitalsClass, cls.Name, StringComparison.OrdinalIgnoreCase))
        {
            ResetVitalsSeriesLocked();
            _vitalsClass = cls.Name;
        }
        var sentMaxHp = ParseInt(self["intHPMax"], 0);
        if (sentMaxHp > 0)
            _selfMaxHp = sentMaxHp;
        var hp = self["intHP"] != null ? ParseInt(self["intHP"], Unknown) : Unknown;
        var mp = self["intMP"] != null ? ParseInt(self["intMP"], Unknown) : Unknown;
        if (hp == 0 || (self["intState"] != null && ParseInt(self["intState"], Unknown) == 0))
        {
            ResetVitalsSeriesLocked(); // dead: the stretch restarts after the respawn
            return;
        }
        if (hp < 0 && mp < 0)
            return;
        // HP above the known max: that max is older than the last gear or level change.
        var hpMax = _selfMaxHp > 0 && hp <= _selfMaxHp ? _selfMaxHp : 0;

        if (_vitalsSegment == 0)
        {
            _vitalsSegment = Math.Max(1, TimelineSegmentId());
            _vitalsSegmentStart = now;
        }

        var sinceMp = mp >= 0 ? Since(_vitalsMp >= 0 ? _vitalsMpUtc : null, now) : Unknown;
        var sinceHp = hp >= 0 ? Since(_vitalsHp >= 0 ? _vitalsHpUtc : null, now) : Unknown;
        if (sinceMp > CapturedVitals.MaxIntervalMs)
            sinceMp = Unknown;
        if (sinceHp > CapturedVitals.MaxIntervalMs)
            sinceHp = Unknown;
        var dMp = sinceMp >= 0 ? mp - _vitalsMp : 0;
        var dHp = sinceHp >= 0 ? hp - _vitalsHp : 0;

        var vitals = VitalsFor(cls);
        var sinceRest = Since(_lastRestRequestUtc, now);
        var rest = sinceRest is >= 0 and <= (int)CapturedVitals.RestWindowMs;
        if (hp >= 0)
        {
            vitals.HpObservations++;
            vitals.MaxHpSeen = Math.Max(vitals.MaxHpSeen, hpMax);
            if (sinceHp < 0)
            {
                vitals.HpUnpaired++;
            }
            else if (hpMax > 0 && hp >= hpMax)
            {
                // v10: counted as before and also filed, censored, in its cause (a heal that tops up to the max is a lower bound).
                vitals.HpEndedAtMax++;
                var key = cause ?? QuietHpCause() + (rest ? HpCauses.RestSuffix : string.Empty);
                vitals.HpBucket(key).RecordCensored(dHp, sinceHp, _explainedHp);
            }
            else
            {
                var key = cause ?? QuietHpCause() + (rest ? HpCauses.RestSuffix : string.Empty);
                vitals.HpBucket(key).Record(dHp, sinceHp, _explainedHp, hpMax, exact: cause == null);
                // v10 (G3): which own skill heals or costs HP (lifesteal, self heal).
                if (castRef != null && (cause == HpCauses.Cast || cause == HpCauses.HealOwn || cause == HpCauses.SelfDamage))
                    vitals.CastRefBucket(cause + ":" + castRef)?.Record(dHp, sinceHp, _explainedHp, hpMax, exact: false);
            }
            _explainedHp = 0;
            _vitalsHp = hp;
            _vitalsHpUtc = now;
        }
        if (mp >= 0)
        {
            _vitalsMp = mp;
            _vitalsMpUtc = now;
        }
        if (!quiet)
            return;

        var state = _selfIntState switch { 2 => "combat", 1 => "idle", _ => "unknown" };
        var restKey = rest ? "rest" : "norest";
        if (sinceMp >= 0 && (_selfMaxMana <= 0 || mp < _selfMaxMana))
            vitals.QuietManaCell(state + "|" + restKey)?.Record(dMp, null);
        var solo = _roomPlayers == 1;
        if (dMp > 0)
            StepGap("mp+" + dMp.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (dHp > 0)
            StepGap("hp");
        vitals.AddRow(new[]
        {
            _vitalsSegment, Since(_vitalsSegmentStart, now), _selfIntState,
            mp, _selfMaxMana > 0 ? _selfMaxMana : Unknown, dMp, sinceMp,
            hp, hpMax > 0 ? hpMax : Unknown, dHp, sinceHp,
            Since(_lastOwnCastUtc, now), Since(_lastHitTakenUtc, now), Since(_lastAllyActionUtc, now), sinceRest, _roomPlayers
        }, solo);
        SessionQuietRows++;

        void StepGap(string kind)
        {
            var key = $"{kind}|{state}|{(solo ? "solo" : "other")}|{restKey}";
            if (_lastQuietStepUtc.TryGetValue(key, out var previous))
                vitals.RecordStepGap(key, Since(previous, now));
            _lastQuietStepUtc[key] = now;
        }
    }

    private string QuietHpCause() => _selfIntState switch
    {
        2 => HpCauses.QuietCombat,
        1 => HpCauses.QuietIdle,
        _ => HpCauses.QuietUnknown
    };

    private static int Since(DateTime? from, DateTime now) =>
        from is { } f && now >= f ? (int)Math.Min((now - f).TotalMilliseconds, int.MaxValue) : Unknown;

    // ---- rooms of a test map ----
    private string _benchWindowKey = string.Empty, _benchWindowClass = string.Empty;
    private DateTime _benchWindowStart;
    private long _benchWindowDamage, _benchWindowResults;

    /// <summary>
    /// The bench room of a monster of the current map; null outside the test maps. Schema 11: in a class sampler profile
    /// (<see cref="CapturedClassProfile.SamplerInfo"/> set) on any map, so a new sampler target needs no Collector change.
    /// </summary>
    private CapturedBenchRoom? BenchRoomFor(CapturedClassProfile cls, int monMapId, out string key)
    {
        key = string.Empty;
        if (cls.SamplerInfo == null && !CapturedBenchRoom.BenchMaps.Contains(_currentMapName) ||
            string.IsNullOrEmpty(_currentMapName) || !_mapMonsters.TryGetValue(monMapId, out var mon) ||
            mon.MonsterID <= 0 || string.IsNullOrWhiteSpace(mon.Cell))
            return null;
        key = CapturedBenchRoom.RoomKey(_currentMapName, mon.Cell, mon.MonsterID, _weaponItemId);
        var room = CapturedBenchRoom.For(cls.BenchRooms ??= new(StringComparer.Ordinal), key);
        if (room != null)
        {
            room.MonsterName = mon.Name;
            room.MonsterLevel = mon.Level;
            room.MonsterMaxHP = mon.MaxHP;
        }
        return room;
    }

    /// <summary>
    /// An own result (type "hit"/"crit"/"miss"/"dodge") or own DoT tick (<paramref name="type"/> null) on a monster;
    /// <paramref name="source"/> is the result's actRef or the tick's attribution key.
    /// </summary>
    private void NoteBenchResultLocked(CapturedClassProfile cls, int monMapId, string source, string? type, long damage, DateTime now)
    {
        if (BenchRoomFor(cls, monMapId, out var key) is not { } room)
            return;
        _benchTick.Add(new BenchResult(room, monMapId, source, type, damage));
        switch (type)
        {
            case null:
                room.DotTicks++;
                room.DotDamageSum += damage;
                break;
            case "crit":
                room.Crits++;
                room.CritDamageSum += damage;
                break;
            case "hit":
                room.Hits++;
                room.HitDamageSum += damage;
                break;
            case "miss" or "m":
                room.Misses++;
                break;
            default:
                room.Dodges++;
                break;
        }

        // Same rule as the class's 10-s windows, restarted when the room or the class changes.
        var sameChain = key == _benchWindowKey && string.Equals(_benchWindowClass, cls.Name, StringComparison.OrdinalIgnoreCase) &&
                        now >= _benchWindowStart && now < _benchWindowStart + DamageWindow + DamageWindow;
        if (!sameChain)
            Start(now);
        else if (now >= _benchWindowStart + DamageWindow)
        {
            room.Fights.RecordWindow(_benchWindowDamage, _benchWindowResults);
            Start(_benchWindowStart + DamageWindow);
        }
        _benchWindowDamage += Math.Max(0, damage);
        _benchWindowResults++;

        void Start(DateTime at)
        {
            _benchWindowKey = key;
            _benchWindowClass = cls.Name;
            _benchWindowStart = at;
            _benchWindowDamage = _benchWindowResults = 0;
        }
    }

    /// <summary>
    /// One own use of <paramref name="actRef"/>: its results per number of different monsters it reached
    /// (<see cref="CapturedSkillUseStats.ByTargetCount"/>). <paramref name="results"/> are the use's own results in packet order.
    /// </summary>
    private static void RecordTargetCount(Func<int, CapturedTargetCountCell> cellFor, IReadOnlyList<(int MonMapId, string Type, int Hp)> results)
    {
        if (results.Count == 0)
            return;
        var cell = cellFor(results.Select(r => r.MonMapId).Distinct().Count());
        cell.Uses++;
        for (var i = 0; i < results.Count; i++)
        {
            var (_, type, hp) = results[i];
            if (IsAvoidedType(type))
            {
                cell.Avoided++;
            }
            else if (hp > 0 && type == "crit")
            {
                cell.Crits++;
                cell.CritDamageSum += hp;
            }
            else if (hp > 0)
            {
                cell.Hits++;
                cell.HitDamageSum += hp;
                if (i == 0)
                {
                    cell.FirstHits++;
                    cell.FirstHitDamageSum += hp;
                }
            }
        }
    }
}
