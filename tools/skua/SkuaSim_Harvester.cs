/*
name: SkuaSim Harvester
description: Visits the maps, shops and quests listed in a SkuaSim harvest plan so the SkuaSim Collector plugin records them (cells, monsters, official drop lists, shops, quests). Run it on every army client at the same time: they share one progress file and split the work. Always private rooms. It only fights to open rooms that must be cleared in order (option) and in drop-sampling mode; it never accepts or completes quests and never buys anything. Your character name is never written.
tags: skuasim, collector, data, harvest, army, tool
*/
//cs_include Scripts/CoreBots.cs
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Options;

/// <summary>
/// SkuaSim harvester, layer A (visits). Reads the plan written by <c>skuasim harvest-plan</c> and works through its stops:
/// join the map, walk its cells, request each monster's official drop list (the same request the Weekly/Merge generator
/// scripts send), load the listed shops and quests. The Collector plugin stays passive and records the answers.
/// Every client claims stops from one shared progress file (harvest_progress.json next to the plan), so any number of
/// clients split the plan, and stopping and starting again resumes where it was.
/// </summary>
public class SkuaSimHarvester
{
    public const string Version = "2";

    // Fights use CoreBots exactly like the other scripts: the account's CBO Solo class, its AdvancedSkills.json set and mode.
    private CoreBots Core => CoreBots.Instance;

    public string OptionsStorage = "SkuaSimHarvester";
    // Same pattern as CoreBots: Skua does not open the options window by itself; the script opens it unless "SkipOption" is on.
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<bool>("SkipOption", "Skip this window next time",
            "You will be able to return to this screen via [Scripts] -> [Edit Script Options] if you wish to change anything.", false),
        new Option<string>("PlanFile", "Plan file",
            "harvest_plan.json made by 'skuasim harvest-plan' (empty = %LOCALAPPDATA%\\SkuaSim Harvest\\harvest_plan.json, a folder cloud sync never touches).", ""),
        new Option<int>("MaxStops", "Stops per client", "How many stops this client does before it stops (0 = until the plan is done).", 0),
        new Option<int>("CellDwellMs", "Time per cell (ms)", "How long to stay in each cell so the monsters load.", 1000),
        new Option<int>("RequestGapMs", "Time between requests (ms)",
            "Pause after each drop-list, shop or quest request, to stay well below AQW's packet spam limit.", 1000),
        new Option<int>("MaxCellsPerMap", "Max cells per map", "Cells visited per map (cutscene and blank cells are skipped).", 40),
        new Option<bool>("ClearLockedRooms", "Clear rooms to move on",
            "When a map refuses a jump ahead (doomvault: \"No skipping ahead\"), kill the monsters of the current room and try again, with the equipped class. Gives up when they are too strong.", true),
        new Option<bool>("SampleDrops", "Sample drop rates (layer B)",
            "Instead of visiting, farm the plan's sample stops: each client kills one monster alone in a private room so the Collector measures its drop rates. Uses the equipped class.", false),
        new Option<string>("CollectorData", "Collector data file",
            "The SkuaSim Collector's gamedata.json (empty = <Skua folder>\\SkuaSim\\gamedata.json, where the plugin saves). " +
            "Sampling counts nothing itself: it stays on a monster until this file shows every item measured.", ""),
        new Option<int>("CheckMinutes", "Check the Collector every (min)",
            "How often sampling reads the Collector's data to see if the monster is done. Two checks in a row with no new " +
            "kill of the monster in the data end the stop (too strong, or the Collector is off or paused).", 2),
        new Option<bool>("PickUpDrops", "Pick up drops while sampling",
            "Off = reject drops (the Collector still counts them), so items never reach their max stack.", false),
    };

    private const string ProgressFileName = "harvest_progress.json";
    private static readonly TimeSpan StaleClaim = TimeSpan.FromMinutes(20);

    private IScriptInterface Bot = null!;
    private string _progressPath = "";
    // Unique per running script, not per process: VibeSkua 2 runs every client's script inside one process (all clients
    // shared "client-<pid>" and claimed the same stop). Never derived from the character name.
    private string _client = "";
    private readonly Random _rooms = new();
    private Mutex? _lock;
    private string _collectorData = "";
    private long _killGoal = 300, _dropGoal = 10;

    public void ScriptMain(IScriptInterface bot)
    {
        Bot = bot;
        _client = $"client-{Environment.ProcessId}-{Environment.CurrentManagedThreadId}-{new Random().Next(100_000, 999_999)}";
        if (!Bot.Player.LoggedIn)
        {
            Log("Log in first: the character must be in game.");
            return;
        }
        if (Bot.Config != null && !Bot.Config.Get<bool>("SkipOption"))
            Bot.Config.Configure();

        var planPath =(Bot.Config!.Get<string>("PlanFile") ?? "").Trim();
        if (planPath.Length == 0)
            planPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkuaSim Harvest", "harvest_plan.json");
        if (!File.Exists(planPath))
        {
            Log($"No plan at {planPath}. Make one with: skuasim harvest-plan");
            return;
        }
        var sampling = Bot.Config.Get<bool>("SampleDrops");
        var kind = sampling ? "sample" : "visit";
        var plan = JObject.Parse(File.ReadAllText(planPath));
        var stops = (plan["stops"] as JArray ?? new JArray()).OfType<JObject>()
            .Where(s => ((string?)s["kind"] ?? "visit") == kind).ToList();
        _killGoal = (long?)plan["killGoal"] ?? 300;
        _dropGoal = (long?)plan["dropGoal"] ?? 10;
        if (sampling)
        {
            _collectorData = (Bot.Config.Get<string>("CollectorData") ?? "").Trim();
            if (_collectorData.Length == 0)
                _collectorData = Path.Combine(Skua.Core.Models.ClientFileSources.SkuaDIR, "SkuaSim", "gamedata.json");
            if (!File.Exists(_collectorData))
            {
                Log($"No Collector data at {_collectorData}: sampling needs the SkuaSim Collector plugin on (it decides when a monster is done). " +
                    "Set 'Collector data file' if it saves elsewhere.");
                return;
            }
        }
        _progressPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(planPath))!, ProgressFileName);
        _lock = new Mutex(false, @"Local\SkuaSimHarvester");

        var maxStops = Bot.Config.Get<int>("MaxStops");
        Log($"v{Version}: {(sampling ? "drop sampling" : "visits")}, {stops.Count} stop(s) in the plan, progress in {_progressPath}.");
        Core.SetOptions(); // loads the account's CBO (classes, use modes) and the usual CoreBots client options (skip cutscenes...)
        var done = 0;
        try
        {
            while (!Bot.ShouldExit && (maxStops <= 0 || done < maxStops))
            {
                JObject? stop;
                try { stop = Claim(stops); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Log($"Progress file busy ({ex.Message}); trying again in 5 s.");
                    Bot.Sleep(5000);
                    continue;
                }
                if (stop == null)
                {
                    Log("Nothing left to claim: every stop of this plan is done, failed or being worked on by another client. " +
                        "This is the end of the plan, not an error: run HarvestPlan.bat for the next round (sample stops that still " +
                        "need kills come back with new keys; maps visited since then add new sample targets), then start again.");
                    break;
                }
                var key = (string)stop["key"]!;
                try
                {
                    var (status, note) = sampling ? Sample(stop) : Visit(stop);
                    Finish(key, status, note);
                    Log($"{key}: {status} — {note}");
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not ThreadInterruptedException)
                {
                    Log($"{key}: failed — {ex.GetType().Name}: {ex.Message}");
                    try { Finish(key, "failed", "error: " + ex.Message); }
                    catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException)
                    {
                        Log($"Could not write the progress file ({ex2.Message}); this stop stays claimed and is retried after 20 min.");
                    }
                }
                done++;
            }
            Release();
            var summary = Read(p => p.Properties().GroupBy(x => (string?)x.Value["status"] ?? "?")
                .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} {g.Key}").ToList());
            Log($"This client did {done} stop(s). Plan: {stops.Count} stop(s); {string.Join(", ", summary)}.");
        }
        finally
        {
            try { Release(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"Could not release claims: {ex.Message}"); }
            _lock.Dispose();
            _lock = null;
            Core.SetOptions(false);
        }
    }

    private (string Status, string Note) Visit(JObject stop)
    {
        var notes = new List<string>();
        var map = (string?)stop["map"];
        if (!string.IsNullOrEmpty(map))
        {
            if (!JoinMap(map))
                return ("failed", $"could not join {map} (member-only, locked, seasonal or story-gated?)");
            notes.Add(VisitCells());
        }

        var shops = (stop["shops"] as JArray ?? new JArray()).Select(t => (int)t).ToList();
        if (shops.Count > 0)
        {
            var failed = new List<int>();
            foreach (var id in shops)
            {
                if (Bot.ShouldExit)
                    break;
                Bot.Shops.Load(id);
                if (!Bot.Wait.ForTrue(() => Bot.Shops.IsLoaded && Bot.Shops.ID == id, 20))
                    failed.Add(id);
                Gap();
            }
            notes.Add($"{shops.Count - failed.Count}/{shops.Count} shop(s) loaded" + (failed.Count > 0 ? $" (not: {string.Join(", ", failed)})" : ""));
        }

        var quests = (stop["quests"] as JArray ?? new JArray()).Select(t => (int)t).ToList();
        if (quests.Count > 0 && !Bot.ShouldExit)
        {
            Bot.Quests.Load(quests.ToArray());
            Bot.Wait.ForTrue(() => quests.All(id => Bot.Quests.Tree.Any(q => q.ID == id)), 20);
            var loaded = quests.Count(id => Bot.Quests.Tree.Any(q => q.ID == id));
            notes.Add($"{loaded}/{quests.Count} quest(s) loaded");
            Gap();
        }

        if (Bot.ShouldExit)
            return ("stopped", "the script was stopped during this stop");
        return ("done", string.Join("; ", notes));
    }

    /// <summary>
    /// Layer B: kills the stop's monster alone, in a private room, so every kill is this client's own (drops are shared
    /// per kill, so clients in one room would record one kill N times). The harvester counts nothing: the Collector is
    /// the only judge. Every <c>CheckMinutes</c> it reads the Collector's gamedata.json and leaves once each item is
    /// measured there (<c>dropGoal</c> credited drops or <c>killGoal</c> eligible kills, or the drops/kills the plan said
    /// were still missing, counted from what the file had when the stop began). Two checks in a row with no new credited
    /// kill of the monster end the stop (too strong, or the Collector is off). (Counting Bot.Kill.Monster returns did not
    /// work: it also returns when the target is merely lost, so "100/100" stops gave the Collector 15–30 kills.)
    /// </summary>
    private (string Status, string Note) Sample(JObject stop)
    {
        var map = (string)stop["map"]!;
        var cell = (string?)stop["cell"] ?? "Enter";
        var monster = (string)stop["monster"]!;
        var monsterId = (int?)stop["monsterId"] ?? 0;
        var items = (stop["items"] as JArray ?? new JArray()).Select(t => (string)t!).ToList();
        var killsNeeded = Math.Max(1, (long?)stop["kills"] ?? _killGoal);

        var maxed = items.Where(name => Bot.Inventory.Items.Any(i =>
            string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase) && i.MaxStack > 0 && i.Quantity >= i.MaxStack)).ToList();
        if (maxed.Count == items.Count)
            return ("skipped", $"every sampled item is at max stack in the inventory ({string.Join(", ", maxed)}); sample it on another account");
        // An item at max stack cannot drop here, so only the others decide when the stop is done.
        var sampled = items.Except(maxed, StringComparer.OrdinalIgnoreCase).ToList();
        var dropsNeeded = sampled.ToDictionary(n => n, n => Math.Max(1, (long?)stop["itemDrops"]?[n] ?? _dropGoal), StringComparer.OrdinalIgnoreCase);

        var start = ReadCollector(monsterId);
        if (start == null)
            return ("failed", $"could not read the Collector data at {_collectorData}");
        if (Done(start, start, sampled, dropsNeeded, killsNeeded))
            return ("done", $"already measured in the Collector's data: {Describe(start, start, sampled, maxed)}");

        if (!JoinMap(map))
            return ("failed", $"could not join {map}");
        Bot.Map.Jump(cell, "Left");
        Bot.Wait.ForCellChange(cell);
        if (!string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase))
            return ("failed", $"could not reach {map}/{cell} (the map may need its rooms cleared in order)");

        var interval = TimeSpan.FromMinutes(Math.Max(1, Bot.Config!.Get<int>("CheckMinutes")));
        var nextCheck = DateTime.UtcNow + interval;
        var last = start;
        var latest = start;
        var checksWithoutKills = 0;
        var rejectBefore = Bot.Options.RejectAllDrops;
        Bot.Options.RejectAllDrops = !Bot.Config.Get<bool>("PickUpDrops");
        StartClassSkills();
        int deaths = 0, noSpawn = 0;
        string? gaveUp = null;
        var measured = false;
        try
        {
            while (!Bot.ShouldExit)
            {
                if (DateTime.UtcNow >= nextCheck)
                {
                    nextCheck = DateTime.UtcNow + interval;
                    var now = ReadCollector(monsterId);
                    if (now != null)
                    {
                        latest = now;
                        if (Done(start, now, sampled, dropsNeeded, killsNeeded)) { measured = true; break; }
                        checksWithoutKills = now.Kills > last.Kills ? 0 : checksWithoutKills + 1;
                        last = now;
                        if (checksWithoutKills >= 2)
                        {
                            gaveUp = $"no new kill of {monster} reached the Collector's data in {checksWithoutKills * interval.TotalMinutes:0} min " +
                                     $"(too strong at level {Bot.Player.Level}, or the Collector is off or paused)";
                            break;
                        }
                    }
                }
                if (!Bot.Player.Alive)
                {
                    if (++deaths >= 5) { gaveUp = $"too strong: died {deaths} times (level {Bot.Player.Level})"; break; }
                    if (!RespawnAndResume(cell, "Left")) { gaveUp = "died and could not get back to the cell"; break; }
                }
                if (!string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase))
                {
                    Bot.Map.Jump(cell, "Left");
                    Bot.Wait.ForCellChange(cell);
                }
                if (!Bot.Skills.TimerRunning)
                    StartClassSkills();
                if (!Bot.Monsters.CurrentAvailableMonsters.Any(m => string.Equals(m.Name, monster, StringComparison.OrdinalIgnoreCase)) &&
                    !Bot.Wait.ForMonsterSpawn(monster, 30))
                {
                    if (++noSpawn >= 3) { gaveUp = "the monster did not spawn in its cell"; break; }
                    continue;
                }
                noSpawn = 0;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                Bot.Kill.Monster(monster, limit.Token);
            }
        }
        finally
        {
            Bot.Skills.Stop();
            Bot.Options.RejectAllDrops = rejectBefore;
        }

        var note = $"{monster} in {map}/{cell}, {deaths} death(s); Collector: {Describe(start, latest, sampled, maxed)}" +
                   (measured ? "; every item measured" : "");
        if (gaveUp != null)
            return ("failed", gaveUp + "; " + note);
        if (Bot.ShouldExit)
            return ("stopped", note);
        return ("done", note);
    }

    /// <summary>What the Collector's gamedata.json holds for one monster: credited kills and, per item, credited drops and eligible kills.</summary>
    private sealed class CollectorMonster
    {
        public long Kills;
        public Dictionary<string, (long Drops, long Eligible)> Items = new(StringComparer.OrdinalIgnoreCase);

        public (long Drops, long Eligible) Item(string name) => Items.TryGetValue(name, out var v) ? v : (0, Kills);
    }

    /// <summary>
    /// An item is measured when the Collector has <c>dropGoal</c> credited drops or <c>killGoal</c> eligible kills for it,
    /// or, since the stop began, the drops the plan said it still needed or the kills the stop asked for (the plan also
    /// counts data shared by other testers, which this file may not have).
    /// </summary>
    private bool Done(CollectorMonster start, CollectorMonster now, List<string> items, Dictionary<string, long> dropsNeeded, long killsNeeded) =>
        items.All(name =>
        {
            var (drops, eligible) = now.Item(name);
            var (drops0, eligible0) = start.Item(name);
            return drops >= _dropGoal || eligible >= _killGoal || drops - drops0 >= dropsNeeded[name] || eligible - eligible0 >= killsNeeded;
        });

    private static string Describe(CollectorMonster start, CollectorMonster now, List<string> items, List<string> maxed) =>
        $"{now.Kills - start.Kills} new credited kill(s) ({now.Kills} in all); " +
        string.Join(", ", items.Select(n => $"{n} {now.Item(n).Drops} drop(s) in {now.Item(n).Eligible} kill(s)")) +
        (maxed.Count > 0 ? $"; at max stack, not sampled here: {string.Join(", ", maxed)}" : "");

    /// <summary>
    /// Reads one monster ("id:&lt;ID&gt;") from the Collector's gamedata.json, streaming past everything else (the file is
    /// tens of MB). The Collector replaces the file while saving, so a busy file is retried. Null when it cannot be read.
    /// </summary>
    private CollectorMonster? ReadCollector(int monsterId)
    {
        var key = "id:" + monsterId;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var stream = new FileStream(_collectorData, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new JsonTextReader(new StreamReader(stream));
                var result = new CollectorMonster();
                while (reader.Read())
                {
                    if (reader.TokenType != JsonToken.PropertyName || reader.Depth != 1)
                        continue;
                    var section = (string?)reader.Value;
                    reader.Read();
                    if (section != "Monsters")
                    {
                        reader.Skip();
                        continue;
                    }
                    while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
                    {
                        var name = (string?)reader.Value;
                        reader.Read();
                        if (name != key)
                        {
                            reader.Skip();
                            continue;
                        }
                        var mon = JObject.Load(reader);
                        result.Kills = (long?)mon["CreditedKills"] ?? 0;
                        foreach (var drop in (mon["Drops"] as JObject ?? new JObject()).Properties().Select(p => p.Value).OfType<JObject>())
                        {
                            var item = (string?)drop["ItemName"];
                            if (!string.IsNullOrEmpty(item))
                                result.Items[item] = ((long?)drop["CreditedDropEvents"] ?? 0, (long?)drop["CreditedEligibleKills"] ?? 0);
                        }
                        break;
                    }
                    return result; // the monster is not in the data yet: nothing measured
                }
                return result;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Bot.Sleep(1000);
            }
        }
        return null;
    }


    /// <summary>Always a private room (map-<number>): public rooms put the army in front of other players.</summary>
    private bool JoinMap(string map)
    {
        if (string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase) && Bot.Map.Loaded && Bot.Map.PlayerCount <= 1)
            return true;
        for (var attempt = 0; attempt < 2 && !Bot.ShouldExit; attempt++)
        {
            LeaveCombat();
            var room = $"{map}-{_rooms.Next(10_000, 99_999)}";
            Bot.Map.Join(room, "Enter", "Spawn");
            Bot.Wait.ForMapLoad(map, 20);
            if (string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase) && Bot.Map.Loaded)
                return true;
            Bot.Sleep(3000);
        }
        return false;
    }

    /// <summary>Jumps through the map's cells and asks for the official drop list of each monster type met.</summary>
    private string VisitCells()
    {
        var dwell = Math.Max(300, Bot.Config!.Get<int>("CellDwellMs"));
        var maxCells = Math.Max(1, Bot.Config.Get<int>("MaxCellsPerMap"));
        var cells = Bot.Map.Cells.Where(c => !SkipCell(c)).Distinct(StringComparer.OrdinalIgnoreCase).Take(maxCells).ToList();
        var asked = new HashSet<int>();
        var visited = 0;
        var refusedInARow = 0;
        int deaths = 0, roomsCleared = 0;
        var clearRooms = Bot.Config.Get<bool>("ClearLockedRooms");
        string? stoppedEarly = null;
        foreach (var cell in cells)
        {
            if (Bot.ShouldExit)
                break;
            Bot.Map.Jump(cell, "Spawn");
            Bot.Sleep(dwell);
            RecoverIfDead();
            if (!string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase) && clearRooms &&
                Bot.Monsters.CurrentAvailableMonsters.Count > 0)
            {
                // Maps like doomvault refuse jumps ahead ("No skipping ahead..."): clear the room we are in, then try again.
                var gaveUp = ClearCurrentCell(ref deaths);
                roomsCleared++;
                if (gaveUp != null)
                {
                    stoppedEarly = $"; stopped clearing rooms: {gaveUp}";
                    break;
                }
                Bot.Map.Jump(cell, "Spawn");
                Bot.Sleep(dwell);
            }
            if (!string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase))
            {
                if (++refusedInARow >= 3)
                {
                    stoppedEarly = "; stopped: the map refused 3 jumps in a row (rooms must be cleared in order?)";
                    break;
                }
                continue;
            }
            refusedInARow = 0;
            visited++;
            foreach (var mon in Bot.Monsters.CurrentMonsters)
            {
                if (Bot.ShouldExit || mon.MapID <= 0 || !asked.Add(mon.ID))
                    continue;
                // The request the Weekly/Merge generators send; the answer is cell-scoped, so it is asked from the monster's cell.
                Bot.Send.Packet($"%xt%zm%getMonsterDrops%{Bot.Map.RoomID}%{mon.MapID}%");
                Gap();
            }
        }
        return $"{visited}/{cells.Count} cell(s), {asked.Count} drop list(s) requested" +
               (roomsCleared > 0 ? $", {roomsCleared} room(s) cleared to move on, {deaths} death(s)" : "") + stoppedEarly;
    }

    /// <summary>
    /// Kills every monster in the current cell with the equipped class (for maps whose next room opens only when this
    /// one is cleared). Returns why it gave up (too strong), or null.
    /// </summary>
    private string? ClearCurrentCell(ref int deaths)
    {
        var cell = Bot.Player.Cell;
        StartClassSkills();
        try
        {
            for (var kills = 0; kills < 40 && !Bot.ShouldExit; kills++)
            {
                var target = Bot.Monsters.CurrentAvailableMonsters.FirstOrDefault();
                if (target == null)
                    return null;
                if (!Bot.Skills.TimerRunning)
                    StartClassSkills();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                Bot.Kill.Monster(target.Name, limit.Token);
                if (!Bot.Player.Alive)
                {
                    if (++deaths >= 5)
                        return $"too strong: died {deaths} times (level {Bot.Player.Level})";
                    if (!RespawnAndResume(cell, "Spawn"))
                        return "died and could not get back to the room";
                }
                else if (limit.IsCancellationRequested)
                    return $"too strong: one kill took over 2 minutes (level {Bot.Player.Level})";
            }
            return null;
        }
        finally
        {
            Bot.Skills.Stop();
        }
    }

    private static bool SkipCell(string cell) =>
        string.IsNullOrWhiteSpace(cell) || cell.StartsWith("Cut", StringComparison.OrdinalIgnoreCase) ||
        cell.Equals("Blank", StringComparison.OrdinalIgnoreCase) || cell.Equals("Wait", StringComparison.OrdinalIgnoreCase);

    private string? _skillSetLogged;

    /// <summary>
    /// Equips the account's CBO Solo class and starts its AdvancedSkills.json set in the configured use mode, through
    /// CoreBots.EquipClass like every other script (with a generic CBO slot, CoreBots starts the current class's set).
    /// </summary>
    private void StartClassSkills()
    {
        Core.EquipClass(ClassType.Solo);
        if (!Bot.Skills.TimerRunning)
            Bot.Skills.StartAdvanced(Bot.Player.CurrentClass?.Name ?? "generic", false);
        var used = $"{Bot.Player.CurrentClass?.Name ?? "?"} (CoreBots Solo class, AdvancedSkills.json)";
        if (used != _skillSetLogged)
        {
            _skillSetLogged = used;
            Log("Skills: " + used);
        }
    }

    private void LeaveCombat()
    {
        if (!Bot.Player.InCombat)
            return;
        Bot.Map.Jump(Bot.Player.Cell, Bot.Player.Pad);
        Bot.Wait.ForCombatExit(10);
    }

    private void RecoverIfDead()
    {
        if (Bot.Player.Alive)
            return;
        Log("Died while visiting; waiting to respawn.");
        WaitForRespawn();
    }

    /// <summary>
    /// Waits until the character is really alive again (Wait.ForTrue's timeout counts tries, not seconds, and gave up
    /// before AQW's respawn: the loop then went on dead, counting one death per pass), up to 60 s like CoreBots' respawn loop.
    /// </summary>
    private bool WaitForRespawn()
    {
        for (var waited = 0; waited < 60_000 && !Bot.ShouldExit && !Bot.Player.Alive; waited += 500)
            Bot.Sleep(500);
        return Bot.Player.Alive;
    }

    /// <summary>
    /// After a death: wait for the respawn, restart the class skills from scratch through CoreBots (a death left the
    /// skill thread not using skills), and go back to the cell. False when it could not get back.
    /// </summary>
    private bool RespawnAndResume(string cell, string pad)
    {
        if (!WaitForRespawn())
            return false;
        Bot.Skills.Stop();
        StartClassSkills();
        Log($"Respawned; skills restarted ({Bot.Player.CurrentClass?.Name}), back to {cell}.");
        Bot.Map.Jump(cell, pad);
        Bot.Wait.ForCellChange(cell);
        return string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase);
    }

    private void Gap() => Bot.Sleep(Math.Max(300, Bot.Config!.Get<int>("RequestGapMs")));

    // ---- shared progress file (one per plan folder, every client on this PC uses it under one mutex) ----

    /// <summary>
    /// The first stop nobody is working on (or whose claim went stale: a client stopped without releasing it), stops on
    /// the map this client is already in first (no new join).
    /// </summary>
    private JObject? Claim(List<JObject> stops)
    {
        var here = Bot.Map.Name ?? "";
        var ordered = stops.Where(s => string.Equals((string?)s["map"], here, StringComparison.OrdinalIgnoreCase))
            .Concat(stops.Where(s => !string.Equals((string?)s["map"], here, StringComparison.OrdinalIgnoreCase))).ToList();
        return Claim(ordered, DateTime.UtcNow);
    }

    private JObject? Claim(List<JObject> stops, DateTime now) => Update(progress =>
    {
        foreach (var stop in stops)
        {
            var key = (string?)stop["key"];
            if (string.IsNullOrEmpty(key))
                continue;
            if (progress[key] is JObject entry)
            {
                var status = (string?)entry["status"];
                if (status is "done" or "failed" or "skipped")
                    continue;
                if (status == "claimed" && (string?)entry["by"] != _client &&
                    DateTime.TryParse((string?)entry["at"], null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) &&
                    now - at < StaleClaim)
                    continue;
            }
            progress[key] = new JObject { ["status"] = "claimed", ["by"] = _client, ["at"] = now.ToString("o") };
            return stop;
        }
        return null;
    });

    private void Finish(string key, string status, string note) => Update<object?>(progress =>
    {
        // A stop cut short by a stop request is released so the next run (or another client) does it again.
        if (status == "stopped")
            progress.Remove(key);
        else
            progress[key] = new JObject { ["status"] = status, ["at"] = DateTime.UtcNow.ToString("o"), ["note"] = note };
        return null;
    });

    /// <summary>Releases this client's unfinished claims (e.g. when the script is stopped).</summary>
    private void Release() => Update<object?>(progress =>
    {
        foreach (var p in progress.Properties().Where(p => (string?)p.Value["status"] == "claimed" && (string?)p.Value["by"] == _client).ToList())
            p.Remove();
        return null;
    });

    private T Read<T>(Func<JObject, T> read) => Update(read, save: false);

    private T Update<T>(Func<JObject, T> change, bool save = true)
    {
        try { _lock?.WaitOne(); }
        catch (AbandonedMutexException) { } // a client died holding it: the mutex is ours now
        try
        {
            // A plan placed in a synced folder (OneDrive, Dropbox) is opened by the sync client right after each write,
            // so a busy file is retried instead of stopping the script.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var progress = File.Exists(_progressPath) ? JObject.Parse(File.ReadAllText(_progressPath)) : new JObject();
                    var result = change(progress);
                    if (save)
                    {
                        var tmp = $"{_progressPath}.{_client}.tmp";
                        File.WriteAllText(tmp, progress.ToString(Formatting.Indented));
                        File.Move(tmp, _progressPath, true);
                    }
                    return result;
                }
                catch (Exception ex) when (attempt < 20 && ex is IOException or UnauthorizedAccessException)
                {
                    Bot.Sleep(500);
                }
            }
        }
        finally
        {
            try { _lock?.ReleaseMutex(); } catch (ApplicationException) { }
        }
    }

    private void Log(string message) => Bot.Log("[SkuaSim Harvester] " + message);
}
