using Newtonsoft.Json;

namespace SkuaSim.Collector.Models;

/// <summary>
/// Collector 1.8.0 (additive, schema stays 6): the own player's mana series per class, split by what changed it. The
/// user decided (2026-12-10) that mana regeneration is class-specific and must be measured in game.
/// <para>
/// Source: the own entry of <c>ct.p</c> (<c>p.&lt;own name&gt;.intMP</c>, real samples in packet_schemas.json, e.g. shape
/// <c>ct|sandsea|cmd,p</c> = a tick with nothing but player values) and, when the server sends it for the own player,
/// <c>uotls</c> (<c>{cmd, unm, o:{intHP, intHPMax, intMP, intMPMax}}</c>, skeleton sample; 1.8.0 samples it in full as
/// <c>proto_uotls_self</c> to confirm). Each value closes an interval that starts at the previous value; the interval
/// goes to one cause bucket, chosen from the packet that carried the new value (see <see cref="ManaCauses"/>). The
/// intervals chain, so the sum of <see cref="CapturedManaBucket.ElapsedMs"/> over every bucket is the observed time and a
/// rate per second over several buckets stays correct. No player identifiers.
/// </para>
/// </summary>
public sealed class CapturedManaStats
{
    /// <summary>v8: holds data from before v8 recorded at level 100 (band 91-100), a level an injected "levelUp" could fake.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool LevelUnverified { get; set; }

    /// <summary>Distinct delta values kept per histogram (mana deltas are small integers); more go to the overflow count.</summary>
    public const int MaxHistogramValues = 64;

    /// <summary>An interval longer than this is not measured (login, loading, a gap in the packets).</summary>
    public const long MaxIntervalMs = 15_000;

    /// <summary>Own mana values read (every source).</summary>
    public long Observations { get; set; }

    /// <summary>Values with no usable previous value (first value, gap over <see cref="MaxIntervalMs"/>, after a reset).</summary>
    public long Unpaired { get; set; }

    /// <summary>
    /// Intervals that ended at the pool's maximum: a gain there may have been cut by the cap (and a full pool shows no
    /// regeneration), so they are counted here and left out of every bucket.
    /// </summary>
    public long EndedAtMax { get; set; }

    /// <summary>The largest <c>intMPMax</c> seen for the class (0 = never sent).</summary>
    public int MaxManaSeen { get; set; }

    /// <summary>Bucket per cause key (<see cref="ManaCauses"/>), ordinal keys.</summary>
    public Dictionary<string, CapturedManaBucket> ByCause { get; set; } = new(StringComparer.Ordinal);

    [JsonIgnore]
    public bool IsEmpty => Observations == 0 && ByCause.Count == 0;

    public CapturedManaBucket GetOrAdd(string cause)
    {
        if (!ByCause.TryGetValue(cause, out var bucket))
            ByCause[cause] = bucket = new CapturedManaBucket();
        return bucket;
    }

    public void Add(CapturedManaStats other)
    {
        LevelUnverified |= other.LevelUnverified;
        Observations += other.Observations;
        Unpaired += other.Unpaired;
        EndedAtMax += other.EndedAtMax;
        MaxManaSeen = Math.Max(MaxManaSeen, other.MaxManaSeen);
        if (other.ByCause != null)
        {
            foreach (var (cause, src) in other.ByCause)
            {
                if (src != null)
                    GetOrAdd(cause).Add(src);
            }
        }
    }

    /// <summary>Gives null members of a loaded (older or hand-made) record their empty defaults.</summary>
    public void Normalize()
    {
        ByCause = new Dictionary<string, CapturedManaBucket>(ByCause ?? new(), StringComparer.Ordinal);
        foreach (var key in ByCause.Where(p => p.Value == null).Select(p => p.Key).ToList())
            ByCause.Remove(key);
        foreach (var bucket in ByCause.Values)
        {
            bucket.Histogram = new SortedDictionary<int, long>(bucket.Histogram ?? new SortedDictionary<int, long>());
            bucket.Context?.Normalize();
            bucket.NormalizeV7();
        }
    }

    public CapturedManaStats Clone()
    {
        var copy = new CapturedManaStats();
        copy.Add(this);
        return copy;
    }
}

/// <summary>
/// Cause keys of <see cref="CapturedManaStats.ByCause"/>. A packet carrying the new value is classified by what it holds
/// for the own player only (other players' actions in the same packet are ignored):
/// <list type="bullet">
/// <item><c>cast:&lt;actRef&gt;</c>: own casts (<c>sarsa</c>, caster = self) of exactly one <c>actRef</c> ("aa" = auto
/// attack, "a1"…"a4" = skills, "p&lt;id&gt;" = weapon proc) and nothing else from the list below;
/// <see cref="CapturedManaBucket.Events"/> = that actRef's results (targets), <see cref="CapturedManaBucket.Avoided"/> =
/// those that missed or were dodged.</item>
/// <item><c>taken</c>: only monster attacks on self; Events = landed hits, Avoided = dodged/missed attacks.</item>
/// <item><c>ally</c>: only another player's result on self (heal, buff with a value).</item>
/// <item><c>tick</c>: only DoT/HoT ticks from or on self (<c>sara</c>, <c>typ</c> "d").</item>
/// <item><c>aura</c>: only aura changes from or on self (<c>a[]</c> aura commands), e.g. a passive or a buff ending.</item>
/// <item><c>quiet:combat</c> / <c>quiet:idle</c> / <c>quiet:unknown</c>: nothing of the above; split by the own
/// <c>intState</c> last sent (2 = in combat, 1 = out of combat, as in the captured <c>ct.p</c> samples).</item>
/// <item><c>uotls</c>: the value came in a <c>uotls</c> packet for self (its cause is not in that packet).</item>
/// <item><c>mixed</c>: more than one of the above (several actRefs, a cast and a hit taken…): counted, not attributed.</item>
/// </list>
/// </summary>
public static class ManaCauses
{
    public const string CastPrefix = "cast:";
    public const string Taken = "taken";
    public const string Ally = "ally";
    public const string Tick = "tick";
    public const string Aura = "aura";
    public const string QuietCombat = "quiet:combat";
    public const string QuietIdle = "quiet:idle";
    public const string QuietUnknown = "quiet:unknown";
    public const string Uotls = "uotls";
    public const string Mixed = "mixed";
}

/// <summary>Intervals of the own mana that ended in one cause. Since 1.8.1 <c>cast:*</c> and <c>taken</c> of the class
/// aggregate also carry a <see cref="CapturedManaContext"/>.</summary>
public sealed class CapturedManaBucket
{
    /// <summary>Intervals (pairs of consecutive values).</summary>
    public long Samples { get; set; }

    /// <summary>Sum of the mana change (new − previous), signed.</summary>
    public long DeltaSum { get; set; }

    public long Gains { get; set; }
    public long Losses { get; set; }
    public long Unchanged { get; set; }

    /// <summary>Time covered by the intervals on the collector's clock (ms).</summary>
    public long ElapsedMs { get; set; }

    /// <summary>Results counted for the cause (auto attack / skill results, landed hits taken); see <see cref="ManaCauses"/>.</summary>
    public long Events { get; set; }

    /// <summary>Results of the cause that missed or were dodged (own misses for a cast, dodged attacks for "taken").</summary>
    public long Avoided { get; set; }

    /// <summary>Crits among the results of a cast.</summary>
    public long Crits { get; set; }

    /// <summary>
    /// v10 (G1): intervals of this cause that ended at the pool maximum. The pool was full, so the gain may have been cut by
    /// the cap: <see cref="CensoredDeltaSum"/> is a lower bound of the real gain (max - previous), never added to
    /// <see cref="DeltaSum"/> / <see cref="Samples"/> / <see cref="Histogram"/>. A cost paid and refilled in one packet
    /// (CSH Reload, Bard, ShadowScythe General) shows only here.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredSamples { get; set; }

    /// <summary>Σ (max - previous) of the censored intervals (a lower bound, see <see cref="CensoredSamples"/>).</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredDeltaSum { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredElapsedMs { get; set; }
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredEvents { get; set; }
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredAvoided { get; set; }
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredCrits { get; set; }

    /// <summary>Censored deltas (bounded like <see cref="Histogram"/>); null until the first censored interval.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public SortedDictionary<int, long>? CensoredHistogram { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long CensoredHistogramOverflow { get; set; }

    /// <summary>
    /// v10 (G2): casts whose packet carried no own <c>intMP</c> (the server sends only changed fields: mana unchanged).
    /// Each is also counted in <see cref="Samples"/> / <see cref="Unchanged"/> / histogram 0 with no elapsed time.
    /// </summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long ImplicitUnchanged { get; set; }

    /// <summary>How often each delta value was seen (at most <see cref="CapturedManaStats.MaxHistogramValues"/> values).</summary>
    public SortedDictionary<int, long> Histogram { get; set; } = new();

    /// <summary>Intervals whose delta did not fit in the histogram.</summary>
    public long HistogramOverflow { get; set; }

    /// <summary>
    /// 1.8.1: what the HP-relative mana rule and Mana Consumption need, for <c>cast:*</c> and <c>taken</c> buckets of the
    /// class aggregate only (<see cref="CapturedManaContext"/>); null for every other bucket, in profiles and in older files.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public CapturedManaContext? Context { get; set; }

    public CapturedManaContext GetOrAddContext() => Context ??= new CapturedManaContext();

    /// <summary>
    /// v7 (C2, class aggregate only): the intervals of this cause split by the own aura signature active during the interval
    /// (<see cref="OwnAuraSignatures"/>), e.g. whether the "+2" step only appears with an ally's aura on the player.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, CapturedManaCell>? ByOwnAuras { get; set; }

    /// <summary>Raw HP-relative tuples kept per cause bucket (first come).</summary>
    public const int MaxHpRelTuples = 512;

    /// <summary>
    /// v7 (class aggregate only, <c>cast:*</c> intervals with exactly one result): raw
    /// <c>[damage, own HP max, crit (0/1), mana delta, $cmc × 1000 (−1 unknown), target HP max (0 unknown)]</c> tuples to fit
    /// the HP-relative mana formula, which the context grids (cells, not values) cannot. Bounded by <see cref="MaxHpRelTuples"/>.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    [JsonConverter(typeof(CompactTupleListConverter))]
    public List<int[]>? HpRelTuples { get; set; }

    public void RecordOwnAuras(string signature, int delta)
    {
        ByOwnAuras ??= new Dictionary<string, CapturedManaCell>(StringComparer.Ordinal);
        var key = OwnAuraSignatures.KeyFor(ByOwnAuras, signature);
        if (!ByOwnAuras.TryGetValue(key, out var cell))
            ByOwnAuras[key] = cell = new CapturedManaCell();
        cell.Record(delta, null);
    }

    public void RecordHpRelTuple(int[] tuple)
    {
        HpRelTuples ??= new List<int[]>();
        if (HpRelTuples.Count < MaxHpRelTuples)
            HpRelTuples.Add(tuple);
    }

    public void Record(int delta, long elapsedMs, long events, long avoided, long crits)
    {
        Samples++;
        DeltaSum += delta;
        if (delta > 0)
            Gains++;
        else if (delta < 0)
            Losses++;
        else
            Unchanged++;
        ElapsedMs += Math.Max(0, elapsedMs);
        Events += events;
        Avoided += avoided;
        Crits += crits;
        AddToHistogram(delta, 1);
    }

    /// <summary>A censored interval (ended at the pool maximum): see <see cref="CensoredSamples"/>.</summary>
    public void RecordCensored(int lowerBoundDelta, long elapsedMs, long events, long avoided, long crits)
    {
        CensoredSamples++;
        CensoredDeltaSum += lowerBoundDelta;
        CensoredElapsedMs += Math.Max(0, elapsedMs);
        CensoredEvents += events;
        CensoredAvoided += avoided;
        CensoredCrits += crits;
        var overflow = CensoredHistogramOverflow;
        BoundedCounts.Add(CensoredHistogram ??= new(), lowerBoundDelta, 1, CapturedManaStats.MaxHistogramValues, ref overflow);
        CensoredHistogramOverflow = overflow;
    }

    /// <summary>A cast with no own mana value in its packet (mana unchanged, G2).</summary>
    public void RecordImplicitUnchanged(long events, long avoided, long crits)
    {
        ImplicitUnchanged++;
        Record(0, 0, events, avoided, crits);
    }

    private void AddToHistogram(int delta, long count)
    {
        if (Histogram.TryGetValue(delta, out var n))
            Histogram[delta] = n + count;
        else if (Histogram.Count < CapturedManaStats.MaxHistogramValues)
            Histogram[delta] = count;
        else
            HistogramOverflow += count;
    }

    public void Add(CapturedManaBucket o)
    {
        Samples += o.Samples;
        DeltaSum += o.DeltaSum;
        Gains += o.Gains;
        Losses += o.Losses;
        Unchanged += o.Unchanged;
        ElapsedMs += o.ElapsedMs;
        Events += o.Events;
        Avoided += o.Avoided;
        Crits += o.Crits;
        HistogramOverflow += o.HistogramOverflow;
        CensoredSamples += o.CensoredSamples;
        CensoredDeltaSum += o.CensoredDeltaSum;
        CensoredElapsedMs += o.CensoredElapsedMs;
        CensoredEvents += o.CensoredEvents;
        CensoredAvoided += o.CensoredAvoided;
        CensoredCrits += o.CensoredCrits;
        ImplicitUnchanged += o.ImplicitUnchanged;
        var censoredOverflow = CensoredHistogramOverflow + o.CensoredHistogramOverflow;
        if (o.CensoredHistogram != null)
            BoundedCounts.AddAll(CensoredHistogram ??= new(), o.CensoredHistogram, CapturedManaStats.MaxHistogramValues, ref censoredOverflow);
        CensoredHistogramOverflow = censoredOverflow;
        if (o.Histogram != null)
        {
            foreach (var (delta, count) in o.Histogram)
                AddToHistogram(delta, count);
        }
        if (o.Context != null)
            GetOrAddContext().Add(o.Context);
        if (o.ByOwnAuras != null)
        {
            ByOwnAuras ??= new Dictionary<string, CapturedManaCell>(StringComparer.Ordinal);
            foreach (var (sig, cell) in o.ByOwnAuras)
            {
                if (cell == null)
                    continue;
                var key = OwnAuraSignatures.KeyFor(ByOwnAuras, sig);
                if (!ByOwnAuras.TryGetValue(key, out var dst))
                    ByOwnAuras[key] = dst = new CapturedManaCell();
                dst.Add(cell);
            }
        }
        if (o.HpRelTuples != null)
        {
            foreach (var t in o.HpRelTuples)
            {
                if (t != null)
                    RecordHpRelTuple(t);
            }
        }
    }

    /// <summary>Re-bounds the v7 members of a loaded bucket.</summary>
    internal void NormalizeV7()
    {
        if (ByOwnAuras == null && HpRelTuples == null)
            return;
        var copy = new CapturedManaBucket();
        copy.Add(new CapturedManaBucket { ByOwnAuras = ByOwnAuras, HpRelTuples = HpRelTuples });
        ByOwnAuras = copy.ByOwnAuras;
        HpRelTuples = copy.HpRelTuples;
    }
}

/// <summary>
/// Collector 1.8.1 (additive, schema stays 6): the context of the <c>cast:&lt;actRef&gt;</c> and <c>taken</c> intervals,
/// kept as small grids so the HP-relative rule can be fitted later (wiki family "gain mana from all hits… the amount
/// depends on damage relative to their own HP total"; Harbinger / Soul Cleaver "the lower your health the more").
/// <para>
/// Sources (packet_schemas.json): the damage is the <c>hp</c> of the own <c>sarsa</c> results of the actRef that landed on
/// another entity (casts), or of the monster results on self in <c>sara</c> that landed (taken); own HP is
/// <c>ct.p.&lt;own&gt;.intHP</c> of the same packet (else the last one sent); own HP max is Skua's
/// <c>Player.MaxHealth</c> (no <c>ct</c> sample carries <c>intHPMax</c>; the own <c>uotls</c> may); a target's HP max is
/// the monster's <c>intHPMax</c> from <c>moveToArea.monBranch</c>; Mana Consumption is <c>stu.sta.$cmc</c>, which the
/// server re-sends alone when an aura changes it (census <c>keys:stu:cmd,sta{$cmc}</c>), so it is the resolved value of
/// every active cost aura. "Their own HP total" may mean the player's or the target's, so both ratios are kept.
/// </para>
/// Bounded: at most <see cref="RatioEdgesPermille"/>.Length ratio cells per grid, 11 HP cells,
/// <see cref="MaxManaConsumptionStates"/> cost states, <see cref="CapturedManaCell.MaxHistogramValues"/> delta values per cell.
/// </summary>
public sealed class CapturedManaContext
{
    /// <summary>Lower edges (‰ of an HP max) of the ratio cells; a ratio falls in the last edge ≤ it.</summary>
    public static readonly int[] RatioEdgesPermille = { 0, 1, 5, 10, 20, 30, 40, 50, 75, 100, 150, 200, 300, 500, 1000 };

    /// <summary>Distinct Mana Consumption values kept; more go to <see cref="OtherManaConsumption"/>.</summary>
    public const int MaxManaConsumptionStates = 16;

    /// <summary>Key of the Mana Consumption grid when no <c>$cmc</c> was sent since login.</summary>
    public const string UnknownManaConsumption = "?";

    /// <summary>Key of the Mana Consumption grid past <see cref="MaxManaConsumptionStates"/> values.</summary>
    public const string OtherManaConsumption = "other";

    /// <summary>Intervals recorded here.</summary>
    public long Samples { get; set; }

    /// <summary>Own damage dealt by the cast (or landed damage taken), summed over the intervals.</summary>
    public long DamageSum { get; set; }

    /// <summary>Intervals with own HP max known (they are in <see cref="ByOwnHpRatio"/>).</summary>
    public long OwnHpMaxKnown { get; set; }

    /// <summary>Intervals with the own current HP known as well (they are in <see cref="ByHpPercent"/>).</summary>
    public long OwnHpKnown { get; set; }

    /// <summary>Cast intervals whose every damaged target had a known HP max (they are in <see cref="ByTargetHpRatio"/>).</summary>
    public long TargetHpMaxKnown { get; set; }

    /// <summary>Key: lower edge (‰) of damage / own HP max. Cell ratios: that ratio in ‰.</summary>
    public SortedDictionary<int, CapturedManaCell> ByOwnHpRatio { get; set; } = new();

    /// <summary>Key: lower edge (‰) of Σ damage on a target / that target's HP max (casts only). Cell ratios: that ratio in ‰.</summary>
    public SortedDictionary<int, CapturedManaCell> ByTargetHpRatio { get; set; } = new();

    /// <summary>Key: own current HP in % of the max, floored to 10 (0…100; 100 = full). Cell ratios: damage / own HP max in ‰.</summary>
    public SortedDictionary<int, CapturedManaCell> ByHpPercent { get; set; } = new();

    /// <summary>Key: the own <c>$cmc</c> (invariant, up to 3 decimals) at the interval. Cell ratios: damage / own HP max in ‰.</summary>
    public SortedDictionary<string, CapturedManaCell> ByManaConsumption { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Intervals where every result missed or was avoided (a cast whose every result was a miss/dodge, or monster attacks
    /// on self that were all avoided): the community says a missed attack costs no mana. They are also in the other
    /// grids (at ratio 0, as a buff with no damage is), so compare this cell with ratio cell 0.
    /// </summary>
    public CapturedManaCell AllAvoided { get; set; } = new();

    /// <summary>Ratio cell key: the last edge of <see cref="RatioEdgesPermille"/> not above <paramref name="permille"/>.</summary>
    public static int RatioCell(long permille)
    {
        var key = RatioEdgesPermille[0];
        foreach (var edge in RatioEdgesPermille)
        {
            if (permille >= edge)
                key = edge;
        }
        return key;
    }

    /// <summary>HP cell key: <paramref name="hp"/> / <paramref name="hpMax"/> in %, floored to 10 and clamped to 0…100.</summary>
    public static int HpPercentCell(int hp, int hpMax) =>
        (int)Math.Clamp(hp * 100L / hpMax / 10 * 10, 0, 100);

    /// <summary>Records one interval. Ratios in ‰; null = unknown.</summary>
    public void Record(int delta, long damage, bool allAvoided, long? ownRatioPermille, int? hpPercentCell,
        long? targetRatioPermille, string manaConsumption)
    {
        Samples++;
        DamageSum += Math.Max(0, damage);
        if (ownRatioPermille.HasValue)
        {
            OwnHpMaxKnown++;
            Cell(ByOwnHpRatio, RatioCell(ownRatioPermille.Value)).Record(delta, ownRatioPermille);
        }
        if (hpPercentCell.HasValue && ownRatioPermille.HasValue)
        {
            OwnHpKnown++;
            Cell(ByHpPercent, hpPercentCell.Value).Record(delta, ownRatioPermille);
        }
        if (targetRatioPermille.HasValue)
        {
            TargetHpMaxKnown++;
            Cell(ByTargetHpRatio, RatioCell(targetRatioPermille.Value)).Record(delta, targetRatioPermille);
        }
        CostCell(manaConsumption).Record(delta, ownRatioPermille);
        if (allAvoided)
            AllAvoided.Record(delta, ownRatioPermille);
    }

    private static CapturedManaCell Cell<TKey>(SortedDictionary<TKey, CapturedManaCell> grid, TKey key) where TKey : notnull
    {
        if (!grid.TryGetValue(key, out var cell))
            grid[key] = cell = new CapturedManaCell();
        return cell;
    }

    private CapturedManaCell CostCell(string key)
    {
        if (!ByManaConsumption.ContainsKey(key) && ByManaConsumption.Count >= MaxManaConsumptionStates)
            key = OtherManaConsumption;
        return Cell(ByManaConsumption, key);
    }

    public void Add(CapturedManaContext o)
    {
        Samples += o.Samples;
        DamageSum += o.DamageSum;
        OwnHpMaxKnown += o.OwnHpMaxKnown;
        OwnHpKnown += o.OwnHpKnown;
        TargetHpMaxKnown += o.TargetHpMaxKnown;
        AddGrid(ByOwnHpRatio, o.ByOwnHpRatio, key => Cell(ByOwnHpRatio, RatioCell(key)));
        AddGrid(ByTargetHpRatio, o.ByTargetHpRatio, key => Cell(ByTargetHpRatio, RatioCell(key)));
        AddGrid(ByHpPercent, o.ByHpPercent, key => Cell(ByHpPercent, Math.Clamp(key / 10 * 10, 0, 100)));
        AddGrid(ByManaConsumption, o.ByManaConsumption, CostCell);
        if (o.AllAvoided != null)
            AllAvoided.Add(o.AllAvoided);
    }

    // A loaded file's keys go through the same cell functions, so a hand-edited key cannot grow a grid past its bound.
    private static void AddGrid<TKey>(SortedDictionary<TKey, CapturedManaCell> _, SortedDictionary<TKey, CapturedManaCell>? src,
        Func<TKey, CapturedManaCell> cellFor) where TKey : notnull
    {
        if (src == null)
            return;
        foreach (var (key, cell) in src)
        {
            if (cell != null)
                cellFor(key).Add(cell);
        }
    }

    /// <summary>Gives null members of a loaded record their empty defaults (and re-bounds the grids).</summary>
    public void Normalize()
    {
        var copy = new CapturedManaContext();
        copy.Add(this);
        ByOwnHpRatio = copy.ByOwnHpRatio;
        ByTargetHpRatio = copy.ByTargetHpRatio;
        ByHpPercent = copy.ByHpPercent;
        ByManaConsumption = copy.ByManaConsumption;
        AllAvoided = copy.AllAvoided;
    }
}

/// <summary>One cell of a <see cref="CapturedManaContext"/> grid: the mana deltas of the intervals that fell in it.</summary>
public sealed class CapturedManaCell
{
    /// <summary>Distinct delta values kept per cell; more go to <see cref="HistogramOverflow"/>.</summary>
    public const int MaxHistogramValues = 16;

    public long Samples { get; set; }

    /// <summary>Sum of the mana change (new − previous), signed.</summary>
    public long DeltaSum { get; set; }

    /// <summary>Intervals with a known ratio (see the grid's doc for which ratio), and the sum of those ratios in ‰.</summary>
    public long RatioSamples { get; set; }

    public long RatioPermilleSum { get; set; }

    public SortedDictionary<int, long> Histogram { get; set; } = new();

    public long HistogramOverflow { get; set; }

    public void Record(int delta, long? ratioPermille)
    {
        Samples++;
        DeltaSum += delta;
        if (ratioPermille.HasValue)
        {
            RatioSamples++;
            RatioPermilleSum += ratioPermille.Value;
        }
        AddToHistogram(delta, 1);
    }

    private void AddToHistogram(int delta, long count)
    {
        Histogram ??= new SortedDictionary<int, long>();
        if (Histogram.TryGetValue(delta, out var n))
            Histogram[delta] = n + count;
        else if (Histogram.Count < MaxHistogramValues)
            Histogram[delta] = count;
        else
            HistogramOverflow += count;
    }

    public void Add(CapturedManaCell o)
    {
        Samples += o.Samples;
        DeltaSum += o.DeltaSum;
        RatioSamples += o.RatioSamples;
        RatioPermilleSum += o.RatioPermilleSum;
        HistogramOverflow += o.HistogramOverflow;
        if (o.Histogram != null)
        {
            foreach (var (delta, count) in o.Histogram)
                AddToHistogram(delta, count);
        }
    }
}
