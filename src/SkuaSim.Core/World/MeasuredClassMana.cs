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
/// <para>
/// The class sampler hits with one fixed-damage weapon (2026-12-23 data), so a proportional gain is one constant value there and looks
/// like a fixed one, and a large gain often fills the pool, where the server's value no longer tells how much it was: LightCaster's skill 1
/// has 262 hits of 5 mana and 3 crits of 30, not 7.5. <see cref="IsProportional"/> tells the two families apart by the whole class, and
/// <see cref="FillGaps"/> gives a kind of hit without own data the class's law, mana = K x damage / own max HP, 1.5 K for a crit.
/// Where a class has both kinds, K of its hits and of its crits agree (Mage 22/22, ArchFiend 22/23, Classic Dragonlord 31/32).
/// </para>
/// </summary>
public sealed partial class MeasuredClassMana
{
    /// <summary>
    /// Mana of one landed hit: <c>Flat + PerOwnHealth × (damage / own max HP)</c>, the ratio kept inside the captured range.
    /// </summary>
    public readonly record struct Gain(double Flat, double PerOwnHealth, double MinRatio, double MaxRatio)
    {
        /// <summary>Every monster hit gives it (a class with damage-proportional gains); else it counts once per use.</summary>
        public bool PerTarget { get; init; } = PerOwnHealth > 0;

        public double For(double damage, double ownMaxHealth) =>
            Flat + (PerOwnHealth == 0 || ownMaxHealth <= 0 ? 0 : PerOwnHealth * Math.Clamp(damage / ownMaxHealth, MinRatio, MaxRatio));

        /// <summary>In proportion to the damage, whatever it is.</summary>
        public static Gain Proportional(double perOwnHealth, double flat = 0) => new(flat, perOwnHealth, 0, double.PositiveInfinity);

        /// <summary>A hit kind without own data: crits gave about 1.5 times a hit in both families.</summary>
        public Gain Times(double factor) => this with { Flat = Flat * factor, PerOwnHealth = PerOwnHealth * factor };
    }

    /// <summary>
    /// One slot. <paramref name="PerCast"/>: mana per use whatever it hits, for skills without damage or with too few
    /// single hits. <paramref name="CostFactor"/>: the average Mana Consumption (<c>$cmc</c>) at its casts.
    /// </summary>
    public sealed record Slot(Gain? Hit, Gain? Crit, double PerCast, double CostFactor);

    /// <summary>Slots 0-4; null = the class was never seen using it with a known mana change.</summary>
    public required IReadOnlyList<Slot?> BySlot { get; init; }

    /// <summary>
    /// The own max HP behind the captured gains when the character's level, rank and enhancements were captured, else null. The computed max HP
    /// lacks what a class's passives and auras add (Doom Metal Necro 6,880 in the game, 3,220 computed), which would double its gains.
    /// </summary>
    public required int? OwnMaxHealth { get; init; }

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
        var measures = new Measure?[Slots];
        for (var i = 0; i < Slots; i++)
            if (causes.TryGetValue(ManaCauses.CastPrefix + (i == 0 ? "aa" : "a" + i), out var bucket) &&
                captured.Skills.FirstOrDefault(s => s.Slot == i) is { } skill)
                measures[i] = new Measure(bucket, skill.MpCost, Damages(captured, skill), FlatOnHit(skill.Description));
        var key = ClassProfileKeys.CombatKey(level, rank, signature);
        var ownGear = captured.CombatByProfile?.ContainsKey(key) == true;
        var proportional = IsProportional(measures);
        var classK = proportional ? ClassK(measures) : null;
        var separate = causes.GetValueOrDefault(ManaCauses.Uotls)?.Histogram;
        for (var i = 0; i < Slots; i++)
            slots[i] = measures[i] is { } measure
                ? FillGaps(measure, proportional, classK, ownGear, inOwnPacket: separate?.GetValueOrDefault(measure.FlatOnHit) >= MinSamples)
                : null;
        if (slots[0] is null)
            return null;

        var taken = causes.GetValueOrDefault(ManaCauses.Taken)?.Context;
        var perHitTaken = taken == null ? 0 : FixedGain(taken.ByOwnHpRatio.Where(kv => kv.Key > 0).Select(kv => kv.Value));
        var perDodge = taken?.AllAvoided == null ? 0 : FixedGain([taken.AllAvoided]);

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
            OwnMaxHealth = ownGear ? UsualMaxHealth(captured.Mana.ByCause.Values) : null,
            PerProc = captured.Mana.ByCause.Where(kv => kv.Key.StartsWith(ManaCauses.CastPrefix + "p", StringComparison.Ordinal) && kv.Value.Samples > 0)
                .ToDictionary(kv => kv.Key[ManaCauses.CastPrefix.Length..], kv => PerProcMana(captured, kv.Key[ManaCauses.CastPrefix.Length..], kv.Value), StringComparer.Ordinal),
            TicksPerUse = uses >= MinSamples ? Math.Max(0, ticks) / (double)uses : 0,
            PerMonsterAttack = dodged * perDodge + (1 - dodged) * perHitTaken
        };
    }

    /// <summary>
    /// Average mana of a weapon proc: its gain per hit and per crit, weighted with its results. The plain average of its changes also counts the
    /// procs on a full pool as 0 (FireLord Summoner: 6 per hit and 26 per crit, 2.7 on average), so it is used only without enough hits.
    /// </summary>
    private static double PerProcMana(CapturedClassProfile captured, string proc, CapturedManaBucket bucket)
    {
        var (hits, crits) = (new Kind(bucket, 0, crit: false), new Kind(bucket, 0, crit: true));
        return captured.SkillCombat?.ByActRef.GetValueOrDefault(proc) is { Results: > 0 } results && (hits.Line != null || crits.Line != null)
            ? (results.Hits * (hits.Line != null ? hits.Mean : crits.Mean / CritOverHit) + results.Crits * (crits.Line != null ? crits.Mean : hits.Mean * CritOverHit)) / results.Results
            : bucket.DeltaSum / (double)bucket.Samples;
    }

    private static int? UsualMaxHealth(IEnumerable<CapturedManaBucket> buckets) =>
        buckets.SelectMany(b => b.HpRelTuples ?? []).Where(t => t.Length >= 5 && t[1] > 0).GroupBy(t => t[1])
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault()?.Key;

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

    /// <summary>
    /// The changes of one slot with their costs added back. <paramref name="damages"/>: it hits monsters. <paramref name="flatOnHit"/>: the
    /// fixed mana its text gives.
    /// </summary>
    private sealed class Measure(CapturedManaBucket bucket, int cost, bool damages, int flatOnHit)
    {
        public CapturedManaBucket Bucket => bucket;
        public int Cost => cost;
        public bool Damages => damages;
        public int FlatOnHit => flatOnHit;
        public double CostFactor { get; } = AverageCostFactor(bucket);
        public Kind Hits { get; } = new(bucket, cost, crit: false);
        public Kind Crits { get; } = new(bucket, cost, crit: true);
    }

    /// <summary>The hits or the crits of a slot, with the damage of each: <see cref="Line"/> null with fewer than <see cref="MinSamples"/>.</summary>
    private sealed class Kind
    {
        public Kind(CapturedManaBucket bucket, int cost, bool crit)
        {
            var samples = (bucket.HpRelTuples ?? []).Where(t => t.Length >= 5 && t[0] > 0 && t[1] > 0 && t[2] != 0 == crit)
                .Select(t => (Ratio: t[0] / (double)t[1], Gain: t[3] + Math.Round(cost * (t[4] >= 0 ? t[4] / 1000.0 : 1)))).ToList();
            Line = MeasuredClassMana.Line(samples);
            if (Line == null)
                return;
            Ratio = samples.Average(s => s.Ratio);
            Mean = Math.Max(0, Line is { PerOwnHealth: > 0 } ? samples.Average(s => s.Gain) : Line.Value.Flat); // the constant one, without the passive +3 of some samples
            K = Mean / Ratio / (crit ? CritOverHit : 1);
        }

        public Gain? Line { get; }
        public double Ratio { get; }
        public double Mean { get; }

        /// <summary>Mana of a hit worth the whole own HP (a crit's gain without its 1.5).</summary>
        public double K { get; }
    }

    /// <summary>The slot landed a hit in the captured fights.</summary>
    private static bool Damages(CapturedClassProfile captured, CapturedClassSkill skill) =>
        captured.SkillCombat?.ByActRef.GetValueOrDefault(skill.Slot == 0 ? "aa" : "a" + skill.Slot) is { } use && use.Hits + use.Crits > 0;

    /// <summary>"Recovers 15 mana on hit" (Legion Revenant, Arcana Invoker, Naval Commander's 5, Chaos Avenger's 60).</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\brecovers? (\d+) mana (?:on|per) hit\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex FlatOnHitText();

    internal static int FlatOnHit(string? text) =>
        FlatOnHitText().Match(text ?? "") is { Success: true } match ? int.Parse(match.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture) : 0;

    /// <summary>
    /// Whether the class gains mana in proportion to its damage. A slot whose hits and crits both have data decides: a crit deals a multiple of
    /// a hit's damage, so its mana grows with it, or stays at 1.5 times (the nearer of the two on a log scale). Without such a slot
    /// the class is proportional when a skill gives mana and the slots agree better on K than on the mana itself (Dragon of Time gives 2 mana
    /// on every hit of every skill).
    /// </summary>
    private static bool IsProportional(IReadOnlyList<Measure?> measures)
    {
        var known = measures.OfType<Measure>().ToList();
        var both = known.Where(m => m.Hits.Mean > 0 && m.Crits.Mean > 0).ToList();
        if (both.Count > 0)
            return both.Count(m => m.Crits.Mean / m.Hits.Mean > CritOverHit * Math.Sqrt(m.Crits.Ratio / m.Hits.Ratio)) * 2 > both.Count;

        if (!measures.Skip(1).Any(m => m != null && (m.Hits.Mean > 0 || m.Crits.Mean > 0)))
            return false;
        var gains = known.SelectMany(m => new[] { (m.Hits.K, Mana: m.Hits.Mean), (m.Crits.K, Mana: m.Crits.Mean / CritOverHit) }).Where(k => k.Mana > 0).ToList();
        return gains.Count == 1 || gains.Max(g => g.K) / gains.Min(g => g.K) < gains.Max(g => g.Mana) / gains.Min(g => g.Mana);
    }

    /// <summary>K for a slot without own data: the middle one of the skills, else the auto attack's.</summary>
    private static double? ClassK(IReadOnlyList<Measure?> measures)
    {
        List<double> Of(IEnumerable<Measure?> slots) => [.. slots.OfType<Measure>().SelectMany(m => new[] { m.Hits, m.Crits }).Where(k => k.Mean > 0).Select(k => k.K).Order()];
        var known = Of(measures.Skip(1)) is { Count: > 0 } skills ? skills : Of(measures.Take(1));
        return known.Count == 0 ? null : (known[(known.Count - 1) / 2] + known[known.Count / 2]) / 2;
    }

    /// <summary>
    /// The gains of a slot. In a proportional class a constant gain is kept for the character it was captured with (<paramref name="ownGear"/>:
    /// the server's own rounding is in it), for any other it is K x the damage; a kind without data takes the K of the other kind, and a damaging slot with neither the class's K plus the fixed mana of its text (Legion Revenant's auto attack: its
    /// hits always fill the pool, so only its misses would be left to measure). Crits give 1.5 times both parts.
    /// <paramref name="inOwnPacket"/>: the fixed mana of the text was seen in packets with nothing but the player's mana, apart from the cast
    /// (Arcana Invoker's skill 2: 185 uses that change nothing and 183 packets of +15, crits included).
    /// </summary>
    private static Slot? FillGaps(Measure m, bool proportional, double? classK, bool ownGear, bool inOwnPacket)
    {
        if (m is { FlatOnHit: > 0, Hits.Mean: 0, Crits.Mean: 0 } && inOwnPacket && !proportional)
            return new Slot(new Gain(m.FlatOnHit, 0, 0, 0), new Gain(m.FlatOnHit, 0, 0, 0), 0, m.CostFactor);
        if (!proportional)
            return m.Hits.Line != null || m.Crits.Line != null
                ? new Slot(m.Hits.Line ?? m.Crits.Line!.Value.Times(1 / CritOverHit), m.Crits.Line ?? m.Hits.Line!.Value.Times(CritOverHit), 0, m.CostFactor)
                : PerCast(m.Bucket, m.Cost, m.CostFactor);

        if (m.Hits.Line == null && m.Crits.Line == null)
            return m.Damages && classK is { } k
                ? new Slot(Gain.Proportional(k, m.FlatOnHit), Gain.Proportional(k * CritOverHit, m.FlatOnHit * CritOverHit), 0, m.CostFactor)
                : PerCast(m.Bucket, m.Cost, m.CostFactor);

        Gain Of(Kind own, Kind other, double factor) =>
            own.Line is not { } line ? Gain.Proportional(other.K * factor)
            : line.PerOwnHealth > 0 || ownGear ? line with { PerTarget = true }
            : Gain.Proportional(own.K * factor);
        return new Slot(Of(m.Hits, m.Crits, 1), Of(m.Crits, m.Hits, CritOverHit), 0, m.CostFactor);
    }

    /// <summary>Per slot 0-4, the average Mana Consumption at its casts; null with fewer than <see cref="MinSamples"/>.</summary>
    public static IReadOnlyList<double?> CostFactors(CapturedClassProfile captured) =>
    [
        .. Enumerable.Range(0, Slots).Select(i => captured.Mana?.ByCause.GetValueOrDefault(ManaCauses.CastPrefix + (i == 0 ? "aa" : "a" + i)) is { } bucket &&
            bucket.Context?.ByManaConsumption.Values.Sum(c => c.Samples) >= MinSamples ? AverageCostFactor(bucket) : (double?)null)
    ];

    private static double AverageCostFactor(CapturedManaBucket bucket)
    {
        // $cmc at the casts; intervals from before the first $cmc of a session count as 1, like the client.
        double samples = 0, consumption = 0;
        foreach (var (key, cell) in bucket.Context?.ByManaConsumption ?? [])
        {
            samples += cell.Samples;
            consumption += cell.Samples * (double.TryParse(key, System.Globalization.CultureInfo.InvariantCulture, out var cmc) ? cmc : 1);
        }
        return samples > 0 ? consumption / samples : 1;
    }

    /// <summary>No damage to relate to: the usual change of one cast, else the average one. Null with too few samples.</summary>
    private static Slot? PerCast(CapturedManaBucket bucket, int cost, double costFactor)
    {
        if (bucket.Samples < MinSamples)
            return null;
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
