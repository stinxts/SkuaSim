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
    public const string HardPhase = "hard";
    private const string FarmPrefix = "farm-";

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

    /// <summary>
    /// The view of the fight phases, the one the simulated class is built from, with each phase on its own in <see cref="Fights"/>. A phase
    /// where the skills did not run (<see cref="RotationRan"/>) is left out.
    /// </summary>
    public static SamplerView? OfFights(CapturedClassProfile? cls)
    {
        if (Of(cls, IsFightPhase) is not { } view)
            return null;
        view.Steady = view.Phases.Contains(SoloPhase) ? Of(cls, p => p == SoloPhase)?.Profile : null;
        foreach (var phase in view.Phases)
            if (Of(cls, p => p == phase) is { } part && MonsterHp(cls!.SamplerByPhase![phase]) is > 0 and var hp)
                view.Fights.Add(new(phase, part.Profile, hp));
        return view;
    }

    /// <summary>The kill-free phase (<c>solo</c>), the only one whose attack pace holds no time between two monsters; null when it has no usable data.</summary>
    public CapturedClassProfile? Steady { get; private set; }

    /// <summary>The phases with enough uses for a damage model of their own, in ordinal order.</summary>
    public List<SampledFight> Fights { get; } = [];

    /// <summary>
    /// The max HP of the monsters a phase killed. Where nothing died, the HP the fight really took: the dummy's 100 million say nothing about
    /// a fight of five minutes.
    /// </summary>
    private static double MonsterHp(CapturedClassProfile phase)
    {
        var rooms = (phase.BenchRooms ?? []).Values.Where(r => r.Hits > 0 || r.Fights.Windows > 0).ToList();
        var known = rooms.Sum(r => (double)r.Fights.HpMaxKnown);
        return known > 0 ? rooms.Sum(r => (double)r.Fights.HpMaxSum) / known
            : rooms.Sum(r => r.MonsterMaxHP > 0 ? Math.Min(r.MonsterMaxHP, (double)r.Fights.WindowDamageSum) : r.Fights.WindowDamageSum);
    }

    /// <summary>
    /// The chosen phases merged, without those where the skills did not run when others did. Null when they hold fewer than <see cref="MeasuredClassDamage.MinUses"/> skill uses together.
    /// </summary>
    public static SamplerView? Of(CapturedClassProfile? cls, Func<string, bool> phases)
    {
        var chosen = PhasesWithData(cls).Where(p => phases(p.Key)).ToList();
        if (chosen.Any(p => RotationRan(p.Value)))
            chosen.RemoveAll(p => !RotationRan(p.Value));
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

    /// <summary>What the mark of a farm or hard phase covers besides the fight: joining the room (10.0-11.4 s in the runs of 2026-12-24).</summary>
    private const double JoinSeconds = 10.5;

    /// <summary>Without the marked time: the last unfinished window of a phase of 180 s is never stored (17 of 18), but its kills are.</summary>
    private const double LongerThanWindows = 180.0 / 170;

    /// <summary>
    /// The fight's real length over the 10-second windows stored of it. A window that a death or the end cuts short is never stored, but the
    /// kills in it are. The length is the marked time without joining the room; deaths and the way back are part of it, as in the simulator.
    /// </summary>
    public static double TimeOverWindows(CapturedClassProfile? phase)
    {
        var windows = (phase?.BenchRooms ?? []).Values.Sum(r => r.Fights.Windows) * 10.0;
        if (phase?.SamplerInfo is not { MarkedMs: > 0 } info || windows <= 0)
            return LongerThanWindows;
        return Math.Max(1, (info.MarkedMs / 1000.0 - Math.Max(1, info.Runs) * JoinSeconds) / windows);
    }

    /// <summary>The class's fight phases where the skills did not run although they did in others: unusable, to be sampled again.</summary>
    public static IReadOnlyList<string> StoppedPhases(CapturedClassProfile? cls)
    {
        var fights = PhasesWithData(cls).Where(p => IsFightPhase(p.Key)).ToList();
        return fights.Any(p => RotationRan(p.Value)) ? [.. fights.Where(p => !RotationRan(p.Value)).Select(p => p.Key)] : [];
    }

    /// <summary>Results of the class's own skills and weapon procs in the per-gear buckets, the ones the damage is read from.</summary>
    public static long Results(CapturedClassProfile profile) =>
        profile.SkillCombatByProfile?.Values.Sum(b => b.ByActRef.Values.Sum(s => s.Results)) ?? 0;

    /// <summary>
    /// False for a phase of auto attacks with hardly any skill: it does not show how the class fights. In the 2026-12-23 data 18 phases have
    /// one skill use at most in five minutes, all others at least half of the class's usual number.
    /// </summary>
    public static bool RotationRan(CapturedClassProfile profile) => (profile.SkillCombatByProfile?.Values ?? Enumerable.Empty<CapturedSkillCombat>()).Any(MeasuredClassDamage.RotationRan);

    private static long Uses(CapturedClassProfile profile) => profile.SkillCombatByProfile?.Values.Sum(MeasuredClassDamage.DirectUses) ?? 0;

    private static readonly JsonSerializerSettings Json = new() { NullValueHandling = NullValueHandling.Ignore, DateTimeZoneHandling = DateTimeZoneHandling.Utc };

    private static CapturedClassProfile Copy(CapturedClassProfile profile) =>
        JsonConvert.DeserializeObject<CapturedClassProfile>(JsonConvert.SerializeObject(profile, Json), Json)!;
}

/// <summary>
/// One fight phase of the class sampler as a source of damage and healing. <paramref name="MonsterHp"/>: how much HP its monsters had.
/// </summary>
public sealed record SampledFight(string Phase, CapturedClassProfile Profile, double MonsterHp);

/// <summary>Where a class's simulated damage comes from, for the report: the class sampler's phases, or the mixed group data.</summary>
public sealed record ClassDataSource(bool FromSampler, string Description);
