using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Models;

/// <summary>
/// Collector 1.9 (schema 7) helpers for bounded counters. Every map here has a key cap; a key past the cap is counted in
/// an overflow field instead, so a long session or a hand-edited file cannot grow gamedata.json without bound.
/// </summary>
internal static class BoundedCounts
{
    public static void Add<TKey>(IDictionary<TKey, long> map, TKey key, long count, int cap, ref long overflow) where TKey : notnull
    {
        if (map.TryGetValue(key, out var n))
            map[key] = n + count;
        else if (map.Count < cap)
            map[key] = count;
        else
            overflow += count;
    }

    public static void AddAll<TKey>(IDictionary<TKey, long> map, IDictionary<TKey, long>? more, int cap, ref long overflow) where TKey : notnull
    {
        if (more == null)
            return;
        foreach (var (key, count) in more)
            Add(map, key, count, cap, ref overflow);
    }

    /// <summary>Adds to <paramref name="key"/>; false when the map is full and the key is new (nothing is added).</summary>
    public static bool Add<TKey>(Dictionary<TKey, long> map, TKey key, long count, int cap) where TKey : notnull
    {
        long overflow = 0;
        Add(map, key, count, cap, ref overflow);
        return overflow == 0;
    }

    /// <summary>Adds every count of <paramref name="more"/>; returns the total left out because the map was full.</summary>
    public static long Merge<TKey>(Dictionary<TKey, long> map, Dictionary<TKey, long>? more, int cap) where TKey : notnull
    {
        long overflow = 0;
        AddAll(map, more, cap, ref overflow);
        return overflow;
    }
}

/// <summary>
/// AQW class categories (<c>updateClass.sClassCat</c>, real samples M1, M2, M3, C1, C2, C3 in packet_schemas.json
/// "updateClass_sample") and the innate stat ratios of the client's <c>classCatMap</c> (Game4000r9.swf, Game.as:5104-5111,
/// order STR, END, DEX, INT, WIS, LCK; docs/research/2026-12-11/r1_skeletron.md). Innate stats ("_STR"… in "stu") are
/// <c>round(ratio × P(L))</c> with <c>P(L) = round(15 + (L − 1)/99 × 747)</c>; they depend only on class category and level,
/// so a snapshot whose innate stats fit another category was written under the wrong class (research: AP/SP exact in
/// 3,644 of 3,658 category-checked snapshots; 124 rows in 27 classes carried another category's innate stats).
/// </summary>
public static class ClassCategories
{
    private static readonly Dictionary<string, double[]> Ratios = new(StringComparer.Ordinal)
    {
        ["M1"] = new[] { 0.27, 0.30, 0.22, 0.05, 0.10, 0.06 },
        ["M2"] = new[] { 0.20, 0.22, 0.33, 0.05, 0.10, 0.10 },
        ["M3"] = new[] { 0.24, 0.20, 0.20, 0.24, 0.07, 0.05 },
        ["M4"] = new[] { 0.30, 0.18, 0.30, 0.02, 0.06, 0.14 },
        ["C1"] = new[] { 0.06, 0.20, 0.11, 0.33, 0.15, 0.15 },
        ["C2"] = new[] { 0.08, 0.27, 0.10, 0.30, 0.10, 0.15 },
        ["C3"] = new[] { 0.06, 0.23, 0.05, 0.28, 0.28, 0.10 },
        ["S1"] = new[] { 0.22, 0.18, 0.21, 0.08, 0.08, 0.23 }
    };

    /// <summary>Innate stat keys in ratio order, as sent in "stu" without the "_".</summary>
    public static readonly string[] InnateKeys = { "STR", "END", "DEX", "INT", "WIS", "LCK" };

    public static IEnumerable<string> All => Ratios.Keys;

    /// <summary>True for a known category code (the server's sClassCat), e.g. "M2".</summary>
    public static bool IsKnown(string? code) => code != null && Ratios.ContainsKey(code);

    /// <summary>Innate stat pool of a level (client getInnateStats, statsExponent 1).</summary>
    public static int Pool(int level) => AsRound(15 + (Math.Clamp(level, 1, 100) - 1) / 99.0 * 747);

    /// <summary>The innate stats of a category at a level, in <see cref="InnateKeys"/> order.</summary>
    public static int[] Innate(string category, int level)
    {
        var pool = Pool(level);
        return Ratios[category].Select(r => AsRound(r * pool)).ToArray();
    }

    /// <summary>
    /// The categories whose innate stats equal <paramref name="baseStats"/> (keys without "_") at <paramref name="level"/>;
    /// empty when a key is missing or none fits.
    /// </summary>
    public static List<string> Matching(IReadOnlyDictionary<string, int>? baseStats, int level)
    {
        var result = new List<string>();
        if (baseStats == null || level <= 0 || InnateKeys.Any(k => !baseStats.ContainsKey(k)))
            return result;
        foreach (var cat in Ratios.Keys)
        {
            var innate = Innate(cat, level);
            var all = true;
            for (var i = 0; i < InnateKeys.Length && all; i++)
                all = baseStats[InnateKeys[i]] == innate[i];
            if (all)
                result.Add(cat);
        }
        return result;
    }

    /// <summary>
    /// True when the innate stats prove the snapshot belongs to another category: they fit at least one category and not
    /// <paramref name="category"/>. Unknown category or incomplete innate stats prove nothing (false).
    /// </summary>
    public static bool Contradicts(string? category, IReadOnlyDictionary<string, int>? baseStats, int level)
    {
        if (!IsKnown(category))
            return false;
        var fits = Matching(baseStats, level);
        return fits.Count > 0 && !fits.Contains(category!);
    }

    // AS3 Math.round: half up.
    private static int AsRound(double v) => (int)Math.Floor(v + 0.5);
}

/// <summary>v7: the group-drop split keys (<see cref="CapturedMonster.CreditedKillsByClients"/>, <see cref="CapturedDropStat.GroupReceipt"/>).</summary>
public static class GroupDropSplit
{
    public const int MaxClients = 20;
    public const int MaxReceiptKeys = 64;

    public static string ClientsKey(int clients) => Math.Clamp(clients, 1, MaxClients).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static string ReceiptKey(int clients, int receivers, int eligible) =>
        $"{Math.Clamp(clients, 1, MaxClients)}:{Math.Clamp(receivers, 0, MaxClients)}:{Math.Clamp(eligible, 0, MaxClients)}";

    public static Dictionary<string, long> Count(Dictionary<string, long>? map, string key, long count = 1, int cap = MaxReceiptKeys)
    {
        map ??= new Dictionary<string, long>(StringComparer.Ordinal);
        long overflow = 0;
        BoundedCounts.Add(map, key, count, cap, ref overflow);
        if (overflow > 0)
            map["other"] = map.GetValueOrDefault("other") + overflow;
        return map;
    }

    public static Dictionary<string, long>? Merge(Dictionary<string, long>? dst, Dictionary<string, long>? src, int cap = MaxReceiptKeys)
    {
        if (src == null)
            return dst;
        foreach (var (key, count) in src)
            dst = Count(dst, key, count, cap);
        return dst;
    }
}

/// <summary>Results that can crit and the crits among them (one cell of a crit split).</summary>
public sealed class CapturedCritCell
{
    public long Results { get; set; }
    public long Crits { get; set; }

    public void Add(CapturedCritCell o)
    {
        Results += o.Results;
        Crits += o.Crits;
    }
}

/// <summary>
/// 1.9 (C3): own fights and own damage per 10 s of a class (aggregate) or of a level/rank/gear profile.
/// <para>
/// A fight is one monster (MonMapID) from the first own result on it (own <c>sarsa</c> result or own DoT tick, landed or
/// avoided) to its death (<c>ct.m.&lt;id&gt;.intHP</c> 0 or Skua's monster-killed event); its time and the own damage dealt to it
/// are recorded, with the monster's <c>intHPMax</c> (moveToArea monBranch) when known: own damage / HP max is the own share
/// of the kill (1 when solo). A fight is abandoned (not timed) on a map change, a class change, or 60 s without an own result.
/// </para>
/// <para>
/// Damage per 10 s: own damage to monsters in consecutive 10-s windows that start at an own result; a window is recorded
/// when a later own result closes it; a gap of a whole empty window ends the chain (idle), so idle time is never a window.
/// </para>
/// </summary>
public sealed class CapturedFightStats
{
    public const int MaxHistogramKeys = 128;

    public long Fights { get; set; }
    public long DurationMsSum { get; set; }

    /// <summary>Fight time: key = lower edge in ms (250 ms bins under 10 s, 1 s bins under 60 s, 10 s bins above).</summary>
    public SortedDictionary<int, long> DurationHistogram { get; set; } = new();

    public long DurationHistogramOverflow { get; set; }

    public long OwnDamageSum { get; set; }

    /// <summary>Fights whose monster HP max was known, the sum of those maxima and the own damage dealt in them.</summary>
    public long HpMaxKnown { get; set; }

    public long HpMaxSum { get; set; }
    public long OwnDamageOnKnownHpMax { get; set; }

    /// <summary>Fights left without a death (map change, class change, 60 s without an own result).</summary>
    public long Abandoned { get; set; }

    public long Windows { get; set; }
    public long WindowDamageSum { get; set; }
    public long WindowResults { get; set; }

    /// <summary>Own damage of a 10-s window: key = the damage rounded down to two significant digits.</summary>
    public SortedDictionary<int, long> WindowDamageHistogram { get; set; } = new();

    public long WindowDamageHistogramOverflow { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Fights == 0 && Abandoned == 0 && Windows == 0;

    public static int DurationBin(long ms)
    {
        ms = Math.Max(0, ms);
        if (ms < 10_000) return (int)(ms / 250 * 250);
        if (ms < 60_000) return (int)(ms / 1000 * 1000);
        return (int)Math.Min(ms / 10_000 * 10_000, int.MaxValue);
    }

    public static int DamageBin(long damage)
    {
        if (damage < 100)
            return (int)Math.Max(0, damage);
        var scale = 1L;
        while (damage / scale >= 100)
            scale *= 10;
        return (int)Math.Min(damage / scale * scale, int.MaxValue);
    }

    public void RecordFight(long ms, long ownDamage, int hpMax)
    {
        Fights++;
        DurationMsSum += Math.Max(0, ms);
        var overflow = DurationHistogramOverflow;
        BoundedCounts.Add(DurationHistogram, DurationBin(ms), 1, MaxHistogramKeys, ref overflow);
        DurationHistogramOverflow = overflow;
        OwnDamageSum += ownDamage;
        if (hpMax > 0)
        {
            HpMaxKnown++;
            HpMaxSum += hpMax;
            OwnDamageOnKnownHpMax += ownDamage;
        }
    }

    public void RecordWindow(long damage, long results)
    {
        Windows++;
        WindowDamageSum += damage;
        WindowResults += results;
        var overflow = WindowDamageHistogramOverflow;
        BoundedCounts.Add(WindowDamageHistogram, DamageBin(damage), 1, MaxHistogramKeys, ref overflow);
        WindowDamageHistogramOverflow = overflow;
    }

    public void Add(CapturedFightStats o)
    {
        Fights += o.Fights;
        DurationMsSum += o.DurationMsSum;
        var overflow = DurationHistogramOverflow + o.DurationHistogramOverflow;
        BoundedCounts.AddAll(DurationHistogram ??= new(), o.DurationHistogram, MaxHistogramKeys, ref overflow);
        DurationHistogramOverflow = overflow;
        OwnDamageSum += o.OwnDamageSum;
        HpMaxKnown += o.HpMaxKnown;
        HpMaxSum += o.HpMaxSum;
        OwnDamageOnKnownHpMax += o.OwnDamageOnKnownHpMax;
        Abandoned += o.Abandoned;
        Windows += o.Windows;
        WindowDamageSum += o.WindowDamageSum;
        WindowResults += o.WindowResults;
        overflow = WindowDamageHistogramOverflow + o.WindowDamageHistogramOverflow;
        BoundedCounts.AddAll(WindowDamageHistogram ??= new(), o.WindowDamageHistogram, MaxHistogramKeys, ref overflow);
        WindowDamageHistogramOverflow = overflow;
    }
}

/// <summary>
/// 1.9 (C2): one own aura (an aura on the player) per name and caster kind, from <c>aura+</c>/<c>aura++</c>/<c>aura+p</c>
/// (applied, with <c>dur</c> in seconds and <c>casterId</c>/<c>casterType</c>) to <c>aura-</c>, <c>clearAuras</c> or the end
/// of its sent duration. Real samples: packet_schemas.json "ct_aura_player", "proto_aura-", "proto_clearAuras". The caster is
/// only a kind (<see cref="AuraCasterKinds"/>), never a player ID or name.
/// </summary>
public sealed class CapturedOwnAuraStat
{
    public long Applied { get; set; }

    /// <summary>Applications that ended (removal, clear or sent duration) and the time they were active, summed.</summary>
    public long Ended { get; set; }

    public long ActiveMsSum { get; set; }

    /// <summary>The largest <c>dur</c> (seconds) sent with an application.</summary>
    public double MaxDurationSent { get; set; }

    public int MaxStacks { get; set; }

    public void Add(CapturedOwnAuraStat o)
    {
        Applied += o.Applied;
        Ended += o.Ended;
        ActiveMsSum += o.ActiveMsSum;
        MaxDurationSent = Math.Max(MaxDurationSent, o.MaxDurationSent);
        MaxStacks = Math.Max(MaxStacks, o.MaxStacks);
    }
}

/// <summary>Caster kinds of own auras and of the aura signatures (no IDs, no names).</summary>
public static class AuraCasterKinds
{
    public const string Self = "self";
    public const string Ally = "ally";
    public const string Monster = "monster";
    public const string Unknown = "unknown";
}

/// <summary>
/// 1.9: keys of the own-aura splits. A signature is the sorted list of own auras active at the moment ("name@kind", with
/// "×stacks" when the server sent more than one stack), joined with " + "; <see cref="None"/> when no own aura is active.
/// </summary>
public static class OwnAuraSignatures
{
    public const string None = "-";
    public const string Other = "other";

    /// <summary>Distinct signatures kept per split; more go to <see cref="Other"/>.</summary>
    public const int MaxSignatures = 48;

    /// <summary>Auras named in one signature; a longer set is cut (the count of the rest is appended).</summary>
    public const int MaxAurasPerSignature = 12;

    public static string KeyFor<TValue>(IDictionary<string, TValue> map, string signature) =>
        map.ContainsKey(signature) || map.Count < MaxSignatures ? signature : Other;
}

/// <summary>1.9: DoT tick attribution keys besides the aura name.</summary>
public static class DotAttribution
{
    /// <summary>Two or more own auras were active on the target: the tick cannot be attributed.</summary>
    public const string Ambiguous = "ambiguous";

    /// <summary>No own aura was known on the target (applied before the collector saw it, or not tracked).</summary>
    public const string NoAura = "none";

    public const int MaxKeys = 32;
}

/// <summary>Writes a list of int tuples as one JSON line (one tuple per line would bloat gamedata.json).</summary>
public sealed class CompactTupleListConverter : JsonConverter<List<int[]>?>
{
    public override void WriteJson(JsonWriter writer, List<int[]>? value, JsonSerializer serializer)
    {
        if (value == null)
        {
            writer.WriteNull();
            return;
        }
        var parts = value.Where(t => t != null).Select(t =>
            "[" + string.Join(",", t.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]");
        writer.WriteRawValue("[" + string.Join(",", parts) + "]");
    }

    public override List<int[]>? ReadJson(JsonReader reader, Type objectType, List<int[]>? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
            return null;
        return JArray.Load(reader).OfType<JArray>().Select(a => a.Select(t => t.Value<int>()).ToArray()).ToList();
    }
}
