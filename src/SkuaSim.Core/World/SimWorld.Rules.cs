namespace SkuaSim.Core.World;

/// <summary>
/// Skua's skill executor with the rotation's use rules evaluated (Phase 1 stage B3). One poll follows Skua.Core 2.1.6's
/// <c>ScriptSkill._Poll</c> (decompiled from the installed VibeSkua Skua.Core.dll, 2026-12-10):
/// <list type="number">
/// <item><c>GetNextSkill</c>: the current entry. In WaitForCooldown mode it is held (the rotation does not advance) while its
/// skill is unlocked but cannot be used; in UseIfAvailable mode the rotation always advances. Measured on 209 captured fights of
/// 94 classes (2026-12-13, <c>skuasim class-accuracy</c>): holding in UseIfAvailable gave 48 % of the real skill uses, advancing
/// gives 97 %; in WaitForCooldown holding gives 87 % and advancing 121 %;</item>
/// <item><c>ShouldUseSkill(index, canUse)</c> (<c>AdvancedSkillCommand.ShouldUse</c>): the entry's rules in order —
/// Health / Mana (inclusive, percent truncated to an int), Aura / MultiAura (stack counts, self or target), PartyHealth,
/// Wait (the poll sleeps that long); a failed rule ends the check; a failed rule of a skip entry ('S') answers "skip";</item>
/// <item>true → the skill is used when it can be (UseIfAvailable); false → nothing; skip → <c>GetNextSkill</c> again and
/// that skill is used, its own rules unchecked;</item>
/// <item>the next poll comes <c>SkillInterval</c> after the poll ends (after any Wait).</item>
/// </list>
/// Aura stacks come from <see cref="AuraState"/>, so an aura rule sees only auras a class spec applies; a rule on an aura
/// no spec gives, on mana while mana is not modelled, or on party health (one player per run) is reported.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Result holder for a rules evaluation that may pause on Wait rules.</summary>
    private sealed class RuleOutcome
    {
        public bool? Result { get; set; } = true;
    }

    /// <summary>Skua's <c>canUseSkill</c> on the simulator's state: a living target, the time check, the skill unlocked.</summary>
    private bool CanUseNow(int slot) => Target is { Alive: true } && SlotUnlocked(slot) && Now >= SkillReadyAtMs(slot);

    /// <summary><c>AdvancedSkillCommand.GetNextSkill</c>: (entry index, slot, held).</summary>
    private (int Index, int Slot, bool Held) NextRotationEntry(SkillRotation rotation)
    {
        if (_rotationIndex >= rotation.SkillIds.Count)
            _rotationIndex = 0;
        var index = _rotationIndex;
        var slot = rotation.SkillIds[index];
        if (rotation.HoldsEntries && SlotUnlocked(slot) && !CanUseNow(slot))
            return (index, slot, true);
        _rotationIndex = (_rotationIndex + 1) % rotation.SkillIds.Count;
        return (index, slot, false);
    }

    private void ExecutorPollEvent(long generation, long chain)
    {
        lock (Sync)
        {
            if (chain != _executorChain)
                return;
            var rotation = Rotation;
            if (!SkillExecutorRunning || rotation == null || rotation.SkillIds.Count == 0 || !TryCombatTarget(generation, out var target))
            {
                _executorChainActive = false;
                return;
            }
            var interval = Math.Max(1, SkillIntervalMs);
            var (index, slot, held) = NextRotationEntry(rotation);
            var rules = rotation.RulesAt(index);
            if (held && !rules.Any(r => r.Kind == SkillRuleKind.Wait))
            {
                // A held entry changes nothing until its skill is ready (its rules have no side effect and a skip answer
                // gets the same held entry back), so the poll jumps to the first SkillInterval poll that finds it ready.
                var wait = SkillReadyAtMs(slot) - Now;
                var next = Now + Math.Max(1, (wait + interval - 1) / interval) * interval;
                if (IsAutoSlot(slot) && _autoAttackChainActive && AutoAttacking)
                {
                    // The running auto attack re-sets slot 0's time stamp at the very moment it becomes ready, so with no
                    // latency a poll would never see it ready. In the client the timer is re-armed from the server's
                    // answer (showActionResult: cd − elapsed, clamped to [cd − 100, cd]), which leaves a short window
                    // after ts + cd. Without a latency source the entry passes at the auto attack's own time.
                    next = SkillReadyAtMs(slot);
                    Trace.Synthesize("executor-slot0-window",
                        (PingMs == null ? "No network latency is simulated: a" : "Simplified with the simulated ping too: a") + " rotation entry for the automatic slot 0 passes at the moment the " +
                        "auto attack is ready again (in the client a short window opens there because the auto attack timer is " +
                        "re-armed from the server's answer).");
                }
                ScheduleExecutorPoll(generation, chain, target, next);
                return;
            }
            var outcome = new RuleOutcome();
            var steps = EvaluateUseRules(rules, CanUseNow(slot), outcome).GetEnumerator();
            ContinuePoll(generation, chain, rotation, target, slot, steps, outcome);
        }
    }

    /// <summary>Runs the rules until the next Wait (then resumes after it), then uses the skill and schedules the next poll.</summary>
    private void ContinuePoll(long generation, long chain, SkillRotation rotation, SimMonster target, int slot,
        IEnumerator<long> steps, RuleOutcome outcome)
    {
        if (steps.MoveNext())
        {
            var resumeAt = Now + Math.Max(0, steps.Current);
            _ctx.Clock.Scheduler.Schedule(resumeAt, "combat:executor-wait", () =>
            {
                lock (Sync)
                {
                    if (chain != _executorChain)
                        return;
                    if (!SkillExecutorRunning || Rotation != rotation || !TryCombatTarget(generation, out var t))
                    {
                        _executorChainActive = false;
                        return;
                    }
                    ContinuePoll(generation, chain, rotation, t, slot, steps, outcome);
                }
            }, CombatEventOrder.PlayerExecutor);
            return;
        }
        switch (outcome.Result)
        {
            case true:
                UseFromExecutor(slot, target);
                break;
            case null:
                // A skip answer: GetNextSkill again, and that skill is used without checking its own rules.
                var (_, nextSlot, _) = NextRotationEntry(rotation);
                UseFromExecutor(nextSlot, target);
                break;
        }
        ScheduleExecutorPoll(generation, chain, target, Now + Math.Max(1, SkillIntervalMs));
    }

    /// <summary>UseIfAvailable: the skill is used when it is unlocked and Skua's canUseSkill passes.</summary>
    private void UseFromExecutor(int slot, SimMonster target)
    {
        if (SlotUnlocked(slot) && CanUseNow(slot) && Target == target)
            TryFireSkill(slot, target);
    }

    private void ScheduleExecutorPoll(long generation, long chain, SimMonster target, long next)
    {
        if (chain != _executorChain || Target != target || !target.Alive || !_combatTickerActive)
        {
            if (chain == _executorChain)
                _executorChainActive = false;
            return;
        }
        _ctx.Clock.Scheduler.Schedule(next, "combat:executor", () => ExecutorPollEvent(generation, chain),
            CombatEventOrder.PlayerExecutor);
    }

    /// <summary>
    /// <c>AdvancedSkillCommand.ShouldUse</c>: yields the length of each Wait rule (the poll sleeps), and leaves true / false
    /// / null (skip) in <paramref name="outcome"/>.
    /// </summary>
    private IEnumerable<long> EvaluateUseRules(SkillUseRule[] rules, bool canUse, RuleOutcome outcome)
    {
        outcome.Result = true;
        if (rules.Length == 0 || rules[0].Kind == SkillRuleKind.None)
            yield break;
        var flag = true;
        foreach (var rule in rules)
        {
            if (!Alive)
            {
                outcome.Result = false;
                yield break;
            }
            switch (rule.Kind)
            {
                case SkillRuleKind.Health:
                    flag = HealthRule(rule);
                    break;
                case SkillRuleKind.Mana:
                    flag = ManaRule(rule);
                    break;
                case SkillRuleKind.Aura:
                    flag = rule.AuraChecks.All(AuraCheckPasses);
                    break;
                case SkillRuleKind.MultiAura:
                    flag = rule.AuraChecks.Count == 0 || (rule.AnyOf ? rule.AuraChecks.Any(AuraCheckPasses) : rule.AuraChecks.All(AuraCheckPasses));
                    break;
                case SkillRuleKind.PartyHealth:
                    Trace.Synthesize("rule-partyhealth",
                        "A rotation rule checks party health: with one player per run the party is the player, so it checks the player's HP.");
                    flag = HealthRule(rule);
                    break;
                case SkillRuleKind.Wait:
                    if (rule.ShouldSkip && !canUse)
                    {
                        outcome.Result = null;
                        yield break;
                    }
                    yield return (long)rule.Value;
                    break;
            }
            if (rule.ShouldSkip && !flag)
            {
                outcome.Result = null;
                yield break;
            }
            if (!flag)
                break;
        }
        outcome.Result = flag;
    }

    /// <summary><c>HealthUseRule</c>: 0 HP fails; the percent is truncated to an int; inclusive comparison.</summary>
    private bool HealthRule(SkillUseRule rule)
    {
        if (Health == 0)
            return false;
        if (rule.IsPercentage)
        {
            if (MaxHealth == 0)
                return false;
            var pct = (int)((double)Health / MaxHealth * 100.0);
            return rule.Greater ? pct >= rule.Value : pct <= rule.Value;
        }
        return rule.Greater ? Health >= rule.Value : Health <= rule.Value;
    }

    /// <summary><c>ManaUseRule</c> on the player's mana (always full while mana is not modelled, reported).</summary>
    private bool ManaRule(SkillUseRule rule)
    {
        if (!ManaModelled)
            Trace.Synthesize("rule-mana",
                "A rotation rule checks mana, but mana is not modelled in this run (no captured mana gains for the class): the rule always sees full mana. " +
                "Set player.manaRegenPerSecond or player.enforceMana in the scenario to model it.");
        var mana = Mana;
        if (rule.IsPercentage)
        {
            var pct = (int)((double)mana / MaxMana * 100.0);
            return rule.Greater ? pct >= rule.Value : pct <= rule.Value;
        }
        return rule.Greater ? mana >= rule.Value : mana <= rule.Value;
    }

    /// <summary><c>GetAuraStacks</c> (self, or the target when there is one) compared inclusively with the check's stack count.</summary>
    private bool AuraCheckPasses(SkillAuraCheck check)
    {
        var self = check.AuraTarget.Equals("self", StringComparison.OrdinalIgnoreCase);
        float stacks = self ? SelfAuras.Stacks(check.AuraName, Now)
            : check.AuraTarget.Equals("target", StringComparison.OrdinalIgnoreCase) && Target != null ? Target.Auras.Stacks(check.AuraName, Now)
            : 0;
        if (!SpecCanApplyAura(check.AuraName))
        {
            var className = CurrentClass?.Name ?? _ctx.Scenario.Player.Class ?? "?";
            Trace.Synthesize($"rule-aura:{className.ToLowerInvariant()}:{check.AuraName.ToLowerInvariant()}",
                $"Class '{className}': a rotation rule checks the {(self ? "self" : "target")} aura '{check.AuraName}', which no class " +
                "mechanics spec of this class applies yet, so the simulator always counts 0 stacks of it.");
        }
        return check.Greater ? stacks >= check.StackCount : stacks <= check.StackCount;
    }
}
