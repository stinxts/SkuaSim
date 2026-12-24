using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>
/// <c>skuasim class-accuracy</c>: fights the class-hall training dummy in the simulator with the gear of each captured
/// single-target bucket of the class sampler's <c>solo</c> phase (<see cref="CapturedClassProfile.SamplerByPhase"/>) and compares damage
/// per second and skill uses with what the Collector recorded in the game. A class without sampler data is listed and left out: its other
/// fights may hold other players' buffs.
/// A bucket qualifies when it has at least <see cref="MinWindows"/> 10-second windows and no monster died in it (the dummies
/// with 10 and 100 million HP), so the recorded damage is the class's own and not limited by the monster's HP. Buckets that
/// also hold uses recorded without windows (<see cref="MeasuredClassDamage.WindowsCoverBucket"/>) are left out and listed:
/// their skill uses and their damage per second come from different fights.
/// With <c>--holdout</c> every bucket of the tested weapon is hidden from the simulator first: the prediction then comes only
/// from the class's other gear, which is group data when the sampler used only that weapon (the usual case; the report counts it).
/// <c>--farm</c> compares kills per minute on a pack instead (ClassAccuracy.Farm.cs).
/// </summary>
public static partial class ClassAccuracy
{
    private const int MinWindows = 12;
    private const int FightSeconds = 180;

    /// <summary>
    /// Every fight is the average of this many runs, with fixed seeds of its own. With one seed for all, every class drew the same
    /// luck and a change in the order of the hits moved the whole table by a few percent.
    /// </summary>
    private const int Seeds = 5;

    /// <summary>The class hall's Testing Dummy, the target of every captured single-target fight.</summary>
    private const int DummyId = 4494;

    private const string Script = """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;

        public class ClassAccuracyFight
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Skills.StartAdvanced(bot.Player.CurrentClass.Name, false, ClassUseMode.Base);
                bot.Combat.Attack("Testing Dummy");
                bot.Sleep(180000);
                bot.Skills.Stop();
            }
        }
        """;

    private sealed record Row(string Class, string Key, double Real, double Sim, double[] RealUses, double[] SimUses, string DataFrom, CapturedPace? Pace)
    {
        public bool FromSampler => DataFrom == SamplerData;
    }

    private const string SamplerData = "sampler data";

    /// <summary>What the simulated class was built from.</summary>
    private static string DataFrom(SimulationReport report) =>
        report.ClassData.Count == 0 ? "the invented class archetype" : report.ClassData.All(d => d.FromSampler) ? SamplerData : "group data";

    /// <summary>
    /// The network ping of the compared fights. <see cref="Ms"/> null and not <see cref="AtCapture"/>: none. At capture: every room runs at the ping
    /// it was captured with, as far as the data tells (<see cref="CapturePing"/>).
    /// </summary>
    public sealed record AccuracyPing(int? Ms = null, bool AtCapture = false)
    {
        /// <summary>"capture" or a number of ms.</summary>
        public static AccuracyPing Parse(string? text) =>
            string.IsNullOrWhiteSpace(text) ? new() : string.Equals(text, "capture", StringComparison.OrdinalIgnoreCase) ? new(AtCapture: true)
            : new(int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture));

        internal string Describe(IReadOnlyList<CapturedPace?> paces, string what = "captured paces")
        {
            if (!AtCapture && Ms == null)
                return "Ping: not simulated.";
            var known = paces.OfType<CapturedPace>().ToList();
            var sources = known.GroupBy(p => p.Source.Split(':')[0]).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}").ToList();
            if (known.Count < paces.Count)
                sources.Add($"{paces.Count - known.Count} not known");
            var range = known.Count == 0 ? "" : $"{string.Join("-", new[] { known.Min(p => p.PingMs), known.Max(p => p.PingMs) }.Distinct())} ms; ";
            return (AtCapture ? "Ping: that of each captured room" : $"Ping: {Ms} ms") + $" ({what}: {range}{string.Join(", ", sources)}).";
        }

        internal static CapturedPace? Of(WorldSnapshot? state) => state is { CapturePingMs: { } ms, CapturePingSource: { } source } ? new(ms, source) : null;
    }

    private static string DescribeKillDelay(int? ms) => (ms ?? SimWorld.DefaultKillDelayMs) is > 0 and var delay ? $" Kill delay: {delay} ms." : " Kill delay: off.";

    public static int Run(string gameDataPath, SimulationRunner runner, string? onlyClass, bool holdout, string? outPath, AccuracyPing? ping = null, int? killDelayMs = null)
    {
        var database = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(gameDataPath))!;
        ping ??= new();
        var capture = new CapturePing(database);
        var dir = Path.Combine(Path.GetTempPath(), "skuasim_class_accuracy_" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            var script = Path.Combine(dir, "ClassAccuracyFight.cs");
            File.WriteAllText(script, Script);
            var rows = new List<Row>();
            var mixed = new List<string>();
            var gaps = new SamplerGaps([], []);
            foreach (var cls in database.Classes.Values.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                if (onlyClass != null && !string.Equals(cls.Name, onlyClass, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (SamplerView.PhasesWithData(cls) is not { Count: > 0 } phases)
                {
                    gaps.NoData.Add(cls.Name);
                    continue;
                }
                var solo = phases.FirstOrDefault(p => p.Key == SamplerView.SoloPhase).Value;
                var before = rows.Count + mixed.Count;
                foreach (var (key, bucket) in (solo?.SkillCombatByProfile ?? []).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
                {
                    if (bucket.Fights is not { Fights: 0, Windows: >= MinWindows } || !UsesSkills(bucket))
                        continue;
                    if (!MeasuredClassDamage.WindowsCoverBucket(bucket))
                        mixed.Add($"{cls.Name} {key.Replace("|", " ")}");
                    else if (Fight(database, cls, key, bucket, holdout, dir, script, runner, Path.GetDirectoryName(Path.GetFullPath(gameDataPath))!, ping, capture, killDelayMs) is { } row)
                        rows.Add(row);
                }
                if (rows.Count + mixed.Count == before)
                    gaps.TooLittle.Add($"{cls.Name} ({solo?.SkillCombatByProfile.Values.Sum(b => b.Fights?.Windows ?? 0) ?? 0} windows)");
            }
            Print(rows, mixed, gaps, holdout, outPath, ping.Describe([.. rows.Select(r => r.Pace)]) + DescribeKillDelay(killDelayMs));
            return rows.Count > 0 ? 0 : 1;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>Classes that are not compared: without any sampler data, and with too little of it (or of gear the data does not know).</summary>
    public sealed record SamplerGaps(List<string> NoData, List<string> TooLittle)
    {
        internal string Text(string phase)
        {
            var text = "";
            if (NoData.Count > 0)
                text += $"No sampler data, {NoData.Count} classes (never compared with group data): {string.Join(", ", NoData)}.\n\n";
            if (TooLittle.Count > 0)
                text += $"No usable {phase} data, {TooLittle.Count} classes: {string.Join(", ", TooLittle)}.\n\n";
            return text;
        }
    }

    /// <summary>A bucket where the rotation really ran: some phases and play styles only auto attack.</summary>
    private static bool UsesSkills(CapturedSkillCombat bucket) =>
        Enumerable.Range(1, 4).Sum(i => bucket.ByActRef.TryGetValue("a" + i, out var s) ? s.Uses : 0) >= bucket.Fights!.Windows;

    /// <summary>The character of a <c>SkillCombatByProfile</c> key, e.g. <c>100|R10|W10:100|C9:100|H6:100|K29:100|I61926</c>.</summary>
    private sealed record Gear(string Key, string[] Parts, int Level, int Rank, int WeaponId, CapturedItem Weapon, int ProcId)
    {
        public static Gear? Of(GameDatabase database, string key, CapturedSkillCombat bucket)
        {
            var parts = key.Split('|');
            return parts.Length != 7 || !int.TryParse(parts[0], out var level) || !int.TryParse(parts[1].AsSpan(1), out var rank) || rank <= 0 ||
                   !int.TryParse(parts[6].AsSpan(1), out var weaponId) || !database.Items.TryGetValue(weaponId, out var weapon)
                ? null
                : new Gear(key, parts, level, rank, weaponId, weapon, MeasuredClassDefense.ProcOf(bucket));
        }

        public List<ItemSetup> Inventory(string className) =>
        [
            Worn(className, "Class", 3, quantity: SimWorld.RepForRank(Rank)), // the class points decide the rank
            Worn(Weapon.Name, Weapon.Category, 2, WeaponId, Weapon.Meta, procId: ProcId),
            Worn("Accuracy Helm", "Helm", 4), Worn("Accuracy Cape", "Cape", 5)
        ];

        private ItemSetup Worn(string name, string category, int part, int? id = null, string? meta = null, int quantity = 1, int procId = 0)
        {
            var enhancement = Parts[part][1..].Split(':');
            return new()
            {
                Name = name, Category = category, Id = id, Meta = meta, Quantity = quantity, Equipped = true, ProcID = procId > 0 ? procId : null,
                EnhancementPatternID = int.Parse(enhancement[0], CultureInfo.InvariantCulture), EnhancementLevel = int.Parse(enhancement[1], CultureInfo.InvariantCulture)
            };
        }
    }

    private static PlayerSetup PlayerOf(CapturedClassProfile cls, Gear gear, bool ownHealing = false) =>
        new() { Username = "Tester", Level = gear.Level, IsMember = true, Class = cls.Name, ClassRank = gear.Rank, RegenPercentPerSecond = ownHealing ? null : 100 };

    /// <summary>
    /// Writes the class, its weapons and what <paramref name="addTarget"/> adds as a small gamedata.json; with
    /// <paramref name="holdout"/> without any bucket of the tested weapon, and without the sampler phase <paramref name="hiddenPhase"/>. Returns the file's path.
    /// </summary>
    private static string DataOf(GameDatabase database, CapturedClassProfile cls, Gear gear, bool holdout, string dir, string? hiddenPhase, Action<GameDatabase> addTarget)
    {
        // The simulator reads the sampler's phases first, then the totals that hold the same fights: hide the weapon in all of them.
        var buckets = (cls.SamplerByPhase?.Values ?? Enumerable.Empty<CapturedClassProfile>()).Where(p => p?.SkillCombatByProfile != null)
            .Select(p => p.SkillCombatByProfile).Prepend(cls.SkillCombatByProfile).ToList();
        var hidden = new List<(Dictionary<string, CapturedSkillCombat> From, string Key, CapturedSkillCombat Bucket)>();
        if (holdout)
            foreach (var from in buckets)
                foreach (var other in from.Where(kv => kv.Key.EndsWith("|" + gear.Parts[6], StringComparison.Ordinal)).ToList())
                {
                    hidden.Add((from, other.Key, other.Value));
                    from.Remove(other.Key);
                }
        var data = Path.Combine(dir, "gamedata.json");
        var phase = hiddenPhase == null ? null : cls.SamplerByPhase!.GetValueOrDefault(hiddenPhase);
        if (phase != null)
            cls.SamplerByPhase!.Remove(hiddenPhase!);
        try
        {
            var small = new GameDatabase { SchemaVersion = database.SchemaVersion };
            small.Classes[cls.Name] = cls;
            foreach (var id in buckets.SelectMany(b => b.Keys).Append(gear.Key).Select(k => int.Parse(k[(k.LastIndexOf("|I", StringComparison.Ordinal) + 2)..], CultureInfo.InvariantCulture)).Distinct())
                if (database.Items.TryGetValue(id, out var item))
                    small.Items[id] = item;
            addTarget(small);
            File.WriteAllText(data, JsonConvert.SerializeObject(small));
        }
        finally
        {
            foreach (var (from, k, v) in hidden)
                from[k] = v;
            if (phase != null)
                cls.SamplerByPhase![hiddenPhase!] = phase;
        }
        return data;
    }

    /// <summary>
    /// The compared monster and those of the class's other sampler phases, against which its defense is measured (<see cref="MeasuredClassDefense"/>),
    /// each with the detail of its attacks: their intervals, and how much defense its captured hits met.
    /// </summary>
    private static void AddMonsters(GameDatabase small, GameDatabase database, CapturedClassProfile cls, int monsterId)
    {
        var fought = SamplerView.PhasesWithData(cls).SelectMany(p => p.Value.BenchRooms ?? []).Where(r => r.Value.Hits > 0)
            .Select(r => r.Key.Split('|') is { Length: 4 } k && int.TryParse(k[2], out var id) ? id : 0).Append(monsterId).ToHashSet();
        foreach (var (key, monster) in database.Monsters.Where(kv => fought.Contains(kv.Value.ID)))
        {
            small.Monsters[key] = monster;
            if (database.CombatWorld?.Monsters.GetValueOrDefault(key) is { } detail)
                (small.CombatWorld ??= new()).Monsters[key] = detail;
        }
    }

    private static Row? Fight(GameDatabase database, CapturedClassProfile cls, string key, CapturedSkillCombat bucket, bool holdout,
        string dir, string script, SimulationRunner runner, string dataFolder, AccuracyPing ping, CapturePing capture, int? killDelayMs)
    {
        if (Gear.Of(database, key, bucket) is not { } gear)
            return null;
        var data = DataOf(database, cls, gear, holdout, dir, null, small =>
        {
            AddMonsters(small, database, cls, DummyId); // its attacks cost little HP, but dodges and hits taken give mana
        });

        var scenario = new Scenario
        {
            Name = "Class accuracy",
            Player = PlayerOf(cls, gear),
            Location = new LocationSetup { Map = "classhall", Cell = "r4", Pad = "Left" },
            Inventory = gear.Inventory(cls.Name),
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["classhall"] = new MapSetup
                {
                    Cells = ["Enter", "r4"],
                    Monsters = [new() { Name = "Testing Dummy", Cell = "r4", Id = DummyId, Count = 1, MaxHP = 100_000_000, Level = 75 }]
                }
            },
            World = new WorldSetup { PingMs = ping.Ms, KillDelayMs = killDelayMs },
            Limits = new LimitsSetup { MaxVirtualMinutes = 10, StallRealSeconds = 30 }
        };
        double damage = 0;
        CapturedPace? pace = null;
        var dataFrom = "";
        var uses = new double[5];
        for (var seed = 0; seed < Seeds; seed++)
        {
            var report = runner.Run(new SimulationRunOptions
            {
                ScriptPath = script, Scenario = scenario, GameDataPath = data, SeedOverride = StableHash.Of(SimulationRunner.DefaultSeed + seed, cls.Name + key),
                CapturePing = capture, PingAtCapture = ping.AtCapture,
                ClassSpecsPath = Path.Combine(dataFolder, "aqw_class_specs.json"), ClassCatalogPath = Path.Combine(dataFolder, "aqw_classes.json")
            });
            if (report.FinalState is not { } state || state.TotalDamageDealt <= 0)
            {
                Console.WriteLine($"  {cls.Name} {key}: no simulated damage ({report.ExceptionText})");
                return new Row(cls.Name, key, bucket.Fights!.WindowDamageSum / (bucket.Fights.Windows * 10.0), 0, new double[5], new double[5], DataFrom(report), null);
            }
            damage += state.TotalDamageDealt / (double)Seeds;
            pace = AccuracyPing.Of(state);
            dataFrom = DataFrom(report);
            for (var i = 0; i < uses.Length; i++)
                uses[i] += state.SkillUses[i] / (double)Seeds;
        }
        var seconds = bucket.Fights!.Windows * 10.0;
        return new Row(cls.Name, key, bucket.Fights.WindowDamageSum / seconds, damage / FightSeconds,
            [.. Enumerable.Range(0, 5).Select(i => bucket.ByActRef.TryGetValue(i == 0 ? "aa" : "a" + i, out var s) ? s.Uses / seconds * 60 : 0)],
            [.. uses.Select(u => u * 60.0 / FightSeconds)], dataFrom, pace);
    }

    private static string SplitErrors(List<Row> rows) => string.Join("; ", rows.GroupBy(r => r.DataFrom).OrderByDescending(g => g.Key, StringComparer.Ordinal).Select(g =>
    {
        var errors = g.Select(r => Math.Abs(r.Sim / r.Real - 1)).Order().ToList();
        return string.Create(CultureInfo.InvariantCulture, $"{g.Count()} from {g.Key}: median {errors[errors.Count / 2]:P0}, mean {errors.Average():P1}");
    })) + ".";

    private static void Print(List<Row> rows, List<string> mixed, SamplerGaps gaps, bool holdout, string? outPath, string ping)
    {
        var ci = CultureInfo.InvariantCulture;
        string Uses(double[] u) => string.Join("/", u.Select(x => x.ToString("0", ci)));
        var text = new StringBuilder();
        text.AppendLine("# Class accuracy: simulator against the class sampler's single-target fights").AppendLine();
        var errors = rows.Select(r => Math.Abs(r.Sim / r.Real - 1)).Order().ToList();
        if (errors.Count > 0)
        {
            text.AppendLine(ci, $"{rows.Count} fights of {rows.Select(r => r.Class).Distinct().Count()} classes{(holdout ? ", the tested weapon's data hidden" : "")}. " +
                $"Median error {errors[errors.Count / 2]:P0}, mean {errors.Average():P1}; within 10 %: {errors.Count(e => e <= .10)}, within 25 %: {errors.Count(e => e <= .25)}, " +
                $"off by more than 2x: {rows.Count(r => r.Sim > r.Real * 2 || r.Sim < r.Real / 2)}. {ping}").AppendLine();
        }
        text.Append(gaps.Text("solo"));
        if (rows.Any(r => !r.FromSampler))
            text.AppendLine(ci, $"Not simulated from sampler data, {rows.Count(r => !r.FromSampler)} fights (marked *): {(holdout ? "the sampler used no other weapon" : "the stats of the sampler's gear are unknown")}. " +
                $"{SplitErrors(rows)}").AppendLine();
        if (mixed.Count > 0)
            text.AppendLine(ci, $"Left out, {mixed.Count} buckets mixed with uses recorded without 10-second windows: {string.Join("; ", mixed)}.").AppendLine();
        text.AppendLine("| Class | Gear bucket | Real DPS | Simulated DPS | Ratio | Real uses/min (slots 0-4) | Simulated uses/min |");
        text.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in rows.OrderByDescending(r => Math.Abs(Math.Log(Math.Max(r.Sim, 1e-3) / r.Real))))
            text.AppendLine(ci, $"| {r.Class}{(r.FromSampler ? "" : "*")} | {r.Key.Replace("|", " ")} | {r.Real:N0} | {r.Sim:N0} | {r.Sim / r.Real:0.00} | {Uses(r.RealUses)} | {Uses(r.SimUses)} |");
        if (outPath != null)
            File.WriteAllText(outPath, text.ToString());
        Console.WriteLine(string.Join(Environment.NewLine, text.ToString().Split('\n').Take(40)));
    }
}
