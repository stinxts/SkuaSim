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
/// 59-66. The class sampler v5 (tools/skua/SkuaSim_ClassSample.cs, PLAN §3.2 item 16), run for real in the simulator. The
/// simulator runs one client at a time, so another client is a prepared record in the progress file, or (for the shared file
/// itself) other processes. <c>SKUASIM_CORE_ONLY=sampler</c> runs only these.
/// </summary>
internal static class ClassSampleTests
{
    public const string ChildArg = "--class-sample-writer";
    private const string User = "SecretSampler", UserB = "OtherSecretOne", Ghost = "0123456789ab";
    private const int Rank10Cp = 302_500; // CP of rank 10: units are keyed "class|rank|test" from the item's CP
    private const int ChildUnits = 30;
    private const string Live = "2026-01-01T12:04:00Z", Expired = "2026-01-01T11:54:00Z"; // runs start at 12:00, a client counts for 5 min

    private sealed record Item(int Id, string Name, string Category, int? Range = null, string? Meta = null);

    // The test catalog: ItemRange is the iRng the client's item objects carry.
    private static readonly Item Fixed = new(990701, "Zz Fixed Blade", "Sword", 3), Medium = new(990702, "Zz Medium Blade", "Sword", 33),
        High = new(990703, "Zz High Blade", "Sword", 90), BankFixed = new(990704, "Zz Bank Dagger", "Dagger", 1),
        BankMedium = new(990705, "Zz Bank Staff", "Staff", 38), LoreScroll = new(990706, "Zz Goblin Lore Scroll", "Staff", 0),
        TempWeapon = new(990707, "Zz Temp Axe", "Axe", 0), MemberWeapon = new(990708, "Zz Member Axe", "Axe", 2),
        BoostedSword = new(990709, "Zz Mighty Sword", "Sword", 34, "dmgAll:1.30"), BoostedHigh = new(990713, "Zz Mighty Polearm", "Polearm", 120, "dmgAll:1.51"),
        RaceHelm = new(990710, "Zz Undead Helm", "Helm", null, "Undead:1.20"), PlainHelm = new(990711, "Zz Plain Helm", "Helm"),
        GoldCape = new(990712, "Zz Gold Cape", "Cape", null, "gold:1.30");
    private static readonly Item[] Catalog = { Fixed, Medium, High, BankFixed, BankMedium, LoreScroll, TempWeapon, MemberWeapon, BoostedSword, BoostedHigh, RaceHelm, PlainHelm, GoldCape };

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
        _dir = Path.Combine(tempDir, "class_sample_v5");
        Directory.CreateDirectory(_dir);
        using var local = new LocalAppDataScope(Path.Combine(_dir, "local"));
        _data = Path.Combine(_dir, "gamedata.json");
        File.WriteAllText(_data, System.Text.Json.JsonSerializer.Serialize(new
        {
            SchemaVersion = SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion,
            Items = Catalog.ToDictionary(i => i.Id.ToString(), i => new
            {
                ID = i.Id, i.Name, i.Category, ItemGroup = i.Range != null ? "Weapon" : "None", ItemRange = i.Range, Meta = i.Meta ?? ""
            })
        }));
        TestFullRun();
        TestWeaponChoice();
        TestStartInHouse();
        TestBoostedGear();
        TestRaceTargets();
        TestRotations();
        TestSeveralClients();
        TestAutoEnhance(tempDir);
    }

    // ------------------------------------------------------------------ helpers

    private static string Script => CoreTests.RepoFile("tools", "skua", "SkuaSim_ClassSample.cs");
    private static string At(string name) => Path.Combine(_dir, name);

    private static ItemSetup Gear(Item i, bool equipped = false) =>
        new() { Name = i.Name, Id = i.Id, Category = i.Category, Equipped = equipped, Meta = i.Meta };

    private static ItemSetup Class(string name, bool equipped = false, string? description = null) =>
        new() { Name = name, Category = "Class", Quantity = Rank10Cp, Equipped = equipped, Description = description };

    /// <summary>
    /// A level 100 free account in battleon wearing Mage and the fixed weapon, the five maps of the script's target table as the
    /// Collector captured them (cells, MonMapIDs 1.. in list order), 1-minute phases, nobody dies unless a test says so.
    /// </summary>
    private static Scenario Make(string progress, double maxMinutes = 240, params (string Name, object Value)[] options)
    {
        MonsterSetup Mon(string name, string cell, int count, int? id = null, int level = 60) =>
            new() { Name = name, Cell = cell, Id = id, Count = count, MaxHP = 50_000_000, Level = level };
        var s = new Scenario
        {
            Name = "Class sample v5 test",
            Player = new PlayerSetup { Username = User, Level = 100, Gold = 0, IsMember = false, Class = "Mage", ClassRank = 10, InventorySlots = 40, BankSlots = 30, Invulnerable = true },
            Location = new LocationSetup { Map = "battleon", Cell = "Enter", Pad = "Spawn" },
            Inventory = new() { Class("Mage", equipped: true), Gear(Fixed, equipped: true), Gear(Medium), Gear(High) },
            Bank = new(),
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["classhall"] = new MapSetup
                {
                    Cells = new() { "Enter", "Wait", "r2", "r3", "r4", "r4c", "r4d", "r4e", "r4f", "r4g", "r4h", "Cut1", "Blank" },
                    Monsters = new() { new() { Name = "Testing Dummy", Cell = "r4", Id = 4494, Count = 1, MaxHP = 100_000_000, Level = 75 } }
                },
                ["swordhavenfalls"] = new MapSetup { Cells = new() { "Enter", "r10" }, Monsters = new() { Mon("Chaos Lord Alteon", "r10", 1) } },
                ["icestormunder"] = new MapSetup { Cells = new() { "Enter", "r2" }, Monsters = new() { Mon("Frost Spirit", "r2", 15) } },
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

    /// <summary>One account, 3 classes (one in the bank): 3 weapon tests x (solo, farm, hard) + HP/mana once; then a resume.</summary>
    private static void TestFullRun()
    {
        Console.WriteLine("59. Testing the class sampler v5: a full run of one account with 3 classes, records, resume, Rest packets, no long idle...");
        var source = File.ReadAllText(Script);
        // Every map of the target table must be a Collector bench map, or its fights never reach the bench rooms.
        var maps = Regex.Matches(source, "new\\(\"(?:solo|farm|hard)\", \"([a-z0-9]+)\"").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert(maps.Count == 5 && maps.All(m => SkuaSim.Collector.Models.CapturedBenchRoom.BenchMaps.Contains(m)),
            $"The 5 target maps of the script must all be Collector bench maps: {string.Join(",", maps)}");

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
        Assert(logs.Contains("Version 5.1: 3 classes, 3 to do; 10 phases of 1 min per class") && logs.Contains("[ClassSample] All classes sampled."),
            $"Plan and end are logged:\n{logs}");
        var expected = new[] { "Mage", "Rogue", "Warrior" }.SelectMany(c => new[] { ("fixed", Fixed), ("medium", Medium), ("high", High) }
            .SelectMany(t => (t.Item1 == "fixed" ? new[] { "solo", "farm", "hard", "regen" } : new[] { "solo", "farm", "hard" }).Select(p => (Key: $"{c}|10|{t.Item1}/{p}", Tier: t.Item1, Weapon: t.Item2)))).ToList();
        Assert(expected.Count == 30 && phases.Count == 30 && expected.All(e => phases.ContainsKey(e.Key)),
            $"30 phase records (3 classes x (3 tests x 3 + 1)): {string.Join(", ", phases.Keys)}");
        foreach (var (key, tier, weapon) in expected)
        {
            var r = phases[key];
            Assert((string?)r["status"] == "done" && (string?)r["tier"] == tier && (int?)r["weaponId"] == weapon.Id && (int?)r["weaponRange"] == weapon.Range &&
                   r["target"] != null && r["mode"] != null && (int?)r["seconds"] >= (key.EndsWith("/regen") ? 1 : 60) && r["deaths"] != null && r["startUtc"] != null && r["endUtc"] != null,
                $"{key}: done, with tier, weapon ID, iRng, target, mode, time and deaths: {r.ToJsonString()}");
        }
        // Every class does its three weapon tests before the next class starts.
        var order = phases.Values.OrderBy(r => (string)r["startUtc"]!, StringComparer.Ordinal).Select(r => phases.First(p => p.Value == r).Key.Split('/')[0]).ToList();
        var units = order.Where((u, i) => i == 0 || order[i - 1] != u).ToList();
        Assert(units.SequenceEqual(new[] { "Mage", "Rogue", "Warrior" }.SelectMany(c => new[] { $"{c}|10|fixed", $"{c}|10|medium", $"{c}|10|high" })),
            $"All weapons of a class before the next class: {string.Join(", ", units)}\n{logs}");
        var regen = phases["Mage|10|fixed/regen"]["steps"]!.AsObject();
        Assert(regen.Select(p => p.Key).SequenceEqual(new[] { "autoOnly", "combatNoAttack", "idle", "manualRest", "restPackets" }) &&
               regen.All(p => (string?)p.Value!["end"] is "time" or "full"), $"The HP/mana phase has its 5 steps: {regen.ToJsonString()}");
        Assert(logs.Contains("PROBE rest=True"), $"Rest packets are back on after every stop handler:\n{logs}");
        Assert(WornClass(report, "Mage") && Worn(report, Fixed.Id), "The class and weapon worn before the run are back on");
        Assert(!report.EndScenario!.Inventory.Any(i => i.Id is 990702 or 990703 && i.Equipped), "Only the original weapon is worn at the end");
        Assert(file["clients"] == null, $"The client's record is gone at the end: {file["clients"]?.ToJsonString()}");
        var rooms = Regex.Matches(logs, @"Joined (classhall|icestormunder|alteonbattle)-(\d{6})\.").Count;
        Assert(rooms >= 3, $"Every phase is in a private room map-<6 digits>:\n{logs}");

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
        again.Inventory = report.EndScenario.Inventory;
        again.Bank = report.EndScenario.Bank;
        var (resumed, logs2) = Done(again);
        Assert(logs2.Contains("3 classes, 0 to do") && logs2.Contains("All classes sampled.") && !logs2.Contains("claimed by this client") && resumed.VirtualDuration < TimeSpan.FromMinutes(2),
            $"A second run skips everything done:\n{logs2}");
        Console.WriteLine($"   OK: 30 phases with tier/weapon/iRng/target/mode/time/deaths, gear back, Rest packets back, longest idle {longest.Gap / 1000.0:0.#} s, resume skipped all, maps {string.Join(",", maps)}");
    }

    // ------------------------------------------------------------------ 60

    private static void TestWeaponChoice()
    {
        Console.WriteLine("60. Testing the class sampler's weapon tests: fixed/medium/high by iRng, inventory and bank, never lore scrolls or unwearable items...");
        var s = Make(At("weapons.json"), 240, SoloOnly);
        s.Inventory.AddRange(new[] { Gear(LoreScroll), Gear(MemberWeapon), Gear(BoostedSword), Gear(BoostedHigh) });
        s.Inventory.Add(new ItemSetup { Name = TempWeapon.Name, Id = TempWeapon.Id, Category = TempWeapon.Category, Temp = true });
        s.Inventory.Single(i => i.Id == MemberWeapon.Id).Member = true;
        s.Bank!.AddRange(new[] { Gear(BankFixed), Gear(BankMedium) });
        var (report, logs) = Done(s);
        var phases = Phases(Load(Progress(s)));
        int WeaponOf(string tier) => (int)phases[$"Mage|10|{tier}/solo"]["weaponId"]!;
        Assert(WeaponOf("fixed") == BankFixed.Id && WeaponOf("medium") == Medium.Id && WeaponOf("high") == High.Id,
            $"fixed = lowest iRng (bank, 1), medium = nearest 35 unboosted (33, not the boosted 34), high = highest unboosted (90, not the boosted 120): " +
            $"{WeaponOf("fixed")}/{WeaponOf("medium")}/{WeaponOf("high")}\n{logs}");
        var never = new[] { LoreScroll, TempWeapon, MemberWeapon };
        Assert(never.All(w => !logs.Contains(w.Name) && phases.Values.All(r => (int?)r["weaponId"] != w.Id)), $"Lore scrolls, temporary and member-only weapons are never chosen:\n{logs}");
        var bank = report.EndScenario!.Bank!;
        Assert(bank.Any(i => i.Id == BankFixed.Id) && bank.Any(i => i.Id == BankMedium.Id) && !report.EndScenario.Inventory.Any(i => i.Id is 990704 or 990705) && Worn(report, Fixed.Id),
            $"Bank weapons are back in the bank, the original weapon is worn:\n{logs}");

        // Bank off: the inventory's lowest range is the fixed weapon.
        var noBank = Make(At("weapons_nobank.json"), 240, SoloOnly.Append(("BankWeapons", (object)false)).ToArray());
        noBank.Bank!.Add(Gear(BankFixed));
        Done(noBank);
        Assert((int)Phases(Load(Progress(noBank)))["Mage|10|fixed/solo"]["weaponId"]! == Fixed.Id, "With bank weapons off the bank is not used");

        // A missing range skips only that test.
        var onlyFixed = Make(At("weapons_fixed.json"), 240, SoloOnly);
        onlyFixed.Inventory.RemoveAll(i => i.Id is 990702 or 990703);
        var (_, logs3) = Done(onlyFixed);
        var keys = Phases(Load(Progress(onlyFixed))).Keys.ToList();
        Assert(logs3.Contains("No medium weapon (iRng 20 to 60, nearest 35)") && logs3.Contains("No high weapon (iRng 80 or more, the highest)") &&
               keys.SequenceEqual(new[] { "Mage|10|fixed/solo" }) && logs3.Contains("All classes sampled (no weapon for the medium and high weapon tests: skipped)."),
            $"A missing weapon range skips only that test (and the class is not finished): {string.Join(",", keys)}\n{logs3}");
        Console.WriteLine("   OK: bank fixed weapon, unboosted medium/high preferred, lore scroll/temp/member never chosen, bank weapons banked again, bank off respected, missing ranges skipped");
    }

    // ------------------------------------------------------------------ 61

    private static void TestStartInHouse()
    {
        Console.WriteLine("61. Testing the class sampler started in a house: gear is changed only in a private /classhall room...");
        var s = Make(At("house.json"), 240, SoloOnly);
        s.Location = new LocationSetup { Map = "house", Cell = "Enter", Pad = "Spawn" };
        s.Inventory.Add(Class("Rogue"));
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
        var (stopped, logsStop) = Sim(Boosted("boosted_stop.json", 2));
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
        Console.WriteLine("   OK: race helm swapped, gold cape kept, unboosted medium weapon used, all back after the end, a stop and a killed run");
    }

    // ------------------------------------------------------------------ 63

    private static void TestRaceTargets()
    {
        Console.WriteLine("63. Testing the class sampler's targets by race bonus, the hard phase ending at a death, and an unreachable target...");
        string[] Targets(string cls, string name, Action<Scenario>? change = null)
        {
            var s = Make(At(name), 240, ("RegenPhase", false));
            s.Inventory.RemoveAll(i => i.Id is 990702 or 990703);
            (s.Inventory[0].Name, s.Player.Class) = (cls, cls);
            change?.Invoke(s);
            Done(s);
            return Phases(Load(Progress(s))).OrderBy(p => p.Key).Select(p => $"{p.Key.Split('/')[1]}:{p.Value["target"]}:{p.Value["status"]}").ToArray();
        }
        var plain = Targets("Mage", "targets_plain.json");
        Assert(plain.SequenceEqual(new[] { "farm:Frost Spirits:done", "hard:ULTRA Alteon:done", "solo:Testing Dummy:done" }), "No bonus: " + string.Join(", ", plain));
        // Real class names: the bonus is in a passive, which the class item does not show.
        foreach (var name in new[] { "Dragonslayer", "Dragonslayer General" })
        {
            var dragon = Targets(name, $"targets_{name.Replace(" ", "")}.json");
            Assert(dragon.SequenceEqual(new[] { "farm:Frost Spirits:done", "hard:ULTRA Alteon:done", "solo:Chaos Lord Alteon:done" }), $"{name} (Dragonkin): " + string.Join(", ", dragon));
        }
        var human = Targets("PaladinSlayer", "targets_human.json");
        Assert(human.SequenceEqual(new[] { "farm:Frost Spirits:done", "hard:ULTRA Sepulchure:done", "solo:Testing Dummy:done" }), "PaladinSlayer (Human): " + string.Join(", ", human));

        // Version 5 sent Dragonslayer to the Testing Dummy: only that phase is done again, and its record is replaced.
        var redoPath = At("targets_redo.json");
        JsonObject Old(string target) => new() { ["status"] = "done", ["seconds"] = 60, ["target"] = target, ["startUtc"] = "old" };
        File.WriteAllText(redoPath, new JsonObject { ["entries"] = new JsonObject { ["Dragonslayer|10|fixed"] = new JsonObject { ["phases"] = new JsonObject
            { ["solo"] = Old("Testing Dummy"), ["farm"] = Old("Frost Spirits"), ["hard"] = Old("ULTRA Alteon") } } } }.ToJsonString());
        Targets("Dragonslayer", "targets_redo.json");
        var redone = Phases(Load(redoPath));
        Assert((string?)redone["Dragonslayer|10|fixed/solo"]["target"] == "Chaos Lord Alteon" && (string?)redone["Dragonslayer|10|fixed/solo"]["startUtc"] != "old" &&
               (string?)redone["Dragonslayer|10|fixed/farm"]["startUtc"] == "old" && (string?)redone["Dragonslayer|10|fixed/hard"]["startUtc"] == "old",
            "Only the fight against the wrong target is done again: " + string.Join("; ", redone.Select(p => $"{p.Key} {p.Value["target"]} {p.Value["startUtc"]}")));
        // The boss is not where the table says: logged, skipped, the other phases run.
        var missing = Targets("Mage", "targets_missing.json", s => s.Maps["alteonbattle"].Monsters[0].Cell = "Elsewhere");
        Assert(missing.SequenceEqual(new[] { "farm:Frost Spirits:done", "hard:ULTRA Alteon:skipped", "solo:Testing Dummy:done" }), "Unreachable: " + string.Join(", ", missing));
        var reason = (string?)Phases(Load(At("targets_missing.json")))["Mage|10|fixed/hard"]["reason"];
        Assert(reason?.Contains("not in cell Enter") == true, $"The reason is recorded: {reason}");

        // A mortal player: the hard phase ends at the first death and records when.
        var mortal = Make(At("targets_death.json"), 240, ("RegenPhase", false), ("SoloPhase", false), ("FarmPhase", false));
        mortal.Player.Invulnerable = false;
        mortal.Player.Level = 1;
        mortal.Inventory.RemoveAll(i => i.Id is 990702 or 990703);
        var (deathRun, deathLogs) = Done(mortal);
        var hard = Phases(Load(Progress(mortal)))["Mage|10|fixed/hard"];
        var died = deathRun.Deaths > 0;
        if (died)
            Assert((int?)hard["deaths"] == 1 && hard["firstDeathSeconds"] != null && (string?)hard["status"] == "done" && ((string?)hard["reason"])!.StartsWith("died after"),
                $"The hard phase ends at the first death: {hard.ToJsonString()}\n{deathLogs}");
        Console.WriteLine($"   OK: dummy/spirits/Alteon, Chaos Lord Alteon for the Dragonslayers, Sepulchure for PaladinSlayer, wrong target done again, unreachable skipped{(died ? $", hard phase ended at a death after {hard["firstDeathSeconds"]} s" : ", (the level 1 player did not die: death check not exercised)")}");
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
        s.Inventory.RemoveAll(i => i.Id is 990702 or 990703);
        s.Inventory.AddRange(new[] { Class(withFarm), Class(baseOnly) });
        var (_, logs) = Done(s);
        var phases = Phases(Load(Progress(s)));
        string Mode(string c, string p) => (string)phases[$"{c}|10|fixed/{p}"]["mode"]!;
        Assert(Mode(withFarm, "solo") == "Base" && Mode(withFarm, "farm") == "Farm" && Mode(baseOnly, "solo") == "Base" && Mode(baseOnly, "farm") == "Base",
            $"{withFarm}: Base/Farm, {baseOnly}: Base/Base: {Mode(withFarm, "solo")}/{Mode(withFarm, "farm")}, {Mode(baseOnly, "solo")}/{Mode(baseOnly, "farm")}");
        Assert(logs.Contains($"{withFarm} (rank 10), fixed weapon, farm: Frost Spirits") && logs.Contains("s, Farm rotation."), $"The mode is logged:\n{logs}");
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
            s.Inventory.RemoveAll(i => i.Id is 990702 or 990703);
            s.Inventory.Add(Class("Rogue"));
            return s;
        }
        JsonObject Client(string account, string utc, string unit) => new() { ["account"] = account, ["utc"] = utc, ["unit"] = unit, ["phase"] = "solo" };
        JsonObject DoneMage() => new() { ["Mage|10|fixed"] = new JsonObject { ["phases"] = new JsonObject { ["solo"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 } } } };
        string Status(string path, string unit) => (string?)Load(path)["entries"]?[unit]?["phases"]?["solo"]?["status"] ?? "-";

        // A live client holds Mage: this one does Rogue only and leaves Mage to it.
        var held = At("held.json");
        File.WriteAllText(held, new JsonObject { ["clients"] = new JsonObject { [Ghost] = Client("someone", Live, "Mage|10|fixed") } }.ToJsonString());
        var (_, logs1) = Done(Two("held.json"));
        Assert(logs1.Contains("Mage / 10 is being sampled by another client; left to it.") && logs1.Contains("Rogue (rank 10): claimed by this client; weapon tests: fixed.") &&
               !logs1.Contains("Mage (rank 10): claimed") && Status(held, "Rogue|10|fixed") == "done" && Status(held, "Mage|10|fixed") == "-" &&
               logs1.Contains("Nothing left for this client (no weapon for the medium and high weapon tests: skipped). Not finished yet (held by other clients or skipped): Mage.") && Load(held)["clients"]?[Ghost] != null,
            $"Two clients never hold the same class:\n{logs1}");
        // The same with a claim of the whole class, as this version writes it.
        var whole = At("held_class.json");
        File.WriteAllText(whole, new JsonObject { ["clients"] = new JsonObject { [Ghost] = Client("someone", Live, "Mage|10") } }.ToJsonString());
        Assert(Done(Two("held_class.json")).Logs.Contains("Mage / 10 is being sampled by another client; left to it.") && Status(whole, "Mage|10|fixed") == "-", "A claimed class is held for all its weapon tests");
        // That client stopped: its claim expires and this one finishes Mage.
        var file = Load(held);
        file["clients"]![Ghost]!["utc"] = Expired;
        File.WriteAllText(held, file.ToJsonString());
        var (_, logs2) = Done(Two("held.json"));
        Assert(logs2.Contains("Mage / 10 / fixed is free again: the client that had it no longer runs.") && Status(held, "Mage|10|fixed") == "done" &&
               logs2.Contains("All classes sampled") && Load(held)["clients"] == null, $"An abandoned claim expires:\n{logs2}");

        // Order: the class this account started, then the untouched one, then the one another account left unfinished.
        var turns = Two("turns.json");
        turns.Inventory.AddRange(new[] { Gear(Medium), Class("Warrior") });
        JsonObject Started(string account) => new() { ["phases"] = new JsonObject { ["solo"] = new JsonObject { ["status"] = "done", ["seconds"] = 60, ["account"] = account } } };
        var me = file["accounts"]!.AsObject().Select(a => a.Key).Concat(Load(held)["accounts"]!.AsObject().Select(a => a.Key)).First(k => k.Length == 12);
        File.WriteAllText(At("turns.json"), new JsonObject { ["entries"] = new JsonObject { ["Mage|10|fixed"] = Started("someone"), ["Warrior|10|fixed"] = Started(me) } }.ToJsonString());
        var (_, logsTurns) = Done(turns);
        var claims = Regex.Matches(logsTurns, @"(\w+) \(rank 10\): claimed by this client; weapon tests: ([a-z, ]+)\.").Select(m => $"{m.Groups[1].Value}:{m.Groups[2].Value}").ToList();
        Assert(claims.SequenceEqual(new[] { "Warrior:medium", "Rogue:fixed, medium", "Mage:medium" }), $"Own class first, another account's last: {string.Join("; ", claims)}\n{logsTurns}");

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
                f["clients"] = new JsonObject { [Ghost] = Client("someone", Live, "Rogue|10|fixed") };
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
        var report = new SimulationRunner(installation).Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, GameDataPath = Path.Combine(_dir, "gamedata.json") });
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
            s.Inventory.RemoveAll(i => i.Id is 990702 or 990703);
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
}
