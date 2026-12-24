using System.Collections.Concurrent;
using System.Globalization;
using SkuaSim.Collector.Models;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Data;

/// <summary>
/// Which captured numbers describe a monster. Schema 12 keeps what was measured alone in the room apart (<c>Solo*</c>); the totals also hold
/// army fights. Solo comes first, for each quantity by itself (respawn, attack interval, average hit), when it has enough samples; the totals
/// are the fallback. The totals are captured data too, so using them is shown in the report but is nothing invented.
/// </summary>
public sealed partial class GameDataCatalog
{
    /// <summary>
    /// Fewest solo respawns of a spawn, or of a monster, before they replace the total. Solo respawns spread by 17 % (Frost Spirit, 81 samples),
    /// so 20 are right to about 4 %; the totals are 8-18 % too long.
    /// </summary>
    public const int MinSoloRespawns = 20;

    /// <summary>
    /// Fewest solo intervals before they replace the total's histogram. 20 drawn from the histograms of 2026-12-24 miss the full one by 2 %
    /// (median) and 8 % (one in ten).
    /// </summary>
    public const int MinSoloIntervals = 20;

    /// <summary>Fewest intervals of the total's histogram: 5 miss it by 5 % and 18 %, the average that would be used instead by 64 % (median).</summary>
    public const int MinIntervals = 5;

    /// <summary>Fewest solo hits, and fewest hits with a known <c>$cai</c>, before a monster's average hit is taken from them.</summary>
    public const int MinHits = 50;

    /// <summary>
    /// Intervals longer than this many medians are pauses of the fight, not attacks. A missing or special attack doubles the interval and stays in.
    /// </summary>
    private const double LongestInterval = 2.5;

    /// <summary>Fewest attacks before a monster's own miss share is used.</summary>
    public const int MinAttacks = 50;

    public const string SoloSource = "solo", TotalSource = "mixed total";

    /// <summary>What a monster's attacks do; null = not captured. <see cref="AverageHit"/> is before the defense of the character it lands on, as far as the data knows.</summary>
    public sealed record MonsterAttacks(double? AverageHit, string HitSource, double? IntervalMs, string IntervalSource);

    private readonly ConcurrentDictionary<CapturedMonster, MonsterAttacks> _attacks = new(ReferenceEqualityComparer.Instance);
    private readonly List<(int Level, double Ms, bool InCombat)> _intervalCalibration = new();
    private readonly List<double> _missCalibration = new();

    /// <summary>The captured respawn: solo of this spawn, solo of the monster, then the totals in the same order; null when never seen.</summary>
    public static (double Ms, string Source)? RespawnOf(CapturedMapMonsterSpawn? spawn, CapturedMonster? monster)
    {
        foreach (var solo in new[] { spawn?.SoloRespawn, monster?.SoloRespawn })
            if (solo is { Samples: >= MinSoloRespawns, AverageMs: > 0 })
                return (solo.AverageMs, SoloSource);
        foreach (var total in new[] { spawn?.Respawn, monster?.Respawn })
            if (total is { Samples: > 0, AverageMs: > 0 })
                return (total.AverageMs, TotalSource);
        return null;
    }

    /// <summary>The captured attacks of a monster of this catalog.</summary>
    public MonsterAttacks AttacksOf(CapturedMonster monster) => _attacks.GetOrAdd(monster, m =>
    {
        var detail = Captured.CombatWorld?.Monsters.GetValueOrDefault(m.Key ?? "");
        var (hit, hitSource) = HitOf(m, detail);
        var (interval, intervalSource) = IntervalOf(m, detail);
        return new MonsterAttacks(hit, hitSource, interval, intervalSource);
    });

    /// <summary>
    /// The average hit with the defense it met taken out. The average and the <c>$cai</c> counts always come from the same fights: allies change
    /// <c>$cai</c> (1.0 alone, about 0.82 in the totals of 2026-12-24).
    /// </summary>
    private static (double?, string) HitOf(CapturedMonster monster, MonsterCombatDetail? detail)
    {
        if (monster.SoloCombat is { AverageDamage: > 0 } solo && solo.Hits + solo.Crits >= MinHits && Unmitigated([detail?.SoloHitsByCai]) is { } alone)
            return (solo.AverageDamage * alone, SoloSource);
        return monster.Combat is { AverageDamage: > 0 } total && total.Hits + total.Crits > 0
            ? (total.AverageDamage * (Unmitigated(detail?.Hits.Values.Select(b => b.HitsByCai) ?? []) ?? 1), TotalSource)
            : (null, "");
    }

    /// <summary>The factor that undoes the defense of the characters the hits landed on (Collector 1.11.0 and later); null with too few known hits.</summary>
    private static double? Unmitigated(IEnumerable<Tally?> hitsByCai)
    {
        long hits = 0;
        double taken = 0;
        foreach (var tally in hitsByCai)
            foreach (var (key, count) in tally?.Counts ?? [])
                if (double.TryParse(key, CultureInfo.InvariantCulture, out var cai))
                {
                    hits += count;
                    taken += count * Math.Max(CoreStatRatings.DamageTakenFloor, cai);
                }
        return hits >= MinHits ? hits / taken : null;
    }

    private static (double?, string) IntervalOf(CapturedMonster monster, MonsterCombatDetail? detail)
    {
        if (TypicalInterval(detail?.SoloIntervals, MinSoloIntervals) is { } solo)
            return (solo, SoloSource);
        if (TypicalInterval(detail?.Intervals, MinIntervals) is { } total)
            return (total, TotalSource);
        return (null, ""); // the old average also holds the time out of combat (64 % too long): the estimate is closer
    }

    /// <summary>
    /// The share of a monster's attacks that miss by themselves (the dodges are the character's), solo first; null when not captured.
    /// Alone 16-17 % for the three monsters of the farm rooms; the totals say 12 % (median of 1,093 monsters, 2026-12-24).
    /// </summary>
    public (double Chance, string Source)? MissOf(CapturedMonster monster)
    {
        foreach (var (combat, source) in new[] { (monster.SoloCombat, SoloSource), (monster.Combat, TotalSource) })
            if (combat is { AttacksObserved: >= MinAttacks })
                return (Math.Clamp(combat.Misses / (double)combat.AttacksObserved, 0, 1), source);
        return null;
    }

    /// <summary>The usual miss share of the captured monsters; null without any. An estimate: report it as synthesized.</summary>
    public double? EstimateMissChance() => _missCalibration.Count == 0 ? null : Median([.. _missCalibration]);

    /// <summary>
    /// The mean of the intervals up to <see cref="LongestInterval"/> medians. The mean keeps the number of attacks right for a monster with two
    /// paces (Na'al 0.95 s and 2.05 s, Hydra Head 90 2.5 s and 5 s), where the median is one of them or a time that never happens; the cut drops
    /// the pauses (Frost Spirit: up to 40 s, 4 % of its intervals). For a monster with one pace both agree.
    /// </summary>
    public static double? TypicalInterval(Tally? histogram, int minSamples)
    {
        if (histogram == null)
            return null;
        // Bins are lower edges (CapturedRespawnStats.HistogramBin): 100 ms wide under 10 s, 1 s under 60 s, then 10 s.
        var bins = histogram.Counts.Where(kv => kv.Value > 0 && int.TryParse(kv.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            .Select(kv => (Low: int.Parse(kv.Key, CultureInfo.InvariantCulture), Count: kv.Value))
            .Select(b => (Ms: b.Low + (b.Low < 10_000 ? 50.0 : b.Low < 60_000 ? 500 : 5000), b.Count)).OrderBy(b => b.Ms).ToList();
        var samples = bins.Sum(b => b.Count);
        if (samples < minSamples || samples == 0)
            return null;
        long seen = 0;
        var median = bins.First(b => (seen += b.Count) * 2 >= samples).Ms;
        var fight = bins.Where(b => b.Ms <= median * LongestInterval).ToList();
        return fight.Sum(b => b.Ms * b.Count) / fight.Sum(b => b.Count);
    }

    private void CalibrateAttacks(CapturedMonster monster)
    {
        if (MissOf(monster) is { } miss)
            _missCalibration.Add(miss.Chance);
        if (monster.Level <= 0)
            return;
        var attacks = AttacksOf(monster);
        if (attacks.IntervalMs is { } ms)
            _intervalCalibration.Add((monster.Level, ms, true));
        else if (monster.Combat is { AverageAttackIntervalMs: > 0 } old)
            _intervalCalibration.Add((monster.Level, old.AverageAttackIntervalMs, false));
        if (monster.WeaponDps > 0 && attacks.AverageHit is { } hit && (attacks.HitSource == SoloSource || monster.Combat.Hits + monster.Combat.Crits >= 10))
            _damageCalibration.Add((monster.Level, hit / monster.WeaponDps));
    }

    /// <summary>
    /// The usual attack interval of monsters of a similar level, from those measured in combat; only without any of them from the old
    /// averages. 0 when nothing is known. An estimate: report it as synthesized.
    /// </summary>
    public double EstimateAttackIntervalMs(int level)
    {
        var known = _intervalCalibration.Any(p => p.InCombat) ? _intervalCalibration.Where(p => p.InCombat).ToList() : _intervalCalibration;
        return known.Count == 0 ? 0 : Median(NearLevel(known, p => p.Level, level).Select(p => p.Ms).ToList());
    }

    /// <summary>The entries within 10 levels, or the 5 nearest when fewer than 3 are.</summary>
    private static List<T> NearLevel<T>(List<T> all, Func<T, int> levelOf, int level)
    {
        var near = all.Where(p => Math.Abs(levelOf(p) - level) <= 10).ToList();
        return near.Count >= 3 ? near : all.OrderBy(p => Math.Abs(levelOf(p) - level)).ThenBy(levelOf).Take(5).ToList();
    }
}
