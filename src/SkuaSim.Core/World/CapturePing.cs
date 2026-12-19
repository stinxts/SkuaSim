using SkuaSim.Collector.Models;

namespace SkuaSim.Core.World;

/// <summary>The ping behind a captured attack pace and where the number comes from, for the report.</summary>
public sealed record CapturedPace(int PingMs, string Source, bool Incomplete = false);

/// <summary>
/// The ping behind a captured attack pace, the one place that answers it (<see cref="For"/>). In this order: the caller's value, the round
/// trips that the Collector measured (1.15.0, <see cref="CapturedPing"/>), the estimate from the data, unknown (null: nothing is taken out,
/// and the run reports it).
/// <para>
/// Measured: from the same buckets that the pace was read from (<see cref="MeasuredClassDamage.PaceSources"/>), so merged testers have the same
/// weight in both. The client adds max(0, ping - 100) to each interval (SimWorld.Latency.cs), and that is averaged over the histogram: the
/// share of the mean ping would be too small with pings on both sides of 100 ms. The answer is the one ping with the same share.
/// Uses without a measured ping (older data in the same bucket) take the estimate.
/// </para>
/// <para>
/// The estimate: the client spaces two auto attacks on one target by max(cd x haste, cd x haste - 100 + ping).
/// For a class whose own haste is at the 50 % cap the first part is known exactly, so the peak of its interval histogram gives the
/// ping. The data files of several testers are merged before this, so it is the ping of whoever recorded most of the intervals.
/// </para>
/// </summary>
public sealed class CapturePing(GameDatabase? database, int? fixedMs = null)
{
    /// <summary>Fewest classes for an estimate.</summary>
    public const int MinClasses = 5;

    /// <summary>
    /// Fewest round trips of a bucket. Single round trips spread by about 100 ms, so the mean of 100 is good to about 10 ms, the
    /// width of half a histogram bin.
    /// </summary>
    public const int MinSamples = 100;

    /// <summary>From this part on a bucket counts as fully measured: single uses lose their answer (a lag spike, a class change).</summary>
    private const double FullyMeasured = 0.95;

    private const int MinIntervals = 500, MinCappedCooldownMs = 750, SmoothingMs = 50;

    private readonly Lazy<int?> _estimate = new(() => database == null ? null : Estimate(database));

    /// <summary>The ping behind the pace of a captured class.</summary>
    public CapturedPace? For(MeasuredClassDamage? damage)
    {
        if (fixedMs is { } given)
            return new(given, "given");
        double measured = 0, share = 0, ping = 0, weight = 0;
        foreach (var (combat, w) in damage?.PaceSources ?? [])
        {
            weight += w;
            if (MeasuredPart(combat) is not (> 0 and var part))
                continue;
            var (mean, over) = Averages(combat.Ping!);
            measured += w * part;
            share += w * part * over;
            ping += w * part * mean;
        }
        if (measured <= 0)
            return _estimate.Value is { } all ? new(all, "estimated") : null;
        var rest = weight - measured;
        share = (share + rest * IntervalShareMs(_estimate.Value)) / weight;
        ping = (ping + rest * (_estimate.Value ?? 0)) / weight;
        var ms = OnePing(share, ping);
        var percent = (int)Math.Round(100 * measured / weight);
        return rest < 1e-9 * weight ? new(ms, "measured")
            : _estimate.Value != null ? new(ms, $"mixed: {percent} % measured, the rest estimated")
            : new(ms, $"mixed: {percent} % measured, the rest not known", Incomplete: true);
    }

    /// <summary>The one ping with the given mean interval share (see the class summary): the same formula for a bucket and for a room.</summary>
    private static int OnePing(double share, double mean) =>
        (int)Math.Round(share >= 0.5 ? SimWorld.AutoAttackAnswerWindowMs + share : Math.Min(mean, SimWorld.AutoAttackAnswerWindowMs));

    /// <summary>
    /// The ping that one measured round-trip histogram stands for (a farm room's own ping, class-accuracy --farm); null with fewer than
    /// <see cref="MinSamples"/> round trips.
    /// </summary>
    public static int? Of(CapturedPing? ping)
    {
        if (ping is not { Samples: >= MinSamples })
            return null;
        var (mean, share) = Averages(ping);
        return OnePing(share, mean);
    }

    /// <summary>
    /// The part of a bucket's uses that came with a measured ping. A use without a result has a round trip but is not counted as a use, so the
    /// part comes out a little high in a bucket with old data; at most 1.
    /// </summary>
    private static double MeasuredPart(CapturedSkillCombat combat)
    {
        if (combat.Ping is not { Samples: >= MinSamples } ping)
            return 0;
        var uses = combat.ByActRef.Where(r => !r.Key.StartsWith('p')).Sum(r => r.Value.Uses); // a weapon proc is no action of the client
        return ping.Samples >= FullyMeasured * uses ? 1 : ping.Samples / (double)uses;
    }

    /// <summary>The mean ping and the mean of its share in the interval. Slower answers than the histogram holds count as its end.</summary>
    private static (double Ping, double Share) Averages(CapturedPing ping)
    {
        double sum = 0, share = 0;
        long count = 0;
        foreach (var (ms, n) in (ping.Histogram ?? []).Select(h => (h.Key + CapturedPing.BinMs / 2, h.Value)).Append((CapturedPing.HistogramEndMs, ping.Overflow)))
        {
            sum += (double)ms * n;
            share += (double)IntervalShareMs(ms) * n;
            count += n;
        }
        return count == 0 ? (0, 0) : (sum / count, share / count);
    }

    /// <summary>What a ping adds to every auto attack interval.</summary>
    public static int IntervalShareMs(int? pingMs) => Math.Max(0, (pingMs ?? 0) - SimWorld.AutoAttackAnswerWindowMs);

    /// <summary>
    /// The median over the classes at the haste cap; null with fewer than <see cref="MinClasses"/>. It stands for the uses without a measured
    /// ping, so classes whose ping was mostly measured (a newer connection, maybe another one) count only when the others are too few.
    /// </summary>
    public static int? Estimate(GameDatabase database) => Estimate(database.Classes.Values.Where(c => c.SkillCombat == null || MeasuredPart(c.SkillCombat) < 0.5)) ?? Estimate(database.Classes.Values);

    private static int? Estimate(IEnumerable<CapturedClassProfile> classes)
    {
        var estimates = new List<int>();
        foreach (var cls in classes)
        {
            if (cls.Skills.FirstOrDefault(s => s.Slot == 0) is not { Auto: true } slot || slot.CooldownMs / 2 < MinCappedCooldownMs ||
                !cls.StatsByProfile.Any(p => p.Key.StartsWith("100|", StringComparison.Ordinal) && p.Value.Haste >= CoreStatRatings.HasteCap) ||
                cls.SkillCombat?.ByActRef.GetValueOrDefault("aa")?.IntervalHistograms?.GetValueOrDefault(CapturedSkillUseStats.IntervalSplits.Same) is not { } same ||
                same.Values.Sum() < MinIntervals)
                continue;
            var cooldown = slot.CooldownMs / 2;
            long best = -1;
            var peak = 0;
            for (var ms = cooldown - 100; ms < cooldown + 600; ms += 10)
            {
                var near = same.Where(h => Math.Abs(h.Key - ms) <= SmoothingMs).Sum(h => h.Value);
                if (near > best)
                    (best, peak) = (near, ms);
            }
            estimates.Add(Math.Max(0, peak - cooldown + SimWorld.AutoAttackAnswerWindowMs));
        }
        estimates.Sort();
        return estimates.Count < MinClasses ? null : (estimates[(estimates.Count - 1) / 2] + estimates[estimates.Count / 2]) / 2;
    }
}
