using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 69. <c>class-accuracy --farm</c> (Runtime/ClassAccuracy.Farm.cs) on an invented class with round numbers: the kills per minute of
/// the captured farm room, the rooms that are left out, and the simulated fight. 70. DoT ticks never crit (official stats guide,
/// https://www.aq.com/lore/guides/stats). <c>SKUASIM_CORE_ONLY=farm</c> runs these and the older DoT tests (37, 55).
/// </summary>
internal static class ClassFarmAccuracyTests
{
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        var dir = Path.Combine(tempDir, "farmaccuracy");
        Directory.CreateDirectory(dir);
        TestFarm(new SimulationRunner(installation), dir);
        TestDotTicksNeverCrit(new SimulationRunner(installation), dir);
    }

    private static void TestFarm(SimulationRunner runner, string dir)
    {
        Console.WriteLine("69. Testing class-accuracy --farm: real KPM and overkill, shared kills left out, the simulated pack...");
        var rotations = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(rotations, """
            { "Farm Bencher": { "Base": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 2 } ] },
                                "Farm": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }
            """);
        ClassAccuracy.FarmResult Compare(int maxTargets) => ClassAccuracy.CompareFarm(Database(maxTargets), dir, runner, rotations: [rotations]);

        var single = Compare(1);
        Assert(single.Rows.Count == 1 && single.Rows[0].WeaponId == 991, $"Only the clean room counts: {string.Join("; ", single.Rows.Select(r => r.WeaponId))}");
        Assert(single.LeftOut.Count == 3 && single.LeftOut.Any(l => l.Contains("w992") && l.Contains("shared kills")) &&
               single.LeftOut.Any(l => l.Contains("w993") && l.Contains("9 windows")) && single.LeftOut.Any(l => l.Contains("w994") && l.Contains("no enhancements")),
            $"Shared kills, short rooms and unknown gear are listed: {string.Join("; ", single.LeftOut)}");

        var row = single.Rows[0];
        // 34 kills in 17 stored windows of an 18-window phase = 34 in 180 s.
        Assert(Math.Abs(row.Real.Kpm - 34 / 3.0) < 1e-9, $"Real KPM must be 34 kills in 3 minutes, got {row.Real.Kpm}");
        Assert(Math.Abs(row.Real.Overkill - 1.25) < 1e-9 && Math.Abs(row.Real.Dps - 1000) < 1e-9, $"Real overkill 1.25 and 1,000 DPS, got {row.Real.Overkill} and {row.Real.Dps}");
        Assert(row.Key.StartsWith(Gear) && row.OtherKeys == 1, $"The enhancements with the most uses, the other set counted: {row.Key} +{row.OtherKeys}");
        Assert(row.Mode == "Farm" && row.Uses[1] > 0 && row.Uses[2] == 0, $"The class's Farm rotation: {row.Mode}, {string.Join("/", row.Uses)}");

        // Skill hits of 5,000 kill a 4,000 HP monster each; the auto attack (100) adds a little overkill.
        Assert(Math.Abs(row.Sim.Kpm / row.Uses[1] - 1) < 0.1, $"One kill per skill use, got {row.Sim.Kpm:0.0} KPM with {row.Uses[1]:0.0} uses a minute");
        Assert(row.Sim.Overkill is > 1.2 and < 1.35, $"Simulated overkill must be about 1.25, got {row.Sim.Overkill:0.00}");
        Assert(Math.Abs(row.Sim.Dps * 60 - row.Sim.Kpm * 4000 * row.Sim.Overkill) < 0.05 * row.Sim.Dps * 60, "Damage, kills and overkill must agree");

        var area = Compare(3).Rows[0];
        Assert(area.Sim.Kpm > 2.5 * row.Sim.Kpm, $"Three targets per use must kill about three times as fast: {area.Sim.Kpm:0.0} against {row.Sim.Kpm:0.0}");

        Assert(ClassAccuracy.FarmReport(single) == ClassAccuracy.FarmReport(Compare(1)), "The same data must give the same report");
        Assert(Math.Abs(ClassAccuracy.Spearman([1, 2, 3, 4], [10, 20, 40, 30]) - 0.8) < 1e-9 && ClassAccuracy.Spearman([1, 2, 2], [5, 9, 9]) > 0.999,
            "Spearman's rank correlation, also with equal values");
        Console.WriteLine($"   OK: real {row.Real.Kpm:0.0} KPM, simulated {row.Sim.Kpm:0.0} (3 targets: {area.Sim.Kpm:0.0}), overkill {row.Sim.Overkill:0.00}");
    }

    private static GameDatabase Database(int maxTargets)
    {
        CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
        CapturedSkillCombat Bucket(int weapon, long uses) => new()
        {
            ByActRef = { ["aa"] = Uses(uses, 100), ["a1"] = Uses(uses, 5000), ["a2"] = Uses(uses, 5000) },
            Weapon = new() { ItemID = weapon, Range = 1 },
            Fights = new() { Windows = 18, WindowDamageSum = uses * 10_100 }
        };
        CapturedBenchRoom Room(long kills, long windows, double overkill) => new()
        {
            MonsterName = "Frost Spirit", MonsterLevel = 1, MonsterMaxHP = 4000,
            Fights = new() { Fights = kills, HpMaxKnown = kills, HpMaxSum = kills * 4000, OwnDamageSum = (long)(kills * 4000 * overkill), Windows = windows, WindowDamageSum = windows * 10_000, WindowResults = windows * 10 }
        };
        CapturedClassSkill Skill(int slot, int cooldown, int targets) => new()
        {
            Slot = slot, SkillID = slot + 1, Name = "Skill " + slot, Type = slot == 0 ? "aa" : "p", Ref = slot == 0 ? "aa" : "a" + slot,
            Damage = 1, CooldownMs = cooldown, Auto = slot == 0, TargetType = "h", MaxTargets = targets
        };
        var cls = new CapturedClassProfile { Name = "Farm Bencher", ClassCategory = "M1", Skills = [Skill(0, 2000, 1), Skill(1, 3000, maxTargets), Skill(2, 3000, 1)] };
        foreach (var gear in new[] { Gear, Gear.Replace("H9", "H6") })
            cls.StatsByProfile[gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
        cls.SkillCombatByProfile[Gear + "|I991"] = Bucket(991, 90);
        cls.SkillCombatByProfile[Gear.Replace("H9", "H6") + "|I991"] = Bucket(991, 60);
        cls.SkillCombatByProfile[Gear + "|I992"] = Bucket(992, 90);
        cls.SkillCombatByProfile[Gear + "|I993"] = Bucket(993, 90);
        cls.BenchRooms = new(StringComparer.Ordinal)
        {
            ["icestormunder|r2|4019|w991"] = Room(34, 17, 1.25),
            ["icestormunder|r2|4019|w992"] = Room(100, 17, 0.4),  // others did most of the damage
            ["icestormunder|r2|4019|w993"] = Room(20, 9, 1.25),   // too short
            ["icestormunder|r2|4019|w994"] = Room(34, 17, 1.25),  // never seen with known enhancements
            ["r4e|5139"] = Room(50, 17, 1.25)                     // another room
        };
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        db.Classes[cls.Name] = cls;
        foreach (var id in new[] { 991, 992, 993, 994 })
            db.Items[id] = new() { ID = id, Name = "Blade " + id, Category = "Sword", ItemRange = 1 };
        db.Monsters["id:4019"] = new() { Key = "id:4019", ID = 4019, Name = "Frost Spirit", Level = 1, MaxHP = 4000 };
        var map = new CapturedMap { Name = "icestormunder" };
        map.Cells["r2"] = ["Top"];
        for (var i = 1; i <= 15; i++)
            map.Monsters[i] = new() { MapID = i, MonsterID = 4019, Name = "Frost Spirit", Cell = "r2", Level = 1, MaxHP = 4000, Respawn = new() { Samples = 10, TotalMs = 24_900 } };
        db.Maps["icestormunder"] = map;
        return db;
    }

    /// <summary>
    /// The same fight with and without a self aura that makes every hit a crit. The simulator keeps the class DPS (crits included)
    /// fixed, so with it a plain hit is weaker: DoT ticks must shrink by exactly that factor. Ticks that crit would keep their mean.
    /// </summary>
    private static void TestDotTicksNeverCrit(SimulationRunner runner, string dir)
    {
        Console.WriteLine("70. Testing that DoT ticks never crit...");
        var script = Path.Combine(dir, "DotCrit.cs");
        File.WriteAllText(script, """
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class DotCrit
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Skills.LoadAdvanced("1", 250, SkillUseMode.UseIfAvailable);
                    bot.Skills.Start();
                    bot.Combat.Attack("Burning Beast");
                    bot.Sleep(600000);
                }
            }
            """);
        Magnitude M(double v, string unit) => new() { Value = v, Unit = unit, Source = SpecSource.Hand, Quote = "test fixture" };
        WorldSnapshot Fight(bool alwaysCrit)
        {
            var skills = new List<SkillSpec>
            {
                new() { Name = "Zz Ember", Slot = 1, Effects = [new OverTime { Kind = "dot", AuraName = "Zz Ember", Target = SpecTarget.Target, PerTick = M(100, "%"), TickInterval = M(1, "s"), Duration = M(30, "s") }] }
            };
            if (alwaysCrit)
                skills.Add(new() { Name = "Zz Edge", Kind = "passive", Effects = [new ApplyAura { Name = "Zz Edge", StatMods = [new StatMod { Stat = SpecStat.Crit, Amount = M(100, "%") }] }] });
            var specs = new ClassSpecsFile
            {
                Specs = [new ClassSpec { Id = "zz-dot-class", Name = "Zz Dot Class", Members = [new ClassSpecMember { Name = "Zz Dot Class", Slug = "zz-dot-class" }], Skills = skills }]
            };
            var path = Path.Combine(dir, $"specs_{alwaysCrit}.json");
            specs.Save(path);
            return runner.Run(new SimulationRunOptions
            {
                ScriptPath = script, SeedOverride = 9, ClassSpecsPath = path,
                Scenario = new Scenario
                {
                    Name = "DoT crit",
                    Player = new PlayerSetup { Level = 100, Class = "Zz Dot Class", ClassRank = 10, Invulnerable = true },
                    Location = new LocationSetup { Map = "zzdotmap", Cell = "r1", Pad = "Left" },
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["zzdotmap"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Burning Beast", Cell = "r1", MaxHP = 2_000_000_000, Level = 1 }] }
                    },
                    World = new WorldSetup { SynthesizeDrops = false },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60 }
                }
            }).FinalState;
        }

        WorldSnapshot usual = Fight(false), crits = Fight(true);
        Assert(crits.PlayerCrits == crits.PlayerAttacks && usual.PlayerCrits < usual.PlayerAttacks, $"The aura must make every attack a crit: {crits.PlayerCrits} of {crits.PlayerAttacks}");
        Assert(usual.AuraTicks > 500 && crits.AuraTicks > 500, $"The DoT must tick every second: {usual.AuraTicks} and {crits.AuraTicks}");
        double chance = usual.CritChance, multiplier = usual.CritMultiplier;
        var expected = (1 + chance * (multiplier - 1)) / multiplier;
        var ratio = crits.AuraTickDamage / (double)crits.AuraTicks / (usual.AuraTickDamage / (double)usual.AuraTicks);
        Assert(expected < 0.9 && Math.Abs(ratio / expected - 1) < 0.02, $"A tick must be a plain hit: expected {expected:0.000} of the usual tick, got {ratio:0.000} (1 = ticks crit)");
        Console.WriteLine($"   OK: with every attack a crit the tick is {ratio:0.000} of the usual one (plain hit {expected:0.000}; ticks that crit would keep 1)");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
