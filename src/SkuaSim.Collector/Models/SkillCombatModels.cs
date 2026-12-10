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

    [JsonIgnore]
    public bool IsEmpty => ByActRef.Count == 0 && DotTicks.Ticks == 0 && HotTicks.Ticks == 0;

    public CapturedSkillUseStats GetOrAdd(string actRef)
    {
        if (!ByActRef.TryGetValue(actRef, out var stats))
            ByActRef[actRef] = stats = new CapturedSkillUseStats();
        return stats;
    }

    /// <summary>Adds another set of buckets; per-hit samples are appended up to the cap when <paramref name="keepSamples"/>.</summary>
    public void Add(CapturedSkillCombat other, bool keepSamples)
    {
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
    }

    /// <summary>Gives null members of a loaded (older or hand-made) record their empty defaults.</summary>
    public void Normalize()
    {
        ByActRef = new Dictionary<string, CapturedSkillUseStats>(ByActRef ?? new(), StringComparer.Ordinal);
        foreach (var key in ByActRef.Where(p => p.Value == null).Select(p => p.Key).ToList())
            ByActRef.Remove(key);
        DotTicks ??= new CapturedTickStats();
        HotTicks ??= new CapturedTickStats();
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
