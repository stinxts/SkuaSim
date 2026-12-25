using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.Experiments;

/// <summary>How one combination stands against another, on the seeds both ran.</summary>
public enum Standing { Same, NotDecided, Better, Worse }

/// <summary>One combination and its runs.</summary>
public sealed class ExperimentRow
{
    public required ExperimentCombination Combination { get; init; }
    /// <summary>In the order of the experiment's seeds.</summary>
    public List<ExperimentRun> Runs { get; } = new();
    /// <summary>Left out after the first few seeds: clearly worse than the best.</summary>
    public bool Dropped { get; set; }
    public Standing AgainstBest { get; set; }

    public double SuccessRate => Runs.Count == 0 ? 0 : (double)Runs.Count(r => r.Success) / Runs.Count;
    public IReadOnlyList<double> SuccessMinutes => Runs.Where(r => r.Success).Select(r => r.Minutes).Order().ToList();

    /// <summary>The typical (middle) value of a goal; the mean for success. Null when no run has one.</summary>
    public double? Typical(int goal, ExperimentGoal what)
    {
        var values = Runs.Select(r => r.Goals[goal]).OfType<double>().Order().ToList();
        return values.Count == 0 ? null : what.IsSuccess ? values.Average() : Middle(values);
    }

    public static double Middle(IReadOnlyList<double> sorted) =>
        sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;
}

/// <summary>The finished experiment.</summary>
public sealed class ExperimentResult
{
    public required ExperimentFile File { get; init; }
    /// <summary>Every combination tested, best first.</summary>
    public required IReadOnlyList<ExperimentRow> Rows { get; init; }
    public required string Mode { get; init; }
    public int Runs => Rows.Sum(r => r.Runs.Count);
}

/// <summary>
/// Runs an experiment. <c>all</c> makes every combination with every seed. <c>step</c> starts at the first value of every part and changes one
/// part at a time from the best so far: a value that is clearly worse after a few seeds is dropped, the others get every seed, and it goes round
/// the parts until nothing gets better; the best ones that are close to each other then get twice the seeds. Which run is made next depends only
/// on finished groups of runs, so the result is the same with any number of jobs.
/// </summary>
public sealed class Experiment(ExperimentFile file, ExperimentRunner runner)
{
    /// <summary>Up to here every combination is run when the file names no mode.</summary>
    public const int SmallCombinations = 24;
    /// <summary>Above this <c>all</c> has to be confirmed.</summary>
    public const int MaxCombinations = 100;
    private const int FewSeeds = 3;
    private const int MaxRounds = 4;
    private const int Contenders = 3;

    private readonly Dictionary<long, ExperimentRow> _rows = new();

    public static string ModeOf(ExperimentFile file) => file.Mode ?? (file.Combinations <= SmallCombinations ? "all" : "step");

    /// <param name="confirmed">Runs <c>all</c> above <see cref="MaxCombinations"/> too.</param>
    public ExperimentResult Run(bool confirmed = false)
    {
        var mode = ModeOf(file);
        if (mode == "all")
        {
            if (file.Combinations > MaxCombinations && !confirmed)
                throw new InvalidDataException($"{file.Combinations:N0} combinations with {file.Seeds.Count} seeds are {file.Combinations * file.Seeds.Count:N0} runs. Use \"mode\": \"step\", or confirm with --confirm-all.");
            Ensure(Enumerable.Range(1, (int)file.Combinations).Select(n => file.ChoiceOf(n)), file.Seeds.Count);
        }
        else
            Step();

        var ranked = _rows.Values.OrderByDescending(r => r.Runs.Count > file.Seeds.Count).ThenBy(r => r.Dropped).ThenBy(r => r, Comparer<ExperimentRow>.Create(Compare)).ToList();
        foreach (var row in ranked)
            row.AgainstBest = Stand(row, ranked[0]);
        return new ExperimentResult { File = file, Rows = ranked, Mode = mode };
    }

    // ---------------------------------------------------------------- one part at a time

    private void Step()
    {
        var all = file.Seeds.Count;
        var few = Math.Min(all, Math.Max(FewSeeds, (all + 2) / 3));
        var best = new int[file.Parts.Count];
        Ensure([best], all);
        for (var round = 0; round < MaxRounds; round++)
        {
            var moved = false;
            for (var part = 0; part < file.Parts.Count; part++)
            {
                var choices = Enumerable.Range(0, file.Parts[part].Values.Count).Select(v => With(best, part, v)).ToList();
                Ensure(choices, few);
                var rows = choices.Select(Row).ToList();
                // Against the best of these few seeds; Stand asks for more when there are few.
                var leader = rows.Order(Comparer<ExperimentRow>.Create((a, b) => Compare(a, b, few))).First();
                foreach (var row in rows.Where(r => r.Runs.Count < all))
                    row.Dropped = Stand(row, leader, few) == Standing.Worse;
                Ensure(choices.Where(c => !Row(c).Dropped), all);
                var top = rows.Where(r => !r.Dropped).Order(Comparer<ExperimentRow>.Create(Compare)).First().Combination.Choice;
                moved |= !top.SequenceEqual(best);
                best = top;
            }
            if (!moved || file.Parts.Count < 2)
                break;
        }

        if (file.SeedsAreListed)
            return;
        var close = _rows.Values.Where(r => !r.Dropped).Order(Comparer<ExperimentRow>.Create(Compare)).Take(Contenders).ToList();
        close = close.Where(r => r == close[0] || Stand(r, close[0]) == Standing.NotDecided).ToList();
        if (close.Count > 1)
            Ensure(close.Select(r => r.Combination.Choice), all * 2);
    }

    private static int[] With(int[] choice, int part, int value)
    {
        var changed = (int[])choice.Clone();
        changed[part] = value;
        return changed;
    }

    private ExperimentRow Row(int[] choice)
    {
        var combination = file.Combination(choice);
        if (!_rows.TryGetValue(combination.Number, out var row))
            _rows[combination.Number] = row = new ExperimentRow { Combination = combination };
        return row;
    }

    /// <summary>Makes the runs still missing until each of these combinations has the first <paramref name="count"/> seeds.</summary>
    private void Ensure(IEnumerable<int[]> choices, int count)
    {
        var seeds = count <= file.Seeds.Count ? file.Seeds : ExperimentFile.SeedsFrom(file.Seeds[0], count);
        var rows = choices.Select(Row).Distinct().ToList();
        // All combinations with the first seed, then all with the next: an experiment that is stopped has something of each.
        var missing = rows.SelectMany(r => Enumerable.Range(0, count).Where(i => i >= r.Runs.Count).Select(i => (Row: r, Index: i)))
            .OrderBy(m => m.Index).ThenBy(m => m.Row.Combination.Number).ToList();
        var made = runner.Run(missing.Select(m => new ExperimentRunner.Request(m.Row.Combination, seeds[m.Index], file.ScenarioPath)).ToList(), file.Goals);
        for (var i = 0; i < missing.Count; i++)
            missing[i].Row.Runs.Add(made[i].Run);
    }

    // ---------------------------------------------------------------- better or worse

    /// <summary>The order of the table: the goals one after the other, by their typical value.</summary>
    private int Compare(ExperimentRow a, ExperimentRow b) => Compare(a, b, int.MaxValue);

    private int Compare(ExperimentRow a, ExperimentRow b, int seeds)
    {
        var (first, second) = seeds == int.MaxValue ? (a, b) : (Cut(a, seeds), Cut(b, seeds));
        for (var g = 0; g < file.Goals.Count; g++)
        {
            var (x, y) = (first.Typical(g, file.Goals[g]), second.Typical(g, file.Goals[g]));
            if (x == y)
                continue;
            if (x == null || y == null)
                return x == null ? 1 : -1;
            return file.Goals[g].HighIsBetter ? y.Value.CompareTo(x.Value) : x.Value.CompareTo(y.Value);
        }
        return a.Combination.Number.CompareTo(b.Combination.Number);
    }

    private static ExperimentRow Cut(ExperimentRow row, int seeds)
    {
        var cut = new ExperimentRow { Combination = row.Combination };
        cut.Runs.AddRange(row.Runs.Take(seeds));
        return cut;
    }

    /// <summary>
    /// The first goal in which the two differ decides, on the seeds both ran: a paired t-test at 95 %. Few seeds need a difference well above its
    /// own spread from seed to seed, many seeds show a small one too; one seed alone decides nothing.
    /// </summary>
    private Standing Stand(ExperimentRow row, ExperimentRow other, int seeds = int.MaxValue)
    {
        if (row == other)
            return Standing.Same;
        var pairs = Math.Min(Math.Min(row.Runs.Count, other.Runs.Count), seeds);
        for (var g = 0; g < file.Goals.Count; g++)
        {
            var differences = new List<double>();
            var oneSided = false;
            for (var i = 0; i < pairs; i++)
            {
                var (x, y) = (row.Runs[i].Goals[g], other.Runs[i].Goals[g]);
                if (x is { } a && y is { } b)
                    differences.Add(file.Goals[g].HighIsBetter ? a - b : b - a);
                else
                    oneSided |= x != y;
            }
            if (differences.All(d => d == 0) && !oneSided)
                continue;
            if (differences.Count < 2)
                return Standing.NotDecided;
            var mean = differences.Average();
            var spread = Math.Sqrt(differences.Sum(d => (d - mean) * (d - mean)) / (differences.Count - 1));
            return Math.Abs(mean) <= T95(differences.Count - 1) * spread / Math.Sqrt(differences.Count) ? Standing.NotDecided : mean > 0 ? Standing.Better : Standing.Worse;
        }
        return Standing.Same;
    }

    private static readonly double[] T95Table =
    [
        12.706, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.160, 2.145, 2.131,
        2.120, 2.110, 2.101, 2.093, 2.086, 2.080, 2.074, 2.069, 2.064, 2.060, 2.056, 2.052, 2.048, 2.045, 2.042
    ];

    /// <summary>Student's t, two-sided 95 %; above 30 degrees of freedom the value of 30, a little on the careful side.</summary>
    private static double T95(int degrees) => T95Table[Math.Min(degrees, T95Table.Length) - 1];
}
