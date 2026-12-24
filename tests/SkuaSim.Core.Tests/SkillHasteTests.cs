using System.Text.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>103. The haste behind the captured pace: the same gear is taken as it is, and the skill intervals prove a least haste.</summary>
internal static class SkillHasteTests
{
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("103. Testing the haste of the captured attack pace...");
        var dir = Path.Combine(tempDir, "skillhaste");
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "Fight.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class Fight
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Skills.StartAdvanced("Haste Bencher", false, ClassUseMode.Base);
                bot.Combat.Attack("Dummy");
                bot.Sleep(120000);
            }
        }
        """);
        var skills = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(skills, """{ "Haste Bencher": { "Base": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }""");

        // 300 s without a kill, one auto attack (2 s) per 1.5 s = 25 % haste; skill 1 has a cooldown of 6 s.
        long[] Fight(string name, int skillIntervalMs, int intervals = 80, int luck = 300, int dexterity = 200)
        {
            var cls = new CapturedClassProfile
            {
                Name = "Haste Bencher", ClassCategory = "M1",
                Skills =
                [
                    new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1 },
                    new() { Slot = 1, SkillID = 2, Name = "Strike", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 6000, TargetType = "h", MaxTargets = 1 }
                ]
            };
            cls.StatsByProfile[Gear] = new()
            { Level = 100, Strength = 300, Endurance = 200, Dexterity = dexterity, Intellect = 100, Wisdom = 100, Luck = luck, AttackPower = 800, SpellPower = 300 };
            CapturedSkillUseStats Uses(long uses) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * 100 };
            var strike = Uses(80);
            strike.IntervalSamples = intervals;
            strike.IntervalSumMs = (long)intervals * skillIntervalMs;
            cls.SkillCombatByProfile[Gear + "|I991"] = new()
            {
                ByActRef = { ["aa"] = Uses(200), ["a1"] = strike },
                Fights = new() { Windows = 30, WindowDamageSum = 28_000 }
            };
            var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
            db.Classes[cls.Name] = cls;
            db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 10 };
            var data = Path.Combine(dir, $"gamedata_{name}.json");
            File.WriteAllText(data, JsonSerializer.Serialize(db));

            ItemSetup Worn(string item, string category, int? id = null) => new()
            { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
            var report = new SimulationRunner(installation).Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = data, AdvancedSkillsPaths = [skills],
                Scenario = new Scenario
                {
                    Name = "Skill haste",
                    Player = new PlayerSetup { Level = 100, Class = "Haste Bencher", ClassRank = 10, Invulnerable = true },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn("Haste Bencher", "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 1, MaxHP = 100_000_000, Level = 1 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState != null, $"The fight must finish: {report.ExceptionText}");
            return report.FinalState!.SkillUses;
        }

        // Auto attack: 120 s / 1.5 s. Skill: 6 s x 0.75 = 4.5 s, about 26 uses.
        var plain = Fight("plain", 5000);
        Assert(plain[0] is >= 78 and <= 82 && plain[1] is >= 25 and <= 28, $"The auto attack's pace gives the haste: {plain[0]} and {plain[1]} uses");

        // The snapshot of the same gear was taken with other stats (an aura): the captured pace must not move.
        var snapshot = Fight("snapshot", 5000, luck: 900, dexterity: 900);
        Assert(snapshot[0] == plain[0] && snapshot[1] == plain[1], $"The same enhancements must keep the captured pace: {snapshot[0]} and {snapshot[1]} uses");

        // A use every 3.6 s proves 40 % haste for the skill; the auto attack keeps its own pace.
        var proven = Fight("proven", 3600);
        Assert(proven[0] is >= 78 and <= 82 && proven[1] is >= 31 and <= 34, $"The skill intervals prove more haste than the auto attack: {proven[0]} and {proven[1]} uses");

        // Too few intervals, or an interval below the haste cap (a cooldown reset), prove nothing.
        Assert(Fight("few", 3600, intervals: 19)[1] == plain[1], "Too few intervals must not count");
        Assert(Fight("reset", 2000)[1] == plain[1], "An interval that no haste can explain must not count");
        Console.WriteLine($"   OK: skill uses in 120 s: {plain[1]} from the auto attack's haste, {proven[1]} from the skill's own intervals");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
