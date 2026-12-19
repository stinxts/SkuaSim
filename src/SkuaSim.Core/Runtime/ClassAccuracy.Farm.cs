using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>
/// <c>skuasim class-accuracy --farm</c>: the class sampler's farm phase (15 Frost Spirits, 4,300 HP, in /icestormunder r2) in the
/// simulator, compared in kills per minute, overkill and damage per second with the same class and weapon in the game
/// (<see cref="CapturedClassProfile.BenchRooms"/>).
/// </summary>
public static partial class ClassAccuracy
{
    private const string FarmMap = "icestormunder", FarmCell = "r2";
    private const int FarmMonsterId = 4019;

    /// <summary>Fewest 10-second windows of a farm room.</summary>
    private const int MinFarmWindows = 10;

    /// <summary>
    /// The last unfinished window of a phase is never stored (17 of the 18 of 180 s), but its kills are: kills ÷ stored windows is
    /// too high by this factor.
    /// </summary>
    private const double StoredWindowShare = 170.0 / 180;

    /// <summary>
    /// The sampler's <c>Fight</c> loop (tools\skua\SkuaSim_ClassSample.cs): the first living monster by MapID when none is
    /// selected, a look every 250 ms, for the phase's 180 s.
    /// </summary>
    // Attacks the first monster, dead or alive, like sampler 6.0 and older did when they recorded these rooms: CurrentAvailableMonsters also
    // holds the dead ones, so both wait for its respawn. Sampler 6.1 attacks living ones only (waitsForRespawn: false).
    private const string FarmScript = """
        using System;
        using System.Linq;
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class ClassAccuracyFarm
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Skills.StartAdvanced(bot.Player.CurrentClass.Name, false, ClassUseMode.MODE);
                var start = DateTime.Now;
                while ((DateTime.Now - start).TotalSeconds < 180)
                {
                    if (!bot.Player.HasTarget)
                    {
                        var monster = bot.Monsters.CurrentAvailableMonsters.Where(m => ANY).OrderBy(m => m.MapID).FirstOrDefault();
                        if (monster != null)
                            bot.Combat.Attack(monster.MapID);
                    }
                    bot.Sleep(250);
                }
            }
        }
        """;

    /// <summary>One side of a farm comparison. <see cref="Attacks"/>: results on monsters per minute (the game's also count each weapon proc).</summary>
    public sealed record FarmSpeed(double Kpm, double Overkill, double Dps, double Attacks);

    /// <summary>
    /// One farm room. <see cref="Key"/> is the simulated character's bucket, <see cref="OtherKeys"/> how many other enhancement sets
    /// the class has with this weapon; <see cref="Uses"/> the simulated skill uses per minute (slots 0-4).
    /// </summary>
    public sealed record FarmRow(string Class, int WeaponId, string Key, int OtherKeys, string Mode, FarmSpeed Real, FarmSpeed Sim, double[] Uses, double Deaths, CapturedPace? Pace = null, CapturedPace? RoomPing = null)
    {
        public double Ratio => Sim.Kpm / Real.Kpm;
    }

    /// <summary>The compared rooms, worst ratio first, and the rooms left out with the reason.</summary>
    public sealed record FarmResult(IReadOnlyList<FarmRow> Rows, IReadOnlyList<string> LeftOut);

    public static int RunFarm(string gameDataPath, SimulationRunner runner, string? onlyClass, bool holdout, string? outPath, AccuracyPing? ping = null,
        bool waitsForRespawn = true)
    {
        var database = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(gameDataPath))!;
        var result = CompareFarm(database, Path.GetDirectoryName(Path.GetFullPath(gameDataPath))!, runner, onlyClass, holdout, ping: ping, waitsForRespawn: waitsForRespawn);
        var text = FarmReport(result, holdout, (ping ?? new()).Describe([.. result.Rows.Select(r => r.RoomPing ?? r.Pace)], "simulated pings; \"room\" = the room's own measured ping"));
        if (outPath != null)
            File.WriteAllText(outPath, text);
        Console.WriteLine(string.Join(Environment.NewLine, text.Split('\n').Take(40)));
        return result.Rows.Count > 0 ? 0 : 1;
    }

    /// <summary>
    /// <paramref name="rotations"/>: Skua's rotation files in priority order; null = the installed ones. <paramref name="waitsForRespawn"/>:
    /// whether the sampler that recorded the rooms waited for a dead monster's respawn (6.0 and older).
    /// </summary>
    public static FarmResult CompareFarm(GameDatabase database, string dataFolder, SimulationRunner runner, string? onlyClass = null,
        bool holdout = false, IReadOnlyList<string>? rotations = null, AccuracyPing? ping = null, bool waitsForRespawn = true)
    {
        ping ??= new();
        var capture = new CapturePing(database);
        rotations ??= SimulationRunner.DefaultAdvancedSkillsPaths(runner.Installation);
        var sets = AdvancedSkillSets.Load(rotations);
        var prefix = CapturedBenchRoom.RoomKey(FarmMap, FarmCell, FarmMonsterId, 0)[..^1];
        var rows = new List<FarmRow>();
        var leftOut = new List<string>();
        var dir = Path.Combine(Path.GetTempPath(), "skuasim_class_farm_" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var cls in database.Classes.Values.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                if (onlyClass != null && !string.Equals(cls.Name, onlyClass, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var (roomKey, room) in (cls.BenchRooms ?? []).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
                {
                    if (!roomKey.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(roomKey.AsSpan(prefix.Length), out var weaponId))
                        continue;
                    var fights = room.Fights;
                    var overkill = fights.HpMaxSum > 0 ? fights.OwnDamageSum / (double)fights.HpMaxSum : 0;
                    var gears = cls.SkillCombatByProfile.Where(kv => kv.Key.EndsWith("|I" + weaponId, StringComparison.Ordinal))
                        .OrderByDescending(kv => DirectUses(kv.Value)).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => Gear.Of(database, kv.Key)).OfType<Gear>().ToList();
                    var why = fights.Windows < MinFarmWindows ? $"{fights.Windows} windows"
                        : overkill < 1 ? string.Create(CultureInfo.InvariantCulture, $"own damage only {overkill:0.00} of the killed HP: shared kills")
                        : gears.Count == 0 ? "no enhancements known for this weapon"
                        : null;
                    if (why != null)
                    {
                        leftOut.Add($"{cls.Name} w{weaponId} ({why})");
                        continue;
                    }
                    // The sampler's choice: Farm, else Base; a class without both gets its first mode from Skua itself.
                    var mode = sets.HasMode(cls.Name, "Farm") ? "Farm" : "Base";
                    var seconds = fights.Windows * 10.0;
                    var real = new FarmSpeed(fights.Fights * 60 / seconds * StoredWindowShare, overkill, fights.WindowDamageSum / seconds, fights.WindowResults * 60 / seconds);
                    // With --ping capture the room runs at its own measured ping; the ping inside the pace (CapturePing) stays what it was.
                    var roomPing = ping.AtCapture && CapturePing.Of(room.Ping) is { } roomMs ? new CapturedPace(roomMs, "room") : null;
                    var (sim, uses, deaths, pace) = FarmFight(database, cls, gears[0], mode, holdout, dir, runner, dataFolder, rotations, ping, capture, waitsForRespawn, roomPing?.PingMs);
                    rows.Add(new FarmRow(cls.Name, weaponId, gears[0].Key, gears.Count - 1, mode, real, sim, uses, deaths, pace, roomPing));
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
        return new FarmResult([.. rows.OrderByDescending(r => Math.Abs(Math.Log(Math.Max(r.Ratio, 1e-3)))).ThenBy(r => r.Class, StringComparer.Ordinal).ThenBy(r => r.WeaponId)], leftOut);
    }

    private static long DirectUses(CapturedSkillCombat bucket) =>
        Enumerable.Range(0, 5).Sum(i => bucket.ByActRef.TryGetValue(i == 0 ? "aa" : "a" + i, out var s) ? s.Uses : 0);

    private static (FarmSpeed Speed, double[] Uses, double Deaths, CapturedPace? Pace) FarmFight(GameDatabase database, CapturedClassProfile cls, Gear gear, string mode,
        bool holdout, string dir, SimulationRunner runner, string dataFolder, IReadOnlyList<string> rotations, AccuracyPing ping, CapturePing capture, bool waitsForRespawn, int? roomPingMs = null)
    {
        var script = Path.Combine(dir, $"ClassAccuracyFarm{mode}.cs");
        if (!File.Exists(script))
            File.WriteAllText(script, FarmScript.Replace("ClassUseMode.MODE", "ClassUseMode." + mode).Replace("ANY", waitsForRespawn ? "true" : "m.HP > 0"));
        var data = DataOf(database, cls, gear, holdout, dir, small =>
        {
            foreach (var (id, monster) in database.Monsters.Where(kv => kv.Value.ID == FarmMonsterId))
            {
                small.Monsters[id] = monster;
                if (database.CombatWorld?.Monsters.GetValueOrDefault(id) is { } detail) // how much defense its captured hits met
                    (small.CombatWorld ??= new()).Monsters[id] = detail;
            }
            if (database.Maps.TryGetValue(FarmMap, out var map))
                small.Maps[FarmMap] = map; // the 15 spawns, each with its own captured respawn
        });
        var scenario = new Scenario
        {
            Name = "Class farm accuracy",
            Player = PlayerOf(cls, gear),
            Location = new LocationSetup { Map = FarmMap, Cell = FarmCell, Pad = "Top" },
            Inventory = gear.Inventory(cls.Name),
            World = new WorldSetup { SynthesizeDrops = false, PingMs = ping.Ms },
            Limits = new LimitsSetup { MaxVirtualMinutes = 10, StallRealSeconds = 30 }
        };

        double kills = 0, killedHp = 0, killedDamage = 0, damage = 0, attacks = 0, deaths = 0;
        var uses = new double[5];
        CapturedPace? pace = null;
        for (var seed = 0; seed < Seeds; seed++)
        {
            var report = runner.Run(new SimulationRunOptions
            {
                ScriptPath = script, Scenario = scenario, GameDataPath = data, SeedOverride = StableHash.Of(SimulationRunner.DefaultSeed + seed, cls.Name + gear.Key),
                ClassSpecsPath = Path.Combine(dataFolder, "aqw_class_specs.json"), ClassCatalogPath = Path.Combine(dataFolder, "aqw_classes.json"),
                AdvancedSkillsPaths = rotations, CapturePing = capture, PingAtCapture = ping.AtCapture, RoomPingMs = roomPingMs
            });
            if (report.Outcome != SimulationOutcome.Completed)
                throw new InvalidOperationException($"{cls.Name} {gear.Key}: the simulated farm ended as {report.Outcome} ({report.ExceptionText ?? report.StopReason}).");
            var state = report.FinalState;
            var room = state.CellMonsters;
            kills += report.Kills;
            killedHp += report.Kills * (double)room.Max(m => m.MaxHp);
            // Like the captured fights: only the damage on monsters that died.
            killedDamage += state.TotalDamageDealt - room.Where(m => m.Alive).Sum(m => (double)(m.MaxHp - m.Hp));
            damage += state.TotalDamageDealt;
            attacks += state.PlayerAttacks + state.AuraTicks;
            deaths += report.Deaths;
            pace = AccuracyPing.Of(state);
            for (var i = 0; i < uses.Length; i++)
                uses[i] += state.SkillUses[i];
        }
        const double Total = Seeds * (double)FightSeconds;
        return (new FarmSpeed(kills * 60 / Total, killedHp > 0 ? killedDamage / killedHp : 0, damage / Total, attacks * 60 / Total),
            [.. uses.Select(u => u * 60 / Total)], deaths / Seeds, pace);
    }

    public static string FarmReport(FarmResult result, bool holdout = false, string ping = "")
    {
        var ci = CultureInfo.InvariantCulture;
        var rows = result.Rows;
        var text = new StringBuilder();
        text.AppendLine("# Class farm accuracy: simulator against the sampler's 15 Frost Spirits").AppendLine();
        if (rows.Count > 0)
        {
            var errors = rows.Select(r => Math.Abs(r.Ratio - 1)).Order().ToList();
            text.AppendLine(ci, $"{rows.Count} farm rooms of {rows.Select(r => r.Class).Distinct().Count()} classes{(holdout ? ", the tested weapon's data hidden" : "")}. " +
                $"KPM error: median {errors[errors.Count / 2]:P1}, mean {errors.Average():P1}; within 10 %: {errors.Count(e => e <= .10)}, within 25 %: {errors.Count(e => e <= .25)}, " +
                $"off by more than 2x: {rows.Count(r => r.Ratio is > 2 or < 0.5)}; simulated too fast: {rows.Count(r => r.Ratio > 1)}. " +
                $"Rank correlation (Spearman) of real and simulated KPM: {Spearman([.. rows.Select(r => r.Real.Kpm)], [.. rows.Select(r => r.Sim.Kpm)]):0.00}. {ping}").AppendLine();
        }
        if (result.LeftOut.Count > 0)
            text.AppendLine(ci, $"Left out, {result.LeftOut.Count} rooms: {string.Join("; ", result.LeftOut)}.").AppendLine();
        text.AppendLine("\"+n\" after the gear: the class has n other enhancement sets with this weapon; the one with the most uses is taken. Attacks = results on monsters per minute; the game's also count each weapon proc.").AppendLine();
        text.AppendLine("| Class | Gear bucket | Mode | Real KPM | Simulated KPM | Ratio | Overkill real / sim | Farm DPS real / sim | Attacks/min real / sim | Simulated uses/min (slots 0-4) | Simulated ping (source) |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in rows)
            text.AppendLine(ci, $"| {r.Class} | {r.Key.Replace("|", " ")}{(r.OtherKeys > 0 ? $" +{r.OtherKeys}" : "")} | {r.Mode} | {r.Real.Kpm:0.0} | {r.Sim.Kpm:0.0} | {r.Ratio:0.00} | " +
                $"{r.Real.Overkill:0.00} / {r.Sim.Overkill:0.00} | {r.Real.Dps:N0} / {r.Sim.Dps:N0} | {r.Real.Attacks:0} / {r.Sim.Attacks:0} | " +
                $"{string.Join("/", r.Uses.Select(u => u.ToString("0", ci)))}{(r.Deaths > 0 ? string.Create(ci, $" ({r.Deaths:0.#} deaths)") : "")} | {PingCell(r)} |");
        return text.ToString();
    }

    /// <summary>The ping the simulated room ran at: the room's own, else the one of the pace; "none" without a simulated ping.</summary>
    private static string PingCell(FarmRow r) =>
        (r.RoomPing ?? r.Pace) is { } p ? string.Create(CultureInfo.InvariantCulture, $"{p.PingMs} ms ({p.Source.Split(':')[0]})") : "none";

    /// <summary>Spearman's rank correlation, equal values sharing their mean rank; 0 when either side has no spread.</summary>
    public static double Spearman(IReadOnlyList<double> a, IReadOnlyList<double> b)
    {
        static double[] Ranks(IReadOnlyList<double> v) => [.. v.Select(x => v.Count(y => y < x) + (v.Count(y => y == x) + 1) / 2.0)];
        double[] ra = Ranks(a), rb = Ranks(b);
        double mean = (a.Count + 1) / 2.0, cov = 0, va = 0, vb = 0;
        for (var i = 0; i < ra.Length; i++)
        {
            cov += (ra[i] - mean) * (rb[i] - mean);
            va += (ra[i] - mean) * (ra[i] - mean);
            vb += (rb[i] - mean) * (rb[i] - mean);
        }
        return va > 0 && vb > 0 ? cov / Math.Sqrt(va * vb) : 0;
    }
}
