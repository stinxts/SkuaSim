using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 109. Which captured data describes a monster (Data/GameDataCatalog.MonsterData.cs): solo before the mixed totals, for respawn, attack
/// interval and average hit each by itself; the fewest samples; no average hit with the other fights' <c>$cai</c>; intervals without the
/// pauses; two attack paces keep their number of attacks; the estimates; other testers' solo data; the scenario first; the report; the same
/// seed gives the same run. <c>SKUASIM_CORE_ONLY=solomonsters</c> runs this.
/// </summary>
internal static class SoloMonsterDataTests
{
    private const int Hall = 1, Lone = 2;

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("109. Testing solo monster data before the mixed totals...");
        var dir = Path.Combine(tempDir, "solomonsters");
        Directory.CreateDirectory(dir);
        TestIntervals();
        TestRespawnOrder();
        TestAttacks(dir);
        TestSharedData(dir);
        TestRuns(new SimulationRunner(installation), dir);
        Console.WriteLine("   OK: solo first per quantity, enough samples, $cai of the same fights, pauses left out, scenario first, repeatable");
    }

    private static void TestIntervals()
    {
        static double? Of(int min, params (int Ms, int Count)[] bins) => GameDataCatalog.TypicalInterval(Bins(bins), min);

        Near(Of(5, (2400, 45), (2500, 45), (30_000, 10)), 2500, "pauses are no attacks");
        Near(Of(5, (900, 30), (2000, 70)), 0.3 * 950 + 0.7 * 2050, "two paces keep the number of attacks");
        Near(Of(5, (2500, 60), (5000, 40)), 0.6 * 2550 + 0.4 * 5050, "a slow special attack stays in");
        Near(Of(5, (12_000, 9)), 12_500, "a slow monster keeps its pace (1 s bins)");
        Assert(Of(5, (2500, 4)) == null && Of(5) == null && GameDataCatalog.TypicalInterval(null, 5) == null, "Too few intervals are no answer");
    }

    private static void TestRespawnOrder()
    {
        CapturedMapMonsterSpawn Spawn(int solo) => new() { Respawn = Respawn(50, 5000), SoloRespawn = solo > 0 ? Respawn(solo, 2000) : null };
        CapturedMonster Monster(int solo) => new() { Respawn = Respawn(90, 6000), SoloRespawn = solo > 0 ? Respawn(solo, 3000) : null };
        const int Min = GameDataCatalog.MinSoloRespawns;
        const string Solo = GameDataCatalog.SoloSource, Total = GameDataCatalog.TotalSource;

        Assert(GameDataCatalog.RespawnOf(Spawn(Min), Monster(Min)) == (2000, Solo), "The spawn's solo respawn comes first");
        Assert(GameDataCatalog.RespawnOf(Spawn(Min - 1), Monster(Min)) == (3000, Solo), "Then the monster's solo respawn, before the spawn's total");
        Assert(GameDataCatalog.RespawnOf(Spawn(Min - 1), Monster(Min - 1)) == (5000, Total), "Too few solo samples: the spawn's total");
        Assert(GameDataCatalog.RespawnOf(new(), Monster(0)) == (6000, Total) && GameDataCatalog.RespawnOf(null, Monster(0)) == (6000, Total), "Then the monster's total");
        Assert(GameDataCatalog.RespawnOf(new(), new()) == null && GameDataCatalog.RespawnOf(null, null) == null, "Never seen: no captured respawn");
    }

    private static void TestAttacks(string dir)
    {
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        // The total: 100 per hit on characters taking half the damage, every 2,550 ms. Alone: 300 per hit without defense, every 3,050 ms.
        Add(db, 1, soloHits: 60, soloCai: 60, soloIntervals: 20);
        Add(db, 2, soloHits: 49, soloCai: 49, soloIntervals: 20);
        Add(db, 3, soloHits: 60, soloCai: 49, soloIntervals: 19);
        Add(db, 4, soloHits: 60, soloCai: 60, soloIntervals: 0, totalCai: false);
        Add(db, 5, soloHits: 0, soloCai: 0, soloIntervals: 0, totalCai: false);
        Add(db, 6, soloHits: 0, soloCai: 0, soloIntervals: 0, detail: false);
        db.Monsters["id:7"] = new() { Key = "id:7", ID = 7, Name = "Monster 7", Level = 50, MaxHP = 100, WeaponDps = 10 };
        var catalog = Load(db, dir, "attacks");
        const string Solo = GameDataCatalog.SoloSource, Total = GameDataCatalog.TotalSource;
        void Check(int id, double? hit, string hitSource, double? interval, string intervalSource)
        {
            var a = catalog.AttacksOf(catalog.Captured.Monsters["id:" + id]);
            Assert((a.HitSource, a.IntervalSource) == (hitSource, intervalSource) && a.AverageHit.HasValue == hit.HasValue && a.IntervalMs.HasValue == interval.HasValue, $"Monster {id}: sources {a}");
            Near(a.AverageHit ?? 0, hit ?? 0, $"monster {id}, hit");
            Near(a.IntervalMs ?? 0, interval ?? 0, $"monster {id}, interval");
        }
        Check(1, 300, Solo, 3050, Solo);
        Check(2, 200, Total, 3050, Solo);  // per quantity; the total's 100 with the total's $cai 0.5, never 300 / 0.5 or 100 / 1.0
        Check(3, 200, Total, 2550, Total); // solo hits without enough known solo $cai: both from the total
        Check(4, 300, Solo, 2550, Total);
        Check(5, 100, Total, 2550, Total); // no $cai known: the average as it is
        Check(6, 100, Total, null, ""); // the old average holds the time out of combat: the estimate is used instead
        Check(7, null, "", null, "");

        var estimate = catalog.EstimateMonsterDamage(50, 10) ?? throw new Exception("There must be an estimate");
        Near(estimate.AverageHit, 200, "the estimate takes the hits before defense (300, 200, 200, 300, 100, 100)");
        Near(estimate.IntervalMs, 2550, "an estimate without the old averages (3050, 3050, 2550, 2550, 2550)");
        var old = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        Add(old, 6, 0, 0, 0, detail: false);
        Near(Load(old, dir, "old").EstimateAttackIntervalMs(50), 7000, "old averages only without anything better");
    }

    /// <summary>12 + 12 solo respawns, intervals of two testers are enough together.</summary>
    private static void TestSharedData(string dir)
    {
        GameDatabase Part(string? contributor)
        {
            var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion, ContributorId = contributor };
            Add(db, 1, soloHits: 30, soloCai: 30, soloIntervals: 12);
            db.Monsters["id:1"].SoloRespawn = Respawn(12, 2000);
            db.Monsters["id:1"].Respawn = Respawn(50, 5000);
            return db;
        }
        var folder = Path.Combine(dir, "shared");
        Directory.CreateDirectory(Path.Combine(folder, GameDataContributions.FolderName));
        File.WriteAllText(Path.Combine(folder, GameDataContributions.FolderName, "tester.json"), JsonConvert.SerializeObject(Part("tester")));
        File.WriteAllText(Path.Combine(folder, "gamedata.json"), JsonConvert.SerializeObject(Part(null)));
        foreach (var with in new[] { false, true })
        {
            var catalog = GameDataCatalog.Load(Path.Combine(folder, "gamedata.json"), null, includeContributions: with);
            var monster = catalog.Captured.Monsters["id:1"];
            var expected = with ? GameDataCatalog.SoloSource : GameDataCatalog.TotalSource;
            var attacks = catalog.AttacksOf(monster);
            Assert(GameDataCatalog.RespawnOf(null, monster)?.Source == expected && attacks.HitSource == expected && attacks.IntervalSource == expected,
                $"Another tester's solo data must count {(with ? "" : "only when it is merged ")}({attacks}, {string.Join("; ", catalog.Contributions)})");
        }
    }

    private static void TestRuns(SimulationRunner runner, string dir)
    {
        GameDatabase Data(bool solo)
        {
            var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
            var map = new CapturedMap { Name = "zzsolo" };
            map.Cells["r1"] = ["Left"];
            foreach (var id in new[] { Hall, Lone })
            {
                Add(db, id, solo ? 60 : 0, solo ? 60 : 0, solo ? 20 : 0);
                map.Monsters[id] = new()
                {
                    MapID = id, MonsterID = id, Name = "Monster " + id, Cell = "r1", Level = 50, MaxHP = id == Hall ? 1 : 2_000_000_000,
                    Respawn = Respawn(50, 9000), SoloRespawn = solo ? Respawn(20, 4000) : null
                };
            }
            db.Maps["zzsolo"] = map;
            return db;
        }
        string solo = Save(Data(true), dir, "run-solo"), mixed = Save(Data(false), dir, "run-mixed");
        const string Kills = "for (int n = 0; n < 60000; n++) { bot.Combat.Attack(1); bot.Sleep(10); }";
        const string Stand = "bot.Combat.Attack(2); bot.Sleep(120000);";

        // One hit kills: the kills of 10 minutes count the respawns.
        SimulationReport Respawns(string data, double? scenario = null) => Fight(runner, dir, "SoloRespawns", Kills, data, scenario);
        SimulationReport fast = Respawns(solo), slow = Respawns(mixed), forced = Respawns(solo, 14);
        Near(fast.Kills, 600 / 4.0, "kills with the 4 s measured alone", 2);
        Near(slow.Kills, 600 / 9.0, "kills with the total's 9 s", 2);
        Near(forced.Kills, 600 / 14.0, "kills with the scenario's 14 s, which win over solo data", 2);

        // 300 every 3,050 ms alone, 200 every 2,550 ms in the totals.
        SimulationReport alone = Fight(runner, dir, "SoloStand", Stand, solo), again = Fight(runner, dir, "SoloStand", Stand, solo), total = Fight(runner, dir, "SoloStand", Stand, mixed);
        foreach (var (run, interval, hit) in new[] { (alone, 3050.0, 300), (total, 2550.0, 200) })
        {
            Near(run.FinalState.PlayerAttacksTaken, 120_000 / interval, "attacks in 2 minutes", 1.5);
            Near(run.FinalState.PlayerDamageTaken / (double)run.FinalState.PlayerAttacksTaken, hit, "damage per attack (each rolls 80-120 %)", hit * 0.06);
        }
        Assert(alone.FinalState.PlayerDamageTaken == again.FinalState.PlayerDamageTaken && alone.VirtualDuration == again.VirtualDuration && alone.FinalState.TotalDamageDealt == again.FinalState.TotalDamageDealt, "The same seed must give the same run");

        string text = alone.ToMarkdown(), mixedText = slow.ToMarkdown();
        Assert(text.Contains("| Monster data: attack interval | solo: Monster 2 |") && text.Contains("| Monster data: average hit | solo: Monster 2 |"), "The report must name the solo data");
        Assert(mixedText.Contains("| Monster data: respawn | mixed total: Monster 1 |") && forced.ToMarkdown().Contains("| Monster data: respawn | scenario: Monster 1 |"), "The report must name the totals and the scenario");
        Assert(slow.SynthesizedData.Concat(total.SynthesizedData).All(s => !s.Key.StartsWith("respawn:", StringComparison.Ordinal) && !s.Key.StartsWith("combat:", StringComparison.Ordinal)),
            "Mixed totals are captured data, not synthesized");
    }

    private static SimulationReport Fight(SimulationRunner runner, string dir, string name, string body, string data, double? respawn = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    {{body}}
                }
            }
            """);
        var report = runner.Run(new SimulationRunOptions
        {
            GameDataPath = data, ScriptPath = script, SeedOverride = 9, ClassSpecsPath = Path.Combine(dir, "none.json"),
            Scenario = new Scenario
            {
                Name = "Solo monster data",
                Player = new PlayerSetup { Level = 100, Class = "Zz Solo Class", ClassRank = 10, DamagePerSecond = 1000, MaxHealth = 1_000_000 },
                Location = new LocationSetup { Map = "zzsolo", Cell = "r1", Pad = "Left" },
                World = new WorldSetup { SynthesizeDrops = false, MonsterRespawnSeconds = respawn },
                Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
            }
        });
        Assert(report.Outcome == SimulationOutcome.Completed, $"{name} must complete: {report.ExceptionText ?? report.StopReason}");
        return report;
    }

    private static void Add(GameDatabase db, int id, int soloHits, int soloCai, int soloIntervals, bool totalCai = true, bool detail = true)
    {
        var monster = new CapturedMonster { Key = "id:" + id, ID = id, Name = "Monster " + id, Level = 50, MaxHP = 100, WeaponDps = 10 };
        monster.Combat = new() { AttacksObserved = 200, Hits = 200, TotalDamage = 200 * 100, AttackIntervalSamples = 200, TotalAttackIntervalMs = 200 * 7000 };
        if (soloHits > 0)
            monster.SoloCombat = new() { AttacksObserved = soloHits, Hits = soloHits, TotalDamage = soloHits * 300, AttackIntervalSamples = soloHits, TotalAttackIntervalMs = soloHits * 4800 };
        db.Monsters[monster.Key] = monster;
        if (!detail)
            return;
        var hits = new MonsterHitBucket { Hits = 200, HitDamage = 200 * 100 };
        if (totalCai)
            hits.HitsByCai.Add("0.5", 200);
        var world = new MonsterCombatDetail { Hits = { ["L91-100|Attack1"] = hits }, Intervals = Bins((2500, 95), (25_000, 5)), SoloIntervals = Bins((3000, soloIntervals)) };
        world.SoloHitsByCai.Add("1", soloCai);
        (db.CombatWorld ??= new()).Monsters[monster.Key] = world;
    }

    private static Tally Bins(params (int Ms, int Count)[] bins)
    {
        var tally = new Tally(128);
        foreach (var (ms, count) in bins)
            tally.Add(ms, count);
        return tally;
    }

    private static CapturedRespawnStats Respawn(int samples, int ms) => new() { Samples = samples, TotalMs = samples * (long)ms };

    private static string Save(GameDatabase db, string dir, string name)
    {
        var path = Path.Combine(dir, name + ".json");
        File.WriteAllText(path, JsonConvert.SerializeObject(db));
        return path;
    }

    private static GameDataCatalog Load(GameDatabase db, string dir, string name) => GameDataCatalog.Load(Save(db, dir, name), null, includeContributions: false);

    private static void Near(double? value, double expected, string what, double within = 1) =>
        Assert(value is { } v && Math.Abs(v - expected) <= within, $"{what}: expected {expected:0.#}, got {value:0.#}");

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }
}
