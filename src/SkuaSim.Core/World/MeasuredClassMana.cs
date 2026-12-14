using SkuaSim.Collector.Models;

namespace SkuaSim.Core.World;

/// <summary>
/// What a captured class gains and pays in mana, read from the own-mana series the Collector split by cause
/// (<see cref="CapturedClassProfile.Mana"/>). With the passive regeneration (SimWorld.Rest.cs) it makes the skills' mana costs
/// enforceable. The gain per hit comes from every level and gear together; the paid costs, the over-time mana and the dodges come
/// from the character's own level band, rank and enhancements when captured, because some gear changes them a lot (Arachnomancer's
/// skill 4 costs 14 instead of 21 with one helm and weapon pair, which also gives 4 mana 40 times a minute).
/// <para>
/// Found on the 2026-12-13 data (a cast's mana change plus its cost, against the hit's damage / own max HP). Two families:
/// classes with fixed gains (auto attack 6, crit 9; agile classes 3 and 5; nothing on their skills; 3 per hit taken or 9 per
/// dodge) and classes whose every hit gives mana in proportion to its damage (about 20-60 mana for a hit worth their whole HP,
/// crits about 1.5 times that). A straight line per skill, hits and crits apart, covers both: of 523 skill and hit kinds, 27 keep
/// a median error above 3 mana.
/// </para>
/// </summary>
public sealed class MeasuredClassMana
{
    /// <summary>
    /// Mana of one landed hit: <c>Flat + PerOwnHealth × (damage / own max HP)</c>, the ratio kept inside the captured range.
    /// </summary>
    public readonly record struct Gain(double Flat, double PerOwnHealth, double MinRatio, double MaxRatio)
    {
        public double For(double damage, double ownMaxHealth) =>
            Flat + (PerOwnHealth == 0 || ownMaxHealth <= 0 ? 0 : PerOwnHealth * Math.Clamp(damage / ownMaxHealth, MinRatio, MaxRatio));

        /// <summary>A hit kind without own data: crits gave about 1.5 times a hit in both families.</summary>
        public Gain Times(double factor) => new(Flat * factor, PerOwnHealth * factor, MinRatio, MaxRatio);
    }

    /// <summary>
    /// One slot. <paramref name="PerCast"/>: mana per use whatever it hits, for skills without damage or with too few
    /// single hits. <paramref name="CostFactor"/>: the average Mana Consumption (<c>$cmc</c>) at its casts.
    /// </summary>
    public sealed record Slot(Gain? Hit, Gain? Crit, double PerCast, double CostFactor);

    /// <summary>Slots 0-4; null = the class was never seen using it with a known mana change.</summary>
    public required IReadOnlyList<Slot?> BySlot { get; init; }

    /// <summary>
    /// Average mana per monster attack: the fixed gain per landed and per avoided one, weighted with the dodges seen in the real
    /// fights. Those include the class's own dodge auras, which the simulated evasion does not know yet.
    /// </summary>
    public required double PerMonsterAttack { get; init; }

    /// <summary>Average mana of one weapon proc, by its <c>p&lt;id&gt;</c>.</summary>
    public required IReadOnlyDictionary<string, double> PerProc { get; init; }

    /// <summary>
    /// Mana from over-time effects per direct use of the class. Changes of exactly +3 and +15 are left out: they are the passive
    /// regeneration falling in the same interval.
    /// </summary>
    public required double TicksPerUse { get; init; }

    /// <summary>What comes with every direct use besides its own gain: the weapon's procs and the over-time effects, on average.</summary>
    public double ExtraPerUse(MeasuredClassDamage damage) =>
        TicksPerUse + damage.ProcsPerUse.OrderBy(kv => kv.Key, StringComparer.Ordinal).Sum(kv => kv.Value * PerProc.GetValueOrDefault(kv.Key));

    /// <summary>Fewest intervals of one kind before it is used.</summary>
    public const int MinSamples = 15;

    /// <summary>Share of equal values that makes a gain a fixed one. The rest are intervals that also hold a passive +3.</summary>
    public const double FixedShare = 0.85;

    /// <summary>Fewest auto attacks or monster attacks before the character's own gear is used instead of the whole class.</summary>
    public const int MinOwnSamples = 50;

    private const double MaxAutoAttackLosses = 0.05;
    private const double CritOverHit = 1.5;
    private const int Slots = 5;

    /// <summary>
    /// Null when the auto attack's mana, the main source of every class, was not captured, or when auto attacks often lose mana:
    /// such a class is charged for a skill only on its next hit (Martial Artist's stances, 41 % of its auto attacks; no other
    /// captured class has one), which this model cannot follow.
    /// </summary>
    public static MeasuredClassMana? Find(CapturedClassProfile? captured, int level, int rank, string signature)
    {
        if (captured?.Mana?.ByCause is not { Count: > 0 } causes)
            return null;
        if (causes.GetValueOrDefault(ManaCauses.CastPrefix + "aa") is { } auto && auto.Losses > MaxAutoAttackLosses * auto.Samples)
            return null;

        var slots = new Slot?[Slots];
        for (var i = 0; i < Slots; i++)
            if (causes.TryGetValue(ManaCauses.CastPrefix + (i == 0 ? "aa" : "a" + i), out var bucket) &&
                captured.Skills.FirstOrDefault(s => s.Slot == i) is { } skill)
                slots[i] = Measure(bucket, skill.MpCost);
        if (slots[0] is null)
            return null;

        var taken = causes.GetValueOrDefault(ManaCauses.Taken)?.Context;
        var perHitTaken = taken == null ? 0 : FixedGain(taken.ByOwnHpRatio.Where(kv => kv.Key > 0).Select(kv => kv.Value));
        var perDodge = taken?.AllAvoided == null ? 0 : FixedGain([taken.AllAvoided]);

        var key = ClassProfileKeys.CombatKey(level, rank, signature);
        if (captured.ManaByProfile?.GetValueOrDefault(key)?.ByCause is { } own && own.GetValueOrDefault(ManaCauses.CastPrefix + "aa")?.Samples >= MinOwnSamples)
        {
            causes = own;
            for (var i = 1; i < Slots; i++)
                if (slots[i] is { } slot && captured.Skills.First(s => s.Slot == i).MpCost is > 0 and var cost &&
                    own.GetValueOrDefault(ManaCauses.CastPrefix + "a" + i) is { Samples: >= MinSamples } casts)
                    slots[i] = slot with { CostFactor = OwnCostFactor(slot, casts, cost) };
        }
        var fights = captured.CombatByProfile?.GetValueOrDefault(key) is { AttacksTaken: >= MinOwnSamples } ownFights ? ownFights : captured.Combat;
        var dodged = fights is { AttacksTaken: > 0 } ? Math.Clamp(fights.DodgesTaken / (double)fights.AttacksTaken, 0, 1) : 0;

        var uses = Enumerable.Range(0, Slots).Sum(i => causes.GetValueOrDefault(ManaCauses.CastPrefix + (i == 0 ? "aa" : "a" + i))?.Samples ?? 0);
        var ticks = causes.GetValueOrDefault(ManaCauses.Tick)?.Histogram
            .Where(kv => kv.Key != SimWorld.CombatRegenMana && kv.Key != SimWorld.RegenMana).Sum(kv => kv.Key * kv.Value) ?? 0;
        return new MeasuredClassMana
        {
            BySlot = slots,
            PerProc = captured.Mana.ByCause.Where(kv => kv.Key.StartsWith(ManaCauses.CastPrefix + "p", StringComparison.Ordinal) && kv.Value.Samples > 0)
                .ToDictionary(kv => kv.Key[ManaCauses.CastPrefix.Length..], kv => kv.Value.DeltaSum / (double)kv.Value.Samples, StringComparer.Ordinal),
            TicksPerUse = uses >= MinSamples ? Math.Max(0, ticks) / (double)uses : 0,
            PerMonsterAttack = dodged * perDodge + (1 - dodged) * perHitTaken
        };
    }

    /// <summary>
    /// The share of the cost paid with the character's gear. Only a skill with a fixed gain shows it in its mana changes; a
    /// damage-proportional gain varies with them, so such a skill keeps the class average.
    /// </summary>
    private static double OwnCostFactor(Slot slot, CapturedManaBucket casts, int cost)
    {
        double gain;
        if (slot is { Hit: { } hit, Crit: { } crit })
        {
            if (hit.PerOwnHealth > 0 || crit.PerOwnHealth > 0)
                return slot.CostFactor;
            var critShare = Math.Clamp(casts.Crits / (double)Math.Max(1, casts.Events), 0, 1);
            gain = hit.Flat * (1 - critShare) + crit.Flat * critShare;
        }
        else
            gain = slot.PerCast;
        return Math.Clamp((gain - casts.DeltaSum / (double)casts.Samples) / cost, 0, 2);
    }

    private static Slot? Measure(CapturedManaBucket bucket, int cost)
    {
        // $cmc at the casts; intervals from before the first $cmc of a session count as 1, like the client.
        double samples = 0, consumption = 0;
        foreach (var (key, cell) in bucket.Context?.ByManaConsumption ?? [])
        {
            samples += cell.Samples;
            consumption += cell.Samples * (double.TryParse(key, System.Globalization.CultureInfo.InvariantCulture, out var cmc) ? cmc : 1);
        }
        var costFactor = samples > 0 ? consumption / samples : 1;

        var hits = new List<(double Ratio, double Gain)>();
        var crits = new List<(double Ratio, double Gain)>();
        foreach (var t in bucket.HpRelTuples ?? [])
            if (t.Length >= 5 && t[0] > 0 && t[1] > 0)
                (t[2] != 0 ? crits : hits).Add((t[0] / (double)t[1], t[3] + Math.Round(cost * (t[4] >= 0 ? t[4] / 1000.0 : 1))));

        var hit = Line(hits);
        var crit = Line(crits);
        if (hit != null || crit != null)
            return new Slot(hit ?? crit!.Value.Times(1 / CritOverHit), crit ?? hit!.Value.Times(CritOverHit), 0, costFactor);
        if (bucket.Samples < MinSamples)
            return null;

        // No damage to relate to: the usual change of one cast, else the average one.
        var mode = bucket.Histogram.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).FirstOrDefault();
        var change = mode.Value >= FixedShare * bucket.Samples ? mode.Key : bucket.DeltaSum / (double)bucket.Samples;
        return new Slot(null, null, change + cost * costFactor, costFactor);
    }

    /// <summary>The fixed gain most samples agree on, else the least-squares line. Null with too few samples.</summary>
    private static Gain? Line(List<(double Ratio, double Gain)> samples)
    {
        if (samples.Count < MinSamples)
            return null;
        var mode = samples.GroupBy(s => s.Gain).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).First();
        if (mode.Count() >= FixedShare * samples.Count)
            return new Gain(mode.Key, 0, 0, 0);

        double meanRatio = samples.Average(s => s.Ratio), meanGain = samples.Average(s => s.Gain);
        double variance = samples.Sum(s => (s.Ratio - meanRatio) * (s.Ratio - meanRatio));
        var slope = variance > 0 ? samples.Sum(s => (s.Ratio - meanRatio) * (s.Gain - meanGain)) / variance : 0;
        return slope > 0
            ? new Gain(meanGain - slope * meanRatio, slope, samples.Min(s => s.Ratio), samples.Max(s => s.Ratio))
            : new Gain(meanGain, 0, 0, 0);
    }

    /// <summary>
    /// The value nearly every monster attack gave, or 0. Classes with damage-proportional gains show 0 mixed with the passive
    /// +3, so no value reaches <see cref="FixedShare"/>. A loss (a mana shield) belongs to an aura, not to the class.
    /// </summary>
    private static double FixedGain(IEnumerable<CapturedManaCell> cells)
    {
        var counts = new SortedDictionary<int, long>();
        long total = 0; // also the values past a cell's histogram limit
        foreach (var cell in cells)
        {
            total += cell.Samples;
            foreach (var (delta, count) in cell.Histogram)
                counts[delta] = counts.GetValueOrDefault(delta) + count;
        }
        if (total < MinSamples || counts.Count == 0)
            return 0;
        var mode = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).First();
        return mode.Key > 0 && mode.Value >= FixedShare * total ? mode.Key : 0;
    }
}
