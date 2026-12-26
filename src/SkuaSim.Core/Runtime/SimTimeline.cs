namespace SkuaSim.Core.Runtime;

/// <summary>
/// The one virtual time of a run and whose turn it is. Every account has its own <see cref="SimClock"/> (its script thread, its background flows
/// and the events of its world); all of them read and move this time. Only the account that has the turn runs anything: whenever its clock is
/// about to do its next step, the turn goes to the account whose next step is the earliest, ties to the lowest account number. Within an
/// account the order is what it is in a run of one account. With one account the turn never moves.
/// </summary>
internal sealed class SimTimeline
{
    private readonly object _gate = new();
    private volatile SimClock[] _clocks = []; // accounts that have not ended, by number; replaced, never changed, so that MoveTo needs no lock
    private volatile SimClock? _turn;
    private long _nowMs;

    public long NowMs => Interlocked.Read(ref _nowMs);

    /// <summary>The run has several accounts; stays true when all but one have ended.</summary>
    public bool Shared { get; private set; }

    /// <summary>Adds an account, in account order and before <see cref="Begin"/>.</summary>
    public void Join(SimClock clock)
    {
        _clocks = [.. _clocks, clock];
        Shared = _clocks.Length > 1;
    }

    public bool HasTurn(SimClock clock) => !Shared || ReferenceEquals(_turn, clock);

    /// <summary>All accounts have joined: the first one to start gets the turn.</summary>
    public void Begin()
    {
        lock (_gate)
            Grant(First());
    }

    /// <summary>
    /// The account that has the turn is about to do its next step: gives the turn away when another account is earlier, and returns once the
    /// step of <paramref name="clock"/> is the next of all.
    /// </summary>
    public void Take(SimClock clock)
    {
        lock (_gate)
        {
            if (clock.Closed || !ReferenceEquals(_turn, clock)) // a thread its account has left behind
                throw new SimulationStopException("the account has ended");
            var next = First();
            if (ReferenceEquals(next, clock))
                return;
            clock.TurnGiven = false;
            Grant(next);
        }
        clock.AwaitTurn();
    }

    /// <summary>The account has ended; the others go on.</summary>
    public void Leave(SimClock clock)
    {
        lock (_gate)
        {
            _clocks = [.. _clocks.Where(c => !ReferenceEquals(c, clock))];
            if (!ReferenceEquals(_turn, clock))
                return;
            _turn = null;
            if (_clocks.Length > 0)
                Grant(First());
        }
    }

    /// <summary>
    /// The only place where virtual time moves. Every account books the step on what its world is now, also those that wait: later, another
    /// account may have changed that.
    /// </summary>
    public void MoveTo(long value)
    {
        var now = NowMs;
        foreach (var clock in _clocks)
            if (!clock.Closed)
                clock.Context?.Record.Pass(now, value);
        Interlocked.Exchange(ref _nowMs, value);
    }

    // Asked anew each time: what one account does may give another an earlier step than the one it went to sleep with.
    private SimClock First()
    {
        var clocks = _clocks;
        var first = clocks[0];
        var firstMs = first.NextStepMs();
        for (var i = 1; i < clocks.Length; i++)
            if (clocks[i].NextStepMs() is var ms && ms < firstMs)
                (first, firstMs) = (clocks[i], ms);
        return first;
    }

    private void Grant(SimClock clock)
    {
        _turn = clock;
        clock.GiveTurn();
    }
}
