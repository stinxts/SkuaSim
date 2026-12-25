using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>
/// The healing of a captured class (MeasuredClassDamage.Sustain.cs): direct heals per use, heal ticks over time, drains and HP gains
/// without a visible cause. All rolls use <c>CombatRng</c>.
/// </summary>
public sealed partial class SimWorld
{
    private MeasuredClassDamage.MeasuredDot? _hot;
    private long _hotUntilMs = -1;
    private long _hotChain;

    /// <summary>The class's captured healing; null for an uncaptured class or when the scenario sets its own regeneration.</summary>
    private MeasuredClassDamage.ClassSustain? MeasuredSustain =>
        _ctx.Scenario.Player.RegenPercentPerSecond.HasValue ? null : MeasuredDamage?.Sustain;

    /// <summary>Heals the player, at most to the maximum.</summary>
    private void HealPlayer(double amount, string reason = "class")
    {
        var gained = Alive ? Math.Min(MaxHealth - Health, (int)Math.Round(amount * (1 + ConsumablePercent(Data.SpecStat.HealIn) / 100.0))) : 0;
        if (gained <= 0)
            return;
        Health += gained;
        RecordHeal(Health - gained, reason);
        TotalHealingDone += gained;
    }

    /// <summary>One HP gain that no heal result shows: a landed skill, an avoided attack or a weapon proc.</summary>
    private void ApplyHpGain(MeasuredClassDamage.HpGain? gain)
    {
        if (gain == null || !Alive || gain.Chance < 1 && _ctx.CombatRng.NextDouble() >= gain.Chance)
            return;
        if (gain.OfMissing > 0)
            HealPlayer((MaxHealth - Health) * gain.OfMissing);
        else
            HealPlayer(MaxHealth * (gain.Shares.Count == 1 ? gain.Shares[0].Share : gain.Pick(_ctx.CombatRng.NextDouble())));
        if (gain.LeastOnly)
            Trace.Synthesize($"least-heal:{CurrentClass?.Name.ToLowerInvariant()}",
                $"Class '{CurrentClass?.Name}': the heals of its draining skill always ended at full HP in the captured data, so their full size is unknown. SkuaSim uses the least they gave ({gain.Shares[0].Share:P0} of the max HP).");
    }

    /// <summary>
    /// The HP one use of a slot costs, per target hit when its text says so. The data does not show what happens below the cost, so
    /// SkuaSim lets it leave 1 HP (reported).
    /// </summary>
    private void PayHpCost(int slot, int targetsHit, bool perTarget)
    {
        if (MeasuredSustain is not { } sustain || slot >= sustain.Costs.Count || sustain.Costs[slot] is not { } cost || cost.PerTarget != perTarget || !Alive ||
            cost.Chance < 1 && _ctx.CombatRng.NextDouble() >= cost.Chance)
            return;
        var price = (int)Math.Round(MaxHealth * cost.Share) * targetsHit;
        if (price >= Health)
            Trace.Synthesize($"hp-cost-floor:{CurrentClass?.Name.ToLowerInvariant()}",
                $"Class '{CurrentClass?.Name}': a skill cost more HP than was left. The captured data does not tell what happens then; SkuaSim leaves 1 HP.");
        var paid = Health - Math.Max(1, Health - price);
        Health -= paid;
        if (paid > 0)
            Record.Add(new RunEvent(RunEventKind.HpCost) { Source = RunEvent.Player, Skill = slot, SkillName = SkillNameOf(slot), Amount = paid, HpLeft = Health });
    }

    /// <summary>One use of a slot: its HP cost and direct heal, and any skill puts the class's heal ticks on the player or starts their time again.</summary>
    private void ApplyMeasuredHeals(int slot)
    {
        if (MeasuredSustain is not { } sustain)
            return;
        PayHpCost(slot, 1, perTarget: false);
        if (slot < sustain.BySlot.Count && sustain.BySlot[slot] is { } heal && _ctx.CombatRng.NextDouble() < heal.PerUse)
            HealPlayer(heal.Mean * Pick(heal.Shape) * ConsumableHealing(slot));
        if (slot <= 0 || sustain.Hot is not { } hot)
            return;
        if (!hot.DurationKnown)
            Trace.Synthesize($"hot-duration:{CurrentClass?.Name.ToLowerInvariant()}",
                $"Class '{CurrentClass?.Name}': the captured data does not tell how long its heal over time lasts, assuming {hot.DurationMs / 1000} s after the last skill.");
        var running = _hotUntilMs >= Now && ReferenceEquals(_hot, hot);
        _hotUntilMs = Now + hot.DurationMs;
        if (running)
            return;
        _hot = hot;
        var chain = ++_hotChain;
        _ctx.Clock.Scheduler.ScheduleRecurring(Now + MeasuredClassDamage.MeasuredDot.RoundMs, MeasuredClassDamage.MeasuredDot.RoundMs,
            "hot", () => MeasuredHotEvent(hot, chain), CombatEventOrder.AuraTick);
    }

    private bool MeasuredHotEvent(MeasuredClassDamage.MeasuredDot hot, long chain)
    {
        lock (Sync)
        {
            if (chain != _hotChain)
                return false;
            if (!Alive || Now > _hotUntilMs)
            {
                _hotUntilMs = -1; // the ticks ended: the next skill starts new ones
                return false;
            }
            for (var n = RollCount(hot.TicksPerRound); n > 0; n--)
            {
                AuraTicks++;
                var before = Health;
                HealPlayer(hot.TickMean * Pick(hot.Shape) * ConsumableHealing(-1), "heal over time");
                AuraTickHealing += Health - before;
            }
            return true;
        }
    }
}
