using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 108. The kill delay (World/SimWorld.KillDelay.cs): each death of the target moves the next attack back by exactly the setting, with and
/// without a simulated ping; one living target keeps its pace; 0 = off; one hit that kills several monsters costs one delay; a wait for a
/// respawn hides it; the same seed gives the same run. <c>SKUASIM_CORE_ONLY=killdelay</c> runs this.
/// </summary>
internal static class KillDelayTests
{
    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("108. Testing the kill delay...");
        var dir = Path.Combine(tempDir, "killdelay");
        Directory.CreateDirectory(dir);
        var runner = new SimulationRunner(installation);

        // One hit kills each of the five: four changes of target.
        const string Row = "for (int id = 1; id <= 5; id++) { bot.Combat.Attack(id); while (bot.Player.HasTarget) bot.Sleep(1); }";
        foreach (var ping in new int?[] { null, 300 })
        {
            double Ms(int? delay) => Fight(runner, dir, "KillRow", Row, delay, ping).VirtualDuration.TotalMilliseconds;
            var off = Ms(0);
            foreach (var (setting, delay) in new (int?, int)[] { (400, 400), (3000, 3000), (null, SimWorld.DefaultKillDelayMs) })
                Assert(Math.Abs(Ms(setting) - off - 4 * delay) <= 8, $"Ping {ping?.ToString() ?? "none"}: four changes of target must cost 4 x {delay} ms, got {Ms(setting) - off:0}");
        }

        // A skill's cooldown stands still too: the second use comes one cooldown plus the delay after the first.
        const string Skill = "bot.Combat.SelectMonster(1); bot.Skills.UseSkill(1); bot.Combat.SelectMonster(2); while (!bot.Skills.CanUseSkill(1)) bot.Sleep(1);";
        var skill = Fight(runner, dir, "KillSkill", Skill, 700).VirtualDuration - Fight(runner, dir, "KillSkill", Skill, 0).VirtualDuration;
        Assert(Math.Abs(skill.TotalMilliseconds - 700) <= 2, $"The skill must be ready 700 ms later, got {skill.TotalMilliseconds:0}");

        // One living monster: the delay changes nothing.
        const string Steady = "bot.Combat.Attack(1); for (int i = 0; i < 60000; i++) { bot.Skills.UseSkill(1); bot.Sleep(5); }";
        SimulationReport steadyOff = Fight(runner, dir, "KillSteady", Steady, 0, hp: 2_000_000_000), steady = Fight(runner, dir, "KillSteady", Steady, 2000, hp: 2_000_000_000);
        Assert(steadyOff.FinalState.TotalDamageDealt > 0 && steady.FinalState.TotalDamageDealt == steadyOff.FinalState.TotalDamageDealt &&
               steady.FinalState.SkillUses.SequenceEqual(steadyOff.FinalState.SkillUses), "A fight against one living monster must not change");
        Assert(steady.SynthesizedData.All(s => s.Key != "kill-delay"), "Without a kill nothing is reported");

        // A single monster: the respawn is the wait.
        const string Alone = "for (int n = 0; n < 4; n++) { while (!bot.Combat.Attack(1)) bot.Sleep(1); while (bot.Player.HasTarget) bot.Sleep(1); }";
        var waitOff = Fight(runner, dir, "KillAlone", Alone.Replace("!bot.Combat.Attack(1)", "!Hit(bot)"), 0, count: 1);
        var wait = Fight(runner, dir, "KillAlone", Alone.Replace("!bot.Combat.Attack(1)", "!Hit(bot)"), 1000, count: 1);
        Assert(wait.Kills == 4 && wait.VirtualDuration == waitOff.VirtualDuration, $"The delay must run during the 10 s respawn: {wait.VirtualDuration} against {waitOff.VirtualDuration}");

        // The same seed, the report, and off.
        SimulationReport a = Fight(runner, dir, "KillRow", Row, null, 300), b = Fight(runner, dir, "KillRow", Row, null, 300), none = Fight(runner, dir, "KillRow", Row, 0);
        Assert(a.VirtualDuration == b.VirtualDuration && a.FinalState.TotalDamageDealt == b.FinalState.TotalDamageDealt && a.Kills == 5 && b.Kills == 5, "The same seed must give the same run");
        Assert(a.SynthesizedData.Count(s => s.Key == "kill-delay") == 1 && a.ToMarkdown().Contains($"| Kill delay | {SimWorld.DefaultKillDelayMs} ms"), "The default delay must be printed and reported as calibrated");
        Assert(none.SynthesizedData.All(s => s.Key != "kill-delay") && none.ToMarkdown().Contains("| Kill delay | off |"), "0 must switch it off");

        // Three monsters dying to one hit cost one delay: the skill loses the same share of its uses as with one target.
        var rotations = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(rotations, """{ "Farm Bencher": { "Farm": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }""");
        ClassAccuracy.FarmRow Farm(int targets, int delay) =>
            ClassAccuracy.CompareFarm(ClassFarmAccuracyTests.Database(targets), dir, runner, rotations: [rotations], legacyRooms: true, killDelayMs: delay).Rows[0];
        ClassAccuracy.FarmRow one = Farm(1, 0), oneHeld = Farm(1, 1000), three = Farm(3, 0), threeHeld = Farm(3, 1000);
        double lostOne = oneHeld.Uses[1] / one.Uses[1], lostThree = threeHeld.Uses[1] / three.Uses[1];
        Assert(three.Sim.Kpm > 2.5 * one.Sim.Kpm && lostOne < 0.85 && Math.Abs(lostOne - lostThree) < 0.04, $"One delay per hit: uses x {lostOne:0.00} with one target, x {lostThree:0.00} with three");
        Console.WriteLine($"   OK: exact per change of target, one target unchanged, uses x {lostOne:0.00} / {lostThree:0.00} with 1 / 3 kills per hit");
    }

    private static SimulationReport Fight(SimulationRunner runner, string dir, string name, string body, int? delay, int? ping = null, int hp = 1, int count = 5)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                private static bool Hit(IScriptInterface bot) { bot.Combat.Attack(1); return bot.Player.HasTarget; }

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
            GameDataPath = data, ScriptPath = script, SeedOverride = 9, ClassSpecsPath = Path.Combine(dir, "none.json"),
            Scenario = new Scenario
            {
                Name = "Kill delay",
                Player = new PlayerSetup { Level = 100, Class = "Zz Delay Class", ClassRank = 10, DamagePerSecond = 1000, Invulnerable = true },
                Location = new LocationSetup { Map = "zzdelay", Cell = "r1", Pad = "Left" },
                Maps = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["zzdelay"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Post", Cell = "r1", Count = count, MaxHP = hp, Level = 1 }] }
                },
                World = new WorldSetup { SynthesizeDrops = false, PingMs = ping, KillDelayMs = delay, MonsterRespawnSeconds = count == 1 ? 10 : 600 },
                Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
            }
        });
        Assert(report.Outcome == SimulationOutcome.Completed, $"{name} must complete: {report.ExceptionText ?? report.StopReason}");
        return report;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
