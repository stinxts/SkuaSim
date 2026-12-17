using Newtonsoft.Json;

namespace SkuaSim.Collector.Models;

/// <summary>
/// Cells of <see cref="CapturedBenchSkill.ByOrder"/> and <see cref="CapturedBenchDot.ByOrder"/>: the key is the first number of
/// the cell (1, 2, 3, 4-5, 6-8, 9+). <see cref="Unknown"/> holds what cannot be placed: a monster that lost more HP than this
/// player took from it (hit by others, or before the Collector saw it), or one whose maximum HP is not known.
/// </summary>
public static class BenchOrder
{
    public const int Unknown = 0;

    public static int Cell(long order) => order switch
    {
        <= 0 => Unknown,
        <= 3 => (int)order,
        <= 5 => 4,
        <= 8 => 6,
        _ => 9
    };

    /// <summary>The cell of <paramref name="key"/>, made when missing; a key from a damaged file goes to its cell.</summary>
    public static T At<T>(SortedDictionary<int, T> cells, int key) where T : class, new()
    {
        key = Cell(key);
        if (!cells.TryGetValue(key, out var cell) || cell == null)
            cells[key] = cell = new T();
        return cell;
    }
}

/// <summary>Own direct results of one skill in one order cell.</summary>
public sealed class CapturedBenchHitCell
{
    public long Hits { get; set; }
    public long HitDamageSum { get; set; }
    public long Crits { get; set; }
    public long CritDamageSum { get; set; }
    public long Misses { get; set; }
    public long Dodges { get; set; }

    [JsonIgnore]
    public long Results => Hits + Crits + Misses + Dodges;

    public void Record(string type, long damage)
    {
        switch (type)
        {
            case "hit":
                Hits++;
                HitDamageSum += damage;
                break;
            case "crit":
                Crits++;
                CritDamageSum += damage;
                break;
            case "miss" or "m":
                Misses++;
                break;
            default:
                Dodges++;
                break;
        }
    }

    public void Add(CapturedBenchHitCell o)
    {
        Hits += o.Hits;
        HitDamageSum += o.HitDamageSum;
        Crits += o.Crits;
        CritDamageSum += o.CritDamageSum;
        Misses += o.Misses;
        Dodges += o.Dodges;
    }
}

/// <summary>
/// One <c>actRef</c> in one bench room (1.15.0). A use is counted in the room of the first monster it reached; a use that
/// reached no monster (a buff on self) is in no room. Written on one line, zeros left out.
/// </summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class CapturedBenchSkill
{
    /// <summary>Uses with a result on a monster.</summary>
    public long Uses { get; set; }

    /// <summary>
    /// Results by the order of the own landed hits on that life of the monster (from its spawn to its death): the third
    /// landed hit is in cell 3. A miss or dodge is in the cell the hit would have had and does not count on. A weapon proc
    /// ("p&lt;id&gt;") is in the cell of the hit before it and does not count on either. See <see cref="BenchOrder"/>; the sum
    /// over the cells is every result of the skill in the room.
    /// </summary>
    public SortedDictionary<int, CapturedBenchHitCell> ByOrder { get; set; } = new();

    /// <summary>Uses by the number of different monsters reached, as <see cref="CapturedSkillUseStats.ByTargetCount"/>.</summary>
    public SortedDictionary<int, CapturedTargetCountCell> ByTargetCount { get; set; } = new();

    /// <summary>
    /// Time between two uses in this room: the splits and bins of <see cref="CapturedSkillUseStats.IntervalHistograms"/>, with
    /// one difference: the target also counts as changed when it died in between (the same MonMapID is a new life then).
    /// </summary>
    public Dictionary<string, SortedDictionary<int, long>> Intervals { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Time from the death of this skill's last target to the skill's next use in this room (same bins).</summary>
    public SortedDictionary<int, long> KillToNextUse { get; set; } = new();

    public long HistogramOverflow { get; set; }

    /// <summary>Uses plus results: what <see cref="CapturedBenchRoom.ByActRefDropped"/> counts when the skill finds no place.</summary>
    [JsonIgnore]
    public long Events => Uses + (ByOrder?.Values.Sum(c => c?.Results ?? 0) ?? 0);

    /// <summary>All order cells together.</summary>
    public CapturedBenchHitCell Total()
    {
        var total = new CapturedBenchHitCell();
        foreach (var cell in ByOrder.Values)
            total.Add(cell);
        return total;
    }

    public CapturedTargetCountCell TargetCountCell(int targets)
    {
        var key = Math.Clamp(targets, 1, CapturedSkillUseStats.MaxTargetCount);
        if (!ByTargetCount.TryGetValue(key, out var cell))
            ByTargetCount[key] = cell = new CapturedTargetCountCell();
        return cell;
    }

    public void RecordInterval(string split, long ms, long count = 1)
    {
        if (!Intervals.TryGetValue(split, out var histogram))
        {
            if (!CapturedSkillUseStats.IntervalSplits.All.Contains(split))
            {
                HistogramOverflow += count;
                return;
            }
            Intervals[split] = histogram = new SortedDictionary<int, long>();
        }
        AddTo(histogram, ms, count);
    }

    public void RecordKillToNextUse(long ms, long count = 1) => AddTo(KillToNextUse, ms, count);

    private void AddTo(SortedDictionary<int, long> histogram, long ms, long count)
    {
        if (ms < 0 || ms > CapturedSkillUseStats.IdleGapMs)
            return;
        var overflow = HistogramOverflow;
        BoundedCounts.Add(histogram, CapturedSkillUseStats.IntervalBin(ms), count, CapturedSkillUseStats.MaxIntervalBins, ref overflow);
        HistogramOverflow = overflow;
    }

    public void Add(CapturedBenchSkill o)
    {
        Uses += o.Uses;
        HistogramOverflow += o.HistogramOverflow;
        foreach (var (key, cell) in o.ByOrder ?? new())
        {
            if (cell != null)
                BenchOrder.At(ByOrder, key).Add(cell);
        }
        foreach (var (targets, cell) in o.ByTargetCount ?? new())
        {
            if (cell != null)
                TargetCountCell(targets).Add(cell);
        }
        foreach (var (split, histogram) in o.Intervals ?? new())
        {
            foreach (var (bin, count) in histogram ?? new())
                RecordInterval(split, bin, count);
        }
        foreach (var (bin, count) in o.KillToNextUse ?? new())
            RecordKillToNextUse(bin, count);
    }
}

public sealed class CapturedBenchTickCell
{
    public long Ticks { get; set; }
    public long DamageSum { get; set; }
}

/// <summary>
/// Own DoT ticks in one bench room (1.15.0) under one attribution key, as <see cref="CapturedSkillCombat.DotTicksByAura"/> (a
/// tick names no aura). Written on one line, zeros left out.
/// </summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class CapturedBenchDot
{
    /// <summary>
    /// Ticks by their order since the aura came onto that monster (a refresh while it is still there does not start again).
    /// Under <see cref="DotAttribution.Ambiguous"/> and <see cref="DotAttribution.NoAura"/> no aura can be timed: there it is
    /// the order of all own DoT ticks on that life of the monster. See <see cref="BenchOrder"/>.
    /// </summary>
    public SortedDictionary<int, CapturedBenchTickCell> ByOrder { get; set; } = new();

    [JsonIgnore]
    public long Ticks => ByOrder?.Values.Sum(c => c?.Ticks ?? 0) ?? 0;

    public void Record(int cellKey, long ticks, long damage)
    {
        var cell = BenchOrder.At(ByOrder, cellKey);
        cell.Ticks += ticks;
        cell.DamageSum += damage;
    }

    public void Add(CapturedBenchDot o)
    {
        foreach (var (key, cell) in o.ByOrder ?? new())
        {
            if (cell != null)
                Record(key, cell.Ticks, cell.DamageSum);
        }
    }
}
