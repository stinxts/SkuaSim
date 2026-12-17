using System.Text.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// The simulated network ping (World/SimWorld.Latency.cs). 80. The pace of the auto attack and of a skill at 0, 100 and 300 ms. 81. A kill is
/// seen one ping later, and an action that arrives after the death does nothing. 82. The testers' ping comes out of the captured pace. 83. Without
/// a ping nothing changes. 84. The same ping gives the same run. <c>SKUASIM_CORE_ONLY=ping</c> runs these.
/// </summary>
internal static class PingTests
{
    public static void Run(SkuaInstallation installation, string tempDir)
    {
        var dir = Path.Combine(tempDir, "ping");
        Directory.CreateDirectory(dir);
        var runner = new SimulationRunner(installation);
        TestPace(runner, dir);
        TestLateKill(runner, dir);
        TestCapturedPing(runner, dir);
        TestUnset(runner, dir);
        TestDeterminism(runner, dir);
    }

    private static SimulationReport Fight(SimulationRunner runner, string dir, string name, int? ping, string body, int hp = 2_000_000_000, int? capturePing = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    {{body}}
                }
            }
            """);
        var data = Path.Combine(dir, "empty.json"); // nothing here needs collected data
        if (!File.Exists(data))
            File.WriteAllText(data, $"{{ \"SchemaVersion\": {GameDatabase.CurrentSchemaVersion} }}");
        var report = runner.Run(new SimulationRunOptions
        {
            GameDataPath = data, ScriptPath = script, SeedOverride = 9, ClassSpecsPath = Path.Combine(dir, "none.json"), CapturePingMs = capturePing,
            Scenario = new Scenario
            {
                Name = "Ping",
                Player = new PlayerSetup { Level = 100, Class = "Zz Ping Class", ClassRank = 10, DamagePerSecond = 1000, Invulnerable = true },
                Location = new LocationSetup { Map = "zzping", Cell = "r1", Pad = "Left" },
                Maps = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["zzping"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Post", Cell = "r1", Count = 5, MaxHP = hp, Level = 1 }] }
                },
                World = new WorldSetup { SynthesizeDrops = false, PingMs = ping },
                Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
            }
        });
        Assert(report.Outcome == SimulationOutcome.Completed, $"{name} must complete: {report.ExceptionText ?? report.StopReason}");
        return report;
    }

    private static void TestPace(SimulationRunner runner, string dir)
    {
        Console.WriteLine("80. Testing the auto attack and skill pace at 0, 100 and 300 ms ping...");
        (double Auto, double Skill) Pace(int? ping)
        {
            var report = Fight(runner, dir, "PingPace", ping, "bot.Combat.Attack(1); for (int i = 0; i < 120000; i++) { bot.Skills.UseSkill(1); bot.Sleep(5); }");
            var uses = report.FinalState.SkillUses;
            Assert(uses[0] > 100 && uses[1] > 50, $"Both must run: {string.Join("/", uses)}");
            return (600_000.0 / uses[0], 600_000.0 / uses[1]);
        }
        var none = Pace(null);
        var zero = Pace(0);
        var hundred = Pace(100);
        var usual = Pace(300);
        bool Near(double got, double expected, double tolerance) => Math.Abs(got - expected) <= tolerance;
        // The client: the next auto attack leaves cd - 100 ms after the answer, or at cd; the skill's cooldown counts from half way (at least 20 ms).
        Assert(Near(zero.Auto, none.Auto, 12) && Near(hundred.Auto, none.Auto, 12) && Near(usual.Auto, none.Auto + 200, 15),
            $"Auto attack every cd, cd, cd + 200 ms (cd {none.Auto:0}): got {zero.Auto:0}, {hundred.Auto:0}, {usual.Auto:0}");
        Assert(Near(zero.Skill, none.Skill + 20, 12) && Near(hundred.Skill, none.Skill + 50, 12) && Near(usual.Skill, none.Skill + 150, 25),
            $"Skill every cd + 20, + 50, + 150 ms (cd {none.Skill:0}): got {zero.Skill:0}, {hundred.Skill:0}, {usual.Skill:0}");
        Console.WriteLine($"   OK: auto attack every {zero.Auto:0} / {hundred.Auto:0} / {usual.Auto:0} ms, skill every {zero.Skill:0} / {hundred.Skill:0} / {usual.Skill:0} ms");
    }

    private static void TestLateKill(SimulationRunner runner, string dir)
    {
        Console.WriteLine("81. Testing that a kill is seen one ping later and that a late action does nothing...");
        const string Kill = "bot.Combat.Attack(1); while (bot.Player.HasTarget) bot.Sleep(10);";
        double Ms(int? ping) => Fight(runner, dir, "PingKill", ping, Kill, hp: 1).VirtualDuration.TotalMilliseconds;
        var atOnce = Ms(0);
        foreach (var ping in new[] { 100, 300 })
            Assert(Math.Abs(Ms(ping) - atOnce - ping) <= 10, $"One hit kills: the death must be seen {ping} ms later, got {Ms(ping) - atOnce:0}");

        // The skill leaves 50 ms after the auto attack that kills the monster, finds it dead and gets its cooldown back.
        // On the second monster the skill kills first and the auto attack that it turned on is the late one.
        var late = Fight(runner, dir, "PingLate", 300, Kill.Replace("while", "bot.Sleep(50); bot.Skills.UseSkill(1); while") +
            " bot.Combat.SelectMonster(2); bot.Sleep(1600); bot.Skills.UseSkill(1); bot.Sleep(310);", hp: 1);
        Assert(late.FinalState.ActionsTooLate == 2 && late.SynthesizedData.Any(s => s.Key == "action-too-late"), $"Two actions too late, reported: {late.FinalState.ActionsTooLate}");
        Assert(late.FinalState.SkillUses[1] == 1 && late.Kills == 2, $"The late skill is not a use and is ready again: {late.FinalState.SkillUses[1]} uses, {late.Kills} kills");

        // A jump drops what is on its way.
        var jump = Fight(runner, dir, "PingJump", 300, "bot.Combat.Attack(1); bot.Sleep(50); bot.Map.Jump(\"Enter\", \"Spawn\"); bot.Sleep(2000);", hp: 1);
        Assert(jump.Kills == 0 && jump.FinalState.ActionsSent == 1, $"An attack on its way must not land after a jump: {jump.Kills} kills");
        Console.WriteLine("   OK: the death is seen 100 and 300 ms later; the late skill stays unused");
    }

    private static void TestCapturedPing(SimulationRunner runner, string dir)
    {
        Console.WriteLine("82. Testing that the testers' ping comes out of the captured pace...");
        var rotations = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(rotations, "{}");
        GameDatabase Database(int capped)
        {
            // The measured pace (Core test 72): one auto attack per 2,182 ms. The classes at the haste cap have their peak at 1,000 + 210 ms.
            var db = ClassFarmAccuracyTests.Database(1, 200, 2000, 100);
            for (var i = 0; i < capped; i++)
            {
                var cls = new CapturedClassProfile { Name = "Capped " + i, Skills = [new() { Slot = 0, Name = "Auto", Auto = true, Ref = "aa", CooldownMs = 2000 }] };
                cls.StatsByProfile["100|R10|W9:100|C9:100|H9:100|K9:100"] = new() { Level = 100, Haste = 0.5 };
                cls.SkillCombat.ByActRef["aa"] = new() { IntervalHistograms = new() { [CapturedSkillUseStats.IntervalSplits.Same] = new() { [1210] = 600, [1900] = 100 } } };
                db.Classes[cls.Name] = cls;
            }
            return db;
        }
        Assert(CapturePing.Estimate(Database(5)) is >= 260 and <= 360, $"The estimate must be about 310 ms, got {CapturePing.Estimate(Database(5))}");
        Assert(CapturePing.Estimate(Database(4)) == null && new CapturePing(Database(4)).For("Farm Bencher") == null && new CapturePing(Database(4), 120).For(null) == 120,
            "Too few classes give no estimate; the caller's value wins");
        Assert(CapturePing.IntervalShareMs(null) == 0 && CapturePing.IntervalShareMs(90) == 0 && CapturePing.IntervalShareMs(310) == 210, "Above 100 ms each ms of ping costs one");

        double Autos(int capped, ClassAccuracy.AccuracyPing ping) =>
            ClassAccuracy.CompareFarm(Database(capped), dir, runner, "Farm Bencher", rotations: [rotations], ping: ping).Rows[0].Uses[0];
        double unset = Autos(5, new()), capture = Autos(5, new(AtCapture: true)), zero = Autos(5, new(0)), slow = Autos(5, new(600)), unknown = Autos(4, new(AtCapture: true));
        Assert(Math.Abs(capture / unset - 1) < 0.06, $"At the capture ping the captured pace must come back: {capture:0.0} against {unset:0.0} a minute");
        Assert(zero > capture * 1.04 && slow < capture * 0.95, $"0 ms is faster and 600 ms slower: {zero:0.0} / {capture:0.0} / {slow:0.0}");
        Assert(unknown == unset, "A room with an unknown ping runs without one");
        Console.WriteLine($"   OK: {unset:0.0} auto attacks a minute without a ping, {capture:0.0} at the capture ping, {zero:0.0} at 0 and {slow:0.0} at 600 ms");
    }

    private const string Mixed = "bot.Skills.LoadAdvanced(\"1 | 2 | 3\", 250, SkillUseMode.UseIfAvailable); bot.Skills.Start(); for (int i = 0; i < 60; i++) { bot.Kill.Monster(\"Post\"); bot.Sleep(100); }";

    /// <summary>Everything a run decides; the thread's name is not part of it.</summary>
    private static string State(SimulationReport report) =>
        JsonSerializer.Serialize(report.FinalState) + report.VirtualDuration.TotalMilliseconds + string.Join("\n", report.RecentTimeline.Select(t => JsonSerializer.Serialize(t with { Thread = "" })));

    private static void TestUnset(SimulationRunner runner, string dir)
    {
        Console.WriteLine("83. Testing that a run without a ping has no latency at all...");
        var plain = Fight(runner, dir, "PingMixed", null, Mixed, hp: 3000);
        Assert(plain.FinalState is { PingMs: null, CapturePingMs: null, ActionsSent: 0, ActionsTooLate: 0 }, "Nothing may be sent through the simulated network");
        Assert(State(plain) == State(Fight(runner, dir, "PingMixed", null, Mixed, hp: 3000, capturePing: 310)), "The ping of the captured data must not matter without a simulated one");
        Assert(!new Scenario().ToJson().Contains("\"pingMs\": 0") && new Scenario().World.PingMs == null, "The default is not set");
        Assert(plain.ToMarkdown().Contains("| Network ping | not set") && Fight(runner, dir, "PingMixed", 300, Mixed, hp: 3000).ToMarkdown().Contains("| Network ping | 300 ms round trip"), "The report must state the ping");
        Console.WriteLine($"   OK: {plain.Kills} kills, no action delayed");
    }

    private static void TestDeterminism(SimulationRunner runner, string dir)
    {
        Console.WriteLine("84. Testing that the same ping gives the same run...");
        var times = new List<double>();
        foreach (var ping in new[] { 0, 100, 300 })
        {
            SimulationReport first = Fight(runner, dir, "PingMixed", ping, Mixed, hp: 3000), second = Fight(runner, dir, "PingMixed", ping, Mixed, hp: 3000);
            Assert(State(first) == State(second), $"Two runs at {ping} ms differ");
            Assert(first.Kills == 60, $"60 kills at {ping} ms, got {first.Kills}");
            times.Add(first.VirtualDuration.TotalSeconds);
        }
        Assert(times[2] > times[0], $"300 ms must take longer than 0: {times[2]:0.0} s and {times[0]:0.0} s");
        Console.WriteLine($"   OK: 60 kills in {string.Join(" / ", times.Select(t => t.ToString("0.0")))} s at 0 / 100 / 300 ms, twice the same");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
