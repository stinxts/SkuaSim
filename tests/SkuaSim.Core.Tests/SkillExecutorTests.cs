using System.Text.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 104. Skua's skill thread (World/SimWorld.Rules.cs): the rotation always advances, WaitForCooldown waits for a skill at most SkillTimeout
/// looks, and its waits go on over a change of target. A fixture class without mana costs, haste or crits.
/// </summary>
internal static class SkillExecutorTests
{
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";
    private const int FightSeconds = 60;

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("104. Testing Skua's skill thread: the rotation advances after a Wait rule, the cooldown wait ends at SkillTimeout, waits outlive the target...");
        var dir = Path.Combine(tempDir, "skillexecutor");
        Directory.CreateDirectory(dir);

        double damage = 0;
        List<string> warnings = [];
        long[] Fight(string name, string mode, int timeout, string skills, int firstCooldownMs = 3000, int monsterHp = 100_000_000, string? firstText = null)
        {
            var script = Path.Combine(dir, name + ".cs");
            File.WriteAllText(script, $$"""
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Skills.StartAdvanced("Bencher", false, ClassUseMode.Base);
                    for (int i = 0; i < {{FightSeconds}}; i++)
                    {
                        if (!bot.Player.HasTarget)
                            bot.Combat.Attack("Dummy");
                        bot.Sleep(1000);
                    }
                }
            }
            """);
            var rotations = Path.Combine(dir, name + ".json");
            File.WriteAllText(rotations, $$"""{ "Bencher": { "Base": { "skillUseMode": "{{mode}}", "skillTimeout": {{timeout}}, "skills": [ {{skills}} ] } } }""");
            var data = Path.Combine(dir, name + "_gamedata.json");
            File.WriteAllText(data, JsonSerializer.Serialize(Data(firstCooldownMs, firstText)));

            ItemSetup Worn(string item, string category, int? id = null) => new()
            { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
            var report = new SimulationRunner(installation).Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = data, AdvancedSkillsPaths = [rotations],
                Scenario = new Scenario
                {
                    Name = "Skill executor",
                    Player = new PlayerSetup { Level = 100, Class = "Bencher", ClassRank = 10, Invulnerable = true },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn("Bencher", "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 60, MaxHP = monsterHp, Level = 1 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState != null, $"The {name} fight must finish: {report.ExceptionText}");
            damage = report.FinalState!.TotalDamageDealt;
            warnings = report.Warnings.Select(w => w.Text).Where(w => w.StartsWith("Skill rotation")).ToList();
            return report.FinalState.SkillUses;
        }

        // The first poll of an entry on cooldown must not repeat it: Naval Commander's 3 [Wait] | 4 | 2 | 1 uses all four equally often in the game.
        var wait = Fight("AfterWait", "WaitForCooldown", 100, """{ "skillId": 1, "rules": [ { "type": "Wait", "timeout": 1000 } ] }, { "skillId": 2 }""");
        Assert(wait[2] >= 10 && Math.Abs(wait[1] - wait[2]) <= 1, $"Both skills must be used in turn after a Wait rule: {wait[1]} and {wait[2]}");

        // Skill 1 is ready every 18 s (20 s, 10 % haste from the auto attack), so 4 times in the 60 s, but Skua looks only 10 times (1 s) for it.
        var given = Fight("GivesUp", "WaitForCooldown", 10, """{ "skillId": 1 }, { "skillId": 2 }""", firstCooldownMs: 20_000);
        Assert(given[1] is 3 or 4 && given[2] >= 12, $"A skill that is not ready in time must be given up: {given[1]} and {given[2]}");
        var patient = Fight("NoLimit", "WaitForCooldown", -1, """{ "skillId": 1 }, { "skillId": 2 }""", firstCooldownMs: 20_000);
        Assert(patient[1] is 4 && patient[2] is 3 or 4, $"Without a limit the rotation waits for the skill: {patient[1]} and {patient[2]}");

        // Every monster dies from one auto attack, long before the 3 s of the Wait rule: the wait goes on and the next monster gets the skill.
        var over = Fight("OverTargets", "UseIfAvailable", 100, """{ "skillId": 1, "rules": [ { "type": "Wait", "timeout": 3000 } ] }""", monsterHp: 50);
        Assert(over[0] >= 10 && over[1] >= 5, $"A wait must outlive the target: {over[1]} uses in {over[0]} auto attacks");

        // 107. Scion of Flames: tgtMax is 1, but an aura of one skill lets every damaging skill reach 3 monsters (2.8 per use in its farm rooms).
        const string Rotation = """{ "skillId": 1 }, { "skillId": 2 }""";
        var single = Fight("OneTarget", "UseIfAvailable", 100, Rotation);
        var singleDamage = damage;
        var aura = Fight("ThreeTargets", "UseIfAvailable", 100, Rotation, firstText: "Applies Transcending Flames for 20 seconds, causing your damaging skills to target up to 3 foes and Flame of Citrinitas to target up to 6 allies.");
        double PerSkill(double total, long[] uses) => (total - 100 * uses[0]) / (uses[1] + uses[2]);
        var ratio = PerSkill(damage, aura) / PerSkill(singleDamage, single);
        Assert(ratio is > 2.6 and < 3.2, $"107. The aura must let the skills hit three monsters, the auto attack one: {ratio:0.00} times the damage");
        Fight("AllyText", "UseIfAvailable", 100, Rotation, firstText: "For 20 seconds, Flame of Citrinitas can target up to 6 allies.");
        Assert(damage == singleDamage, "107. A text about allies must not add targets");

        // 104. Rules that read differently than they look are told once; the fight itself follows Skua.
        Assert(warnings.Count == 0, "An ordinary rotation has nothing to tell: " + string.Join("\n", warnings));
        var always = Fight("AlwaysTrue", "UseIfAvailable", 100, """{ "skillId": 1, "rules": [ { "type": "Aura", "auraName": "Nobody", "value": 0, "comparison": "greater" } ] }, { "skillId": 2 }""");
        Assert(always.SequenceEqual(single) && warnings.Single().Contains("'more than 0 stacks' of 'nobody' is always true"), $"The rule changes nothing and is told once: {string.Join("/", always)} {string.Join("\n", warnings)}");
        // The word right after an aura check is taken for TARGET/SELF: another rule there is lost, whatever it is.
        void Lost(string rotation, string part) => Assert(SkuaRuleText.Doubts(rotation).Count(d => d.Contains($"does not read '{part}'")) == 1, $"{rotation}: '{part}' is lost");
        Lost("4 A>\"Flux\" 1 A<\"Dark Form\" 0 TARGET | 2", "A<\"Dark Form\"");
        Lost("4 A>\"Flux\" 1 A<\"Flux\" 3", "A<\"Flux\"");
        Lost("4 A>\"Flux\" 1 H<60%", "H<60%");
        Lost("4 MA>\"Flux\" 1 MA<\"Form\" 2", "MA<\"Form\"");
        Assert(SkuaRuleText.ParseSkills("4 A>\"Flux\" 1 H<60%").Single().Rules.Length == 1 && SkuaRuleText.ParseSkills("4 H<60% A>\"Flux\" 1").Single().Rules.Length == 2, "The advice is right: the other rule goes first");
        Assert(SkuaRuleText.Doubts("4 A> \"Flux\" 1").Single().Contains("check of 'Flux'"), "A space before the name loses the check");
        foreach (var fine in new[] { "4 MA>\"Flux\" 1& MA<\"Form\" 0 TARGET", "1 A<\"Form\" 0 TARGET S", "1 A<\"Form\" 0S", "1 A<\"Form\" 0 TARGETS", "1 A<\"Form\" 0 SELF", "2 H<60% M>20#", "2 H<60% A>\"Flux\" 1", "3 WW1000", "0", "4 A>\"Flux\" 1 TARGET A<\"Form\" 0", "4 A>\"The \\\"One\\\"\" 1", "4 MA>\"Flux\" 2: MA>\"Form\" 1 S" })
            Assert(SkuaRuleText.Doubts(fine).Count == 0, $"{fine} is read in full: " + string.Join("\n", SkuaRuleText.Doubts(fine)));

        Console.WriteLine($"   OK: in turn {wait[1]}/{wait[2]}, given up {given[1]}/{given[2]}, no limit {patient[1]}/{patient[2]}, over targets {over[1]} uses");
    }

    internal static GameDatabase Data(int firstCooldownMs, string? firstText)
    {
        CapturedSkillUseStats Uses(long damage) => new() { Uses = 100, Results = 100, Hits = 100, HitDamageSum = 100 * damage };
        var cls = new CapturedClassProfile
        {
            Name = "Bencher", ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1 },
                new() { Slot = 1, SkillID = 2, Name = "First", Description = firstText ?? "", Type = "p", Ref = "a1", Damage = 1, CooldownMs = firstCooldownMs, TargetType = "h", MaxTargets = 1 },
                new() { Slot = 2, SkillID = 3, Name = "Second", Type = "p", Ref = "a2", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1 }
            ]
        };
        cls.StatsByProfile[Gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
        cls.SkillCombatByProfile[Gear + "|I991"] = new()
        {
            ByActRef = { ["aa"] = Uses(100), ["a1"] = Uses(500), ["a2"] = Uses(500) },
            Fights = new() { Windows = 18, WindowDamageSum = 100_000 }
        };
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        db.Classes[cls.Name] = cls;
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 10 };
        return db;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
