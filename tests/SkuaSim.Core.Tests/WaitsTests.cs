using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 117. Skua's own waits (sleeps, polls, retries, action locks) in virtual ms and the ping outside the fight (Api/ApiBase.Waits.cs,
/// World/SimWorld.Requests.cs, World/SimWorld.SkuaLoops.cs). Every expected number is worked out from Skua.Core 2.1.6: ActionDelay 800,
/// polls of 100 ms (50 for quests and the bank), JoinMapTries 3. <c>SKUASIM_CORE_ONLY=waits</c> runs it.
/// </summary>
internal static class WaitsTests
{
    public const string ChildArg = "--waits-fingerprint";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("117. Testing Skua's own waits and the ping outside the fight...");
        var dir = Path.Combine(tempDir, "waits");
        Directory.CreateDirectory(dir);
        var runner = new SimulationRunner(installation);
        TestCalls(runner, dir);
        TestJoins(runner, dir);
        TestLoops(runner, dir);
        TestHandlersAndLimits(runner, dir);
        TestCrossProcess(dir);
    }

    // ---------------------------------------------------------------- fixture

    private const string GameData = """
        {
          "SchemaVersion": 12,
          "Shops": {
            "9301": { "ID": 9301, "Name": "Wait Shop", "Items": [
              { "ShopItemID": 1, "ID": 991001, "Name": "Wait Gem", "Category": "Item", "Cost": 1, "Coins": false, "MaxStack": 100 },
              { "ShopItemID": 2, "ID": 991002, "Name": "Wait Crown", "Category": "Item", "Cost": 900000, "Coins": false, "MaxStack": 1 } ] },
            "9302": { "ID": 9302, "Name": "Other Shop", "Items": [
              { "ShopItemID": 1, "ID": 991003, "Name": "Wait Orb", "Category": "Item", "Cost": 1, "Coins": false, "MaxStack": 100 } ] } }
        }
        """;

    private const string Quests = """
        [ { "ID": 991701, "Name": "Zz Free Errand", "Requirements": [], "Rewards": [], "AcceptRequirements": [] },
          { "ID": 991702, "Name": "Zz Gem Errand", "Requirements": [ { "ItemID": 991012, "sName": "Wait Missing", "iQty": 1, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] },
          { "ID": 991703, "Name": "Zz Stack Errand", "Requirements": [ { "ItemID": 991011, "sName": "Wait Stack", "iQty": 2, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] },
          { "ID": 991704, "Name": "Zz Item Errand", "Requirements": [ { "ItemID": 991012, "sName": "Wait Missing", "iQty": 1, "bTemp": false }, { "ItemID": 991040, "sName": "Wait Temp", "iQty": 1, "bTemp": true } ],
            "Rewards": [ { "ItemID": 991041, "sName": "Wait Prize", "iQty": 1, "bTemp": false } ], "AcceptRequirements": [ { "ItemID": 991042, "sName": "Wait Badge", "iQty": 1, "bTemp": false } ] },
          { "ID": 991705, "Name": "Zz Shard Errand", "Requirements": [ { "ItemID": 991010, "sName": "Wait Shard", "iStk": 100, "iQty": 50, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] } ]
        """;

    private static SimulationReport Go(SimulationRunner runner, string dir, string name, string body, int? ping, Action<Scenario>? change = null, string? trace = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using System;
            using System.Linq;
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
        var gameData = Path.Combine(dir, "gamedata_waits.json");
        var quests = Path.Combine(dir, "QuestData_waits.json");
        File.WriteAllText(gameData, GameData);
        File.WriteAllText(quests, Quests);
        ItemSetup Item(string item, int id, int quantity = 1, string category = "Item") => new() { Name = item, Id = id, Quantity = quantity, MaxStack = 1000, Category = category };
        var scenario = new Scenario
        {
            Name = "Waits",
            Player = new PlayerSetup { Level = 100, Class = "Zz Wait Class", ClassRank = 10, DamagePerSecond = 1000, Invulnerable = true, Gold = 1000, IsMember = false },
            Location = new LocationSetup { Map = "waita", Cell = "Enter", Pad = "Spawn" },
            Inventory = [Item("Wait Helm", 991020, 1, "Helm"), Item("Wait Cape", 991021, 1, "Cape"), Item("Wait Stack", 991011, 7), Item("Wait Coin", 991022)],
            House = [Item("Wait Shard", 991010)], // gives the drop of the same name its ID
            Bank = [Item("Wait Relic", 991030), Item("Wait Bone", 991031)],
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["waita"] = new MapSetup { Cells = ["Enter", "r2"], MapItems = new() { ["77"] = "Wait Leaf" } },
                ["waitb"] = new MapSetup
                {
                    Cells = ["Enter", "r2"],
                    Monsters = [new() { Name = "Wait Slime", Cell = "Enter", MaxHP = 1, Level = 1, Drops = new() { ["Wait Shard"] = 1.0 } }, new() { Name = "Wait Wall", Cell = "r2", MaxHP = 50_000_000, Level = 1 }]
                },
                ["waitvip"] = new MapSetup { Cells = ["Enter"] }
            },
            World = new WorldSetup { MemberOnlyMaps = ["waitvip"], PingMs = ping, SynthesizeDrops = false, MonsterRespawnSeconds = 5 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60 }
        };
        change?.Invoke(scenario);
        var report = runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 7, GameDataPath = gameData, QuestDataPath = quests, TraceOutputPath = trace });
        Assert(report.Outcome == SimulationOutcome.Completed, $"{name}: {report.Outcome} {report.ExceptionText ?? report.StopReason}\n{Log(report)}");
        return report;
    }

    private static string Log(SimulationReport report) => string.Join("\n", report.ScriptLogs.Select(l => l.Text));

    private static string Value(SimulationReport report, string what) =>
        report.ScriptLogs.Select(l => Regex.Match(l.Text, $@"(?:^|\s){Regex.Escape(what)}=(\S*)")).FirstOrDefault(m => m.Success)?.Groups[1].Value
        ?? throw new Exception($"'{what}' was not logged:\n{Log(report)}");

    // ---------------------------------------------------------------- calls

    private const string Calls = """
        bot.Drops.Add("Nothing");
        Time("cell", () => bot.Map.Jump("r2", "Left"));
        Time("ownCell", () => bot.Map.Jump("r2", "Left"));

        Time("questLoad", () => bot.Quests.EnsureLoad(991701));
        Time("questLoaded", () => bot.Quests.EnsureLoad(991701));
        Time("accept", () => bot.Quests.EnsureAccept(991701));
        Time("turnIn", () => bot.Quests.EnsureComplete(991701));
        bot.Log("turnedIn=" + !bot.Quests.IsInProgress(991701));
        Time("acceptUnloaded", () => bot.Quests.Accept(991702));
        bot.Options.QuestAcceptAndCompleteTries = 3;
        Time("turnInMissing", () => bot.Quests.EnsureComplete(991702));
        bot.Quests.EnsureLoad(991703);
        Time("acceptList", () => bot.Quests.EnsureAccept(991701, 991703));

        Time("shop", () => bot.Shops.Load(9301));
        Time("shopAgain", () => bot.Shops.Load(9301));
        Time("buyRefused", () => bot.Shops.BuyItem("Wait Crown"));
        bot.Sleep(5000);
        Time("buy", () => bot.Shops.BuyItem("Wait Gem"));
        Time("buyAgain", () => bot.Shops.BuyItem("Wait Gem"));
        bot.Log("gems=" + bot.Inventory.GetQuantity("Wait Gem"));
        Time("sell", () => bot.Shops.SellItem("Wait Gem", 1));
        Time("noSecondAnswer", () => bot.Wait.ForItemSell());
        bot.Sleep(5000);
        Time("otherShop", () => bot.Shops.Load(9302));
        Time("shopLocked", () => bot.Shops.Load(9301));
        bot.Sleep(5000);
        Time("loadAndBuyByName", () => bot.Shops.EnsureLoadAndBuyItem(9302, "Wait Orb"));
        bot.Log("orbs=" + bot.Inventory.GetQuantity("Wait Orb"));

        Time("mapItem", () => bot.Map.GetMapItem(77));
        Time("mapItemAgain", () => bot.Map.GetMapItem(77));
        bot.Sleep(1000);
        bot.Log("leaves=" + (bot.Inventory.GetQuantity("Wait Leaf") + bot.TempInv.GetQuantity("Wait Leaf")));

        Time("equip", () => bot.Inventory.EquipItem("Wait Helm"));
        Time("equipNext", () => bot.Inventory.EquipItem("Wait Cape"));
        bot.Log("worn=" + bot.Inventory.IsEquipped("Wait Helm") + bot.Inventory.IsEquipped("Wait Cape"));

        Time("bank", () => bot.Bank.Load());
        Time("bankOpen", () => bot.Bank.Load());
        Time("bankWait", () => bot.Wait.ForBankLoad());
        Time("unbank", () => bot.Bank.ToInventory("Wait Relic"));
        Time("tobank", () => bot.Inventory.ToBank("Wait Coin"));
        Time("swap", () => bot.Bank.Swap("Wait Relic", "Wait Bone"));
        bot.Log("bag=" + bot.Inventory.Contains("Wait Bone") + bot.Inventory.Contains("Wait Relic") + bot.Inventory.Contains("Wait Coin"));
        """;

    private static void TestCalls(SimulationRunner runner, string dir)
    {
        SimulationReport none = Go(runner, dir, "WaitCallsNone", Calls, null), slow = Go(runner, dir, "WaitCallsSlow", Calls, 300);
        foreach (var (what, without, with, why) in new[]
        {
            ("cell", 800, 800, "ActionDelay after a jump the client makes itself"),
            ("ownCell", 800, 800, "the same in the own cell"),
            ("questLoad", 1000, 1000, "EnsureLoad looks again after 1 s"),
            ("questLoaded", 0, 0, "a loaded quest"),
            ("accept", 0, 0, "the client marks it itself"),
            ("turnIn", 0, 300, "one round trip, polls of 50 ms"),
            ("acceptUnloaded", 700, 700, "14 polls of 50 ms"),
            ("turnInMissing", 3900, 3900, "3 tries x (10 polls of 50 ms + ActionDelay)"),
            ("acceptList", 1600, 1600, "ActionDelay after each quest"),
            ("shop", 0, 300, "one round trip"),
            ("shopAgain", 3000, 2700, "the client's shop lock, although the shop is loaded"),
            ("buyRefused", 0, 0, "nothing is sent"),
            ("buy", 0, 300, "one round trip"),
            ("buyAgain", 1000, 1000, "the client's lock of 1 s since the last request, then the answer"),
            ("sell", 0, 300, "one round trip"),
            ("noSecondAnswer", 1000, 1000, "one answer lets one wait through"),
            ("otherShop", 0, 300, "one round trip"),
            ("shopLocked", 3000, 3000, "the lock of 3 s since the last request, then the answer"),
            ("loadAndBuyByName", 4000, 4000, "both locks in full"),
            ("mapItem", 800, 800, "ActionDelay before the request, no wait after it"),
            ("mapItemAgain", 1800, 1800, "the lock of 1 s and ActionDelay"),
            ("equip", 0, 300, "one round trip"),
            ("equipNext", 1500, 1500, "the lock of 1.5 s since the last request, then the answer"),
            ("bank", 0, 300, "one round trip"),
            ("bankOpen", 0, 0, "nothing while the bank is open"),
            ("bankWait", 2000, 2000, "the answer was used up by Load"),
            ("unbank", 0, 300, "one round trip"),
            ("tobank", 0, 300, "one round trip"),
            ("swap", 0, 300, "one round trip")
        })
        {
            var expected = with;
            Assert(Value(none, what) == without.ToString() && Value(slow, what) == expected.ToString(),
                $"{what} ({why}): expected {without} ms without a ping and {expected} at 300, got {Value(none, what)} and {Value(slow, what)}");
        }
        foreach (var run in new[] { none, slow })
            Assert(Value(run, "turnedIn") == "True" && Value(run, "gems") == "2" && Value(run, "orbs") == "1" && Value(run, "leaves") == "2" && Value(run, "worn") == "TrueTrue" && Value(run, "bag") == "TrueFalseFalse",
                "The requests must still do their work:\n" + Log(run));

        var zero = Go(runner, dir, "WaitCallsZero", Calls, 0);
        Assert(Log(zero) == Log(none), "Outside the fight a ping of 0 is the same as none:\n" + Log(zero));
        var quick = Go(runner, dir, "WaitCallsQuick", "bot.Options.ActionDelay = 100; Time(\"cell\", () => bot.Map.Jump(\"r2\", \"Left\"));", null);
        Assert(Value(quick, "cell") == "100", "ActionDelay is read from the script's option: " + Value(quick, "cell"));
        Console.WriteLine("   OK: 29 calls in ms without a ping, at 0 and at 300 ms");
    }

    // ---------------------------------------------------------------- joins

    private static void TestJoins(SimulationRunner runner, string dir)
    {
        const string body = """
            Time("join", () => bot.Map.Join("waitb"));
            bot.Log($"map={bot.Map.Name}/{bot.Map.Loaded}");
            Time("same", () => bot.Map.Join("waitb"));
            Time("refused", () => bot.Map.Join("waitvip"));
            bot.Log($"stayed={bot.Map.Name}");
            Time("packet", () => bot.Map.JoinPacket("waita", "Enter", "Spawn"));
            bot.Log($"notYet={bot.Map.Loaded}");
            bot.Wait.ForMapLoad("waita");
            bot.Log($"loaded={bot.Map.Name}/{bot.Map.Loaded}");
            """;
        foreach (var ping in new int?[] { null, 300 })
        {
            var run = Go(runner, dir, "WaitJoins" + ping, body, ping);
            // 1,400 ms until the map is loaded (at 300 ms: 300 + 1,090, seen by the poll at 1,400), then ActionDelay after the jump and after the attempt.
            Assert(Value(run, "join") == "3000" && Value(run, "map") == "waitb/True" && Value(run, "same") == "0", $"A join at ping {ping}:\n{Log(run)}");
            Assert(Value(run, "refused") == "7200" && Value(run, "stayed") == "waitb", $"A refused join: 2 attempts of 20 polls and 2 x ActionDelay at ping {ping}:\n{Log(run)}");
            Assert(Value(run, "packet") == "0" && Value(run, "loaded") == "waita/True", $"A join packet waits for nothing:\n{Log(run)}");
            var retried = Go(runner, dir, "WaitJoinRetry" + ping, body, ping, s => s.Faults = [new() { Kind = "joinFail", Nth = [1] }]);
            Assert(Value(retried, "join") == "6600" && Value(retried, "map") == "waitb/True", $"A join refused once comes through on the second attempt at ping {ping}:\n{Log(retried)}");
        }
        // Ping above the measured one: it adds to the join (900 + 1,090 = 1,990 ms, seen at 2,000).
        Assert(Value(Go(runner, dir, "WaitJoinFar", body, 900), "join") == "3600", "A ping of 900 ms makes the join longer");
        // A map that never seems to load ends the wait after its 20 polls.
        var stuck = Go(runner, dir, "WaitJoinStuck", "Time(\"join\", () => bot.Map.Join(\"waitb\")); bot.Log($\"loaded={bot.Map.Loaded}\");", null, s => s.World.JoinDelayMs = 60_000);
        Assert(Value(stuck, "join") == "3600" && Value(stuck, "loaded") == "False", "A map that loads for a minute: " + Log(stuck));
        Console.WriteLine("   OK: join 3.0 s, refused 7.2 s, refused once 6.6 s; packet without a wait; a slow map ends the wait");
    }

    // ---------------------------------------------------------------- kill, hunt, drops, registered quests

    private static void TestLoops(SimulationRunner runner, string dir)
    {
        const string fight = """
            bot.Map.Join("waitb");
            Time("kill", () => bot.Kill.Monster("Wait Slime"));
            Time("nothingAlive", () => bot.Kill.Monster("Wait Slime"));
            Time("nobody", () => bot.Kill.Monster("Wait Wall"));
            bot.Sleep(6000);
            Time("idleExit", () => bot.Combat.Exit());
            bot.Drops.Pickup("Wait Shard");
            bot.Log("shardAtOnce=" + bot.Inventory.GetQuantity("Wait Shard"));
            bot.Wait.ForPickup("Wait Shard");
            bot.Log("shardThen=" + bot.Inventory.GetQuantity("Wait Shard"));
            Time("hunt", () => bot.Hunt.ForItem("Wait Slime", "Wait Shard", 2, false));
            bot.Log("shards=" + bot.Inventory.GetQuantity("Wait Shard"));
            bot.Map.Jump("r2", "Left");
            bot.Combat.Attack("Wait Wall");
            bot.Sleep(200);
            Time("exit", () => bot.Combat.Exit());
            bot.Log("combat=" + bot.Player.InCombat);
            """;
        foreach (var ping in new int?[] { null, 300 })
        {
            var run = Go(runner, dir, "WaitFight" + ping, fight, ping);
            Assert(Value(run, "kill") == "800" && Value(run, "nothingAlive") == "800" && Value(run, "nobody") == "1000" && Value(run, "idleExit") == "0" && Value(run, "exit") == "1900" && Value(run, "combat") == "False",
                $"Kill waits ActionDelay, on a corpse too, and 1 s for a monster that is not in the cell; Exit jumps twice with 300 ms between:\n{Log(run)}");
            Assert(Value(run, "shardAtOnce") == (ping == null ? "1" : "0") && Value(run, "shardThen") == "1" && Value(run, "shards") == "2", $"Pickups at ping {ping}:\n{Log(run)}");
            // The slime dies in the first ActionDelay; Kill.Monster then attacks its corpse and waits ActionDelay again, as in Skua.
            Assert(Value(run, "hunt") == "1600", $"A hunt at ping {ping}:\n{Log(run)}");
        }

        const string quests = """
            var start = DateTime.Now;
            bot.Events.QuestTurnedIn += id => bot.Log($"in{id}@{(long)(DateTime.Now - start).TotalMilliseconds}");
            bot.Quests.EnsureLoad(991701);
            bot.Quests.EnsureLoad(991703);
            start = DateTime.Now;
            bot.Quests.RegisterQuests(991701);
            bot.Sleep(10000);
            bot.Quests.UnregisterAllQuests();
            bot.Sleep(5000);
            bot.Quests.RegisterQuests(991703);
            bot.Sleep(5000);
            bot.Quests.UnregisterAllQuests();
            bot.Log("stack=" + bot.Inventory.GetQuantity("Wait Stack"));
            """;
        string Times(int? ping)
        {
            var run = Go(runner, dir, "WaitQuests" + ping, quests, ping);
            Assert(Value(run, "stack") == "1", "7 held, 2 needed: 3 turn-ins in one request:\n" + Log(run));
            return string.Join(" ", run.ScriptLogs.Select(l => Regex.Match(l.Text, @"in(\d+@\d+)")).Where(m => m.Success).Select(m => m.Groups[1].Value));
        }
        // The first turn-in 800 ms after the accept; then 800, accept, 800 and RegisterCompleteInterval (2,000): one every 3.6 s, plus the ping.
        var (plain, late) = (Times(null), Times(300));
        Assert(plain == "991701@800 991701@4400 991701@8000 991703@15800", "Registered quests without a ping: " + plain);
        Assert(late == "991701@1100 991701@5000 991701@8900 991703@16100", "Registered quests at 300 ms: " + late);

        // Registering starts the pickup and lists reward, requirement and accept requirement, never a temporary item; unregistering undoes neither.
        const string pickup = """
            string List() => string.Join(",", bot.Drops.ToPickupIDs.OrderBy(i => i));
            bot.Quests.RegisterQuests(Array.Empty<int>());
            bot.Log("empty=" + bot.Drops.Enabled);
            bot.Quests.RegisterQuests((991704, 991041));
            bot.Log($"started={bot.Drops.Enabled}/{List()}");
            bot.Sleep(900);
            bot.Log("loading=" + List());
            bot.Sleep(200);
            bot.Log("loaded=" + List());
            bot.Quests.UnregisterAllQuests();
            bot.Log($"after={bot.Drops.Enabled}/{List()}");
            bot.Quests.RegisterQuests(991705, 991702);
            bot.Quests.UnregisterAllQuests();
            bot.Sleep(3000);
            bot.Log("cancelled=" + List());
            bot.Map.Join("waitb");
            bot.Quests.RegisterQuests(991705);
            bot.Combat.Attack("Wait Slime");
            bot.Sleep(4000);
            bot.Log($"picked={bot.Inventory.GetQuantity("Wait Shard")} left={string.Join(",", bot.Drops.CurrentDrops)}");
            """;
        foreach (var ping in new int?[] { null, 300 })
        {
            var run = Go(runner, dir, "WaitPickup" + ping, pickup, ping, s => s.Maps["waitb"].Monsters[0].Drops["Zz Junk"] = 1.0);
            Assert(Value(run, "empty") == "False" && Value(run, "started") == "True/991041" && Value(run, "loading") == "991041" && Value(run, "loaded") == "991012,991041,991042",
                "Reward at once, the rest when the quest is loaded after 1 s, without the temporary item:\n" + Log(run));
            Assert(Value(run, "after") == "True/991012,991041,991042" && Value(run, "cancelled") == "991012,991041,991042", "Unregistering keeps the list and the pickup, and ends an open load:\n" + Log(run));
            Assert(Value(run, "picked") == "1" && Value(run, "left") == "Zz", $"Only the quest's item is picked up at ping {ping}:\n{Log(run)}");
        }

        // A drop the server refuses (kept in the bank) is asked for once, not every second.
        var refusals = Go(runner, dir, "WaitRefused", "bot.Map.Join(\"waitb\"); bot.Quests.RegisterQuests(991705); bot.Combat.Attack(\"Wait Slime\"); bot.Sleep(15000);", null,
            s => s.Bank.Add(new() { Name = "Wait Shard", Id = 991010, Quantity = 1, Category = "Item" })).ServerMessages.Values.Sum();
        Assert(refusals == 1, $"One refusal for a drop in the bank, got {refusals}");

        const string drops = """
            bot.Map.Join("waitb");
            bot.Drops.Add("Wait Shard");
            var start = DateTime.Now;
            bot.Events.ItemDropped += (item, toBag, now) => { if (item.Name == "Wait Shard" && !toBag) start = DateTime.Now; };
            bot.Drops.Start();
            bot.Combat.Attack("Wait Slime");
            while (bot.Inventory.GetQuantity("Wait Shard") == 0) bot.Sleep(10);
            bot.Log("loop=" + (long)(DateTime.Now - start).TotalMilliseconds);
            """;
        int pickedUp = int.Parse(Value(Go(runner, dir, "WaitDrops", drops, null), "loop")), pickedUpLate = int.Parse(Value(Go(runner, dir, "WaitDropsSlow", drops, 300), "loop"));
        Assert(pickedUp is > 0 and <= 1000 && pickedUpLate is > 300 and <= 1300, $"The drop loop's 1 s timer, and the answer a ping later: {pickedUp} and {pickedUpLate} ms");
        Console.WriteLine($"   OK: kill 0.8 s, hunt 1.6 s, exit 1.9 s; registered quests at {plain} ms (300 ms ping: {late})");
    }

    // ---------------------------------------------------------------- handlers, logout

    private static void TestHandlersAndLimits(SimulationRunner runner, string dir)
    {
        // ScriptInterface.OnLogout: ReloginTryDelay (800 ms by default and at least), 10 s with SafeRelogin.
        const string relogin = """
            Time("relogin", () => { bot.Servers.Logout(); while (!bot.Player.LoggedIn) bot.Sleep(100); });
            bot.Options.SafeRelogin = true;
            Time("safe", () => { bot.Servers.Logout(); while (!bot.Player.LoggedIn) bot.Sleep(100); });
            """;
        var again = Go(runner, dir, "WaitRelogin", relogin, null);
        Assert(Value(again, "relogin") == "800" && Value(again, "safe") == "10000", "Relogin delays:\n" + Log(again));

        const string body = """
            bot.Events.MapChanged += map => Time("inHandler" + map, () =>
            {
                bot.Map.Jump("r2", "Left");
                bot.Quests.EnsureLoad(991701);
                bot.Quests.EnsureAccept(991701);
                bot.Quests.EnsureComplete(991701);
                bot.Shops.Load(9301);
                bot.Bank.Load();
                bot.Inventory.EquipItem("Wait Helm");
            });
            bot.Map.Join("waitb");
            bot.Sleep(1000);
            bot.Log($"done={bot.Quests.IsInProgress(991701)}/{bot.Shops.ID}/{bot.Inventory.IsEquipped("Wait Helm")}");
            bot.Options.AutoRelogin = false;
            bot.Shops.BuyItem("Wait Gem");
            bot.Flash.CallGameFunction("world.sendBuyItemRequestWithQuantity", new { ItemID = 991001, ShopItemID = 1, iQty = 5 });
            bot.Servers.Logout();
            Time("loggedOutJoin", () => bot.Map.Join("waita"));
            bot.Sleep(2000);
            bot.Log("gems=" + bot.Inventory.GetQuantity("Wait Gem"));
            """;
        var run = Go(runner, dir, "WaitHandlers", body, 300);
        Assert(Value(run, "inHandlerwaitb") == "0" && Value(run, "done") == "False/9301/True", "Skua's waits in an event handler do not hold up the script:\n" + Log(run));
        Assert(Value(run, "loggedOutJoin") == "0" && Value(run, "gems") == "1", "A logout drops the answers on their way, and nothing waits for them:\n" + Log(run));
        Console.WriteLine("   OK: no wait inside an event handler; a logout drops open requests");
    }

    // ---------------------------------------------------------------- determinism across processes

    private static void TestCrossProcess(string dir)
    {
        var work = Path.Combine(dir, "fp");
        Directory.CreateDirectory(work);
        var first = RunChildProcess(work);
        var second = RunChildProcess(work);
        Assert(first == second, $"Cross-process results differ:\n  {first}\n  {second}");
        Console.WriteLine($"   OK: identical in 2 processes ({first})");
    }

    private static string RunChildProcess(string work)
    {
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
        var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(WaitsTests).Assembly.Location);
        psi.ArgumentList.Add(ChildArg);
        psi.ArgumentList.Add(work);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new Exception("Waits child process timed out.");
        }
        var line = stdout.Result.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
        Assert(process.ExitCode == 0 && line != null, $"Waits child failed (exit {process.ExitCode}): {stdout.Result}\n{stderr.Result}");
        return line!;
    }

    public static int RunChild(SkuaInstallation installation, string work)
    {
        const string body = """
            bot.Quests.RegisterQuests(991701, 991702, 991703);
            bot.Drops.Add("Wait Shard");
            bot.Drops.Start();
            bot.Map.Join("waitb");
            bot.Hunt.ForItem("Wait Slime", "Wait Shard", 3, false);
            bot.Shops.EnsureLoadAndBuyItem(9302, "Wait Orb");
            bot.Kill.ForItem("Wait Slime", "Wait Shard", 5, false);
            bot.Quests.UnregisterAllQuests();
            """;
        var text = new StringBuilder();
        foreach (var ping in new int?[] { null, 130 })
        {
            var trace = Path.Combine(work, "trace.jsonl");
            var report = Go(new SimulationRunner(installation), work, "WaitTwin", body, ping, s => s.World.MonsterRespawnSeconds = 2, trace);
            // The thread label is the managed thread ID, which the OS hands out: not part of the result.
            text.AppendJoin('\n', File.ReadAllLines(trace).Select(l => Regex.Replace(l, "\"thread\":\"[^\"]*\",", ""))).Append(report.EndScenario!.ToJson()).Append(report.VirtualDuration.TotalMilliseconds);
        }
        Console.WriteLine($"FINGERPRINT {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16]}");
        return 0;
    }
}
