namespace SkuaSim.Core.World;

/// <summary>
/// Real cooldowns, the global cooldown and mana (Phase 1 stage B2). Each damage source fires at its own cadence instead
/// of the 1 s round:
/// <list type="bullet">
/// <item>the auto attack (an automatic slot 0) is its own timer, re-armed every <c>cd × haste</c> and never held by the
/// global cooldown (the game's <c>World.actionTimeCheck</c>: an auto action only checks that its timer is not running);</item>
/// <item>skills 1-4 (and a non-automatic slot 0) fire through Skua's skill executor or <c>Skills.UseSkill</c>: a skill is
/// usable when its own cooldown (<c>cd × haste</c>) and the global cooldown (<c>1500 ms × haste</c>) have both ended;
/// using a non-auto skill starts the global cooldown.</item>
/// </list>
/// Haste multiplier = <c>1 − clamp(haste, −1, 0.5)</c>. Sources: VibeSkua <c>Skua.AS3/skua/src/skua/api/Skills.as</c>
/// (<c>actionTimeCheck</c>, <c>canUseSkill</c>, <c>useSkill</c>; github.com/NinjaXz/VibeSkua) and upstream Skua's copy
/// (github.com/auqw/Skua, same formula, plus the mana check of <c>World.testAction</c>: <c>round(mp × $cmc) &gt; intMP</c>
/// refuses the skill); the base global cooldown 1500 ms and <c>GCD = round(haste × 1500)</c> on every <c>stu</c> come
/// from a community port of the client's <c>World.as</c> (github.com/Ezzeldeen2006/seraph, <c>app/lib/skua/swfworld.js</c>).
/// The captured per-<c>actRef</c> minimum intervals (collector 1.7.0) match <c>cd × 0.5</c> at the 50 % haste cap within
/// network jitter (PLAN.md, B2). The executor loop follows Skua.Core's <c>ScriptSkill._Timer/_Poll</c> and
/// <c>AdvancedSkillCommand.GetNextSkill</c> (decompiled from the installed VibeSkua Skua.Core.dll): every
/// <c>SkillInterval</c> ms with a target it takes the current rotation entry, the rotation advances and the skill is used, in
/// WaitForCooldown mode after waiting for it (SimWorld.Rules.cs).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The client's base global cooldown (<c>World.GCDO</c>), scaled by haste.</summary>
    internal const int BaseGlobalCooldownMs = 1500;

    /// <summary>Player mana pool: every captured <c>intMPMax</c> in packet_schemas.json is 100.</summary>
    public const int PlayerMaxMana = 100;

    private const long NeverUsedMs = long.MinValue / 4;
    private readonly long[] _skillUsedAtMs = Enumerable.Repeat(NeverUsedMs, 6).ToArray();
    private long _gcdStartMs = NeverUsedMs;
    private int _rotationIndex;
    private long _executorChain;
    private bool _executorChainActive;
    private long _executorStartedMs;
    private long _autoAttackChain;
    private bool _autoAttackChainActive;
    private double _manaAtMark = PlayerMaxMana;
    private long _manaMarkMs;

    /// <summary>Skua's <c>Skills.SkillInterval</c>: the executor's poll period in ms (default 100).</summary>
    public int SkillIntervalMs { get; set; } = 100;

    /// <summary>Uses of each slot (0-5) that actually fired, for the report and tests.</summary>
    public long[] SkillUses { get; } = new long[6];

    /// <summary>Monsters those uses reached, avoided hits too (captured classes only), as the Collector counts results per use.</summary>
    public long[] SkillTargets { get; } = new long[6];

    /// <summary>Skill uses the game refused for lack of mana (only when mana is modelled).</summary>
    public long SkillsRefusedForMana { get; private set; }

    /// <summary>Mana the skills would have spent while mana is not modelled.</summary>
    public long ManaSpentUnmodelled { get; private set; }

    /// <summary>
    /// The cooldown multiplier from haste: <c>1 − clamp(haste, −1, 0.5)</c>, haste including the self auras' haste
    /// (<c>$tha</c> is the summed stat the server sends; the client recomputes the GCD on every change).
    /// </summary>
    internal double HasteMultiplier => Math.Min(AutoHasteMultiplier,
        MeasuredDamage?.SkillHaste is { } proven ? CoreStatRatings.HasteCooldownCoefficient(proven + HasteOnMeasured) : double.MaxValue);

    /// <summary>The auto attack's own multiplier: its measured pace holds even when the skills prove more haste.</summary>
    private double AutoHasteMultiplier => MeasuredDamage?.Haste is { } measured
        ? CoreStatRatings.HasteCooldownCoefficient(measured + CapturedPingHaste + HasteOnMeasured) // the class's own haste auras are already in it
        : CoreStatRatings.HasteCooldownCoefficient((CombatProfile?.Stats.Haste ?? 0) + AuraStatPercent(Data.SpecStat.Haste) / 100.0);

    /// <summary>The measured haste comes from the auto attack's intervals, so the testers' ping made it look lower by this much.</summary>
    private double CapturedPingHaste => CapturedPingShareMs is > 0 and var share && Skills.Length > 0 && Skills[0].Cooldown > 0 ? share / (double)Skills[0].Cooldown : 0;

    internal int GlobalCooldownMs => (int)Math.Round(BaseGlobalCooldownMs * HasteMultiplier);

    internal int EffectiveCooldownMs(int slot) =>
        IsAutoSlot(slot) && MeasuredDamage?.AutoIntervalMs is { } measured ? FasterByOutside(measured - CapturedPingShareMs) // haste already in it
        : slot >= 0 && slot < Skills.Length ? (int)Math.Round(Math.Max(0, Skills[slot].Cooldown) * (IsAutoSlot(slot) ? AutoHasteMultiplier : HasteMultiplier)) : 0;

    private int FasterByOutside(int intervalMs)
    {
        if (OutsideHaste is not (not 0 and var more))
            return intervalMs;
        var own = (CombatProfile?.Stats.Haste ?? 0) - (CombatProfile?.Attributes?.HasteGain ?? 0);
        return (int)Math.Round(intervalMs * CoreStatRatings.HasteCooldownCoefficient(own + more) / CoreStatRatings.HasteCooldownCoefficient(own));
    }

    private bool IsAutoSlot(int slot) => slot == 0 && (Skills.Length == 0 || Skills[0].Auto);

    /// <summary>
    /// Time between two fires of a source when nothing else holds it: the auto attack its cooldown, any other skill its
    /// cooldown but at least the global cooldown. Used to split the class DPS (damage per use × uses per second).
    /// </summary>
    internal int SourceIntervalMs(int slot)
    {
        if (slot == ClassBlockSource)
            return CombatRoundMs;
        var cd = EffectiveCooldownMs(slot);
        return Math.Max(100, IsAutoSlot(slot) ? cd : Math.Max(cd, GlobalCooldownMs));
    }

    /// <summary>When Skua's time check lets the skill through: its own cooldown and the global cooldown (Skua's copy applies the GCD to every slot).</summary>
    internal long SkillReadyAtMs(int slot) => Math.Max(Math.Max(_attacksHeldUntilMs, _gcdStartMs + GlobalCooldownMs),
        _pending[slot] is { } sent ? sent.AnswerMs + 1 // locked until the answer, which may give the cooldown back
        : PingMs != null && IsAutoSlot(slot) ? AutoAttackReadyAtMs
        : _skillUsedAtMs[slot] + EffectiveCooldownMs(slot));

    private bool SlotUnlocked(int slot) => slot >= Skills.Length || (Skills[slot].IsOk && !Skills[slot].Locked);

    /// <summary>
    /// Skua's <c>Skills.CanUseSkill</c> (VibeSkua's <c>canUseSkill</c>): a living target, the time check, the skill
    /// unlocked. Mana is not part of VibeSkua's check (the game refuses the skill later); upstream Skua also checks it.
    /// </summary>
    public bool CanUseSkill(int slot)
    {
        lock (Sync)
        {
            if (!Alive || slot is < 0 or > 5)
                return false;
            return Target is { Alive: true } && SlotUnlocked(slot) && Now >= SkillReadyAtMs(slot);
        }
    }

    /// <summary>
    /// Skua's <c>Skills.UseSkill</c> (VibeSkua's <c>useSkill</c>): when the time check passes, the game tries the skill
    /// (<c>World.testAction</c>, which may still refuse it: no target, not enough mana) and the call returns true.
    /// </summary>
    public bool UseSkillFromScript(int slot)
    {
        lock (Sync)
        {
            if (!Alive || slot is < 0 or > 5 || Now < SkillReadyAtMs(slot))
                return false;
            if (slot == ItemSlot)
            {
                UseItemSlot();
                return true; // as in the client: the call went through, whatever testAction did with it
            }
            RecordManualSkillUse(slot);
            if (SlotUnlocked(slot) && Target is { Alive: true } target && Eq(target.Cell, Cell))
            {
                EngageWithSkill(target);
                TryFireSkill(slot, target);
            }
            return true;
        }
    }

    // ---------------------------------------------------------------- mana

    /// <summary>
    /// Mana limits the skills of a class whose damage and mana gains were captured (<see cref="MeasuredMana"/>), and on
    /// request: with the scenario's own rate, or with <c>enforceMana</c>. Off for any other class, because the larger part of
    /// AQW's mana is what the class gains on its hits: enforcing costs without it would starve the class.
    /// </summary>
    internal bool ManaModelled =>
        _ctx.Scenario.Player.ManaRegenPerSecond is >= 0 || _ctx.Scenario.Player.EnforceMana || MeasuredMana != null;

    /// <summary>
    /// The captured mana gains and costs in use. They need the damage of the real hits, so only together with
    /// <see cref="MeasuredDamage"/>; null when the scenario gives its own mana rate.
    /// </summary>
    private MeasuredClassMana? MeasuredMana =>
        MeasuredDamage == null || _ctx.Scenario.Player.ManaRegenPerSecond != null ? null : CombatProfile?.MeasuredMana;

    private MeasuredClassMana.Slot? ManaSlot(int slot) =>
        MeasuredMana is { } mana && slot >= 0 && slot < mana.BySlot.Count ? mana.BySlot[slot] : null;

    /// <summary>Mana from combat, cut at the maximum. Call only while <see cref="MeasuredMana"/> is in use.</summary>
    private void GainMana(double amount)
    {
        if (amount != 0)
            SetMana(CurrentMana() + amount);
    }

    public int MaxMana => PlayerMaxMana;

    public int Mana
    {
        get
        {
            lock (Sync)
                return ManaModelled ? (int)Math.Floor(CurrentMana()) : PlayerMaxMana;
        }
    }

    private double CurrentMana()
    {
        var regen = _ctx.Scenario.Player.ManaRegenPerSecond ?? 0;
        return Math.Min(PlayerMaxMana, _manaAtMark + regen * Math.Max(0, Now - _manaMarkMs) / 1000.0);
    }

    private void SetMana(double value)
    {
        _manaAtMark = Math.Clamp(value, 0, PlayerMaxMana);
        _manaMarkMs = Now;
    }

    /// <summary>Full mana on respawn.</summary>
    private void RefillMana() => SetMana(PlayerMaxMana);

    /// <summary>The game's mana check (<c>round(mp × $cmc) &gt; intMP</c>; every captured <c>$cmc</c> is 1): spends the cost or refuses.</summary>
    private bool TrySpendMana(int slot, bool spend = true)
    {
        // $cmc: the average at the captured casts (of the sampler phase like this fight when known), own auras included, else what the simulated self auras change. Rounded like the client.
        var cmc = (ManaSlot(slot) is null ? null : MeasuredFight?.ManaCostFactors.ElementAtOrDefault(slot)) ?? ManaSlot(slot)?.CostFactor;
        cmc = cmc is { } own ? Math.Max(0, own + OutsidePercent(Data.SpecStat.ManaCost) / 100.0) : Math.Max(0, 1 + AuraStatPercent(Data.SpecStat.ManaCost) / 100.0);
        var cost = slot < Skills.Length ? (int)Math.Round(Math.Max(0, Skills[slot].MP) * cmc.Value) : 0;
        if (cost == 0)
            return true;
        if (!ManaModelled && ManaBlockedByMonster(cost))
            return RefuseForMana(slot, cost, PlayerMaxMana);
        if (!ManaModelled)
        {
            ManaSpentUnmodelled += spend ? cost : 0;
            Trace.Synthesize("mana-regen",
                "Mana never limits the skills in this run (their mana costs are counted but not enforced): the mana this class gains " +
                "on its hits was not captured, or the scenario fixes the DPS. Set player.manaRegenPerSecond (a fixed rate) or " +
                "player.enforceMana (passive regeneration only) in the scenario to enforce them.");
            return true;
        }
        var mana = CurrentMana();
        if (cost > mana)
            return RefuseForMana(slot, cost, mana);
        if (spend)
            SetMana(mana - cost);
        return true;

        bool RefuseForMana(int slot, int cost, double mana)
        {
            SkillsRefusedForMana++;
            WarnOnce($"mana:{CurrentClass?.Name}:{slot}",
                $"Skill {slot} '{Skills[slot].Name}' costs {cost} mana but the player has {(int)mana}: the game refuses it " +
                $"({(_ctx.Scenario.Player.ManaRegenPerSecond is { } rate ? $"mana regen {rate}/s from the scenario" : MeasuredMana != null ? "captured mana gains of the class" : "passive mana regeneration only")}). " +
                "Further refusals are only counted.");
            return false;
        }
    }

    // ---------------------------------------------------------------- firing

    /// <summary>
    /// The game's <c>World.testAction</c> + <c>doAction</c> for one slot: its own time check (an auto action only needs
    /// its timer to be off), the mana check, then the use. A non-auto skill starts the global cooldown; an auto action
    /// starts the auto attack loop. Returns true when the skill fired.
    /// </summary>
    private bool TryFireSkill(int slot, SimMonster target)
    {
        if (slot == ItemSlot)
            return UseItemSlot();
        var auto = IsAutoSlot(slot);
        if (auto ? (_autoAttackChainActive && AutoAttacking) || Now < AutoAttackReadyAtMs : Now < SkillReadyAtMs(slot))
            return false;
        if (CannotAct)
            return false; // "Cannot act while ..."
        if (PingMs is { } ping)
            return SendAction(slot, target, ping);
        if (!TrySpendMana(slot))
            return false;
        _skillUsedAtMs[slot] = Now;
        SkillUses[slot]++;
        RecordSkill(slot, target);
        if (slot < Skills.Length)
            Skills[slot].LastUse = Now;
        if (!auto)
            _gcdStartMs = Now;
        if (auto)
        {
            TurnAutoAttackOn(); // the next one a cooldown from now
        }
        var alive = DealSourceDamage(slot, target);
        OnSkillFired(slot, target);
        if (!auto && alive && target.Alive && Target == target && IsOffensiveSkill(slot))
            StartAutoAttackAfterSkill(target);
        return true;
    }

    /// <summary>
    /// The game client turns the auto attack on after any offensive skill: in <c>World.testAction</c>, once a non-auto
    /// action is sent, <c>if (!autoActionTimer.running &amp;&amp; actionObj.tgt == "h") testAction(getAutoAttack())</c>
    /// (Game4000r9.swf, decompiled with FFDec 2026-12-10; user: "that is how it works"). The auto attack fires as soon as its
    /// own cooldown allows (<see cref="AutoAttackReadyAtMs"/>) and re-arms its timer (<c>cd × haste</c>, from the server's answer in <c>showActionResult</c>). A non-automatic slot 0
    /// is what <c>getAutoAttack</c> returns when no slot is automatic, but its time check then fails on the global
    /// cooldown the skill has just started, so nothing fires.
    /// </summary>
    private void StartAutoAttackAfterSkill(SimMonster target)
    {
        if (!IsAutoSlot(0) || !SlotUnlocked(0) || (AutoAttacking && _autoAttackChainActive))
            return;
        if (!AutoAttacking)
            Trace.Info("Auto attack turned on by an offensive skill (the game client starts it after any skill on a hostile target).");
        if (!TryFireSkill(0, target))
            TurnAutoAttackOn(); // still on cooldown from an earlier target
    }

    /// <summary>
    /// True when the skill targets a hostile (captured sAct <c>tgt</c> "h"). Without a captured <c>tgt</c>, a skill with a
    /// known damage counts as offensive and any other as not, reported per skill.
    /// </summary>
    private bool IsOffensiveSkill(int slot)
    {
        var kinds = CombatProfile?.SkillTargetKinds;
        var kind = kinds != null && slot < kinds.Count ? kinds[slot] : "";
        if (kind.Length > 0)
            return string.Equals(kind, "h", StringComparison.OrdinalIgnoreCase);
        var offensive = slot < Skills.Length && Skills[slot].Damage > 0;
        var className = CurrentClass?.Name ?? "?";
        Trace.Synthesize($"skilltarget:{className.ToLowerInvariant()}:{slot}",
            $"Class '{className}': skill {slot} has no captured target kind (sAct tgt), so it counts as " +
            (offensive ? "offensive (it has a damage value): the auto attack turns on after it"
                       : "not offensive (no damage value): it does not turn the auto attack on") + ".");
        return offensive;
    }

    /// <summary>
    /// When the next auto attack may land. The cooldown goes on over a change of target or cell: a new target gives no extra hit.
    /// The client code says otherwise (setTarget(null), cancelTarget and exitCell reset the timer to "fire now",
    /// docs/research/2026-12-11/r2_moonlord.md), but the packets contradict it and packets win: in the data of 2026-12-16 only 5 % of
    /// the auto attacks after a target change (median of 31 classes) come before 0.8 x the class's usual interval, and their median
    /// interval is 1.46 x the usual one.
    /// </summary>
    private long AutoAttackReadyAtMs => Math.Max(_attacksHeldUntilMs, PingMs == null ? _skillUsedAtMs[0] + SourceIntervalMs(0)
        : _pending[0] is { } sent ? sent.AnswerMs + 1 // the answer sets the timer
        : _autoAttackDueMs);

    private void TurnAutoAttackOn()
    {
        // A chain left over from before CancelAutoAttack stops; the new one starts from the last auto attack.
        if (_autoAttackChainActive && !AutoAttacking)
        {
            _autoAttackChain++;
            _autoAttackChainActive = false;
        }
        AutoAttacking = true;
        EnsureAutoAttackChain();
    }

    /// <summary>The client zeroes every cooldown when the class changes (Game.as:4199-4229).</summary>
    private void ResetCooldownsForNewClass()
    {
        DropSentActions();
        _autoAttackDueMs = _attacksHeldUntilMs = NeverUsedMs;
        ResetAreaRemoval();
        _itemLockedUntilMs = NeverUsedMs;
        Array.Fill(_skillUsedAtMs, NeverUsedMs);
        _autoAttackChain++;
        _autoAttackChainActive = false;
        EnsureAutoAttackChain();
    }

    /// <summary>Starts the auto attack timer unless it runs: the first hit when <see cref="AutoAttackReadyAtMs"/> allows (at once in a first fight), then every <c>cd × haste</c>.</summary>
    private void EnsureAutoAttackChain()
    {
        if (_autoAttackChainActive || !AutoAttacking || !IsAutoSlot(0) || !_combatTickerActive)
            return;
        if (_pending[0] != null)
            return; // its answer sets the timer again
        _autoAttackChainActive = true;
        var chain = ++_autoAttackChain;
        var generation = _combatGeneration;
        _ctx.Clock.Scheduler.Schedule(Math.Max(Now, AutoAttackReadyAtMs), "combat:autoattack", () => AutoAttackEvent(generation, chain),
            CombatEventOrder.PlayerSource);
    }

    private void AutoAttackEvent(long generation, long chain)
    {
        lock (Sync)
        {
            if (chain != _autoAttackChain)
                return;
            if (!AutoAttacking || !IsAutoSlot(0) || !TryCombatTarget(generation, out var target))
            {
                _autoAttackChainActive = false;
                return;
            }
            if (CannotAct)
            {
                _ctx.Clock.Scheduler.Schedule(_cannotActUntilMs, "combat:autoattack", () => AutoAttackEvent(generation, chain), CombatEventOrder.PlayerSource);
                return;
            }
            if (PingMs is { } ping)
            {
                _autoAttackChainActive = false;
                SendAction(0, target, ping);
                return;
            }
            _skillUsedAtMs[0] = Now;
            SkillUses[0]++;
            RecordSkill(0, target);
            if (Skills.Length > 0)
                Skills[0].LastUse = Now;
            if (!DealSourceDamage(0, target) || !AutoAttacking || chain != _autoAttackChain)
            {
                if (chain == _autoAttackChain)
                    _autoAttackChainActive = false;
                return;
            }
            OnSkillFired(0, target); // the auto attack's own spec effects (B3)
            _ctx.Clock.Scheduler.Schedule(Now + SourceIntervalMs(0), "combat:autoattack", () => AutoAttackEvent(generation, chain),
                CombatEventOrder.PlayerSource);
        }
    }

    // ---------------------------------------------------------------- Skua's skill executor

    private void ResetRotation() => _rotationIndex = 0;

    /// <summary>Starts the executor's poll chain for the current combat when the executor runs and none is active, or goes on with its cooldown wait.</summary>
    private void EnsureExecutorChain()
    {
        if (_executorChainActive || !SkillExecutorRunning || !_combatTickerActive)
            return;
        _executorChainActive = true;
        var chain = ++_executorChain;
        if (_cooldownWait is { } wait)
        {
            if (wait.LastMs is not { } last || last >= Now)
            {
                ScheduleExecutor(chain, Math.Min(NextLook(wait, Now), wait.LastMs ?? long.MaxValue), "combat:executor", () => LookForCooldown(chain));
                return;
            }
            _cooldownWait = null; // it gave up between the two fights
        }
        // The skill timer polls every SkillInterval from when it was started; the first poll with a target comes on that grid.
        var interval = Math.Max(1, SkillIntervalMs);
        var since = Math.Max(0, Now - _executorStartedMs);
        var due = Now + (interval - since % interval) % interval;
        ScheduleExecutorPoll(chain, due);
    }

}
