using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>One account beside the main one: what its own copy of the script did.</summary>
public sealed record AccountReport(int Number, string Name, double StartSeconds, SimulationReport Report);

/// <summary>The report's part of a run with several accounts. The report itself is the main account's.</summary>
public sealed partial class SimulationReport
{
    private const int AccountLogs = 10;
    private const int AccountWarnings = 5;

    /// <summary>The accounts beside the main one, by number; null in a run with one account.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AccountReport>? Accounts { get; internal set; }

    /// <summary>The accounts of the run whose real time had a part in the result, so that it may not repeat.</summary>
    [JsonIgnore]
    public IReadOnlyList<(int Account, string Why)> AccountsCutByRealTime { get; internal set; } = [];

    /// <summary>The accounts that ended with a script exception or stalled, by number; the main one too. Empty in a run with one account.</summary>
    [JsonIgnore]
    public IReadOnlyList<(int Account, SimulationOutcome Outcome)> FailedAccounts => Accounts == null ? [] :
        [.. Accounts.Select(a => (a.Number, a.Report.Outcome)).Prepend((RunEvent.FirstActor, Outcome))
            .Where(a => a.Item2 is SimulationOutcome.ScriptException or SimulationOutcome.Stalled)];

    /// <summary>
    /// Exit code of a run. Without scenario asserts: 0 completed/stopped, 2 compile error or script exception, 3 stalled; with several accounts
    /// the first one that failed decides. With asserts, they decide (the expected outcome is one of them): 0 all passed, 4 one failed; a compile error stays 2.
    /// </summary>
    [JsonIgnore]
    public int ExitCode =>
        Outcome == SimulationOutcome.CompileError ? 2
        : Assertions.Count > 0 ? AssertionsFailed == 0 ? 0 : 4
        : (FailedAccounts.Count > 0 ? FailedAccounts[0].Outcome : Outcome) switch
        {
            SimulationOutcome.ScriptException => 2,
            SimulationOutcome.Stalled => 3,
            _ => 0
        };

    /// <summary>XP gained over the run, level-ups included. Not part of the report JSON.</summary>
    [JsonIgnore]
    public long XpGained { get; init; }

    /// <summary>The rooms where a monster died or accounts met; null in a run with one account.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RoomReport>? Rooms { get; internal set; }

    /// <summary>What the simulator had to assume about shared rooms, once each; null in a run with one account.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? RoomAssumptions { get; internal set; }

    private string AccountTable()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# SkuaSim Accounts: {Accounts!.Count + 1} accounts, `{Path.GetFileName(ScriptPath)}`");
        sb.AppendLine();
        sb.AppendLine("> Every account runs its own copy of the script, on one clock. Accounts in the same room share its monsters and kills. Buffs, heals and debuffs of one account count for the others; heals over time for allies and stuns on monsters are not simulated.");
        sb.AppendLine();
        sb.AppendLine("| # | Account | Class | Outcome | Time | Kills | KPM | Gold | XP | Deaths | Confidence |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
        Row(RunEvent.FirstActor, FinalState.Username, 0, this);
        foreach (var other in Accounts)
            Row(other.Number, other.Name, other.StartSeconds, other.Report);
        sb.AppendLine();
        RoomTable(sb);
        if (FailedAccounts.Count > 0)
            sb.AppendLine($"**Failed:** {string.Join(", ", FailedAccounts.Select(a => $"account {a.Account} ({a.Outcome})"))}.").AppendLine();
        if (AccountsCutByRealTime.Count > 0)
            sb.AppendLine($"**This run may not repeat**, real time had a part in it: {string.Join("; ", AccountsCutByRealTime.Select(c => $"account {c.Account}: {c.Why}"))}.").AppendLine();
        return sb.ToString();

        void Row(int number, string name, double start, SimulationReport r) =>
            sb.AppendLine($"| {number} | {Cell(name)} | {Cell(r.FinalState.EquippedClass ?? "-")} | {r.Outcome} | {FormatVirtual(r.VirtualDuration)}{(start > 0 ? $" (from {FormatVirtual(TimeSpan.FromSeconds(start))})" : "")} | " +
                          $"{r.Kills:N0} | {KpmText(r.TotalKpm)} | {Signed(r.FinalState.Gold - r.InitialState.Gold)} | {Signed(r.XpGained)} | {r.Deaths:N0} | {(r.RestsOn.Rows.Count > 0 ? r.RestsOn.Word : "-")} |");
    }

    private void RoomTable(StringBuilder sb)
    {
        if (Rooms is { Count: > 0 } rooms)
        {
            sb.AppendLine("| Room | Accounts | Most at once | Time | Kills | KPM | Drops of the room (one roll per kill) |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var room in rooms)
                sb.AppendLine($"| {Cell(room.Room)} | {string.Join(", ", room.Accounts)} | {room.MostPlayers} | {FormatVirtual(TimeSpan.FromMinutes(room.Minutes))} | {room.Kills:N0} | {KpmText(room.Kpm)} | " +
                              $"{(room.Items.Count == 0 ? "-" : Top(room.Items))} |");
            sb.AppendLine();
        }
        if (RoomAssumptions is { Count: > 0 } assumed)
        {
            sb.AppendLine("**Assumed about shared rooms** (docs/ROOM_RULES.md):");
            foreach (var text in assumed)
                sb.AppendLine($"- {text}");
            sb.AppendLine();
        }
    }

    private static string Signed(long value) => value.ToString("+#,0;-#,0;0", CultureInfo.CurrentCulture);

    private string OtherAccounts()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Other Accounts");
        sb.AppendLine();
        foreach (var other in Accounts!)
        {
            var r = other.Report;
            sb.AppendLine($"## Account {other.Number}: {other.Name}");
            sb.AppendLine($"- **Outcome:** **{r.Outcome}**{(string.IsNullOrEmpty(r.StopReason) ? "" : $" ({r.StopReason})")}");
            if (!string.IsNullOrEmpty(r.ExceptionText))
                sb.AppendLine($"- **Exception:** `{r.ExceptionText.ReplaceLineEndings("\n").Split('\n')[0]}`");
            var end = r.FinalState;
            if (end.Level > 0)
            {
                sb.AppendLine($"- **At the end:** Lv. {end.Level}, {end.EquippedClass ?? "-"} (Rank {end.ClassRank}), {end.Gold:N0} Gold, in `{end.Map}-{end.Room}` (`{end.Cell}` / `{end.Pad}`)");
                sb.AppendLine($"- **Quests accepted / completed:** {r.QuestsAccepted:N0} / {r.QuestsCompleted:N0}");
            }
            if (r.KillsByMonster.Count > 0)
                sb.AppendLine($"- **Kills:** {Top(r.KillsByMonster)}");
            if (r.DropsByItem.Count > 0)
                sb.AppendLine($"- **Drops:** {Top(r.DropsByItem)}");
            if (r.Time.TotalMs > 0)
                sb.AppendLine($"- **Time:** {string.Join(", ", r.Time.Uses.OrderByDescending(u => u.Value).ThenBy(u => u.Key).Take(TopRows).Select(u => $"{TimeReport.Label(u.Key)} {Share(u.Value, r.Time.TotalMs)}"))}");
            if (!string.IsNullOrEmpty(r.CboInfo))
                sb.AppendLine($"- **CoreBots Settings:** `{r.CboInfo}`");
            foreach (var problem in r.ScenarioProblems)
                sb.AppendLine($"- **Scenario problem:** {problem}");
            if (r.SynthesizedData.Count > 0)
                sb.AppendLine($"- **Invented data:** {r.SynthesizedData.Count} record(s): {string.Join(", ", r.SynthesizedData.Take(TopRows).Select(s => s.Key))}{(r.SynthesizedData.Count > TopRows ? ", …" : "")}");
            if (r.UnimplementedCalls.Count > 0)
                sb.AppendLine($"- **Unimplemented API members touched:** {string.Join(", ", r.UnimplementedCalls.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(TopRows).Select(kv => $"`{kv.Key}`"))}{(r.UnimplementedCalls.Count > TopRows ? ", …" : "")}");
            if (r.BlockedNetworkCalls.Count > 0)
                sb.AppendLine($"- **Blocked network calls:** {string.Join(", ", r.BlockedNetworkCalls)}");
            foreach (var w in r.Warnings.TakeLast(AccountWarnings))
                sb.AppendLine($"- **Warning:** `[{w.Clock}]` {w.Text}");
            if (r.ScriptLogs.Count > 0)
            {
                sb.AppendLine("```text");
                foreach (var log in r.ScriptLogs.TakeLast(AccountLogs))
                    sb.AppendLine($"[{log.Clock}] {log.Text}");
                sb.AppendLine("```");
            }
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string Top(IReadOnlyDictionary<string, int> counts) =>
        string.Join(", ", counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(TopRows).Select(kv => $"`{kv.Key}` x{kv.Value:N0}")) + (counts.Count > TopRows ? ", …" : "");
}
