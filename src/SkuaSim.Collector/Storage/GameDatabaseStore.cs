using System.Text;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Storage;

/// <summary>
/// Thread-safe and multi-process-safe store that merges incremental deltas from
/// multiple running Skua/VibeSkua clients into a single unified gamedata.json.
/// </summary>
public sealed partial class GameDatabaseStore
{
    public const string DefaultMutexName = @"Global\SkuaSim_GameDatabase_Mutex_v1";

    /// <summary>Name of the cross-process lock every collector takes around a read-merge-write (tests use their own).</summary>
    public string MutexName { get; init; } = DefaultMutexName;

    /// <summary>How long <see cref="MergeInboxNow"/> waits for the lock before it fails (the data stays in the inbox).</summary>
    public TimeSpan MutexWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Receives problems that did not stop the flush (e.g. the primary was unreadable and the .bak was used).</summary>
    public Action<string>? ReportProblem { get; set; }

    // Deltas that could not be written to the inbox: kept in memory and written with the next one. _pendingFlushes counts
    // the deltas inside (TotalFlushesMerged grows by that much).
    private readonly object _flushLock = new();
    private GameDatabase? _pendingDelta;
    private int _pendingFlushes;

    /// <summary>True while saved data is not in gamedata.json yet: in the inbox folder, or in memory when that write failed.</summary>
    public bool HasPendingDelta
    {
        get
        {
            lock (_flushLock)
                if (_pendingDelta != null)
                    return true;
            return HasNewInboxFiles();
        }
    }

    // Unique per process instance: a recycled PID never overwrites an orphan .tmp left by a dead collector.
    private static readonly string TempFileTag = BuildTempFileTag();

    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        Formatting = Formatting.Indented,
        NullValueHandling = NullValueHandling.Ignore,
        DateTimeZoneHandling = DateTimeZoneHandling.Utc
    };

    public string PrimaryFilePath { get; }
    public IReadOnlyList<string> MirrorFilePaths { get; }

    public GameDatabaseStore(string primaryFilePath, IEnumerable<string>? mirrorFilePaths = null)
    {
        PrimaryFilePath = primaryFilePath;
        MirrorFilePaths = (mirrorFilePaths ?? Array.Empty<string>())
            .Where(p => !string.IsNullOrWhiteSpace(p) && !string.Equals(p, primaryFilePath, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Supplies offline quest knowledge (Skua's QuestData.json) for the v1 → v2 migration step. Optional.</summary>
    public Func<QuestCatalogHints>? QuestHintsProvider { get; set; }

    /// <summary>Path of the dated pre-migration backup written by the last migration (null when none happened).</summary>
    public string? LastMigrationBackupPath { get; private set; }

    /// <summary>
    /// Reads gamedata.json without the lock (it is only ever swapped whole), so a client that starts does not wait for the
    /// others. Data still in the inbox is not included.
    /// </summary>
    public GameDatabase LoadCurrent()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var db = LoadFromDiskInternal(PrimaryFilePath).Db;
                if (db.SchemaVersion < GameDatabase.CurrentSchemaVersion)
                    GameDatabaseMigrations.MigrateToCurrent(db, SafeHints()); // in memory only; the next merge persists it
                return db;
            }
            catch (GameDatabaseUnreadableException ex) when (attempt < 5 && ex.InnerException is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200); // read in the middle of another client's swap
            }
        }
    }

    /// <summary>
    /// Saves the delta and merges the whole inbox into gamedata.json now (see <see cref="SaveDelta"/> and
    /// <see cref="MergeInboxNow"/>). An older file is first backed up (dated copy next to it) and migrated to the current
    /// schema. When the merge fails (database unreadable, lock busy, disk error, newer schema) it throws, the delta waits in
    /// the inbox, and nothing is written over a file that could not be read.
    /// </summary>
    public GameDatabase FlushDelta(GameDatabase delta)
    {
        SaveToInbox(delta);
        return MergeInboxNow() ?? LoadCurrent(); // null: another client merged it in between
    }

    /// <summary>Merges the data of earlier failed flushes. Returns null when nothing was pending.</summary>
    public GameDatabase? FlushPending()
    {
        SaveToInbox(null);
        return MergeInboxNow();
    }

    private void Report(string message)
    {
        try { ReportProblem?.Invoke(message); }
        catch { /* a broken logger must not break the flush */ }
    }

    private QuestCatalogHints? SafeHints()
    {
        try { return QuestHintsProvider?.Invoke(); }
        catch { return null; }
    }

    public static void MergeInto(GameDatabase target, GameDatabase source)
    {
        // 1. Merge Maps
        foreach (var (mapKey, srcMap) in source.Maps)
        {
            var normKey = GameDatabase.NormalizeMapName(string.IsNullOrWhiteSpace(srcMap.Name) ? mapKey : srcMap.Name);
            if (string.IsNullOrEmpty(normKey))
                continue;

            if (!target.Maps.TryGetValue(normKey, out var dstMap))
            {
                dstMap = new CapturedMap { Name = normKey };
                target.Maps[normKey] = dstMap;
            }

            if (!string.IsNullOrWhiteSpace(srcMap.FileName))
                dstMap.FileName = srcMap.FileName;

            dstMap.Visits += srcMap.Visits;
            if (srcMap.LastSeenUtc > dstMap.LastSeenUtc)
                dstMap.LastSeenUtc = srcMap.LastSeenUtc;

            foreach (var (cellName, srcPads) in srcMap.Cells)
            {
                if (string.IsNullOrWhiteSpace(cellName))
                    continue;
                if (!dstMap.Cells.TryGetValue(cellName, out var dstPads))
                {
                    dstPads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    dstMap.Cells[cellName] = dstPads;
                }
                foreach (var pad in srcPads)
                {
                    if (!string.IsNullOrWhiteSpace(pad))
                        dstPads.Add(pad);
                }
            }

            foreach (var (monMapId, srcSpawn) in srcMap.Monsters)
            {
                if (!dstMap.Monsters.TryGetValue(monMapId, out var dstSpawn))
                {
                    dstSpawn = new CapturedMapMonsterSpawn { MapID = monMapId };
                    dstMap.Monsters[monMapId] = dstSpawn;
                }

                if (srcSpawn.MonsterID > 0) dstSpawn.MonsterID = srcSpawn.MonsterID;
                if (!string.IsNullOrWhiteSpace(srcSpawn.Name)) dstSpawn.Name = srcSpawn.Name;
                if (!string.IsNullOrWhiteSpace(srcSpawn.Cell)) dstSpawn.Cell = srcSpawn.Cell;
                if (srcSpawn.Level > 0) dstSpawn.Level = srcSpawn.Level;
                if (srcSpawn.MaxHP > 0) dstSpawn.MaxHP = srcSpawn.MaxHP;
                if (!string.IsNullOrWhiteSpace(srcSpawn.Race)) dstSpawn.Race = srcSpawn.Race;
                if (!string.IsNullOrWhiteSpace(srcSpawn.Element)) dstSpawn.Element = srcSpawn.Element;
                if (!string.IsNullOrWhiteSpace(srcSpawn.FileName)) dstSpawn.FileName = srcSpawn.FileName;
                if (srcSpawn.WeaponDps > 0) dstSpawn.WeaponDps = srcSpawn.WeaponDps;
                (dstSpawn.Respawn ??= new()).Merge(srcSpawn.Respawn);
                if (srcSpawn.SoloRespawn != null)
                    (dstSpawn.SoloRespawn ??= new()).Merge(srcSpawn.SoloRespawn);
            }

            foreach (var (mapItemId, srcMapItem) in srcMap.MapItems)
            {
                if (!dstMap.MapItems.TryGetValue(mapItemId, out var dstMapItem))
                {
                    dstMapItem = new CapturedMapItem { MapItemID = mapItemId };
                    dstMap.MapItems[mapItemId] = dstMapItem;
                }

                dstMapItem.TimesRequested += srcMapItem.TimesRequested;
                if (srcMapItem.LastSeenUtc > dstMapItem.LastSeenUtc)
                    dstMapItem.LastSeenUtc = srcMapItem.LastSeenUtc;

                foreach (var cell in srcMapItem.CellsSeen)
                    if (!string.IsNullOrWhiteSpace(cell))
                        dstMapItem.CellsSeen.Add(cell);

                foreach (var itemId in srcMapItem.GrantedItemIDs)
                    if (itemId > 0)
                        dstMapItem.GrantedItemIDs.Add(itemId);

                dstMapItem.RequiredQuestIds.UnionWith(srcMapItem.RequiredQuestIds);
                dstMapItem.GrantObservations += srcMapItem.GrantObservations;
                foreach (var (questId, count) in srcMapItem.ActiveQuestCounts)
                    dstMapItem.ActiveQuestCounts[questId] = dstMapItem.ActiveQuestCounts.GetValueOrDefault(questId) + count;
            }

            dstMap.CellNumbers ??= new();
            foreach (var (number, votes) in srcMap.CellNumbers ?? new())
            {
                if (!dstMap.CellNumbers.TryGetValue(number, out var dstVotes))
                    dstMap.CellNumbers[number] = dstVotes = new Dictionary<string, long>(StringComparer.Ordinal);
                foreach (var (cell, count) in votes)
                    dstVotes[cell] = dstVotes.GetValueOrDefault(cell) + count;
            }

            dstMap.PlayerCountSamples += srcMap.PlayerCountSamples;
            if (srcMap.PeakPlayersObserved > dstMap.PeakPlayersObserved)
            {
                dstMap.PeakPlayersObserved = srcMap.PeakPlayersObserved;
                dstMap.PeakPlayersObservedUtc = srcMap.PeakPlayersObservedUtc;
            }

            if (srcMap.ZoneEvents is { Count: > 0 })
            {
                dstMap.ZoneEvents ??= new Dictionary<string, CapturedZoneEvent>(StringComparer.OrdinalIgnoreCase);
                MergeZoneEvents(dstMap.ZoneEvents, srcMap.ZoneEvents);
            }
        }

        // 2. Merge Monsters
        foreach (var (monKey, srcMon) in source.Monsters)
        {
            var key = string.IsNullOrWhiteSpace(srcMon.Key)
                ? GameDatabase.GetMonsterKey(srcMon.ID, srcMon.Name)
                : srcMon.Key;

            // If we previously only knew this monster by name ("name:foo") and now have its ID ("id:123"),
            // or vice versa, check if a matching monster by ID or Name already exists.
            if (!target.Monsters.TryGetValue(key, out var dstMon))
            {
                if (srcMon.ID > 0 && !string.IsNullOrWhiteSpace(srcMon.Name))
                {
                    var nameFallbackKey = GameDatabase.GetMonsterKey(0, srcMon.Name);
                    if (target.Monsters.TryGetValue(nameFallbackKey, out var existingByName))
                    {
                        target.Monsters.Remove(nameFallbackKey);
                        existingByName.Key = key;
                        existingByName.ID = srcMon.ID;
                        target.Monsters[key] = existingByName;
                        dstMon = existingByName;
                    }
                }
                else if (srcMon.ID == 0 && !string.IsNullOrWhiteSpace(srcMon.Name))
                {
                    dstMon = target.Monsters.Values.FirstOrDefault(m =>
                        string.Equals(m.Name, srcMon.Name, StringComparison.OrdinalIgnoreCase));
                }

                if (dstMon == null)
                {
                    dstMon = new CapturedMonster { Key = key };
                    target.Monsters[key] = dstMon;
                }
            }

            if (srcMon.ID > 0) dstMon.ID = srcMon.ID;
            if (!string.IsNullOrWhiteSpace(srcMon.Name)) dstMon.Name = srcMon.Name;
            if (srcMon.Level > 0) dstMon.Level = srcMon.Level;
            if (srcMon.WeaponDps > 0) dstMon.WeaponDps = srcMon.WeaponDps;
            if (srcMon.MaxHP > 0) dstMon.MaxHP = Math.Max(dstMon.MaxHP, srcMon.MaxHP);
            if (!string.IsNullOrWhiteSpace(srcMon.Race) && srcMon.Race != "None") dstMon.Race = srcMon.Race;
            else if (string.IsNullOrWhiteSpace(dstMon.Race) && !string.IsNullOrWhiteSpace(srcMon.Race)) dstMon.Race = srcMon.Race;
            if (!string.IsNullOrWhiteSpace(srcMon.Element) && srcMon.Element != "None") dstMon.Element = srcMon.Element;
            if (!string.IsNullOrWhiteSpace(srcMon.FileName)) dstMon.FileName = srcMon.FileName;

            dstMon.KillCount += srcMon.KillCount;
            dstMon.TrackedKills += srcMon.TrackedKills;
            foreach (var (questId, kills) in srcMon.KillsWhileQuestActive)
                dstMon.KillsWhileQuestActive[questId] = dstMon.KillsWhileQuestActive.GetValueOrDefault(questId) + kills;
            dstMon.KillsByActiveQuestSet ??= new(StringComparer.Ordinal);
            foreach (var (setKey, kills) in srcMon.KillsByActiveQuestSet ?? new())
                dstMon.KillsByActiveQuestSet[setKey] = dstMon.KillsByActiveQuestSet.GetValueOrDefault(setKey) + kills;
            dstMon.CreditedKills += srcMon.CreditedKills;
            dstMon.AmbiguousCreditedKills += srcMon.AmbiguousCreditedKills;
            dstMon.CreditedKillsByActiveQuestSet ??= new(StringComparer.Ordinal);
            foreach (var (setKey, kills) in srcMon.CreditedKillsByActiveQuestSet ?? new())
                dstMon.CreditedKillsByActiveQuestSet[setKey] = dstMon.CreditedKillsByActiveQuestSet.GetValueOrDefault(setKey) + kills;
            dstMon.AmbiguousKillGroups = CapturedAmbiguousKills.MergeGroups(dstMon.AmbiguousKillGroups, srcMon.AmbiguousKillGroups);
            dstMon.CreditedKillsByClients = GroupDropSplit.Merge(dstMon.CreditedKillsByClients, srcMon.CreditedKillsByClients, GroupDropSplit.MaxClients + 1);
            (dstMon.KillRewards ??= new()).Merge(srcMon.KillRewards);
            (dstMon.Respawn ??= new()).Merge(srcMon.Respawn);
            if (srcMon.SoloRespawn != null)
                (dstMon.SoloRespawn ??= new()).Merge(srcMon.SoloRespawn);
            if (srcMon.OfficialDropsObservedUtc > (dstMon.OfficialDropsObservedUtc ?? DateTime.MinValue))
                dstMon.OfficialDropsObservedUtc = srcMon.OfficialDropsObservedUtc;
            if (srcMon.LastSeenUtc > dstMon.LastSeenUtc)
                dstMon.LastSeenUtc = srcMon.LastSeenUtc;

            foreach (var (mapName, srcCells) in srcMon.MapsSeen)
            {
                if (!dstMon.MapsSeen.TryGetValue(mapName, out var dstCells))
                {
                    dstCells = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    dstMon.MapsSeen[mapName] = dstCells;
                }
                foreach (var c in srcCells)
                    if (!string.IsNullOrWhiteSpace(c))
                        dstCells.Add(c);
            }

            // Merge Combat stats
            (dstMon.Combat ??= new()).Merge(srcMon.Combat);
            if (srcMon.SoloCombat != null)
                (dstMon.SoloCombat ??= new()).Merge(srcMon.SoloCombat);

            // Merge Auras
            foreach (var (auraName, srcAura) in srcMon.Auras)
            {
                if (!dstMon.Auras.TryGetValue(auraName, out var dstAura))
                {
                    dstAura = new CapturedAuraStat { Name = srcAura.Name };
                    dstMon.Auras[auraName] = dstAura;
                }
                if (!string.IsNullOrWhiteSpace(srcAura.CasterType)) dstAura.CasterType = srcAura.CasterType;
                if (!string.IsNullOrWhiteSpace(srcAura.TargetType)) dstAura.TargetType = srcAura.TargetType;
                if (!string.IsNullOrWhiteSpace(srcAura.Category)) dstAura.Category = srcAura.Category;
                if (srcAura.DurationSeconds > 0) dstAura.DurationSeconds = srcAura.DurationSeconds;
                dstAura.TimesSeen += srcAura.TimesSeen;
                dstAura.IsCounterAttack |= srcAura.IsCounterAttack;
                dstAura.IsTaunt |= srcAura.IsTaunt;
                dstAura.IsStacking |= srcAura.IsStacking;
                dstAura.MaxStacksObserved = Math.Max(dstAura.MaxStacksObserved, srcAura.MaxStacksObserved);
                dstAura.IntervalSamples += srcAura.IntervalSamples;
                dstAura.TotalIntervalMs += srcAura.TotalIntervalMs;
                if (srcAura.MinBossHpPercent.HasValue)
                    dstAura.MinBossHpPercent = dstAura.MinBossHpPercent.HasValue ? Math.Min(dstAura.MinBossHpPercent.Value, srcAura.MinBossHpPercent.Value) : srcAura.MinBossHpPercent.Value;
                if (srcAura.MaxBossHpPercent.HasValue)
                    dstAura.MaxBossHpPercent = dstAura.MaxBossHpPercent.HasValue ? Math.Max(dstAura.MaxBossHpPercent.Value, srcAura.MaxBossHpPercent.Value) : srcAura.MaxBossHpPercent.Value;
                if (srcAura.MinValue.HasValue)
                    dstAura.MinValue = dstAura.MinValue.HasValue ? Math.Min(dstAura.MinValue.Value, srcAura.MinValue.Value) : srcAura.MinValue.Value;
                if (srcAura.MaxValue.HasValue)
                    dstAura.MaxValue = dstAura.MaxValue.HasValue ? Math.Max(dstAura.MaxValue.Value, srcAura.MaxValue.Value) : srcAura.MaxValue.Value;
            }

            // Merge SpecialMessages, SkillEvents & ZoneEvents
            foreach (var (msg, count) in srcMon.SpecialMessages)
            {
                dstMon.SpecialMessages[msg] = dstMon.SpecialMessages.GetValueOrDefault(msg) + count;
            }

            if (srcMon.SkillEvents is { Count: > 0 })
            {
                dstMon.SkillEvents ??= new Dictionary<string, CapturedMonsterSkillEvent>(StringComparer.OrdinalIgnoreCase);
                MergeMonsterSkillEvents(dstMon.SkillEvents, srcMon.SkillEvents);
            }

            if (srcMon.ZoneEvents is { Count: > 0 })
            {
                dstMon.ZoneEvents ??= new Dictionary<string, CapturedZoneEvent>(StringComparer.OrdinalIgnoreCase);
                MergeZoneEvents(dstMon.ZoneEvents, srcMon.ZoneEvents);
            }

            // Merge Drops
            foreach (var (itemId, srcDrop) in srcMon.Drops)
            {
                if (!dstMon.Drops.TryGetValue(itemId, out var dstDrop))
                {
                    dstDrop = new CapturedDropStat
                    {
                        ItemID = itemId,
                        ItemName = srcDrop.ItemName,
                        Temp = srcDrop.Temp
                    };
                    dstMon.Drops[itemId] = dstDrop;
                }
                if (!string.IsNullOrWhiteSpace(srcDrop.ItemName))
                    dstDrop.ItemName = srcDrop.ItemName;
                dstDrop.Temp |= srcDrop.Temp;
                dstDrop.DropEvents += srcDrop.DropEvents;
                dstDrop.TotalQuantity += srcDrop.TotalQuantity;
                dstDrop.MeasuredQuantity += srcDrop.MeasuredQuantity;
                dstDrop.QuantitySamples += srcDrop.QuantitySamples;
                dstDrop.TrackedDropEvents += srcDrop.TrackedDropEvents;
                dstDrop.CreditedDropEvents += srcDrop.CreditedDropEvents;
                dstDrop.CreditedTrackedDropEvents += srcDrop.CreditedTrackedDropEvents;
                dstDrop.CreditedDropsByClients = GroupDropSplit.Merge(dstDrop.CreditedDropsByClients, srcDrop.CreditedDropsByClients, GroupDropSplit.MaxClients + 1);
                dstDrop.GroupReceipt = GroupDropSplit.Merge(dstDrop.GroupReceipt, srcDrop.GroupReceipt);
                dstDrop.CreditedDropsQuestInactive += srcDrop.CreditedDropsQuestInactive;
                dstDrop.IsOfficialDrop |= srcDrop.IsOfficialDrop;
                dstDrop.QuestGated |= srcDrop.QuestGated;
                dstDrop.StoryGated |= srcDrop.StoryGated;
                dstDrop.EventDrop |= srcDrop.EventDrop;
                dstDrop.OfficialQuantity = srcDrop.OfficialQuantity ?? dstDrop.OfficialQuantity;
                dstDrop.VaryQuantity = srcDrop.VaryQuantity ?? dstDrop.VaryQuantity;
                dstDrop.RequiredQuestIds.UnionWith(srcDrop.RequiredQuestIds);
                dstDrop.QuestGatedNames.UnionWith(srcDrop.QuestGatedNames);
                dstDrop.QuestObjectives.UnionWith(srcDrop.QuestObjectives);
            }

            // Denominators/bases depend on the merged kill counters (all kills or quest-active kills).
            DropRates.Recompute(dstMon);
        }

        // 3. Merge Items
        foreach (var (itemId, srcItem) in source.Items)
        {
            if (!target.Items.TryGetValue(itemId, out var dstItem))
            {
                dstItem = new CapturedItem { ID = itemId };
                target.Items[itemId] = dstItem;
            }
            if (!string.IsNullOrWhiteSpace(srcItem.Name)) dstItem.Name = srcItem.Name;
            if (!string.IsNullOrWhiteSpace(srcItem.Description)) dstItem.Description = srcItem.Description;
            if (!string.IsNullOrWhiteSpace(srcItem.Category)) dstItem.Category = srcItem.Category;
            if (srcItem.MaxStack > 0) dstItem.MaxStack = Math.Max(dstItem.MaxStack, srcItem.MaxStack);
            // An item seen only on somebody (worn: ID, type and files) has no name and no flags: it must not clear the known ones.
            if (!string.IsNullOrWhiteSpace(srcItem.Name))
            {
                dstItem.Temp = srcItem.Temp;
                dstItem.Coins = srcItem.Coins;
                dstItem.Upgrade = srcItem.Upgrade;
                dstItem.House = srcItem.House;
            }
            if (!string.IsNullOrWhiteSpace(srcItem.ItemGroup)) dstItem.ItemGroup = srcItem.ItemGroup;
            if (!string.IsNullOrWhiteSpace(srcItem.FileName)) dstItem.FileName = srcItem.FileName;
            if (!string.IsNullOrWhiteSpace(srcItem.FileLink)) dstItem.FileLink = srcItem.FileLink;
            if (!string.IsNullOrWhiteSpace(srcItem.Meta)) dstItem.Meta = srcItem.Meta;
            if (srcItem.EnhancementPatternID > 0) dstItem.EnhancementPatternID = srcItem.EnhancementPatternID;
            dstItem.ItemRange = srcItem.ItemRange ?? dstItem.ItemRange;
            dstItem.ItemDps = srcItem.ItemDps ?? dstItem.ItemDps;
            dstItem.ItemLevel = srcItem.ItemLevel ?? dstItem.ItemLevel;
            dstItem.ItemRarity = srcItem.ItemRarity ?? dstItem.ItemRarity;
            dstItem.Cost = srcItem.Cost ?? dstItem.Cost;
            dstItem.Icon = srcItem.Icon ?? dstItem.Icon;
            dstItem.Element = srcItem.Element ?? dstItem.Element;
            dstItem.Staff = srcItem.Staff ?? dstItem.Staff;
            dstItem.Ptr = srcItem.Ptr ?? dstItem.Ptr;
            dstItem.Quest = srcItem.Quest ?? dstItem.Quest;
            dstItem.QuestStringIndex = srcItem.QuestStringIndex ?? dstItem.QuestStringIndex;
            dstItem.QuestStringValue = srcItem.QuestStringValue ?? dstItem.QuestStringValue;
            dstItem.RequiredByQuestIds.UnionWith(srcItem.RequiredByQuestIds);
            if (srcItem.LastSeenUtc > dstItem.LastSeenUtc) dstItem.LastSeenUtc = srcItem.LastSeenUtc;
        }

        // 4. Merge Shops
        foreach (var (shopId, srcShop) in source.Shops)
        {
            if (!target.Shops.TryGetValue(shopId, out var dstShop))
            {
                dstShop = new CapturedShop { ID = shopId };
                target.Shops[shopId] = dstShop;
            }
            if (!string.IsNullOrWhiteSpace(srcShop.Name)) dstShop.Name = srcShop.Name;
            foreach (var map in srcShop.MapsSeen)
                if (!string.IsNullOrWhiteSpace(map))
                    dstShop.MapsSeen.Add(map);
            if (srcShop.Items.Count > 0)
                dstShop.Items = srcShop.Items;
            if (srcShop.LastSeenUtc > dstShop.LastSeenUtc)
                dstShop.LastSeenUtc = srcShop.LastSeenUtc;
        }

        // 5. Merge Quests
        foreach (var (questId, srcQuest) in source.Quests)
        {
            if (!target.Quests.TryGetValue(questId, out var dstQuest))
            {
                dstQuest = new CapturedQuest { ID = questId };
                target.Quests[questId] = dstQuest;
            }
            if (!string.IsNullOrWhiteSpace(srcQuest.Name)) dstQuest.Name = srcQuest.Name;
            if (!string.IsNullOrWhiteSpace(srcQuest.Description)) dstQuest.Description = srcQuest.Description;
            if (!string.IsNullOrWhiteSpace(srcQuest.EndText)) dstQuest.EndText = srcQuest.EndText;
            dstQuest.Once = srcQuest.Once;
            dstQuest.Upgrade = srcQuest.Upgrade;
            if (srcQuest.Level > 0) dstQuest.Level = srcQuest.Level;
            if (srcQuest.Slot != 0) dstQuest.Slot = srcQuest.Slot;
            if (srcQuest.Value != 0) dstQuest.Value = srcQuest.Value;
            if (!string.IsNullOrWhiteSpace(srcQuest.Field)) dstQuest.Field = srcQuest.Field;
            if (srcQuest.Index != 0) dstQuest.Index = srcQuest.Index;
            if (srcQuest.Gold > 0) dstQuest.Gold = srcQuest.Gold;
            if (srcQuest.XP > 0) dstQuest.XP = srcQuest.XP;
            if (srcQuest.RequiredClassID > 0) dstQuest.RequiredClassID = srcQuest.RequiredClassID;
            if (srcQuest.RequiredClassPoints > 0) dstQuest.RequiredClassPoints = srcQuest.RequiredClassPoints;
            if (srcQuest.RequiredFactionId > 0) dstQuest.RequiredFactionId = srcQuest.RequiredFactionId;
            if (srcQuest.RequiredFactionRep > 0) dstQuest.RequiredFactionRep = srcQuest.RequiredFactionRep;

            if (srcQuest.AcceptRequirements.Count > 0) dstQuest.AcceptRequirements = srcQuest.AcceptRequirements;
            if (srcQuest.Requirements.Count > 0) dstQuest.Requirements = srcQuest.Requirements;
            // Keep reward lists that carry type/rate (from getQuests) over plain ones (from the Skua Quest model).
            if (srcQuest.Rewards.Count > 0 &&
                (srcQuest.Rewards.Any(r => r.RewardType.HasValue) || !dstQuest.Rewards.Any(r => r.RewardType.HasValue)))
            {
                dstQuest.Rewards = srcQuest.Rewards;
                dstQuest.RepeatedRewards = srcQuest.RepeatedRewards; // the rest of the same packet's list
            }
            dstQuest.Rep = srcQuest.Rep ?? dstQuest.Rep;
            dstQuest.Daily = srcQuest.Daily ?? dstQuest.Daily;
            dstQuest.War = srcQuest.War ?? dstQuest.War;
            dstQuest.Guild = srcQuest.Guild ?? dstQuest.Guild;
            dstQuest.Staff = srcQuest.Staff ?? dstQuest.Staff;
            if (!string.IsNullOrWhiteSpace(srcQuest.Faction)) dstQuest.Faction = srcQuest.Faction;

            dstQuest.AcceptedCount += srcQuest.AcceptedCount; // legacy counters: only an older tester's file adds here
            dstQuest.TurnInCount += srcQuest.TurnInCount;
            dstQuest.Accepts += srcQuest.Accepts;
            dstQuest.TurnIns += srcQuest.TurnIns;
            dstQuest.TurnInsBeforeV8 += srcQuest.TurnInsBeforeV8;
            if (srcQuest.BatchMultiples is { Count: > 0 })
                BoundedCounts.Merge(dstQuest.BatchMultiples ??= new(), srcQuest.BatchMultiples, CapturedQuest.MaxBatchMultiples);
            if (srcQuest.RewardStats != null)
                (dstQuest.RewardStats ??= new()).Merge(srcQuest.RewardStats);

            foreach (var map in srcQuest.MapsAcceptedOn)
                if (!string.IsNullOrWhiteSpace(map))
                    dstQuest.MapsAcceptedOn.Add(map);

            foreach (var map in srcQuest.MapsTurnedInOn)
                if (!string.IsNullOrWhiteSpace(map))
                    dstQuest.MapsTurnedInOn.Add(map);

            if (srcQuest.LastSeenUtc > dstQuest.LastSeenUtc)
                dstQuest.LastSeenUtc = srcQuest.LastSeenUtc;

            if (srcQuest.ObservedReward is { } srcReward)
            {
                var samples = srcReward.Samples + (dstQuest.ObservedReward?.Samples ?? 0);
                var dstReward = dstQuest.ObservedReward;
                // A value whose batch size is unknown never replaces a per-unit one.
                if (dstReward == null ||
                    (srcReward.BatchUnknown == dstReward.BatchUnknown ? srcReward.LastSeenUtc >= dstReward.LastSeenUtc : dstReward.BatchUnknown))
                    dstQuest.ObservedReward = new CapturedQuestReward
                    {
                        Exp = srcReward.Exp, Gold = srcReward.Gold, Rep = srcReward.Rep, FactionID = srcReward.FactionID,
                        ClassPoints = srcReward.ClassPoints, Coins = srcReward.Coins, LastSeenUtc = srcReward.LastSeenUtc,
                        BatchUnknown = srcReward.BatchUnknown
                    };
                // Whichever record lost may still know the reputation.
                dstQuest.ObservedReward!.KeepReputationOf(srcReward);
                if (dstReward != null)
                    dstQuest.ObservedReward.KeepReputationOf(dstReward);
                dstQuest.ObservedReward.Samples = samples;
            }
        }

        // 6. Merge Classes & Enhancements
        MergeClassesAndEnhancements(target, source);
        (target.CombatWorld ??= new()).Merge(source.CombatWorld);

        // 7. AQW XP table (level -> XP to next level; fixed game data)
        target.XpToNextLevel ??= new();
        foreach (var (level, toNext) in source.XpToNextLevel ?? new())
            if (level > 0 && toNext > 0)
                target.XpToNextLevel[level] = toNext;

        target.DropAttribution ??= new(StringComparer.Ordinal);
        foreach (var (key, count) in source.DropAttribution ?? new())
            target.DropAttribution[key] = target.DropAttribution.GetValueOrDefault(key) + count;

        // 8. Sell prices (latest amount per item, samples summed)
        target.SellPrices ??= new();
        foreach (var (itemId, src) in source.SellPrices ?? new())
        {
            if (itemId <= 0)
                continue;
            if (!target.SellPrices.TryGetValue(itemId, out var dst))
                target.SellPrices[itemId] = dst = new CapturedSellPrice { ItemID = itemId, LastSeenUtc = DateTime.MinValue };
            dst.Samples += src.Samples;
            if (src.LastSeenUtc >= dst.LastSeenUtc)
            {
                dst.Amount = src.Amount;
                dst.Coins = src.Coins;
                dst.Quantity = src.Quantity;
                dst.LastSeenUtc = src.LastSeenUtc;
            }
            foreach (var (quantity, amount) in src.AmountByQuantity ?? new())
                if ((dst.AmountByQuantity ??= new()).ContainsKey(quantity) || dst.AmountByQuantity.Count < CapturedSellPrice.MaxQuantities)
                    dst.AmountByQuantity[quantity] = amount;
        }

        // 8a. Room caps (Army Farmer Joe's ArmyMapCaps.txt): the newest source write wins, like CoreArmyFJ's last line.
        target.RoomCaps ??= new(StringComparer.OrdinalIgnoreCase);
        foreach (var (map, src) in source.RoomCaps ?? new())
        {
            if (src == null || src.Cap <= 0 || string.IsNullOrWhiteSpace(map))
                continue;
            if (!target.RoomCaps.TryGetValue(map, out var dst) || src.UpdatedUtc >= dst.UpdatedUtc)
                target.RoomCaps[map] = new CapturedRoomCap { Cap = src.Cap, Source = src.Source, UpdatedUtc = src.UpdatedUtc, Measurements = src.Measurements };
        }

        (target.Economy ??= new()).Merge(source.Economy);

        // 8b. Collector builds that produced the data (flush counts)
        target.CollectorVersions ??= new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (version, flushes) in source.CollectorVersions ?? new Dictionary<string, long>())
            if (!string.IsNullOrWhiteSpace(version) && flushes > 0)
                target.CollectorVersions[version] = target.CollectorVersions.GetValueOrDefault(version) + flushes;

        // 8b2. Server warning/message templates
        target.ServerMessages ??= new Dictionary<string, CapturedServerMessage>(StringComparer.Ordinal);
        foreach (var (msgKey, srcMsg) in source.ServerMessages ?? new Dictionary<string, CapturedServerMessage>())
        {
            if (srcMsg == null)
                continue;
            if (!target.ServerMessages.TryGetValue(msgKey, out var dstMsg))
            {
                if (target.ServerMessages.Count >= CapturedServerMessage.MaxTemplates)
                    continue;
                target.ServerMessages[msgKey] = dstMsg = new CapturedServerMessage();
            }
            dstMsg.Merge(srcMsg);
        }
        MergeGeneral(target, source);

        // 8c. PvP events and scores per map
        target.Pvp ??= new Dictionary<string, CapturedPvpStats>(StringComparer.OrdinalIgnoreCase);
        foreach (var (pvpMap, srcPvp) in source.Pvp ?? new Dictionary<string, CapturedPvpStats>())
        {
            if (!target.Pvp.TryGetValue(pvpMap, out var dstPvp))
                target.Pvp[pvpMap] = dstPvp = new CapturedPvpStats();
            dstPvp.Merge(srcPvp);
        }

        // 9. Merge faction names (ID -> name only)
        target.Factions ??= new();
        foreach (var (id, srcFaction) in source.Factions ?? new())
        {
            if (id <= 0 || string.IsNullOrWhiteSpace(srcFaction.Name))
                continue;
            if (!target.Factions.TryGetValue(id, out var dstFaction))
                target.Factions[id] = dstFaction = new CapturedFaction { ID = id };
            dstFaction.Name = srcFaction.Name;
            if (srcFaction.LastSeenUtc > dstFaction.LastSeenUtc)
                dstFaction.LastSeenUtc = srcFaction.LastSeenUtc;
        }
    }

    private readonly record struct LoadResult(GameDatabase Db, string? SourcePath, bool LoadedPrimary);

    /// <summary>
    /// Reads the primary file, else its .bak. Never returns an empty database in place of a file that exists:
    /// <list type="bullet">
    /// <item>neither file exists: a new, empty database (first run);</item>
    /// <item>a file could not be read at all (locked, I/O error, out of memory): throws at once, without trying the
    /// .bak, because the file may be fine and the next flush may read it;</item>
    /// <item>a file was read but its content is not a database (truncated, zero-filled after a crash, wrong types):
    /// a dated copy is kept (<c>gamedata.unreadable-*.json</c>) and the .bak is tried; when no file loads it throws
    /// and writes <c>gamedata.load-error.txt</c>, and nothing is saved until the user acts.</item>
    /// </list>
    /// </summary>
    private LoadResult LoadFromDiskInternal(string filePath)
    {
        var bakPath = filePath + ".bak";
        var failures = new List<string>();
        var preserved = new List<string>();
        foreach (var candidate in new[] { filePath, bakPath })
        {
            if (!File.Exists(candidate))
                continue;

            GameDatabase? db;
            string failure = "empty file or JSON null";
            try
            {
                db = ReadDatabaseFile(candidate);
            }
            catch (Exception ex) when (IsBadContent(ex))
            {
                db = null;
                failure = $"{ex.GetType().Name}: {ex.Message}";
            }
            catch (Exception ex)
            {
                throw new GameDatabaseUnreadableException(
                    $"could not read {candidate} ({ex.GetType().Name}: {ex.Message}); nothing was written, the collected data is kept and the next flush retries.",
                    preserved, ex);
            }

            if (db == null)
            {
                failures.Add($"{Path.GetFileName(candidate)}: {failure}");
                var copy = PreserveUnreadableFile(filePath, candidate);
                if (copy != null)
                    preserved.Add(copy);
                continue;
            }

            // A bug here is not a bad file: let it stop the flush instead of falling back to an older .bak.
            NormalizeLoadedDatabase(db);
            var loadedPrimary = string.Equals(candidate, filePath, StringComparison.OrdinalIgnoreCase);
            if (!loadedPrimary)
                Report($"{filePath} " + (failures.Count == 0 ? "is missing" : $"does not load ({string.Join("; ", failures)})") +
                       $"; loaded {Path.GetFileName(bakPath)} instead" +
                       (preserved.Count > 0 ? $", unreadable file kept as {string.Join(", ", preserved.Select(Path.GetFileName))}" : "") + ".");
            return new LoadResult(db, candidate, loadedPrimary);
        }

        if (failures.Count == 0)
            return new LoadResult(new GameDatabase(), null, false); // first run: no file yet

        var message =
            $"{filePath} and its .bak do not load ({string.Join("; ", failures)}). Nothing was written" +
            (preserved.Count > 0 ? $"; copies kept as {string.Join(", ", preserved.Select(Path.GetFileName))}" : "") +
            ". The collected data waits in the inbox folder and is retried every flush. To start a new database, move gamedata.json and " +
            "gamedata.json.bak out of the folder (or put back a good backup).";
        WriteLoadErrorNote(filePath, message);
        throw new GameDatabaseUnreadableException(message, preserved, null);
    }

    private static GameDatabase? ReadDatabaseFile(string path)
    {
        // Streamed (no 80 MB string per read) and shared for delete, so a collector replacing the file is not blocked.
        using var stream = OpenSharedRead(path);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 16);
        using var json = new JsonTextReader(reader);
        var serializer = JsonSerializer.Create(JsonSettings);
        serializer.CheckAdditionalContent = true; // as JsonConvert.DeserializeObject: garbage after the object is an error
        return serializer.Deserialize<GameDatabase>(json);
    }

    internal static FileStream OpenSharedRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    /// <summary>The bytes were read but are not a database (as opposed to a file that could not be read).</summary>
    private static bool IsBadContent(Exception ex) =>
        ex is JsonException or FormatException or InvalidCastException or OverflowException or InvalidDataException
            or DecoderFallbackException;

    /// <summary>
    /// Keeps a copy of a file that does not load, named after its last write time
    /// (<c>gamedata.unreadable-yyyyMMdd-HHmmss.json</c>, <c>gamedata.bak-unreadable-…</c> for the .bak), so every
    /// collector of the PC and every retry keep one copy, not one per flush. Empty files are not copied.
    /// </summary>
    private string? PreserveUnreadableFile(string primaryPath, string unreadablePath)
    {
        try
        {
            var info = new FileInfo(unreadablePath);
            if (!info.Exists || info.Length == 0)
                return null;
            var stem = Path.GetFileNameWithoutExtension(primaryPath);
            var label = unreadablePath.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? "bak-unreadable" : "unreadable";
            var dir = info.DirectoryName ?? ".";
            var baseName = $"{stem}.{label}-{info.LastWriteTimeUtc:yyyyMMdd-HHmmss}";
            for (var n = 1; ; n++)
            {
                var target = Path.Combine(dir, n == 1 ? $"{baseName}.json" : $"{baseName}-{n}.json");
                if (File.Exists(target))
                {
                    if (new FileInfo(target).Length == info.Length)
                        return target; // already kept by an earlier attempt
                    continue;
                }
                File.Copy(unreadablePath, target, overwrite: false);
                return target;
            }
        }
        catch (Exception ex)
        {
            Report($"could not keep a copy of the unreadable {unreadablePath}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public const string LoadErrorNoteFileName = "gamedata.load-error.txt";

    private static void WriteLoadErrorNote(string primaryPath, string message)
    {
        try
        {
            var note = Path.Combine(Path.GetDirectoryName(primaryPath) ?? ".", LoadErrorNoteFileName);
            File.WriteAllText(note,
                $"SkuaSim Collector could not load its database ({DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC).{Environment.NewLine}{message}{Environment.NewLine}",
                new UTF8Encoding(false));
        }
        catch { /* the exception still reaches the plugin log */ }
    }

    private static void ClearLoadErrorNote(string primaryPath)
    {
        try
        {
            var note = Path.Combine(Path.GetDirectoryName(primaryPath) ?? ".", LoadErrorNoteFileName);
            if (File.Exists(note))
                File.Delete(note); // only the note this store wrote; the database loads again
        }
        catch { }
    }

    /// <summary>
    /// Cheap check for a mirror/shared file (never deserialized here): non-empty, starts with '{' and ends with '}'.
    /// Catches the truncated and zero-filled files a crash leaves, so they are not rotated into the .bak.
    /// </summary>
    private static bool LooksLikeCompleteJsonObject(string path)
    {
        try
        {
            using var fs = OpenSharedRead(path);
            if (fs.Length < 2)
                return false;
            var head = new byte[(int)Math.Min(64, fs.Length)];
            fs.ReadExactly(head);
            fs.Seek(-Math.Min(64, fs.Length), SeekOrigin.End);
            var tail = new byte[(int)Math.Min(64, fs.Length)];
            fs.ReadExactly(tail);
            var first = head.SkipWhile(b => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or 0xEF or 0xBB or 0xBF).FirstOrDefault();
            var last = tail.Reverse().SkipWhile(b => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n').FirstOrDefault();
            return first == (byte)'{' && last == (byte)'}';
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the database to a temp file, forces it to the disk, then swaps it in. With <paramref name="backupExisting"/>
    /// the old file becomes the .bak in the same step (File.Replace); otherwise the .bak is left as it is.
    /// The flush to disk matters: without it a crash right after the rename can leave a renamed file whose data never
    /// reached the disk (zero-filled), and then neither gamedata.json nor its .bak load.
    /// </summary>
    private static void SaveToDiskAtomic(string filePath, GameDatabase db, bool backupExisting)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmpPath = $"{filePath}.{TempFileTag}.tmp";
        WriteJsonToDisk(tmpPath, db, Formatting.Indented);
        SwapIn(tmpPath, filePath, backupExisting);
    }

    /// <summary>The same for a mirror: a byte copy of the primary just saved, cheaper than writing the JSON again.</summary>
    private static void CopyToDiskAtomic(string sourcePath, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmpPath = $"{filePath}.{TempFileTag}.tmp";
        using (var source = OpenSharedRead(sourcePath))
        using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
        {
            source.CopyTo(fs);
            fs.Flush(flushToDisk: true);
        }
        SwapIn(tmpPath, filePath, backupExisting: LooksLikeCompleteJsonObject(filePath));
    }

    private static void SwapIn(string tmpPath, string filePath, bool backupExisting)
    {
        if (!backupExisting || !File.Exists(filePath))
        {
            File.Move(tmpPath, filePath, overwrite: true);
            return;
        }
        var bakPath = filePath + ".bak";
        try
        {
            File.Replace(tmpPath, filePath, bakPath, ignoreMetadataErrors: true);
        }
        catch (IOException ex) when (ex.HResult == UnableToRemoveReplaced && File.Exists(bakPath))
        {
            ReplaceWithBackupInUse(tmpPath, filePath, bakPath);
        }
    }

    /// <summary>ERROR_UNABLE_TO_REMOVE_REPLACED: File.Replace changed nothing.</summary>
    private const int UnableToRemoveReplaced = unchecked((int)0x80070497);

    /// <summary>
    /// The swap while somebody reads the .bak: a reader that opened gamedata.json before the last swap holds the .bak since
    /// then. Windows does not replace an open file, not even one shared for delete, but it renames it: the old .bak steps
    /// aside, and the reader goes on with it. Between the two steps the primary is still in place.
    /// </summary>
    private static void ReplaceWithBackupInUse(string tmpPath, string filePath, string bakPath)
    {
        var asidePath = $"{bakPath}.{TempFileTag}.tmp";
        File.Move(bakPath, asidePath, overwrite: true);
        try
        {
            File.Replace(tmpPath, filePath, bakPath, ignoreMetadataErrors: true);
        }
        catch
        {
            try { File.Move(asidePath, bakPath, overwrite: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the primary is already the .bak */ }
            throw;
        }
        TryDelete(asidePath);
    }

    private static string BuildTempFileTag()
    {
        var pid = Environment.ProcessId;
        try
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            return $"{pid}-{self.StartTime.ToUniversalTime():yyyyMMddHHmmss}";
        }
        catch
        {
            return $"{pid}-{DateTime.UtcNow:yyyyMMddHHmmss}";
        }
    }

    /// <summary>Runs the action under the cross-process lock; false when another client held it for the whole wait.</summary>
    private bool TryWithMutex<T>(TimeSpan wait, Func<T> action, out T? result)
    {
        using var mutex = new Mutex(false, MutexName);
        bool acquired;
        try
        {
            acquired = mutex.WaitOne(wait);
        }
        catch (AbandonedMutexException)
        {
            acquired = true; // the owner died; the file is still whole (it only ever swaps in a finished temp file)
        }
        // Never read-merge-write without the lock: two collectors doing it at once lose one of the two results.
        if (!acquired)
        {
            result = default;
            return false;
        }
        try
        {
            result = action();
            return true;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}

/// <summary>
/// gamedata.json exists but could not be loaded (no readable primary or .bak, or a read error). Nothing was written;
/// <see cref="PreservedCopies"/> lists the dated copies kept of the files that did not load.
/// </summary>
public sealed class GameDatabaseUnreadableException : IOException
{
    public IReadOnlyList<string> PreservedCopies { get; }

    public GameDatabaseUnreadableException(string message, IEnumerable<string> preservedCopies, Exception? inner)
        : base("gamedata.json could not be loaded: " + message, inner)
    {
        PreservedCopies = preservedCopies.ToList();
    }
}
