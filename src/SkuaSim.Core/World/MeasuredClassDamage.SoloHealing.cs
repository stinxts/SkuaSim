using System.Text.RegularExpressions;
using SkuaSim.Collector.Models;

namespace SkuaSim.Core.World;

/// <summary>The healing of a class that no heal result in the packets shows, from all fight phases of the class sampler.</summary>
public sealed partial class MeasuredClassDamage
{
    /// <summary>
    /// One kind of HP gain, as shares of the own max HP with how often each was seen. <paramref name="Chance"/>: of giving anything.
    /// <paramref name="OfMissing"/>: the gain is this share of the missing HP instead. <paramref name="LeastOnly"/>: only a lower bound is known.
    /// </summary>
    public sealed record HpGain(double Chance, IReadOnlyList<(double Share, long Count)> Shares, double OfMissing = 0, bool LeastOnly = false)
    {
        public static HpGain Fixed(double share, double chance = 1, bool leastOnly = false) => new(chance, [(share, 1)], LeastOnly: leastOnly);

        /// <summary>The share for a roll in [0, 1).</summary>
        public double Pick(double roll)
        {
            var left = roll * Shares.Sum(s => s.Count);
            foreach (var (share, count) in Shares)
                if ((left -= count) < 0)
                    return share;
            return Shares[^1].Share;
        }
    }

    /// <summary>"healing you for half of your missing health", "healing yourself for half of your missing hp" (Dragon of Time, Psionic MindBreaker).</summary>
    [GeneratedRegex(@"\bheal(?:s|ing)? (?:you|yourself) for half of your missing (?:health|hp)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HalfOfMissingText();

    public sealed partial record ClassSustain
    {
        /// <summary>The weapon proc that heals one by one: Dauntless.</summary>
        public const string HealingProc = "p14";

        /// <summary>
        /// What the class sampler's fight phases tell together (2026-12-24, 113 classes):
        /// <list type="bullet">
        /// <item>a gain on one own skill is that skill's (<see cref="CapturedVitals.CastByActRef"/>): Necromancer 27 % (20 of 20 gains), Legion
        /// SwordMaster Assassin 15 % per use of skill 1;</item>
        /// <item>most gains end at full HP and are cut there. A cut gain only says how much it was at least. It is used when no gain was seen
        /// whole, as the highest average of a phase (Legion DoomKnight);</item>
        /// <item>a skill's own HP loss is seen the same way: Doom Metal Necro's "Sacrifice your health" takes 20 % of the max HP, or what is left;</item>
        /// <item>some dodging classes gain 2 % of their max HP for an avoided attack: 11 of 235 did not (Ninja), while others never gain any.</item>
        /// </list>
        /// </summary>
        private sealed record SoloHealing(IReadOnlyList<HpGain?> SlotGains, HpGain? Avoid, HpGain? Proc, IReadOnlyList<string> LifestealProcs, double SharePerSecond, IReadOnlyList<HpCost?> Costs)
        {
            /// <summary>Fewest whole gains of one kind: they repeat the same share, so a few are enough.</summary>
            private const int MinWhole = 5;

            /// <summary>Fewest cut gains of a phase, and the least average share of one: smaller ones may be the passive regeneration.</summary>
            private const int MinCut = 10;
            private const double MinCutShare = 0.02;

            /// <summary>Fewest results of a weapon proc before its healing counts as measured.</summary>
            private const int MinProcs = 50;

            /// <summary>Null when the phases hold neither HP gains per skill nor cut ones (older Collectors): the caller then reads the totals.</summary>
            public static SoloHealing? Of(SamplerView sampler, IReadOnlyList<double> vamp, IReadOnlyList<int> drains, IReadOnlyList<HpCost?> costs)
            {
                var maxHp = MaxHpOf(sampler);
                if (maxHp <= 0 || sampler.Profile.Vitals is not { } vitals)
                    return null;
                // A class whose gains all ended at full HP has none per skill.
                if (vitals.CastByActRef == null && vitals.HpByCause.Values.All(b => b.CensoredSamples == 0))
                    return null;
                var byRef = vitals.CastByActRef ?? new(StringComparer.Ordinal);

                var avoid = AvoidGainOf(vitals.HpByCause.GetValueOrDefault(HpCauses.Taken), maxHp);
                // Gains that may be a skill's although its own results do not show it: cut at full HP, or in one packet with other results.
                var hidden = (vitals.HpByCause.GetValueOrDefault(HpCauses.Cast)?.CensoredSamples ?? 0) + vitals.HpByCause
                    .Where(b => b.Key is HpCauses.Mixed or HpCauses.Hot or HpCauses.Dot || b.Key == HpCauses.Taken && avoid == null).Sum(b => b.Value.UnexplainedGains);
                var slots = new HpGain?[Slots];
                var paid = new HpCost?[Slots];
                for (var i = 0; i < Slots; i++)
                {
                    var uses = sampler.Profile.SkillCombatByProfile.Values.Select(c => c.ByActRef.GetValueOrDefault(Ref(i))).OfType<CapturedSkillUseStats>().ToList();
                    slots[i] = SlotGain(byRef.GetValueOrDefault(HpCauses.Cast + ":" + Ref(i)), costs[i],
                        sampler.Profile.Skills.FirstOrDefault(s => s.Slot == i)?.Description, uses.Sum(s => Math.Min(s.Uses, Landed(s))), hidden);
                    paid[i] = CostOf(byRef.GetValueOrDefault(HpCauses.SelfDamage + ":" + Ref(i)) ?? byRef.GetValueOrDefault(HpCauses.Cast + ":" + Ref(i)), uses.Sum(s => s.Uses), maxHp);
                }
                var results = sampler.Profile.SkillCombatByProfile.Values.SelectMany(c => c.ByActRef).Where(r => r.Key[0] == 'p')
                    .GroupBy(r => r.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(r => r.Value.Results), StringComparer.Ordinal);
                // A draining skill without a whole gain. Another skill that does show them is the drain then (Necromancer: skill 2, not 3).
                if (drains.Count > 0 && drains.All(i => slots[i] == null) && !results.ContainsKey(HealthVampRef) && !ClassSustain.LifestealProcs.Any(results.ContainsKey) &&
                    LeastDrain(sampler, drains, maxHp) is > 0 and var least)
                    foreach (var i in drains)
                        slots[i] = HpGain.Fixed(least, leastOnly: true);

                var proc = SlotGain(byRef.GetValueOrDefault(HpCauses.Cast + ":" + HealingProc), null, null, 0, 0);
                var measured = new List<string>();
                if (proc != null)
                    measured.Add(HealingProc);
                // Elysium (p12): 12 classes with 9,000 procs and not one HP gain on them, most of the time below full HP.
                var elysium = ClassSustain.LifestealProcs[0];
                if (results.GetValueOrDefault(elysium) >= MinProcs && !byRef.ContainsKey(HpCauses.Cast + ":" + elysium) &&
                    vitals.HpByCause.Values.Sum(b => b.ElapsedMs) > vitals.HpByCause.Values.Sum(b => b.CensoredElapsedMs))
                    measured.Add(elysium);

                return new(slots, avoid, proc, measured, Math.Max(
                    UnexplainedPerSecond(sampler.Profile, [], vamp, costsSimulated: true),
                    LeastPerSecond(sampler, avoid != null, maxHp)), paid);
            }

            /// <summary>The max HP of most phases: a buff in some of them does not count.</summary>
            private static int MaxHpOf(SamplerView sampler)
            {
                var seen = sampler.Fights.Select(f => f.Profile.Vitals?.MaxHpSeen ?? 0).Where(hp => hp > 0).Order().ToList();
                return seen.Count == 0 ? 0 : seen[(seen.Count - 1) / 2];
            }

            private static double Middle(int permille) => (permille + CapturedHpBucket.PermilleStep / 2.0) / 1000;

            private static HpGain? SlotGain(CapturedHpBucket? bucket, HpCost? cost, string? text, long landed, long hidden)
            {
                if (bucket == null)
                    return null;
                var gains = bucket.PermilleHistogram.Where(b => b.Key > 0).ToList();
                // 15 % is also the passive regeneration that fell on a cast: only when most gains are that large, they are the skill's.
                var regeneration = gains.Where(b => b.Key is 145 or 150).Sum(b => b.Value);
                if (regeneration * 2 <= gains.Sum(b => b.Value))
                    gains.RemoveAll(b => b.Key is 145 or 150);
                if (gains.Sum(b => b.Value) < MinWhole)
                    return null;
                // The HP cost of the same use is paid on its own, so the gain without it is larger.
                var paid = cost is { PerTarget: false } ? cost.Share : 0;
                // The server sends no HP when it does not change, so a landed use without a gain leaves nothing but the use itself
                // (Darkblood StormKing heals on Shocked targets only: 298 gains and at most 20 more in 556 uses).
                var chance = Math.Min(1, bucket.Gains / (double)Math.Max(1, bucket.Samples));
                if (landed > 0)
                    chance = Math.Min(chance, (bucket.Gains + hidden) / (double)landed);
                return new HpGain(chance, [.. gains.Select(b => (Middle(b.Key) + paid, b.Value))], HalfOfMissingText().IsMatch(text ?? "") ? 0.5 : 0);
            }

            /// <summary>
            /// The HP a skill takes: the largest common loss, because a use at low HP takes only what is left. Every loss changes the HP, so
            /// uses without one cost nothing.
            /// </summary>
            private static HpCost? CostOf(CapturedHpBucket? bucket, long uses, int maxHp)
            {
                if (bucket == null || bucket.Losses < MinWhole || uses <= 0)
                    return null;
                var losses = bucket.PermilleHistogram.Where(b => b.Key < 0).ToList();
                var all = losses.Sum(b => b.Value);
                if (all < MinWhole)
                    return null;
                long most = 0;
                var (bin, count) = losses.First(b => (most += b.Value) * 10 >= all); // ascending: the largest loss first
                var share = count * 5 >= all * 4 ? (bucket.GainSum - bucket.DeltaSum) / (double)bucket.Losses / maxHp : -bin / 1000.0;
                return new HpCost(share, PerTarget: false, Math.Min(1, bucket.Losses / (double)uses));
            }

            /// <summary>What a drain gave at least: the average rise of the own HP per draining use, in the phase where it was highest.</summary>
            private static double LeastDrain(SamplerView sampler, IReadOnlyList<int> drains, int maxHp)
            {
                double best = 0;
                foreach (var (_, phase, _) in sampler.Fights)
                {
                    if (phase.Vitals?.HpByCause.GetValueOrDefault(HpCauses.Cast) is not { } cast)
                        continue;
                    var uses = phase.SkillCombatByProfile.Values.Sum(c => drains.Sum(i => c.ByActRef.GetValueOrDefault(Ref(i))?.Uses ?? 0));
                    // Without any heal result every rise the Collector counted is a drain; uses at full HP are not in that number.
                    var rises = phase.SkillCombatByProfile.Values.Any(c => c.ByActRef.Values.Any(s => s.HealSum > 0)) || phase.Vitals.HpByCause.ContainsKey(HpCauses.Hot)
                        ? uses : Math.Min(uses, phase.Combat.HealEvents);
                    if (rises >= MinCut)
                        best = Math.Max(best, (cast.GainSum + cast.CensoredDeltaSum) / (double)rises / maxHp);
                }
                return best >= MinCutShare ? Math.Min(1, best) : 0;
            }

            /// <summary>
            /// The gain for one avoided attack. Two attacks avoided in one packet give twice as much, so the usual gain is one. A packet with
            /// an avoided attack and no gain is a miss of the monster or a dodge without the heal.
            /// </summary>
            private static HpGain? AvoidGainOf(CapturedHpBucket? taken, int maxHp)
            {
                var bins = taken?.PermilleHistogram.Where(b => b.Key > 0 && b.Key is not (145 or 150)).ToList() ?? [];
                var gains = bins.Sum(b => b.Value);
                var none = Math.Max(taken?.Unchanged ?? 0, taken?.PermilleHistogram.GetValueOrDefault(0) ?? 0);
                if (gains < MinWhole || gains <= none)
                    return null;
                var usual = bins.OrderByDescending(b => b.Value).ThenBy(b => b.Key).First().Key;
                var avoided = bins.Sum(b => b.Value * Math.Max(1, Math.Round(Middle(b.Key) / Middle(usual))));
                var share = taken!.GainSum / avoided / maxHp;
                if (share < usual / 1000.0 || share > (usual + CapturedHpBucket.PermilleStep) / 1000.0)
                    share = Middle(usual); // other gains are in the sum
                return HpGain.Fixed(share, gains / (double)(gains + none));
            }

            /// <summary>
            /// Heals that come with an aura's end (Forgone Conclusion: "heals you based on your damage dealt") and nearly always fill the HP: what
            /// they gave at least per second, in the phase where it was most. The part an attack in the same packet hides is known from its damage.
            /// </summary>
            private static double LeastPerSecond(SamplerView sampler, bool healsOnAvoid, int maxHp)
            {
                double best = 0;
                foreach (var (_, phase, _) in sampler.Fights)
                {
                    if (phase.Vitals?.HpByCause is not { } causes || causes.GetValueOrDefault(HpCauses.Aura) is not { } aura)
                        continue;
                    var regeneration = aura.PermilleHistogram.Where(b => b.Key is 145 or 150).Sum(b => b.Value);
                    var events = aura.Gains - regeneration + aura.CensoredSamples;
                    var healed = aura.GainSum - regeneration * 0.15 * maxHp + aura.CensoredDeltaSum;
                    if (events < MinCut || healed / events < MinCutShare * maxHp)
                        continue;
                    if (!healsOnAvoid && causes.GetValueOrDefault(HpCauses.Taken) is { } taken)
                        healed += Math.Max(0, taken.CensoredDeltaSum - taken.CensoredExplained);
                    // The whole fight: the Collector leaves the longest waits between two HP values out of the elapsed time.
                    var seconds = (phase.BenchRooms ?? []).Values.Sum(r => r.Fights.Windows) * 10 * SamplerView.TimeOverWindows(phase);
                    if (seconds > 0)
                        best = Math.Max(best, healed / maxHp / seconds);
                }
                return best;
            }
        }
    }
}
