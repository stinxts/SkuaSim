using System.Text.Json;
using SkuaSim.Core.Experiments;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 131. Rotations given by the scenario (<see cref="Scenario.Rotations"/>): they win over the rotations file for their class only, mistakes are
/// refused, and an experiment compares two of them. <c>SKUASIM_CORE_ONLY=rotations</c> runs it.
/// </summary>
internal static class RotationTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("131. Testing rotations given by the scenario...");
        var dir = Path.Combine(tempDir, "rotations");
        Directory.CreateDirectory(dir);
        string Script(string name, string start)
        {
            var path = Path.Combine(dir, name + ".cs");
            File.WriteAllText(path, $$"""
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Skills.StartAdvanced({{start}});
                    for (int i = 0; i < 60; i++)
                    {
                        if (!bot.Player.HasTarget)
                            bot.Combat.Attack("Dummy");
                        bot.Sleep(1000);
                    }
                }
            }
            """);
            return path;
        }
        var byClass = Script("RotationFight", "\"Bencher\", false, ClassUseMode.Farm");
        var byText = Script("TextFight", "\"1\", 100, SkillUseMode.UseIfAvailable");
        var rotations = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(rotations, """{ "Bencher": { "Base": { "skillUseMode": "UseIfAvailable", "skills": [ { "skillId": 1 }, { "skillId": 2 } ] } } }""");
        var data = Path.Combine(dir, "gamedata.json");
        File.WriteAllText(data, JsonSerializer.Serialize(SkillExecutorTests.Data(3000, null)));
        var runner = new SimulationRunner(installation);

        Scenario Setup(string? json, int monsterHp = 100_000_000)
        {
            ItemSetup Worn(string item, string category, int? id = null) => new()
            { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
            return new Scenario
            {
                Name = "Rotations", Player = new PlayerSetup { Level = 100, Class = "Bencher", ClassRank = 10, Invulnerable = true },
                Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                Inventory = [Worn("Bencher", "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                Rotations = json == null ? null : JsonSerializer.Deserialize<Dictionary<string, RotationSetup>>(json, Scenario.JsonOptions),
                Maps = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 3, MaxHP = monsterHp, Level = 1 }] }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
            };
        }
        SimulationReport Fight(string? json, bool asText = false, bool several = false)
        {
            var scenario = Setup(json);
            if (several)
                scenario.Accounts = [new AccountSetup { Name = "Second" }];
            return runner.Run(new SimulationRunOptions { ScriptPath = asText ? byText : byClass, GameDataPath = data, AdvancedSkillsPaths = [rotations], Scenario = scenario });
        }
        long[] Uses(SimulationReport report)
        {
            Assert(report.FinalState != null, $"The fight must finish: {report.StopReason} {report.ExceptionText}");
            return report.FinalState!.SkillUses;
        }

        // The file's rotation uses both skills; the scenario's only the second one, in every mode and whatever the case of the class name.
        var file = Uses(Fight(null));
        Assert(file[1] >= 10 && file[2] >= 10, $"The file's rotation uses both skills: {file[1]} and {file[2]}");
        Assert(Uses(Fight("{}")).SequenceEqual(file) && Uses(Fight("""{ "Other Class": { "skills": "2" } }""")).SequenceEqual(file), "Without a rotation for the class nothing changes");
        var own = Uses(Fight("""{ "bencher": { "skills": "2" } }"""));
        Assert(own[1] == 0 && own[2] >= 10, $"The scenario's rotation wins: {own[1]} and {own[2]}");
        Assert(Uses(Fight("""{ "Bencher": { "skills": "1 | 2" } }""")).SequenceEqual(file), "The file's rotation written in the scenario gives the file's fight");
        var text = Uses(Fight("""{ "Bencher": { "skills": "2" } }""", asText: true));
        Assert(text[1] >= 10 && text[2] == 0, $"A rotation the script gives as text stays the script's: {text[1]} and {text[2]}");
        var two = Fight("""{ "Bencher": { "skills": "2" } }""", several: true);
        Assert(two.Accounts is { Count: 1 } others && new[] { two, others[0].Report }.All(a => a.FinalState is { } s && s.SkillUses[1] == 0 && s.SkillUses[2] >= 5), "Every account of the run uses it");

        // Use mode and timeout arrive: 1 is ready 3 s after its use, the wait gives up after one look (100 ms) or holds until it is ready.
        var read = ScenarioRotations.Read(Setup("""{ "Bencher": { "skills": "1 | 2 H<60%", "useMode": "waitforcooldown", "timeout": 30 } }""")).Find(" BENCHER ")!;
        Assert(read.WaitsForCooldown && read.SkillTimeout == 30 && read.SkillIds.SequenceEqual([1, 2]) && read.RulesAt(1).Single() is { Kind: SkillRuleKind.Health, Greater: false, Value: 60 }, "Mode, timeout and rules are read as Skua reads them");
        var patient = Uses(Fight("""{ "Bencher": { "skills": "1", "useMode": "WaitForCooldown" } }"""));
        Assert(patient[1] >= 15 && patient[2] == 0, $"Without a timeout the rotation waits for its skill: {patient[1]}");

        // Skua would quietly use another rotation; the run ends instead and says where the mistake is.
        void Refused(string json, string why)
        {
            var report = Fight(json);
            Assert(report.Outcome == SimulationOutcome.ScriptException && report.StopReason == "the scenario's rotations cannot be used" && report.ExceptionText!.Contains(why), $"'{why}' must be refused: {report.StopReason} {report.ExceptionText}");
        }
        Refused("""{ "Bencher": { "skills": "" } }""", "rotation for 'Bencher'");
        Refused("""{ "Bencher": { "skills": "1 | | 2" } }""", "not ''");
        Refused("""{ "Bencher": { "skills": "1 | 6" } }""", "not '6'");
        Refused("""{ "Bencher": { "skills": "1", "useMode": "Wait" } }""", "not 'Wait'");
        Refused("""{ "Bencher": { "skills": "1" }, "bencher": { "skills": "2" } }""", "given twice");
        Refused("""{ "Bencher": { "skills": "1 H>9999999999" } }""", "too large");

        // A rotation nothing asked for (a misspelled class) is told, one that was used is not.
        int Told(string json, bool several = false) => Fight(json, several: several).Warnings.Count(w => w.Text.Contains("was not used"));
        Assert(Told("""{ "Benchar": { "skills": "2" } }""") == 1 && Told("""{ "Bencher": { "skills": "2" } }""") == 0, "Only the unused rotation is told");
        Assert(Told("""{ "Benchar": { "skills": "2" } }""", several: true) == 0, "With several accounts it may be meant for another one");

        // An experiment compares two rotations over the same seeds.
        var scenarioFile = Path.Combine(dir, "base.json");
        var farm = Setup(null, 1500);
        File.WriteAllText(scenarioFile, farm.ToJson());
        ExperimentFile Load(string vary)
        {
            var path = Path.Combine(dir, "experiment.json");
            File.WriteAllText(path, $$"""{ "script": "RotationFight.cs", "scenario": "base.json", "seeds": 3, "goal": "kpm", "vary": [ {{vary}} ] }""");
            return ExperimentFile.Load(path, s => Path.Combine(dir, s));
        }
        var experiment = Load("""{ "name": "Rotation", "values": { "one skill": { "rotations": { "Bencher": { "skills": "2" } } }, "both": { "rotations": { "Bencher": { "skills": "1 | 2" } } } } }""");
        var result = new Experiment(experiment, new ExperimentRunner(runner, new ExperimentRunOptions { Jobs = 2, GameDataPath = data })).Run();
        Assert(result.Runs == 6 && result.Rows[0].Combination.Choice[0] == 1, "The rotation with both skills kills more:\n" + ExperimentReport.ToMarkdown(result, "x"));
        try
        {
            Load("""{ "name": "Rotation", "values": { "a": { "rotations": { "Bencher": { "skill": "2" } } } } }""");
            Assert(false, "An unknown field of a rotation must be refused");
        }
        catch (InvalidDataException ex)
        {
            Assert(ex.Message.Contains("rotations.Bencher.skill"), ex.Message);
        }
        Console.WriteLine($"   OK: file {file[1]}/{file[2]}, scenario {own[1]}/{own[2]}, script text {text[1]}/{text[2]}; mistakes refused; an experiment ranks two rotations");
    }
}
