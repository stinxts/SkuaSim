namespace SkuaSim.Runtime;

/// <summary>
/// Time source used by the simulator. Implemented by the virtual clock.
/// </summary>
public interface ISimTimeSource
{
    DateTime Now { get; }
    long ElapsedMilliseconds { get; }
    void Sleep(int milliseconds);
    Task Delay(int milliseconds, CancellationToken cancellationToken);
    Task StartFlow(Func<Task?> body, CancellationToken cancellationToken);
    Task<T> StartFlow<T>(Func<Task<T>?> body, CancellationToken cancellationToken);
    int NextScriptRandomSeed();
    /// <summary>Lets virtual time pass (in fixed steps) until <paramref name="done"/> or the virtual timeout; false on timeout.</summary>
    bool PumpUntil(Func<bool> done, long timeoutMs);
    /// <summary>The same for a mutex, event or semaphore, which <paramref name="taken"/> tries to get on the waiting thread.</summary>
    bool WaitForHandle(Func<bool> taken, long timeoutMs);
}

/// <summary>
/// Static hooks that compiled scripts call instead of real-time APIs. The script compiler rewrites Task.Run,
/// Task.WaitAll/WaitAny, new Random(),
/// Thread.Sleep, Task.Delay, DateTime.Now/UtcNow/Today, DateTimeOffset.Now/UtcNow, Environment.TickCount(64)
/// and Stopwatch to these members, so scripts run on the simulator's virtual clock (fast and deterministic).
/// When no simulation is active, every member falls back to the real system behavior.
/// </summary>
public static partial class SimHooks
{
    // ---------------------------------------------------------------- the run this code belongs to

    /// <summary>What a run's script reaches through statics: its clock, its bot, its log and its process-wide settings (SimHooks.ProcessState.cs).</summary>
    internal sealed partial class RunSlot
    {
        public volatile ISimTimeSource? Clock;
        public volatile object? Bot;
        public volatile SkuaSim.Core.Runtime.SimulationTrace? Trace;
    }

    // Per run, not global: runs go in parallel. It flows into the script's threads, tasks and timers with the execution context.
    private static readonly AsyncLocal<RunSlot?> _slot = new();
    private static readonly List<RunSlot> Active = new();
    private static volatile RunSlot? _only;
    private static volatile bool _anyActive;

    /// <summary>A thread that did not inherit a run's context (rare: it was started without one) belongs to the only run there is, or to none.</summary>
    internal static RunSlot? Current => _slot.Value ?? _only;

    private static ISimTimeSource? _source => Current?.Clock;

    /// <summary>Starts a run in this execution context; <see cref="EndRun"/> on the same thread ends it.</summary>
    internal static RunSlot BeginRun()
    {
        var slot = new RunSlot();
        lock (Active)
        {
            Active.Add(slot);
            _only = Active.Count == 1 ? slot : null;
            _anyActive = true;
        }
        _slot.Value = slot;
        return slot;
    }

    /// <summary>Threads the script left behind fall back to the real system from here on.</summary>
    internal static void EndRun(RunSlot slot)
    {
        slot.Clock = null;
        slot.Bot = null;
        slot.Trace = null;
        lock (Active)
        {
            Active.Remove(slot);
            _only = Active.Count == 1 ? Active[0] : null;
            _anyActive = Active.Count > 0;
        }
        _slot.Value = null;
        slot.Start.Dispose();
    }

    public static ISimTimeSource? Source => _source;

    // ---------------------------------------------------------------- the run's private folders

    // Per run too, but apart from the slot: an inspected script has folders and no clock.
    private static readonly AsyncLocal<string?> _privateAppData = new();
    private static readonly string DetachedAppData = Path.Combine(Path.GetTempPath(), "SkuaSim", "detached-appdata");

    /// <summary>The run's stand-in for %APPDATA% (SkuaSim.Core.Runtime.ScriptFolders), null outside a run.</summary>
    public static string? PrivateAppData
    {
        get => _privateAppData.Value;
        set => _privateAppData.Value = value;
    }

    /// <summary>The running script's sandbox (network refusals, file overlay), null outside a run.</summary>
    public static RunSandbox? Sandbox => RunAppData is { } appData ? Sandboxes.GetOrAdd(appData, a => new RunSandbox(Path.Combine(a, "overlay"))) : null;

    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, RunSandbox> Sandboxes = new(StringComparer.OrdinalIgnoreCase);

    // A thread that did not inherit the run's context still never gets the user's folder while a simulation runs.
    private static string? RunAppData => _privateAppData.Value ?? (_anyActive ? DetachedAppData : null);

    /// <summary>Replaces <c>ClientFileSources.SkuaOptionsDIR</c> in compiled scripts.</summary>
    public static string SkuaOptionsDIR => RunAppData is { } appData
        ? Path.Combine(appData, "VibeSkua", "options")
        : Skua.Core.Models.ClientFileSources.SkuaOptionsDIR;

    /// <summary>Replaces <c>Environment.GetFolderPath</c> in compiled scripts: ApplicationData is the run's private one.</summary>
    public static string GetFolderPath(Environment.SpecialFolder folder) =>
        folder == Environment.SpecialFolder.ApplicationData && RunAppData is { } appData ? appData : Environment.GetFolderPath(folder);

    public static string GetFolderPath(Environment.SpecialFolder folder, Environment.SpecialFolderOption option) =>
        folder == Environment.SpecialFolder.ApplicationData && RunAppData is { } appData ? appData : Environment.GetFolderPath(folder, option);

    // Army scripts make a room number out of these two, and that room's luck with it: the same on every PC.
    public const string MachineName = "SKUASIM";
    public const string UserName = "player";

    // CoreBots collects garbage after every join and jump. In the process that holds the game data of all runs, one collection takes about
    // 0.3 s and stops the runs beside this one; nothing in a run depends on it.
    public static void Collect(params object[] _) { }
    public static void WaitForPendingFinalizers() { }

    public static void Sleep(int millisecondsTimeout)
    {
        var src = _source;
        if (src == null)
        {
            Thread.Sleep(millisecondsTimeout);
            return;
        }
        src.Sleep(Math.Max(0, millisecondsTimeout));
    }

    public static void Sleep(TimeSpan timeout) => Sleep((int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue));

    public static Task Delay(int millisecondsDelay) => Delay(millisecondsDelay, CancellationToken.None);

    public static Task Delay(int millisecondsDelay, CancellationToken cancellationToken)
    {
        var src = _source;
        return src == null
            ? Task.Delay(millisecondsDelay, cancellationToken)
            : src.Delay(Math.Max(0, millisecondsDelay), cancellationToken);
    }

    public static Task Delay(TimeSpan delay) => Delay((int)Math.Clamp(delay.TotalMilliseconds, 0, int.MaxValue), CancellationToken.None);

    public static Task Delay(TimeSpan delay, CancellationToken cancellationToken) =>
        Delay((int)Math.Clamp(delay.TotalMilliseconds, 0, int.MaxValue), cancellationToken);

    // Task.Run → managed flows (one script thread at a time, in virtual-time order; see SimClock.Flows.cs). Same
    // overload set as Task.Run so the rewritten call binds to the same shape.
    public static Task Run(Action action) => Run(action, CancellationToken.None);

    public static Task Run(Action action, CancellationToken cancellationToken) =>
        _source is { } src
            ? src.StartFlow(() => { action(); return null; }, cancellationToken)
            : Task.Run(action, cancellationToken);

    public static Task Run(Func<Task?> function) => Run(function, CancellationToken.None);

    public static Task Run(Func<Task?> function, CancellationToken cancellationToken) =>
        _source is { } src ? src.StartFlow(function, cancellationToken) : Task.Run(function, cancellationToken);

    public static Task<TResult> Run<TResult>(Func<TResult> function) => Run(function, CancellationToken.None);

    public static Task<TResult> Run<TResult>(Func<TResult> function, CancellationToken cancellationToken) =>
        _source is { } src
            ? src.StartFlow<TResult>(() => Task.FromResult(function()), cancellationToken)
            : Task.Run(function, cancellationToken);

    public static Task<TResult> Run<TResult>(Func<Task<TResult>?> function) => Run(function, CancellationToken.None);

    public static Task<TResult> Run<TResult>(Func<Task<TResult>?> function, CancellationToken cancellationToken) =>
        _source is { } src ? src.StartFlow(function, cancellationToken) : Task.Run(function, cancellationToken);

    // Task.WaitAll / Task.WaitAny: the waiting thread keeps virtual time (and the other flows) moving instead of
    // blocking, and the timeout is virtual. Exceptions and return values come from the real API once it is settled.
    public static void WaitAll(params Task[] tasks) => WaitAll(tasks, Timeout.Infinite, CancellationToken.None);

    public static bool WaitAll(Task[] tasks, int millisecondsTimeout) => WaitAll(tasks, millisecondsTimeout, CancellationToken.None);

    public static bool WaitAll(Task[] tasks, TimeSpan timeout) => WaitAll(tasks, ToTimeoutMs(timeout), CancellationToken.None);

    public static void WaitAll(Task[] tasks, CancellationToken cancellationToken) => WaitAll(tasks, Timeout.Infinite, cancellationToken);

    public static bool WaitAll(Task[] tasks, int millisecondsTimeout, CancellationToken cancellationToken)
    {
        if (_source is not { } src)
            return Task.WaitAll(tasks, millisecondsTimeout, cancellationToken);
        var settled = src.PumpUntil(() => cancellationToken.IsCancellationRequested || tasks.All(t => t.IsCompleted), TimeoutOrMax(millisecondsTimeout));
        cancellationToken.ThrowIfCancellationRequested();
        return settled && Task.WaitAll(tasks, 0, CancellationToken.None);
    }

    public static int WaitAny(params Task[] tasks) => WaitAny(tasks, Timeout.Infinite, CancellationToken.None);

    public static int WaitAny(Task[] tasks, int millisecondsTimeout) => WaitAny(tasks, millisecondsTimeout, CancellationToken.None);

    public static int WaitAny(Task[] tasks, TimeSpan timeout) => WaitAny(tasks, ToTimeoutMs(timeout), CancellationToken.None);

    public static int WaitAny(Task[] tasks, CancellationToken cancellationToken) => WaitAny(tasks, Timeout.Infinite, cancellationToken);

    public static int WaitAny(Task[] tasks, int millisecondsTimeout, CancellationToken cancellationToken)
    {
        if (_source is not { } src)
            return Task.WaitAny(tasks, millisecondsTimeout, cancellationToken);
        src.PumpUntil(() => cancellationToken.IsCancellationRequested || tasks.Any(t => t.IsCompleted), TimeoutOrMax(millisecondsTimeout));
        cancellationToken.ThrowIfCancellationRequested();
        return Task.WaitAny(tasks, 0, CancellationToken.None);
    }

    private static int ToTimeoutMs(TimeSpan timeout) =>
        timeout == Timeout.InfiniteTimeSpan ? Timeout.Infinite : (int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);

    private static long TimeoutOrMax(int millisecondsTimeout) => millisecondsTimeout < 0 ? long.MaxValue : millisecondsTimeout;

    /// <summary>A script's <c>new Random()</c>: seeded from the run seed (creation order), so it repeats with it.</summary>
    public static Random NewRandom() => _source is { } src ? new Random(src.NextScriptRandomSeed()) : new Random();

    public static DateTime Now => _source?.Now ?? DateTime.Now;
    public static DateTime UtcNow => _source is { } src ? src.Now.ToUniversalTime() : DateTime.UtcNow;
    public static DateTime Today => Now.Date;
    public static DateTimeOffset OffsetNow => _source is { } src ? new DateTimeOffset(src.Now) : DateTimeOffset.Now;
    public static DateTimeOffset OffsetUtcNow => _source is { } src ? new DateTimeOffset(src.Now).ToUniversalTime() : DateTimeOffset.UtcNow;
    public static long TickCount64 => _source is { } src ? 10_000_000 + src.ElapsedMilliseconds : Environment.TickCount64;
    public static int TickCount => unchecked((int)TickCount64);
}

/// <summary>
/// Drop-in replacement for System.Diagnostics.Stopwatch driven by the virtual clock.
/// </summary>
public sealed class SimStopwatch
{
    public static readonly long Frequency = TimeSpan.TicksPerSecond;
    public static readonly bool IsHighResolution = true;

    private long _startTicks;
    private long _accumulatedTicks;

    public bool IsRunning { get; private set; }

    public TimeSpan Elapsed => new(ElapsedTicks);
    public long ElapsedMilliseconds => ElapsedTicks / TimeSpan.TicksPerMillisecond;
    public long ElapsedTicks => _accumulatedTicks + (IsRunning ? GetTimestamp() - _startTicks : 0);

    public static SimStopwatch StartNew()
    {
        var sw = new SimStopwatch();
        sw.Start();
        return sw;
    }

    public void Start()
    {
        if (IsRunning)
            return;
        _startTicks = GetTimestamp();
        IsRunning = true;
    }

    public void Stop()
    {
        if (!IsRunning)
            return;
        _accumulatedTicks += GetTimestamp() - _startTicks;
        IsRunning = false;
    }

    public void Reset()
    {
        _accumulatedTicks = 0;
        IsRunning = false;
    }

    public void Restart()
    {
        _accumulatedTicks = 0;
        _startTicks = GetTimestamp();
        IsRunning = true;
    }

    public static long GetTimestamp() => SimHooks.TickCount64 * TimeSpan.TicksPerMillisecond;

    public static TimeSpan GetElapsedTime(long startingTimestamp) => new(GetTimestamp() - startingTimestamp);

    public static TimeSpan GetElapsedTime(long startingTimestamp, long endingTimestamp) => new(endingTimestamp - startingTimestamp);

    public override string ToString() => Elapsed.ToString();
}
