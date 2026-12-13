namespace SkuaSim.Collector.Models;

/// <summary>
/// Item and crafting data that hangs from no monster, quest or shop (v8). Game data and counts only; every map is bounded.
/// </summary>
public sealed class CapturedEconomy
{
    public const int MaxItems = 4000;
    public const int MaxSmallKeys = 300;

    /// <summary>Items received that no kill, turn-in or map item explains, with their context (never used for rates).</summary>
    public Dictionary<int, CapturedUnattributedItem> Unattributed { get; set; } = new();

    /// <summary>Enhancements by EnhID ("enhanceItemShop").</summary>
    public Dictionary<int, CapturedEnhancementItem> Enhancements { get; set; } = new();

    /// <summary>Weapon proc definitions by ProcID ("enhanceItemShop" and "loadInventoryBig" procs).</summary>
    public Dictionary<int, CapturedProcDefinition> ProcDefinitions { get; set; } = new();

    /// <summary>Answers to purchases ("buyItem") and to drop pickups ("getDrop") per item.</summary>
    public Dictionary<int, CapturedItemResults> Purchases { get; set; } = new();
    public Dictionary<int, CapturedItemResults> Pickups { get; set; } = new();

    /// <summary>Wheel spins ("Wheel"): the item of the spin and the items given with it.</summary>
    public CapturedWheel Wheel { get; set; } = new();

    /// <summary>Raw "alchDone" results, <c>ok|stat|derp|derpNew|q</c> → count (meaning not mapped yet).</summary>
    public Dictionary<string, long> AlchemyResults { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Raw boost messages, <c>{command}|{op}|{seconds left}|{show shop}</c> → count.</summary>
    public Dictionary<string, long> BoostMessages { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Quest bonus in percent of the base ("addGoldExp" typ "q"), <c>exp:25</c> → count: the boosts in force.</summary>
    public Dictionary<string, long> QuestBonusPercent { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Entries left out because a map was full.</summary>
    public long Overflow { get; set; }

    public bool IsEmpty() =>
        Unattributed.Count == 0 && Enhancements.Count == 0 && ProcDefinitions.Count == 0 && Purchases.Count == 0 && Pickups.Count == 0 &&
        Wheel.Spins == 0 && AlchemyResults.Count == 0 && BoostMessages.Count == 0 && QuestBonusPercent.Count == 0 && Overflow == 0;

    public T? GetOrAdd<T>(Dictionary<int, T> map, int id) where T : class, new()
    {
        if (map.TryGetValue(id, out var value))
            return value;
        if (map.Count >= MaxItems)
        {
            Overflow++;
            return null;
        }
        return map[id] = new T();
    }

    public void Count(Dictionary<string, long> map, string key)
    {
        if (!BoundedCounts.Add(map, key, 1, MaxSmallKeys))
            Overflow++;
    }

    public void Merge(CapturedEconomy? o)
    {
        if (o == null)
            return;
        Normalize();
        o.Normalize();
        foreach (var (id, src) in o.Unattributed)
            GetOrAdd(Unattributed, id)?.Merge(src);
        foreach (var (id, src) in o.Enhancements)
            GetOrAdd(Enhancements, id)?.Merge(src);
        foreach (var (id, src) in o.ProcDefinitions)
            if (!ProcDefinitions.TryGetValue(id, out var dst) ? ProcDefinitions.Count < MaxItems : src.LastSeenUtc >= dst.LastSeenUtc)
                ProcDefinitions[id] = src;
        foreach (var (id, src) in o.Purchases)
            GetOrAdd(Purchases, id)?.Merge(src);
        foreach (var (id, src) in o.Pickups)
            GetOrAdd(Pickups, id)?.Merge(src);
        Wheel.Merge(o.Wheel);
        Overflow += o.Overflow +
                    BoundedCounts.Merge(AlchemyResults, o.AlchemyResults, MaxSmallKeys) +
                    BoundedCounts.Merge(BoostMessages, o.BoostMessages, MaxSmallKeys) +
                    BoundedCounts.Merge(QuestBonusPercent, o.QuestBonusPercent, MaxSmallKeys);
    }

    public void Normalize()
    {
        Unattributed ??= new();
        Enhancements ??= new();
        ProcDefinitions ??= new();
        Purchases ??= new();
        Pickups ??= new();
        (Wheel ??= new()).Normalize();
        AlchemyResults ??= new(StringComparer.Ordinal);
        BoostMessages ??= new(StringComparer.Ordinal);
        QuestBonusPercent ??= new(StringComparer.Ordinal);
    }
}

public sealed class CapturedUnattributedItem
{
    public const int MaxContexts = 24;
    public const int MaxMaps = 12;

    public string Name { get; set; } = string.Empty;
    public long Count { get; set; }
    public long Quantity { get; set; }

    /// <summary>
    /// <c>{packet}|{time since this client's last credited kill}|{client command of the last 3 s}</c> → count, e.g.
    /// <c>addItems|5-30s|buyItem</c>.
    /// </summary>
    public Dictionary<string, long> Contexts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> Maps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public void Merge(CapturedUnattributedItem o)
    {
        if (!string.IsNullOrWhiteSpace(o.Name))
            Name = o.Name;
        Count += o.Count;
        Quantity += o.Quantity;
        BoundedCounts.Merge(Contexts ??= new(StringComparer.Ordinal), o.Contexts, MaxContexts);
        BoundedCounts.Merge(Maps ??= new(StringComparer.OrdinalIgnoreCase), o.Maps, MaxMaps);
    }
}

/// <summary>One enhancement, from "enhanceItemShop" { EnhID, EnhPID, EnhName, EnhLvl, EnhDPS, EnhRng, EnhRty, ProcID, iCost, ItemIDs }.</summary>
public sealed class CapturedEnhancementItem
{
    public const int MaxCosts = 10;

    public string Name { get; set; } = string.Empty;
    public int PatternID { get; set; }
    public int Level { get; set; }
    public int Dps { get; set; }
    public int Range { get; set; }
    public int Rarity { get; set; }
    public int? ProcID { get; set; }

    /// <summary>"iCost" by number of items enhanced at once (whether it is per item is not known yet).</summary>
    public Dictionary<int, int> CostByItemCount { get; set; } = new();
    public long Samples { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.MinValue;

    public void Merge(CapturedEnhancementItem o)
    {
        Samples += o.Samples;
        CostByItemCount ??= new();
        if (o.LastSeenUtc < LastSeenUtc)
            return;
        (Name, PatternID, Level, Dps, Range, Rarity, LastSeenUtc) = (o.Name, o.PatternID, o.Level, o.Dps, o.Range, o.Rarity, o.LastSeenUtc);
        ProcID = o.ProcID ?? ProcID;
        foreach (var (count, cost) in o.CostByItemCount ?? new())
            if (CostByItemCount.ContainsKey(count) || CostByItemCount.Count < MaxCosts)
                CostByItemCount[count] = cost;
    }
}

/// <summary>A weapon proc as the server describes it: { nam, ref, cd, damage, typ, range, desc, tgt, pct }.</summary>
public sealed class CapturedProcDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Ref { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public double? Damage { get; set; }
    public double? Range { get; set; }

    /// <summary>Raw "cd" and "pct" (the trigger chance in percent, judging by its name).</summary>
    public double? Cooldown { get; set; }
    public double? Percent { get; set; }
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public sealed class CapturedItemResults
{
    public const int MaxReasons = 12;

    public long Succeeded { get; set; }
    public long Failed { get; set; }
    public long Quantity { get; set; }
    public Dictionary<string, long> Reasons { get; set; } = new(StringComparer.Ordinal);

    public void Merge(CapturedItemResults o)
    {
        Succeeded += o.Succeeded;
        Failed += o.Failed;
        Quantity += o.Quantity;
        BoundedCounts.Merge(Reasons ??= new(StringComparer.Ordinal), o.Reasons, MaxReasons);
    }
}

public sealed class CapturedWheel
{
    public const int MaxItems = 500;
    public const int MaxQuantities = 40;

    public long Spins { get; set; }

    /// <summary>Spins that carried an "Item" (item ID → spins) and spins that did not.</summary>
    public Dictionary<int, long> Prizes { get; set; } = new();
    public long SpinsWithoutPrize { get; set; }

    /// <summary>"dropItems" of each spin, item ID → spins.</summary>
    public Dictionary<int, long> ExtraItems { get; set; } = new();

    /// <summary>"dropQty" → spins (0 = the key was absent).</summary>
    public Dictionary<int, long> ExtraQuantity { get; set; } = new();

    public void Merge(CapturedWheel? o)
    {
        if (o == null)
            return;
        Spins += o.Spins;
        SpinsWithoutPrize += o.SpinsWithoutPrize;
        BoundedCounts.Merge(Prizes, o.Prizes, MaxItems);
        BoundedCounts.Merge(ExtraItems, o.ExtraItems, MaxItems);
        BoundedCounts.Merge(ExtraQuantity, o.ExtraQuantity, MaxQuantities);
    }

    public void Normalize()
    {
        Prizes ??= new();
        ExtraItems ??= new();
        ExtraQuantity ??= new();
    }
}

/// <summary>
/// Kills left out of the drop rates because a different monster was credited at the same moment, kept with everything
/// needed to use them later: the other monsters and the items received. Any monster of the group may own the items.
/// </summary>
public sealed class CapturedAmbiguousKills
{
    public const int MaxGroups = 32;
    public const int MaxItems = 100;
    public const string OtherPartners = "other";

    public long Kills { get; set; }

    /// <summary>Items that arrived after this monster's kills of the group (item ID → kills); never in the rates.</summary>
    public Dictionary<int, long> Items { get; set; } = new();

    public void Merge(CapturedAmbiguousKills o)
    {
        Kills += o.Kills;
        BoundedCounts.Merge(Items ??= new(), o.Items, MaxItems);
    }

    public static Dictionary<string, CapturedAmbiguousKills>? MergeGroups(
        Dictionary<string, CapturedAmbiguousKills>? target, Dictionary<string, CapturedAmbiguousKills>? source)
    {
        if (source is not { Count: > 0 })
            return target;
        target ??= new(StringComparer.Ordinal);
        foreach (var (key, src) in source)
            if (src != null)
                Group(target, key).Merge(src);
        return target;
    }

    /// <summary>The group of a partner key; once the map is full, new partners go to <see cref="OtherPartners"/>.</summary>
    public static CapturedAmbiguousKills Group(Dictionary<string, CapturedAmbiguousKills> map, string partners)
    {
        if (!map.ContainsKey(partners) && map.Count >= MaxGroups)
            partners = OtherPartners;
        if (!map.TryGetValue(partners, out var group))
            map[partners] = group = new CapturedAmbiguousKills();
        return group;
    }
}
