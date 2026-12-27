using SkuaSim.Collector.Models;

namespace SkuaSim.Core.World;

/// <summary>What keeps a captured class alive: its heals, heal ticks, drains and the share of damage it takes at rest.</summary>
public sealed partial class MeasuredClassDamage
{
    /// <summary>
    /// The direct heal of one slot on the player himself. <paramref name="PerUse"/>: at most 1, because the captured heals of a
    /// party skill also count the other players. <paramref name="Shape"/>: the captured heals as factors of their average.
    /// </summary>
    public sealed record SkillHeal(double PerUse, double Mean, IReadOnlyList<double> Shape);

    /// <summary>
    /// The healing of the class, read from the same buckets as its damage. Found on the 2026-12-13 data:
    /// <list type="bullet">
    /// <item>direct heals scale like damage, damage boost included (Pyromancer 2,748 with a +51 % weapon, 1,820 without; Troll
    /// Spellsmith 776 and 502), heal ticks do not scale with the boost (Frostval Barbarian 886 and 886, Dragonslayer 219 and 219);</item>
    /// <item>heal ticks come every 2 s per effect, like DoT ticks (5, 10 or 15 per 10 s);</item>
    /// <item>a drain skill (<c>dsrc</c> Leech…, HPSteal…) sends no heal result: the own HP just rises, by a fixed share of the maximum
    /// (Necromancer 27 %, Legion DoomKnight 36 %).</item>
    /// </list>
    /// The HP a skill costs is in its text (MeasuredClassDamage.SkillTexts.cs).
    /// </summary>
    public sealed partial record ClassSustain
    {
        /// <summary>Slots 0-4; null = the skill was never seen healing.</summary>
        public required IReadOnlyList<SkillHeal?> BySlot { get; init; }

        /// <summary>The HP one use of slots 0-4 costs; null = none that the texts tell.</summary>
        public required IReadOnlyList<HpCost?> Costs { get; init; }

        /// <summary>Slots whose text names an HP cost that cannot be simulated (no size, only in some state, or never seen in the data): reported.</summary>
        public required IReadOnlyList<int> UnknownCosts { get; init; }

        /// <summary>Heal ticks while the class uses its skills; null when it has none or their rate is unknown.</summary>
        public required MeasuredDot? Hot { get; init; }

        /// <summary>
        /// The own HP one landed use of slots 0-4 gives without a heal result in the packets (a drain, a heal on hit); null = none seen.
        /// </summary>
        public required IReadOnlyList<HpGain?> SlotGains { get; init; }

        /// <summary>What an avoided monster attack gives; null = nothing seen. Only from the class sampler.</summary>
        public HpGain? AvoidGain { get; init; }

        /// <summary>What one weapon proc gives (Dauntless, <c>p14</c>); null = not measured. Only from the class sampler.</summary>
        public HpGain? ProcGain { get; init; }

        /// <summary>The lifesteal weapon procs whose real healing the class sampler shows (none at all for <c>p12</c>): the estimate of StatEngine must not count.</summary>
        public IReadOnlyList<string> MeasuredLifestealProcs { get; init; } = [];

        /// <summary>HP gained in combat that no result in the packets explains, as a share of the max HP per second.</summary>
        public required double SharePerSecond { get; init; }

        public bool Heals => BySlot.Any(h => h != null) || Hot != null || SlotGains.Any(g => g != null) || AvoidGain != null || ProcGain != null || SharePerSecond > 0;

        /// <summary>Fewest HP gains before a drain or an unexplained gain is used.</summary>
        public const int MinGains = 15;

        private const string HealthVampRef = "p4";

        /// <summary>Weapon procs whose own lifesteal (StatEngine) would be counted twice: Elysium and Dauntless.</summary>
        private static readonly string[] LifestealProcs = ["p12", "p14"];

        internal static ClassSustain Find(CapturedClassProfile captured, List<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> set,
            List<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> all, List<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> killFree, int tier, DamagePower character, Func<int, string?> source, bool magic, SamplerView? sampler)
        {
            var heals = new SkillHeal?[Slots];
            for (var i = 0; i < Slots; i++)
            {
                // The same widening as the damage: a slot the best buckets hardly used is read from the next ones.
                var buckets = set;
                for (var t = tier; t < 4 && UsesOf(buckets, i) < MinSlotUses; t++)
                    buckets = all.Where(c => c.Tier <= t + 1).ToList();
                heals[i] = HealOf(buckets, i, p => p.For(source(i), magic), character);
            }

            var costs = new HpCost?[Slots];
            var unknownCosts = new List<int>();
            foreach (var skill in captured.Skills.Where(s => s.Slot is >= 0 and < Slots))
            {
                var cost = HpCostOf(skill.Description, out var unknown);
                // The captured skill list can be another class's (ArchPaladin holds Dragon of Time's on 2026-12-13): the class's own
                // HP losses must show the cost.
                if (cost != null && CostWasSeen(sampler?.Profile ?? captured, cost.Share))
                    costs[skill.Slot] = cost;
                else if (unknown || cost != null)
                    unknownCosts.Add(skill.Slot);
            }

            var drains = Enumerable.Range(0, Slots).Where(i => source(i) is { } s && captured.Skills.Any(k => k.Slot == i && k.Damage > 0) &&
                (s.StartsWith("Leech", StringComparison.Ordinal) || s.StartsWith("HPSteal", StringComparison.Ordinal))).ToList();
            var vamp = HealthVampBins(captured);
            var gains = Gains(captured, HpCauses.Cast, vamp);
            double drain = 0;
            if (drains.Count > 0 && gains.Sum(g => g.Count) >= MinGains)
                drain = Median(gains);
            // One phase of the class sampler holds too few HP gains, and most of them end at full HP: all phases together tell more.
            var solo = sampler == null ? null : SoloHealing.Of(sampler, vamp, drains, costs);

            // The HP losses the sampler shows on a skill whose text gives no usable cost.
            for (var i = 0; i < Slots; i++)
                if (costs[i] == null && solo?.Costs[i] is { } seen)
                {
                    costs[i] = seen;
                    unknownCosts.Remove(i);
                }

            return new ClassSustain
            {
                BySlot = heals,
                Costs = costs,
                UnknownCosts = unknownCosts,
                Hot = MeasuredDot.FindHot(captured, all.Where(c => c.Tier <= tier).Select(c => (c.Combat, c.Power.For(null, magic) / c.Power.Boost)).ToList(),
                    killFree.Select(c => (c.Combat, c.Power.For(null, magic) / c.Power.Boost)).ToList(), character.For(null, magic) / character.Boost),
                SlotGains = solo?.SlotGains ?? [.. Enumerable.Range(0, Slots).Select(i => drain > 0 && drains.Contains(i) ? HpGain.Fixed(drain) : null)],
                AvoidGain = solo?.Avoid,
                ProcGain = solo?.Proc,
                MeasuredLifestealProcs = solo?.LifestealProcs ?? [],
                SharePerSecond = solo?.SharePerSecond ?? UnexplainedPerSecond(captured, drains.Count > 0 ? [] : gains, vamp, costs.Any(c => c != null))
            };
        }

        private static bool CostWasSeen(CapturedClassProfile captured, double share) =>
            captured.Vitals?.HpByCause?.GetValueOrDefault(HpCauses.Cast)?.PermilleHistogram
                .Any(b => Math.Abs(b.Key + share * 1000) <= CapturedHpBucket.PermilleStep) == true;

        private static long UsesOf(List<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> set, int slot) =>
            set.Sum(c => c.Combat.ByActRef.GetValueOrDefault(Ref(slot))?.Uses ?? 0);

        private static SkillHeal? HealOf(List<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> set, int slot,
            Func<DamagePower, double> powerOf, DamagePower character)
        {
            long uses = 0, heals = 0;
            double sum = 0;
            var shape = new List<double>();
            foreach (var (_, combat, power) in set)
            {
                if (!combat.ByActRef.TryGetValue(Ref(slot), out var s))
                    continue;
                uses += s.Uses;
                heals += s.HealHits + s.HealCrits;
                sum += s.HealSum / powerOf(power);
                if (s.HealSamples is { Count: > 0 } samples)
                    shape.AddRange(Normalized(samples));
            }
            return heals == 0 || uses == 0 ? null : new SkillHeal(Math.Min(1, heals / (double)uses), sum / heals * powerOf(character), shape);
        }

        /// <summary>
        /// The HP gains of one cause as (share of the max HP, count), without the passive regeneration (15 %) and the Health Vamp
        /// heals, which the simulator gives on their own. The histogram has bins of 5 ‰; their middle is used.
        /// </summary>
        private static List<(double Share, long Count)> Gains(CapturedClassProfile captured, string cause, IReadOnlyList<double> healthVamp)
        {
            if (captured.Vitals?.HpByCause?.GetValueOrDefault(cause)?.PermilleHistogram is not { } histogram)
                return [];
            return histogram.Where(b => b.Key > 0 && b.Key is not (145 or 150))
                .Select(b => (Permille: b.Key + CapturedHpBucket.PermilleStep / 2.0, b.Value))
                .Where(b => healthVamp.All(v => Math.Abs(b.Permille - v) > CapturedHpBucket.PermilleStep))
                .Select(b => (b.Permille / 1000, b.Value)).ToList();
        }

        /// <summary>What one Health Vamp heal was worth with each gear it was captured with, in ‰ of the max HP.</summary>
        private static List<double> HealthVampBins(CapturedClassProfile captured)
        {
            var bins = new SortedSet<double>();
            foreach (var (key, combat) in captured.SkillCombatByProfile!)
            {
                var own = ClassProfileKeys.StatKeyOfSkillKey(key);
                if (combat.ByActRef.ContainsKey(HealthVampRef) && captured.StatsByProfile.GetValueOrDefault(own) is { MaxHealth: > 0 } stats)
                    bins.Add(Math.Round(1000 * HealthVampHeal(DamagePower.Of(WeaponLevelOf(own), stats.AttackPower, stats.SpellPower, 1)) / stats.MaxHealth, 1));
            }
            return bins.ToList();
        }

        private static double Median(List<(double Share, long Count)> gains)
        {
            var half = gains.Sum(g => g.Count) / 2.0;
            foreach (var (share, count) in gains.OrderBy(g => g.Share))
                if ((half -= count) <= 0)
                    return share;
            return 0;
        }

        /// <summary>
        /// Gains on own casts, aura changes and packets without any action, per second of combat with the HP below its maximum (a step
        /// that ends at the maximum is in no bucket). The HP that own casts cost is taken off, at most down to 0, unless every use pays it
        /// on its own (<paramref name="costsSimulated"/>).
        /// </summary>
        private static double UnexplainedPerSecond(CapturedClassProfile captured, List<(double Share, long Count)> castGains, IReadOnlyList<double> healthVamp, bool costsSimulated)
        {
            if (captured.Vitals?.HpByCause is not { Count: > 0 } causes || LifestealProcsDominate(captured))
                return 0;
            var gains = castGains.Concat(Gains(captured, HpCauses.Aura, healthVamp)).Concat(Gains(captured, HpCauses.QuietCombat, healthVamp)).ToList();
            var seconds = causes.Where(c => !c.Key.StartsWith(HpCauses.QuietIdle, StringComparison.Ordinal) &&
                                            !c.Key.StartsWith(HpCauses.QuietUnknown, StringComparison.Ordinal)).Sum(c => c.Value.ElapsedMs) / 1000.0;
            if (seconds <= 0 || gains.Sum(g => g.Count) < MinGains)
                return 0;
            var costs = castGains.Count == 0 || costsSimulated ? 0 : causes.GetValueOrDefault(HpCauses.Cast)?.PermilleHistogram
                .Where(b => b.Key < 0).Sum(b => (b.Key + CapturedHpBucket.PermilleStep / 2.0) / 1000 * b.Value) ?? 0;
            return Math.Max(0, gains.Sum(g => g.Share * g.Count) + costs) / seconds;
        }

        /// <summary>The HP series is not split by gear: when most uses had a lifesteal proc, its gains may be the weapon's.</summary>
        private static bool LifestealProcsDominate(CapturedClassProfile captured)
        {
            long with = 0, total = 0;
            foreach (var combat in captured.SkillCombatByProfile!.Values)
            {
                var uses = DirectUses(combat);
                total += uses;
                if (LifestealProcs.Any(combat.ByActRef.ContainsKey))
                    with += uses;
            }
            return with * 2 > total;
        }
    }

    /// <summary>The captured healing of the class.</summary>
    public required ClassSustain Sustain { get; init; }

    /// <summary>
    /// One Health Vamp proc (<c>p4</c>) heals twice the weapon DPS with both powers, without damage boost or crit. It matches the
    /// 2026-12-13 data within 1 HP: Mage 446, Enforcer and Rustbucket 463, Evolved Shaman 488.
    /// </summary>
    public static double HealthVampHeal(DamagePower power) => 2 * power.Both / power.Boost;

    /// <summary>
    /// The share of damage the class takes with its passives and without its buffs (<c>$cai</c>), the cape's part taken off; null
    /// when it was not captured at a compatible rank. The captured states may hold a buff, so it is the highest value up to 1 that
    /// a third of them show, else the most common one.
    /// </summary>
    public static double? RestingDamageTaken(CapturedClassProfile? captured, int rank)
    {
        var counts = OwnModifiers(captured, rank, "cai", (_, cape) => StatEngine.CapeDamageTaken(cape));
        if (counts.Count == 0)
            return null;
        var total = counts.Values.Sum();
        var resting = counts.Where(c => c.Key <= 1 && c.Value * 3 >= total).Select(c => (double?)c.Key).LastOrDefault();
        return resting ?? counts.OrderByDescending(c => c.Value).ThenByDescending(c => c.Key).First().Key;
    }

    /// <summary>
    /// The class's own all-damage multiplier (<c>$cao</c>) with its passives and without buffs, the items' part taken off; null when it was not captured at a compatible rank. A snapshot is the
    /// last stat packet with that gear, whatever was on at that moment, so some hold a timed buff or a potion. The most common value is the one at rest: for the classes checked it is what
    /// their passives say (ArchPaladin 1.2 in 313 of 335, Blaze Binder 1.1, Yami no Ronin 1.35). With a tie the lowest.
    /// </summary>
    public static double? RestingDamageDone(CapturedClassProfile? captured, int rank)
    {
        var counts = OwnModifiers(captured, rank, "cao", (stats, cape) => stats.ItemStats?.Values.Sum(i => i.GetValueOrDefault("$cao")) ?? StatEngine.CapeDamageDone(cape));
        return counts.Count == 0 ? null : counts.OrderByDescending(c => c.Value).ThenBy(c => c.Key).First().Key;
    }

    /// <summary>How many captured states of a compatible rank show each value of a "$" total without the part of the gear, by value.</summary>
    private static SortedDictionary<double, int> OwnModifiers(CapturedClassProfile? captured, int rank, string stat, Func<CapturedLevelStatSnapshot, int, double> gearPart)
    {
        var counts = new SortedDictionary<double, int>();
        foreach (var (key, stats) in captured?.StatsByProfile ?? [])
        {
            var parts = key.Split('|');
            if (parts.Length < 3 || !int.TryParse(parts[1].AsSpan(1), out var capturedRank) || !RanksCompatible(capturedRank, rank) ||
                stats.Modifiers?.TryGetValue(stat, out var total) != true)
                continue;
            var cape = parts[^1].StartsWith('K') && int.TryParse(parts[^1].AsSpan(1, Math.Max(0, parts[^1].IndexOf(':') - 1)), out var pattern) ? pattern : 0;
            var own = Math.Round(total - gearPart(stats, cape), 2);
            counts[own] = counts.GetValueOrDefault(own) + 1;
        }
        return counts;
    }
}
