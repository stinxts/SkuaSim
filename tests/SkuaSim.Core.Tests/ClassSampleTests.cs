using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>Points %LOCALAPPDATA% (where the class sampler keeps its account key) at a test folder.</summary>
internal sealed class LocalAppDataScope : IDisposable
{
    private readonly string? _before = Environment.GetEnvironmentVariable("LOCALAPPDATA");
    public LocalAppDataScope(string folder) => Environment.SetEnvironmentVariable("LOCALAPPDATA", folder);
    public void Dispose() => Environment.SetEnvironmentVariable("LOCALAPPDATA", _before);
}

/// <summary>
/// 59-66, 74-77, 92 and 101-103. The class sampler v6 (tools/skua/SkuaSim_ClassSample.cs, PLAN §3.2 items 16 and 19), run for real in the simulator. The
/// simulator runs one client at a time, so another client is a prepared record in the progress file, or (for the shared file
/// itself) other processes. <c>SKUASIM_CORE_ONLY=sampler</c> runs only these.
/// </summary>
internal static class ClassSampleTests
{
    public const string ChildArg = "--class-sample-writer";
    private const string User = "SecretSampler", UserB = "OtherSecretOne", Ghost = "0123456789ab";
    private const int Rank10Cp = 302_500; // CP of rank 10: units are keyed "class|rank|fixed" from the item's CP
    private const int ChildUnits = 30;
    private const string Live = "2026-01-01T12:04:00Z", Expired = "2026-01-01T11:54:00Z"; // runs start at 12:00, a client counts for 5 min

    private sealed record Item(int Id, string Name, string Category, int? Range = null, string? Meta = null);

    // The test catalog: ItemRange is the iRng the client's item objects carry.
    private static readonly Item Fixed = new(990701, "Zz Fixed Blade", "Sword", 1), Medium = new(990702, "Zz Medium Blade", "Sword", 33),
        High = new(990703, "Zz High Blade", "Sword", 90), BankFixed = new(990704, "Zz Bank Dagger", "Dagger", 0), LoreScroll = new(990706, "Zz Goblin Lore Scroll", "Staff", 0),
        TempWeapon = new(990707, "Zz Temp Axe", "Axe", 0), MemberWeapon = new(990708, "Zz Member Axe", "Axe", 0),
        BoostedSword = new(990709, "Zz Mighty Sword", "Sword", 34, "dmgAll:1.30"), BoostedFixed = new(990713, "Zz Mighty Polearm", "Polearm", 0, "dmgAll:1.51"),
        RaceHelm = new(990710, "Zz Undead Helm", "Helm", null, "Undead:1.20"), PlainHelm = new(990711, "Zz Plain Helm", "Helm"),
        GoldCape = new(990712, "Zz Gold Cape", "Cape", null, "gold:1.30"), Genesis = new(578, "Genesis Sword", "Sword", 0);
    private static readonly Item[] Catalog = { Fixed, Medium, High, BankFixed, LoreScroll, TempWeapon, MemberWeapon, BoostedSword, BoostedFixed, RaceHelm, PlainHelm, GoldCape, Genesis };

    private static string _dir = "", _data = "";
    private static SimulationRunner _runner = null!;
    private static SkuaInstallation _installation = null!;

    private static string LogText(SimulationReport r) => string.Join("\n", r.ScriptLogs.Select(l => l.Text));

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SkuaInstallation installation, SimulationRunner runner, string tempDir)
    {
        _runner = runner;
        _installation = installation;
        _dir = Path.Combine(tempDir, "class_sample_v6");
        Directory.CreateDirectory(_dir);
        using var local = new LocalAppDataScope(Path.Combine(_dir, "local"));
        _data = Path.Combine(_dir, "gamedata.json");
        File.WriteAllText(_data, System.Text.Json.JsonSerializer.Serialize(new
        {
            SchemaVersion = SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion,
            Items = Catalog.ToDictionary(i => i.Id.ToString(), i => new
            {
                ID = i.Id, i.Name, i.Category, ItemGroup = i.Range != null ? "Weapon" : "None", ItemRange = i.Range, Meta = i.Meta ?? ""
            }),
            // As the Collector captured it.
            Shops = new Dictionary<string, object>
            {
                ["16"] = new
                {
                    ID = 16, Name = "Free Player Shop", MapsSeen = new[] { "yulgar" },
                    Items = new[] { new { ShopItemID = 671, ID = 578, Name = "Genesis Sword", Category = "Sword", Cost = 5000, Coins = false, Upgrade = false, Level = 1, MaxStack = 1, Quantity = 1 } }
                }
            }
        }));
        if (Environment.GetEnvironmentVariable("SKUASIM_CORE_ONLY") == "samplerclients")
        {
            TestSeveralClients();
            return;
        }
        TestFullRun();
        TestWeaponChoice();
        TestStartInHouse();
        TestBoostedGear();
        TestRaceTargets();
        TestRotations();
        TestSeveralClients();
        TestAutoEnhance(tempDir);
        TestGhostItem();
        TestStoppedFight();
        TestVersion5Progress();
        TestRedo();
        TestCollectorMark();
        TestLateSkillStop();
        TestSkillsDieInFight();
        TestSkillLessRecords();
    }

    // ------------------------------------------------------------------ helpers

    private static string Script => CoreTests.RepoFile("tools", "skua", "SkuaSim_ClassSample.cs");
    private static string At(string name) => Path.Combine(_dir, name);

    private static ItemSetup Gear(Item i, bool equipped = false) =>
        new() { Name = i.Name, Id = i.Id, Category = i.Category, Equipped = equipped, Meta = i.Meta };

    private static ItemSetup Class(string name, bool equipped = false, string? description = null) =>
        new() { Name = name, Category = "Class", Quantity = Rank10Cp, Equipped = equipped, Description = description };

    /// <summary>
    /// A level 100 free account in battleon wearing Mage and the fixed weapon, the maps of the script's target table as the
    /// Collector captured them (cells, MonMapIDs 1.. in list order), 1-minute phases, nobody dies unless a test says so.
    /// </summary>
    private static Scenario Make(string progress, double maxMinutes = 240, params (string Name, object Value)[] options)
    {
        MonsterSetup Mon(string name, string cell, int count, int? id = null, int level = 60) =>
            new() { Name = name, Cell = cell, Id = id, Count = count, MaxHP = 50_000_000, Level = level };
        var s = new Scenario
        {
            Name = "Class sample v6 test",
            Player = new PlayerSetup { Username = User, Level = 100, Gold = 0, IsMember = false, Class = "Mage", ClassRank = 10, InventorySlots = 40, BankSlots = 30, Invulnerable = true },
            Location = new LocationSetup { Map = "battleon", Cell = "Enter", Pad = "Spawn" },
            Inventory = new() { Class("Mage", equipped: true), Gear(Fixed, equipped: true) },
            Bank = new(),
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["classhall"] = new MapSetup
                {
                    Cells = new() { "Enter", "Wait", "r2", "r3", "r4", "r4c", "r4d", "r4e", "r4f", "r4g", "r4h", "Cut1", "Blank" },
                    Monsters = new()
                    {
                        new() { Name = "Testing Dummy", Cell = "r4", Id = 4494, Count = 1, MaxHP = 100_000_000, Level = 75 }, Mon("Mob Dummy", "r4d", 1, 5139),
                        new() { Name = "Boss Dummy", Cell = "r4c", Id = 4495, Count = 1, MaxHP = 1_000_000, Level = 75 }
                    }
                },
                ["swordhavenfalls"] = new MapSetup { Cells = new() { "Enter", "r10" }, Monsters = new() { Mon("Chaos Lord Alteon", "r10", 1) } },
                ["icestormunder"] = new MapSetup { Cells = new() { "Enter", "r2" }, Monsters = new() { Mon("Frost Spirit", "r2", 15) } },
                ["trygve"] = new MapSetup { Cells = new() { "Enter", "r2", "r3" }, Monsters = new() { Mon("Other Eagle", "r2", 5), Mon("Blood Eagle", "r3", 3, 4952) } },
                ["towerofdoom10"] = new MapSetup { Cells = new() { "Enter", "r2", "r8" }, Monsters = new() { Mon("Other Dread", "r2", 21), Mon("Dreadroom", "r8", 3, 1534) } },
                ["revenant"] = new MapSetup { Cells = new() { "Enter", "r2" }, Monsters = new() { Mon("Forgotten Soul", "r2", 4, 4152) } },
                ["yulgar"] = new MapSetup { Cells = new() { "Enter" } },
                ["alteonbattle"] = new MapSetup { Cells = new() { "Enter" }, Monsters = new() { Mon("ULTRA Alteon", "Enter", 1, level: 100) } },
                ["sepulchurebattle"] = new MapSetup { Cells = new() { "Enter" }, Monsters = new() { Mon("ULTRA Sepulchure", "Enter", 1, level: 100) } },
            },
            Options = new(StringComparer.OrdinalIgnoreCase),
            Limits = new LimitsSetup { MaxVirtualMinutes = maxMinutes, StallRealSeconds = 30 }
        };
        var all = new (string, object)[] { ("MinutesPerPhase", 1), ("ProgressPath", progress), ("AutoEnhance", false), ("ResetProgress", false) }.Concat(options);
        foreach (var (name, value) in all)
            s.Options[name] = System.Text.Json.JsonSerializer.SerializeToElement(value);
        return s;
    }

    /// <summary>Only the solo phase (the cheapest run that still claims, wears and fights).</summary>
    private static readonly string[] Farms = { "farm-icestormunder", "farm-trygve", "farm-towerofdoom10", "farm-revenant" };
    private static readonly (string, object)[] SoloOnly = { ("FarmPhase", false), ("HardPhase", false), ("RegenPhase", false) };

    private static (SimulationReport Report, string Logs) Sim(Scenario s, string? script = null, string? trace = null)
    {
        var report = _runner.Run(new SimulationRunOptions { ScriptPath = script ?? Script, Scenario = s, GameDataPath = _data, TraceOutputPath = trace });
        return (report, LogText(report));
    }

    private static (SimulationReport Report, string Logs) Done(Scenario s, string? script = null, string? trace = null)
    {
        var (report, logs) = Sim(s, script, trace);
        Assert(report.Outcome == SimulationOutcome.Completed, $"The run must complete ({report.Outcome}: {report.StopReason} {report.ExceptionText})\n{logs}");
        return (report, logs);
    }

    private static string Progress(Scenario s) => s.Options["ProgressPath"].GetString()!;

    private static JsonObject Load(string path)
    {
        var text = File.ReadAllText(path);
        foreach (var name in new[] { User, UserB })
            Assert(!text.Contains(name, StringComparison.OrdinalIgnoreCase), "The progress file must never contain the account/character name");
        return JsonNode.Parse(text)!.AsObject();
    }

    /// <summary>"unit/phase" -> phase record, for every phase in the file.</summary>
    private static Dictionary<string, JsonObject> Phases(JsonObject file) =>
        ((file["entries"] as JsonObject) ?? new JsonObject())
        .SelectMany(e => ((e.Value!["phases"] as JsonObject) ?? new JsonObject()).Select(p => (Key: $"{e.Key}/{p.Key}", Record: p.Value!.AsObject())))
        .ToDictionary(p => p.Key, p => p.Record);

    private static bool Worn(SimulationReport r, int id) => r.EndScenario!.Inventory.Any(i => i.Id == id && i.Equipped);
    private static bool WornClass(SimulationReport r, string name) => r.EndScenario!.Inventory.Any(i => i.Name == name && i.Category == "Class" && i.Equipped);

    private static List<JsonObject> TraceEntries(string path) =>
        File.ReadLines(path).Where(l => l.TrimStart().StartsWith('{')).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();

    // ------------------------------------------------------------------ 59

    /// <summary>One account, 3 classes (one in the bank): solo, 4 farm rooms, hard, HP/mana; then a resume.</summary>
    private static void TestFullRun()
    {
        Console.WriteLine("59. Testing the class sampler v6: a full run of one account with 3 classes, records, resume, Rest packets, no long idle...");
        var source = File.ReadAllText(Script);
        // Every map of the target table must be a Collector bench map, or its fights never reach the bench rooms.
        var maps = Regex.Matches(source, "new\\(\"(?:solo|farm|hard|regen)\", \"([a-z0-9]+)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert(maps.Count == 8 && maps.All(m => SkuaSim.Collector.Models.CapturedBenchRoom.BenchMaps.Contains(m)),
            $"The 8 target maps of the script must all be Collector bench maps: {string.Join(",", maps)}");

        // Probe: Rest packets on before the run, logged by a stop handler subscribed after the script's own ones.
        const string reads = "_restPackets = Bot.Options.RestPackets;", subscribes = "Bot.Events.ScriptStopping += RestoreRestPackets;";
        Assert(source.Contains(reads) && source.Contains(subscribes), "The probe's anchor lines must exist in the script");
        var probe = At("RestProbe.cs");
        File.WriteAllText(probe, source.Replace(reads, "Bot.Options.RestPackets = true; " + reads)
            .Replace(subscribes, subscribes + " Bot.Events.ScriptStopping += _ => { Bot.Log($\"PROBE rest={Bot.Options.RestPackets}\"); return true; };"));

        var s = Make(At("full.json"));
        s.Inventory.Add(Class("Rogue"));
        s.Bank!.Add(Class("Warrior"));
        var trace = At("full.trace.jsonl");
        var (report, logs) = Done(s, probe, trace);
        var file = Load(Progress(s));
        var phases = Phases(file);
        Assert(logs.Contains("Version 6.3: 3 classes, 3 to do; 21 phases of 1 min left") && logs.Contains("[ClassSample] All classes sampled."),
            $"Plan and end are logged:\n{logs}");
        var expected = new[] { "Mage", "Rogue", "Warrior" }.SelectMany(c => Farms.Prepend("solo").Append("hard").Append("regen").Select(p => $"{c}|10|fixed/{p}")).ToList();
        Assert(phases.Count == 21 && expected.All(phases.ContainsKey), $"21 phase records (3 classes x 7): {string.Join(", ", phases.Keys)}");
        foreach (var key in expected)
        {
            var r = phases[key];
            Assert((string?)r["status"] == "done" && (int?)r["weaponId"] == Fixed.Id && (int?)r["weaponRange"] == Fixed.Range &&
                   r["target"] != null && r["mode"] != null && (int?)r["seconds"] >= (key.EndsWith("/regen") ? 1 : 60) && r["deaths"] != null && r["startUtc"] != null && r["endUtc"] != null,
                $"{key}: done, with weapon ID, iRng, target, mode, time and deaths: {r.ToJsonString()}");
        }
        Assert(!logs.Contains("No damage for"), $"No fight stopped:\n{logs}");
        Assert((string?)phases["Mage|10|fixed/regen"]["target"] == "Boss Dummy" && (string?)phases["Mage|10|fixed/regen"]["cell"] == "r4c", "HP and mana return is not in the Testing Dummy's room");
        // A class is finished before the next one starts.
        var order = phases.Values.OrderBy(r => (string)r["startUtc"]!, StringComparer.Ordinal).Select(r => phases.First(p => p.Value == r).Key.Split('/')[0]).ToList();
        var units = order.Where((u, i) => i == 0 || order[i - 1] != u).ToList();
        Assert(units.SequenceEqual(new[] { "Mage|10|fixed", "Rogue|10|fixed", "Warrior|10|fixed" }), $"One class after the other: {string.Join(", ", units)}\n{logs}");
        var regen = phases["Mage|10|fixed/regen"]["steps"]!.AsObject();
        Assert(regen.Select(p => p.Key).SequenceEqual(new[] { "autoOnly", "combatNoAttack", "idle", "manualRest", "restPackets" }) &&
               regen.All(p => (string?)p.Value!["end"] is "time" or "full"), $"The HP/mana phase has its 5 steps: {regen.ToJsonString()}");
        Assert(logs.Contains("PROBE rest=True"), $"Rest packets are back on after every stop handler:\n{logs}");
        Assert(WornClass(report, "Mage") && Worn(report, Fixed.Id), "The class and weapon worn before the run are back on");
        Assert(file["clients"] == null, $"The client's record is gone at the end: {file["clients"]?.ToJsonString()}");
        var rooms = Regex.Matches(logs, @"Joined (classhall|icestormunder|trygve|towerofdoom10|revenant|alteonbattle)-(\d{6})\.").Count;
        Assert(rooms >= 3 * 6, // solo stays in the /classhall room where the gear was changed
             $"Every phase is in a private room map-<6 digits>:\n{logs}");

        // 9. No step stands still (watchdogs restart a client after 300 s): outside a fight (from an attack until the skills stop,
        // a join or a target cancel; the trace does not list each hit) no 60 s of virtual time pass without an action or event.
        var entries = TraceEntries(trace);
        var fighting = false;
        var gaps = new List<(long Gap, long At)>();
        for (var i = 0; i + 1 < entries.Count; i++)
        {
            var text = (string?)entries[i]["text"] ?? "";
            if (text.StartsWith("Attacking ", StringComparison.Ordinal) || text.StartsWith("Bot.Combat.Attack(", StringComparison.Ordinal))
                fighting = true;
            else if (text.StartsWith("Skill executor stopped", StringComparison.Ordinal) || text.StartsWith("Joined ", StringComparison.Ordinal) || text.Contains("CancelTarget"))
                fighting = false;
            if (!fighting)
                gaps.Add(((long)entries[i + 1]["t"]! - (long)entries[i]["t"]!, (long)entries[i + 1]["t"]!));
        }
        var longest = gaps.MaxBy(g => g.Gap);
        Assert(gaps.Count > 100 && longest.Gap <= 60_000, $"No step idles more than 60 s of virtual time (longest {longest.Gap / 1000.0:0.#} s before {longest.At / 1000} s)");

        // Resume: everything is done, nothing is claimed or fought again.
        var again = Make(Progress(s));
        again.Inventory = report.EndScenario!.Inventory;
        again.Bank = report.EndScenario.Bank;
        var (resumed, logs2) = Done(again);
        Assert(logs2.Contains("3 classes, 0 to do") && logs2.Contains("All classes sampled.") && !logs2.Contains("claimed by this client") && resumed.VirtualDuration < TimeSpan.FromMinutes(2),
            $"A second run skips everything done:\n{logs2}");
        Console.WriteLine($"   OK: 21 phases with weapon/iRng/target/mode/time/deaths, gear back, Rest packets back, longest idle {longest.Gap / 1000.0:0.#} s, resume skipped all, maps {string.Join(",", maps)}");
    }

    // ------------------------------------------------------------------ 60

    private static void TestWeaponChoice()
    {
        Console.WriteLine("60. Testing the class sampler's weapon: unboosted iRng 0-1 from the inventory or bank, else Genesis Sword is bought...");
        Scenario With(string name, int gold, Item worn, params Item[] more)
        {
            var s = Make(At(name), 240, SoloOnly);
            s.Player.Gold = gold;
            s.Inventory = new() { Class("Mage", equipped: true), Gear(worn, equipped: true) };
            s.Inventory.AddRange(more.Select(i => Gear(i)));
            return s;
        }
        int? WeaponOf(Scenario s) => (int?)Phases(Load(Progress(s))).GetValueOrDefault("Mage|10|fixed/solo")?["weaponId"];

        var s = With("weapons.json", 0, Medium, Fixed, High, LoreScroll, MemberWeapon, BoostedFixed);
        s.Inventory.Add(new ItemSetup { Name = TempWeapon.Name, Id = TempWeapon.Id, Category = TempWeapon.Category, Temp = true });
        s.Inventory.Single(i => i.Id == MemberWeapon.Id).Member = true;
        s.Bank!.Add(Gear(BankFixed));
        var (report, logs) = Done(s);
        Assert(WeaponOf(s) == BankFixed.Id && logs.Contains("Weapon for all classes: Zz Bank Dagger (iRng 0)."), $"The lowest iRng is used (bank, 0): {WeaponOf(s)}\n{logs}");
        Assert(new[] { LoreScroll, TempWeapon, MemberWeapon, BoostedFixed }.All(w => !logs.Contains(w.Name)), $"Lore scrolls, temporary, member-only and boosted weapons are never chosen:\n{logs}");
        Assert(report.EndScenario!.Bank!.Any(i => i.Id == BankFixed.Id) && report.EndScenario.Inventory.All(i => i.Id != BankFixed.Id) && Worn(report, Medium.Id),
            $"The bank weapon is back in the bank, the original weapon is worn:\n{logs}");

        var noBank = With("weapons_nobank.json", 0, Medium, Fixed);
        noBank.Options["BankWeapons"] = System.Text.Json.JsonSerializer.SerializeToElement(false);
        noBank.Bank!.Add(Gear(BankFixed));
        Done(noBank);
        Assert(WeaponOf(noBank) == Fixed.Id, "With bank weapons off the bank is not used");

        // Only a boosted one with fixed damage: never used, the shop's is bought and stays after the run.
        var buyer = With("weapons_buy.json", 6_000, BoostedFixed, Medium);
        var (bought, buyLogs) = Done(buyer);
        Assert(WeaponOf(buyer) == Genesis.Id && bought.EndScenario!.Player.Gold == 1_000 && buyLogs.Contains("costs 5,000 gold: buying it.") && !buyLogs.Contains("STOPPED") &&
               bought.EndScenario.Inventory.Any(i => i.Id == Genesis.Id) && Worn(bought, BoostedFixed.Id) && buyLogs.Contains("All classes sampled."),
            $"Genesis Sword is bought, used and kept: weapon {WeaponOf(buyer)}, gold {bought.EndScenario!.Player.Gold}\n{buyLogs}");

        var poor = With("weapons_poor.json", 4_999, BoostedFixed, Medium);
        var (poorRun, poorLogs) = Done(poor);
        Assert(poorLogs.Contains("STOPPED:") && poorLogs.Contains("costs 5,000 gold: 4,999 left.") && WeaponOf(poor) == null && poorRun.EndScenario!.Player.Gold == 4_999 && Worn(poorRun, BoostedFixed.Id),
            $"Without the gold it stops before any fight:\n{poorLogs}");
        var full = With("weapons_full.json", 6_000, BoostedFixed, Medium);
        full.Player.InventorySlots = full.Inventory.Count;
        var (fullRun, fullLogs) = Done(full);
        Assert(fullLogs.Contains("STOPPED:") && fullLogs.Contains("the inventory is full.") && WeaponOf(full) == null && fullRun.EndScenario!.Player.Gold == 6_000, $"Without a free slot it stops:\n{fullLogs}");
        Console.WriteLine("   OK: bank weapon with iRng 0, boosted/lore scroll/temp/member never chosen, bank off respected, Genesis Sword bought and kept, stopped without gold or slot");
    }

    // ------------------------------------------------------------------ 61

    private static void TestStartInHouse()
    {
        Console.WriteLine("61. Testing the class sampler started in a house: gear is changed only in a private /classhall room...");
        var s = Make(At("house.json"), 240, SoloOnly);
        s.Location = new LocationSetup { Map = "house", Cell = "Enter", Pad = "Spawn" };
        s.Inventory = new() { Class("Mage", equipped: true), Gear(Medium, equipped: true), Gear(Fixed), Class("Rogue") };
        var trace = At("house.trace.jsonl");
        var (_, logs) = Done(s, trace: trace);
        string map = "";
        var equips = new List<string>();
        foreach (var e in TraceEntries(trace))
        {
            var text = (string?)e["text"] ?? "";
            if (Regex.Match(text, @"^Joined ([a-z0-9]+)-(\d+) ") is { Success: true } m)
                map = m.Groups[1].Value + "-" + m.Groups[2].Value;
            else if (text.StartsWith("Equipped ", StringComparison.Ordinal))
                equips.Add($"{map}: {text}");
        }
        Assert(equips.Count >= 4 && equips.All(e => Regex.IsMatch(e, @"^classhall-\d{6}: ")),
            $"Every equip happens in a private /classhall room (never in the house):\n{string.Join("\n", equips)}\n{logs}");
        Console.WriteLine($"   OK: {equips.Count} equips, all in a private /classhall room");
    }

    // ------------------------------------------------------------------ 62

    private static void TestBoostedGear()
    {
        Console.WriteLine("62. Testing the class sampler's unboosted gear: swap, restore at the end, after a stop and after a killed run...");
        Scenario Boosted(string name, double minutes)
        {
            var s = Make(At(name), minutes, SoloOnly);
            s.Inventory.RemoveAll(i => i.Id == Fixed.Id);
            s.Inventory.AddRange(new[] { Gear(Fixed), Gear(BoostedSword, equipped: true), Gear(RaceHelm, equipped: true), Gear(PlainHelm), Gear(GoldCape, equipped: true) });
            return s;
        }
        bool AllBack(SimulationReport r) => WornClass(r, "Mage") && Worn(r, BoostedSword.Id) && Worn(r, RaceHelm.Id) && Worn(r, GoldCape.Id) && !Worn(r, PlainHelm.Id);

        var full = Boosted("boosted.json", 240);
        var (report, logs) = Done(full);
        var file = Load(Progress(full));
        var solo = Phases(file)["Mage|10|fixed/solo"];
        Assert(logs.Contains("Unboosted gear: helm Zz Undead Helm (Undead:1.20) swapped for Zz Plain Helm") && !logs.Contains("Unboosted gear: cape") &&
               (string?)solo["gear"]!["helm"]!["state"] == "swapped" && (string?)solo["gear"]!["cape"]!["state"] == "ok",
            $"The race helm is swapped, the gold cape stays: {solo["gear"]?.ToJsonString()}\n{logs}");
        Assert(AllBack(report), $"After the run every slot and the class are back:\n{logs}");
        var account = file["accounts"]!.AsObject().Single();
        Assert(account.Value!["wornBefore"] == null, "The remembered gear is forgotten once it is back");

        // A stop in the middle of a phase: the stop handler puts everything back.
        var stop = Boosted("boosted_stop.json", 2);
        stop.Options["MinutesPerPhase"] = System.Text.Json.JsonSerializer.SerializeToElement(3);
        var (stopped, logsStop) = Sim(stop);
        Assert(stopped.Outcome == SimulationOutcome.LimitReached && AllBack(stopped) && logsStop.Contains("The gear worn before the run is back on."),
            $"After a stop every slot and the class are back ({stopped.Outcome}):\n{logsStop}");
        Assert(Phases(Load(At("boosted_stop.json"))).Values.Any(r => (string?)r["status"] == "partial"), "The phase stopped in the middle is saved as partial");

        // A run killed without its stop handler left the plain helm on: the next run puts the race helm back first.
        var killed = Boosted("boosted_killed.json", 240);
        var left = JsonNode.Parse(File.ReadAllText(Progress(full)))!.AsObject();
        left["accounts"]![account.Key]!["wornBefore"] = new JsonObject { ["class"] = 0, ["helm"] = RaceHelm.Id, ["weapon"] = BoostedSword.Id, ["cape"] = GoldCape.Id };
        File.WriteAllText(Progress(killed), left.ToJsonString());
        killed.Inventory.Single(i => i.Id == RaceHelm.Id).Equipped = false;
        killed.Inventory.Single(i => i.Id == PlainHelm.Id).Equipped = true;
        var (recovered, logsKilled) = Done(killed);
        Assert(logsKilled.Contains("An earlier run did not finish: putting its gear back first.") && AllBack(recovered),
            $"A killed run's gear is put back by the next run:\n{logsKilled}");
        Console.WriteLine("   OK: race helm swapped, gold cape kept, all back after the end, a stop and a killed run");
    }

    // ------------------------------------------------------------------ 63

    private static void TestRaceTargets()
    {
        Console.WriteLine("63. Testing the class sampler's targets by race bonus, the hard phase ending at a death, and an unreachable target...");
        string[] Targets(string cls, string name, Action<Scenario>? change = null)
        {
            var s = Make(At(name), 240, ("RegenPhase", false));
            (s.Inventory[0].Name, s.Player.Class) = (cls, cls);
            if (name != "targets_plain.json")
                s.Options["FarmPhase"] = System.Text.Json.JsonSerializer.SerializeToElement(false);
            change?.Invoke(s);
            Done(s);
            return Phases(Load(Progress(s))).OrderBy(p => p.Key).Select(p => $"{p.Key.Split('/')[1]}:{p.Value["target"]}:{p.Value["status"]}").ToArray();
        }
        var plain = Targets("Mage", "targets_plain.json");
        Assert(plain.SequenceEqual(new[] { "farm-icestormunder:Frost Spirits:done", "farm-revenant:Forgotten Souls:done", "farm-towerofdoom10:Dreadrooms:done", "farm-trygve:Blood Eagles:done", "hard:ULTRA Alteon:done", "solo:Testing Dummy:done" }), "No bonus: " + string.Join(", ", plain));
        // Real class names: the bonus is in a passive, which the class item does not show.
        foreach (var name in new[] { "Dragonslayer", "Dragonslayer General" })
        {
            var dragon = Targets(name, $"targets_{name.Replace(" ", "")}.json");
            Assert(dragon.SequenceEqual(new[] { "hard:ULTRA Alteon:done", "solo:Chaos Lord Alteon:done" }), $"{name} (Dragonkin): " + string.Join(", ", dragon));
        }
        var human = Targets("PaladinSlayer", "targets_human.json");
        Assert(human.SequenceEqual(new[] { "hard:ULTRA Sepulchure:done", "solo:Testing Dummy:done" }), "PaladinSlayer (Human): " + string.Join(", ", human));

        // The boss is not where the table says: logged, skipped, the other phases run.
        var missing = Targets("Mage", "targets_missing.json", s => s.Maps["alteonbattle"].Monsters[0].Cell = "Elsewhere");
        Assert(missing.SequenceEqual(new[] { "hard:ULTRA Alteon:skipped", "solo:Testing Dummy:done" }), "Unreachable: " + string.Join(", ", missing));
        var reason = (string?)Phases(Load(At("targets_missing.json")))["Mage|10|fixed/hard"]["reason"];
        Assert(reason?.Contains("not in cell Enter") == true, $"The reason is recorded: {reason}");

        // A mortal player: the hard phase ends at the first death and records when.
        var mortal = Make(At("targets_death.json"), 240, ("RegenPhase", false), ("SoloPhase", false), ("FarmPhase", false));
        mortal.Player.Invulnerable = false;
        mortal.Player.Level = 1;
        var (deathRun, deathLogs) = Done(mortal);
        var hard = Phases(Load(Progress(mortal)))["Mage|10|fixed/hard"];
        var died = deathRun.Deaths > 0;
        if (died)
            Assert((int?)hard["deaths"] == 1 && hard["firstDeathSeconds"] != null && (string?)hard["status"] == "done" && ((string?)hard["reason"])!.StartsWith("died after"),
                $"The hard phase ends at the first death: {hard.ToJsonString()}\n{deathLogs}");
        Console.WriteLine($"   OK: dummy/spirits/Alteon, Chaos Lord Alteon for the Dragonslayers, Sepulchure for PaladinSlayer, 4 farm rooms, unreachable skipped{(died ? $", hard phase ended at a death after {hard["firstDeathSeconds"]} s" : ", (the level 1 player did not die: death check not exercised)")}");
    }

    // ------------------------------------------------------------------ 64

    private static void TestRotations()
    {
        Console.WriteLine("64. Testing the class sampler's rotations from Skua's skill file: Farm on the farm phase when the class has it...");
        // The file Skua (and the script) read: the User file, else its seed copy; the simulator reads the same one.
        var skills = Path.Combine(_installation.UserDataDirectory, "UserAdvancedSkills.json");
        if (!File.Exists(skills))
            skills = Path.Combine(_installation.UserDataDirectory, "AdvancedSkills.json");
        if (!File.Exists(skills))
        {
            Console.WriteLine("   SKIPPED: no Skua skill file");
            return;
        }
        var root = JsonNode.Parse(File.ReadAllText(skills))!.AsObject();
        var names = root.Select(p => p.Key).Where(c => c.Trim().Length > 0 && c == c.Trim()).Order(StringComparer.Ordinal).ToList();
        List<string> Modes(string c) => (root[c] as JsonObject)?.Select(p => p.Key).ToList() ?? new List<string>();
        var withFarm = names.FirstOrDefault(c => Modes(c).Contains("Base") && Modes(c).Contains("Farm"));
        var baseOnly = names.FirstOrDefault(c => Modes(c).SequenceEqual(new[] { "Base" }));
        if (withFarm == null || baseOnly == null)
        {
            Console.WriteLine("   SKIPPED: the skill file has no class with Base and Farm, or none with Base only");
            return;
        }
        var s = Make(At("rotations.json"), 240, ("RegenPhase", false), ("HardPhase", false));
        s.Inventory.AddRange(new[] { Class(withFarm), Class(baseOnly) });
        var (_, logs) = Done(s);
        var phases = Phases(Load(Progress(s)));
        string Mode(string c, string p) => (string)phases[$"{c}|10|fixed/{p}"]["mode"]!;
        Assert(Mode(withFarm, "solo") == "Base" && Mode(withFarm, "farm-revenant") == "Farm" && Mode(baseOnly, "solo") == "Base" && Mode(baseOnly, "farm-revenant") == "Base",
            $"{withFarm}: Base/Farm, {baseOnly}: Base/Base: {Mode(withFarm, "solo")}/{Mode(withFarm, "farm-revenant")}, {Mode(baseOnly, "solo")}/{Mode(baseOnly, "farm-revenant")}");
        Assert(logs.Contains($"{withFarm} (rank 10), farm-icestormunder: Frost Spirits") && logs.Contains("s, Farm rotation."), $"The mode is logged:\n{logs}");
        Console.WriteLine($"   OK: {withFarm} solo Base / farm Farm, {baseOnly} Base everywhere ({Path.GetFileName(skills)})");
    }

    // ------------------------------------------------------------------ 65

    private static void TestSeveralClients()
    {
        Console.WriteLine("65. Testing the class sampler with several clients: claims, expired claims, other accounts, Start over, damaged file, 3 processes, privacy...");
        Scenario Two(string name, string user = User, params (string, object)[] options)
        {
            var s = Make(At(name), 240, SoloOnly.Concat(options).ToArray());
            s.Player.Username = user;
            s.Inventory.Add(Class("Rogue"));
            return s;
        }
        JsonObject Client(string account, string utc, string unit) => new() { ["account"] = account, ["utc"] = utc, ["unit"] = unit, ["phase"] = "solo" };
        JsonObject DoneMage() => new() { ["Mage|10|fixed"] = new JsonObject { ["phases"] = new JsonObject { ["solo"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 } } } };
        string Status(string path, string unit) => (string?)Load(path)["entries"]?[unit]?["phases"]?["solo"]?["status"] ?? "-";

        // A live client holds Mage: this one does Rogue only and leaves Mage to it.
        var held = At("held.json");
        File.WriteAllText(held, new JsonObject { ["clients"] = new JsonObject { [Ghost] = Client("someone", Live, "Mage|10") } }.ToJsonString());
        var (_, logs1) = Done(Two("held.json"));
        Assert(logs1.Contains("Mage / 10 is being sampled by another client; left to it.") && logs1.Contains("Rogue (rank 10): claimed by this client; phases: solo.") &&
               !logs1.Contains("Mage (rank 10): claimed") && Status(held, "Rogue|10|fixed") == "done" && Status(held, "Mage|10|fixed") == "-" &&
               logs1.Contains("Nothing left for this client. Not finished yet (held by other clients or skipped): Mage.") && Load(held)["clients"]?[Ghost] != null,
            $"Two clients never hold the same class:\n{logs1}");
        // That client stopped: its claim expires and this one finishes Mage.
        var file = Load(held);
        file["clients"]![Ghost]!["utc"] = Expired;
        File.WriteAllText(held, file.ToJsonString());
        var (_, logs2) = Done(Two("held.json"));
        Assert(logs2.Contains("Mage / 10 is free again: the client that had it no longer runs.") && Status(held, "Mage|10|fixed") == "done" &&
               logs2.Contains("All classes sampled") && Load(held)["clients"] == null, $"An abandoned claim expires:\n{logs2}");

        // Order: the class this account started, then the untouched one, then the one another account left unfinished.
        var turns = Two("turns.json", User, ("HardPhase", true));
        turns.Inventory.Add(Class("Warrior"));
        JsonObject Started(string account) => new() { ["phases"] = new JsonObject { ["solo"] = new JsonObject { ["status"] = "done", ["seconds"] = 60, ["account"] = account } } };
        var me = file["accounts"]!.AsObject().Select(a => a.Key).Concat(Load(held)["accounts"]!.AsObject().Select(a => a.Key)).First(k => k.Length == 12);
        File.WriteAllText(At("turns.json"), new JsonObject { ["entries"] = new JsonObject { ["Mage|10|fixed"] = Started("someone"), ["Warrior|10|fixed"] = Started(me) } }.ToJsonString());
        var (_, logsTurns) = Done(turns);
        var claims = Regex.Matches(logsTurns, @"(\w+) \(rank 10\): claimed by this client; phases: ([a-z, ]+)\.").Select(m => $"{m.Groups[1].Value}:{m.Groups[2].Value}").ToList();
        Assert(claims.SequenceEqual(new[] { "Warrior:hard", "Rogue:solo, hard", "Mage:hard" }), $"Own class first, another account's last: {string.Join("; ", claims)}\n{logsTurns}");

        // Another account: what the first did is skipped, unless "Repeat classes other accounts already did" is on (once).
        var (_, logsB) = Done(Two("held.json", UserB));
        Assert(!logsB.Contains("claimed by this client") && logsB.Contains("All classes sampled"), $"Classes another account finished are skipped:\n{logsB}");
        var (_, logsRepeat) = Done(Two("held.json", UserB, ("RepeatOtherAccounts", true)));
        Assert(logsRepeat.Contains("2 classes, 2 to do") && logsRepeat.Contains("Mage (rank 10): claimed"), $"Repeat samples them again:\n{logsRepeat}");
        Assert(!Done(Two("held.json", UserB, ("RepeatOtherAccounts", true))).Logs.Contains("claimed by this client"), "Repeated only once");
        var accounts = Load(held)["accounts"]!.AsObject();
        Assert(accounts.Count == 2 && accounts.All(a => a.Key.Length == 12), $"One code per account: {accounts.ToJsonString()}");

        // Start over with all clients started together: the first resets, the others join; never while others sample.
        void Prepare(string path, bool marker, bool other)
        {
            var f = new JsonObject { ["entries"] = DoneMage() };
            if (marker)
                f["startedOverUtc"] = "2026-01-01T11:58:00Z";
            if (other)
                f["clients"] = new JsonObject { [Ghost] = Client("someone", Live, "Rogue|10") };
            File.WriteAllText(path, f.ToJsonString());
        }
        var group = At("group.json");
        Prepare(group, marker: false, other: false);
        var (_, logsFirst) = Done(Two("group.json", User, ("ResetProgress", true)));
        Assert(logsFirst.Contains("Start over: the old progress was kept as") && File.Exists(group + ".before-start-over") && Load(group)["startedOverUtc"] != null &&
               logsFirst.Contains("Mage (rank 10): claimed"), $"The first client starts over:\n{logsFirst}");
        Prepare(group, marker: true, other: true);
        var (_, logsJoin) = Done(Two("group.json", User, ("ResetProgress", true)));
        Assert(logsJoin.Contains("Start over: already done a moment ago by another client; joining.") && Status(group, "Mage|10|fixed") == "done" && !logsJoin.Contains("Mage (rank 10): claimed"),
            $"The others join the group's reset:\n{logsJoin}");
        Prepare(group, marker: true, other: false);
        Assert(Done(Two("group.json", User, ("ResetProgress", true))).Logs.Contains("Start over: already done less than 15 minutes ago; not repeated."), "A restart does not reset again");
        Prepare(group, marker: false, other: true);
        var (_, logsBusy) = Done(Two("group.json", User, ("ResetProgress", true)));
        Assert(logsBusy.Contains("Start over: not done, 1 other client(s) are sampling") && Status(group, "Mage|10|fixed") == "done", $"Never while others sample:\n{logsBusy}");

        // A damaged file: kept aside, the last good one (the backup) is used.
        var damaged = At("damaged.json");
        Done(Two("damaged.json"));
        Assert(File.Exists(damaged + ".bak"), "The file as it was is kept as the backup");
        File.WriteAllText(damaged, "{ \"entries\": {");
        var (_, logsDamaged) = Done(Two("damaged.json"));
        Assert(logsDamaged.Contains("using the backup of the last good one.") && Directory.GetFiles(_dir, "damaged.json.unreadable-*").Length == 1 && Status(damaged, "Rogue|10|fixed") == "done",
            $"A damaged file is kept and the backup used:\n{logsDamaged}");

        // The read-merge-write and the claim themselves: three processes claim units of one file at the same time.
        var hammer = At("hammer.json");
        var writer = At("WriterProbe.cs");
        const string anchor = "    private void Run()\n    {";
        var source = File.ReadAllText(Script).Replace("\r\n", "\n");
        Assert(source.Contains(anchor + "\n"), "The anchor line must exist in the script");
        File.WriteAllText(writer, source.Replace(anchor + "\n", anchor + $$"""

                for (var n = 0; n < {{ChildUnits}} * 2; n++)
                {
                    string? got = null;
                    Update(f =>
                    {
                        got = null;
                        for (var k = 0; k < {{ChildUnits}}; k++)
                        {
                            var unit = Child(Child(f, "entries"), $"U{k}");
                            if (unit["by"] != null)
                                continue;
                            unit["by"] = _clientId;
                            got = $"U{k}";
                            return;
                        }
                    });
                    if (got == null)
                        break;
                    Update(f =>
                    {
                        var unit = (JObject)f["entries"]![got]!;
                        unit["count"] = ((int?)unit["count"] ?? 0) + 1;
                        f["total"] = ((int?)f["total"] ?? 0) + 1;
                    });
                }
                return;

        """));
        var children = new[] { "Writer1", "Writer22", "Writer333" }.Select(user => StartChild(writer, hammer, user)).ToList();
        foreach (var child in children)
        {
            var output = child.StandardOutput.ReadToEndAsync();
            if (!child.WaitForExit(180_000))
            {
                child.Kill(entireProcessTree: true);
                throw new Exception("A writer process timed out.");
            }
            Assert(child.ExitCode == 0, $"A writer process failed: {output.Result}");
        }
        file = Load(hammer);
        var units = file["entries"]!.AsObject();
        var owners = units.Select(u => (string?)u.Value!["by"]).Distinct().Count();
        Assert(units.Count == ChildUnits && units.All(u => (int?)u.Value!["count"] == 1) && (int?)file["total"] == ChildUnits && file["clients"] == null,
            $"Each unit is claimed by exactly one of the 3 processes and no write is lost: {units.Count} units, total {file["total"]}, {owners} owners");

        // 8. Privacy: no account or character name in the progress files, their copies or the key; the code is keyed.
        var key = Path.Combine(_dir, "local", "SkuaSim", "class_sample.key");
        Assert(File.ReadAllBytes(key).Length == 32, "The account codes need a random 32-byte key");
        var names = new[] { User, UserB, "Writer1", "Writer22", "Writer333" };
        var written = Directory.GetFiles(_dir, "*.json*").Where(f => !f.EndsWith(".trace.jsonl")).Append(key).ToList();
        Assert(written.All(f => names.All(n => !File.ReadAllText(f).Contains(n, StringComparison.OrdinalIgnoreCase))), "No name in any file the script wrote");
        string Plain(string name) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant())))[..12].ToLowerInvariant();
        Assert(accounts.All(a => a.Key != Plain(User) && a.Key != Plain(UserB)), "The code is not a plain hash of the name");
        Console.WriteLine($"   OK: held class left alone, expired claim freed, other account skipped/repeated once, Start over once per group, damaged file recovered, " +
                          $"3 processes x {ChildUnits} units claimed once each ({owners} owners), {written.Count} files free of names");
    }

    private static Process StartChild(string script, string progress, string user)
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
        var psi = new ProcessStartInfo(host) { RedirectStandardOutput = true, UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(ClassSampleTests).Assembly.Location);
        foreach (var arg in new[] { ChildArg, script, progress, user })
            psi.ArgumentList.Add(arg);
        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start a writer process.");
    }

    public static int RunChild(SkuaInstallation installation, string script, string progress, string user)
    {
        _dir = Path.GetDirectoryName(progress)!;
        var scenario = Make(progress, 60);
        scenario.Player.Username = user;
        var report = new SimulationRunner(installation).Run(new SimulationRunOptions
        {
            ScriptPath = script, Scenario = scenario, GameDataPath = Path.Combine(_dir, "gamedata.json"),
            SharesNamedObjectsWithPc = true // the writers are real processes on one real file
        });
        Console.WriteLine($"{report.Outcome} {report.StopReason} {report.ExceptionText}\n{LogText(report)}");
        return report.Outcome == SimulationOutcome.Completed ? 0 : 1;
    }

    // ------------------------------------------------------------------ 66

    /// <summary>SmartEnhance per class (shops as the Collector captured them); below 300,000 gold the run stops with a message.</summary>
    private static void TestAutoEnhance(string tempDir)
    {
        Console.WriteLine("66. Testing the class sampler's enhancement per class and its stop when the gold runs out...");
        var liveData = _runner.FindDefaultGameDataPath();
        if (liveData == null || !File.Exists(liveData))
        {
            Console.WriteLine("   SKIPPED: no gamedata.json with the enhancement shops");
            return;
        }
        // The test catalog plus the live enhancement shops.
        var data = At("gamedata_shops.json");
        var shops = JsonNode.Parse(File.ReadAllText(liveData))!["Shops"]!.DeepClone();
        var mine = JsonNode.Parse(File.ReadAllText(_data))!.AsObject();
        mine["Shops"] = shops;
        File.WriteAllText(data, mine.ToJsonString());
        (SimulationReport Report, string Logs) Run(string name, int gold, bool enhance)
        {
            var s = Make(At(name), 240, SoloOnly.Append(("AutoEnhance", (object)enhance)).ToArray());
            s.Player.Gold = gold;
            foreach (var i in s.Inventory)
                (i.EnhancementPatternID, i.EnhancementLevel) = (1, 1);
            var report = _runner.Run(new SimulationRunOptions { ScriptPath = Script, Scenario = s, GameDataPath = data });
            Assert(report.Outcome == SimulationOutcome.Completed, $"{name}: the run must complete ({report.Outcome}: {report.StopReason} {report.ExceptionText})\n{LogText(report)}");
            return (report, LogText(report));
        }
        int Level(SimulationReport r, int id) => r.EndScenario!.Inventory.Single(i => i.Id == id).EnhancementLevel ?? 0;

        var rich = Run("enhance_rich.json", 50_000_000, true);
        Assert(Level(rich.Report, Fixed.Id) == 100 && !rich.Logs.Contains("Out of gold") && rich.Logs.Contains("All classes sampled"),
            $"The weapon is enhanced to the player's level ({Level(rich.Report, Fixed.Id)}):\n{rich.Logs}");
        var poor = Run("enhance_poor.json", 100, true);
        Assert(poor.Logs.Contains("STOPPED: Out of gold") && !poor.Logs.Contains("Testing Dummy (/classhall") && Level(poor.Report, Fixed.Id) == 1 &&
               WornClass(poor.Report, "Mage") && Worn(poor.Report, Fixed.Id), $"Without gold it stops before the first phase, gear untouched:\n{poor.Logs}");
        var off = Run("enhance_off.json", 5_000, false);
        Assert(off.Report.EndScenario!.Player.Gold == 5_000 && Level(off.Report, Fixed.Id) == 1 && off.Logs.Contains("All classes sampled"), $"Off: nothing is spent:\n{off.Logs}");
        Console.WriteLine($"   OK: enhanced for {50_000_000 - rich.Report.EndScenario!.Player.Gold:N0} gold, stopped without gold before any phase, off = untouched");
    }

    // ------------------------------------------------------------------ 74

    private static void TestGhostItem()
    {
        Console.WriteLine("74. Testing that the class sampler ignores CoreBots' ghost items (/revenant)...");
        // As CoreBots' GhostItem makes them; the first is the one Core.Join adds for /revenant, here in the worst case, as a class.
        ItemSetup Ghosted(int id, string name, string category) => new() { Id = id, Name = name, Category = category, Quantity = Rank10Cp, Description = "A Ghost Item that mimics Item ID: " + id };
        var s = Make(At("ghost.json"), 240, SoloOnly.Append(("FarmPhase", (object)true)).ToArray());
        s.Inventory = new() { Class("Mage", equipped: true), Gear(Medium, equipped: true), Gear(RaceHelm, equipped: true), Gear(Fixed),
            Ghosted(47465, "Revenant Map Bypass", "Class"), Ghosted(BankFixed.Id, BankFixed.Name, BankFixed.Category), Ghosted(PlainHelm.Id, PlainHelm.Name, PlainHelm.Category) };
        var before = s.Inventory.Count;
        var (report, logs) = Done(s);
        var phases = Phases(Load(Progress(s)));
        Assert(logs.Contains("1 classes, 1 to do") && phases.Count == 5 && phases.Values.All(r => (string?)r["status"] == "done" && (int?)r["weaponId"] == Fixed.Id) &&
               !logs.Contains("Revenant Map Bypass") && !logs.Contains(BankFixed.Name) && logs.Contains("no unboosted helm owned"),
            $"A ghost is no class, no weapon and no gear: {string.Join(", ", phases.Keys)}\n{logs}");
        Assert(report.EndScenario!.Inventory.Count >= before && report.EndScenario.Inventory.Any(i => i.Id == 47465 && !i.Equipped) && !report.EndScenario.Bank!.Any(), $"It is never worn, banked or sold:\n{logs}");

        // The same ID is a real class for who owns it (inventory or bank): sampled like any other, also after the /revenant join.
        foreach (var banked in new[] { false, true })
        {
            var owner = Make(At($"ghost_owned_{banked}.json"), 240, SoloOnly.Append(("FarmPhase", (object)true)).ToArray());
            var real = Class("Infinite Legion Dark Caster");
            real.Id = 47465;
            (banked ? owner.Bank! : owner.Inventory).Add(real);
            var (_, ownerLogs) = Done(owner);
            var keys = Phases(Load(Progress(owner))).Where(p => (string?)p.Value["status"] == "done").Select(p => p.Key).ToList();
            Assert(ownerLogs.Contains("2 classes, 2 to do") && keys.Count == 10 && keys.Count(k => k.StartsWith("Infinite Legion Dark Caster|10|fixed/")) == 5,
                $"The owned class is sampled ({(banked ? "bank" : "inventory")}): {string.Join(", ", keys)}\n{ownerLogs}");
        }

        // It appears after the /revenant join with another text than today's: still no class, because it was not owned at the start.
        const string anchor = "        if (_unboosted)\r\n            WearUnboosted();";
        var source = File.ReadAllText(Script).Replace("\r\n", "\n").Replace("\n", "\r\n");
        Assert(source.Split(anchor).Length == 2, "The probe's anchor must exist once in the script");
        var probe = At("GhostProbe.cs");
        File.WriteAllText(probe, source.Replace(anchor,
            "        Bot.Log(\"PROBE \" + IsGhost(new InventoryItem { ID = 47465, Name = \"X\", Description = \"\" }) + IsGhost(new InventoryItem { ID = 1, Name = \"Y\", Description = \"\" }));\r\n" + anchor));
        Assert(Done(Make(At("ghost_probe.json"), 240, SoloOnly), probe).Logs.Contains("PROBE TrueFalse"), "Not owned at the start: the item is a ghost whatever its text");
        Console.WriteLine("   OK: ghost class, weapon and helm ignored, /revenant fought; the real class 47465 sampled from the inventory and the bank");
    }

    // ------------------------------------------------------------------ 75

    private static void TestStoppedFight()
    {
        Console.WriteLine("75. Testing that the class sampler notices a stopped fight and does not count it...");
        // The fault of 2026-12-16 (one hit in 180 s with a target selected), made by a copy of the script that stops attacking.
        const string anchor = "            if (SawDamage(run, target))";
        var source = File.ReadAllText(Script);
        Assert(source.Split(anchor).Length == 2, "The probe's anchor line must exist once in the script");
        // Once after 10 s: the skill timer stays on but can use nothing (a skill string that waits for 0 HP) and no auto attack, the
        // target stays selected. "forever" also breaks every later attack.
        string Probe(string name, bool forever)
        {
            var text = source.Replace(anchor, "            if (run.Counted.Elapsed.TotalSeconds > 10 && run.MonsterHp.TryAdd(-1, 0)) { Bot.Skills.LoadAdvanced(\"1H<0\"); AttackAny(target); Bot.Combat.CancelAutoAttack(); }\r\n" + anchor);
            foreach (var (from, to) in forever ? new[] { ("Bot.Combat.Attack(monster.MapID);", "Bot.Combat.Attack(monster.MapID); Bot.Combat.CancelAutoAttack();") } : Array.Empty<(string, string)>())
            {
                Assert(text.Split(from).Length == 2, "The probe's anchor must exist once in the script: " + from);
                text = text.Replace(from, to);
            }
            File.WriteAllText(At(name), text);
            return At(name);
        }
        int Count(string logs) => Regex.Matches(logs, "No damage for 20 s").Count;

        var once = Make(At("stall_once.json"), 240, SoloOnly);
        var (_, logs) = Done(once, Probe("StallOnce.cs", forever: false));
        var solo = Phases(Load(Progress(once)))["Mage|10|fixed/solo"];
        var took = DateTime.Parse((string)solo["endUtc"]!, CultureInfo.InvariantCulture) - DateTime.Parse((string)solo["startUtc"]!, CultureInfo.InvariantCulture);
        Assert(Count(logs) == 1 && logs.Contains("Testing Dummy #1") && logs.Contains("skills on") && (string?)solo["status"] == "done" && (int?)solo["seconds"] == 60 &&
               (int?)solo["noDamageSeconds"] is >= 20 and <= 22 && took.TotalSeconds >= 80,
            $"Attacked again, the silent time is fought again ({took.TotalSeconds:0} s): {solo.ToJsonString()}\n{logs}");

        var always = Make(At("stall_always.json"), 240, SoloOnly);
        always.Inventory.Add(Class("Rogue"));
        var (_, logs2) = Done(always, Probe("StallAlways.cs", forever: true));
        var failed = Phases(Load(Progress(always)));
        Assert(failed.Count == 2 && failed.Values.All(r => (string?)r["status"] == "failed" && ((string)r["reason"]!).Contains("without damage") && (int?)r["seconds"] < 60) &&
               Count(logs2) == 6 && Regex.Matches(logs2, "claimed by this client").Count == 2 && logs2.Contains("Not finished yet (held by other clients or skipped): Mage, Rogue."),
            $"After 3 times in a row the phase is not done, and the run goes on: {string.Join("; ", failed.Values.Select(r => r.ToJsonString()))}\n{logs2}");
        Assert(!Load(Progress(always))["accounts"]!.AsObject().Any(a => a.Value!["done"] != null), "A failed phase is not marked as done");
        Done(always);
        Assert(Phases(Load(Progress(always))).Values.All(r => (string?)r["status"] == "done" && (int?)r["seconds"] == 60 && r["reason"] == null), "The next run does it again from the start");

        // Monsters with their real HP, dying all the time: no false alarm.
        var dying = Make(At("stall_none.json"), 240, SoloOnly.Append(("FarmPhase", (object)true)).Append(("SoloPhase", false)).ToArray());
        foreach (var (map, hp) in new[] { ("icestormunder", 4_300), ("trygve", 4_000), ("towerofdoom10", 19_810), ("revenant", 31_460) })
            foreach (var m in dying.Maps[map].Monsters)
                m.MaxHP = hp;
        var (killer, logs3) = Done(dying);
        Assert(Count(logs3) == 0 && killer.Kills > 20 && Farms.All(p => (string?)Phases(Load(Progress(dying)))["Mage|10|fixed/" + p]["status"] == "done"), $"Dying monsters are damage too ({killer.Kills} kills):\n{logs3}");
        Console.WriteLine($"   OK: one stop: attacked again, {(int?)solo["noDamageSeconds"]} s not counted; always: given up after 3, done by the next run; no false alarm in {killer.Kills} kills");
    }

    // ------------------------------------------------------------------ 76

    private static void TestVersion5Progress()
    {
        Console.WriteLine("76. Testing that the class sampler takes over a version 5 progress file...");
        // The shape of a v5.1 file (class_sample_progress.json, 2026-12-16).
        JsonObject Old(string tier, string target, int weapon = 50051, int range = 0, bool boosted = false) => new()
        {
            ["tier"] = tier, ["weaponId"] = weapon, ["weaponRange"] = range, ["weaponBoosted"] = boosted, ["target"] = target, ["map"] = "classhall", ["cell"] = "r4", ["why"] = "old",
            ["gear"] = new JsonObject(), ["mode"] = "Base", ["seconds"] = 180, ["deaths"] = 0, ["status"] = "done", ["account"] = "someone", ["scriptVersion"] = "5.1",
            ["startUtc"] = "2025-12-16T10:00:00Z", ["endUtc"] = "2025-12-16T10:03:00Z"
        };
        JsonObject Entry(string cls, string tier, params (string Phase, JsonObject Record)[] phases) =>
            new() { ["class"] = cls, ["rank"] = 10, ["tier"] = tier, ["phases"] = new JsonObject(phases.Select(p => KeyValuePair.Create(p.Phase, (JsonNode?)p.Record))) };
        var entries = new JsonObject
        {
            ["Mage|10|fixed"] = Entry("Mage", "fixed", ("solo", Old("fixed", "Testing Dummy")), ("farm", Old("fixed", "Frost Spirits")), ("hard", Old("fixed", "ULTRA Alteon")), ("regen", Old("fixed", "Testing Dummy"))),
            ["Mage|10|medium"] = Entry("Mage", "medium", ("solo", Old("medium", "Testing Dummy", 1, 35)), ("farm", Old("medium", "Frost Spirits", 1, 35))),
            // Version 5 first sent Dragonslayer to the Testing Dummy, and its hard phase here used a boosted weapon.
            ["Dragonslayer|10|fixed"] = Entry("Dragonslayer", "fixed", ("solo", Old("fixed", "Testing Dummy")), ("hard", Old("fixed", "ULTRA Alteon", boosted: true)), ("regen", Old("fixed", "Testing Dummy"))),
            // Its fixed weapon could have iRng up to 5.
            ["Rogue|10|fixed"] = Entry("Rogue", "fixed", ("solo", Old("fixed", "Testing Dummy", 2, 4)), ("hard", Old("fixed", "ULTRA Alteon", 2, 1)), ("regen", Old("fixed", "Testing Dummy", 2, 4)))
        };
        var path = At("v5.json");
        var accounts = new JsonObject { ["someone"] = new JsonObject { ["done"] = new JsonObject { ["Mage|10|fixed/solo"] = "2025-12-16T10:03:00Z" } } };
        File.WriteAllText(path, new JsonObject { ["entries"] = entries, ["accounts"] = accounts, ["weaponRanges"] = new JsonObject { ["1"] = 35 }, ["scriptVersion"] = "5.1" }.ToJsonString());
        var before = Load(path);
        var s = Make(path);
        s.Inventory.AddRange(new[] { Class("Dragonslayer"), Class("Rogue") });
        var (_, logs) = Done(s);
        var claims = Regex.Matches(logs, @"(\w+) \(rank 10\): claimed by this client; phases: ([a-z0-9, -]+)\.").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        var farms = string.Join(", ", Farms);
        Assert(claims.Count == 3 && claims["Mage"] == farms && claims["Dragonslayer"] == $"solo, {farms}, hard" && claims["Rogue"] == $"solo, {farms}",
            $"Solo, hard and HP/mana of the fixed weapon are kept, the farm rooms are new: {string.Join("; ", claims)}\n{logs}");
        var after = Load(path);
        foreach (var (key, phases) in new[] { ("Mage|10|fixed", "solo farm hard regen"), ("Mage|10|medium", "solo farm"), ("Dragonslayer|10|fixed", "regen"), ("Rogue|10|fixed", "hard regen") })
            foreach (var phase in phases.Split(' '))
                Assert(JsonNode.DeepEquals(before["entries"]![key]!["phases"]![phase], after["entries"]![key]!["phases"]![phase]), $"{key}/{phase} stays as it was");
        Assert(JsonNode.DeepEquals(before["accounts"]!["someone"], after["accounts"]!["someone"]) && JsonNode.DeepEquals(before["weaponRanges"], after["weaponRanges"]), "The rest of the file stays");
        Assert((string?)Phases(after)["Dragonslayer|10|fixed/solo"]["target"] == "Chaos Lord Alteon" && (int?)Phases(after)["Rogue|10|fixed/solo"]["weaponRange"] == Fixed.Range, "Outdated records are replaced");
        Assert(File.ReadAllText(Script).Contains("OptionsStorage = \"SkuaSimClassSample6\""), "The options of version 5 (a saved Start over) are not read");
        // Version 6.0 waited for respawns in the farm rooms: those records are outdated, its other phases are not.
        foreach (var phase in new[] { "farm-trygve", "farm-revenant", "solo", "hard" })
            after["entries"]!["Mage|10|fixed"]!["phases"]![phase]!["scriptVersion"] = "6.0";
        File.WriteAllText(path, after.ToJsonString());
        var (_, again) = Done(s);
        var redone = Regex.Matches(again, @"(\w+) \(rank 10\): claimed by this client; phases: ([a-z0-9, -]+)\.").Select(m => m.Groups[1].Value + ": " + m.Groups[2].Value).ToList();
        Assert(redone.SequenceEqual(new[] { "Mage: farm-trygve, farm-revenant" }), $"Only the farm rooms of version 6.0 are fought again: {string.Join("; ", redone)}\n{again}");
        Console.WriteLine("   OK: old records kept, only the farm rooms and 3 outdated phases fought; 6.0's farm rooms are fought again");
    }

    // ------------------------------------------------------------------ 77

    private static void TestRedo()
    {
        Console.WriteLine("77. Testing the class sampler's Redo classes option (once, for all clients)...");
        Scenario S(string redo, string user = User)
        {
            var s = Make(At("redo.json"), 240, SoloOnly.Append(("RedoClasses", (object)redo)).ToArray());
            s.Player.Username = user;
            s.Inventory.AddRange(new[] { Class("Rogue"), Class("Warrior") });
            return s;
        }
        List<string> Claims(string logs) => Regex.Matches(logs, @"(\w+) \(rank 10\): claimed by this client").Select(m => m.Groups[1].Value).ToList();
        Assert(Claims(Done(S("")).Logs).Count == 3 && Load(At("redo.json"))["redone"] == null, "Empty: nothing is done again and nothing is noted");
        var (_, logs) = Done(S("mage, Warrior ,Nobody"));
        Assert(Claims(logs).SequenceEqual(new[] { "Mage", "Warrior" }) && logs.Contains("Redo classes: mage is done again.") && logs.Contains("Redo classes: nothing is saved for a class named Nobody."),
            $"The named classes are done again:\n{logs}");
        var (_, logsAgain) = Done(S("mage, Warrior ,Nobody"));
        Assert(Claims(logsAgain).Count == 0 && logsAgain.Contains("Redo classes: mage was already set to be done again"), $"Not on every start:\n{logsAgain}");
        Assert(Claims(Done(S("Warrior, mage", UserB)).Logs).Count == 0, "Nor by another account's client");
        Assert(Claims(Done(S("Warrior, mage, Rogue")).Logs).SequenceEqual(new[] { "Rogue" }), "A name added later is done again alone");
        Done(S(""));
        Assert(Claims(Done(S("Mage")).Logs).SequenceEqual(new[] { "Mage" }), "A name taken out and given again counts again");
        Console.WriteLine("   OK: named classes once, unknown name logged, shared by the accounts, asked again after a start without it");
    }

    // ------------------------------------------------------------------ 92

    /// <summary>
    /// The mark the SkuaSim Collector reads (PLAN §3.2 item 19): phase, regen step and time only, at least every 10 s of a
    /// phase (the Collector ends a mark older than 30 s), and none after the run.
    /// </summary>
    private static void TestCollectorMark()
    {
        Console.WriteLine("92. Testing the class sampler's Collector mark (phase, regen step, time; every 10 s; cleared at the end)...");
        var variable = SkuaSim.Collector.Models.SamplerMark.EnvironmentVariable;
        var source = File.ReadAllText(Script).Replace("\r\n", "\n");
        const string sets = "Environment.SetEnvironmentVariable(SamplerMark,", markLine = "    private void Mark() => ";
        Assert(source.Contains($"private const string SamplerMark = \"{variable}\";") && Regex.Matches(source, Regex.Escape(sets)).Count == 1 && source.Contains(markLine),
            "The script writes the Collector's variable in one place");
        var probe = At("MarkProbe.cs");
        File.WriteAllText(probe, source.Replace(sets, "ProbeMark(SamplerMark,").Replace(markLine,
            "    private void ProbeMark(string name, string? value) { Environment.SetEnvironmentVariable(name, value); Bot.Log($\"MARK {value ?? \"null\"}\"); }\n" + markLine)
            .Replace("\n", "\r\n"));

        var s = Make(At("mark.json"), 240, ("FarmPhase", false), ("HardPhase", false));
        var (_, logs) = Done(s, probe);
        var values = logs.Split('\n').Where(l => l.StartsWith("MARK ", StringComparison.Ordinal)).Select(l => l["MARK ".Length..].Trim()).ToList();
        Assert(values.Count > 10 && values[^1] == "null", $"Marks are written and the last one clears it ({values.Count}):\n{logs}");
        Assert(Environment.GetEnvironmentVariable(variable) == null, "Nothing is left in the process after the run");
        foreach (var value in values)
            Assert(!value.Contains(User, StringComparison.OrdinalIgnoreCase) && !value.Contains("Mage", StringComparison.OrdinalIgnoreCase), $"No name in a mark: {value}");

        var parsed = new List<(string Phase, string Step, DateTime Stamp)>();
        string? previousPhase = null;
        DateTime? previousStamp = null;
        foreach (var value in values)
        {
            if (value == "null")
            {
                previousPhase = null;
                continue;
            }
            Assert(SkuaSim.Collector.Models.SamplerMark.TryParse(value, out var phase, out var step, out var stamp), $"The Collector accepts every mark: {value}");
            if (previousPhase == phase && previousStamp is { } before)
                Assert(stamp >= before && (stamp - before).TotalMilliseconds <= 10_000, $"At most 10 s between two marks of a phase: {before:O} -> {stamp:O} ({phase}/{step})");
            parsed.Add((phase, step, stamp));
            previousPhase = phase;
            previousStamp = stamp;
        }
        var phases = parsed.Select(p => p.Phase).Distinct().ToList();
        Assert(phases.SequenceEqual(new[] { "solo", "regen" }), $"Solo then regen: {string.Join(",", phases)}");
        var steps = parsed.Where(p => p.Phase == "regen" && p.Step.Length > 0).Select(p => p.Step).Distinct().ToList();
        Assert(steps.SequenceEqual(new[] { "autoOnly", "combatNoAttack", "idle", "manualRest", "restPackets" }), $"Each regen step marks in order: {string.Join(",", steps)}");
        Assert(parsed.Where(p => p.Phase == "solo").All(p => p.Step.Length == 0), "No step outside regen");
        Console.WriteLine($"   OK: {values.Count} marks, solo and regen, 5 regen steps, at most 10 s apart, cleared at the end");
    }

    // ------------------------------------------------------------------ 101-103

    /// <summary>
    /// A copy of the sampler that meets Skua's real skill timer (VibeSkua ScriptSkill.cs, read 2026-12-24), which the simulator does
    /// not have: Stop comes back at once but the timer ends <paramref name="lateSeconds"/> later, and a start until then does nothing.
    /// CoreBots' EquipClass goes through the same rule. Each fight look counts whether the rotation really runs; the counts are
    /// logged per phase ("SKILLS phase on/off"). <paramref name="inFight"/> is run at each look, before the script's own check.
    /// </summary>
    private static string SkuaTimerProbe(string name, double lateSeconds, string inFight = "")
    {
        var text = File.ReadAllText(Script).Replace("\r\n", "\n");
        void Put(string anchor, string replacement, int times = 1)
        {
            Assert(text.Split(anchor).Length == times + 1, $"The probe's anchor must exist {times} time(s) in the script: {anchor}");
            text = text.Replace(anchor, replacement);
        }
        Put("            run.WasAlive = true;\n            if (!InRoom(target.Map)", "            run.WasAlive = true;\n            SkuaTimer.Look();\n            " + inFight + "\n            if (!InRoom(target.Map)");
        Put("        record[\"status\"] = status;", "        Bot.Log($\"SKILLS {phase} {SkuaTimer.On}/{SkuaTimer.Off}\"); SkuaTimer.On = SkuaTimer.Off = 0;\n        record[\"status\"] = status;");
        text = text.Replace("Bot.Skills.", "SkuaTimer.").Replace("Core.EquipClass(", "SkuaTimer.EquipClass(");
        text += $$"""

            public static class SkuaTimer
            {
                private static IScriptInterface Bot => IScriptInterface.Instance;
                private static readonly Stopwatch Clock = Stopwatch.StartNew();
                private static TimeSpan _ends = TimeSpan.Zero;
                public static int On, Off;
                private static bool Ending => Clock.Elapsed < _ends;
                public static bool TimerRunning => Bot.Skills.TimerRunning || Ending;
                public static void Look() { if (Bot.Skills.TimerRunning) On++; else Off++; }
                public static void Die() => Bot.Skills.Pause(); // the simulator's executor goes off; target and auto attack stay
                public static void Start() { if (!TimerRunning) Bot.Skills.Start(); }
                public static void Stop()
                {
                    if (Bot.Skills.TimerRunning)
                        _ends = Clock.Elapsed + TimeSpan.FromSeconds({{lateSeconds.ToString(CultureInfo.InvariantCulture)}});
                    Bot.Skills.Stop();
                }
                public static void EquipClass(ClassType type)
                {
                    CoreBots.Instance.EquipClass(type);
                    if (Ending)
                        Bot.Skills.Stop(); // its StartAdvanced loaded the rotation, but the start did nothing
                }
            }
            """.Replace("\r\n", "\n");
        File.WriteAllText(At(name), text.Replace("\n", "\r\n"));
        return At(name);
    }

    /// <summary>"phase" -> fight looks with and without the rotation, as <see cref="SkuaTimerProbe"/> logs them.</summary>
    private static Dictionary<string, (int On, int Off)> SkillLooks(string logs) =>
        Regex.Matches(logs, @"SKILLS (\S+) (\d+)/(\d+)").ToDictionary(m => m.Groups[1].Value, m => (int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)));

    /// <summary>The start of a phase waits until the timer of the phase before ended; one that never ends gives no good phase.</summary>
    private static void TestLateSkillStop()
    {
        Console.WriteLine("101. Testing that the class sampler's rotation starts although Skua's skill timer ends late after a stop...");
        // 12 s: the wait of a WaitForCooldown rotation (100 x 100 ms and the game calls).
        var late = Make(At("skills_late.json"), 240);
        var (_, logs) = Done(late, SkuaTimerProbe("SkillsLate.cs", 12));
        var looks = SkillLooks(logs);
        var phases = Phases(Load(Progress(late)));
        Assert(looks.Count == 7 && looks.All(l => l.Value.On > 0 && l.Value.Off == 0), $"The rotation runs in every fight look: {string.Join(", ", looks.Select(l => $"{l.Key} {l.Value.On}/{l.Value.Off}"))}\n{logs}");
        Assert(phases.Count == 7 && phases.Values.All(r => (string?)r["status"] == "done" && r["skillStops"] == null && r["reason"] == null), $"All done without a lost start: {string.Join("; ", phases.Values.Select(r => r.ToJsonString()))}");

        // Never (CoreBots' SetOptions started the skills once, so the first phase has the fault too): no phase counts, the run still ends.
        var never = Make(At("skills_never.json"), 240, ("HardPhase", false));
        var (_, logs2) = Done(never, SkuaTimerProbe("SkillsNever.cs", 1_000_000));
        var stuck = Phases(Load(Progress(never)));
        Assert(stuck.Count == 6 && stuck.Values.All(r => (string?)r["status"] == "failed" && ((string)r["reason"]!).Contains("could not be started") && (int?)r["seconds"] == 0) &&
               logs2.Contains("Skua's skill timer still runs 90 s after its stop"), $"A rotation that cannot start is no good phase: {string.Join("; ", stuck.Select(r => r.Key + " " + r.Value["status"] + " " + r.Value["reason"]))}\n{logs2}");
        Console.WriteLine($"   OK: timer ends 12 s late: rotation on in all 7 phases; never ends: {stuck.Count} phases failed, not done");
    }

    // ------------------------------------------------------------------ 102

    /// <summary>A skill timer that ends in the fight is started again and the time without skills is fought again.</summary>
    private static void TestSkillsDieInFight()
    {
        Console.WriteLine("102. Testing that the class sampler starts skills that stop in the middle of a fight...");
        const string at10 = "if (run.Counted.Elapsed.TotalSeconds > 10 && run.MonsterHp.TryAdd(-1, 0)) SkuaTimer.Die();";
        var once = Make(At("skills_die.json"), 240, SoloOnly);
        var (_, logs) = Done(once, SkuaTimerProbe("SkillsDie.cs", 0, at10));
        var solo = Phases(Load(Progress(once)))["Mage|10|fixed/solo"];
        var looks = SkillLooks(logs)["solo"];
        Assert((string?)solo["status"] == "done" && (int?)solo["seconds"] == 60 && (int?)solo["skillStops"] == 1 && (double?)solo["noSkillsSeconds"] is >= 0 and < 2 && solo["noDamageSeconds"] == null && looks.Off == 0 &&
               looks.On > 200 && Regex.Matches(logs, "The skills were off in the fight").Count == 1, $"Started again at once ({looks}): {solo.ToJsonString()}\n{logs}");

        // Dies again and again: given up, not done; the next run does it.
        var always = Make(At("skills_die_always.json"), 240, SoloOnly);
        var (_, logs2) = Done(always, SkuaTimerProbe("SkillsDieAlways.cs", 0, "SkuaTimer.Die();"));
        var failed = Phases(Load(Progress(always)))["Mage|10|fixed/solo"];
        Assert((string?)failed["status"] == "failed" && (int?)failed["skillStops"] == 3 && (int?)failed["seconds"] < 60 && ((string)failed["reason"]!).Contains("skills stopped 3 times") && logs2.Contains("3 times in a row, given up"),
            $"After 3 times in a row the phase is not done: {failed.ToJsonString()}\n{logs2}");
        Done(always);
        Assert((string?)Phases(Load(Progress(always)))["Mage|10|fixed/solo"]["status"] == "done", "The next run does it again");

        // Deaths leave the timer on in Skua: they are no skill stop.
        Console.WriteLine($"   OK: one stop: started again, {(double?)solo["noSkillsSeconds"]} s not counted, phase done; always: failed after 3");
    }

    // ------------------------------------------------------------------ 103

    /// <summary>The phases version 6.2 fought without skills are done again, every other finished phase stays.</summary>
    private static void TestSkillLessRecords()
    {
        Console.WriteLine("103. Testing that the class sampler repeats exactly the phases version 6.2 fought without skills...");
        JsonObject Record(string phase, string version) => new()
        {
            ["weaponId"] = Fixed.Id, ["weaponRange"] = Fixed.Range, ["target"] = phase switch
            {
                "solo" => "Testing Dummy", "hard" => "ULTRA Alteon", "regen" => "Boss Dummy", "farm-icestormunder" => "Frost Spirits",
                "farm-trygve" => "Blood Eagles", "farm-towerofdoom10" => "Dreadrooms", _ => "Forgotten Souls"
            },
            ["gear"] = new JsonObject(), ["mode"] = "Base", ["seconds"] = 300, ["deaths"] = 0, ["status"] = "done", ["account"] = "someone", ["scriptVersion"] = version,
            ["startUtc"] = "2025-12-22T10:00:00Z", ["endUtc"] = "2025-12-22T10:05:00Z"
        };
        var all = Farms.Prepend("solo").Append("hard").Append("regen").ToArray();
        // The 22 phases without skills in the Collector's data of 2026-12-24 (class spelling of class_sample_progress.json).
        var expected = new Dictionary<string, string>
        {
            ["Vindicator Of They"] = "farm-icestormunder", ["Doom Metal Necro"] = "hard",
            ["Phantasm Chronomancer"] = "farm-revenant", ["The Collector"] = "farm-revenant", ["ShadowStalker of Time"] = "farm-revenant"
        };
        foreach (var c in new[] { "Chaos Shaper", "Chrono Assassin", "Exalted Harbinger", "Flame Dragon Warrior", "Immortal Chronomancer", "Yami no Ronin", "Bard" })
            expected[c] = "farm-trygve";
        foreach (var c in new[] { "Chrono DataKnight", "Dark Legendary Hero", "Exalted Soul Cleaver", "Hollowborn Vindicator", "Legion SwordMaster Assassin", "Lycan", "Master Ranger", "Mythic Elemental Warrior", "Naval Commander", "TimeKeeper" })
            expected[c] = "farm-towerofdoom10";

        List<string> Redone(string file, string version, bool fight)
        {
            var path = At(file);
            var entries = new JsonObject();
            foreach (var c in expected.Keys.Append("Mage"))
                entries[$"{c}|10|fixed"] = new JsonObject
                {
                    ["class"] = c, ["rank"] = 10, ["tier"] = "fixed",
                    ["phases"] = new JsonObject(all.Select(p => KeyValuePair.Create(p, (JsonNode?)Record(p, version))))
                };
            File.WriteAllText(path, new JsonObject { ["entries"] = entries }.ToJsonString());
            var before = Phases(Load(path));
            var s = Make(path, 600);
            s.Inventory.AddRange(expected.Keys.Select(c => Class(c)));
            var (_, logs) = Done(s);
            var after = Phases(Load(path));
            var changed = before.Keys.Where(k => !JsonNode.DeepEquals(before[k], after[k])).ToList();
            Assert(after.Count == before.Count && changed.All(k => (string?)after[k]["scriptVersion"] == "6.3" && (string?)after[k]["status"] == "done"), $"Repeated records are replaced by good ones: {string.Join(", ", changed)}\n{logs}");
            Assert(changed.Count > 0 == fight, $"{version}: {string.Join(", ", changed)}\n{logs}");
            return changed;
        }
        var redone = Redone("skills_62.json", "6.2", fight: true);
        Assert(expected.Count == 22 && redone.ToHashSet().SetEquals(expected.Select(p => $"{p.Key}|10|fixed/{p.Value}")), $"Exactly the 22 listed phases: {string.Join(", ", redone)}");
        Redone("skills_63.json", "6.3", fight: false); // their new records count
        Console.WriteLine($"   OK: {redone.Count} phases of 6.2 done again, the other {23 * 7 - redone.Count} kept; their 6.3 records count");
    }
}
