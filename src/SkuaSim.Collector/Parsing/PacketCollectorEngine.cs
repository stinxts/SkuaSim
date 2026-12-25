using Newtonsoft.Json.Linq;
using Skua.Core.Models.Items;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Quests;
using Skua.Core.Models.Shops;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Protocol;
using SkuaSim.Collector.Storage;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Processes game packets and Skua model snapshots into an in-memory delta GameDatabase.
/// Thread-safe via internal lock; designed to be called from a background worker or event handlers.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private readonly object _sync = new();
    private GameDatabase _delta = new();

    private string _currentMapName = string.Empty;
    private string _currentCell = "Enter";
    private string _currentPad = "Spawn";

    // Active map monsters indexed by MonMapID
    private readonly Dictionary<int, ActiveMonsterState> _mapMonsters = new();

    // Credited kills ("addGoldExp" typ "m") for drop attribution. A kill stays pending for
    // DropRates.SimultaneousKillWindowMs so a kill of a different monster credited right after it can still mark both as
    // ambiguous; its drops wait with it and are committed (or discarded) together.
    private readonly List<CreditedKill> _pendingCreditedKills = new();
    private CreditedKill? _lastCreditedKill;
    private DateTime _lastKillTimeUtc = DateTime.MinValue;
    private DateTime _lastAttributedDropUtc = DateTime.MinValue;

    private sealed class CreditedKill
    {
        public DateTime At { get; init; }
        public int MonsterId { get; init; }
        public string Name { get; init; } = string.Empty;
        public string MonsterKey { get; init; } = string.Empty;
        public bool QuestsKnown { get; init; }
        public string QuestSetKey { get; init; } = string.Empty;
        public int[] Quests { get; init; } = Array.Empty<int>();
        public bool Ambiguous { get; set; }
        public bool Finalized { get; set; }
        public List<PendingDrop> Drops { get; } = new();

        /// <summary>Keys of the other monsters credited within the ambiguity window.</summary>
        public SortedSet<string> Partners { get; } = new(StringComparer.Ordinal);

        /// <summary>The kill in the shared journal (null: counted by this client alone, as before 1.5.0).</summary>
        public string? SharedId { get; set; }
    }

    /// <summary>
    /// Journal shared by the collectors of this PC (see <see cref="SharedKill"/>): a kill seen by several clients of an
    /// army counts once, with the union of their drops and active quests. Null = every kill is counted by this client.
    /// </summary>
    public IKillJournal? KillJournal { get; set; }

    /// <summary>This client's anonymous token in the journal (random per session, never a name).</summary>
    public string ClientToken { get; } = Guid.NewGuid().ToString("N")[..12];

    // Room instance from moveToArea "areaName" ("lair-95962"): lowercased, empty when the packet had none (no sharing).
    private string _currentRoom = string.Empty;

    private sealed record PendingDrop(int ItemId, string ItemName, bool IsTemp, int? MeasuredQuantity, int[] RequiredQuestIds);

    // Recently dropped items via dropItem so addItems right after doesn't double-count
    private readonly Dictionary<int, DateTime> _recentDropItemTimes = new();

    // Recently requested map item via getMapItem so addItems can link GrantedItemIDs
    private int _lastRequestedMapItemId;
    private string _lastRequestedMapItemMap = string.Empty;
    private DateTime _lastRequestedMapItemTimeUtc = DateTime.MinValue;

    // Quest turn-in tracking so quest reward items are not credited to the monster killed just before.
    // Rewards are cached for the whole session (not only the current delta) because flushes reset the delta.
    private const double DropAttributionWindowSeconds = 5.0;
    private const double QuestRewardWindowSeconds = 3.0;
    private readonly Dictionary<int, HashSet<int>> _sessionQuestRewardItems = new();
    private int _lastTurnInQuestId;
    private DateTime _lastTurnInUtc = DateTime.MinValue;

    // Player's active quests (IDs only, kept in RAM): the denominator of quest-gated drop rates.
    private readonly HashSet<int> _activeQuestIds = new();
    private bool _activeQuestsKnown;
    public long SessionQuestRewardsExcluded { get; private set; }
    public long SessionUnattributedDropsSkipped { get; private set; }

    // Total cumulative statistics for this session (for UI/status reporting)
    public long SessionPacketsProcessed { get; private set; }
    public long SessionKillsRecorded { get; private set; }
    public long SessionDropsRecorded { get; private set; }
    public long SessionMapsVisited { get; private set; }

    public bool CollectCombatDetails { get; set; } = true;

    private sealed class ActiveMonsterState
    {
        public int MapID { get; set; }
        public int MonsterID { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Cell { get; set; } = string.Empty;
        public int CurrentHP { get; set; }
        public int MaxHP { get; set; }
        public int Level { get; set; }
        public DateTime LastAttackUtc { get; set; } = DateTime.MinValue;
        public DateTime LastDeathCountedUtc { get; set; } = DateTime.MinValue;

        /// <summary>Death time awaiting its "respawnMon" (MinValue when the monster is alive or already measured).</summary>
        public DateTime PendingRespawnSinceUtc { get; set; } = DateTime.MinValue;

        public string Key => GameDatabase.GetMonsterKey(MonsterID, Name);
    }

    /// <summary>
    /// Atomically swaps out the accumulated delta since the last flush and returns it.
    /// </summary>
    public GameDatabase TakeDeltaSnapshot()
    {
        lock (_sync)
        {
            CommitEndedPvpMatchIfDueLocked();
            SettleAnnouncedDropsLocked(onlyOld: true);
            FinalizeDueCreditedKillsLocked(PacketTimeUtc);
            CommitDueSharedKillsLocked(PresenceClockUtc());
            CloseTurnInsLocked(PacketTimeUtc);
            SamplerHousekeepingLocked(PacketTimeUtc);
            var snapshot = _delta;
            _delta = new GameDatabase();
            FlushSamplerSinksLocked(snapshot); // schema 11: the sampler sinks go into the totals and SamplerByPhase
            snapshot.CollectorVersions[CollectorInfo.Version] = 1; // one flush by this build
            return snapshot;
        }
    }

    public bool HasPendingChanges()
    {
        lock (_sync)
        {
            CommitEndedPvpMatchIfDueLocked();
            SettleAnnouncedDropsLocked(onlyOld: true);
            FinalizeDueCreditedKillsLocked(PacketTimeUtc);
            CommitDueSharedKillsLocked(PresenceClockUtc());
            CloseTurnInsLocked(PacketTimeUtc);
            return _samplerSinks.Count > 0
                || _delta.Maps.Count > 0
                || _delta.DropAttribution.Count > 0
                || _delta.Monsters.Count > 0
                || _delta.Items.Count > 0
                || _delta.Shops.Count > 0
                || _delta.Quests.Count > 0
                || _delta.Classes.Count > 0
                || _delta.Enhancements.Count > 0
                || _delta.Procs.Count > 0
                || _delta.Factions.Count > 0
                || _delta.XpToNextLevel.Count > 0
                || _delta.SellPrices.Count > 0
                || _delta.Pvp.Count > 0
                || _delta.ServerMessages.Count > 0
                || _delta.General.HasData
                || _delta.RoomCaps.Count > 0
                || !_delta.Economy.IsEmpty()
                || !_delta.CombatWorld.IsEmpty;
        }
    }

    /// <summary>
    /// Processes a Flash "pext" JSON string or serialized JObject.
    /// </summary>
    public void ProcessExtensionPacketJson(string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
            return;

        JObject root;
        try
        {
            root = JObject.Parse(rawJson);
        }
        catch
        {
            return;
        }

        ProcessExtensionPacketJObject(root);
    }

    private int _lastSellRequestItemId;
    private DateTime _lastSellRequestUtc = DateTime.MinValue;

    /// <summary>
    /// Server "sellItem" (verified keys): { intAmount, bCoins, iQty, CharItemID, iQtyNow }. Paired with the client's
    /// sell request of the last 5 s to know the item; CharItemID / iQtyNow (personal inventory state) are never stored.
    /// </summary>
    private void HandleSellItemResponse(JObject dataObj)
    {
        var itemId = _lastSellRequestItemId;
        var recent = (PacketTimeUtc - _lastSellRequestUtc).TotalSeconds <= 5.0;
        _lastSellRequestItemId = 0;
        var amount = ParseInt(dataObj["intAmount"], -1);
        if (!recent || itemId <= 0 || amount < 0)
            return;
        if (!_delta.SellPrices.TryGetValue(itemId, out var price))
            _delta.SellPrices[itemId] = price = new CapturedSellPrice { ItemID = itemId };
        price.Amount = amount;
        price.Coins = ParseBool(dataObj["bCoins"], false);
        price.Quantity = ParseInt(dataObj["iQty"], 1);
        price.Samples++;
        if ((price.AmountByQuantity ??= new()).ContainsKey(price.Quantity) || price.AmountByQuantity.Count < CapturedSellPrice.MaxQuantities)
            price.AmountByQuantity[price.Quantity] = amount;
        price.LastSeenUtc = PacketTimeUtc;
    }

    public void ProcessExtensionPacketJObject(JObject root)
    {
        var prms = root["params"] as JObject ?? root;
        var type = prms["type"]?.ToString();
        if (string.Equals(type, "str", StringComparison.OrdinalIgnoreCase))
        {
            // String packets: census only (command name, no payload). dataObj is ["cmd", "-1", ...].
            if (prms["dataObj"] is JArray strParts && strParts.Count > 0 && strParts[0]?.Type == JTokenType.String)
            {
                var strName = "str:" + Protocol.ProtocolNames.Safe(strParts[0]!.ToString());
                SchemaSampler.CountCommand(strName);
                lock (_sync)
                {
                    SettleAnnouncedDropsLocked();
                    SamplerHousekeepingLocked(PacketTimeUtc);
                    SchemaSampler.CountStringPacketShape(strParts, _selfUsername);
                    SchemaSampler.ObserveFields(Protocol.PacketDirection.Inbound, strName,
                        Diagnostics.PacketSchemaSampler.ArgumentObject(strParts[0]!.ToString(), strParts.Skip(2)));
                    NotePlayersOfStringPacketLocked(strParts);
                    NoteOtherPlayersOfStringLocked(strParts);
                    RecordFightStringLocked(strParts);
                    SchemaSampler.TryCaptureStringPacket(strParts, _selfPlayerEntityId, _selfUsername, _currentMapName);
                    HandleStringMessageLocked(strParts);
                    HandleMapSignalLocked(strParts);
                    if (string.Equals(strParts[0]!.ToString(), "respawnMon", StringComparison.Ordinal))
                        HandleRespawnMon(strParts, CombatClockUtc());
                    else if (string.Equals(strParts[0]!.ToString(), "spcs", StringComparison.Ordinal))
                        HandleMonsterSwapLocked(strParts);
                    HandleCombatWorldStringLocked(strParts);
                }
            }
            else
                SchemaSampler.CountCommand("dropped:no-command");
            return;
        }
        if (!string.Equals(type, "json", StringComparison.OrdinalIgnoreCase))
        {
            SchemaSampler.CountCommand("dropped:other-type");
            return;
        }

        var dataObj = prms["dataObj"] as JObject;
        var cmd = dataObj?["cmd"]?.ToString();
        if (dataObj == null || string.IsNullOrEmpty(cmd))
        {
            SchemaSampler.CountCommand("dropped:no-command");
            return;
        }

        lock (_sync)
        {
            SessionPacketsProcessed++;
            SettleAnnouncedDropsLocked(cmd is "dropItem" or "addItems" ? dataObj["items"] as JObject : null);
            SamplerHousekeepingLocked(PacketTimeUtc);
            NotePlayersOfPacketLocked(cmd, dataObj);
            NoteOtherPlayersLocked(cmd, dataObj);
            SchemaSampler.CountCommand(Protocol.ProtocolNames.Safe(cmd));
            SchemaSampler.ObserveFields(Protocol.PacketDirection.Inbound, cmd, dataObj);
            SchemaSampler.CountKeySet(cmd, dataObj);
            if (cmd == Diagnostics.PacketSchemaSampler.UserUpdateCommand)
                SchemaSampler.CountUserUpdateKeySet(dataObj, _selfUsername);
            if (cmd == "moveToArea")
                SchemaSampler.CountRosterKeys(dataObj, _selfUsername);
            CommitEndedPvpMatchIfDueLocked();
            FinalizeDueCreditedKillsLocked(PacketTimeUtc);
            HandleJsonMessageLocked(cmd, dataObj);
            HandleGeneralPacketLocked(cmd, dataObj);
            var sampleMap = cmd == "moveToArea"
                ? GameDatabase.NormalizeMapName(dataObj["strMapName"]?.ToString())
                : _currentMapName;
            SchemaSampler.TryCaptureProtocol(cmd, dataObj, _selfPlayerEntityId, _selfUsername, sampleMap);
            ArchiveLocked(PacketDirection.Inbound, cmd, dataObj, sampleMap);
            RecordFightPacketLocked(cmd, dataObj); // before the handlers: they change what the fight starts from

            switch (cmd)
            {
                case "moveToArea":
                    HandleMoveToArea(dataObj);
                    break;
                case "ct":
                    var procsRecordedThisTick = new HashSet<int>();
                    HandleCombatTick(dataObj, procsRecordedThisTick);
                    HandlePlayerCombatTick(dataObj, procsRecordedThisTick);
                    if (CollectCombatDetails)
                        NoteForeignActsOnTargetsLocked(dataObj); // schema 11: after the packet's own results opened their fights
                    NotePingAnswersLocked(cmd, dataObj);
                    // v7: the packet's own results were filed with the auras before it; now its aura changes and deaths.
                    TrackAurasFromCombatTickLocked(dataObj);
                    CloseEndedFightsLocked();
                    SampleCombatPacketSchema(dataObj);
                    break;
                case "sar":
                    // v10 (G4): a single action result (real shape {"actionResult":{typ,hp,tInf,cInf},"iRes":1}: DoT/HoT
                    // ticks) is one "ct.sara" entry. Same per-result code, so own ticks count as damage and a monster's
                    // tick on self enters the HP explanation.
                    if (dataObj["actionResult"] is JObject)
                    {
                        var asTick = new JObject { ["cmd"] = "ct", ["sara"] = new JArray(new JObject { ["actionResult"] = dataObj["actionResult"]!.DeepClone(), ["iRes"] = dataObj["iRes"] ?? 1 }) };
                        var sarProcs = new HashSet<int>();
                        HandleCombatTick(asTick, sarProcs);
                        HandlePlayerCombatTick(asTick, sarProcs);
                    }
                    break;
                case "sars":
                    NotePingAnswersLocked(cmd, dataObj);
                    break;
                case "aura+":
                case "aura++":
                case "aura+p":
                case "aura-":
                case "aura=":
                    TrackAuraCommandLocked(dataObj, CombatClockUtc());
                    break;
                case "clearAuras":
                    // Real samples carry only "cmd" (sent with aura+p on login and class change): the own auras reset.
                    ClearOwnAurasLocked(CombatClockUtc());
                    break;
                case "event":
                    HandleZoneEventPacket(dataObj);
                    break;
                case "updateClass":
                    HandleUpdateClassPacket(dataObj);
                    break;
                case "equipItem":
                    HandleEquipItemPacket(dataObj);
                    break;
                case "sAct":
                    HandleSkillActionsPacket(dataObj);
                    break;
                case "stu":
                    HandleStatUpdatePacket(dataObj);
                    break;
                case "dropItem":
                    HandleDropItemPacket(dataObj);
                    break;
                case "addItems":
                    HandleAddItemsPacket(dataObj);
                    break;
                case "loadShop":
                    HandleLoadShopPacket(dataObj);
                    break;
                case "getQuests":
                    HandleGetQuestsPacket(dataObj);
                    break;
                case "ccqr":
                    HandleQuestCompleteResponse(dataObj);
                    break;
                case "monsterDrops":
                    HandleMonsterDropsPacket(dataObj);
                    break;
                case "addGoldExp":
                    HandleAddGoldExpPacket(dataObj);
                    break;
                case "addFaction":
                    HandleAddFactionPacket(dataObj);
                    break;
                case "levelUp":
                    HandleLevelUpPacket(dataObj);
                    break;
                case "loadInventoryBig":
                    // Sent once per login. Its content is not parsed here (1.7.1 reads owned items from the client object,
                    // PacketCollectorEngine.OwnedItems.cs); the event matters: a
                    // character just logged in, so the previous character's level/class/rank must not be reused.
                    ResetCharacterContextLocked();
                    RecordProcDefinitionsLocked(dataObj["procs"]);
                    break;
                case "sellItem":
                    HandleSellItemResponse(dataObj);
                    break;
                case "PVPE":
                    HandlePvpEventPacket(dataObj);
                    break;
                case "PVPS":
                    HandlePvpScorePacket(dataObj);
                    break;
                case "uotls":
                    HandleUserUpdatePacket(dataObj);
                    break;
                default:
                    HandleEconomyPacketLocked(cmd, dataObj);
                    break;
            }
            HandleCombatWorldPacketLocked(cmd, dataObj);
        }
    }

    /// <summary>
    /// Processes a client-sent %xt%zm%... packet string.
    /// </summary>
    public void ProcessClientPacket(string packet)
    {
        if (string.IsNullOrWhiteSpace(packet) || !packet.StartsWith("%xt%", StringComparison.Ordinal))
            return;

        // Format: %xt%zm%<cmd>%<areaId>%<arg0>%<arg1>%...
        var parts = SplitClientPacket(packet);
        if (parts.Length < 4)
        {
            SchemaSampler.CountCommand("dropped:short-client-packet");
            return;
        }

        var cmd = parts[2];

        lock (_sync)
        {
            SessionPacketsProcessed++;
            var arguments = ObserveClientPacketLocked(parts);
            NoteClientCommandLocked(parts);
            ArchiveLocked(PacketDirection.Outbound, cmd, arguments, _currentMapName);

            switch (cmd)
            {
                case "moveToCell":
                    if (parts.Length >= 6)
                    {
                        var cell = parts[4];
                        var pad = parts[5];
                        RecordCellVisit(_currentMapName, cell, pad);
                    }
                    break;

                case "getMapItem":
                    if (parts.Length >= 5 && int.TryParse(parts[4], out var mapItemId) && mapItemId > 0)
                    {
                        RecordMapItemRequest(_currentMapName, _currentCell, mapItemId);
                    }
                    break;

                case "acceptQuest":
                    if (parts.Length >= 5 && int.TryParse(parts[4], out var questId) && questId > 0)
                    {
                        RecordQuestAccepted(questId, _currentMapName);
                    }
                    break;

                case "sellItem":
                    // %xt%zm%sellItem%<room>%<ItemID>%<qty>%<CharItemID>% — only the item ID is kept (CharItemID is personal).
                    if (parts.Length >= 5 && int.TryParse(parts[4], out var sellItemId) && sellItemId > 0)
                    {
                        _lastSellRequestItemId = sellItemId;
                        _lastSellRequestUtc = PacketTimeUtc;
                    }
                    break;

                case "tryQuestComplete":
                    // Reward items arrive right after.
                    if (parts.Length >= 5 && int.TryParse(parts[4], out var completingQuestId) && completingQuestId > 0)
                    {
                        MarkQuestTurnIn(completingQuestId);
                        OpenTurnInLocked(parts, completingQuestId);
                    }
                    break;

                case "gar":
                    NotePingSentLocked(parts);
                    break;

                case "getDrop":
                    NotePickupRequestLocked();
                    break;
            }
        }
    }

    public void RecordMapSnapshot(
        string? mapName,
        string? mapFileName,
        string? currentCell,
        string? currentPad,
        IEnumerable<string>? mapCells,
        IEnumerable<Monster>? mapMonsters)
    {
        var normMap = GameDatabase.NormalizeMapName(mapName);
        if (string.IsNullOrEmpty(normMap))
            return;

        lock (_sync)
        {
            var isNewVisit = !string.Equals(_currentMapName, normMap, StringComparison.OrdinalIgnoreCase);
            if (isNewVisit && _currentMapName.Length > 0)
                EndAloneLocked(); // a room change whose moveToArea was not seen
            _currentMapName = normMap;
            if (!string.IsNullOrWhiteSpace(currentCell))
                _currentCell = currentCell;
            if (!string.IsNullOrWhiteSpace(currentPad))
                _currentPad = currentPad;

            var map = GetOrCreateMap(normMap);
            if (!string.IsNullOrWhiteSpace(mapFileName))
                map.FileName = mapFileName;
            if (isNewVisit)
            {
                map.Visits++;
                SessionMapsVisited++;
            }

            RecordCellVisit(normMap, _currentCell, _currentPad);

            if (mapCells != null)
            {
                foreach (var c in mapCells)
                {
                    if (!string.IsNullOrWhiteSpace(c) && !map.Cells.ContainsKey(c))
                        map.Cells[c] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
            }

            if (mapMonsters != null)
            {
                foreach (var m in mapMonsters)
                {
                    if (m == null || string.IsNullOrWhiteSpace(m.Name) || IsAnnouncedMonsterLocked(m.MapID, m.ID, m.HP))
                        continue;

                    if (_nextMonster.GetValueOrDefault(m.MapID) == m.ID)
                        _nextMonster.Remove(m.MapID); // alive already: registered from the client below
                    RegisterMonsterSpawn(
                        normMap,
                        m.MapID,
                        m.ID,
                        m.Name,
                        m.Cell ?? string.Empty,
                        0,
                        m.MaxHP,
                        m.Race ?? string.Empty,
                        string.Empty,
                        m.FileName ?? string.Empty,
                        m.HP);
                }
            }
        }
    }

    public void RecordCellChange(string? mapName, string? cell, string? pad)
    {
        lock (_sync)
        {
            var normMap = GameDatabase.NormalizeMapName(string.IsNullOrWhiteSpace(mapName) ? _currentMapName : mapName);
            RecordCellVisit(normMap, cell, pad);
        }
    }

    public void RecordMonsterKilled(int monMapId)
    {
        lock (_sync)
        {
            RegisterMonsterKillInternal(monMapId);
        }
    }

    public void RecordPlayerDeath()
    {
        lock (_sync)
        {
            var cellMonsters = GetMonstersInCell(_currentCell);
            foreach (var mon in cellMonsters)
            {
                RecordMonsterCombatLocked(mon, c => c.PlayerDeathsInCell++);
            }
        }
    }

    public void RecordCounterAttack(bool faded)
    {
        if (faded)
            return;

        lock (_sync)
        {
            var cellMonsters = GetMonstersInCell(_currentCell);
            foreach (var mon in cellMonsters)
            {
                RecordMonsterCombatLocked(mon, c => c.CounterAttacksObserved++);
            }
        }
    }

    public void RecordItemDropped(ItemBase? item, bool addedToInv, int quantityNow)
    {
        if (item == null || item.ID <= 0)
            return;

        lock (_sync)
        {
            UpsertItemFromModel(item);

            // Deduplicate if dropItem JSON packet already recorded this item within the last 1.5s
            var now = PacketTimeUtc;
            if (_recentDropItemTimes.TryGetValue(item.ID, out var prevTime) && (now - prevTime).TotalMilliseconds < 1500)
                return;

            _announcedDrops.Add((item, now));
        }
    }

    public void RecordShopLoaded(ShopInfo? shopInfo)
    {
        if (shopInfo == null || shopInfo.ID <= 0)
            return;

        lock (_sync)
        {
            var shop = GetOrCreateShop(shopInfo.ID);
            if (!string.IsNullOrWhiteSpace(shopInfo.Name))
                shop.Name = shopInfo.Name;
            if (!string.IsNullOrWhiteSpace(_currentMapName))
                shop.MapsSeen.Add(_currentMapName);
            shop.LastSeenUtc = PacketTimeUtc;

            if (shopInfo.Items is { Count: > 0 })
            {
                var capturedItems = new List<CapturedShopItem>(shopInfo.Items.Count);
                foreach (var si in shopInfo.Items)
                {
                    if (si == null || si.ID <= 0)
                        continue;

                    UpsertItemFromModel(si);

                    var csi = new CapturedShopItem
                    {
                        ShopItemID = si.ShopItemID,
                        ID = si.ID,
                        Name = si.Name ?? string.Empty,
                        Category = si.CategoryString ?? string.Empty,
                        Cost = si.Cost,
                        Coins = si.Coins,
                        Upgrade = si.Upgrade,
                        Level = si.Level,
                        MaxStack = Math.Max(1, si.MaxStack),
                        Quantity = si.Quantity,
                        Faction = si.Faction ?? string.Empty,
                        RequiredReputation = si.RequiredReputation,
                        TokenID = si.TokenID,
                        TokenQuantity = si.TokenQuantity,
                        TokenName = si.TokenName ?? string.Empty,
                        EnhancementPatternID = si.EnhancementPatternID,
                        ProcID = si.ProcID,
                        Meta = si.Meta ?? string.Empty
                    };

                    if (si.Requirements is { Count: > 0 })
                    {
                        foreach (var req in si.Requirements)
                        {
                            if (req == null || req.ID <= 0)
                                continue;
                            UpsertItemFromModel(req);
                            csi.Requirements.Add(new CapturedItemRequirement
                            {
                                ItemID = req.ID,
                                ItemName = req.Name ?? string.Empty,
                                Quantity = Math.Max(1, req.Quantity),
                                Temp = req.Temp
                            });
                        }
                    }

                    capturedItems.Add(csi);
                }

                if (capturedItems.Count > 0)
                    shop.Items = capturedItems;
            }
        }
    }

    public void RecordQuestModel(Quest? quest, bool accepted = false, bool turnedIn = false)
    {
        if (quest == null || quest.ID <= 0)
            return;

        lock (_sync)
        {
            var cq = GetOrCreateQuest(quest.ID);
            if (!string.IsNullOrWhiteSpace(quest.Name)) cq.Name = quest.Name;
            if (!string.IsNullOrWhiteSpace(quest.Description)) cq.Description = quest.Description;
            if (!string.IsNullOrWhiteSpace(quest.EndText)) cq.EndText = quest.EndText;
            cq.Once = quest.Once;
            cq.Upgrade = quest.Upgrade;
            if (quest.Level > 0) cq.Level = quest.Level;
            if (quest.Slot != 0) cq.Slot = quest.Slot;
            if (quest.Value != 0) cq.Value = quest.Value;
            if (!string.IsNullOrWhiteSpace(quest.Field)) cq.Field = quest.Field;
            if (quest.Index != 0) cq.Index = quest.Index;
            if (quest.Gold > 0) cq.Gold = quest.Gold;
            if (quest.XP > 0) cq.XP = quest.XP;
            if (quest.RequiredClassID > 0) cq.RequiredClassID = quest.RequiredClassID;
            if (quest.RequiredClassPoints > 0) cq.RequiredClassPoints = quest.RequiredClassPoints;
            if (quest.RequiredFactionId > 0) cq.RequiredFactionId = quest.RequiredFactionId;
            if (quest.RequiredFactionRep > 0) cq.RequiredFactionRep = quest.RequiredFactionRep;
            if (quest.Gold > 0 || quest.XP > 0)
                _questBases[quest.ID] = (quest.Gold, quest.XP);
            // Skua's quests come from getQuests: "reward" rows with type and rate, or its plain item list.
            if (quest.Rewards != null || quest.SimpleRewards != null)
                NoteRewardListLocked(quest.ID, quest.SimpleRewards is { Count: > 0 }
                    ? quest.SimpleRewards.Where(r => r != null && r.ID > 0).Select(r => new CapturedItemRequirement
                        { ItemID = r.ID, Quantity = Math.Max(1, r.Quantity), RewardType = r.Type, RatePercent = r.Rate }).ToList()
                    : (quest.Rewards ?? new()).Where(r => r != null && r.ID > 0).Select(r => new CapturedItemRequirement { ItemID = r.ID, Quantity = Math.Max(1, r.Quantity) }).ToList());

            if (quest.AcceptRequirements is { Count: > 0 })
            {
                cq.AcceptRequirements = quest.AcceptRequirements
                    .Where(r => r != null && r.ID > 0)
                    .Select(r =>
                    {
                        UpsertItemFromModel(r);
                        return new CapturedItemRequirement
                        {
                            ItemID = r.ID,
                            ItemName = r.Name ?? string.Empty,
                            Quantity = Math.Max(1, r.Quantity),
                            Temp = r.Temp
                        };
                    })
                    .ToList();
            }

            if (quest.Requirements is { Count: > 0 })
            {
                cq.Requirements = quest.Requirements
                    .Where(r => r != null && r.ID > 0)
                    .Select(r =>
                    {
                        UpsertItemFromModel(r);
                        return new CapturedItemRequirement
                        {
                            ItemID = r.ID,
                            ItemName = r.Name ?? string.Empty,
                            Quantity = Math.Max(1, r.Quantity),
                            Temp = r.Temp
                        };
                    })
                    .ToList();
            }

            if (quest.Rewards is { Count: > 0 })
            {
                var modelRewards = quest.Rewards
                    .Where(r => r != null && r.ID > 0)
                    .Select(r =>
                    {
                        UpsertItemFromModel(r);
                        CacheQuestRewardItem(quest.ID, r.ID);
                        return new CapturedItemRequirement
                        {
                            ItemID = r.ID,
                            ItemName = r.Name ?? string.Empty,
                            Quantity = Math.Max(1, r.Quantity),
                            Temp = r.Temp
                        };
                    })
                    .ToList();
                // Do not replace rewards parsed from getQuests (which carry type/rate) with the plain model list.
                if (!cq.Rewards.Any(r => r.RewardType.HasValue))
                    cq.Rewards = modelRewards;
            }

            if (turnedIn)
                MarkQuestTurnIn(quest.ID);

            if (accepted)
            {
                // Counted from the server's "acceptQuest" answer, not from this event (it repeats the packet).
                if (!string.IsNullOrWhiteSpace(_currentMapName))
                    cq.MapsAcceptedOn.Add(_currentMapName);
            }

            if (turnedIn)
            {
                // Counted from the server's "ccqr" answer.
                if (!string.IsNullOrWhiteSpace(_currentMapName))
                    cq.MapsTurnedInOn.Add(_currentMapName);
            }

            cq.LastSeenUtc = PacketTimeUtc;
        }
    }

    private void HandleMoveToArea(JObject dataObj)
    {
        var rawMapName = dataObj["strMapName"]?.ToString() ?? dataObj["areaName"]?.ToString();
        var normMap = GameDatabase.NormalizeMapName(rawMapName);
        if (string.IsNullOrEmpty(normMap))
            return;

        if (!string.IsNullOrEmpty(_pvpMap) && !string.Equals(_pvpMap, normMap, StringComparison.OrdinalIgnoreCase))
            EndPvpMatchLocked();
        _currentMapName = normMap;
        // A house room ("house-<id>") belongs to one player: it never goes into the shared journal.
        _currentRoom = normMap == "house" ? string.Empty : (dataObj["areaName"]?.ToString() ?? string.Empty).Trim().ToLowerInvariant();
        _currentCell = "Enter";
        _currentPad = "Spawn";
        _mapMonsters.Clear();
        _roomMonsters.Clear();
        _nextMonster.Clear();
        _lastSelfHp = -1;
        ResetManaSeriesLocked();
        ResetBenchRoomStateLocked();
        _roomPlayers = Unknown;

        var map = GetOrCreateMap(normMap);
        map.Visits++;
        SessionMapsVisited++;
        map.LastSeenUtc = PacketTimeUtc;

        var mapFileName = dataObj["strMapFileName"]?.ToString();
        if (!string.IsNullOrWhiteSpace(mapFileName))
            map.FileName = mapFileName;

        RecordCellVisit(normMap, _currentCell, _currentPad);

        // Real AQW keys (verified from live samples, 2026-11-20): "mondef" { MonID, strMonName, intLevel, sRace,
        // strMonFileName }, "monmap" { MonMapID, MonID, strFrame }, "monBranch" (capital B) { MonMapID, MonID, iLvl,
        // intHP, intHPMax, wDPS }. Lookups are case-insensitive and keep the older guesses as fallbacks.

        // 1. Parse mondef (monster definitions by MonID)
        var monDefs = new Dictionary<int, (string Name, int Level, int MaxHP, string Race, string Element, string FileName)>();
        if (GetArrayIgnoreCase(dataObj, "mondef") is { } monDefArray)
        {
            foreach (var token in monDefArray.OfType<JObject>())
            {
                var monId = ParseInt(token["MonID"]);
                if (monId <= 0)
                    continue;
                var name = token["strMonName"]?.ToString() ?? string.Empty;
                var level = ParseInt(token["intLevel"], ParseInt(token["iLvl"]));
                var maxHp = ParseInt(token["intHPMax"], ParseInt(token["intHP"]));
                var race = token["sRace"]?.ToString() ?? token["strRace"]?.ToString() ?? string.Empty;
                var element = token["strElement"]?.ToString() ?? token["sElmt"]?.ToString() ?? string.Empty;
                var file = token["strMonFileName"]?.ToString() ?? string.Empty;
                monDefs[monId] = (name, level, maxHp, race, element, file);
                _roomMonsters[monId] = new RoomMonster(name, level, maxHp, 0, race, element, file);
            }
        }

        // 2. Parse monmap (MonMapID -> strFrame cell)
        var monMapCells = new Dictionary<int, string>();
        if (GetArrayIgnoreCase(dataObj, "monmap") is { } monMapArray)
        {
            foreach (var token in monMapArray.OfType<JObject>())
            {
                var monMapId = ParseInt(token["MonMapID"]);
                var frame = token["strFrame"]?.ToString() ?? string.Empty;
                if (monMapId > 0 && !string.IsNullOrWhiteSpace(frame))
                {
                    monMapCells[monMapId] = frame;
                    if (!map.Cells.ContainsKey(frame))
                        map.Cells[frame] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        // 3. Parse monbranch (MonMapID instances)
        if (GetArrayIgnoreCase(dataObj, "monBranch") is { } monBranchArray)
        {
            foreach (var token in monBranchArray.OfType<JObject>())
            {
                var monMapId = ParseInt(token["MonMapID"]);
                var monId = ParseInt(token["MonID"]);
                if (monMapId <= 0)
                    continue;

                var hp = ParseInt(token["intHP"]);
                var maxHp = ParseInt(token["intHPMax"], hp);
                var level = ParseInt(token["iLvl"], ParseInt(token["intLevel"]));
                var weaponDps = ParseInt(token["wDPS"]);

                monDefs.TryGetValue(monId, out var def);
                monMapCells.TryGetValue(monMapId, out var cell);

                var finalName = !string.IsNullOrWhiteSpace(def.Name)
                    ? def.Name
                    : (token["strMonName"]?.ToString() ?? string.Empty);
                var finalLevel = level > 0 ? level : def.Level;
                var finalMaxHp = maxHp > 0 ? maxHp : def.MaxHP;

                if (_roomMonsters.TryGetValue(monId, out var kind))
                    _roomMonsters[monId] = kind with { Level = finalLevel, MaxHP = finalMaxHp, WeaponDps = weaponDps };

                if (!string.IsNullOrWhiteSpace(finalName))
                {
                    RegisterMonsterSpawn(
                        normMap,
                        monMapId,
                        monId,
                        finalName,
                        cell ?? string.Empty,
                        finalLevel,
                        finalMaxHp,
                        def.Race ?? string.Empty,
                        def.Element ?? string.Empty,
                        def.FileName ?? string.Empty,
                        hp > 0 ? hp : finalMaxHp,
                        weaponDps);
                }
            }
        }
    }

    private static JArray? GetArrayIgnoreCase(JObject obj, string key) =>
        obj.GetValue(key, StringComparison.OrdinalIgnoreCase) as JArray;

    private void HandleCombatTick(JObject dataObj, HashSet<int> procsRecordedThisTick)
    {
        var now = PacketTimeUtc;
        var monsterAurasThisTick = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var monsterTargetsThisTick = new Dictionary<int, HashSet<string>>();

        // 1. Direct action array "a"
        if (dataObj["a"] is JArray aArray)
        {
            foreach (var act in aArray.OfType<JObject>())
            {
                ProcessCombatAction(act, null, now, monsterAurasThisTick, monsterTargetsThisTick, procsRecordedThisTick);
            }
        }

        // 2. Skill action results "sarsa"
        if (dataObj["sarsa"] is JArray sarsaArray)
        {
            foreach (var sarsaEntry in sarsaArray.OfType<JObject>())
            {
                var outerCaster = sarsaEntry["cInf"]?.ToString();
                if (sarsaEntry["a"] is JArray innerActions)
                {
                    foreach (var act in innerActions.OfType<JObject>())
                    {
                        ProcessCombatAction(act, outerCaster, now, monsterAurasThisTick, monsterTargetsThisTick, procsRecordedThisTick);
                    }
                }
            }
        }

        // 3. Monster attacks, dodges, misses & DoT/HoT ticks in "sara" (actionResult entries)
        if (dataObj["sara"] is JArray saraArray)
        {
            foreach (var saraEntry in saraArray.OfType<JObject>())
            {
                var actionObj = saraEntry["actionResult"] as JObject ?? saraEntry;
                var outerCaster = saraEntry["cInf"]?.ToString();
                ProcessCombatAction(actionObj, outerCaster, now, monsterAurasThisTick, monsterTargetsThisTick, procsRecordedThisTick);
            }
        }

        // Update AoE MaxTargetsHit across all distinct player targets hit by each monster in this tick
        foreach (var (monMapId, targetSet) in monsterTargetsThisTick)
        {
            if (targetSet.Count > 0)
            {
                var mon = ResolveMonsterByMapId(monMapId);
                if (mon != null)
                    RecordMonsterCombatLocked(mon, c => c.MaxTargetsHit = Math.Max(c.MaxTargetsHit, targetSet.Count));
            }
        }

        // 4. Animations / special boss messages "anims" (captures non-generic animStr and msg)
        if (dataObj["anims"] is JArray animsArray)
        {
            HandleCombatAnimations(dataObj, animsArray, now, monsterAurasThisTick);
        }

        // 5. Monster HP state updates "m"
        if (dataObj["m"] is JObject mObj)
        {
            foreach (var prop in mObj.Properties())
            {
                if (!int.TryParse(prop.Name, out var monMapId) || prop.Value is not JObject monState)
                    continue;

                var newHpToken = monState["intHP"];
                if (newHpToken != null)
                {
                    var newHp = ParseInt(newHpToken, -1);
                    if (newHp == 0)
                    {
                        RegisterMonsterKillInternal(monMapId);
                    }
                    else if (newHp > 0 && _mapMonsters.TryGetValue(monMapId, out var active))
                    {
                        ApplyMonsterSwapLocked(monMapId);
                        active.CurrentHP = newHp;
                    }
                }
            }
        }
    }

    private void ProcessCombatAction(
        JObject act,
        string? fallbackCaster,
        DateTime now,
        HashSet<string> monsterAurasThisTick,
        Dictionary<int, HashSet<string>> monsterTargetsThisTick,
        HashSet<int> procsRecordedThisTick)
    {
        var cInf = act["cInf"]?.ToString() ?? fallbackCaster ?? string.Empty;
        var tInf = act["tInf"]?.ToString() ?? string.Empty;
        var actionCmd = act["cmd"]?.ToString();

        // Check if this action is a monster death notification (typ == "m" && hp/intState)
        var typ = act["typ"]?.ToString();
        if (string.Equals(typ, "m", StringComparison.OrdinalIgnoreCase))
        {
            var id = ParseInt(act["id"]);
            if (id > 0 && act["hp"] != null && ParseInt(act["cmd"] ?? act["intState"], 0) == 0)
            {
                // Handled via "m" dictionary or MonsterKilledMessage
            }
        }

        if (!CollectCombatDetails)
            return;

        // Monster attacking one or more players (ignore pure aura entries & DoT/HoT ticks)
        var targets = SplitEntityRefs(tInf);
        var playerTargets = targets.Where(t => t.StartsWith("p:", StringComparison.OrdinalIgnoreCase)).ToList();
        var rawType = act["type"]?.ToString();
        var isDotHotTick = string.IsNullOrEmpty(rawType) && string.Equals(typ, "d", StringComparison.OrdinalIgnoreCase);

        if (!IsAuraOnlyAction(act) &&
            !isDotHotTick &&
            cInf.StartsWith("m:", StringComparison.OrdinalIgnoreCase) &&
            playerTargets.Count > 0)
        {
            if (int.TryParse(cInf.AsSpan(2), out var monMapId))
            {
                var mon = ResolveMonsterByMapId(monMapId);
                if (mon != null)
                {
                    var hitType = (rawType ?? "hit").ToLowerInvariant();
                    var hp = ParseInt(act["hp"] ?? act["d"]);

                    // Ignore non-damaging "none" buff/cast markers with 0 hp
                    if (hitType == "none" && hp == 0)
                        goto ProcessAuras;

                    if (!monsterTargetsThisTick.TryGetValue(monMapId, out var tSet))
                    {
                        tSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        monsterTargetsThisTick[monMapId] = tSet;
                    }
                    foreach (var pt in playerTargets)
                        tSet.Add(pt);

                    RecordMonsterCombatLocked(mon, c => c.AddAttack(hitType, hp, playerTargets.Count));
                    if (_mapMonsters.TryGetValue(monMapId, out var activeState))
                        RecordMonsterAttackGapLocked(mon, activeState, now);
                }
            }
        }

        ProcessAuras:
        // Auras applied in this action (monster, player/party, and weapon procs)
        if (act["aura"] is JObject singleAura)
        {
            ProcessAuraObjectEnhanced(singleAura, cInf, tInf, actionCmd, now, monsterAurasThisTick, procsRecordedThisTick);
        }
        if (act["auras"] is JArray aurasArray)
        {
            foreach (var auraObj in aurasArray.OfType<JObject>())
            {
                ProcessAuraObjectEnhanced(auraObj, cInf, tInf, actionCmd, now, monsterAurasThisTick, procsRecordedThisTick);
            }
        }
    }

    private void HandleDropItemPacket(JObject dataObj)
    {
        if (dataObj["items"] is not JObject itemsObj)
            return;

        var now = PacketTimeUtc;
        foreach (var prop in itemsObj.Properties())
        {
            if (prop.Value is not JObject itemToken)
                continue;

            TakeAnnouncedDropLocked(itemToken, prop.Name);
            var item = UpsertItemFromJson(itemToken, prop.Name);
            if (item == null)
                continue;

            var qty = Math.Max(1, ParseInt(itemToken["iQty"], 1));
            // "dQty" is the amount that dropped (verified in real samples next to "iQty"); "iQty" can be the stack the
            // character already owns, so it is never used as the drop size.
            int? dropped = itemToken["dQty"] != null ? ParseInt(itemToken["dQty"], 0) : null;
            RecordPvpItemLocked(fromDrop: true, item.ID, item.Name, dropped ?? qty);
            _recentDropItemTimes[item.ID] = now;
            if (itemToken["dID"] != null && ParseInt(itemToken["dID"]) != item.ID)
                CountDropAttribution("keys:dID_is_not_ItemID"); // equal in every sample: tells when it stops being so
            if (!TryClaimQuestOfferLocked(item.ID, item.Name, dropped ?? qty, fromDrop: true))
                AttributeDropToMonster(item.ID, item.Name, item.Temp, qty, dropped, "dropItem");
        }
    }

    /// <summary>
    /// Passive capture of the server's official drop list (sent when any tool requests getMonsterDrops, e.g. the
    /// weekly/merge generators). Marks drops as official and quest-gated; never changes observed counts or rates.
    /// Shape: { MonMapID, items: { "&lt;ItemID&gt;": { ItemID, sName, bTemp, sReqQuests, questGated[], questObjective[] } } }
    /// (items may also arrive as an array).
    /// </summary>
    public long SessionOfficialDropListsCaptured { get; private set; }

    private void HandleMonsterDropsPacket(JObject dataObj)
    {
        var monMapId = ParseInt(dataObj["MonMapID"]);
        if (monMapId <= 0 || !_mapMonsters.TryGetValue(monMapId, out var active))
            return;

        IEnumerable<(JObject Item, string? Key)> entries = dataObj["items"] switch
        {
            JObject keyed => keyed.Properties().Where(p => p.Value is JObject).Select(p => ((JObject)p.Value, (string?)p.Name)),
            JArray arr => arr.OfType<JObject>().Select(o => (o, (string?)null)),
            _ => Enumerable.Empty<(JObject, string?)>()
        };

        var mon = GetOrCreateMonster(active.MonsterID, active.Name);
        foreach (var (itemObj, key) in entries)
        {
            var item = UpsertItemFromJson(itemObj, key);
            if (item == null)
                continue;

            if (!mon.Drops.TryGetValue(item.ID, out var drop))
                mon.Drops[item.ID] = drop = new CapturedDropStat { ItemID = item.ID, ItemName = item.Name, Temp = item.Temp };
            if (!string.IsNullOrWhiteSpace(item.Name))
                drop.ItemName = item.Name;
            drop.Temp |= item.Temp;
            drop.IsOfficialDrop = true;

            var gatedNames = ReadStringList(itemObj["questGated"]);
            drop.QuestGatedNames.UnionWith(gatedNames);
            drop.QuestObjectives.UnionWith(ReadStringList(itemObj["questObjective"]));
            if (gatedNames.Count > 0 || item.RequiredByQuestIds.Count > 0)
            {
                drop.QuestGated = true;
                drop.RequiredQuestIds.UnionWith(item.RequiredByQuestIds);
            }
            else if (ParseBool(itemObj["bQuestGated"]))
            {
                // Real case: Dark Energy (11286) on "loweviathan", no quest named, iQSIndex 79 / iQSValue 5.
                drop.StoryGated = true;
            }
            drop.EventDrop |= ParseBool(itemObj["bEventDrop"]);
            if (itemObj["iQty"] != null) drop.OfficialQuantity = ParseInt(itemObj["iQty"]);
            if (itemObj["bVaryQty"] != null) drop.VaryQuantity = ParseBool(itemObj["bVaryQty"]);
            NoteKnownDropLocked(mon.Key, item.ID);
        }

        mon.OfficialDropsObservedUtc = PacketTimeUtc;
        DropRates.Recompute(mon);
        SessionOfficialDropListsCaptured++;
    }

    private static List<string> ReadStringList(JToken? token) => token switch
    {
        JArray arr => arr.Select(t => t?.ToString() ?? string.Empty).Where(s => !string.IsNullOrWhiteSpace(s)).ToList(),
        JValue v when !string.IsNullOrWhiteSpace(v.ToString()) => new List<string> { v.ToString() },
        _ => new List<string>()
    };

    private void HandleAddItemsPacket(JObject dataObj)
    {
        if (dataObj["items"] is not JObject itemsObj)
            return;

        var now = PacketTimeUtc;
        var isRecentMapItemPickup = _lastRequestedMapItemId > 0
            && string.Equals(_lastRequestedMapItemMap, _currentMapName, StringComparison.OrdinalIgnoreCase)
            && (now - _lastRequestedMapItemTimeUtc).TotalSeconds <= 4.0;

        foreach (var prop in itemsObj.Properties())
        {
            if (prop.Value is not JObject itemToken)
                continue;

            var announced = TakeAnnouncedDropLocked(itemToken, prop.Name);
            var item = UpsertItemFromJson(itemToken, prop.Name);
            if (item == null)
                continue;

            RecordPvpItemLocked(fromDrop: false, item.ID, item.Name, Math.Max(1, ParseInt(itemToken["iQty"], 1)));

            // A reward of an open turn-in first: AutoAdd rewards arrive here, also right after a map item was clicked.
            if (TryClaimQuestOfferLocked(item.ID, item.Name, Math.Max(1, ParseInt(itemToken["iQty"], 1)), fromDrop: false))
            {
                _recentDropItemTimes[item.ID] = now;
                continue;
            }

            if (isRecentMapItemPickup)
            {
                // The delta may have been flushed between getMapItem and addItems; recreate the entry if needed.
                var map = GetOrCreateMap(_currentMapName);
                if (!map.MapItems.TryGetValue(_lastRequestedMapItemId, out var mapItem))
                    map.MapItems[_lastRequestedMapItemId] = mapItem = new CapturedMapItem { MapItemID = _lastRequestedMapItemId };
                mapItem.GrantedItemIDs.Add(item.ID);
                mapItem.RequiredQuestIds.UnionWith(item.RequiredByQuestIds);
                if (_activeQuestsKnown)
                {
                    mapItem.GrantObservations++;
                    foreach (var questId in _activeQuestIds)
                        mapItem.ActiveQuestCounts[questId] = mapItem.ActiveQuestCounts.GetValueOrDefault(questId) + 1;
                }
                continue;
            }

            // If this item was NOT just announced by dropItem (e.g. temp quest items added directly via addItems on monster kill),
            // attribute it to the monster if a kill just happened or if it's a temporary item in combat.
            if (!_recentDropItemTimes.TryGetValue(item.ID, out var recentDropTime) || (now - recentDropTime).TotalMilliseconds >= 1500)
            {
                if (announced || item.Temp || (now - _lastKillTimeUtc).TotalSeconds <= 3.0)
                {
                    var qty = Math.Max(1, ParseInt(itemToken["iQty"], 1));
                    // In an addItems entry that carries "iQtyNow" (the new total), "iQty" is the amount added.
                    int? added = itemToken["iQtyNow"] != null ? qty : null;
                    _recentDropItemTimes[item.ID] = now;
                    AttributeDropToMonster(item.ID, item.Name, item.Temp, qty, added, "addItems");
                }
                else
                {
                    CountDropAttribution("items:outside_kill_window");
                    RecordUnattributedLocked(item.ID, item.Name, ParseInt(itemToken["iQty"], 1), "addItems");
                }
            }
        }
    }

    private void HandleLoadShopPacket(JObject dataObj)
    {
        if (dataObj["shopinfo"] is not JObject shopInfo)
            return;

        var shopId = ParseInt(shopInfo["ShopID"]);
        if (shopId <= 0)
            return;

        var shop = GetOrCreateShop(shopId);
        var shopName = shopInfo["sName"]?.ToString() ?? shopInfo["strName"]?.ToString();
        if (!string.IsNullOrWhiteSpace(shopName))
            shop.Name = shopName;
        if (!string.IsNullOrWhiteSpace(_currentMapName))
            shop.MapsSeen.Add(_currentMapName);
        shop.LastSeenUtc = PacketTimeUtc;

        if (shopInfo["items"] is JArray itemsArray)
        {
            var list = new List<CapturedShopItem>();
            foreach (var itemObj in itemsArray.OfType<JObject>())
            {
                var capturedItem = UpsertItemFromJson(itemObj, null, shopEntry: true);
                if (capturedItem == null)
                    continue;

                var csi = new CapturedShopItem
                {
                    ShopItemID = ParseInt(itemObj["ShopItemID"]),
                    ID = capturedItem.ID,
                    Name = capturedItem.Name,
                    Category = capturedItem.Category,
                    Cost = ParseInt(itemObj["iCost"]),
                    Coins = ParseInt(itemObj["bCoins"]) == 1 || ParseBool(itemObj["bCoins"]),
                    Upgrade = ParseInt(itemObj["bUpg"]) == 1 || ParseBool(itemObj["bUpg"]),
                    Level = ParseInt(itemObj["iLvl"]),
                    MaxStack = Math.Max(1, capturedItem.MaxStack),
                    Quantity = itemObj["iQty"] != null ? ParseInt(itemObj["iQty"]) : null,
                    TokenID = ParseInt(itemObj["TokID"]),
                    TokenQuantity = NumberOrNull(itemObj["TokQty"]) ?? 0,
                    TokenName = itemObj["TokName"]?.ToString() ?? string.Empty,
                    Faction = itemObj["sFaction"]?.ToString() ?? string.Empty,
                    RequiredReputation = ParseInt(itemObj["iReqRep"]),
                    EnhancementPatternID = ParseInt(itemObj["EnhPatternID"]),
                    ProcID = ParseInt(itemObj["ProcID"]),
                    Meta = itemObj["sMeta"]?.ToString() ?? string.Empty
                };

                if (itemObj["turnin"] is JArray turninArr)
                {
                    foreach (var reqObj in turninArr.OfType<JObject>())
                    {
                        var reqItemId = ParseInt(reqObj["ItemID"]);
                        var reqQty = Math.Max(1, ParseInt(reqObj["iQty"], 1));
                        var reqName = reqObj["sName"]?.ToString() ?? string.Empty;
                        if (reqItemId > 0)
                        {
                            csi.Requirements.Add(new CapturedItemRequirement
                            {
                                ItemID = reqItemId,
                                ItemName = reqName,
                                Quantity = reqQty
                            });
                        }
                    }
                }

                list.Add(csi);
            }

            if (list.Count > 0)
                shop.Items = list;
        }
    }

    private void HandleGetQuestsPacket(JObject dataObj)
    {
        if (dataObj["quests"] is not JObject questsObj)
            return;

        foreach (var prop in questsObj.Properties())
        {
            if (prop.Value is not JObject qObj)
                continue;

            var questId = ParseInt(qObj["QuestID"], ParseInt(prop.Name));
            if (questId <= 0)
                continue;

            var cq = GetOrCreateQuest(questId);
            var name = qObj["sName"]?.ToString();
            if (!string.IsNullOrWhiteSpace(name)) cq.Name = name;
            var desc = qObj["sDesc"]?.ToString();
            if (!string.IsNullOrWhiteSpace(desc)) cq.Description = desc;
            var endText = qObj["sEndText"]?.ToString();
            if (!string.IsNullOrWhiteSpace(endText)) cq.EndText = endText;

            cq.Once = ParseInt(qObj["bOnce"]) == 1 || ParseBool(qObj["bOnce"]);
            cq.Upgrade = ParseInt(qObj["bUpg"]) == 1 || ParseBool(qObj["bUpg"]);
            cq.Level = ParseInt(qObj["iLvl"], cq.Level);
            cq.Slot = ParseInt(qObj["iSlot"], cq.Slot);
            cq.Value = ParseInt(qObj["iValue"], cq.Value);
            cq.Gold = ParseInt(qObj["iGold"], cq.Gold);
            cq.XP = ParseInt(qObj["iExp"], cq.XP);
            cq.RequiredClassID = ParseInt(qObj["iClass"], cq.RequiredClassID);
            cq.RequiredClassPoints = ParseInt(qObj["iReqCP"], cq.RequiredClassPoints);
            cq.RequiredFactionId = ParseInt(qObj["FactionID"], cq.RequiredFactionId);
            cq.RequiredFactionRep = ParseInt(qObj["iReqRep"], cq.RequiredFactionRep);
            var field = qObj["sField"]?.ToString();
            if (!string.IsNullOrWhiteSpace(field)) cq.Field = field;
            cq.Index = ParseInt(qObj["iIndex"], cq.Index);
            if (qObj["iRep"] != null) cq.Rep = ParseInt(qObj["iRep"]);
            if (qObj["iDaily"] != null) cq.Daily = ParseInt(qObj["iDaily"]);
            if (qObj["iWar"] != null) cq.War = ParseInt(qObj["iWar"]);
            if (qObj["bGuild"] != null) cq.Guild = ParseBool(qObj["bGuild"]);
            if (qObj["bStaff"] != null) cq.Staff = ParseBool(qObj["bStaff"]);
            var faction = qObj["sFaction"]?.ToString();
            if (!string.IsNullOrWhiteSpace(faction)) cq.Faction = faction;
            _questBases[questId] = (cq.Gold, cq.XP);

            // Parse turnin requirements if present
            if (qObj["turnin"] is JArray turninArr)
            {
                var reqs = new List<CapturedItemRequirement>();
                foreach (var rObj in turninArr.OfType<JObject>())
                {
                    var itemId = ParseInt(rObj["ItemID"]);
                    var qty = Math.Max(1, ParseInt(rObj["iQty"], 1));
                    if (itemId > 0)
                    {
                        var itemName = string.Empty;
                        if (qObj["oItems"] is JObject oItems && oItems[itemId.ToString()] is JObject itemDef)
                        {
                            var upserted = UpsertItemFromJson(itemDef, itemId.ToString());
                            itemName = upserted?.Name ?? string.Empty;
                        }
                        reqs.Add(new CapturedItemRequirement
                        {
                            ItemID = itemId,
                            ItemName = itemName,
                            Quantity = qty
                        });
                    }
                }
                if (reqs.Count > 0)
                    cq.Requirements = reqs;
            }

            var rewards = ParseQuestRewards(questId, qObj, out var repeated);
            if (rewards.Count > 0)
            {
                cq.Rewards = rewards;
                cq.RepeatedRewards = repeated.Count > 0 ? repeated : null;
            }
            NoteRewardListLocked(questId, rewards.Concat(repeated).ToList());

            cq.LastSeenUtc = PacketTimeUtc;
        }
    }

    /// <summary>
    /// Reads quest rewards from a getQuests entry: "reward" holds one row per reward item
    /// ({ ItemID, iQty, iType, iRate }); "oRewards" groups the item definitions (e.g. "itemsS": { "0": {...} }).
    /// Every reward item is also cached for drop attribution.
    /// </summary>
    private List<CapturedItemRequirement> ParseQuestRewards(int questId, JObject qObj, out List<CapturedItemRequirement> repeated)
    {
        var defsById = new Dictionary<int, CapturedItem>();
        var groupById = new Dictionary<int, string>();
        repeated = new List<CapturedItemRequirement>();
        if (qObj["oRewards"] is JObject oRewards)
        {
            foreach (var group in oRewards.Properties().Where(p => p.Value is JObject))
            {
                foreach (var itemProp in ((JObject)group.Value).Properties())
                {
                    if (itemProp.Value is not JObject itemDef)
                        continue;
                    var upserted = UpsertItemFromJson(itemDef, null);
                    if (upserted != null)
                    {
                        defsById[upserted.ID] = upserted;
                        groupById.TryAdd(upserted.ID, group.Name);
                    }
                }
            }
        }

        IEnumerable<JObject> rows = qObj["reward"] switch
        {
            JArray arr => arr.OfType<JObject>(),
            JObject single when single["ItemID"] != null => new[] { single },
            JObject keyed => keyed.Properties().Select(p => p.Value).OfType<JObject>(),
            _ => Enumerable.Empty<JObject>()
        };

        var rewards = new List<CapturedItemRequirement>();
        foreach (var row in rows)
        {
            var itemId = ParseInt(row["ItemID"]);
            if (itemId <= 0)
                continue;
            defsById.TryGetValue(itemId, out var def);
            (rewards.Any(r => r.ItemID == itemId) ? repeated : rewards).Add(new CapturedItemRequirement
            {
                ItemID = itemId,
                ItemName = def?.Name ?? string.Empty,
                Quantity = Math.Max(1, ParseInt(row["iQty"], 1)),
                Temp = def?.Temp ?? false,
                RewardGroup = groupById.GetValueOrDefault(itemId),
                RewardType = row["iType"] != null ? ParseInt(row["iType"]) : null,
                RatePercent = row["iRate"] != null ? ParseDoubleSafe(row["iRate"], 100) : null
            });
            CacheQuestRewardItem(questId, itemId);
        }

        // Reward definitions without a matching "reward" row still identify reward items for attribution.
        foreach (var id in defsById.Keys)
            CacheQuestRewardItem(questId, id);

        return rewards;
    }

    /// <summary>
    /// "addFaction" (verified keys): { faction: { FactionID, sName, iRank, iRep, iSpillRep, iRepToRank, CharFactionID } }.
    /// Only the ID → name pair is kept; the player's rank and reputation are never stored.
    /// </summary>
    private void HandleAddFactionPacket(JObject dataObj)
    {
        if (dataObj["faction"] is JObject faction)
            RecordFactionInternal(ParseInt(faction["FactionID"]), faction["sName"]?.ToString());
    }

    /// <summary>
    /// "levelUp" (keys verified from the live skeleton): { intLevel, intExpToLevel, xp }. intExpToLevel is the XP needed
    /// for the next level (sent as a string at the cap); only level -> intExpToLevel is kept, never the player's xp.
    /// </summary>
    private void HandleLevelUpPacket(JObject dataObj)
    {
        var level = ParseInt(dataObj["intLevel"]);
        var toNext = ParseInt(dataObj["intExpToLevel"]);
        if (level is > 0 and <= 100)
            _currentLevel = level; // keep the per-level CP split exact right after a level-up
        if (level > 0 && toNext > 0)
            _delta.XpToNextLevel[level] = toNext;
    }

    /// <summary>Records faction ID → name pairs from the client's faction list (no reputation values).</summary>
    public void RecordFactionNames(IEnumerable<(int Id, string? Name)> factions)
    {
        lock (_sync)
        {
            foreach (var (id, name) in factions)
                RecordFactionInternal(id, name);
        }
    }

    private void RecordFactionInternal(int id, string? name)
    {
        if (id <= 0 || string.IsNullOrWhiteSpace(name))
            return;
        if (!_delta.Factions.TryGetValue(id, out var f))
            _delta.Factions[id] = f = new CapturedFaction { ID = id };
        f.Name = name.Trim();
        f.LastSeenUtc = PacketTimeUtc;
    }

    private void RegisterMonsterSpawn(
        string normMap,
        int monMapId,
        int monId,
        string name,
        string cell,
        int level,
        int maxHp,
        string race,
        string element,
        string fileName,
        int currentHp,
        int weaponDps = 0)
    {
        var map = GetOrCreateMap(normMap);
        if (!string.IsNullOrWhiteSpace(cell) && !map.Cells.ContainsKey(cell))
            map.Cells[cell] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (monMapId > 0)
        {
            if (!map.Monsters.TryGetValue(monMapId, out var spawn))
            {
                spawn = new CapturedMapMonsterSpawn { MapID = monMapId };
                map.Monsters[monMapId] = spawn;
            }
            if (monId > 0) spawn.MonsterID = monId;
            if (!string.IsNullOrWhiteSpace(name)) spawn.Name = name;
            if (!string.IsNullOrWhiteSpace(cell)) spawn.Cell = cell;
            if (level > 0) spawn.Level = level;
            if (weaponDps > 0) spawn.WeaponDps = weaponDps;
            if (maxHp > 0) spawn.MaxHP = maxHp;
            if (!string.IsNullOrWhiteSpace(race)) spawn.Race = race;
            if (!string.IsNullOrWhiteSpace(element)) spawn.Element = element;
            if (!string.IsNullOrWhiteSpace(fileName)) spawn.FileName = fileName;

            if (!_mapMonsters.TryGetValue(monMapId, out var active))
            {
                active = new ActiveMonsterState { MapID = monMapId };
                _mapMonsters[monMapId] = active;
            }
            if (monId > 0) active.MonsterID = monId;
            if (!string.IsNullOrWhiteSpace(name)) active.Name = name;
            if (!string.IsNullOrWhiteSpace(cell)) active.Cell = cell;
            if (maxHp > 0) active.MaxHP = maxHp;
            if (level > 0) active.Level = level;
            active.CurrentHP = currentHp > 0 ? currentHp : maxHp;
        }

        var mon = GetOrCreateMonster(monId, name);
        if (level > 0) mon.Level = level;
        if (weaponDps > 0) mon.WeaponDps = weaponDps;
        if (maxHp > 0) mon.MaxHP = Math.Max(mon.MaxHP, maxHp);
        if (!string.IsNullOrWhiteSpace(race) && race != "None") mon.Race = race;
        if (!string.IsNullOrWhiteSpace(element) && element != "None") mon.Element = element;
        if (!string.IsNullOrWhiteSpace(fileName)) mon.FileName = fileName;

        if (!mon.MapsSeen.TryGetValue(normMap, out var cells))
        {
            cells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            mon.MapsSeen[normMap] = cells;
        }
        if (!string.IsNullOrWhiteSpace(cell))
            cells.Add(cell);
    }

    private void RegisterMonsterKillInternal(int monMapId)
    {
        var now = CombatClockUtc();
        if (_mapMonsters.TryGetValue(monMapId, out var active))
        {
            // Deduplicate if both "ct.m" and MonsterKilledMessage report the same death within 400ms
            if ((now - active.LastDeathCountedUtc).TotalMilliseconds < 400)
                return;

            // Dead already and its next monster announced: that one lived without a "respawnMon" being seen, and it died now.
            if (active.PendingRespawnSinceUtc != DateTime.MinValue)
                ApplyMonsterSwapLocked(monMapId);

            // A death in the room is only used for respawn timing: it may be another player's kill. Kills for drop
            // rates are counted when this client is credited ("addGoldExp", see CreditKillLocked).
            active.LastDeathCountedUtc = now;
            active.PendingRespawnSinceUtc = now;
            active.CurrentHP = 0;
            // v7: the fight on it ends; closed after the packet's own results (next ct end).
            NoteMonsterDeathForFightLocked(monMapId, CombatClockUtc());
        }
    }

    /// <summary>
    /// A kill credited to this client: the server sent its "addGoldExp" (typ "m") for that MonMapID. It is sent to every
    /// player with a share of the kill (damage, aura, debuff) and to no one else, so each client of an army counts its
    /// own share and receives its own drops. The kill stays pending for <see cref="DropRates.SimultaneousKillWindowMs"/>:
    /// a different monster credited within that window makes both ambiguous (their drops could belong to either).
    /// </summary>
    private void CreditKillLocked(ActiveMonsterState active, DateTime now)
    {
        FinalizeDueCreditedKillsLocked(now);
        NoteDropOrderLocked(active.Key, now);
        NoteKillForTurnInsLocked(active.Key, now);

        var kill = new CreditedKill
        {
            At = now,
            MonsterId = active.MonsterID,
            Name = active.Name,
            MonsterKey = active.Key,
            QuestsKnown = _activeQuestsKnown,
            QuestSetKey = _activeQuestsKnown ? DropRates.QuestSetKey(_activeQuestIds) : string.Empty,
            Quests = _activeQuestsKnown ? _activeQuestIds.ToArray() : Array.Empty<int>()
        };
        var nowAmbiguous = new List<CreditedKill>();
        foreach (var other in _pendingCreditedKills)
        {
            if (!string.Equals(other.MonsterKey, kill.MonsterKey, StringComparison.OrdinalIgnoreCase) &&
                (now - other.At).TotalMilliseconds <= DropRates.SimultaneousKillWindowMs)
            {
                other.Ambiguous = true;
                kill.Ambiguous = true;
                other.Partners.Add(kill.MonsterKey);
                kill.Partners.Add(other.MonsterKey);
                nowAmbiguous.Add(other);
            }
        }
        if (kill.Ambiguous)
            nowAmbiguous.Add(kill);
        kill.SharedId = ContributeSharedKillLocked(active, kill, now, nowAmbiguous);
        _pendingCreditedKills.Add(kill);
        _lastCreditedKill = kill;
        _lastKillTimeUtc = now;
        SessionKillsRecorded++;
    }

    /// <summary>
    /// Puts the credit into the PC's shared journal right away (all clients get "addGoldExp" within milliseconds, well
    /// before the "respawnMon" that closes the kill), together with the ambiguity it causes: everything a client learns
    /// about a shared kill goes to the journal when the packet arrives, so a client that then stays idle loses nothing.
    /// Null when there is no journal or room, or the journal fails: the kill is then counted by this client alone.
    /// </summary>
    private string? ContributeSharedKillLocked(ActiveMonsterState active, CreditedKill kill, DateTime now, List<CreditedKill> nowAmbiguous)
    {
        if (KillJournal == null || string.IsNullOrEmpty(_currentRoom))
            return null;
        var room = _currentRoom;
        var quests = kill.QuestsKnown ? _activeQuestIds.ToArray() : Array.Empty<int>();
        try
        {
            return KillJournal.Update(s =>
            {
                var shared = s.Contribute(room, active.MapID, ClientToken, now, kill.MonsterId, kill.Name, kill.QuestsKnown, quests, PresenceClockUtc());
                if (kill.Ambiguous)
                    s.MarkAmbiguous(shared.Id, kill.Partners);
                foreach (var other in nowAmbiguous.Where(k => k.SharedId != null))
                    s.MarkAmbiguous(other.SharedId!, other.Partners);
                return shared.Id;
            });
        }
        catch
        {
            CountDropAttribution("journal:unavailable");
            return null;
        }
    }

    private static SharedDrop ToSharedDrop(PendingDrop d) => new()
    {
        ItemId = d.ItemId,
        ItemName = d.ItemName,
        IsTemp = d.IsTemp,
        MeasuredQuantity = d.MeasuredQuantity,
        RequiredQuestIds = d.RequiredQuestIds
    };

    /// <summary>Counts the shared kills due at <paramref name="now"/> (wall time; from every client of this PC) into this delta.</summary>
    private void CommitDueSharedKillsLocked(DateTime now)
    {
        if (KillJournal == null)
            return;
        List<SharedKill> due;
        try { due = KillJournal.Update(s => s.TakeDue(now)); }
        catch { return; }
        foreach (var shared in due)
            CommitSharedKillLocked(shared);
    }

    /// <summary>Counts the shared kills that are due as of <paramref name="asOfUtc"/> (tests and diagnostics).</summary>
    public void CommitDueSharedKills(DateTime asOfUtc)
    {
        lock (_sync)
        {
            FinalizeDueCreditedKillsLocked(PacketTimeUtc);
            CommitDueSharedKillsLocked(asOfUtc);
        }
    }

    private void CommitSharedKillLocked(SharedKill shared)
    {
        var mon = GetOrCreateMonster(shared.MonsterId, shared.Name);
        CountDropAttribution("kills:shared_clients:" + Math.Min(shared.Clients.Count, 20));
        if (shared.Ambiguous)
        {
            mon.AmbiguousCreditedKills++;
            CountDropAttribution("kills:ambiguous");
            if (shared.Drops.Count > 0)
                CountDropAttribution("drops:ambiguous_discarded", shared.Drops.Count);
            RecordAmbiguousKillLocked(mon, shared.Partners, shared.Drops.Select(d => d.ItemId));
            return;
        }

        mon.CreditedKills++;
        if (shared.QuestsKnown)
        {
            var key = DropRates.QuestSetKey(shared.Quests);
            mon.CreditedKillsByActiveQuestSet[key] = mon.CreditedKillsByActiveQuestSet.GetValueOrDefault(key) + 1;
        }
        CountDropAttribution("kills:credited");
        var clients = shared.Clients.Distinct(StringComparer.Ordinal).ToList();
        var clientsKey = GroupDropSplit.ClientsKey(clients.Count);
        mon.CreditedKillsByClients = GroupDropSplit.Count(mon.CreditedKillsByClients, clientsKey, cap: GroupDropSplit.MaxClients + 1);
        foreach (var d in shared.Drops)
        {
            var dropStat = RecordCreditedDropLocked(mon, new PendingDrop(d.ItemId, d.ItemName, d.IsTemp, d.MeasuredQuantity, d.RequiredQuestIds), shared.QuestsKnown);
            // 1.9 per-kill concordance: receivers vs clients that could take the item (quest-gated: a known quest list
            // holding one of its required quests). A journal written by an older collector has no receivers: not split.
            var receivers = (d.Receivers ?? new List<string>()).Where(clients.Contains).Distinct(StringComparer.Ordinal).ToList();
            dropStat.CreditedDropsByClients = GroupDropSplit.Count(dropStat.CreditedDropsByClients, clientsKey, cap: GroupDropSplit.MaxClients + 1);
            if (receivers.Count == 0)
                continue;
            bool? QuestEligible(string client) =>
                d.RequiredQuestIds.Length == 0 ? true
                : shared.ClientQuests != null && shared.ClientQuests.TryGetValue(client, out var q) ? q.Any(d.RequiredQuestIds.Contains)
                : null;
            var eligible = clients.Count(c => QuestEligible(c) != false);
            dropStat.GroupReceipt = GroupDropSplit.Count(dropStat.GroupReceipt, GroupDropSplit.ReceiptKey(clients.Count, receivers.Count, eligible));
            dropStat.CreditedDropsQuestInactive += receivers.Count(r => QuestEligible(r) == false);
        }
        DropRates.Recompute(mon);
    }

    /// <summary>Commits the credited kills whose ambiguity window has passed (all of them when <paramref name="all"/>).</summary>
    private void FinalizeDueCreditedKillsLocked(DateTime now, bool all = false)
    {
        if (_pendingCreditedKills.Count == 0)
            return;
        var due = _pendingCreditedKills
            .Where(k => all || (now - k.At).TotalMilliseconds > DropRates.SimultaneousKillWindowMs)
            .ToList();
        foreach (var kill in due)
        {
            _pendingCreditedKills.Remove(kill);
            CommitCreditedKillLocked(kill);
        }
    }

    /// <summary>
    /// Counts a finalized credited kill. An unambiguous kill enters the denominators (all kills, and the exact active
    /// quest set when the list is known, so each kill counts once even with several required quests active) together
    /// with its drops; an ambiguous one is only counted as such and its drops are discarded.
    /// </summary>
    private void CommitCreditedKillLocked(CreditedKill kill)
    {
        kill.Finalized = true;
        if (kill.SharedId != null)
            return; // in the shared journal already (with its ambiguity and drops): counted once, by whichever client commits it
        var mon = GetOrCreateMonster(kill.MonsterId, kill.Name);
        if (kill.Ambiguous)
        {
            mon.AmbiguousCreditedKills++;
            CountDropAttribution("kills:ambiguous");
            if (kill.Drops.Count > 0)
                CountDropAttribution("drops:ambiguous_discarded", kill.Drops.Count);
            RecordAmbiguousKillLocked(mon, kill.Partners, kill.Drops.Select(d => d.ItemId));
            return;
        }

        mon.CreditedKills++;
        if (kill.QuestsKnown)
            mon.CreditedKillsByActiveQuestSet[kill.QuestSetKey] = mon.CreditedKillsByActiveQuestSet.GetValueOrDefault(kill.QuestSetKey) + 1;
        CountDropAttribution("kills:credited");
        // 1.9: a kill counted by this client alone is a group of one.
        var clientsKey = GroupDropSplit.ClientsKey(1);
        mon.CreditedKillsByClients = GroupDropSplit.Count(mon.CreditedKillsByClients, clientsKey, cap: GroupDropSplit.MaxClients + 1);
        foreach (var drop in kill.Drops)
        {
            var dropStat = RecordCreditedDropLocked(mon, drop, kill.QuestsKnown);
            dropStat.CreditedDropsByClients = GroupDropSplit.Count(dropStat.CreditedDropsByClients, clientsKey, cap: GroupDropSplit.MaxClients + 1);
            var questInactive = drop.RequiredQuestIds.Length > 0 && kill.QuestsKnown && !kill.Quests.Any(drop.RequiredQuestIds.Contains);
            dropStat.GroupReceipt = GroupDropSplit.Count(dropStat.GroupReceipt, GroupDropSplit.ReceiptKey(1, 1, questInactive ? 0 : 1));
            if (questInactive)
                dropStat.CreditedDropsQuestInactive++;
        }
        DropRates.Recompute(mon);
    }

    /// <summary>Keeps an ambiguous kill with the monsters it was credited with and the items received, outside the rates.</summary>
    private static void RecordAmbiguousKillLocked(CapturedMonster mon, IReadOnlyCollection<string>? partners, IEnumerable<int> items, int kills = 1)
    {
        var key = partners is { Count: > 0 and <= 6 } ? string.Join("+", partners) : CapturedAmbiguousKills.OtherPartners;
        var group = CapturedAmbiguousKills.Group(mon.AmbiguousKillGroups ??= new(StringComparer.Ordinal), key);
        group.Kills += kills;
        foreach (var itemId in items)
            BoundedCounts.Add(group.Items, itemId, 1, CapturedAmbiguousKills.MaxItems);
    }

    /// <summary>
    /// A drop credited to the previous kill less than 300 ms before this credit: either normal (fast kills, AoE) or a drop
    /// of this kill that overtook its "addGoldExp". The known drops of both monsters tell which; "order:drop_before_credit"
    /// keeps its old total.
    /// </summary>
    private void NoteDropOrderLocked(string monsterKey, DateTime now)
    {
        if (_lastAttributedDropUtc == DateTime.MinValue || (now - _lastAttributedDropUtc).TotalMilliseconds >= 300 || _lastCreditedKill == null)
            return;
        CountDropAttribution("order:drop_before_credit");
        if (string.Equals(_lastCreditedKill.MonsterKey, monsterKey, StringComparison.OrdinalIgnoreCase))
        {
            CountDropAttribution("order:same_monster");
            return;
        }
        var previous = _knownDrops.GetValueOrDefault(_lastCreditedKill.MonsterKey)?.Contains(_lastAttributedDropItem) == true;
        var next = _knownDrops.GetValueOrDefault(monsterKey)?.Contains(_lastAttributedDropItem) == true;
        CountDropAttribution(previous && !next ? "order:drop_of_previous" : next && !previous ? "order:drop_of_next" : previous ? "order:drop_of_both" : "order:drop_of_unknown");
    }

    private int _lastAttributedDropItem;

    private void CountDropAttribution(string key, long count = 1) =>
        _delta.DropAttribution[key] = _delta.DropAttribution.GetValueOrDefault(key) + count;

    /// <summary>
    /// Replaces the known active quest list (from the client's Bot.Quests.Active). Until the first sync the list is
    /// unknown and no quest-gated statistics are recorded, so partial knowledge never biases the rates.
    /// </summary>
    public void SyncActiveQuests(IEnumerable<int> activeQuestIds)
    {
        lock (_sync)
        {
            _activeQuestIds.Clear();
            foreach (var id in activeQuestIds)
                if (id > 0)
                    _activeQuestIds.Add(id);
            _activeQuestsKnown = true;
        }
    }

    public bool ActiveQuestsKnown
    {
        get { lock (_sync) return _activeQuestsKnown; }
    }

    /// <summary>
    /// Records how many players are in the current room of a map (Skua Map.PlayerCount). Only the peak is kept: a lower
    /// bound of the room cap, which the client does not expose. A count, never names.
    /// </summary>
    /// <summary>
    /// The client asked to move to cell <paramref name="number"/> (%xt%zm%mtcid%room%N%, CoreBots.PvPMove) while in
    /// <paramref name="cellBefore"/>; shortly after, the character is in <paramref name="cellAfter"/>. When the cell
    /// changed, that is one vote for "number N = cellAfter" on this map. Cell names only, nothing personal.
    /// </summary>
    public void RecordCellNumber(string? mapName, int number, string? cellBefore, string? cellAfter)
    {
        var normMap = GameDatabase.NormalizeMapName(mapName);
        var after = cellAfter?.Trim();
        if (string.IsNullOrEmpty(normMap) || number < 0 || string.IsNullOrEmpty(after) ||
            string.Equals(after, cellBefore?.Trim(), StringComparison.OrdinalIgnoreCase))
            return;
        lock (_sync)
        {
            var map = GetOrCreateMap(normMap);
            map.CellNumbers ??= new();
            if (!map.CellNumbers.TryGetValue(number, out var votes))
                map.CellNumbers[number] = votes = new Dictionary<string, long>(StringComparer.Ordinal);
            votes[after] = votes.GetValueOrDefault(after) + 1;
            SessionCellNumberSamples++;
        }
    }

    /// <summary>Cell-number votes recorded this session (shown in the plugin status).</summary>
    public long SessionCellNumberSamples { get; private set; }

    public void RecordPlayerCount(string? mapName, int playerCount)
    {
        var normMap = GameDatabase.NormalizeMapName(mapName);
        if (string.IsNullOrEmpty(normMap) || playerCount <= 0)
            return;
        lock (_sync)
        {
            var map = GetOrCreateMap(normMap);
            map.PlayerCountSamples++;
            if (string.Equals(normMap, _currentMapName, StringComparison.OrdinalIgnoreCase))
            {
                _roomPlayers = playerCount;
                NoteAloneReadLocked(playerCount);
            }
            if (playerCount > map.PeakPlayersObserved)
            {
                map.PeakPlayersObserved = playerCount;
                map.PeakPlayersObservedUtc = PacketTimeUtc;
            }
        }
    }

    // Respawn samples outside this window are discarded (missed packets, map changes, stale deaths).
    private const long MinRespawnSampleMs = 500;
    private const long MaxRespawnSampleMs = 10 * 60 * 1000;

    public long SessionRespawnSamples { get; private set; }

    /// <summary>
    /// String packet ["respawnMon", roomId, MonMapID] (verified from live samples, e.g. ["respawnMon", "-1", "13"]).
    /// The delay since the recorded kill of that MonMapID is a respawn sample for the spawn and for the monster.
    /// </summary>
    private void HandleRespawnMon(JArray parts, DateTime nowUtc)
    {
        if (parts.Count < 3 || !int.TryParse(parts[2]?.ToString(), out var monMapId))
            return;
        EndBenchLifeLocked(monMapId, nowUtc);
        // The monster is back: a later credit for this MonMapID in this room is a new death, not the shared one.
        if (KillJournal != null && !string.IsNullOrEmpty(_currentRoom))
        {
            var room = _currentRoom;
            try { KillJournal.Update(s => { s.CloseJoin(room, monMapId, nowUtc); return 0; }); }
            catch { }
        }
        if (!_mapMonsters.TryGetValue(monMapId, out var active))
            return;

        RecordRespawnTimeLocked(monMapId, active, nowUtc);
        ApplyMonsterSwapLocked(monMapId); // after the time above, which is about the one that died
    }

    private void RecordRespawnTimeLocked(int monMapId, ActiveMonsterState active, DateTime nowUtc)
    {
        var since = active.PendingRespawnSinceUtc;
        active.PendingRespawnSinceUtc = DateTime.MinValue;
        if (active.MaxHP > 0)
            active.CurrentHP = active.MaxHP;
        if (since == DateTime.MinValue || string.IsNullOrEmpty(_currentMapName))
            return;

        var ms = (long)(nowUtc - since).TotalMilliseconds;
        if (ms < 0 || ms > MaxRespawnSampleMs)
            return;

        var map = GetOrCreateMap(_currentMapName);
        if (!map.Monsters.TryGetValue(monMapId, out var spawn))
        {
            spawn = new CapturedMapMonsterSpawn { MapID = monMapId, MonsterID = active.MonsterID, Name = active.Name, Cell = active.Cell };
            map.Monsters[monMapId] = spawn;
        }
        var monster = GetOrCreateMonster(active.MonsterID, active.Name);
        // v7: every sample goes to the unfloored histogram; the legacy counters keep the 500 ms floor (comparable with older files).
        spawn.Respawn.AddUnfloored(ms);
        monster.Respawn.AddUnfloored(ms);
        SessionRespawnSamples++;
        if (AloneSinceLocked(since))
        {
            SessionSoloRespawnSamples++;
            foreach (var solo in new[] { spawn.SoloRespawn ??= new(), monster.SoloRespawn ??= new() })
            {
                solo.AddUnfloored(ms);
                if (ms >= MinRespawnSampleMs)
                    solo.Add(ms);
            }
        }
        if (ms < MinRespawnSampleMs)
            return;
        spawn.Respawn.Add(ms);
        monster.Respawn.Add(ms);
    }

    public long SessionKillRewardSamples { get; private set; }

    /// <summary>
    /// "addGoldExp" (verified keys): { typ "m" (monster) | "q" (quest), id = MonMapID for typ "m", intExp, bonusExp,
    /// intGold, bonusGold, iRep, bonusRep, FactionID }. Totals include the bonus, so base = total - bonus. Only monster
    /// kills are recorded here; quest rewards come from getQuests.
    /// </summary>
    private void HandleAddGoldExpPacket(JObject dataObj)
    {
        if (string.Equals(dataObj["typ"]?.ToString(), "q", StringComparison.OrdinalIgnoreCase))
            RecordQuestBonusLocked(dataObj);
        if (!string.Equals(dataObj["typ"]?.ToString(), "m", StringComparison.OrdinalIgnoreCase))
            return;
        var monMapId = ParseInt(dataObj["id"]);
        if (monMapId <= 0 || !_mapMonsters.TryGetValue(monMapId, out var active))
            return;

        CreditKillLocked(active, PacketTimeUtc);
        var mon = GetOrCreateMonster(active.MonsterID, active.Name);
        mon.KillRewards.Add(
            ParseInt(dataObj["intExp"]), ParseInt(dataObj["bonusExp"]),
            ParseInt(dataObj["intGold"]), ParseInt(dataObj["bonusGold"]),
            ParseInt(dataObj["iRep"]), ParseInt(dataObj["bonusRep"]),
            ParseInt(dataObj["FactionID"]));
        // Verified 2026-11-21: { ..., "iCP": 305, "bonusCP": 0 } on kills while the class is below rank 10.
        var totalCp = ParseInt(dataObj["iCP"]);
        var bonusCp = ParseInt(dataObj["bonusCP"]);
        mon.KillRewards.AddClassPoints(totalCp, bonusCp, _currentLevel);
        if (totalCp > 0)
        {
            var rank = CurrentClassRank();
            var monsterLevel = active.Level > 0 ? active.Level : mon.Level;
            if (rank > 0 && _currentLevel > 0 && monsterLevel > 0)
                mon.KillRewards.AddClassPointsContext(Math.Max(0, totalCp - Math.Max(0, bonusCp)), rank, _currentLevel - monsterLevel);
            if (_currentClassCp >= 0)
                _currentClassCp += totalCp; // the class keeps earning: rank may go up mid-session
        }
        SessionKillRewardSamples++;
    }

    private void MarkQuestTurnIn(int questId)
    {
        _lastTurnInQuestId = questId;
        _lastTurnInUtc = PacketTimeUtc;
    }

    private void CacheQuestRewardItem(int questId, int itemId)
    {
        if (questId <= 0 || itemId <= 0)
            return;
        if (!_sessionQuestRewardItems.TryGetValue(questId, out var set))
            _sessionQuestRewardItems[questId] = set = new HashSet<int>();
        set.Add(itemId);
    }

    /// <summary>
    /// True when an item that just arrived belongs to a quest turn-in rather than to a monster kill: a turn-in started
    /// within <see cref="QuestRewardWindowSeconds"/> and the item is one of that quest's known rewards, or the quest's
    /// rewards are unknown this session (then the item is ambiguous and is skipped rather than risk polluting drop rates).
    /// </summary>
    private bool IsLikelyQuestReward(int itemId, DateTime now)
    {
        if (_lastTurnInQuestId <= 0 || (now - _lastTurnInUtc).TotalSeconds > QuestRewardWindowSeconds)
            return false;
        if (_questRewardLists.TryGetValue(_lastTurnInQuestId, out var list))
            return list.Items.Contains(itemId);
        return !_sessionQuestRewardItems.TryGetValue(_lastTurnInQuestId, out var rewards) || rewards.Contains(itemId);
    }

    /// <summary>
    /// Credits an item that just arrived to the last kill credited to this client (within
    /// <see cref="DropAttributionWindowSeconds"/>). There is deliberately no "first monster in the cell" fallback, and a
    /// death in the room is not enough: items arriving without a recent credited kill come from quests, merges, map
    /// items, shops or another player's kill. The drop is committed with its kill (see CommitCreditedKillLocked).
    /// </summary>
    private void AttributeDropToMonster(int itemId, string itemName, bool isTemp, int quantity, int? measuredQuantity = null, string packet = "dropItem")
    {
        var now = PacketTimeUtc;

        if (IsLikelyQuestReward(itemId, now))
        {
            // A turn-in whose request was not seen: not a drop, and no statistics either.
            SessionQuestRewardsExcluded++;
            RecordUnattributedLocked(itemId, itemName, measuredQuantity ?? 1, packet, "unwatched_turnin");
            return;
        }

        FinalizeDueCreditedKillsLocked(now);
        var kill = _lastCreditedKill;
        if (kill == null || (now - kill.At).TotalSeconds > DropAttributionWindowSeconds)
        {
            SessionUnattributedDropsSkipped++;
            CountDropAttribution("drops:no_credited_kill");
            RecordUnattributedLocked(itemId, itemName, measuredQuantity ?? 1, packet);
            return;
        }

        _lastAttributedDropUtc = now;
        _lastAttributedDropItem = itemId;
        CountDropAttribution("delay_ms:" + DelayBucket((now - kill.At).TotalMilliseconds));
        var requiredBy = _sessionItemQuests.TryGetValue(itemId, out var itemQuests) ? itemQuests : Array.Empty<int>();
        var drop = new PendingDrop(itemId, itemName, isTemp, measuredQuantity, requiredBy);
        if (kill.SharedId != null)
        {
            // A drop of a shared kill joins it in the journal at once (the kill is counted CommitDelay after it opened,
            // past this window); the same item from another client is one drop.
            bool added;
            try { added = KillJournal!.Update(s => s.AddDrop(kill.SharedId, ToSharedDrop(drop), ClientToken)); }
            catch { added = false; }
            if (!added)
                CountDropAttribution("drops:shared_late");
        }
        else if (!kill.Finalized)
        {
            kill.Drops.Add(drop);
        }
        else if (kill.Ambiguous)
        {
            CountDropAttribution("drops:ambiguous_discarded");
            RecordAmbiguousKillLocked(GetOrCreateMonster(kill.MonsterId, kill.Name), kill.Partners, new[] { itemId }, kills: 0);
        }
        else
        {
            // The delta may have been flushed since the kill; GetOrCreateMonster recreates the entry.
            var mon = GetOrCreateMonster(kill.MonsterId, kill.Name);
            RecordCreditedDropLocked(mon, drop, kill.QuestsKnown);
            DropRates.Recompute(mon);
        }
    }

    /// <summary>Delay from the credited kill to its drop, in coarse buckets (diagnostic for the attribution windows).</summary>
    private static string DelayBucket(double ms) => ms switch
    {
        < 100 => "0000-0099",
        < 250 => "0100-0249",
        < 500 => "0250-0499",
        < 1000 => "0500-0999",
        < 2500 => "1000-2499",
        _ => "2500+"
    };

    private CapturedDropStat RecordCreditedDropLocked(CapturedMonster mon, PendingDrop drop, bool questsKnown)
    {
        if (!mon.Drops.TryGetValue(drop.ItemId, out var dropStat))
        {
            dropStat = new CapturedDropStat
            {
                ItemID = drop.ItemId,
                ItemName = drop.ItemName,
                Temp = drop.IsTemp
            };
            mon.Drops[drop.ItemId] = dropStat;
        }

        if (!string.IsNullOrWhiteSpace(drop.ItemName))
            dropStat.ItemName = drop.ItemName;
        dropStat.Temp |= drop.IsTemp;
        dropStat.CreditedDropEvents++;
        NoteKnownDropLocked(mon.Key, drop.ItemId);
        if (questsKnown)
            dropStat.CreditedTrackedDropEvents++;
        if (drop.MeasuredQuantity is > 0)
        {
            dropStat.MeasuredQuantity += drop.MeasuredQuantity.Value;
            dropStat.QuantitySamples++;
        }
        if (drop.RequiredQuestIds.Length > 0)
        {
            dropStat.QuestGated = true;
            dropStat.RequiredQuestIds.UnionWith(drop.RequiredQuestIds);
        }
        SessionDropsRecorded++;
        return dropStat;
    }

    private void RecordCellVisit(string normMap, string? cell, string? pad)
    {
        if (!string.IsNullOrWhiteSpace(cell))
            _currentCell = cell;
        if (!string.IsNullOrWhiteSpace(pad))
            _currentPad = pad;
        NotePositionChangeLocked();

        if (string.IsNullOrEmpty(normMap) || string.IsNullOrWhiteSpace(cell))
            return;

        var map = GetOrCreateMap(normMap);
        if (!map.Cells.TryGetValue(cell, out var pads))
        {
            pads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            map.Cells[cell] = pads;
        }
        if (!string.IsNullOrWhiteSpace(pad))
            pads.Add(pad);
    }

    private void RecordMapItemRequest(string normMap, string cell, int mapItemId)
    {
        if (string.IsNullOrEmpty(normMap) || mapItemId <= 0)
            return;

        var map = GetOrCreateMap(normMap);
        if (!map.MapItems.TryGetValue(mapItemId, out var mapItem))
        {
            mapItem = new CapturedMapItem { MapItemID = mapItemId };
            map.MapItems[mapItemId] = mapItem;
        }

        mapItem.TimesRequested++;
        if (!string.IsNullOrWhiteSpace(cell))
            mapItem.CellsSeen.Add(cell);
        mapItem.LastSeenUtc = PacketTimeUtc;

        _lastRequestedMapItemId = mapItemId;
        _lastRequestedMapItemMap = normMap;
        _lastRequestedMapItemTimeUtc = PacketTimeUtc;
    }

    private void RecordQuestAccepted(int questId, string normMap)
    {
        if (_activeQuestsKnown)
            _activeQuestIds.Add(questId);
        var cq = GetOrCreateQuest(questId);
        if (!string.IsNullOrEmpty(normMap))
            cq.MapsAcceptedOn.Add(normMap);
        cq.LastSeenUtc = PacketTimeUtc;
    }

    private CapturedItem? UpsertItemFromJson(JObject itemObj, string? fallbackIdKey, bool shopEntry = false)
    {
        var itemId = ParseInt(itemObj["ItemID"], ParseInt(fallbackIdKey));
        if (itemId <= 0)
            return null;

        if (!_delta.Items.TryGetValue(itemId, out var item))
        {
            item = new CapturedItem { ID = itemId };
            _delta.Items[itemId] = item;
        }

        var name = itemObj["sName"]?.ToString();
        if (!string.IsNullOrWhiteSpace(name)) item.Name = name.Trim();
        var desc = itemObj["sDesc"]?.ToString();
        if (!string.IsNullOrWhiteSpace(desc)) item.Description = desc;
        var cat = itemObj["sType"]?.ToString();
        if (!string.IsNullOrWhiteSpace(cat)) item.Category = cat;
        var stk = ParseInt(itemObj["iStk"]);
        if (stk > 0) item.MaxStack = Math.Max(item.MaxStack, stk);

        if (itemObj["bTemp"] != null)
            item.Temp = ParseInt(itemObj["bTemp"]) == 1 || ParseBool(itemObj["bTemp"]);
        if (itemObj["bCoins"] != null)
            item.Coins = ParseInt(itemObj["bCoins"]) == 1 || ParseBool(itemObj["bCoins"]);
        if (itemObj["bUpg"] != null)
            item.Upgrade = ParseInt(itemObj["bUpg"]) == 1 || ParseBool(itemObj["bUpg"]);
        if (itemObj["bHouse"] != null)
            item.House = ParseInt(itemObj["bHouse"]) == 1 || ParseBool(itemObj["bHouse"]);

        var group = itemObj["sES"]?.ToString();
        if (!string.IsNullOrWhiteSpace(group)) item.ItemGroup = group;
        var file = itemObj["sFile"]?.ToString();
        if (!string.IsNullOrWhiteSpace(file)) item.FileName = file;
        var link = itemObj["sLink"]?.ToString();
        if (!string.IsNullOrWhiteSpace(link)) item.FileLink = link;
        var meta = itemObj["sMeta"]?.ToString();
        if (!string.IsNullOrWhiteSpace(meta)) item.Meta = meta;
        var enh = ParseInt(itemObj["EnhPatternID"]);
        if (enh > 0) item.EnhancementPatternID = enh;

        // v6: item stats (real keys in proto_getQuests/addItems/dropItem/monsterDrops samples), for weapon range buckets.
        static int? IntOrNull(JToken? t) =>
            t != null && (t.Type == JTokenType.Integer || (t.Type == JTokenType.String && int.TryParse(t.ToString(), out _))) ? (int)t : null;
        item.ItemRange = IntOrNull(itemObj["iRng"]) ?? item.ItemRange;
        item.ItemDps = IntOrNull(itemObj["iDPS"]) ?? item.ItemDps;
        item.ItemLevel = IntOrNull(itemObj["iLvl"]) ?? item.ItemLevel;
        item.ItemRarity = IntOrNull(itemObj["iRty"]) ?? item.ItemRarity;
        RememberItemStats(item);

        // v8: the remaining item keys. A shop entry's iCost is the shop's price, kept with the shop.
        if (!shopEntry)
            item.Cost = IntOrNull(itemObj["iCost"]) ?? item.Cost;
        static string? TextOrNull(JToken? t) => t?.ToString() is { Length: > 0 } s ? s : null;
        item.Icon = TextOrNull(itemObj["sIcon"]) ?? item.Icon;
        item.Element = TextOrNull(itemObj["sElmt"]) ?? item.Element;
        if (itemObj["bStaff"] != null) item.Staff = ParseBool(itemObj["bStaff"]);
        if (itemObj["bPTR"] != null) item.Ptr = ParseBool(itemObj["bPTR"]);
        if (itemObj["bQuest"] != null) item.Quest = ParseBool(itemObj["bQuest"]);
        item.QuestStringIndex = IntOrNull(itemObj["iQSIndex"]) ?? item.QuestStringIndex;
        item.QuestStringValue = IntOrNull(itemObj["iQSValue"]) ?? item.QuestStringValue;
        // metaValues repeats sMeta in every sample (AutoAdd, Necromancer); it only speaks when sMeta is missing.
        if (string.IsNullOrWhiteSpace(meta) && item.Meta.Length == 0 && itemObj["metaValues"] is JObject metaValues && metaValues.Count > 0)
            item.Meta = string.Join(",", metaValues.Properties().Take(8).Select(p => p.Value.Type == JTokenType.Boolean ? p.Name : $"{p.Name}:{p.Value}"));

        // "sReqQuests": comma-separated IDs of the quests that use this item (a quest-gated item when non-empty).
        if (itemObj["sReqQuests"] is { } reqQuests)
        {
            var questIds = reqQuests.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(part => int.TryParse(part, out var id) ? id : 0).Where(id => id > 0).Distinct().ToArray();
            item.RequiredByQuestIds.UnionWith(questIds);
            _sessionItemQuests[item.ID] = questIds;
        }

        item.LastSeenUtc = PacketTimeUtc;
        return item;
    }

    private CapturedItem UpsertItemFromModel(ItemBase model)
    {
        if (!_delta.Items.TryGetValue(model.ID, out var item))
        {
            item = new CapturedItem { ID = model.ID };
            _delta.Items[model.ID] = item;
        }

        if (!string.IsNullOrWhiteSpace(model.Name)) item.Name = model.Name.Trim();
        if (!string.IsNullOrWhiteSpace(model.Description)) item.Description = model.Description;
        if (!string.IsNullOrWhiteSpace(model.CategoryString)) item.Category = model.CategoryString;
        if (model.MaxStack > 0) item.MaxStack = Math.Max(item.MaxStack, model.MaxStack);
        item.Temp = model.Temp;
        item.Coins = model.Coins;
        item.Upgrade = model.Upgrade;
        item.House = model.House;
        if (!string.IsNullOrWhiteSpace(model.ItemGroup)) item.ItemGroup = model.ItemGroup;
        if (!string.IsNullOrWhiteSpace(model.FileName)) item.FileName = model.FileName;
        if (!string.IsNullOrWhiteSpace(model.FileLink)) item.FileLink = model.FileLink;
        if (!string.IsNullOrWhiteSpace(model.Meta)) item.Meta = model.Meta;
        if (model.EnhancementPatternID > 0) item.EnhancementPatternID = model.EnhancementPatternID;
        item.LastSeenUtc = PacketTimeUtc;
        return item;
    }

    private CapturedMonster? ResolveMonsterFromEntityRef(string? entRef)
    {
        if (string.IsNullOrWhiteSpace(entRef) || !entRef.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
            return null;
        return int.TryParse(entRef.AsSpan(2), out var monMapId)
            ? ResolveMonsterByMapId(monMapId)
            : null;
    }

    private CapturedMonster? ResolveMonsterByMapId(int monMapId)
    {
        if (_mapMonsters.TryGetValue(monMapId, out var active))
            return GetOrCreateMonster(active.MonsterID, active.Name);

        if (_delta.Maps.TryGetValue(_currentMapName, out var map) &&
            map.Monsters.TryGetValue(monMapId, out var spawn))
        {
            return GetOrCreateMonster(spawn.MonsterID, spawn.Name);
        }

        return null;
    }

    private List<CapturedMonster> GetMonstersInCell(string? cell)
    {
        var result = new List<CapturedMonster>();
        if (string.IsNullOrWhiteSpace(cell))
            return result;

        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var active in _mapMonsters.Values)
        {
            if (string.Equals(active.Cell, cell, StringComparison.OrdinalIgnoreCase))
            {
                var mon = GetOrCreateMonster(active.MonsterID, active.Name);
                if (seenKeys.Add(mon.Key))
                    result.Add(mon);
            }
        }
        return result;
    }

    private CapturedMap GetOrCreateMap(string normMap)
    {
        if (!_delta.Maps.TryGetValue(normMap, out var map))
        {
            map = new CapturedMap { Name = normMap };
            _delta.Maps[normMap] = map;
        }
        map.LastSeenUtc = PacketTimeUtc;
        return map;
    }

    private CapturedMonster GetOrCreateMonster(int monId, string? name)
    {
        var key = GameDatabase.GetMonsterKey(monId, name);
        if (!_delta.Monsters.TryGetValue(key, out var mon))
        {
            mon = new CapturedMonster
            {
                Key = key,
                ID = monId,
                Name = name?.Trim() ?? string.Empty
            };
            _delta.Monsters[key] = mon;
        }
        else
        {
            if (monId > 0) mon.ID = monId;
            if (!string.IsNullOrWhiteSpace(name)) mon.Name = name.Trim();
        }
        mon.LastSeenUtc = PacketTimeUtc;
        return mon;
    }

    private CapturedShop GetOrCreateShop(int shopId)
    {
        if (!_delta.Shops.TryGetValue(shopId, out var shop))
        {
            shop = new CapturedShop { ID = shopId };
            _delta.Shops[shopId] = shop;
        }
        return shop;
    }

    private CapturedQuest GetOrCreateQuest(int questId)
    {
        if (!_delta.Quests.TryGetValue(questId, out var quest))
        {
            quest = new CapturedQuest { ID = questId };
            _delta.Quests[questId] = quest;
        }
        return quest;
    }

    private static int ParseInt(JToken? token, int fallback = 0)
    {
        if (token == null) return fallback;
        if (token.Type == JTokenType.Integer) return token.Value<int>();
        return int.TryParse(token.ToString(), out var v) ? v : fallback;
    }

    private static int ParseInt(string? str, int fallback = 0)
    {
        return !string.IsNullOrWhiteSpace(str) && int.TryParse(str, out var v) ? v : fallback;
    }

    private static bool ParseBool(JToken? token, bool fallback = false)
    {
        if (token == null) return fallback;
        if (token.Type == JTokenType.Boolean) return token.Value<bool>();
        if (token.Type == JTokenType.Integer) return token.Value<int>() != 0;
        var s = token.ToString();
        if (bool.TryParse(s, out var b)) return b;
        if (int.TryParse(s, out var i)) return i != 0;
        return fallback;
    }
}
