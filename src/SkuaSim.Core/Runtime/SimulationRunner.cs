using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Skua.Core.Interfaces;
using SkuaSim.Core.Api;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Proxies;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

public sealed class SimulationRunOptions
{
    /// <summary>Folders the script may read but not change, besides the Skua installation's (Runtime/RunSandbox.cs).</summary>
    public IReadOnlyList<string> ProtectedDirectories { get; init; } = Array.Empty<string>();
    public required string ScriptPath { get; init; }
    public Scenario Scenario { get; init; } = new();
    public int? SeedOverride { get; init; }
    public string? GameDataPath { get; init; }
    public string? QuestDataPath { get; init; }
    /// <summary>Local AE calendar snapshot (default: next to gamedata.json). Only read when the scenario opts in.</summary>
    public string? CalendarPath { get; init; }
    /// <summary>Local AQW server list (default: servers.json next to gamedata.json). A scenario "servers" list wins.</summary>
    public string? ServersPath { get; init; }
    /// <summary>
    /// Skill rotations files in priority order (default: the Skua data folder's UserAdvancedSkills.json, then
    /// AdvancedSkills.json, then Scripts\Skills\AdvancedSkills.json).
    /// </summary>
    public IReadOnlyList<string>? AdvancedSkillsPaths { get; init; }
    /// <summary>Class mechanics specs file (default: data\aqw_class_specs.json next to the AE calendar).</summary>
    public string? ClassSpecsPath { get; init; }
    /// <summary>AQW Wiki class catalog (default: data\aqw_classes.json next to the AE calendar), for class categories.</summary>
    public string? ClassCatalogPath { get; init; }
    /// <summary>The ping behind the captured attack paces, when the caller knows it better than this run's game data does.</summary>
    public World.CapturePing? CapturePing { get; init; }
    /// <summary>Simulates the ping that the class was captured with; none when the data does not tell it.</summary>
    public bool PingAtCapture { get; init; }
    /// <summary>With <see cref="PingAtCapture"/>: the measured ping of the real room being compared; the pace keeps the ping it was captured with.</summary>
    public int? RoomPingMs { get; init; }
    /// <summary>
    /// Frozen data snapshot (name under data\snapshots\ or folder path); overrides the scenario's <c>dataSnapshot</c>
    /// and every data path above.
    /// </summary>
    public string? DataSnapshot { get; init; }
    public string? TraceOutputPath { get; init; }
    /// <summary>Writes every event of the run to this file (JSON Lines, <see cref="RunRecorder"/>); none by default.</summary>
    public string? TimelineOutputPath { get; init; }
    /// <summary>Events the timeline file holds at most; the file and the report say so when it was cut.</summary>
    public long TimelineMaxEvents { get; init; } = RunRecorder.DefaultMaxEvents;
    public IReadOnlyList<string> IncludeRoots { get; init; } = Array.Empty<string>();
    /// <summary>Data files read once for several runs; null: this run reads its own.</summary>
    public SharedRunData? Shared { get; init; }
    /// <summary>The script as <see cref="SimulationRunner.Compile"/> gave it, for several runs of one script; null: this run compiles it.</summary>
    public ScriptCompileResult? Compiled { get; init; }
    /// <summary>
    /// Stretches every limit in real time that can change a result (<see cref="SimulationReport.CutByRealTime"/>), for runs beside others: a
    /// loaded PC must not look like a blocked script.
    /// </summary>
    public double RealTimePatience { get; init; } = 1;
    /// <summary>
    /// For runs that share real files on purpose: named mutexes, events and semaphores keep the PC's names, so the runs meet in them, and a wait for
    /// one blocks in real time, up to the script's own timeout (virtual time would be over while the other run still writes). Such a run depends
    /// on the others and may not repeat. Only for runs of one account: accounts that waited for each other this way would stand still.
    /// </summary>
    public bool SharesNamedObjectsWithPc { get; init; }
}

/// <summary>
/// Orchestrates compiling a Skua script, wiring up the simulated Skua API and world,
/// executing ScriptMain on the virtual clock, and generating a SimulationReport.
/// </summary>
public sealed class SimulationRunner
{
    private readonly SkuaInstallation _installation;
    private readonly ConcurrentDictionary<string, ScriptCompiler> _compilers = new(StringComparer.OrdinalIgnoreCase);

    public SimulationRunner(SkuaInstallation installation)
    {
        _installation = installation;
        SkuaAssemblyResolver.Register(installation.ProbeDirectories);
    }

    public SkuaInstallation Installation => _installation;

    public ScriptCompileResult Compile(string scriptPath, IReadOnlyList<string>? includeRoots = null) =>
        GetCompiler(useVirtualTime: true, includeRoots).Compile(Path.GetFullPath(scriptPath));

    public ScriptInspectionResult InspectScript(string scriptPath, IReadOnlyList<string>? includeRoots = null)
    {
        var scriptFullPath = Path.GetFullPath(scriptPath);
        var compileResult = Compile(scriptFullPath, includeRoots);
        if (!compileResult.Success || compileResult.Main == null)
        {
            return new ScriptInspectionResult
            {
                ScriptPath = scriptFullPath,
                CompileResult = compileResult,
                ErrorMessage = "Compilation failed."
            };
        }

        var loadContext = new SimScriptLoadContext();
        var slot = SkuaSim.Runtime.SimHooks.BeginRun(); // no clock: nothing runs, but field initializers may ask for the bot
        using var folders = new ScriptFolders(_installation.UserDataDirectory, _installation.ScriptsDirectory);
        var previousAppData = SkuaSim.Runtime.SimHooks.PrivateAppData;
        SkuaSim.Runtime.SimHooks.PrivateAppData = folders.AppData;

        try
        {
            var mainAssembly = LoadUnitsIntoContext(compileResult.Units, compileResult.Main, loadContext);
            var mainInfo = FindScriptMain(mainAssembly);
            if (mainInfo == null)
            {
                return new ScriptInspectionResult
                {
                    ScriptPath = scriptFullPath,
                    CompileResult = compileResult,
                    ErrorMessage = "No class with a ScriptMain(IScriptInterface) method was found in the compiled script."
                };
            }

            var dummyClock = new SimClock(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
            using var dummyTrace = new SimulationTrace(null, () => dummyClock.NowMs, ms => dummyClock.Format(ms));
            slot.Bot = BuildBotProxy(new SimContext(new Scenario(), GameDataCatalog.Load(null, null), dummyClock, dummyTrace, 0, _installation.Flavor)
            {
                LoadedScriptPath = scriptFullPath
            });
            RunningBot.Install();

            var (scriptType, _) = mainInfo.Value;
            var instance = Activator.CreateInstance(scriptType)
                           ?? throw new InvalidOperationException($"Failed to instantiate script class {scriptType.FullName}.");

            var storage = ExtractOptionsStorage(scriptType, instance);
            var descriptors = new List<ScriptOptionDescriptor>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (memberName, isPrimary, opt) in DiscoverScriptOptions(scriptType, instance))
            {
                var rawName = opt.Name ?? "";
                var isHeader = string.IsNullOrWhiteSpace(rawName) || string.Equals(rawName.Trim(), " ", StringComparison.Ordinal);
                var display = string.IsNullOrWhiteSpace(opt.DisplayName) ? rawName.Trim() : opt.DisplayName.Trim();
                if (isHeader && string.IsNullOrWhiteSpace(display) && string.IsNullOrWhiteSpace(opt.Description))
                    continue;

                var category = !string.IsNullOrWhiteSpace(opt.Category) &&
                               (isPrimary || !string.Equals(opt.Category, "Options", StringComparison.OrdinalIgnoreCase))
                    ? opt.Category
                    : (isPrimary ? "Options" : memberName);

                var dedupeKey = isHeader ? $"hdr|{category}|{display}|{opt.Description}" : $"{category}|{rawName}";
                if (!seen.Add(dedupeKey))
                    continue;

                descriptors.Add(CreateOptionDescriptor(category, opt, isHeader));
            }

            return new ScriptInspectionResult
            {
                ScriptPath = scriptFullPath,
                CompileResult = compileResult,
                ScriptClass = scriptType.FullName ?? scriptType.Name,
                OptionsStorage = storage,
                Options = descriptors
            };
        }
        catch (Exception ex)
        {
            return new ScriptInspectionResult
            {
                ScriptPath = scriptFullPath,
                CompileResult = compileResult,
                ErrorMessage = $"{ex.GetType().Name}: {ex.Message}"
            };
        }
        finally
        {
            SkuaSim.Runtime.SimHooks.PrivateAppData = previousAppData;
            SkuaSim.Runtime.SimHooks.EndRun(slot);
            try { loadContext.Unload(); } catch { }
        }
    }

    public SimulationReport Run(SimulationRunOptions options)
    {
        using var session = Start(options);
        return session.Completion.GetAwaiter().GetResult();
    }

    public SimulationSession Start(SimulationRunOptions options, SimulationSessionOptions? sessionOptions = null)
    {
        var scriptFullPath = Path.GetFullPath(options.ScriptPath);
        var seed = options.SeedOverride ?? options.Scenario.Seed ?? DefaultSeed;
        return new SimulationSession(
            scriptFullPath,
            options.Scenario.Name,
            seed,
            sessionOptions ?? new SimulationSessionOptions(),
            session => ExecuteSession(options, scriptFullPath, seed, session));
    }

    /// <summary>
    /// Seed used when neither the caller nor the scenario sets one. Fixed on purpose (user decision, 2026-11-22): AQW
    /// answers within the same patterns, so a run must repeat exactly; the seed only picks which luck the random rolls
    /// get (drops, quest reward rates, crits/dodges, damage spread). Type another seed to try a different drop luck.
    /// </summary>
    public const int DefaultSeed = 42;

    /// <summary>
    /// A new seed on request (UI "Random" button, CLI <c>--seed random</c>). Drawn before the run, outside the simulation
    /// logic; the run then uses it like any typed seed and the report shows it, so the result can be repeated.
    /// </summary>
    public static int NewRandomSeed() => System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, int.MaxValue);

    private SimulationReport ExecuteSession(SimulationRunOptions options, string scriptFullPath, int seed, SimulationSession session)
    {
        var slot = SkuaSim.Runtime.SimHooks.BeginRun();
        SimulationReport report;
        try
        {
            report = ExecuteSessionCore(options, scriptFullPath, seed, session, slot);
        }
        finally
        {
            SkuaSim.Runtime.SimHooks.EndRun(slot);
        }
        report.Assertions.AddRange(ScenarioAssertions.Evaluate(options.Scenario.Asserts, report));
        return report;
    }

    /// <summary>What a run reads once for all its accounts.</summary>
    private sealed record RunInputs(SimulationRunOptions Options, SharedRunData? Shared, string ScriptPath, int Seed, ScriptCompileResult Compiled, DataSnapshot? Snapshot,
        GameDataCatalog Catalog, string DataInfo);

    /// <summary>One account of a run; with the defaults, the only one.</summary>
    private sealed record AccountInputs(Scenario Scenario, SimClock Clock)
    {
        public int Number { get; init; } = RunEvent.FirstActor;
        public string? TracePath { get; init; }
        /// <summary>The names of all accounts, the folders and the timeline file they share; null when there is only one, which then makes its own.</summary>
        public IReadOnlyList<string>? Names { get; init; }
        public ScriptFolders? Folders { get; init; }
        public TimelineWriter? Timeline { get; init; }
        public SimRooms? Rooms { get; init; }
        public bool IsMain => Number == RunEvent.FirstActor;
    }

    private SimulationReport ExecuteSessionCore(SimulationRunOptions options, string scriptFullPath, int seed, SimulationSession session, SkuaSim.Runtime.SimHooks.RunSlot slot)
    {
        var scenario = options.Scenario;
        var compileResult = options.Compiled ?? Compile(scriptFullPath, options.IncludeRoots);
        if (!compileResult.Success || compileResult.Main == null)
        {
            return new SimulationReport
            {
                ScriptPath = scriptFullPath,
                ScenarioName = scenario.Name,
                Seed = seed,
                Outcome = SimulationOutcome.CompileError,
                StopReason = "compilation failed",
                CompileDuration = compileResult.Elapsed,
                RealDuration = session.CurrentActiveRealDuration(null),
                CompileErrors = compileResult.Errors
            };
        }

        if (session.StopRequested)
        {
            return new SimulationReport
            {
                ScriptPath = scriptFullPath,
                ScenarioName = scenario.Name,
                Seed = seed,
                Outcome = SimulationOutcome.LimitReached,
                StopReason = session.RequestedStopReason ?? "stopped by user before execution",
                CompileDuration = compileResult.Elapsed,
                RealDuration = session.CurrentActiveRealDuration(null)
            };
        }

        List<Scenario>? accounts;
        var unusable = "the scenario's rotations cannot be used";
        try
        {
            World.ScenarioRotations.Read(scenario);
            unusable = "the scenario's accounts cannot be used";
            accounts = AccountSetup.Expand(scenario);
        }
        catch (InvalidDataException ex)
        {
            return new SimulationReport
            {
                ScriptPath = scriptFullPath,
                ScenarioName = scenario.Name,
                Seed = seed,
                Outcome = SimulationOutcome.ScriptException,
                StopReason = unusable,
                ExceptionText = ex.Message,
                CompileDuration = compileResult.Elapsed,
                RealDuration = session.CurrentActiveRealDuration(null)
            };
        }

        // A frozen data snapshot (CLI --data, else the scenario's "dataSnapshot") replaces the live data files. A missing
        // snapshot fails the run: falling back to live data would silently give drifting results.
        DataSnapshot? snapshot = null;
        var snapshotRef = options.DataSnapshot ?? scenario.DataSnapshot;
        if (!string.IsNullOrWhiteSpace(snapshotRef))
        {
            var liveGameData = FindDefaultGameDataPath();
            var snapshotDir = DataSnapshot.ResolveDirectory(snapshotRef,
                liveGameData != null ? DataSnapshot.FolderFor(liveGameData) : Path.Combine(Directory.GetCurrentDirectory(), "data", DataSnapshot.FolderName));
            if (snapshotDir == null)
            {
                return new SimulationReport
                {
                    ScriptPath = scriptFullPath,
                    ScenarioName = scenario.Name,
                    Seed = seed,
                    Outcome = SimulationOutcome.ScriptException,
                    StopReason = $"data snapshot '{snapshotRef}' not found",
                    ExceptionText = $"Data snapshot '{snapshotRef}' not found (looked in data\\{DataSnapshot.FolderName}\\ and as a folder path). " +
                                    "Create it with 'skuasim snapshot create <name>' or remove \"dataSnapshot\" to use live data.",
                    CompileDuration = compileResult.Elapsed,
                    RealDuration = session.CurrentActiveRealDuration(null),
                    DataInfo = $"snapshot {snapshotRef} (not found)"
                };
            }
            snapshot = DataSnapshot.Load(snapshotDir);
        }

        var gameDataPath = snapshot?.GameDataPath ?? options.GameDataPath ?? FindDefaultGameDataPath();
        var questDataPath = snapshot?.QuestDataPath ?? options.QuestDataPath ?? _installation.QuestDataFile;
        GameDataCatalog catalog;
        var sharedData = options.Shared ?? (accounts != null ? new SharedRunData() : null);
        try
        {
            catalog = sharedData?.Catalog(gameDataPath, questDataPath, includeContributions: snapshot == null)
                      ?? GameDataCatalog.Load(gameDataPath, questDataPath, includeContributions: snapshot == null);
        }
        catch (GameDataUnavailableException ex)
        {
            return new SimulationReport
            {
                ScriptPath = scriptFullPath,
                ScenarioName = scenario.Name,
                Seed = seed,
                Outcome = SimulationOutcome.ScriptException,
                StopReason = "game data not readable",
                ExceptionText = ex.Message,
                CompileDuration = compileResult.Elapsed,
                RealDuration = session.CurrentActiveRealDuration(null),
                DataInfo = $"{gameDataPath} (not readable)"
            };
        }

        var dataInfo = snapshot != null
            ? $"snapshot {snapshot.Describe()}"
            : $"live {catalog.CapturedPath ?? "(no gamedata.json)"}" + (catalog.Contributions.Count(c => c.Status == "merged") is var n and > 0 ? $" + {n} shared file(s)" : "");

        // The only wall-clock read that can shape a run: the opt-in "start at the PC's current time". It happens once,
        // before the run, and the resolved start is reported so the run stays reproducible with an explicit startDate.
        var startUtc = scenario.ResolveStartUtc();
        var inputs = new RunInputs(options, sharedData, scriptFullPath, seed, compileResult, snapshot, catalog, dataInfo);
        return accounts == null
            ? ExecuteAccount(inputs, new AccountInputs(scenario, NewClock(startUtc, scenario, options, new SimTimeline(), 0)) { TracePath = options.TraceOutputPath }, session, slot)
            : ExecuteAccounts(inputs, accounts, startUtc, session);
    }

    private static SimClock NewClock(DateTime startUtc, Scenario scenario, SimulationRunOptions options, SimTimeline timeline, long startMs) => new(startUtc, timeline, startMs)
    {
        RealTimePatience = Math.Max(1, options.RealTimePatience),
        MaxVirtualMs = scenario.Limits.MaxVirtualMinutes <= 0
            ? 0
            : (long)Math.Min(long.MaxValue / 2.0, scenario.Limits.MaxVirtualMinutes * 60_000.0)
    };

    /// <summary>
    /// A run with several accounts: each one is a run of its own (script copy, world, luck, outcome) on its own threads, and
    /// <see cref="SimTimeline"/> lets one of them work at a time. The result is the main account's report with the others in it.
    /// </summary>
    private SimulationReport ExecuteAccounts(RunInputs run, List<Scenario> scenarios, DateTime startUtc, SimulationSession session)
    {
        var options = run.Options;
        var setup = options.Scenario;
        var names = scenarios.Select(s => s.Player.Username).ToList();
        var timeline = new SimTimeline();
        var rooms = new SimRooms(run.Seed, several: true);
        using var folders = new ScriptFolders(_installation.UserDataDirectory, _installation.ScriptsDirectory);
        folders.Sandbox.StartUtc = startUtc;
        using var file = options.TimelineOutputPath is { Length: > 0 } path
            ? new TimelineWriter(path, Header(run, setup, startUtc) with { Accounts = scenarios.Count }, options.TimelineMaxEvents)
            : null;
        var accounts = scenarios.Select((s, i) => new AccountInputs(s, NewClock(startUtc, setup, options, timeline, i == 0 ? 0 : (long)Math.Round(setup.Accounts![i - 1].StartDelaySeconds * 1000)))
        {
            Number = i + 1, Names = names, Folders = folders, Timeline = file, Rooms = rooms, TracePath = TracePathOf(options.TraceOutputPath, i + 1)
        }).ToList();

        var reports = new SimulationReport[accounts.Count];
        void Work(int i)
        {
            var account = accounts[i];
            var slot = SkuaSim.Runtime.SimHooks.BeginRun();
            SimulationReport Ended(SimulationOutcome outcome, string reason, string? exception = null) => new()
            {
                ScriptPath = run.ScriptPath, ScenarioName = setup.Name, Seed = run.Seed, Outcome = outcome, StopReason = reason, ExceptionText = exception,
                CompileDuration = run.Compiled.Elapsed, RealDuration = session.CurrentActiveRealDuration(null), DataInfo = run.DataInfo, StartUtc = startUtc
            };
            try
            {
                var clock = account.Clock;
                clock.AwaitTurn();
                if (clock.MaxVirtualMs > 0 && clock.StartMs >= clock.MaxVirtualMs)
                    reports[i] = Ended(SimulationOutcome.LimitReached, "the run's virtual time ends before this account starts");
                else
                {
                    clock.ComeToStart();
                    reports[i] = session.StopRequested
                        ? Ended(SimulationOutcome.LimitReached, session.RequestedStopReason ?? "stopped by user before execution")
                        : ExecuteAccount(run, account, session, slot);
                }
            }
            catch (Exception ex)
            {
                reports[i] = Ended(SimulationOutcome.ScriptException, "simulator coordinator error", ex.ToString());
            }
            finally
            {
                account.Clock.Context?.World.EndInRoom();
                account.Clock.Leave();
                SkuaSim.Runtime.SimHooks.EndRun(slot);
            }
        }

        var threads = accounts.Select((a, i) => new Thread(() => Work(i)) { Name = $"SkuaSim Account {a.Number}", IsBackground = true }).ToList();
        timeline.Begin();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        var main = reports[0];
        main.Accounts = [.. accounts.Skip(1).Select((a, i) => new AccountReport(a.Number, names[i + 1], a.Clock.StartMs / 1000.0, reports[i + 1]))];
        main.Rooms = rooms.Report();
        main.RoomAssumptions = rooms.Assumptions;
        main.AccountsCutByRealTime = [.. reports.Select((r, i) => (i + 1, r.CutByRealTime!)).Where(c => c.Item2 != null)];
        if (main.CutByRealTime == null && main.AccountsCutByRealTime.Count > 0)
            main.CutByRealTime = $"account {main.AccountsCutByRealTime[0].Account}: {main.AccountsCutByRealTime[0].Why}";
        if (file != null)
            (main.TimelineEvents, main.TimelineCut) = (file.Events, file.Cut);
        if (main.EndScenario is { } end && reports.All(r => r.EndScenario != null))
            end.Accounts = [.. reports.Skip(1).Select(r => AccountSetup.From(r.EndScenario!))];
        return main;
    }

    /// <summary>"trace.jsonl" for the main account, "trace.account2.jsonl" for the second.</summary>
    private static string? TracePathOf(string? path, int account) => string.IsNullOrEmpty(path) || account == RunEvent.FirstActor
        ? path
        : Path.ChangeExtension(path, $"account{account.ToString(System.Globalization.CultureInfo.InvariantCulture)}{Path.GetExtension(path)}");

    private static TimelineHeader Header(RunInputs run, Scenario scenario, DateTime startUtc) => new(Path.GetFileName(run.ScriptPath), scenario.Name, run.Seed,
        scenario.StartAtCurrentTime ? null : startUtc, // the PC's clock is nothing two runs share
        run.Snapshot != null ? $"snapshot {run.Snapshot.Name}" : "live gamedata.json" + (run.Catalog.Contributions.Count(c => c.Status == "merged") is var shared and > 0 ? $" + {shared} shared file(s)" : ""));

    /// <summary>Runs one account from its first field initializer to its report. In a run with several it only works while it has the turn.</summary>
    private SimulationReport ExecuteAccount(RunInputs run, AccountInputs account, SimulationSession session, SkuaSim.Runtime.SimHooks.RunSlot slot)
    {
        var (options, sharedData, scriptFullPath, seed, compileResult, snapshot, catalog, dataInfo) = run;
        var (scenario, clock) = account;
        var patience = clock.RealTimePatience;

        // Load compiled assemblies into an isolated AssemblyLoadContext per run and account so static singletons
        // (such as CoreBots.Instance) start completely fresh and are not shared.
        var loadContext = new SimScriptLoadContext();
        var mainAssembly = LoadUnitsIntoContext(compileResult.Units, compileResult.Main!, loadContext);

        using var trace = new SimulationTrace(account.TracePath, () => clock.NowMs, ms => clock.Format(ms));
        SimServiceProvider.Install();
        slot.Trace = trace;
        trace.Info($"Seed {seed}.");
        trace.Info($"Game data: {dataInfo}.");
        if (catalog.CapturedPath == null)
            trace.Warn("No gamedata.json was found: this run has no collected data, so every map and monster it needs is invented.");
        if (snapshot != null)
            foreach (var problem in snapshot.Verify())
                trace.Warn($"Data snapshot {snapshot.Name}: {problem} — results may differ from runs made with the original snapshot.");
        foreach (var c in catalog.Contributions)
            trace.Info($"Shared data {c.FileName}: {c.Status}" + (c.Status == "merged" ? $" ({c.Kills:N0} kills, {c.Maps:N0} maps, exported {c.ExportedUtc:yyyy-MM-dd})." : "."));

        var ctx = new SimContext(scenario, catalog, clock, trace, seed, _installation.Flavor, account.Number, account.Names, account.Rooms)
        {
            LoadedScriptPath = scriptFullPath
        };
        using var record = new RecordFile(ctx.Record);
        if (account.Timeline is { } sharedFile)
            ctx.Record.Open(sharedFile);
        else if (options.TimelineOutputPath is { Length: > 0 } timelinePath)
            ctx.Record.Open(timelinePath, Header(run, scenario, clock.Epoch), options.TimelineMaxEvents);
        if (scenario.Boosts.AeCalendarServerBoosts)
        {
            var calendarPath = snapshot?.CalendarPath ?? options.CalendarPath ?? FindDefaultCalendarPath();
            ctx.Calendar = AeCalendar.TryLoad(calendarPath);
            ctx.CalendarPath = calendarPath;
            if (ctx.Calendar == null)
                trace.Warn($"AE calendar server boosts are enabled but no calendar was found at '{calendarPath}'. Run 'skuasim calendar-update' first; no calendar boosts are applied.");
        }

        // Skill rotations: the snapshot's copies (never the live files), else the Skua data folder's.
        var advancedSkillsPaths = snapshot?.AdvancedSkillsPaths ?? options.AdvancedSkillsPaths ?? DefaultAdvancedSkillsPaths(_installation);
        ctx.AdvancedSkills = sharedData?.AdvancedSkills(advancedSkillsPaths, trace.Warn) ?? World.AdvancedSkillSets.Load(advancedSkillsPaths, trace.Warn);
        ctx.ScenarioRotations = World.ScenarioRotations.Read(scenario);

        // Class mechanics specs (B3): the snapshot's copy (never the live file), else the given path, else data\.
        var classSpecsPath = snapshot?.ClassSpecsPath ?? options.ClassSpecsPath ??
                             Path.Combine(Path.GetDirectoryName(FindDefaultCalendarPath())!, Data.ClassSpecsFile.DefaultFileName);
        ctx.ClassSpecs = sharedData != null ? sharedData.ClassSpecs(classSpecsPath) : Data.ClassSpecsFile.TryLoad(classSpecsPath);
        // Class categories for the client stat model: the AQW Wiki catalog's "Stat Model" (snapshot copy, else the given
        // path, else data\aqw_classes.json). Missing: categories come from captured stats or the archetype table.
        var classCatalogPath = snapshot?.ClassCatalogPath ?? options.ClassCatalogPath ??
                               Path.Combine(Path.GetDirectoryName(FindDefaultCalendarPath())!, Data.AqwClassCatalog.DefaultFileName);
        (ctx.ClassCatalog, ctx.ClassCategories) = sharedData?.ClassCatalog(classCatalogPath) ?? SharedRunData.LoadClasses(classCatalogPath);
        ctx.CapturePing = options.CapturePing ?? sharedData?.Ping(catalog) ?? new World.CapturePing(catalog.Captured);
        ctx.PingAtCapture = options.PingAtCapture;
        ctx.RoomPingMs = options.RoomPingMs;
        ctx.World.ReloadClassMechanics();

        // Server list: the scenario's, else the snapshot's copy (never the live file), else data\servers.json.
        if (scenario.Servers is { Count: > 0 } scenarioServers)
        {
            ctx.Servers = scenarioServers;
            ctx.ServersInfo = $"scenario ({scenarioServers.Count} servers)";
            ctx.ServersSynthesized = false;
        }
        else
        {
            var serversPath = snapshot?.ServersPath ?? options.ServersPath ?? FindDefaultServersPath();
            if (AqwServerList.TryLoad(serversPath) is { } serverList)
            {
                ctx.Servers = serverList.Servers;
                ctx.ServersInfo = $"{serversPath} (fetched {serverList.FetchedUtc:yyyy-MM-dd}, {serverList.Servers.Count} servers, fingerprint {serverList.Fingerprint()})";
                ctx.ServersSynthesized = false;
            }
            else
                ctx.ServersInfo = $"synthesized (no server list at '{serversPath}'; run 'skuasim servers-update')";
        }

        foreach (var hint in compileResult.Units.SelectMany(u => u.MonsterHints))
        {
            var (normMap, _) = World.SimWorld.ParseMapRequest(hint.Map);
            if (string.IsNullOrEmpty(normMap))
                continue;
            if (!ctx.ScriptMonsterHints.TryGetValue(normMap, out var list))
                ctx.ScriptMonsterHints[normMap] = list = new List<(string Cell, string MonsterName)>();
            foreach (var singleMon in hint.MonsterName.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // A kill call fights in the cell it names, so the monster has to stand in each of them; a hunt finds it anywhere.
                if (singleMon != "*" && !list.Any(x => string.Equals(x.MonsterName, singleMon, StringComparison.OrdinalIgnoreCase) &&
                                                       (hint.AnyCell || string.Equals(x.Cell, hint.Cell, StringComparison.OrdinalIgnoreCase))))
                    list.Add((hint.Cell, singleMon));
            }
        }

        foreach (var (map, item) in compileResult.Units.SelectMany(u => u.HuntedItems))
            ctx.AddHuntedItem(map, item);
        foreach (var shopHint in compileResult.Units.SelectMany(u => u.ShopHints))
        {
            if (!ctx.ScriptShopHints.TryGetValue(shopHint.ShopId, out var items))
                ctx.ScriptShopHints[shopHint.ShopId] = items = new List<string>();
            if (!items.Contains(shopHint.ItemName, StringComparer.OrdinalIgnoreCase))
                items.Add(shopHint.ItemName);
        }

        var bot = BuildBotProxy(ctx);
        ctx.Bot = bot;
        slot.Bot = bot;
        RunningBot.Install();

        ctx.World.InitializeFromScenario();
        var initialSnapshot = ctx.World.Snapshot();

        // Find and instantiate the script class containing ScriptMain(IScriptInterface). The virtual clock is bound
        // first, so field initializers use the run's hooks: "private Random _r = new()" gets a seed from the run seed
        // (the first script seeds, in creation order) and DateTime.Now/Stopwatch fields read virtual time.
        // The run's private stand-in for %APPDATA%, with its CBO file when the scenario gives CoreBots settings. Set before
        // the script's first field initializer; it flows into the script thread and its flows. The accounts of a run share it, as
        // the clients on one PC do.
        using var ownFolders = account.Folders == null ? new ScriptFolders(_installation.UserDataDirectory, _installation.ScriptsDirectory) : null;
        var folders = account.Folders ?? ownFolders!;
        folders.Sandbox.StartUtc ??= clock.Epoch;
        trace.PrivateFolder = folders.AppData;
        folders.Sandbox.Protect(options.ProtectedDirectories.ToArray());
        folders.Sandbox.PcNames = options.SharesNamedObjectsWithPc;
        if (account.IsMain)
            folders.Sandbox.OnBlocked = call => (SkuaSim.Runtime.SimHooks.Current?.Trace ?? trace).World($"Blocked network call: {call}");
        var previousAppData = SkuaSim.Runtime.SimHooks.PrivateAppData;
        SkuaSim.Runtime.SimHooks.PrivateAppData = folders.AppData;
        WriteCboFile(ctx, folders);
        ctx.World.CheckCboSetup();

        slot.Clock = clock;
        object scriptInstance;
        MethodInfo scriptMainMethod;
        try
        {
            (scriptInstance, scriptMainMethod) = CreateScriptInstance(mainAssembly, ctx);
        }
        catch
        {
            slot.Clock = null;
            SkuaSim.Runtime.SimHooks.PrivateAppData = previousAppData;
            throw;
        }

        if (account.IsMain)
            session.AttachRuntime(ctx, clock, trace);
        else
            session.AttachAccount(ctx, clock);

        var outcome = SimulationOutcome.Completed;
        string? exceptionText = null;

        Exception? threadEx = null;
        var scriptDone = new ManualResetEventSlim(false);
        var scriptThread = new Thread(() =>
        {
            clock.MainThreadId = Environment.CurrentManagedThreadId;
            trace.MainThreadId = clock.MainThreadId;
            try
            {
                clock.WaitIfPaused();
                if (!session.StopRequested)
                    scriptMainMethod.Invoke(scriptInstance, new object?[] { bot });
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                threadEx = tie.InnerException;
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                scriptDone.Set();
            }
        })
        {
            Name = "SkuaSim Script Thread",
            IsBackground = true
        };

        if (account.IsMain)
            session.MarkExecutionStarted(clock);
        scriptThread.Start();

        var maxRealMs = scenario.Limits.MaxRealSeconds <= 0
            ? long.MaxValue
            : (long)(scenario.Limits.MaxRealSeconds * 1000.0);
        var stallRealMs = (long)(Math.Max(2.0, scenario.Limits.StallRealSeconds) * 1000 * patience);
        string? cutByRealTime = null;

        while (!scriptDone.Wait(50))
        {
            if (session.StopRequested)
            {
                ctx.RequestStop(session.RequestedStopReason ?? "stopped by user");
                break;
            }

            if (clock.IsPaused)
                continue;

            var activeRealMs = session.ActiveExecutionRealMs(clock);
            if (activeRealMs >= maxRealMs)
            {
                cutByRealTime = "the limit of real time ended the run";
                ctx.RequestStop($"real-time limit reached ({scenario.Limits.MaxRealSeconds:F1}s)");
                break;
            }

            // An account that waits for its turn calls nothing, and is not stalled. Asked first: getting the turn counts as activity.
            var hasTurn = clock.HasTurn;
            var idleMs = (DateTime.UtcNow - ctx.LastApiActivityUtc).TotalMilliseconds;
            if (hasTurn && idleMs >= stallRealMs)
            {
                cutByRealTime = "the script called no Skua API for a long real time";
                ctx.RequestStop($"script stalled without calling any Skua API for {scenario.Limits.StallRealSeconds:F1}s");
                break;
            }
        }

        // Give the script thread a short grace window to unwind after StopRequested.
        if (!WaitForEnd(scriptDone, 1500 * patience, clock))
            cutByRealTime ??= "the script did not end after its stop";
        else if (account.Names != null)
            scriptThread.Join(TimeSpan.FromSeconds(2)); // a mutex it still holds is free for the others when the thread is gone
        clock.Close();
        // The script is over: background tasks still waiting for a turn are cancelled (as when Skua stops a bot),
        // and cleanup code (ScriptStopping handlers) may start new ones that simply run free.
        clock.EndFlows();
        var ledToTheEnd = ctx.Record.Recent(); // before the script's cleanup adds its own events
        if (account.Names == null) // with several accounts a rotation may be meant for another one
            foreach (var name in ctx.ScenarioRotations.Unused)
                trace.Warn($"The scenario's rotation for '{name}' was not used: the script never loaded the rotation of a class with that name.");

        try
        {
            ctx.CleanupPhase = true;
            ctx.RaiseEvent("ScriptStopping", threadEx is SimulationStopException ? null : threadEx);
            clock.WaitForCleanup();
        }
        catch { }
        finally
        {
            slot.Clock = null;
            SkuaSim.Runtime.SimHooks.PrivateAppData = previousAppData;
            try { loadContext.Unload(); } catch { }
        }

        if (ctx.StallDetected && (threadEx == null || threadEx is SimulationStopException))
        {
            outcome = SimulationOutcome.Stalled;
        }
        else if (threadEx is SimulationStopException stopEx)
        {
            outcome = stopEx.Reason.Contains("script called", StringComparison.OrdinalIgnoreCase)
                ? SimulationOutcome.StoppedByScript
                : SimulationOutcome.LimitReached;
        }
        else if (threadEx != null)
        {
            outcome = SimulationOutcome.ScriptException;
            exceptionText = threadEx.ToString();
            trace.Error($"Unhandled script exception: {threadEx.GetType().Name}: {threadEx.Message}");
        }
        else if (ctx.StopRequested)
        {
            outcome = (ctx.StopReason?.Contains("script called", StringComparison.OrdinalIgnoreCase) == true)
                ? SimulationOutcome.StoppedByScript
                : SimulationOutcome.LimitReached;
        }

        var time = ctx.Record.Close(outcome, threadEx is not (null or SimulationStopException) ? $"{threadEx.GetType().Name}: {threadEx.Message}" : ctx.StopReason, ledToTheEnd);
        ctx.Record.CloseFile();
        trace.Flush();
        exceptionText = exceptionText == null ? null : trace.Redact(exceptionText);

        return new SimulationReport
        {
            ScriptPath = scriptFullPath,
            ScenarioName = scenario.Name,
            Seed = seed,
            Outcome = outcome,
            StopReason = ctx.StopReason,
            ExceptionText = exceptionText,
            CompileDuration = compileResult.Elapsed,
            RealDuration = session.CurrentActiveRealDuration(clock),
            VirtualDuration = TimeSpan.FromMilliseconds(clock.NowMs - clock.StartMs),
            Time = time,
            RestsOn = ctx.World.RestsOn.Report(ctx.World.Deaths > 0),
            Fought = [.. ctx.World.Fought.OrderBy(f => f.Map, StringComparer.Ordinal).ThenBy(f => f.Monster, StringComparer.Ordinal)],
            ShopsOpened = [.. ctx.World.ShopsOpened.Order()],
            LedToIt = ctx.Record.Incidents,
            TimelineFilePath = account.IsMain ? options.TimelineOutputPath : null,
            TimelineEvents = ctx.Record.FileEvents,
            TimelineCut = ctx.Record.FileCut,
            NeverEnds = outcome == SimulationOutcome.Stalled ? ctx.NeverEnds : null,
            SaidBeforeStop = ctx.SaidBeforeStop,
            StuckOn = outcome == SimulationOutcome.Stalled ? ctx.StuckOn : null,
            CutByRealTime = cutByRealTime ?? clock.CutByRealTime,
            TotalApiCalls = trace.TotalApiCalls,
            Kills = ctx.World.Kills,
            XpGained = ctx.World.XpGained,
            Deaths = ctx.World.Deaths,
            PvpMatchesWon = ctx.World.PvpMatchesWon,
            PvpRewardsGiven = ctx.World.PvpRewardsGiven,
            DropsPicked = ctx.World.DropsPicked,
            QuestsAccepted = ctx.World.QuestsAcceptedCount,
            QuestsCompleted = ctx.World.QuestsCompletedCount,
            MapsVisited = ctx.World.MapsVisited.OrderBy(m => m).ToList(),
            SynthesizedMaps = ctx.World.SynthesizedMapsVisited.OrderBy(m => m).ToList(),
            KillsByMonster = new Dictionary<string, int>(ctx.World.KillsByMonster),
            CombatDuration = TimeSpan.FromMilliseconds(ctx.World.CombatMs),
            KpmByMonster = ctx.World.KpmByMonster(),
            DropsByItem = new Dictionary<string, int>(ctx.World.DropsByItem),
            ServerMessages = new Dictionary<string, int>(ctx.World.ServerMessagesSent),
            InjectedFaults = new List<string>(ctx.World.InjectedFaults),
            QuestTurnIns = new Dictionary<int, int>(ctx.World.QuestTurnIns),
            InitialState = initialSnapshot,
            FinalState = ctx.World.Snapshot(),
            MissingUnlockItems = ctx.World.MissingUnlockItems(),
            EndScenario = ctx.World.ExportScenario(Path.GetFileNameWithoutExtension(scriptFullPath)),
            SynthesizedData = trace.Synthesized.Values.OrderBy(s => s.FirstVirtualMs).ToList(),
            BlockedNetworkCalls = folders.Sandbox.BlockedCallsOf(slot),
            UnimplementedCalls = trace.Unimplemented.ToDictionary(k => k.Key, k => k.Value),
            TopApiCalls = trace.CallCounts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(25).ToDictionary(k => k.Key, k => k.Value),
            ScriptLogs = trace.ScriptLog.ToList(),
            Warnings = trace.Warnings.ToList(),
            RecentTimeline = trace.RecentTimeline.ToList(),
            TraceFilePath = account.TracePath,
            DataInfo = dataInfo,
            CboInfo = ctx.World.CboSummary(),
            ScenarioProblems = [.. ctx.ScenarioProblems],
            OptionsWithoutEffect = OptionEffects.Without(ctx),
            StartUtc = clock.Epoch,
            StartFromPcClock = scenario.StartAtCurrentTime,
            ServerResets = ctx.World.ServerResetsApplied,
            CalendarInfo = scenario.Boosts.AeCalendarServerBoosts
                ? ctx.Calendar is { } cal
                    ? $"{ctx.CalendarPath} (fetched {cal.FetchedUtc:yyyy-MM-dd}, fingerprint {cal.Fingerprint()})"
                    : $"enabled but not found ({ctx.CalendarPath})"
                : null,
            CalendarBoosts = ctx.World.CalendarBoostLog.ToList(),
            ClassData = [.. ctx.World.ClassDataLog.Select(l => new ClassDataLine(l.Class, l.Source.FromSampler, l.Source.Description))],
            MonsterData = [.. ctx.World.MonsterDataLog.Select(kv => new MonsterDataLine(kv.Key.Quantity, kv.Key.Source, [.. kv.Value]))],
            ServersInfo = ctx.ServersUsed ? ctx.ServersInfo : null
        };
    }

    /// <summary>Waits for the script thread to end, for at most <paramref name="graceMs"/> of real time in which its account has the turn.</summary>
    private static bool WaitForEnd(ManualResetEventSlim done, double graceMs, SimClock clock)
    {
        if (!clock.Timeline.Shared)
            return done.Wait((int)graceMs);
        for (var waitedMs = 0.0; waitedMs < graceMs;)
        {
            var start = Stopwatch.GetTimestamp();
            if (done.Wait(20))
                return true;
            if (clock.HasTurn)
                waitedMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        return false;
    }

    /// <summary>Closes the timeline file on every way out of a run.</summary>
    private sealed class RecordFile(RunRecorder record) : IDisposable
    {
        public void Dispose() => record.CloseFile();
    }

    /// <summary>
    /// Writes the run's CBO_Storage(&lt;username&gt;).txt into its private options folder. CoreBots reads it, and migrates old
    /// keys into it, as it does the real file. Nothing outside that folder is written.
    /// </summary>
    private static void WriteCboFile(SimContext ctx, ScriptFolders folders)
    {
        if (!CboSettings.IsGiven(ctx.Scenario))
            return;
        var problems = new List<string>();
        var lines = CboSettings.Resolve(ctx.Scenario, problems);
        foreach (var problem in problems)
            ctx.World.AddScenarioProblem(problem);
        ctx.CboLines = lines;
        var name = $"CBO_Storage({ctx.World.Username}).txt";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ctx.World.AddScenarioProblem("The scenario's player name cannot be part of a file name, so no CBO file was written: CoreBots runs with its defaults.");
            return;
        }
        File.WriteAllLines(Path.Combine(folders.Options, name), lines);
        ctx.Trace.Info($"CoreBots settings: {lines.Count} lines in the run's private CBO file.");
    }

    private ScriptCompiler GetCompiler(bool useVirtualTime, IReadOnlyList<string>? includeRoots)
    {
        var roots = (includeRoots ?? Array.Empty<string>())
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var key = $"{useVirtualTime}|{string.Join(";", roots)}";
        return _compilers.GetOrAdd(key, _ => new ScriptCompiler(_installation, new CompilerSettings
        {
            UseVirtualTime = useVirtualTime,
            IncludeRoots = roots
        }));
    }

    private static Assembly LoadUnitsIntoContext(IReadOnlyList<CompiledUnit> units, CompiledUnit mainUnit, SimScriptLoadContext loadContext)
    {
        Assembly? mainAssembly = null;
        foreach (var unit in units)
        {
            var asm = loadContext.LoadUnit(unit.Image, unit.Pdb);
            if (unit == mainUnit)
                mainAssembly = asm;
        }
        return mainAssembly ?? throw new InvalidOperationException("Failed to load main compiled script assembly.");
    }

    private static IScriptInterface BuildBotProxy(SimContext ctx)
    {
        var hub = ctx.Proxies;
        var botHandler = new BotApi(ctx);
        var killHandler = new KillApi(ctx);
        var combatHandler = new CombatApi(ctx);
        var monstersHandler = new MonstersApi(ctx);

        var configHandler = new ConfigApi(ctx);

        botHandler.Flash = hub.Create<IFlashUtil>(new FlashApi(ctx), "Bot.Flash");
        botHandler.Manager = hub.Create<IScriptStatus>(new ManagerApi(ctx), "Bot.Manager");
        botHandler.Stats = hub.Create<IScriptBotStats>(new StatsApi(ctx), "Bot.Stats");
        botHandler.Self = hub.Create<IScriptSelfAuras>(new AurasApi(ctx, self: true), "Bot.Self");
        botHandler.Target = hub.Create<IScriptTargetAuras>(new AurasApi(ctx, self: false), "Bot.Target");
        botHandler.UltraBossHelper = hub.Create<IUltraBossHelper>(new UltraBossHelperApi(ctx), "Bot.UltraBossHelper");
        botHandler.Combat = hub.Create<IScriptCombat>(combatHandler, "Bot.Combat");
        botHandler.Kill = hub.Create<IScriptKill>(killHandler, "Bot.Kill");
        botHandler.Hunt = hub.Create<IScriptHunt>(new HuntApi(ctx, killHandler, combatHandler, monstersHandler), "Bot.Hunt");
        botHandler.Drops = hub.Create<IScriptDrop>(new DropsApi(ctx), "Bot.Drops");
        botHandler.Events = hub.Create<IScriptEvent>(new EventsApi(ctx), "Bot.Events");
        botHandler.Reputation = hub.Create<IScriptFaction>(new ReputationApi(ctx), "Bot.Reputation");
        botHandler.House = hub.Create<IScriptHouseInv>(new HouseInvApi(ctx), "Bot.House");
        botHandler.Inventory = hub.Create<IScriptInventory>(new InventoryApi(ctx), "Bot.Inventory");
        botHandler.TempInv = hub.Create<IScriptTempInv>(new TempInvApi(ctx), "Bot.TempInv");
        botHandler.Bank = hub.Create<IScriptBank>(new BankApi(ctx), "Bot.Bank");
        botHandler.InvHelper = hub.Create<IScriptInventoryHelper>(new InvHelperApi(ctx), "Bot.InvHelper");
        botHandler.Lite = hub.Create<IScriptLite>(new LiteApi(ctx), "Bot.Lite");
        botHandler.Options = hub.Create<IScriptOption>(new OptionsApi(ctx), "Bot.Options");
        botHandler.Map = hub.Create<IScriptMap>(new MapApi(ctx), "Bot.Map");
        botHandler.Monsters = hub.Create<IScriptMonster>(monstersHandler, "Bot.Monsters");
        botHandler.Player = hub.Create<IScriptPlayer>(new PlayerApi(ctx), "Bot.Player");
        botHandler.Quests = hub.Create<IScriptQuest>(new QuestsApi(ctx), "Bot.Quests");
        botHandler.Send = hub.Create<IScriptSend>(new SendApi(ctx), "Bot.Send");
        botHandler.Shops = hub.Create<IScriptShop>(new ShopsApi(ctx), "Bot.Shops");
        botHandler.Skills = hub.Create<IScriptSkill>(new SkillsApi(ctx), "Bot.Skills");
        botHandler.Wait = hub.Create<IScriptWait>(new WaitApi(ctx), "Bot.Wait");
        botHandler.Servers = hub.Create<IScriptServers>(new ServersApi(ctx), "Bot.Servers");
        botHandler.Handlers = hub.Create<IScriptHandlers>(new HandlersApi(ctx), "Bot.Handlers");
        botHandler.Accounts = hub.Create<IScriptAccounts>(new AccountsApi(ctx), "Bot.Accounts");
        botHandler.Boosts = hub.Create<IScriptBoost>(new BoostsApi(ctx), "Bot.Boosts");
        botHandler.Config = hub.Create<IScriptOptionContainer>(configHandler, "Bot.Config");

        return hub.Create<IScriptInterface>(botHandler, "Bot");
    }

    private static (Type Type, MethodInfo Method)? FindScriptMain(Assembly assembly)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        foreach (var type in assembly.GetTypes())
        {
            if (type.IsAbstract || type.IsInterface)
                continue;
            var method = type.GetMethods(Flags)
                .FirstOrDefault(m => m.Name == "ScriptMain" && m.GetParameters().Length == 1);
            if (method != null)
                return (type, method);
        }

        return null;
    }

    private static (object Instance, MethodInfo Method) CreateScriptInstance(Assembly assembly, SimContext ctx)
    {
        var found = FindScriptMain(assembly)
                    ?? throw new InvalidOperationException("No class with a ScriptMain(IScriptInterface) method was found in the compiled script.");

        var (type, method) = found;
        var instance = Activator.CreateInstance(type)
                       ?? throw new InvalidOperationException($"Failed to instantiate script class {type.FullName}.");

        PopulateScriptConfig(type, instance, ctx);
        return (instance, method);
    }

    private static void PopulateScriptConfig(Type scriptType, object scriptInstance, SimContext ctx)
    {
        var configState = ProxyHub.GetState(ctx.Bot is IScriptInterface b ? b.Config : null);
        if (configState?.Handler is not ConfigApi config)
            return;

        foreach (var (memberName, isPrimary, opt) in DiscoverScriptOptions(scriptType, scriptInstance))
        {
            if (isPrimary)
            {
                if (!config.Options.Contains(opt))
                    config.Options.Add(opt);
            }
            else
            {
                if (!config.MultipleOptions.TryGetValue(memberName, out var list))
                    config.MultipleOptions[memberName] = list = new List<IOption>();
                if (!list.Contains(opt))
                    list.Add(opt);
                opt.Category = memberName.Replace('_', ' '); // as Skua's loader (ScriptManager.LoadScriptConfig); the merge scripts look for "Generic"
            }

            if (!config.OptionValues.ContainsKey(opt))
                config.OptionValues[opt] = opt.DefaultValue?.ToString() ?? "";
        }
    }

    private static string? ExtractOptionsStorage(Type scriptType, object scriptInstance)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var field = scriptType.GetField("OptionsStorage", Flags);
        if (field?.FieldType == typeof(string))
            return field.GetValue(field.IsStatic ? null : scriptInstance) as string;

        var prop = scriptType.GetProperty("OptionsStorage", Flags);
        if (prop?.PropertyType == typeof(string) && prop.GetIndexParameters().Length == 0 && prop.GetMethod is { } getter)
            return prop.GetValue(getter.IsStatic ? null : scriptInstance) as string;

        return null;
    }

    private static IEnumerable<(string MemberName, bool IsPrimary, IOption Option)> DiscoverScriptOptions(Type scriptType, object scriptInstance)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var members = new List<(string Name, bool IsPrimary, IEnumerable<IOption> List)>();

        object? ReadMemberValue(string memberName)
        {
            var f = scriptType.GetField(memberName, Flags | BindingFlags.IgnoreCase);
            if (f != null)
                return f.GetValue(f.IsStatic ? null : scriptInstance);

            var p = scriptType.GetProperty(memberName, Flags | BindingFlags.IgnoreCase);
            if (p != null && p.GetIndexParameters().Length == 0 && p.CanRead && p.GetMethod is { } getter)
                return p.GetValue(getter.IsStatic ? null : scriptInstance);

            return null;
        }

        // Real Skua convention: `public string[] MultiOptions = { "Generic", "Select" };`
        // When present, Skua uses the exact category list & order declared in MultiOptions.
        var declaredMultiOptions = new List<string>();
        try
        {
            if (ReadMemberValue("MultiOptions") is IEnumerable<string> multiNames)
            {
                foreach (var n in multiNames)
                {
                    if (!string.IsNullOrWhiteSpace(n))
                        declaredMultiOptions.Add(n.Trim());
                }
            }
        }
        catch { }

        if (declaredMultiOptions.Count > 0)
        {
            // Keep primary Options first if the script also declares it outside MultiOptions
            if (!declaredMultiOptions.Any(m => string.Equals(m, "Options", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    if (ReadMemberValue("Options") is IEnumerable<IOption> primaryOpts)
                        members.Add(("Options", true, primaryOpts));
                }
                catch { }
            }

            foreach (var catName in declaredMultiOptions)
            {
                try
                {
                    if (ReadMemberValue(catName) is IEnumerable<IOption> catOpts)
                        members.Add((catName, false, catOpts));
                }
                catch { }
            }
        }
        else
        {
            void TryCollectMember(string name, Func<object?> getter)
            {
                try
                {
                    var val = getter();
                    if (val is IEnumerable<IOption> opts)
                    {
                        members.Add((name, string.Equals(name, "Options", StringComparison.OrdinalIgnoreCase), opts));
                    }
                    else if (val is System.Collections.IDictionary dict)
                    {
                        foreach (System.Collections.DictionaryEntry entry in dict)
                        {
                            var key = entry.Key?.ToString();
                            if (!string.IsNullOrWhiteSpace(key) && entry.Value is IEnumerable<IOption> catOpts)
                                members.Add((key, false, catOpts));
                        }
                    }
                }
                catch { }
            }

            static bool IsOptionCollectionType(Type t) =>
                typeof(IEnumerable<IOption>).IsAssignableFrom(t) ||
                (typeof(System.Collections.IDictionary).IsAssignableFrom(t) &&
                 t.IsGenericType &&
                 t.GetGenericArguments().Length == 2 &&
                 t.GetGenericArguments()[0] == typeof(string) &&
                 typeof(IEnumerable<IOption>).IsAssignableFrom(t.GetGenericArguments()[1]));

            foreach (var field in scriptType.GetFields(Flags))
            {
                if (field.Name.Contains('<') || !IsOptionCollectionType(field.FieldType))
                    continue;
                TryCollectMember(field.Name, () => field.GetValue(field.IsStatic ? null : scriptInstance));
            }

            foreach (var prop in scriptType.GetProperties(Flags))
            {
                if (prop.GetIndexParameters().Length > 0 || !prop.CanRead || !IsOptionCollectionType(prop.PropertyType))
                    continue;
                if (prop.GetMethod is not { } getter)
                    continue;
                TryCollectMember(prop.Name, () => prop.GetValue(getter.IsStatic ? null : scriptInstance));
            }
        }

        foreach (var group in members.OrderByDescending(m => m.IsPrimary))
        {
            foreach (var opt in group.List)
            {
                if (opt != null)
                    yield return (group.Name, group.IsPrimary, opt);
            }
        }
    }

    private static ScriptOptionDescriptor CreateOptionDescriptor(string category, IOption opt, bool isHeader = false)
    {
        var type = opt.Type;
        var isEnum = !isHeader && (type?.IsEnum == true || opt.DefaultValue is Enum);
        var allowed = isEnum && type?.IsEnum == true ? (IReadOnlyList<string>)Enum.GetNames(type) : Array.Empty<string>();
        var valueType = isHeader
            ? "Header"
            : isEnum
                ? "Enum"
                : type?.FullName ?? opt.DefaultValue?.GetType().FullName ?? "System.String";

        return new ScriptOptionDescriptor(
            category,
            opt.Name ?? "",
            string.IsNullOrWhiteSpace(opt.DisplayName) ? opt.Name ?? "" : opt.DisplayName,
            opt.Description ?? "",
            valueType,
            isHeader ? null : ToSafeScalarDefault(opt.DefaultValue, type),
            allowed,
            isHeader);
    }

    private static object? ToSafeScalarDefault(object? value, Type? declaredType)
    {
        if (value == null)
            return null;
        if (declaredType?.IsEnum == true || value is Enum)
            return value.ToString();
        return value switch
        {
            bool or int or long or float or double or decimal or string => value,
            _ => value.ToString()
        };
    }

    public string? FindDefaultGameDataPath()
    {
        var candidates = new List<string>
        {
            Path.Combine(Directory.GetCurrentDirectory(), "data", "gamedata.json"),
            Path.Combine(AppContext.BaseDirectory, "data", "gamedata.json")
        };

        var cur = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && cur != null; i++, cur = cur.Parent)
            candidates.Add(Path.Combine(cur.FullName, "data", "gamedata.json"));

        candidates.Add(Path.Combine(_installation.UserDataDirectory, "SkuaSim", "gamedata.json"));
        // A file being replaced at this moment is still the one to read, not a reason to take the next.
        return candidates.FirstOrDefault(GameDataCatalog.IsLiveFile);
    }

    /// <summary>
    /// Where the local AE calendar snapshot lives: next to the default gamedata.json (normally the workspace
    /// "data\" folder), else "data\ae_calendar.json" under the current directory.
    /// </summary>
    public string FindDefaultCalendarPath()
    {
        var gameData = FindDefaultGameDataPath();
        var dir = gameData != null ? Path.GetDirectoryName(gameData)! : Path.Combine(Directory.GetCurrentDirectory(), "data");
        return Path.Combine(dir, AeCalendar.DefaultFileName);
    }

    /// <summary>Where the local AQW server list lives: next to the AE calendar (normally the workspace "data\" folder).</summary>
    public string FindDefaultServersPath() =>
        Path.Combine(Path.GetDirectoryName(FindDefaultCalendarPath())!, AqwServerList.DefaultFileName);

    /// <summary>
    /// Skua's skill rotations files in priority order: the user's edits (UserAdvancedSkills.json), then the downloaded
    /// AdvancedSkills.json (data folder, else Scripts\Skills\).
    /// </summary>
    public static IReadOnlyList<string> DefaultAdvancedSkillsPaths(SkuaInstallation installation) =>
    [
        Path.Combine(installation.UserDataDirectory, DataSnapshot.UserAdvancedSkillsFileName),
        Path.Combine(installation.UserDataDirectory, DataSnapshot.AdvancedSkillsFileName),
        Path.Combine(installation.ScriptsDirectory, "Skills", DataSnapshot.AdvancedSkillsFileName)
    ];

    private sealed class SimScriptLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, Assembly> _units = new(StringComparer.OrdinalIgnoreCase);

        public SimScriptLoadContext() : base("SkuaSimRun", isCollectible: true) { }

        public Assembly LoadUnit(byte[] pe, byte[]? pdb)
        {
            using var peStream = new MemoryStream(pe);
            using var pdbStream = pdb != null ? new MemoryStream(pdb) : null;
            var asm = LoadFromStream(peStream, pdbStream);
            var name = asm.GetName().Name;
            if (!string.IsNullOrEmpty(name))
                _units[name] = asm;
            return asm;
        }

        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name != null && _units.TryGetValue(assemblyName.Name, out var unit) ? unit : null;
    }
}
