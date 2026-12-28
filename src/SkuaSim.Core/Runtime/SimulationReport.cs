using System.Text;
using System.Text.Json;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

public enum SimulationOutcome
{
    Completed,
    StoppedByScript,
    LimitReached,
    ScriptException,
    CompileError,
    /// <summary>No player progress for Limits.MaxNoProgressMinutes of virtual time (likely an infinite loop).</summary>
    Stalled
}

public sealed partial class SimulationReport
{
    public required string ScriptPath { get; init; }
    public string? ScenarioName { get; init; }
    public int Seed { get; init; }

    /// <summary>The character at the end of the run as a new scenario ("Export Scenario"); not part of the report JSON.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Scenarios.Scenario? EndScenario { get; init; }
    public SimulationOutcome Outcome { get; init; }
    public string? StopReason { get; init; }
    public string? ExceptionText { get; init; }
    public TimeSpan CompileDuration { get; init; }
    public TimeSpan RealDuration { get; init; }
    public TimeSpan VirtualDuration { get; init; }

    /// <summary>
    /// Set when something in real time had a part in the result (a background task that blocked, a real-time limit), so that the same run can
    /// end differently on a busy PC: what it was. Null for every other run. Not part of the report JSON.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? CutByRealTime { get; internal set; }

    /// <summary>For a stalled run: why the Skua call it was in could never end, when that is known. Not part of the report JSON (the warnings say it).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? NeverEnds { get; init; }
    /// <summary>What a run without progress was at when it was stopped, by the record; null when the record names nothing.</summary>
    public string? StuckOn { get; init; }
    /// <summary>What the script logged last before it, or a limit, stopped the run.</summary>
    public string? SaidBeforeStop { get; init; }
    public long TotalApiCalls { get; init; }
    public int Kills { get; init; }
    public int Deaths { get; init; }
    public int PvpMatchesWon { get; init; }
    public int PvpRewardsGiven { get; init; }
    public int DropsPicked { get; init; }
    public int QuestsAccepted { get; init; }
    public int QuestsCompleted { get; init; }
    public List<string> MapsVisited { get; init; } = new();
    public List<string> SynthesizedMaps { get; init; } = new();
    public Dictionary<string, int> KillsByMonster { get; init; } = new();

    /// <summary>Per class that dealt captured damage: the class sampler's data or, without it, group data.</summary>
    public List<ClassDataLine> ClassData { get; init; } = new();

    /// <summary>Per quantity of the monsters (respawn, attack interval, average hit) and source: whose value came from there.</summary>
    public List<MonsterDataLine> MonsterData { get; init; } = new();

    /// <summary>Virtual time the player spent in combat (SimWorld.InCombat); the denominator of <see cref="FightingKpm"/>.</summary>
    public TimeSpan CombatDuration { get; init; }

    /// <summary>Per monster name: kills, average kill time, overkill, respawn ceiling (SimWorld.Kpm.cs).</summary>
    public List<World.MonsterKpmStats> KpmByMonster { get; init; } = new();

    /// <summary>Own display threshold: "limited by respawn" is flagged when the monster's KPM while fighting in its cell reaches this share of the cell's respawn ceiling.</summary>
    public const double RespawnLimitedShare = 0.6;

    /// <summary>Kills per virtual minute of the whole run; null without kills or time.</summary>
    public double? TotalKpm => Kills > 0 && VirtualDuration.TotalMinutes > 0 ? Kills / VirtualDuration.TotalMinutes : null;

    /// <summary>Kills per minute spent in combat; null without kills or combat time.</summary>
    public double? FightingKpm => Kills > 0 && CombatDuration.TotalMinutes > 0 ? Kills / CombatDuration.TotalMinutes : null;

    public static string KpmText(double? kpm) => kpm is { } v ? v.ToString("N1") : "-";
    public Dictionary<string, int> DropsByItem { get; init; } = new();
    /// <summary>Server warnings/messages sent to the script (real texts): text → count.</summary>
    public Dictionary<string, int> ServerMessages { get; init; } = new();
    /// <summary>Scenario faults that fired, in order ("[time] kind on action #n (target)").</summary>
    public List<string> InjectedFaults { get; init; } = new();
    /// <summary>Scenario asserts checked at the end of the run (empty when the scenario has none).</summary>
    public List<AssertionResult> Assertions { get; init; } = new();
    public int AssertionsFailed => Assertions.Count(a => !a.Passed);
    public Dictionary<int, int> QuestTurnIns { get; init; } = new();
    public WorldSnapshot InitialState { get; init; } = new();
    public WorldSnapshot FinalState { get; init; } = new();
    public List<SynthesizedDataRecord> SynthesizedData { get; init; } = new();

    /// <summary>Items that open quests (quest pets…) the script checked for and the character does not own.</summary>
    public List<World.MissingUnlockItem> MissingUnlockItems { get; init; } = new();
    /// <summary>Network calls and program starts the run refused: API and host, each once.</summary>
    public List<string> BlockedNetworkCalls { get; init; } = new();
    public Dictionary<string, long> UnimplementedCalls { get; init; } = new();
    public Dictionary<string, long> TopApiCalls { get; init; } = new();
    public List<TraceEntry> ScriptLogs { get; init; } = new();
    public List<TraceEntry> Warnings { get; init; } = new();
    public List<TraceEntry> RecentTimeline { get; init; } = new();
    public List<CompileDiagnostic> CompileErrors { get; init; } = new();
    public string? TraceFilePath { get; init; }

    /// <summary>Virtual start time (scenario "startDate" or the default 2026-01-01 12:00 UTC).</summary>
    public DateTime StartUtc { get; init; }

    /// <summary>True when <see cref="StartUtc"/> was taken from the PC clock (scenario "startAtCurrentTime").</summary>
    public bool StartFromPcClock { get; init; }

    /// <summary>Daily (and weekly/monthly) server resets crossed during the run (00:00 US Eastern).</summary>
    public int ServerResets { get; init; }

    /// <summary>Game data the run read: "snapshot &lt;name&gt; (…)" or "live &lt;gamedata.json path&gt;".</summary>
    public string? DataInfo { get; init; }

    /// <summary>The CoreBots settings of the run in one line (classes per slot), null without scenario <c>cbo</c>.</summary>
    public string? CboInfo { get; init; }

    /// <summary>Things wrong with the scenario itself, e.g. a CBO class the character does not own.</summary>
    public List<string> ScenarioProblems { get; init; } = new();

    /// <summary>Bot.Options / Bot.Lite a script set to a non-default value that SkuaSim keeps but does not act on (names only).</summary>
    public List<string> OptionsWithoutEffect { get; init; } = new();

    /// <summary>AE calendar file used for server boosts (null when the scenario does not use it).</summary>
    public string? CalendarInfo { get; init; }

    /// <summary>Calendar server-boost states observed during the run.</summary>
    public List<string> CalendarBoosts { get; init; } = new();

    /// <summary>Source of the AQW server list (null when the script never used Bot.Servers' list or named a server).</summary>
    public string? ServersInfo { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });

    /// <summary>The report of the main account; in a run with several, with their table before it and the others' sections after it.</summary>
    public string ToMarkdown()
    {
        using var english = SkuaSim.Runtime.SimHooks.CultureScope.English();
        return Accounts == null ? OwnMarkdown() : AccountTable() + OwnMarkdown() + OtherAccounts();
    }

    private string OwnMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# SkuaSim Execution Report — `{Path.GetFileName(ScriptPath)}`");
        sb.AppendLine();
        sb.AppendLine($"- **Script:** `{ScriptPath}`");
        if (!string.IsNullOrWhiteSpace(ScenarioName))
            sb.AppendLine($"- **Scenario:** `{ScenarioName}`");
        sb.AppendLine($"- **Seed:** `{Seed}`");
        sb.AppendLine($"- **Outcome:** **{Outcome}**{(string.IsNullOrEmpty(StopReason) ? "" : $" ({StopReason})")}");
        if (RestsOn.Rows.Count > 0)
            sb.AppendLine($"- **Confidence:** **{RestsOn.Word}** ({ConfidenceReport.Rule})");
        if (Assertions.Count > 0)
            sb.AppendLine($"- **Assertions:** **{(AssertionsFailed == 0 ? "PASSED" : "FAILED")}** ({Assertions.Count - AssertionsFailed}/{Assertions.Count} passed)");
        sb.AppendLine($"- **Compile Time:** `{CompileDuration.TotalMilliseconds:F0} ms`");
        sb.AppendLine($"- **Real Time:** `{RealDuration.TotalSeconds:F2} s`");
        sb.AppendLine($"- **Simulated (Virtual) Time:** `{FormatVirtual(VirtualDuration)}`");
        if (StartUtc != default)
        {
            var startEt = Data.AeCalendar.ToEastern(StartUtc);
            sb.AppendLine($"- **Virtual Start:** `{StartUtc:yyyy-MM-dd HH:mm} UTC` ({startEt:ddd yyyy-MM-dd HH:mm} server time){(ServerResets > 0 ? $", {ServerResets} daily reset(s) crossed" : "")}");
            if (StartFromPcClock)
                sb.AppendLine($"  - Taken from the PC clock; reproduce with `--start-date {StartUtc:yyyy-MM-ddTHH:mm:ssZ}` (or `\"startDate\"` in the scenario) and the same seed.");
        }
        if (!string.IsNullOrEmpty(DataInfo))
            sb.AppendLine($"- **Game Data:** `{DataInfo}`");
        if (!string.IsNullOrEmpty(CalendarInfo))
        {
            sb.AppendLine($"- **AE Calendar:** `{CalendarInfo}`");
            foreach (var b in CalendarBoosts)
                sb.AppendLine($"  - Server boosts {b}");
        }
        if (!string.IsNullOrEmpty(ServersInfo))
            sb.AppendLine($"- **Server List:** `{ServersInfo}`");
        if (!string.IsNullOrEmpty(CboInfo))
            sb.AppendLine($"- **CoreBots Settings:** `{CboInfo}`");
        sb.AppendLine($"- **Total API Calls:** `{TotalApiCalls:N0}`");
        if (!string.IsNullOrEmpty(TraceFilePath))
            sb.AppendLine($"- **Full Trace File:** `{TraceFilePath}`");
        if (!string.IsNullOrEmpty(TimelineFilePath))
            sb.AppendLine($"- **Timeline File:** `{Path.GetFileName(TimelineFilePath)}` ({TimelineEvents:N0} events{(TimelineCut == null ? "" : $"; **cut: {TimelineCut}**, later events are missing")})");
        sb.AppendLine();

        if (Assertions.Count > 0)
        {
            sb.AppendLine("## Scenario Assertions");
            sb.AppendLine("| # | Result | Assert | Expected | Actual |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var a in Assertions)
                sb.AppendLine($"| {a.Index} | {(a.Passed ? "PASS" : "**FAIL**")} | {Cell(a.Description)} | {Cell(a.Expected)} | {Cell(a.Actual)} |");
            sb.AppendLine();
        }

        if (CompileErrors.Count > 0)
        {
            sb.AppendLine("## Compile Errors");
            foreach (var err in CompileErrors)
                sb.AppendLine($"- `{err}`");
            sb.AppendLine();
            return sb.ToString();
        }

        if (!string.IsNullOrEmpty(ExceptionText))
        {
            sb.AppendLine("## Unhandled Script Exception");
            sb.AppendLine("```text");
            sb.AppendLine(ExceptionText);
            sb.AppendLine("```");
            sb.AppendLine();
        }

        RestsOn.Append(sb);
        AppendWhatLedToIt(sb);
        AppendTime(sb);

        if (ScenarioProblems.Count > 0)
        {
            sb.AppendLine("## Scenario Problems");
            foreach (var problem in ScenarioProblems)
                sb.AppendLine($"- {problem}");
            sb.AppendLine();
        }

        if (OptionsWithoutEffect.Count > 0)
        {
            sb.AppendLine("## Options Without Effect in SkuaSim");
            sb.AppendLine($"The script changed these from Skua's default; SkuaSim keeps the values and reads them back, but acts on none: {string.Join(", ", OptionsWithoutEffect)}.");
            sb.AppendLine();
        }

        if (BlockedNetworkCalls.Count > 0)
        {
            sb.AppendLine("## Blocked network calls");
            sb.AppendLine("A simulated run has no network and starts no program: network calls failed as on a PC without internet, programs and links were not opened.");
            foreach (var call in BlockedNetworkCalls)
                sb.AppendLine($"- {call}");
            sb.AppendLine();
        }

        sb.AppendLine("## Summary Metrics");
        sb.AppendLine("| Metric | Value |");
        sb.AppendLine("|---|---|");
        sb.AppendLine($"| Final Location | `{FinalState.Map}-{FinalState.Room}` (`{FinalState.Cell}` / `{FinalState.Pad}`) |");
        sb.AppendLine($"| Player Level / Gold | Lv. {FinalState.Level} / {FinalState.Gold:N0} Gold |");
        sb.AppendLine($"| Class / HP / Effective DPS | {FinalState.EquippedClass ?? "-"} (Rank {FinalState.ClassRank}) / {FinalState.Health:N0} / {FinalState.MaxHealth:N0} HP / {FinalState.EffectiveDps:N0} DPS |");
        sb.AppendLine($"| Combat (Crits / Dodges / Healed) | {FinalState.PlayerCrits:N0} crits / {FinalState.PlayerDodges:N0} dodges / {FinalState.TotalHealingDone:N0} HP healed |");
        sb.AppendLine($"| Skill uses (slot 0-5) | {string.Join(" / ", FinalState.SkillUses.Select(u => u.ToString("N0")))}" +
                      (FinalState.SkillsRefusedForMana > 0 ? $"; {FinalState.SkillsRefusedForMana:N0} refused for mana" : "") + " |");
        foreach (var line in ClassData)
            sb.AppendLine($"| Class data | class {line.Class}: {line.Description} |");
        foreach (var quantity in MonsterData.GroupBy(l => l.Quantity))
            sb.AppendLine($"| Monster data: {quantity.Key} | {string.Join("; ", quantity.Select(l => $"{l.Source}: {Names(l.Monsters)}"))} |");
        sb.AppendLine(FinalState.PingMs is { } ping
            ? $"| Network ping | {ping} ms round trip; {(FinalState.CapturePingMs is { } captured ? $"{captured} ms taken out of the captured attack pace ({FinalState.CapturePingSource})" : "ping of the captured attack pace not known, none taken out")}; " +
              $"{FinalState.ActionsSent:N0} actions sent, {FinalState.ActionsTooLate:N0} arrived after the monster's death; answers outside the fight come one round trip later |"
            : "| Network ping | not set (captured classes keep the pace they were captured with) |");
        sb.AppendLine($"| Kill delay | {(FinalState.KillDelayMs == 0 ? "off" : $"{FinalState.KillDelayMs} ms without attacks or cooldown progress after the player's target dies (calibrated, not captured)")} |");
        if (FinalState.AuraTicks > 0)
            sb.AppendLine($"| Aura ticks (DoT damage / HoT healing) | {FinalState.AuraTicks:N0} ticks / {FinalState.AuraTickDamage:N0} / {FinalState.AuraTickHealing:N0} |");
        sb.AppendLine($"| Monsters Killed | {Kills:N0} |");
        sb.AppendLine($"| Kills per minute (whole run / while fighting) | {KpmText(TotalKpm)} / {KpmText(FightingKpm)} |");
        sb.AppendLine($"| Player Deaths | {Deaths:N0} |");
        if (PvpMatchesWon > 0)
            sb.AppendLine($"| PvP Matches Won / Rewards | {PvpMatchesWon:N0} / {PvpRewardsGiven:N0} |");
        sb.AppendLine($"| Drops Picked Up | {DropsPicked:N0} |");
        sb.AppendLine($"| Quests Accepted / Completed | {QuestsAccepted:N0} / {QuestsCompleted:N0} |");
        sb.AppendLine($"| Maps Visited | {(MapsVisited.Count > 0 ? string.Join(", ", MapsVisited.Select(m => $"`{m}`")) : "_none_")} |");
        sb.AppendLine();

        if (FinalState.ConsumablesUsed.Count > 0)
        {
            sb.AppendLine("## Consumables");
            sb.AppendLine("| Item | Used | Simulated effect | Not known, not simulated |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var used in FinalState.ConsumablesUsed)
                sb.AppendLine($"| {used.Name} (#{used.ItemId}) | {used.Uses:N0} | {(used.Effect.Length > 0 ? used.Effect : "none")} | {(used.Unknown.Length > 0 ? used.Unknown : "-")} |");
            sb.AppendLine();
        }

        if (FinalState.MonsterEffects.Count > 0)
        {
            sb.AppendLine("## Effects of Monsters on the Player");
            sb.AppendLine("| Monster | Effect | Times | Simulated effect | Not known, not simulated |");
            sb.AppendLine("|---|---|---|---|---|");
            foreach (var effect in FinalState.MonsterEffects)
                sb.AppendLine($"| {effect.Monster} | {effect.Effect} | {effect.Casts:N0} | {(effect.Does.Length > 0 ? effect.Does : "none")} | {(effect.Unknown.Length > 0 ? effect.Unknown : "-")} |");
            sb.AppendLine();
        }

        if (FinalState.MonsterRuleUses.Count > 0)
        {
            sb.AppendLine("## Auras Monsters Put on Themselves");
            sb.AppendLine("| Monster | Aura | Times | Simulated effect | Damage absorbed or returned | Not known, not simulated |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var use in FinalState.MonsterRuleUses)
                sb.AppendLine($"| {use.Monster} | {use.Aura} | {use.Casts:N0} | {(use.Does.Length > 0 ? use.Does : "none")} | {(use.Amount > 0 ? use.Amount.ToString("N0") : "-")} | {(use.Unknown.Length > 0 ? use.Unknown : "-")} |");
            sb.AppendLine();
        }

        if (FinalState.PlayerEffects.Count > 0)
        {
            sb.AppendLine("## Effects Between Players");
            sb.AppendLine("| From | Effect | On | Times | Simulated effect | Not known, not simulated |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (var effect in FinalState.PlayerEffects)
                sb.AppendLine($"| {effect.From} | {effect.Effect} | {effect.On} | {effect.Times:N0} | {(effect.Does.Length > 0 ? effect.Does : "none")} | {(effect.Unknown.Length > 0 ? effect.Unknown : "-")} |");
            sb.AppendLine();
        }

        if (MissingUnlockItems.Count > 0)
        {
            sb.AppendLine("## Paths That Depend on Items the Character Does Not Own");
            sb.AppendLine("> The script checked for these items; each one opens quests (quest pets, weapons, classes…), so owning it would likely change the script's path or rewards. Add one to the scenario (inventory) to simulate that path.");
            sb.AppendLine();
            foreach (var m in MissingUnlockItems)
                sb.AppendLine($"- **{m.Name}** ({m.Category}, #{m.Id}) — checked x{m.Checks}, first at `{FormatVirtual(TimeSpan.FromMilliseconds(m.FirstVirtualMs))}`; opens {m.QuestCount} quest(s): {m.Opens}");
            sb.AppendLine();
        }

        if (SynthesizedData.Count > 0)
        {
            sb.AppendLine("## Synthesized (Invented) Data Warnings");
            sb.AppendLine("> The following data was not present in `gamedata.json` or the scenario and was automatically synthesized:");
            sb.AppendLine();
            foreach (var syn in SynthesizedData)
                sb.AppendLine($"- **[{syn.Key}]** (x{syn.Count}): {syn.Description}");
            sb.AppendLine();
        }

        if (FinalState.Inventory.Count > 0 || FinalState.TempInventory.Count > 0)
        {
            sb.AppendLine("## Final Inventory");
            foreach (var item in FinalState.Inventory)
                sb.AppendLine($"- `{item.Name}` (#{item.Id}) x{item.Quantity}{(item.Equipped ? " **[Equipped]**" : "")}");
            foreach (var item in FinalState.TempInventory)
                sb.AppendLine($"- `{item.Name}` (#{item.Id}) x{item.Quantity} *(Temp)*");
            sb.AppendLine();
        }

        if (KillsByMonster.Count > 0)
        {
            sb.AppendLine("## Monster Kills");
            foreach (var (mon, count) in KillsByMonster.OrderByDescending(kv => kv.Value))
                sb.AppendLine($"- `{mon}`: {count:N0}");
            sb.AppendLine();
            AppendKpmTable(sb);
        }

        if (InjectedFaults.Count > 0)
        {
            sb.AppendLine("## Injected Faults");
            foreach (var line in InjectedFaults)
                sb.AppendLine($"- {line}");
            sb.AppendLine();
        }

        if (ServerMessages.Count > 0)
        {
            sb.AppendLine("## Server Warnings & Messages");
            foreach (var (text, count) in ServerMessages.OrderByDescending(kv => kv.Value))
                sb.AppendLine($"- `{text}`: {count:N0}");
            sb.AppendLine();
        }

        if (QuestTurnIns.Count > 0)
        {
            sb.AppendLine("## Completed Quests");
            foreach (var (qid, count) in QuestTurnIns.OrderBy(kv => kv.Key))
                sb.AppendLine($"- Quest `#{qid}`: {count:N0} turn-in(s)");
            sb.AppendLine();
        }

        if (ScriptLogs.Count > 0)
        {
            sb.AppendLine("## Script Logs");
            sb.AppendLine("```text");
            foreach (var log in ScriptLogs.TakeLast(100))
                sb.AppendLine($"[{log.Clock}] {log.Text}");
            sb.AppendLine("```");
            sb.AppendLine();
        }

        if (Warnings.Count > 0)
        {
            sb.AppendLine("## Warnings");
            foreach (var w in Warnings.TakeLast(50))
                sb.AppendLine($"- `[{w.Clock}]` {w.Text}");
            sb.AppendLine();
        }

        if (UnimplementedCalls.Count > 0)
        {
            sb.AppendLine("## Unimplemented API Members Touched");
            foreach (var (member, count) in UnimplementedCalls.OrderByDescending(kv => kv.Value))
                sb.AppendLine($"- `{member}`: {count:N0} call(s)");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string Names(IReadOnlyList<string> names) =>
        names.Count <= 3 ? Cell(string.Join(", ", names)) : $"{names.Count} monsters ({Cell(string.Join(", ", names.Take(3)))}, …)";

    private static string Cell(string text) => text.Replace("|", "\\|").Replace('\n', ' ');

    /// <summary>Per-monster kills per minute: kills, KPM over the whole run, average kill time, overkill and the respawn ceiling of the cell with most kills.</summary>
    private void AppendKpmTable(System.Text.StringBuilder sb)
    {
        if (KpmByMonster.Count == 0)
            return;
        var minutes = VirtualDuration.TotalMinutes;
        sb.AppendLine("## Kills per Minute by Monster");
        sb.AppendLine("> Kill time runs from the player's first damage to the death; overkill is the player's damage to the monsters that died / their max HP (full hits and DoT ticks, not cut at the HP left, as the Collector counts it). KPM fighting (cell) is this monster's kills in its top cell / the minutes spent in combat in that cell. The respawn ceiling is the monsters of that name in the cell x 60 / respawn seconds; \"limited by respawn\" means KPM fighting (cell) is at least " + $"{RespawnLimitedShare:P0}" + " of it.");
        sb.AppendLine();
        sb.AppendLine("| Monster | Kills | KPM (whole run) | KPM fighting (cell) | Avg kill time | Overkill | Respawn ceiling (cell) |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var m in KpmByMonster.OrderByDescending(k => k.Kills).ThenBy(k => k.Name, StringComparer.Ordinal))
        {
            var kpm = m.Kills > 0 && minutes > 0 ? m.Kills / minutes : (double?)null;
            var time = m.MeasuredKills > 0 ? $"{m.AverageKillSeconds:0.0} s" : "-";
            var overkill = m.MeasuredKills > 0 ? $"{m.Overkill:0.00}x" : "-";
            var ceiling = m.RespawnCeilingKpm > 0
                ? $"{m.RespawnCeilingKpm:N1} (`{m.TopCell}`, {m.CellMonsters} x 60 / {m.RespawnSeconds:0.0} s)" +
                  (m.FightingKpmInCell is { } f && f >= RespawnLimitedShare * m.RespawnCeilingKpm ? " **limited by respawn**" : "")
                : "-";
            sb.AppendLine($"| `{m.Name}` | {m.Kills:N0} | {KpmText(kpm)} | {KpmText(m.FightingKpmInCell)} | {time} | {overkill} | {ceiling} |");
        }
        sb.AppendLine();
    }

    private static string FormatVirtual(TimeSpan t) =>
        $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}";
}

/// <summary>Where the simulated damage of one class came from (<see cref="World.ClassDataSource"/>).</summary>
public sealed record ClassDataLine(string Class, bool FromSampler, string Description);

/// <summary>The monsters whose respawn, attack interval or average hit came from one source: "solo" (measured alone in the room), "mixed total" (army fights included), "scenario" or "estimated".</summary>
public sealed record MonsterDataLine(string Quantity, string Source, IReadOnlyList<string> Monsters);
