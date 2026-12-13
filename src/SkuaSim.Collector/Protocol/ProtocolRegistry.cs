namespace SkuaSim.Collector.Protocol;

public enum PacketDirection
{
    Inbound,
    Outbound,
    System
}

/// <summary>What may be kept of a command or field. Everything not registered is <see cref="Unknown"/>.</summary>
public enum DataVerdict
{
    /// <summary>Not classified yet: only its existence, type and count may be kept, never its value.</summary>
    Unknown,

    /// <summary>Game data: the value may be stored.</summary>
    Game,

    /// <summary>Account or personal data: neither the value nor anything derived from it may be stored.</summary>
    Account
}

/// <summary>A protocol command. <paramref name="CountOnly"/>: its payload is never sampled, only its name is counted.</summary>
public sealed record CommandRule(PacketDirection Direction, string Command, string Owner, bool CountOnly, string Note);

/// <summary>
/// The single list of AQW commands and fields and what the Collector may keep of them. It is an allowlist: a value is
/// stored only when its field is registered as <see cref="DataVerdict.Game"/>. Paths are lists of segments; numeric keys
/// and array indexes are "#", and a "*" in a rule matches one dynamic key (such as a player name), which must never be
/// written out. Each area registers its rules in its own partial file.
/// </summary>
public static partial class ProtocolRegistry
{
    private static readonly Dictionary<(PacketDirection, string), CommandRule> CommandRules = new();
    private static readonly Dictionary<(PacketDirection, string), List<(string[] Path, DataVerdict Verdict)>> FieldRules = new();

    static ProtocolRegistry()
    {
        RegisterItems();
        RegisterCombat();
        RegisterGeneral();
    }

    static partial void RegisterItems();
    static partial void RegisterCombat();
    static partial void RegisterGeneral();

    public static IReadOnlyCollection<CommandRule> Commands => CommandRules.Values;

    public static CommandRule? FindCommand(PacketDirection direction, string command) =>
        CommandRules.GetValueOrDefault((direction, command));

    /// <summary>
    /// Verdict of one field. An <see cref="DataVerdict.Account"/> rule always wins, also over its children; otherwise a
    /// rule must match the whole path. A count-only command has no readable field.
    /// </summary>
    public static DataVerdict Classify(PacketDirection direction, string command, IReadOnlyList<string> path)
    {
        if (FindCommand(direction, command) is not { CountOnly: false } || !FieldRules.TryGetValue((direction, command), out var rules))
            return DataVerdict.Unknown;

        var verdict = DataVerdict.Unknown;
        foreach (var (rulePath, ruleVerdict) in rules)
        {
            if (ruleVerdict == DataVerdict.Account && rulePath.Length <= path.Count && Matches(rulePath, path))
                return DataVerdict.Account;
            if (ruleVerdict == DataVerdict.Game && rulePath.Length == path.Count && Matches(rulePath, path))
                verdict = DataVerdict.Game;
        }
        return verdict;
    }

    /// <summary>"#" for array indexes and integer keys; every other key is returned unchanged.</summary>
    public static string NormalizeSegment(string key) => long.TryParse(key, out _) ? "#" : key;

    private static void Command(PacketDirection direction, string command, string owner, string note = "", bool countOnly = false) =>
        CommandRules.Add((direction, command), new CommandRule(direction, command, owner, countOnly, note));

    /// <summary>Registers fields of a command; each path is dot-separated, e.g. "items.#.ItemID" or "p.*.intHP".</summary>
    private static void Fields(PacketDirection direction, string command, DataVerdict verdict, params string[] paths)
    {
        if (!FieldRules.TryGetValue((direction, command), out var rules))
            FieldRules[(direction, command)] = rules = new();
        foreach (var path in paths)
            rules.Add((path.Split('.'), verdict));
    }

    private static bool Matches(string[] rule, IReadOnlyList<string> path)
    {
        for (var i = 0; i < rule.Length; i++)
            if (rule[i] != "*" && !string.Equals(rule[i], path[i], StringComparison.Ordinal))
                return false;
        return true;
    }
}
