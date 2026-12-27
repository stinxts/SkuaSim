using System.Text.Json.Nodes;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 129. The DoT of a class sampler phase with kills (<see cref="MeasuredClassDamage.HitDot"/>, World/SimWorld.MeasuredExtras.cs): every landed hit leaves ticks on its monster, which build up, end with it
/// and give the phase's average in fights as long as the phase's. The class is a fixture with round numbers. <c>SKUASIM_CORE_ONLY=hitdot</c> runs it.
/// </summary>
internal static class HitDotTests
{
    private const string Class = "Dot Bencher", Gear = "100|R10|W9:100|C9:100|H9:100|K9:100";

    /// <summary>What the dummy's fight shows per landed hit, and what the farm phase does; a DoT of 6 s, three ticks.</summary>
    private const int Full = 90, Farm = 55, Ticks = 3;

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private static bool Near(double value, double expected, double within) => Math.Abs(value / expected - 1) < within;

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("129. Testing DoT ticks of phases with kills...");
        var dir = Path.Combine(tempDir, "hitdot");
        Directory.CreateDirectory(dir);
        TestDelivered();
        var runner = new SimulationRunner(installation);
        TestBuildUp(runner, dir);
        TestAverage(runner, dir);
        TestAreaAndProtected(runner, dir);
        Console.WriteLine("   OK: the share by hand, over time, builds up and runs out, ends at the death, short fights less than long ones, the phase's average, every target its own, nothing while protected, runs repeat");
    }

    /// <summary>The share of the ticks a fight lives to see, by hand.</summary>
    private static void TestDelivered()
    {
        static double Share(params (int Bin, long Fights)[] lengths) => MeasuredClassDamage.HitDot.Delivered(lengths.ToDictionary(l => l.Bin, l => l.Fights), Ticks);
        Assert(Share((1500, 9)) == 0 && Share() == 0, "Dead before the first tick");
        // 5.125 s: hits of the first round see 2 of 3 ticks, those of the second 1, the last none.
        Assert(Near(Share((5000, 1)), (2000 * 2 + 2000 * 1) / 3.0 / 5125, 1e-9), "One fight of 5 s");
        Assert(Near(Share((5000, 1), (1500, 1)), (2000 * 2 + 2000 * 1) / 3.0 / (5125 + 1625), 1e-9), "Long fights have more of the hits");
        Assert(Share((300_000, 1)) is > 0.98 and < 1 && Share((3000, 1)) < Share((9000, 1)), "Nearly all in a long one");

        // The size: the measured average over that share, never above the full one; what it does not explain stays with the hits.
        MeasuredClassDamage.HitDot Of(int farm, int seconds)
        {
            var db = Database(farm, seconds);
            var file = Path.Combine(Path.GetTempPath(), $"skuasim-hitdot-{Environment.ProcessId}.json");
            File.WriteAllText(file, JsonConvert.SerializeObject(db));
            try
            {
                var catalog = Data(file);
                var worn = new[] { Item(Class, "Class", 9), Item("Blade", "Sword", 991), Item("Hat", "Helm", 9), Item("Cloak", "Cape", 9) };
                var profile = StatEngine.ComputeProfile(100, Class, 10, worn, catalog);
                Assert(profile.Fights.Count == 2 && profile.FightAgainst(100_000_000)!.Damage is { Dot: not null, HitTicks: null, UntimedTicksPerHit: 0 }, "The fight without kills keeps its timed DoT");
                var fight = profile.FightAgainst(3000)!.Damage;
                Assert(Near(fight.HitTicks!.PerHit * Share((seconds * 1000, 1)) + fight.UntimedTicksPerHit, farm, 0.02), $"Ticks and rest make the average: {fight.HitTicks} + {fight.UntimedTicksPerHit}");
                return fight.HitTicks;
            }
            finally { File.Delete(file); }
        }
        Assert(Of(40, 8) is { Rest: 0, Ticks: Ticks, DurationKnown: true } within && Near(within.PerHit, 40 / Share((8000, 1)), 0.02), "All of it as ticks");
        Assert(Of(80, 4) is { Rest: > 0.3 } over && Near(over.PerHit, Full, 0.02), "Never more than the fight without kills shows");
    }

    private static SkuaSim.Core.Data.GameDataCatalog Data(string file) => SkuaSim.Core.Data.GameDataCatalog.Load(file, null, includeContributions: false);

    private static Skua.Core.Models.Items.InventoryItem Item(string name, string category, int id) => new()
    { Name = name, CategoryString = category, ID = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9, Quantity = 1 };

    private sealed record Seen(long T, string Kind, int Skill, long Amount, long Left, int Target, string Reason);

    private static List<Seen> Fight(SimulationRunner runner, string dir, string name, string body, int monsterHp, int count = 1, Action<Scenario>? change = null, Action<GameDatabase>? data = null, int farmSeconds = 11)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                private IScriptInterface Bot;
                private void Hit(int seconds, int target = 1)
                {
                    for (var i = 0; i < seconds * 10; i++)
                    {
                        if (!Bot.Player.HasTarget) Bot.Combat.Attack(target);
                        Bot.Skills.UseSkill(1);
                        Bot.Sleep(100);
                    }
                }
                public void ScriptMain(IScriptInterface bot) { Bot = bot; {{body}} }
            }
            """);
        var db = Database(Farm, farmSeconds);
        data?.Invoke(db);
        var file = Path.Combine(dir, name + ".json");
        File.WriteAllText(file, JsonConvert.SerializeObject(db));
        ItemSetup Worn(string item, string category, int? id = null) => new() { Name = item, Category = category, Id = id, Equipped = true, EnhancementLevel = 100, EnhancementPatternID = 9 };
        var scenario = new Scenario
        {
            Name = "Hit DoT",
            Player = new PlayerSetup { Level = 100, Class = Class, ClassRank = 10, Invulnerable = true },
            Location = new LocationSetup { Map = "dots", Cell = "r1", Pad = "Left" },
            Inventory = [Worn(Class, "Class"), Worn("Blade", "Sword", 991), Worn("Hat", "Helm"), Worn("Cloak", "Cape")],
            Maps = new(StringComparer.OrdinalIgnoreCase) { ["dots"] = new MapSetup { Cells = ["Enter", "r1"], Monsters = [new() { Name = "Slime", Cell = "r1", Count = count, MaxHP = monsterHp, Level = 1 }] } },
            World = new WorldSetup { SynthesizeDrops = false, MonsterRespawnSeconds = 2 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
        };
        change?.Invoke(scenario);
        var timeline = Path.Combine(dir, name + ".jsonl");
        var r = runner.Run(new SimulationRunOptions { ScriptPath = script, GameDataPath = file, SeedOverride = 5, TimelineOutputPath = timeline, Scenario = scenario });
        Assert(r.Outcome == SimulationOutcome.Completed, $"{name} must complete: {r.Outcome} {r.ExceptionText}");
        Assert(r.SynthesizedData.Any(s => s.Key == "dot-per-hit:dot bencher"), "What is assumed is in the report");
        return File.ReadAllLines(timeline).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")).Select(l => JsonNode.Parse(l)!).Select(n => new Seen((long)n["t"]!, (string)n["kind"]!, (int?)n["skill"] ?? -9,
            (long?)n["amount"] ?? 0, (long?)n["hpLeft"] ?? 0, (int?)n["targetId"] ?? 0, (string?)n["reason"] ?? "")).ToList();
    }

    private static List<Seen> TicksOf(List<Seen> events) => events.Where(e => e.Kind == "hit" && e.Reason.Contains("damage over time")).ToList();
    private static List<Seen> HitsOf(List<Seen> events) => events.Where(e => e.Kind == "hit" && !e.Reason.Contains("damage over time")).ToList();

    /// <summary>One tick per 2 s from the first hit on, larger with every hit until as much runs out as comes in, and three more after the last hit.</summary>
    private static void TestBuildUp(SimulationRunner runner, string dir)
    {
        // 40,000 HP is still nearer to the farm phase than to the dummy.
        var events = Fight(runner, dir, "BuildUp", "Hit(40); bot.Combat.CancelAutoAttack(); bot.Combat.CancelTarget(); bot.Sleep(20000);", 40_000);
        var (hits, ticks) = (HitsOf(events), TicksOf(events));
        var perHit = Farm / MeasuredClassDamage.HitDot.Delivered(new Dictionary<int, long> { [11_000] = 1 }, Ticks);
        Assert(ticks[0].T == hits[0].T + 2000 && ticks.Zip(ticks.Skip(1), (a, b) => b.T - a.T).All(gap => gap == 2000), $"Every 2 s from the first hit: {string.Join(" ", ticks.Take(5).Select(t => t.T))}");
        // The tick at a time holds a third of every hit of the 6 s before it, counted in rounds from the first hit. The end may hold hits of the last round.
        foreach (var tick in ticks)
        {
            var round = (tick.T - hits[0].T) / 2000;
            var expected = Enumerable.Range(0, 2).Select(edge => hits.Count(h => (h.T - hits[0].T - edge) / 2000 is var r && r < round && r >= round - Ticks) * perHit / Ticks).ToList();
            Assert(tick.Amount >= 0.98 * expected.Min() - 1 && tick.Amount <= 1.02 * expected.Max() + 1, $"The tick at {tick.T} is {tick.Amount}, expected {string.Join(" or ", expected.Select(e => e.ToString("0")))}");
        }
        Assert(ticks[0].Amount < ticks[1].Amount && ticks[1].Amount < ticks[2].Amount, $"It builds up: {string.Join(" ", ticks.Take(6).Select(t => t.Amount))}");
        var last = hits[^1].T;
        Assert(ticks[^1].T >= last + 4000 && ticks[^1].T <= last + 6000 && ticks[^1].Amount < ticks[^3].Amount, $"It runs out within 6 s after the last hit at {last}: {string.Join(" ", ticks.TakeLast(5).Select(t => $"{t.T}:{t.Amount}"))}");
        Assert(Near(ticks.Sum(t => (double)t.Amount), hits.Count * perHit, 0.02), "Nothing is lost while the monster lives");
        var again = Fight(runner, dir, "BuildUp", "Hit(40); bot.Combat.CancelAutoAttack(); bot.Combat.CancelTarget(); bot.Sleep(20000);", 40_000);
        Assert(again.SequenceEqual(events), "The same run repeats");
    }

    /// <summary>Monsters that die: no tick after the death, less DoT per hit in short fights, and the phase's own average in fights as long as the phase's.</summary>
    private static void TestAverage(SimulationRunner runner, string dir)
    {
        (double PerHit, double Seconds) Farming(string name, int hp, int seconds)
        {
            var events = Fight(runner, dir, name, "Hit(900);", hp, farmSeconds: seconds);
            var (hits, ticks) = (HitsOf(events), TicksOf(events));
            var alive = false;
            foreach (var hit in events.Where(e => e.Kind == "hit"))
            {
                Assert(alive || !ticks.Contains(hit), $"{name}: the tick at {hit.T} comes from before the last death");
                alive = hit.Left > 0;
            }
            var deaths = events.Where(e => e.Kind == "hit" && e.Left == 0).Select(e => e.T).ToList();
            var starts = deaths.Prepend(-1).Select(d => hits.FirstOrDefault(h => h.T > d)?.T ?? -1).ToList();
            var mean = deaths.Zip(starts, (d, s) => (double)(d - s)).Average() / 1000;
            return (ticks.Sum(t => (double)t.Amount) / hits.Count, mean);
        }
        var (_, usual) = Farming("Measure", 3000, 11);
        var (own, length) = Farming("Usual", 3000, (int)Math.Round(usual));
        // Eight hits per fight are few for "evenly over the fight", and the last one leaves nothing.
        Assert(Near(own, Farm, 0.2), $"Fights of {length:0.0} s as in the phase ({usual:0} s): {own:0} DoT damage per hit, measured {Farm}");
        var (brief, briefly) = Farming("Brief", 1200, 11);
        var (lasting, longer) = Farming("Lasting", 9000, 11);
        Assert(briefly < 6 && longer > 20 && brief < 0.7 * lasting, $"Short fights less than long ones: {brief:0} in {briefly:0.0} s, {lasting:0} in {longer:0.0} s");
    }

    /// <summary>An area skill leaves its ticks on every monster it hits; those on a protected one do nothing until its protector is dead.</summary>
    private static void TestAreaAndProtected(SimulationRunner runner, string dir)
    {
        var events = Fight(runner, dir, "Area", "Hit(20);", 40_000, count: 3, data: db => db.Classes[Class].Skills[1].MaxTargets = 3);
        var ticks = TicksOf(events);
        double On(int target) => ticks.Where(t => t.Target == target).Sum(t => (double)t.Amount) / HitsOf(events).Count(h => h.Target == target);
        Assert(ticks.Select(t => t.Target).Distinct().Count() == 3 && Near(On(2), On(3), 0.01) && Near(On(2), On(1), 0.25), $"Each by its own hits: {On(1):0} {On(2):0} {On(3):0}");

        events = Fight(runner, dir, "Protected", "Hit(12, 2); bot.Combat.CancelTarget(); Hit(60, 1);", 0, change: s =>
        {
            s.Location = new LocationSetup { Map = "escherion", Cell = "Boss", Pad = "Left" };
            s.Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["escherion"] = new MapSetup { Cells = ["Enter", "Boss"], Monsters = [new() { Name = "Staff of Inversion", Cell = "Boss", Count = 1, MaxHP = 3000, Level = 1 }, new() { Name = "Escherion", Cell = "Boss", Count = 1, MaxHP = 40_000, Level = 1 }] }
            };
            s.World.MonsterRespawnSeconds = 600;
        });
        var gone = events.First(e => e.Kind == "hit" && e.Target == 1 && e.Left == 0).T;
        ticks = TicksOf(events).Where(t => t.Target == 2).ToList();
        Assert(ticks.Any(t => t.T < gone) && ticks.Where(t => t.T < gone).All(t => t.Amount == 0), $"No tick hurts it while the staff lives: {string.Join(" ", ticks.Select(t => t.Amount))}");
    }

    private static GameDatabase Database(int farmPerHit, int farmSeconds)
    {
        CapturedSkillUseStats Uses(long uses, long damage) => new() { Uses = uses, Results = uses, Hits = uses, HitDamageSum = uses * damage };
        CapturedClassProfile Phase(int perHit, long windows, Dictionary<int, long>? lengths, long monsterHp)
        {
            var dot = 150L * perHit;
            var combat = new CapturedSkillCombat
            {
                ByActRef = { ["aa"] = Uses(90, 100), ["a1"] = Uses(60, 500) },
                Weapon = new() { ItemID = 991, Range = 1 },
                DotTicks = new() { Ticks = 90, Sum = dot, Max = (int)(dot / 90) },
                DotTicksByAura = new() { ["Burning"] = new() { Ticks = 90, Sum = dot } },
                Fights = new() { Windows = windows, WindowDamageSum = 39_000 + dot, Fights = lengths?.Values.Sum() ?? 0, DurationHistogram = new(lengths ?? []) }
            };
            var phase = new CapturedClassProfile { Name = Class, SkillCombat = combat };
            phase.SkillCombatByProfile[Gear + "|I991"] = combat;
            phase.StatsByProfile[Gear] = Stats();
            phase.Auras["Burning"] = new() { Name = "Burning", TargetScope = "monster", DurationSeconds = Ticks * 2 };
            var fights = combat.Fights;
            phase.BenchRooms = new()
            {
                ["room|r1|1|w991"] = new()
                {
                    MonsterName = "Slime", MonsterMaxHP = (int)monsterHp, Hits = 150,
                    Fights = new() { Windows = windows, WindowDamageSum = monsterHp, Fights = fights.Fights, HpMaxKnown = fights.Fights, HpMaxSum = fights.Fights * monsterHp }
                }
            };
            return phase;
        }
        var cls = new CapturedClassProfile
        {
            Name = Class, ClassCategory = "M1",
            Skills =
            [
                new() { Slot = 0, SkillID = 1, Name = "Swing", Type = "aa", Ref = "aa", Damage = 1, CooldownMs = 2000, Auto = true, TargetType = "h", MaxTargets = 1 },
                new() { Slot = 1, SkillID = 2, Name = "Quick", Type = "p", Ref = "a1", Damage = 1, CooldownMs = 3000, TargetType = "h", MaxTargets = 1 }
            ]
        };
        cls.StatsByProfile[Gear] = Stats();
        cls.SamplerByPhase = new() { ["solo"] = Phase(Full, 18, null, 100_000_000), ["farm-dots"] = Phase(farmPerHit, 18, new() { [farmSeconds * 1000] = 20 }, 3000) };
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        db.Classes[Class] = cls;
        db.Items[991] = new() { ID = 991, Name = "Blade", Category = "Sword", ItemRange = 1 };
        return db;

        static CapturedLevelStatSnapshot Stats() => new() { Level = 100, Strength = 300, Endurance = 200, Dexterity = 200, Intellect = 100, Wisdom = 100, Luck = 300, AttackPower = 800, SpellPower = 300 };
    }
}
