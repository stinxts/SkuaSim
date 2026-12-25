using SkuaSim.Core.Proxies;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.Api;

/// <summary>Which Bot.Options / Bot.Lite values change what SkuaSim does, and which set values do not.</summary>
public static class OptionEffects
{
    private static readonly HashSet<string> Functional = new(StringComparer.OrdinalIgnoreCase)
    {
        "AcceptACDrops", "AcceptAllDrops", "RejectAllDrops", "AggroMonsters", "AggroAllMonsters", "HuntDelay", "ActionDelay",
        "RestPackets", "MaximumTries", "JoinMapTries", "QuestAcceptAndCompleteTries", "PrivateRooms", "PrivateNumber", "AutoRelogin", "ReloginTryDelay", "SafeRelogin",
        "InfiniteRange"
    };

    private static readonly HashSet<string> FunctionalLite = new(StringComparer.OrdinalIgnoreCase) { "ReacceptQuest" };

    /// <summary>"Bot.Options.X" / "Bot.Lite.Y" names set away from the default with no effect in the simulator, sorted.</summary>
    public static List<string> Without(SimContext ctx)
    {
        var result = new List<string>();
        Collect(ctx.OptionsState, "Bot.Options", Functional, result);
        Collect(ctx.LiteState, "Bot.Lite", FunctionalLite, result);
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static void Collect(ProxyState? state, string prefix, HashSet<string> functional, List<string> result)
    {
        if (state == null)
            return;
        var values = new Dictionary<string, object?>(state.Values, StringComparer.Ordinal);
        if (state.Handler is LiteApi lite)
            foreach (var (name, value) in lite.SetValues)
                values.TryAdd(name, value);
        foreach (var (name, value) in values)
        {
            if (functional.Contains(name))
                continue;
            object? byDefault = null;
            var known = state.Handler is IPropertyDefaults defaults && defaults.TryGetDefault(name, out byDefault);
            // Bot.Lite defaults are the client's saved preferences (not known here): off / empty counts as the default.
            if (state.Handler is LiteApi)
                byDefault = value switch { bool => false, string => "", _ => null };
            else if (!known)
                continue;
            if (!Equals(value, byDefault))
                result.Add($"{prefix}.{name}");
        }
    }
}
