namespace SkuaSim.Core.World;

/// <summary>
/// Event-driven combat (Phase 1 stage B1). Combat is a set of scheduled events instead of one 1 s tick:
/// <list type="bullet">
/// <item>one recurring event per damage source (slot 0, the auto attack, and skills 1-4), each dealing its own part of
/// the class DPS (<see cref="DamageSourceSplit"/>) with its own damage and crit roll;</item>
/// <item>a combat upkeep event per round (combat flag, heal per second, regen) that also starts the target's attacks;</item>
/// <item>the targeted monster's attacks as their own chain, at the monster's real attack interval instead of the next
/// player tick.</item>
/// </list>
/// Since B2 each source fires at its real cadence (SimWorld.Cooldowns.cs: the auto attack timer, Skua's executor
/// polls, cooldown × haste, the global cooldown, mana) and one use deals its part of the class DPS times the time
/// between its uses; only the class-level block keeps the 1 s round. Auras, DoT/HoT ticks and the evaluated rotation
/// rules (B3) live in SimWorld.Auras.cs and SimWorld.Rules.cs.
/// Determinism: events at the same virtual millisecond run in (time, <see cref="CombatEventOrder"/> key, creation
/// order); all rolls use the per-domain streams (<c>CombatRng</c> for the player, <c>MonsterRng</c> for monsters) and
/// every handler runs under <see cref="Sync"/>.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// Stable order keys of the combat events that fall on the same millisecond (<see cref="Runtime.SimScheduler"/>).
    /// Ordinary world events (respawns, drops, quest watchers) use key 0 and run first. Within a round: upkeep, then
    /// the monster's attack (the old tick also let the target hit back in the round that killed it), then the
    /// player's sources in slot order.
    /// </summary>
    public static class CombatEventOrder
    {
        // The server's HP/mana regeneration tick (SimWorld.Rest.cs), before the combat events of the same millisecond.
        public const long PassiveRegen = 500_000;
        public const long PlayerUpkeep = 1_000_000;
        public const long MonsterAttack = 2_000_000; // + MapID
        public const long PlayerSource = 3_000_000;  // + slot (0 = the auto attack timer, 5 = the class-level block)
        // Skua's skill executor poll: before the auto attack of the same millisecond, so a rotation entry for slot 0 can
        // pass when the auto attack becomes ready (SimWorld.Cooldowns.cs, ExecutorPollEvent).
        public const long PlayerExecutor = 2_999_000;
        // Aura ticks (DoT/HoT, OnTick effects; B3) after the player's sources of the same millisecond, + the aura's order.
        public const long AuraTick = 4_000_000;
        // Delayed class effects (B3).
        public const long DelayedEffect = 5_000_000;
    }

    private SimMonster? _lastInvulnerableNote;
    private long _combatGeneration;
    private SimMonster? _attackingMonster;
    private long _monsterAttackChain;

    /// <summary>
    /// Starts a combat: the upkeep on the 1 s round, the auto attack timer (first hit now, as the client attacks on
    /// approach), Skua's skill executor poll and the class-level block (1 s, only used when no firing skill has a known
    /// damage). A new generation and new chain ids make any event left over from an earlier combat stop by itself.
    /// </summary>
    private void StartCombatEvents()
    {
        var generation = ++_combatGeneration;
        var first = Now + CombatRoundMs;
        var scheduler = _ctx.Clock.Scheduler;
        scheduler.ScheduleRecurring(first, CombatRoundMs, "combat:upkeep", () => CombatUpkeepEvent(generation), CombatEventOrder.PlayerUpkeep);
        scheduler.ScheduleRecurring(first, CombatRoundMs, "combat:classblock", () => PlayerSourceEvent(generation, ClassBlockSource),
            CombatEventOrder.PlayerSource + ClassBlockSource);
        _autoAttackChainActive = false;
        _executorChainActive = false;
        _autoAttackChain++;
        _executorChain++;
        EnsureAutoAttackChain(firstHitNow: true);
        EnsureExecutorChain();
    }

    /// <summary>The current combat target, or false (and the combat ends) when the player cannot fight it any more.</summary>
    private bool TryCombatTarget(long generation, out SimMonster target)
    {
        target = null!;
        if (generation != _combatGeneration)
            return false;
        var current = Target;
        if (!Alive || current == null || !current.Alive || !Eq(current.Cell, Cell))
        {
            if (current != null && !current.Alive)
            {
                Target = null;
                AutoAttacking = false;
            }
            _combatTickerActive = false;
            return false;
        }
        target = current;
        return true;
    }

    private bool CombatUpkeepEvent(long generation)
    {
        lock (Sync)
        {
            if (!TryCombatTarget(generation, out var target))
                return false;
            target.Engaged = true;
            InCombatUntilMs = Now + 2000;
            ApplyCombatSustain(0, perSecondHeal: true);
            if (!_ctx.Scenario.Player.Invulnerable)
            {
                if (_ctx.Scenario.Player.RegenPercentPerSecond is > 0 and var regenPct)
                    Health = Math.Min(MaxHealth, Health + (int)(MaxHealth * regenPct / 100.0));
                EnsureMonsterAttacks(target);
            }
            return true;
        }
    }

    /// <summary>The class-level block's 1 s event (only deals damage when no firing skill has a known damage).</summary>
    private bool PlayerSourceEvent(long generation, int slot)
    {
        lock (Sync)
        {
            if (!TryCombatTarget(generation, out var target))
                return false;
            return DealSourceDamage(slot, target);
        }
    }

    /// <summary>
    /// One use of a damage source (slot 0-4, or the class-level block): its part of the class DPS times the time between
    /// its uses (<see cref="SourceIntervalMs"/>), with its own damage and crit roll. False when the target died.
    /// </summary>
    private bool DealSourceDamage(int slot, SimMonster target)
    {
        {
            var fraction = DamageSourceSplit().Fractions[slot];
            if (fraction <= 0)
                return true; // this source has no damage of its own: no roll, no hit

            var perUse = fraction * SourceIntervalMs(slot) / 1000.0;
            var damage = (int)Math.Round(RollCombatDamageTick(target, out var isCrit) * perUse * AuraDamageMultiplier(target));
            isCrit &= damage > 0;
            target.Engaged = true;
            if (BossMechanics.ProtectorFor(MapName, target, Map?.Monsters) is { } protector)
            {
                // Boss invulnerable while its protector lives (e.g. Escherion while the Staff of Inversion is alive).
                damage = 0;
                if (_lastInvulnerableNote != target)
                {
                    _lastInvulnerableNote = target;
                    Trace.World($"{target.Name} is invulnerable while {protector.Name} (MapID {protector.MapID}) is alive: no damage dealt.");
                }
            }
            else if (_lastInvulnerableNote == target)
                _lastInvulnerableNote = null;

            PlayerAttacks++;
            if (isCrit)
                PlayerCrits++;
            TotalDamageDealt += damage;
            target.HP = Math.Max(0, target.HP - damage);
            InCombatUntilMs = Now + 2000;
            ApplyCombatSustain(damage, perSecondHeal: false);

            if (target.HP <= 0)
            {
                Target = null;
                AutoAttacking = false;
                _combatTickerActive = false;
                OnMonsterDeath(target);
                return false;
            }
            return true;
        }
    }

    /// <summary>Starts the target's attack chain unless it is already attacking (first hit when its attack is ready).</summary>
    private void EnsureMonsterAttacks(SimMonster target)
    {
        if (_attackingMonster == target)
            return;
        _attackingMonster = target;
        ScheduleMonsterAttack(target, ++_monsterAttackChain, Math.Max(Now, target.NextAttackMs));
    }

    private void ScheduleMonsterAttack(SimMonster monster, long chain, long dueMs) =>
        _ctx.Clock.Scheduler.Schedule(dueMs, "combat:monster:" + monster.Name, () => MonsterAttackEvent(monster, chain),
            CombatEventOrder.MonsterAttack + Math.Max(0, monster.MapID));

    /// <summary>The targeted monster hits the player, then schedules its next hit one attack interval later.</summary>
    private void MonsterAttackEvent(SimMonster monster, long chain)
    {
        lock (Sync)
        {
            if (chain != _monsterAttackChain)
                return;
            if (!_combatTickerActive || !Alive || Target != monster || !monster.Alive || !Eq(monster.Cell, Cell) ||
                _ctx.Scenario.Player.Invulnerable)
            {
                _attackingMonster = null;
                return;
            }

            var (avgDamage, interval) = MonsterAttackProfile(monster);
            ApplyMonsterRetaliationDamage(avgDamage);
            monster.NextAttackMs = Now + interval;
            if (Health <= 0)
            {
                _attackingMonster = null;
                OnPlayerDeath(monster);
                return;
            }
            ScheduleMonsterAttack(monster, chain, monster.NextAttackMs);
        }
    }

    /// <summary>Average hit and attack interval of a monster: captured, else estimated from similar monsters, else assumed.</summary>
    private (int AvgDamage, int IntervalMs) MonsterAttackProfile(SimMonster monster)
    {
        var combat = monster.Data?.Combat;
        if (combat != null && combat.Hits + combat.Crits > 0)
            return ((int)Math.Max(1, combat.AverageDamage),
                combat.AverageAttackIntervalMs > 0 ? (int)combat.AverageAttackIntervalMs : 2000);

        int avgDamage, interval;
        if (_ctx.Catalog.EstimateMonsterDamage(monster.Level, monster.WeaponDps) is { } estimate)
        {
            avgDamage = (int)Math.Max(1, Math.Round(estimate.AverageHit));
            interval = (int)Math.Round(estimate.IntervalMs);
            Trace.Synthesize($"combat:{monster.Name.ToLowerInvariant()}", $"Monster '{monster.Name}' has no captured combat data: estimated {avgDamage} damage every {interval} ms from its wDPS {monster.WeaponDps} and {estimate.BasedOn} measured monster(s) of similar level.");
        }
        else
        {
            avgDamage = Math.Max(15, Math.Max(1, monster.Level) * 5);
            interval = 2000;
            Trace.Synthesize($"combat:{monster.Name.ToLowerInvariant()}", $"Monster '{monster.Name}' has no captured combat data: assuming {avgDamage} damage every {interval} ms.");
        }
        // Captured intervals in the 2026-11-24 snapshot run from 1,648 ms to 21,108 ms (median 5,785 ms); a
        // non-positive estimate falls back to the same 2,000 ms default as a captured monster without intervals.
        return (avgDamage, interval > 0 ? interval : 2000);
    }
}
