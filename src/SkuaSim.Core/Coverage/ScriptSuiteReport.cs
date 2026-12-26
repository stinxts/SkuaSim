using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.Core.Coverage;

/// <summary>Scripts that ended for the same reason; names and numbers in it are left out of the comparison.</summary>
public sealed record SuiteCause(ScriptClass Class, string Cause, IReadOnlyList<string> Scripts);

/// <summary>The table of a script suite. Nothing in it depends on the PC, the number of jobs or on when it ran.</summary>
public static partial class ScriptSuiteReport
{
    private const int MaxCauses = 40, Examples = 3;

    private static string Label(ScriptClass kind) => kind switch
    {
        ScriptClass.Finished => "finished",
        ScriptClass.StillWorking => "still working at the limit",
        ScriptClass.Stuck => "stuck",
        ScriptClass.ScriptError => "script error",
        ScriptClass.CompileError => "compile error",
        ScriptClass.MissingData => "missing data",
        ScriptClass.SeveralAccounts => "needs several accounts (not run)",
        _ => "no script (not run)"
    };

    public static List<SuiteCause> Causes(IEnumerable<SuiteEntry> entries) =>
        [.. entries.Where(e => e.Cause != null).GroupBy(e => (e.Class, Key: e.Class == ScriptClass.MissingData ? e.Cause! : Pattern(e.Cause!)))
            .Select(g => new SuiteCause(g.Key.Class, g.Count() == 1 ? g.First().Cause! : g.Key.Key, [.. g.Select(e => e.Script).Order(StringComparer.Ordinal)]))
            .OrderByDescending(c => c.Scripts.Count).ThenBy(c => c.Class).ThenBy(c => c.Cause, StringComparer.Ordinal)];

    private static string Pattern(string cause) => Numbers().Replace(Quoted().Replace(cause, "$1..$2"), "#");

    [GeneratedRegex(@"(['""\[])[^'""\]]+(['""\]])")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\d[\d.,]*")]
    private static partial Regex Numbers();

    public static string ToMarkdown(IReadOnlyList<SuiteEntry> entries, Scenario scenario, string? note)
    {
        using var english = SkuaSim.Runtime.SimHooks.CultureScope.English();
        var sb = new StringBuilder();
        var ran = entries.Where(e => e.Class is not (ScriptClass.SeveralAccounts or ScriptClass.NoScript)).ToList();
        sb.AppendLine("# All scripts");
        sb.AppendLine();
        sb.AppendLine($"- **Scenario:** {scenario.Name}: {scenario.Description}");
        sb.AppendLine($"- **Limits:** {Number(scenario.Limits.MaxVirtualMinutes)} virtual minutes for each script; stuck = no progress for {Number(scenario.Limits.MaxNoProgressMinutes)} of them. Seed {scenario.Seed ?? SimulationRunner.DefaultSeed}");
        sb.AppendLine($"- **Scripts:** {entries.Count:N0}, {ran.Count:N0} of them run");
        if (note != null)
            sb.AppendLine($"- **{note}**");
        sb.AppendLine($"- **Confidence:** {ConfidenceReport.Rule}");
        sb.AppendLine();
        sb.AppendLine("| How it ended | Scripts | Share of those run | Confidence high | medium | low |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var kind in Enum.GetValues<ScriptClass>())
        {
            var of = entries.Where(e => e.Class == kind).ToList();
            var isRun = kind is not (ScriptClass.SeveralAccounts or ScriptClass.NoScript);
            int With(string word) => of.Count(e => e.Confidence == word);
            sb.AppendLine($"| {Label(kind)} | {of.Count:N0} | {(isRun && ran.Count > 0 ? Number(100.0 * of.Count / ran.Count) + " %" : "-")} |" +
                          (isRun && kind != ScriptClass.CompileError ? $" {With(ConfidenceReport.High):N0} | {With(ConfidenceReport.Medium):N0} | {With(ConfidenceReport.Low):N0} |" : " - | - | - |"));
        }
        sb.AppendLine();
        AppendCauses(sb, "What stops scripts", "Names and numbers differ from script to script (missing data keeps its name: that is what to capture first); the count is of scripts.",
            Causes(ran.Where(e => e.Class is not (ScriptClass.Finished or ScriptClass.StillWorking))));
        AppendCauses(sb, "Finished, but stopped by the script itself", "Bot.Stop, most often because something the script asks for is not there.", Causes(ran.Where(e => e.Class == ScriptClass.Finished)));
        var needs = ran.Select(e => (e.Script, e.Needs)).ToList();
        CoverageReport.AppendTasks(sb, "What to capture next: missing", "Met by the runs above and never measured, so it was made up. Most needed first.", CoverageReport.Tasks(needs, Data.Knowledge.Missing), countScripts: true);
        CoverageReport.AppendTasks(sb, "What to capture next: weak", "Met by the runs above and measured too few times.", CoverageReport.Tasks(needs, Data.Knowledge.Weak), countScripts: true);
        AppendCauses(sb, "Not run", "", Causes(entries.Except(ran)));
        AppendCauses(sb, "Runs that may not repeat", "Real time had a part in them, also when they ran alone.",
            Causes(ran.Where(e => e.CutByRealTime != null).Select(e => e with { Cause = e.CutByRealTime })));
        sb.AppendLine("## Every script that ran");
        sb.AppendLine("| Script | How it ended | Virtual time | Confidence | Why |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var e in ran)
            sb.AppendLine($"| {CoverageReport.Cell(e.Script)} | {Label(e.Class)} | {TimeSpan.FromMinutes(e.Minutes):d\\.hh\\:mm\\:ss} | {e.Confidence} | {CoverageReport.Cell(e.Cause ?? "")} |");
        return sb.ToString();
    }

    public static string ToJson(IReadOnlyList<SuiteEntry> entries) => JsonSerializer.Serialize(new
    {
        Classes = Enum.GetValues<ScriptClass>().ToDictionary(c => c.ToString(), c => entries.Count(e => e.Class == c)), Causes = Causes(entries), Missing = CoverageReport.Tasks(entries.Select(e => (e.Script, e.Needs)), Data.Knowledge.Missing), Weak = CoverageReport.Tasks(entries.Select(e => (e.Script, e.Needs)), Data.Knowledge.Weak), Scripts = entries
    }, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } });

    private static void AppendCauses(StringBuilder sb, string title, string text, List<SuiteCause> causes)
    {
        if (causes.Count == 0)
            return;
        sb.AppendLine($"## {title}");
        if (text.Length > 0)
            sb.AppendLine(text);
        sb.AppendLine();
        sb.AppendLine("| Scripts | How | Why | For example |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var c in causes.Take(MaxCauses))
            sb.AppendLine($"| {c.Scripts.Count:N0} | {Label(c.Class)} | {CoverageReport.Cell(c.Cause)} | {CoverageReport.Cell(string.Join(", ", c.Scripts.Take(Examples)))} |");
        if (causes.Count > MaxCauses)
            sb.AppendLine().AppendLine($"{causes.Count - MaxCauses:N0} more causes, {causes.Skip(MaxCauses).Sum(c => c.Scripts.Count):N0} scripts, are in the JSON file.");
        sb.AppendLine();
    }

    private static string Number(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
}
