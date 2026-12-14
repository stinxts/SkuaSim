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
/// single-target bucket and compares damage per second and skill uses with what the Collector recorded in the game.
/// A bucket qualifies when it has at least <see cref="MinWindows"/> 10-second windows and no monster died in it (the dummies
/// with 10 and 100 million HP), so the recorded damage is the class's own and not limited by the monster's HP. Buckets that
/// also hold uses recorded without windows (<see cref="MeasuredClassDamage.WindowsCoverBucket"/>) are left out and listed:
/// their skill uses and their damage per second come from different fights.
/// With <c>--holdout</c> every bucket of the tested weapon is hidden from the simulator first: the prediction then comes only
/// from the class's other gear.
/// </summary>
public static class ClassAccuracy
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

    private sealed record Row(string Class, string Key, double Real, double Sim, double[] RealUses, double[] SimUses, string Basis);

    public static int Run(string gameDataPath, SimulationRunner runner, string? onlyClass, bool holdout, string? outPath)
    {
        var database = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(gameDataPath))!;
        var dir = Path.Combine(Path.GetTempPath(), "skuasim_class_accuracy_" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        try
        {
            var script = Path.Combine(dir, "ClassAccuracyFight.cs");
            File.WriteAllText(script, Script);
            var rows = new List<Row>();
            var mixed = new List<string>();
            foreach (var cls in database.Classes.Values.OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                if (onlyClass != null && !string.Equals(cls.Name, onlyClass, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (var (key, bucket) in cls.SkillCombatByProfile.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
                {
                    if (bucket.Fights is not { Fights: 0, Windows: >= MinWindows } || !UsesSkills(bucket))
                        continue;
                    if (!MeasuredClassDamage.WindowsCoverBucket(bucket))
                        mixed.Add($"{cls.Name} {key.Replace("|", " ")}");
                    else if (Fight(database, cls, key, bucket, holdout, dir, script, runner, Path.GetDirectoryName(Path.GetFullPath(gameDataPath))!) is { } row)
                        rows.Add(row);
                }
            }
            Print(rows, mixed, holdout, outPath);
            return rows.Count > 0 ? 0 : 1;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>A bucket where the rotation really ran: some phases and play styles only auto attack.</summary>
    private static bool UsesSkills(CapturedSkillCombat bucket) =>
        Enumerable.Range(1, 4).Sum(i => bucket.ByActRef.TryGetValue("a" + i, out var s) ? s.Uses : 0) >= bucket.Fights!.Windows;

    private static Row? Fight(GameDatabase database, CapturedClassProfile cls, string key, CapturedSkillCombat bucket, bool holdout,
        string dir, string script, SimulationRunner runner, string dataFolder)
    {
        // 100|R10|W10:100|C9:100|H6:100|K29:100|I61926
        var parts = key.Split('|');
        if (parts.Length != 7 || !int.TryParse(parts[0], out var level) || !int.TryParse(parts[1].AsSpan(1), out var rank) || rank <= 0 ||
            !int.TryParse(parts[6].AsSpan(1), out var weaponId) || !database.Items.TryGetValue(weaponId, out var weapon))
            return null;

        (int Pattern, int Level) Enhancement(int part)
        {
            var values = parts[part][1..].Split(':');
            return (int.Parse(values[0], CultureInfo.InvariantCulture), int.Parse(values[1], CultureInfo.InvariantCulture));
        }
        ItemSetup Worn(string name, string category, int part, int? id = null, string? meta = null, int quantity = 1) => new()
        {
            Name = name, Category = category, Id = id, Meta = meta, Quantity = quantity, Equipped = true,
            EnhancementPatternID = Enhancement(part).Pattern, EnhancementLevel = Enhancement(part).Level
        };

        var hidden = new Dictionary<string, CapturedSkillCombat>(StringComparer.Ordinal);
        if (holdout)
            foreach (var other in cls.SkillCombatByProfile.Where(kv => kv.Key.EndsWith("|" + parts[6], StringComparison.Ordinal)).ToList())
            {
                hidden[other.Key] = other.Value;
                cls.SkillCombatByProfile.Remove(other.Key);
            }
        var data = Path.Combine(dir, "gamedata.json");
        try
        {
            var small = new GameDatabase { SchemaVersion = database.SchemaVersion };
            small.Classes[cls.Name] = cls;
            foreach (var id in cls.SkillCombatByProfile.Keys.Append(key).Select(k => int.Parse(k[(k.LastIndexOf("|I", StringComparison.Ordinal) + 2)..], CultureInfo.InvariantCulture)).Distinct())
                if (database.Items.TryGetValue(id, out var item))
                    small.Items[id] = item;
            foreach (var (id, dummy) in database.Monsters.Where(kv => kv.Value.ID == DummyId))
                small.Monsters[id] = dummy; // its attacks: they cost little HP, but dodges and hits taken give mana
            File.WriteAllText(data, JsonConvert.SerializeObject(small));
        }
        finally
        {
            foreach (var (k, v) in hidden)
                cls.SkillCombatByProfile[k] = v;
        }

        var scenario = new Scenario
        {
            Name = "Class accuracy",
            Player = new PlayerSetup { Username = "Tester", Level = level, IsMember = true, Class = cls.Name, ClassRank = rank, RegenPercentPerSecond = 100 },
            Location = new LocationSetup { Map = "classhall", Cell = "r4", Pad = "Left" },
            Inventory =
            [
                Worn(cls.Name, "Class", 3, quantity: SimWorld.RepForRank(rank)), // the class points decide the rank
                Worn(weapon.Name, weapon.Category, 2, weaponId, weapon.Meta),
                Worn("Accuracy Helm", "Helm", 4), Worn("Accuracy Cape", "Cape", 5)
            ],
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["classhall"] = new MapSetup
                {
                    Cells = ["Enter", "r4"],
                    Monsters = [new() { Name = "Testing Dummy", Cell = "r4", Id = DummyId, Count = 1, MaxHP = 100_000_000, Level = 75 }]
                }
            },
            Limits = new LimitsSetup { MaxVirtualMinutes = 10, StallRealSeconds = 30 }
        };
        double damage = 0;
        var uses = new double[5];
        for (var seed = 0; seed < Seeds; seed++)
        {
            var report = runner.Run(new SimulationRunOptions
            {
                ScriptPath = script, Scenario = scenario, GameDataPath = data, SeedOverride = StableHash.Of(SimulationRunner.DefaultSeed + seed, cls.Name + key),
                ClassSpecsPath = Path.Combine(dataFolder, "aqw_class_specs.json"), ClassCatalogPath = Path.Combine(dataFolder, "aqw_classes.json")
            });
            if (report.FinalState is not { } state || state.TotalDamageDealt <= 0)
            {
                Console.WriteLine($"  {cls.Name} {key}: no simulated damage ({report.ExceptionText})");
                return new Row(cls.Name, key, bucket.Fights!.WindowDamageSum / (bucket.Fights.Windows * 10.0), 0, new double[5], new double[5], "no damage");
            }
            damage += state.TotalDamageDealt / (double)Seeds;
            for (var i = 0; i < uses.Length; i++)
                uses[i] += state.SkillUses[i] / (double)Seeds;
        }
        var seconds = bucket.Fights!.Windows * 10.0;
        return new Row(cls.Name, key, bucket.Fights.WindowDamageSum / seconds, damage / FightSeconds,
            [.. Enumerable.Range(0, 5).Select(i => bucket.ByActRef.TryGetValue(i == 0 ? "aa" : "a" + i, out var s) ? s.Uses / seconds * 60 : 0)],
            [.. uses.Select(u => u * 60.0 / FightSeconds)], "");
    }

    private static void Print(List<Row> rows, List<string> mixed, bool holdout, string? outPath)
    {
        var ci = CultureInfo.InvariantCulture;
        string Uses(double[] u) => string.Join("/", u.Select(x => x.ToString("0", ci)));
        var text = new StringBuilder();
        text.AppendLine("# Class accuracy: simulator against captured single-target fights").AppendLine();
        var errors = rows.Select(r => Math.Abs(r.Sim / r.Real - 1)).Order().ToList();
        if (errors.Count > 0)
        {
            text.AppendLine(ci, $"{rows.Count} fights of {rows.Select(r => r.Class).Distinct().Count()} classes{(holdout ? ", the tested weapon's data hidden" : "")}. " +
                $"Median error {errors[errors.Count / 2]:P0}; within 10 %: {errors.Count(e => e <= .10)}, within 25 %: {errors.Count(e => e <= .25)}, " +
                $"off by more than 2x: {rows.Count(r => r.Sim > r.Real * 2 || r.Sim < r.Real / 2)}.").AppendLine();
        }
        if (mixed.Count > 0)
            text.AppendLine(ci, $"Left out, {mixed.Count} buckets mixed with uses recorded without 10-second windows: {string.Join("; ", mixed)}.").AppendLine();
        text.AppendLine("| Class | Gear bucket | Real DPS | Simulated DPS | Ratio | Real uses/min (slots 0-4) | Simulated uses/min |");
        text.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var r in rows.OrderByDescending(r => Math.Abs(Math.Log(Math.Max(r.Sim, 1e-3) / r.Real))))
            text.AppendLine(ci, $"| {r.Class} | {r.Key.Replace("|", " ")} | {r.Real:N0} | {r.Sim:N0} | {r.Sim / r.Real:0.00} | {Uses(r.RealUses)} | {Uses(r.SimUses)} |");
        if (outPath != null)
            File.WriteAllText(outPath, text.ToString());
        Console.WriteLine(string.Join(Environment.NewLine, text.ToString().Split('\n').Take(40)));
    }
}
