using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 112. The healing no heal result shows, from the class sampler's phases together (World/MeasuredClassDamage.SoloHealing.cs): a gain on one
/// own skill, a drain that always ended at full HP (its least size), the 2 % for an avoided attack, heals at an aura's end per second, a
/// weapon's lifesteal as measured, the HP a skill takes, the passive regeneration never counted, a hidden phase never used, and the same result for the same seed.
/// <c>SKUASIM_CORE_ONLY=healing</c> runs this. Fixtures with round numbers.
/// </summary>
internal static class ClassHealingTests
{
    private const string Name = "Healing Bencher", Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";
    private const int MaxHp = 1_000_000;

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("112. Testing drains cut at full HP, heals on avoided attacks and the other healing without a result, from the class sampler...");
        var dir = Path.Combine(tempDir, "healing");
        Directory.CreateDirectory(dir);
        SimulationReport Fight(string name, Action<CapturedClassProfile>? phaseA = null, Action<CapturedClassProfile>? phaseB = null, string source = "AP2", int proc = 0, string text = "", bool useSkill = true) =>
            Run(installation, dir, Save(Data(phaseA, phaseB, source, proc, text), dir, name), proc, useSkill);

        var plain = Fight("plain");
        Assert(plain.FinalState.TotalHealingDone == 0, $"No gain captured, so no healing: {plain.FinalState.TotalHealingDone}");
        Assert(plain.FinalState.PlayerDodges > 25 && plain.FinalState.SkillUses[1] >= 8, "The fight must have avoided attacks and skill uses");

        // Whole gains on skill 1, three per phase: too few in one phase, enough together. The regeneration (15 %) among them is not the skill's.
        void Whole(CapturedClassProfile p) => Cast(p, "cast:a1", new() { [50] = 3, [150] = 2 });
        PerUse(Fight("whole", Whole, Whole), 0.0525, "Gains of skill 1 from both phases");
        // The same gains when most are 15 %: then this is the skill's size.
        void Fifteen(CapturedClassProfile p) => Cast(p, "cast:a1", new() { [150] = 6 });
        PerUse(Fight("fifteen", Fifteen, Fifteen), 0.1525, "A skill that gives 15 %", least: 0.4); // more than the monster takes: often cut
        Assert(Fight("few", p => Cast(p, "cast:a1", new() { [50] = 4 })).FinalState.TotalHealingDone == 0, "Four gains are too few");

        // A drain whose gains all ended at full HP: 20 rises of 5 % on average in one phase, 7 % in the other. The highest is its least size.
        void Cut(CapturedClassProfile p, double share)
        {
            p.Combat.HealEvents = 20;
            p.Vitals!.HpByCause[HpCauses.Cast] = new() { CensoredSamples = 60, CensoredDeltaSum = (long)(20 * share * MaxHp), CensoredElapsedMs = 90_000 };
        }
        var drain = Fight("cut", p => Cut(p, 0.05), p => Cut(p, 0.07), "Leech1");
        PerUse(drain, 0.07, "A drain that was always cut");
        Assert(drain.SynthesizedData.Any(s => s.Key.StartsWith("least-heal:", StringComparison.Ordinal)), "The unknown size must be reported");
        PerUse(Fight("hidden", p => Cut(p, 0.05), null, "Leech1"), 0.05, "Without the other phase (what --out-of-sample does) its gains are not used");
        Assert(Fight("no-drain", p => Cut(p, 0.05), p => Cut(p, 0.07)).FinalState.TotalHealingDone == 0, "Cut gains of a skill that drains nothing are not a drain");
        // Whole gains are better than the bound of the cut ones, and never added to them.
        PerUse(Fight("both", p => { Cut(p, 0.05); Cast(p, "cast:a1", new() { [50] = 6 }); }, p => Cut(p, 0.05), "Leech1"), 0.0525, "Whole and cut gains count once");

        // 2 % per avoided attack, twice as much for two in one packet; every fifth one gives nothing.
        void Avoid(CapturedClassProfile p) => Taken(p, new() { [0] = 25, [20] = 90, [40] = 10 }, 110L * 20_000);
        var avoid = Fight("avoid", Avoid, useSkill: false);
        Near(avoid.FinalState.TotalHealingDone / (avoid.FinalState.PlayerDodges * 0.02 * MaxHp), 0.8, 0.12, "Healing per avoided attack");
        Assert(avoid.FinalState.PlayerDamageTaken > avoid.FinalState.TotalHealingDone, "The fight must leave room for every heal");
        Assert(Fight("no-avoid", p => Taken(p, new() { [0] = 60, [20] = 5 }, 100_000)).FinalState.TotalHealingDone == 0, "A class that mostly gains nothing has no such heal");

        // Heals at an aura's end, cut at full HP: 30 of 5 % in the 190 s of the phase, for the 30 s of this fight. Smaller ones may be regeneration.
        void Aura(CapturedClassProfile p, double share) => p.Vitals!.HpByCause[HpCauses.Aura] = new() { CensoredSamples = 30, CensoredDeltaSum = (long)(30 * share * MaxHp), CensoredElapsedMs = 100_000 };
        var aura = Fight("aura", p => Aura(p, 0.05), useSkill: false).FinalState.TotalHealingDone;
        Near(aura / (30 * 0.05 * MaxHp / (180 * 180 / 170.0) * 30), 1, 0.12, "Heals at an aura's end, per second");
        Assert(Fight("small-aura", p => Aura(p, 0.01)).FinalState.TotalHealingDone == 0, "Small rises are not a heal of the class");

        // Elysium (p12) never raised the HP although the class was below full HP: the weapon's estimated lifesteal must not count.
        void Hurt(CapturedClassProfile p) => p.Vitals!.HpByCause[HpCauses.Taken] = new() { Samples = 100, Losses = 100, ElapsedMs = 100_000, CensoredSamples = 1 };
        Assert(Fight("no-vitals", p => p.Vitals = null, p => p.Vitals = null, proc: 12).FinalState.TotalHealingDone > 0, "Without HP data the estimate stays");
        Assert(Fight("elysium", Hurt, Hurt, proc: 12).FinalState.TotalHealingDone == 0, "A lifesteal the captured HP never shows must not heal");

        // A skill whose landed uses mostly show no gain: 20 of 120 uses, so about one in six.
        var rare = Fight("rare", p => { Cast(p, "cast:a1", new() { [50] = 20 }); p.Vitals!.HpByCause[HpCauses.Cast] = new() { Samples = 20, Gains = 20 }; }).FinalState;
        Assert(rare.TotalHealingDone < 0.5 * 0.0525 * MaxHp * rare.SkillUses[1], $"Uses without a gain must count: {rare.TotalHealingDone}");

        // HP a skill takes although its text says nothing: 0.5 % per use, and nothing else changes.
        void Loses(CapturedClassProfile p) => p.Vitals!.CastByActRef = new(StringComparer.Ordinal)
            { ["selfdamage:a1"] = new() { Samples = 60, Losses = 60, DeltaSum = -60 * 5_000, ElapsedMs = 10_000, PermilleHistogram = new() { [-5] = 60 } } };
        var cost = Fight("cost", Loses, Loses).FinalState;
        Assert(plain.FinalState.Health - cost.Health == cost.SkillUses[1] * 5_000 && cost.PlayerDamageTaken == plain.FinalState.PlayerDamageTaken,
            $"{cost.SkillUses[1]} uses must cost 5,000 HP each, cost {plain.FinalState.Health - cost.Health}");

        var half = Fight("half", p => Cast(p, "cast:a1", new() { [50] = 6 }), text: "Healing you for half of your missing health.").FinalState;
        Assert(half.TotalHealingDone > 0 && half.Health > plain.FinalState.Health, "Half of the missing HP");

        var again = Fight("avoid", Avoid, useSkill: false);
        Assert(Numbers(again) == Numbers(avoid), $"The same run must repeat: {Numbers(again)} and {Numbers(avoid)}");
        Console.WriteLine($"   OK: {drain.FinalState.TotalHealingDone:N0} by a cut drain, {avoid.FinalState.TotalHealingDone:N0} for {avoid.FinalState.PlayerDodges} avoided attacks, {aura:N0} by an aura, no double count, repeatable");
    }

    /// <summary>One fight for test 13: the same numbers in another process.</summary>
    public static string Fingerprint(SkuaInstallation installation, string workDir) => Numbers(Run(installation, workDir, Save(Data(p =>
    {
        Cast(p, "cast:a1", new() { [50] = 6, [80] = 6 });
        Taken(p, new() { [0] = 25, [20] = 90 }, 90L * 20_000);
    }, null, "AP2", 0, ""), workDir, "healing"), 0, true));

    private static string Numbers(SimulationReport r) => $"{r.FinalState.TotalHealingDone}:{r.FinalState.Health}:{r.FinalState.PlayerDodges}:{r.FinalState.TotalDamageDealt}";

    /// <summary>The fight never fills the HP for long, so a use gives its whole share (the first ones may be cut).</summary>
    private static void PerUse(SimulationReport r, double share, string what, double least = 0.75)
    {
        var perUse = r.FinalState.TotalHealingDone / (double)r.FinalState.SkillUses[1] / MaxHp;
        Assert(perUse > share * least && perUse <= share * 1.001, $"{what}: at most {share:P2} per use, got {perUse:P2} over {r.FinalState.SkillUses[1]} uses");
    }

    private static void Cast(CapturedClassProfile phase, string key, SortedDictionary<int, long> bins)
    {
        var count = bins.Values.Sum();
        phase.Vitals!.CastByActRef = new(StringComparer.Ordinal) { [key] = new() { Samples = count, Gains = count, ElapsedMs = 10_000, PermilleHistogram = bins } };
        phase.Vitals.HpByCause.TryAdd(HpCauses.Cast, new() { CensoredSamples = 60 }); // the other uses, at full HP
    }

    private static void Taken(CapturedClassProfile phase, SortedDictionary<int, long> bins, long sum) => phase.Vitals!.HpByCause[HpCauses.Taken] = new()
    {
        Samples = bins.Values.Sum(), Unchanged = bins.GetValueOrDefault(0), Gains = bins.Where(b => b.Key > 0).Sum(b => b.Value), GainSum = sum, ElapsedMs = 100_000, PermilleHistogram = bins, CensoredSamples = 5
    };

    private static SimulationReport Run(SkuaInstallation installation, string dir, string data, int proc, bool useSkill)
    {
        var script = Path.Combine(dir, useSkill ? "HealSkill.cs" : "HealAuto.cs");
        File.WriteAllText(script, $$"""
            using Skua.Core.Interfaces;

            public class Heal
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    bot.Combat.Attack(1);
                    for (int i = 0; i < 60; i++)
                    {
                        {{(useSkill ? "if (bot.Skills.CanUseSkill(1)) bot.Skills.UseSkill(1);" : "")}}
                        bot.Sleep(500);
                    }
                }
            }
            """);
        ItemSetup Worn(string item, string category, int? id = null, int procId = 0) => new()
        { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9, ProcID = procId };
        var report = new SimulationRunner(installation).Run(new SimulationRunOptions
        {
            ScriptPath = script, GameDataPath = data, SeedOverride = 7, ClassSpecsPath = Path.Combine(dir, "none.json"),
            Scenario = new Scenario
            {
                Name = "Class healing",
                Player = new PlayerSetup { Level = 100, Class = Name, ClassRank = 10, MaxHealth = MaxHp },
                Location = new LocationSetup { Map = "bench", Cell = "r1", Pad = "Left" },
                Inventory = [Worn(Name, "Class"), Worn("Blade", "Sword", 991, proc), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
                Maps = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["bench"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Monster 990", Cell = "r1", Id = 990, Count = 1, MaxHP = 2_000_000_000, Level = 100 }] }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 5, MaxRealSeconds = 120 }
            }
        });
        Assert(report.Outcome == SimulationOutcome.Completed && report.Deaths == 0, $"The fight must finish alive: {report.ExceptionText ?? report.StopReason}, {report.Deaths} deaths");
        return report;
    }

    /// <summary>Two farm phases: 1,000 attacks of 12,500 (1.25 % of the max HP), 40 % avoided; an attack every 250 ms.</summary>
    private static GameDatabase Data(Action<CapturedClassProfile>? phaseA, Action<CapturedClassProfile>? phaseB, string source, int proc, string text)
    {
        CapturedClassProfile Class() => new()
        {
            Name = Name, ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1, DamageSource = "AP2" },
                new() { Slot = 1, SkillID = 2, Name = "Take", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1, DamageSource = source, Description = text }
            ],
            StatsByProfile =
            {
                [Gear] = new() { Level = 100, MaxHealth = 3000, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 }
            },
            SkillCombatByProfile = { [Gear + "|I991"] = Bucket(proc) }
        };
        static CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
        static CapturedSkillCombat Bucket(int proc)
        {
            var bucket = new CapturedSkillCombat
            {
                ByActRef = { ["aa"] = Uses(90, 100_000), ["a1"] = Uses(60, 100_000) }, Weapon = new() { ItemID = 991, Range = 1 }, Fights = new() { Windows = 18, WindowDamageSum = 15_000_000 }
            };
            if (proc > 0)
                bucket.ByActRef["p" + proc] = Uses(60, 0);
            return bucket;
        }
        CapturedClassProfile Phase(Action<CapturedClassProfile>? change)
        {
            var phase = Class();
            phase.Vitals = new() { MaxHpSeen = MaxHp, CastByActRef = new(StringComparer.Ordinal) };
            phase.Combat = new() { AttacksTaken = 1000, DodgesTaken = 400, TotalDamageTaken = 600 * 12_500 };
            phase.BenchRooms = new() { [CapturedBenchRoom.RoomKey("bench", "r1", 990, 991)] = new() { Hits = 150, MonsterMaxHP = 4000, Fights = new() { Fights = 10, Windows = 18, HpMaxKnown = 10, HpMaxSum = 40_000 } } };
            change?.Invoke(phase);
            return phase;
        }

        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        var cls = db.Classes[Name] = Class();
        cls.SamplerByPhase = new() { ["farm-a"] = Phase(phaseA), ["farm-b"] = Phase(phaseB) };
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };
        var monster = db.Monsters["id:990"] = new() { Key = "id:990", ID = 990, Name = "Monster 990", Level = 100, MaxHP = 4000 };
        monster.SoloCombat = new() { AttacksObserved = 100, Hits = 100, TotalDamage = 100L * 12_500 };
        db.CombatWorld = new();
        var intervals = new Tally(128);
        intervals.Add(200, 50);
        var detail = db.CombatWorld.Monsters[monster.Key] = new() { Intervals = intervals, SoloIntervals = intervals };
        detail.SoloHitsByCai.Add("1", 60);
        return db;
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
