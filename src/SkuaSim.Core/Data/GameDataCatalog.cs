using Newtonsoft.Json;
using Skua.Core.Models.Items;
using Skua.Core.Models.Quests;
using SkuaSim.Collector.Models;

namespace SkuaSim.Core.Data;

public enum DataSource { Captured, QuestData, Scenario, Synthesized }

public sealed class ItemInfo
{
    public int ID { get; init; }
    public string Name { get; init; } = "";
    public int MaxStack { get; set; } = 1;
    public bool Temp { get; set; }
    public string Category { get; set; } = "Item";
    public bool Coins { get; set; }
    public bool Upgrade { get; set; }
    public string ItemGroup { get; set; } = "None";
    public string Meta { get; set; } = "";
    public int EnhancementPatternID { get; set; }
    public int ProcID { get; set; }
    public DataSource Source { get; set; }
}

/// <summary>gamedata.json is named but cannot be read: missing, held, or empty.</summary>
public sealed class GameDataUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Read-only game knowledge: the collector database (gamedata.json) plus Skua's QuestData.json. Nothing changes it once it is loaded, so runs in
/// parallel share one (<see cref="Runtime.SharedRunData"/>); what a script gets and could change is a copy (<see cref="CopyItems{T}"/>).
/// </summary>
public sealed partial class GameDataCatalog
{
    private readonly Dictionary<int, ItemInfo> _itemsById = new();
    private readonly Dictionary<string, ItemInfo> _itemsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CapturedMonster>> _monstersByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, CapturedMonster> _monstersById = new();
    private readonly Dictionary<int, List<CapturedMonster>> _dropSources = new();

    public GameDatabase Captured { get; }
    public string? CapturedPath { get; }
    public IReadOnlyDictionary<int, QuestData> Quests { get; }
    public string? QuestDataPath { get; }

    /// <summary>Shared data from other testers merged into <see cref="Captured"/> (the contrib folder next to gamedata.json; empty when none).</summary>
    public IReadOnlyList<GameDataContribution> Contributions { get; private init; } = Array.Empty<GameDataContribution>();

    private readonly Lazy<UsableItemCatalog> _usables;

    /// <summary>What the potions, elixirs, tonics and scrolls do.</summary>
    public UsableItemCatalog Usables => _usables.Value;

    /// <summary>What monsters do for themselves (shields, protection by others): the embedded rules and the file next to gamedata.json.</summary>
    public MonsterRuleCatalog MonsterRules { get; }

    private GameDataCatalog(GameDatabase captured, string? capturedPath, Dictionary<int, QuestData> quests, string? questDataPath)
    {
        Captured = captured;
        // The wiki file next to gamedata.json, read once when the data is loaded.
        var wiki = UsableItemWiki.TryLoad(capturedPath == null ? null : Path.Combine(Path.GetDirectoryName(capturedPath)!, UsableItemWiki.DefaultFileName));
        _usables = new(() => new UsableItemCatalog(captured, wiki));
        MonsterRules = new(MonsterRulesFile.TryLoad(capturedPath == null ? null : Path.Combine(Path.GetDirectoryName(capturedPath)!, MonsterRulesFile.DefaultFileName)));
        CapturedPath = capturedPath;
        Quests = quests;
        QuestDataPath = questDataPath;
        BuildIndexes();
    }

    /// <summary>
    /// Reads a file a running Collector may be replacing: opened shared, so neither side blocks the other, and tried again
    /// for up to about 2 s of real time while the replacement holds it, or while it is not there: File.Replace takes the old
    /// file away before it puts the new one in its place.
    /// </summary>
    private static T ReadLive<T>(string path, Func<T> read)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 20)
                    throw new GameDataUnavailableException($"The game data {path} could not be read: {ex.Message}", ex);
                Thread.Sleep(100);
            }
        }
    }

    private static GameDatabase ReadLiveFile(string path) => ReadLive(path, () =>
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new JsonTextReader(new StreamReader(stream)); // from the stream: as one string the file takes twice its size
        return new JsonSerializer { CheckAdditionalContent = true }.Deserialize<GameDatabase>(reader);
    }) ?? throw new GameDataUnavailableException($"The game data {path} is empty.");

    /// <summary>True when the file is there, or only its .bak is: a Collector is replacing it right now, or it was lost.</summary>
    public static bool IsLiveFile(string path) => File.Exists(path) || File.Exists(path + ".bak");

    /// <summary>
    /// Loads the data files. No <paramref name="gameDataPath"/> means a catalog without collected data; one that cannot be read
    /// throws <see cref="GameDataUnavailableException"/>, so a run never goes on as if nothing had been collected.
    /// </summary>
    public static GameDataCatalog Load(string? gameDataPath, string? questDataPath, bool includeContributions = true)
    {
        var captured = new GameDatabase();
        string? usedCaptured = null;
        var contributions = new List<GameDataContribution>();
        var onlyShared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(gameDataPath))
        {
            captured = ReadLiveFile(gameDataPath);
            usedCaptured = Path.GetFullPath(gameDataPath);

            // Other testers' shared data (data\contrib\*.json), merged in memory; gamedata.json is never changed.
            var contribFolder = GameDataContributions.FolderFor(gameDataPath);
            if (includeContributions && Directory.Exists(contribFolder) && Directory.EnumerateFiles(contribFolder, "*.json").Any())
            {
                // Re-read with the collector's normalization (dictionary comparers, empty collections) before merging.
                try { captured = ReadLive(gameDataPath, () => SkuaSim.Collector.Storage.GameDatabaseStore.ReadSharedFile(gameDataPath)); }
                catch (InvalidDataException) { }
                contributions = GameDataContributions.MergeInto(captured, gameDataPath, onlyShared);
            }

            // An older file (or a mirror not yet rewritten by a current collector) is migrated in memory only, so every
            // drop has its rate source (legacy vs credited kills); gamedata.json itself is never changed here.
            if (captured.SchemaVersion < GameDatabase.CurrentSchemaVersion)
                SkuaSim.Collector.Storage.GameDatabaseMigrations.MigrateToCurrent(captured, null);
        }

        var quests = new Dictionary<int, QuestData>();
        string? usedQuests = null;
        if (!string.IsNullOrEmpty(questDataPath) && File.Exists(questDataPath))
        {
            var list = JsonConvert.DeserializeObject<List<QuestData>>(File.ReadAllText(questDataPath)) ?? new List<QuestData>();
            foreach (var q in list)
                quests[q.ID] = q;
            usedQuests = Path.GetFullPath(questDataPath);
        }

        // Quest names must become IDs before the rates are recomputed: the quest-gated denominator needs the IDs.
        var gateNames = ResolveQuestGateNames(captured, quests);
        foreach (var monster in captured.Monsters.Values)
            DropRates.Recompute(monster);

        return new GameDataCatalog(captured, usedCaptured, quests, usedQuests) { Contributions = contributions, QuestGateNames = gateNames, OnlyShared = onlyShared };
    }

    private IReadOnlySet<string> OnlyShared { get; init; } = new HashSet<string>();

    /// <summary>
    /// True for a record that only the shared files of other testers hold; <paramref name="key"/> is "map:", "monster:", "class:", "shop:" or
    /// "item:" and its key in the database.
    /// </summary>
    public bool IsOnlyShared(string key) => OnlyShared.Contains(key);

    /// <summary>Outcome of <see cref="ResolveQuestGateNames"/> for the loaded data.</summary>
    public sealed record QuestGateNameResolution(int ResolvedDrops, IReadOnlyList<string> UnresolvedNames);

    /// <summary>Quest-gated drops whose quest names (monsterDrops "questGated") were turned into quest IDs at load time.</summary>
    public QuestGateNameResolution QuestGateNames { get; private init; } = new(0, Array.Empty<string>());

    /// <summary>
    /// A quest-gated drop recorded from the server's monsterDrops list may carry only quest <b>names</b> ("questGated")
    /// when the item's "sReqQuests" was empty. Such a drop is resolved in memory to every quest with that exact name
    /// (QuestData.json, then quests captured by the collector), so it only drops while one of them is active. Names
    /// are not unique (e.g. "Void Knight Sword Quest" = 5659 and 5662), and "sReqQuests" lists every one of them too
    /// (checked on the live data, 2026-11-25), so all matches are kept. gamedata.json is never changed.
    /// </summary>
    internal static QuestGateNameResolution ResolveQuestGateNames(GameDatabase captured, IReadOnlyDictionary<int, QuestData> quests)
    {
        Dictionary<string, HashSet<int>>? byName = null;
        var resolvedDrops = 0;
        var unresolved = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var monster in captured.Monsters.Values)
        {
            foreach (var drop in monster.Drops.Values)
            {
                if (!drop.QuestGated || drop.RequiredQuestIds.Count > 0 || drop.QuestGatedNames.Count == 0)
                    continue;
                byName ??= BuildQuestNameIndex(captured, quests);
                foreach (var name in drop.QuestGatedNames)
                {
                    if (byName.TryGetValue(name.Trim(), out var ids))
                        drop.RequiredQuestIds.UnionWith(ids);
                    else
                        unresolved.Add(name.Trim());
                }
                if (drop.RequiredQuestIds.Count > 0)
                    resolvedDrops++;
            }
        }
        return new QuestGateNameResolution(resolvedDrops, unresolved.ToList());
    }

    private static Dictionary<string, HashSet<int>> BuildQuestNameIndex(GameDatabase captured, IReadOnlyDictionary<int, QuestData> quests)
    {
        var byName = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        void Add(int id, string? name)
        {
            if (id <= 0 || string.IsNullOrWhiteSpace(name))
                return;
            (byName.TryGetValue(name.Trim(), out var set) ? set : byName[name.Trim()] = new HashSet<int>()).Add(id);
        }
        foreach (var q in quests.Values)
            Add(q.ID, q.Name);
        foreach (var q in captured.Quests.Values)
            Add(q.ID, q.Name);
        return byName;
    }

    private void BuildIndexes()
    {
        foreach (var item in Captured.Items.Values)
        {
            AddItem(new ItemInfo
            {
                ID = item.ID,
                Name = item.Name,
                MaxStack = Math.Max(1, item.MaxStack),
                Temp = item.Temp,
                Category = string.IsNullOrWhiteSpace(item.Category) ? "Item" : item.Category,
                Coins = item.Coins,
                Upgrade = item.Upgrade,
                ItemGroup = string.IsNullOrWhiteSpace(item.ItemGroup) ? "None" : item.ItemGroup,
                Meta = item.Meta ?? "",
                EnhancementPatternID = item.EnhancementPatternID,
                Source = DataSource.Captured
            });
        }

        foreach (var q in Quests.Values)
        {
            foreach (var list in new[] { q.Requirements, q.AcceptRequirements, q.Rewards })
            {
                if (list == null)
                    continue;
                foreach (var it in list)
                    AddItemBase(it, DataSource.QuestData);
            }
        }

        foreach (var shop in Captured.Shops.Values)
        {
            foreach (var si in shop.Items)
            {
                AddItem(new ItemInfo
                {
                    ID = si.ID,
                    Name = si.Name,
                    MaxStack = Math.Max(1, si.MaxStack),
                    Category = string.IsNullOrWhiteSpace(si.Category) ? "Item" : si.Category,
                    Coins = si.Coins,
                    Upgrade = si.Upgrade,
                    Meta = si.Meta ?? "",
                    EnhancementPatternID = si.EnhancementPatternID,
                    ProcID = si.ProcID,
                    Source = DataSource.Captured
                });
            }
        }

        var respawnAverages = new List<double>();
        foreach (var mon in Captured.Monsters.Values)
        {
            if (mon.Respawn is { Samples: > 0 } respawn)
                respawnAverages.Add(respawn.AverageMs);
            CalibrateAttacks(mon);

            if (!string.IsNullOrWhiteSpace(mon.Name))
            {
                if (!_monstersByName.TryGetValue(mon.Name.Trim(), out var list))
                    _monstersByName[mon.Name.Trim()] = list = new List<CapturedMonster>();
                list.Add(mon);
            }
            if (mon.ID > 0)
                _monstersById[mon.ID] = mon;
            foreach (var drop in mon.Drops.Values)
            {
                if (!_dropSources.TryGetValue(drop.ItemID, out var sources))
                    _dropSources[drop.ItemID] = sources = new List<CapturedMonster>();
                sources.Add(mon);
            }
        }
        GlobalRespawnMedianMs = Median(respawnAverages);
    }

    private readonly List<(int Level, double HitPerWeaponDps)> _damageCalibration = new();

    /// <summary>Median of the per-monster average respawn delays measured by the collector (0 when none).</summary>
    public double GlobalRespawnMedianMs { get; private set; }

    /// <summary>Number of monsters with measured combat damage and wDPS (the damage calibration set).</summary>
    public int DamageCalibrationCount => _damageCalibration.Count;

    /// <summary>
    /// Estimates average hit damage and attack interval for a monster with no combat data from its wDPS, using
    /// measured monsters of a similar level (observed hit / wDPS ratio is level-dependent: ~2-3 at low levels,
    /// ~0.6-0.9 at 65+). The hit is before the character's own defense, like the captured ones (<see cref="AttacksOf"/>). Null when there is no calibration data. Results are estimates (report them as synthesized).
    /// </summary>
    public (double AverageHit, double IntervalMs, int BasedOn)? EstimateMonsterDamage(int level, int weaponDps)
    {
        if (weaponDps <= 0 || level <= 0 || _damageCalibration.Count == 0)
            return null;
        var near = NearLevel(_damageCalibration, p => p.Level, level);
        var ratio = Median(near.Select(p => p.HitPerWeaponDps).ToList());
        var interval = EstimateAttackIntervalMs(level);
        return (Math.Max(1, ratio * weaponDps), interval > 0 ? interval : 2000, near.Count);
    }

    /// <summary>
    /// Median of (measured sell amount / gold shop price) over sold gold items found in captured shops; (0, 0) when
    /// nothing comparable was measured.
    /// </summary>
    public (double Fraction, int BasedOn) GoldSellBackFraction()
    {
        if (_sellFraction is { } cached)
            return (cached.Fraction, cached.BasedOn);
        var costs = new Dictionary<int, int>();
        foreach (var si in Captured.Shops.Values.SelectMany(s => s.Items))
            if (!si.Coins && si.Cost > 0 && !costs.ContainsKey(si.ID))
                costs[si.ID] = si.Cost;
        var ratios = (Captured.SellPrices ?? new())
            .Values.Where(p => !p.Coins && p.Samples > 0 && costs.ContainsKey(p.ItemID))
            .OrderBy(p => p.ItemID)
            .Select(p => (double)p.Amount / costs[p.ItemID])
            .ToList();
        var found = ratios.Count == 0 ? new SellFraction(0, 0) : new SellFraction(Median(ratios), ratios.Count);
        _sellFraction = found;
        return (found.Fraction, found.BasedOn);
    }

    // Values worked out on first use are published with one reference write: runs in parallel share the catalog.
    private sealed record SellFraction(double Fraction, int BasedOn);
    private volatile SellFraction? _sellFraction;

    private volatile Dictionary<int, HashSet<int>>? _questsRequiringTempItem;

    /// <summary>
    /// Quests (QuestData.json) that require <paramref name="itemId"/> as a temporary item. AQW only drops such items while
    /// one of those quests is active (the same rule the v2 migration uses for "sReqQuests").
    /// </summary>
    public IReadOnlySet<int> QuestsRequiringTempItem(int itemId)
    {
        if (_questsRequiringTempItem == null)
        {
            var map = new Dictionary<int, HashSet<int>>();
            foreach (var q in Quests.Values)
                foreach (var r in q.Requirements ?? new List<ItemBase>())
                    if (r != null && r.Temp && r.ID > 0)
                        (map.TryGetValue(r.ID, out var set) ? set : map[r.ID] = new HashSet<int>()).Add(q.ID);
            _questsRequiringTempItem = map;
        }
        return _questsRequiringTempItem.TryGetValue(itemId, out var quests) ? quests : EmptyQuestSet;
    }

    private static readonly HashSet<int> EmptyQuestSet = new();

    private volatile QuestUnlockCatalog? _unlocks;

    /// <summary>Items whose ownership opens quests (quest pets, weapons, classes…), built on first use.</summary>
    public QuestUnlockCatalog Unlocks => _unlocks ??= QuestUnlockCatalog.Build(this);

    /// <summary>Faction name by ID from the collected faction catalog (null when unknown).</summary>
    public string? FactionName(int factionId) =>
        factionId > 0 && Captured.Factions != null && Captured.Factions.TryGetValue(factionId, out var f) && !string.IsNullOrWhiteSpace(f.Name)
            ? f.Name
            : null;

    /// <summary>Quest captured by the collector (rewards observed on turn-in, requirements from getQuests).</summary>
    public CapturedQuest? FindCapturedQuest(int id) => Captured.Quests.GetValueOrDefault(id);

    private static double Median(List<double> values)
    {
        if (values.Count == 0)
            return 0;
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2.0;
    }

    private void AddItemBase(ItemBase it, DataSource source)
    {
        if (it == null || it.ID <= 0 || string.IsNullOrWhiteSpace(it.Name))
            return;
        AddItem(new ItemInfo
        {
            ID = it.ID,
            Name = it.Name.Trim(),
            MaxStack = Math.Max(1, it.MaxStack),
            Temp = it.Temp,
            Category = string.IsNullOrWhiteSpace(it.CategoryString) ? "Item" : it.CategoryString,
            Coins = it.Coins,
            Upgrade = it.Upgrade,
            Source = source
        });
    }

    private void AddItem(ItemInfo info)
    {
        if (info.ID <= 0 || string.IsNullOrWhiteSpace(info.Name))
            return;
        if (_itemsById.TryGetValue(info.ID, out var existing))
        {
            // Captured data wins over QuestData; keep the larger stack size.
            existing.MaxStack = Math.Max(existing.MaxStack, info.MaxStack);
            return;
        }
        _itemsById[info.ID] = info;
        _itemsByName.TryAdd(info.Name.Trim(), info);
    }

    private static readonly Func<object, object> ShallowCopy =
        typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.CreateDelegate<Func<object, object>>();

    /// <summary>The list with a copy of each entry.</summary>
    public static List<T> CopyItems<T>(IEnumerable<T>? items) where T : class => items?.Select(i => i == null ? i! : (T)ShallowCopy(i)).ToList() ?? new List<T>();

    /// <summary>A quest for a script, with items of its own.</summary>
    public static QuestData CopyQuest(QuestData quest)
    {
        var copy = (QuestData)ShallowCopy(quest);
        copy.AcceptRequirements = CopyItems(quest.AcceptRequirements);
        copy.Requirements = CopyItems(quest.Requirements);
        copy.Rewards = CopyItems(quest.Rewards);
        copy.SimpleRewards = CopyItems(quest.SimpleRewards);
        return copy;
    }

    public IEnumerable<ItemInfo> AllItems => _itemsById.Values;

    public ItemInfo? FindItem(int id) => _itemsById.GetValueOrDefault(id);

    public ItemInfo? FindItem(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : _itemsByName.GetValueOrDefault(name.Trim());

    public QuestData? FindQuest(int id) => Quests.GetValueOrDefault(id);

    public CapturedMap? FindMap(string normalizedName) =>
        Captured.Maps.TryGetValue(normalizedName, out var map) ? map : null;

    public CapturedMonster? FindMonster(int monsterId, string? name)
    {
        if (monsterId > 0 && _monstersById.TryGetValue(monsterId, out var byId))
            return byId;
        if (!string.IsNullOrWhiteSpace(name) && _monstersByName.TryGetValue(name.Trim(), out var list))
            return list.OrderByDescending(m => m.AllKillsObserved).First();
        return null;
    }

    /// <summary>Captured monsters known to drop the item.</summary>
    public IReadOnlyList<CapturedMonster> DropSources(int itemId) =>
        _dropSources.TryGetValue(itemId, out var list) ? list : Array.Empty<CapturedMonster>();

    public int ItemCount => _itemsById.Count;
    public int QuestCount => Quests.Count;

    public CapturedClassProfile? FindClassProfile(string? className) =>
        !string.IsNullOrWhiteSpace(className) && Captured.Classes != null &&
        Captured.Classes.TryGetValue(className.Trim(), out var cls)
            ? cls
            : null;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<CapturedClassProfile, World.SamplerView?> _samplerViews = new();

    /// <summary>The class sampler's fights of a captured class (<see cref="World.SamplerView.OfFights"/>), merged once; null without sampler data.</summary>
    public World.SamplerView? SamplerFights(CapturedClassProfile? cls) =>
        cls?.SamplerByPhase == null ? null : _samplerViews.GetOrAdd(cls, static c => World.SamplerView.OfFights(c));

    public CapturedEnhancementProfile? FindEnhancementProfile(int patternId) =>
        patternId > 0 && Captured.Enhancements != null &&
        Captured.Enhancements.TryGetValue(patternId, out var enh)
            ? enh
            : null;
}
