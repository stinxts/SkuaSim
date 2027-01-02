using System.Diagnostics;

namespace SkuaSim.Core.Runtime;

/// <summary>
/// Thrown inside the script thread when the simulation is stopping (script Stop(), limits reached, stall).
/// Derives from OperationCanceledException so well-behaved scripts treat it as a cancellation.
/// </summary>
public sealed class SimulationStopException : OperationCanceledException
{
    public SimulationStopException(string reason) : base($"SkuaSim stopped the script: {reason}") => Reason = reason;
    public string Reason { get; }
}

/// <summary>
/// Discrete-event scheduler for world events (monster respawns, combat ticks, auto pickup, handlers...).
/// </summary>
public sealed class SimScheduler
{
    private readonly object _gate = new();
    // Events run in (due time, stable order key, creation order). The key orders events that fall on the same
    // virtual millisecond by what they are (e.g. the combat events of SimWorld.CombatEvents.cs), not by when they
    // happened to be scheduled; ordinary world events use key 0, so among themselves they keep creation order.
    private readonly PriorityQueue<ScheduledEvent, (long Due, long Order, long Seq)> _queue = new();
    private long _seq;

    public sealed class ScheduledEvent
    {
        public required long Due { get; init; }
        public required string Name { get; init; }
        public required Action Action { get; init; }
        public long Order { get; init; }
        public bool Cancelled { get; private set; }
        public void Cancel() => Cancelled = true;
    }

    public ScheduledEvent Schedule(long dueMs, string name, Action action, long order = 0)
    {
        var ev = new ScheduledEvent { Due = dueMs, Name = name, Action = action, Order = order };
        lock (_gate)
            _queue.Enqueue(ev, (dueMs, order, _seq++));
        return ev;
    }

    /// <summary>
    /// Runs <paramref name="tick"/> every <paramref name="intervalMs"/> while it returns true.
    /// </summary>
    public void ScheduleRecurring(long firstDueMs, long intervalMs, string name, Func<bool> tick, long order = 0)
    {
        void Run()
        {
            if (tick())
                Schedule(firstDueMs = Math.Max(firstDueMs + intervalMs, firstDueMs), name, Run, order);
        }
        Schedule(firstDueMs, name, Run, order);
    }

    public bool TryDequeueDue(long untilMs, out ScheduledEvent? ev)
    {
        lock (_gate)
        {
            while (_queue.TryPeek(out var next, out var priority) && priority.Due <= untilMs)
            {
                _queue.Dequeue();
                if (next.Cancelled)
                    continue;
                ev = next;
                return true;
            }
        }
        ev = null;
        return false;
    }

    /// <summary>Due time of the next non-cancelled event at or before <paramref name="untilMs"/>, without removing it.</summary>
    public bool TryPeekDue(long untilMs, out long dueMs)
    {
        lock (_gate)
        {
            while (_queue.TryPeek(out var next, out var priority) && priority.Due <= untilMs)
            {
                if (next.Cancelled)
                {
                    _queue.Dequeue();
                    continue;
                }
                dueMs = priority.Due;
                return true;
            }
        }
        dueMs = 0;
        return false;
    }

    public int Count
    {
        get { lock (_gate) return _queue.Count; }
    }
}

/// <summary>
/// Virtual clock. The script's main thread drives time: Sleep advances the clock instantly and processes every
/// world event due in between, so hours of farming run in seconds and the same seed gives the same result.
/// Background work started by scripts with Task.Run runs as managed flows, one thread at a time, in virtual-time order
/// (see SimClock.Flows.cs); other background threads wait until the main thread's clock reaches their wake-up time.
/// In a run with several accounts each has its own clock over one shared time (SimTimeline.cs, SimClock.Accounts.cs).
/// </summary>
public sealed partial class SimClock : SkuaSim.Runtime.ISimTimeSource
{
    private const int PacingSliceMaxMs = 40;
    private const double MinSleepThresholdMs = 12.0;

    private readonly object _gate = new();
    private readonly object _pauseGate = new();
    private int _spinCounter;
    private bool _spinNoted;
    private volatile bool _paused;
    private bool _stopSignaled;
    private long _pausedStartTicks;
    private long _accumulatedPauseTicks;
    private double _speedMultiplier;
    private double _realDebtMs;

    public SimClock(DateTime epoch) : this(epoch, new SimTimeline(), 0) { }

    public DateTime Epoch { get; }
    public SimScheduler Scheduler { get; } = new();
    public int MainThreadId { get; set; } = -1;
    public long MaxVirtualMs { get; set; }

    /// <summary>Stretches the 2 s of real time after which a blocked background thread leaves the turn order.</summary>
    public double RealTimePatience { get; init; } = 1;

    /// <summary>What real time had a part in; null while the run depends on virtual time only.</summary>
    public string? CutByRealTime { get; private set; }
    public DateTime LastAdvanceRealUtc { get; private set; } = DateTime.UtcNow;
    internal SimContext? Context { get; set; }

    public long NowMs => Timeline.NowMs;
    public DateTime Now => Epoch.AddMilliseconds(NowMs);
    public long ElapsedMilliseconds => NowMs;
    public bool IsMainThread => Environment.CurrentManagedThreadId == MainThreadId;
    public bool IsPaused => _paused;

    /// <summary>
    /// Virtual clock pacing multiplier relative to wall-clock time.
    /// Values &lt;= 0 (default) or infinite run at maximum instant speed with zero real delay.
    /// </summary>
    public double SpeedMultiplier
    {
        get { lock (_pauseGate) return _speedMultiplier; }
        set
        {
            var normalized = double.IsNaN(value) || value <= 0 ? 0 : value;
            lock (_pauseGate)
            {
                _speedMultiplier = normalized;
                if (normalized <= 0 || double.IsInfinity(normalized))
                    _realDebtMs = 0;
                Monitor.PulseAll(_pauseGate);
            }
        }
    }

    public long TotalPausedMs
    {
        get
        {
            lock (_pauseGate)
            {
                var ticks = _accumulatedPauseTicks;
                if (_paused && _pausedStartTicks > 0)
                    ticks += Math.Max(0, Stopwatch.GetTimestamp() - _pausedStartTicks);
                return ticks * 1000 / Stopwatch.Frequency;
            }
        }
    }

    public TimeSpan PausedDuration => TimeSpan.FromMilliseconds(TotalPausedMs);

    public string Format(long? ms = null)
    {
        var t = TimeSpan.FromMilliseconds(ms ?? NowMs);
        return t.Days > 0
            ? $"{t.Days}d {t.Hours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}"
            : $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
    }

    public void Pause()
    {
        lock (_pauseGate)
        {
            if (_paused || _stopSignaled)
                return;
            _paused = true;
            _pausedStartTicks = Stopwatch.GetTimestamp();
            Monitor.PulseAll(_pauseGate);
        }
    }

    public void Resume()
    {
        lock (_pauseGate)
        {
            if (!_paused)
                return;
            if (_pausedStartTicks > 0)
                _accumulatedPauseTicks += Math.Max(0, Stopwatch.GetTimestamp() - _pausedStartTicks);
            _pausedStartTicks = 0;
            _paused = false;
            LastAdvanceRealUtc = DateTime.UtcNow;
            Monitor.PulseAll(_pauseGate);
        }
        Context?.NoteApiActivity();
    }

    internal void NotifyStopRequested()
    {
        lock (_pauseGate)
        {
            _stopSignaled = true;
            if (_paused)
            {
                if (_pausedStartTicks > 0)
                    _accumulatedPauseTicks += Math.Max(0, Stopwatch.GetTimestamp() - _pausedStartTicks);
                _pausedStartTicks = 0;
                _paused = false;
            }
            Monitor.PulseAll(_pauseGate);
        }
        lock (_gate)
            Monitor.PulseAll(_gate);
    }

    public void WaitIfPaused()
    {
        if (!_paused)
            return;

        var waited = false;
        lock (_pauseGate)
        {
            while (_paused && !_stopSignaled && Context?.StopRequested != true)
            {
                waited = true;
                Monitor.Wait(_pauseGate);
            }
        }

        if (waited)
        {
            LastAdvanceRealUtc = DateTime.UtcNow;
            Context?.NoteApiActivity();
        }
        Context?.ThrowIfStopping();
    }

    public void Sleep(int milliseconds)
    {
        WaitIfPaused();
        Context?.ThrowIfStopping();
        if (IsMainThread || MainThreadId < 0)
            Advance(milliseconds);
        else
            WaitBackground(milliseconds);
        WaitIfPaused();
        Context?.ThrowIfStopping();
    }

    public Task Delay(int milliseconds, CancellationToken cancellationToken)
    {
        if (IsMainThread)
        {
            Sleep(milliseconds);
            return Task.CompletedTask;
        }
        if (CurrentManagedFlow() is { } flow)
        {
            // A managed flow waits in place (handing the turn back), so "await Task.Delay" continues on the same
            // thread in a fixed order instead of on a random thread-pool thread.
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled(cancellationToken);
            YieldFlow(flow, milliseconds, cancellationToken);
            return cancellationToken.IsCancellationRequested ? Task.FromCanceled(cancellationToken) : Task.CompletedTask;
        }
        return Task.Run(() =>
        {
            WaitBackground(milliseconds);
            cancellationToken.ThrowIfCancellationRequested();
        }, cancellationToken);
    }

    /// <summary>
    /// Advances virtual time, running every scheduled world event that becomes due.
    /// </summary>
    public void Advance(long milliseconds)
    {
        WaitIfPaused();
        var target = NowMs + Math.Max(0, milliseconds);
        var outerTarget = _targetMs; // of the sleep this one is inside of: a script's event handler can sleep too
        Volatile.Write(ref _targetMs, target);
        try
        {
            AdvanceTo(target);
        }
        finally
        {
            Volatile.Write(ref _targetMs, outerTarget);
        }
    }

    private void AdvanceTo(long target)
    {
        var prevNow = NowMs;
        while (true)
        {
            if (Timeline.Shared)
            {
                Timeline.Take(this);
                prevNow = Math.Max(prevNow, NowMs);
            }
            // World events and managed background flows run in virtual-time order; at the same instant world events
            // go first, then flows in creation/yield order. Only one script thread runs at a time.
            var hasEvent = Scheduler.TryPeekDue(target, out var eventDue);
            var flow = PeekDueFlow(target);
            if (flow != null && (!hasEvent || flow.WakeMs < eventDue))
            {
                var flowTime = Math.Max(prevNow, flow.WakeMs);
                if (flowTime > prevNow)
                {
                    PauseAwareRealDelay(flowTime - prevNow);
                    prevNow = flowTime;
                }
                WaitIfPaused();
                Context?.ThrowIfStopping();
                SetNow(Math.Max(NowMs, flowTime));
                RunFlowTurn(flow);
                prevNow = Math.Max(prevNow, NowMs);
                continue;
            }
            if (!hasEvent || !Scheduler.TryDequeueDue(target, out var ev))
                break;

            var eventTime = Math.Max(prevNow, ev!.Due);
            if (eventTime > prevNow)
            {
                PauseAwareRealDelay(eventTime - prevNow);
                prevNow = eventTime;
            }

            WaitIfPaused();
            Context?.ThrowIfStopping();
            SetNow(Math.Max(NowMs, eventTime));
            try
            {
                ev.Action();
            }
            catch (SimulationStopException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Context?.Trace.Warn($"World event '{ev.Name}' failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        if (target > prevNow)
            PauseAwareRealDelay(target - prevNow);

        WaitIfPaused();
        SetNow(Math.Max(NowMs, target));
        _spinCounter = 0;
        LastAdvanceRealUtc = DateTime.UtcNow;
        Context?.NoteApiActivity();
        Context?.CheckProgress(NowMs);

        if (MaxVirtualMs > 0 && NowMs >= MaxVirtualMs)
            Context?.RequestStop($"virtual time limit reached ({Format(MaxVirtualMs)})");

        lock (_gate)
            Monitor.PulseAll(_gate);
    }

    /// <summary>
    /// Called on every API call. A script polling the API in a tight loop without sleeping (for example
    /// CoreStory._MonsterHuntBatch waiting on a monster respawn) would otherwise stall virtual time,
    /// so after 500 consecutive calls without time passing the clock nudges forward by 250 ms.
    /// </summary>
    public void NoteApiCall()
    {
        if (!IsMainThread)
        {
            if (CurrentManagedFlow() is { } flow)
                NoteFlowApiCall(flow);
            return;
        }
        WaitIfPaused();
        if (++_spinCounter < 500)
            return;
        if (!_spinNoted)
        {
            _spinNoted = true;
            Context?.Trace.Warn("Script is polling the API in a tight loop without sleeping; the clock is auto-advanced by 250 ms every 500 calls.");
        }
        var outer = Context?.Record.Enter(null, "polling the API without a sleep");
        try
        {
            Advance(250);
        }
        finally
        {
            if (outer is { } call)
                Context!.Record.Leave(call);
        }
    }

    public void WaitBackground(long milliseconds)
    {
        if (CurrentManagedFlow() is { } flow)
        {
            YieldFlow(flow, milliseconds);
            return;
        }
        WaitBackgroundUnmanaged(milliseconds);
    }

    /// <summary>A thread outside the turn order waits until the main thread's clock reaches its wake-up time.</summary>
    private void WaitBackgroundUnmanaged(long milliseconds)
    {
        var wake = NowMs + Math.Max(0, milliseconds);
        var realStart = DateTime.UtcNow;
        var startPausedMs = TotalPausedMs;
        lock (_gate)
        {
            while (NowMs < wake && Context?.StopRequested != true)
            {
                if (_flowsEnded)
                {
                    WaitInCleanupLocked();
                    break;
                }
                if (_paused)
                {
                    Monitor.Wait(_gate, 50);
                    continue;
                }
                Monitor.Wait(_gate, 20);
                var now = DateTime.UtcNow;
                var pausedDelta = TotalPausedMs - startPausedMs;
                // A task that has the turn keeps the clock still as well; RunFlowTurn ends that by itself when the task is blocked.
                if (_turn == null && !_paused && HasTurn &&
                    (now - LastAdvanceRealUtc).TotalSeconds > FlowDetachRealSeconds * RealTimePatience &&
                    (now - realStart).TotalMilliseconds - pausedDelta > FlowDetachRealSeconds * RealTimePatience * 1000)
                {
                    CutByRealTime ??= "a background thread stopped waiting for the clock";
                    break;
                }
            }
        }
    }

    private void PauseAwareRealDelay(long virtualDeltaMs)
    {
        if (virtualDeltaMs <= 0)
            return;

        lock (_pauseGate)
        {
            if (_speedMultiplier <= 0 || double.IsInfinity(_speedMultiplier))
                return;

            _realDebtMs += virtualDeltaMs / _speedMultiplier;
            while (_realDebtMs >= MinSleepThresholdMs && !_stopSignaled && Context?.StopRequested != true)
            {
                while (_paused && !_stopSignaled && Context?.StopRequested != true)
                    Monitor.Wait(_pauseGate);

                if (_stopSignaled || Context?.StopRequested == true)
                    break;
                if (_speedMultiplier <= 0 || double.IsInfinity(_speedMultiplier))
                {
                    _realDebtMs = 0;
                    break;
                }

                var slice = (int)Math.Min(PacingSliceMaxMs, _realDebtMs);
                if (slice <= 0)
                    break;

                var swBefore = Stopwatch.GetTimestamp();
                Monitor.Wait(_pauseGate, slice);
                var elapsedMs = (Stopwatch.GetTimestamp() - swBefore) * 1000.0 / Stopwatch.Frequency;
                if (!_paused)
                    _realDebtMs = Math.Max(0, _realDebtMs - elapsedMs);

                LastAdvanceRealUtc = DateTime.UtcNow;
                Context?.NoteApiActivity();
            }
        }
    }

    private void SetNow(long value)
    {
        if (!Closed)
            Timeline.MoveTo(value);
    }
}
