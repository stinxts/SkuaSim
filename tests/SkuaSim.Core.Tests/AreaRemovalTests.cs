using System.Text.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 113. A skill text that removes the area of effect of every skill (World/SimWorld.AreaRemoval.cs): what starts it, what ends it and for how
/// long. The texts are the game's (gamedata.json, 2026-12-24); the class around them is a fixture whose three damage sources reach 4 monsters.
/// </summary>
internal static class AreaRemovalTests
{
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";
    private const int Area = 4;

    // Dragon of Time, skills 1 and 3, with the game's broken apostrophe.
    private const string Converge = "Violently tear through the boundaries between timelines, sacrificing 10% of your health per target hit to Converge your successive strikes on a single target, " +
        "removing all of your skills\ufffd area of effect, increasing your Magical Damage by 100%, and decreasing your mana costs by 60%.";
    private const string EndConvergence = "Breathe temporal fire over the battlefield, removing your Convergence and burning you for 10% of your health per target hit. " +
        "The most intense flames affect your primary target, increasing the DoT damage they take by 150% for 7 seconds.";

    // Legion SwordMaster Assassin, skills 3 and 4.
    private const string BloodArts = "Cast Blood Arts using the blood of the River Phlegethon, increasing Dodge, Outgoing Damage, and Crit Chance by 30%. Use again to apply Burning Sensation, " +
        "removing all of your skills' area of effect, increasing Crit Damage by 300%, and removing HP costs on your skills. Effects last 20 seconds.";
    private const string EndBloodArts = "While Blood Arts is active, applies Spinning Dragon to your target, reducing their next attack to 0 damage and ending all Blood Arts effects.";

    // Chaos Slayer, skill 1.
    private const string Chaorruption = "Deals damage and applies Chaorrupted, increasing your Crit Chance and Hit Chance by 10% while removing all of your skills' area of effect for 15 seconds.";

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("113. Testing skills that remove the area of effect: the start, the end, the duration, 'use again'...");
        var dir = Path.Combine(tempDir, "arearemoval");
        Directory.CreateDirectory(dir);

        static MeasuredClassDamage.AreaRemoval? Of(string first, string second = "", params string[] auras) => MeasuredClassDamage.AreaRemovalOf(Class(first, second, auras));
        Assert(Of(Converge, EndConvergence, "Convergence", "Causality") is { Slot: 1, UsesNeeded: 1, DurationMs: 10_000, EndSlots: [2] }, "Dragon of Time: started by one skill, ended by the other, the aura's 10 s");
        Assert(Of(BloodArts, EndBloodArts, "Blood Arts", "Burning Sensation") is { Slot: 1, UsesNeeded: 2, DurationMs: 20_000, EndSlots: [2] }, "Legion SwordMaster Assassin: the second use, 20 s, ended by skill 4");
        Assert(Of(Chaorruption, "", "Chaorrupted") is { Slot: 1, UsesNeeded: 1, DurationMs: 15_000, EndSlots: [] }, "Chaos Slayer: 15 s, no ending skill");
        Assert(Of(Converge) == null, "Without a duration and without an ending skill nothing is simulated");
        Assert(Of("A powerful psychic burst AoE which will hit one or two foes, removing all of your DoTs.") == null, "Another text must not count");

        long[] uses = [], targets = [];
        double damage = 0;
        var synthesized = false;
        void Fight(string name, string rotation, string first, string second = "", int firstCooldownMs = 3000, int? pingMs = null, params string[] auras)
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
                    for (int i = 0; i < 120; i++)
                    {
                        if (!bot.Player.HasTarget)
                            bot.Combat.Attack("Dummy");
                        bot.Sleep(1000);
                    }
                }
            }
            """);
            var rotations = Path.Combine(dir, name + ".json");
            var skills = string.Join(", ", rotation.Select(slot => $$"""{ "skillId": {{slot}} }"""));
            File.WriteAllText(rotations, $$"""{ "Bencher": { "Base": { "skillUseMode": "WaitForCooldown", "skillTimeout": -1, "skills": [ {{skills}} ] } } }""");
            var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
            db.Classes["Bencher"] = Class(first, second, auras, firstCooldownMs);
            db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 10 };
            var data = Path.Combine(dir, name + "_gamedata.json");
            File.WriteAllText(data, JsonSerializer.Serialize(db));

            ItemSetup Worn(string item, string category, int? id = null) => new()
            { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
            var report = new SimulationRunner(installation).Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = data, AdvancedSkillsPaths = [rotations],
                Scenario = new Scenario
                {
                    Name = "Area removal",
                    Player = new PlayerSetup { Level = 100, Class = "Bencher", ClassRank = 10, Invulnerable = true },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn("Bencher", "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                    World = new WorldSetup { PingMs = pingMs },
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 6, MaxHP = 100_000_000, Level = 1 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState != null, $"The {name} fight must finish: {report.ExceptionText}");
            (uses, targets, damage) = (report.FinalState!.SkillUses, report.FinalState.SkillTargets, report.FinalState.TotalDamageDealt);
            synthesized = report.SynthesizedData.Any(s => s.Key == "area-removal");
        }
        string Show() => string.Join(", ", Enumerable.Range(0, 3).Select(i => $"slot {i}: {targets[i]}/{uses[i]}"));
        long Single(int slot) => (Area * uses[slot] - targets[slot]) / (Area - 1); // uses that hit one monster

        // Without such a text every use reaches the stated maximum.
        Fight("NoText", "12", "Deals damage.");
        var plain = damage;
        Assert(uses[1] > 10 && Enumerable.Range(0, 3).All(i => targets[i] == Area * uses[i]) && !synthesized, $"Every skill must keep its area: {Show()}");
        Fight("OtherText", "12", "Deals damage to an area of effect and removes all of your target's effects.");
        Assert(damage == plain, "Another text must change nothing");

        // Skill 1 starts it and keeps its area, skill 2 still hits one monster and ends it: between the two the auto attack hits one, afterwards four.
        foreach (var ping in new int?[] { null, 200 })
        {
            Fight("Converge" + ping, "12", Converge, EndConvergence, pingMs: ping, auras: "Convergence");
            Assert(uses[1] > 10 && targets[1] == Area * uses[1] && targets[2] == uses[2], $"Ping {ping}: the starting skill keeps its area, the ending one hits one monster: {Show()}");
            Assert(Single(0) > 0 && Single(0) < uses[0] && synthesized, $"Ping {ping}: the auto attack loses its area for a part of the time, and it is reported: {Show()}");
        }
        var first = (damage, Show());
        Fight("Converge200", "12", Converge, EndConvergence, pingMs: 200, auras: "Convergence");
        Assert(first == (damage, Show()), $"The same run must repeat: {first} and {(damage, Show())}");

        // "Use again": one use between two endings never starts it, the second one does.
        Fight("UsedOnce", "12", BloodArts, EndBloodArts, auras: "Blood Arts");
        Assert(targets[2] == Area * uses[2] && targets[0] == Area * uses[0], $"One use must not remove the area: {Show()}");
        Fight("UsedTwice", "112", BloodArts, EndBloodArts, auras: "Blood Arts");
        Assert(uses[2] > 10 && targets[1] == Area * uses[1] && targets[2] == uses[2], $"The second use must remove the area: {Show()}");

        // 15 s of the 24 s or so between two uses of skill 1: skill 2 hits one monster in about 60 % of its uses.
        Fight("Duration", "1222222222", Chaorruption, firstCooldownMs: 5000, auras: "Chaorrupted");
        var share = Single(2) / (double)uses[2];
        Assert(targets[1] == Area * uses[1] && share is > 0.5 and < 0.75, $"The area must come back after 15 s: {Show()}, {share:P0} of the uses of skill 2 on one monster");

        Console.WriteLine($"   OK: started, ended, use again, {share:P0} of the uses within the 15 s, repeatable");
    }

    private static CapturedClassProfile Class(string first, string second, string[] auras, int firstCooldownMs = 3000)
    {
        static CapturedSkillUseStats Uses(long damage) => new() { Uses = 100, Results = 100, Hits = 100, HitDamageSum = 100 * damage };
        var cls = new CapturedClassProfile
        {
            Name = "Bencher", ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = Area },
                new() { Slot = 1, SkillID = 2, Name = "First", Description = first, Type = "p", Ref = "a1", Damage = 1, CooldownMs = firstCooldownMs, TargetType = "h", MaxTargets = Area },
                new() { Slot = 2, SkillID = 3, Name = "Second", Description = second, Type = "p", Ref = "a2", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = Area }
            ]
        };
        foreach (var aura in auras)
            cls.Auras[aura] = new() { Name = aura, TargetScope = "self", DurationSeconds = aura == "Convergence" ? 10 : 20 };
        cls.StatsByProfile[Gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
        cls.SkillCombatByProfile[Gear + "|I991"] = new()
        {
            ByActRef = { ["aa"] = Uses(100), ["a1"] = Uses(500), ["a2"] = Uses(500) },
            Fights = new() { Windows = 18, WindowDamageSum = 100_000 }
        };
        return cls;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: 113. " + message);
    }
}
