using System.Globalization;
using System.Text;
using SkuaSim.Core.Data;

namespace SkuaSim.Core.Runtime;

/// <summary>What a part of a result rests on; <see cref="Cause"/> says what is missing when it is not measured.</summary>
public readonly record struct Basis(Knowledge State, string Cause)
{
    public static readonly Basis Measured = new(Knowledge.Known, "");

    public static Basis Of(string subject, Evidence evidence) => evidence.State == Knowledge.Known ? Measured : new(evidence.State, $"{subject}: {evidence.Note}");
}

/// <summary>The lines of the confidence table.</summary>
public enum ConfidencePart { Time, Kills, Drops, DamageDealt, DamageTaken, Given, TurnIns }

/// <summary>Counters of a run: how much of each part rests on what. It only adds up; nothing in the run reads it.</summary>
public sealed class ConfidenceLedger
{
    private readonly Dictionary<(ConfidencePart Part, Basis Basis), long> _amounts = new();
    private readonly Dictionary<(string Bases, string? Item), (Basis[] Bases, long Ms)> _time = new();
    private readonly Dictionary<string, (Basis Basis, MonsterPlace From)> _rates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new(); // a script task that lost its turn may still count while the report is made

    public void Add(ConfidencePart part, Basis basis, long amount)
    {
        if (amount <= 0)
            return;
        lock (_gate)
            _amounts[(part, basis)] = _amounts.GetValueOrDefault((part, basis)) + amount;
    }

    /// <summary>A monster could have dropped this item: the time the script farms it rests on that chance, the least known one of several.</summary>
    public void Rate(string item, Basis basis, MonsterPlace from)
    {
        lock (_gate)
            if (!_rates.TryGetValue(item, out var known) || known.Basis.State < basis.State)
                _rates[item] = (basis, from);
    }

    /// <summary>Time passed on something that rests on <paramref name="bases"/>, while the script farmed <paramref name="item"/>.</summary>
    public void AddTime(Basis[] bases, string? item, long ms)
    {
        var key = (string.Join('\n', bases.Select(b => b.Cause)), item);
        lock (_gate)
            _time[key] = (bases, _time.GetValueOrDefault(key).Ms + ms);
    }

    /// <param name="died">The character died: then the damage it took had a part in the result.</param>
    public ConfidenceReport Report(bool died)
    {
        lock (_gate)
            return MakeReport(died);
    }

    private ConfidenceReport MakeReport(bool died)
    {
        var causes = new Dictionary<Basis, long[]>();
        var rows = new Dictionary<ConfidencePart, long[]>();
        void Book(ConfidencePart part, Knowledge state, long amount) => (rows.TryGetValue(part, out var row) ? row : rows[part] = new long[3])[(int)state] += amount;
        void Blame(ConfidencePart part, Basis basis, long amount)
        {
            if (basis.State != Knowledge.Known)
                (causes.TryGetValue(basis, out var row) ? row : causes[basis] = new long[Enum.GetValues<ConfidencePart>().Length])[(int)part] += amount;
        }

        foreach (var ((_, item), (bases, ms)) in _time)
        {
            var all = item != null && _rates.TryGetValue(item, out var rate) ? [.. bases, rate.Basis] : bases;
            Book(ConfidencePart.Time, all.Length == 0 ? Knowledge.Known : all.Max(b => b.State), ms);
            foreach (var basis in all.Distinct())
                Blame(ConfidencePart.Time, basis, ms);
        }
        foreach (var ((part, basis), amount) in _amounts)
        {
            Book(part, basis.State, amount);
            Blame(part, basis, amount);
        }

        var table = rows.OrderBy(r => r.Key).Where(r => r.Value.Sum() > 0).Select(r => new ConfidenceRow(r.Key, r.Value.Sum(), r.Value[0], r.Value[1], r.Value[2])).ToList();
        var totals = table.ToDictionary(r => r.Part, r => r.Total);
        return new ConfidenceReport
        {
            Rows = table,
            Died = died,
            Farmed = [.. _time.Keys.Where(k => k.Item != null && _rates.ContainsKey(k.Item)).Select(k => k.Item!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Select(i => new FarmedItem(i, _rates[i].From))],
            Causes = [.. causes.Select(c => new ConfidenceCause(c.Key.State, c.Key.Cause,
                    Enum.GetValues<ConfidencePart>().Where(p => c.Value[(int)p] > 0).ToDictionary(p => p, p => (double)c.Value[(int)p] / totals[p])))
                .OrderByDescending(c => c.Shares.GetValueOrDefault(ConfidencePart.Time)).ThenByDescending(c => c.Shares.Values.Max()).ThenBy(c => c.State == Knowledge.Missing ? 0 : 1).ThenBy(c => c.Cause, StringComparer.Ordinal)]
        };
    }
}

/// <summary>One line: the amounts (ms, kills, items, damage, turn-ins) that rest on measured, weakly measured and invented data. They add up to <see cref="Total"/>.</summary>
public sealed record ConfidenceRow(ConfidencePart Part, long Total, long Measured, long Weak, long Invented);

/// <summary>One thing that is not or hardly known, and the share of each part that rests on it. Several can hold for the same time.</summary>
public sealed record ConfidenceCause(Knowledge State, string Cause, IReadOnlyDictionary<ConfidencePart, double> Shares);

/// <summary>A monster on a map, as a run met it.</summary>
public sealed record MonsterPlace(string Map, string Monster);

/// <summary>An item the script farmed, and the monster whose drop rate for it is known worst.</summary>
public sealed record FarmedItem(string Item, MonsterPlace From);

/// <summary>What the result of a run rests on.</summary>
public sealed class ConfidenceReport
{
    // SkuaSim's own convention, not a measured limit: a reader has to know at a glance whether to look at the causes.
    private const double HighMeasured = 0.9, LowInvented = 0.25;
    private const int TopCauses = 10;

    public IReadOnlyList<ConfidenceRow> Rows { get; init; } = [];
    public IReadOnlyList<ConfidenceCause> Causes { get; init; } = [];
    public IReadOnlyList<FarmedItem> Farmed { get; init; } = [];

    /// <summary>The character died, so the damage it took counts for the word; damage it survived changed little.</summary>
    public bool Died { get; init; }

    public const string High = "high", Medium = "medium", Low = "low", None = "none";

    public string Word
    {
        get
        {
            var counted = Rows.Where(r => Died || r.Part != ConfidencePart.DamageTaken).ToList();
            return counted.Count == 0 ? None : counted.Any(r => r.Invented > LowInvented * r.Total) ? Low : counted.All(r => r.Measured >= HighMeasured * r.Total) ? High : Medium;
        }
    }

    public static readonly string Rule =
        $"high = at least {Percent(HighMeasured)} measured in every line, low = more than {Percent(LowInvented)} invented in any line, medium = everything else; the damage taken counts only when the character died";

    /// <summary>The words from the least to the most sure, to compare or sort.</summary>
    public static int Order(string word) => word switch { None => 0, Low => 1, Medium => 2, _ => 3 };

    public static string Label(ConfidencePart part) => part switch
    {
        ConfidencePart.Time => "Virtual time",
        ConfidencePart.Kills => "Kills",
        ConfidencePart.Drops => "Drops taken",
        ConfidencePart.DamageDealt => "Damage dealt",
        ConfidencePart.DamageTaken => "Damage taken",
        ConfidencePart.Given => "Items from shops and the map",
        _ => "Quest turn-ins"
    };

    public static string Label(Knowledge state) => state switch { Knowledge.Known => "measured", Knowledge.Weak => "weak", _ => "invented" };

    internal void Append(StringBuilder sb)
    {
        if (Rows.Count == 0)
            return;
        sb.AppendLine("## What this result rests on");
        sb.AppendLine($"Confidence: **{Word}** (the rule is at the top).");
        sb.AppendLine();
        sb.AppendLine("| Part | Measured or given | Weakly measured | Invented |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var r in Rows)
            sb.AppendLine($"| {Label(r.Part)} | {Percent((double)r.Measured / r.Total)} | {Percent((double)r.Weak / r.Total)} | {Percent((double)r.Invented / r.Total)} |");
        sb.AppendLine();
        sb.AppendLine($"Measured counts what the collectors, Skua's files and the scenario give; {DataEvidence.Limits}. " +
                      "Time counts as its least known part: the monster fought or waited for, the class, and the drop rate of the item being farmed.");
        sb.AppendLine();
        if (Causes.Count == 0)
            return;
        sb.AppendLine("| What is not or hardly known | Data | Part of the result that rests on it |");
        sb.AppendLine("|---|---|---|");
        foreach (var c in Causes.Take(TopCauses))
            sb.AppendLine($"| {c.Cause.Replace("|", "\\|")} | {Label(c.State)} | {string.Join(", ", c.Shares.OrderBy(s => s.Key).Select(s => $"{Label(s.Key).ToLowerInvariant()} {Percent(s.Value)}"))} |");
        if (Causes.Count > TopCauses)
            sb.AppendLine($"| {Causes.Count - TopCauses} more are in the JSON report | | |");
        sb.AppendLine();
    }

    private static string Percent(double share) => (100 * share).ToString(share is > 0 and < 0.001 or > 0.999 and < 1 ? "0.00" : "0.#", CultureInfo.InvariantCulture) + " %";
}
