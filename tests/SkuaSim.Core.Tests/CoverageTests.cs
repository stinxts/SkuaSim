using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.Coverage;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 122. What is known of the game (Data/GameRecords.cs), what a script uses of it (Coverage/ScriptCoverage.cs), what a result rests on
/// (Runtime/Confidence.cs), and how all scripts end (Coverage/ScriptSuite.cs). <c>SKUASIM_CORE_ONLY=coverage</c> runs it.
/// </summary>
internal static class CoverageTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("122. Testing coverage, confidence and the script suite...");
        var dir = Path.Combine(tempDir, "coverage");
        Directory.CreateDirectory(Path.Combine(dir, "scripts", "Sub"));
        WriteFixture(dir);
        var runner = new SimulationRunner(installation);
        TestRecords(dir);
        TestScriptUses(installation, dir);
        TestCoverage(installation, dir);
        TestLedger();
        TestConfidence(runner, dir);
        TestUncapturedQuest(runner, dir);
        TestSuite(runner, dir);
    }

    // ---------------------------------------------------------------- fixture

    private static CapturedRespawnStats Respawn(int samples) => new() { Samples = samples, TotalMs = samples * 2000L, MinMs = 1900, MaxMs = 2100 };

    /// <summary>Map cova: Cov Known (all measured), Cov Weak (10 respawns, no attack interval), Cov Blank (only seen). Map covshared: only from another tester.</summary>
    private static GameDatabase Database(bool shared)
    {
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion, ContributorId = shared ? "tester" : null };
        var map = new CapturedMap { Name = shared ? "covshared" : "cova", Visits = 7 };
        map.Cells["r1"] = ["Left"];
        db.Maps[map.Name] = map;
        foreach (var (id, name) in shared ? [(4, "Cov Shared")] : new[] { (1, "Cov Known"), (2, "Cov Weak"), (3, "Cov Blank") })
        {
            map.Monsters[id] = new() { MapID = id, MonsterID = 990000 + id, Name = name, Cell = "r1", Level = 50, MaxHP = 2000 };
            db.Monsters[$"id:{990000 + id}"] = new() { Key = $"id:{990000 + id}", ID = 990000 + id, Name = name, Level = 50, MaxHP = 2000, WeaponDps = 10 };
        }
        if (shared)
            return db;
        var known = db.Monsters["id:990001"];
        known.SoloRespawn = Respawn(GameDataCatalog.MinSoloRespawns);
        known.KillCount = known.CreditedKills = 100;
        known.Drops[990010] = new() { ItemID = 990010, ItemName = "Cov Gem", DropEvents = 50, TrackedDropEvents = 50, CreditedDropEvents = 50, CreditedTrackedDropEvents = 50 };
        var weak = db.Monsters["id:990002"];
        weak.Respawn = Respawn(GameDataCatalog.MinSoloRespawns / 2);
        weak.KillCount = weak.CreditedKills = 10;
        weak.Combat = new() { AttacksObserved = 60, Hits = 60, TotalDamage = 600, MinDamage = 10, MaxDamage = 10 };
        weak.Drops[990011] = new() { ItemID = 990011, ItemName = "Cov Dust", DropEvents = 5, TrackedDropEvents = 5, CreditedDropEvents = 5, CreditedTrackedDropEvents = 5 };
        DropRates.Recompute(known);
        DropRates.Recompute(weak);
        db.Items[990010] = new() { ID = 990010, Name = "Cov Gem", Category = "Item" };
        db.Items[990011] = new() { ID = 990011, Name = "Cov Dust", Category = "Item" };
        db.Items[990030] = new() { ID = 990030, Name = "Cov Pollen", Temp = true, MaxStack = 2, Category = "Quest Item" };
        db.Quests[990203] = new() { ID = 990203, Name = "Cov Captured", Requirements = [new() { ItemID = 990030, ItemName = "Cov Pollen", Quantity = 2, Temp = false }, new() { ItemID = 990031, ItemName = "Cov Horn", Quantity = 1 }] };
        db.Shops[990100] = new() { ID = 990100, Name = "Cov Shop", Items = [new() { ShopItemID = 1, ID = 990012, Name = "Cov Hat", Category = "Helm" }] };
        return db;
    }

    private static void WriteFixture(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, GameDataContributions.FolderName));
        File.WriteAllText(Path.Combine(dir, "gamedata.json"), JsonConvert.SerializeObject(Database(shared: false)));
        File.WriteAllText(Path.Combine(dir, GameDataContributions.FolderName, "tester.json"), JsonConvert.SerializeObject(Database(shared: true)));
        File.WriteAllText(Path.Combine(dir, "QuestData.json"), """
            [ { "ID": 990200, "Name": "Cov Quest", "Requirements": [], "Rewards": [ { "ItemID": 990013, "sName": "Cov Reward", "iStk": 1, "iQty": 1, "bTemp": false } ], "AcceptRequirements": [] },
              { "ID": 990201, "Name": "Cov First", "Requirements": [ { "ItemID": 990021, "sName": "Cov Mark", "iStk": 2, "iQty": 2, "bTemp": "1" } ], "Rewards": [], "AcceptRequirements": [] },
              { "ID": 990202, "Name": "Cov Second", "Requirements": [
                { "ItemID": 990024, "sName": "Cov Fang", "iStk": 1, "iQty": 1, "bTemp": "1" }, { "ItemID": 990023, "sName": "Cov Key", "iStk": 1, "iQty": 1, "bTemp": "1" },
                { "ItemID": 990022, "sName": "Cov Mark", "iStk": 2, "iQty": 2, "bTemp": "1" } ], "Rewards": [], "AcceptRequirements": [] } ]
            """);
        File.WriteAllText(Path.Combine(dir, "scenario.json"), """
            {
              "Name": "Coverage", "Description": "a test",
              "Player": { "Username": "Zztester", "Level": 100, "Class": "Zz Cov Class", "DamagePerSecond": 1000, "Invulnerable": true },
              "Location": { "Map": "covhome" },
              "Maps": { "covhome": { "Cells": [ "Enter" ] }, "covfarm": { "Cells": [ "Enter" ], "Monsters": [ { "Name": "Cov Slime", "MaxHP": 1000, "Level": 10, "Count": 2, "Drops": { "Cov Shard": 1 } } ] } },
              "Limits": { "MaxVirtualMinutes": 20, "MaxNoProgressMinutes": 5 }
            }
            """);
        void Script(string name, string body, string more = "") => File.WriteAllText(Path.Combine(dir, "scripts", name + ".cs"), $$"""
            using System;
            using Skua.Core.Interfaces;

            public class {{Path.GetFileName(name)}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    {{body}}
                }
                {{more}}
            }
            """);
        const string Farm = """bot.Map.Join("covfarm"); while (!bot.ShouldExit && !bot.Inventory.Contains("Cov Shard", {0})) {{ bot.Kill.Monster("Cov Slime"); bot.Drops.Pickup("Cov Shard"); bot.Sleep(500); }}""";
        Script("Done", string.Format(Farm, 5));
        Script("Sub/Working", string.Format(Farm, 100_000));
        Script("Stopped", "bot.Log(\"[12:00:01] (Shop) no key\"); bot.Stop(); bot.Log(\"cleanup\");");
        Script("Idle", "while (!bot.ShouldExit) bot.Sleep(1000);");
        Script("Throws1", "throw new InvalidOperationException(\"no 'Sword' in slot 5\");");
        Script("Throws2", "throw new InvalidOperationException(\"no 'Shield' in slot 17\");");
        Script("Broken", "this does not compile");
        Script("Lost", """bot.Map.Join("covnever"); while (!bot.ShouldExit) bot.Sleep(1000);""");
        Script("Army", "WaitForArmy();", "void WaitForArmy() { }");
        Script("Sync", "EquipClassSync();", "void EquipClassSync() { }");
        Script("Field", "", "private readonly int _x = int.Parse(\"x\");");
        File.WriteAllText(Path.Combine(dir, "scripts", "Library.cs"), "public class Library { }");
    }

    // ---------------------------------------------------------------- records

    private static GameRecords Records(string dir, Scenario? scenario = null) =>
        new(GameDataCatalog.Load(Path.Combine(dir, "gamedata.json"), Path.Combine(dir, "QuestData.json"), includeContributions: true), null, scenario);

    private static void TestRecords(string dir)
    {
        var before = File.ReadAllText(Path.Combine(dir, "gamedata.json"));
        var records = Records(dir, Scenario.Load(Path.Combine(dir, "scenario.json")));
        Evidence Fact(GameRecord record, string what) => record.Facts.Single(f => f.What == what);

        Assert(records.Map("cova-1234") is { State: Knowledge.Known, Source: "collector", Seen: 7 } && records.Map("covshared").Source == "contribution" && records.Map("covfarm").Source == "scenario" &&
               records.Map("covnever") is { State: Knowledge.Missing, Source: "invented" }, "A map is known from a collector, another tester or the scenario, or not at all");
        var known = records.Monster("cov known", "cova");
        Assert(Fact(known, "HP").State == Knowledge.Known && Fact(known, "respawn") is { State: Knowledge.Known, Seen: GameDataCatalog.MinSoloRespawns } && Fact(known, "drops").State == Knowledge.Known, "Cov Known: " + string.Join("; ", known.Facts));
        Assert(Fact(known, "attacks").State == Knowledge.Missing, "Nobody saw Cov Known hit");
        var weak = records.Monster("Cov Weak", "cova");
        Assert(Fact(weak, "respawn").State == Knowledge.Weak && Fact(weak, "attacks").State == Knowledge.Weak && Fact(weak, "drops").State == Knowledge.Weak && weak.State == Knowledge.Weak, "Cov Weak: " + string.Join("; ", weak.Facts));
        Assert(Fact(records.Monster("Cov Blank", "cova"), "respawn").State == Knowledge.Missing && records.Monster("Cov Shared", "covshared").Source == "contribution", "Never measured is missing");
        Assert(records.Monster("Cov Knwon", "cova").Facts.Single().What == GameRecords.NotThere && records.Monster("cova", 2)!.Name == "Cov Weak" && records.Monster("cova", 9) == null, "A name that is not on a captured map is not guessed");
        Assert(records.Drop("Cov Gem", "Cov Known", "cova") is { State: Knowledge.Known, Seen: 100 } && records.Drop("Cov Dust", "Cov Weak", "cova").State == Knowledge.Weak &&
               records.Drop("Cov Gem", "Cov Weak", "cova") is { State: Knowledge.Missing } other && other.Note.Contains("Cov Known") && records.Drop("Cov Shard", "Cov Slime", "covfarm").Source == "scenario", "Drop rates");
        Assert(records.Item("Cov Reward") is { Source: "quest file" } reward && reward.State == Knowledge.Known && records.Item("Cov Hat").State == Knowledge.Known && records.Item("Cov Nothing").State == Knowledge.Missing, "Items");
        Assert(records.Shop(990100).State == Knowledge.Known && records.Shop(990101).State == Knowledge.Missing && records.Class("Zz Cov Class").State == Knowledge.Missing, "Shops and classes");
        Assert(records.Maps.Count() == 2 && records.Monsters.Count() == 4 && records.Items.Any(i => i.Name == "Cov Gem"), "Every record can be listed");

        // The wiki names a class nobody fought with.
        var wiki = new AqwClassCatalog { Classes = [new() { Name = "Zz Wiki Class", BaseName = "Zz Wiki Class" }] };
        var read = new GameRecords(records.Data, wiki).Classes.Single(c => c.Name == "Zz Wiki Class");
        Assert(read is { Source: "wiki", State: Knowledge.Missing }, "Wiki class: " + read);
        Assert(File.ReadAllText(Path.Combine(dir, "gamedata.json")) == before, "Records are never written into the data");
        Console.WriteLine("   OK: records of maps, monsters, items, shops and classes name their source, what is weak and what is missing");
    }

    // ---------------------------------------------------------------- what a script uses

    private const string Uses = """
        using Skua.Core.Interfaces;

        public class CovUses
        {
            private CovCore Core => new();
            private static readonly string Later = System.DateTime.Now.ToString();

            public void ScriptMain(IScriptInterface bot)
            {
                const string Gem = "Cov Gem";
                string[] names = new[] { "Cov Other", "Cov Known" };
                Core.HuntMonster("cova", names[1], Gem, 5);
                Core.HuntMonster("cova", "Cov Weak|Cov Blank", "Cov Dust");
                Core.HuntMonster("cova", "Cov Knwon");
                Core.HuntMonster("covnever-9999", "Cov Ghost");
                Core.HuntMonster(Later, "Cov Known");
                Core.BuyItem("cova", 990101, "Cov Hat");
                bot.Log(string.Join(",", "a", "b"));
            }

            public void NeverCalled() => Core.HuntMonster("covunused", "Cov Unused");
        }

        public class CovCore
        {
            public void HuntMonster(string map, string monster, string item = null, int quant = 1) => KillMonster(map, "r1", "Left", monster, item);
            public void KillMonster(string map, string cell, string pad, string monster, string item = null) { }
            public void BuyItem(string map, int shopID, string itemName) { }
        }
        """;

    private static ScriptUses ReadUses(SkuaInstallation installation, string dir)
    {
        var path = Path.Combine(dir, "CovUses.cs");
        File.WriteAllText(path, Uses);
        return new ScriptUseReader(installation).Read(path);
    }

    private static void TestScriptUses(SkuaInstallation installation, string dir)
    {
        var uses = ReadUses(installation, dir);
        Assert(uses.Monsters.Select(m => $"{m.Map}/{m.Monster}/{m.Item}").SequenceEqual(["cova/Cov Blank/Cov Dust", "cova/Cov Known/Cov Gem", "cova/Cov Knwon/", "cova/Cov Weak/Cov Dust", "covnever/Cov Ghost/"]),
            "Only what ScriptMain reaches, without string.Join: " + string.Join(", ", uses.Monsters));
        Assert(uses.Shops.Single() == new ShopUse(990101, "cova", "Cov Hat") && uses.Unresolved.Single().Call.Contains("Later") && uses is { HasScriptMain: true, WaitsForOthers: null }, "A name that is not in the text is listed, not guessed");
        Console.WriteLine("   OK: maps, monsters, items and shops are read from what a script reaches; the rest is listed as not resolved");
    }

    private static void TestCoverage(SkuaInstallation installation, string dir)
    {
        var records = Records(dir);
        var coverage = ScriptCoverage.Of(ReadUses(installation, dir), records, "Zz Cov Class");
        Knowledge State(string kind, string name) => coverage.Lines.Single(l => l.Kind == kind && l.Name == name).State;
        Assert(State("map", "cova") == Knowledge.Known && State("map", "covnever") == Knowledge.Missing && State("monster", "Cov Weak") == Knowledge.Weak && State("monster", "Cov Blank") == Knowledge.Missing &&
               State("shop", "990101") == Knowledge.Missing && State("class", "Zz Cov Class") == Knowledge.Missing, string.Join("\n", coverage.Lines));
        Assert(coverage.NotOnMap.Single() == new MonsterPlace("cova", "Cov Knwon"), "A wrong name is no work for the Collector");
        Assert(coverage.Needs.Count(n => n.Map == "covnever") == 1 && coverage.Needs.Any(n => n is { Subject: "Cov Weak", State: Knowledge.Weak } && n.Reason.Contains("wait for it 20 times")) && !coverage.Needs.Any(n => n.Reason.Contains("Cov Gem")),
            "What to do in the game: " + string.Join("\n", coverage.Needs));

        var one = coverage.Needs.Where(n => n.Subject == "Cov Weak").ToList();
        var tasks = CoverageReport.Tasks([("B.cs", coverage.Needs), ("A.cs", one), ("A.cs", one)], null);
        Assert(tasks[0] is { Rank: 1, Subject: "Cov Weak" } && tasks[0].Scripts.SequenceEqual(["A.cs", "B.cs"]) && tasks.Skip(1).All(t => t.Scripts.Count == 1), "Most scripts first, each counted once");
        var text = CoverageReport.AllToMarkdown([("A.cs", coverage)]) + CoverageReport.ToMarkdown(coverage, null) + CoverageReport.ToJson(coverage) + CoverageReport.AllToJson([("A.cs", coverage)]);
        Assert(text.Contains("| cova | Cov Blank |") && !text.Contains(dir), "The reports hold no folder of this PC");
        Console.WriteLine("   OK: coverage names what is weak and missing, and what to capture for most scripts first");
    }

    // ---------------------------------------------------------------- confidence

    private static void TestLedger()
    {
        static Basis Of(Knowledge state, string cause) => state == Knowledge.Known ? Basis.Measured : new(state, cause);
        ConfidenceReport Report(int known, int weak, int missing, bool died = false, ConfidencePart part = ConfidencePart.Kills)
        {
            var ledger = new ConfidenceLedger();
            ledger.Add(part, Of(Knowledge.Known, ""), known);
            ledger.Add(part, Of(Knowledge.Weak, "w"), weak);
            ledger.Add(part, Of(Knowledge.Missing, "m"), missing);
            return ledger.Report(died);
        }
        Assert(Report(90, 10, 0).Word == "high" && Report(89, 11, 0).Word == "medium" && Report(75, 0, 25).Word == "medium" && Report(74, 0, 26).Word == "low" && Report(0, 0, 0).Word == "none", "The rule at its limits");
        Assert(Report(0, 0, 9, died: true, ConfidencePart.DamageTaken).Word == "low" && Report(0, 0, 9, died: false, ConfidencePart.DamageTaken).Word == "none", "Damage taken counts when the character died");

        var time = new ConfidenceLedger();
        time.AddTime([], "Cov Dust", 600); // farmed before its rate is known to be weak
        time.AddTime([Of(Knowledge.Missing, "m")], "Cov Dust", 300);
        time.AddTime([], null, 100);
        time.Rate("Cov Dust", Of(Knowledge.Weak, "w"), new("cova", "Cov Weak"));
        time.Rate("Cov Dust", Basis.Measured, new("cova", "Cov Known"));
        var report = time.Report(false);
        Assert(report.Rows.Single() is { Total: 1000, Measured: 100, Weak: 600, Invented: 300 } && report.Causes[0] is { Cause: "w" } first && first.Shares[ConfidencePart.Time] == 0.9 && report.Farmed.Single().From.Monster == "Cov Weak",
            "Time counts as its least known part, and the worst of several rates: " + string.Join("; ", report.Rows) + string.Join("; ", report.Causes));
        Console.WriteLine("   OK: the word follows its rule, time counts as its least known part");
    }

    private static void TestConfidence(SimulationRunner runner, string dir)
    {
        var script = Path.Combine(dir, "CovFight.cs");
        File.WriteAllText(script, """
            using Skua.Core.Interfaces;

            public class CovFight
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Map.Join("cova");
                    bot.Map.Jump("r1", "Left");
                    foreach (var name in new[] { "Cov Known", "Cov Weak", "Cov Blank" })
                        for (var i = 0; i < 6; i++)
                            bot.Kill.Monster(name);
                    bot.Drops.Pickup("Cov Gem", "Cov Dust");
                    bot.Shops.Load(990100);
                }
            }
            """);
        SimulationReport Go() => runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = Scenario.Load(Path.Combine(dir, "scenario.json")), GameDataPath = Path.Combine(dir, "gamedata.json"), QuestDataPath = Path.Combine(dir, "QuestData.json") });
        var report = Go();
        var rows = report.RestsOn.Rows.ToDictionary(r => r.Part);
        Assert(report.Outcome == SimulationOutcome.Completed && report.RestsOn.Rows.All(r => r.Measured + r.Weak + r.Invented == r.Total && r.Total > 0), "The shares of every line add up: " + string.Join("; ", report.RestsOn.Rows));
        Assert(rows[ConfidencePart.Time].Total == (long)report.VirtualDuration.TotalMilliseconds && rows[ConfidencePart.Kills].Total == report.Kills && report.Kills > 3, $"Time and kills are complete: {report.VirtualDuration} {string.Join("; ", rows.Values)}");
        Assert(rows[ConfidencePart.Time] is { Weak: > 0, Invented: > 0 } && report.RestsOn.Causes.Any(c => c.Cause.StartsWith("Cov Blank: no respawn")) && report.RestsOn.Causes.Any(c => c.Cause.StartsWith("Cov Weak: measured only 10")), string.Join("; ", report.RestsOn.Causes));
        Assert(report.Fought.Select(f => f.Monster).SequenceEqual(["Cov Blank", "Cov Known", "Cov Weak"]) && report.ShopsOpened.SequenceEqual([990100]), "What the run met");
        var text = report.ToMarkdown();
        Assert(text.IndexOf($"- **Confidence:** **{report.RestsOn.Word}** (high = ") is > 0 and var top && top < text.IndexOf("## What this result rests on"), "The word with its rule stands at the top");
        Assert(Go().RestsOn.Causes.Select(c => c.Cause).SequenceEqual(report.RestsOn.Causes.Select(c => c.Cause)), "Repeatable");

        var met = ScriptCoverage.Of(new ScriptUses { ScriptPath = script }, Records(dir), null, report);
        Assert(met.Lines.Count(l => l.Kind == "monster") == 3 && met.Lines.Any(l => l is { Kind: "shop", Name: "Cov Shop" }), "A run adds what it met: " + string.Join("; ", met.Lines));
        Console.WriteLine("   OK: the shares of a run add up to its time and kills, and name the least known things");
    }

    // ---------------------------------------------------------------- what stopped most scripts

    /// <summary>
    /// A quest on a map nobody captured: the monster stands in every cell a kill call names, a map item gives what the script does not hunt
    /// there, and of two quest items of one name the script gets that of its active quest, and none before it accepts the quest.
    /// </summary>
    private static void TestUncapturedQuest(SimulationRunner runner, string dir)
    {
        var script = Path.Combine(dir, "CovQuest.cs");
        File.WriteAllText(script, """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Skua.Core.Interfaces;
            using Skua.Core.Options;

            public class CovQuest
            {
                private IScriptInterface Bot => IScriptInterface.Instance;
                public string OptionsStorage = "CovQuest";
                public string[] MultiOptions = { "Generic", "Select_Some" };
                public List<IOption> Generic = new() { new Option<bool>("one", "One", "a text", false) };
                public List<IOption> Select_Some = new() { new Option<bool>("two", "Two", "a text", false) };

                public void ScriptMain(IScriptInterface bot)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    foreach (var name in MultiOptions)
                        bot.Log("category: " + bot.Config!.MultipleOptions[name][0].Category);
                    bot.Quests.EnsureLoad(990201);
                    bot.Map.Join("covvoid");
                    bot.Shops.Load(990199);
                    bot.Log("sold: " + bot.Shops.Items.Exists(i => i.Name == "Cov Boots"));
                    bot.Log("there: " + bot.Monsters.MapMonsters.Exists(m => m.Name == "Cov Moth"));
                    KillMonster("covvoid", "r2", "Left", "Cov Bat", "Cov Mark", 2, 4);
                    bot.Log("before the quest: " + bot.TempInv.Contains("Cov Mark"));
                    bot.Quests.EnsureAccept(990202);
                    bot.Map.GetMapItem(7);
                    KillMonster("covvoid", "r3", "Left", "Cov Bat", "Cov Mark", 2, 100);
                    KillMonster("covvoid", "r2", "Left", "Cov Bat", "Cov Fang", 1, 100);
                    bot.Log("temp: " + string.Join(", ", bot.TempInv.Items.OrderBy(i => i.ID).Select(i => $"{i.ID} x{i.Quantity}")));
                    // As CoreBots.EnsureCompleteMulti turns in.
                    bot.Log($"turn-ins: {bot.Flash.CallGameFunction<int>("world.maximumQuestTurnIns", 990201)} {bot.Flash.CallGameFunction<int>("world.maximumQuestTurnIns", 990202)}");
                    bot.Flash.CallGameFunction("world.tryQuestComplete", 990202, -1, false, 1);
                    bot.Wait.ForQuestComplete(990202);
                    // Its map item is not what the libraries hunt on other maps, and the item knows better than the quest that it is temporary.
                    bot.Quests.EnsureAccept(990203);
                    bot.Map.GetMapItem(8);
                    KillMonster("covvoid", "r2", "Left", "Cov Bat", "Cov Pollen", 2, 100);
                    bot.Quests.EnsureComplete(990203);
                }

                private void KillMonster(string map, string cell, string pad, string monster, string item, int quant, int most)
                {
                    Bot.Map.Jump(cell, pad);
                    for (var i = 0; i < most && !Bot.ShouldExit && !Bot.TempInv.Contains(item, quant); i++)
                        Bot.Kill.Monster(monster);
                }

                // A library also hunts an item of this name somewhere else.
                private void HuntMonster(string map, string monster, string item) { }
                private void Elsewhere() { HuntMonster("covother", "Cov Rat", "Cov Key"); HuntMonster("covother", "Cov Rat", "Cov Pollen"); BuyQuest(1, "covvoid", 990199, "Cov Boots"); }
                private void BuyQuest(int quest, string map, int shop, string item) { }

                private readonly string[] _names = { "Cov Bat", "Cov Moth" };
                private void HuntMonsterQuest(int quest, params (string Map, string Monster)[] pairs) { }
                private void Quest() => HuntMonsterQuest(1, ("covvoid", _names[1]));
            }
            """);
        SimulationReport Go(string path) => runner.Run(new SimulationRunOptions { ScriptPath = path, Scenario = Scenario.Load(Path.Combine(dir, "scenario.json")), GameDataPath = Path.Combine(dir, "gamedata.json"), QuestDataPath = Path.Combine(dir, "QuestData.json") });
        var report = Go(script);
        var logs = report.ScriptLogs.Select(l => l.Text).ToList();
        Assert(report.Outcome == SimulationOutcome.Completed && logs.Any(l => l.EndsWith("temp: 990022 x2, 990023 x1, 990024 x1")), $"{report.Outcome} ({report.StopReason}): {string.Join("; ", logs)}");
        Assert(logs.Any(l => l.EndsWith("turn-ins: 0 1")) && report.QuestTurnIns.GetValueOrDefault(990202) == 1 && report.QuestTurnIns.GetValueOrDefault(990203) == 1 && report.FinalState.TempInventory.Count == 0, "Turned in through the client's own function: " + string.Join("; ", logs));
        Assert(logs.Any(l => l.EndsWith("before the quest: False")) && logs.Any(l => l.EndsWith("there: True")) && logs.Any(l => l.EndsWith("sold: True")) && logs.Any(l => l.EndsWith("category: Generic")) && logs.Any(l => l.EndsWith("category: Select Some")), string.Join("; ", logs));

        var waits = Path.Combine(dir, "CovWaits.cs");
        File.WriteAllText(waits, """
            using Skua.Core.Interfaces;

            public class CovWaits
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    while (!bot.ShouldExit && !bot.TempInv.Contains("Cov Nothing", 3))
                        bot.Sleep(1000);
                }
            }
            """);
        // CoreBots.StopBot starts a task in the cleanup and does not wait for it: its calls are in the count, however busy the PC is.
        var stops = Path.Combine(dir, "CovStops.cs");
        File.WriteAllText(stops, """
            using System;
            using System.Threading.Tasks;
            using Skua.Core.Interfaces;

            public class CovStops
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Events.ScriptStopping += e =>
                    {
                        Task.Run(() =>
                        {
                            var sum = 0.0;
                            for (var i = 0; i < 20_000_000; i++)
                                sum += Math.Sqrt(i);
                            for (var i = 0; i < 100; i++)
                                bot.Inventory.Contains("Cov Nothing");
                        });
                        return true;
                    };
                }
            }
            """);
        Assert(Go(stops).TotalApiCalls >= 100, "The calls of a task the cleanup started are counted");

        Assert(SkuaSim.Core.Experiments.ExperimentRun.CauseOf(Go(waits)) is var cause && cause.StartsWith("stuck: the script waits for item [Cov Nothing]"), cause);
        Console.WriteLine("   OK: quests on a map nobody captured can be done, and a stuck run says what it waits for");
    }

    // ---------------------------------------------------------------- all scripts

    private static void TestSuite(SimulationRunner runner, string dir)
    {
        var folder = Path.Combine(dir, "scripts");
        var scripts = ScriptSuite.Find(folder);
        ScriptSuite Suite(string journal, int jobs, bool resume = false, List<string>? ran = null) => new(runner, new ScriptSuiteOptions
        {
            Scripts = scripts, Root = folder, ScenarioPath = Path.Combine(dir, "scenario.json"), JournalPath = Path.Combine(dir, journal), Jobs = jobs, Resume = resume, GameDataPath = Path.Combine(dir, "gamedata.json"),
            Finished = (e, _, _) => ran?.Add(e.Script)
        });
        var scenario = Scenario.Load(Path.Combine(dir, "scenario.json"));
        string Table(IReadOnlyList<SuiteEntry> entries) => ScriptSuiteReport.ToMarkdown(entries, scenario, null) + ScriptSuiteReport.ToJson(entries);

        var first = Suite("a.jsonl", 4).Run();
        var classes = first.ToDictionary(e => e.Script, e => e.Class);
        var expected = new Dictionary<string, ScriptClass>
        {
            ["Army.cs"] = ScriptClass.SeveralAccounts, ["Broken.cs"] = ScriptClass.CompileError, ["Done.cs"] = ScriptClass.Finished, ["Field.cs"] = ScriptClass.ScriptError, ["Idle.cs"] = ScriptClass.Stuck,
            ["Library.cs"] = ScriptClass.NoScript, ["Lost.cs"] = ScriptClass.MissingData, ["Stopped.cs"] = ScriptClass.Finished, ["Sync.cs"] = ScriptClass.SeveralAccounts, ["Sub/Working.cs"] = ScriptClass.StillWorking,
            ["Throws1.cs"] = ScriptClass.ScriptError, ["Throws2.cs"] = ScriptClass.ScriptError
        };
        Assert(classes.Count == expected.Count && expected.All(e => classes[e.Key] == e.Value), string.Join("\n", first));
        Assert(ScriptSuiteReport.Causes(first).Any(c => c.Scripts.SequenceEqual(["Throws1.cs", "Throws2.cs"])), "Causes that differ in names and numbers are one: " + string.Join("; ", ScriptSuiteReport.Causes(first)));
        Assert(first.Single(e => e.Script == "Lost.cs").Needs.Any(n => n is { Map: "covnever", Subject: "the whole map" }), "What stopped it can be captured");

        Assert(first.Single(e => e.Script == "Stopped.cs").Cause == "stopped itself after: (Shop) no key", first.Single(e => e.Script == "Stopped.cs").Cause!);

        var whole = Table(first);
        Assert(Table(Suite("b.jsonl", 1).Run()) == whole, "One job gives the same table");

        // Stopped in the middle, the last line half written.
        var lines = File.ReadAllLines(Path.Combine(dir, "a.jsonl"));
        var done = lines.Take(lines.Length / 2).ToList();
        File.WriteAllText(Path.Combine(dir, "c.jsonl"), string.Join('\n', done) + "\n" + lines[lines.Length / 2][..20]);
        var ran = new List<string>();
        Assert(Table(Suite("c.jsonl", 4, resume: true, ran).Run()) == whole && ran.Count is > 0 and < 9, $"Going on gives the same table; made again: {string.Join(", ", ran)}");
        ran.Clear();
        Assert(Table(Suite("c.jsonl", 4, resume: true, ran).Run()) == whole && ran.Count == 0, "Nothing left to do: " + string.Join(", ", ran));

        // A changed script runs again, a script that ended the program twice does not.
        File.AppendAllText(Path.Combine(folder, "Done.cs"), "\n// changed\n");
        var crashed = lines.Where(l => !l.Contains("\"Script\":\"Idle.cs\"")).Append("{\"Started\":\"Idle.cs\"}").Prepend("{\"Started\":\"Idle.cs\"}").Prepend(lines[0]).ToArray();
        File.WriteAllLines(Path.Combine(dir, "d.jsonl"), crashed);
        var after = Suite("d.jsonl", 4, resume: true, ran).Run();
        Assert(ran.SequenceEqual(["Idle.cs", "Done.cs"]) && after.Single(e => e.Script == "Idle.cs") is { Class: ScriptClass.ScriptError } idle && idle.Cause!.StartsWith("ends the whole program"), string.Join(", ", ran));

        File.WriteAllText(Path.Combine(dir, "e.jsonl"), lines[0].Replace("\"Settings\":\"", "\"Settings\":\"other "));
        try
        {
            Suite("e.jsonl", 1, resume: true).Run();
            Assert(false, "Another scenario or version must be refused");
        }
        catch (InvalidDataException) { }

        Assert(ScriptSuite.Sample(scripts, folder, 4).Count == 4 && ScriptSuite.Sample(scripts, folder, 4).All(ScriptSuite.Sample(scripts, folder, 6).Contains), "A larger sample holds the smaller one");
        Console.WriteLine("   OK: scripts are sorted by how they end; jobs, a stop in between and --resume do not change the table");
    }
}
