using System.Text;

namespace SkuaSim.Core.Runtime;

/// <summary>The report's part of the run record (<see cref="RunRecorder"/>): where the time went and what led to a death or a failure.</summary>
public sealed partial class SimulationReport
{
    private const int TopRows = 3;
    private const int TopDeaths = 5;

    /// <summary>Where the virtual time went; its categories add up to <see cref="VirtualDuration"/>.</summary>
    public TimeReport Time { get; init; } = new();

    /// <summary>Per cause of death, and for a run that failed: the last events before it.</summary>
    public IReadOnlyList<RunIncident> LedToIt { get; init; } = [];

    /// <summary>What the result rests on: measured, weakly measured and invented data.</summary>
    public ConfidenceReport RestsOn { get; init; } = new();

    /// <summary>The monsters the player hit and the shops the script opened.</summary>
    public IReadOnlyList<MonsterPlace> Fought { get; init; } = [];
    public IReadOnlyList<int> ShopsOpened { get; init; } = [];

    public string? TimelineFilePath { get; init; }
    public long TimelineEvents { get; internal set; }

    /// <summary>Why the timeline file does not hold the whole run; null when it does.</summary>
    public string? TimelineCut { get; internal set; }

    private void AppendTime(StringBuilder sb)
    {
        if (Time.TotalMs <= 0)
            return;
        sb.AppendLine("## Where the time went");
        sb.AppendLine("| What | Time | Share |");
        sb.AppendLine("|---|---|---|");
        foreach (var (use, ms) in Time.Uses.OrderByDescending(u => u.Value).ThenBy(u => u.Key))
        {
            var calls = use == TimeUse.SkuaWait ? ": " + string.Join(", ", Time.SkuaWaits.Take(TopRows).Select(w => $"`{w.Name}` {ShortTime(w.Ms)}")) + (Time.SkuaWaits.Count > TopRows ? ", …" : "") : "";
            sb.AppendLine($"| {TimeReport.Label(use)}{calls} | {ShortTime(ms)} | {Share(ms, Time.TotalMs)} |");
        }
        sb.AppendLine();
        var tables = new[] { ("Map", Time.Maps), ("Monster", Time.Monsters), ("Wanted item", Time.Items), ("Active quest", Time.Quests) }
            .Where(t => t.Item2.Any(r => r.Name != TimeReport.Nothing)).ToList();
        if (tables.Count == 0)
            return;
        sb.AppendLine("| Top of each | Time | Share | Fighting | Respawn |");
        sb.AppendLine("|---|---|---|---|---|");
        foreach (var (what, rows) in tables)
            foreach (var row in rows.Where(r => r.Name != TimeReport.Nothing).Take(TopRows))
                sb.AppendLine($"| {what}: {Cell(row.Name)} | {ShortTime(row.Ms)} | {Share(row.Ms, Time.TotalMs)} | {Of(row, TimeUse.Fighting)} | {Of(row, TimeUse.Respawn)} |");
        sb.AppendLine();
    }

    private void AppendWhatLedToIt(StringBuilder sb)
    {
        if (LedToIt.Count == 0)
            return;
        sb.AppendLine("## What led to it");
        var deaths = LedToIt.Where(i => i.Kind == "death").OrderByDescending(i => i.Count).ThenBy(i => i.FirstMs).ToList();
        foreach (var incident in LedToIt.Where(i => i.Kind != "death").Concat(deaths.Take(TopDeaths)))
        {
            var times = incident.Count > 1 ? $" x{incident.Count}, the first at {FormatVirtual(TimeSpan.FromMilliseconds(incident.FirstMs))}, the last" : "";
            sb.AppendLine($"**{(incident.Kind == "death" ? "Death" : incident.Kind)}**{times} at {FormatVirtual(TimeSpan.FromMilliseconds(incident.LastMs))}: {Cell(incident.Cause)}");
            sb.AppendLine("```text");
            foreach (var line in incident.Before.DefaultIfEmpty($"nothing happened in the last {RunRecorder.RingMs / 1000} s"))
                sb.AppendLine(line);
            sb.AppendLine("```");
        }
        if (deaths.Count > TopDeaths)
            sb.AppendLine($"{deaths.Count - TopDeaths} more cause(s) of death, {deaths.Skip(TopDeaths).Sum(d => d.Count)} death(s), are in the JSON report.");
        sb.AppendLine();
    }

    private static string Of(TimeRow row, TimeUse use) => row.ByUse.TryGetValue(use, out var ms) ? Share(ms, row.Ms) : "-";

    private static string Share(long part, long whole) => (100.0 * part / whole).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " %";

    private static string ShortTime(long ms) => ms < 60_000
        ? (ms / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s"
        : TimeSpan.FromMilliseconds(ms) is var t && t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{t.Minutes} min {t.Seconds:00} s";
}
