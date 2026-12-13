using System.Globalization;
using System.Text;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Diagnostics;

/// <summary>What the coverage report found, for the plugin's menu.</summary>
public sealed record CoverageSummary(int NewCommands, int NewFields, int NeverSeen);

/// <summary>
/// coverage_report.md, written next to packet_schemas.json at every flush: what AQW sends that nobody classified yet, and
/// which game commands have not been seen. Built only from names, types and counts.
/// </summary>
public static class ProtocolCoverage
{
    public static (string Report, CoverageSummary Summary) Build(PacketSchemaDocument doc)
    {
        var seen = new Dictionary<(PacketDirection, string), long>();
        foreach (var (name, count) in doc.CommandCounts)
            if (CommandOfCount(name) is { } command)
                seen[command] = seen.GetValueOrDefault(command) + count;

        var newCommands = seen.Where(kv => ProtocolRegistry.FindCommand(kv.Key.Item1, kv.Key.Item2) == null)
            .OrderByDescending(kv => kv.Value).ToList();

        var newFields = new List<(string Command, string Path, FieldObservation Seen)>();
        foreach (var (commandKey, fields) in doc.Fields)
        {
            var (direction, command) = ProtocolFieldRegister.ParseCommandKey(commandKey);
            if (ProtocolRegistry.FindCommand(direction, command) is not { CountOnly: false })
                continue; // a new command is listed as such; a count-only one has no fields
            foreach (var (path, observation) in fields)
                if (path != "cmd" && !ProtocolRegistry.KnownWithoutValue.Contains(path[(path.LastIndexOf('.') + 1)..]) && observation.Types.Keys.Any(t => t is not ("obj" or "arr")) &&
                    ProtocolRegistry.Classify(direction, command, path.Split('.')) == DataVerdict.Unknown)
                    newFields.Add((commandKey, path, observation));
        }

        var neverSeen = ProtocolRegistry.Commands
            .Where(c => !c.CountOnly && !seen.ContainsKey((c.Direction, c.Command)) &&
                        !c.Command.StartsWith(ProtocolRegistry.ClientObjectPrefix, StringComparison.Ordinal) && !c.Command.StartsWith("world.", StringComparison.Ordinal))
            .OrderBy(c => c.Direction).ThenBy(c => c.Command, StringComparer.Ordinal).ToList();

        var text = new StringBuilder()
            .AppendLine("# Protocol coverage")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"Updated {doc.LastUpdatedUtc:yyyy-MM-dd HH:mm} UTC. Names, types and counts only.")
            .AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"## New commands ({newCommands.Count})")
            .AppendLine("Seen but not in the registry. Their values are not stored.")
            .AppendLine();
        foreach (var (command, count) in newCommands)
            text.AppendLine(CultureInfo.InvariantCulture, $"- `{ProtocolFieldRegister.CommandKey(command.Item1, command.Item2)}`: {count}");

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"## New fields in known commands ({newFields.Count})")
            .AppendLine("No verdict yet (game or account). `<key>` is a map key that could be a name.").AppendLine()
            .AppendLine("| Command | Field | Types | First seen |").AppendLine("|---|---|---|---|");
        foreach (var (command, path, observation) in newFields.OrderByDescending(f => f.Seen.FirstSeenUtc.Date).ThenBy(f => f.Command, StringComparer.Ordinal).ThenBy(f => f.Path, StringComparer.Ordinal))
            text.AppendLine(CultureInfo.InvariantCulture,
                $"| {command} | `{path}` | {string.Join(", ", observation.Types.Select(t => $"{t.Key} {t.Value}"))} | {observation.FirstSeenUtc:yyyy-MM-dd} |");

        text.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"## Game commands never seen ({neverSeen.Count})").AppendLine();
        foreach (var command in neverSeen)
            text.AppendLine($"- `{ProtocolFieldRegister.CommandKey(command.Direction, command.Command)}`{(command.Note.Length > 0 ? ": " + command.Note : "")}");

        text.AppendLine().AppendLine("## Packets not used").AppendLine()
            .AppendLine("`injected`: made by a script, not sent by the server. `unverified`: used although its raw message was missing. `dropped`: lost, with the reason.")
            .AppendLine();
        foreach (var (name, count) in doc.CommandCounts.Where(c => IsOutcome(c.Key)).OrderByDescending(c => c.Value))
            text.AppendLine(CultureInfo.InvariantCulture, $"- {name}: {count}");

        return (text.ToString(), new CoverageSummary(newCommands.Count, newFields.Count, neverSeen.Count));
    }

    private static bool IsOutcome(string name) =>
        name.StartsWith("injected:", StringComparison.Ordinal) || name.StartsWith("unverified:", StringComparison.Ordinal) ||
        name.StartsWith("dropped:", StringComparison.Ordinal);

    /// <summary>The command behind a census entry, or null for the Collector's own counters (keys:, mana:, probe:, dropped:...).</summary>
    private static (PacketDirection, string)? CommandOfCount(string name)
    {
        if (name.StartsWith("out:", StringComparison.Ordinal))
            return name.Contains('<') ? null : (PacketDirection.Outbound, name[4..]);
        if (name.StartsWith("str:", StringComparison.Ordinal))
            return (PacketDirection.Inbound, name);
        if (name.StartsWith("sysxml:", StringComparison.Ordinal))
            return name.Contains('<') ? null : (PacketDirection.System, name[(name.LastIndexOf(':') + 1)..]);
        return name.Contains(':') || name.Contains('<') ? null : (PacketDirection.Inbound, name);
    }
}
