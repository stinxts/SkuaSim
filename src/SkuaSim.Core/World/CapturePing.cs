using SkuaSim.Collector.Models;

namespace SkuaSim.Core.World;

/// <summary>
/// The ping behind a captured attack pace, the one place that answers it (<see cref="For"/>). In this order: the caller's value, the estimate
/// from the data, unknown (null: nothing is taken out, and the run reports it). Round trips that a Collector measured belong in
/// <see cref="For"/>, before the estimate.
/// <para>
/// The estimate: the client spaces two auto attacks on one target by max(cd x haste, cd x haste - 100 + ping) (SimWorld.Latency.cs).
/// For a class whose own haste is at the 50 % cap the first part is known exactly, so the peak of its interval histogram gives the
/// ping. The data files of several testers are merged before this, so it is the ping of whoever recorded most of the intervals.
/// </para>
/// <para>
/// Merged paces are sample-weighted means, and above 100 ms the share of the ping is linear, so the sample-weighted mean ping takes out the right
/// amount. Below 100 ms the share is 0, not negative: mixing pings on both sides of 100 ms takes out too little, at most 50 ms (half the
/// samples at 0 and half at 200 ms). A histogram of measured round trips avoids it: average <see cref="IntervalShareMs"/> over it.
/// </para>
/// </summary>
public sealed class CapturePing(GameDatabase? database, int? fixedMs = null)
{
    /// <summary>Fewest classes for an estimate.</summary>
    public const int MinClasses = 5;

    private const int MinIntervals = 500, MinCappedCooldownMs = 750, SmoothingMs = 50;

    private readonly Lazy<int?> _estimate = new(() => database == null ? null : Estimate(database));

    /// <summary>The ping behind the captured pace of a class. No data file holds a measured one yet, so every class gets the file's estimate.</summary>
    public int? For(string? className)
    {
        _ = className;
        return fixedMs ?? _estimate.Value;
    }

    /// <summary>What a ping adds to every auto attack interval.</summary>
    public static int IntervalShareMs(int? pingMs) => Math.Max(0, (pingMs ?? 0) - SimWorld.AutoAttackAnswerWindowMs);

    /// <summary>The median over the classes at the haste cap; null with fewer than <see cref="MinClasses"/>.</summary>
    public static int? Estimate(GameDatabase database)
    {
        var estimates = new List<int>();
        foreach (var cls in database.Classes.Values)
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
