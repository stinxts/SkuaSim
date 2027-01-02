using System.Globalization;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 124. Several accounts in one run (Runtime/SimTimeline.cs, Scenarios/AccountSetup.cs). <c>SKUASIM_CORE_ONLY=army</c> runs it.
/// </summary>
internal static class ArmyTests
{
    internal static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public const string ChildArg = "--army-fingerprint";

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("124. Testing several accounts in one run...");
        var dir = Path.Combine(tempDir, "army");
        Directory.CreateDirectory(dir);
        var runner = new SimulationRunner(installation);
        if (Environment.GetEnvironmentVariable("SKUASIM_CORE_ONLY") == "rooms")
        {
            RoomTests.Run(runner, dir);
            return;
        }
        if (Environment.GetEnvironmentVariable("SKUASIM_CORE_ONLY") == "meeting")
        {
            MeetingTests.Run(runner, dir);
            return;
        }
        TestSetups();
        TestTurns(runner, dir);
        TestApart(runner, dir);
        TestSameAsAlone(runner, dir);
        TestEndings(runner, dir);
        TestBlocked(runner, dir);
        TestLongTurn(runner, dir);
        TestStartDelay(runner, dir);
        TestSession(runner, dir);
        TestProcesses(runner, dir);
        RoomTests.Run(runner, dir);
        MeetingTests.Run(runner, dir);
    }

    // ---------------------------------------------------------------- fixture

    internal static SimulationRunOptions Setup(string dir, string name, string body, List<AccountSetup>? accounts, Action<Scenario>? change = null, string? timeline = null, string members = "")
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using System;
            using System.IO;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Skua.Core.Interfaces;
            using Skua.Core.Models;

            public class {{name}}
            {
                private static int Count;
                private static IScriptInterface Bot => IScriptInterface.Instance;
                private static readonly object Gate = new();
                private static string Shared => Path.Combine(ClientFileSources.SkuaOptionsDIR, "order.txt");
                private static void Note(string what) => File.AppendAllText(Shared, $"{Bot.Player.Username}{what}@{(DateTime.Now - Start).TotalMilliseconds:0} ");
                private static readonly DateTime Start = new DateTime(2026, 1, 1, 12, 0, 0);
                {{members}}

                public void ScriptMain(IScriptInterface bot)
                {
                    {{body}}
                }
            }
            """);
        var gameData = Path.Combine(dir, "gamedata_army.json");
        var quests = Path.Combine(dir, "QuestData_army.json");
        if (!File.Exists(gameData))
        {
            File.WriteAllText(gameData, """{ "SchemaVersion": 12 }""");
            File.WriteAllText(quests, """
                [ { "ID": 993701, "Name": "Army Errand", "Gold": 100, "XP": 500, "Requirements": [ { "ItemID": 993010, "sName": "Army Shard", "iStk": 1000, "iQty": 2, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] } ]
                """);
        }
        var scenario = new Scenario
        {
            Name = "Army",
            Player = new PlayerSetup { Username = "Aaone", Level = 50, Class = "Zz Army Class", ClassRank = 10, DamagePerSecond = 1000, Gold = 1000, IsMember = false },
            Location = new LocationSetup { Map = "armya", Cell = "Enter", Pad = "Spawn" },
            House = [new() { Name = "Army Shard", Id = 993010, MaxStack = 1000, Category = "Item" }],
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["armya"] = new MapSetup { Cells = ["Enter", "r2"] },
                ["armyb"] = new MapSetup { Cells = ["Enter"], Monsters = [new() { Name = "Army Slime", Cell = "Enter", MaxHP = 2500, Level = 20, Count = 2, Drops = new() { ["Army Shard"] = 0.5 } }] }
            },
            World = new WorldSetup { SynthesizeDrops = false, MonsterRespawnSeconds = 2 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60, MaxNoProgressMinutes = 5 },
            Accounts = accounts
        };
        change?.Invoke(scenario);
        return new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 7, GameDataPath = gameData, QuestDataPath = quests, TimelineOutputPath = timeline };
    }

    internal static List<AccountSetup> Named(params string[] names) => names.Select(n => new AccountSetup { Name = n }).ToList();

    internal static List<SimulationReport> All(SimulationReport main) => [main, .. main.Accounts!.Select(a => a.Report)];

    internal static string Log(SimulationReport r) => $"{r.Outcome} {r.ExceptionText ?? r.StopReason} {string.Join(" | ", r.CompileErrors)}\n" + string.Join("\n", r.ScriptLogs.Select(l => l.Text));

    internal static string Logs(SimulationReport main) => string.Join("\n---\n", (main.Accounts == null ? [main] : All(main)).Select(Log));

    internal static string Said(SimulationReport r, string what) => r.ScriptLogs.Select(l => l.Text).LastOrDefault(t => t.StartsWith(what + "=", StringComparison.Ordinal))?[(what.Length + 1)..] ?? "nothing";

    // ---------------------------------------------------------------- what an account takes from the scenario

    private static void TestSetups()
    {
        var scenario = Scenario.FromJson("""
            { "player": { "username": "Main", "class": "Mage", "classRank": 5, "classPoints": 20000, "level": 40, "xp": 77, "gold": 9 },
              "inventory": [ { "name": "Old Hat", "category": "Helm", "equipped": true }, { "name": "Potion", "quantity": 3 } ],
              "options": { "speed": 1, "player3": "Someone" }, "cbo": { "SoloClassSelect": "Mage", "PrivateRooms": true }, "boosts": { "serverBoost": true, "xpBoost": true },
              "accounts": [ { }, { "name": "Third", "class": "Rogue", "level": 12, "options": { "speed": 3 }, "cbo": { "SoloClassSelect": "Rogue" }, "gear": [ { "name": "New Hat", "category": "Helm" } ], "boosts": { "goldBoost": true } },
                            { "inventory": [ { "name": "Ranger", "category": "Class", "equipped": true } ], "cboFile": "own.txt" } ] }
            """, null);
        var before = scenario.ToJson();
        var all = AccountSetup.Expand(scenario)!;
        Assert(scenario.ToJson() == before && all.Count == 4 && all.All(s => s.Accounts == null), "The scenario itself stays as it is");
        Assert(string.Join(' ', all.Select(s => s.Player.Username)) == "Main Main2 Third Main4", string.Join(' ', all.Select(s => s.Player.Username)));
        Assert(all[1].Player is { Class: "Mage", ClassPoints: 20000, Level: 40, Xp: 77, Gold: 9 } && all[1].Inventory.Count == 2, "An empty account is the main player's twin");
        Assert(all[2].Player is { Class: "Rogue", ClassRank: 5, ClassPoints: null, Level: 12, Xp: null, Gold: 9 }, "Another class or level does not take over points or XP");
        Assert(all[2].Inventory is [{ Name: "Old Hat" }, { Name: "Potion", Quantity: 3 }, { Name: "New Hat", Equipped: true }], "Gear comes on top of the inventory");
        Assert(all[2].Boosts is { ServerBoost: true, XpBoost: false, GoldBoost: true }, "The server's boosts are for all, the account's own are its own");
        Assert(all[3].Player.Class == "Ranger" && all[3].Inventory.Count == 1 && all[3].Cbo == null && all[3].CboFile == "own.txt", "An own inventory brings its class, an own CBO file stands alone");
        Assert(all[2].Cbo!["SoloClassSelect"].GetString() == "Rogue" && all[2].Cbo!["PrivateRooms"].GetBoolean(), "CBO values go key by key");
        Assert(all.All(s => s.Options["player1"].GetString() == "Main" && s.Options["player2"].GetString() == "Main2" && s.Options["player3"].GetString() == "Someone" && s.Options["player4"].GetString() == "Main4"),
            "player1..playerN are the names, unless the scenario says otherwise");
        Assert(all[0].Options["speed"].GetInt32() == 1 && all[2].Options["speed"].GetInt32() == 3, "Options go key by key");
        Assert(AccountSetup.Expand(new Scenario()) == null && AccountSetup.Expand(new Scenario { Accounts = [] }) == null && !new Scenario().ToJson().Contains("accounts", StringComparison.OrdinalIgnoreCase), "No accounts, nothing new");

        foreach (var (accounts, why) in new[] { (Named("simplayer"), "name"), (Enumerable.Range(0, 20).Select(_ => new AccountSetup()).ToList(), "20"), ([new AccountSetup { StartDelaySeconds = -1 }], "startDelaySeconds") })
            try
            {
                AccountSetup.Expand(new Scenario { Accounts = accounts });
                Assert(false, "Not refused: " + why);
            }
            catch (InvalidDataException ex)
            {
                Assert(ex.Message.Contains(why), ex.Message);
            }
        Console.WriteLine("   OK: accounts take what they lack from the main player; double names, 21 accounts and a negative delay are refused");
    }

    // ---------------------------------------------------------------- order of turns

    private static void TestTurns(SimulationRunner runner, string dir)
    {
        // Same times: by account number, each with its script before the next account. The flows of an account go on its turn.
        var r = runner.Run(Setup(dir, "ArmyTurns", """
            int step = bot.Config.Get<int>("step");
            var flow = Task.Run(() => { for (int i = 0; i < 2; i++) { Thread.Sleep(100); Note("f"); } });
            for (int i = 0; i < 3; i++) { Note(""); Thread.Sleep(step); }
            flow.Wait(0);
            Thread.Sleep(1000);
            bot.Log("order=" + File.ReadAllText(Shared).Trim());
            """, [new() { Name = "Bbtwo", Options = new() { ["step"] = JsonSerializer.SerializeToElement(100) } }, new() { Name = "Cc3", Options = new() { ["step"] = JsonSerializer.SerializeToElement(70) } }],
            s => s.Options["step"] = JsonSerializer.SerializeToElement(100)));
        const string expected = "Aaone@0 Bbtwo@0 Cc3@0 Cc3@70 Aaone@100 Aaonef@100 Bbtwo@100 Bbtwof@100 Cc3f@100 Cc3@140 Aaone@200 Aaonef@200 Bbtwo@200 Bbtwof@200 Cc3f@200";
        Assert(All(r).All(a => a.Outcome == SimulationOutcome.Completed), Logs(r));
        var order = Said(r, "order");
        static string Sorted(string text) => string.Join(' ', text.Split(' ').OrderBy(t => int.Parse(t[(t.IndexOf('@') + 1)..])).ThenBy(t => t[..2]).ThenBy(t => t, StringComparer.Ordinal));
        var moments = order.Split(' ').Select(t => (Account: t[..2], Ms: int.Parse(t[(t.IndexOf('@') + 1)..]))).ToList();
        Assert(moments.Zip(moments.Skip(1)).All(p => p.First.Ms < p.Second.Ms || p.First.Ms == p.Second.Ms && string.CompareOrdinal(p.First.Account, p.Second.Account) <= 0), "By time, then by account: " + order);
        Assert(Sorted(order) == Sorted(expected), $"Every step at its time:\n{order}\n{expected}");
        Assert(All(r).All(a => Said(a, "order") == order), "The accounts share one options folder");
        Console.WriteLine("   OK: turns go by time, then account number; the flows of three accounts included");
    }

    // ---------------------------------------------------------------- statics, options, files, luck

    private const string FarmBody = """
        var mine = bot.Player.Username;
        int wrong = 0, events = 0, own = 0;
        void Check() { lock (Gate) { Count++; own++; if (Bot.Player.Username != mine || bot.Player.Username != mine) wrong++; } }
        bot.Events.MonsterKilled += _ => { events++; Check(); Thread.Sleep(30); Check(); };
        for (int f = 0; f < 2; f++)
            _ = Task.Run(async () => { while (!Bot.ShouldExit) { Check(); await Task.Delay(700); } });
        bot.Schedule(1500, b => Check());
        bot.Drops.Add("Army Shard");
        bot.Drops.Start();
        bot.Map.Join("armyb-" + (int)mine[0]);
        bot.Quests.EnsureAccept(993701);
        for (int i = 0; i < bot.Config.Get<int>("kills"); i++) { bot.Kill.Monster("Army Slime"); Check(); }
        bot.Quests.EnsureComplete(993701);
        bot.Log($"events={events}");
        bot.Log($"wrong={wrong}");
        lock (Gate) bot.Log($"count={Count}/{own}");
        bot.Log($"shards={bot.Inventory.GetQuantity("Army Shard")}");
        bot.Log($"random={bot.Random.Next(1000000)}/{new Random().Next(1000000)}");
        bot.Log($"names={bot.Config.Get<string>("player1")},{bot.Config.Get<string>("player5")}");
        bot.Log($"room={string.Join(',', bot.Map.PlayerNames)}");
        bot.Log($"cbo={File.ReadAllText(Path.Combine(ClientFileSources.SkuaOptionsDIR, $"CBO_Storage({mine}).txt")).Trim()}");
        bot.Log($"cbofiles={Directory.GetFiles(ClientFileSources.SkuaOptionsDIR, "CBO_Storage(*").Length}");
        """;

    private static void Farm(Scenario s)
    {
        s.Options["kills"] = JsonSerializer.SerializeToElement(12);
        s.Cbo = new() { ["SoloClassSelect"] = JsonSerializer.SerializeToElement("Zz Army Class") };
    }

    private static List<AccountSetup> FarmAccounts() =>
    [
        new() { Name = "Bbtwo" },
        new() { Name = "Cc3", Level = 60, Class = "Zz Other Class", Cbo = new() { ["SoloClassSelect"] = JsonSerializer.SerializeToElement("Zz Other Class") }, Options = new() { ["kills"] = JsonSerializer.SerializeToElement(20) } },
        new() { Name = "Ddfour", StartDelaySeconds = 3.5 },
        new() { Name = "Eefive", Gold = 5 }
    ];

    private static void TestApart(SimulationRunner runner, string dir)
    {
        var r = runner.Run(Setup(dir, "ArmyFarm", FarmBody, FarmAccounts(), s =>
        {
            Farm(s);
            s.Asserts = [new() { Check = "kills", Exactly = 12 }, new() { Check = "kills", Account = 3, Exactly = 20 }, new() { Check = "kills", Account = 9 }];
        }));
        var all = All(r);
        Assert(all.Count == 5 && all.All(a => a.Outcome == SimulationOutcome.Completed && a.CutByRealTime == null), Logs(r));
        Assert(string.Join(' ', all.Select(a => a.Kills)) == "12 12 20 12 12" && string.Join(' ', all.Select(a => Said(a, "events"))) == "12 12 20 12 12", "Each account has its own kills and events:\n" + Logs(r));
        Assert(all.All(a => Said(a, "wrong") == "0"), "IScriptInterface.Instance is the account's own in its script, tasks and events:\n" + Logs(r));
        Assert(all.All(a => Said(a, "count").Split('/') is [var count, var own] && count == own && int.Parse(own) > 40), "Static fields are not shared:\n" + Logs(r));
        Assert(all.All(a => Said(a, "names") == "Aaone,Eefive"), "player1..player5:\n" + Logs(r));
        Assert(string.Join(' ', all.Select(a => Said(a, "room"))) == "Aaone Bbtwo Cc3 Ddfour Eefive", "Each account is alone in its own room:\n" + Logs(r));
        Assert(all.All(a => Said(a, "cbofiles") == "5") && Said(all[2], "cbo").Contains("Zz Other Class") && Said(all[1], "cbo").Contains("Zz Army Class"), "One CBO file each:\n" + Logs(r));
        Assert(all.Select(a => Said(a, "random")).Distinct().Count() == 5 && all.Select(a => string.Join(',', a.ScriptLogs.Select(l => l.VirtualMs - a.ScriptLogs[0].VirtualMs)) + Said(a, "shards")).Distinct().Count() > 1, "Each account has its own luck:\n" + Logs(r));
        Assert(all[2].FinalState is { Level: 60, EquippedClass: "Zz Other Class" } && all[0].FinalState is { Level: 50, EquippedClass: "Zz Army Class" } && all[4].InitialState.Gold == 5, "Each account has its own character");
        Assert(r.Assertions is [{ Passed: true }, { Passed: true }, { Passed: false }] && r.Assertions[2].Actual.Contains("no account 9"), "Asserts name their account: " + string.Join(" | ", r.Assertions.Select(a => a.Actual)));

        var text = r.ToMarkdown();
        Assert(text.StartsWith("# SkuaSim Accounts: 5 accounts") && text.Contains("| 3 | Cc3 | Zz Other Class | Completed |") && text.Contains("# SkuaSim Execution Report") && Enumerable.Range(2, 4).All(n => text.Contains($"## Account {n}: ")) && !text.Contains("may not repeat"), text);
        Assert(all.All(a => a.QuestsCompleted == 1 && a.XpGained >= 500 && a.FinalState.Gold >= a.InitialState.Gold + 100), "Each account turns its quest in and gets its reward:\n" + Logs(r));
        Assert(r.EndScenario!.Accounts is { Count: 4 } next && next[1] is { Name: "Cc3", Level: 60, Class: "Zz Other Class" }, "The exported scenario holds every account");
        Assert(AccountSetup.Expand(r.EndScenario!)!.Count == 5, "and can be run");
        Console.WriteLine($"   OK: 5 accounts with their own statics, options, CBO file, luck and character (kills {string.Join('/', all.Select(a => a.Kills))}, shards {string.Join('/', all.Select(a => Said(a, "shards")))})");
    }

    // ---------------------------------------------------------------- the main account is what it is alone

    private static string Result(SimulationReport r)
    {
        var json = JsonNode.Parse(r.ToJson())!.AsObject();
        foreach (var own in new[] { "RealDuration", "CompileDuration", "TimelineFilePath", "TimelineEvents", "TimelineCut", "Accounts", "Rooms", "RoomAssumptions", "Assertions" })
            json.Remove(own);
        foreach (var list in new[] { "RecentTimeline", "ScriptLogs", "Warnings" })
            foreach (var entry in json[list]!.AsArray())
                entry!.AsObject().Remove("thread"); // the OS hands the thread IDs out
        return json.ToJsonString();
    }

    private static void TestSameAsAlone(SimulationRunner runner, string dir)
    {
        string aloneFile = Path.Combine(dir, "alone.jsonl"), armyFile = Path.Combine(dir, "army.jsonl");
        // What the script reads of the others (their names, their files) is told to the lone one too.
        void Alone(Scenario s)
        {
            Farm(s);
            s.Options["player1"] = JsonSerializer.SerializeToElement("Aaone");
            s.Options["player5"] = JsonSerializer.SerializeToElement("Eefive");
        }
        var body = FarmBody[..FarmBody.IndexOf("bot.Log($\"cbofiles", StringComparison.Ordinal)];
        var alone = runner.Run(Setup(dir, "ArmyAlone", body, null, Alone, aloneFile));
        var army = runner.Run(Setup(dir, "ArmyAlone", body, FarmAccounts(), Farm, armyFile));
        Assert(alone.Outcome == SimulationOutcome.Completed && alone.Accounts == null && !alone.ToJson().Contains("\"Accounts\""), Log(alone));
        Assert(Result(alone) == Result(army), "The main account of an army must equal the lone run:\n" + FirstDifference(Result(alone), Result(army)));

        static List<string> Of(string file, int actor) => File.ReadAllLines(file).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"") && l.Contains($"\"actor\":{actor},")).ToList();
        Assert(Of(aloneFile, 1).SequenceEqual(Of(armyFile, 1)), "The same events, too");
        var lines = File.ReadAllLines(armyFile);
        Assert(lines[0].Contains("\"accounts\":5") && !File.ReadAllLines(aloneFile)[0].Contains("accounts") && Enumerable.Range(1, 5).All(n => Of(armyFile, n).Count > 50), "Every event names its account");
        var times = lines.Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")).Select(l => JsonNode.Parse(l)!["t"]!.GetValue<long>()).ToList();
        Assert(times.Count == army.TimelineEvents && times.Zip(times.Skip(1)).All(p => p.First <= p.Second), "One file in the order of time");
        Assert(lines.Count(l => l.Contains("\"kind\":\"time\"")) == 5 && !new[] { "Aaone", "Bbtwo", "Ddfour", "Eefive" }.Any(n => File.ReadAllText(armyFile).Contains(n)), "Time tables of all, names of none");
        Assert(All(army).All(a => a.Time.Uses.Values.Sum() == a.Time.TotalMs && a.Time.TotalMs == (long)a.VirtualDuration.TotalMilliseconds), "Every account's time adds up");
        Console.WriteLine($"   OK: account 1 of 5 = the lone run, {times.Count} events of 5 accounts in one file");
    }

    internal static string FirstDifference(string a, string b)
    {
        var i = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        return $"{a[Math.Max(0, i - 200)..Math.Min(a.Length, i + 200)]}\n<>\n{b[Math.Max(0, i - 200)..Math.Min(b.Length, i + 200)]}";
    }

    // ---------------------------------------------------------------- how accounts end

    private static void TestEndings(SimulationRunner runner, string dir)
    {
        var r = runner.Run(Setup(dir, "ArmyEndings", """
            switch (bot.Player.Username)
            {
                case "Bbtwo": Thread.Sleep(500); throw new InvalidOperationException("two fails");
                case "Cc3": while (true) Thread.Sleep(1000);
                case "Ddfour": Thread.Sleep(700); bot.Stop(false); Thread.Sleep(1000); break;
                case "Eefive": while (!bot.ShouldExit) { Thread.Sleep(1000); Grow(bot); } break;
            }
            Thread.Sleep(600_000);

            """, Named("Bbtwo", "Cc3", "Ddfour", "Eefive"), s => s.Limits.MaxVirtualMinutes = 12, members: """
                private static void Grow(IScriptInterface bot) { if (bot.Map.Name != "armyb") bot.Map.Join("armyb"); bot.Drops.Add("Army Shard"); bot.Drops.Start(); bot.Kill.Monster("Army Slime"); }
                """));
        var all = All(r);
        Assert(string.Join(' ', all.Select(a => a.Outcome)) == "Completed ScriptException Stalled StoppedByScript LimitReached", "Every account ends its own way:\n" + Logs(r));
        Assert(all[1].ExceptionText!.Contains("two fails") && all[1].VirtualDuration == TimeSpan.FromMilliseconds(500), "The failure is the account's own");
        Assert(all[2].VirtualDuration >= TimeSpan.FromMinutes(5) && all[2].VirtualDuration < TimeSpan.FromMinutes(6), $"The watchdog counts per account ({all[2].VirtualDuration})");
        Assert(all[4].VirtualDuration >= TimeSpan.FromMinutes(12) && all[4].Kills > 50, $"The others go on to the end of the run ({all[4].VirtualDuration}, {all[4].Kills} kills)");
        var text = r.ToMarkdown();
        Assert(text.Contains("| 2 | Bbtwo |") && text.Contains("- **Exception:** `System.InvalidOperationException: two fails`"), text);
        Assert(text.Contains("**Failed:** account 2 (ScriptException), account 3 (Stalled).") && r.ExitCode == 2 && all[2].ExitCode == 3 && all[4].ExitCode == 0, $"The first failed account decides the exit code ({r.ExitCode})");
        Console.WriteLine($"   OK: exception, stall, stop, limit side by side; main account {r.Outcome}, exit code {r.ExitCode}");

        var bad = runner.Run(Setup(dir, "ArmyBad", "bot.Log(\"x\");", Named("Aaone")));
        Assert(bad.Outcome == SimulationOutcome.ScriptException && bad.ExceptionText!.Contains("Aaone") && bad.ScriptLogs.Count == 0, Log(bad));
    }

    // A pool thread is outside the turn order. It waits on while a task has a turn of more than 2 s of real time: the clock stands still, but the script is not stuck.
    private static void TestLongTurn(SimulationRunner runner, string dir)
    {
        var r = runner.Run(Setup(dir, "LongTurn", """
            var real = new ManualResetEventSlim(false); // its waits take real time
            var waiting = new ManualResetEventSlim(false);
            double woke = -1;
            ThreadPool.QueueUserWorkItem(_ => { waiting.Set(); Thread.Sleep(1000); woke = (DateTime.Now - Start).TotalMilliseconds; });
            waiting.Wait(5000);
            real.Wait(200);
            _ = Task.Run(() => { for (int i = 0; i < 16; i++) { real.Wait(200); _ = bot.Player.Gold; } });
            Thread.Sleep(5000);
            real.Wait(500);
            bot.Log($"late={woke >= 1000}");
            """, null));
        Assert(r.Outcome == SimulationOutcome.Completed && Said(r, "late") == "True" && r.CutByRealTime == null && r.Warnings.Count == 0, Log(r) + r.CutByRealTime);
        Console.WriteLine("   OK: a pool thread waits through a long turn of a task");
    }

    // A task that blocks on something outside the simulator leaves the turn order after 2 s, as in a run of one account; the others are not harmed.
    private static void TestBlocked(SimulationRunner runner, string dir)
    {
        var r = runner.Run(Setup(dir, "ArmyBlocked", """
            var flow = Task.Run(() => { for (int i = 0; i < 20; i++) { Thread.Sleep(100); Count++; } });
            if (bot.Player.Username == "Bbtwo") { var never = new ManualResetEventSlim(false); _ = Task.Run(() => never.Wait(2600)); }
            Thread.Sleep(5000);
            bot.Log($"count={Count}");
            """, Named("Bbtwo", "Cc3")));
        Assert(All(r).All(a => a.Outcome == SimulationOutcome.Completed && Said(a, "count") == "20"), Logs(r));
        Assert(r.AccountsCutByRealTime is [{ Account: 2 }] && r.CutByRealTime!.StartsWith("account 2: ") && r.ToMarkdown().Contains("**This run may not repeat**"), $"Only account 2 left the turn order: {r.CutByRealTime}");
        Assert(r.Warnings.Count == 0 && r.Accounts![1].Report.Warnings.Count == 0 && r.Accounts[0].Report.Warnings.Any(w => w.Text.Contains("turn order")), "Only account 2 is warned:\n" + Logs(r));
        Console.WriteLine("   OK: a blocked task is detached and reported for its account only");
    }

    private static void TestStartDelay(SimulationRunner runner, string dir)
    {
        var r = runner.Run(Setup(dir, "ArmyDelay", """
            bot.Log($"start={(DateTime.Now - Start).TotalMilliseconds}");
            Thread.Sleep(2000);
            """, [new() { Name = "Bbtwo", StartDelaySeconds = 61.5 }, new() { Name = "Cc3", StartDelaySeconds = 1 }, new() { Name = "Ddfour", StartDelaySeconds = 1800 }]));
        var all = All(r);
        Assert(Said(all[0], "start") == "0" && Said(all[1], "start") == "61500" && Said(all[2], "start") == "1000", Logs(r));
        Assert(all.Take(3).All(a => a.Outcome == SimulationOutcome.Completed && a.VirtualDuration == TimeSpan.FromSeconds(2) && a.Time.TotalMs == 2000), "An account's time runs from its own start");
        Assert(all[3].Outcome == SimulationOutcome.LimitReached && all[3].ScriptLogs.Count == 0 && all[3].StopReason!.Contains("before this account starts"), Log(all[3]));
        Assert(r.ToMarkdown().Contains("| 00:00:02.000 (from 00:01:01.500) |"), r.ToMarkdown());
        Console.WriteLine("   OK: delayed starts, one after the end of the run");
    }

    private static void TestSession(SimulationRunner runner, string dir)
    {
        using var session = runner.Start(Setup(dir, "ArmySession", "while (true) { Thread.Sleep(1000); Count++; }", Named("Bbtwo", "Cc3"), s => s.Limits = new LimitsSetup { MaxVirtualMinutes = 0, MaxNoProgressMinutes = 0 }));
        var watch = Stopwatch.StartNew();
        while (session.GetLiveSnapshot().VirtualTime < TimeSpan.FromMinutes(1) && watch.ElapsedMilliseconds < 30_000)
            Thread.Sleep(20);
        session.Pause();
        Thread.Sleep(200);
        var paused = session.GetLiveSnapshot().VirtualTime;
        Thread.Sleep(300);
        Assert(session.IsPaused && session.GetLiveSnapshot().VirtualTime == paused, "A pause holds all accounts");
        session.Resume();
        Thread.Sleep(200);
        Assert(session.GetLiveSnapshot().VirtualTime > paused, "and they go on after it");
        watch.Restart();
        session.Stop("enough");
        Assert(session.Completion.Wait(10_000), "A stop ends every account");
        var r = session.Completion.Result;
        Assert(All(r).All(a => a.Outcome == SimulationOutcome.LimitReached && a.StopReason == "enough" && a.CutByRealTime == null), Logs(r));
        Console.WriteLine($"   OK: pause, resume and stop for all accounts ({watch.ElapsedMilliseconds} ms to stop)");
    }

    // ---------------------------------------------------------------- the same in every process

    private const string SameText = "same.txt";

    private static string Fingerprint(SimulationRunner runner, string dir)
    {
        var file = Path.Combine(dir, "same.jsonl");
        var r = runner.Run(Setup(dir, "ArmySame", FarmBody, FarmAccounts(), Farm, file));
        var text = Regex.Replace(r.ToMarkdown().Replace(Path.GetFullPath(dir), "<dir>"), @"- \*\*(Compile|Real) Time:\*\*.*", "") + string.Concat(All(r).Select(Result)).Replace(JsonEncodedText.Encode(Path.GetFullPath(dir)).ToString(), "<dir>");
        // Kept next to the timeline, so that a run that differs can be compared line by line.
        File.WriteAllText(Path.Combine(dir, SameText), text.ReplaceLineEndings("\n") + "\n" + File.ReadAllText(file));
        return $"FINGERPRINT {Convert.ToHexString(SHA256.HashData([.. Encoding.UTF8.GetBytes(text), .. File.ReadAllBytes(file), .. RoomTests.SameEverywhere(runner, dir), .. MeetingTests.SameEverywhere(runner, dir)]))[..16]}";
    }

    public static int RunChild(SkuaInstallation installation, string work)
    {
        Directory.CreateDirectory(work);
        Console.WriteLine(Fingerprint(new SimulationRunner(installation), work));
        return 0;
    }

    private static void TestProcesses(SimulationRunner runner, string dir)
    {
        string Text(string folder) => File.ReadAllText(Path.Combine(folder, SameText));
        // On a PC with another language too: the report once took the culture an earlier script had left in the process (Core test 116).
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        var own = Fingerprint(runner, dir);
        var first = Text(dir);
        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        Assert(own == Fingerprint(runner, dir), "The same run twice in one process: " + FirstDifference(first, Text(dir)));
        CultureInfo.CurrentCulture = culture;
        foreach (var child in new[] { Path.Combine(dir, "p1"), Path.Combine(dir, "p2") })
        {
            var print = RunChildProcess(child);
            Assert(print == own, $"The report and the timeline of an army must be the same in every process: {own}, {print}: {FirstDifference(first, Text(child))}");
        }
        Console.WriteLine($"   OK: 5 accounts, same report and timeline in 3 processes ({own})");
    }

    private static string RunChildProcess(string work)
    {
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
        var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(ArmyTests).Assembly.Location);
        psi.ArgumentList.Add(ChildArg);
        psi.ArgumentList.Add(work);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new Exception("Army child process timed out.");
        }
        var line = stdout.Result.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
        Assert(process.ExitCode == 0 && line != null, $"Army child failed (exit {process.ExitCode}): {stdout.Result}\n{stderr.Result}");
        return line!;
    }
}
