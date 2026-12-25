using System.Text.Json.Nodes;
using Newtonsoft.Json;
using SkuaSim.Core.Data;
using SkuaSim.Core.Experiments;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;

/// <summary>
/// 120. Experiments (Core/Experiments): patches, the same table with any number of jobs, the search one part at a time, failures.
/// <c>SKUASIM_CORE_ONLY=experiment</c> runs it.
/// </summary>
internal static class ExperimentTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("120. Testing experiments...");
        var dir = Path.Combine(tempDir, "experiment");
        Directory.CreateDirectory(dir);
        WriteFixture(dir);
        var runner = new SimulationRunner(installation);
        TestPatches();
        TestFileErrors(dir);
        TestJobs(runner, dir);
        TestStep(runner, dir);
        TestFailures(runner, dir);
        TestJobDefaults();
        TestWhatIf(dir);
    }

    // ---------------------------------------------------------------- fixture

    private static void WriteFixture(string dir)
    {
        // Uses what a process holds once for all runs in Skua: Instance, the log service, Task.Run, new Random(), the clock and the options folder.
        File.WriteAllText(Path.Combine(dir, "ExpFarm.cs"), """
            using System;
            using System.IO;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using CommunityToolkit.Mvvm.DependencyInjection;
            using Microsoft.Extensions.DependencyInjection;
            using Skua.Core.Interfaces;
            using Skua.Core.Models;

            public class ExpFarm
            {
                private static IScriptInterface Bot => IScriptInterface.Instance;
                private readonly Random _random = new();

                public void ScriptMain(IScriptInterface bot)
                {
                    var me = bot.Player.Username;
                    var gold = bot.Player.Gold;
                    var file = Path.Combine(ClientFileSources.SkuaOptionsDIR, "mine.txt");
                    File.WriteAllText(file, me);
                    Bot.Options.PrivateRooms = true;
                    Bot.Map.Join("expa");
                    var beats = 0;
                    var stop = false;
                    var beat = Task.Run(() => { while (!stop) { Thread.Sleep(700); beats++; } });
                    while (!Bot.Inventory.Contains("Exp Shard", 8) && !Bot.ShouldExit)
                    {
                        Bot.Kill.Monster("Exp Slime");
                        Bot.Drops.Pickup("Exp Shard");
                        Bot.Sleep(_random.Next(50, 400));
                    }
                    stop = true;
                    Task.WaitAll(beat);
                    Ioc.Default.GetService<ILogService>()!.ScriptLog($"{me}/{Bot.Player.Username}/{File.ReadAllText(file)} {beats} beats at {DateTime.Now:HH:mm:ss.fff}");
                    if (gold == 13)
                        throw new InvalidOperationException("unlucky number " + beats);
                    if (gold == 14)
                        Bot.Hunt.ForItem("Exp Nobody", "Exp Shard", 99);
                }
            }
            """);
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), """{ "SchemaVersion": 12, "LastUpdatedUtc": "2026-01-01T00:00:00Z" }""");
        File.WriteAllText(Path.Combine(dir, "QuestData.json"), """
            [ { "ID": 994001, "Name": "Exp Quest", "Requirements": [ { "ItemID": 994010, "sName": "Exp Shard", "iStk": 100, "iQty": 3, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] } ]
            """);
        File.WriteAllText(Path.Combine(dir, "base.json"), """
            {
              "Name": "Experiment", "Seed": 100,
              "Player": { "Username": "Zztester", "Level": 100, "Class": "Zz Exp Class", "DamagePerSecond": 1000, "Invulnerable": true, "Gold": 0 },
              "Location": { "Map": "expstart" },
              "Maps": { "expstart": { "Cells": [ "Enter" ] }, "expa": { "Cells": [ "Enter" ], "Monsters": [ { "Name": "Exp Slime", "MaxHP": 4000, "Level": 10, "Count": 2, "Drops": { "Exp Shard": 0.5 } } ] } },
              "World": { "SynthesizeDrops": false, "MonsterRespawnSeconds": 3 },
              "Limits": { "MaxVirtualMinutes": 60, "MaxNoProgressMinutes": 5 }
            }
            """);
    }

    private static ExperimentFile Load(string dir, string json)
    {
        var path = Path.Combine(dir, "experiment.json");
        File.WriteAllText(path, json);
        return ExperimentFile.Load(path, script => Path.Combine(dir, script));
    }

    private static ExperimentRunner Runner(SimulationRunner runner, string dir, int jobs) =>
        new(runner, new ExperimentRunOptions { Jobs = jobs, GameDataPath = Path.Combine(dir, "gamedata.json"), QuestDataPath = Path.Combine(dir, "QuestData.json") });

    private static string Dps(params int[] values) => string.Join(", ", values.Select(v => $"\"{v}\": {{ \"player\": {{ \"damagePerSecond\": {v} }} }}"));

    // ---------------------------------------------------------------- the file

    private static void TestPatches()
    {
        var scenario = ScenarioPatch.Parse("""{ "Player": { "Level": 5, "Gold": 7 }, "Inventory": [ { "Name": "A" } ], "Options": { "Mode": "x" } }""", "base");
        ScenarioPatch.Apply(scenario, ScenarioPatch.Parse("""{ "player": { "level": 9, "gold": null }, "inventory+": [ { "name": "B" } ], "options": { "other": true }, "cbo": { "k": 1 }, "bank+": [ { "name": "C" } ] }""", "patch"));
        Assert(JsonNode.DeepEquals(scenario, JsonNode.Parse("""{ "Player": { "Level": 9 }, "Inventory": [ { "Name": "A" }, { "name": "B" } ], "Options": { "Mode": "x", "other": true }, "cbo": { "k": 1 }, "bank": [ { "name": "C" } ] }""")),
            "Objects merge, lists are replaced or added to, null removes: " + scenario.ToJsonString());
        List<string> Problems(string json) => ScenarioPatch.Problems(ScenarioPatch.Parse(json, "patch"));
        Assert(Problems("""{ "player": { "class": "X" }, "options": { "anything": 1 }, "maps": { "m": { "monsters": [ { "name": "S", "drops": { "D": 1 } } ] } }, "servers": [ { "name": "Artix" } ] }""").Count == 0, "Known fields");
        Assert(Problems("""{ "player": { "clas": "X" } }""").Single().StartsWith("unknown field 'player.clas'") && Problems("""{ "maps": { "m": { "monsters": [ { "nam": null } ] } } }""").Single().Contains("maps.m.monsters.nam") &&
               Problems("""{ "sourcePath": "x" }""").Count == 1 && Problems("""{ "player": { "level": "high" } }""").Single().Contains("wrong type") && Problems("""{ "inventory": { } }""").Single().Contains("must be a list"),
            "Unknown fields and wrong types are found at any depth");
        Console.WriteLine("   OK: patches merge, and an unknown field or a wrong type is found at any depth");
    }

    private static void TestFileErrors(string dir)
    {
        void Refused(string json, string why)
        {
            try
            {
                Load(dir, json);
            }
            catch (InvalidDataException ex) when (ex.Message.Contains(why))
            {
                return;
            }
            Assert(false, $"'{why}' must be refused: {json}");
        }
        Refused("""{ "script": "ExpFarm.cs", "scenaro": "base.json" }""", "unknown field 'scenaro'");
        Refused("""{ "script": "ExpFarm.cs", "vary": [ { "name": "P", "values": { "a": { "player": { "clas": "X" } } } } ] }""", "vary 'P' / 'a': unknown field 'player.clas'");
        Refused("""{ "script": "ExpFarm.cs", "limits": { "maxVirtualMinute": 5 } }""", "unknown field 'limits.maxVirtualMinute'");
        Refused("""{ "script": "ExpFarm.cs", "limits": { "maxRealSeconds": 5 } }""", "limit of real time");
        Refused("""{ "script": "ExpFarm.cs", "vary": [ { "name": "P", "values": { "a": { "seed": 1 } } } ] }""", "the seeds are the experiment's own");
        Refused("""{ "script": "ExpFarm.cs", "vary": [ { "name": "P", "values": { "a": { "player": { "level": 1 } } } }, { "name": "Q", "values": { "b": { "Player": { "Level": 2 } } } } ] }""", "both set 'player.level'");
        Refused("""{ "script": "ExpFarm.cs", "goal": "speed" }""", "the report has no 'speed'");
        Refused("""{ "script": "ExpFarm.cs", "goal": "FinalState.Level" }""", "say which is better");
        Refused("""{ "script": "ExpFarm.cs", "goal": { "number": "RealDuration", "best": "low" } }""", "real time of this PC");
        Refused("""{ "scenario": "base.json" }""", "no \"script\"");
        var file = Load(dir, $$"""{ "script": "ExpFarm.cs", "scenario": "base.json", "seeds": 2, "vary": [ { "name": "A", "values": { {{Dps(1, 2, 3)}} } }, { "name": "B", "values": { "x": {}, "y": {} } } ] }""");
        Assert(file.Combinations == 6 && file.Seeds.SequenceEqual([100, 101]) && file.ChoiceOf(4).SequenceEqual([1, 1]) && file.Combination([1, 1]).Number == 4, "Numbers of combinations and seeds from the scenario's");
        Console.WriteLine("   OK: mistakes in the file are refused with their place");
    }

    // ---------------------------------------------------------------- parallel

    private static void TestJobs(SimulationRunner runner, string dir)
    {
        var file = Load(dir, $$"""{ "name": "Jobs", "script": "ExpFarm.cs", "scenario": "base.json", "seeds": 3, "vary": [ { "name": "DPS", "values": { {{Dps(500, 1000, 4000)}} } }, { "name": "Name", "values": { "a": { "player": { "username": "Aaa" } }, "b": { "player": { "username": "Bbb" } } } } ], "goal": [ "success", "time", "item:Exp Shard", { "number": "KillsByMonster.Exp Slime", "best": "low" } ] }""");
        var alone = Runner(runner, dir, 1);
        var together = Runner(runner, dir, 6);
        var one = new Experiment(file, alone).Run();
        var before = Fingerprint(together, runner, dir, file);
        var many = new Experiment(file, together).Run();
        Assert(ExperimentReport.ToMarkdown(one, "x") == ExperimentReport.ToMarkdown(many, "x") && ExperimentReport.ToJson(one) == ExperimentReport.ToJson(many),
            "1 and 6 jobs must give the same table:\n" + ExperimentReport.ToMarkdown(one, "x") + "\n" + ExperimentReport.ToMarkdown(many, "x"));
        Assert(one.Runs == 18 && one.Rows.All(r => r.SuccessRate == 1) && one.Rows[0].Combination.Choice[0] == 2, "18 runs, the highest damage first");
        Assert(one.Rows[0].Runs.Select(r => r.Fingerprint).Distinct().Count() == 3, "Each seed is a run of its own");
        var after = Data(together);
        var at = before.Zip(after).TakeWhile(p => p.First == p.Second).Count();
        Assert(after == before, $"No run changes the data the runs share: '{before[Math.Max(0, at - 80)..Math.Min(before.Length, at + 80)]}' became '{after[Math.Max(0, at - 80)..Math.Min(after.Length, at + 80)]}'");

        // The full report of a run beside five others against the same run by itself, with data and compile of its own.
        var requests = file.Seeds.SelectMany(seed => new[] { 1, 2, 3, 4, 5, 6 }.Select(n => new ExperimentRunner.Request(file.Combination(file.ChoiceOf(n)), seed, file.ScenarioPath))).ToList();
        var reports = together.Run(requests, file.Goals, keepReports: true);
        foreach (var index in new[] { 0, 7, 17 })
        {
            var scenario = SkuaSim.Core.Scenarios.Scenario.FromJson(requests[index].Combination.ScenarioJson, file.ScenarioPath);
            var single = runner.Run(new SimulationRunOptions { ScriptPath = requests[index].Combination.ScriptPath, Scenario = scenario, SeedOverride = requests[index].Seed, GameDataPath = Path.Combine(dir, "gamedata.json"), QuestDataPath = Path.Combine(dir, "QuestData.json") });
            Assert(Text(single) == Text(reports[index].Report!), $"Run {index} beside others differs from the same run alone:\n{Text(single)}\n{Text(reports[index].Report!)}");
            var name = scenario.Player.Username;
            Assert(single.ScriptLogs.Any(l => l.Text.Contains($"{name}/{name}/{name} ")), "Instance, the log service and the options folder are the run's own: " + string.Join("\n", single.ScriptLogs.Select(l => l.Text)));
        }
        Console.WriteLine($"   OK: 1 and 6 jobs give the same table ({one.Runs} runs), a run beside others is the run alone, the shared data stays as it was");
    }

    private static string Data(ExperimentRunner runner) =>
        string.Join("\n", runner.Shared.Catalogs.Select(c => JsonConvert.SerializeObject(c.Captured) + JsonConvert.SerializeObject(c.Quests)));

    private static string Fingerprint(ExperimentRunner experiment, SimulationRunner runner, string dir, ExperimentFile file)
    {
        var fresh = GameDataCatalog.Load(Path.Combine(dir, "gamedata.json"), Path.Combine(dir, "QuestData.json"));
        return JsonConvert.SerializeObject(fresh.Captured) + JsonConvert.SerializeObject(fresh.Quests);
    }

    /// <summary>The report without what is real time or the PC's.</summary>
    private static string Text(SimulationReport report)
    {
        var json = JsonNode.Parse(report.ToJson())!.AsObject();
        json.Remove("RealDuration");
        json.Remove("CompileDuration");
        foreach (var list in new[] { "RecentTimeline", "ScriptLogs", "Warnings" })
            foreach (var entry in json[list]!.AsArray())
                entry!.AsObject().Remove("thread"); // the thread's number
        return json.ToJsonString();
    }

    // ---------------------------------------------------------------- one part at a time

    private static void TestStep(SimulationRunner runner, string dir)
    {
        // Planted: 8000 damage and a respawn of 1 s; the start is neither.
        var file = Load(dir, $$"""
            { "script": "ExpFarm.cs", "scenario": "base.json", "seeds": 4, "mode": "step",
              "vary": [ { "name": "DPS", "values": { {{Dps(300, 600, 1200, 8000)}} } },
                        { "name": "Respawn", "values": { "9": { "world": { "monsterRespawnSeconds": 9 } }, "1": { "world": { "monsterRespawnSeconds": 1 } }, "5": { "world": { "monsterRespawnSeconds": 5 } }, "7": { "world": { "monsterRespawnSeconds": 7 } } } },
                        { "name": "Unused", "values": { "a": { "options": { "nothing": 1 } }, "b": { "options": { "nothing": 2 } }, "c": { "options": { "nothing": 3 } } } } ] }
            """);
        var result = new Experiment(file, Runner(runner, dir, 6)).Run();
        var text = ExperimentReport.ToMarkdown(result, "x");
        Assert(file.Combinations == 48 && result.Mode == "step" && result.Rows.Count < 24, $"Only a part of the combinations is tested: {result.Rows.Count}");
        Assert(result.Rows[0].Combination.Choice[..2].SequenceEqual([3, 1]), "The planted best is found:\n" + text);
        Assert(result.Rows.Any(r => r.Dropped && r.Runs.Count == 3) && text.Contains("dropped after 3"), "Clearly bad ones are dropped after a few seeds:\n" + text);
        Assert(text.Contains($"48 exist, {result.Rows.Count} tested") && text.Contains("not proven to be the best of all") && text.Contains("- Unused: \"a\" and \"b\""), "The report says what was tested and what made no difference:\n" + text);
        Assert(text == ExperimentReport.ToMarkdown(new Experiment(file, Runner(runner, dir, 1)).Run(), "x"), "The search takes the same way with one job");

        var many = Load(dir, $$"""{ "script": "ExpFarm.cs", "scenario": "base.json", "mode": "all", "vary": [ { "name": "A", "values": { {{Dps([.. Enumerable.Range(1, 101)])}} } } ] }""");
        try
        {
            new Experiment(many, Runner(runner, dir, 1)).Run();
            Assert(false, "Every one of 101 combinations needs a confirmation");
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("--confirm-all")) { }
        Console.WriteLine($"   OK: one part at a time finds the planted best with {result.Rows.Count} of 48 combinations, {result.Runs} runs");
    }

    // ---------------------------------------------------------------- failures

    private static void TestFailures(SimulationRunner runner, string dir)
    {
        var file = Load(dir, """
            { "script": "ExpFarm.cs", "scenario": "base.json", "seeds": 3, "goal": [ "success", "kpm" ],
              "vary": [ { "name": "Gold", "values": { "13": { "player": { "gold": 13 } }, "14": { "player": { "gold": 14 } }, "15": { "player": { "gold": 15 } }, "limit": { "limits": { "maxVirtualMinutes": 0.2 } } } } ] }
            """);
        var result = new Experiment(file, Runner(runner, dir, 4)).Run();
        var text = ExperimentReport.ToMarkdown(result, "skuasim experiment \"e.json\"");
        var row = result.Rows.ToDictionary(r => r.Combination.Number);
        Assert(result.Rows[0].Combination.Number == 3 && row[3].SuccessRate == 1 && row[1].SuccessRate == 0 && row[2].AgainstBest == Standing.Worse, "The one that works is best:\n" + text);
        // The exception holds a number that differs from seed to seed: still one cause.
        Assert(ExperimentReport.Causes(row[1].Runs) is [{ Count: 3, Seed: 100 } thrown] && thrown.Cause.Contains("InvalidOperationException: unlucky number"), "One cause, three times:\n" + text);
        Assert(ExperimentReport.Causes(row[2].Runs) is [{ Count: 3 } stuck] && stuck.Cause.StartsWith("stuck: Hunt.ForItem found no living monster 'Exp Nobody'"), "A hang names its reason:\n" + text);
        Assert(ExperimentReport.Causes(row[4].Runs).Single().Cause.Contains("virtual time limit"), "The limit is a cause:\n" + text);
        Assert(text.Contains("`skuasim experiment \"e.json\" --only 1 --seed 100 --timeline run-1-100.jsonl`"), "The command that repeats a failed run:\n" + text);
        var again = Runner(runner, dir, 1).RunOne(new(file.Combination(file.ChoiceOf(1)), 100, file.ScenarioPath), Path.Combine(dir, "again.jsonl"));
        Assert(ExperimentRun.Of(1, again, file.Goals).Fingerprint == row[1].Runs[0].Fingerprint && File.Exists(Path.Combine(dir, "again.jsonl")), "The repeated run is the same run");
        Console.WriteLine("   OK: causes of failure are counted, with a run to repeat");
    }

    private static void TestJobDefaults()
    {
        const long gb = 1L << 30;
        Assert(ExperimentRunner.DefaultJobs(64 * gb, 12) == 6 && ExperimentRunner.DefaultJobs(1 * gb, 12) == 1 && ExperimentRunner.DefaultJobs(64 * gb, 1) == 1 && ExperimentRunner.DefaultJobs(5 * gb / 2, 32) is > 1 and < 16,
            "The default number of jobs follows processors and free memory");
    }

    // ---------------------------------------------------------------- whatif

    /// <summary>The lines of <c>skuasim whatif</c> as they were before it became an experiment.</summary>
    private static void TestWhatIf(string dir)
    {
        File.WriteAllText(Path.Combine(dir, "ExpWhatIf.cs"), """
            using Skua.Core.Interfaces;
            public class ExpWhatIf
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Map.Join("expa");
                    for (var i = 0; i < (bot.Inventory.Contains("Exp Charm") ? 4 : 2); i++)
                        bot.Kill.Monster("Exp Slime");
                }
            }
            """);
        var cli = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "SkuaSim.Cli", "bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net10.0", "skuasim.dll");
        Assert(File.Exists(cli), "Build the whole solution first: " + cli);
        var start = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { cli, "whatif", Path.Combine(dir, "ExpWhatIf.cs"), "--add", "Exp Charm", "--scenario", Path.Combine(dir, "base.json"), "--gamedata", Path.Combine(dir, "gamedata.json"), "--report", Path.Combine(dir, "whatif.md") })
            start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd().ReplaceLineEndings("\n");
        process.WaitForExit();
        var report = File.ReadAllText(Path.Combine(dir, "whatif.md")).ReplaceLineEndings("\n");
        Assert(process.ExitCode == 0 && output.StartsWith("Running the scenario as it is...\nRunning with Exp Charm...\n\n# What if — `ExpWhatIf.cs` with **Exp Charm**\n".Replace("—", output.Contains('—') ? "—" : output[output.IndexOf("What if ") + 8].ToString())),
            $"The output of whatif:\n{output}\n{errors.Result}");
        Assert(report.StartsWith("# What if — `ExpWhatIf.cs` with **Exp Charm**\nSame seed (100) and limits; only the added item(s) differ.\n\n| | Without | With |\n|---|---|---|\n| Outcome | Completed | Completed |\n") && report.Contains("| Kills | 2 | 4 |"),
            "The report of whatif:\n" + report);
        Console.WriteLine("   OK: whatif prints what it printed before");
    }
}
