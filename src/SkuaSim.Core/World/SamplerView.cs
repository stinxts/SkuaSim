using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Storage;

namespace SkuaSim.Core.World;

/// <summary>
/// What the class sampler recorded of one class (<see cref="CapturedClassProfile.SamplerByPhase"/>, schema 11), its chosen phases merged
/// into one temporary profile. User decision 2026-12-19: solo class data is exactly this; every other captured fight may hold other players' buffs.
/// <para>
/// The merge is the Collector's own class merge on copies, so the loaded database never changes. The skill list, the passives and the
/// stats of gear the phases have none for (same key) come from the class's own profile. The phases are a part of that profile's totals:
/// use the view or the totals, never both added up.
/// </para>
/// </summary>
public sealed class SamplerView
{
    /// <summary>The single-target phase (class hall Testing Dummy).</summary>
    public const string SoloPhase = "solo";
    private const string HardPhase = "hard", FarmPrefix = "farm-";

    private SamplerView(CapturedClassProfile profile, IReadOnlyList<string> phases) => (Profile, Phases) = (profile, phases);

    public CapturedClassProfile Profile { get; }

    /// <summary>The merged phases that hold data, in ordinal order.</summary>
    public IReadOnlyList<string> Phases { get; }

    public static bool IsFarmPhase(string phase) => phase.StartsWith(FarmPrefix, StringComparison.Ordinal);

    /// <summary>The phases where the class really fights. <c>regen</c> is left out: it has steps without skills.</summary>
    public static bool IsFightPhase(string phase) => phase is SoloPhase or HardPhase || IsFarmPhase(phase);

    /// <summary>The class's sampler phases with captured skill uses, in ordinal order: a phase that was only started is no data.</summary>
    public static IReadOnlyList<KeyValuePair<string, CapturedClassProfile>> PhasesWithData(CapturedClassProfile? cls) =>
        [.. (cls?.SamplerByPhase ?? []).Where(p => p.Value != null && Uses(p.Value) > 0).OrderBy(p => p.Key, StringComparer.Ordinal)];

    /// <summary>The view of the fight phases, the one the simulated class is built from.</summary>
    public static SamplerView? OfFights(CapturedClassProfile? cls) => Of(cls, IsFightPhase);

    /// <summary>Null when the chosen phases hold fewer than <see cref="MeasuredClassDamage.MinUses"/> skill uses together.</summary>
    public static SamplerView? Of(CapturedClassProfile? cls, Func<string, bool> phases)
    {
        var chosen = PhasesWithData(cls).Where(p => phases(p.Key)).ToList();
        if (chosen.Sum(p => Uses(p.Value)) < MeasuredClassDamage.MinUses)
            return null;

        var merged = new GameDatabase();
        var view = merged.Classes[cls!.Name] = new CapturedClassProfile
        {
            Name = cls.Name, ClassCategory = cls.ClassCategory, InferredStatModel = cls.InferredStatModel,
            FirstSeenUtc = chosen.Min(p => p.Value.FirstSeenUtc), LastSeenUtc = chosen.Max(p => p.Value.LastSeenUtc)
        };
        foreach (var (_, profile) in chosen)
        {
            var copy = Copy(profile); // the merge may move the source's objects into its target
            copy.Name = cls.Name;
            var source = new GameDatabase();
            source.Classes[cls.Name] = copy;
            GameDatabaseStore.MergeInto(merged, source);
        }
        if (cls.Skills is { Count: > 0 })
            view.Skills = cls.Skills;
        if (cls.Passives is { Count: > 0 })
            view.Passives = cls.Passives;
        foreach (var (key, stats) in cls.StatsByProfile ?? [])
            view.StatsByProfile.TryAdd(key, stats);
        return new SamplerView(view, [.. chosen.Select(p => p.Key)]);
    }

    /// <summary>Results of the class's own skills and weapon procs in the per-gear buckets, the ones the damage is read from.</summary>
    public static long Results(CapturedClassProfile profile) =>
        profile.SkillCombatByProfile?.Values.Sum(b => b.ByActRef.Values.Sum(s => s.Results)) ?? 0;

    private static long Uses(CapturedClassProfile profile) => profile.SkillCombatByProfile?.Values.Sum(MeasuredClassDamage.DirectUses) ?? 0;

    private static readonly JsonSerializerSettings Json = new() { NullValueHandling = NullValueHandling.Ignore, DateTimeZoneHandling = DateTimeZoneHandling.Utc };

    private static CapturedClassProfile Copy(CapturedClassProfile profile) =>
        JsonConvert.DeserializeObject<CapturedClassProfile>(JsonConvert.SerializeObject(profile, Json), Json)!;
}

/// <summary>Where a class's simulated damage comes from, for the report: the class sampler's phases, or the mixed group data.</summary>
public sealed record ClassDataSource(bool FromSampler, string Description);
