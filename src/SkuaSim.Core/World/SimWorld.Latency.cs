namespace SkuaSim.Core.World;

/// <summary>
/// The network delay between the game client and the server (<c>world.pingMs</c>, the full round trip). Null = not simulated: every
/// action takes effect at once and a captured class keeps the pace it was captured with, the testers' ping included.
/// <para>
/// One world state is enough. What the script sees is the client's view, which is the server's state half a round trip ago; an action
/// sent at t reaches the server at t + ping/2, and there it meets the state that the client sees at t + ping. So the world here is the
/// client's view and every action on a monster takes effect, whole, one ping after it was sent: hits, deaths, drops, rewards, auras
/// and mana. Respawns, monster attacks and DoT ticks keep their distance from it.
/// </para>
/// <para>
/// The client's own rules meanwhile (Game4000r9.swf, World.as 9455-9490, 10001-10110, 10117-10175): an action is locked until its
/// answer comes; the global cooldown counts from the send; the auto attack timer is set again by the answer, to
/// cd - ping but at least cd - 100 ms, also when the server refused it; a skill's cooldown counts from the middle between send and
/// answer (at least 20 ms after the send), and a refused skill gets its old time stamp back. A new target does not touch the timer,
/// because Skua sets it directly (attackTarget: setTarget + approachTarget).
/// </para>
/// Requests outside the fight: SimWorld.Requests.cs. Cell jumps and quest accepts have no delay, because the client does them itself.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The client never waits less than cd - 100 ms after an answer before the next auto attack (World.as showActionResult).</summary>
    public const int AutoAttackAnswerWindowMs = 100;

    private const int MinLatencyOneWayMs = 20;

    private sealed record SentAction(int Slot, SimMonster Target, IReadOnlyList<SimMonster> Targets, long SentMs, long AnswerMs, long PreviousStampMs, long Epoch);

    private readonly SentAction?[] _pending = new SentAction?[6];
    private long _autoAttackDueMs = NeverUsedMs;

    /// <summary>Grows when the player moves, dies or changes class: an action still on its way then does nothing.</summary>
    private long _sendEpoch;

    /// <summary>The simulated round trip in ms; null = no latency (the captured pace as it is).</summary>
    public int? PingMs => _ctx.PingAtCapture ? _ctx.RoomPingMs ?? PaceOfCapture?.PingMs : Rules.PingMs is { } ping ? Math.Clamp(ping, 0, 5000) : null;

    /// <summary>The ping behind the current class's captured pace; null without a simulated ping or when the data does not tell.</summary>
    public int? CapturePingMs => CapturePace?.PingMs;

    /// <summary><see cref="CapturePingMs"/> with its source.</summary>
    public CapturedPace? CapturePace => PingMs == null ? null : PaceOfCapture;

    private (MeasuredClassDamage? Damage, CapturedPace? Pace, bool Known) _paceOfCapture;

    private CapturedPace? PaceOfCapture
    {
        get
        {
            var damage = MeasuredDamage == null ? null : CombatProfile!.MeasuredDamage; // every sampler phase has the same pace
            if (!_paceOfCapture.Known || !ReferenceEquals(_paceOfCapture.Damage, damage))
                _paceOfCapture = (damage, _ctx.CapturePing.For(damage), true);
            return _paceOfCapture.Pace;
        }
    }

    /// <summary>Actions on monsters sent with a simulated ping.</summary>
    public long ActionsSent { get; private set; }

    /// <summary>Of those, the ones that found every target dead when they arrived.</summary>
    public long ActionsTooLate { get; private set; }

    /// <summary>What the testers' ping added to every captured auto attack interval. 0 without a simulated ping.</summary>
    private int CapturedPingShareMs => CapturePing.IntervalShareMs(CapturePingMs);

    /// <summary>The end of the class's <see cref="MeasuredClassDamage.MoreTargets"/> aura.</summary>
    private long _moreTargetsUntilMs;

    private IReadOnlyList<SimMonster> TargetsOf(int slot, SimMonster target)
    {
        var max = slot < Skills.Length ? Skills[slot].MaxTargets : 1;
        if (slot > 0 && Now < _moreTargetsUntilMs && MeasuredDamage?.MoreTargets is { } aura)
            max = Math.Max(max, aura.Targets);
        if (AreaRemoved)
            max = 1;
        return max > 1 && Map != null
            ? [target, .. Map.Monsters.Where(m => m != target && m.Alive && Eq(m.Cell, Cell)).OrderBy(m => m.MapID).Take(max - 1)]
            : [target];
    }

    /// <summary>Sends an action that passed the client's time check. False while the last one of the slot has no answer, or without the mana.</summary>
    private bool SendAction(int slot, SimMonster target, int ping)
    {
        var auto = IsAutoSlot(slot);
        if (_pending[slot] != null || !TrySpendMana(slot, spend: false))
            return false;
        if (MeasuredDamage != null && CapturePace is null or { Incomplete: true })
            Trace.Synthesize("capture-ping", "The collected data does not tell the ping of all its testers, so nothing is taken out for the unknown part of the captured attack pace before the simulated ping is added.");
        var action = new SentAction(slot, target, TargetsOf(slot, target), Now, Now + ping, _skillUsedAtMs[slot], _sendEpoch);
        _pending[slot] = action;
        ActionsSent++;
        _skillUsedAtMs[slot] = Now;
        if (slot < Skills.Length)
            Skills[slot].LastUse = Now;
        if (!auto)
            _gcdStartMs = Now;
        _ctx.Clock.Scheduler.Schedule(action.AnswerMs, "combat:answer", () =>
        {
            lock (Sync)
                AnswerAction(action, ping);
        }, CombatEventOrder.ServerAnswer);
        if (auto)
            AutoAttacking = true;
        else if (IsOffensiveSkill(slot))
            StartAutoAttackAfterSkill(target);
        return true;
    }

    /// <summary>The answer of the server: the client's timers, then everything the action did.</summary>
    private void AnswerAction(SentAction action, int ping)
    {
        if (action.Epoch != _sendEpoch)
            return;
        var slot = action.Slot;
        var auto = IsAutoSlot(slot);
        _pending[slot] = null;
        var living = action.Targets.Where(m => m.Alive && Eq(m.Cell, Cell)).ToList();
        var late = living.Count == 0 && (auto || IsOffensiveSkill(slot));
        if (late)
        {
            ActionsTooLate++;
            Trace.Synthesize("action-too-late",
                "An action that reaches the server after its last target died is refused: no damage, no mana cost, and its cooldown is given back " +
                "(the client's rule for a refused action). No captured packet shows the server's answer to it yet.");
        }
        var accepted = !late && Alive && TrySpendMana(slot);
        if (auto)
        {
            var cooldown = SourceIntervalMs(0);
            _autoAttackDueMs = Now + Math.Clamp(cooldown - ping, cooldown - AutoAttackAnswerWindowMs, cooldown);
        }
        else
            _skillUsedAtMs[slot] = accepted ? action.SentMs + Math.Max(ping - ping / 2, MinLatencyOneWayMs) : action.PreviousStampMs;

        if (accepted)
        {
            SkillUses[slot]++;
            // The server hits those of the sent targets that still live; with none left only a buff or a heal gets here.
            var target = action.Target.Alive || living.Count == 0 ? action.Target : living[0];
            RecordSkill(slot, target);
            if (living.Count > 0)
                DealSourceDamage(slot, target, living);
            else
                ApplyOwnGains(slot);
            OnSkillFired(slot, target);
            if (Target is { Alive: false } dead)
                EndAttackOn(dead);
        }
        if (auto)
            EnsureAutoAttackChain();
    }

    /// <summary>Moving, death and a class change: the client unlocks its actions and what is on its way is lost.</summary>
    private void DropSentActions()
    {
        _sendEpoch++;
        if (_pending[0] is { } attack && IsAutoSlot(0))
            _autoAttackDueMs = attack.SentMs + SourceIntervalMs(0);
        Array.Clear(_pending);
    }
}
