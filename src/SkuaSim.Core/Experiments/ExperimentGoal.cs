using System.Collections;
using System.Globalization;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Experiments;

/// <summary>
/// One number of a finished run by which combinations are ranked. Names: success, time, kpm, fightingKpm, kills, deaths, gold, questTurnIns,
/// item:&lt;name&gt; (owned at the end), drops:&lt;name&gt;. Any other number of the report by its path in the report JSON, for example
/// "FinalState.Level" or "KillsByMonster.Slime"; the file then says whether high or low is better.
/// </summary>
public sealed class ExperimentGoal
{
    public required string Name { get; init; }
    public required bool HighIsBetter { get; init; }
    private Func<SimulationReport, double?> Read { get; init; } = _ => null;

    /// <summary>Null: this run has no such number (the time of a run that did not succeed).</summary>
    public double? Of(SimulationReport report) => Read(report);

    public bool IsSuccess => Name == "success";
    public bool IsTime => Name == "time";

    /// <summary>Success: the scenario's asserts when it has some, else the script ran to its end or stopped by itself.</summary>
    public static bool Succeeded(SimulationReport report) => report.Assertions.Count > 0
        ? report.AssertionsFailed == 0
        : report.Outcome is SimulationOutcome.Completed or SimulationOutcome.StoppedByScript;

    /// <summary><paramref name="best"/>: "high" or "low"; null takes the direction of a known name.</summary>
    public static ExperimentGoal Parse(string text, string? best)
    {
        text = text.Trim();
        bool? high = best?.Trim().ToLowerInvariant() switch
        {
            null => null,
            "high" => true,
            "low" => false,
            _ => throw new InvalidDataException($"goal '{text}': \"best\" is \"high\" or \"low\", not '{best}'.")
        };
        ExperimentGoal Known(string name, bool usually, Func<SimulationReport, double?> read) => new() { Name = name, HighIsBetter = high ?? usually, Read = read };
        var parts = text.Split(':', 2);
        var item = parts.Length == 2 ? parts[1].Trim() : "";
        switch (parts[0].ToLowerInvariant())
        {
            case "success" when item == "": return Known("success", true, r => Succeeded(r) ? 1 : 0);
            case "time" when item == "": return Known("time", false, r => Succeeded(r) ? r.VirtualDuration.TotalMinutes : null);
            case "kpm" when item == "": return Known("kpm", true, r => r.TotalKpm ?? 0);
            case "fightingkpm" when item == "": return Known("fightingKpm", true, r => r.FightingKpm ?? 0);
            case "kills" when item == "": return Known("kills", true, r => r.Kills);
            case "deaths" when item == "": return Known("deaths", false, r => r.Deaths);
            case "gold" when item == "": return Known("gold", true, r => r.FinalState.Gold - r.InitialState.Gold);
            case "questturnins" when item == "": return Known("questTurnIns", true, r => r.QuestTurnIns.Values.Sum());
            case "item" when item != "": return Known($"item:{item}", true, r => Owned(r.FinalState, item));
            case "drops" when item != "": return Known($"drops:{item}", true, r => r.DropsByItem.Where(d => Same(d.Key, item)).Sum(d => d.Value));
        }
        CheckPath(text);
        return new() { Name = text, HighIsBetter = high ?? throw new InvalidDataException($"goal '{text}': say which is better, {{ \"number\": \"{text}\", \"best\": \"high\" }} or \"low\"."), Read = r => ReadPath(r, text) };
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static double Owned(WorldSnapshot state, string item) =>
        state.Inventory.Concat(state.Bank).Concat(state.TempInventory).Where(i => Same(i.Name, item)).Sum(i => (double)i.Quantity);

    // ---------------------------------------------------------------- a path into the report

    private static void CheckPath(string path)
    {
        var type = typeof(SimulationReport);
        var segments = path.Split('.');
        if (Same(path, nameof(SimulationReport.RealDuration)) || Same(path, nameof(SimulationReport.CompileDuration)))
            throw new InvalidDataException($"goal '{path}' is real time of this PC, not a result of the run.");
        for (var i = 0; i < segments.Length; i++)
        {
            if (typeof(IDictionary).IsAssignableFrom(type))
            {
                type = type.GetGenericArguments()[1]; // the rest of the path is the key
                break;
            }
            type = type.GetProperties().FirstOrDefault(p => Same(p.Name, segments[i]))?.PropertyType
                   ?? throw new InvalidDataException($"goal '{path}': the report has no '{string.Join('.', segments.Take(i + 1))}'.");
            type = Nullable.GetUnderlyingType(type) ?? type;
        }
        if (type != typeof(TimeSpan) && type != typeof(bool) && !(type.IsPrimitive && type != typeof(char)) && type != typeof(decimal))
            throw new InvalidDataException($"goal '{path}' is not a number of the report.");
    }

    private static double? ReadPath(object report, string path)
    {
        object? value = report;
        var segments = path.Split('.');
        for (var i = 0; i < segments.Length && value != null; i++)
        {
            if (value is IDictionary entries)
            {
                var key = string.Join('.', segments.Skip(i));
                value = entries.Keys.Cast<object>().Where(k => Same(Convert.ToString(k, CultureInfo.InvariantCulture)!, key)).Select(k => entries[k]).FirstOrDefault() ?? 0;
                break;
            }
            value = value.GetType().GetProperties().First(p => Same(p.Name, segments[i])).GetValue(value);
        }
        return value switch { null => null, TimeSpan t => t.TotalMinutes, _ => Convert.ToDouble(value, CultureInfo.InvariantCulture) };
    }
}
