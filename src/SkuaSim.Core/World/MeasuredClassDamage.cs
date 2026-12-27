using Skua.Core.Models.Items;
using Skua.Core.Models.Skills;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>
/// The damage each skill of a class really dealt, from the Collector's per-skill buckets
/// (<see cref="CapturedClassProfile.SkillCombatByProfile"/>: level, rank, enhancements and weapon), scaled to the simulated
/// character. It replaces the invented class DPS whenever the class was captured.
/// <para>
/// Scaling: a hit is proportional to the damage boost and to a weapon DPS that depends on the skill's own damage source, not on
/// the class (<see cref="DamagePower"/>). Found by comparing level 1 with level 92-100 weapons of the same gear on the
/// 2026-12-13 data: AP skills follow wDPS (Barber 0.55, expected 0.54; Blaze Binder 0.28, expected 0.30), SP skills mDPS
/// (Cryomancer 0.54 and 0.65, expected 0.60), APSP/SPAP skills both powers (ArchFiend 0.61 and 0.63, expected 0.63; Chaos
/// Shaper 0.69, expected 0.68). Boosts were checked on the
/// 2026-12-13 sampler data: the same class, enhancements and skill with a +51 % weapon and with an unboosted one differ by a
/// median of 0.65-0.68 (1/1.51 = 0.66), two unboosted weapons by 1.00.
/// </para>
/// <para>
/// Which buckets predict another weapon best, checked on the same data (150 fights, damage per use of the other weapons of the
/// same gear): buckets without a kill are off by a median of 5 %, buckets that also hold farm rooms by 17 %. A bucket where the
/// rotation did not run has no class buffs and is left out.
/// </para>
/// <para>
/// The averages were measured while the class's own auras were on, so those auras must not multiply them again. Weapon procs
/// (<c>p…</c>) roll on their own after every direct use that lands damage, and DoT ticks run on the monster over time
/// (<see cref="MeasuredDot"/>). How stacks move a hit is in MeasuredClassDamage.Variation.cs.
/// </para>
/// </summary>
public sealed partial class MeasuredClassDamage
{
    /// <summary>One slot: mean hit and crit on one target, and the chances. <see cref="Measured"/> false = filled from the coefficient.</summary>
    public sealed record Slot(double HitMean, double CritMean, double CritChance, double AvoidChance, long Uses, bool Measured)
    {
        public double Expected => (1 - AvoidChance) * (HitMean * (1 - CritChance) + CritMean * CritChance);

        /// <summary>The part of <see cref="AvoidChance"/> the monster dodges; the rest are misses.</summary>
        public double DodgeChance { get; init; }

        /// <summary>How the hits build up at the start of a fight and differ later; null when nothing was seen beyond the weapon's range.</summary>
        public HitVariation? Variation { get; init; }

        /// <summary>What an area skill deals to each target after the first, as a share of the first one's damage.</summary>
        public double OtherTargets { get; init; } = 1;
    }

    /// <summary>Fewest hits on the first and on the other targets before their difference is used.</summary>
    public const int MinTargetHits = 20;

    /// <summary>
    /// Most area skills hit every target alike: on the 2026-12-13 data 69 of 86 differ by at most 10 %, with a median of 1.00. A few do
    /// not, and repeat it in newer data (Mage's skill 3 0.50, ArchPaladin's 4 0.50, Enforcer's chaining 2 1.79, Rustbucket's 3 1.81).
    /// Differences up to 15 % are taken as chance.
    /// </summary>
    private static double OtherTargetShare(CapturedClassProfile captured, int slot)
    {
        long firstHits = 0, firstSum = 0, hits = 0, sum = 0;
        foreach (var (targets, cell) in captured.SkillCombat?.ByActRef.GetValueOrDefault(Ref(slot))?.ByTargetCount ?? [])
        {
            if (targets < 2)
                continue;
            firstHits += cell.FirstHits;
            firstSum += cell.FirstHitDamageSum;
            hits += cell.Hits - cell.FirstHits;
            sum += cell.HitDamageSum - cell.FirstHitDamageSum;
        }
        if (firstHits < MinTargetHits || hits < MinTargetHits || firstSum == 0)
            return 1;
        var share = sum / (double)hits / (firstSum / (double)firstHits);
        return Math.Abs(share - 1) <= 0.15 ? 1 : share;
    }

    /// <summary>
    /// The three weapon DPS values a skill can scale with, damage boost included: weapon part + AP/10, + SP/10, or + both.
    /// </summary>
    public readonly record struct DamagePower(double Attack, double Spell, double Both, double Boost)
    {
        public static DamagePower Of(int weaponLevel, int attackPower, int spellPower, double boost)
        {
            double attack = CoreStatRatings.WeaponDps(weaponLevel, attackPower), spell = CoreStatRatings.MagicDps(weaponLevel, spellPower);
            return new(attack * boost, spell * boost, (attack + spell - CoreStatRatings.WeaponBaseDps(weaponLevel)) * boost, boost);
        }

        /// <summary>
        /// By the skill's <c>dsrc</c>. BTX and BT1 followed AP in casters too. The other codes (Pyro1, Spell1, Leech1, …) are
        /// undecoded and use the power of the class's category.
        /// </summary>
        public double For(string? source, bool magicClass) => source switch
        {
            not null when source.StartsWith("APSP", StringComparison.Ordinal) || source.StartsWith("SPAP", StringComparison.Ordinal) => Both,
            not null when source.StartsWith("AP", StringComparison.Ordinal) || source is "BTX" or "BT1" => Attack,
            not null when source.StartsWith("SP", StringComparison.Ordinal) => Spell,
            _ => magicClass ? Spell : Attack
        };
    }

    /// <summary>Fewest direct uses a set of buckets needs before it is trusted.</summary>
    public const int MinUses = 40;

    /// <summary>Fewest intervals of a slot for <see cref="SkillHaste"/>. Fewer than <see cref="MinUses"/> is enough: the cooldown is a hard lower limit of each one.</summary>
    public const int MinSkillIntervals = 20;

    /// <summary>Fewest uses of one slot; below it the slot falls back to the next wider set of buckets.</summary>
    public const int MinSlotUses = 5;

    private const int Slots = 5;

    /// <summary>Slots 0-4; null = the class has this skill but no source gives its damage.</summary>
    public required IReadOnlyList<Slot?> BySlot { get; init; }

    /// <summary>
    /// Weapon proc and DoT damage per direct use that deals damage to its target, for the DPS estimate only: the fight deals
    /// <see cref="Procs"/> and <see cref="Dot"/> or <see cref="HitTicks"/> as events of their own.
    /// </summary>
    public required double ExtraPerHit { get; init; }

    /// <summary>The weapon procs, in ordinal order of their <c>p&lt;id&gt;</c>.</summary>
    public required IReadOnlyList<Proc> Procs { get; init; }

    /// <summary>The DoT ticks over time; null when the class has none or no bucket tells their rate.</summary>
    public required MeasuredDot? Dot { get; init; }

    /// <summary>The DoT of a sampler phase with kills: every landed hit leaves ticks on its monster; null otherwise.</summary>
    public required HitDot? HitTicks { get; init; }

    /// <summary>DoT damage per landed use that no ticks over time explain (<see cref="Dot"/> null, and what <see cref="HitTicks"/> leaves over); 0 otherwise.</summary>
    public required double UntimedTicksPerHit { get; init; }

    /// <summary>
    /// The mean haste during the captured fights, own auras included: from the automatic slot 0's uses per second against its
    /// base cooldown, moved by the difference between the character's and the bucket's gear haste. Null when slot 0 is not
    /// automatic or no bucket has enough 10-second windows; the modelled haste then applies.
    /// </summary>
    public required double? Haste { get; init; }

    /// <summary>The class's aura that lets its damaging skills reach more monsters; null without one.</summary>
    public required TargetAura? MoreTargets { get; init; }

    /// <summary>The class's state in which every skill hits one monster only; null without one.</summary>
    public required AreaRemoval? OneTarget { get; init; }

    /// <summary>
    /// The least haste that the captured skill uses prove: a skill used every t ms on average has a cooldown of at most t, so the haste
    /// is at least <c>1 - t / base cooldown</c>. The auto attack can be slower than its own cooldown (ArchFiend: every 1.5 s, while its
    /// skills need 46 % haste), so <see cref="Haste"/> alone would slow the skills down; and a class without an automatic slot 0
    /// (Scion of Flames) has no other measured haste. Null without enough intervals.
    /// </summary>
    public required double? SkillHaste { get; init; }

    /// <summary>
    /// The real time between two auto attacks (ms) when the captured cooldown cannot explain it; null otherwise. See
    /// <see cref="MeasureAutoInterval"/>.
    /// </summary>
    public required int? AutoIntervalMs { get; init; }

    /// <summary>
    /// The captured buckets that <see cref="Haste"/> or <see cref="AutoIntervalMs"/> was read from, with their weight in it. Their ping is
    /// in that pace (<see cref="CapturePing"/>). Empty without a measured pace.
    /// </summary>
    public required IReadOnlyList<(CapturedSkillCombat Combat, double Weight)> PaceSources { get; init; }

    /// <summary>
    /// Fewest same-target intervals for <see cref="AutoIntervalMs"/>. Resampling the 2026-12-16 histograms, the median of 100 intervals
    /// stays below 1.2 x the cooldown for every class with a sound cooldown; with 20 it reaches 1.45.
    /// </summary>
    public const int MinAutoIntervals = 100;

    /// <summary>
    /// A median interval above this many cooldowns contradicts the cooldown. On the 2026-12-16 data 107 of 108 classes are at
    /// 1.02 or less, one is at 5.2.
    /// </summary>
    public const double ContradictedCooldown = 1.5;

    /// <summary>Fewest 10-second windows for a measured haste.</summary>
    public const int MinHasteWindows = 12;

    /// <summary>
    /// Least share of a bucket's damage that its 10-second windows must hold before uses and windows may be divided.
    /// Collectors before 1.9 recorded uses without windows; a bucket that also has such uses shows too many per second. On the
    /// 2026-12-13 data the mixed buckets are at 0.10-0.64 and all others at 0.87 or more.
    /// </summary>
    public const double MinWindowCoverage = 0.8;

    /// <summary>False when part of the bucket was recorded without 10-second windows, so its uses have no known duration.</summary>
    public static bool WindowsCoverBucket(CapturedSkillCombat combat) =>
        combat.Fights is { Windows: > 0 } fights &&
        fights.WindowDamageSum >= MinWindowCoverage * (combat.DotTicks.Sum + combat.ByActRef.Values.Sum(s => (double)s.DamageSum));

    /// <summary>Which buckets were used, for the report.</summary>
    public required string Basis { get; init; }

    /// <summary>True when the buckets have other enhancements than the character.</summary>
    public required bool Scaled { get; init; }

    /// <summary>How much harder the character hits than the captured ones did (gear and weapon boost), averaged over the uses.</summary>
    public required double PowerScale { get; init; }

    private static string Ref(int slot) => slot == 0 ? "aa" : "a" + slot;

    private static long Landed(CapturedSkillUseStats s) => s.Hits + s.Crits;

    /// <summary>
    /// The buckets that fit the character best, each normalized to one unit of damage power: exact gear and weapon, the same
    /// gear, the same enhancement patterns, the same weapon enhancement, any gear; always a compatible rank. Null when the
    /// class has no usable bucket.
    /// <para>
    /// One phase of the class sampler as <paramref name="captured"/>: its hits and DoT damage per use are its own, <paramref name="wider"/>
    /// (all phases) fills the slots it hardly used and gives the per-class facts, and <paramref name="steady"/> (the kill-free phase) the
    /// attack pace and the hit-to-hit variation, which need fights without a kill. <paramref name="sampler"/>: the class sampler's view when
    /// <paramref name="captured"/> comes from it, for the healing no result in the packets shows.
    /// </para>
    /// </summary>
    public static MeasuredClassDamage? Find(
        CapturedClassProfile? captured, int level, int rank, string signature, int weaponId, bool magic,
        DamagePower characterPower, double critMultiplier, double gearHaste, ClassCategory category,
        IReadOnlyList<SkillInfo> skills, GameDataCatalog catalog, CapturedClassProfile? wider = null, CapturedClassProfile? steady = null, SamplerView? sampler = null)
    {
        if (captured?.SkillCombatByProfile is not { Count: > 0 } || characterPower.Attack <= 0)
            return null;
        wider ??= captured;

        var statKey = ClassProfileKeys.StatKey(level, rank, signature);
        var skillKey = ClassProfileKeys.SkillKey(level, rank, signature, weaponId);
        var patterns = ClassProfileKeys.PatternsOnly(signature);
        var weaponPattern = patterns.Split('|')[0];
        var maxRef = skills.Count;
        string? Source(int slot) => captured.Skills.FirstOrDefault(s => s.Slot == slot)?.DamageSource;

        (List<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> Damage, List<(int Tier, CapturedSkillCombat Combat, double GearHaste)> Haste) Buckets(CapturedClassProfile of)
        {
            var candidates = new List<(int Tier, CapturedSkillCombat Combat, DamagePower Power)>();
            var hasteSources = new List<(int Tier, CapturedSkillCombat Combat, double GearHaste)>();
            // Ordinal key order, so sums never depend on the dictionary's insertion order.
            foreach (var (key, combat) in of.SkillCombatByProfile.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var own = ClassProfileKeys.StatKeyOfSkillKey(key);
                var parts = own.Split('|', 3);
                if (parts.Length != 3 || !int.TryParse(parts[0], out var capturedLevel) ||
                    !int.TryParse(parts[1].AsSpan(1), out var capturedRank) || !RanksCompatible(capturedRank, rank))
                    continue;
                if ((PowerOf(of, own, key, catalog) ?? (key == skillKey ? characterPower : null)) is not { } power) // the same gear needs no scaling
                    continue;
                var sig = parts[2];
                var tier = key == skillKey ? 0
                    : own == statKey ? 1
                    : ClassProfileKeys.PatternsOnly(sig) == patterns ? 2
                    : sig.Split(':')[0] == weaponPattern ? 3
                    : 4;
                candidates.Add((tier, combat, power));
                // The same enhancements give the same haste: a difference would only be the auras in the captured stat snapshot, which the pace already holds.
                hasteSources.Add((tier, combat, own == statKey || of.StatsByProfile?.GetValueOrDefault(own) is not { } stats ? gearHaste : CoreStatRatings.Apply(category, capturedLevel,
                    new PrimaryStats(stats.Strength, stats.Endurance, stats.Dexterity, stats.Intellect, stats.Wisdom, stats.Luck)).Haste));
            }
            if (candidates.Where(c => RotationRan(c.Combat)).Sum(c => DirectUses(c.Combat)) >= MinUses)
            {
                candidates.RemoveAll(c => !RotationRan(c.Combat));
                hasteSources.RemoveAll(s => !RotationRan(s.Combat));
            }
            return (candidates, hasteSources);
        }

        var (candidates, hasteSources) = Buckets(captured);
        var wide = wider == captured ? candidates : Buckets(wider).Damage;
        var killFree = candidates;
        if (steady != null && Buckets(steady) is var free && free.Damage.Any(c => WithoutKills(c.Combat)))
            (killFree, hasteSources) = free;

        for (var tier = 0; tier <= 4; tier++)
        {
            var all = candidates.Where(c => c.Tier <= tier).ToList();
            if (all.Sum(c => DirectUses(c.Combat)) < MinUses)
                continue;
            // The character's own gear and weapon is taken as it is; other buckets only when no monster died in them, if possible.
            var set = all.Where(c => c.Tier == 0 || WithoutKills(c.Combat)).ToList();
            if (set.Sum(c => DirectUses(c.Combat)) < MinUses)
                set = all;

            var slots = new Slot?[Slots];
            for (var i = 0; i < Slots; i++)
            {
                if (i >= maxRef)
                    continue;
                // A slot the best buckets hardly used is read from the wider sets.
                slots[i] = Measure(set, Ref(i), characterPower, p => p.For(Source(i), magic), critMultiplier);
                for (var t = tier; t <= 4 && slots[i] == null; t++)
                    slots[i] = Measure(candidates.Where(c => c.Tier <= t), Ref(i), characterPower, p => p.For(Source(i), magic), critMultiplier);
                for (var t = tier; t <= 4 && slots[i] == null && wide != candidates; t++)
                    slots[i] = Measure(wide.Where(c => c.Tier <= t), Ref(i), characterPower, p => p.For(Source(i), magic), critMultiplier);
            }
            FillFromCoefficients(slots, skills, critMultiplier);
            for (var i = 0; i < Slots; i++)
                if (slots[i] is { Measured: true, HitMean: > 0 } slot &&
                    HitVariation.Find(killFree.Where(c => WithoutKills(c.Combat)).Select(c => c.Combat), Ref(i)) is { } variation)
                {
                    // The captured average already holds the weak first hits, one ramp per bucket: the full hit is a little larger.
                    var hits = set.Select(c => c.Combat.ByActRef.GetValueOrDefault(Ref(i))?.Hits ?? 0).Where(h => h > 0).DefaultIfEmpty(0).Average();
                    var full = 1 / variation.MeanFactor(hits);
                    slots[i] = slot with { HitMean = slot.HitMean * full, CritMean = slot.CritMean * full, Variation = variation };
                }

            for (var i = 0; i < Slots; i++)
                if (slots[i] is { } slot)
                    slots[i] = slot with { OtherTargets = OtherTargetShare(wider, i) };

            double ticks = 0;
            long uses = 0;
            foreach (var (_, combat, power) in set)
            {
                ticks += combat.DotTicks.Sum / power.For(null, magic);
                uses += DirectUses(combat);
            }
            var landed = Math.Max(1, LandedUses(set, slots));
            var paceSources = new List<(CapturedSkillCombat Combat, double Weight)>();
            var autoInterval = MeasureAutoInterval(wider, hasteSources.Select(s => s.Combat), skills, paceSources);
            var ticksPerHit = ticks / landed * characterPower.For(null, magic);
            var procs = set.SelectMany(c => c.Combat.ByActRef.Keys).Where(k => k.StartsWith('p')).Distinct().Order(StringComparer.Ordinal)
                .Select(id => new Proc(id, set.Sum(c => c.Combat.ByActRef.GetValueOrDefault(id)?.Uses ?? 0) / landed,
                    Measure(set, id, characterPower, p => p.For(null, magic), critMultiplier, minUses: 1)))
                .Where(p => p.PerHit > 0).ToList();
            // A sampler phase with kills has its ticks per landed hit, which lack what deaths cut off: HitDot adds that back. With the rate of
            // the fight without kills, at full strength from the start, the mean DPS error of the farm rooms was 22 instead of 15 % (96 rooms, 2026-12-23).
            var dot = ticks <= 0 || steady != null && !set.Any(c => WithoutKills(c.Combat)) ? null : MeasuredDot.Find(wider,
                set.Select(c => (c.Combat, c.Power.For(null, magic))).ToList(),
                killFree.Select(c => (c.Combat, c.Power.For(null, magic))).ToList(), characterPower.For(null, magic));
            var hitTicks = dot != null || ticks <= 0 || steady == null ? null : HitDot.Find(wider,
                set.Select(c => (c.Combat, c.Power.For(null, magic))).ToList(), killFree.Select(c => (c.Combat, c.Power.For(null, magic))).ToList(), slots, characterPower.For(null, magic));
            return new MeasuredClassDamage
            {
                BySlot = slots,
                ExtraPerHit = ticksPerHit + procs.Sum(p => p.PerHit * (p.Damage?.Expected ?? 0)),
                Procs = procs,
                Dot = dot,
                HitTicks = hitTicks,
                UntimedTicksPerHit = dot == null ? ticksPerHit * (hitTicks?.Rest ?? 1) : 0,
                Sustain = ClassSustain.Find(captured, set, candidates, killFree, tier, characterPower, Source, magic, sampler),
                // The haste is read from the same cooldown, so a wrong cooldown makes it wrong too.
                Haste = autoInterval == null ? MeasureHaste(wider, hasteSources, tier, gearHaste, skills, paceSources) : null,
                MoreTargets = TargetAuraOf(captured),
                OneTarget = AreaRemovalOf(captured),
                SkillHaste = MeasureSkillHaste(hasteSources, tier, gearHaste, skills),
                AutoIntervalMs = autoInterval,
                PaceSources = paceSources,
                Scaled = tier >= 2,
                PowerScale = set.Sum(c => DirectUses(c.Combat) * characterPower.For(null, magic) / c.Power.For(null, magic)) / uses,
                Basis = $"{uses:N0} captured uses, " + tier switch
                {
                    0 => "same enhancements and weapon",
                    1 => "same enhancements, other weapons scaled by their damage boost",
                    2 => "same enhancement patterns, scaled by weapon DPS and damage boost",
                    3 => "same weapon enhancement but other armor enhancements, scaled by weapon DPS and damage boost",
                    _ => "other enhancements, scaled by weapon DPS and damage boost"
                }
            };
        }
        return null;
    }

    /// <summary>
    /// In order: kill-free buckets of the matched gear, kill-free buckets of any gear, then the class's slot 0 intervals on an
    /// unchanged target. Buckets with kills are not used: their rate includes the time between two monsters.
    /// </summary>
    private static double? MeasureHaste(CapturedClassProfile captured, List<(int Tier, CapturedSkillCombat Combat, double GearHaste)> sources,
        int firstTier, double gearHaste, IReadOnlyList<SkillInfo> skills, List<(CapturedSkillCombat Combat, double Weight)> pace)
    {
        if (skills.Count == 0 || !skills[0].Auto || skills[0].Cooldown <= 0)
            return null;
        double cooldown = skills[0].Cooldown;
        for (var tier = firstTier; tier <= 4; tier++)
        {
            double weighted = 0;
            long windows = 0;
            foreach (var (_, combat, bucketHaste) in sources.Where(s => s.Tier <= tier))
            {
                // Short buckets have more uses outside their windows than inside: their rate would be too high.
                if (combat.Fights is not { Fights: 0, Windows: >= MinHasteWindows } fights || !WindowsCoverBucket(combat) ||
                    !combat.ByActRef.TryGetValue(Ref(0), out var auto) || auto.Uses == 0)
                    continue;
                var haste = Math.Clamp(1 - fights.Windows * 10_000.0 / auto.Uses / cooldown, 0, CoreStatRatings.HasteCap);
                weighted += (haste + gearHaste - bucketHaste) * fights.Windows;
                windows += fights.Windows;
                pace.Add((combat, fights.Windows));
            }
            if (windows > 0)
                return Math.Clamp(weighted / windows, CoreStatRatings.HasteFloor, CoreStatRatings.HasteCap);
        }

        if (captured.SkillCombat?.ByActRef.TryGetValue(Ref(0), out var all) != true || all!.IntervalHistograms is not { } histograms)
            return null;
        double sum = 0;
        long count = 0;
        foreach (var split in new[] { CapturedSkillUseStats.IntervalSplits.Same, CapturedSkillUseStats.IntervalSplits.Haste })
            if (histograms.TryGetValue(split, out var histogram))
                foreach (var (bin, n) in histogram.Where(h => h.Key >= cooldown * 0.4 && h.Key <= cooldown * 1.5)) // longer = not attacking
                {
                    sum += (double)bin * n;
                    count += n;
                }
        if (count < MinUses)
            return null;
        pace.Add((captured.SkillCombat, 1));
        return Math.Clamp(1 - sum / count / cooldown, 0, CoreStatRatings.HasteCap);
    }

    /// <summary>
    /// <see cref="SkillHaste"/>: the best bound of the slots, from the kill-free buckets of the nearest gear. A bound above the haste cap is
    /// no haste (a cooldown reset or a wrong cooldown), so that slot tells nothing.
    /// </summary>
    private static double? MeasureSkillHaste(List<(int Tier, CapturedSkillCombat Combat, double GearHaste)> sources, int firstTier, double gearHaste, IReadOnlyList<SkillInfo> skills)
    {
        for (var tier = firstTier; tier <= 4; tier++)
        {
            double? best = null;
            foreach (var (_, combat, bucketHaste) in sources.Where(s => s.Tier <= tier && WithoutKills(s.Combat)))
                for (var i = 0; i < Math.Min(Slots, skills.Count); i++)
                {
                    if (skills[i].Auto || skills[i].Cooldown <= 0 || combat.ByActRef.GetValueOrDefault(Ref(i)) is not { IntervalSamples: >= MinSkillIntervals } uses)
                        continue;
                    var least = 1 - (double)uses.IntervalSumMs / uses.IntervalSamples / skills[i].Cooldown;
                    if (least > 0 && least <= CoreStatRatings.HasteCap)
                        best = Math.Max(best ?? 0, Math.Clamp(least + gearHaste - bucketHaste, 0, CoreStatRatings.HasteCap));
                }
            if (best != null)
                return best;
        }
        return null;
    }

    /// <summary>
    /// The automatic slot 0's real pace when its intervals on an unchanged target contradict its cooldown. Haste only shortens the
    /// cooldown (a slow lengthens it, for a short time), so a median far above the cooldown means that something else sets the pace.
    /// The value is the mean over the 10-second windows of the kill-free buckets, else that median.
    /// </summary>
    private static int? MeasureAutoInterval(CapturedClassProfile captured, IEnumerable<CapturedSkillCombat> buckets, IReadOnlyList<SkillInfo> skills,
        List<(CapturedSkillCombat Combat, double Weight)> pace)
    {
        if (skills.Count == 0 || !skills[0].Auto || skills[0].Cooldown <= 0 ||
            captured.SkillCombat?.ByActRef.GetValueOrDefault(Ref(0))?.IntervalHistograms?.GetValueOrDefault(CapturedSkillUseStats.IntervalSplits.Same) is not { } same)
            return null;
        var count = same.Values.Sum();
        if (count < MinAutoIntervals)
            return null;
        long seen = 0;
        var median = same.First(h => (seen += h.Value) * 2 >= count).Key; // sorted by interval
        if (median <= ContradictedCooldown * skills[0].Cooldown)
            return null;
        long windows = 0, uses = 0;
        foreach (var combat in buckets)
            if (combat.Fights is { Fights: 0, Windows: >= MinHasteWindows } fights && WindowsCoverBucket(combat) &&
                combat.ByActRef.TryGetValue(Ref(0), out var auto) && auto.Uses > 0)
            {
                windows += fights.Windows;
                uses += auto.Uses;
                pace.Add((combat, auto.Uses));
            }
        if (uses == 0)
            pace.Add((captured.SkillCombat, 1));
        return uses > 0 ? (int)Math.Round(windows * 10_000.0 / uses) : median;
    }

    /// <summary>Fights long enough to build the class's buffs up: the monster never died.</summary>
    private static bool WithoutKills(CapturedSkillCombat combat) => combat.Fights is { Fights: 0, Windows: > 0 };

    /// <summary>False for a bucket of auto attacks with hardly any skill: the buffs of the class's own skills are missing in it.</summary>
    internal static bool RotationRan(CapturedSkillCombat combat)
    {
        var autos = combat.ByActRef.TryGetValue(Ref(0), out var auto) ? auto.Uses : 0;
        var skills = DirectUses(combat) - autos;
        return skills > 0 && skills * 10 >= autos;
    }

    /// <summary>The direct uses of the buckets that dealt damage themselves, by the measured avoid chance of each slot.</summary>
    private static double LandedUses(IEnumerable<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> set, IReadOnlyList<Slot?> slots)
    {
        double sum = 0;
        foreach (var (_, combat, _) in set)
            for (var i = 0; i < Slots; i++)
                if (slots[i] is { Expected: > 0 } slot && combat.ByActRef.TryGetValue(Ref(i), out var s))
                    sum += s.Uses * (1 - slot.AvoidChance);
        return sum;
    }

    internal static long DirectUses(CapturedSkillCombat combat)
    {
        long sum = 0;
        for (var i = 0; i < Slots; i++)
            if (combat.ByActRef.TryGetValue(Ref(i), out var s))
                sum += s.Uses;
        return sum;
    }

    private static bool RanksCompatible(int captured, int wanted) => captured == 0 || Group(captured) == Group(wanted);

    private static int Group(int rank) => rank >= 10 ? 2 : rank >= 4 ? 1 : 0;

    /// <summary>Damage power of a bucket: the client's weapon DPS for its stats times the weapon's damage boost. Null when its stats are unknown.</summary>
    private static DamagePower? PowerOf(CapturedClassProfile captured, string statKey, string skillKey, GameDataCatalog catalog)
    {
        if (captured.StatsByProfile == null || !captured.StatsByProfile.TryGetValue(statKey, out var stats))
            return null;
        var boost = 1.0;
        var cut = skillKey.LastIndexOf("|I", StringComparison.Ordinal);
        if (cut > 0 && int.TryParse(skillKey.AsSpan(cut + 2), out var id) && catalog.Captured.Items.TryGetValue(id, out var item) &&
            !string.IsNullOrWhiteSpace(item.Meta))
            boost = StatEngine.EvaluateGearBoosts([new InventoryItem { Meta = item.Meta, Equipped = true }]).DamageAllMultiplier;
        return DamagePower.Of(WeaponLevelOf(statKey), stats.AttackPower, stats.SpellPower, boost);
    }

    /// <summary>The weapon's enhancement level in a stat key (<c>W{pattern}:{level}|…</c>), at least 1.</summary>
    private static int WeaponLevelOf(string statKey)
    {
        var weapon = statKey.Split('|')[2];
        return int.TryParse(weapon[(weapon.IndexOf(':') + 1)..], out var level) && level > 0 ? level : 1;
    }

    private static Slot? Measure(IEnumerable<(int Tier, CapturedSkillCombat Combat, DamagePower Power)> set, string actRef,
        DamagePower character, Func<DamagePower, double> powerOf, double critMultiplier, int minUses = MinSlotUses)
    {
        long uses = 0, hits = 0, crits = 0, avoided = 0, dodged = 0;
        double hitSum = 0, critSum = 0;
        foreach (var (_, combat, power) in set)
        {
            if (!combat.ByActRef.TryGetValue(actRef, out var s))
                continue;
            var unit = powerOf(power);
            uses += s.Uses;
            hits += s.Hits;
            crits += s.Crits;
            avoided += s.Misses + s.Dodges;
            dodged += s.Dodges;
            hitSum += s.HitDamageSum / unit;
            critSum += s.CritDamageSum / unit;
        }
        if (uses < minUses)
            return null;
        var landed = hits + crits;
        if (landed == 0)
            return new Slot(0, 0, 0, 0, uses, true); // used and never dealt damage: a buff, heal or pure DoT skill
        var hit = hits > 0 ? hitSum / hits : critSum / crits / critMultiplier;
        var crit = crits > 0 ? critSum / crits : hit * critMultiplier;
        var characterPower = powerOf(character);
        return new Slot(hit * characterPower, crit * characterPower, crits / (double)landed, avoided / (double)(landed + avoided), uses, true) { DodgeChance = dodged / (double)(landed + avoided) };
    }

    /// <summary>An uncaptured slot: its sAct damage coefficient times what the class's measured skills deal per coefficient.</summary>
    private static void FillFromCoefficients(Slot?[] slots, IReadOnlyList<SkillInfo> skills, double critMultiplier)
    {
        double hit = 0, coefficient = 0, crit = 0, avoid = 0;
        long uses = 0;
        for (var i = 0; i < slots.Length; i++)
            if (slots[i] is { Measured: true, HitMean: > 0 } s && skills[i].Damage > 0)
            {
                hit += s.HitMean * s.Uses;
                coefficient += skills[i].Damage * s.Uses;
                crit += s.CritChance * s.Uses;
                avoid += s.AvoidChance * s.Uses;
                uses += s.Uses;
            }
        for (var i = 0; i < slots.Length && i < skills.Count; i++)
        {
            if (slots[i] != null || uses == 0 || skills[i].Damage == 0)
                continue;
            var mean = skills[i].Damage < 0 ? 0 : hit / coefficient * skills[i].Damage;
            slots[i] = new Slot(mean, mean * critMultiplier, crit / uses, avoid / uses, 0, false);
        }
    }
}
