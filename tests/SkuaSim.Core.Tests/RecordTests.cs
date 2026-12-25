using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 119. The record of a run (Runtime/RunRecorder.cs). <c>SKUASIM_CORE_ONLY=record</c> runs it.
/// </summary>
internal static class RecordTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("119. Testing the record of a run...");
        var dir = Path.Combine(tempDir, "record");
        Directory.CreateDirectory(dir);
        var runner = new SimulationRunner(installation);
        TestHuntAndCorpse(runner, dir);
    }

    // ---------------------------------------------------------------- fixture

    private static SimulationReport Go(SimulationRunner runner, string dir, string name, string body, Action<Scenario>? change = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using System;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    void Time(string what, Action call)
                    {
                        var start = DateTime.Now;
                        call();
                        bot.Log($"{what}={(long)(DateTime.Now - start).TotalMilliseconds}");
                    }
                    {{body}}
                }
            }
            """);
        var gameData = Path.Combine(dir, "gamedata_record.json");
        var quests = Path.Combine(dir, "QuestData_record.json");
        File.WriteAllText(gameData, """{ "SchemaVersion": 12 }""");
        File.WriteAllText(quests, """
            [ { "ID": 992701, "Name": "Rec Errand", "Requirements": [ { "ItemID": 992010, "sName": "Rec Shard", "iStk": 100, "iQty": 3, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] },
              { "ID": 992702, "Name": "Rec Chore", "Requirements": [ { "ItemID": 992011, "sName": "Rec Never", "iQty": 1, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] } ]
            """);
        var scenario = new Scenario
        {
            Name = "Record",
            Player = new PlayerSetup { Username = "Zztester", Level = 100, Class = "Zz Record Class", ClassRank = 10, DamagePerSecond = 1000, Invulnerable = true, Gold = 1000, IsMember = false },
            Location = new LocationSetup { Map = "reca", Cell = "Enter", Pad = "Spawn" },
            House = [new() { Name = "Rec Shard", Id = 992010, MaxStack = 1000, Category = "Item" }], // gives the drop of the same name its ID
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["reca"] = new MapSetup { Cells = ["Enter", "r2"] },
                ["recb"] = new MapSetup
                {
                    Cells = ["Enter", "r2"],
                    Monsters = [new() { Name = "Rec Slime", Cell = "Enter", MaxHP = 1, Level = 1, Drops = new() { ["Rec Shard"] = 1.0 } }, new() { Name = "Rec Ogre", Cell = "r2", MaxHP = 50_000_000, Level = 1 }]
                },
                ["recvip"] = new MapSetup { Cells = ["Enter"] }
            },
            World = new WorldSetup { MemberOnlyMaps = ["recvip"], SynthesizeDrops = false, MonsterRespawnSeconds = 5 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60, MaxNoProgressMinutes = 5 }
        };
        change?.Invoke(scenario);
        return runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 7, GameDataPath = gameData, QuestDataPath = quests });
    }

    private static string Log(SimulationReport report) => $"{report.Outcome} {report.ExceptionText ?? report.StopReason}\n" + string.Join("\n", report.ScriptLogs.Select(l => l.Text));

    // ---------------------------------------------------------------- Hunt.Monster and Combat.Attack as in Skua

    private static void TestHuntAndCorpse(SimulationRunner runner, string dir)
    {
        // Respawn 5 s after the death. ScriptHunt._Hunt searches until the slime lives again; the attack kills it at once, ActionDelay 800, then
        // Kill.Monster attacks the corpse and waits 800 more.
        var hunt = Go(runner, dir, "RecordHunt", """
            bot.Map.Join("recb");
            bot.Log("living=" + bot.Combat.Attack("Rec Slime"));
            while (bot.Player.HasTarget) bot.Sleep(10);
            bot.Log($"corpse={bot.Combat.Attack("Rec Slime")}/{bot.Combat.Attack(bot.Monsters.CurrentMonsters[0].MapID)}/{bot.Player.HasTarget}");
            bot.Log($"nobody={bot.Combat.Attack("Rec Ogre")}/{bot.Combat.Attack(987654)}");
            var died = DateTime.Now;
            bot.Hunt.Monster("Rec Slime");
            bot.Log("hunt=" + (long)(DateTime.Now - died).TotalMilliseconds);
            Time("either", () => bot.Hunt.Monster("Rec Nobody|Rec Slime"));
            using var stop = new CancellationTokenSource();
            _ = Task.Run(() => { Thread.Sleep(1000); stop.Cancel(); });
            Time("cancelled", () => bot.Hunt.Monster("Rec Nobody", stop.Token));
            """);
        var log = Log(hunt);
        Assert(hunt.Outcome == SimulationOutcome.Completed && log.Contains("living=True") && log.Contains("corpse=True/True/False") && log.Contains("nobody=False/False"),
            "Combat.Attack is true for a corpse, false for a monster that is not in the cell:\n" + log);
        long Ms(string what) => long.Parse(System.Text.RegularExpressions.Regex.Match(log, what + @"=(\d+)").Groups[1].Value);
        Assert(Ms("hunt") is > 5400 and <= 6620, "A hunt waits for the respawn (5 s, less the time since the death), then 1.6 s:\n" + log);
        Assert(Ms("either") is > 4000 and <= 5000, "'A|B' hunts either name:\n" + log);
        Assert(Ms("cancelled") is >= 1000 and <= 1020, "A cancelled hunt ends at its next look:\n" + log);

        foreach (var (name, call) in new[] { ("RecordHangName", "bot.Hunt.Monster(\"Rec Nobody\")"), ("RecordHangId", "bot.Hunt.Monster(987654)") })
        {
            var hang = Go(runner, dir, name, $"bot.Map.Join(\"recb\"); {call}; bot.Log(\"returned\");");
            Assert(hang.Outcome == SimulationOutcome.Stalled && !Log(hang).Contains("returned") && hang.Warnings.Count(w => w.Text.Contains("searching until one lives")) == 1,
                $"{call} without such a monster hangs in Skua, so the watchdog must stop it:\n{Log(hang)}");
        }
        Console.WriteLine($"   OK: hunt until the respawn {Ms("hunt")} ms, no such monster = stalled, attack on a corpse is true");
    }
}
