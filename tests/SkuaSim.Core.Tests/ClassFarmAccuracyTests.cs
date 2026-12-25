using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 69. <c>class-accuracy --farm</c> (Runtime/ClassAccuracy.Farm.cs) on an invented class with round numbers: the kills per minute of
/// the captured farm room, the rooms that are left out, and the simulated fight. 70. DoT ticks never crit (official stats guide,
/// https://www.aq.com/lore/guides/stats). 71. The auto attack's cooldown over target changes. 72. Its measured pace. 91. A farm room runs at its own measured ping. <c>SKUASIM_CORE_ONLY=farm</c> runs these and the older DoT tests (37, 55).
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
        TestAutoAttackCooldownOverTargets(new SimulationRunner(installation), dir);
        TestMeasuredAutoPace(new SimulationRunner(installation), dir);
        TestFarmRoomPing(new SimulationRunner(installation), dir);
    }

    private static void TestFarm(SimulationRunner runner, string dir)
    {
        Console.WriteLine("69. Testing class-accuracy --farm: real KPM and overkill, shared kills left out, the simulated pack...");
        var rotations = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(rotations, """
            { "Farm Bencher": { "Base": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 2 } ] },
                                "Farm": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }
            """);
        ClassAccuracy.FarmResult Compare(int maxTargets) => ClassAccuracy.CompareFarm(Database(maxTargets), dir, runner, rotations: [rotations], legacyRooms: true);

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

    internal static GameDatabase Database(int maxTargets, int autoCooldown = 2000, int autoInterval = 0, int intervals = 0)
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
        var cls = new CapturedClassProfile { Name = "Farm Bencher", ClassCategory = "M1", Skills = [Skill(0, autoCooldown, 1), Skill(1, 3000, maxTargets), Skill(2, 3000, 1)] };
        if (intervals > 0)
            cls.SkillCombat.ByActRef["aa"] = new() { IntervalHistograms = new() { [CapturedSkillUseStats.IntervalSplits.Same] = new() { [autoInterval] = intervals } } };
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

    /// <summary>A new target, a jump or a cancelled auto attack gives no extra hit; only a run-out cooldown or a new class does.</summary>
    private static void TestAutoAttackCooldownOverTargets(SimulationRunner runner, string dir)
    {
        Console.WriteLine("71. Testing that the auto attack keeps its cooldown over a target change...");
        (long Autos, double IntervalMs, int Kills) Fight(string name, string body, int hp = 50_000_000)
        {
            var script = Path.Combine(dir, name + ".cs");
            File.WriteAllText(script, $$"""
                using System.Linq;
                using Skua.Core.Interfaces;

                public class {{name}}
                {
                    public void ScriptMain(IScriptInterface bot)
                    {
                        {{body}}
                    }
                }
                """);
            ItemSetup Class(string item, int id, bool worn) => new() { Name = item, Category = "Class", Id = id, Equipped = worn, Quantity = 302500 };
            var report = runner.Run(new SimulationRunOptions
            {
                ScriptPath = script, SeedOverride = 9, ClassSpecsPath = Path.Combine(dir, "none.json"),
                Scenario = new Scenario
                {
                    Name = "Auto attack cooldown",
                    Player = new PlayerSetup { Level = 100, Class = "Zz Swing Class", ClassRank = 10, DamagePerSecond = 1000, Invulnerable = true },
                    Location = new LocationSetup { Map = "zzswing", Cell = "r1", Pad = "Left" },
                    Inventory = [Class("Zz Swing Class", 771, true), Class("Zz Other Class", 772, false)],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["zzswing"] = new MapSetup { Cells = ["Enter", "r1", "r2"], Monsters = [new() { Name = "Post", Cell = "r1", Count = 15, MaxHP = hp, Level = 1 }, new() { Name = "Pole", Cell = "r2", MaxHP = hp, Level = 1 }] }
                    },
                    World = new WorldSetup { SynthesizeDrops = false },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60 }
                }
            });
            Assert(report.Outcome == SimulationOutcome.Completed, $"{name} must complete: {report.ExceptionText ?? report.StopReason}");
            var state = report.FinalState;
            return (state.SkillUses[0], 2000 * (1 - Math.Clamp(state.Haste, -1, 0.5)), state.Kills);
        }

        // 20 s in which the target changes all the time: no more hits than on one target.
        var steady = Fight("SwingSteady", "bot.Combat.Attack(1); bot.Sleep(20000);");
        var most = 20_000 / steady.IntervalMs + 1;
        Assert(Math.Abs(steady.Autos - most) <= 1, $"One target: a hit per {steady.IntervalMs:0} ms, got {steady.Autos}");
        var switching = Fight("SwingSwitch", "for (int i = 0; i < 50; i++) { bot.Combat.CancelTarget(); bot.Combat.Attack(1 + i % 15); bot.Sleep(400); }");
        // ActionDelay 0: with Skua's 800 ms after each jump the loop would last 60 s instead of 20.
        var jumping = Fight("SwingJump", "bot.Options.ActionDelay = 0; for (int i = 0; i < 50; i++) { bot.Map.Jump(i % 2 == 0 ? \"r2\" : \"r1\", \"Left\"); bot.Combat.Attack(i % 2 == 0 ? \"Pole\" : \"Post\"); bot.Sleep(400); }");
        var killing = Fight("SwingKill", "for (int i = 0; i < 200; i++) { if (!bot.Player.HasTarget) { var m = bot.Monsters.CurrentAvailableMonsters.FirstOrDefault(x => x.HP > 0); if (m != null) bot.Combat.Attack(m.MapID); } bot.Sleep(100); }", hp: 1);
        foreach (var (what, fight) in new[] { ("cancelled targets", switching), ("jumps", jumping), ("kills", killing) })
            Assert(fight.Autos <= most && fight.Autos >= 0.6 * most, $"Target changes by {what}: at most {most:0.0} auto attacks in 20 s, got {fight.Autos}");
        // Skua's CurrentAvailableMonsters also holds the dead: taking the first one waits for its respawn beside 14 living monsters.
        var corpse = Fight("SwingCorpse", "for (int i = 0; i < 200; i++) { if (!bot.Player.HasTarget) { var m = bot.Monsters.CurrentAvailableMonsters.FirstOrDefault(); if (m != null) bot.Combat.Attack(m.MapID); } bot.Sleep(100); }", hp: 1);
        Assert(corpse.Kills > 0 && corpse.Kills < killing.Kills, $"A dead monster stays in CurrentAvailableMonsters: {corpse.Kills} kills on the first one, {killing.Kills} on the living ones");
        Assert(killing.Kills == killing.Autos, $"Each hit kills a 1 HP monster: {killing.Kills} kills, {killing.Autos} auto attacks");

        // At once after a long pause and with a new class; and a skill turns it on again while its cooldown still runs.
        var pause = Fight("SwingPause", "bot.Combat.Attack(1); bot.Sleep(50); bot.Combat.CancelTarget(); bot.Sleep(10000); bot.Combat.Attack(2); bot.Sleep(50);");
        Assert(pause.Autos == 2, $"After a long pause the first hit comes at once: {pause.Autos} hits");
        // Out of combat first: Skua waits up to 5 s for that before it equips.
        var fresh = Fight("SwingClass", "bot.Options.ActionDelay = 0; bot.Combat.Attack(1); bot.Sleep(50); bot.Map.Jump(\"r1\", \"Left\"); bot.Inventory.EquipItem(772); bot.Combat.Attack(2); bot.Sleep(50);");
        var same = Fight("SwingSame", "bot.Options.ActionDelay = 0; bot.Combat.Attack(1); bot.Sleep(50); bot.Map.Jump(\"r1\", \"Left\"); bot.Combat.Attack(2); bot.Sleep(50);");
        Assert(fresh.Autos == 2 && same.Autos == 1, $"A new class starts with no cooldown ({fresh.Autos} hits), the same one does not ({same.Autos})");
        var skill = Fight("SwingSkill", "bot.Combat.Attack(1); bot.Sleep(50); bot.Combat.CancelAutoAttack(); bot.Combat.CancelTarget(); bot.Combat.SelectMonster(2); bot.Skills.UseSkill(1); bot.Sleep(20000);");
        Assert(Math.Abs(skill.Autos - most) <= 1, $"A skill on a new target turns the auto attack on when its cooldown ends: {skill.Autos} hits");
        Console.WriteLine($"   OK: 20 s give {steady.Autos} hits on one target, {switching.Autos} with cancelled targets, {jumping.Autos} with jumps, {killing.Autos} with kills");
    }

    /// <summary>A captured cooldown that the captured intervals contradict gives way to them; a sound one and a thin sample do not.</summary>
    private static void TestMeasuredAutoPace(SimulationRunner runner, string dir)
    {
        Console.WriteLine("72. Testing the measured auto attack pace when the captured cooldown contradicts it...");
        var rotations = Path.Combine(dir, "UserAdvancedSkills.json");
        double Autos(int cooldown, int interval, int count) =>
            ClassAccuracy.CompareFarm(Database(1, cooldown, interval, count), dir, runner, rotations: [rotations], legacyRooms: true, waitsForRespawn: false).Rows[0].Uses[0];

        // The kill-free buckets hold 330 auto attacks in 72 windows: one per 2,182 ms, 27.5 a minute.
        var measured = Autos(200, 2000, 100);
        Assert(measured is > 20 and <= 28, $"A 200 ms cooldown with captured intervals of 2 s must follow the captured pace, got {measured:0} a minute");
        var thin = Autos(200, 2000, 99);
        Assert(thin > 60, $"Too few intervals must not replace the cooldown, got {thin:0} a minute");
        double sound = Autos(2000, 2100, 500), plain = Autos(2000, 0, 0);
        Assert(sound == plain, $"A cooldown that its intervals confirm stays in use: {sound:0.0} and {plain:0.0} a minute");
        Console.WriteLine($"   OK: {measured:0} auto attacks a minute from the captured pace (cooldown alone: {thin:0}); a sound cooldown is unchanged at {sound:0}");
    }

    /// <summary>
    /// 91. <c>--ping capture</c> in a farm comparison: the room runs at the ping its own round trips measured (100 or more of them), the ping
    /// inside the captured pace (from the class's bucket) stays what it was, and a room with fewer round trips keeps the pace's ping.
    /// </summary>
    private static void TestFarmRoomPing(SimulationRunner runner, string dir)
    {
        Console.WriteLine("91. Testing the farm room's own ping with --ping capture...");
        var rotations = Path.Combine(dir, "RoomPingAdvancedSkills.json");
        File.WriteAllText(rotations, """
            { "Farm Bencher": { "Farm": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }
            """);
        // Real shapes: Collector 1.15.0 histograms of 20 ms bins. The bucket's ping is 200 ms, the room's 400 ms.
        CapturedPing Ping(long samples, int ms)
        {
            var ping = new CapturedPing();
            for (var i = 0; i < samples; i++)
                ping.Record(ms);
            return ping;
        }
        ClassAccuracy.FarmRow Row(long roomSamples)
        {
            var db = Database(1);
            var cls = db.Classes["Farm Bencher"];
            cls.SkillCombatByProfile[Gear + "|I991"].Ping = Ping(270, 200);
            cls.BenchRooms!["icestormunder|r2|4019|w991"].Ping = Ping(roomSamples, 400);
            return ClassAccuracy.CompareFarm(db, dir, runner, rotations: [rotations], legacyRooms: true, ping: new(AtCapture: true)).Rows.Single();
        }
        var own = Row(150);
        var thin = Row(CapturePing.MinSamples - 1);
        Assert(CapturePing.Of(Ping(CapturePing.MinSamples - 1, 400)) == null && CapturePing.Of(null) == null, "Fewer than 100 round trips tell no room ping");
        Assert(own.RoomPing is { Source: "room" } room && room.PingMs == 410, $"The room's own ping, the bin's middle: {own.RoomPing}");
        Assert(thin.RoomPing == null, "Fewer room samples: the old source");
        Assert(own.Pace is { Source: "measured", PingMs: 210 } && thin.Pace is { Source: "measured", PingMs: 210 }, $"The ping inside the pace is the bucket's, not the room's: {own.Pace} / {thin.Pace}");
        Assert(own.Sim.Kpm != thin.Sim.Kpm || own.Uses[0] != thin.Uses[0], "The room ping must change the simulated fight");
        var report = ClassAccuracy.FarmReport(new([own], []));
        Assert(report.Contains("| 410 ms (room) |") && ClassAccuracy.FarmReport(new([thin], [])).Contains("| 210 ms (measured) |"), "The report names the simulated ping and its source");
        Assert(Row(150).Sim == own.Sim, "Deterministic");
        Console.WriteLine($"   OK: room {own.RoomPing!.PingMs} ms against pace {own.Pace!.PingMs} ms: {own.Sim.Kpm:0.0} KPM (thin room {thin.Sim.Kpm:0.0})");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
