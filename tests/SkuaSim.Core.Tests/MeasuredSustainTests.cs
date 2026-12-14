using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 56. The captured healing and damage reduction of a class (World/MeasuredClassDamage.Sustain.cs): direct heals scale with the damage
/// boost and heal ticks do not, drains and Health Vamp heal as captured, a class that was never seen healing does not heal, and a hit
/// deals max(0.2, $cai) of the monster's base hit. The class and the monster are fixtures with round numbers.
/// </summary>
internal static class MeasuredSustainTests
{
    private const string Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";

    [Flags]
    private enum With { Nothing = 0, Heal = 1, Hot = 2, Drain = 4, Vamp = 8, Boost = 16, Cost = 32, CostText = 64 }

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("56. Testing captured heals, heal ticks, drains, Health Vamp and damage reduction...");
        var dir = Path.Combine(tempDir, "measuredsustain");
        Directory.CreateDirectory(dir);
        var skills = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(skills, """{ "Sustain Bencher": { "Base": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }""");
        var script = Path.Combine(dir, "Sustain.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class Sustain
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Skills.StartAdvanced("Sustain Bencher", false, ClassUseMode.Base);
                bot.Combat.Attack("Dummy");
                bot.Sleep(60000);
                bot.Log("HP " + bot.Player.Health + " OF " + bot.Player.MaxHealth);
                bot.Skills.Stop();
                bot.Combat.CancelAutoAttack();
                bot.Combat.CancelTarget();
            }
        }
        """);

        // 60 s against a monster whose hits cost about 4,000 HP per second, with more HP than that can take: nothing is cut at the maximum.
        (long Healed, long Lost, long[] Uses, long Attacks, SimulationReport Report) Fight(With with, double taken = 1, int cape = 9, double knownCai = 0)
        {
            var data = Path.Combine(dir, $"gamedata_{(int)with}_{taken}_{cape}_{knownCai}.json");
            File.WriteAllText(data, JsonConvert.SerializeObject(Database(with, taken, knownCai)));
            ItemSetup Worn(string item, string category, int? id = null, int pattern = 9, int proc = 0, string? meta = null) => new()
            { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = pattern, ProcID = proc, Meta = meta };
            var report = new SimulationRunner(installation).Run(new SimulationRunOptions
            {
                ScriptPath = script, GameDataPath = data, AdvancedSkillsPaths = [skills],
                Scenario = new Scenario
                {
                    Name = "Measured sustain",
                    Player = new PlayerSetup { Level = 100, Class = "Sustain Bencher", ClassRank = 10, MaxHealth = 10_000_000 },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn("Sustain Bencher", "Class"),
                        Worn("Blade", "Sword", 991, proc: with.HasFlag(With.Vamp) ? 4 : 0, meta: with.HasFlag(With.Boost) ? "dmgAll:1.50" : null),
                        Worn("Hat", "Helm"), Worn("Cloak", "Cape", pattern: cape)],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Id = 990, Count = 1, MaxHP = 100_000_000, Level = 100 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState != null, $"The fight must finish: {report.ExceptionText}");
            var state = report.FinalState!;
            var words = report.ScriptLogs.Select(l => l.Text).First(t => t.Contains("HP ")).Split(' ');
            var health = long.Parse(words[Array.IndexOf(words, "HP") + 1]);
            return (state.TotalHealingDone, 10_000_000 - health + state.TotalHealingDone, state.SkillUses, state.PlayerDodges, report);
        }

        void Near(double value, double expected, double tolerance, string what) =>
            Assert(Math.Abs(value - expected) <= expected * tolerance, $"{what}: expected about {expected:N0}, got {value:N0}");

        // Nothing captured = no healing at all (the archetype's invented heal per second is gone).
        var plain = Fight(With.Nothing);
        Assert(plain.Uses[1] > 10 && plain.Healed == 0, $"A class never seen healing must not heal, healed {plain.Healed}");
        Assert(plain.Report.SynthesizedData.Any(s => s.Description.Contains("never seen healing")), "The report must say so");

        // One heal of 300 per use. 1.5 times that with a +50 % weapon; the ticks (2 of 40 per 2 s) stay the same.
        var heal = Fight(With.Heal);
        Near(heal.Healed, heal.Uses[1] * 300, 0.1, "Direct heals");
        var boosted = Fight(With.Heal | With.Boost);
        Near(boosted.Healed, boosted.Uses[1] * 450, 0.1, "Direct heals with a +50 % weapon");
        var hot = Fight(With.Hot);
        Near(hot.Healed, 29 * 80, 0.15, "Heal ticks");
        Near(Fight(With.Hot | With.Boost).Healed, hot.Healed, 0.02, "Heal ticks with a +50 % weapon");

        // The drain skill gives 27 % of the max HP per landed use; regeneration (15 %) in the same series is not a drain.
        var drain = Fight(With.Drain);
        Near(drain.Healed, drain.Uses[1] * 0.2725 * 10_000_000, 1.0, "Drain (cut at the maximum)");
        Assert(drain.Healed > 0 && drain.Healed <= drain.Lost, $"A drain heals at most what was lost: {drain.Healed} of {drain.Lost}");

        // Health Vamp: twice the weapon DPS with both powers, per proc (one per two uses).
        var vamp = Fight(With.Vamp);
        var perProc = MeasuredClassDamage.HealthVampHeal(MeasuredClassDamage.DamagePower.Of(100, 734, 734, 1.51));
        Near(perProc, 463, 0.01, "One Health Vamp heal of the captured Enforcer");
        Assert(vamp.Healed > 0 && vamp.Healed < (vamp.Uses[0] + vamp.Uses[1]) * 800, $"Health Vamp must heal per proc, healed {vamp.Healed}");

        // HP cost from the skill's text: 2 % of the maximum per use, and nothing else changes.
        var cost = Fight(With.Cost);
        Assert(cost.Lost - plain.Lost == cost.Uses[1] * 200_000, $"{cost.Uses[1]} uses must cost 200,000 HP each, cost {cost.Lost - plain.Lost:N0}");
        var textOnly = Fight(With.CostText);
        Assert(textOnly.Lost == plain.Lost && textOnly.Report.SynthesizedData.Any(s => s.Description.Contains("names an HP cost")),
            "A cost the captured HP never shows (the text of another class) must not be paid, and must be reported");
        Texts();

        // Damage taken: the class's own share, plus the cape's, never below 20 %. The rolls are the same in every run.
        Near(Fight(With.Nothing, taken: 0.8).Lost, plain.Lost * 0.8, 0.01, "Damage taken with 20 % class reduction");
        Near(Fight(With.Nothing, taken: 0.8, cape: 29).Lost, plain.Lost * 0.55, 0.01, "The cape's 25 % adds to it");
        Near(Fight(With.Nothing, taken: 0.1).Lost, plain.Lost * 0.2, 0.01, "The reduction stops at 80 %");
        Near(Fight(With.Nothing, taken: 1, knownCai: 0.5).Lost, plain.Lost * 2, 0.01, "Captured hits on characters with 50 % reduction");

        var again = Fight(With.Heal | With.Hot | With.Vamp);
        Assert(again.Healed == Fight(With.Heal | With.Hot | With.Vamp).Healed, "The same run must repeat");
        Console.WriteLine($"   OK: heals {heal.Healed:N0} / {boosted.Healed:N0} boosted, ticks {hot.Healed:N0}, drain {drain.Healed:N0}, Health Vamp {vamp.Healed:N0}, HP cost {cost.Lost - plain.Lost:N0}, damage taken 100/80/55/20 %");
    }

    /// <summary>Real skill texts of the 2026-12-14 data.</summary>
    private static void Texts()
    {
        void Cost(string text, double? share, bool perTarget = false, bool unknown = false)
        {
            var cost = MeasuredClassDamage.HpCostOf(text, out var open);
            Assert(cost?.Share == share && (cost?.PerTarget ?? false) == perTarget && open == unknown, $"HP cost of \"{text}\": {cost}, unknown {open}");
        }
        Cost("Always crits and can't miss. Costs 20% of your maximum health. (Replaces Unshackled)", 0.2);
        Cost("Cocoon your foe with your toxic webbing, costing 20% of your max HP, increasing the damage they take by 100% for 12 seconds.", 0.2);
        Cost("Regains some of your health a couple of moments after casting. (Costs 10% of Max Health per target)", 0.1, perTarget: true);
        Cost("removing your Convergence and burning you for 10% of your health per target hit.", 0.1, perTarget: true);
        Cost("A blade strike from the hilt. While using Blood Arts, costs 10% of your max HP.", null, unknown: true);
        Cost("Sacrifice your health and swear upon a Dark Pact, increasing the damage you take by 33% for 5 seconds", null, unknown: true);
        Cost("Lashes out on anyone too close, restoring 15% of your max HP per target hit. ", null);

        void Hot(string text, int seconds)
        {
            var captured = new CapturedClassProfile { Skills = [new() { Slot = 1, Description = text }] };
            captured.Auras["Immorality"] = new() { Name = "Immorality", TargetScope = "self", DurationSeconds = 12 };
            Assert(MeasuredClassDamage.HotDurationMs(captured) == seconds * 1000, $"Heal over time of \"{text}\": {MeasuredClassDamage.HotDurationMs(captured)} ms");
        }
        Hot("If Shackled is active, applies Soul Fend to yourself, a HoT for 5 seconds, stacks to 5. If Unshackled is active, applies Soul Breach to your target, a DoT for 9 seconds.", 5);
        Hot("Applies Soul Void, increasing your Haste, HoT power, and DoT power by 30% for 12 seconds.", 0);
        Hot("Applies Frostval Gifts to you and your allies, a 10 second HoT.", 10);
        Hot("Immorality strengthens your magic, increasing your Haste by 20% and healing you over time.", 12);
        Hot("Supercharge your armor, healing you over time.", 0);
    }

    private static GameDatabase Database(With with, double taken, double knownCai)
    {
        CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
        var cls = new CapturedClassProfile
        {
            Name = "Sustain Bencher", ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" },
                new() { Slot = 1, SkillID = 2, Name = "Quick", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1,
                        DamageSource = with.HasFlag(With.Drain) ? "Leech3" : "AP2",
                        Description = (with & (With.Cost | With.CostText)) != 0 ? "Deals damage. Costs 2% of your maximum health." : "" }
            ]
        };
        cls.StatsByProfile[Gear] = new()
        {
            Level = 100, MaxHealth = 3000, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300,
            Modifiers = new() { ["cai"] = taken }
        };
        var bucket = new CapturedSkillCombat
        {
            ByActRef = { ["aa"] = Uses(90, 100), ["a1"] = Uses(60, 500) },
            Weapon = new() { ItemID = 991, Range = 1 },
            Fights = new() { Windows = 18, WindowDamageSum = 39_000 }
        };
        if (with.HasFlag(With.Heal))
        {
            // A party skill: two players healed per use, the player himself once.
            bucket.ByActRef["a1"].HealHits = 120;
            bucket.ByActRef["a1"].HealSum = 120 * 300;
        }
        if (with.HasFlag(With.Hot))
            bucket.HotTicks = new() { Ticks = 180, Sum = 180 * 40, Max = 40, Samples = [40, 40, 40] };
        if (with.HasFlag(With.Vamp))
        {
            bucket.ByActRef["p4"] = Uses(75, 200);
            bucket.Fights.WindowDamageSum += 75 * 200;
        }
        if (with.HasFlag(With.Cost))
            cls.Vitals = new() { HpByCause = { [HpCauses.Cast] = new() { Samples = 50, Losses = 50, ElapsedMs = 60_000, PermilleHistogram = new() { [-20] = 50 } } } };
        if (with.HasFlag(With.Drain))
            cls.Vitals = new()
            {
                HpByCause = { [HpCauses.Cast] = new() { Samples = 110, Gains = 110, ElapsedMs = 60_000, PermilleHistogram = new() { [150] = 60, [270] = 50 } } }
            };
        cls.SkillCombatByProfile[Gear + "|I991"] = bucket;

        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        db.Classes[cls.Name] = cls;
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };
        var key = GameDatabase.GetMonsterKey(990, "Dummy");
        var monster = new CapturedMonster { Key = key, ID = 990, Name = "Dummy", Level = 100, MaxHP = 100_000_000 };
        monster.Combat.Hits = 100;
        monster.Combat.TotalDamage = 100 * 8000;
        monster.Combat.AttacksObserved = 100;
        monster.Combat.AttackIntervalSamples = 100;
        monster.Combat.TotalAttackIntervalMs = 100 * 2000;
        db.Monsters[key] = monster;
        if (knownCai > 0)
        {
            var hits = new MonsterHitBucket { Hits = 100, HitDamage = 100 * 8000 };
            hits.HitsByCai.Add(knownCai.ToString(System.Globalization.CultureInfo.InvariantCulture), 100);
            (db.CombatWorld ??= new()).Monsters[key] = new MonsterCombatDetail { Hits = { ["L91-100|Attack1"] = hits } };
        }
        return db;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
