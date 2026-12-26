using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.Experiments;

/// <summary>
/// The table of an experiment as Markdown and as JSON. Neither holds anything that depends on the PC or on the number of jobs.
/// </summary>
public static class ExperimentReport
{
    private const int MaxRows = 50;
    private const int MaxCauses = 5;
    private const int MaxInvented = 15;

    /// <param name="command">The start of the command that runs this experiment, for the lines that repeat a run.</param>
    public static string ToMarkdown(ExperimentResult result, string command)
    {
        using var english = SkuaSim.Runtime.SimHooks.CultureScope.English();
        var file = result.File;
        var rows = result.Rows;
        var sb = new StringBuilder();
        sb.AppendLine($"# Experiment: {file.Name}");
        if (!string.IsNullOrWhiteSpace(file.Description))
            sb.AppendLine(file.Description);
        sb.AppendLine();
        var scripts = rows.Select(r => Path.GetFileName(r.Combination.ScriptPath)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);
        sb.AppendLine($"- **Script:** {string.Join(", ", scripts.Select(s => $"`{s}`"))}{(file.ScenarioPath is { } path ? $", scenario `{Path.GetFileName(path)}`" : "")}");
        sb.AppendLine($"- **Combinations:** {file.Combinations:N0} exist, {rows.Count:N0} tested, {result.Runs:N0} runs ({(result.Mode == "all" ? "every combination" : "one part changed at a time")})");
        sb.AppendLine($"- **Seeds:** {string.Join(", ", file.Seeds.Take(12))}{(file.Seeds.Count > 12 ? $", ... ({file.Seeds.Count})" : "")}; the same ones for every combination{(rows.Any(r => r.Runs.Count > file.Seeds.Count) ? $"; the closest ones ran {file.Seeds.Count * 2}" : "")}");
        sb.AppendLine($"- **Ranked by:** {string.Join(", then ", file.Goals.Select(g => $"{g.Name} ({(g.HighIsBetter ? "high" : "low")} is better)"))}");
        foreach (var note in file.Notes)
            sb.AppendLine($"- {note}");
        if (result.Mode == "step" && rows.Count < file.Combinations)
            sb.AppendLine("- **Not every combination was tested, so the best one below is the best one found. It is not proven to be the best of all.**");
        sb.AppendLine();

        var extra = file.Goals.Select((g, i) => (Goal: g, Index: i)).Where(g => !g.Goal.IsSuccess && !g.Goal.IsTime && g.Goal.Name is not ("kpm" or "deaths")).ToList();
        sb.AppendLine($"| # |{string.Concat(file.Parts.Select(p => $" {Cell(p.Name)} |"))} Runs | Success | Typical time | Best | Worst | KPM | Deaths |{string.Concat(extra.Select(e => $" {Cell(e.Goal.Name)} |"))} Confidence | Against the best |");
        sb.AppendLine($"|---|{string.Concat(Enumerable.Repeat("---|", file.Parts.Count + 9 + extra.Count))}");
        foreach (var row in rows.Take(MaxRows))
        {
            var minutes = row.SuccessMinutes;
            sb.Append($"| {row.Combination.Number} |");
            foreach (var value in Values(file, row))
                sb.Append($" {Cell(value)} |");
            sb.Append($" {row.Runs.Count} | {(100 * row.SuccessRate).ToString("0", CultureInfo.InvariantCulture)} % |");
            sb.Append(minutes.Count == 0 ? " - | - | - |" : $" {Time(ExperimentRow.Middle(minutes))} | {Time(minutes[0])} | {Time(minutes[^1])} |");
            sb.Append($" {Number(ExperimentRow.Middle(row.Runs.Select(r => r.Kpm).Order().ToList()))} | {Number(row.Runs.Average(r => r.Deaths))} |");
            foreach (var (goal, index) in extra)
                sb.Append($" {(row.Typical(index, goal) is { } v ? Number(v) : "-")} |");
            sb.Append($" {Confidence(row)} |");
            sb.AppendLine($" {Verdict(row, rows[0])} |");
        }
        sb.AppendLine();
        if (rows.Count > MaxRows)
            sb.AppendLine($"{rows.Count - MaxRows} more combinations are in the JSON file (`--json`).").AppendLine();
        sb.AppendLine("Times are virtual and only of runs that succeeded; typical is the middle one, KPM is kills per minute of the whole run, deaths are per run. "
                      + "\"Not decided\": the difference to the best is not larger than it varies from seed to seed.");
        sb.AppendLine();
        AppendSame(sb, result);
        AppendFailures(sb, rows, command);
        AppendDeaths(sb, rows);
        AppendRestsOn(sb, rows);
        AppendList(sb, "Problems of the scenario", rows, r => r.ScenarioProblems);
        AppendList(sb, "Runs that may not repeat", rows, r => r.CutByRealTime == null ? [] : [$"seed {r.Seed}: {r.CutByRealTime}"]);
        return sb.ToString();
    }

    private static IEnumerable<string> Values(ExperimentFile file, ExperimentRow row) => file.Parts.Select((p, i) => p.Values[row.Combination.Choice[i]].Name);

    private static string Verdict(ExperimentRow row, ExperimentRow best) => row == best ? "best" : (row.AgainstBest switch
    {
        Standing.Same => "the same",
        Standing.Worse => "worse",
        Standing.Better => "better on the seeds both ran", // the order goes by typical values, the comparison by means
        _ => "not decided"
    }) + (row.Dropped ? $", dropped after {row.Runs.Count}" : "");

    /// <summary>Values of a part that never made a difference: most often the script does not look at what they change.</summary>
    private static void AppendSame(StringBuilder sb, ExperimentResult result)
    {
        var file = result.File;
        var lines = new List<string>();
        for (var part = 0; part < file.Parts.Count; part++)
            for (var a = 0; a < file.Parts[part].Values.Count; a++)
                for (var b = a + 1; b < file.Parts[part].Values.Count; b++)
                {
                    var pairs = 0;
                    var equal = true;
                    foreach (var row in result.Rows.Where(r => r.Combination.Choice[part] == a))
                        if (result.Rows.FirstOrDefault(r => r.Combination.Choice[part] == b && r.Combination.Choice.Where((_, i) => i != part).SequenceEqual(row.Combination.Choice.Where((_, i) => i != part))) is { } other)
                        {
                            pairs++;
                            equal &= row.Runs.Zip(other.Runs).All(p => p.First.Fingerprint == p.Second.Fingerprint);
                        }
                    if (pairs > 0 && equal)
                        lines.Add($"- {file.Parts[part].Name}: \"{file.Parts[part].Values[a].Name}\" and \"{file.Parts[part].Values[b].Name}\"");
                }
        if (lines.Count == 0)
            return;
        sb.AppendLine("## No difference at all");
        sb.AppendLine("These values gave the same runs, step by step. Check that the script uses what they change.");
        foreach (var line in lines.Take(MaxInvented))
            sb.AppendLine(line);
        if (lines.Count > MaxInvented)
            sb.AppendLine($"- ... and {lines.Count - MaxInvented} more pairs");
        sb.AppendLine();
    }

    private static void AppendFailures(StringBuilder sb, IReadOnlyList<ExperimentRow> rows, string command)
    {
        var failing = rows.Where(r => r.Runs.Any(x => !x.Success)).ToList();
        if (failing.Count == 0)
            return;
        sb.AppendLine("## Why runs failed");
        foreach (var row in failing.Take(MaxRows))
        {
            var failed = row.Runs.Where(r => !r.Success).ToList();
            sb.AppendLine($"- **#{row.Combination.Number}**: {failed.Count} of {row.Runs.Count} runs");
            var causes = Causes(failed);
            foreach (var (cause, count, _) in causes.Take(MaxCauses))
                sb.AppendLine($"  - {count} x {Cell(cause)}");
            if (causes.Count > MaxCauses)
                sb.AppendLine($"  - {causes.Count - MaxCauses} more causes, {causes.Skip(MaxCauses).Sum(c => c.Count)} runs");
            var seed = causes[0].Seed;
            sb.AppendLine($"  - repeat seed {seed}: `{command} --only {row.Combination.Number} --seed {seed} --timeline run-{row.Combination.Number}-{seed}.jsonl`");
        }
        if (failing.Count > MaxRows)
            sb.AppendLine($"- {failing.Count - MaxRows} more combinations with failed runs are in the JSON file (`--json`).");
        sb.AppendLine();
    }

    /// <summary>Causes that differ only in their numbers are one; the text and the seed are those of the first run.</summary>
    public static List<(string Cause, int Count, int Seed)> Causes(IEnumerable<ExperimentRun> failed) =>
        failed.GroupBy(r => new string((r.Cause ?? "").Where(c => !char.IsDigit(c)).ToArray()))
            .Select(g => (g.First().Cause ?? "unknown", g.Count(), g.First().Seed))
            .OrderByDescending(c => c.Item2).ThenBy(c => c.Item1, StringComparer.Ordinal).ToList();

    private static void AppendDeaths(StringBuilder sb, IReadOnlyList<ExperimentRow> rows)
    {
        var deaths = rows.SelectMany(row => row.Runs.SelectMany(r => r.DeathCauses).GroupBy(d => d.Key).Select(g => (row.Combination.Number, Cause: g.Key, Count: g.Sum(d => d.Value))))
            .OrderByDescending(d => d.Count).ThenBy(d => d.Number).ThenBy(d => d.Cause, StringComparer.Ordinal).ToList();
        if (deaths.Count == 0)
            return;
        sb.AppendLine("## Deaths");
        foreach (var (number, cause, count) in deaths.Take(MaxInvented))
            sb.AppendLine($"- #{number}: {count} x {Cell(cause)}");
        if (deaths.Count > MaxInvented)
            sb.AppendLine($"- ... and {deaths.Count - MaxInvented} more");
        sb.AppendLine();
    }

    /// <summary>The least sure of the combination's runs.</summary>
    private static string Confidence(ExperimentRow row) => row.Runs.Select(r => r.Confidence).MinBy(ConfidenceReport.Order)!;

    private static void AppendRestsOn(StringBuilder sb, IReadOnlyList<ExperimentRow> rows)
    {
        sb.AppendLine("## What these results rest on");
        sb.AppendLine($"Confidence is that of the least sure run: {ConfidenceReport.Rule}.");
        if (rows.Any(r => r.Runs.Any(x => x.NotKnown.Count > 0)))
        {
            sb.AppendLine().AppendLine("Hardly or not known, and used:");
            AppendLines(sb, rows, r => r.NotKnown);
        }
        if (rows.Any(r => r.Runs.Any(x => x.Invented.Count > 0)))
        {
            sb.AppendLine().AppendLine("Nobody captured these, so the simulator made them up:");
            AppendLines(sb, rows, r => r.Invented);
        }
        sb.AppendLine();
    }

    private static void AppendList(StringBuilder sb, string title, IReadOnlyList<ExperimentRow> rows, Func<ExperimentRun, IEnumerable<string>> lines)
    {
        if (rows.All(r => r.Runs.All(x => !lines(x).Any())))
            return;
        sb.AppendLine($"## {title}");
        AppendLines(sb, rows, lines);
        sb.AppendLine();
    }

    private static void AppendLines(StringBuilder sb, IReadOnlyList<ExperimentRow> rows, Func<ExperimentRun, IEnumerable<string>> lines)
    {
        var found = rows.SelectMany(row => row.Runs.SelectMany(lines).Distinct().Select(text => (row.Combination.Number, Text: text))).GroupBy(l => l.Text)
            .Select(g => (Text: g.Key, Numbers: g.Select(l => l.Number).Order().ToList())).OrderByDescending(l => l.Numbers.Count).ThenBy(l => l.Text, StringComparer.Ordinal).ToList();
        foreach (var (text, numbers) in found.Take(MaxInvented))
            sb.AppendLine($"- {(numbers.Count == rows.Count ? "all" : string.Join(", ", numbers.Take(8).Select(n => "#" + n)) + (numbers.Count > 8 ? ", ..." : ""))}: {Cell(text)}");
        if (found.Count > MaxInvented)
            sb.AppendLine($"- ... and {found.Count - MaxInvented} more");
    }

    private static string Cell(string text) => text.ReplaceLineEndings(" ").Replace("|", "\\|");

    private static string Time(double minutes) => TimeSpan.FromMinutes(minutes) is var t && t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t:hh\\:mm\\:ss}" : $"{t:hh\\:mm\\:ss}";

    private static string Number(double value) => value.ToString(Math.Abs(value) >= 1000 ? "#,0" : "0.##", CultureInfo.InvariantCulture);

    // ---------------------------------------------------------------- JSON

    public static string ToJson(ExperimentResult result)
    {
        var file = result.File;
        return JsonSerializer.Serialize(new
        {
            file.Name, result.Mode, file.Combinations, Tested = result.Rows.Count, result.Runs, file.Seeds, Goals = file.Goals.Select(g => new { g.Name, Best = g.HighIsBetter ? "high" : "low" }),
            Results = result.Rows.Select((row, i) => new
            {
                Rank = i + 1, row.Combination.Number, Values = file.Parts.Select((p, n) => new { Part = p.Name, Value = p.Values[row.Combination.Choice[n]].Name }),
                row.SuccessRate, row.Dropped, Confidence = Confidence(row), AgainstBest = i == 0 ? "Best" : row.AgainstBest.ToString(), Causes = Causes(row.Runs.Where(r => !r.Success)).Select(c => new { c.Cause, c.Count, c.Seed }),
                Runs = row.Runs.Select(r => new { r.Seed, Outcome = r.Outcome.ToString(), r.Success, r.Cause, r.Minutes, r.Kills, r.Kpm, r.Deaths, r.DeathCauses, r.Goals, r.Confidence, r.NotKnown, r.Invented, r.CutByRealTime, r.Fingerprint })
            })
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }
}
