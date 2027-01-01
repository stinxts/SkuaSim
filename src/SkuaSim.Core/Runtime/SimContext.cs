using System.Reflection;
using System.Text.Json;
using SkuaSim.Core.Data;
using SkuaSim.Core.Proxies;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>
/// State of one account of a simulation run (most runs have one): clock, trace, world, data catalog, proxies and stop control.
/// </summary>
public sealed class SimContext
{
    private long _lastApiActivityTicks = DateTime.UtcNow.Ticks;
    private int _postStopMainThreadCalls;

    public SimContext(Scenario scenario, GameDataCatalog catalog, SimClock clock, SimulationTrace trace, int seed, string skuaFlavor,
        int account = RunEvent.FirstActor, IReadOnlyList<string>? accountNames = null, SimRooms? rooms = null)
    {
        Rooms = rooms ?? new SimRooms(seed);
        Account = account;
        AccountNames = accountNames ?? [scenario.Player.Username];
        Scenario = scenario;
        Catalog = catalog;
        Clock = clock;
        Trace = trace;
        Seed = seed;
        CombatRng = Stream(RngDomains.Combat);
        MonsterRng = Stream(RngDomains.Monsters);
        DropRng = Stream(RngDomains.Drops);
        QuestRng = Stream(RngDomains.Quests);
        RoomRng = Stream(RngDomains.Rooms);
        ProcRng = Stream(RngDomains.Procs);
        AllyRng = Stream(RngDomains.Allies);
        SkuaFlavor = skuaFlavor;
        clock.Context = this;
        Record = new RunRecorder(this);
        Proxies = new ProxyHub(this);
        World = new SimWorld(this);
        return;

        Random Stream(string domain) => new(StableHash.Of(seed, RngDomains.Of(account, domain)));
    }

    /// <summary>The number of the character among the accounts of the run; 1 is the main one, and the only one of most runs.</summary>
    public int Account { get; }

    /// <summary>The characters' names of all accounts of the run, in account order.</summary>
    internal IReadOnlyList<string> AccountNames { get; }

    /// <summary>The rooms of the run, shared by its accounts.</summary>
    public SimRooms Rooms { get; }

    public Scenario Scenario { get; }
    public GameDataCatalog Catalog { get; }
    public SimClock Clock { get; }
    public SimulationTrace Trace { get; }
    public int Seed { get; }

    // One random stream per domain (StableHash.Of(seed, domain)): a change in how many rolls one domain makes (e.g. a new
    // combat roll) never shifts the luck of another (the drops). All sim randomness goes through these; never new Random().
    /// <summary>The player's own rolls: damage tick crit and variance, combat heal (sustain).</summary>
    public Random CombatRng { get; }
    /// <summary>Monster attacks on the player: evasion and damage variance.</summary>
    public Random MonsterRng { get; }
    /// <summary>Monster drops (scenario, captured and synthesized), in kill order.</summary>
    public Random DropRng { get; }
    /// <summary>Quest reward rates rolled at turn-in.</summary>
    public Random QuestRng { get; }
    /// <summary>Room number of a join without one.</summary>
    public Random RoomRng { get; }
    /// <summary>Class effect proc chances (spec <c>ProcChance</c> predicates), so procs never shift the combat rolls.</summary>
    public Random ProcRng { get; }
    /// <summary>What the player's skills give other accounts and put on a monster for them, so his own luck never depends on company.</summary>
    public Random AllyRng { get; }
    /// <summary>Class mechanics specs (data\aqw_class_specs.json or the snapshot copy); null when none is available.</summary>
    public SkuaSim.Core.Data.ClassSpecsFile? ClassSpecs { get; set; }
    /// <summary>Class name → category from the AQW Wiki class catalog (data\aqw_classes.json or the snapshot copy); null when none is available.</summary>
    public ClassCategoryIndex? ClassCategories { get; set; }
    /// <summary>The AQW Wiki class catalog (clone groups, <see cref="World.ClassClones"/>); null when the file is missing: no clone sharing.</summary>
    public SkuaSim.Core.Data.AqwClassCatalog? ClassCatalog { get; set; }
    /// <summary>The ping behind the captured attack paces; used only with a simulated ping (world.pingMs).</summary>
    public World.CapturePing CapturePing { get; set; } = new(null);
    /// <summary>Simulates the ping that the class was captured with instead of <c>world.pingMs</c> (class-accuracy).</summary>
    public bool PingAtCapture { get; set; }
    /// <summary>With <see cref="PingAtCapture"/>: the ping the compared real room ran at, when its own round trips were measured. The captured pace keeps its own ping (<see cref="CapturePing"/>).</summary>
    public int? RoomPingMs { get; set; }
    public string SkuaFlavor { get; }
    public ProxyHub Proxies { get; }
    public SimWorld World { get; }
    /// <summary>What happened in the run and where its time went.</summary>
    public RunRecorder Record { get; }

    /// <summary>Local AE calendar snapshot (only loaded when the scenario enables calendar server boosts).</summary>
    /// <summary>Skua's class skill rotations (UserAdvancedSkills.json, AdvancedSkills.json), from the install or the snapshot.</summary>
    public SkuaSim.Core.World.AdvancedSkillSets AdvancedSkills { get; set; } = SkuaSim.Core.World.AdvancedSkillSets.Empty;
    /// <summary>The scenario's own rotations; they win over <see cref="AdvancedSkills"/>.</summary>
    public SkuaSim.Core.World.ScenarioRotations ScenarioRotations { get; set; } = SkuaSim.Core.World.ScenarioRotations.None;
    public AeCalendar? Calendar { get; set; }
    public string? CalendarPath { get; set; }

    /// <summary>AQW server list served by Bot.Servers (scenario "servers", else servers.json, else a synthesized stand-in).</summary>
    public List<ServerSetup> Servers { get; set; } = AqwServerList.SynthesizedFallback();
    /// <summary>Where <see cref="Servers"/> came from, for the report.</summary>
    public string ServersInfo { get; set; } = "synthesized";
    /// <summary>True when <see cref="Servers"/> is the invented stand-in (reported as synthesized when a script uses it).</summary>
    public bool ServersSynthesized { get; set; } = true;
    /// <summary>Set once the script read the server list or named a server (the report shows the list's source then).</summary>
    public bool ServersUsed { get; private set; }

    /// <summary>Marks the server list as used by the script; reports the stand-in as synthesized the first time.</summary>
    public void NoteServersUsed()
    {
        if (ServersUsed)
            return;
        ServersUsed = true;
        if (ServersSynthesized)
            Trace.Synthesize("servers", "Bot.Servers served an invented AQW server list (no servers.json; run 'skuasim servers-update', or set \"servers\" in the scenario).");
    }

    /// <summary>The root IScriptInterface proxy handed to the script.</summary>
    public object? Bot { get; set; }
    public ProxyState? EventsState { get; set; }
    public ProxyState? OptionsState { get; set; }
    public string? LoadedScriptPath { get; set; }

    /// <summary>The lines of the run's CBO file (scenario <c>cbo</c>/<c>cboFile</c>), null when the scenario gives none.</summary>
    public List<string>? CboLines { get; set; }

    /// <summary>Things wrong with the scenario itself (report section "Scenario Problems"), in the order found.</summary>
    public List<string> ScenarioProblems { get; } = new();

    /// <summary>State of Bot.Lite (values the script set).</summary>
    public ProxyState? LiteState { get; set; }
    public Dictionary<string, List<(string Cell, string MonsterName)>> ScriptMonsterHints { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<int, List<string>> ScriptShopHints { get; } = new();
    // Items the script and its libraries kill monsters for, by the text of their calls: "map|item".
    private readonly HashSet<string> _huntedItems = new(StringComparer.OrdinalIgnoreCase);

    internal void AddHuntedItem(string map, string item) => _huntedItems.UnionWith([$"{map.Split('-')[0]}|{item}", "*|" + item]);

    /// <summary>Whether a kill call of the script names the item on this map (null: on any); a call that names no map counts for every map.</summary>
    internal bool IsHunted(string? map, string item) => map == null ? _huntedItems.Contains("*|" + item) : _huntedItems.Contains($"{map.Split('-')[0]}|{item}") || _huntedItems.Contains("|" + item);

    public volatile bool StopRequested;
    public volatile bool CleanupPhase;
    public string? StopReason { get; private set; }
    /// <summary>The last thing the script logged before the stop was asked for, so before its cleanup.</summary>
    internal string? SaidBeforeStop { get; private set; }

    /// <summary>Why the Skua call that runs now can never end; null while it can.</summary>
    public string? NeverEnds { get; set; }

    /// <summary>What a run without progress was at when the watchdog stopped it: who keeps killing the character, or what the script still wants.</summary>
    internal string? StuckOn { get; private set; }

    public DateTime LastApiActivityUtc => new(Interlocked.Read(ref _lastApiActivityTicks), DateTimeKind.Utc);

    public void NoteApiActivity() => Interlocked.Exchange(ref _lastApiActivityTicks, DateTime.UtcNow.Ticks);

    // ------------------------------------------------------------ No-progress watchdog
    private const long ProgressCheckIntervalMs = 30_000;
    private long _nextProgressCheckMs;
    private long _lastProgressMs;
    private long? _progressSignature;
    private Dictionary<string, long>? _callCountsAtLastProgress;

    /// <summary>True when the run was stopped by the no-progress watchdog (outcome Stalled).</summary>
    public bool StallDetected { get; private set; }

    /// <summary>
    /// Called by the main thread every time virtual time advances. Every 30 virtual seconds it compares the
    /// world's progress fingerprint; if it stays identical for Limits.MaxNoProgressMinutes it stops the run as
    /// Stalled and names the API calls the script kept repeating. Driven only by virtual time, so it is deterministic.
    /// </summary>
    internal void CheckProgress(long nowMs)
    {
        var limitMinutes = Scenario.Limits.MaxNoProgressMinutes;
        if (limitMinutes <= 0 || StopRequested || nowMs < _nextProgressCheckMs)
            return;
        _nextProgressCheckMs = nowMs + ProgressCheckIntervalMs;

        var signature = World.ProgressSignature();
        if (_progressSignature != signature)
        {
            _progressSignature = signature;
            _lastProgressMs = nowMs;
            _callCountsAtLastProgress = new Dictionary<string, long>(Trace.CallCounts);
            return;
        }

        var idleMs = nowMs - _lastProgressMs;
        if (idleMs < limitMinutes * 60_000)
            return;

        var baseline = _callCountsAtLastProgress ?? new Dictionary<string, long>();
        var repeated = Trace.CallCounts
            .Select(kv => (Name: kv.Key, Delta: kv.Value - baseline.GetValueOrDefault(kv.Key)))
            .Where(x => x.Delta > 0)
            .OrderByDescending(x => x.Delta)
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .Take(5)
            .Select(x => $"{x.Name} x{x.Delta:N0}")
            .ToList();

        var message =
            $"no progress for {limitMinutes:0.#} virtual minutes (level, XP, gold, items, quests and reputation unchanged since {Clock.Format(_lastProgressMs)}, map '{World.MapName}', cell '{World.Cell}'). " +
            $"Most repeated API calls since then: {(repeated.Count > 0 ? string.Join(", ", repeated) : "none")}. " +
            "This is most likely an infinite loop; if the script legitimately waits this long, raise limits.maxNoProgressMinutes (0 disables).";
        StallDetected = true;
        StuckOn = Record.StuckOn(_lastProgressMs);
        Trace.Warn("Stalled: " + message);
        RequestStop(message);
    }

    public void RequestStop(string reason)
    {
        if (StopRequested)
            return;
        StopReason = reason;
        SaidBeforeStop = Trace.LastScriptLog();
        Interlocked.Exchange(ref _postStopMainThreadCalls, 0);
        StopRequested = true;
        Trace.Info("Stop requested: " + reason);
        Clock.NotifyStopRequested();
    }

    /// <summary>
    /// Guards against scripts with loops that ignore Bot.ShouldExit (e.g., CoreStory.KillQuest's
    /// while(CurrentRequirements.Count > 0)) by allowing a small grace window to observe ShouldExit
    /// and then unwinding cleanly via SimulationStopException.
    /// </summary>
    internal void NotePostStopApiCall(string memberName)
    {
        if (!StopRequested || CleanupPhase || !Clock.IsMainThread)
            return;
        if (memberName.EndsWith(".ShouldExit", StringComparison.OrdinalIgnoreCase) ||
            memberName.EndsWith(".ScriptRunning", StringComparison.OrdinalIgnoreCase))
            return;

        if (Interlocked.Increment(ref _postStopMainThreadCalls) >= 40)
            ThrowIfStopping();
    }

    /// <summary>
    /// Throws <see cref="SimulationStopException"/> when the run is stopping (outside the ScriptStopping cleanup phase).
    /// Called from every time-advancing API (Sleep, waits, kills), which every script loop eventually reaches.
    /// </summary>
    public void ThrowIfStopping()
    {
        if (StopRequested && !CleanupPhase)
            throw new SimulationStopException(StopReason ?? "stop requested");
    }

    /// <summary>
    /// Raises an IScriptEvent event (e.g. "MonsterKilled") to every handler the script subscribed.
    /// Handler exceptions are recorded as warnings, like Skua which isolates event handlers.
    /// </summary>
    public List<object?> RaiseEvent(string eventName, params object?[] args)
    {
        var results = new List<object?>();
        if (EventsState == null || !EventsState.Events.TryGetValue(eventName, out var del) || del == null)
            return results;

        Trace.Info($"Event {eventName}({ArgFormatter.FormatArgs(args)}) -> {del.GetInvocationList().Length} handler(s)");
        EventDispatchDepth++;
        t_handlerDepth++;
        // The handler is the script's own code, also when the event comes in the middle of a Skua call.
        var main = Clock.IsMainThread;
        var outer = main ? Record.Enter(null) : default;
        try
        {
            foreach (var handler in del.GetInvocationList())
            {
                try
                {
                    results.Add(handler.DynamicInvoke(args));
                }
                catch (TargetInvocationException tie) when (tie.InnerException is SimulationStopException)
                {
                    throw tie.InnerException;
                }
                catch (TargetInvocationException tie)
                {
                    var inner = tie.InnerException ?? tie;
                    Trace.Warn($"Event handler for {eventName} threw {inner.GetType().Name}: {inner.Message}");
                }
            }
        }
        finally
        {
            EventDispatchDepth--;
            t_handlerDepth--;
            if (main)
                Record.Leave(outer);
        }
        return results;
    }

    /// <summary>
    /// &gt; 0 while script event handlers run. Bot.StopAsync from a handler only requests the stop (as in Skua, where
    /// handlers often wrap their body in try/catch); the script stops at its next API call or wait.
    /// </summary>
    public int EventDispatchDepth { get; private set; }

    [ThreadStatic] private static int t_handlerDepth;

    /// <summary>This thread runs a script's event handler (a background flow beside it does not).</summary>
    public bool InEventHandler => t_handlerDepth > 0;

    /// <summary>Bot.Wait's handler, for the waits inside the other fake APIs.</summary>
    internal Api.WaitApi? WaitHandler { get; set; }

    /// <summary>Reads a Bot.Options value (scenario override or simulator default).</summary>
    public T GetBotOption<T>(string name, T fallback)
    {
        if (OptionsState != null && OptionsState.Values.TryGetValue(name, out var value) && value is T typed)
            return typed;
        if (OptionsState?.Handler is IPropertyDefaults defaults && defaults.TryGetDefault(name, out var def) && def is T typedDefault)
            return typedDefault;
        return fallback;
    }

    /// <summary>A Bot.Lite flag a script turned on (false when it never did).</summary>
    public bool GetLiteFlag(string name) =>
        LiteState != null && (LiteState.Values.TryGetValue(name, out var v) && v is true ||
                              LiteState.Handler is Api.LiteApi lite && lite.SetValues.TryGetValue(name, out var set) && set is true);

    public static object? ConvertJson(JsonElement element, Type target)
    {
        try
        {
            if (target == typeof(string))
                return element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString();
            if (target.IsEnum)
                return Enum.Parse(target, element.ToString().Replace(' ', '_'), ignoreCase: true);
            return element.Deserialize(target, Scenario.JsonOptions);
        }
        catch
        {
            return ValueConverter.Convert(element.ToString(), target);
        }
    }
}

/// <summary>
/// Lenient value conversion used for option values (strings from scenarios/config to typed values).
/// </summary>
public static class ValueConverter
{
    public static object? Convert(object? value, Type target)
    {
        if (value == null)
            return target.IsValueType ? Activator.CreateInstance(target) : null;
        if (target.IsInstanceOfType(value))
            return value;

        var underlying = Nullable.GetUnderlyingType(target) ?? target;
        if (value is JsonElement je)
            return SimContext.ConvertJson(je, underlying);

        var text = value.ToString() ?? "";
        try
        {
            if (underlying == typeof(string))
                return text;
            if (underlying.IsEnum)
            {
                var normalized = string.Join(",", text.Split(',').Select(p => p.Trim().Replace(' ', '_')));
                return Enum.Parse(underlying, normalized, ignoreCase: true);
            }
            if (underlying == typeof(bool))
                return text == "1" || bool.Parse(text);
            return System.Convert.ChangeType(text, underlying, System.Globalization.CultureInfo.InvariantCulture);
        }
        catch
        {
            return underlying.IsValueType ? Activator.CreateInstance(underlying) : null;
        }
    }

    public static T Convert<T>(object? value) => (T)Convert(value, typeof(T))!;
}

/// <summary>
/// Domain names of a run's random streams (hashed with the seed by <see cref="StableHash.Of(int, string)"/>). Renaming
/// one changes that domain's luck for every seed, so treat them as data.
/// </summary>
public static class RngDomains
{
    public const string Combat = "combat";
    public const string Monsters = "monsters";
    public const string Drops = "drops";
    public const string Quests = "quests";
    public const string Rooms = "rooms";
    /// <summary>Class effect procs (spec <c>ProcChance</c>), Phase 1 stage B3.</summary>
    public const string Procs = "procs";
    /// <summary>Effects between players (World/SimWorld.PlayerEffects.cs).</summary>
    public const string Allies = "allies";
    /// <summary>The script's own randomness: <c>Bot.Random</c> and each <c>new Random()</c> (suffixed with its creation number).</summary>
    public const string Script = "script";

    /// <summary>The domain for one account of a run. The main account has the plain names, so its luck does not depend on the others being there.</summary>
    public static string Of(int account, string domain) =>
        account == RunEvent.FirstActor ? domain : $"account{account.ToString(System.Globalization.CultureInfo.InvariantCulture)}/{domain}";
}
