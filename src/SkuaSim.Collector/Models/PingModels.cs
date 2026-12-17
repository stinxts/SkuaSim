using Newtonsoft.Json;

namespace SkuaSim.Collector.Models;

/// <summary>
/// 1.15.0: round trips of the own skill uses, from the client's <c>gar</c> to the answer with the same action ID (network plus
/// the server's own processing). Milliseconds only: no server, address, place or time of day. Optional, summed on merge.
/// </summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class CapturedPing
{
    public const int BinMs = 20;

    /// <summary>The histogram ends here; slower answers are in <see cref="Overflow"/> (still in the samples and the sum).</summary>
    public const int HistogramEndMs = 2000;

    public long Samples { get; set; }
    public long SumMs { get; set; }

    /// <summary>Samples per lower edge in ms, <see cref="BinMs"/> wide.</summary>
    public SortedDictionary<int, long>? Histogram { get; set; }

    public long Overflow { get; set; }

    /// <summary>Uses with no answer in time (only in <see cref="CapturedGeneralData.Ping"/>).</summary>
    public long Unanswered { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Samples == 0 && Unanswered == 0;

    public void Record(long ms)
    {
        Samples++;
        SumMs += ms;
        Count(ms / BinMs * BinMs, 1);
    }

    public void Add(CapturedPing o)
    {
        Samples += o.Samples;
        SumMs += o.SumMs;
        Overflow += o.Overflow;
        Unanswered += o.Unanswered;
        foreach (var (bin, count) in o.Histogram ?? new())
            Count(bin, count);
    }

    /// <summary>Adds <paramref name="source"/> to <paramref name="target"/>; null when there is nothing to hold.</summary>
    public static CapturedPing? Merge(CapturedPing? target, CapturedPing? source)
    {
        if (source is null or { IsEmpty: true })
            return target;
        (target ??= new CapturedPing()).Add(source);
        return target;
    }

    private void Count(long bin, long count)
    {
        if (bin is < 0 or >= HistogramEndMs)
        {
            Overflow += count;
            return;
        }
        Histogram ??= new SortedDictionary<int, long>();
        Histogram[(int)bin] = Histogram.GetValueOrDefault((int)bin) + count;
    }
}
