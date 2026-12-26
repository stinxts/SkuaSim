using System.Diagnostics;
using System.Globalization;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.Coverage;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>The commands about all scripts: <c>coverage</c> (what is known of what they use) and <c>test-scripts</c> (how each of them ends).</summary>
internal static partial class CliEntry
{
    private const string AllScriptsScenario = "all_scripts_lv100_free.json";

    private static bool HasFlag(string[] args, string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);

    private static int RunCoverage(string[] args, SkuaInstallation installation)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture; // the reports are in English
        var all = HasFlag(args, "--all");
        if (!all && (args.Length == 0 || args[0].StartsWith('-')))
        {
            Console.Error.WriteLine("Usage: skuasim coverage <script.cs> [--scenario <file.json>] [--run] [--data <snapshot>] [--gamedata <path>] [--out <file.md>] [--json <file>]\n" +
                                    "       skuasim coverage --all [--folder <folder>] [--data <snapshot>] [--gamedata <path>] [--out <file.md>] [--json <file>]");
            return 1;
        }
        var runner = new SimulationRunner(installation);
        var scenario = (GetOption(args, "--scenario") ?? GetOption(args, "-s")) is { } scenarioPath ? Scenario.Load(scenarioPath) : null;
        DataSnapshot? snapshot = null;
        if ((GetOption(args, "--data") ?? scenario?.DataSnapshot) is { } snapshotName)
        {
            var folder = DataSnapshot.ResolveDirectory(snapshotName, DataSnapshot.FolderFor(runner.FindDefaultGameDataPath() ?? Path.Combine("data", "gamedata.json")));
            if (folder == null)
            {
                Console.Error.WriteLine($"Error: data snapshot '{snapshotName}' not found.");
                return 1;
            }
            snapshot = DataSnapshot.Load(folder);
        }
        var catalog = GameDataCatalog.Load(snapshot?.GameDataPath ?? GetOption(args, "--gamedata") ?? runner.FindDefaultGameDataPath(), snapshot?.QuestDataPath ?? installation.QuestDataFile, includeContributions: snapshot == null);
        var classes = AqwClassCatalog.TryLoad(snapshot?.ClassCatalogPath ?? Path.Combine(Path.GetDirectoryName(runner.FindDefaultCalendarPath())!, AqwClassCatalog.DefaultFileName));
        var records = new GameRecords(catalog, classes, scenario);
        var reader = new ScriptUseReader(installation);

        string markdown, json;
        if (all)
        {
            var root = GetOption(args, "--folder") is { } folder ? Path.GetFullPath(folder) : installation.ScriptsDirectory;
            var coverages = ScriptSuite.Find(root).AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Max(1, Environment.ProcessorCount / 2))
                .Select(path => (Name: ScriptSuite.NameOf(root, path), Uses: reader.Read(path))).Where(s => s.Uses.HasScriptMain)
                .Select(s => (s.Name, ScriptCoverage.Of(s.Uses, records))).ToList();
            (markdown, json) = (CoverageReport.AllToMarkdown(coverages), CoverageReport.AllToJson(coverages));
        }
        else
        {
            var path = ResolveScriptPath(args[0], installation);
            if (!File.Exists(path))
            {
                Console.Error.WriteLine($"Error: script not found: {path}");
                return 1;
            }
            SimulationReport? ran = null;
            if (HasFlag(args, "--run"))
            {
                Console.WriteLine("Running the script...");
                ran = runner.Run(new SimulationRunOptions { ScriptPath = path, Scenario = scenario ?? new Scenario(), GameDataPath = GetOption(args, "--gamedata"), DataSnapshot = GetOption(args, "--data") });
            }
            var coverage = ScriptCoverage.Of(reader.Read(path), records, scenario?.Player.Class, ran);
            (markdown, json) = (CoverageReport.ToMarkdown(coverage, ran), CoverageReport.ToJson(coverage));
        }
        Console.WriteLine(markdown);
        if ((GetOption(args, "--out") ?? GetOption(args, "-o")) is { } outPath)
            Save(outPath, markdown, "Report");
        if (GetOption(args, "--json") is { } jsonPath)
            Save(jsonPath, json, "JSON");
        return 0;
    }

    private static int RunTestScripts(string[] args, SkuaInstallation installation)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int? Number(string flag) => GetOption(args, flag) is { } text ? int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : -1 : null;
        var (jobs, sample) = (Number("--jobs"), Number("--sample"));
        if (jobs == -1 || sample == -1 || args.Length > 0 && !args[0].StartsWith('-'))
        {
            Console.Error.WriteLine("Usage: skuasim test-scripts [--folder <folder>] [--jobs <n>] [--resume] [--sample <n>] [--scenario <file.json>] [--data <snapshot>] [--gamedata <path>] [--out <file.md>]");
            return 1;
        }
        var root = installation.ScriptsDirectory;
        var folder = GetOption(args, "--folder") is { } given ? Directory.Exists(given) ? Path.GetFullPath(given) : Path.Combine(root, given) : root;
        if (!Directory.Exists(folder))
        {
            Console.Error.WriteLine($"Error: folder not found: {folder}");
            return 1;
        }
        var inside = !Path.GetRelativePath(root, folder).StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(Path.GetRelativePath(root, folder));
        var names = inside ? root : folder;
        var scenarioPath = GetOption(args, "--scenario") ?? GetOption(args, "-s") ?? Path.Combine("scenarios", AllScriptsScenario);
        if (!File.Exists(scenarioPath))
        {
            Console.Error.WriteLine($"Error: scenario not found: {Path.GetFullPath(scenarioPath)}. Run from the SkuaSim folder or give one with --scenario.");
            return 1;
        }

        var outPath = Path.GetFullPath(GetOption(args, "--out") ?? GetOption(args, "-o") ?? Path.Combine("data", "reports", "all-scripts.md"));
        var found = ScriptSuite.Find(folder);
        var scripts = sample is { } count && count < found.Count ? ScriptSuite.Sample(found, names, count) : found;
        var watch = Stopwatch.StartNew();
        var runner = new SimulationRunner(installation);
        var suite = new ScriptSuite(runner, new ScriptSuiteOptions
        {
            Scripts = scripts, Root = names, ScenarioPath = scenarioPath, JournalPath = Path.ChangeExtension(outPath, ".journal.jsonl"), Resume = HasFlag(args, "--resume"), Jobs = jobs ?? 0,
            GameDataPath = GetOption(args, "--gamedata"), DataSnapshot = GetOption(args, "--data"), Note = Console.WriteLine,
            Finished = (e, done, of) => Console.WriteLine($"[{watch.Elapsed:hh\\:mm\\:ss}] {done}/{of} {e.Script}: {e.Class}, {TimeSpan.FromMinutes(e.Minutes):d\\.hh\\:mm\\:ss} virtual, {e.RealSeconds:0} s real{(e.Cause == null ? "" : " - " + e.Cause)}")
        });
        Console.CancelKeyPress += (_, _) =>
        {
            suite.Stop();
            Console.WriteLine("Stopped. Go on with the same command and --resume.");
        };
        // The user's PC runs game clients beside it.
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; }
        catch (System.ComponentModel.Win32Exception) { }
        Console.WriteLine($"{scripts.Count:N0} files in {folder}, {suite.Jobs} run(s) at a time.");
        try
        {
            var entries = suite.Run();
            var markdown = ScriptSuiteReport.ToMarkdown(entries, Scenario.Load(scenarioPath),
                scripts.Count < found.Count ? $"A fixed sample: {scripts.Count:N0} of {found.Count:N0} files, those with the smallest hash of their name" : null);
            Save(outPath, markdown, "Report");
            Save(Path.ChangeExtension(outPath, ".json"), ScriptSuiteReport.ToJson(entries), "JSON");
            Console.WriteLine(markdown[..markdown.IndexOf("## Every script", StringComparison.Ordinal)]);
            Console.WriteLine($"{watch.Elapsed:hh\\:mm\\:ss} of real time, {suite.Jobs} at a time; {suite.Repeated} made again alone. Largest memory use: {Process.GetCurrentProcess().PeakWorkingSet64 / (1 << 20):N0} MB.");
            return 0;
        }
        catch (InvalidDataException ex)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return 1;
        }
    }
}
