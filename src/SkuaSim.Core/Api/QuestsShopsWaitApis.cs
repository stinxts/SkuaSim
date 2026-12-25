using Skua.Core.Models;
using Skua.Core.Models.Factions;
using Skua.Core.Models.Items;
using Skua.Core.Models.Quests;
using Skua.Core.Models.Shops;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Api;

public sealed class QuestsApi : ApiBase
{
    private Dictionary<int, QuestData>? _cachedDict;
    private List<QuestData>? _cachedList;

    public QuestsApi(SimContext ctx) : base(ctx) { }

    public int RegisterCompleteInterval { get => World.RegisterCompleteInterval; set { lock (World.Sync) World.RegisterCompleteInterval = value; } }

    public List<Quest> Active
    {
        get
        {
            lock (World.Sync)
                return World.ActiveQuests.Select(id => World.GetOrLoadQuest(id)!).ToList();
        }
    }

    public List<Quest> Completed
    {
        get
        {
            lock (World.Sync)
                return World.CompletedQuests.Select(id => World.GetOrLoadQuest(id)!).ToList();
        }
    }

    public List<Quest> Tree
    {
        get
        {
            lock (World.Sync)
                return World.LoadedQuests.Values.ToList();
        }
    }

    public Dictionary<int, QuestData> CachedDictionary
    {
        get => _cachedDict ??= Ctx.Catalog.Quests.ToDictionary(k => k.Key, k => Data.GameDataCatalog.CopyQuest(k.Value));
        set => _cachedDict = value;
    }

    public List<QuestData> Cached
    {
        get => _cachedList ??= CachedDictionary.Values.ToList();
        set => _cachedList = value;
    }

    public IEnumerable<int> Registered => World.RegisteredQuests.Keys.ToList();
    public IReadOnlyDictionary<int, int> RegisteredRewards => World.RegisteredQuests;

    public void RegisterQuests(int[] ids) => RegisterQuests(ids?.Select(id => (id, -1)).ToArray()!);

    /// <summary>
    /// ScriptQuest.RegisterQuests: also starts the drop pickup and puts the chosen rewards on its list at once; the quests' items follow when
    /// their data is loaded (SimWorld.AddQuestItemsToPickup).
    /// </summary>
    public void RegisterQuests((int, int)[] quests)
    {
        if (quests == null || quests.Length == 0)
            return;
        var items = quests.Select(q => (q.Item1, Loaded(q.Item1))).ToList();
        lock (World.Sync)
        {
            foreach (var (_, reward) in quests.Where(q => q.Item2 > 0))
                World.PickupIds.Add(reward);
        }
        if (!World.DropsEnabled)
            World.StartDrops();
        World.AddQuestItemsToPickup(items);
        foreach (var (id, _) in quests)
        {
            World.GetOrLoadQuest(id);
            World.AcceptOnRegister(id);
        }
        World.RegisterQuests(quests);
    }

    public void UnregisterQuests(int[] ids)
    {
        if (ids == null) return;
        lock (World.Sync)
        {
            foreach (var id in ids)
                World.RegisteredQuests.Remove(id);
        }
    }

    public void UnregisterAllQuests() => World.UnregisterAllQuests();

    private int Tries => Ctx.GetBotOption("QuestAcceptAndCompleteTries", 30);

    private bool Loaded(int id)
    {
        lock (World.Sync)
            return World.LoadedQuests.ContainsKey(id);
    }

    /// <summary>
    /// ScriptQuest.Accept. The client marks the quest as accepted itself, so Skua's Wait.ForQuestAccept sees it at once, except for a quest
    /// that was never loaded: the client cannot accept that one and the wait runs its 14 polls of 50 ms (the simulator then accepts it anyway).
    /// </summary>
    public bool Accept(int id)
    {
        if (!Loaded(id))
            Until(() => NotPlaying, Waits.Timeout(14, Waits.QuestActionTimeout), Waits.WAIT_SLEEP / 2);
        return World.AcceptQuest(id);
    }

    public void Accept(int[] ids) => Each(ids, Accept);

    public bool EnsureAccept(int id)
    {
        if (!Loaded(id))
        {
            Accept(id);
            SleepActionDelay();
        }
        return World.AcceptQuest(id);
    }

    public void EnsureAccept(int[] ids) => Each(ids, EnsureAccept);

    private void Each(int[]? ids, Func<int, bool> action)
    {
        foreach (var id in ids ?? [])
        {
            action(id);
            SleepActionDelay();
        }
    }

    public bool CanComplete(int id) => World.CanComplete(id);

    public bool CanCompleteFullCheck(int id)
    {
        if (World.CanComplete(id))
            return true;
        EnsureLoad(id);
        return World.CanComplete(id);
    }

    public bool Complete(int id, int itemId, bool special) => TryComplete(id, itemId, log: true);

    // ScriptQuest.Complete: the request, then up to 10 polls of 50 ms until the quest is no longer in progress; that is also its result.
    private bool TryComplete(int id, int itemId, bool log)
    {
        if (World.CanComplete(id))
            World.AnswerLater("tryQuestComplete", () => World.CompleteQuest(id, itemId));
        else
            World.CompleteQuest(id, itemId, log); // the client sends nothing: only the reason in the log
        Until(() => NotPlaying || !IsInProgress(id), Waits.Timeout(10, Waits.QuestActionTimeout), Waits.WAIT_SLEEP / 2);
        return !IsInProgress(id);
    }

    public void Complete(int[] ids) => Each(ids, id => TryComplete(id, -1, log: true));

    // ScriptQuest._EnsureComplete: QuestAcceptAndCompleteTries attempts, ActionDelay apart.
    public bool EnsureComplete(int id, int itemId, bool special)
    {
        if (id == 0)
            return !IsInProgress(id);
        for (var i = 0; i < Tries && !Ctx.StopRequested; i++)
        {
            if (TryComplete(id, itemId, log: i == 0))
                return true;
            if (!MayWait)
                break;
            SleepActionDelay();
        }
        return !IsInProgress(id);
    }

    public void EnsureComplete(int[] ids) => Each(ids, id => EnsureComplete(id, -1, false));

    public bool IsAvailable(int id)
    {
        var q = EnsureLoad(id);
        return q != null && World.IsQuestAvailable(q);
    }

    public bool IsDailyComplete(int id) => IsDailyComplete(EnsureLoad(id)!);
    public bool IsDailyComplete(Quest quest) => quest != null && World.DailiesCompleted.Contains(quest.ID);
    public bool IsInProgress(int id) => World.ActiveQuests.Contains(id);
    public bool IsUnlocked(int id) => World.IsUnlocked(EnsureLoad(id)!);
    public bool IsUnlocked(Quest quest) => quest != null && World.IsUnlocked(quest);
    public bool HasBeenCompleted(int id) => World.HasBeenCompleted(EnsureLoad(id)!);
    public bool HasBeenCompleted(Quest quest) => quest != null && World.HasBeenCompleted(quest);

    public void Load(int[] ids)
    {
        if (ids == null) return;
        for (var i = 0; i < ids.Length; i++)
        {
            World.GetOrLoadQuest(ids[i]);
            if (ids.Length >= 30 && (i % 30 == 29 || i == ids.Length - 1))
                SleepActionDelay(); // ScriptQuest.Load: chunks of 30 from 30 quests on
        }
    }

    /// <summary>ScriptQuest.EnsureLoad looks again only after a second when the quest is not loaded yet.</summary>
    public Quest? EnsureLoad(int id)
    {
        if (!Loaded(id))
        {
            World.GetOrLoadQuest(id);
            SkuaSleep(1000);
        }
        return World.GetOrLoadQuest(id);
    }

    public bool TryGetQuest(int id, out Quest? quest)
    {
        quest = World.GetOrLoadQuest(id);
        return quest != null;
    }

    public bool UpdateQuest(int id)
    {
        var q = EnsureLoad(id);
        if (q != null && q.Slot >= 0)
        {
            lock (World.Sync)
                World.SlotProgress[q.Slot] = Math.Max(World.SlotProgress.GetValueOrDefault(q.Slot), q.Value);
            return true;
        }
        return false;
    }

    public void UpdateQuest(int value, int slot)
    {
        if (slot >= 0)
        {
            lock (World.Sync)
                World.SlotProgress[slot] = Math.Max(World.SlotProgress.GetValueOrDefault(slot), value);
        }
    }

    public void LoadCachedQuests() { _ = Cached; }

    public List<QuestData> GetCachedQuests(int start, int count) =>
        Cached.Where(q => q.ID >= start && q.ID < start + count).ToList();

    public List<QuestData> GetCachedQuests(int[] ids)
    {
        var set = new HashSet<int>(ids ?? Array.Empty<int>());
        return Cached.Where(q => set.Contains(q.ID)).ToList();
    }
}

public sealed class ShopsApi : ApiBase
{
    public ShopsApi(SimContext ctx) : base(ctx) { }

    public bool IsLoaded => World.CurrentShop != null;
    public int ID => World.CurrentShop?.ID ?? 0;
    public List<ShopItem> Items => World.CurrentShop?.Items ?? new List<ShopItem>();
    public List<ShopInfo> LoadedCache { get => World.ShopCache; set { } }
    public string Name => World.CurrentShop?.Name ?? "";
    public bool ProtectFavorites { get; set; } = true;

    public List<string> GetUnmetPurchaseRequirements(ShopItem item, int quantity)
    {
        var unmet = new List<string>();
        if (item == null)
            return unmet;
        var qty = Math.Max(1, quantity);
        foreach (var req in item.Requirements ?? new List<ItemBase>())
        {
            var have = World.Quantity(req.Temp ? World.TempInventory : World.Inventory, req.Name, req.ID);
            var need = Math.Max(1, req.Quantity) * qty;
            if (have < need)
                unmet.Add($"{req.Name} ({have}/{need})");
        }
        return unmet;
    }

    // ScriptShop.cs: the client's shop lock (3 s after the last request) before the request, and up to 20 polls for the shop.
    private void Request(int shopId)
    {
        if (World.CurrentShop?.ID == shopId || !World.TakeClientLock("loadShop"))
            return; // the client sends nothing for the shop it shows, or while its lock runs
        World.AnswerLater("loadShop", () => World.LoadShop(shopId));
    }

    private void AwaitShop(int shopId) => Until(() => World.CurrentShop?.ID == shopId, 20, Waits.WAIT_SLEEP);

    public void Load(int id)
    {
        AwaitClientLock("loadShop");
        Request(id);
        AwaitShop(id);
    }

    private void SendBuy(string? name, int? itemId, int shopItemId, int quantity)
    {
        if (World.TakeClientLock("buyItem") || !MayWait)
            World.AnswerLater("buyItem", () => World.Buy(name, itemId, shopItemId, quantity));
    }

    private void AwaitBuy()
    {
        if (MayWait)
            Waits.ForItemBuy(10);
    }

    private void Buy(string? name, int? itemId, int shopItemId, int quantity)
    {
        if (!World.CanBuy(name, itemId, shopItemId, quantity))
        {
            World.Buy(name, itemId, shopItemId, quantity); // refused: Skua sends nothing and waits for nothing
            return;
        }
        AwaitClientLock("buyItem");
        SendBuy(name, itemId, shopItemId, quantity);
        AwaitBuy();
    }

    public void BuyItem(string name, int quantity) => Buy(name, null, -1, quantity);
    public void BuyItem(int id, int shopItemId, int quantity) => Buy(null, id, shopItemId, quantity);

    public void LoadAndBuyItem(int shopId, string name, int quantity)
    {
        Load(shopId);
        BuyItem(name, quantity);
    }

    public void LoadAndBuyItem(int shopId, int itemId, int shopItemId, int quantity)
    {
        Load(shopId);
        BuyItem(itemId, shopItemId, quantity);
    }

    // The name form asks for the shop first and then waits for the client's locks, so it always takes both of them in full.
    public void EnsureLoadAndBuyItem(int shopId, string itemName, int quantity)
    {
        Request(shopId);
        AwaitClientLock("loadShop");
        AwaitShop(shopId);
        if (!World.CanBuy(itemName, null, -1, quantity))
        {
            World.Buy(itemName, null, -1, quantity);
            return;
        }
        SendBuy(itemName, null, -1, quantity);
        AwaitClientLock("buyItem");
        AwaitBuy();
    }

    public void EnsureLoadAndBuyItem(int shopId, int itemId, int shopItemId, int quantity) => LoadAndBuyItem(shopId, itemId, shopItemId, quantity);

    public void LoadArmourCustomizer() { }
    public void LoadHairShop(int id) { }

    public void SellItem(string name, int quantity) => Sell(name, null, quantity);
    public void SellItem(int id, int quantity) => Sell(null, id, quantity);

    private void Sell(string? name, int? id, int quantity)
    {
        if (World.Quantity(World.Inventory, name, id) <= 0)
            return;
        World.AnswerLater("sellItem", () => World.Sell(name, id, quantity));
        if (MayWait)
            Waits.ForItemSell(10);
    }
}

public sealed class ReputationApi : ApiBase
{
    public ReputationApi(SimContext ctx) : base(ctx) { }

    public List<Faction> FactionList
    {
        get { lock (World.Sync) return World.Factions.ToList(); }
    }

    // A faction the character has no reputation with yet is rank 1, as in AQW (the simulator now grants reputation from
    // quests, so the old "unknown = rank 10" shortcut would make reputation farms exit immediately).
    public int GetRank(string name)
    {
        lock (World.Sync)
        {
            var f = World.Factions.FirstOrDefault(x => SimWorld.Eq(x.Name, name));
            if (f == null)
                NoteUnknownFaction(name);
            return f?.Rank ?? 1;
        }
    }

    public int GetRank(int id)
    {
        lock (World.Sync)
        {
            var f = World.Factions.FirstOrDefault(x => x.ID == id);
            if (f == null)
                NoteUnknownFaction($"#{id}");
            return f?.Rank ?? 1;
        }
    }

    private void NoteUnknownFaction(string name) =>
        Ctx.Trace.Synthesize($"factionrank:{name.ToLowerInvariant()}",
            $"Faction '{name}' is not in the scenario: treated as rank 1 (no reputation yet). Add it to the scenario's \"factions\" if the character already has rank there.");

    public bool HasRank(string name, int rank) => GetRank(name) >= rank;
    public bool HasRank(int id, int rank) => GetRank(id) >= rank;
}

/// <summary>
/// Skua's <c>IScriptWait</c>, timed like Skua.Core's <c>ScriptWait</c> (decompiled from the installed VibeSkua
/// Skua.Core.dll, <c>Skua.Core.Scripts/ScriptWait.cs</c>; line numbers below refer to that file): a timeout is a number
/// of polls, not seconds. <c>ForTrue</c> (418-444) checks the predicate, gives up once <c>timeout &gt; 0</c> polls have
/// passed, runs the loop function and sleeps <c>WAIT_SLEEP</c> (100 ms, line 141) or the sleep override; a timeout of 0
/// or less never gives up. So the default <c>ForTrue(…, 10)</c> waits about 1 s of virtual time. With
/// <c>OverrideTimeout</c> each wait uses its family's timeout (lines 143-157). Buy, sell and bank load wait for one answer each
/// (Skua's auto-reset events): a second wait for the same answer runs to its timeout. Only house moves return at once.
/// </summary>
public sealed class WaitApi : ApiBase
{
    public WaitApi(SimContext ctx) : base(ctx) => ctx.WaitHandler = this;

    public int WAIT_SLEEP { get; set; } = 100;           // ScriptWait.cs:141
    public bool OverrideTimeout { get; set; }
    public int PlayerActionTimeout { get; set; } = 15;   // ScriptWait.cs:145
    public int MonsterActionTimeout { get; set; } = 15;  // :147
    public int MapActionTimeout { get; set; } = 25;      // :149
    public int DropActionTimeout { get; set; } = 10;     // :151
    public int ItemActionTimeout { get; set; } = 14;     // :153
    public int QuestActionTimeout { get; set; } = 14;    // :155
    public int GameActionTimeout { get; set; } = 40;     // :157

    private int T(int timeout, int overrideTimeout) => OverrideTimeout ? overrideTimeout : timeout;

    /// <summary>The timeout of a wait inside one of Skua's API calls.</summary>
    internal int Timeout(int timeout, int overrideTimeout) => T(timeout, overrideTimeout);

    private bool _forReferenceWarned;

    /// <summary>
    /// ScriptWait.cs:366-369 compares with <c>==</c> on <c>object</c> (a plain <c>ceq</c> in Skua.Core.dll): reference
    /// equality. Two boxed numbers or bools are never the same object, so such a wait runs to its timeout in Skua too; the
    /// first time equal values are refused for that reason, the run warns about it.
    /// </summary>
    public bool For(Func<object> function, object value, int timeout) =>
        ForTrue(() => SameReference(function(), value), timeout);

    private bool SameReference(object? result, object? value)
    {
        if (ReferenceEquals(result, value))
            return true;
        if (!_forReferenceWarned && result is ValueType or string && Equals(result, value))
        {
            _forReferenceWarned = true;
            Ctx.Trace.Warn($"Wait.For got the {result.GetType().Name} value it waits for, but as a different object: Skua compares object " +
                       "references there, so it does not match in real Skua either (a boxed number or bool never does) and the wait runs " +
                       "to its timeout. Use Wait.ForTrue(() => a == b, timeout) in the script. Reported once per run.");
        }
        return false;
    }

    public ValueTask<bool> ForAsync(Func<object> function, object value, int timeout, CancellationToken token) =>
        new(For(function, value, timeout));

    /// <summary>The name of the client's lock for each of Skua's actions (ScriptWait.lockedActions).</summary>
    private static string LockName(GameActions action) => action == GameActions.Transfer ? "tfer" : char.ToLowerInvariant(action.ToString()[0]) + action.ToString()[1..];

    public bool ForActionCooldown(GameActions action, int timeout) => ForActionCooldown(LockName(action), timeout);
    public bool ForActionCooldown(string action, int timeout) => ForTrue(() => World.ClientActionFree(action), T(timeout, GameActionTimeout));

    /// <summary>AutoResetEvent.WaitOne: the wait ends in the moment of the answer (steps of 10 ms), and the answer is used up.</summary>
    private bool ForSignal(ClientSignal signal, int timeout) => ForTrue(() => World.TakeSignal(signal), Math.Max(1, timeout * WAIT_SLEEP / 10), 10);

    public bool ForBankLoad(int timeout) => ForSignal(ClientSignal.BankLoaded, timeout);
    public bool ForItemBuy(int timeout) => ForSignal(ClientSignal.ItemBought, T(timeout, ItemActionTimeout));
    public bool ForItemSell(int timeout) => ForSignal(ClientSignal.ItemSold, T(timeout, ItemActionTimeout));

    // Not simulated: house items do not move to and from the bank.
    public bool ForBankToHouseInventory(string name, int timeout) => true;
    public bool ForBankToHouseInventory(int id, int timeout) => true;
    public bool ForHouseInventoryToBank(string name, int timeout) => true;
    public bool ForHouseInventoryToBank(int id, int timeout) => true;

    // ScriptWait.cs:288-295 / 308-315: Item timeout, polls of WAIT_SLEEP / 2.
    public bool ForBankToInventory(string name, int timeout) =>
        ForTrue(() => NotPlaying || World.Quantity(World.Inventory, name) > 0, T(timeout, ItemActionTimeout), WAIT_SLEEP / 2);
    public bool ForBankToInventory(int id, int timeout) =>
        ForTrue(() => NotPlaying || World.Quantity(World.Inventory, null, id) > 0, T(timeout, ItemActionTimeout), WAIT_SLEEP / 2);
    public bool ForInventoryToBank(string name, int timeout) =>
        ForTrue(() => NotPlaying || World.Quantity(World.Inventory, name) <= 0, T(timeout, ItemActionTimeout), WAIT_SLEEP / 2);
    public bool ForInventoryToBank(int id, int timeout) =>
        ForTrue(() => NotPlaying || World.Quantity(World.Inventory, null, id) <= 0, T(timeout, ItemActionTimeout), WAIT_SLEEP / 2);

    // ScriptWait.cs:243-246: WAIT_SLEEP / 4 polls (25 x 100 ms) unless OverrideTimeout (Map timeout).
    public bool ForCellChange(string name) => ForTrue(() => NotPlaying || SimWorld.Eq(World.Cell, name), T(WAIT_SLEEP / 4, MapActionTimeout));
    // ScriptWait.cs:204-207.
    public bool ForCombatExit(int timeout) => ForTrue(() => NotPlaying || !World.InCombat, T(timeout, PlayerActionTimeout));
    // ScriptWait.cs:258-266.
    public bool ForDrop(string name, int timeout) =>
        ForTrue(() => World.DropStack.Any(d => SimWorld.Eq(d.Name, name)) || World.Quantity(World.Inventory, name) > 0 || World.Quantity(World.TempInventory, name) > 0,
            T(timeout, DropActionTimeout));
    public bool ForDrop(int id, int timeout) =>
        ForTrue(() => World.DropStack.Any(d => d.ID == id) || World.Quantity(World.Inventory, null, id) > 0 || World.Quantity(World.TempInventory, null, id) > 0,
            T(timeout, DropActionTimeout));
    /// <summary>Skua's <c>Wait.ForFullyRested</c> (ScriptWait.cs:227-230): waits for full HP and MP, no timeout override; it does not rest.</summary>
    public bool ForFullyRested(int timeout) => ForTrue(() => World.FullyRested, timeout);
    // ScriptWait.cs:278-286.
    public bool ForItemEquip(string name, int timeout) =>
        ForTrue(() => World.Inventory.Any(i => SimWorld.Eq(i.Name, name) && i.Equipped), T(timeout, ItemActionTimeout));
    public bool ForItemEquip(int id, int timeout) =>
        ForTrue(() => World.Inventory.Any(i => i.ID == id && i.Equipped), T(timeout, ItemActionTimeout));
    // ScriptWait.cs:232-241: the map name, then the map loaded, each with its own timeout.
    public bool ForMapLoad(string name, int timeout)
    {
        var (norm, _) = SimWorld.ParseMapRequest(name);
        var t = T(timeout, MapActionTimeout);
        return ForTrue(() => SimWorld.Eq(World.MapName, norm), t) && ForTrue(() => NotPlaying || World.MapLoaded, t);
    }
    // ScriptWait.cs:209-215: polls of WAIT_SLEEP / 5; the default timeout -1 never gives up.
    public bool ForMonsterDeath(int timeout) => ForTrue(() => World.Target is not { Alive: true }, timeout, WAIT_SLEEP / 5);
    // ScriptWait.cs:217-225.
    // It asks Monsters.Exists, which a corpse satisfies until its respawn: only a cell without the monster makes it wait.
    public bool ForMonsterSpawn(string name, int timeout) => ForTrue(() =>
    {
        World.NoteNameCase(name);
        return NotPlaying || World.MonstersInCell().Any(m => SimWorld.SkuaFinds(m, name));
    }, T(timeout, MonsterActionTimeout));
    public bool ForMonsterSpawn(int id, int timeout) =>
        ForTrue(() => NotPlaying || World.MonstersInCell().Any(m => m.MapID == id || m.MonID == id), T(timeout, MonsterActionTimeout));
    // ScriptWait.cs:248-256 waits for the drop to leave the drop list. The simulator also asks for it here (Skua does not).
    public bool ForPickup(string name, int timeout) => ForPickup(name, null, timeout);
    public bool ForPickup(int id, int timeout) => ForPickup(null, id, timeout);

    private bool ForPickup(string? name, int? id, int timeout)
    {
        World.RequestPickup(name, id);
        return ForTrue(() => NotPlaying || !World.DropListed(name, id), T(timeout, DropActionTimeout));
    }
    // ScriptWait.cs:199-202.
    public bool ForPlayerPosition(int x, int y, int timeout) =>
        ForTrue(() => World.PositionX == x && World.PositionY == y, T(timeout, PlayerActionTimeout));
    // ScriptWait.cs:333-341: Quest timeout, polls of WAIT_SLEEP / 2.
    public bool ForQuestAccept(int id, int timeout) =>
        ForTrue(() => NotPlaying || World.ActiveQuests.Contains(id), T(timeout, QuestActionTimeout), WAIT_SLEEP / 2);
    public bool ForQuestComplete(int id, int timeout) =>
        ForTrue(() => NotPlaying || !World.ActiveQuests.Contains(id), T(timeout, QuestActionTimeout), WAIT_SLEEP / 2);
    // ScriptWait.cs:343-346 (no override).
    public bool ForQuestLoad(int id, int timeout) => ForTrue(() => World.GetOrLoadQuest(id) != null, timeout);
    public bool ForQuestLoad(int startId, int endId, int timeout) => true;
    // ScriptWait.cs:361-364: Skills.CanUseSkill, polls of WAIT_SLEEP.
    public bool ForSkillCooldown(int index, int timeout) => ForTrue(() => World.CanUseSkill(index), timeout, WAIT_SLEEP);

    public bool ForTrue(Func<bool> predicate, int timeout, int sleepOverride = -1) =>
        ForTrue(predicate, null, timeout, sleepOverride);

    /// <summary>
    /// ScriptWait.cs:418-444: while the predicate is false, give up after <paramref name="timeout"/> polls (when &gt; 0),
    /// run the loop function and sleep <c>sleepOverride</c> (-1: WAIT_SLEEP) ms of virtual time. 0 or less never gives up
    /// (the run's stop, limits and no-progress watchdog still end it).
    /// </summary>
    public bool ForTrue(Func<bool> predicate, Action? loopFunction, int timeout, int sleepOverride = -1)
    {
        var polls = 0;
        while (!Ctx.StopRequested)
        {
            Ctx.ThrowIfStopping();
            if (predicate())
                return true;
            if (timeout > 0 && polls >= timeout)
                return false;
            loopFunction?.Invoke();
            Sleep(PollMs(sleepOverride));
            polls++;
        }
        return false;
    }

    /// <summary>The Thread.Sleep of Skua's loop; at least 1 ms so a 0 sleep still moves virtual time.</summary>
    private int PollMs(int sleepOverride) => Math.Max(1, sleepOverride == -1 ? WAIT_SLEEP : sleepOverride);

    /// <summary>ScriptWait.cs:397-411: no timeout; ends when the predicate is true or the token is cancelled, returns true.</summary>
    public bool ForTrue(Func<bool> predicate, Action? loopFunction, int sleepOverride, CancellationToken token)
    {
        ForTrue(() => token.IsCancellationRequested || predicate(), loopFunction, 0, sleepOverride);
        return true;
    }

    // ScriptWait.cs:413-416, 446-475: the same polling; false on timeout or cancellation.
    public ValueTask<bool> ForTrueAsync(Func<bool> predicate, int timeout, int sleepOverride, CancellationToken token) =>
        new(ForTrue(() => token.IsCancellationRequested || predicate(), null, timeout, sleepOverride) && !token.IsCancellationRequested);

    public ValueTask<bool> ForTrueAsync(Func<bool> predicate, Action loopFunction, int timeout, int sleepOverride, CancellationToken token) =>
        new(ForTrue(() => token.IsCancellationRequested || predicate(), loopFunction, timeout, sleepOverride) && !token.IsCancellationRequested);

    public bool IsActionAvailable(GameActions action) => World.ClientActionFree(LockName(action));
    public bool IsActionAvailable(string action) => World.ClientActionFree(action);
}
