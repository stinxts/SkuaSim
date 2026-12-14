using System.Text.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 52. Captured skill damage replaces the invented class DPS (World/MeasuredClassDamage.cs), area skills hit up to their
/// MaxTargets, and the rotation waits for a skill only in WaitForCooldown mode (World/SimWorld.Rules.cs). The class here is a
/// fixture with round numbers; <c>skuasim class-accuracy</c> checks the same code against the real captured fights.
/// </summary>
internal static class MeasuredDamageTests
{
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("52. Testing captured skill damage, weapon scaling, area skills and the two rotation modes...");
        var dir = Path.Combine(tempDir, "measured");
        Directory.CreateDirectory(dir);
        var data = Path.Combine(dir, "gamedata.json");
        File.WriteAllText(data, JsonSerializer.Serialize(Database()));
        var script = Path.Combine(dir, "Fight.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class Fight
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Skills.StartAdvanced("Test Bencher", false, ClassUseMode.Base);
                bot.Combat.Attack("Dummy");
                bot.Sleep(120000);
            }
        }
        """);

        // The same bucket after an older Collector added as many uses without 10-second windows.
        var mixedData = Path.Combine(dir, "gamedata_mixed.json");
        File.WriteAllText(mixedData, JsonSerializer.Serialize(Database(mixed: true)));

        WorldSnapshotView Fight(string mode, int weaponId, int dummies, string? gameData = null)
        {
            var skills = Path.Combine(dir, $"UserAdvancedSkills_{mode}.json");
            File.WriteAllText(skills, $$"""
            { "Test Bencher": { "Base": { "skillUseMode": "{{mode}}", "skillTimeout": 100, "skills": [ { "skillId": 1 }, { "skillId": 2 } ] } } }
            """);
            ItemSetup Worn(string name, string category, int? id = null, string? meta = null) => new()
            { Name = name, Category = category, Id = id, Meta = meta, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
            var report = new SimulationRunner(installation).Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = gameData ?? data, AdvancedSkillsPaths = [skills],
                Scenario = new Scenario
                {
                    Name = "Measured damage",
                    Player = new PlayerSetup { Level = 100, Class = "Test Bencher", ClassRank = 10, Invulnerable = true },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn("Test Bencher", "Class"), Worn("Blade", "Sword", weaponId, weaponId == 992 ? "dmgAll:1.50" : null), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = dummies, MaxHP = 100_000_000, Level = 1 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState != null, $"The bench fight must finish: {report.ExceptionText}");
            return new(report.FinalState!.TotalDamageDealt, report.FinalState.SkillUses);
        }

        var wait = Fight("WaitForCooldown", 991, 1);
        var free = Fight("UseIfAvailable", 991, 1);
        // Skill 1 has a 3 s cooldown, skill 2 a 12 s one. Waiting brings both to the slow skill's pace; moving on lets skill 1
        // fire about every 3 s.
        Assert(Math.Abs(wait.Uses[1] - wait.Uses[2]) <= 1, $"WaitForCooldown uses the entries in turn: {string.Join("/", wait.Uses)}");
        Assert(free.Uses[1] >= free.Uses[2] * 3, $"UseIfAvailable must not wait for the slow skill: {string.Join("/", free.Uses)}");

        // No crits and no misses were captured: damage = 100 per auto attack, 500 and 1,000 per skill, within the ±10 % range.
        double Expected(WorldSnapshotView f, int targets) => f.Uses[0] * 100 + f.Uses[1] * 500.0 + f.Uses[2] * 1000.0 * targets;
        Assert(Math.Abs(free.Damage / Expected(free, 1) - 1) < 0.05, $"Captured damage per use: got {free.Damage}, expected about {Expected(free, 1)}");

        // The same fight with an uncaptured +50 % weapon.
        var boosted = Fight("UseIfAvailable", 992, 1);
        Assert(Math.Abs(boosted.Damage / (double)free.Damage - 1.5) < 0.08, $"A +50 % weapon must deal 1.5 times the damage, got {boosted.Damage / (double)free.Damage:0.00}");

        // Skill 2 reaches 3 targets: three of the five dummies take it.
        var area = Fight("UseIfAvailable", 991, 5);
        Assert(Math.Abs(area.Damage / Expected(area, 3) - 1) < 0.05, $"An area skill must hit MaxTargets monsters: got {area.Damage}, expected about {Expected(area, 3)}");

        // Uses without windows have no known duration: they must not read as haste (that doubled the pace). The gear's own haste
        // (about 11 %) applies instead, so a few more attacks than with the measured haste are right.
        var mixed = Fight("UseIfAvailable", 991, 1, mixedData);
        Assert(mixed.Uses[0] <= free.Uses[0] * 1.25, $"Uses recorded without windows must not speed up the class: {mixed.Uses[0]} auto attacks against {free.Uses[0]}");
        Console.WriteLine($"   OK: uses wait {string.Join("/", wait.Uses.Take(3))}, free {string.Join("/", free.Uses.Take(3))}; damage {free.Damage:N0}, +50 % weapon {boosted.Damage:N0}, five dummies {area.Damage:N0}");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private sealed record WorldSnapshotView(long Damage, long[] Uses);

    private static GameDatabase Database(bool mixed = false)
    {
        CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
        var cls = new CapturedClassProfile
        {
            Name = "Test Bencher", ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1 },
                new() { Slot = 1, SkillID = 2, Name = "Quick", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1 },
                new() { Slot = 2, SkillID = 3, Name = "Wide", Type = "p", Ref = "a2", Damage = 1, CooldownMs = 12000, TargetType = "h", MaxTargets = 3 }
            ]
        };
        cls.StatsByProfile[Gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
        cls.SkillCombatByProfile[Gear + "|I991"] = new()
        {
            ByActRef = { ["aa"] = Uses(90, 100), ["a1"] = Uses(60, 500), ["a2"] = Uses(15, 1000) },
            Fights = new() { Windows = 18, WindowDamageSum = 54_000 }
        };
        if (mixed)
            cls.SkillCombatByProfile[Gear + "|I991"].ByActRef = new() { ["aa"] = Uses(180, 100), ["a1"] = Uses(120, 500), ["a2"] = Uses(30, 1000) };
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        db.Classes[cls.Name] = cls;
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 10 };
        db.Items[992] = new() { ID = 992, Name = "Blade", Category = "Sword", ItemRange = 10, Meta = "dmgAll:1.50" };
        return db;
    }
}
