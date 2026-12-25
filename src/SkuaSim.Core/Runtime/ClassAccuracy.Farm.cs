using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>
/// <c>skuasim class-accuracy --farm</c>: the rooms of the class sampler's farm phases in the simulator, compared in kills per minute,
/// overkill and damage per second with the same class and weapon in the game (<see cref="CapturedClassProfile.BenchRooms"/> of the
/// <c>farm-*</c> profiles in <see cref="CapturedClassProfile.SamplerByPhase"/>). <c>--legacy-rooms</c> compares the class totals' Frost
/// Spirit rooms (/icestormunder r2) instead, as before schema 11: anybody's fights there, with other players' help only filtered by overkill.
/// <c>--hard</c> takes the boss of the hard phase instead (one target of about 200,000 HP). <c>--out-of-sample</c> hides the compared
/// phase itself from the simulator, so the prediction comes from the class's other phases. <c>--own-healing</c> takes away the full heal per
/// second that keeps the character alive in the comparison: it shows which rooms the simulated character does not survive.
/// </summary>
public static partial class ClassAccuracy
{
    /// <summary>The one legacy room: the sampler's 15 Frost Spirits (4,300 HP).</summary>
    private static readonly string LegacyRoom = CapturedBenchRoom.RoomKey("icestormunder", "r2", 4019, 0)[..^1];

    /// <summary>One farm room of the game: where it is and what the class did there with one weapon.</summary>
    private sealed record FarmRoom(string Map, string Cell, int MonsterId, int WeaponId, CapturedBenchRoom Room, Dictionary<string, CapturedSkillCombat> Buckets, string Phase)
    {
        /// <summary>From a <see cref="CapturedBenchRoom.RoomKey"/> (<c>map|cell|MonID|wWeapon</c>); null for the older keys.</summary>
        public static FarmRoom? Of(string key, CapturedBenchRoom room, Dictionary<string, CapturedSkillCombat> buckets, string phase) =>
            key.Split('|') is [var map, var cell, var id, ['w', .. var weapon]] && int.TryParse(id, out var monster) && int.TryParse(weapon, out var item)
                ? new(map, cell, monster, item, room, buckets, phase)
                : null;

        public string Name => $"{Map} {Cell}";
    }

    /// <summary>
    /// The class's farm rooms. A sampler phase also holds the room the character came from, without a hit: only rooms with own results count.
    /// </summary>
    private static List<FarmRoom> FarmRooms(CapturedClassProfile cls, bool legacyRooms, bool hardRoom)
    {
        static IEnumerable<FarmRoom> Of(CapturedClassProfile p, string phase = "") => (p.BenchRooms ?? []).Where(r => r.Value.Hits > 0 || r.Value.Fights.Windows > 0)
            .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(r => FarmRoom.Of(r.Key, r.Value, p.SkillCombatByProfile, phase)).OfType<FarmRoom>();
        return legacyRooms
            ? [.. Of(cls).Where(r => CapturedBenchRoom.RoomKey(r.Map, r.Cell, r.MonsterId, 0)[..^1] == LegacyRoom)]
            : [.. SamplerView.PhasesWithData(cls).Where(p => hardRoom ? p.Key == SamplerView.HardPhase : SamplerView.IsFarmPhase(p.Key)).SelectMany(p => Of(p.Value, p.Key))];
    }

    /// <summary>Fewest 10-second windows of a farm room.</summary>
    private const int MinFarmWindows = 10;

    /// <summary>
    /// The respawn of the sampler's farm rooms for a character alone: 2.14-2.17 s in all four since 2026-12-19 (51,000 respawns, the difference
    /// between two copies of gamedata.json). The captured averages of these spawns (2.33-2.54 s) also hold older fights with other players.
    /// </summary>
    private const double SoloRespawnSeconds = 2.15;

    /// <summary>
    /// The sampler's <c>Fight</c> loop (tools\skua\SkuaSim_ClassSample.cs): the first living monster by MapID when none is
    /// selected, a look every 250 ms, for the phase's 180 s.
    /// </summary>
    // Attacks the first monster, dead or alive, like sampler 6.0 and older did when they recorded these rooms: CurrentAvailableMonsters also
    // holds the dead ones, so both wait for its respawn. Sampler 6.1 and newer attack living ones only (waitsForRespawn: false), so every
    // room of SamplerByPhase (6.2 and newer) does.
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
    /// <see cref="RealTargets"/>, <see cref="SimTargets"/>: monsters reached per use of the slots 0-4, avoided hits too; 0 = no use or no hit.
    /// </summary>
    public sealed record FarmRow(string Class, int WeaponId, string Key, int OtherKeys, string Mode, FarmSpeed Real, FarmSpeed Sim, double[] Uses, double Deaths, CapturedPace? Pace = null, CapturedPace? RoomPing = null, string Room = "", string DataFrom = SamplerData, bool SkillsRan = true, Survival? Survival = null, double[]? RealTargets = null, double[]? SimTargets = null)
    {
        public bool FromSampler => DataFrom == SamplerData;
        public double Ratio => Sim.Kpm / Real.Kpm;
    }

    /// <summary>
    /// What the monsters do to the character in the game's phase and in the simulator: its most HP, deaths per 180 s (counted in the game
    /// only since Collector 1.16.1, so older phases say 0), monster attacks at it (avoided ones too), damage taken and healing done per minute.
    /// </summary>
    public sealed record Survival(int RealMaxHp, int SimMaxHp, double RealDeaths, double RealAttacks, double SimAttacks, double RealDamage, double SimDamage, double RealHealing, double SimHealing)
    {
        internal static Survival Of(CapturedClassProfile? phase, SimTaken sim)
        {
            var minutes = (phase?.BenchRooms ?? []).Values.Sum(r => r.Fights.Windows) * SamplerView.TimeOverWindows(phase) / 6;
            double PerMinute(long? count) => minutes > 0 ? (count ?? 0) / minutes : 0;
            return new(phase?.Vitals?.MaxHpSeen ?? 0, sim.MaxHp, PerMinute(phase?.SamplerInfo?.Deaths) * FightSeconds / 60,
                PerMinute(phase?.Combat?.AttacksTaken), sim.Attacks, PerMinute(phase?.Combat?.TotalDamageTaken), sim.Damage, PerMinute(HealedOf(phase)), sim.Healing);
        }

        /// <summary>
        /// How much the own HP really rose in the fight, as the simulator counts it: the Collector's own healing total holds the full size of a heal
        /// at full HP. A rise in the packet of a hit is counted without the hit. The passive regeneration out of combat is left out on both sides.
        /// </summary>
        private static long? HealedOf(CapturedClassProfile? phase) => phase?.Vitals?.HpByCause is { Count: > 0 } causes
            ? causes.Where(c => !c.Key.StartsWith(HpCauses.QuietIdle, StringComparison.Ordinal)).Sum(c => c.Value.GainSum + Math.Max(0, c.Value.CensoredDeltaSum))
            : phase?.Combat?.TotalHealingDone;
    }

    internal sealed record SimTaken(int MaxHp, double Attacks, double Damage, double Healing);

    /// <summary>The compared rooms, worst ratio first, and the rooms left out with the reason.</summary>
    public sealed record FarmResult(IReadOnlyList<FarmRow> Rows, IReadOnlyList<string> LeftOut, SamplerGaps? Gaps = null, bool LegacyRooms = false, bool HardRoom = false, bool OutOfSample = false);

    public static int RunFarm(string gameDataPath, SimulationRunner runner, string? onlyClass, bool holdout, string? outPath, AccuracyPing? ping = null,
        bool legacyRooms = false, bool waitsForRespawn = true, bool hardRoom = false, bool outOfSample = false, int? killDelayMs = null, bool ownHealing = false)
    {
        var database = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(gameDataPath))!;
        var result = CompareFarm(database, Path.GetDirectoryName(Path.GetFullPath(gameDataPath))!, runner, onlyClass, holdout, ping: ping, legacyRooms: legacyRooms, waitsForRespawn: waitsForRespawn, hardRoom: hardRoom, outOfSample: outOfSample, killDelayMs: killDelayMs, ownHealing: ownHealing);
        var text = FarmReport(result, holdout, (ping ?? new()).Describe([.. result.Rows.Select(r => r.RoomPing ?? r.Pace)], "simulated pings; \"room\" = the room's own measured ping") + DescribeKillDelay(killDelayMs) +
            (legacyRooms || hardRoom ? "" : string.Create(CultureInfo.InvariantCulture, $" Respawn: {SoloRespawnSeconds} s in every room, measured for a character alone.")) +
            (ownHealing ? " Healing: only the class's own." : " Healing: 100 % of the max HP per second."));
        if (outPath != null)
            File.WriteAllText(outPath, text);
        Console.WriteLine(string.Join(Environment.NewLine, text.Split('\n').Take(40)));
        return result.Rows.Count > 0 ? 0 : 1;
    }

    /// <summary>
    /// <paramref name="rotations"/>: Skua's rotation files in priority order; null = the installed ones. <paramref name="legacyRooms"/>:
    /// the class totals' Frost Spirit rooms instead of the sampler's; only for them, <paramref name="waitsForRespawn"/>: whether the
    /// sampler that recorded them waited for a dead monster's respawn (6.0 and older).
    /// </summary>
    public static FarmResult CompareFarm(GameDatabase database, string dataFolder, SimulationRunner runner, string? onlyClass = null,
        bool holdout = false, IReadOnlyList<string>? rotations = null, AccuracyPing? ping = null, bool legacyRooms = false, bool waitsForRespawn = true, bool hardRoom = false, bool outOfSample = false, int? killDelayMs = null, bool ownHealing = false)
    {
        ping ??= new();
        var capture = new CapturePing(database);
        rotations ??= SimulationRunner.DefaultAdvancedSkillsPaths(runner.Installation);
        var sets = AdvancedSkillSets.Load(rotations);
        waitsForRespawn &= legacyRooms;
        var rows = new List<FarmRow>();
        var leftOut = new List<string>();
        var gaps = new SamplerGaps([], []);
        var dir = Path.Combine(Path.GetTempPath(), "skuasim_class_farm_" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var cls in database.Classes.Values.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                if (onlyClass != null && !string.Equals(cls.Name, onlyClass, StringComparison.OrdinalIgnoreCase))
                    continue;
                var farmRooms = FarmRooms(cls, legacyRooms, hardRoom);
                if (!legacyRooms && farmRooms.Count == 0)
                    (SamplerView.PhasesWithData(cls).Count == 0 ? gaps.NoData : gaps.TooLittle).Add(cls.Name);
                var stopped = legacyRooms ? [] : SamplerView.StoppedPhases(cls);
                foreach (var farmRoom in farmRooms)
                {
                    var (weaponId, room) = (farmRoom.WeaponId, farmRoom.Room);
                    var fights = room.Fights;
                    var overkill = fights.HpMaxSum > 0 ? fights.OwnDamageSum / (double)fights.HpMaxSum : 0;
                    var gears = farmRoom.Buckets.Where(kv => kv.Key.EndsWith("|I" + weaponId, StringComparison.Ordinal))
                        .OrderByDescending(kv => DirectUses(kv.Value)).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => Gear.Of(database, kv.Key, kv.Value)).OfType<Gear>().ToList();
                    var why = fights.Windows < MinFarmWindows ? $"{fights.Windows} windows"
                        : fights.Fights == 0 ? $"no kill in {fights.Windows} windows"
                        : legacyRooms && overkill < 1 ? string.Create(CultureInfo.InvariantCulture, $"own damage only {overkill:0.00} of the killed HP: shared kills")
                        : gears.Count == 0 ? "no enhancements known for this weapon"
                        : null;
                    if (why != null)
                    {
                        leftOut.Add($"{cls.Name} {(legacyRooms ? "" : farmRoom.Name + " ")}w{weaponId} ({why})");
                        continue;
                    }
                    // The sampler's choice: Farm, else Base; a class without both gets its first mode from Skua itself.
                    var mode = hardRoom ? "Base" : sets.HasMode(cls.Name, "Farm") ? "Farm" : "Base";
                    var seconds = fights.Windows * 10.0;
                    var real = new FarmSpeed(fights.Fights * 60 / (seconds * SamplerView.TimeOverWindows(cls.SamplerByPhase?.GetValueOrDefault(farmRoom.Phase))), overkill, fights.WindowDamageSum / seconds, fights.WindowResults * 60 / seconds);
                    // With --ping capture the room runs at its own measured ping; the ping inside the pace (CapturePing) stays what it was.
                    var roomPing = ping.AtCapture && CapturePing.Of(room.Ping) is { } roomMs ? new CapturedPace(roomMs, "room") : null;
                    var (sim, uses, targets, deaths, pace, dataFrom, taken) = FarmFight(database, cls, farmRoom, gears[0], mode, holdout, dir, runner, dataFolder, rotations, ping, capture, waitsForRespawn, roomPing?.PingMs, outOfSample, soloRespawn: !legacyRooms && !hardRoom, killDelayMs, ownHealing);
                    rows.Add(new FarmRow(cls.Name, weaponId, gears[0].Key, gears.Count - 1, mode, real, sim, uses, deaths, pace, roomPing, farmRoom.Name, dataFrom, !stopped.Contains(farmRoom.Phase),
                        legacyRooms ? null : Survival.Of(cls.SamplerByPhase?.GetValueOrDefault(farmRoom.Phase), taken), TargetsPerUse(farmRoom.Buckets[gears[0].Key]), targets));
                }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
        return new FarmResult([.. rows.OrderByDescending(r => Math.Abs(Math.Log(Math.Max(r.Ratio, 1e-3)))).ThenBy(r => r.Class, StringComparer.Ordinal).ThenBy(r => r.Room, StringComparer.Ordinal).ThenBy(r => r.WeaponId)], leftOut, gaps, legacyRooms, hardRoom, outOfSample);
    }

    private static long DirectUses(CapturedSkillCombat bucket) =>
        Enumerable.Range(0, 5).Sum(i => bucket.ByActRef.TryGetValue(i == 0 ? "aa" : "a" + i, out var s) ? s.Uses : 0);

    /// <summary>Results per use of the slots 0-4 in the game.</summary>
    private static double[] TargetsPerUse(CapturedSkillCombat bucket) =>
        [.. Enumerable.Range(0, 5).Select(i => bucket.ByActRef.GetValueOrDefault(i == 0 ? "aa" : "a" + i) is { Uses: > 0 } s ? (s.Hits + s.Crits + s.Misses + s.Dodges) / (double)s.Uses : 0)];

    private static (FarmSpeed Speed, double[] Uses, double[] Targets, double Deaths, CapturedPace? Pace, string DataFrom, SimTaken Taken) FarmFight(GameDatabase database, CapturedClassProfile cls, FarmRoom at, Gear gear, string mode,
        bool holdout, string dir, SimulationRunner runner, string dataFolder, IReadOnlyList<string> rotations, AccuracyPing ping, CapturePing capture, bool waitsForRespawn, int? roomPingMs, bool outOfSample, bool soloRespawn, int? killDelayMs, bool ownHealing)
    {
        var script = Path.Combine(dir, $"ClassAccuracyFarm{mode}.cs");
        if (!File.Exists(script))
            File.WriteAllText(script, FarmScript.Replace("ClassUseMode.MODE", "ClassUseMode." + mode).Replace("ANY", waitsForRespawn ? "true" : "m.HP > 0"));
        var data = DataOf(database, cls, gear, holdout, dir, outOfSample ? at.Phase : null, small =>
        {
            AddMonsters(small, database, cls, at.MonsterId);
            if (database.Maps.TryGetValue(at.Map, out var map))
                small.Maps[at.Map] = map; // the spawns, each with its own captured respawn
        });
        var scenario = new Scenario
        {
            Name = "Class farm accuracy",
            Player = PlayerOf(cls, gear, ownHealing),
            Location = new LocationSetup { Map = at.Map, Cell = at.Cell, Pad = database.Maps.GetValueOrDefault(at.Map)?.Cells.GetValueOrDefault(at.Cell)?.Order(StringComparer.Ordinal).FirstOrDefault() ?? "Left" },
            Inventory = gear.Inventory(cls.Name),
            World = new WorldSetup { SynthesizeDrops = false, PingMs = ping.Ms, KillDelayMs = killDelayMs, MonsterRespawnSeconds = soloRespawn ? SoloRespawnSeconds : null },
            Limits = new LimitsSetup { MaxVirtualMinutes = 10, StallRealSeconds = 30 }
        };

        double kills = 0, killedHp = 0, killedDamage = 0, damage = 0, attacks = 0, deaths = 0;
        var uses = new double[5];
        var targets = new double[5];
        CapturedPace? pace = null;
        var dataFrom = "";
        var maxHp = 0;
        double attacksTaken = 0, damageTaken = 0, healing = 0;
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
            maxHp = Math.Max(maxHp, state.MaxHealth);
            attacksTaken += state.PlayerAttacksTaken;
            damageTaken += state.PlayerDamageTaken;
            healing += state.TotalHealingDone;
            pace = AccuracyPing.Of(state);
            dataFrom = DataFrom(report);
            for (var i = 0; i < uses.Length; i++)
            {
                uses[i] += state.SkillUses[i];
                targets[i] += state.SkillTargets[i];
            }
        }
        const double Total = Seeds * (double)FightSeconds;
        return (new FarmSpeed(kills * 60 / Total, killedHp > 0 ? killedDamage / killedHp : 0, damage / Total, attacks * 60 / Total),
            [.. uses.Select(u => u * 60 / Total)], [.. targets.Select((t, i) => uses[i] > 0 ? t / uses[i] : 0)], deaths / Seeds, pace, dataFrom, new SimTaken(maxHp, attacksTaken * 60 / Total, damageTaken * 60 / Total, healing * 60 / Total));
    }

    public static string FarmReport(FarmResult result, bool holdout = false, string ping = "")
    {
        var ci = CultureInfo.InvariantCulture;
        // A room where the skills did not run is no measurement of the class: listed, and counted apart.
        var rows = result.Rows.Where(r => r.SkillsRan).ToList();
        var stopped = result.Rows.Where(r => !r.SkillsRan).ToList();
        var text = new StringBuilder();
        text.AppendLine("# Class farm accuracy: simulator against " + (result.LegacyRooms
            ? "15 Frost Spirits (legacy rooms: anybody's fights, group play only filtered by overkill)" : "the class sampler's " + (result.HardRoom ? "hard phase" : "farm rooms") + (result.OutOfSample ? ", each phase hidden from its own prediction" : ""))).AppendLine();
        if (rows.Count > 0)
        {
            var errors = rows.Select(r => Math.Abs(r.Ratio - 1)).Order().ToList();
            text.AppendLine(ci, $"{rows.Count} farm rooms of {rows.Select(r => r.Class).Distinct().Count()} classes{(holdout ? ", the tested weapon's data hidden" : "")}. " +
                $"KPM error: median {errors[errors.Count / 2]:P1}, mean {errors.Average():P1}; within 10 %: {errors.Count(e => e <= .10)}, within 25 %: {errors.Count(e => e <= .25)}, " +
                $"off by more than 2x: {rows.Count(r => r.Ratio is > 2 or < 0.5)}; simulated too fast: {rows.Count(r => r.Ratio > 1)}. " +
                $"Rank correlation (Spearman) of real and simulated KPM: {Spearman([.. rows.Select(r => r.Real.Kpm)], [.. rows.Select(r => r.Sim.Kpm)]):0.00}. {ping}").AppendLine();
            var dps = rows.Select(r => Math.Abs(r.Sim.Dps / r.Real.Dps - 1)).Order().ToList();
            text.AppendLine(ci, $"DPS error: median {dps[dps.Count / 2]:P1}, mean {dps.Average():P1}. Simulated deaths: {rows.Sum(r => r.Deaths):0.#} in {rows.Count(r => r.Deaths > 0)} rooms.").AppendLine();
            var taken = rows.Select(r => r.Survival).OfType<Survival>().Where(s => s is { RealAttacks: > 0, RealDamage: > 0 }).ToList();
            if (taken.Count > 0)
                text.AppendLine(ci, $"Simulated against real, median of {taken.Count} rooms: monster attacks at the character x {Median(taken, s => s.SimAttacks / s.RealAttacks):0.00}, " +
                    $"damage taken x {Median(taken, s => s.SimDamage / s.RealDamage):0.00}, healed x {taken.Sum(s => s.SimHealing) / Math.Max(1, taken.Sum(s => s.RealHealing)):0.00} (sums). Real deaths per 180 s: {taken.Sum(s => s.RealDeaths):0.#} in {taken.Count(s => s.RealDeaths > 0)} rooms, too few because Collector 1.16.0 counted none.").AppendLine();
            if (!result.LegacyRooms)
            {
                text.AppendLine("| Room | Rooms compared | KPM error median | mean | too fast | off by more than 2x |").AppendLine("|---|---|---|---|---|---|");
                foreach (var g in rows.GroupBy(r => r.Room).OrderBy(g => g.Key, StringComparer.Ordinal))
                {
                    var e = g.Select(r => Math.Abs(r.Ratio - 1)).Order().ToList();
                    text.AppendLine(ci, $"| {g.Key} | {e.Count} | {e[e.Count / 2]:P1} | {e.Average():P1} | {g.Count(r => r.Ratio > 1)} | {g.Count(r => r.Ratio is > 2 or < 0.5)} |");
                }
                text.AppendLine();
            }
        }
        if (stopped.Count > 0)
        {
            var with = result.Rows.Select(r => Math.Abs(r.Ratio - 1)).Order().ToList();
            text.AppendLine(ci, $"Unusable, {stopped.Count} rooms (marked !, not in the numbers above): the character only auto attacked in the game, its skills did not run. Sample them again: " +
                $"{string.Join("; ", stopped.OrderBy(r => r.Class, StringComparer.Ordinal).ThenBy(r => r.Room, StringComparer.Ordinal).Select(r => $"{r.Class} {r.Room}"))}. With them: median {with[with.Count / 2]:P1}, mean {with.Average():P1}.").AppendLine();
        }
        text.Append(result.Gaps?.Text(result.HardRoom ? "hard" : "farm"));
        if (!result.LegacyRooms && rows.Any(r => !r.FromSampler))
            text.AppendLine(ci, $"Not simulated from sampler data ({string.Join(", ", rows.Where(r => !r.FromSampler).Select(r => r.DataFrom).Distinct().Order(StringComparer.Ordinal))}), {rows.Count(r => !r.FromSampler)} rooms (marked *): {(holdout ? "the sampler used no other weapon" : "the stats of the sampler's gear are unknown")}.").AppendLine();
        if (result.LeftOut.Count > 0)
            text.AppendLine(ci, $"Left out, {result.LeftOut.Count} rooms: {string.Join("; ", result.LeftOut)}.").AppendLine();
        text.AppendLine("\"+n\" after the gear: the class has n other enhancement sets with this weapon; the one with the most uses is taken. Attacks = results on monsters per minute; the game's also count each weapon proc.").AppendLine();
        text.AppendLine("| Class | Room | Gear bucket | Mode | Real KPM | Simulated KPM | Ratio | Overkill real / sim | Farm DPS real / sim | Attacks/min real / sim | Simulated uses/min (slots 0-4) | Simulated ping (source) | Max HP real / sim | Monster attacks/min real / sim | Damage taken/min real / sim | Deaths real / sim | Healing/min real / sim | Targets per use real (slots 0-4) | simulated |");
        text.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var r in result.Rows)
            text.AppendLine(ci, $"| {r.Class}{(r.SkillsRan ? "" : "!")}{(r.FromSampler || result.LegacyRooms ? "" : "*")} | {r.Room} | {r.Key.Replace("|", " ")}{(r.OtherKeys > 0 ? $" +{r.OtherKeys}" : "")} | {r.Mode} | {r.Real.Kpm:0.0} | {r.Sim.Kpm:0.0} | {r.Ratio:0.00} | " +
                $"{r.Real.Overkill:0.00} / {r.Sim.Overkill:0.00} | {r.Real.Dps:N0} / {r.Sim.Dps:N0} | {r.Real.Attacks:0} / {r.Sim.Attacks:0} | " +
                $"{string.Join("/", r.Uses.Select(u => u.ToString("0", ci)))} | {PingCell(r)} | " +
                $"{(r.Survival is { } s ? string.Create(ci, $"{s.RealMaxHp:N0} / {s.SimMaxHp:N0} | {s.RealAttacks:0} / {s.SimAttacks:0} | {s.RealDamage:N0} / {s.SimDamage:N0} | {s.RealDeaths:0.0}") : "- | - | - | -")} / {r.Deaths:0.0} | {(r.Survival is { } h ? string.Create(ci, $"{h.RealHealing:N0} / {h.SimHealing:N0}") : "-")} | {TargetsCell(r.RealTargets)} | {TargetsCell(r.SimTargets)} |");
        return text.ToString();
    }

    private static string TargetsCell(double[]? targets) => targets == null ? "-" : string.Join("/", targets.Select(t => t.ToString("0.00", CultureInfo.InvariantCulture)));

    private static double Median(List<Survival> rows, Func<Survival, double> of) => ClassKpmTable.Median([.. rows.Select(of)]);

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
