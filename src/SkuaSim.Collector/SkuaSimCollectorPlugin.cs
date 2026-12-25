using System.Diagnostics;
using System.Threading.Channels;
using CommunityToolkit.Mvvm.Messaging;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Messaging;
using Skua.Core.Models;
using Skua.Core.Options;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;
using SkuaSim.Collector.Updating;

namespace SkuaSim.Collector;

/// <summary>
/// Passive data collection plugin for Skua and VibeSkua.
/// Listens to incoming game packets and events on a background channel without interfering
/// with running scripts or game state, and merges anonymized game data into gamedata.json.
/// </summary>
public sealed partial class SkuaSimCollectorPlugin : ISkuaPlugin
{
    private const string MenuButtonName = "SkuaSim Collector";
    private const string OptEnabled = "enabled";
    private const string OptCombatDetails = "collect_combat_details";
    private const string OptFlushSeconds = "flush_interval_seconds";
    private const string OptMirrorFile = "mirror_file_path";
    private const string OptPacketSchemas = "dev_capture_packet_schemas";
    private const string OptRawArchive = "raw_packet_archive";
    private const string OptFightRecordings = "fight_recordings";
    private const string OptCheckUpdates = "check_for_updates";
    private const string OptAutoUpdate = "install_updates_automatically";

    public string Name => "SkuaSim Collector";
    public string Author => "SkuaSim";
    public string Description => $"Passive game data collector (maps, monsters, damage, drops, shops, quests, classes, auras, and procs) for the SkuaSim test environment. Version {CollectorInfo.Version}.";
    public string OptionsStorage => "skuasim_collector_options";

    public List<IOption> Options { get; } = new()
    {
        new Option<bool>(OptEnabled, "Active Collection", "Enables or pauses passive background data collection.", true),
        new Option<bool>(OptCombatDetails, "Combat Details", "Collects monster min/max/avg damage, attack intervals, skill cues, zones, procs, and aura effects.", true),
        new Option<int>(OptFlushSeconds, "Save Interval (s)", "Interval in seconds to save collected data. One client at a time merges the saves of all clients into gamedata.json, about once a minute.", 30),
        new Option<string>(OptMirrorFile, "Mirror File Path (Optional)", "Extra file path to mirror gamedata.json (e.g., a SkuaSim workspace data folder). Empty by default; more paths can be listed in mirror_paths.txt in the data folder.", string.Empty),
        new Option<bool>(OptPacketSchemas, "Packet Schema Sampler", "Accumulates strictly anonymized sample payloads per combat/boss/event packet type into packet_schemas.json across sessions (zero personal data).", true),
        new Option<bool>(OptRawArchive, "Raw Packet Archive", "Keeps a local, anonymized copy of quest, item, shop and drop packets (folder \"archive\", 256 MB at most) so new Collector versions can read them again. Never shared.", true),
        new Option<bool>(OptFightRecordings, "Fight Recordings", "Keeps whole fights with bosses and the first fights with other monsters: attacks, warnings, auras, health and mana in order. Players are only numbers with class, level and rank; no names, IDs or chat. Local (folder \"fights\", 512 MB at most). Never shared.", true),
        new Option<bool>(OptCheckUpdates, "Check for Updates", "Looks for a new Collector on the project's GitHub page every 4 hours and tells you. Nothing about you or the game is sent.", true),
        new Option<bool>(OptAutoUpdate, "Install Updates Automatically", "Installs a new, signed Collector without asking. It is used from the next client start.", false)
    };

    private IScriptInterface? _bot;
    private IPluginHelper? _helper;
    private IPluginContainer? _container;
    private PacketCollectorEngine _engine = new();
    private GameDatabaseStore? _store;

    private Channel<Action>? _workChannel;
    private CancellationTokenSource? _cts;
    private Task? _workerTask;
    private Task? _flushTimerTask;
    private EventHandler? _processExitHandler;
    private volatile bool _runtimePaused;
    private int _playerRefreshPending;
    private int _playerRefreshReading; // 1 while a refresh reads the client: a change seen then needs one more refresh
    private int _playerRefreshAgain;

    // 1.7.1 owned-item reads (RAM only; touched only by the single player-refresh task): the character context they
    // belong to (engine CharacterContextResets), the item IDs of the last read, when it ran and the retries while empty.
    private int _ownedItemsEpoch = -1;
    private HashSet<int> _ownedItemIds = new();
    private DateTime _ownedItemsReadUtc = DateTime.MinValue;
    private int _ownedItemsRetries;
    private int _ownedItemsRetryEpoch = -1;
    private const int MaxOwnedItemsRetries = 5;
    private static readonly TimeSpan OwnedItemsMinInterval = TimeSpan.FromSeconds(10);

    public void Load(IServiceProvider provider, IPluginHelper helper)
    {
        _helper = helper;
        _bot = provider.GetService(typeof(IScriptInterface)) as IScriptInterface ?? IScriptInterface.Instance;

        if (provider.GetService(typeof(IPluginManager)) is IPluginManager pm)
        {
            try { _container = pm.GetContainer(this); } catch { }
        }

        _engine = new PacketCollectorEngine
        {
            CollectCombatDetails = GetBoolOption(OptCombatDetails, true),
            WorkQueued = () => Volatile.Read(ref _queuedWork) > 0
        };
        _engine.SchemaSampler.Enabled = GetBoolOption(OptPacketSchemas, true);

        _store = CreateStore();
        // Collectors of the same PC count a kill they all saw once (shared drops: one roll per kill, see SharedKill).
        _store.GameTextMask = _engine.MaskGameText;
        _engine.KillJournal = new FileKillJournal(Path.Combine(
            Path.GetDirectoryName(_store.PrimaryFilePath) ?? GetPrimaryDataDirectory(), FileKillJournal.FileName));
        _engine.Archive = new RawPacketArchive(
            Path.Combine(Path.GetDirectoryName(_store.PrimaryFilePath) ?? GetPrimaryDataDirectory(), RawPacketArchive.DirectoryName), CollectorInfo.Version)
        {
            Enabled = GetBoolOption(OptRawArchive, true)
        };
        _engine.Fights = new FightRecordingStore(
            Path.Combine(Path.GetDirectoryName(_store.PrimaryFilePath) ?? GetPrimaryDataDirectory(), FightRecordingStore.DirectoryName))
        {
            Enabled = GetBoolOption(OptFightRecordings, true)
        };

        _workChannel = Channel.CreateUnbounded<Action>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

        _cts = new CancellationTokenSource();
        _workerTask = Task.Run(() => ProcessQueueLoopAsync(_cts.Token));
        // Reward lists, base rewards and known drops of earlier sessions: a quest already loaded in the client is not sent again.
        var savedData = _store;
        EnqueueRaw(() =>
        {
            try { _engine.LearnFrom(savedData.LoadCurrent()); }
            catch (Exception ex) { Log($"[SkuaSim Collector] Saved database not read at start: {ex.GetType().Name}"); }
        });
        _flushTimerTask = Task.Run(() => PeriodicFlushLoopAsync(_cts.Token));
        StartSamplerMarkReader(_cts.Token);
        StartUpdater(_cts.Token);

        if (_bot?.Flash != null)
        {
            _bot.Flash.FlashCall += OnFlashCall;
        }

        RegisterMessengerHandlers();

        _processExitHandler = (_, _) => FinishSession();
        AppDomain.CurrentDomain.ProcessExit += _processExitHandler;

        try
        {
            _helper.AddMenuButton(MenuButtonName, OnMenuButtonClicked);
        }
        catch
        {
            // Ignore if host menu isn't ready
        }

        // Capture initial map state if already logged in and loaded
        ScheduleMapSnapshot(delayMs: 1000);
        // ...and the player state + owned items (a plugin loaded after login never sees loadInventoryBig).
        SchedulePlayerStateRefresh(delayMs: 1500);

        Log("[SkuaSim Collector] Passive data collector started.");
    }

    public void Unload()
    {
        try
        {
            _helper?.RemoveMenuButton(MenuButtonName);
        }
        catch { }

        if (_processExitHandler != null)
        {
            AppDomain.CurrentDomain.ProcessExit -= _processExitHandler;
            _processExitHandler = null;
        }

        if (_bot?.Flash != null)
        {
            _bot.Flash.FlashCall -= OnFlashCall;
        }

        try
        {
            StrongReferenceMessenger.Default.UnregisterAll(this);
        }
        catch { }

        try
        {
            FinishSession();
            _cts?.Cancel();
        }
        catch { }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }

        Log("[SkuaSim Collector] Passive data collector stopped and data saved.");
    }

    /// <summary>Handles the packets still queued (up to 3 s), then saves everything, also what a periodic flush leaves out.</summary>
    private void FinishSession()
    {
        _workChannel?.Writer.TryComplete();
        // The queue is closed, so a finished worker means it is empty; only then may this thread touch the ingress.
        if (_workerTask == null || _workerTask.Wait(TimeSpan.FromSeconds(3)))
            _engine.CloseIngress();
        else
            _engine.SchemaSampler.CountCommand("dropped:queue-not-finished");
        FlushSafe(final: true, mergeNow: false);
        _engine.Archive?.Dispose();
    }

    private void RegisterMessengerHandlers()
    {
        var messenger = StrongReferenceMessenger.Default;
        int channel = (int)MessageChannels.GameEvents;

        messenger.Register<SkuaSimCollectorPlugin, MapChangedMessage, int>(this, channel, static (r, m) => r.OnMapChanged(m));
        messenger.Register<SkuaSimCollectorPlugin, CellChangedMessage, int>(this, channel, static (r, m) => r.OnCellChanged(m));
        messenger.Register<SkuaSimCollectorPlugin, MonsterKilledMessage, int>(this, channel, static (r, m) => r.OnMonsterKilled(m));
        messenger.Register<SkuaSimCollectorPlugin, ItemDroppedMessage, int>(this, channel, static (r, m) => r.OnItemDropped(m));
        messenger.Register<SkuaSimCollectorPlugin, ShopLoadedMessage, int>(this, channel, static (r, m) => r.OnShopLoaded(m));
        messenger.Register<SkuaSimCollectorPlugin, QuestAcceptedMessage, int>(this, channel, static (r, m) => r.OnQuestAccepted(m));
        messenger.Register<SkuaSimCollectorPlugin, QuestTurninMessage, int>(this, channel, static (r, m) => r.OnQuestTurnedIn(m));
        messenger.Register<SkuaSimCollectorPlugin, PlayerDeathMessage, int>(this, channel, static (r, m) => r.OnPlayerDeath(m));
        messenger.Register<SkuaSimCollectorPlugin, CounterAttackMessage, int>(this, channel, static (r, m) => r.OnCounterAttack(m));
        messenger.Register<SkuaSimCollectorPlugin, ExtensionPacketMessage, int>(this, channel, static (r, m) => r.OnExtensionPacket(m));
    }

    private void OnFlashCall(string name, object[] args)
    {
        if (args == null || args.Length == 0)
            return;
        if (!IsCollectingActive())
        {
            _packetsMissed = true;
            return;
        }
        if (_packetsMissed)
        {
            _packetsMissed = false;
            EnqueueWork(_engine.NotePacketsMissed);
        }

        // This runs on the Flash thread, as the packet arrives: the worker may handle it later.
        var arrivalUtc = DateTime.UtcNow;
        if (string.Equals(name, "pext", StringComparison.Ordinal))
        {
            if (args[0] is string rawJson && !string.IsNullOrWhiteSpace(rawJson))
            {
                EnqueueRaw(() => _engine.ReceiveExtensionPacket(rawJson, arrivalUtc));
                if (rawJson.Contains("\"updateClass\"", StringComparison.Ordinal) ||
                    rawJson.Contains("\"equipItem\"", StringComparison.Ordinal) ||
                    rawJson.Contains("\"sAct\"", StringComparison.Ordinal))
                {
                    SchedulePlayerStateRefresh(delayMs: 350);
                }
                else if (rawJson.Contains("\"loadInventoryBig\"", StringComparison.Ordinal))
                {
                    // Login: read the owned items once the client has filled world.myAvatar.items.
                    SchedulePlayerStateRefresh(delayMs: 2000);
                }
            }
        }
        else if (string.Equals(name, "packetFromServer", StringComparison.Ordinal))
        {
            // Raw messages of both ways: they prove that a "pext" came from the server, and XML ones are read here.
            if (args[0] is string rawServer)
                EnqueueRaw(() => _engine.ReceiveRawMessage(rawServer, arrivalUtc));
        }
        else if (string.Equals(name, "packet", StringComparison.Ordinal))
        {
            if (args[0] is string rawPacket && !string.IsNullOrWhiteSpace(rawPacket))
            {
                EnqueueRaw(() => _engine.AtPacketTime(arrivalUtc, () => _engine.ProcessClientPacket(rawPacket)));
                if (rawPacket.Contains("%mtcid%", StringComparison.Ordinal))
                    ScheduleCellNumberCheck(rawPacket);
            }
        }
    }

    private bool _packetsMissed; // while paused; Flash thread only

    private void OnExtensionPacket(ExtensionPacketMessage message)
    {
        // Note: "pext" via FlashCall already captures raw JSON strings directly.
        // This handler serves as a fallback if an ExtensionPacketMessage is published as a JObject without FlashCall.
        if (!IsCollectingActive() || message.Packet == null)
            return;

        if (message.Packet is JObject jObj && (_bot?.Flash == null))
        {
            EnqueueWork(() => _engine.ProcessExtensionPacketJObject(jObj));
        }
    }

    private void OnMapChanged(MapChangedMessage message)
    {
        if (!IsCollectingActive())
            return;

        ScheduleMapSnapshot(delayMs: 1500);
    }

    private void OnCellChanged(CellChangedMessage message)
    {
        if (!IsCollectingActive())
            return;

        var map = message.Map;
        var cell = message.Cell;
        var pad = message.Pad;
        EnqueueWork(() => _engine.RecordCellChange(map, cell, pad));
    }

    private void OnMonsterKilled(MonsterKilledMessage message)
    {
        if (!IsCollectingActive())
            return;

        var mapId = message.MapID;
        EnqueueWork(() => _engine.RecordMonsterKilled(mapId));
    }

    private void OnItemDropped(ItemDroppedMessage message)
    {
        if (!IsCollectingActive() || message.Item == null)
            return;

        var item = message.Item;
        var added = message.AddedToInv;
        var qtyNow = message.QuantityNow;
        EnqueueWork(() => _engine.RecordItemDropped(item, added, qtyNow));
    }

    private void OnShopLoaded(ShopLoadedMessage message)
    {
        if (!IsCollectingActive() || message.Info == null)
            return;

        var shopInfo = message.Info;
        EnqueueWork(() => _engine.RecordShopLoaded(shopInfo));
    }

    private void OnQuestAccepted(QuestAcceptedMessage message)
    {
        if (!IsCollectingActive() || message.QuestID <= 0)
            return;

        var questId = message.QuestID;
        var happenedUtc = DateTime.UtcNow;
        EnqueueRaw(() => // the quest is read from the client first, outside the engine's lock
        {
            var quest = TryFindQuestInTree(questId);
            if (quest != null)
            {
                _engine.AtPacketTime(happenedUtc, () => _engine.RecordQuestModel(quest, accepted: true, turnedIn: false));
            }
        });
        if (_bot != null)
            SyncActiveQuests(_bot);
    }

    /// <summary>
    /// Mirrors the client's active quest IDs into the engine (RAM only, never persisted as a list). They are the
    /// denominator of quest-gated drop rates and identify quest-gated map items.
    /// </summary>
    private void SyncActiveQuests(IScriptInterface bot)
    {
        try
        {
            var active = bot.Quests.Active;
            if (active == null)
                return;
            var ids = active.Where(q => q != null).Select(q => q.ID).ToList();
            EnqueueWork(() => _engine.SyncActiveQuests(ids));
        }
        catch
        {
            // Quest list unavailable during transitions; the engine keeps its last known state.
        }
    }

    /// <summary>
    /// Samples how many players are in the current room (Skua Map.PlayerCount: a number, no names). The client does
    /// not expose the room cap ("world.areaData.intMaxPlayers" was missing in all 58 probes), so the peak count per
    /// map is kept as a lower bound.
    /// </summary>
    /// <summary>Copies faction ID → name pairs from the client's faction list (game data; rank/reputation are not read).</summary>
    private void SyncFactionNames(IScriptInterface bot)
    {
        try
        {
            var list = bot.Reputation?.FactionList;
            if (list == null || list.Count == 0)
                return;
            var pairs = list.Where(f => f != null).Select(f => (f.ID, (string?)f.Name)).ToList();
            EnqueueWork(() => _engine.RecordFactionNames(pairs));
        }
        catch
        {
            // Faction list unavailable during transitions.
        }
    }

    private void SamplePlayerCount(IScriptInterface bot)
    {
        try
        {
            if (!bot.Map.Loaded)
                return;
            var mapName = bot.Map.Name;
            var count = bot.Map.PlayerCount;
            if (count > 0)
                EnqueueWork(() => _engine.RecordPlayerCount(mapName, count));
        }
        catch
        {
            // Player list unavailable during transitions.
        }
    }

    private void OnQuestTurnedIn(QuestTurninMessage message)
    {
        if (!IsCollectingActive() || message.QuestID <= 0)
            return;

        var questId = message.QuestID;
        var happenedUtc = DateTime.UtcNow;
        EnqueueRaw(() => // the quest is read from the client first, outside the engine's lock
        {
            var quest = TryFindQuestInTree(questId);
            if (quest != null)
            {
                _engine.AtPacketTime(happenedUtc, () => _engine.RecordQuestModel(quest, accepted: false, turnedIn: true));
            }
        });
        if (_bot != null)
            SyncActiveQuests(_bot);
    }

    private void OnPlayerDeath(PlayerDeathMessage message)
    {
        if (!IsCollectingActive())
            return;

        EnqueueWork(() => _engine.RecordPlayerDeath());
    }

    private void OnCounterAttack(CounterAttackMessage message)
    {
        if (!IsCollectingActive())
            return;

        var faded = message.Faded;
        EnqueueWork(() => _engine.RecordCounterAttack(faded));
    }

    private void ScheduleMapSnapshot(int delayMs)
    {
        var token = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                    await Task.Delay(delayMs, token).ConfigureAwait(false);

                if (token.IsCancellationRequested || !IsCollectingActive())
                    return;

                var bot = _bot;
                if (bot == null || !bot.Player.LoggedIn || !bot.Map.Loaded)
                    return;

                var mapName = bot.Map.Name;
                var mapFile = bot.Map.FilePath;
                var cell = bot.Player.Cell;
                var pad = bot.Player.Pad;
                var cells = bot.Map.Cells;
                var monsters = bot.Monsters.MapMonsters;

                EnqueueWork(() => _engine.RecordMapSnapshot(mapName, mapFile, cell, pad, cells, monsters));
                CaptureLivePlayerSnapshot(bot);
                SyncActiveQuests(bot);
                SamplePlayerCount(bot);
                SyncFactionNames(bot);
            }
            catch
            {
                // Never propagate exceptions from background map snapshot
            }
        }, token);
    }

    /// <summary>
    /// %xt%zm%mtcid%room%N% (move to cell by number, CoreBots.PvPMove): read the character's cell now and 1.5 s later
    /// (the script itself waits 2.5 s after the request) and record "N = new cell" for this map. Reads client state
    /// only; nothing is sent.
    /// </summary>
    private void ScheduleCellNumberCheck(string rawPacket)
    {
        var parts = PacketCollectorEngine.SplitClientPacket(rawPacket);
        if (parts.Length < 5 || !string.Equals(parts[2], "mtcid", StringComparison.Ordinal) || !int.TryParse(parts[4], out var number))
            return;
        var token = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                var bot = _bot;
                if (bot == null || !bot.Player.LoggedIn)
                    return;
                var map = bot.Map.Name;
                var before = bot.Player.Cell;
                await Task.Delay(1500, token).ConfigureAwait(false);
                if (token.IsCancellationRequested || !IsCollectingActive() || !string.Equals(bot.Map.Name, map, StringComparison.OrdinalIgnoreCase))
                    return;
                var after = bot.Player.Cell;
                EnqueueWork(() => _engine.RecordCellNumber(map, number, before, after));
            }
            catch
            {
                // Never propagate exceptions from background reads
            }
        }, token);
    }

    // Client objects still to probe this session (key names and types only), with the tries left for an empty one.
    private readonly Queue<(string Path, int Tries)> _clientProbes =
        new(Protocol.ProtocolRegistry.ClientMemoryObjects.Select(path => (path, 5)));

    /// <summary>
    /// Reads one plain object of the client per flush and registers its key names and types, once per session: fields the
    /// packets do not show. Read-only, nothing is sent and no value is kept.
    /// </summary>
    private void ProbeClientMemory(IScriptInterface bot)
    {
        if (!_engine.SchemaSampler.Enabled || !_clientProbes.TryDequeue(out var probe))
            return;
        string? raw = null;
        try { raw = bot.Flash?.GetGameObject(probe.Path); }
        catch { /* the client is changing maps */ }
        if (!_engine.SchemaSampler.ObserveClientObject(probe.Path, raw) && probe.Tries > 1)
            _clientProbes.Enqueue((probe.Path, probe.Tries - 1));
    }

    private void SchedulePlayerStateRefresh(int delayMs)
    {
        if (Interlocked.CompareExchange(ref _playerRefreshPending, 1, 0) != 0)
        {
            if (Volatile.Read(ref _playerRefreshReading) != 0)
                Interlocked.Exchange(ref _playerRefreshAgain, 1);
            return;
        }

        var token = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                    await Task.Delay(delayMs, token).ConfigureAwait(false);

                if (token.IsCancellationRequested || !IsCollectingActive())
                    return;

                var bot = _bot;
                Interlocked.Exchange(ref _playerRefreshReading, 1);
                if (bot is { Player.LoggedIn: true })
                    CaptureLivePlayerSnapshot(bot);
            }
            catch
            {
                // Ignore transient errors during class/item transitions
            }
            finally
            {
                // In this order, so a request that comes now either starts its own refresh or is seen below.
                Interlocked.Exchange(ref _playerRefreshPending, 0);
                Interlocked.Exchange(ref _playerRefreshReading, 0);
                if (Interlocked.Exchange(ref _playerRefreshAgain, 0) != 0 && !token.IsCancellationRequested)
                    SchedulePlayerStateRefresh(delayMs: 350);
            }
        }, token);
    }

    private Skua.Core.Models.Quests.Quest? TryFindQuestInTree(int questId)
    {
        try
        {
            var tree = _bot?.Quests?.Tree;
            return tree?.FirstOrDefault(q => q != null && q.ID == questId);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Queues engine work, stamped with the time it happened (a packet reads its own time on the Flash thread).</summary>
    private void EnqueueWork(Action action)
    {
        var happenedUtc = DateTime.UtcNow;
        EnqueueRaw(() => _engine.AtPacketTime(happenedUtc, action));
    }

    /// <summary>Queues work that keeps its own time or must not hold the engine's lock.</summary>
    private void EnqueueRaw(Action work)
    {
        Interlocked.Increment(ref _queuedWork);
        if (_workChannel?.Writer.TryWrite(work) != true)
            Interlocked.Decrement(ref _queuedWork);
    }

    private int _queuedWork; // until handled, the one being handled included

    private async Task ProcessQueueLoopAsync(CancellationToken token)
    {
        var reader = _workChannel?.Reader;
        if (reader == null)
            return;

        try
        {
            while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var work))
                {
                    try
                    {
                        work();
                    }
                    catch (Exception ex)
                    {
                        // One packet that fails must not stop the worker; the census shows that it was lost.
                        _engine.SchemaSampler.CountCommand("dropped:handler-error:" + ex.GetType().Name);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref _queuedWork);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
    }

    private async Task PeriodicFlushLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var intervalSec = Math.Clamp(GetIntOption(OptFlushSeconds, 30), 10, 600);
                await Task.Delay(TimeSpan.FromSeconds(intervalSec), token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                    break;

                _engine.CollectCombatDetails = GetBoolOption(OptCombatDetails, true);
                _engine.SchemaSampler.Enabled = GetBoolOption(OptPacketSchemas, true);
                if (_engine.Archive != null)
                    _engine.Archive.Enabled = GetBoolOption(OptRawArchive, true);
                if (_engine.Fights != null)
                    _engine.Fights.Enabled = GetBoolOption(OptFightRecordings, true);
                if (IsCollectingActive() && _bot is { Player.LoggedIn: true })
                {
                    CaptureLivePlayerSnapshot(_bot);
                    SyncActiveQuests(_bot);
                    SamplePlayerCount(_bot);
                    ProbeClientMemory(_bot);
                    await Task.Delay(150, token).ConfigureAwait(false);
                }
                FlushSafe();
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Ignore transient timer errors
            }
        }
    }

    private DateTime _armyMapCapsWriteUtc = DateTime.MinValue;

    /// <summary>
    /// Room caps learned by Army Farmer Joe (ArmyMapCaps.txt in the Skua options folder): read again whenever the file
    /// changed. A local file read; the collector still sends nothing to the server.
    /// </summary>
    private void ImportArmyMapCapsIfChanged()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(ClientFileSources.SkuaOptionsDIR))
                return;
            var path = Path.Combine(ClientFileSources.SkuaOptionsDIR, PacketCollectorEngine.ArmyMapCapsFileName);
            if (!File.Exists(path))
                return;
            var written = File.GetLastWriteTimeUtc(path);
            if (written <= _armyMapCapsWriteUtc)
                return;
            _armyMapCapsWriteUtc = written;
            _engine.ImportArmyMapCaps(File.ReadAllLines(path), written);
        }
        catch
        {
            // The file is being written by an Army script: read it at the next flush.
            _armyMapCapsWriteUtc = DateTime.MinValue;
        }
    }

    public GameDatabase? FlushSafe() => FlushSafe(final: false, mergeNow: false);

    private GameDatabase? FlushSafe(bool final, bool mergeNow)
    {
        try
        {
            if (final)
                _engine.CloseSession();
            try
            {
                _engine.Archive?.Flush();
            }
            catch (Exception ex)
            {
                var problem = $"{ex.GetType().Name}: {ex.Message}";
                if (problem != _lastArchiveProblem)
                {
                    _lastArchiveProblem = problem;
                    Log($"[SkuaSim Collector] Raw packet archive not written (collection goes on): {problem}");
                }
            }

            var store = _store ?? CreateStore();
            _store = store;

            ImportArmyMapCapsIfChanged();

            // The game data goes first and waits for nobody: a client that is being closed may not get to the rest.
            var saved = SaveGameData(store, final, mergeNow);
            WriteFights();

            if (final ? _engine.SchemaSampler.HasUnsavedData : _engine.SchemaSampler.HasPendingFlush)
            {
                try
                {
                    var primaryDir = Path.GetDirectoryName(store.PrimaryFilePath) ?? GetPrimaryDataDirectory();
                    var primarySchema = Path.Combine(primaryDir, "packet_schemas.json");
                    var mirrorSchemas = store.MirrorFilePaths
                        .Select(p => Path.GetDirectoryName(p))
                        .Where(d => !string.IsNullOrWhiteSpace(d))
                        .Select(d => Path.Combine(d!, "packet_schemas.json"));
                    _engine.SchemaSampler.FlushToFiles(primarySchema, mirrorSchemas);
                    _lastSchemaProblem = null;
                }
                catch (Exception ex)
                {
                    // The sampler keeps what is pending and never replaces a file it cannot read.
                    if (_lastSchemaProblem != ex.Message)
                        Log($"[SkuaSim Collector] packet_schemas.json not saved, samples kept in memory: {ex.Message}");
                    _lastSchemaProblem = ex.Message;
                }
            }

            return saved;
        }
        catch (Exception ex)
        {
            Log($"[SkuaSim Collector] Save error: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private void WriteFights()
    {
        try
        {
            _engine.SettleFights();
            _engine.Fights?.Flush();
            _lastFightProblem = null;
        }
        catch (Exception ex)
        {
            var problem = $"{ex.GetType().Name}: {ex.Message}";
            if (problem != _lastFightProblem)
                Log($"[SkuaSim Collector] Fight recordings not written, tried again at every save (collection goes on): {problem}");
            _lastFightProblem = problem;
        }
    }

    /// <summary>
    /// Writes this client's new data to its own inbox file, then merges the files of all clients into gamedata.json when it
    /// is due and no other client is doing it. A client that closes only writes its file; the others, or the next one to
    /// start, merge it.
    /// </summary>
    private GameDatabase? SaveGameData(GameDatabaseStore store, bool final, bool mergeNow)
    {
        var failure = "SAVE FAILED, data kept in memory and retried every flush";
        try
        {
            if (_engine.HasPendingChanges())
                store.SaveDelta(_engine.TakeDeltaSnapshot());
            else
                store.SavePending();
            if (final)
                return null;

            failure = $"gamedata.json not updated, data kept in {store.InboxDirectory} and retried every flush";
            var saved = mergeNow ? store.MergeInboxNow() : store.MergeInboxIfDue();
            // Not due any more: another client saved the database a moment ago, this client's files included or next in line.
            if (_lastFlushProblem != null && (saved != null || !store.MergeIsDue()))
            {
                Log($"[SkuaSim Collector] Database saved again; nothing collected since the failure was lost ({store.PrimaryFilePath}).");
                _lastFlushProblem = null;
            }
            return saved;
        }
        catch (Exception ex)
        {
            // Say so once per distinct problem, not every 30 s.
            var problem = $"{failure}: {ex.GetType().Name}: {ex.Message}";
            if (problem != _lastFlushProblem)
            {
                _lastFlushProblem = problem;
                Log($"[SkuaSim Collector] {problem}");
            }
            return null;
        }
    }

    private volatile string? _lastFlushProblem;
    private volatile string? _lastArchiveProblem;
    private volatile string? _lastFightProblem;
    private volatile string? _lastSchemaProblem;
    private volatile string? _lastStoreWarning;

    private void OnMenuButtonClicked()
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var store = _store ?? CreateStore();
                _store = store;

                GameDatabase db;
                try
                {
                    db = FlushSafe(final: false, mergeNow: true) ?? store.LoadCurrent();
                }
                catch (Exception ex)
                {
                    Log($"[SkuaSim Collector] Database not available: {ex.Message}");
                    _bot?.ShowMessageBox(
                        $"The database could not be loaded. Nothing was written over it; the collected data is kept and retried every flush.\n\n{ex.Message}",
                        "SkuaSim Collector — Database problem");
                    return;
                }
                var active = IsCollectingActive();
                var dataDir = Path.GetDirectoryName(store.PrimaryFilePath) ?? GetPrimaryDataDirectory();

                var totalKills = db.Monsters.Values.Sum(m => m.AllKillsObserved);
                var totalDrops = db.Monsters.Values.Sum(m => m.Drops.Values.Sum(d => d.DropEvents + d.CreditedDropEvents));

                var saveProblem = store.HasPendingDelta && _lastFlushProblem is { } p
                    ? $"WARNING: the last save failed.\n{p}\n\n"
                    : "";
                if (_lastSchemaProblem is { } schemaProblem)
                    saveProblem += $"WARNING: packet_schemas.json was not saved (nothing was written over it).\n{schemaProblem}\n\n";
                var coverage = _engine.SchemaSampler.LastCoverage is { } c
                    ? $"• Protocol: {c.NewCommands} new commands, {c.NewFields} new fields ({Diagnostics.PacketSchemaSampler.CoverageFileName})\n"
                    : "";
                var update = UpdateStatus(out var updateLabel);
                var summary =
                    saveProblem + update +
                    $"Status: {(active ? "ACTIVE (Collecting in background)" : "PAUSED")}\n\n" +
                    $"=== Accumulated Database (gamedata.json) ===\n" +
                    $"• Cataloged Maps: {db.Maps.Count}\n" +
                    $"• Cataloged Monsters: {db.Monsters.Count} ({totalKills} kills)\n" +
                    $"• Cataloged Items: {db.Items.Count} ({totalDrops} drops)\n" +
                    $"• Captured Shops: {db.Shops.Count}\n" +
                    $"• Captured Quests: {db.Quests.Count}\n" +
                    $"• Captured Classes: {db.Classes.Count} ({db.Procs.Count} procs)\n" +
                    $"• Packet Schemas: {(_engine.SchemaSampler.Enabled ? $"ON ({_engine.SchemaSampler.TotalSamplesCaptured} session samples)" : "OFF")}\n{coverage}\n" +
                    $"=== Current Session (PID {Environment.ProcessId}) ===\n" +
                    $"• Processed Packets: {_engine.SessionPacketsProcessed}\n" +
                    $"• Visited Maps: {_engine.SessionMapsVisited}\n" +
                    $"• Recorded Kills: {_engine.SessionKillsRecorded}\n" +
                    $"• Recorded Drops: {_engine.SessionDropsRecorded}\n" +
                    $"• Fight Recordings: {(_engine.Fights is { Enabled: true } fights ? $"ON ({fights.Written} written)" : "OFF")}\n" +
                    $"• Ping (median of the last skill uses): {(_engine.CurrentPingMs is { } ping ? $"{ping} ms" : "not measured yet")}\n\n" +
                    $"Collector {CollectorInfo.Version}\nPrimary File:\n{store.PrimaryFilePath}";

                Log($"[SkuaSim Collector] Maps={db.Maps.Count}, Monsters={db.Monsters.Count}, Kills={totalKills}, Items={db.Items.Count}, Shops={db.Shops.Count}, Quests={db.Quests.Count}, Classes={db.Classes.Count}, Procs={db.Procs.Count}, Collector={CollectorInfo.Version}");

                if (_bot == null)
                    return;

                var toggleLabel = _runtimePaused ? "Resume Collection" : "Pause Collection";
                string[] buttons = updateLabel != null
                    ? [updateLabel, "Open Folder", "Export for Sharing", toggleLabel, "Close"]
                    : ["Open Folder", "Export for Sharing", toggleLabel, "Close"];
                var result = _bot.ShowMessageBox(summary, "SkuaSim Collector — Status", buttons);

                if (updateLabel != null && result.Text == updateLabel)
                {
                    await UpdateNowAsync(CancellationToken.None).ConfigureAwait(false);
                }
                else if (result.Text == "Open Folder")
                {
                    Directory.CreateDirectory(dataDir);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = dataDir,
                        UseShellExecute = true
                    });
                }
                else if (result.Text == "Export for Sharing")
                {
                    var exportDir = Path.Combine(dataDir, "exports");
                    var zipPath = store.ExportForSharing(exportDir);
                    Log($"[SkuaSim Collector] Exported package: {zipPath}");
                    _bot.ShowMessageBox(
                        $"Shareable data package exported:\n\n{zipPath}\n\n" +
                        "It holds game data only (maps, monsters, drops, shops, quests, class stats), with dates cut to the day " +
                        "and a random contributor ID. Account names, inventories, chat and IPs are never collected.",
                        "SkuaSim Collector — Export Complete");
                }
                else if (result.Text == toggleLabel)
                {
                    _runtimePaused = !_runtimePaused;
                    Log($"[SkuaSim Collector] Collection {(_runtimePaused ? "paused" : "resumed")}.");
                }
            }
            catch (Exception ex)
            {
                Log($"[SkuaSim Collector] Menu error: {ex.Message}");
            }
        });
    }

    private GameDatabaseStore CreateStore()
    {
        var primaryDir = GetPrimaryDataDirectory();
        var primaryFile = Path.Combine(primaryDir, "gamedata.json");

        // No built-in mirror: a tester's install only writes its own data folder (Phase 3.5 item 18).
        var mirrors = new List<string>(ReadMirrorPathsFile(primaryDir));

        var configuredMirror = GetStringOption(OptMirrorFile, string.Empty);
        if (!string.IsNullOrWhiteSpace(configuredMirror))
        {
            var path = configuredMirror.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                ? configuredMirror
                : Path.Combine(configuredMirror, "gamedata.json");
            mirrors.Add(path);
        }

        return new GameDatabaseStore(primaryFile, mirrors)
        {
            // Skua's QuestData.json improves the one-time v1 -> v2 migration (quest rewards vs. quest-required drops).
            QuestHintsProvider = () => QuestCatalogHints.FromQuestDataFile(FindQuestDataFile()),
            ReportProblem = problem =>
            {
                // Once per distinct problem: a mirror that stays broken would otherwise log every flush.
                if (problem == _lastStoreWarning)
                    return;
                _lastStoreWarning = problem;
                Log($"[SkuaSim Collector] WARNING: {problem}");
            }
        };
    }

    private static string? FindQuestDataFile()
    {
        var candidates = new List<string>();
        try
        {
            if (!string.IsNullOrWhiteSpace(ClientFileSources.SkuaDIR))
                candidates.Add(Path.Combine(ClientFileSources.SkuaDIR, "QuestData.json"));
        }
        catch { }
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        candidates.Add(Path.Combine(appData, "VibeSkua", "QuestData.json"));
        candidates.Add(Path.Combine(appData, "Skua", "QuestData.json"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string GetPrimaryDataDirectory()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(ClientFileSources.SkuaDIR))
                return Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim");
        }
        catch { }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "VibeSkua", "SkuaSim");
    }

    /// <summary>
    /// Extra mirror files listed in <c>mirror_paths.txt</c> next to the primary gamedata.json (one path per line;
    /// <c>#</c> starts a comment). It is a local, per-machine file — the collector has no built-in mirror, so a tester's
    /// install only writes its own data folder. A SkuaSim developer lists the workspace's <c>data\gamedata.json</c> there.
    /// </summary>
    private static IEnumerable<string> ReadMirrorPathsFile(string primaryDir)
    {
        var file = Path.Combine(primaryDir, "mirror_paths.txt");
        string[] lines;
        try
        {
            if (!File.Exists(file))
                return Array.Empty<string>();
            lines = File.ReadAllLines(file);
        }
        catch
        {
            return Array.Empty<string>();
        }

        return lines
            .Select(l => l.Trim().Trim('"'))
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => l.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? l : Path.Combine(l, "gamedata.json"))
            .ToList();
    }

    private void CaptureLivePlayerSnapshot(IScriptInterface bot)
    {
        try
        {
            if (!bot.Player.LoggedIn)
                return;

            var readStartedUtc = DateTime.UtcNow;
            var uid = 0;
            try
            {
                uid = bot.Flash?.GetGameObject<int>("world.myAvatar.uid", 0) ?? 0;
            }
            catch
            {
                // Ignore Flash read errors during transitions
            }

            var currentClass = bot.Player.CurrentClass;
            var className = currentClass?.Name;
            var username = bot.Player.Username;
            var level = bot.Player.Level;
            var classRank = 0;
            try { classRank = bot.Player.CurrentClassRank; } catch { /* not available during transitions */ }
            var maxHp = bot.Player.MaxHealth;
            var maxMp = bot.Player.MaxMana;
            EnqueueWork(() => _engine.SetSelfMaxMana(maxMp));
            var stats = bot.Player.Stats;
            var skills = bot.Player.Skills;

            int weaponEnhPat = 0, weaponEnhLvl = 0, weaponProcId = 0;
            int? weaponItemId = null; // null while the inventory is not readable: keeps the known weapon
            string weaponType = string.Empty;
            int classEnhPat = currentClass?.EnhancementPatternID ?? 0;
            int classEnhLvl = currentClass?.EnhancementLevel ?? 0;
            int helmEnhPat = 0, helmEnhLvl = 0;
            int capeEnhPat = 0, capeEnhLvl = 0;

            var items = bot.Inventory?.Items;
            if (items != null)
            {
                weaponItemId = 0;
                foreach (var item in items)
                {
                    if (item == null || !item.Equipped)
                        continue;

                    if (string.Equals(item.ItemGroup, "Weapon", StringComparison.OrdinalIgnoreCase))
                    {
                        weaponEnhPat = item.EnhancementPatternID;
                        weaponEnhLvl = item.EnhancementLevel;
                        weaponProcId = item.ProcID;
                        weaponItemId = item.ID;
                        weaponType = item.CategoryString ?? string.Empty;
                    }
                    else if (string.Equals(item.CategoryString, "Class", StringComparison.OrdinalIgnoreCase))
                    {
                        classEnhPat = item.EnhancementPatternID;
                        classEnhLvl = item.EnhancementLevel;
                    }
                    else if (string.Equals(item.CategoryString, "Helm", StringComparison.OrdinalIgnoreCase))
                    {
                        helmEnhPat = item.EnhancementPatternID;
                        helmEnhLvl = item.EnhancementLevel;
                    }
                    else if (string.Equals(item.CategoryString, "Cape", StringComparison.OrdinalIgnoreCase))
                    {
                        capeEnhPat = item.EnhancementPatternID;
                        capeEnhLvl = item.EnhancementLevel;
                    }
                }
            }

            // The class changed during the read: its parts belong to two classes.
            if (!string.Equals(bot.Player.CurrentClass?.Name, className, StringComparison.OrdinalIgnoreCase))
            {
                Interlocked.Exchange(ref _playerRefreshAgain, 1);
                return;
            }

            EnqueueWork(() =>
            {
                if (_engine.RecordLivePlayerState(
                    uid,
                    className,
                    level,
                    maxHp,
                    stats,
                    skills,
                    weaponEnhPat,
                    weaponEnhLvl,
                    classEnhPat,
                    classEnhLvl,
                    helmEnhPat,
                    helmEnhLvl,
                    capeEnhPat,
                    capeEnhLvl,
                    username,
                    weaponProcId,
                    weaponItemId,
                    weaponType,
                    readStartedUtc))
                    _engine.SetClassRankHint(classRank);
                else
                    SchedulePlayerStateRefresh(delayMs: 500);
            });

            ReadOwnedItemsIfDue(bot, weaponItemId);
        }
        catch
        {
            // Never propagate exceptions from background stat sampling
        }
    }

    /// <summary>
    /// Reads the owned items (<see cref="PacketCollectorEngine.OwnedItemsObjectPath"/>, read-only, like Skua's own
    /// Inventory.Items; no packet is sent) once per character context (login / character change) and again only when the
    /// equipped weapon is an item the last read did not have (a new weapon), at most every 10 s. While the client list
    /// is still empty (login in progress) it retries a few times.
    /// </summary>
    private void ReadOwnedItemsIfDue(IScriptInterface bot, int? weaponItemId)
    {
        if (weaponItemId == null)
            return; // inventory not readable right now
        var epoch = _engine.CharacterContextResets;
        var newContext = epoch != _ownedItemsEpoch;
        var newWeapon = weaponItemId.Value > 0 && !_ownedItemIds.Contains(weaponItemId.Value);
        if (!newContext && !(newWeapon && DateTime.UtcNow - _ownedItemsReadUtc >= OwnedItemsMinInterval))
            return;

        string? raw = null;
        try { raw = bot.Flash?.GetGameObject(PacketCollectorEngine.OwnedItemsObjectPath); }
        catch { /* Flash not ready during transitions */ }
        var items = PacketCollectorEngine.ParseOwnedItems(raw);
        if (items == null)
        {
            if (_ownedItemsRetryEpoch != epoch)
            {
                _ownedItemsRetryEpoch = epoch;
                _ownedItemsRetries = 0;
            }
            if (newContext && _ownedItemsRetries++ < MaxOwnedItemsRetries)
            {
                var token = _cts?.Token ?? CancellationToken.None;
                _ = Task.Delay(3000, token).ContinueWith(_ => SchedulePlayerStateRefresh(delayMs: 0), token,
                    TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            }
            return;
        }

        _ownedItemsEpoch = epoch;
        _ownedItemsRetries = 0;
        _ownedItemsReadUtc = DateTime.UtcNow;
        _ownedItemIds = items.OfType<JObject>()
            .Select(o => int.TryParse(o["ItemID"]?.ToString(), out var id) ? id : 0)
            .Where(id => id > 0)
            .ToHashSet();
        var weaponId = weaponItemId.Value;
        EnqueueWork(() => _engine.RecordOwnedItems(items, weaponId));
    }

    private bool IsCollectingActive()
    {
        return !_runtimePaused && GetBoolOption(OptEnabled, true);
    }

    private bool GetBoolOption(string name, bool fallback)
    {
        try
        {
            var opt = _container?.OptionContainer?.Options?.FirstOrDefault(o => o.Name == name);
            if (opt != null && _container?.OptionContainer != null)
                return _container.OptionContainer.Get<bool>(opt);
        }
        catch { }
        return fallback;
    }

    private int GetIntOption(string name, int fallback)
    {
        try
        {
            var opt = _container?.OptionContainer?.Options?.FirstOrDefault(o => o.Name == name);
            if (opt != null && _container?.OptionContainer != null)
                return _container.OptionContainer.Get<int>(opt);
        }
        catch { }
        return fallback;
    }

    private string GetStringOption(string name, string fallback)
    {
        try
        {
            var opt = _container?.OptionContainer?.Options?.FirstOrDefault(o => o.Name == name);
            if (opt != null && _container?.OptionContainer != null)
                return _container.OptionContainer.Get<string>(opt) ?? fallback;
        }
        catch { }
        return fallback;
    }

    private void Log(string message)
    {
        try
        {
            _bot?.Log(message);
        }
        catch { }
    }
}
