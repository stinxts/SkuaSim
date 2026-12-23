using SkuaSim.Collector.Models;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// Kills per minute (PLAN item 18, docs/research/2026-12-16_kpm_and_guides.md): the run report's counters (test 67) and the
/// <c>class-kpm</c> table built from captured bench rooms (test 68).
/// </summary>
internal static class KpmTests
{
    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private const string Bot = """
        using Skua.Core.Interfaces;

        public class KpmBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Map.Join("zzkpm", "r1", "Left");
                for (int i = 0; i < 3; i++) // the whole pack of three, one at a time
                {
                    bot.Combat.Attack("Zz Target");
                    while (bot.Player.HasTarget) bot.Sleep(10);
                }
                bot.Map.Jump("r2", "Left");
                bot.Combat.Attack("Zz Boss"); // killed once, in a cell of twenty of its name
                while (bot.Player.HasTarget) bot.Sleep(10);
                bot.Map.Join("zzkpm2", "r1", "Left"); // the same cell name in another map: its kill and combat time stay apart
                bot.Combat.Attack("Zz Target");
                while (bot.Player.HasTarget) bot.Sleep(10);
                bot.Sleep(30000); // idle after the kills: counts in the whole-run KPM, not in the fighting KPM
            }
        }
        """;

    private static Scenario MakeScenario() => new()
    {
        Name = "KPM",
        Seed = 99,
        Player = new PlayerSetup { Level = 30, Class = "Zz Kpm Tester", ClassRank = 10, MaxHealth = 1_000_000, DamagePerSecond = 400, Invulnerable = true },
        World = new WorldSetup { MonsterRespawnSeconds = 100 },
        Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
        {
            ["zzkpm"] = new()
            {
                Cells = ["Enter", "r1", "r2"],
                Monsters =
                [
                    new() { Name = "Zz Target", Cell = "r1", MaxHP = 4000, Level = 10 },
                    new() { Name = "Zz Target", Cell = "r1", MaxHP = 4000, Level = 10 },
                    new() { Name = "Zz Target", Cell = "r1", MaxHP = 4000, Level = 10 },
                    new() { Name = "Zz Other", Cell = "r1", MaxHP = 4000, Level = 10 }, // a mixed cell: it must not count for Zz Target's ceiling
                    .. Enumerable.Range(0, 20).Select(_ => new MonsterSetup { Name = "Zz Boss", Cell = "r2", MaxHP = 4000, Level = 10 })
                ]
            },
            ["zzkpm2"] = new()
            {
                Cells = ["Enter", "r1"],
                Monsters = [new() { Name = "Zz Target", Cell = "r1", MaxHP = 4000, Level = 10 }]
            }
        },
        Limits = new LimitsSetup { MaxVirtualMinutes = 60, MaxRealSeconds = 60 }
    };

    public static void Run(SimulationRunner runner, string tempDir)
    {
        RunReport(runner, tempDir);
        RunClassTable();
    }

    private static void RunReport(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("67. Testing kills per minute in the run report (total, while fighting, kill time, overkill, respawn ceiling)...");
        var path = Path.Combine(tempDir, "KpmBot.cs");
        File.WriteAllText(path, Bot);
        SimulationReport Go()
        {
            var rep = runner.Run(new SimulationRunOptions { ScriptPath = path, Scenario = MakeScenario() });
            Check(rep.Outcome == SimulationOutcome.Completed, $"The run must complete: {rep.Outcome} {rep.ExceptionText ?? rep.StopReason}");
            return rep;
        }
        var a = Go();
        Check(a.Kills == 5, $"The script kills three of the pack, one boss and one Zz Target in the second map: {a.Kills}");
        var minutes = a.VirtualDuration.TotalMinutes;
        Check(Math.Abs(a.TotalKpm!.Value - 5 / minutes) < 1e-9, $"Total KPM = kills / virtual minutes: {a.TotalKpm}");
        Check(a.CombatDuration > TimeSpan.Zero && a.CombatDuration < a.VirtualDuration, $"Combat time is part of the run: {a.CombatDuration} of {a.VirtualDuration}");
        Check(Math.Abs(a.FightingKpm!.Value - 5 / a.CombatDuration.TotalMinutes) < 1e-9, "Fighting KPM = kills / minutes in combat");
        Check(a.FightingKpm > a.TotalKpm, $"The idle 30 s after the kills lower only the whole-run KPM: {a.FightingKpm} vs {a.TotalKpm}");
        var pack = a.KpmByMonster.Single(x => x.Name == "Zz Target");
        var boss = a.KpmByMonster.Single(x => x.Name == "Zz Boss");
        Check(a.KpmByMonster.Count == 2 && pack.Kills == 4 && pack.MeasuredKills == 4 && boss.Kills == 1, "Two monster rows: the pack (3 kills) and the boss (1)");
        // The player fights one monster at a time and is in combat from the first hit to the death, so the kill times add up to
        // (almost all of) the combat time; the first hit may come a moment after the combat starts.
        var killSeconds = pack.AverageKillSeconds * 4 + boss.AverageKillSeconds;
        Check(killSeconds > 0.8 * a.CombatDuration.TotalSeconds && killSeconds <= a.CombatDuration.TotalSeconds + 1e-6,
            $"Kill times {killSeconds:0.0} s match the combat time {a.CombatDuration.TotalSeconds:0.0} s");
        var overkill = (pack.Overkill * 4 + boss.Overkill) * 4000 / (5 * 4000.0);
        Check(Math.Abs(overkill - a.FinalState.TotalDamageDealt / (5 * 4000.0)) < 1e-9 && pack.Overkill >= 1.0 && boss.Overkill >= 1.0,
            $"Overkill = player damage to the dead monsters / their max HP, full hits: {pack.Overkill}, {boss.Overkill} (dealt {a.FinalState.TotalDamageDealt})");
        Check(pack.TopCell == "zzkpm r1" && pack.CellMonsters == 3 && Math.Abs(pack.RespawnSeconds - 100) < 1e-9 && Math.Abs(pack.RespawnCeilingKpm - 1.8) < 1e-9,
            $"Pack ceiling = 3 monsters of its name (not Zz Other) x 60 / 100 s = 1.8: {pack.CellMonsters} {pack.RespawnCeilingKpm}");
        Check(boss.TopCell == "zzkpm r2" && boss.CellMonsters == 20 && Math.Abs(boss.RespawnCeilingKpm - 12) < 1e-9, $"Boss ceiling = 20 x 60 / 100 s = 12: {boss.CellMonsters} {boss.RespawnCeilingKpm}");
        Check(pack.TopCellKills == 3 && boss.TopCellKills == 1 && pack.TopCellCombatMinutes + boss.TopCellCombatMinutes < a.CombatDuration.TotalMinutes - 0.05,
            "Combat time is split by map and cell: the kill in the other map's r1 is not in zzkpm r1 (3 kills, not 4)");
        Check(Math.Abs(pack.FightingKpmInCell!.Value - 3 / pack.TopCellCombatMinutes) < 1e-9, "KPM fighting (cell) = kills in the cell / combat minutes in the cell");
        var share = SimulationReport.RespawnLimitedShare;
        Check(pack.FightingKpmInCell >= share * pack.RespawnCeilingKpm && boss.FightingKpmInCell < share * boss.RespawnCeilingKpm,
            $"Only the pack is limited by respawn: pack {pack.FightingKpmInCell:0.00} of {pack.RespawnCeilingKpm}, boss {boss.FightingKpmInCell:0.00} of {boss.RespawnCeilingKpm}");
        var md = a.ToMarkdown();
        Check(md.Contains("Kills per minute (whole run / while fighting)") && md.Contains("## Kills per Minute by Monster") && md.Contains("KPM fighting (cell)"), "The markdown report shows both KPM values and the monster table");
        var packLine = md.Split('\n').First(l => l.StartsWith("| `Zz Target`"));
        var bossLine = md.Split('\n').First(l => l.StartsWith("| `Zz Boss`"));
        Check(packLine.Contains("limited by respawn") && !bossLine.Contains("limited by respawn"), "Only the pack row is flagged");

        var b = Go();
        Check(a.TotalKpm == b.TotalKpm && a.FightingKpm == b.FightingKpm && a.CombatDuration == b.CombatDuration &&
              a.KpmByMonster.Select(x => (x.Name, x.AverageKillSeconds, x.Overkill, x.TopCellCombatMinutes)).SequenceEqual(b.KpmByMonster.Select(x => (x.Name, x.AverageKillSeconds, x.Overkill, x.TopCellCombatMinutes))),
            "The same run must repeat exactly");

        // A DoT tick that kills goes through the same hook as a hit (DealEffectDamage): its full damage counts, not the HP it found.
        var tracker = new SkuaSim.Core.World.KpmTracker();
        var mon = new SkuaSim.Core.World.SimMonster { Name = "Zz Dot", Cell = "r1", MaxHP = 1000, HP = 1000 };
        tracker.RecordHit(mon, 600, 1000);
        tracker.RecordHit(mon, 700, 4000); // the killing tick: 700 against 400 HP left
        mon.HP = 0;
        tracker.RecordKill(mon, "zzkpm", 4000, 1, 5);
        var dot = tracker.Snapshot(4000).Single();
        Check(dot.MeasuredKills == 1 && Math.Abs(dot.Overkill - 1.3) < 1e-9 && Math.Abs(dot.AverageKillSeconds - 3) < 1e-9, $"A killing DoT tick counts in full: overkill {dot.Overkill}, kill time {dot.AverageKillSeconds}");

        var noKills = new SimulationReport { ScriptPath = "x.cs", VirtualDuration = TimeSpan.FromMinutes(2) };
        Check(noKills.TotalKpm == null && noKills.FightingKpm == null && SimulationReport.KpmText(noKills.TotalKpm) == "-", "No kills: shown as '-', never 0 or NaN");
    }

    private static CapturedMapMonsterSpawn Spawn(int mapId, int monId, string cell, int hp, string race) => new()
    {
        MapID = mapId, MonsterID = monId, Name = "Spawn" + mapId, Cell = cell, MaxHP = hp, Race = race,
        Respawn = new CapturedRespawnStats { Samples = 10, TotalMs = 25_000 } // 2.5 s
    };

    private static CapturedBenchRoom Room(int hp, int fights, int windows, double overkill, long windowDamage = 5000)
    {
        var room = new CapturedBenchRoom { MonsterName = "m", MonsterMaxHP = hp };
        for (var i = 0; i < fights; i++)
            room.Fights.RecordFight(5000, (long)(hp * overkill), hp);
        for (var i = 0; i < windows; i++)
            room.Fights.RecordWindow(windowDamage, 3);
        return room;
    }

    private static void RunClassTable()
    {
        Console.WriteLine("68. Testing the class KPM table from a small synthetic GameDatabase (formula, filters, median of weapons)...");
        var db = new GameDatabase();
        var hall = new CapturedMap { Name = "classhall" };
        for (var i = 0; i < 6; i++) hall.Monsters[100 + i] = Spawn(100 + i, 5139, "r4e", 4000, "Chaos");
        for (var i = 0; i < 3; i++) hall.Monsters[200 + i] = Spawn(200 + i, 5139, "r4d", 4000, "Chaos");
        hall.Monsters[300] = Spawn(300, 4494, "r4", 100_000_000, "Dragonkin");
        db.Maps["classhall"] = hall;
        var ice = new CapturedMap { Name = "icestormunder" };
        for (var i = 0; i < 15; i++) ice.Monsters[400 + i] = Spawn(400 + i, 4019, "r2", 4300, "None");
        db.Maps["icestormunder"] = ice;

        CapturedClassProfile Cls(string name, Dictionary<string, CapturedBenchRoom> rooms) => db.Classes[name] = new CapturedClassProfile { Name = name, BenchRooms = rooms };
        var dummy = () => Room(100_000_000, 0, 12, 0, windowDamage: 20_000); // 2,000 DPS
        // Alpha: old key, 40 fights in 20 windows (200 s) = 12 KPM before the factor; own damage 1.5 x HP.
        Cls("Alpha", new() { ["r4e|5139"] = Room(4000, 40, 20, 1.5), ["classhall|r4|4494|w1"] = dummy() });
        // Bravo: the 6 x 4,000 room with 60 fights (18 KPM) and two weapons in the 15 x 4,300 room: 20 and 40 fights in 20 windows, plus a third with 30.
        Cls("Bravo", new()
        {
            ["r4e|5139"] = Room(4000, 60, 20, 1.2),
            ["icestormunder|r2|4019|w1"] = Room(4300, 20, 20, 1.4),
            ["icestormunder|r2|4019|w2"] = Room(4300, 40, 20, 1.4),
            ["icestormunder|r2|4019|w3"] = Room(4300, 30, 20, 1.4),
            ["r4|4494"] = Room(100_000_000, 0, 12, 0, windowDamage: 50_000) // old dummy key, 5,000 DPS
        });
        // Charlie: shared kill (others did the damage) in the 6 x 4,000 room, and too few windows in the 3 x 4,000 room.
        Cls("Charlie", new() { ["r4e|5139"] = Room(4000, 40, 20, 0.5), ["r4d|5139"] = Room(4000, 40, 9, 1.5), ["classhall|r4|4494|w1"] = Room(100_000_000, 0, 5, 0) });

        var r = ClassKpmTable.Build(db, legacyRooms: true);
        var col6 = r.Columns.Single(c => c.Monsters == 6 && c.Hp == 4000);
        var col15 = r.Columns.Single(c => c.Monsters == 15 && c.Hp == 4300);
        var col3 = r.Columns.Single(c => c.Monsters == 3 && c.Hp == 4000);
        Check(r.Columns.Count == 3 && col6.Race == "Chaos" && col15.Race == "None", "Monsters and race come from the captured maps");
        Check(Math.Abs(col6.RespawnSeconds - 2.5) < 1e-9 && Math.Abs(col6.CeilingKpm - 144) < 1e-6 && Math.Abs(col15.CeilingKpm - 360) < 1e-6, $"Respawn ceiling per column: {col6.CeilingKpm}, {col15.CeilingKpm}");

        var alpha = r.Rows.Single(x => x.Class == "Alpha");
        Check(Math.Abs(alpha.Cells[col6].Kpm - 40 * 60.0 / 200 * 170 / 180) < 1e-9, $"KPM = fights x 60 / (windows x 10) x 170/180: {alpha.Cells[col6].Kpm}");
        Check(Math.Abs(alpha.Cells[col6].Overkill - 1.5) < 1e-9, $"Overkill = own damage / HP: {alpha.Cells[col6].Overkill}");
        Check(alpha.Dps == 2000 && r.Rows.Single(x => x.Class == "Bravo").Dps == 5000, "DPS = window damage / (windows x 10 s)");
        Check(r.Rows.Single(x => x.Class == "Bravo").DpsRank == 1 && alpha.DpsRank == 2, "Single-target DPS rank, 1 = best");
        Check(!r.Rows.Any(x => x.Class == "Charlie"), "Charlie has no valid entry at all (shared kill, too few windows, dummy with 5 windows): no row");

        var bravo15 = r.Rows.Single(x => x.Class == "Bravo").Cells[col15];
        Check(bravo15.Weapons == 3 && Math.Abs(bravo15.Kpm - 30 * 60.0 / 200 * 170 / 180) < 1e-9, $"Median of three weapons (20, 30, 40 fights): {bravo15.Kpm} over {bravo15.Weapons}");
        Check(r.Rows.Single(x => x.Class == "Bravo").Cells[col6].Rank == 1 && alpha.Cells[col6].Rank == 2, "KPM rank per column");
        Check(r.Rows[0].Class == "Bravo", $"Sorted by the 6 x 4,000 KPM: {r.Rows[0].Class}");
        Check(r.Excluded[col6] == (0, 1), $"The shared kill is counted, not shown: {r.Excluded[col6]}");
        Check(r.Excluded[col3] == (1, 0), $"The few-windows entry is counted, not shown: {r.Excluded[col3]}");
        Check(r.ExcludedDpsFewWindows == 1, "Few-window dummy entries counted");
        Check(ClassKpmTable.Spearman([1, 2, 3, 4], [10, 20, 30, 40]) is { } rho && Math.Abs(rho - 1) < 1e-9 &&
              ClassKpmTable.Spearman([1, 2, 3, 4], [40, 30, 20, 10]) is { } neg && Math.Abs(neg + 1) < 1e-9 && ClassKpmTable.Spearman([1, 1, 1], [1, 2, 3]) == null, "Spearman");
        var md = ClassKpmTable.Render(r, null, "test");
        Check(md.Contains("| Bravo |") && md.Contains("6 x 4,000 HP (Chaos)") && !md.Contains("NaN"), "The markdown renders");
        Check(!ClassKpmTable.Render(r, "alpha", "test").Contains("| Bravo |"), "--class keeps one class");
    }
}
