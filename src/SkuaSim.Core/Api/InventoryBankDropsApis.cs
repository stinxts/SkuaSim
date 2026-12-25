using Skua.Core.Models.Items;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Api;

public sealed class InventoryApi : ApiBase
{
    public InventoryApi(SimContext ctx) : base(ctx) { }

    public List<InventoryItem> Items
    {
        get { lock (World.Sync) return World.Inventory.ToList(); }
    }

    public int Slots => Ctx.Scenario.Player.InventorySlots;
    public int UsedSlots => Items.Count;
    public int FreeSlots => Math.Max(0, Slots - UsedSlots);
    public bool HasCategories => false;
    public int MiscSlots => Slots;
    public int MiscUsedSlots => UsedSlots;
    public int MiscFreeSlots => FreeSlots;
    public IEnumerable<InventoryItem> FavoritedItems => Items.Where(i => World.Favorites.Contains(i.ID));
    public IEnumerable<InventoryItem> UnfavoritedItems => Items.Where(i => !World.Favorites.Contains(i.ID));

    public bool Contains(string name, int quantity)
    {
        World.NoteItemQuery(name, null, quantity, fromTemp: false);
        return World.Quantity(World.Inventory, name, null) >= quantity;
    }

    public bool Contains(int id, int quantity)
    {
        World.NoteItemQuery(null, id, quantity, fromTemp: false);
        return World.Quantity(World.Inventory, null, id) >= quantity;
    }

    public bool TryGetItem(string name, out InventoryItem? item)
    {
        World.NoteItemQuery(name, null, 1, fromTemp: false);
        lock (World.Sync)
            item = World.Inventory.FirstOrDefault(i => SimWorld.Eq(i.Name, name));
        return item != null;
    }

    public bool TryGetItem(int id, out InventoryItem? item)
    {
        World.NoteItemQuery(null, id, 1, fromTemp: false);
        lock (World.Sync)
            item = World.Inventory.FirstOrDefault(i => i.ID == id);
        return item != null;
    }

    public InventoryItem? GetItem(string name) => TryGetItem(name, out var it) ? it : null;
    public InventoryItem? GetItem(int id) => TryGetItem(id, out var it) ? it : null;

    public int GetQuantity(string name)
    {
        World.NoteItemQuery(name, null, 1, fromTemp: false);
        return World.Quantity(World.Inventory, name, null);
    }

    public int GetQuantity(int id)
    {
        World.NoteItemQuery(null, id, 1, fromTemp: false);
        return World.Quantity(World.Inventory, null, id);
    }

    public bool IsMaxStack(string name) => TryGetItem(name, out var it) && it != null && it.Quantity >= it.MaxStack;
    public bool IsMaxStack(int id) => TryGetItem(id, out var it) && it != null && it.Quantity >= it.MaxStack;

    public bool IsEquipped(string name) => TryGetItem(name, out var it) && it?.Equipped == true;
    public bool IsEquipped(int id) => TryGetItem(id, out var it) && it?.Equipped == true;

    public void EquipItem(int id) => EquipAndWait(id);
    public void EquipItem(string name)
    {
        if (TryGetItem(name, out var it) && it != null)
            EquipAndWait(it.ID);
    }
    public void EquipUsableItem(InventoryItem item)
    {
        if (item != null)
            EquipAndWait(item.ID, usable: true);
    }

    public bool ToBank(InventoryItem item) => item != null && InventoryToBank(item.ID);
    public bool ToBank(string name) => TryGetItem(name, out var it) && it != null && InventoryToBank(it.ID);
    public bool ToBank(int id) => InventoryToBank(id);
    // Skua.Core ScriptInventory.EnsureToBank: retried up to MaximumTries, ActionDelay apart, when the move fails.
    public bool EnsureToBank(string name) => TryGetItem(name, out var it) && it != null && EnsureToBank(it.ID);
    public bool EnsureToBank(int id) => TryGetItem(id, out var it) && it != null && (CanBank(it) ? Retry(() => ToBank(id)) : ToBank(id));

    public string GetPool(ItemBase item) => "Misc";
    public bool HasSpaceFor(ItemBase item, int quantity) => FreeSlots > 0 || (item != null && Contains(item.ID, 1));
    public bool CanBank(InventoryItem item) => item != null && !item.Equipped;
    public bool IsFavorited(int itemId) => World.Favorites.Contains(itemId);
}

public sealed class TempInvApi : ApiBase
{
    public TempInvApi(SimContext ctx) : base(ctx) { }

    public List<ItemBase> Items
    {
        get { lock (World.Sync) return World.TempInventory.ToList(); }
    }

    public bool Contains(string name, int quantity)
    {
        World.NoteItemQuery(name, null, quantity, fromTemp: true);
        return World.Quantity(World.TempInventory, name, null) >= quantity;
    }

    public bool Contains(int id, int quantity)
    {
        World.NoteItemQuery(null, id, quantity, fromTemp: true);
        return World.Quantity(World.TempInventory, null, id) >= quantity;
    }

    public bool TryGetItem(string name, out ItemBase? item)
    {
        World.NoteItemQuery(name, null, 1, fromTemp: true);
        lock (World.Sync)
            item = World.TempInventory.FirstOrDefault(i => SimWorld.Eq(i.Name, name));
        return item != null;
    }

    public bool TryGetItem(int id, out ItemBase? item)
    {
        World.NoteItemQuery(null, id, 1, fromTemp: true);
        lock (World.Sync)
            item = World.TempInventory.FirstOrDefault(i => i.ID == id);
        return item != null;
    }

    public ItemBase? GetItem(string name) => TryGetItem(name, out var it) ? it : null;
    public ItemBase? GetItem(int id) => TryGetItem(id, out var it) ? it : null;

    public int GetQuantity(string name)
    {
        World.NoteItemQuery(name, null, 1, fromTemp: true);
        return World.Quantity(World.TempInventory, name, null);
    }

    public int GetQuantity(int id)
    {
        World.NoteItemQuery(null, id, 1, fromTemp: true);
        return World.Quantity(World.TempInventory, null, id);
    }

    public bool IsMaxStack(string name) => TryGetItem(name, out var it) && it != null && it.Quantity >= it.MaxStack;
    public bool IsMaxStack(int id) => TryGetItem(id, out var it) && it != null && it.Quantity >= it.MaxStack;
}

public sealed class BankApi : ApiBase
{
    public BankApi(SimContext ctx) : base(ctx) { }

    public bool Loaded { get => World.BankLoaded; set { lock (World.Sync) World.BankLoaded = value; } }

    public List<InventoryItem> Items
    {
        get { lock (World.Sync) return World.Bank.ToList(); }
    }

    public int Slots => Ctx.Scenario.Player.BankSlots;
    public int UsedSlots => World.BankUsedSlots;
    public int FreeSlots => Math.Max(0, Slots - UsedSlots);

    public void Open() => LoadBank(wait: false);
    public void Load(bool waitForLoad) => LoadBank(waitForLoad);

    public bool Contains(string name, int quantity) { World.NoteItemProbe(name, null); return World.Quantity(World.Bank, name, null) >= quantity; }
    public bool Contains(int id, int quantity) { World.NoteItemProbe(null, id); return World.Quantity(World.Bank, null, id) >= quantity; }

    public bool TryGetItem(string name, out InventoryItem? item)
    {
        lock (World.Sync)
            item = World.Bank.FirstOrDefault(i => SimWorld.Eq(i.Name, name));
        return item != null;
    }

    public bool TryGetItem(int id, out InventoryItem? item)
    {
        lock (World.Sync)
            item = World.Bank.FirstOrDefault(i => i.ID == id);
        return item != null;
    }

    public InventoryItem? GetItem(string name) => TryGetItem(name, out var it) ? it : null;
    public InventoryItem? GetItem(int id) => TryGetItem(id, out var it) ? it : null;
    public int GetQuantity(string name) => World.Quantity(World.Bank, name, null);
    public int GetQuantity(int id) => World.Quantity(World.Bank, null, id);
    public bool IsMaxStack(string name) => TryGetItem(name, out var it) && it != null && it.Quantity >= it.MaxStack;
    public bool IsMaxStack(int id) => TryGetItem(id, out var it) && it != null && it.Quantity >= it.MaxStack;

    // ScriptBank.Swap: one request, then the wait for the item to leave the inventory.
    public bool Swap(int invItem, int bankItem)
    {
        if (!TryGetItem(bankItem, out _) || World.Inventory.FirstOrDefault(i => i.ID == invItem) is not { Equipped: false })
            return false;
        World.AnswerLater("bankSwapInv", () => { if (World.ToBank(invItem)) World.ToInventory(bankItem); });
        Until(() => NotPlaying || World.Quantity(World.Inventory, null, invItem) <= 0, Waits.Timeout(14, Waits.ItemActionTimeout), Waits.WAIT_SLEEP / 2);
        return World.Quantity(World.Inventory, null, bankItem) > 0;
    }

    public bool Swap(string invItem, string bankItem) =>
        World.Inventory.FirstOrDefault(i => SimWorld.Eq(i.Name, invItem)) is { } inv && TryGetItem(bankItem, out var bank) && Swap(inv.ID, bank!.ID);
    public bool Swap(InventoryItem invItem, InventoryItem bankItem) => invItem != null && bankItem != null && Swap(invItem.ID, bankItem.ID);

    // ScriptBank.EnsureSwap / EnsureToInventory: the bank is loaded first; retried up to MaximumTries, ActionDelay apart, when the move fails.
    public bool EnsureSwap(string invItem, string bankItem, bool loadBank) =>
        World.Inventory.FirstOrDefault(i => SimWorld.Eq(i.Name, invItem)) is { Equipped: false } inv &&
        World.Bank.FirstOrDefault(i => SimWorld.Eq(i.Name, bankItem)) is { } bank && EnsureSwap(inv.ID, bank.ID, loadBank);
    public bool EnsureSwap(int invItem, int bankItem, bool loadBank)
    {
        if (World.Inventory.FirstOrDefault(i => i.ID == invItem) is not { Equipped: false })
            return false;
        if (loadBank)
            LoadBank();
        return TryGetItem(bankItem, out _) && Retry(() => Swap(invItem, bankItem));
    }

    public bool ToInventory(InventoryItem item) => item != null && BankToInventory(item.ID);
    public bool ToInventory(string name) => TryGetItem(name, out var it) && it != null && BankToInventory(it.ID);
    public bool ToInventory(int id) => BankToInventory(id);
    public bool EnsureToInventory(string name, bool loadBank)
    {
        if (loadBank)
            LoadBank();
        return TryGetItem(name, out var it) && it != null && EnsureMoved(it.ID);
    }
    public bool EnsureToInventory(int id, bool loadBank)
    {
        if (loadBank)
            LoadBank();
        return TryGetItem(id, out _) && EnsureMoved(id);
    }

    private bool EnsureMoved(int id) => HasSpaceFor(id) ? Retry(() => BankToInventory(id)) : BankToInventory(id);
}

public sealed class HouseInvApi : ApiBase
{
    public HouseInvApi(SimContext ctx) : base(ctx) { }

    public List<InventoryItem> Items
    {
        get { lock (World.Sync) return World.House.ToList(); }
    }

    public int Slots => Ctx.Scenario.Player.HouseSlots;
    public int UsedSlots => Items.Count;
    public int FreeSlots => Math.Max(0, Slots - UsedSlots);

    public bool Contains(string name, int quantity) { World.NoteItemProbe(name, null); return World.Quantity(World.House, name, null) >= quantity; }
    public bool Contains(int id, int quantity) { World.NoteItemProbe(null, id); return World.Quantity(World.House, null, id) >= quantity; }

    public bool TryGetItem(string name, out InventoryItem? item)
    {
        lock (World.Sync)
            item = World.House.FirstOrDefault(i => SimWorld.Eq(i.Name, name));
        return item != null;
    }

    public bool TryGetItem(int id, out InventoryItem? item)
    {
        lock (World.Sync)
            item = World.House.FirstOrDefault(i => i.ID == id);
        return item != null;
    }

    public InventoryItem? GetItem(string name) => TryGetItem(name, out var it) ? it : null;
    public InventoryItem? GetItem(int id) => TryGetItem(id, out var it) ? it : null;
    public int GetQuantity(string name) => World.Quantity(World.House, name, null);
    public int GetQuantity(int id) => World.Quantity(World.House, null, id);
    public bool IsEquipped(string name) => TryGetItem(name, out var it) && it?.Equipped == true;
    public bool IsEquipped(int id) => TryGetItem(id, out var it) && it?.Equipped == true;
    public bool ToBank(InventoryItem item) => false;
    public bool EnsureToBank(string name) => false;
    public bool EnsureToBank(int id) => false;
}

public sealed class InvHelperApi : ApiBase
{
    public InvHelperApi(SimContext ctx) : base(ctx) { }

    public bool Check(string name, int quantity, bool moveToInventory)
    {
        World.NoteItemQuery(name, null, quantity, fromTemp: false);
        if (World.Quantity(World.TempInventory, name) >= quantity)
            return true;
        if (World.Quantity(World.Inventory, name) >= quantity)
            return true;
        if (World.Quantity(World.House, name) >= quantity)
            return true;
        var inBank = World.Bank.FirstOrDefault(i => SimWorld.Eq(i.Name, name));
        if (inBank != null && inBank.Quantity >= quantity)
        {
            if (moveToInventory)
                BankToInventory(inBank.ID);
            return true;
        }
        return false;
    }

    public bool Check(int id, int quantity, bool moveToInventory)
    {
        World.NoteItemQuery(null, id, quantity, fromTemp: false);
        if (World.Quantity(World.TempInventory, null, id) >= quantity)
            return true;
        if (World.Quantity(World.Inventory, null, id) >= quantity)
            return true;
        if (World.Quantity(World.House, null, id) >= quantity)
            return true;
        var inBank = World.Bank.FirstOrDefault(i => i.ID == id);
        if (inBank != null && inBank.Quantity >= quantity)
        {
            if (moveToInventory)
                BankToInventory(inBank.ID);
            return true;
        }
        return false;
    }

    // ScriptInventoryHelper: the lists load the bank first, a single Check does not.
    private bool WithBank(Func<bool> check)
    {
        LoadBank();
        return check();
    }

    public bool HasAll(IEnumerable<string> itemNames, int quantity, bool moveToInventory) =>
        WithBank(() => itemNames.All(n => Check(n, quantity, moveToInventory)));

    public bool HasAny(IEnumerable<string> itemNames, int quantity, bool moveToInventory) =>
        WithBank(() => itemNames.Any(n => Check(n, quantity, moveToInventory)));

    public bool HasAll(IEnumerable<int> itemIds, int quantity, bool moveToInventory) =>
        WithBank(() => itemIds.All(id => Check(id, quantity, moveToInventory)));

    public bool HasAny(IEnumerable<int> itemIds, int quantity, bool moveToInventory) =>
        WithBank(() => itemIds.Any(id => Check(id, quantity, moveToInventory)));
}

public sealed class DropsApi : ApiBase
{
    public DropsApi(SimContext ctx) : base(ctx) { }

    public IEnumerable<ItemBase> CurrentDropInfos
    {
        get { lock (World.Sync) return World.DropStack.ToList(); }
    }

    public IEnumerable<string> CurrentDrops
    {
        get { lock (World.Sync) return World.DropStack.Select(d => d.Name).ToList(); }
    }

    public bool Enabled => World.DropsEnabled;
    public int Interval { get => World.DropInterval; set { lock (World.Sync) World.DropInterval = value; } }
    public bool RejectElse { get => World.RejectElse; set { lock (World.Sync) World.RejectElse = value; } }
    public IEnumerable<string> ToPickup => World.PickupNames.ToList();
    public IEnumerable<int> ToPickupIDs => World.PickupIds.ToList();

    public void Add(string[] names)
    {
        if (names == null) return;
        lock (World.Sync)
        {
            foreach (var n in names.Where(s => !string.IsNullOrWhiteSpace(s)))
                World.PickupNames.Add(n.Trim());
        }
    }

    public void Add(int[] ids)
    {
        if (ids == null) return;
        lock (World.Sync)
        {
            foreach (var id in ids.Where(i => i > 0))
                World.PickupIds.Add(id);
        }
    }

    public void Remove(string[] names)
    {
        if (names == null) return;
        lock (World.Sync)
        {
            foreach (var n in names)
                World.PickupNames.Remove(n);
        }
    }

    public void Remove(int[] ids)
    {
        if (ids == null) return;
        lock (World.Sync)
        {
            foreach (var id in ids)
                World.PickupIds.Remove(id);
        }
    }

    public void Start() => World.StartDrops();
    public void Stop() => World.StopDrops();
    public ValueTask StopAsync() { World.StopDrops(); return ValueTask.CompletedTask; }

    public void Clear()
    {
        lock (World.Sync)
        {
            World.PickupNames.Clear();
            World.PickupIds.Clear();
        }
    }

    public bool Exists(string name) => World.DropStack.Any(d => SimWorld.Eq(d.Name, name));
    public bool Exists(int id) => World.DropStack.Any(d => d.ID == id);

    // ScriptDrop: a single pickup only sends; a list goes one by one and waits up to 10 polls for each answer; PickupAll sends all, then waits.
    public void Pickup(string name) => World.RequestPickup(name, null);
    public void Pickup(int id) => World.RequestPickup(null, id);
    public void Pickup(string[] names)
    {
        foreach (var n in names ?? [])
            AwaitAnswers(World.RequestPickup(n, null));
    }
    public void Pickup(int[] ids)
    {
        foreach (var id in ids ?? [])
            AwaitAnswers(World.RequestPickup(null, id));
    }

    public void PickupAll(bool skipWait)
    {
        var sent = CurrentDropInfos.ToList().Select(d => World.RequestPickup(null, d.ID)).ToArray();
        if (!skipWait)
            AwaitAnswers(sent);
    }

    private void AwaitAnswers(params int[] ids) =>
        Until(() => NotPlaying || !ids.Any(World.PickupPending), Waits.Timeout(10, Waits.DropActionTimeout), Waits.WAIT_SLEEP);

    // Skua.Core ScriptDrop.RejectAll / RejectExcept: with AcceptACDrops on, AC drops are picked up first and never rejected.
    private bool KeepAc => Ctx.GetBotOption("AcceptACDrops", true);

    private void PickupAc()
    {
        if (!KeepAc)
            return;
        foreach (var d in CurrentDropInfos.Where(d => d.Coins).ToList())
            AwaitAnswers(World.RequestPickup(null, d.ID));
    }

    public void RejectAll(bool skipWait)
    {
        PickupAc();
        lock (World.Sync)
        {
            if (KeepAc)
                World.DropStack.RemoveAll(d => !d.Coins);
            else
                World.DropStack.Clear();
        }
    }

    public void RejectExcept(string[] names)
    {
        var keep = new HashSet<string>(names ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        PickupAc();
        foreach (var d in CurrentDropInfos.Where(d => !keep.Contains(d.Name) && !(KeepAc && d.Coins)).ToList())
            World.Reject(d.Name, d.ID);
    }

    public void RejectExcept(int[] ids)
    {
        var keep = new HashSet<int>(ids ?? Array.Empty<int>());
        PickupAc();
        foreach (var d in CurrentDropInfos.Where(d => !keep.Contains(d.ID) && !(KeepAc && d.Coins)).ToList())
            World.Reject(d.Name, d.ID);
    }
}
