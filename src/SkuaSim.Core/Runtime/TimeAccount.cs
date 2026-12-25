namespace SkuaSim.Core.Runtime;

/// <summary>What virtual time was spent on. Every ms of the main thread gets exactly one, the first that applies.</summary>
public enum TimeUse
{
    /// <summary>The character is dead and waits for its respawn.</summary>
    Dead,
    /// <summary>A join runs, a map loads or the character is logged out.</summary>
    ChangingMap,
    /// <summary>A living monster is being attacked.</summary>
    Fighting,
    /// <summary>The script wants monsters and none of them lives.</summary>
    Respawn,
    /// <summary>A Skua API call waits.</summary>
    SkuaWait,
    /// <summary>The script sleeps.</summary>
    ScriptSleep,
    /// <summary>The script polls without a sleep or waits for its own background task.</summary>
    Other
}

/// <summary>To whom a stretch of time belongs. <see cref="Call"/> is the waiting API call; <see cref="Quest"/> the quest IDs, joined by '+'.</summary>
internal readonly record struct TimeOwner(TimeUse Use, string? Call, string Map, string? Monster, string? Item, string? Quest);

/// <summary>One line of the time tables: the time of one map, monster, item, quest or API call, split by use.</summary>
public sealed record TimeRow(string Name, long Ms, IReadOnlyDictionary<TimeUse, long> ByUse);

/// <summary>
/// Where the virtual time of a run went. Each table holds the whole run once: its rows add up to <see cref="TotalMs"/>, time without an
/// owner under <see cref="Nothing"/>. <see cref="SkuaWaits"/> splits only <see cref="TimeUse.SkuaWait"/>.
/// </summary>
public sealed class TimeReport
{
    public const string Nothing = "(none)";

    public long TotalMs { get; init; }
    public IReadOnlyDictionary<TimeUse, long> Uses { get; init; } = new Dictionary<TimeUse, long>();
    public IReadOnlyList<TimeRow> SkuaWaits { get; init; } = [];
    public IReadOnlyList<TimeRow> Maps { get; init; } = [];
    public IReadOnlyList<TimeRow> Monsters { get; init; } = [];
    public IReadOnlyList<TimeRow> Items { get; init; } = [];
    public IReadOnlyList<TimeRow> Quests { get; init; } = [];

    public static string Label(TimeUse use) => use switch
    {
        TimeUse.Dead => "Dead, waiting for the respawn",
        TimeUse.ChangingMap => "Changing map",
        TimeUse.Fighting => "Fighting",
        TimeUse.Respawn => "Waiting for a monster to respawn",
        TimeUse.SkuaWait => "Skua's own waits",
        TimeUse.ScriptSleep => "The script's own sleeps",
        _ => "Other (polling without a sleep, waiting for a background task)"
    };
}

/// <summary>Sums of virtual ms per owner. Counters only.</summary>
internal sealed class TimeAccount
{
    private static readonly TimeUse[] AllUses = Enum.GetValues<TimeUse>();

    private readonly long[] _uses = new long[AllUses.Length];
    private readonly Dictionary<string, long[]> _waits = new(StringComparer.Ordinal), _maps = new(StringComparer.OrdinalIgnoreCase),
        _monsters = new(StringComparer.OrdinalIgnoreCase), _items = new(StringComparer.OrdinalIgnoreCase), _quests = new(StringComparer.Ordinal);

    public void Add(in TimeOwner owner, long ms)
    {
        var use = (int)owner.Use;
        _uses[use] += ms;
        if (owner.Use == TimeUse.SkuaWait)
            Add(_waits, owner.Call, use, ms);
        Add(_maps, owner.Map, use, ms);
        Add(_monsters, owner.Monster, use, ms);
        Add(_items, owner.Item, use, ms);
        Add(_quests, owner.Quest, use, ms);
    }

    private static void Add(Dictionary<string, long[]> table, string? name, int use, long ms)
    {
        name = string.IsNullOrEmpty(name) ? TimeReport.Nothing : name;
        if (!table.TryGetValue(name, out var row))
            table[name] = row = new long[AllUses.Length];
        row[use] += ms;
    }

    public TimeReport Report(Func<string, string> questLabel) => new()
    {
        TotalMs = _uses.Sum(),
        Uses = Split(_uses),
        SkuaWaits = Rows(_waits, n => n),
        Maps = Rows(_maps, n => n),
        Monsters = Rows(_monsters, n => n),
        Items = Rows(_items, n => n),
        Quests = Rows(_quests, n => n == TimeReport.Nothing ? n : questLabel(n))
    };

    private static Dictionary<TimeUse, long> Split(long[] row) => AllUses.Where(u => row[(int)u] > 0).ToDictionary(u => u, u => row[(int)u]);

    private static List<TimeRow> Rows(Dictionary<string, long[]> table, Func<string, string> label) =>
        [.. table.Select(kv => (kv.Key, Ms: kv.Value.Sum(), kv.Value)).OrderByDescending(r => r.Ms).ThenBy(r => r.Key, StringComparer.Ordinal)
            .Select(r => new TimeRow(label(r.Key), r.Ms, Split(r.Value)))];
}
