using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.Coverage;

/// <summary>Something to capture in the game, and the scripts that need it.</summary>
public sealed record CaptureTask(int Rank, string Map, string Subject, IReadOnlyList<string> Scripts, IReadOnlyList<string> Reasons);

/// <summary>The coverage of one script or of many, as Markdown and JSON. The same data and scripts give the same text.</summary>
public static class CoverageReport
{
    private const int MaxNamed = 30, MaxNeeds = 50, MaxReasons = 4;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } };

    private static string Word(Knowledge state) => state.ToString().ToLowerInvariant();

    // ---------------------------------------------------------------- one script

    public static string ToMarkdown(ScriptCoverage coverage, SimulationReport? ran)
    {
        using var english = SkuaSim.Runtime.SimHooks.CultureScope.English();
        var sb = new StringBuilder();
        sb.AppendLine($"# Coverage: {Path.GetFileName(coverage.ScriptPath)}");
        sb.AppendLine();
        sb.AppendLine($"- **Used by the script:** {coverage.Lines.Count} maps, monsters, shops and classes: {coverage.Count(Knowledge.Known)} known, {coverage.Count(Knowledge.Weak)} weak, {coverage.Count(Knowledge.Missing)} missing");
        sb.AppendLine($"- **Read from:** the names in the script and the libraries it calls{(ran == null ? "" : ", and a run")}. It can hold a little more than the script really does");
        if (ran != null)
            sb.AppendLine($"- **The run:** {ran.Outcome} after {ran.VirtualDuration:d\\.hh\\:mm\\:ss} of virtual time, confidence {ran.RestsOn.Word}");
        sb.AppendLine($"- {DataEvidence.Limits}");
        sb.AppendLine();
        sb.AppendLine("| | Name | Map | Known? | What |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var line in coverage.Lines.OrderByDescending(l => l.State))
            sb.AppendLine($"| {line.Kind} | {Cell(line.Name)} | {Cell(line.Map ?? "")} | {(line.State == Knowledge.Known ? "known" : $"**{Word(line.State)}**")} | {Cell(line.Detail)} |");
        sb.AppendLine();
        AppendTasks(sb, "What to capture in the game", "", Tasks([(Path.GetFileName(coverage.ScriptPath), coverage.Needs)], null), countScripts: false);
        AppendNames(sb, "Not on the captured map", "The map was captured and has no monster of this name. The script may have the wrong name, or the monster is not always there.",
            [.. coverage.NotOnMap.Select(n => $"{n.Map}: {n.Monster}")]);
        AppendNames(sb, "Not resolved", "Their map, monster or shop is only known when the script runs (`--run` shows them).", [.. coverage.Unresolved.Select(u => $"{u.File}({u.Line}): `{u.Call}`")]);
        AppendNames(sb, "Included files that do not exist", "", coverage.MissingIncludes);
        ran?.RestsOn.Append(sb);
        return sb.ToString();
    }

    public static string ToJson(ScriptCoverage coverage) => JsonSerializer.Serialize(coverage with { ScriptPath = Path.GetFileName(coverage.ScriptPath) }, Json);

    // ---------------------------------------------------------------- many scripts

    /// <summary>What to capture next: one entry per monster, shop or map, the one that most scripts need first. <paramref name="state"/> null: weak and missing together.</summary>
    public static List<CaptureTask> Tasks(IEnumerable<(string Script, IReadOnlyList<CaptureNeed> Needs)> scripts, Knowledge? state) =>
        [.. scripts.SelectMany(s => s.Needs.Where(n => state == null || n.State == state).Select(n => (s.Script, Need: n)))
            .GroupBy(n => (Map: n.Need.Map, n.Need.Subject))
            .Select(g => (g.Key, Scripts: g.Select(n => n.Script).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList(),
                Reasons: g.GroupBy(n => n.Need.Reason).OrderByDescending(r => r.Max(n => n.Need.State)).ThenByDescending(r => r.Count()).ThenBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Key).ToList()))
            .OrderByDescending(t => t.Scripts.Count).ThenBy(t => t.Key.Map, StringComparer.Ordinal).ThenBy(t => t.Key.Subject, StringComparer.Ordinal)
            .Select((t, i) => new CaptureTask(i + 1, t.Key.Map, t.Key.Subject, t.Scripts, t.Reasons))];

    public static string AllToMarkdown(IReadOnlyList<(string Script, ScriptCoverage Coverage)> scripts)
    {
        using var english = SkuaSim.Runtime.SimHooks.CultureScope.English();
        var sb = new StringBuilder();
        var states = scripts.CountBy(s => s.Coverage.State).ToDictionary();
        var needs = scripts.Select(s => (s.Script, s.Coverage.Needs)).ToList();
        var used = scripts.SelectMany(s => s.Coverage.Lines).DistinctBy(l => (l.Kind, l.Map, l.Name.ToUpperInvariant())).ToList();
        string Share(int count, int of) => of == 0 ? "-" : $"{count:N0} ({(100.0 * count / of).ToString("0.#", CultureInfo.InvariantCulture)} %)";
        sb.AppendLine("# Coverage of all scripts");
        sb.AppendLine();
        sb.AppendLine($"- **Scripts:** {scripts.Count:N0}: everything known in {Share(states.GetValueOrDefault(Knowledge.Known), scripts.Count)}, something weak in {Share(states.GetValueOrDefault(Knowledge.Weak), scripts.Count)}, something missing in {Share(states.GetValueOrDefault(Knowledge.Missing), scripts.Count)}");
        foreach (var kind in used.GroupBy(l => l.Kind).OrderBy(g => g.Key, StringComparer.Ordinal))
            sb.AppendLine($"- **{kind.Key}** ({kind.Count():N0} different): known {Share(kind.Count(l => l.State == Knowledge.Known), kind.Count())}, weak {Share(kind.Count(l => l.State == Knowledge.Weak), kind.Count())}, missing {Share(kind.Count(l => l.State == Knowledge.Missing), kind.Count())}");
        sb.AppendLine($"- Read from the names in the scripts, without running them: what a library could do counts, also where an account skips it (the runs of `skuasim test-scripts` have a list of what scripts really met). {scripts.Count(s => s.Coverage.Unresolved.Count > 0):N0} scripts also have calls whose map, monster or shop is only known when they run");
        sb.AppendLine($"- {DataEvidence.Limits}");
        sb.AppendLine();
        AppendTasks(sb, "What to capture next: missing", "Nothing of this was measured, so the simulator makes it up. Most needed first.", Tasks(needs, Knowledge.Missing), countScripts: true);
        AppendTasks(sb, "What to capture next: weak", "Measured, but too few times.", Tasks(needs, Knowledge.Weak), countScripts: true);
        AppendNames(sb, "Not on the captured map", "The map was captured and has no monster of this name. The scripts may have the wrong name, or the monster is not always there.",
            [.. scripts.SelectMany(s => s.Coverage.NotOnMap.Select(n => (s.Script, Name: $"{n.Map}: {n.Monster}"))).GroupBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} ({g.Count()} scripts)")]);
        AppendNames(sb, "Included files that do not exist", "", [.. scripts.SelectMany(s => s.Coverage.MissingIncludes.Select(i => $"{s.Script}: {i}"))]);
        return sb.ToString();
    }

    public static string AllToJson(IReadOnlyList<(string Script, ScriptCoverage Coverage)> scripts) => JsonSerializer.Serialize(new
    {
        Missing = Tasks(scripts.Select(s => (s.Script, s.Coverage.Needs)), Knowledge.Missing), Weak = Tasks(scripts.Select(s => (s.Script, s.Coverage.Needs)), Knowledge.Weak),
        Scripts = scripts.Select(s => new
        {
            s.Script, s.Coverage.State, Known = s.Coverage.Count(Knowledge.Known), Weak = s.Coverage.Count(Knowledge.Weak), Missing = s.Coverage.Count(Knowledge.Missing),
            Gaps = s.Coverage.Lines.Where(l => l.State != Knowledge.Known), s.Coverage.NotOnMap, s.Coverage.Unresolved, s.Coverage.MissingIncludes
        })
    }, Json);

    internal static void AppendTasks(StringBuilder sb, string title, string text, List<CaptureTask> tasks, bool countScripts)
    {
        if (tasks.Count == 0)
            return;
        sb.AppendLine($"## {title}");
        if (text.Length > 0)
            sb.AppendLine(text);
        sb.AppendLine();
        sb.AppendLine($"| # | Map | What |{(countScripts ? " Scripts |" : "")} Why |");
        sb.AppendLine($"|---|---|---|{(countScripts ? "---|" : "")}---|");
        foreach (var task in tasks.Take(MaxNeeds))
            sb.AppendLine($"| {task.Rank} | {Cell(task.Map)} | {Cell(task.Subject)} |{(countScripts ? $" {task.Scripts.Count} |" : "")} {Cell(string.Join("; ", task.Reasons.Take(MaxReasons)))}{(task.Reasons.Count > MaxReasons ? $"; and {task.Reasons.Count - MaxReasons} more" : "")} |");
        if (tasks.Count > MaxNeeds)
            sb.AppendLine().AppendLine($"{tasks.Count - MaxNeeds:N0} more are in the JSON file (`--json`).");
        sb.AppendLine();
    }

    private static void AppendNames(StringBuilder sb, string title, string text, IReadOnlyList<string> names)
    {
        if (names.Count == 0)
            return;
        sb.AppendLine($"## {title}");
        if (text.Length > 0)
            sb.AppendLine(text);
        foreach (var name in names.Take(MaxNamed))
            sb.AppendLine($"- {name}");
        if (names.Count > MaxNamed)
            sb.AppendLine($"- ... and {names.Count - MaxNamed} more, in the JSON file (`--json`)");
        sb.AppendLine();
    }

    internal static string Cell(string text) => text.ReplaceLineEndings(" ").Replace("|", "\\|");
}
