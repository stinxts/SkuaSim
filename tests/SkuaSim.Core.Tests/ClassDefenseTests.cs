using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 110. How a class takes monster attacks (World/MeasuredClassDefense.cs): the monster's own misses and the class's dodge without counting a
/// miss twice, the damage of a landed attack against hits measured alone, no second count of the captured <c>$cai</c>, the cape's part, max HP
/// scaled to gear and level, the fallbacks (no sampler data, other rank, a hidden phase, a monster nobody captured), the fight's real length,
/// and the same result for the same seed. <c>SKUASIM_CORE_ONLY=defense</c> runs this. Fixtures with round numbers.
/// </summary>
internal static class ClassDefenseTests
{
    private const string Name = "Defense Bencher", Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";
    private const int Alone = 990, Mixed = 992, Unknown = 993;

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("110. Testing monster misses, the class's dodge, damage per landed attack and max HP from the class sampler...");
        var dir = Path.Combine(tempDir, "defense");
        Directory.CreateDirectory(dir);
        TestFightLength();

        // Without sampler data: the formula's dodge and HP, all of the hit; the monster still misses 20 % of its attacks.
        var plainData = Save(Data(sampler: false), dir, "plain");
        SimulationReport Fight(string data, int monster = Alone, int rank = 10, int level = 100, int cape = 9, int proc = 0, bool ownHealth = false, int? dps = null) =>
            Run(installation, dir, data, monster, rank, level, cape, proc, ownHealth, dps);
        var plain = Fight(plainData);
        var plainDodge = plain.FinalState.EvasionChance;
        Assert(plainDodge is > 0.01 and not (> 0.24 and < 0.26), $"The formula's dodge, which must differ from the captured 25 %: {plainDodge}");
        Check(plain, 1 - 0.8 * (1 - plainDodge), 1000, "no sampler data");
        int health = Fight(plainData, ownHealth: true).FinalState.MaxHealth, health50 = Fight(plainData, level: 50, ownHealth: true).FinalState.MaxHealth;
        int baseHp = CoreStatRatings.BaseHp(100), baseHp50 = CoreStatRatings.BaseHp(50);

        // The class avoids 25 % of what does not miss, and 40 % of the hit gets through; three times the HP from Endurance.
        var data = Save(Data(maxHp: baseHp + 3 * (health - baseHp)), dir, "sampler");
        var measured = Fight(data);
        Near(measured.FinalState.EvasionChance, 0.25, 0.001, "The class's dodge has no misses in it");
        Check(measured, 1 - 0.8 * 0.75, 400, "sampler data");
        Check(Fight(data, Mixed), 1 - 0.9 * 0.75, 200, "a monster of the mixed totals keeps the class's share");
        Near(Fight(data, ownHealth: true).FinalState.MaxHealth, baseHp + 3 * (health - baseHp), 3, "Max HP as captured");
        Near(Fight(data, level: 50, ownHealth: true).FinalState.MaxHealth, baseHp50 + 3 * (health50 - baseHp50), 3, "Max HP scaled to level 50");
        Assert(measured.ClassData.Single().Description.Contains("defense there: dodge 0.25, damage taken x 0.40, HP from Endurance x 3.00"), $"The report must say it: {measured.ClassData.Single().Description}");
        Assert(measured.ToMarkdown().Contains("| Monster data: miss chance | solo: Monster 990 |"), "The report must name the source of the misses");

        // The captured $cai of 0.5 is part of the 0.4 already; without sampler data it applies.
        Check(Fight(Save(Data(cai: 0.5), dir, "cai")), 0.4, 400, "$cai is not counted again");
        Check(Fight(Save(Data(sampler: false, cai: 0.5), dir, "cai-plain")), 1 - 0.8 * (1 - plainDodge), 500, "$cai without sampler data");

        // Another cape than the sampler's: -25 % stops at the server's 20 %, +35 % adds up.
        Near(PerHit(Fight(data, cape: 29)), 200, 8, "Penitence");
        Near(PerHit(Fight(data, cape: 12)), 750, 25, "Avarice");

        // The sampler's Valiance weapon raised its Endurance: that is the weapon's, not the class's.
        var valiance = Fight(plainData, proc: 9, ownHealth: true).FinalState.MaxHealth;
        var valianceData = Save(Data(maxHp: valiance, proc: 9), dir, "valiance");
        Assert(valiance > health + 100 && Fight(valianceData, proc: 9, ownHealth: true).FinalState.MaxHealth == valiance && Fight(valianceData, ownHealth: true).FinalState.MaxHealth == health,
            "A Valiance weapon's HP must go with the weapon");
        // Lacerate's part of the captured share too: 0.4 with it is 0.44 without.
        var lacerate = Save(Data(proc: 7), dir, "lacerate");
        Near(PerHit(Fight(lacerate, proc: 7)), 400, 15, "Lacerate as captured");
        Near(PerHit(Fight(lacerate)), 440, 15, "The same class without Lacerate");

        // Without the phase whose monster was measured alone (what --out-of-sample does), the other phase's share against the mixed totals is left.
        var hidden = Data();
        hidden.Classes[Name].SamplerByPhase!.Remove("farm-a");
        Near(PerHit(Fight(Save(hidden, dir, "hidden"))), 900, 30, "The hidden phase must not be used");

        // Another class rank than the sampler's: nothing of it.
        var low = Fight(data, rank: 1);
        Near(low.FinalState.EvasionChance, plainDodge, 0.001, "The dodge of another rank");
        Assert(low.FinalState.PlayerDamageTaken == Fight(plainData, rank: 1).FinalState.PlayerDamageTaken, "The damage of another rank must be that without sampler data");
        Assert(Fight(data, rank: 1, ownHealth: true).FinalState.MaxHealth == health, "The HP of another rank");

        // Too few attacks for a share: the formula stays.
        var few = Data();
        foreach (var phase in few.Classes[Name].SamplerByPhase!.Values)
            phase.Combat = new() { AttacksTaken = 20, DodgesTaken = 15, TotalDamageTaken = 100 };
        Check(Fight(Save(few, dir, "few")), 1 - 0.8 * (1 - plainDodge), 1000, "20 attacks");

        // A monster nobody captured misses like the others (median of 20 % and 10 %), and the report says that this is an estimate.
        var estimated = Fight(data, Unknown);
        var chance = estimated.SynthesizedData.Single(s => s.Key == "miss:monster 993");
        Assert(chance.Description.Contains("assuming"), chance.Description);
        Near(Avoided(estimated), 1 - 0.85 * 0.75, 0.05, "The estimated miss chance");
        Assert(measured.SynthesizedData.All(s => !s.Key.StartsWith("miss:", StringComparison.Ordinal)), "Captured misses are not synthesized");

        // Both numbers from the scenario: the plain fight without avoided attacks, as before.
        var both = Fight(data, dps: 1000);
        Assert(both.FinalState.PlayerDodges == 0, "The scenario's DPS and HP together switch avoided attacks off");
        Near(PerHit(both), 1000, 30, "The scenario's fight takes whole hits");

        var again = Fight(data);
        Assert(Numbers(again) == Numbers(measured), $"The same run must repeat: {Numbers(again)} and {Numbers(measured)}");
        Console.WriteLine($"   OK: {Avoided(measured):P0} avoided (20 % misses, 25 % dodge), {PerHit(measured):0} per landed attack of 1,000, max HP {health:N0} -> {baseHp + 3 * (health - baseHp):N0}, fallbacks, repeatable");
    }

    /// <summary>One fight for test 13: the same numbers in another process.</summary>
    public static string Fingerprint(SkuaInstallation installation, string workDir) =>
        Numbers(Run(installation, workDir, Save(Data(maxHp: 6000), workDir, "defense"), Alone, 10, 100, 9, 0, false, null));

    private static string Numbers(SimulationReport r) =>
        $"{r.FinalState.PlayerAttacksTaken}:{r.FinalState.PlayerDodges}:{r.FinalState.PlayerDamageTaken}:{r.FinalState.TotalDamageDealt}:{r.FinalState.MaxHealth}";

    private static void TestFightLength()
    {
        static CapturedClassProfile Phase(int windows, long markedMs, long runs = 1)
        {
            var phase = new CapturedClassProfile { BenchRooms = new() { ["a|r|1|w1"] = new() { Fights = new() { Windows = windows } } }, SamplerInfo = new() { Runs = runs, MarkedMs = markedMs } };
            return phase;
        }
        Near(SamplerView.TimeOverWindows(Phase(28, 300_500)), 290 / 280.0, 1e-9, "The marked time without joining the room");
        Near(SamplerView.TimeOverWindows(Phase(28, 311_000, runs: 2)), 290 / 280.0, 1e-9, "Two runs joined twice");
        Near(SamplerView.TimeOverWindows(Phase(29, 295_000)), 1, 1e-9, "Never shorter than its windows");
        Near(SamplerView.TimeOverWindows(null), 180 / 170.0, 1e-9, "Without a marked time");
        Near(SamplerView.TimeOverWindows(Phase(28, 0)), 180 / 170.0, 1e-9, "A marked time of 0 is none");
    }

    private static double Avoided(SimulationReport r) => r.FinalState.PlayerDodges / (double)r.FinalState.PlayerAttacksTaken;

    private static double PerHit(SimulationReport r) => r.FinalState.PlayerDamageTaken / (double)(r.FinalState.PlayerAttacksTaken - r.FinalState.PlayerDodges);

    private static void Check(SimulationReport r, double avoided, double perHit, string what)
    {
        Assert(r.FinalState.PlayerAttacksTaken > 2000, $"{what}: {r.FinalState.PlayerAttacksTaken} attacks");
        Near(Avoided(r), avoided, 0.04, what + ", avoided");
        Near(PerHit(r), perHit, perHit * 0.02, what + ", damage per landed attack");
    }

    private static SimulationReport Run(SkuaInstallation installation, string dir, string data, int monster, int rank, int level, int cape, int proc, bool ownHealth, int? dps)
    {
        var script = Path.Combine(dir, "Defend.cs");
        File.WriteAllText(script, """
            using Skua.Core.Interfaces;

            public class Defend
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Combat.Attack(1);
                    bot.Sleep(600000);
                }
            }
            """);
        ItemSetup Worn(string item, string category, int? id = null, int pattern = 9, int procId = 0) => new()
        { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = level, EnhancementPatternID = pattern, ProcID = procId };
        var report = new SimulationRunner(installation).Run(new SimulationRunOptions
        {
            ScriptPath = script, GameDataPath = data, SeedOverride = 7, ClassSpecsPath = Path.Combine(dir, "none.json"),
            Scenario = new Scenario
            {
                Name = "Class defense",
                Player = new PlayerSetup { Level = level, Class = Name, ClassRank = rank, MaxHealth = ownHealth ? null : 100_000_000, DamagePerSecond = dps, RegenPercentPerSecond = ownHealth ? 100 : null },
                Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                Inventory = [Worn(Name, "Class"), Worn("Blade", "Sword", 991, procId: proc), Worn("Hat", "Helm"), Worn("Cloak", "Cape", pattern: cape)],
                Maps = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Monster " + monster, Cell = "r1", Id = monster, Count = 1, MaxHP = 2_000_000_000, Level = 100 }] }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 15, MaxRealSeconds = 120 }
            }
        });
        Assert(report.Outcome == SimulationOutcome.Completed, $"The fight must finish: {report.ExceptionText ?? report.StopReason}");
        return report;
    }

    /// <summary>
    /// The class with two farm phases of 1,000 attacks. farm-a: a monster measured alone, 1,000 per hit, 20 % misses, 600 landed, 40 % of the hit.
    /// farm-b: a monster of the mixed totals, 500 per hit, 10 % misses, 675 landed, 90 % of the hit (a poorer yardstick, so not used).
    /// </summary>
    private static GameDatabase Data(bool sampler = true, double cai = 1, int maxHp = 0, int proc = 0)
    {
        CapturedClassProfile Class(int maxHpSeen = 0) => new()
        {
            Name = Name, ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" },
                new() { Slot = 1, SkillID = 2, Name = "Quick", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" }
            ],
            StatsByProfile =
            {
                [Gear] = new()
                {
                    Level = 100, MaxHealth = 3000, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300,
                    Modifiers = new() { ["cai"] = cai }
                }
            },
            SkillCombatByProfile = { [Gear + "|I991"] = Bucket(proc) },
            Vitals = maxHpSeen > 0 ? new() { MaxHpSeen = maxHpSeen } : null
        };
        static CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
        static CapturedSkillCombat Bucket(int proc)
        {
            var bucket = new CapturedSkillCombat
            {
                ByActRef = { ["aa"] = Uses(90, 100), ["a1"] = Uses(60, 500) }, Weapon = new() { ItemID = 991, Range = 1 }, Fights = new() { Windows = 18, WindowDamageSum = 39_000 }
            };
            if (proc > 0)
                bucket.ByActRef["p" + proc] = Uses(20, 100);
            return bucket;
        }
        CapturedClassProfile Phase(int monster, long dodges, long damage, int maxHp)
        {
            var phase = Class(maxHp);
            phase.Combat = new() { AttacksTaken = 1000, DodgesTaken = dodges, TotalDamageTaken = damage };
            phase.BenchRooms = new()
            {
                [CapturedBenchRoom.RoomKey("elsewhere", "Enter", Unknown, 991)] = new(), // the room the character came from, without a hit
                [CapturedBenchRoom.RoomKey("bench", "r1", monster, 991)] = new() { Hits = 150, MonsterMaxHP = 4000, Fights = new() { Fights = 10, Windows = 18, HpMaxKnown = 10, HpMaxSum = 40_000 } }
            };
            return phase;
        }

        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        var cls = db.Classes[Name] = Class();
        if (sampler)
            cls.SamplerByPhase = new() { ["farm-a"] = Phase(Alone, 400, 600 * 400, maxHp), ["farm-b"] = Phase(Mixed, 325, 675 * 450, maxHp > 0 ? maxHp + 700 : 0) }; // a buff in one phase
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };
        db.CombatWorld = new();
        foreach (var (id, hit, misses) in new[] { (Alone, 1000, 20), (Mixed, 500, 10) })
        {
            var monster = db.Monsters["id:" + id] = new() { Key = "id:" + id, ID = id, Name = "Monster " + id, Level = 100, MaxHP = 4000 };
            // Alone also has totals that must not be used: no misses, half the hit.
            var alone = id == Alone;
            monster.Combat = Attacks(alone ? 500 : hit, alone ? 0 : misses);
            var detail = db.CombatWorld.Monsters[monster.Key] = new() { Intervals = Quarter() };
            if (!alone)
                continue;
            monster.SoloCombat = Attacks(hit, misses);
            detail.SoloIntervals = Quarter();
            detail.SoloHitsByCai.Add("1", 60);
        }
        return db;

        static CapturedCombatStats Attacks(int hit, int misses) => new() { AttacksObserved = 100, Hits = 60, Misses = misses, Dodges = 40 - misses, TotalDamage = 60L * hit };
        static Tally Quarter() // an attack every 250 ms, for many rolls in a short run
        {
            var tally = new Tally(128);
            tally.Add(200, 50);
            return tally;
        }
    }

    private static string Save(GameDatabase db, string dir, string name)
    {
        var path = Path.Combine(dir, name + ".json");
        File.WriteAllText(path, JsonConvert.SerializeObject(db));
        return path;
    }

    private static void Near(double value, double expected, double within, string what) =>
        Assert(Math.Abs(value - expected) <= within, $"{what}: expected {expected:0.###}, got {value:0.###}");

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
