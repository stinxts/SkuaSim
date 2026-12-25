using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 86-90. The Relic of Chaos army test (tools/skua/SkuaSim_RelicOfChaos.cs, PLAN §4), run for real in the simulator. The
/// simulator runs one client at a time, so the army is one client ("army size 1"); the split rule is read from the plan line
/// the script logs, and the other clients of a run are prepared records in the shared file.
/// </summary>
internal static class RelicOfChaosScriptTests
{
    private const string User = "SecretRelicFarmer", Relic = "Relic of Chaos";
    private static string _dir = "", _data = "";
    private static SimulationRunner _runner = null!;

    private static string Script => CoreTests.RepoFile("tools", "skua", "SkuaSim_RelicOfChaos.cs");
    private static string At(string name) => Path.Combine(_dir, name);
    private static string LogText(SimulationReport r) => string.Join("\n", r.ScriptLogs.Select(l => l.Text));

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, SimulationRunner runner, string tempDir)
    {
        _runner = runner;
        _dir = Path.Combine(tempDir, "relic_test");
        Directory.CreateDirectory(_dir);
        // The Collector's catalog is not needed: an empty one makes the run independent of the live data.
        _data = Path.Combine(_dir, "gamedata.json");
        File.WriteAllText(_data, System.Text.Json.JsonSerializer.Serialize(new { SchemaVersion = SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion }));
        TestSplitRule();
        var first = TestFullRun();
        TestDeterminism(first);
        TestRefusedAndStaleFile();
        TestClassPools();
    }

    /// <summary>The shared file of a test: the script reads the folder from this variable, never the user's VibeSkua\SkuaSim folder.</summary>
    private static string Shared(string name) => Path.Combine(At(name), "relic_test.json");

    private static Scenario Make(string name, params (string Name, object Value)[] options)
    {
        MonsterSetup Mon(string name, string cell, int id, int hp = 4_000) =>
            new() { Name = name, Cell = cell, Id = id, Count = 1, MaxHP = hp, Level = 80, Drops = new(StringComparer.OrdinalIgnoreCase) { [Relic] = 0.5 } };
        Directory.CreateDirectory(At(name));
        Environment.SetEnvironmentVariable("SKUASIM_RELIC_TEST_DIR", At(name));
        var s = new Scenario
        {
            Name = "Relic of Chaos test",
            Player = new PlayerSetup { Username = User, Level = 100, Gold = 0, IsMember = false, Class = "Mage", ClassRank = 10, InventorySlots = 60, Invulnerable = true },
            Location = new LocationSetup { Map = "battleon", Cell = "Enter", Pad = "Spawn" },
            // Army Farmer Joe's pools for seat 0 of a room of 1: Boss = DpsClasses (Ninja is before Rogue but below rank 10), Farm = FarmClasses
            // (Chaos Slayer Berserker is before Pyromancer and Mage but below rank 10).
            Inventory = new() { Cls("Mage", true), Cls("Rogue"), Cls("Ninja", false, 100_000), Cls("Pyromancer"), Cls("Chaos Slayer Berserker", false, 100_000) },
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["hydrachallenge"] = new MapSetup { Cells = new() { "Enter", "h90" }, Monsters = new() { Mon("Hydra Head 90", "h90", 1) } },
                ["ultraalteon"] = new MapSetup { Cells = new() { "Enter", "r10" }, Monsters = new() { Mon("Ultra Chaos Alteon", "r10", 1, 6_000) } },
                // The map IDs CoreBots.KillEscherion uses (and the Collector captured): 2 = Staff of Inversion, 3 = Escherion. A scenario numbers its
                // monsters 1.. in list order, so a harmless first monster in another cell makes the Staff number 2.
                ["escherion"] = new MapSetup { Cells = new() { "Enter", "Boss" }, Monsters = new() { Mon("Zz Filler", "Enter", 90), Mon("Staff of Inversion", "Boss", 203, 2_000), Mon("Escherion", "Boss", 187, 6_000) } },
                ["evilmarsh"] = new MapSetup { Cells = new() { "Enter", "End" }, Monsters = new() { Mon("Tainted Elemental", "End", 1) } },
            },
            Options = new(StringComparer.OrdinalIgnoreCase),
            Limits = new LimitsSetup { MaxVirtualMinutes = 240, StallRealSeconds = 60 }
        };
        var all = new (string, object)[] { ("MinutesPerPhase", 1) }.Concat(options);
        foreach (var (option, value) in all)
            s.Options[option] = System.Text.Json.JsonSerializer.SerializeToElement(value);
        return s;
    }

    private static ItemSetup Cls(string name, bool equipped = false, int points = 302_500) =>
        new() { Name = name, Category = "Class", Quantity = points, Equipped = equipped };

    private static (SimulationReport Report, string Logs) Done(Scenario s)
    {
        var report = _runner.Run(new SimulationRunOptions { ScriptPath = Script, Scenario = s, GameDataPath = _data });
        var logs = LogText(report);
        Assert(report.Outcome == SimulationOutcome.Completed, $"The run must complete ({report.Outcome}: {report.StopReason} {report.ExceptionText})\n{logs}");
        return (report, logs);
    }

    private static void NoName(string label, string text) =>
        Assert(!text.Contains(User, StringComparison.OrdinalIgnoreCase), $"{label} must never contain the account/character name");

    // ------------------------------------------------------------------ 86

    private static string LiveClients(int first, int last) => string.Join(",", Enumerable.Range(first, last - first + 1)
        .Select(n => $"\"cafe0000000{n}\":{{\"order\":{n},\"utc\":\"2026-01-01T12:00:00Z\"}}"));

    /// <summary>
    /// The split of the rooms from the caps of the phases (Hydra 6, Alteon 6, Escherion 5): the other clients are live records in the shared
    /// file (they never get ready, so they are not waited for after 5 minutes); this client is player 1 and the army starts at once at 7.
    /// </summary>
    private static void TestSplitRule()
    {
        Console.WriteLine("86. Testing the Relic of Chaos script: the room split rule (7 clients = 4+3 in all three boss farms; 6 = 6 and 3+3; 5; 3)...");
        foreach (var (army, expected) in new[] { (7, "Hydra 4 + 3, Ultra Alteon 4 + 3, Escherion 4 + 3"), (6, "Hydra 6, Ultra Alteon 6, Escherion 3 + 3"),
                     (5, "Hydra 5, Ultra Alteon 5, Escherion 5"), (3, "Hydra 3, Ultra Alteon 3, Escherion 3") })
        {
            var name = $"split{army}";
            var s = Make(name, ("TaintedPhase", false));
            File.WriteAllText(Shared(name), "{\"clients\":{" + (army > 1 ? LiveClients(2, army) : "") + "}}");
            var (_, logs) = Done(s);
            Assert(logs.Contains($"{army} clients; rooms of the boss farms: {expected};"), $"The split of {army} clients must read '{expected}':\n{logs}");
            if (army == 7)
            {
                Assert(logs.Contains("Room A (P1-P4, 1 of 4 players reported)") && logs.Contains("Room B (P5-P7, 0 of 3 players reported)"), "Rooms of 4 and 3:\n" + logs);
                Assert(logs.Contains("room A - room B"), "The two rooms are compared:\n" + logs);
            }
        }
    }

    // ------------------------------------------------------------------ 87

    private sealed record Full(SimulationReport Report, string Logs, string ResultJson);

    /// <summary>
    /// One client, 4 phases of 1 minute with a stale file of an earlier run in the way: it joins the right private rooms, counts what
    /// the simulated world dropped, kills and turn-ins, logs the tables, writes the result files and never writes a name.
    /// </summary>
    private static Full TestFullRun()
    {
        Console.WriteLine("87. Testing the Relic of Chaos script: a full run (4 phases, private rooms, counts = what the world dropped, result files, no name)...");
        var shared = Shared("full");
        Directory.CreateDirectory(At("full"));
        // A file of an earlier run whose clients stopped long ago: the new run must start over, not join it.
        File.WriteAllText(shared, """{"clients":{"deadbeef0000":{"order":1,"utc":"2025-12-31T10:00:00Z"}},"plan":{"sealed":true,"size":3,"minutes":10,"rounds":1,"base":7777,"phases":["hydra"]},"counts":{"r1|hydra":{"deadbeef0000":{"player":1,"room":"A","relics":99,"drops":99,"kills":99,"turnIns":99,"final":true}}}}""");
        var (report, logs) = Done(Make("full"));

        // Rooms: boss rooms are base + room index, the Tainted room base + 10 + player index.
        var roomBase = int.Parse(Regex.Match(logs, @"\(hydrachallenge-(\d+)\), starts").Groups[1].Value);
        Assert(roomBase is >= 1001 and < 999_000, $"A valid room base: {roomBase}");
        foreach (var room in new[] { $"hydrachallenge-{roomBase}", $"ultraalteon-{roomBase}", $"escherion-{roomBase}", $"evilmarsh-{roomBase + 10}" })
            Assert(Regex.IsMatch(logs, $@"\({room}\), starts"), $"The phase must join {room}:\n{logs}");
        foreach (var (title, mode, cls) in new[] { ("Hydra", "farm", "Pyromancer"), ("Ultra Alteon", "boss", "Rogue"), ("Escherion", "boss", "Rogue"), ("Tainted Elemental", "boss", "Rogue") })
        {
            Assert(logs.Contains($"r1 {title}: P1 is seat 0 of 1 in ") && Regex.IsMatch(logs, $@"r1 {title}: P1 is seat 0 of 1 in [^,]+, {mode} composition, class {cls}\."),
                $"{title}: the class follows ArmyFarmerJoe's pools ({mode} composition, {cls}):\n{logs}");
            Assert(Regex.IsMatch(logs, $@"P1 \(seat 0 of 1, {mode} composition, {cls}\): \d+ {Relic}"), $"{title}: the table shows seat, composition and class:\n{logs}");
            Assert(Regex.IsMatch(logs, $@"r1 {title}, P1 \([^)]+\): \d+ {Relic} dropped \(\d+ drop events\), \d+ kills of [^,]+, \d+ turn-ins of quest 2857 in 1 min"),
                $"{title}: the client logs its own numbers:\n{logs}");
            Assert(logs.Contains($"===== Round 1: {title} (1 min) ====="), $"{title}: player 1 logs the table:\n{logs}");
        }
        Assert(logs.Contains("===== Summary of the farms (best first) ====="), "The summary is logged:\n" + logs);
        Assert(!logs.Contains("99 Relic"), "The numbers of the stale earlier run must not be used:\n" + logs);

        // The numbers: what the script counted is what the simulated world dropped / killed / turned in.
        var resultFile = Directory.GetFiles(At("full"), "relic_test_result_*.json").Single();
        var text = File.ReadAllText(resultFile);
        Assert(File.Exists(Path.ChangeExtension(resultFile, ".md")), "The markdown result is written next to the json");
        var result = JsonNode.Parse(text)!.AsObject();
        Assert(result["partial"]!.GetValue<bool>() == false, "The final result is not partial");
        var phases = result["phases"]!.AsArray().Select(p => p!.AsObject()).ToList();
        Assert(phases.Select(p => (string)p["Key"]!).SequenceEqual(new[] { "hydra", "alteon", "escherion", "tainted" }), "The result lists the 4 phases in order");
        var countedRelics = phases.Sum(p => (int)p["Relics"]!);
        var worldRelics = report.DropsByItem.GetValueOrDefault(Relic);
        var kills = phases.ToDictionary(p => (string)p["Key"]!, p => (int)p["Kills"]!);
        var lateKills = 0;
        foreach (var (key, monster) in new[] { ("hydra", "Hydra Head 90"), ("alteon", "Ultra Chaos Alteon"), ("escherion", "Escherion"), ("tainted", "Tainted Elemental") })
        {
            // The script's fight loop sees the end of the window up to 500 ms late: one kill of a phase may fall after it and is not counted.
            var late = report.KillsByMonster.GetValueOrDefault(monster) - kills[key];
            Assert(kills[key] > 0 && late is (0 or 1), $"{key}: counted kills ({kills[key]}) must equal the world's kills of {monster} ({report.KillsByMonster.GetValueOrDefault(monster)}), but for one after the window\n{logs}");
            lateKills += late;
        }
        Assert(countedRelics > 0 && worldRelics - countedRelics >= 0 && worldRelics - countedRelics <= lateKills,
            $"The counted Relic of Chaos ({countedRelics}) must equal what the world dropped ({worldRelics}), but for the {lateKills} kills after a window");
        Assert(report.KillsByMonster.GetValueOrDefault("Staff of Inversion") > 0, "Escherion's Staff of Inversion is killed first");
        var turnIns = phases.Sum(p => (int)p["TurnIns"]!);
        Assert(turnIns > 0 && turnIns == report.QuestTurnIns.GetValueOrDefault(2857), $"The counted turn-ins ({turnIns}) must equal the world's turn-ins of 2857 ({report.QuestTurnIns.GetValueOrDefault(2857)})");
        Assert(report.FinalState.Inventory.Where(i => i.Name == Relic).Sum(i => i.Quantity) <= 13, "The Relic of Chaos never waits above its limit");

        // Privacy.
        // CoreBots' own SetOptions lines ("(ClaimMail) Loading mailbox for <name>") are not this script's: only its [RelicTest] lines are checked.
        NoName("The [RelicTest] log", string.Join("\n", logs.Split('\n').Where(l => l.StartsWith("[RelicTest]"))));
        NoName("The shared file", File.ReadAllText(shared));
        NoName("The result json", text);
        NoName("The result markdown", File.ReadAllText(Path.ChangeExtension(resultFile, ".md")));
        var file = JsonNode.Parse(File.ReadAllText(shared))!.AsObject();
        Assert(file["clients"]!.AsObject().Count == 0, "The client leaves the shared file at the end");
        Assert(file["counts"]!.AsObject().Count == 4, "The shared file holds the numbers of the 4 phases (and nothing of the stale run)");
        Console.WriteLine($"   virtual duration of the run (1 client, 1-minute phases, 45 s lead, 30 s wait for the army): {report.VirtualDuration.TotalMinutes:0.0} min; relics {worldRelics}, turn-ins {turnIns}");
        return new Full(report, logs, text);
    }

    // ------------------------------------------------------------------ 88

    /// <summary>Two rounds of two phases twice give the same numbers (same seed, same data).</summary>
    private static void TestDeterminism(Full first)
    {
        Console.WriteLine("88. Testing the Relic of Chaos script: the same run twice gives the same result file...");
        var (report, _) = Done(Make("again"));
        var text = File.ReadAllText(Directory.GetFiles(At("again"), "relic_test_result_*.json").Single());
        Assert(text == first.ResultJson, "Two runs with the same options must write the same result");
        Assert(report.VirtualDuration == first.Report.VirtualDuration, "...and last the same virtual time");

        // Rounds: the list of phases is repeated and the summary adds the rounds up.
        var (_, logs) = Done(Make("rounds", ("Rounds", 2), ("TaintedPhase", false)));
        Assert(logs.Contains("Round 1: Ultra Alteon") && logs.Contains("Round 2: Ultra Alteon") && !logs.Contains("Round 3"), "Two rounds of the phases:\n" + logs);
        Assert(Regex.IsMatch(logs, @"Ultra Alteon: \d+ Relic of Chaos in 2 min"), "The summary adds the 2 rounds up (2 min):\n" + logs);
    }

    // ------------------------------------------------------------------ 90

    /// <summary>With no pool class at rank 10 the first owned class is used and logged as below rank 10; nothing is ranked up.</summary>
    private static void TestClassPools()
    {
        Console.WriteLine("90. Testing the Relic of Chaos script: class pools of Army Farmer Joe (first owned when none is rank 10, warning, no ranking)...");
        var s = Make("pools", ("TaintedPhase", false));
        s.Inventory = new() { Cls("Mage", true, 100_000), Cls("Ninja", false, 100_000), Cls("Rogue", false, 50_000) };
        var (report, logs) = Done(s);
        Assert(logs.Contains("seat 0 of 1 in room A, boss composition, class Ninja."), "The first owned class of the Dps pool (Ninja) is used:\n" + logs);
        Assert(logs.Contains("seat 0 of 1 in room A, farm composition, class Mage."), "The Hydra uses the farm pool (Mage, the only one owned):\n" + logs);
        Assert(logs.Contains("WARNING: Ninja is below rank 10"), "A class below rank 10 is warned about:\n" + logs);
        Assert(!logs.Contains("resolved ->") && !logs.Contains("RankUp"), "Nothing is ranked up (that is Army Farmer Joe's job):\n" + logs);
        // The pools are the ones of ArmyFarmerJoe: seat 1 of a room of 2 is the ArchPaladin pool, seat 1 otherwise StoneCrusher.
        var source = File.ReadAllText(Script);
        Assert(source.Contains("1 => roomSize == 2 ? ArchPaladinSeatClasses : StoneCrusherSeatClasses,") && source.Contains("\"Phantasm Chronomancer\"") && source.Contains("HydraThirdSeatClasses = new[] { \"ArchPaladin\" }"),
            "The pools are copied from Army Farmer Joe");
    }

    // ------------------------------------------------------------------ 89

    /// <summary>A run that is already underway is not joined by a client that starts later; a full army is refused.</summary>
    private static void TestRefusedAndStaleFile()
    {
        Console.WriteLine("89. Testing the Relic of Chaos script: a run underway or a full army is refused, nothing is touched...");
        var shared = Shared("underway");
        Directory.CreateDirectory(At("underway"));
        // A live client "now" (the run starts at 2026-01-01 12:00 UTC) of a run whose plan is sealed.
        var live = """{"clients":{"cafe00000001":{"order":1,"utc":"2026-01-01T12:00:00Z"}},"plan":{"sealed":true,"size":2,"minutes":10,"rounds":1,"base":7777,"phases":["hydra"]}}""";
        File.WriteAllText(shared, live);
        var (_, logs) = Done(Make("underway"));
        Assert(logs.Contains("STOPPED: a run is already underway"), "A later client does not join a run that is underway:\n" + logs);
        Assert(File.ReadAllText(shared) == live, "A refused client changes nothing in the file");

        File.WriteAllText(shared, "{\"clients\":{" + LiveClients(1, 7) + "}}");
        (_, logs) = Done(Make("underway"));
        Assert(logs.Contains("STOPPED: the army is full (7 of 7 clients registered)"), "An eighth client is refused:\n" + logs);
    }
}
