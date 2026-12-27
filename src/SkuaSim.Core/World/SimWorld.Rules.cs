namespace SkuaSim.Core.World;

/// <summary>
/// Skua's skill executor with the rotation's use rules evaluated (Phase 1 stage B3). One poll follows Skua.Core 2.1.6's
/// <c>ScriptSkill._Poll</c> (decompiled from the installed VibeSkua Skua.Core.dll, 2026-12-10):
/// <list type="number">
/// <item><c>GetNextSkill</c>: the current entry, and the rotation always advances. The code that would keep an entry whose skill is
/// still on cooldown never runs: it reads <c>world.actions.active[n].isOK</c>, and the Flash side splits a path at the dots only
/// (<c>Main._getObjectA</c>), so "active[n]" is an unknown name and <c>isOK</c> reads as false. The captured fights agree: Naval
/// Commander's rotation 3 [Wait 1000] | 4 | 2 | 1 uses the four skills equally often, where a kept entry would repeat skill 3;</item>
/// <item><c>ShouldUseSkill(index, canUse)</c> (<c>AdvancedSkillCommand.ShouldUse</c>): the entry's rules in order —
/// Health / Mana (inclusive, percent truncated to an int), Aura / MultiAura (stack counts, self or target), PartyHealth,
/// Wait (the poll sleeps that long); a failed rule ends the check; a failed rule of a skip entry ('S') answers "skip";</item>
/// <item>true → <c>UseSkill</c>: UseIfAvailable uses the skill when it can be used now. WaitForCooldown first waits for it
/// (<c>Wait.ForTrue</c>), looking every <c>SkillInterval</c> and at most <c>SkillTimeout</c> more times (0 or less = no limit), and
/// gives the entry up after that; false → nothing; skip → <c>GetNextSkill</c> again and that skill is used, its own rules unchecked;</item>
/// <item>the next poll comes <c>SkillInterval</c> after the poll ends (after any wait).</item>
/// </list>
/// Both waits block Skua's skill thread, so they go on when the target dies and the skill is used on the next one.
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

    /// <summary>Skua's <c>Skills.SkillTimeout</c>: how many more times WaitForCooldown looks whether the skill is ready; 0 or less = no limit.</summary>
    public int SkillTimeout { get; set; } = -1;

    /// <summary>WaitForCooldown waiting for a skill: the first look and the last one (null = no limit).</summary>
    private sealed record CooldownWait(int Slot, long FirstMs, long? LastMs, int IntervalMs);

    private CooldownWait? _cooldownWait;

    /// <summary><c>AdvancedSkillCommand.GetNextSkill</c>: (entry index, slot).</summary>
    private (int Index, int Slot) NextRotationEntry(SkillRotation rotation)
    {
        if (_rotationIndex >= rotation.SkillIds.Count)
            _rotationIndex = 0;
        var index = _rotationIndex;
        _rotationIndex = (_rotationIndex + 1) % rotation.SkillIds.Count;
        return (index, rotation.SkillIds[index]);
    }

    private void ScheduleExecutor(long chain, long dueMs, string name, Action step) =>
        _ctx.Clock.Scheduler.Schedule(dueMs, name, () =>
        {
            lock (Sync)
            {
                if (chain == _executorChain)
                    step();
            }
        }, CombatEventOrder.PlayerExecutor);

    private void ScheduleExecutorPoll(long chain, long dueMs) => ScheduleExecutor(chain, dueMs, "combat:executor", () => ExecutorPoll(chain));

    private bool ExecutorHasTarget() => _combatTickerActive && TryCombatTarget(_combatGeneration, out _);

    private void ExecutorPoll(long chain)
    {
        if (Rotation is not { SkillIds.Count: > 0 } rotation || !ExecutorHasTarget())
        {
            _executorChainActive = false; // the next fight starts it again
            return;
        }
        var (index, slot) = NextRotationEntry(rotation);
        var outcome = new RuleOutcome();
        ContinuePoll(chain, rotation, slot, EvaluateUseRules(rotation.RulesAt(index), CanUseNow(slot), outcome).GetEnumerator(), outcome);
    }

    /// <summary>Runs the rules until the next Wait (then goes on after it), then uses the skill.</summary>
    private void ContinuePoll(long chain, SkillRotation rotation, int slot, IEnumerator<long> steps, RuleOutcome outcome)
    {
        if (steps.MoveNext())
        {
            ScheduleExecutor(chain, Now + Math.Max(0, steps.Current), "combat:executor-wait", () => ContinuePoll(chain, rotation, slot, steps, outcome));
            return;
        }
        if (outcome.Result == null) // a skip answer: the next entry's skill is used without checking its own rules
            slot = NextRotationEntry(rotation).Slot;
        var interval = Math.Max(1, SkillIntervalMs);
        if (outcome.Result != false && SlotUnlocked(slot))
        {
            if (rotation.WaitsForCooldown)
            {
                _cooldownWait = new CooldownWait(slot, Now, SkillTimeout > 0 ? Now + (long)SkillTimeout * interval : null, interval);
                LookForCooldown(chain);
                return;
            }
            UseFromExecutor(slot);
        }
        ScheduleExecutorPoll(chain, Now + interval);
    }

    /// <summary>
    /// One look of the cooldown wait: uses the skill when it is ready, gives up at the last look, else goes straight to the first look that
    /// can find it ready. Without a target nothing is scheduled: the next fight goes on with the wait (<see cref="EnsureExecutorChain"/>).
    /// </summary>
    private void LookForCooldown(long chain)
    {
        var wait = _cooldownWait!;
        if (ExecutorHasTarget() && CanUseNow(wait.Slot))
        {
            _cooldownWait = null;
            UseFromExecutor(wait.Slot);
            ScheduleExecutorPoll(chain, Now + wait.IntervalMs);
            return;
        }
        if (Now >= wait.LastMs)
        {
            _cooldownWait = null;
            ScheduleExecutorPoll(chain, Now + wait.IntervalMs);
            return;
        }
        if (!ExecutorHasTarget())
        {
            _executorChainActive = false;
            return;
        }
        var ready = SkillReadyAtMs(wait.Slot);
        var next = ready;
        if (IsAutoSlot(wait.Slot) && _autoAttackChainActive && AutoAttacking && ready > Now)
        {
            // The running auto attack re-sets slot 0's time stamp at the very moment it becomes ready, so with no
            // latency a look would never see it ready. In the client the timer is re-armed from the server's
            // answer (showActionResult: cd − elapsed, clamped to [cd − 100, cd]), which leaves a short window
            // after ts + cd. Without a latency source the entry passes at the auto attack's own time.
            Trace.Synthesize("executor-slot0-window",
                (PingMs == null ? "No network latency is simulated: a" : "Simplified with the simulated ping too: a") + " rotation entry for the automatic slot 0 passes at the moment the " +
                "auto attack is ready again (in the client a short window opens there because the auto attack timer is " +
                "re-armed from the server's answer).");
        }
        else
            next = NextLook(wait, Math.Max(ready, Now + 1));
        ScheduleExecutor(chain, Math.Min(next, wait.LastMs ?? next), "combat:executor", () => LookForCooldown(chain));
    }

    /// <summary>The first look of the wait at or after <paramref name="ms"/>.</summary>
    private static long NextLook(CooldownWait wait, long ms) => wait.FirstMs + (Math.Max(0, ms - wait.FirstMs) + wait.IntervalMs - 1) / wait.IntervalMs * wait.IntervalMs;

    private void UseFromExecutor(int slot)
    {
        if (CanUseNow(slot) && Target is { } target)
            TryFireSkill(slot, target);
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
            : check.AuraTarget.Equals("target", StringComparison.OrdinalIgnoreCase) && Target != null ? Target.Auras.SeenBy(Account, Now).FirstOrDefault(a => Eq(a.Name, check.AuraName?.Trim()))?.Stacks ?? 0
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
