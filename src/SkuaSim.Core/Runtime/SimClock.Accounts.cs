namespace SkuaSim.Core.Runtime;

/// <summary>The clock of one account among several (<see cref="SimTimeline"/>). With one account nothing here waits.</summary>
public sealed partial class SimClock
{
    private readonly object _turnGate = new();
    private long _targetMs;

    internal SimClock(DateTime epoch, SimTimeline timeline, long startMs)
    {
        Epoch = epoch;
        Timeline = timeline;
        StartMs = _targetMs = startMs;
        timeline.Join(this);
    }

    internal SimTimeline Timeline { get; }

    /// <summary>When the account starts, in virtual time; 0 for the main account.</summary>
    public long StartMs { get; }

    /// <summary>The account may run now. False while another account of the run has the turn, however long that takes in real time.</summary>
    internal bool HasTurn => Timeline.HasTurn(this);

    /// <summary>Set by <see cref="SimTimeline"/> under its lock, read by the account's thread under <see cref="_turnGate"/>.</summary>
    internal bool TurnGiven { get; set; }

    /// <summary>The account is over (several accounts only): a thread it left behind cannot move the time of the others.</summary>
    internal bool Closed { get; private set; }

    /// <summary>When this account does something next: its earliest event or flow, at the latest the end of its script's sleep.</summary>
    internal long NextStepMs()
    {
        var next = Volatile.Read(ref _targetMs);
        if (Scheduler.TryPeekDue(next, out var due))
            next = due;
        if (PeekDueFlow(next) is { } flow)
            next = flow.WakeMs;
        return Math.Max(NowMs, next);
    }

    internal void GiveTurn()
    {
        // Real time that went by while the others ran is no sign of a blocked script.
        LastAdvanceRealUtc = DateTime.UtcNow;
        Context?.NoteApiActivity();
        lock (_turnGate)
        {
            TurnGiven = true;
            Monitor.PulseAll(_turnGate);
        }
    }

    internal void AwaitTurn()
    {
        lock (_turnGate)
            while (!TurnGiven)
                Monitor.Wait(_turnGate);
    }

    /// <summary>The account got its first turn: lets the time come to its start.</summary>
    internal void ComeToStart()
    {
        if (StartMs <= NowMs)
            return;
        PauseAwareRealDelay(StartMs - NowMs);
        SetNow(StartMs);
    }

    /// <summary>The account's script has ended. Its cleanup still runs on its turn, but time stands still for it.</summary>
    internal void Close()
    {
        if (!Timeline.Shared)
            return;
        Closed = true;
        MainThreadId = 0; // no thread has this number; the one that had it may be used for something else
    }

    internal void Leave()
    {
        Closed = true;
        Timeline.Leave(this);
    }
}
