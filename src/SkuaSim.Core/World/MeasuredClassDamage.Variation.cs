using SkuaSim.Collector.Models;

namespace SkuaSim.Core.World;

/// <summary>What the captured fights show beyond one average per skill: weapon procs, DoT ticks over time and hits that stacks change.</summary>
public sealed partial class MeasuredClassDamage
{
    /// <summary>
    /// One weapon proc. <paramref name="PerHit"/>: how often it fires per direct use that lands damage (above 1 = more than once).
    /// <paramref name="Damage"/> has an expected damage of 0 for a proc that only buffs.
    /// </summary>
    public sealed record Proc(string Id, double PerHit, Slot? Damage);

    /// <summary>
    /// The class's DoT ticks on a monster. In the 2026-12-13 data (42 classes with ticks) the rate gathers around 5, 10 and 15
    /// ticks per 10 seconds: one tick every 2 seconds for each DoT that is on. A round is those 2 seconds.
    /// Ticks name neither their skill nor their aura when several auras are on, so all DoTs of the class run as one, put on and
    /// refreshed by any skill that lands.
    /// </summary>
    public sealed record MeasuredDot(double TicksPerRound, double TickMean, IReadOnlyList<double> Shape, int DurationMs, bool DurationKnown)
    {
        public const int RoundMs = 2000;

        /// <summary>SkuaSim's own duration for a DoT whose aura could not be told apart (reported): the usual one of the captured ones.</summary>
        public const int AssumedDurationMs = 8000;

        /// <summary>
        /// The rate needs buckets whose time is known and in which no monster died: the fitting ones, else any gear of the class.
        /// Null when there are none.
        /// </summary>
        internal static MeasuredDot? Find(CapturedClassProfile captured, List<(CapturedSkillCombat Combat, double Power)> set,
            List<(CapturedSkillCombat Combat, double Power)> all, double characterPower)
        {
            // An aura that was alone on the monster when a tick came is a DoT of the class; its captured duration counts.
            var duration = (captured.SkillCombat?.DotTicksByAura ?? [])
                .Where(kv => kv.Value.Ticks > 0)
                .Select(kv => captured.Auras.GetValueOrDefault(kv.Key) ?? captured.Auras.Values.FirstOrDefault(a => a.Name == kv.Key))
                .Where(a => a is { TargetScope: "monster", DurationSeconds: > 0 })
                .Select(a => a!.DurationSeconds * 1000).DefaultIfEmpty(0).Max();

            var timed = set.Where(c => WithoutKills(c.Combat) && WindowsCoverBucket(c.Combat)).ToList();
            if (timed.Sum(c => c.Combat.Fights!.Windows) < MinHasteWindows)
                timed = all.Where(c => WithoutKills(c.Combat) && WindowsCoverBucket(c.Combat)).ToList();
            var windows = timed.Sum(c => c.Combat.Fights!.Windows);
            var ticks = timed.Sum(c => c.Combat.DotTicks.Ticks);
            if (windows < MinHasteWindows || ticks == 0)
                return null;
            var mean = timed.Sum(c => c.Combat.DotTicks.Sum / c.Power) / ticks * characterPower;
            var shape = timed.Select(c => c.Combat.DotTicks.Samples).Where(s => s is { Count: > 0 })
                .SelectMany(s => Normalized(s!)).ToList();
            return new MeasuredDot(ticks * (RoundMs / 10_000.0) / windows, mean, shape,
                Math.Max(RoundMs, duration > 0 ? duration : AssumedDurationMs), duration > 0);
        }

        /// <summary>
        /// The same for the heal ticks on the player; their duration comes from the skill texts. When the fitting gear has no
        /// kill-free buckets with ticks, the ticks per skill use are read from its other buckets (a dying monster does not end them)
        /// and only the uses per second from kill-free ones of any gear. Void Highlord: 0.55 ticks per use in thousands of uses,
        /// hardly any in its few kill-free buckets.
        /// </summary>
        internal static MeasuredDot? FindHot(CapturedClassProfile captured, List<(CapturedSkillCombat Combat, double Power)> fitting,
            List<(CapturedSkillCombat Combat, double Power)> all, double characterPower)
        {
            var timed = all.Where(c => WithoutKills(c.Combat) && WindowsCoverBucket(c.Combat)).ToList();
            var windows = timed.Sum(c => c.Combat.Fights!.Windows);
            var uses = fitting.Sum(c => DirectUses(c.Combat));
            var ticks = fitting.Sum(c => c.Combat.HotTicks.Ticks);
            if (windows < MinHasteWindows || uses == 0 || ticks == 0)
                return null;
            var direct = fitting.Where(c => WithoutKills(c.Combat) && WindowsCoverBucket(c.Combat)).ToList();
            if (direct.Sum(c => c.Combat.Fights!.Windows) >= MinHasteWindows && direct.Sum(c => c.Combat.HotTicks.Ticks) is > 0 and var directTicks)
            {
                (fitting, timed, ticks) = (direct, direct, directTicks);
                windows = direct.Sum(c => c.Combat.Fights!.Windows);
                uses = direct.Sum(c => DirectUses(c.Combat));
            }
            var usesPerRound = timed.Sum(c => DirectUses(c.Combat)) * (RoundMs / 10_000.0) / windows;
            var shape = fitting.Select(c => c.Combat.HotTicks.Samples).Where(s => s is { Count: > 0 }).SelectMany(s => Normalized(s!)).ToList();
            var duration = HotDurationMs(captured);
            return new MeasuredDot(ticks / (double)uses * usesPerRound, fitting.Sum(c => c.Combat.HotTicks.Sum / c.Power) / ticks * characterPower, shape,
                Math.Max(RoundMs, duration > 0 ? duration : AssumedDurationMs), duration > 0);
        }
    }

    /// <summary>
    /// How one skill's hits differ beyond the weapon's range, as factors of its average hit, from weapons with a narrow range.
    /// <paramref name="Ramp"/>: the first hits of a fight, while the class builds its stacks up (empty = full damage at once).
    /// <paramref name="Shape"/>: the hits after that, for a skill that alternates between weak and strong ones (empty = all alike).
    /// </summary>
    public sealed record HitVariation(IReadOnlyList<double> Ramp, IReadOnlyList<double> Shape)
    {
        /// <summary>Widest weapon range (± %) whose samples still show what the class does instead of the weapon.</summary>
        public const int MaxWeaponRange = 10;

        public const int MinSamples = 15;
        private const int MaxRamp = 24;

        /// <summary>Both first hits at most this share of the usual hit, in every bucket. 1/3 of the captured slots do it; hardly any starts above 1.1.</summary>
        private const double RampStart = 0.85;

        /// <summary>Relative spread from which the hits are not alike; a ±10 % weapon alone gives 0.06.</summary>
        private const double MinSpread = 0.1;

        internal static HitVariation? Find(IEnumerable<CapturedSkillCombat> buckets, string actRef)
        {
            var samples = buckets.Where(b => b.Weapon is { Range: <= MaxWeaponRange })
                .Select(b => b.ByActRef.GetValueOrDefault(actRef)?.HitSamples).Where(s => s is { Count: >= MinSamples } && s.All(v => v > 0)).ToList();
            if (samples.Count == 0)
                return null;

            var length = Math.Min(MaxRamp, samples.Min(s => s!.Count) / 3);
            var ramp = new List<double>();
            if (samples.All(s => Usual(s!, length) is var usual && s![0] <= RampStart * usual && s[1] <= RampStart * usual))
            {
                double reached = 0;
                for (var i = 0; i < length; i++)
                {
                    reached = Math.Max(reached, samples.Average(s => s![i] / s.Skip(length).Average()));
                    if (reached >= 1)
                        break;
                    ramp.Add(reached);
                }
            }
            var shape = samples.SelectMany(s => Normalized(s!.Skip(length))).ToList();
            if (Math.Sqrt(shape.Average(v => (v - 1) * (v - 1))) < MinSpread)
                shape.Clear();
            return ramp.Count == 0 && shape.Count == 0 ? null : new HitVariation(ramp, shape);
        }

        /// <summary>The average factor of <paramref name="hits"/> hits that start with the ramp.</summary>
        internal double MeanFactor(double hits) =>
            Ramp.Count == 0 || hits <= 0 ? 1 : 1 - Ramp.Take((int)Math.Ceiling(hits)).Sum(f => 1 - f) / Math.Max(hits, Ramp.Count);

        /// <summary>The median after the first hits, so a few very large ones do not make ordinary first hits look weak.</summary>
        private static double Usual(List<int> samples, int skip)
        {
            var rest = samples.Skip(skip).Order().ToList();
            return rest[rest.Count / 2];
        }
    }

    private static IEnumerable<double> Normalized(IEnumerable<int> samples)
    {
        var list = samples.ToList();
        var mean = list.Average();
        return mean > 0 ? list.Select(v => v / mean) : [];
    }
}
