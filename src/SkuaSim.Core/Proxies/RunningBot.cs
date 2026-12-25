using System.Reflection;
using Skua.Core.Interfaces;

namespace SkuaSim.Core.Proxies;

/// <summary>
/// What scripts get from Skua's process-wide <c>IScriptInterface.Instance</c>: each call goes to the bot of the run it comes from
/// (<see cref="SkuaSim.Runtime.SimHooks.Current"/>), so that runs can go in parallel. Must be public and non-sealed (DispatchProxy).
/// </summary>
public class RunningBot : DispatchProxy
{
    private static readonly Lazy<bool> Installed = new(() =>
    {
        typeof(IScriptInterface).GetProperty(nameof(IScriptInterface.Instance), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, Create<IScriptInterface, RunningBot>());
        return true;
    });

    internal static void Install() => _ = Installed.Value;

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
        targetMethod!.Invoke(SkuaSim.Runtime.SimHooks.Current?.Bot ?? throw new InvalidOperationException("IScriptInterface.Instance was used outside a run."),
            BindingFlags.DoNotWrapExceptions, null, args, null);
}
