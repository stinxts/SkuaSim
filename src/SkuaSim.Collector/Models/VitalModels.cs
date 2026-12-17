using Newtonsoft.Json;

namespace SkuaSim.Collector.Models;

/// <summary>
/// PLAN §3.2 item 10 (additive, schema stays 7): the own player's HP per class split by what changed it, and the timeline
/// of the HP/MP values that arrive with no own cause, to settle whether a passive regeneration exists and how long its
/// period is (docs/research/2026-12-12_regen.md §4).
/// <para>
/// Sources (real samples in packet_schemas.json): the own entry of <c>ct.p</c> (<c>intHP</c>, <c>intMP</c>, <c>intState</c>;
/// "ct_player_hp_update", shape <c>cmd,p</c> = nothing but player values) and the own <c>uotls</c> ("proto_uotls_self"); the
/// causes come from <c>sarsa</c>/<c>sara</c>/<c>a</c> of the same packet, as for the mana series. HP max is the packet's
/// <c>intHPMax</c> when sent, else Skua's <c>Player.MaxHealth</c>. A count of players in the room is kept, never who.
/// </para>
/// </summary>
public sealed class CapturedVitals
{
    /// <summary>Own HP values read, and those with no usable previous value (first value, gap over
    /// <see cref="MaxIntervalMs"/>, after a death, map or class change).</summary>
    public long HpObservations { get; set; }

    public long HpUnpaired { get; set; }

    /// <summary>Longer than the mana series' 15 s, so a slow step in an idle wait is still measured; a map or class
    /// change ends the stretch anyway.</summary>
    public const long MaxIntervalMs = 60_000;

    /// <summary>Intervals that ended at the HP maximum (a gain may have been cut): counted here; since v10 also filed as
    /// censored in their cause bucket (<see cref="CapturedHpBucket.CensoredSamples"/>).</summary>
    public long HpEndedAtMax { get; set; }

    /// <summary>Most skills kept in <see cref="CastByActRef"/>.</summary>
    public const int MaxCastRefs = 12;

    /// <summary>
    /// v10 (G3): the HP intervals whose cause is <see cref="HpCauses.Cast"/> or <see cref="HpCauses.HealOwn"/> with exactly
    /// one own actRef in the packet, per actRef ("a1", "aa", "p3"): which skill heals (lifesteal) or costs HP. The same
    /// interval is also in <see cref="HpByCause"/> (unchanged), this only adds the skill.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public SortedDictionary<string, CapturedHpBucket>? CastByActRef { get; set; }

    public CapturedHpBucket? CastRefBucket(string actRef)
    {
        CastByActRef ??= new(StringComparer.Ordinal);
        if (CastByActRef.TryGetValue(actRef, out var bucket))
            return bucket;
        return CastByActRef.Count >= MaxCastRefs ? null : CastByActRef[actRef] = new CapturedHpBucket();
    }

    public int MaxHpSeen { get; set; }

    /// <summary>Own <c>restRequest</c> packets seen while the class was worn (sent by the client or by Skua's RestPackets).</summary>
    public long RestRequests { get; set; }

    /// <summary>HP intervals per cause (<see cref="HpCauses"/>), ordinal keys.</summary>
    public SortedDictionary<string, CapturedHpBucket> HpByCause { get; set; } = new(StringComparer.Ordinal);

    /// <summary>A quiet step counts as "rest" when an own <c>restRequest</c> went out at most this long before it.</summary>
    public const long RestWindowMs = 2000;

    /// <summary>
    /// Mana steps with no own cause ("quiet:*" intervals of the mana series, full pool left out) split by state and rest,
    /// key "combat|norest", "idle|rest"… The older <c>quiet:idle</c> mana bucket mixes both.
    /// </summary>
    public SortedDictionary<string, CapturedManaCell> QuietManaByRest { get; set; } = new(StringComparer.Ordinal);

    public const int MaxQuietManaKeys = 8;

    /// <summary>
    /// Time between two consecutive quiet gains of the same kind in one unbroken stretch, 500 ms bins up to a minute. Key
    /// "mp+3|combat|solo|norest" (HP steps: "hp|…", their size depends on the max HP). A gain delivered together with a
    /// cast or a hit is not a quiet gain, so a missed one shows as twice the period: read the lowest peak.
    /// </summary>
    public SortedDictionary<string, SortedDictionary<int, long>> StepGaps { get; set; } = new(StringComparer.Ordinal);

    public const int MaxStepGapKeys = 48;
    public const int StepGapBinMs = 500;
    public const long MaxStepGapMs = 60_000;

    /// <summary>Gains left out of <see cref="StepGaps"/> because the key cap was reached.</summary>
    public long StepGapOverflow { get; set; }

    /// <summary>
    /// The newest quiet packets with one player in the room, and with more or an unknown number, oldest first. One row per
    /// packet, columns <see cref="TimelineColumns"/>.
    /// </summary>
    [JsonConverter(typeof(CompactTupleListConverter))]
    public List<int[]> SoloTimeline { get; set; } = new();

    [JsonConverter(typeof(CompactTupleListConverter))]
    public List<int[]> GroupTimeline { get; set; } = new();

    public const int MaxSoloRows = 384;
    public const int MaxGroupRows = 96;

    /// <summary>
    /// Columns of a timeline row. <c>seg</c>: random number of the unbroken stretch (a new one after a map, class or login
    /// change); <c>t</c>: ms since the stretch began (no date or time of day is kept); <c>state</c>: own intState (2 combat,
    /// 1 out of combat); <c>dMp</c>/<c>dHp</c>: change since the previous own value, <c>sinceMp</c>/<c>sinceHp</c> ms earlier;
    /// <c>sinceCast</c>/<c>sinceHit</c>/<c>sinceAlly</c>/<c>sinceRest</c>: ms since the last own cast, monster attack on self
    /// (landed or avoided), other player's action on self, own restRequest. −1 = unknown or never; a change is 0 when
    /// the value or the interval before it is −1. <c>players</c>: Skua's count for the room (sampled, at most one save
    /// interval old).
    /// </summary>
    public static readonly string[] TimelineColumns =
    {
        "seg", "t", "state", "mp", "mpMax", "dMp", "sinceMp", "hp", "hpMax", "dHp", "sinceHp",
        "sinceCast", "sinceHit", "sinceAlly", "sinceRest", "players"
    };

    [JsonIgnore]
    public bool IsEmpty => HpObservations == 0 && RestRequests == 0 && HpByCause.Count == 0 && QuietManaByRest.Count == 0 &&
                           SoloTimeline.Count == 0 && GroupTimeline.Count == 0;

    public CapturedHpBucket HpBucket(string cause)
    {
        if (!HpByCause.ContainsKey(cause) && !HpCauses.IsKnown(cause))
            cause = HpCauses.Mixed;
        if (!HpByCause.TryGetValue(cause, out var bucket))
            HpByCause[cause] = bucket = new CapturedHpBucket();
        return bucket;
    }

    public void AddRow(int[] row, bool solo)
    {
        if (row.Length != TimelineColumns.Length)
            return;
        var (list, cap) = solo ? (SoloTimeline, MaxSoloRows) : (GroupTimeline, MaxGroupRows);
        list.Add(row);
        if (list.Count > cap)
            list.RemoveRange(0, list.Count - cap);
    }

    public CapturedManaCell? QuietManaCell(string key)
    {
        if (QuietManaByRest.TryGetValue(key, out var cell))
            return cell;
        return QuietManaByRest.Count >= MaxQuietManaKeys ? null : QuietManaByRest[key] = new CapturedManaCell();
    }

    public void RecordStepGap(string key, long ms, long count = 1)
    {
        if (ms < 0 || ms > MaxStepGapMs)
            return;
        if (!StepGaps.TryGetValue(key, out var bins))
        {
            if (StepGaps.Count >= MaxStepGapKeys)
            {
                StepGapOverflow += count;
                return;
            }
            StepGaps[key] = bins = new SortedDictionary<int, long>();
        }
        var bin = (int)(ms / StepGapBinMs * StepGapBinMs);
        bins[bin] = bins.GetValueOrDefault(bin) + count;
    }

    /// <summary>Adds another record; its timeline rows count as newer.</summary>
    public void Add(CapturedVitals o)
    {
        HpObservations += o.HpObservations;
        HpUnpaired += o.HpUnpaired;
        HpEndedAtMax += o.HpEndedAtMax;
        MaxHpSeen = Math.Max(MaxHpSeen, o.MaxHpSeen);
        RestRequests += o.RestRequests;
        foreach (var (actRef, bucket) in o.CastByActRef ?? new())
        {
            if (bucket != null)
                CastRefBucket(actRef)?.Add(bucket);
        }
        StepGapOverflow += o.StepGapOverflow;
        foreach (var (cause, bucket) in o.HpByCause ?? new())
        {
            if (bucket != null)
                HpBucket(cause).Add(bucket);
        }
        foreach (var (key, cell) in o.QuietManaByRest ?? new())
        {
            if (cell != null)
                QuietManaCell(key)?.Add(cell);
        }
        foreach (var (key, bins) in o.StepGaps ?? new())
        {
            foreach (var (bin, count) in bins ?? new())
                RecordStepGap(key, bin, count);
        }
        foreach (var row in o.SoloTimeline ?? new())
        {
            if (row != null)
                AddRow(row, solo: true);
        }
        foreach (var row in o.GroupTimeline ?? new())
        {
            if (row != null)
                AddRow(row, solo: false);
        }
    }

    /// <summary>A copy with null members replaced and every bound applied (for a loaded, possibly hand-edited record).</summary>
    public CapturedVitals Normalized()
    {
        var copy = new CapturedVitals();
        copy.Add(this);
        return copy;
    }
}

/// <summary>
/// Cause keys of <see cref="CapturedVitals.HpByCause"/>: what the packet with the new HP value holds for the own player.
/// Exactly one kind of action on self names the cause; two or more give <see cref="Mixed"/> (e.g. a hit and a HoT tick),
/// whose <see cref="CapturedHpBucket.Unexplained"/> still shows a change nothing in the packets accounts for.
/// </summary>
public static class HpCauses
{
    /// <summary>Monster attacks on self (landed or avoided).</summary>
    public const string Taken = "taken";

    /// <summary>Damage ticks on self (<c>typ</c> "d", hp &gt; 0).</summary>
    public const string Dot = "dot";

    /// <summary>The own skill's damage on self (hp &gt; 0 on self in an own <c>sarsa</c>).</summary>
    public const string SelfDamage = "selfdamage";

    /// <summary>A direct heal on self by an own cast.</summary>
    public const string HealOwn = "heal:own";

    /// <summary>A direct result of another player on self.</summary>
    public const string Ally = "ally";

    /// <summary>Heal ticks on self (<c>typ</c> "d", hp &lt; 0).</summary>
    public const string Hot = "hot";

    /// <summary>An own cast, or an own tick on another entity, with no HP result on self (a drain or a class rule such as "heals on crit" would show here).</summary>
    public const string Cast = "cast";

    /// <summary>Only aura changes from or on self.</summary>
    public const string Aura = "aura";

    public const string Uotls = "uotls";
    public const string Mixed = "mixed";

    /// <summary>Nothing for the own player but the values. "…:rest" = an own restRequest at most
    /// <see cref="CapturedVitals.RestWindowMs"/> earlier. A passive regeneration would be gains here.</summary>
    public const string QuietCombat = "quiet:combat";
    public const string QuietIdle = "quiet:idle";
    public const string QuietUnknown = "quiet:unknown";
    public const string RestSuffix = ":rest";

    private static readonly HashSet<string> All = new(StringComparer.Ordinal)
    {
        Taken, Dot, SelfDamage, HealOwn, Ally, Hot, Cast, Aura, Uotls, Mixed, QuietCombat, QuietIdle, QuietUnknown,
        QuietCombat + RestSuffix, QuietIdle + RestSuffix, QuietUnknown + RestSuffix
    };

    public static bool IsKnown(string cause) => All.Contains(cause);
}

/// <summary>Own HP intervals of one cause.</summary>
public sealed class CapturedHpBucket
{
    public const int MaxHistogramValues = 48;

    /// <summary>Bin width (‰ of the max HP) of <see cref="PermilleHistogram"/>.</summary>
    public const int PermilleStep = 5;

    public long Samples { get; set; }
    public long DeltaSum { get; set; }
    public long Gains { get; set; }
    public long GainSum { get; set; }
    public long Losses { get; set; }
    public long Unchanged { get; set; }
    public long ElapsedMs { get; set; }

    /// <summary>
    /// The part of the changes that the results seen since the previous value do not account for (change + damage − heals),
    /// summed, and the intervals where it was above / below 0. A regeneration under fire would be a positive rest.
    /// </summary>
    public long Unexplained { get; set; }

    public long UnexplainedGains { get; set; }
    public long UnexplainedLosses { get; set; }

    /// <summary>Exact changes (quiet causes only).</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public SortedDictionary<int, long>? Histogram { get; set; }

    public long HistogramOverflow { get; set; }

    /// <summary>
    /// v10: intervals of this cause that ended at the HP maximum, so a heal may have been cut by the cap
    /// (<see cref="CensoredDeltaSum"/> is a lower bound). Never in <see cref="Samples"/> or the sums above.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredSamples { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredDeltaSum { get; set; }
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredElapsedMs { get; set; }

    /// <summary>Heals the results explain (Σ of the packet's explained HP) in the censored intervals.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredExplained { get; set; }

    public void RecordCensored(int delta, long elapsedMs, long explained)
    {
        CensoredSamples++;
        CensoredDeltaSum += delta;
        CensoredElapsedMs += Math.Max(0, elapsedMs);
        CensoredExplained += explained;
    }

    /// <summary>The change in ‰ of the max HP, floored to <see cref="PermilleStep"/>, when the max is known.</summary>
    public SortedDictionary<int, long> PermilleHistogram { get; set; } = new();

    public long PermilleOverflow { get; set; }

    public void Record(int delta, long elapsedMs, long explained, int hpMax, bool exact)
    {
        Samples++;
        DeltaSum += delta;
        if (delta > 0)
        {
            Gains++;
            GainSum += delta;
        }
        else if (delta < 0)
        {
            Losses++;
        }
        else
        {
            Unchanged++;
        }
        ElapsedMs += Math.Max(0, elapsedMs);
        var rest = delta - explained;
        Unexplained += rest;
        if (rest > 0)
            UnexplainedGains++;
        else if (rest < 0)
            UnexplainedLosses++;
        if (exact)
        {
            var overflow = HistogramOverflow;
            BoundedCounts.Add(Histogram ??= new(), delta, 1, MaxHistogramValues, ref overflow);
            HistogramOverflow = overflow;
        }
        if (hpMax > 0)
        {
            var overflow = PermilleOverflow;
            BoundedCounts.Add(PermilleHistogram, PermilleBin(delta, hpMax), 1, MaxHistogramValues, ref overflow);
            PermilleOverflow = overflow;
        }
    }

    public static int PermilleBin(int delta, int hpMax) =>
        (int)Math.Clamp(Math.Floor(delta * 1000.0 / hpMax / PermilleStep) * PermilleStep, -1000, 1000);

    public void Add(CapturedHpBucket o)
    {
        Samples += o.Samples;
        DeltaSum += o.DeltaSum;
        Gains += o.Gains;
        GainSum += o.GainSum;
        Losses += o.Losses;
        Unchanged += o.Unchanged;
        ElapsedMs += o.ElapsedMs;
        Unexplained += o.Unexplained;
        UnexplainedGains += o.UnexplainedGains;
        UnexplainedLosses += o.UnexplainedLosses;
        CensoredSamples += o.CensoredSamples;
        CensoredDeltaSum += o.CensoredDeltaSum;
        CensoredElapsedMs += o.CensoredElapsedMs;
        CensoredExplained += o.CensoredExplained;
        var overflow = HistogramOverflow + o.HistogramOverflow;
        if (o.Histogram != null)
            BoundedCounts.AddAll(Histogram ??= new(), o.Histogram, MaxHistogramValues, ref overflow);
        HistogramOverflow = overflow;
        overflow = PermilleOverflow + o.PermilleOverflow;
        BoundedCounts.AddAll(PermilleHistogram ??= new(), o.PermilleHistogram, MaxHistogramValues, ref overflow);
        PermilleOverflow = overflow;
    }
}

/// <summary>
/// Own uses of one <c>actRef</c> that gave results on N different monsters (N = the key of
/// <see cref="CapturedSkillUseStats.ByTargetCount"/>): the damage per target when several are hit.
/// </summary>
public sealed class CapturedTargetCountCell
{
    public long Uses { get; set; }
    public long Hits { get; set; }
    public long HitDamageSum { get; set; }
    public long Crits { get; set; }
    public long CritDamageSum { get; set; }

    /// <summary>Results that missed or were dodged.</summary>
    public long Avoided { get; set; }

    /// <summary>Non-crit hits on the first monster listed in the packet, to compare with the other targets.</summary>
    public long FirstHits { get; set; }

    public long FirstHitDamageSum { get; set; }

    public void Add(CapturedTargetCountCell o)
    {
        Uses += o.Uses;
        Hits += o.Hits;
        HitDamageSum += o.HitDamageSum;
        Crits += o.Crits;
        CritDamageSum += o.CritDamageSum;
        Avoided += o.Avoided;
        FirstHits += o.FirstHits;
        FirstHitDamageSum += o.FirstHitDamageSum;
    }
}

/// <summary>
/// Own results in one room of a test map (<see cref="BenchMaps"/>), so the solo, farm and other-level rooms of the class
/// sampler stay apart (the other fight counters mix every monster). Key of <see cref="CapturedClassProfile.BenchRooms"/>:
/// "map|cell|MonID|w&lt;weaponItemId&gt;", e.g. "classhall|r4e|5139|w12345" (map lower-case; "w0" = weapon unknown), so the
/// sampler's tests with different weapons stay apart. Files from before 1.14.0 hold "cell|MonID" keys: they still load and
/// merge unchanged (the key is an opaque string; no schema change).
/// </summary>
public sealed class CapturedBenchRoom
{
    /// <summary>
    /// THE list of maps whose rooms are split per monster and weapon. Edit here only. "classhall" is the old test map
    /// (kept for data already collected, and the regen phase); the others are the class sampler's targets (tools/skua/SkuaSim_ClassSample.cs).
    /// </summary>
    public static readonly HashSet<string> BenchMaps = new(StringComparer.OrdinalIgnoreCase)
    {
        // Keep in step with the Targets table of tools\skua\SkuaSim_ClassSample.cs (Core test 29 checks it).
        "classhall", "swordhavenfalls", "icestormunder", "alteonbattle", "sepulchurebattle",
        "trygve", "towerofdoom10", "revenant",
    };

    /// <summary>
    /// The sampler uses ~8 rooms per class with one weapon; a class of the older versions has at most 22 (2026-12-16), so a few
    /// changes of weapon fit. A room is ~1 KB of JSON without the 1.15.0 fields.
    /// </summary>
    public const int MaxRooms = 128;

    public static string RoomKey(string map, string cell, int monsterId, int weaponItemId) =>
        $"{(map ?? string.Empty).ToLowerInvariant()}|{cell}|{monsterId}|w{Math.Max(0, weaponItemId)}";

    public string MonsterName { get; set; } = "";
    public int MonsterLevel { get; set; }
    public int MonsterMaxHP { get; set; }
    public long Hits { get; set; }
    public long HitDamageSum { get; set; }
    public long Crits { get; set; }
    public long CritDamageSum { get; set; }
    public long Misses { get; set; }
    public long Dodges { get; set; }
    public long DotTicks { get; set; }
    public long DotDamageSum { get; set; }

    /// <summary>Fights per monster and own damage per 10 s over all monsters of the room.</summary>
    public CapturedFightStats Fights { get; set; } = new();

    /// <summary>Keys of <see cref="ByActRef"/> (a class has at most 14 seen, weapon procs included) and of <see cref="DotByAura"/>.</summary>
    public const int MaxSkills = 24, MaxDots = 16;

    /// <summary>1.15.0: the results of the room per skill (additive, no schema change; null in older data).</summary>
    public Dictionary<string, CapturedBenchSkill>? ByActRef { get; set; }

    /// <summary>Uses and results left out because <see cref="ByActRef"/> was full.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long ByActRefDropped { get; set; }

    /// <summary>1.15.0: the own DoT ticks of the room per attribution key (additive; null in older data).</summary>
    public Dictionary<string, CapturedBenchDot>? DotByAura { get; set; }

    /// <summary>Ticks left out because <see cref="DotByAura"/> was full.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long DotByAuraDropped { get; set; }

    /// <summary>1.15.0: the ping of the uses that reached a monster here; null in older data.</summary>
    public CapturedPing? Ping { get; set; }

    /// <summary>The skill's record, or null when there is no place left (then <paramref name="events"/> are counted as dropped).</summary>
    public CapturedBenchSkill? SkillFor(string actRef, long events)
    {
        ByActRef ??= new(StringComparer.Ordinal);
        if (ByActRef.TryGetValue(actRef, out var skill))
            return skill;
        if (ByActRef.Count < MaxSkills)
            return ByActRef[actRef] = new CapturedBenchSkill();
        ByActRefDropped += events;
        return null;
    }

    /// <summary>The same for a DoT attribution key.</summary>
    public CapturedBenchDot? DotFor(string aura, long ticks)
    {
        DotByAura ??= new(StringComparer.Ordinal);
        if (DotByAura.TryGetValue(aura, out var dot))
            return dot;
        if (DotByAura.Count < MaxDots)
            return DotByAura[aura] = new CapturedBenchDot();
        DotByAuraDropped += ticks;
        return null;
    }

    public void Add(CapturedBenchRoom o)
    {
        if (!string.IsNullOrEmpty(o.MonsterName))
            MonsterName = o.MonsterName;
        if (o.MonsterLevel > 0)
            MonsterLevel = o.MonsterLevel;
        if (o.MonsterMaxHP > 0)
            MonsterMaxHP = o.MonsterMaxHP;
        Hits += o.Hits;
        HitDamageSum += o.HitDamageSum;
        Crits += o.Crits;
        CritDamageSum += o.CritDamageSum;
        Misses += o.Misses;
        Dodges += o.Dodges;
        DotTicks += o.DotTicks;
        DotDamageSum += o.DotDamageSum;
        if (o.Fights != null)
            (Fights ??= new()).Add(o.Fights);
        Ping = CapturedPing.Merge(Ping, o.Ping);
        foreach (var (actRef, skill) in o.ByActRef ?? new())
        {
            if (skill != null)
                SkillFor(actRef, skill.Events)?.Add(skill);
        }
        ByActRefDropped += o.ByActRefDropped;
        foreach (var (aura, dot) in o.DotByAura ?? new())
        {
            if (dot != null)
                DotFor(aura, dot.Ticks)?.Add(dot);
        }
        DotByAuraDropped += o.DotByAuraDropped;
    }

    /// <summary>Adds the rooms of <paramref name="src"/> to <paramref name="dst"/>, at most <see cref="MaxRooms"/> keys.</summary>
    public static Dictionary<string, CapturedBenchRoom> Merge(Dictionary<string, CapturedBenchRoom>? dst, Dictionary<string, CapturedBenchRoom>? src)
    {
        dst ??= new(StringComparer.Ordinal);
        foreach (var (key, room) in src ?? new())
        {
            if (room != null)
                For(dst, key)?.Add(room);
        }
        return dst;
    }

    public static CapturedBenchRoom? For(Dictionary<string, CapturedBenchRoom> rooms, string key)
    {
        if (rooms.TryGetValue(key, out var room))
            return room;
        return rooms.Count >= MaxRooms ? null : rooms[key] = new CapturedBenchRoom();
    }
}
