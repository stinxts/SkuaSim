using System.Collections.Concurrent;
using System.Globalization;
using SkuaSim.Collector.Models;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Data;

/// <summary>
/// One aura a monster puts on the players who fight it, read from the collected data by <see cref="GameDataCatalog.EffectsOf"/>.
/// </summary>
public sealed record MonsterEffect
{
    /// <summary>Fewest sightings before the HP it was cast at says when it is cast.</summary>
    public const int MinHpSightings = 30;

    /// <summary>Fewest intervals between two casts before it is cast at all.</summary>
    public const int MinIntervals = 3;

    public required string Name { get; init; }
    public required int DurationMs { get; init; }

    /// <summary>From one cast to the next; 0 = too few seen, then it is not cast.</summary>
    public required int IntervalMs { get; init; }
    public long TimesSeen { get; init; }

    /// <summary>The caster's HP in percent between which it was seen, where that is clearly a limit (above 20 or below 80): every fight passes through all of them. Always 100 means it was not followed.</summary>
    public double? MinHpPercent { get; init; }
    public double? MaxHpPercent { get; init; }

    /// <summary>The stacks of its first application; every further cast adds one, up to <see cref="MaxStacks"/>.</summary>
    public int FirstStacks { get; init; } = 1;
    public int MaxStacks { get; init; } = 1;

    /// <summary>The whole measured stat change by the number of stacks, from <see cref="FirstStacks"/> on.</summary>
    public IReadOnlyList<IReadOnlyList<StatMod>> StatsByStacks { get; init; } = [];

    /// <summary>The server's <c>cat</c>, e.g. "stun".</summary>
    public string Category { get; init; } = "";

    /// <summary>The server's <c>msgOn</c>, with its "@"; "" when it had none, or changing ones.</summary>
    public string Text { get; init; } = "";

    /// <summary>What the data shows but does not explain. An effect without anything known has it as its only description.</summary>
    public IReadOnlyList<string> Unknown { get; init; } = [];

    public bool Cast => DurationMs > 0 && IntervalMs > 0;

    /// <summary>The client refuses every action while an aura of these categories is on (Game4000r9.swf, World.as <c>testAction</c>).</summary>
    public bool StopsActions => Category is "stun" or "stone" or "paralyze" or "disable";

    /// <summary>What it does is known, at least in part.</summary>
    public bool Known => StopsActions || StatsByStacks.Any(s => s.Count > 0);

    public IReadOnlyList<StatMod> StatsAt(int stacks) =>
        StatsByStacks.Count == 0 ? [] : StatsByStacks[Math.Clamp(stacks - FirstStacks, 0, StatsByStacks.Count - 1)];
}

/// <summary>
/// The effects monsters put on players, for every monster by one rule and without a name in it:
/// <list type="bullet">
/// <item>An effect is an aura that a monster was seen to put on a player (<see cref="CapturedAuraStat"/>).</item>
/// <item>What it does is the change of the own stats in the packet that brought it (<see cref="CapturedCombatWorld.Classes"/>), over all classes: a stat counts
/// when it changed often enough and by the same difference each time (attributes: by the same ratio). Everything else is listed as unknown.</item>
/// <item>The time between two casts is the measured average. It also holds the pauses between two fights, so the time the casts take on
/// the collectors' own characters replaces it where it is shorter and there is enough of it.</item>
/// </list>
/// </summary>
public sealed partial class GameDataCatalog
{
    /// <summary>Share of an aura's observations a stat has to change in, and share of those changes that agree.</summary>
    private const double LeastStatShare = 0.10, LeastAgreement = 0.90;

    /// <summary>Fewest own casts and deaths before the time of the own fights gives the interval.</summary>
    private const int MinOwnCasts = 20;

    private static readonly Dictionary<string, string> EffectStats = new(StringComparer.Ordinal)
    {
        ["$tcr"] = SpecStat.Crit, ["$scm"] = SpecStat.CritDamage, ["$tha"] = SpecStat.Haste, ["$thi"] = SpecStat.Hit, ["$tdo"] = SpecStat.Dodge,
        ["$cai"] = SpecStat.DamageIn, ["$cao"] = SpecStat.DamageOut, ["$cpo"] = SpecStat.PhysicalDamageOut, ["$cmo"] = SpecStat.MagicalDamageOut,
        ["$cmc"] = SpecStat.ManaCost, ["$chi"] = SpecStat.HealIn, ["$cho"] = SpecStat.HealOut
    };

    private static readonly Dictionary<string, string> EffectAttributes = new(StringComparer.Ordinal)
    {
        ["$STR"] = SpecStat.Strength, ["$INT"] = SpecStat.Intellect, ["$DEX"] = SpecStat.Dexterity,
        ["$END"] = SpecStat.Endurance, ["$WIS"] = SpecStat.Wisdom, ["$LCK"] = SpecStat.Luck
    };

    /// <summary>The client works these out from the attributes, so they change with them.</summary>
    private static readonly HashSet<string> FromAttributes = new(StringComparer.Ordinal) { "$ap", "$sp", "$tcr", "$scm", "$tha", "$thi", "$tdo", "$cpo", "$cpi", "$cmo", "$cmi", "$sem", "$sbm" };

    private readonly ConcurrentDictionary<CapturedMonster, IReadOnlyList<MonsterEffect>> _effects = new(ReferenceEqualityComparer.Instance);
    private readonly ConcurrentDictionary<string, EffectSteps> _effectSteps = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The effects the monster puts on players, by name; also those too rarely seen to be cast.</summary>
    public IReadOnlyList<MonsterEffect> EffectsOf(CapturedMonster monster) => _effects.GetOrAdd(monster, m => m.Auras.Values
        .Where(a => a is { CasterType: "monster", TargetType: "player" } && !string.IsNullOrWhiteSpace(a.Name))
        .OrderBy(a => a.Name, StringComparer.Ordinal)
        .Select(a => EffectOf(m, a)).ToList());

    private MonsterEffect EffectOf(CapturedMonster monster, CapturedAuraStat aura)
    {
        var detail = Captured.CombatWorld?.Auras.GetValueOrDefault(aura.Name + "@monster");
        var steps = StepsOf(aura.Name, "monster");
        var most = aura.IsStacking ? Math.Max(1, aura.MaxStacksObserved) : 1;
        // An aura that never came without a stack count starts with the lowest one seen (100 at once, for one).
        var first = 1;
        if (most > 1 && detail is { Stacks.Counts.Count: > 0 } && detail.Stacks.Total >= detail.Applied.Total &&
            detail.Stacks.Counts.Keys.Select(k => int.TryParse(k, out var n) ? n : 0).Where(n => n > 0).DefaultIfEmpty(1).Min() is var lowest && lowest <= most)
            first = lowest;

        var category = (aura.Category ?? "").Trim().ToLowerInvariant();
        var unknown = steps.Unknown.ToList();
        var stats = steps.ByStacks(first, most);
        var result = new MonsterEffect
        {
            Name = aura.Name.Trim(),
            DurationMs = Math.Max(0, aura.DurationSeconds) * 1000,
            IntervalMs = EffectIntervalMs(monster, aura, detail),
            TimesSeen = aura.TimesSeen,
            MinHpPercent = aura.TimesSeen >= MonsterEffect.MinHpSightings && aura.MinBossHpPercent is > 20 and < 100 and var low ? low : null,
            MaxHpPercent = aura.TimesSeen >= MonsterEffect.MinHpSightings && aura.MaxBossHpPercent is < 80 and var high ? high : null,
            FirstStacks = first,
            MaxStacks = most,
            StatsByStacks = stats,
            Category = category,
            Text = detail?.Texts is { Counts.Count: 1, Overflow: 0 } text ? text.Counts.Keys.First() : "",
            Unknown = unknown
        };
        if (!result.Known && unknown.Count == 0)
            unknown.Add(steps.Observed == 0 ? "what it does was never measured"
                : $"it changed no stat of the player ({steps.Observed} times seen on one), so what it does is not in the data");
        if (category.Length > 0 && !result.StopsActions)
            unknown.Add($"its kind '{category}'");
        return result;
    }

    private int EffectIntervalMs(CapturedMonster monster, CapturedAuraStat aura, Collector.Models.AuraDetail? detail)
    {
        if (aura.IntervalSamples < MonsterEffect.MinIntervals || aura.AverageIntervalMs <= 0)
            return 0;
        var interval = aura.AverageIntervalMs;
        // The time the monster needed for its attacks on the collectors' characters, divided by its casts on them: without the pauses between two
        // fights. Only where the aura's own count belongs to this monster (it is kept by name) and the fights were many.
        if (detail != null && Captured.CombatWorld?.Monsters.GetValueOrDefault(monster.Key ?? "") is { } fights && fights.AggroAtDeath.Total >= MinOwnCasts &&
            detail.Applied.Counts.Where(c => c.Key.EndsWith("|self", StringComparison.Ordinal)).Sum(c => c.Value) is >= MinOwnCasts and var casts &&
            aura.TimesSeen >= 0.9 * SeenFromMonsters(aura.Name) && AttacksOf(monster).IntervalMs is { } attack)
        {
            var attacks = fights.Hits.Where(h => !h.Key.StartsWith(MonsterCombatDetail.OtherTarget, StringComparison.Ordinal))
                .Sum(h => h.Value.Hits + h.Value.Crits + h.Value.Misses + h.Value.Dodges);
            if (attacks * attack / casts is > 0 and var own && own < interval)
                interval = own;
        }
        return Math.Max(500, (int)Math.Round(interval));
    }

    private readonly ConcurrentDictionary<string, long> _effectSightings = new(StringComparer.OrdinalIgnoreCase);

    private long SeenFromMonsters(string aura) => _effectSightings.GetOrAdd(aura, name => Captured.Monsters.Values
        .Sum(m => m.Auras.Values.Where(a => a is { CasterType: "monster", TargetType: "player" } && string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).Sum(a => a.TimesSeen)));

    // ---------------------------------------------------------------- what it does

    /// <summary>The measured stat changes of one aura: of its first application by stacks, and of each further stack.</summary>
    private sealed class EffectSteps
    {
        public long Observed { get; set; }
        public List<string> Unknown { get; } = [];
        /// <summary>Stat token → its change with the first application ("apply") and with the step to n stacks ("stack").</summary>
        public SortedDictionary<string, SortedDictionary<(string Kind, int Stacks), double>> Changes { get; } = new(StringComparer.Ordinal);

        public IReadOnlyList<IReadOnlyList<StatMod>> ByStacks(int first, int most)
        {
            if (Changes.Count == 0)
                return [];
            var all = new List<IReadOnlyList<StatMod>>();
            var total = Changes.ToDictionary(c => c.Key, _ => 0.0, StringComparer.Ordinal);
            for (var stacks = first; stacks <= most; stacks++)
            {
                foreach (var (stat, steps) in Changes)
                    total[stat] += Nearest(steps, stacks, first);
                all.Add(Changes.Keys.Where(s => Math.Abs(total[s]) > 1e-9)
                    .Select(s => new StatMod { Stat = s, Amount = new() { Value = Math.Round(total[s], 4), Unit = "%", Source = SpecSource.Packet } }).ToList());
            }
            return all;
        }

        /// <summary>
        /// The change with the step to <paramref name="stacks"/>: measured, else that of the nearest number of stacks. A new aura seen with more stacks than the
        /// first one changed the stats by one step too (Melting: +0.25 each from 2 to 16). An aura that starts with many (100): one more is one of them.
        /// </summary>
        private static double Nearest(SortedDictionary<(string Kind, int Stacks), double> steps, int stacks, int first)
        {
            var kind = stacks == first ? "apply" : "stack";
            var step = steps.OrderBy(s => s.Key.Kind == kind ? 0 : 1).ThenBy(s => Math.Abs(s.Key.Stacks - stacks)).ThenBy(s => s.Key.Stacks).First();
            return step.Key == ("apply", first) && kind == "stack" ? step.Value / Math.Max(1, first) : step.Value;
        }
    }

    /// <summary><paramref name="caster"/>: who put it on the player, as the collector names it ("self", "ally", "monster").</summary>
    private EffectSteps StepsOf(string aura, string caster) => _effectSteps.GetOrAdd($"{aura}@{caster}", ReadSteps);

    private EffectSteps ReadSteps(string aura)
    {
        var result = new EffectSteps();
        var rows = new SortedDictionary<(string Kind, int Stacks), AuraStatChange>();
        foreach (var world in (Captured.CombatWorld?.Classes ?? []).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => c.Value))
            foreach (var (key, change) in world.StatChanges)
            {
                var parts = key.Split('|');
                if (parts.Length != 3 || !string.Equals(parts[0], aura, StringComparison.OrdinalIgnoreCase) || parts[1] is not ("apply" or "stack") ||
                    !int.TryParse(parts[2], out var stacks))
                    continue;
                if (!rows.TryGetValue((parts[1], stacks), out var row))
                    rows[(parts[1], stacks)] = row = new();
                row.Merge(change);
            }
        result.Observed = rows.Values.Sum(r => r.Observed);
        if (result.Observed == 0)
            return result;

        var changed = rows.Values.SelectMany(r => r.Stats).GroupBy(s => s.Key, StringComparer.Ordinal)
            .Where(g => g.Sum(s => s.Value.Total) >= LeastStatShare * result.Observed).Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
        var attributes = changed.Any(EffectAttributes.ContainsKey);
        foreach (var stat in changed)
        {
            if (attributes && FromAttributes.Contains(stat))
                continue;
            var ratio = EffectAttributes.ContainsKey(stat);
            if (!ratio && !EffectStats.ContainsKey(stat))
            {
                result.Unknown.Add(stat switch
                {
                    "$cpi" => "how much more physical damage the player takes ($cpi): which attacks are physical is not known",
                    "$cmi" => "how much more magical damage the player takes ($cmi): which attacks are magical is not known",
                    _ => $"its change of {stat}"
                });
                continue;
            }
            var steps = new SortedDictionary<(string, int), double>();
            foreach (var (at, row) in rows)
            {
                var seen = row.Stats.GetValueOrDefault(stat);
                if (seen is { Counts.Count: > 0 } && seen.Total >= LeastStatShare * row.Observed)
                {
                    if (Agreed(seen, ratio) is { } value)
                        steps[at] = value;
                }
                else if (row.Observed >= 10)
                    steps[at] = 0;
            }
            if (steps.Values.Any(v => v != 0))
                result.Changes[ratio ? EffectAttributes[stat] : EffectStats[stat]] = steps;
            else
                result.Unknown.Add($"its change of {stat}: it was different each time");
        }
        return result;
    }

    /// <summary>The one change (percent points, or the percent of an attribute) that explains the "before>after" pairs; null when they do not agree.</summary>
    private static double? Agreed(Tally pairs, bool ratio)
    {
        var values = new List<(double Before, double After, long Count)>();
        foreach (var (key, count) in pairs.Counts)
            if (key.Split('>') is [var a, var b] && double.TryParse(a, CultureInfo.InvariantCulture, out var before) && double.TryParse(b, CultureInfo.InvariantCulture, out var after) &&
                (!ratio || before > 0))
                values.Add((before, after, count));
        var total = values.Sum(v => v.Count);
        if (total == 0)
            return null;
        (double Value, long Count) best = default;
        foreach (var candidate in values.Select(v => Math.Round(ratio ? v.After / v.Before - 1 : v.After - v.Before, ratio ? 2 : 4)).Distinct().Order())
        {
            // The server rounds the stats to 4 decimals and the attributes to whole numbers.
            var fits = values.Where(v => Math.Abs(ratio ? v.Before * (1 + candidate) - v.After : v.After - v.Before - candidate) <= (ratio ? 1 : 0.0025)).Sum(v => v.Count);
            if (fits > best.Count)
                best = (candidate, fits);
        }
        return best.Count >= LeastAgreement * total ? Math.Round(best.Value * 100, 2) : null;
    }
}
