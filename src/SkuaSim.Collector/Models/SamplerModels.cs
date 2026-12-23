using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace SkuaSim.Collector.Models;

/// <summary>
/// Schema 11 (Collector 1.16.0, PLAN §3.2 item 19): the class sampler's mark. The sampler
/// (<c>tools/skua/SkuaSim_ClassSample.cs</c>) sets the process environment variable <see cref="EnvironmentVariable"/> to
/// <c>1|&lt;phase&gt;|&lt;regen step&gt;|&lt;unix ms&gt;</c> at every phase and step start and at each heartbeat, and clears it when
/// the class ends. The Collector plugin runs in the same Skua process (one game client per process) and reads it once a
/// second. The value names a phase, a step and a time only: never an account, a character or a class.
/// </summary>
public static class SamplerMark
{
    public const string EnvironmentVariable = "SKUASIM_CLASS_SAMPLER";

    /// <summary>A mark older than this (or a plugin that stopped reading it for this long) no longer counts.</summary>
    public static readonly TimeSpan StaleLimit = TimeSpan.FromSeconds(30);

    /// <summary>Results this soon after a mark change are boundary results: counted, never filed in the sampler profile.</summary>
    public static readonly TimeSpan Boundary = TimeSpan.FromSeconds(2);

    private static readonly Regex Shape = new(@"^1\|([a-z0-9-]{1,32})\|([a-zA-Z0-9]{0,24})\|([0-9]{1,15})\z", RegexOptions.CultureInvariant);
    private static readonly Regex FarmPhase = new(@"^farm-[a-z0-9]{1,27}\z", RegexOptions.CultureInvariant);

    /// <summary>
    /// The sampler's phases: <c>solo</c>, <c>hard</c>, <c>regen</c> and <c>farm-&lt;map&gt;</c> (the sampler names a farm phase
    /// after its map, <c>FarmPhase</c>), so a new farm room needs no Collector change. Anything else is rejected.
    /// </summary>
    public static bool IsPhase(string? phase) =>
        phase is "solo" or "hard" or "regen" || phase != null && FarmPhase.IsMatch(phase);

    /// <summary>Parses a mark; false for any other text (nothing of it may be stored).</summary>
    public static bool TryParse(string? raw, out string phase, out string step, out DateTime stampUtc)
    {
        phase = step = string.Empty;
        stampUtc = default;
        if (raw == null || raw.Length > 80)
            return false;
        var m = Shape.Match(raw);
        if (!m.Success || !IsPhase(m.Groups[1].Value) ||
            !long.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ms) ||
            ms > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            return false;
        phase = m.Groups[1].Value;
        step = m.Groups[2].Value;
        stampUtc = DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
        return true;
    }

    /// <summary>
    /// A private room: number 90000-99999 or any 6 digits. The sampler asks for <c>&lt;map&gt;-&lt;6 digits&gt;</c>, but the
    /// server put it in 90000-99999 every time (1,000 logged joins, 2026-12-22/23, e.g. <c>classhall-97291</c>).
    /// </summary>
    public static bool IsPrivateRoom(string? room) =>
        room != null && PrivateRoom.IsMatch(room);

    private static readonly Regex PrivateRoom = new(@"^[a-z0-9_]+-(?:9[0-9]{4}|[1-9][0-9]{5})\z", RegexOptions.CultureInvariant);
}

/// <summary>
/// Schema 11: counters of one sampler phase of one class, set only on the profiles inside
/// <see cref="CapturedClassProfile.SamplerByPhase"/>. The mark defines the sampler data; these counters are self-checks.
/// </summary>
public sealed class CapturedSamplerPhaseInfo
{
    public const int MaxSteps = 16;

    /// <summary>Times the phase started (the mark turned to it).</summary>
    public long Runs { get; set; }

    /// <summary>Time with the accepted mark (each read adds the time since the previous one, at most 5 s).</summary>
    public long MarkedMs { get; set; }

    /// <summary>Accepted mark reads (about one a second): the denominator of the per-read checks below.</summary>
    public long MarkedReads { get; set; }

    /// <summary>
    /// Own deaths (the own HP fell to 0) while the mark was accepted. Collector 1.16.0 never counted one, so a phase
    /// it recorded has too few here and in the two first-death counters.
    /// </summary>
    public long Deaths { get; set; }

    /// <summary>Runs with a death, and the time from each such run's start to its first death, summed.</summary>
    public long FirstDeaths { get; set; }

    public long FirstDeathMsSum { get; set; }

    /// <summary>Marked time per regen step name (bounded, <see cref="MaxSteps"/>; the rest in <see cref="StepsOverflowMs"/>).</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, long>? StepMs { get; set; }

    public long StepsOverflowMs { get; set; }

    /// <summary>Own results within <see cref="SamplerMark.Boundary"/> after a mark change (filed in the totals only).</summary>
    public long BoundaryResults { get; set; }

    /// <summary>Marks dropped as stale: a stamp too old, the script not running, or the plugin's reads stopped.</summary>
    public long StaleMarks { get; set; }

    /// <summary>Mark texts that did not parse while this phase was active.</summary>
    public long RejectedMarks { get; set; }

    /// <summary>Marks dropped because Skua's loaded script changed while the mark was set.</summary>
    public long LoadedScriptMismatch { get; set; }

    /// <summary>Own landed results with a third-party aura on the own player (outer caster another player).</summary>
    public long ResultsUnderAllyAuraOnSelf { get; set; }

    /// <summary>Own landed results on a monster that carried another player's aura.</summary>
    public long ResultsUnderThirdPartyAuraOnTarget { get; set; }

    /// <summary>Own fights in which another player acted on the target (animation, aura or result).</summary>
    public long FightsWithForeignAction { get; set; }

    /// <summary>Accepted reads with Skua's Map.PlayerCount above 1 (it counts the own player).</summary>
    public long PlayerCountAboveOne { get; set; }

    /// <summary>
    /// Accepted reads in a room that is not private (<see cref="SamplerMark.IsPrivateRoom"/>). Collector 1.16.0 counted
    /// every read, because it did not know the server's 5-digit private rooms.
    /// </summary>
    public long NonPrivateRoomReads { get; set; }

    public void AddStep(string step, long ms)
    {
        if (string.IsNullOrEmpty(step) || ms <= 0)
            return;
        StepMs ??= new Dictionary<string, long>(StringComparer.Ordinal);
        if (StepMs.ContainsKey(step) || StepMs.Count < MaxSteps)
            StepMs[step] = StepMs.GetValueOrDefault(step) + ms;
        else
            StepsOverflowMs += ms;
    }

    public void Add(CapturedSamplerPhaseInfo o)
    {
        Runs += o.Runs;
        MarkedMs += o.MarkedMs;
        MarkedReads += o.MarkedReads;
        Deaths += o.Deaths;
        FirstDeaths += o.FirstDeaths;
        FirstDeathMsSum += o.FirstDeathMsSum;
        StepsOverflowMs += o.StepsOverflowMs;
        if (o.StepMs != null)
            foreach (var (step, ms) in o.StepMs.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (IsStepName(step))
                    AddStep(step, ms);
        BoundaryResults += o.BoundaryResults;
        StaleMarks += o.StaleMarks;
        RejectedMarks += o.RejectedMarks;
        LoadedScriptMismatch += o.LoadedScriptMismatch;
        ResultsUnderAllyAuraOnSelf += o.ResultsUnderAllyAuraOnSelf;
        ResultsUnderThirdPartyAuraOnTarget += o.ResultsUnderThirdPartyAuraOnTarget;
        FightsWithForeignAction += o.FightsWithForeignAction;
        PlayerCountAboveOne += o.PlayerCountAboveOne;
        NonPrivateRoomReads += o.NonPrivateRoomReads;
    }

    /// <summary>A regen step name as the mark allows it.</summary>
    public static bool IsStepName(string? step) =>
        !string.IsNullOrEmpty(step) && step.Length <= 24 && step.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9');
}

/// <summary>
/// Schema 11 (Phase 4): another player's aura on a monster the own class was fighting, by aura name (game data; the caster
/// is never kept).
/// </summary>
public sealed class CapturedThirdPartyAura
{
    /// <summary>Applications seen on a monster with an open own fight of the class.</summary>
    public long Applications { get; set; }

    /// <summary>Own landed results on a monster while the aura was on it.</summary>
    public long OwnResultsUnder { get; set; }

    public void Add(CapturedThirdPartyAura o)
    {
        Applications += o.Applications;
        OwnResultsUnder += o.OwnResultsUnder;
    }
}
