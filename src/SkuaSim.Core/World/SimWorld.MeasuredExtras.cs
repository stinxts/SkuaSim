namespace SkuaSim.Core.World;

/// <summary>
/// What a captured class deals besides the average hit of its skills (MeasuredClassDamage.Variation.cs): weapon procs, DoT ticks
/// that stay on the monster, and the weaker first hits while its stacks build up. All rolls use <c>CombatRng</c>.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>SkuaSim's own value (reported): after this long without a landed hit the built-up stacks are gone.</summary>
    private const int StackFadeMs = 10_000;

    private readonly int[] _rampHits = new int[DamageSourceSlots];
    private string? _rampClass;
    private long _lastLandedMs;

    /// <summary>The stack and hit-to-hit factor of one landed use; it counts for the ramp only when <paramref name="isCrit"/> is false, as captured.</summary>
    private double HitVariationFactor(MeasuredClassDamage.Slot source, int slot, bool isCrit)
    {
        if (_rampClass != CurrentClass?.Name || Now - _lastLandedMs > StackFadeMs)
            ResetStackRamp();
        _rampClass = CurrentClass?.Name;
        _lastLandedMs = Now;
        if (source.Variation is not { } variation)
            return 1;
        var hit = _rampHits[slot];
        if (hit < variation.Ramp.Count)
        {
            Trace.Synthesize("stack-fade", $"Captured classes lose the stacks they built up after {StackFadeMs / 1000} s without a hit (no source gives the time).");
            if (!isCrit)
                _rampHits[slot]++;
            return variation.Ramp[hit];
        }
        return Pick(variation.Shape);
    }

    private void ResetStackRamp() => Array.Clear(_rampHits);

    private double Pick(IReadOnlyList<double> factors) =>
        factors.Count == 0 ? 1 : factors[Math.Min(factors.Count - 1, (int)(_ctx.CombatRng.NextDouble() * factors.Count))];

    /// <summary>A rate as a whole number of times: its whole part, and one more with the chance of the rest.</summary>
    private int RollCount(double rate) => (int)Math.Floor(rate) + (_ctx.CombatRng.NextDouble() < rate - Math.Floor(rate) ? 1 : 0);

    /// <summary>The weapon procs of one landed use: their mana and their damage together.</summary>
    private int RollProcs(MeasuredClassDamage measured, double race, SimMonster monster)
    {
        var buff = OutsideBuff(-1, monster);
        double damage = 0;
        _procHits.Clear();
        foreach (var proc in measured.Procs)
            for (var n = RollCount(proc.PerHit); n > 0; n--)
            {
                GainMana(MeasuredMana?.PerProc.GetValueOrDefault(proc.Id) ?? 0);
                if (proc.Id == MeasuredClassDamage.ClassSustain.HealingProc)
                    ApplyHpGain(MeasuredSustain?.ProcGain);
                if (proc.Damage is not { Expected: > 0 } source || _ctx.CombatRng.NextDouble() < source.AvoidChance - buff.Hit)
                    continue;
                if (proc.Id == "p4")
                    HealPlayer(CombatProfile.HealthVampHeal);
                var isCrit = _ctx.CombatRng.NextDouble() < (source.CritChance > 0 ? source.CritChance + buff.CritChance : 0);
                var hit = (isCrit ? CritDamage(source, buff) : source.HitMean) * CoreStatRatings.RangeFactor(WeaponRangePercent, _ctx.CombatRng.NextDouble()) * race * buff.Damage * (isCrit ? buff.CritMean : 1);
                _procHits.Add(hit);
                damage += hit;
            }
        return (int)Math.Round(damage);
    }

    /// <summary>A skill that landed puts the class's DoTs on the monster, or starts their duration again.</summary>
    private void ApplyMeasuredDot(MeasuredClassDamage measured, SimMonster monster)
    {
        if (measured.Dot is not { } dot || !monster.Alive)
            return;
        if (!dot.DurationKnown)
            Trace.Synthesize($"dot-duration:{CurrentClass?.Name.ToLowerInvariant()}",
                $"Class '{CurrentClass?.Name}': the captured data does not tell how long its DoT lasts, assuming {dot.DurationMs / 1000} s after the last skill.");
        var mine = monster.DotOf(Account);
        var running = mine.UntilMs >= Now && ReferenceEquals(mine.Dot, dot);
        mine.UntilMs = Now + dot.DurationMs;
        if (running)
            return;
        mine.Dot = dot;
        var chain = ++mine.Chain;
        var map = Map;
        _ctx.Clock.Scheduler.ScheduleRecurring(Now + MeasuredClassDamage.MeasuredDot.RoundMs, MeasuredClassDamage.MeasuredDot.RoundMs,
            "dot:" + monster.Name, () => MeasuredDotEvent(monster, dot, chain, map), CombatEventOrder.AuraTick + Math.Max(0, monster.MapID));
    }

    /// <summary>A landed hit leaves its ticks on the monster; the first one starts the rounds.</summary>
    private void ApplyHitDot(MeasuredClassDamage measured, SimMonster monster)
    {
        if (measured.HitTicks is not { } dot || !monster.Alive)
            return;
        var name = CurrentClass?.Name;
        Trace.Synthesize($"dot-per-hit:{name?.ToLowerInvariant()}", $"Class '{name}': the captured ticks do not name their skill, so every landed hit leaves the same DoT, " +
            $"{dot.Ticks} ticks in {dot.Ticks * MeasuredClassDamage.MeasuredDot.RoundMs / 1000} s{(dot.DurationKnown ? "" : " (assumed: no source tells how long it lasts)")}.");
        var mine = monster.DotOf(Account);
        var running = mine.Coming.Count > 0;
        for (var i = 0; i < dot.Ticks; i++)
        {
            if (i == mine.Coming.Count)
                mine.Coming.Add(0);
            mine.Coming[i] += dot.PerHit / dot.Ticks;
        }
        if (running)
            return;
        var chain = ++mine.Chain;
        var map = Map;
        _ctx.Clock.Scheduler.ScheduleRecurring(Now + MeasuredClassDamage.MeasuredDot.RoundMs, MeasuredClassDamage.MeasuredDot.RoundMs,
            "dot:" + monster.Name, () => HitDotEvent(monster, chain, map), CombatEventOrder.AuraTick + Math.Max(0, monster.MapID));
    }

    private bool HitDotEvent(SimMonster monster, long chain, SimMap? map)
    {
        lock (Sync)
        {
            var mine = monster.DotOf(Account);
            if (chain != mine.Chain)
                return false;
            if (!monster.Alive || !Alive || Map != map || mine.Coming.Count == 0)
            {
                mine.Clear();
                return false;
            }
            var damage = mine.Coming[0];
            mine.Coming.RemoveAt(0);
            AuraTicks++;
            DealEffectDamage(monster, (int)Math.Round(damage * (CombatProfile?.GearBoosts.GetRaceMultiplier(monster.Race) ?? 1) * OutsideBuff(-1, monster).Damage));
            return monster.Alive && chain == mine.Chain && mine.Coming.Count > 0;
        }
    }

    private bool MeasuredDotEvent(SimMonster monster, MeasuredClassDamage.MeasuredDot dot, long chain, SimMap? map)
    {
        lock (Sync)
        {
            var mine = monster.DotOf(Account);
            if (chain != mine.Chain)
                return false;
            if (!monster.Alive || !Alive || Map != map || Now > mine.UntilMs)
            {
                mine.UntilMs = -1; // the ticks ended: the next skill that lands starts new ones
                return false;
            }
            double damage = 0;
            for (var n = RollCount(dot.TicksPerRound); n > 0; n--)
            {
                AuraTicks++;
                damage += dot.TickMean * Pick(dot.Shape);
            }
            if (damage > 0)
                DealEffectDamage(monster, (int)Math.Round(damage * (CombatProfile?.GearBoosts.GetRaceMultiplier(monster.Race) ?? 1) * OutsideBuff(-1, monster).Damage));
            return monster.Alive;
        }
    }
}
