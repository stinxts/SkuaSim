using System.Collections.Concurrent;
using System.Globalization;

namespace SkuaSim.Runtime;

/// <summary>
/// What a script changes in its whole process, kept in its own run: many runs share one process, one after the other
/// and side by side, and none may change another. CoreBots' SetOptions sets the default culture of every thread.
/// </summary>
public static partial class SimHooks
{
    internal sealed partial class RunSlot
    {
        internal readonly CultureScope Start = CultureScope.English();
        internal CultureInfo? DefaultCulture, DefaultUICulture;
        internal readonly ConcurrentDictionary<string, string?> Variables = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The invariant culture until disposed: runs start in it and reports are written in it, so neither depends on the PC's language
    /// (the text and the numbers a script reads and writes are the same on every PC).
    /// </summary>
    internal readonly struct CultureScope : IDisposable
    {
        private readonly CultureInfo _culture, _uiCulture;

        private CultureScope(CultureInfo culture, CultureInfo uiCulture) => (_culture, _uiCulture) = (culture, uiCulture);

        public static CultureScope English()
        {
            var before = new CultureScope(CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
            return before;
        }

        public void Dispose() => (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (_culture, _uiCulture);
    }

    /// <summary>
    /// Replaces <c>CultureInfo.DefaultThreadCurrentCulture</c> in compiled scripts. As in .NET it reaches the threads with no culture of
    /// their own: here the thread that sets it and those it starts afterwards. Threads already running keep theirs. Outside a run it does nothing.
    /// </summary>
    public static CultureInfo? DefaultThreadCurrentCulture
    {
        get => Current?.DefaultCulture;
        set
        {
            if (Current is not { } slot)
                return;
            if (CultureInfo.CurrentCulture.Equals(slot.DefaultCulture ?? CultureInfo.InvariantCulture))
                CultureInfo.CurrentCulture = value ?? CultureInfo.InvariantCulture;
            slot.DefaultCulture = value;
        }
    }

    /// <summary>Replaces <c>CultureInfo.DefaultThreadCurrentUICulture</c>, as <see cref="DefaultThreadCurrentCulture"/>.</summary>
    public static CultureInfo? DefaultThreadCurrentUICulture
    {
        get => Current?.DefaultUICulture;
        set
        {
            if (Current is not { } slot)
                return;
            if (CultureInfo.CurrentUICulture.Equals(slot.DefaultUICulture ?? CultureInfo.InvariantCulture))
                CultureInfo.CurrentUICulture = value ?? CultureInfo.InvariantCulture;
            slot.DefaultUICulture = value;
        }
    }

    /// <summary>Replaces <c>Environment.SetEnvironmentVariable</c>: only the run sees the change, for the process, the user and the machine alike.</summary>
    public static void SetEnvironmentVariable(string variable, string? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(variable);
        if (Current is { } slot)
            slot.Variables[variable] = string.IsNullOrEmpty(value) ? null : value;
    }

    public static void SetEnvironmentVariable(string variable, string? value, EnvironmentVariableTarget _) => SetEnvironmentVariable(variable, value);

    public static string? GetEnvironmentVariable(string variable) =>
        variable != null && Current is { } slot && slot.Variables.TryGetValue(variable, out var own) ? own : Environment.GetEnvironmentVariable(variable!);

    public static string? GetEnvironmentVariable(string variable, EnvironmentVariableTarget target) =>
        variable != null && Current is { } slot && slot.Variables.TryGetValue(variable, out var own) ? own : Environment.GetEnvironmentVariable(variable!, target);
}
