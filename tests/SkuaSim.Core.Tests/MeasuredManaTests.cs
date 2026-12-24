using System.Text.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 54. Captured mana gains and costs (World/MeasuredClassMana.cs). The gains per hit are values of real captured classes
/// (2026-12-13 data); the fight uses a fixture class with round numbers.
/// </summary>
internal static class MeasuredManaTests
{
    private const string Signature = "W9:100|C9:100|H9:100|K9:100";
    private const string Gear = "100|R10|" + Signature;

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("54. Testing captured mana: gains per hit, dodge and proc, costs by gear, and skills limited by mana...");

        // Fixed gains (MindBreaker): 6 per auto attack, 9 per crit, nothing on a skill, 3 per monster hit.
        var fixedGains = Find(Class(15, [.. Hits(20, 447, 3070, 0, 6), .. Hits(20, 1343, 3070, 1, 9)], Hits(20, 447, 3070, 0, -15),
            taken: new() { ByOwnHpRatio = { [1] = Cell((3, 218), (6, 8)) } }));
        Assert(fixedGains is { PerMonsterAttack: 3 } && fixedGains.BySlot[0] is { Hit: { Flat: 6, PerOwnHealth: 0 }, Crit: { Flat: 9, PerOwnHealth: 0 } },
            "Equal gains must be read as fixed ones");
        Assert(fixedGains!.BySlot[1]!.Hit!.Value.For(2000, 3000) == 0, "A change of exactly the cost is no gain");

        // Damage-proportional gains (Mage): a 20 mana skill that changes the mana by -6 at 1,968 damage and 3,070 max HP, about 22 x the ratio.
        var line = Find(Class(20, Hits(20, 300, 3070, 0, 4), [.. Hits(10, 1968, 3070, 0, -6), .. Hits(10, 984, 3070, 0, -13)]))!.BySlot[1]!;
        Assert(Math.Abs(line.Hit!.Value.For(1968, 3070) - 14) < 0.01 && Math.Abs(line.Hit.Value.For(984, 3070) - 7) < 0.01, "The gain must follow damage / own max HP");
        Assert(Math.Abs(line.Hit.Value.For(50_000, 3070) - 14) < 0.01, "The gain must stay inside the captured damage range");
        Assert(Math.Abs(line.Crit!.Value.For(1968, 3070) - 21) < 0.01, "Without captured crits a crit gives 1.5 times a hit");

        // An agile class (Rogue): 9 per dodge, in half of the monster attacks.
        var agile = Class(10, Hits(20, 400, 3000, 0, 3), Hits(20, 400, 3000, 0, -10), taken: new() { AllAvoided = Cell((9, 289), (12, 11), (0, 3)) });
        agile.Combat.AttacksTaken = 1000;
        agile.Combat.DodgesTaken = 500;
        Assert(Find(agile)!.PerMonsterAttack == 4.5, "The dodge gain must be weighted with the real dodges");

        // The same gear changes the costs (Arachnomancer's skill 4: 14 instead of 21).
        var cheap = Class(21, Hits(60, 400, 3000, 0, 3), Hits(20, 400, 3000, 0, -21));
        cheap.ManaByProfile["L91-100|R10|" + Signature] = new() { ByCause = { ["cast:aa"] = Bucket(Hits(60, 400, 3000, 0, 3)), ["cast:a1"] = Bucket(Hits(20, 400, 3000, 0, -14)) } };
        Assert(Math.Abs(Find(cheap)!.BySlot[1]!.CostFactor - 14 / 21.0) < 0.001, "The cost must come from the character's own gear");

        // Martial Artist pays for a skill on the next auto attack: not this model.
        Assert(Find(Class(100, [.. Hits(20, 400, 3000, 0, 8), .. Hits(14, 400, 3000, 0, -42)], Hits(20, 400, 3000, 0, 0))) == null,
            "A class charged on its auto attacks must not be modelled");

        Fights(installation, tempDir);
        ConstantDamage();
    }

    /// <summary>
    /// 102. The sampler's fixed-damage weapon makes a proportional gain look constant, and a gain that fills the pool has no value. Real
    /// values of the 2026-12-23 data.
    /// </summary>
    private static void ConstantDamage()
    {
        Console.WriteLine("102. Testing captured mana behind one constant damage: the class's law for hits without own data...");
        bool Near(double value, double expected) => Math.Abs(value - expected) < 0.05 * expected;

        // Mage: auto attack 2 at 0.055 and 10 at 0.166 of the own HP; skill 2 (15 mana) 9 at 0.43, its 12 crits of 43 at 1.29 are too few to use.
        var mage = Find(Class(15, [.. Hits(20, 170, 3070, 0, 2), .. Hits(20, 510, 3070, 1, 10)], [.. Hits(20, 1320, 3070, 0, -6), .. Hits(12, 3960, 3070, 1, 28)]))!.BySlot[1]!;
        Assert(Near(mage.Hit!.Value.For(1320, 3070), 9) && Near(mage.Crit!.Value.For(3960, 3070), 40.5),
            $"A crit without data must follow the hits' law, not 1.5 x their constant gain: {mage.Crit!.Value.For(3960, 3070):0.0}");

        // Fixed gains stay fixed: Rogue 3 and 5 on the auto attack, 0 on the skills.
        var rogue = Find(Class(10, [.. Hits(20, 270, 3000, 0, 3), .. Hits(20, 1020, 3000, 1, 5)], Hits(20, 240, 3000, 0, -10)))!;
        Assert(rogue.BySlot[0]!.Crit!.Value.For(5000, 3000) == 5 && rogue.BySlot[1]!.Crit!.Value.For(5000, 3000) == 0, "A fixed gain must not grow with the damage");

        // Legion Revenant: its auto attack ("Recovers 15 mana on hit") fills the pool on every hit, only misses and full pools are left as "no change".
        var full = Class(15, [], Hits(18, 1077, 2155, 0, -11));
        full.Skills[0].Description = "A sinister spell of powerful dark energy. Recovers 15 mana on hit.";
        full.SkillCombat.ByActRef["aa"] = new() { Uses = 306, Hits = 25, Crits = 281 };
        for (var i = 0; i < 90; i++)
            full.Mana.ByCause["cast:aa"].RecordImplicitUnchanged(1, 0, 0);
        var auto = Find(full)!.BySlot[0]!;
        Assert(auto.Hit is { Flat: 15 } && Near(auto.Hit.Value.For(240, 2155), 15.9) && auto.Crit!.Value.For(736, 2155) >= 23,
            "A slot whose gains always filled the pool must take the class's law and the mana its text gives");

        // Arcana Invoker: the 15 mana of the text come in packets of their own.
        var apart = Class(0, Hits(20, 300, 3000, 0, 0), Hits(20, 420, 3000, 0, 0));
        apart.Skills[1].Description = "Recovers 15 mana on hit.";
        Assert(Find(apart)!.BySlot[1]!.Hit!.Value.Flat == 0, "A text alone must not add mana to a slot measured without it");
        apart.Mana.ByCause["uotls"] = Bucket(Hits(20, 0, 3000, 0, 15));
        Assert(Find(apart)!.BySlot[1]!.Hit!.Value.Flat == 15, "Mana sent apart from the cast must count");
        // FireLord Summoner's proc: 6 per hit and 26 per crit, and as many procs on a full pool (0), which are no evidence of a smaller gain.
        var procs = Class(0, Hits(20, 300, 3000, 0, 2), Hits(20, 420, 3000, 0, 3));
        procs.SkillCombat.ByActRef["p5"] = new() { Uses = 100, Results = 100, Hits = 50, Crits = 50 };
        procs.Mana.ByCause["cast:p5"] = Bucket([.. Hits(20, 100, 3000, 0, 6), .. Hits(20, 400, 3000, 1, 26)]);
        for (var i = 0; i < 60; i++)
            procs.Mana.ByCause["cast:p5"].RecordImplicitUnchanged(1, 0, 0);
        Assert(Near(Find(procs)!.PerProc["p5"], 16), $"Procs on a full pool must not lower the gain of a proc: {Find(procs)!.PerProc["p5"]:0.0}");

        // Frostval Barbarian: its own buff cuts the costs to 41 % in a long fight, not in a farm room. The factor is that of the phase.
        CapturedClassProfile Phase(string consumption)
        {
            var phase = Class(30, Hits(20, 300, 3000, 0, 2), Hits(20, 420, 3000, 0, 3));
            var context = phase.Mana.ByCause["cast:a1"].Context = new();
            for (var i = 0; i < 40; i++)
                context.Record(-12, 420, false, null, null, null, consumption);
            return phase;
        }
        Assert(MeasuredClassMana.CostFactors(Phase("0.41"))[1] is { } cut && Near(cut, 0.41) && MeasuredClassMana.CostFactors(Phase("1"))[1] == 1 &&
            MeasuredClassMana.CostFactors(Phase("1"))[2] == null, "Each phase must have its own mana cost factor, and none without data");
        Console.WriteLine("   OK: law for missing crits, fixed gains, always full pool, mana sent apart from the cast");
    }

    /// <summary>120 s: a 30 mana skill ready every 3 s, paid with 100 mana at the start, 6 per auto attack (2 s) and the passive +3 per 9 s.</summary>
    private static void Fights(SkuaInstallation installation, string tempDir)
    {
        var dir = Path.Combine(tempDir, "measuredmana");
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "Fight.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class Fight
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Skills.StartAdvanced("Mana Bencher", false, ClassUseMode.Base);
                bot.Combat.Attack("Dummy");
                bot.Sleep(120000);
            }
        }
        """);
        var skills = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(skills, """{ "Mana Bencher": { "Base": { "skillUseMode": "UseIfAvailable", "skillTimeout": 100, "skills": [ { "skillId": 1 } ] } } }""");

        SimulationReport Fight(string name, bool withMana, int procMana = 0)
        {
            var cls = Class(30, Hits(20, 100, 3000, 0, 6), Hits(20, 500, 3000, 0, -30));
            cls.StatsByProfile[Gear] = new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
            CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
            cls.SkillCombatByProfile[Gear + "|I991"] = new()
            {
                ByActRef = { ["aa"] = Uses(90, 100), ["a1"] = Uses(60, 500), ["p5"] = new() { Uses = 150, Results = 150 } },
                Fights = new() { Windows = 18, WindowDamageSum = 39_000 }
            };
            if (procMana > 0)
                cls.Mana.ByCause["cast:p5"] = Bucket(Hits(20, 1, 3000, 0, procMana));
            if (!withMana)
                cls.Mana = new();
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
                    Name = "Measured mana",
                    Player = new PlayerSetup { Level = 100, Class = "Mana Bencher", ClassRank = 10, Invulnerable = true },
                    Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                    Inventory = [Worn("Mana Bencher", "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                    Maps = new(StringComparer.OrdinalIgnoreCase)
                    {
                        ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Dummy", Cell = "r1", Count = 1, MaxHP = 100_000_000, Level = 1 }] }
                    },
                    Limits = new LimitsSetup { MaxVirtualMinutes = 10, MaxRealSeconds = 120 }
                }
            });
            Assert(report.FinalState != null, $"The mana fight must finish: {report.ExceptionText}");
            return report;
        }

        var limited = Fight("limited", true);
        var uses = limited.FinalState!.SkillUses;
        var income = 100 + 6 * uses[0] + 3 * 13; // at most 13 passive steps in 120 s
        Assert(uses[1] <= income / 30 && uses[1] >= income / 30 - 3, $"Skill 1 must be used as often as the mana allows (about {income / 30}): {uses[1]}");
        Assert(limited.FinalState.SkillsRefusedForMana > 0 && limited.SynthesizedData.All(s => s.Key != "mana-regen"), "Captured mana limits the skills and is not reported as missing");

        var free = Fight("free", false);
        Assert(free.FinalState!.SkillUses[1] > uses[1] * 3 / 2 && free.SynthesizedData.Any(s => s.Key == "mana-regen"), "Without captured mana the costs must not limit the skills, and the report says so");

        // A weapon proc per direct use that gives 10 mana pays for more skills.
        var procs = Fight("procs", true, procMana: 10).FinalState!.SkillUses[1];
        Assert(procs > uses[1], $"Weapon procs must give their captured mana: {procs} uses against {uses[1]}");
        Console.WriteLine($"   OK: skill uses in 120 s: {uses[1]} limited by mana, {procs} with mana procs, {free.FinalState.SkillUses[1]} without captured mana");
    }

    private static MeasuredClassMana? Find(CapturedClassProfile cls) => MeasuredClassMana.Find(cls, 100, 10, Signature);

    /// <summary>The Collector's tuples: [damage, own max HP, crit, mana change, $cmc x 1000, target max HP].</summary>
    private static int[][] Hits(int count, int damage, int ownHealth, int crit, int change) =>
        [.. Enumerable.Range(0, count).Select(_ => new[] { damage, ownHealth, crit, change, 1000, 100_000_000 })];

    private static CapturedManaBucket Bucket(int[][] hits)
    {
        var bucket = new CapturedManaBucket();
        foreach (var t in hits)
        {
            bucket.Record(t[3], 1000, 1, 0, t[2]);
            bucket.RecordHpRelTuple(t);
        }
        return bucket;
    }

    private static CapturedManaCell Cell(params (int Change, int Count)[] values)
    {
        var cell = new CapturedManaCell();
        foreach (var (change, count) in values)
            for (var i = 0; i < count; i++)
                cell.Record(change, null);
        return cell;
    }

    private static CapturedClassProfile Class(int cost, int[][] auto, int[][] skill, CapturedManaContext? taken = null)
    {
        var cls = new CapturedClassProfile
        {
            Name = "Mana Bencher", ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1 },
                new() { Slot = 1, SkillID = 2, Name = "Costly", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, MpCost = cost, TargetType = "h", MaxTargets = 1 }
            ]
        };
        cls.Mana.ByCause["cast:aa"] = Bucket(auto);
        cls.Mana.ByCause["cast:a1"] = Bucket(skill);
        if (taken != null)
            cls.Mana.ByCause["taken"] = new() { Context = taken };
        return cls;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
