using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using SkuaSim.Core.Experiments;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>The commands that compare runs: <c>experiment</c> and <c>whatif</c>, a small experiment of two combinations.</summary>
internal static partial class CliEntry
{
    private static int RunExperiment(string[] args, SkuaInstallation installation)
    {
        const string usage = "Usage: skuasim experiment <file.json> [--jobs <n>] [--out <report.md>] [--json <file>] [--confirm-all] [--data <snapshot>] [--gamedata <path>]\n" +
                             "       skuasim experiment <file.json> --only <combination> [--seed <int>] [--timeline <file.jsonl>] [--report <file.md|.json>]   One run of it, in full";
        if (args.Length == 0 || args[0].StartsWith('-'))
        {
            Console.Error.WriteLine(usage);
            return 1;
        }
        if (!File.Exists(args[0]))
        {
            Console.Error.WriteLine($"Error: experiment file not found: {args[0]}");
            return 1;
        }
        bool Number(string flag, long min, long max, out long? number)
        {
            number = null;
            if (!args.Contains(flag, StringComparer.OrdinalIgnoreCase))
                return true;
            if (long.TryParse(GetOption(args, flag), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max)
            {
                number = n;
                return true;
            }
            Console.Error.WriteLine($"Error: {flag} needs a whole number from {min} to {max}.");
            return false;
        }
        if (!Number("--jobs", 1, 256, out var jobs) || !Number("--only", 1, long.MaxValue, out var only) || !Number("--seed", int.MinValue, int.MaxValue, out var seed))
            return 1;

        try
        {
            var file = ExperimentFile.Load(args[0], script => ResolveScriptPath(script, installation));
            var done = 0;
            var watch = Stopwatch.StartNew();
            var runner = new ExperimentRunner(new SimulationRunner(installation), new ExperimentRunOptions
            {
                Jobs = (int)(jobs ?? 0), GameDataPath = GetOption(args, "--gamedata"), DataSnapshot = GetOption(args, "--data"),
                Finished = run => Console.WriteLine($"[{watch.Elapsed:hh\\:mm\\:ss}] run {++done}: combination {run.Combination}, seed {run.Seed}: {(run.Success ? "succeeded" : "failed")}, {TimeSpan.FromMinutes(run.Minutes):d\\.hh\\:mm\\:ss} virtual")
            });
            if (only is { } number)
            {
                var report = runner.RunOne(new ExperimentRunner.Request(file.Combination(file.ChoiceOf(number)), (int)(seed ?? file.Seeds[0]), file.ScenarioPath), GetOption(args, "--timeline"));
                Console.WriteLine(report.ToMarkdown());
                if ((GetOption(args, "--report") ?? GetOption(args, "-o")) is { } reportPath)
                    Save(reportPath, reportPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? report.ToJson() : report.ToMarkdown(), "Report");
                return ExitCode(report);
            }

            // The user's PC runs game clients beside it.
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (System.ComponentModel.Win32Exception) { }
            Console.WriteLine($"{file.Name}: {file.Combinations:N0} combinations, {file.Seeds.Count} seeds, {(Experiment.ModeOf(file) == "all" ? "every combination" : "one part at a time")}, {runner.Jobs} run(s) at a time.");
            var result = new Experiment(file, runner).Run(args.Contains("--confirm-all", StringComparer.OrdinalIgnoreCase));

            var command = $"skuasim experiment \"{args[0]}\"" + string.Concat(new[] { "--data", "--gamedata" }.Select(o => GetOption(args, o) is { } v ? $" {o} \"{v}\"" : ""));
            var markdown = ExperimentReport.ToMarkdown(result, command);
            Console.WriteLine();
            Console.WriteLine(markdown);
            Console.WriteLine($"{result.Runs} runs in {watch.Elapsed:hh\\:mm\\:ss} of real time, {runner.Jobs} at a time" +
                              (runner.Repeated > 0 ? $"; {runner.Repeated} made again alone, because the PC's load had a part in them" : "") +
                              $". Largest memory use: {Process.GetCurrentProcess().PeakWorkingSet64 / (1 << 20):N0} MB.");
            if ((GetOption(args, "--out") ?? GetOption(args, "-o")) is { } outPath)
                Save(outPath, markdown, "Report");
            if (GetOption(args, "--json") is { } jsonPath)
                Save(jsonPath, ExperimentReport.ToJson(result), "JSON");
            return result.Rows.All(r => r.Runs.All(x => x.Outcome == SimulationOutcome.CompileError)) ? 2 : 0;
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException)
        {
            Console.Error.WriteLine("Error: " + (ex is OverflowException ? "the experiment has too many combinations." : ex.Message));
            return 1;
        }
    }

    private static void Save(string path, string text, string what)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        Console.WriteLine($"{what} saved to: {full}");
    }

    /// <summary>
    /// "What if the character owned these items?" Runs the script twice with the same seed — the scenario as it is, and
    /// with the --add items in the inventory (quest pets, unlock weapons…) — and compares what each run achieved.
    /// </summary>
    private static int RunWhatIf(string[] args, SkuaInstallation installation)
    {
        var adds = GetOptions(args, "--add");
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal) || adds.Count == 0)
        {
            Console.Error.WriteLine("Usage: skuasim whatif <script.cs> --add \"Item name\" [--add ...] [--scenario <file.json>] [--max-virtual-min <num>] [--seed <int>] [--gamedata <path>] [--report <path.md>]");
            return 1;
        }
        var scriptPath = ResolveScriptPath(args[0], installation);
        var scenarioPath = GetOption(args, "--scenario") ?? GetOption(args, "-s");
        var scenario = !string.IsNullOrEmpty(scenarioPath) ? Scenario.Load(scenarioPath) : new Scenario();
        scenario.Limits.MaxVirtualMinutes = GetOption(args, "--max-virtual-min") is { } m &&
                      double.TryParse(m, NumberStyles.Float, CultureInfo.InvariantCulture, out var vm) ? vm : 60;
        var seed = GetOption(args, "--seed") is { } s && int.TryParse(s, out var sv) ? sv : scenario.Seed ?? SimulationRunner.DefaultSeed;

        var added = new JsonArray();
        foreach (var name in adds)
            if (!scenario.Inventory.Any(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) && !added.Any(a => string.Equals((string?)a!["name"], name, StringComparison.OrdinalIgnoreCase)))
                added.Add(new JsonObject { ["name"] = name });
        var file = ExperimentFile.Of("What if", ScenarioPatch.Parse(scenario.ToJson(), "scenario"), scenario.SourcePath, scriptPath, [seed],
            [new ExperimentPart("Items", [("the scenario as it is", new JsonObject()), ("with " + string.Join(", ", adds), new JsonObject { ["inventory+"] = added })])]);
        var runner = new ExperimentRunner(new SimulationRunner(installation),
            new ExperimentRunOptions { Jobs = 1, GameDataPath = GetOption(args, "--gamedata"), DataSnapshot = GetOption(args, "--data"), KeepRealTimeLimit = true });
        SimulationReport Run(int value)
        {
            Console.WriteLine($"Running {file.Parts[0].Values[value].Name}...");
            return runner.Run([new(file.Combination([value]), seed, file.ScenarioPath)], file.Goals, keepReports: true)[0].Report!;
        }
        var baseline = Run(0);
        var variant = Run(1);

        var markdown = WhatIfMarkdown(Path.GetFileName(scriptPath), adds, baseline, variant);
        Console.WriteLine();
        Console.WriteLine(markdown);
        if ((GetOption(args, "--report") ?? GetOption(args, "-o")) is { } reportPath)
        {
            File.WriteAllText(Path.GetFullPath(reportPath), markdown);
            Console.WriteLine($"Report saved to: {Path.GetFullPath(reportPath)}");
        }
        return baseline.Outcome is SimulationOutcome.CompileError ? 2 : 0;
    }

    private static string WhatIfMarkdown(string script, List<string> adds, SimulationReport a, SimulationReport b)
    {
        static Dictionary<string, long> Owned(SkuaSim.Core.World.WorldSnapshot s) =>
            s.Inventory.Concat(s.Bank).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (long)g.Sum(i => i.Quantity), StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, long> Gained(SimulationReport r)
        {
            var start = Owned(r.InitialState);
            return Owned(r.FinalState).Select(kv => (kv.Key, Delta: kv.Value - start.GetValueOrDefault(kv.Key)))
                .Where(x => x.Delta != 0).ToDictionary(x => x.Key, x => x.Delta, StringComparer.OrdinalIgnoreCase);
        }

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"# What if — `{script}` with {string.Join(", ", adds.Select(x => $"**{x}**"))}");
        sb.AppendLine($"Same seed ({a.Seed}) and limits; only the added item(s) differ.");
        sb.AppendLine();
        sb.AppendLine("| | Without | With |");
        sb.AppendLine("|---|---|---|");
        sb.AppendLine($"| Outcome | {a.Outcome} | {b.Outcome} |");
        sb.AppendLine($"| Virtual time | {a.VirtualDuration:hh\\:mm\\:ss} | {b.VirtualDuration:hh\\:mm\\:ss} |");
        sb.AppendLine($"| Kills | {a.Kills:N0} | {b.Kills:N0} |");
        sb.AppendLine($"| Kills per minute (whole run / while fighting) | {SimulationReport.KpmText(a.TotalKpm)} / {SimulationReport.KpmText(a.FightingKpm)} | {SimulationReport.KpmText(b.TotalKpm)} / {SimulationReport.KpmText(b.FightingKpm)} |");
        sb.AppendLine($"| Quest turn-ins | {a.QuestTurnIns.Values.Sum():N0} | {b.QuestTurnIns.Values.Sum():N0} |");
        sb.AppendLine($"| Gold gained | {a.FinalState.Gold - a.InitialState.Gold:N0} | {b.FinalState.Gold - b.InitialState.Gold:N0} |");

        var quests = a.QuestTurnIns.Keys.Union(b.QuestTurnIns.Keys).OrderBy(q => q)
            .Where(q => a.QuestTurnIns.GetValueOrDefault(q) != b.QuestTurnIns.GetValueOrDefault(q)).ToList();
        foreach (var q in quests)
            sb.AppendLine($"| Quest {q} turn-ins | {a.QuestTurnIns.GetValueOrDefault(q):N0} | {b.QuestTurnIns.GetValueOrDefault(q):N0} |");

        var ga = Gained(a);
        var gb = Gained(b);
        foreach (var item in ga.Keys.Union(gb.Keys, StringComparer.OrdinalIgnoreCase)
                     .Where(k => ga.GetValueOrDefault(k) != gb.GetValueOrDefault(k) && !adds.Contains(k, StringComparer.OrdinalIgnoreCase))
                     .OrderByDescending(k => Math.Abs(gb.GetValueOrDefault(k) - ga.GetValueOrDefault(k))).Take(15))
            sb.AppendLine($"| {item} | {ga.GetValueOrDefault(item):+#,0;-#,0;0} | {gb.GetValueOrDefault(item):+#,0;-#,0;0} |");

        var stillMissing = b.MissingUnlockItems.Where(m => !adds.Contains(m.Name, StringComparer.OrdinalIgnoreCase)).Take(10).ToList();
        if (stillMissing.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Other items the script checked and the character still does not own: " + string.Join(", ", stillMissing.Select(x => x.Name)) + ".");
        }
        return sb.ToString();
    }
}
