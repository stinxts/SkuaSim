using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 93. The class sampler's view (World/SamplerView.cs): phases merged on copies, regen and empty phases left out, definitions borrowed.
/// 94. The simulated class uses the view instead of the totals, never both; without one the report says "group data". 95. class-accuracy
/// --farm and class-kpm read the sampler's rooms, list classes without sampler data and take legacy rooms only on request.
/// The class is a real one from the collected data (skipped without schema 11 data). <c>SKUASIM_CORE_ONLY=samplerview</c> runs only these.
/// </summary>
internal static class SamplerViewTests
{
    private const string Room = "trygve|r3|4952|w";

    public static void Run(SkuaInstallation installation, SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("93. Testing the class sampler's view of a real class...");
        var path = runner.FindDefaultGameDataPath();
        var all = path != null && File.Exists(path) ? JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(path)) : null;
        // One weapon, one gear and a clean farm room keep the expectations simple; the first such class by name.
        var name = all?.Classes.Where(c => Fits(c.Value)).Select(c => c.Key).Order(StringComparer.Ordinal).FirstOrDefault();
        if (name == null)
        {
            Console.WriteLine("   SKIPPED: the collected data has no class with complete sampler phases (Collector 1.16+)");
            return;
        }
        var data = Only(all!, name);
        var dir = Path.Combine(tempDir, "samplerview");
        Directory.CreateDirectory(dir);
        TestView(data, name);
        TestSource(runner, data, name, dir);
        TestReports(new SimulationRunner(installation), data, name, dir);
    }

    private static string Gear(CapturedClassProfile cls) => cls.SamplerByPhase!["farm-trygve"].SkillCombatByProfile.Keys.Single();

    private static bool Fits(CapturedClassProfile cls)
    {
        if (cls.SamplerByPhase is not { } phases || !new[] { "solo", "regen", "hard", "farm-trygve", "farm-icestormunder" }.All(phases.ContainsKey) ||
            phases["farm-trygve"].SkillCombatByProfile.Count != 1)
            return false;
        var gear = Gear(cls);
        var weapon = gear[(gear.LastIndexOf('|') + 2)..];
        return gear.StartsWith("100|R10|", StringComparison.Ordinal) && phases.Values.All(p => p.SkillCombatByProfile.Keys.All(k => k == gear)) &&
               phases["farm-trygve"].BenchRooms?.GetValueOrDefault(Room + weapon) is { Fights: { Windows: >= 10, Fights: > 0 } } &&
               cls.BenchRooms?.Any(r => r.Key == "icestormunder|r2|4019|w" + weapon && r.Value.Fights is { Windows: >= 10, HpMaxSum: > 0 } f && f.OwnDamageSum >= f.HpMaxSum) == true;
    }

    /// <summary>The class with the items and rooms it needs.</summary>
    private static GameDatabase Only(GameDatabase all, string name)
    {
        var db = new GameDatabase { SchemaVersion = all.SchemaVersion };
        db.Classes[name] = all.Classes[name];
        foreach (var id in all.Classes[name].SkillCombatByProfile.Keys.Select(k => int.Parse(k[(k.LastIndexOf('|') + 2)..])).Distinct())
            if (all.Items.TryGetValue(id, out var item))
                db.Items[id] = item;
        foreach (var map in new[] { "trygve", "icestormunder" })
            if (all.Maps.TryGetValue(map, out var captured))
                db.Maps[map] = captured;
        foreach (var (key, monster) in all.Monsters.Where(m => m.Value.ID is 4952 or 4019))
            db.Monsters[key] = monster;
        return db;
    }

    private static GameDatabase Clone(GameDatabase db) => JsonConvert.DeserializeObject<GameDatabase>(JsonConvert.SerializeObject(db))!;

    /// <summary>JSON with sorted keys: the content without the dictionaries' insertion order.</summary>
    private static string Canonical(object value)
    {
        static JToken Sorted(JToken t) => t switch
        {
            JObject o => new JObject(o.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new JProperty(p.Name, Sorted(p.Value)))),
            JArray a => new JArray(a.Select(Sorted)),
            _ => t
        };
        return Sorted(JToken.FromObject(value)).ToString(Formatting.None);
    }

    private static long Uses(CapturedClassProfile p) => p.SkillCombatByProfile.Values.Sum(b => b.ByActRef.Where(r => !r.Key.StartsWith('p')).Sum(r => r.Value.Uses));

    private static Dictionary<string, T> Reversed<T>(Dictionary<string, T> d) => d.Reverse().ToDictionary(kv => kv.Key, kv => kv.Value, d.Comparer);

    private static void TestView(GameDatabase data, string name)
    {
        var cls = data.Classes[name];
        var before = JsonConvert.SerializeObject(cls);
        var view = SamplerView.OfFights(cls)!;
        Assert(JsonConvert.SerializeObject(cls) == before, "Building the view must not change the loaded class");
        Assert(view.Phases.Contains("solo") && view.Phases.Contains("hard") && view.Phases.Contains("farm-trygve") && !view.Phases.Contains("regen") &&
               view.Phases.SequenceEqual(view.Phases.Order(StringComparer.Ordinal)), $"solo, farm-* and hard, without regen: {string.Join(", ", view.Phases)}");
        Assert(Uses(view.Profile) == view.Phases.Sum(p => Uses(cls.SamplerByPhase![p])) && Uses(view.Profile) <= Uses(cls), "The view adds its phases up, and only them");
        Assert(ReferenceEquals(view.Profile.Skills, cls.Skills) && ReferenceEquals(view.Profile.Passives, cls.Passives), "Skills and passives are the class's own");
        Assert(view.Profile.SamplerByPhase == null, "A view has no phases of its own");

        // Stats of gear that no phase recorded come from the class, under the same key.
        var copy = Clone(data).Classes[name];
        var statKey = ClassProfileKeys.StatKeyOfSkillKey(Gear(cls));
        foreach (var phase in copy.SamplerByPhase!.Values)
            phase.StatsByProfile.Remove(statKey);
        Assert(ReferenceEquals(SamplerView.OfFights(copy)!.Profile.StatsByProfile[statKey], copy.StatsByProfile[statKey]), "Missing stats are borrowed");

        // A phase that was only started (as ShadowStalker of Time's regen in the data) is no data.
        var expected = Canonical(view.Profile);
        copy = Clone(data).Classes[name];
        copy.SamplerByPhase!["farm-aaa"] = new() { Name = name, SamplerInfo = new() { Runs = 1, MarkedMs = 5000 } };
        var withEmpty = SamplerView.OfFights(copy)!;
        Assert(withEmpty.Phases.SequenceEqual(view.Phases) && Canonical(withEmpty.Profile) == expected, "An empty phase changes nothing");
        copy.SamplerByPhase = new() { ["farm-aaa"] = copy.SamplerByPhase["farm-aaa"], ["regen"] = copy.SamplerByPhase["regen"] };
        Assert(SamplerView.OfFights(copy) == null && SamplerView.PhasesWithData(copy).Single().Key == "regen", "Without a fight phase there is no view");

        // Too few uses for the damage model: no view (the same minimum as for every captured bucket).
        copy = Clone(data).Classes[name];
        copy.SamplerByPhase = new() { ["solo"] = copy.SamplerByPhase!["solo"] };
        Assert(SamplerView.OfFights(copy) != null, "One phase is enough");
        foreach (var stats in copy.SamplerByPhase["solo"].SkillCombatByProfile.Values.SelectMany(b => b.ByActRef.Values))
            stats.Uses = Math.Min(stats.Uses, 5);
        Assert(SamplerView.OfFights(copy) == null, $"Fewer than {MeasuredClassDamage.MinUses} uses are no usable data");

        copy = Clone(data).Classes[name];
        copy.SamplerByPhase = Reversed(copy.SamplerByPhase!);
        foreach (var phase in copy.SamplerByPhase.Values)
        {
            phase.SkillCombatByProfile = Reversed(phase.SkillCombatByProfile);
            phase.StatsByProfile = Reversed(phase.StatsByProfile);
        }
        Assert(Canonical(SamplerView.OfFights(copy)!.Profile) == expected, "The view must not depend on the order of the phases in the file");
        Console.WriteLine($"   OK: {name}, {view.Phases.Count} phases, {Uses(view.Profile):N0} of {Uses(cls):N0} uses");
    }

    private static void TestSource(SimulationRunner runner, GameDatabase data, string name, string dir)
    {
        Console.WriteLine("94. Testing that the simulated class uses the sampler's data, else group data with its own report line...");
        var script = Path.Combine(dir, "SamplerFight.cs");
        File.WriteAllText(script, """
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class SamplerFight
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Skills.LoadAdvanced("1 | 2 | 3 | 4", 250, SkillUseMode.UseIfAvailable);
                    bot.Skills.Start();
                    bot.Combat.Attack("Dummy");
                    bot.Sleep(60000);
                }
            }
            """);
        var gear = Gear(data.Classes[name]).Split('|');
        ItemSetup Worn(string item, string category, int part, int? id = null)
        {
            var enhancement = gear[part][1..].Split(':');
            return new() { Name = item, Category = category, Id = id, Equipped = true, EnhancementPatternID = int.Parse(enhancement[0]), EnhancementLevel = int.Parse(enhancement[1]) };
        }
        SimulationReport Fight(GameDatabase db, int rank = 10)
        {
            var file = Path.Combine(dir, "gamedata.json");
            File.WriteAllText(file, JsonConvert.SerializeObject(db));
            var report = runner.Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = file, SeedOverride = 42,
                Scenario = new Scenario
                {
                    Name = "Sampler view",
                    Player = new PlayerSetup { Level = 100, Class = name, ClassRank = rank, Invulnerable = true },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn(name, "Class", 3), Worn("Blade", "Sword", 2, int.Parse(gear[6][1..])), Worn("Hat", "Helm", 4), Worn("Cloak", "Cape", 5)],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 1, MaxHP = 100_000_000, Level = 1 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState is { TotalDamageDealt: > 0 }, $"The fight must deal damage: {report.ExceptionText}");
            return report;
        }
        var skillsUsed = 0L;
        static ClassDataLine Line(SimulationReport r) => r.ClassData.Single();

        var sampled = Fight(data);
        Assert((skillsUsed = sampled.FinalState.SkillUses.Skip(1).Sum(u => (long)u)) > 0, "The rotation must run");
        Assert(Line(sampled) is { FromSampler: true } s && s.Class == name && s.Description.Contains("solo"), $"The report names the sampler data: {Line(sampled)}");

        // Ten times larger hits in the totals only: a view that read or added them would deal more.
        var inflated = Clone(data);
        foreach (var stats in inflated.Classes[name].SkillCombatByProfile.Values.SelectMany(b => b.ByActRef.Values))
            (stats.HitDamageSum, stats.CritDamageSum) = (stats.HitDamageSum * 10, stats.CritDamageSum * 10);
        Assert(Fight(inflated).FinalState.TotalDamageDealt == sampled.FinalState.TotalDamageDealt, "The totals must not reach the damage of a sampled class");

        var reordered = Clone(data);
        reordered.Classes[name].SamplerByPhase = Reversed(reordered.Classes[name].SamplerByPhase!);
        Assert(Fight(reordered).FinalState.TotalDamageDealt == sampled.FinalState.TotalDamageDealt, "The same data in another order must give the same fight");

        // The same file without the phases, as every file before schema 11.
        var legacy = Clone(inflated);
        legacy.Classes[name].SamplerByPhase = null;
        var group = Fight(legacy);
        var results = SamplerView.Results(legacy.Classes[name]);
        Assert(Line(group) is { FromSampler: false } g && g.Description == $"no class sampler data, damage from group data ({results:N0} results)", $"The fallback has its own line: {Line(group)}");
        Assert(group.FinalState.TotalDamageDealt > 3 * sampled.FinalState.TotalDamageDealt, "Without sampler data the totals are used");
        Assert(group.ToMarkdown().Contains($"class {name}: no class sampler data") && !group.SynthesizedData.Any(d => d.Description.Contains("sampler data")),
            "The line is in the report and not among the invented data");

        // The sampler fights at rank 10. A rank 5 character with captured group fights of its rank keeps using those.
        var low = Clone(data);
        var cls = low.Classes[name];
        var (key, stat) = (Gear(cls), ClassProfileKeys.StatKeyOfSkillKey(Gear(cls)));
        cls.SkillCombatByProfile[key.Replace("|R10|", "|R5|")] = cls.SkillCombatByProfile[key];
        cls.StatsByProfile[stat.Replace("|R10|", "|R5|")] = cls.StatsByProfile[stat];
        Assert(Line(Fight(low, rank: 5)) is { FromSampler: false } r5 && r5.Description.StartsWith("no class sampler data that fits this character"), "Rank 5 falls back");
        Console.WriteLine($"   OK: {sampled.FinalState.TotalDamageDealt:N0} damage with {skillsUsed} skill uses from the sampler's data; {Line(group).Description}");
    }

    private static void TestReports(SimulationRunner runner, GameDatabase data, string name, string dir)
    {
        Console.WriteLine("95. Testing class-accuracy --farm and class-kpm on sampler rooms, and legacy rooms only on request...");
        var db = Clone(data);
        db.Classes[name].SamplerByPhase = db.Classes[name].SamplerByPhase!.Where(p => p.Key is "solo" or "farm-trygve").ToDictionary(p => p.Key, p => p.Value);
        var phase = db.Classes[name].SamplerByPhase!["farm-trygve"];
        var room = phase.BenchRooms!.Single(r => r.Key.StartsWith(Room, StringComparison.Ordinal));
        // The room of the phase before, entered but never fought in, as in the real data.
        phase.BenchRooms!["icestormunder|r2|4019|w1"] = new() { MonsterName = "Frost Spirit", MonsterMaxHP = 4300 };
        var old = Clone(data).Classes[name];
        old.Name = "Zz Legacy";
        old.SamplerByPhase = null;
        db.Classes[old.Name] = old;

        var before = Canonical(db);
        var farm = ClassAccuracy.CompareFarm(db, dir, runner);
        var row = farm.Rows.Single();
        var fights = room.Value.Fights;
        Assert(row.Class == name && row.Room == "trygve r3" && row.FromSampler && Math.Abs(row.Real.Kpm - fights.Fights * 6.0 / fights.Windows * 170 / 180) < 1e-9 && row.Sim.Kpm > 0,
            $"Only the sampler's fought room counts: {row}");
        Assert(farm.Gaps!.NoData.SequenceEqual(["Zz Legacy"]) && farm.LeftOut.Count == 0, "A class without sampler data is listed, its legacy rooms are not used");
        var report = ClassAccuracy.FarmReport(farm);
        Assert(report.Contains("No sampler data, 1 classes") && report.Contains("Zz Legacy") && !report.Contains("| Zz Legacy"), "The report lists it");

        var hidden = ClassAccuracy.CompareFarm(db, dir, runner, name, holdout: true).Rows.Single();
        Assert(!hidden.FromSampler, "Holdout hides the tested weapon in the sampler's phases too, and the sampler used no other");
        Assert(Canonical(db) == before, "The comparison must leave the data as it was");

        var legacy = ClassAccuracy.CompareFarm(db, dir, runner, "Zz Legacy", legacyRooms: true);
        Assert(legacy.Rows.Count > 0 && legacy.Rows.All(r => r.Room == "icestormunder r2" && !r.FromSampler) && ClassAccuracy.FarmReport(legacy).Contains("legacy rooms"), "Legacy rooms on request, labelled");

        var kpm = ClassKpmTable.Build(db);
        Assert(kpm.Rows.Single().Class == name && kpm.Columns.Count == 1 && kpm.Columns[0].Monsters == 3 && kpm.NoSamplerData.SequenceEqual(["Zz Legacy"]),
            $"class-kpm: the sampler's room only, {kpm.Columns.Count} columns");
        Assert(kpm.Rows[0].Dps is > 0 || !db.Classes[name].SamplerByPhase!["solo"].BenchRooms!.Keys.Any(k => k.Contains("|4494|")), "The single-target DPS comes from the solo phase");
        Assert(ClassKpmTable.Render(kpm, null, "test").Contains("No sampler data, 1 classes") && ClassKpmTable.Render(ClassKpmTable.Build(db, legacyRooms: true), null, "test") is { } old2 &&
               old2.Contains("legacy rooms") && old2.Contains("| Zz Legacy |"), "class-kpm labels both sources");
        Console.WriteLine($"   OK: {name} trygve {row.Real.Kpm:0.0} KPM, simulated {row.Sim.Kpm:0.0}; holdout from {hidden.DataFrom}");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
