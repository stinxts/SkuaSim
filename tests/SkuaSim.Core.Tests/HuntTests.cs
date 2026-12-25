using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 121. Hunting and monster names as in Skua's source (VibeSkua 2.1.6: ScriptHunt.cs, ScriptKill.cs, IScriptMonster.cs and skua.swf's Monster.as),
/// so that a wrong script fails here as it fails there. <c>SKUASIM_CORE_ONLY=hunt</c> runs it.
/// </summary>
internal static class HuntTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("121. Testing hunting and monster names as in Skua...");
        var dir = Path.Combine(tempDir, "hunt");
        Directory.CreateDirectory(dir);
        TestForItemLooksOnce(runner, dir);
        TestCells(runner, dir);
        TestNames(runner, dir);
        TestTargets(runner, dir);
    }

    /// <summary>hunta: Slime in r1, r2 and Enter (in this order of the map's list) and one Boss in r3, respawn 5 s.</summary>
    private static SimulationReport Go(SimulationRunner runner, string dir, string name, string body, string map = "hunta")
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using System;
            using System.Linq;
            using Skua.Core.Interfaces;
            using Skua.Core.Models;
            using Skua.Core.Models.Monsters;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    void Log(string what, object value) => bot.Log($"{what}={value};");
                    bot.Map.Join("{{map}}");
                    {{body}}
                    bot.Log("returned");
                }
            }
            """);
        var gameData = Path.Combine(dir, "gamedata_hunt.json");
        File.WriteAllText(gameData, """{ "SchemaVersion": 12 }""");
        var quests = Path.Combine(dir, "QuestData_hunt.json");
        File.WriteAllText(quests, "[]");
        var scenario = new Scenario
        {
            Name = "Hunt",
            Player = new PlayerSetup { Username = "Hunter", Level = 100, Class = "Zz Hunt Class", ClassRank = 10, DamagePerSecond = 1000, Invulnerable = true },
            Location = new LocationSetup { Map = "huntstart", Cell = "Enter", Pad = "Spawn" },
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["huntstart"] = new MapSetup { Cells = ["Enter"] },
                ["hunta"] = new MapSetup
                {
                    Cells = ["Enter", "r1", "r2", "r3"],
                    Monsters =
                    [
                        new() { Name = "Hunt Slime", Id = 993001, Cell = "r1", MaxHP = 1, Level = 1, Drops = new() { ["Hunt Shard"] = 1.0 } },
                        new() { Name = "Hunt Slime", Id = 993001, Cell = "r2", MaxHP = 1, Level = 1, Drops = new() { ["Hunt Shard"] = 1.0 } },
                        new() { Name = "Hunt Slime", Id = 993001, Cell = "Enter", MaxHP = 1, Level = 1, Drops = new() { ["Hunt Shard"] = 1.0 } },
                        new() { Name = "Hunt Boss", Id = 993002, Cell = "r3", MaxHP = 1, Level = 1, Drops = new() { ["Boss Shard"] = 1.0, ["Boss Gem"] = 1.0 } }
                    ]
                },
                ["huntb"] = new MapSetup
                {
                    Cells = ["Enter", "Empty"],
                    Monsters =
                    [
                        new() { Name = "Pack Rat", Id = 993003, Cell = "Enter", MaxHP = 4000, Level = 1 },
                        new() { Name = "Pack Rat", Id = 993003, Cell = "Enter", MaxHP = 2000, Level = 1 },
                        new() { Name = "Pack Rat", Id = 993003, Cell = "Enter", MaxHP = 3000, Level = 1 }
                    ]
                }
            },
            World = new WorldSetup { SynthesizeDrops = false, MonsterRespawnSeconds = 5 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60, MaxNoProgressMinutes = 5 }
        };
        return runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 7, GameDataPath = gameData, QuestDataPath = quests });
    }

    private static string Log(SimulationReport report) =>
        $"{report.Outcome} {report.ExceptionText ?? report.StopReason}\n" + string.Join("\n", report.ScriptLogs.Concat(report.Warnings).Select(l => l.Text));

    private static void Hangs(SimulationReport run, string why)
    {
        Assert(run.Outcome == SimulationOutcome.Stalled && !run.ScriptLogs.Any(l => l.Text.Contains("returned")) && run.Warnings.Count(w => w.Text.Contains(why)) == 1,
            $"Skua hangs here, so the watchdog must end it with one warning '{why}':\n{Log(run)}");
    }

    private static void TestForItemLooksOnce(SimulationRunner runner, string dir)
    {
        // Killed a moment ago: ForItem finds no living one at its start and never looks again, although the boss respawns after 5 s.
        Hangs(Go(runner, dir, "HuntDeadBoss", """
            bot.Hunt.Monster("Hunt Boss");
            bot.Hunt.ForItem("Hunt Boss", "Boss Shard", 5, false);
            """), "none was alive when the call began");
        Hangs(Go(runner, dir, "HuntNoSuchMonster", "bot.Hunt.ForItem(\"Hunt Nobody\", \"Boss Shard\", 1, false);"), "the map has none");
        Hangs(Go(runner, dir, "KillNoSuchMonster", "bot.Kill.ForItem(\"Hunt Nobody\", \"Boss Shard\", 1, false);"), "Skua goes on trying to kill one");

        // With a living one at the start it stays with its cell through the respawns.
        var stays = Go(runner, dir, "HuntStays", """
            bot.Hunt.ForItem("Hunt Boss", "Boss Shard", 3, false);
            Log("shards", bot.Inventory.GetQuantity("Boss Shard"));
            """);
        Assert(stays.Outcome == SimulationOutcome.Completed && Log(stays).Contains("shards=3;") && stays.Kills == 3, "Three kills of one boss:\n" + Log(stays));

        // ForItems is one ForItem after the other: the second starts while the boss is dead.
        Hangs(Go(runner, dir, "HuntSecondItem", """
            bot.Hunt.ForItems("Hunt Boss", new[] { "Boss Shard", "Boss Gem" }, new[] { 1, 2 }, false);
            """), "none was alive when the call began");
        Console.WriteLine("   OK: Hunt.ForItem looks for living monsters once, and hangs when there was none");
    }

    private static void TestCells(SimulationRunner runner, string dir)
    {
        var run = Go(runner, dir, "HuntCells", """
            Log("start", bot.Player.Cell);
            bot.Hunt.Monster("Hunt Slime");
            Log("byName", bot.Player.Cell);
            bot.Map.Jump("Enter", "Spawn");
            bot.Hunt.Monster(993001);
            Log("byId", bot.Player.Cell);
            bot.Sleep(6000);
            bot.Hunt.ForItem("Hunt Slime", "Hunt Shard", bot.Inventory.GetQuantity("Hunt Shard") + 1, false);
            Log("forItem", bot.Player.Cell);
            bot.Sleep(6000);
            bot.Map.Jump("r2", "Left");
            bot.Hunt.WithPriority("hunt slime", HuntPriorities.Close);
            Log("close", bot.Player.Cell);
            bot.Sleep(6000);
            bot.Hunt.Monster("Hunt Boss|Hunt Slime");
            Log("two", bot.Player.Cell);
            """);
        var log = Log(run);
        // By name: the first cell of the list, although one lives here. By ID: here. ForItem: from the last cell to the first.
        Assert(run.Outcome == SimulationOutcome.Completed && log.Contains("start=Enter;") && log.Contains("byName=r1;") && log.Contains("byId=Enter;") && log.Contains("forItem=Enter;") &&
               log.Contains("close=r2;") && log.Contains("two=r3;"), "The cells Skua goes to:\n" + log);
        Hangs(Go(runner, dir, "HuntMapId", "bot.Hunt.Monster(1);"), "no monster with ID 1"); // a MonMapID is not a monster's ID
        Console.WriteLine("   OK: by name the first cell of the list, by ID the own cell, for an item the last cell");
    }

    private static void TestNames(SimulationRunner runner, string dir)
    {
        var run = Go(runner, dir, "HuntNames", """
            Log("exists", bot.Monsters.Exists("Hunt Slime") + "/" + bot.Monsters.Exists("hunt slime") + "/" + bot.Monsters.Exists(" Hunt Slime ") + "/" + bot.Monsters.Exists("Hunt"));
            Log("cells", bot.Monsters.GetMonsterCells("Hunt Slime").Count + "/" + bot.Monsters.GetMonsterCells("hunt slime").Count + "/" + bot.Monsters.GetMonsterCells("*").Count);
            Log("living", bot.Monsters.GetLivingMonsterCells("Hunt Slime").Count + "/" + bot.Monsters.GetLivingMonsterCells("hunt slime").Count + "/" + bot.Monsters.GetLivingMonsterCells("*").Count);
            Log("get", bot.Monsters.TryGetMonster("Hunt Slime", out Monster? first) + "/" + first?.Cell + "/" + bot.Monsters.TryGetMonster("hunt slime", out _));
            Log("select", bot.Combat.SelectMonster("SLIME"));
            Log("attack", bot.Combat.Attack("hunt slime") + "/" + bot.Combat.Attack("Slim") + "/" + bot.Combat.Attack("Hunt Ogre"));
            bot.Sleep(6000);
            var start = DateTime.Now;
            var kills = bot.Stats.Kills;
            bot.Kill.Monster("hunt slime");
            Log("kill", (long)(DateTime.Now - start).TotalMilliseconds);
            """);
        var log = Log(run);
        Assert(run.Outcome == SimulationOutcome.Completed && log.Contains("exists=True/False/True/False;") && log.Contains("cells=3/0/0;") && log.Contains("living=3/0/4;") &&
               log.Contains("get=True/r1/False;") && log.Contains("select=True;") && log.Contains("attack=True/True/False;"), "Where case counts:\n" + log);
        Assert(log.Contains("kill=1800;") && run.Kills == 2, "Kill.Monster in the wrong case waits 1 s in vain, then its attack finds the monster:\n" + log);
        Assert(run.Warnings.Count(w => w.Text.Contains("only in upper and lower case")) == 1, "One warning per name:\n" + log);
        Hangs(Go(runner, dir, "HuntWrongCase", "bot.Hunt.Monster(\"hunt slime\");"), "'hunt slime' differs from 'Hunt Slime'");

        // An invented map got its names from the script: no case is wrong there.
        var invented = Go(runner, dir, "HuntInvented", """
            bot.Kill.Monster("Zz Invented Beast");
            bot.Hunt.Monster("zz invented beast");
            """, map: "zzinvented");
        Assert(invented.Outcome == SimulationOutcome.Completed && !invented.Warnings.Any(w => w.Text.Contains("upper and lower case")), "Invented monsters have no real case:\n" + Log(invented));
        Console.WriteLine("   OK: exact names for Exists, cells and Hunt; any case and any part for the attack; one warning per name");
    }

    /// <summary>Which of several monsters an attack takes, and which one Kill.Monster(Monster) means.</summary>
    private static void TestTargets(SimulationRunner runner, string dir)
    {
        var run = Go(runner, dir, "HuntTargets", """
            var cells = bot.Monsters.GetCellMonsters();
            Log("cells", string.Join(",", cells.Select(c => c.Key + ":" + c.Value.Count)));
            bot.Combat.Attack("Pack Rat");
            Log("attack", bot.Player.Target?.MapID + "/" + bot.Player.Target?.MaxHP);
            bot.Combat.CancelTarget();
            bot.Combat.SelectMonster("Pack");
            Log("select", bot.Player.Target?.MapID);
            var third = bot.Monsters.MapMonsters.First(m => m.MapID == 3);
            bot.Kill.Monster(third);
            Log("dead", string.Join(",", bot.Monsters.MapMonsters.Where(m => m.HP <= 0).Select(m => m.MapID)));
            third.MapID = 77;
            var start = DateTime.Now;
            bot.Kill.Monster(third);
            Log("nobody", (DateTime.Now - start).TotalSeconds >= 1);
            Log("still", string.Join(",", bot.Monsters.MapMonsters.Where(m => m.HP <= 0).Select(m => m.MapID)));
            """, map: "huntb");
        var log = Log(run);
        Assert(log.Contains("cells=Enter:3,Empty:0;"), "A cell without monsters is listed too:\n" + log);
        Assert(log.Contains("attack=2/2000;") && log.Contains("select=2;"), "The living one with the lowest HP:\n" + log);
        Assert(run.Outcome == SimulationOutcome.Completed && log.Contains("dead=3;") && log.Contains("nobody=True;") && log.Contains("still=3;"),
            "Kill.Monster(Monster) means its place in the map, not its name:\n" + log);
        Console.WriteLine("   OK: an attack by name takes the lowest HP; Kill.Monster(Monster) goes by MapID; empty cells are listed");
    }
}
