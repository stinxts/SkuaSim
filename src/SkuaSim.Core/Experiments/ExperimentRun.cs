using System.Text.RegularExpressions;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Experiments;

/// <summary>What an experiment keeps of one run; the full report is dropped.</summary>
public sealed partial class ExperimentRun
{
    public required long Combination { get; init; }
    public required int Seed { get; init; }
    public required SimulationOutcome Outcome { get; init; }
    public required bool Success { get; init; }
    /// <summary>Why it did not succeed; null when it did.</summary>
    public string? Cause { get; init; }
    public required double Minutes { get; init; }
    public int Kills { get; init; }
    public double Kpm { get; init; }
    public int Deaths { get; init; }
    public IReadOnlyDictionary<string, int> DeathCauses { get; init; } = new Dictionary<string, int>();
    /// <summary>The numbers of the experiment's goals, in their order.</summary>
    public required IReadOnlyList<double?> Goals { get; init; }
    /// <summary>Invented data the run used.</summary>
    public IReadOnlyList<string> Invented { get; init; } = [];
    /// <summary>How much of the result was measured (<see cref="ConfidenceReport.Word"/>), and what was not, the largest part first.</summary>
    public required string Confidence { get; init; }
    public IReadOnlyList<string> NotKnown { get; init; } = [];
    public IReadOnlyList<string> ScenarioProblems { get; init; } = [];
    /// <summary>Real time had a part in this run, also when it was alone on the PC: it may not repeat.</summary>
    public string? CutByRealTime { get; init; }
    /// <summary>Equal for two runs that ended the same in every respect.</summary>
    public required int Fingerprint { get; init; }

    public static ExperimentRun Of(long combination, SimulationReport r, IReadOnlyList<ExperimentGoal> goals)
    {
        var success = ExperimentGoal.Succeeded(r);
        return new ExperimentRun
        {
            Combination = combination, Seed = r.Seed, Outcome = r.Outcome, Success = success, Cause = success ? null : CauseOf(r), Minutes = r.VirtualDuration.TotalMinutes,
            Kills = r.Kills, Kpm = r.TotalKpm ?? 0, Deaths = r.Deaths, Goals = goals.Select(g => g.Of(r)).ToList(),
            DeathCauses = r.LedToIt.Where(i => i.Kind == "death").GroupBy(i => i.Cause).ToDictionary(g => g.Key, g => g.Sum(i => i.Count)),
            Confidence = r.RestsOn.Word, NotKnown = r.RestsOn.Causes.Take(MaxNotKnown).Select(c => $"{c.Cause} ({ConfidenceReport.Label(c.State)})").ToList(),
            Invented = r.SynthesizedData.Select(s => s.Description).ToList(), ScenarioProblems = r.ScenarioProblems, CutByRealTime = r.CutByRealTime, Fingerprint = FingerprintOf(r)
        };
    }

    private const int MaxNotKnown = 10;

    /// <summary>Why a run did not do what it should, in one line.</summary>
    public static string CauseOf(SimulationReport r)
    {
        var assert = r.Assertions.FirstOrDefault(a => !a.Passed && a.Check != "outcome");
        return r.Outcome switch
        {
            SimulationOutcome.CompileError => "does not compile: " + r.CompileErrors.FirstOrDefault(),
            SimulationOutcome.ScriptException => "exception: " + FirstLine(r.LedToIt.FirstOrDefault(i => i.Kind == nameof(SimulationOutcome.ScriptException))?.Cause ?? r.ExceptionText ?? r.StopReason ?? "unknown"),
            SimulationOutcome.Stalled => "stuck: " + (r.NeverEnds ?? r.StuckOn ?? $"no progress on map '{r.FinalState.Map}', cell '{r.FinalState.Cell}'" + (RepeatedCall().Match(r.StopReason ?? "") is { Success: true } m ? $", repeating {m.Groups[1].Value}" : "")),
            SimulationOutcome.LimitReached => FirstLine(r.StopReason ?? "limit reached"),
            _ when assert != null => $"assert failed: {assert.Description}",
            _ => $"ended as {r.Outcome}" + (r.StopReason is { Length: > 0 } reason ? $": {FirstLine(reason)}" : "")
        };
    }

    [GeneratedRegex(@"since then: (\S+) x")]
    private static partial Regex RepeatedCall();

    internal static string FirstLine(string text) => text.ReplaceLineEndings("\n").Split('\n')[0].Trim();

    internal static int FingerprintOf(SimulationReport r)
    {
        var s = r.FinalState;
        var parts = new List<string>
        {
            $"{r.Outcome}|{r.VirtualDuration.Ticks}|{r.TotalApiCalls}|{r.Kills}|{r.Deaths}|{r.DropsPicked}|{r.QuestsCompleted}|{s.Map}|{s.Cell}|{s.Level}|{s.Gold}|{s.Health}|{s.Mana}|{r.AssertionsFailed}|{r.CombatDuration.Ticks}|{r.Time.TotalMs}"
        };
        parts.AddRange(s.Inventory.Concat(s.Bank).Concat(s.TempInventory).Select(i => $"{i.Id}:{i.Quantity}:{i.Equipped}"));
        parts.AddRange(r.KillsByMonster.Concat(r.DropsByItem).OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}:{k.Value}"));
        parts.AddRange(r.ScriptLogs.Select(l => $"{l.Clock} {l.Text}"));
        return StableHash.Of(string.Join("\n", parts));
    }
}
