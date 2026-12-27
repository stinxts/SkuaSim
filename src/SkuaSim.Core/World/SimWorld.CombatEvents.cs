namespace SkuaSim.Core.World;

/// <summary>
/// Event-driven combat (Phase 1 stage B1). Combat is a set of scheduled events instead of one 1 s tick:
/// <list type="bullet">
/// <item>one recurring event per damage source (slot 0, the auto attack, and skills 1-4), each dealing its own part of
/// the class DPS (<see cref="DamageSourceSplit"/>) with its own damage and crit roll;</item>
/// <item>a combat upkeep event per round (heal per second, the scenario's fixed regen);</item>
/// <item>the attacks of each monster with aggro (SimWorld.Aggro.cs) as their own chain, at the monster's real attack interval instead of the next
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
        public const long MonsterEffect = 2_500_000; // + MapID, after the monster's attack
        public const long PlayerEffect = 2_900_000; // + the caster's account: another player's buff or heal
        // The server's answer to an action (SimWorld.Latency.cs): before Skua's poll of the same millisecond, which already sees it.
        public const long ServerAnswer = 2_998_000;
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

    /// <summary>
    /// Starts a combat: the upkeep on the 1 s round, the auto attack timer (its cooldown goes on from the
    /// last fight), Skua's skill executor poll and the class-level block (1 s, only used when no firing skill has a known
    /// damage). A new generation and new chain ids make any event left over from an earlier combat stop by itself.
    /// </summary>
    private void StartCombatEvents()
    {
        var generation = ++_combatGeneration;
        var first = Now + CombatRoundMs;
        var scheduler = _ctx.Clock.Scheduler;
        scheduler.ScheduleRecurring(first, CombatRoundMs, "combat:upkeep", () => CombatUpkeepEvent(generation), CombatEventOrder.PlayerUpkeep);
        scheduler.ScheduleRecurring(Math.Max(Now, _attacksHeldUntilMs) + CombatRoundMs, CombatRoundMs, "combat:classblock", () => PlayerSourceEvent(generation, ClassBlockSource),
            CombatEventOrder.PlayerSource + ClassBlockSource);
        _autoAttackChainActive = false;
        _autoAttackChain++;
        EnsureAutoAttackChain();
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
            AddAggro(target);
            ApplyCombatSustain(0, perSecondHeal: true);
            if (!_ctx.Scenario.Player.Invulnerable && _ctx.Scenario.Player.RegenPercentPerSecond is > 0 and var regenPct)
            {
                var before = Health;
                Health = Math.Min(MaxHealth, Health + (int)(MaxHealth * regenPct / 100.0));
                RecordHeal(before, "scenario regeneration");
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
            return CannotAct || DealSourceDamage(slot, target);
        }
    }

    /// <summary>
    /// One use of a damage source (slot 0-4, or the class-level block): its part of the class DPS times the time between
    /// its uses (<see cref="SourceIntervalMs"/>), with its own damage and crit roll. False when the target died.
    /// </summary>
    private bool DealSourceDamage(int slot, SimMonster target, IReadOnlyList<SimMonster>? sentTo = null)
    {
        _foughtMaxHp = target.MaxHP;
        if (MeasuredDamage is { } measured)
            return DealMeasuredDamage(measured, slot, target, sentTo);
        {
            var fraction = DamageSourceSplit().Fractions[slot];
            if (fraction <= 0)
                return true; // this source has no damage of its own: no roll, no hit

            if (MissesByMonsterEffect())
            {
                AddAggro(target);
                PlayerAttacks++;
                RecordMiss(slot, target);
                return true;
            }
            var perUse = fraction * SourceIntervalMs(slot) / 1000.0;
            var damage = (int)Math.Round(RollCombatDamageTick(target, out var isCrit) * perUse * AuraDamageMultiplier(target) * InventedHasteGain);
            isCrit &= damage != 0;
            AddAggro(target);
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
            if (HealsMonster(slot, target, damage))
                return true;
            TotalDamageDealt += damage;
            _kpm.RecordHit(target, damage, Now);
            target.HP = Math.Max(0, target.HP - damage);
            RecordHit(slot, target, damage, isCrit);
            ApplyCombatSustain(damage, perSecondHeal: false);

            if (target.HP <= 0)
            {
                EndAttackOn(target);
                OnMonsterDeath(target);
                return false;
            }
            ShareDebuffs(slot, target);
            return true;
        }
    }

    /// <summary>The captured damage per skill in use; null when the class was not captured or the scenario fixes the DPS.</summary>
    private MeasuredClassDamage? MeasuredDamage =>
        _ctx.Scenario.Player.DamagePerSecond.HasValue ? null : MeasuredFight?.Damage ?? CombatProfile?.MeasuredDamage;

    private double? _foughtMaxHp;
    private (ComputedCombatProfile? Profile, double? MaxHp, MeasuredFight? Fight) _measuredFight;

    /// <summary>
    /// The class sampler's phase for the monster of the last use (<see cref="ComputedCombatProfile.FightAgainst"/>); null before the first use
    /// and without sampler data. It depends only on that monster's max HP, so it changes between two uses at most, with the monster.
    /// </summary>
    private MeasuredFight? MeasuredFight
    {
        get
        {
            if (!ReferenceEquals(_measuredFight.Profile, CombatProfile) || _measuredFight.MaxHp != _foughtMaxHp)
                _measuredFight = (CombatProfile, _foughtMaxHp, _foughtMaxHp is { } hp ? CombatProfile?.FightAgainst(hp) : null);
            return _measuredFight.Fight;
        }
    }

    /// <summary>
    /// One use of a slot with its captured damage: the target and, for an area skill, up to <c>MaxTargets</c> living monsters
    /// of the cell (2026-12-13 data: area skills reach exactly their sAct <c>tgtMax</c>, each target taking about the
    /// single-target damage, or the captured share of it: <see cref="MeasuredClassDamage.Slot.OtherTargets"/>). Every target has its own avoid, crit and range roll. False when the target died.
    /// </summary>
    private bool DealMeasuredDamage(MeasuredClassDamage measured, int slot, SimMonster target, IReadOnlyList<SimMonster>? sentTo)
    {
        if (slot == ClassBlockSource)
            return true; // every source deals its own damage
        ApplyOwnGains(slot);
        if (slot >= measured.BySlot.Count || measured.BySlot[slot] is not { } source)
        {
            var className = CurrentClass?.Name ?? "?";
            Trace.Synthesize($"skillshare:{className.ToLowerInvariant()}:{slot}",
                $"Class '{className}': skill {slot} was never captured and has no damage coefficient, so it deals no damage.");
            return true;
        }

        AddAggro(target);
        if (source.Expected <= 0)
        {
            if (IsOffensiveSkill(slot))
                ShareDebuffs(slot, target);
            return true; // captured, and it never deals damage itself
        }

        var targets = sentTo ?? TargetsOf(slot, target);
        SkillTargets[slot] += targets.Count;
        if (measured.MoreTargets is { } aura && aura.Slot == slot)
        {
            _moreTargetsUntilMs = Now + aura.DurationMs;
            Trace.Synthesize("target-aura", $"Skill {slot}'s text gives an aura that lets the damaging skills reach up to {aura.Targets} monsters. The simulator starts it at every use of the skill, " +
                "also when the text asks for another skill before it.");
        }

        var landed = false;
        var targetsHit = 0;
        double? variation = null; // one per use: the stacks are the class's, not the monster's
        foreach (var monster in targets)
        {
            var buff = OutsideBuff(slot, monster);
            var avoided = _ctx.CombatRng.NextDouble() < source.AvoidChance - buff.Hit - (OthersDebuffs(monster) is { Dodge: < 0 and var dodge } ? Math.Min(source.DodgeChance, -dodge / 100) : 0);
            var isCrit = _ctx.CombatRng.NextDouble() < (source.CritChance > 0 ? source.CritChance + buff.CritChance : 0);
            var spread = CoreStatRatings.RangeFactor(WeaponRangePercent, _ctx.CombatRng.NextDouble());
            if (monster != target)
                AddAggro(monster);
            PlayerAttacks++;
            if (avoided)
            {
                RecordMiss(slot, monster);
                continue;
            }
            landed = true;
            targetsHit++;
            if (isCrit)
                PlayerCrits++;
            var race = CombatProfile.GearBoosts.GetRaceMultiplier(monster.Race);
            variation ??= HitVariationFactor(source, slot, isCrit);
            var damage = LeastDamage(buff, (int)Math.Round((isCrit ? CritDamage(source, buff) : source.HitMean) * spread * race * variation.Value * (monster == target ? 1 : source.OtherTargets)
                * buff.Damage * (isCrit ? buff.CritMean : 1)));
            if ((isCrit ? ManaSlot(slot)?.Crit : ManaSlot(slot)?.Hit) is { } gain && (monster == target || gain.PerTarget))
                GainMana(gain.For(Math.Max(0, damage), MeasuredMana!.OwnMaxHealth ?? MaxHealth)); // a fixed gain counts once per use, one in proportion to the damage per target
            if (monster == target)
            {
                damage += RollProcs(measured, race, monster) + (int)Math.Round(measured.UntimedTicksPerHit * race * OutsideBuff(-1, monster).Damage);
                if (slot > 0)
                    ApplyMeasuredDot(measured, monster);
            }
            ApplyHitDot(measured, monster);
            if (BossMechanics.ProtectorFor(MapName, monster, Map?.Monsters) is { } protector)
            {
                damage = 0;
                if (_lastInvulnerableNote != monster)
                {
                    _lastInvulnerableNote = monster;
                    Trace.World($"{monster.Name} is invulnerable while {protector.Name} (MapID {protector.MapID}) is alive: no damage dealt.");
                }
            }
            else if (_lastInvulnerableNote == monster)
                _lastInvulnerableNote = null;

            if (HealsMonster(slot, monster, damage))
                continue;
            TotalDamageDealt += damage;
            _kpm.RecordHit(monster, damage, Now);
            monster.HP = Math.Max(0, monster.HP - damage);
            RecordHit(slot, monster, damage, isCrit);
            ShareDebuffs(slot, monster);
            ApplyCombatSustain(damage, perSecondHeal: false);
        }

        PayHpCost(slot, targetsHit, perTarget: true);
        if (landed && MeasuredSustain is { } sustain && slot < sustain.SlotGains.Count)
            ApplyHpGain(sustain.SlotGains[slot]);

        // Deaths after every target was hit, the main target last: its death ends the player's attack.
        foreach (var monster in targets.Where(m => m != target && m.HP <= 0).ToList())
            OnMonsterDeath(monster);
        if (target.HP > 0)
            return true;
        EndAttackOn(target);
        OnMonsterDeath(target);
        return false;
    }

    /// <summary>What a use of a captured class gives the player whatever it hits: mana and heals.</summary>
    private void ApplyOwnGains(int slot)
    {
        if (MeasuredMana is { } mana)
            GainMana((ManaSlot(slot)?.PerCast ?? 0) + mana.TicksPerUse);
        if (MeasuredDamage != null)
            ApplyMeasuredHeals(slot);
    }

    /// <summary>The death of the target ends the player's attack; with a simulated ping he may fight another monster by then.</summary>
    private void EndAttackOn(SimMonster dead)
    {
        if (Target != dead)
            return;
        Target = null;
        AutoAttacking = false;
        _combatTickerActive = false;
        HoldAttacksAfterKill();
    }

    /// <summary>
    /// Starts the attack chain of a monster that just got aggro: one combat round after the first action on it, or when its
    /// attack is ready again. A chain that runs for another fighter goes on as it is.
    /// </summary>
    private void StartMonsterAttacks(SimMonster monster)
    {
        if (_ctx.Scenario.Player.Invulnerable || monster.Attacking)
            return;
        monster.Attacking = true;
        ScheduleMonsterAttack(monster, ++monster.AttackChain, Math.Max(Now + CombatRoundMs, monster.NextAttackMs));
        StartMonsterEffects(monster);
    }

    private void ScheduleMonsterAttack(SimMonster monster, long chain, long dueMs) =>
        Room?.Schedule(dueMs, "combat:monster:" + monster.Name, host => host.MonsterAttackEvent(monster, chain), MonsterAttackKey(monster));

    private static long MonsterAttackKey(SimMonster monster) => CombatEventOrder.MonsterAttack + Math.Max(0, monster.MapID);

    /// <summary>
    /// A monster with aggro attacks, then schedules its next attack one attack interval later. The chain ends when the
    /// aggro does (its death, the last fighter's death or move: SimWorld.Aggro.cs). Runs on the room's host, who need not be among the targets.
    /// </summary>
    private void MonsterAttackEvent(SimMonster monster, long chain)
    {
        lock (Sync)
        {
            if (chain != monster.AttackChain || !monster.Alive || monster.Fighters.Count == 0)
                return;

            var targets = ChooseTargets(monster);
            var hitsMe = targets.Contains(this);
            var (avgDamage, interval) = MonsterAttackProfile(monster, note: hitsMe);
            interval = SlowedInterval(monster, targets, interval);
            monster.NextAttackMs = Now + interval;
            foreach (var other in targets.Where(t => t != this))
                other.Post("combat:monster:" + monster.Name, () => other.TakePostedAttack(monster), MonsterAttackKey(monster));
            // The own death ends the chain only when nobody else fights; its events may sleep, so the others' next attack is set before.
            var othersFight = monster.Fighters.Count > (monster.Fighters.Contains(this) ? 1 : 0);
            if (othersFight)
                ScheduleMonsterAttack(monster, chain, monster.NextAttackMs);
            if (hitsMe)
                TakeMonsterAttack(monster, avgDamage);
            if (!othersFight && chain == monster.AttackChain)
                ScheduleMonsterAttack(monster, chain, monster.NextAttackMs);
        }
    }

    /// <summary>
    /// Average hit and attack interval of a monster, each by itself: captured (<see cref="Data.GameDataCatalog.AttacksOf"/>, solo data first),
    /// else estimated from similar monsters, else assumed. <paramref name="note"/> false: the attack is not on this character, so his report does not name it.
    /// </summary>
    private (int AvgDamage, int IntervalMs) MonsterAttackProfile(SimMonster monster, bool note = true)
    {
        var captured = monster.Data is { } data ? _ctx.Catalog.AttacksOf(data) : null;
        if (note)
            NoteMonsterData("average hit", captured?.AverageHit != null ? captured.HitSource : "estimated", monster.Name);
        if (note)
            NoteMonsterData("attack interval", captured?.IntervalMs != null ? captured.IntervalSource : "estimated", monster.Name);

        var estimate = captured?.AverageHit == null ? _ctx.Catalog.EstimateMonsterDamage(monster.Level, monster.WeaponDps) : null;
        var interval = (int)Math.Round(captured?.IntervalMs ?? estimate?.IntervalMs ?? 0);
        if (interval <= 0 && captured?.AverageHit != null)
            interval = (int)Math.Round(_ctx.Catalog.EstimateAttackIntervalMs(monster.Level));
        if (interval <= 0)
            interval = 2000;
        var key = $"combat:{monster.Name.ToLowerInvariant()}";
        if (captured?.AverageHit is { } hit)
        {
            if (captured.IntervalMs == null && note)
                Trace.Synthesize(key, $"Monster '{monster.Name}' has captured hits but no attack interval: assuming one attack every {interval} ms, like measured monsters of similar level.");
            return ((int)Math.Max(1, hit), interval);
        }

        int avgDamage;
        if (estimate is { } similar)
        {
            avgDamage = (int)Math.Max(1, Math.Round(similar.AverageHit));
            if (note)
                Trace.Synthesize(key, $"Monster '{monster.Name}' has no captured hits: estimated {avgDamage} damage every {interval} ms from its wDPS {monster.WeaponDps} and {similar.BasedOn} measured monster(s) of similar level.");
        }
        else
        {
            avgDamage = Math.Max(15, Math.Max(1, monster.Level) * 5);
            if (note)
                Trace.Synthesize(key, $"Monster '{monster.Name}' has no captured hits: assuming {avgDamage} damage every {interval} ms.");
        }
        return (avgDamage, interval);
    }

    /// <summary>The share of the monster's attacks that miss by themselves: captured, else the usual share of the captured monsters.</summary>
    private double MonsterMissChance(SimMonster monster)
    {
        if (_ctx.Scenario.Player is { DamagePerSecond: not null, MaxHealth: not null }) // the plain fight without avoided attacks
            return 0;
        if (monster.Data is { } data && _ctx.Catalog.MissOf(data) is { } captured)
        {
            NoteMonsterData("miss chance", captured.Source, monster.Name);
            return captured.Chance;
        }
        if (_ctx.Catalog.EstimateMissChance() is not { } usual)
            return 0;
        NoteMonsterData("miss chance", "estimated", monster.Name);
        Trace.Synthesize($"miss:{monster.Name.ToLowerInvariant()}", string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"Monster '{monster.Name}' has too few captured attacks to know how often they miss: assuming {usual:P0}, like the captured monsters."));
        return usual;
    }

    /// <summary>
    /// For the report: which data gave a quantity of which monsters. Solo and mixed totals are both captured, so only the estimates are
    /// also reported as synthesized (by the code that makes them).
    /// </summary>
    public SortedDictionary<(string Quantity, string Source), SortedSet<string>> MonsterDataLog { get; } =
        new(Comparer<(string Quantity, string Source)>.Create((a, b) => string.CompareOrdinal(a.Quantity, b.Quantity) is not 0 and var c ? c : string.CompareOrdinal(a.Source, b.Source)));

    private void NoteMonsterData(string quantity, string source, string monster)
    {
        if (!MonsterDataLog.TryGetValue((quantity, source), out var names))
            MonsterDataLog[(quantity, source)] = names = new(StringComparer.Ordinal);
        names.Add(monster);
    }
}
