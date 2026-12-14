using System.Text.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 55. What a captured class deals besides its average hits (World/SimWorld.MeasuredExtras.cs): weapon procs as hits of their own,
/// DoT ticks that go on after the attack stops, weaker first hits while stacks build up, and alternating hits. The class is a
/// fixture with round numbers; the two hit patterns are the ones of Chaos Slayer Thief (ramp) and Bard (1 hit in 6 is six times as large).
/// </summary>
internal static class MeasuredExtrasTests
{
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";

    [Flags]
    private enum With { Nothing = 0, Dot = 1, Procs = 2, Ramp = 4, Alternating = 8, LongDot = 16 }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("55. Testing captured weapon procs, DoT ticks over time, stack ramps and alternating hits...");
        var dir = Path.Combine(tempDir, "measuredextras");
        Directory.CreateDirectory(dir);
        var skills = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(skills, """{ "Extras Bencher": { "Base": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }""");

        // Fights of 60 s: one, or two with a pause, then a wait without attacking.
        (long Damage, long[] Uses, SimulationReport Report) Fight(With with, int rounds = 1, int pauseSeconds = 0, int? health = null)
        {
            var name = $"{(int)with}_{rounds}_{pauseSeconds}_{health ?? 0}";
            var script = Path.Combine(dir, $"Fight{name}.cs");
            File.WriteAllText(script, $$"""
            using Skua.Core.Interfaces;
            using Skua.Core.Models.Skills;

            public class Fight{{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    for (int i = 0; i < {{rounds}}; i++)
                    {
                        bot.Skills.StartAdvanced("Extras Bencher", false, ClassUseMode.Base);
                        bot.Combat.Attack("Dummy");
                        bool dead = false;
                        for (int second = 0; second < 60; second++)
                        {
                            bot.Sleep(1000);
                            if (!bot.Player.Alive)
                            {
                                dead = true;
                                var dummy = bot.Monsters.CurrentMonsters[0];
                                if (dummy.HP != dummy.MaxHP)
                                    bot.Log("HURT WHILE DEAD");
                            }
                            else if (dead) // back from the respawn
                            {
                                dead = false;
                                bot.Map.Jump("r1", "Left");
                                bot.Combat.Attack("Dummy");
                            }
                        }
                        bot.Skills.Stop();
                        bot.Combat.CancelAutoAttack();
                        bot.Combat.CancelTarget();
                        bot.Sleep({{pauseSeconds * 1000}});
                    }
                }
            }
            """);
            var data = Path.Combine(dir, $"gamedata_{name}.json");
            File.WriteAllText(data, JsonSerializer.Serialize(Database(with)));
            ItemSetup Worn(string item, string category, int? id = null) => new()
            { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
            var report = new SimulationRunner(installation).Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = data, AdvancedSkillsPaths = [skills],
                Scenario = new Scenario
                {
                    Name = "Measured extras",
                    Player = new PlayerSetup { Level = 100, Class = "Extras Bencher", ClassRank = 10, Invulnerable = health == null, MaxHealth = health },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn("Extras Bencher", "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 1, MaxHP = 100_000_000, Level = health == null ? 1 : 100 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState != null, $"The fight must finish: {report.ExceptionText}");
            return (report.FinalState!.TotalDamageDealt, report.FinalState.SkillUses, report);
        }

        var plain = Fight(With.Nothing);
        Assert(plain.Uses[0] > 20 && plain.Uses[1] > 10, $"The fixture must fight: {string.Join("/", plain.Uses)}");

        // The weapon has a ±1 % range, so the other rolls hardly change the totals.
        // DoT: 2 ticks of 70 every 2 s while it is on. It goes on for its captured 6 s after the last skill, then stops.
        var dot = Fight(With.Dot).Damage - plain.Damage;
        Assert(dot is >= 27 * 140 and <= 31 * 140, $"About 29 rounds of 140 DoT damage in 60 s, got {dot}");
        var after = Fight(With.Dot, pauseSeconds: 30).Damage - plain.Damage - dot;
        Assert(after is > 210 and < 490, $"The DoT must go on for up to 6 s after the last skill, got {after} more damage in 30 s");
        Assert(Fight(With.Dot).Report.SynthesizedData.All(s => !s.Key.StartsWith("dot-duration")), "A captured duration is not reported as assumed");

        // A DoT that outlasts the respawn (11 s): the player's death ends its ticks, the first skill after it starts them again.
        const int Fragile = 7000; // the class does not heal itself
        var mortal = Fight(With.Nothing, health: Fragile);
        var deaths = mortal.Report.FinalState!.Deaths;
        var longFight = Fight(With.Dot | With.LongDot, health: Fragile);
        var longDot = longFight.Damage - mortal.Damage;
        Assert(longFight.Report.ScriptLogs.All(l => !l.Text.Contains("HURT")), "The death resets the monster: full HP, and no DoT tick while the player is dead");
        Assert(deaths == 1, $"The fixture must die once, died {deaths} times");
        Assert(longDot > 0.65 * dot, $"The DoT must come back after the respawn (49 of 60 s alive), got {longDot} of {dot}");

        // Procs: one per two landed uses, 200 each. They are rolls, so only the average is fixed.
        var procs = Fight(With.Procs);
        var perUse = (procs.Damage - Expected(procs.Uses)) / (procs.Uses[0] + procs.Uses[1]);
        Assert(perUse is > 50 and < 150, $"Procs must add about 100 damage per use, got {perUse:0}");

        // Ramp: the first four skill hits deal 20, 40, 60 and 80 % of the full one. The captured average (500 in 60 hits) already
        // holds them, so the full hit is 500 x 60 / 58. Stacks are kept for a short pause and lost in a long one.
        double Missing(int rounds, int pause)
        {
            var even = Fight(With.Nothing, rounds, pause); // the same rolls
            return even.Damage + even.Uses[1] * 500 * (60 / 58.0 - 1) - Fight(With.Ramp, rounds, pause).Damage;
        }
        double once = Missing(1, 0), kept = Missing(2, 3), lost = Missing(2, 20);
        Assert(once is > 900 and < 1100, $"The ramp must cost about 1,000 damage, got {once}");
        Assert(kept is > 900 and < 1100, $"A 3 s pause must not restart the ramp, got {kept}");
        Assert(lost is > 1800 and < 2200, $"A 20 s pause must restart the ramp, got {lost}");

        // Alternating hits keep their average. Bard's first hits are its usual ones, so they are no ramp.
        var alternating = Fight(With.Alternating, rounds: 5);
        var ratio = alternating.Damage / Expected(alternating.Uses);
        Assert(ratio is > 0.7 and < 1.3 && Math.Abs(ratio - 1) > 0.0001, $"Alternating hits must keep the captured average, got {ratio:0.00}");
        Assert(alternating.Report.SynthesizedData.All(s => s.Key != "stack-fade"), "Alternating hits must not be read as a ramp");

        var again = Fight(With.Dot | With.Procs | With.Ramp);
        Assert(again.Damage == Fight(With.Dot | With.Procs | With.Ramp).Damage, "The same run must repeat");
        Console.WriteLine($"   OK: DoT {dot:N0} in 60 s and {after:N0} after it, procs {perUse:0} per use, ramp {once:N0} / {kept:N0} / {lost:N0}, alternating hits at {ratio:0.00} of the average");

        static double Expected(long[] uses) => uses[0] * 100 + uses[1] * 500.0;
    }

    private static GameDatabase Database(With with)
    {
        CapturedSkillUseStats Uses(long uses, long damage, List<int>? samples = null) =>
            new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage, HitSamples = samples };
        var cls = new CapturedClassProfile
        {
            Name = "Extras Bencher", ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1 },
                new() { Slot = 1, SkillID = 2, Name = "Quick", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1 }
            ]
        };
        cls.StatsByProfile[Gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
        List<int>? samples = with.HasFlag(With.Ramp) ? [100, 200, 300, 400, .. Enumerable.Repeat(500, 26)]
            : with.HasFlag(With.Alternating) ? [.. Enumerable.Range(0, 60).Select(i => i % 6 == 5 ? 1863 : 312)]
            : null;
        var bucket = new CapturedSkillCombat
        {
            ByActRef = { ["aa"] = Uses(90, 100), ["a1"] = Uses(60, 500, samples) },
            Weapon = new() { ItemID = 991, Range = 1 },
            Fights = new() { Windows = 18, WindowDamageSum = 39_000 }
        };
        if (with.HasFlag(With.Procs))
        {
            bucket.ByActRef["p5"] = Uses(75, 200);
            bucket.Fights.WindowDamageSum += 75 * 200;
        }
        if (with.HasFlag(With.Dot))
        {
            bucket.DotTicks = new() { Ticks = 180, Sum = 180 * 70, Max = 70, Samples = [70, 70, 70] };
            bucket.Fights.WindowDamageSum += 180 * 70;
            cls.SkillCombat.DotTicksByAura = new() { ["Burning"] = new() { Ticks = 180, Sum = 180 * 70, Max = 70 } };
            cls.Auras["Burning"] = new() { Name = "Burning", TargetScope = "monster", DurationSeconds = with.HasFlag(With.LongDot) ? 30 : 6 };
        }
        cls.SkillCombatByProfile[Gear + "|I991"] = bucket;
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        db.Classes[cls.Name] = cls;
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };
        return db;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
