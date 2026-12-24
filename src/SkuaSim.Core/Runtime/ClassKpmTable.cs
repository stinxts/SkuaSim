using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>
/// <c>skuasim class-kpm</c>: kills per minute of every captured class against the packs of the class sampler's test rooms
/// (docs/research/2026-12-16_kpm_and_guides.md section 0), straight from the rooms of the sampler's own phases
/// (<see cref="CapturedClassProfile.SamplerByPhase"/>: <c>farm-*</c> for the packs, <c>solo</c> for the DPS); no simulation runs. A class
/// without sampler data is only listed. <c>--legacy-rooms</c> reads <c>Classes[name].BenchRooms</c> instead: anybody's fights in those cells.
/// A column is a pack: monster max HP x monsters in the cell (counted from the captured map, not from constants).
/// </summary>
public static class ClassKpmTable
{
    /// <summary>Entries with fewer 10-second windows are left out (too short to trust).</summary>
    public const int MinWindows = 10;

    /// <summary>A legacy entry whose own damage is under this multiple of the monsters' HP is a shared kill (others did the damage); the sampler fights alone.</summary>
    public const double MinOverkill = 1.0;

    /// <summary>The Testing Dummy of the class hall (single target, Dragonkin).</summary>
    public const int DummyMonsterId = 4494;

    /// <summary>A column needs at least this many monsters in the cell: the table is about packs (single bosses and dummies have no kills per minute to speak of).</summary>
    public const int MinPackMonsters = 3;

    public sealed record Column(int Hp, int Monsters, string Race, double RespawnSeconds)
    {
        public string Label => $"{Monsters} x {Hp.ToString("N0", CultureInfo.InvariantCulture)} HP ({Race})";
        public double CeilingKpm => RespawnSeconds > 0 ? Monsters * 60.0 / RespawnSeconds : 0;
    }

    public sealed record Cell(double Kpm, double Overkill, int Weapons, int Rank);

    public sealed record ClassRow(string Class, double? Dps, int DpsRank, int DpsWeapons, Dictionary<Column, Cell> Cells);

    public sealed class Result
    {
        public List<Column> Columns { get; init; } = new();
        public List<ClassRow> Rows { get; init; } = new();
        public Dictionary<Column, double?> Correlation { get; init; } = new();
        public Dictionary<Column, (int FewWindows, int SharedKills)> Excluded { get; init; } = new();
        public int ExcludedDpsFewWindows { get; set; }

        /// <summary>Entries whose test map or cell is not in the captured maps: their pack size is unknown, so they are left out.</summary>
        public int ExcludedNoMap { get; set; }

        /// <summary>Bench entries with kills in a cell of fewer than <see cref="MinPackMonsters"/> monsters: not a pack, no column.</summary>
        public int ExcludedSingleTarget { get; set; }
        public int Classes => Rows.Count;

        /// <summary>The rooms came from the class totals (<c>--legacy-rooms</c>).</summary>
        public bool LegacyRooms { get; init; }

        /// <summary>Classes without any sampler data.</summary>
        public List<string> NoSamplerData { get; init; } = new();

        /// <summary>Sampler phases where the character only auto attacked (<see cref="SamplerView.StoppedPhases"/>): shown, but no measure of the class.</summary>
        public List<string> StoppedPhases { get; init; } = new();
    }

    private sealed record Entry(string Class, string Map, string Cell, int MonId, int Weapon, CapturedBenchRoom Room, double TimeOverWindows);

    private static Entry? Parse(string cls, string key, CapturedBenchRoom room, double timeOverWindows)
    {
        var p = key.Split('|');
        if (p.Length == 2 && int.TryParse(p[1], out var m2))
            return new Entry(cls, "classhall", p[0], m2, -1, room, timeOverWindows); // before 1.14.0: only the old class hall
        if (p.Length == 4 && int.TryParse(p[2], out var m4) && p[3].StartsWith('w') && int.TryParse(p[3].AsSpan(1), out var w))
            return new Entry(cls, p[0], p[1], m4, w, room, timeOverWindows);
        return null;
    }

    public static Result Build(GameDatabase db, bool legacyRooms = false)
    {
        // A sampler phase also holds the room the character came from, without a result.
        static IEnumerable<(string Key, CapturedBenchRoom Room, double TimeOverWindows)> SamplerRooms(CapturedClassProfile cls) => SamplerView.PhasesWithData(cls)
            .Where(p => p.Key == SamplerView.SoloPhase || SamplerView.IsFarmPhase(p.Key))
            .SelectMany(p => (p.Value.BenchRooms ?? new()).Where(r => r.Value.Hits > 0).Select(r => (r.Key, r.Value, SamplerView.TimeOverWindows(p.Value))));
        var entries = db.Classes
            .SelectMany(c => (legacyRooms ? (c.Value.BenchRooms ?? new()).Select(r => (r.Key, r.Value, SamplerView.TimeOverWindows(null))) : SamplerRooms(c.Value)).Select(r => Parse(c.Key, r.Item1, r.Item2, r.Item3)))
            .Where(e => e != null).Select(e => e!).ToList();

        var excluded = new Dictionary<Column, (int, int)>();
        var perColumn = new Dictionary<Column, Dictionary<string, List<(double Kpm, double Overkill)>>>();
        var dps = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        var dpsFew = 0;
        var noMap = 0;
        var singles = 0;

        foreach (var e in entries.OrderBy(e => e.Class, StringComparer.Ordinal).ThenBy(e => e.Map, StringComparer.Ordinal)
                     .ThenBy(e => e.Cell, StringComparer.Ordinal).ThenBy(e => e.MonId).ThenBy(e => e.Weapon))
        {
            var f = e.Room.Fights;
            var cellMonsters = CellMonsters(db, e.Map, e.Cell, e.MonId);
            if (e.MonId == DummyMonsterId && f.Windows > 0 && f.Fights == 0)
            {
                if (f.Windows < MinWindows) dpsFew++;
                else dps.GetOrAdd(e.Class).Add(f.WindowDamageSum / (f.Windows * 10.0));
                continue;
            }
            if (f.Fights <= 0 && (legacyRooms || f.Windows == 0) || e.Room.MonsterMaxHP <= 0) // alone in the room, no kill is a result: 0 KPM
                continue;
            if (cellMonsters.Count == 0)
            {
                noMap++;
                continue;
            }
            if (cellMonsters.Count < MinPackMonsters)
            {
                singles++;
                continue;
            }
            var col = new Column(e.Room.MonsterMaxHP, cellMonsters.Count, cellMonsters.Race, cellMonsters.RespawnSeconds);
            var key = excluded.Keys.FirstOrDefault(c => c.Hp == col.Hp && c.Monsters == col.Monsters) ?? col;
            var (few, shared) = excluded.GetValueOrDefault(key);
            excluded[key] = (few, shared);
            if (f.Windows < MinWindows) { excluded[key] = (few + 1, shared); continue; }
            var overkill = f.HpMaxSum > 0 ? (f.HpMaxKnown == f.Fights ? f.OwnDamageSum : f.OwnDamageOnKnownHpMax) / (double)f.HpMaxSum : 0;
            if (legacyRooms && overkill < MinOverkill) { excluded[key] = (few, shared + 1); continue; }
            if (!perColumn.TryGetValue(key, out var byClass))
                perColumn[key] = byClass = new(StringComparer.OrdinalIgnoreCase);
            byClass.GetOrAdd(e.Class).Add((f.Fights * 60.0 / (f.Windows * 10.0 * e.TimeOverWindows), overkill));
        }

        var columns = excluded.Keys.OrderBy(c => c.Hp).ThenByDescending(c => c.Monsters).ToList();
        var dpsMedian = dps.ToDictionary(kv => kv.Key, kv => Median(kv.Value), StringComparer.OrdinalIgnoreCase);
        var dpsRank = Ranks(dpsMedian);
        var cellsByClass = new Dictionary<string, Dictionary<Column, Cell>>(StringComparer.OrdinalIgnoreCase);
        var correlation = new Dictionary<Column, double?>();
        foreach (var col in columns.Where(perColumn.ContainsKey))
        {
            var kpm = perColumn[col].ToDictionary(kv => kv.Key, kv => Median(kv.Value.Select(x => x.Kpm).ToList()), StringComparer.OrdinalIgnoreCase);
            var ranks = Ranks(kpm);
            foreach (var (cls, list) in perColumn[col])
            {
                if (!cellsByClass.TryGetValue(cls, out var cells))
                    cellsByClass[cls] = cells = new();
                cells[col] = new Cell(kpm[cls], Median(list.Select(x => x.Overkill).ToList()), list.Count, ranks[cls]);
            }
            var both = kpm.Keys.Where(dpsMedian.ContainsKey).ToList();
            correlation[col] = both.Count >= 3 ? Spearman(both.Select(c => dpsMedian[c]).ToList(), both.Select(c => kpm[c]).ToList()) : null;
        }

        var names = cellsByClass.Keys.Union(dpsMedian.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        var sortCol = columns.FirstOrDefault(c => c.Hp == 4000 && c.Monsters == 6) ?? columns.FirstOrDefault();
        double SortKey(string n) => sortCol != null && cellsByClass.TryGetValue(n, out var c) && c.TryGetValue(sortCol, out var cell) ? cell.Kpm : double.NegativeInfinity;
        var rows = names.OrderByDescending(SortKey).ThenBy(n => n, StringComparer.Ordinal)
            .Select(n => new ClassRow(n, dpsMedian.TryGetValue(n, out var d) ? d : null, dpsRank.GetValueOrDefault(n),
                dps.TryGetValue(n, out var dl) ? dl.Count : 0, cellsByClass.GetValueOrDefault(n) ?? new())).ToList();
        return new Result
        {
            Columns = columns,
            LegacyRooms = legacyRooms,
            NoSamplerData = legacyRooms ? [] : [.. db.Classes.Where(c => SamplerView.PhasesWithData(c.Value).Count == 0).Select(c => c.Key).Order(StringComparer.Ordinal)],
            StoppedPhases = legacyRooms ? [] : [.. db.Classes.OrderBy(c => c.Key, StringComparer.Ordinal).SelectMany(c => SamplerView.StoppedPhases(c.Value).Select(p => $"{c.Key} {p}"))],
            Rows = rows,
            Correlation = correlation,
            Excluded = columns.ToDictionary(c => c, c => excluded.GetValueOrDefault(c)),
            ExcludedDpsFewWindows = dpsFew,
            ExcludedNoMap = noMap,
            ExcludedSingleTarget = singles
        };
    }

    private sealed record CellInfo(int Count, string Race, double RespawnSeconds);

    /// <summary>The monsters of the test map's cell with this MonsterID, their race and their average respawn (all from the captured map).</summary>
    private static CellInfo CellMonsters(GameDatabase db, string map, string cell, int monId)
    {
        var m = db.Maps.FirstOrDefault(kv => string.Equals(kv.Key, map, StringComparison.OrdinalIgnoreCase)).Value;
        if (m == null)
            return new CellInfo(0, "?", 0);
        var spawns = m.Monsters.Values.Where(s => s.MonsterID == monId && string.Equals(s.Cell, cell, StringComparison.OrdinalIgnoreCase)).ToList();
        // The sampler's rooms were fought alone: the respawns measured alone, when there are enough of them.
        var solo = spawns.Select(s => s.SoloRespawn).OfType<CapturedRespawnStats>().ToList();
        var respawns = solo.Sum(r => r.Samples) >= Data.GameDataCatalog.MinSoloRespawns ? solo : spawns.Select(s => s.Respawn).ToList();
        var samples = respawns.Sum(r => r.Samples);
        return new CellInfo(spawns.Count,
            spawns.Count == 0 ? "?" : string.Join("/", spawns.Select(s => string.IsNullOrWhiteSpace(s.Race) ? "?" : s.Race).Distinct().OrderBy(r => r, StringComparer.Ordinal)),
            samples > 0 ? respawns.Sum(r => r.TotalMs) / (double)samples / 1000.0 : 0);
    }

    private static List<T> GetOrAdd<T>(this Dictionary<string, List<T>> d, string key)
    {
        if (!d.TryGetValue(key, out var l))
            d[key] = l = new();
        return l;
    }

    public static double Median(List<double> values)
    {
        var s = values.OrderBy(v => v).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2.0;
    }

    /// <summary>Rank 1 = highest value; ties share the lowest rank of their group.</summary>
    private static Dictionary<string, int> Ranks(Dictionary<string, double> values)
    {
        var ordered = values.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < ordered.Count; i++)
            ranks[ordered[i].Key] = i > 0 && ordered[i].Value == ordered[i - 1].Value ? ranks[ordered[i - 1].Key] : i + 1;
        return ranks;
    }

    /// <summary>Spearman rank correlation (average ranks for ties); null when one side is constant.</summary>
    public static double? Spearman(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        static double[] Avg(IReadOnlyList<double> v)
        {
            var idx = Enumerable.Range(0, v.Count).OrderBy(i => v[i]).ToArray();
            var r = new double[v.Count];
            for (var i = 0; i < idx.Length;)
            {
                var j = i;
                while (j + 1 < idx.Length && v[idx[j + 1]] == v[idx[i]]) j++;
                for (var k = i; k <= j; k++) r[idx[k]] = (i + j) / 2.0 + 1;
                i = j + 1;
            }
            return r;
        }
        var a = Avg(x);
        var b = Avg(y);
        var ma = a.Average();
        var mb = b.Average();
        var cov = a.Zip(b, (p, q) => (p - ma) * (q - mb)).Sum();
        var va = a.Sum(p => (p - ma) * (p - ma));
        var vb = b.Sum(q => (q - mb) * (q - mb));
        return va > 0 && vb > 0 ? cov / Math.Sqrt(va * vb) : null;
    }

    public static string Render(Result r, string? onlyClass, string dataLabel)
    {
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# Class kills per minute (KPM) from captured data");
        sb.AppendLine();
        sb.AppendLine($"Source: {(r.LegacyRooms ? "legacy rooms, `Classes[name].BenchRooms`" : "the class sampler's phases, `Classes[name].SamplerByPhase[solo, farm-*].BenchRooms`")} of {dataLabel}; no simulation. {r.Classes} classes.");
        sb.AppendLine();
        if (r.NoSamplerData.Count > 0)
            sb.AppendLine($"No sampler data, {r.NoSamplerData.Count} classes (left out, never taken from group data): {string.Join(", ", r.NoSamplerData)}.").AppendLine();
        if (r.StoppedPhases.Count > 0)
            sb.AppendLine($"Unusable, {r.StoppedPhases.Count} phases: the character only auto attacked in the game, its skills did not run, so the value below is too low. Sample them again: {string.Join("; ", r.StoppedPhases)}.").AppendLine();
        sb.AppendLine("- KPM = fights x 60 / the fight's length: the phase's marked time without joining the room, else windows x 10 s x 180/170 (an unfinished window is never stored). DPS = window damage / (windows x 10 s). Overkill = own damage / HP of the dead monsters.");
        sb.AppendLine($"- Left out, and counted per column below: entries with fewer than {MinWindows} windows{(r.LegacyRooms ? $", and entries with overkill under {MinOverkill.ToString("0.0", ci)} (shared kills: others did the damage)" : "; the sampler fights alone, so there are no shared kills and a room without a kill counts as 0 KPM")}. With several weapons the median is shown and `n` is their number.");
        sb.AppendLine("- Monsters per column, race and respawn come from the captured map (`Maps`), not from constants.");
        if (r.LegacyRooms)
            sb.AppendLine("- The old /classhall rooms (`r4e`, `r4d`, `r4f`, `r4g`) mix weapons and did not remove boosts; the new rooms (`icestormunder`, sampler v5) have no boosts and race None.");
        sb.AppendLine("- Race bonuses: Chaos Slayer classes against the Chaos packs and Dragonslayers against the Dragonkin Testing Dummy (single-target DPS) may be inflated.");
        sb.AppendLine("- A class that stalls (pauses of 10 s or more are not in the windows) looks better than it is.");
        sb.AppendLine();
        sb.AppendLine("| Column | Respawn | Ceiling KPM (monsters x 60 / respawn) | Left out: few windows | Left out: shared kills | Spearman vs single-target DPS |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var c in r.Columns)
        {
            var ex = r.Excluded[c];
            sb.AppendLine($"| {c.Label} | {(c.RespawnSeconds > 0 ? c.RespawnSeconds.ToString("0.0", ci) + " s" : "-")} | {(c.CeilingKpm > 0 ? c.CeilingKpm.ToString("0.0", ci) : "-")} | {ex.FewWindows} | {ex.SharedKills} | {(r.Correlation.GetValueOrDefault(c) is { } rho ? rho.ToString("0.00", ci) : "-")} |");
        }
        sb.AppendLine();
        sb.AppendLine($"Single-target DPS (Testing Dummy, Dragonkin): {r.ExcludedDpsFewWindows} entries left out for few windows; {r.ExcludedNoMap} bench entries left out because their cell is not in the captured maps, {r.ExcludedSingleTarget} for being a cell of fewer than {MinPackMonsters} monsters (no column). Rows are sorted by KPM in the {(r.Columns.Any(c => c.Hp == 4000 && c.Monsters == 6) ? "6 x 4,000 HP" : "first")} column; rank 1 = best.");
        sb.AppendLine();
        sb.Append("| Class | Single-target DPS (rank) |");
        foreach (var c in r.Columns) sb.Append($" {c.Label} KPM (rank) / overkill |");
        sb.AppendLine();
        sb.AppendLine("|---|---|" + string.Concat(r.Columns.Select(_ => "---|")));
        foreach (var row in r.Rows.Where(x => onlyClass == null || string.Equals(x.Class, onlyClass, StringComparison.OrdinalIgnoreCase)))
        {
            sb.Append($"| {row.Class} | {(row.Dps is { } d ? $"{d.ToString("N0", ci)} (#{row.DpsRank}{(row.DpsWeapons > 1 ? $", n={row.DpsWeapons}" : "")})" : "-")} |");
            foreach (var c in r.Columns)
                sb.Append(row.Cells.TryGetValue(c, out var cell)
                    ? $" {cell.Kpm.ToString("0.0", ci)} (#{cell.Rank}{(cell.Weapons > 1 ? $", n={cell.Weapons}" : "")}) / {cell.Overkill.ToString("0.00", ci)}x |"
                    : " - |");
            sb.AppendLine();
        }
        sb.AppendLine();
        sb.Append("Median KPM of all classes:");
        foreach (var c in r.Columns)
        {
            var all = r.Rows.Where(x => x.Cells.ContainsKey(c)).Select(x => x.Cells[c].Kpm).ToList();
            sb.Append($" {c.Label} = {(all.Count > 0 ? Median(all).ToString("0.0", ci) : "-")};");
        }
        sb.AppendLine();
        return sb.ToString();
    }

    public static int Run(string gameDataPath, string? onlyClass, string? outPath, bool legacyRooms = false)
    {
        var db = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(gameDataPath))!;
        var md = Render(Build(db, legacyRooms), onlyClass, $"`{Path.GetFileName(Path.GetDirectoryName(gameDataPath))}/{Path.GetFileName(gameDataPath)}`");
        if (outPath != null)
        {
            File.WriteAllText(Path.GetFullPath(outPath), md);
            Console.WriteLine($"Class KPM table saved to: {Path.GetFullPath(outPath)}");
        }
        else
            Console.Write(md);
        return 0;
    }
}
