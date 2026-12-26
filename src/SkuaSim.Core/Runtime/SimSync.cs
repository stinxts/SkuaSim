using System.Security.Cryptography;
using System.Text;

namespace SkuaSim.Runtime;

public sealed partial class RunSandbox : IDisposable
{
    private readonly string _names = "SkuaSim-" + Guid.NewGuid().ToString("N") + "-"; // only a name for the PC's list: nothing in the run shows it
    private readonly List<WaitHandle> _named = [];

    /// <summary>The names stay the PC's: the run meets others in them (<see cref="SkuaSim.Core.Runtime.SimulationRunOptions.SharesNamedObjectsWithPc"/>).</summary>
    public bool PcNames { get; set; }

    /// <summary>The PC's name for a named mutex, event or semaphore of this run.</summary>
    internal string NameOf(string name) => PcNames ? name : @"Local\" + _names + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)));

    /// <summary>
    /// Holds on to a named object until the run ends or the script closes it: one that the script only forgot would vanish when the garbage
    /// collector comes by, and with it whether the next account finds it.
    /// </summary>
    internal void Keep(WaitHandle handle)
    {
        lock (_gate)
        {
            if (_named.Count >= 64)
                _named.RemoveAll(h => h.SafeWaitHandle.IsClosed);
            _named.Add(handle);
        }
    }

    /// <summary>Somebody outside the run may hold it, and he works in real time.</summary>
    internal bool HeldOutside(WaitHandle handle)
    {
        if (!PcNames)
            return false;
        lock (_gate)
            return _named.Contains(handle);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _named.ForEach(h => h.Dispose());
            _named.Clear();
        }
    }
}

/// <summary>
/// Mutexes, events and semaphores of compiled scripts (Compilation/SandboxRewriter). Named ones belong to the run: its accounts meet in them, as
/// clients on one PC do, two runs never. A wait gives the turn away and takes virtual time, instead of blocking the only thread that works.
/// </summary>
public static class SimSync
{
    /// <summary>How often a waiting script looks again.</summary>
    internal const int LookEveryMs = 10;

    public static string? Name(string? name) => string.IsNullOrEmpty(name) || SimHooks.Sandbox is not { } sandbox ? name : sandbox.NameOf(name);

    public static T Keep<T>(T handle) where T : WaitHandle
    {
        SimHooks.Sandbox?.Keep(handle);
        return handle;
    }

    /// <summary>Stands in for the receiver of "WaitOne".</summary>
    public static SimWait? On(WaitHandle? handle) => handle == null ? null : new(handle);

    public static int WaitAny(WaitHandle[] waitHandles) => WaitAny(waitHandles, Timeout.Infinite);
    public static int WaitAny(WaitHandle[] waitHandles, TimeSpan timeout) => WaitAny(waitHandles, Ms(timeout));
    public static int WaitAny(WaitHandle[] waitHandles, int millisecondsTimeout, bool exitContext) => WaitAny(waitHandles, millisecondsTimeout);
    public static int WaitAny(WaitHandle[] waitHandles, TimeSpan timeout, bool exitContext) => WaitAny(waitHandles, Ms(timeout));

    public static int WaitAny(WaitHandle[] waitHandles, int millisecondsTimeout)
    {
        var got = WaitHandle.WaitTimeout;
        Wait(waitHandles, ms => (got = WaitHandle.WaitAny(waitHandles, ms)) != WaitHandle.WaitTimeout, millisecondsTimeout);
        return got;
    }

    public static bool WaitAll(WaitHandle[] waitHandles) => WaitAll(waitHandles, Timeout.Infinite);
    public static bool WaitAll(WaitHandle[] waitHandles, TimeSpan timeout) => WaitAll(waitHandles, Ms(timeout));
    public static bool WaitAll(WaitHandle[] waitHandles, int millisecondsTimeout, bool exitContext) => WaitAll(waitHandles, millisecondsTimeout);
    public static bool WaitAll(WaitHandle[] waitHandles, TimeSpan timeout, bool exitContext) => WaitAll(waitHandles, Ms(timeout));
    public static bool WaitAll(WaitHandle[] waitHandles, int millisecondsTimeout) => Wait(waitHandles, ms => WaitHandle.WaitAll(waitHandles, ms), millisecondsTimeout);

    internal static int Ms(TimeSpan timeout) => timeout == Timeout.InfiniteTimeSpan ? Timeout.Infinite : (int)Math.Clamp(timeout.TotalMilliseconds, 0, int.MaxValue);

    /// <summary><paramref name="take"/> gets how long it may block for real: not at all in a run, unless another run may hold one of the handles.</summary>
    internal static bool Wait(IEnumerable<WaitHandle> handles, Func<int, bool> take, int timeoutMs)
    {
        if (SimHooks.Source is not { } clock || SimHooks.Sandbox is { } sandbox && handles.Any(sandbox.HeldOutside))
            return take(timeoutMs);
        return take(0) || timeoutMs != 0 && clock.WaitForHandle(() => take(0), timeoutMs < 0 ? long.MaxValue : timeoutMs);
    }
}

/// <summary>"WaitOne" in virtual time. The thread that waits also takes the mutex, so it can release it.</summary>
public sealed class SimWait(WaitHandle handle)
{
    public bool WaitOne() => WaitOne(Timeout.Infinite);
    public bool WaitOne(int millisecondsTimeout) => SimSync.Wait([handle], handle.WaitOne, millisecondsTimeout);
    public bool WaitOne(TimeSpan timeout) => WaitOne(SimSync.Ms(timeout));
    public bool WaitOne(int millisecondsTimeout, bool exitContext) => WaitOne(millisecondsTimeout);
    public bool WaitOne(TimeSpan timeout, bool exitContext) => WaitOne(timeout);
}
