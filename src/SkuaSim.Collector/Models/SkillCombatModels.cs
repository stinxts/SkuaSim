using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Models;

/// <summary>
/// v6: one class's own combat results split per skill. Source: <c>ct.sarsa[]</c> entries cast by the player
/// (<c>cInf</c> = self), each carrying <c>a[]</c> results with <c>tInf</c>, <c>type</c> ("hit", "crit", "miss",
/// "dodge", "none"), <c>hp</c> (negative = heal) and <c>actRef</c> ("aa", "a1"…"a4" = the sAct skill <c>ref</c>,
/// "p&lt;id&gt;" = weapon proc); DoT/HoT ticks come from <c>ct.sara[].actionResult</c> with <c>typ</c> "d" and no
/// <c>actRef</c> (real samples: packet_schemas.json "ct_sarsa_sample", "ct_player_heal"). No player identifiers.
/// </summary>
public sealed class CapturedSkillCombat
{
    /// <summary>v8: holds data from before v8 recorded at level 100 (band 91-100), a level an injected "levelUp" could fake.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool LevelUnverified { get; set; }

    /// <summary>Bucket per <c>actRef</c> as sent (ordinal keys).</summary>
    public Dictionary<string, CapturedSkillUseStats> ByActRef { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The player's DoT ticks on monsters (<c>typ</c> "d", hp &gt; 0). Not attributed to a skill.</summary>
    public CapturedTickStats DotTicks { get; set; } = new();

    /// <summary>The player's HoT ticks on players (<c>typ</c> "d", hp &lt; 0, healed amount stored positive).</summary>
    public CapturedTickStats HotTicks { get; set; } = new();

    /// <summary>
    /// The equipped weapon these results were dealt with (profile buckets only; the bucket key ends with
    /// <c>|I&lt;ItemID&gt;</c>, see <see cref="ClassProfileKeys.SkillKey"/>). Null in the class aggregate.
    /// </summary>
    public CapturedWeaponContext? Weapon { get; set; }

    /// <summary>
    /// v7 (C2, class aggregate only): the own DoT ticks per own aura active on the ticked monster: the aura's name when it was
    /// the only own aura there, <see cref="DotAttribution.Ambiguous"/> with two or more, <see cref="DotAttribution.NoAura"/>
    /// with none known. Ticks carry no aura name (real samples "ct_dot_hot_tick"), so this is the only attribution possible.
    /// </summary>
    public Dictionary<string, CapturedTickStats>? DotTicksByAura { get; set; }

    /// <summary>v7 (C3): fight time per target and own damage per 10 s (<see cref="CapturedFightStats"/>).</summary>
    public CapturedFightStats? Fights { get; set; }

    /// <summary>1.15.0: the ping these uses were made with; null in older data.</summary>
    public CapturedPing? Ping { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Ping is null or { IsEmpty: true } && ByActRef.Count == 0 && DotTicks.Ticks == 0 && HotTicks.Ticks == 0 &&
                           (Fights == null || Fights.IsEmpty) && (DotTicksByAura == null || DotTicksByAura.Count == 0);

    public CapturedTickStats DotTicksFor(string key)
    {
        DotTicksByAura ??= new Dictionary<string, CapturedTickStats>(StringComparer.Ordinal);
        if (!DotTicksByAura.ContainsKey(key) && DotTicksByAura.Count >= DotAttribution.MaxKeys)
            key = OwnAuraSignatures.Other;
        if (!DotTicksByAura.TryGetValue(key, out var stats))
            DotTicksByAura[key] = stats = new CapturedTickStats();
        return stats;
    }

    public CapturedSkillUseStats GetOrAdd(string actRef)
    {
        if (!ByActRef.TryGetValue(actRef, out var stats))
            ByActRef[actRef] = stats = new CapturedSkillUseStats();
        return stats;
    }

    /// <summary>Adds another set of buckets; per-hit samples are appended up to the cap when <paramref name="keepSamples"/>.</summary>
    public void Add(CapturedSkillCombat other, bool keepSamples)
    {
        LevelUnverified |= other.LevelUnverified;
        if (other.ByActRef != null)
        {
            foreach (var (actRef, src) in other.ByActRef)
            {
                if (src != null)
                    GetOrAdd(actRef).Add(src, keepSamples);
            }
        }
        if (other.Weapon != null)
        {
            Weapon ??= new CapturedWeaponContext();
            Weapon.MergeFrom(other.Weapon);
        }
        if (other.DotTicks != null)
            DotTicks.Add(other.DotTicks, keepSamples);
        if (other.HotTicks != null)
            HotTicks.Add(other.HotTicks, keepSamples);
        if (other.DotTicksByAura != null)
        {
            foreach (var (key, src) in other.DotTicksByAura)
            {
                if (src != null)
                    DotTicksFor(key).Add(src, keepSamples: false);
            }
        }
        if (other.Fights != null)
            (Fights ??= new CapturedFightStats()).Add(other.Fights);
        Ping = CapturedPing.Merge(Ping, other.Ping);
    }

    /// <summary>Gives null members of a loaded (older or hand-made) record their empty defaults.</summary>
    public void Normalize()
    {
        ByActRef = new Dictionary<string, CapturedSkillUseStats>(ByActRef ?? new(), StringComparer.Ordinal);
        foreach (var key in ByActRef.Where(p => p.Value == null).Select(p => p.Key).ToList())
            ByActRef.Remove(key);
        DotTicks ??= new CapturedTickStats();
        HotTicks ??= new CapturedTickStats();
        // v7 maps go through the bounded adders, so a hand-edited file cannot grow them past their caps.
        foreach (var stats in ByActRef.Values)
            stats.NormalizeV7();
        if (DotTicksByAura != null)
        {
            var src = DotTicksByAura;
            DotTicksByAura = null;
            foreach (var (key, ticks) in src)
            {
                if (ticks != null)
                    DotTicksFor(key).Add(ticks, keepSamples: false);
            }
        }
        if (Fights != null)
        {
            var copy = new CapturedFightStats();
            copy.Add(Fights);
            Fights = copy;
        }
    }
}

/// <summary>v6: results of one <c>actRef</c>. A use is one <c>sarsa</c> entry (one cast); each target is one result.</summary>
public sealed class CapturedSkillUseStats
{
    /// <summary>Per-hit samples kept per kind in a profile bucket (first come; enough to read a range's min/max).</summary>
    public const int MaxSamplesPerKind = 64;

    /// <summary>Gaps longer than this between two uses are idle time, not a rotation interval, and are not recorded.</summary>
    public const long IdleGapMs = 120_000;

    public long Uses { get; set; }
    public long Results { get; set; }
    public long Hits { get; set; }
    public long Crits { get; set; }
    /// <summary>Results with <c>type</c> "miss".</summary>
    public long Misses { get; set; }
    /// <summary>Results with <c>type</c> "dodge".</summary>
    public long Dodges { get; set; }
    /// <summary>Results with no damage or heal (<c>type</c> "none", hp 0), e.g. a buff.</summary>
    public long NoEffect { get; set; }
    public long HitDamageSum { get; set; }
    public long CritDamageSum { get; set; }
    public long MaxDamage { get; set; }
    /// <summary>Damage results on a player target (a skill that costs the caster HP, or PvP); not in the damage sums.</summary>
    public long DamageToPlayers { get; set; }
    public long DamageToPlayersSum { get; set; }
    public long HealHits { get; set; }
    public long HealCrits { get; set; }
    public long HealSum { get; set; }
    public long MaxHeal { get; set; }

    /// <summary>Time between two uses of this actRef on the collector's clock (gaps over <see cref="IdleGapMs"/> skipped).</summary>
    public long IntervalSamples { get; set; }
    public long IntervalSumMs { get; set; }
    public long MinIntervalMs { get; set; }
    public long MaxIntervalMs { get; set; }

    /// <summary>Damage of non-crit hits, in arrival order (profile buckets only; null in the class aggregate).</summary>
    [JsonConverter(typeof(CompactIntListConverter))]
    public List<int>? HitSamples { get; set; }

    /// <summary>Damage of crits, in arrival order (profile buckets only).</summary>
    [JsonConverter(typeof(CompactIntListConverter))]
    public List<int>? CritSamples { get; set; }

    /// <summary>Healed amount (positive) of heal results, crit or not, in arrival order (profile buckets only).</summary>
    [JsonConverter(typeof(CompactIntListConverter))]
    public List<int>? HealSamples { get; set; }

    // ---- v7 (class aggregate only; null in profile buckets and older files) ----

    /// <summary>Crit cells: key = the own <c>$tcr</c> at the result, in % floored to 5 and clamped to 0…300.</summary>
    public const int CritChanceStepPercent = 5;

    public const int MaxCritChanceCells = 64;

    /// <summary>
    /// v7: landed damage results on monsters (hit or crit) split by the own crit chance (<c>stu.sta.$tcr</c>, merged state)
    /// when the result arrived. Forced results (sAct <c>forceResult</c>) are counted too; filter them by the skill.
    /// </summary>
    public SortedDictionary<int, CapturedCritCell>? CritByChance { get; set; }

    /// <summary>v7: the same results while no <c>$tcr</c> had been sent since login.</summary>
    public long CritChanceUnknown { get; set; }

    /// <summary>v7 (C2): the same results split by the own aura signature (<see cref="OwnAuraSignatures"/>).</summary>
    public Dictionary<string, CapturedCritCell>? CritByOwnAuras { get; set; }

    /// <summary>Interval split keys of <see cref="IntervalHistograms"/>.</summary>
    public static class IntervalSplits
    {
        /// <summary>Same target as the previous use and no <c>$tha</c> update in between.</summary>
        public const string Same = "same";

        /// <summary>The primary target (first result's <c>tInf</c>) changed since the previous use.</summary>
        public const string Target = "target";

        /// <summary>A <c>stu</c> carrying <c>$tha</c> (haste) arrived between the two uses.</summary>
        public const string Haste = "haste";

        public const string TargetAndHaste = "target+haste";

        public static readonly string[] All = { Same, Target, Haste, TargetAndHaste };

        public static string For(bool targetChanged, bool hasteChanged) => (targetChanged, hasteChanged) switch
        {
            (true, true) => TargetAndHaste,
            (true, false) => Target,
            (false, true) => Haste,
            _ => Same
        };
    }

    /// <summary>
    /// Uses with a result on a monster, by the number of different monsters reached (more than <see cref="MaxTargetCount"/>
    /// share the last key). Additive in schema 7; null in older files.
    /// </summary>
    public SortedDictionary<int, CapturedTargetCountCell>? ByTargetCount { get; set; }

    public const int MaxTargetCount = 16;

    public CapturedTargetCountCell TargetCountCell(int targets)
    {
        ByTargetCount ??= new SortedDictionary<int, CapturedTargetCountCell>();
        var key = Math.Clamp(targets, 1, MaxTargetCount);
        if (!ByTargetCount.TryGetValue(key, out var cell))
            ByTargetCount[key] = cell = new CapturedTargetCountCell();
        return cell;
    }

    public const int MaxIntervalBins = 200;

    /// <summary>
    /// v7: time between two uses (collector clock, gaps over <see cref="IdleGapMs"/> skipped) per <see cref="IntervalSplits"/>
    /// key; bin key = lower edge in ms (10 ms bins under 3 s, 50 ms under 15 s, 500 ms above). The minimum alone hid
    /// whether short auto attack gaps come from target changes (the client fires at once on a new target) or haste updates.
    /// </summary>
    public Dictionary<string, SortedDictionary<int, long>>? IntervalHistograms { get; set; }

    public long IntervalHistogramOverflow { get; set; }

    public static int IntervalBin(long ms)
    {
        ms = Math.Max(0, ms);
        if (ms < 3000) return (int)(ms / 10 * 10);
        if (ms < 15_000) return (int)(ms / 50 * 50);
        return (int)(ms / 500 * 500);
    }

    public void RecordCrit(bool crit, double? critChance, string auraSignature)
    {
        if (critChance is { } chance && double.IsFinite(chance))
        {
            CritByChance ??= new SortedDictionary<int, CapturedCritCell>();
            var cell = (int)Math.Clamp(Math.Floor(chance * 100 / CritChanceStepPercent) * CritChanceStepPercent, 0, 300);
            if (!CritByChance.ContainsKey(cell) && CritByChance.Count >= MaxCritChanceCells)
                cell = CritByChance.Keys.Last();
            if (!CritByChance.TryGetValue(cell, out var c))
                CritByChance[cell] = c = new CapturedCritCell();
            c.Results++;
            if (crit) c.Crits++;
        }
        else
        {
            CritChanceUnknown++;
        }
        CritByOwnAuras ??= new Dictionary<string, CapturedCritCell>(StringComparer.Ordinal);
        var key = OwnAuraSignatures.KeyFor(CritByOwnAuras, auraSignature);
        if (!CritByOwnAuras.TryGetValue(key, out var a))
            CritByOwnAuras[key] = a = new CapturedCritCell();
        a.Results++;
        if (crit) a.Crits++;
    }

    public void RecordIntervalSplit(string split, long ms)
    {
        if (ms < 0 || ms > IdleGapMs)
            return;
        IntervalHistograms ??= new Dictionary<string, SortedDictionary<int, long>>(StringComparer.Ordinal);
        if (!IntervalHistograms.TryGetValue(split, out var histogram))
            IntervalHistograms[split] = histogram = new SortedDictionary<int, long>();
        var overflow = IntervalHistogramOverflow;
        BoundedCounts.Add(histogram, IntervalBin(ms), 1, MaxIntervalBins, ref overflow);
        IntervalHistogramOverflow = overflow;
    }

    private void AddV7(CapturedSkillUseStats o)
    {
        if (o.CritByChance != null)
        {
            CritByChance ??= new SortedDictionary<int, CapturedCritCell>();
            foreach (var (cell, src) in o.CritByChance)
            {
                if (src == null)
                    continue;
                var key = CritByChance.ContainsKey(cell) || CritByChance.Count < MaxCritChanceCells ? cell : CritByChance.Keys.Last();
                if (!CritByChance.TryGetValue(key, out var dst))
                    CritByChance[key] = dst = new CapturedCritCell();
                dst.Add(src);
            }
        }
        CritChanceUnknown += o.CritChanceUnknown;
        if (o.CritByOwnAuras != null)
        {
            CritByOwnAuras ??= new Dictionary<string, CapturedCritCell>(StringComparer.Ordinal);
            foreach (var (sig, src) in o.CritByOwnAuras)
            {
                if (src == null)
                    continue;
                var key = OwnAuraSignatures.KeyFor(CritByOwnAuras, sig);
                if (!CritByOwnAuras.TryGetValue(key, out var dst))
                    CritByOwnAuras[key] = dst = new CapturedCritCell();
                dst.Add(src);
            }
        }
        foreach (var (targets, cell) in o.ByTargetCount ?? new())
        {
            if (cell != null)
                TargetCountCell(targets).Add(cell);
        }
        var overflow = IntervalHistogramOverflow + o.IntervalHistogramOverflow;
        if (o.IntervalHistograms != null)
        {
            IntervalHistograms ??= new Dictionary<string, SortedDictionary<int, long>>(StringComparer.Ordinal);
            foreach (var (split, src) in o.IntervalHistograms)
            {
                if (src == null || string.IsNullOrEmpty(split))
                    continue;
                if (!IntervalHistograms.TryGetValue(split, out var dst))
                {
                    if (IntervalHistograms.Count >= 8)
                    {
                        overflow += src.Values.Sum();
                        continue;
                    }
                    IntervalHistograms[split] = dst = new SortedDictionary<int, long>();
                }
                foreach (var (bin, count) in src)
                    BoundedCounts.Add(dst, IntervalBin(bin), count, MaxIntervalBins, ref overflow);
            }
        }
        IntervalHistogramOverflow = overflow;
    }

    /// <summary>Re-bounds the v7 maps of a loaded record (they pass through the same adders).</summary>
    internal void NormalizeV7()
    {
        if (CritByChance == null && CritByOwnAuras == null && IntervalHistograms == null && ByTargetCount == null)
            return;
        var copy = new CapturedSkillUseStats();
        copy.AddV7(this);
        CritByChance = copy.CritByChance;
        CritByOwnAuras = copy.CritByOwnAuras;
        IntervalHistograms = copy.IntervalHistograms;
        ByTargetCount = copy.ByTargetCount;
        IntervalHistogramOverflow = copy.IntervalHistogramOverflow;
        CritChanceUnknown = copy.CritChanceUnknown;
    }

    [JsonIgnore]
    public long DamageSum => HitDamageSum + CritDamageSum;

    public void RecordInterval(long ms)
    {
        if (ms < 0 || ms > IdleGapMs)
            return;
        MinIntervalMs = IntervalSamples == 0 ? ms : Math.Min(MinIntervalMs, ms);
        MaxIntervalMs = Math.Max(MaxIntervalMs, ms);
        IntervalSamples++;
        IntervalSumMs += ms;
    }

    public void Add(CapturedSkillUseStats o, bool keepSamples)
    {
        Uses += o.Uses;
        Results += o.Results;
        Hits += o.Hits;
        Crits += o.Crits;
        Misses += o.Misses;
        Dodges += o.Dodges;
        NoEffect += o.NoEffect;
        HitDamageSum += o.HitDamageSum;
        CritDamageSum += o.CritDamageSum;
        MaxDamage = Math.Max(MaxDamage, o.MaxDamage);
        DamageToPlayers += o.DamageToPlayers;
        DamageToPlayersSum += o.DamageToPlayersSum;
        HealHits += o.HealHits;
        HealCrits += o.HealCrits;
        HealSum += o.HealSum;
        MaxHeal = Math.Max(MaxHeal, o.MaxHeal);
        if (o.IntervalSamples > 0)
        {
            MinIntervalMs = IntervalSamples == 0 ? o.MinIntervalMs : Math.Min(MinIntervalMs, o.MinIntervalMs);
            MaxIntervalMs = Math.Max(MaxIntervalMs, o.MaxIntervalMs);
            IntervalSamples += o.IntervalSamples;
            IntervalSumMs += o.IntervalSumMs;
        }
        AddV7(o);
        if (keepSamples)
        {
            HitSamples = SampleList.Append(HitSamples, o.HitSamples, MaxSamplesPerKind);
            CritSamples = SampleList.Append(CritSamples, o.CritSamples, MaxSamplesPerKind);
            HealSamples = SampleList.Append(HealSamples, o.HealSamples, MaxSamplesPerKind);
        }
    }
}

/// <summary>v6: DoT or HoT ticks of the class (amounts positive). Ticks carry no actRef or aura name.</summary>
public sealed class CapturedTickStats
{
    public long Ticks { get; set; }
    public long Sum { get; set; }
    public long Max { get; set; }

    /// <summary>Tick amounts in arrival order (profile buckets only; null in the class aggregate).</summary>
    [JsonConverter(typeof(CompactIntListConverter))]
    public List<int>? Samples { get; set; }

    public void Record(int amount, bool keepSample)
    {
        Ticks++;
        Sum += amount;
        Max = Math.Max(Max, amount);
        if (keepSample)
            Samples = SampleList.Add(Samples, amount, CapturedSkillUseStats.MaxSamplesPerKind);
    }

    public void Add(CapturedTickStats o, bool keepSamples)
    {
        Ticks += o.Ticks;
        Sum += o.Sum;
        Max = Math.Max(Max, o.Max);
        if (keepSamples)
            Samples = SampleList.Append(Samples, o.Samples, CapturedSkillUseStats.MaxSamplesPerKind);
    }
}

/// <summary>
/// v6: the equipped weapon of a profile bucket. <c>ItemID</c> comes from the player's own "equipItem" (strES "Weapon")
/// or Skua's equipped item; the stats from item packets seen in the same session (dropItem, addItems, getQuests…),
/// or (1.7.1) the owned items read from world.myAvatar.items; null when none carried this item. The item catalog (<see cref="CapturedItem"/>)
/// holds the same stats across sessions for a later join by ItemID.
/// </summary>
public sealed class CapturedWeaponContext
{
    public int ItemID { get; set; }
    /// <summary><c>sType</c>, e.g. "Sword", "Polearm", "Staff".</summary>
    public string Type { get; set; } = "";
    /// <summary><c>iRng</c>.</summary>
    public int? Range { get; set; }
    /// <summary><c>iDPS</c>.</summary>
    public int? Dps { get; set; }
    /// <summary><c>iLvl</c> of the item packet.</summary>
    public int? Level { get; set; }
    /// <summary><c>iRty</c>.</summary>
    public int? Rarity { get; set; }

    public void MergeFrom(CapturedWeaponContext o)
    {
        if (o.ItemID > 0) ItemID = o.ItemID;
        if (!string.IsNullOrEmpty(o.Type)) Type = o.Type;
        Range = o.Range ?? Range;
        Dps = o.Dps ?? Dps;
        Level = o.Level ?? Level;
        Rarity = o.Rarity ?? Rarity;
    }
}

internal static class SampleList
{
    public static List<int>? Add(List<int>? list, int value, int cap)
    {
        list ??= new List<int>();
        if (list.Count < cap)
            list.Add(value);
        return list;
    }

    public static List<int>? Append(List<int>? list, List<int>? more, int cap)
    {
        if (more == null || more.Count == 0)
            return list;
        list ??= new List<int>();
        foreach (var v in more)
        {
            if (list.Count >= cap)
                break;
            list.Add(v);
        }
        return list;
    }
}

/// <summary>Writes an int list as one JSON line (gamedata.json is indented; one number per line would bloat it).</summary>
public sealed class CompactIntListConverter : JsonConverter<List<int>?>
{
    public override void WriteJson(JsonWriter writer, List<int>? value, JsonSerializer serializer)
    {
        if (value == null)
            writer.WriteNull();
        else
            writer.WriteRawValue("[" + string.Join(",", value.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]");
    }

    public override List<int>? ReadJson(JsonReader reader, Type objectType, List<int>? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
            return null;
        return JArray.Load(reader).Select(t => t.Value<int>()).ToList();
    }
}
