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
            bucket.Histogram = new SortedDictionary<int, long>(bucket.Histogram ?? new SortedDictionary<int, long>());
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

/// <summary>Intervals of the own mana that ended in one cause.</summary>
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

    /// <summary>How often each delta value was seen (at most <see cref="CapturedManaStats.MaxHistogramValues"/> values).</summary>
    public SortedDictionary<int, long> Histogram { get; set; } = new();

    /// <summary>Intervals whose delta did not fit in the histogram.</summary>
    public long HistogramOverflow { get; set; }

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
        if (o.Histogram != null)
        {
            foreach (var (delta, count) in o.Histogram)
                AddToHistogram(delta, count);
        }
    }
}
