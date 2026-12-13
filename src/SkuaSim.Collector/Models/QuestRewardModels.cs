namespace SkuaSim.Collector.Models;

/// <summary>
/// What each turn-in of a quest offered (v8). Rewards reach the client as "dropItem", or straight as "addItems" for an
/// AutoAdd item; both are counted whether or not the player takes them. "getDrop" (the answer to a pickup) is never an
/// offer. Turn-ins are grouped by batch size, chosen item and reward list, because a rate only means something within one
/// of those.
/// </summary>
public sealed class CapturedQuestRewardStats
{
    public const int MaxGroups = 24;
    public const int MaxItems = 200;
    public const int MaxFailures = 20;

    /// <summary>Key <c>b{batch or ?}|c{chosen item or -}|r{reward list hash or ?}</c>.</summary>
    public Dictionary<string, CapturedTurnInGroup> Groups { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Turn-ins that found <see cref="Groups"/> full.</summary>
    public long GroupOverflow { get; set; }

    /// <summary>Refused turn-ins by the server's reason ("ccqr" bSuccess 0, msg).</summary>
    public Dictionary<string, long> Failures { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Items received right after a turn-in while the quest's reward list was not known (item ID → count).</summary>
    public Dictionary<int, long> ItemsWithoutList { get; set; } = new();

    public static string GroupKey(int batch, int chosenItem, string rewardListHash) =>
        FormattableString.Invariant(
            $"b{(batch > 0 ? batch : "?")}|c{(chosenItem > 0 ? chosenItem : "-")}|r{(rewardListHash.Length > 0 ? rewardListHash : "?")}");

    public CapturedTurnInGroup? Group(int batch, int chosenItem, string rewardListHash)
    {
        var key = GroupKey(batch, chosenItem, rewardListHash);
        if (Groups.TryGetValue(key, out var group))
            return group;
        if (Groups.Count >= MaxGroups)
        {
            GroupOverflow++;
            return null;
        }
        return Groups[key] = new CapturedTurnInGroup { Batch = batch, ChosenItemID = chosenItem, RewardList = rewardListHash };
    }

    public void Merge(CapturedQuestRewardStats? o)
    {
        if (o == null)
            return;
        Normalize();
        foreach (var (key, src) in o.Groups ?? new())
        {
            if (src == null)
                continue;
            if (!Groups.TryGetValue(key, out var dst))
            {
                if (Groups.Count >= MaxGroups)
                {
                    GroupOverflow += src.TurnIns;
                    continue;
                }
                Groups[key] = dst = new CapturedTurnInGroup { Batch = src.Batch, ChosenItemID = src.ChosenItemID, RewardList = src.RewardList };
            }
            dst.Merge(src);
        }
        GroupOverflow += o.GroupOverflow;
        BoundedCounts.Merge(Failures, o.Failures, MaxFailures);
        BoundedCounts.Merge(ItemsWithoutList, o.ItemsWithoutList, MaxItems);
    }

    public void Normalize()
    {
        Groups ??= new(StringComparer.Ordinal);
        Failures ??= new(StringComparer.Ordinal);
        ItemsWithoutList ??= new();
        foreach (var g in Groups.Values)
            g?.Normalize();
    }
}

/// <summary>Turn-ins of one quest with the same batch size, chosen item and reward list.</summary>
public sealed class CapturedTurnInGroup
{
    public const int MaxDistinctBin = 60;
    public const int MaxArrivalKeys = 40;

    /// <summary>How many times one request turned the quest in; 0 = unknown, or gold/XP that are no whole multiple of the quest's own.</summary>
    public int Batch { get; set; }

    /// <summary>Reward item the player chose in the request (0 = none).</summary>
    public int ChosenItemID { get; set; }

    /// <summary>Stable hash of the quest's reward list (item, quantity, type, rate); empty = list unknown.</summary>
    public string RewardList { get; set; } = string.Empty;

    /// <summary>Successful turn-ins ("ccqr" bSuccess 1), a batch counted once.</summary>
    public long TurnIns { get; set; }

    /// <summary>
    /// Turn-ins watched alone: no other turn-in of the quest open, no contested reward and no refused-item warning. Only
    /// these feed <see cref="DistinctItems"/>. The first two conditions do not depend on what came; the warning does, so
    /// compare with <see cref="Blocked"/> before trusting the histogram.
    /// </summary>
    public long Isolated { get; set; }

    /// <summary>Different items offered by one isolated turn-in → number of turn-ins; 0 = a turn-in without items.</summary>
    public Dictionary<int, long> DistinctItems { get; set; } = new();

    /// <summary>The same count for turn-ins watched alone but with a refused-item warning (at least one item may be missing).</summary>
    public Dictionary<int, long> DistinctItemsWithWarnings { get; set; } = new();

    /// <summary>Turn-ins with another turn-in of the same quest open: the totals are exact, the per-turn-in split is not.</summary>
    public long Overlapping { get; set; }

    /// <summary>
    /// Turn-ins followed by "Already have a full stack" / "Item already in your Bank" with no pickup request in between:
    /// at least one item was refused by the server without being named. The rate of an AutoAdd item is then a lower bound.
    /// </summary>
    public long Blocked { get; set; }

    /// <summary>The same warnings with a pickup request in between: they may belong to the pickup.</summary>
    public long BlockedUnclear { get; set; }

    /// <summary>Turn-ins whose requested batch was not the gold/XP multiple the server paid (which is the one in <see cref="Batch"/>).</summary>
    public long BatchMismatch { get; set; }

    public Dictionary<int, CapturedOfferedItem> Items { get; set; } = new();
    public long ItemOverflow { get; set; }

    /// <summary>Arrival of the items relative to the "ccqr": <c>{dropItem|addItems}:{before|after}:{ms bucket}</c>.</summary>
    public Dictionary<string, long> Arrival { get; set; } = new(StringComparer.Ordinal);

    public CapturedOfferedItem? Item(int id, string? name)
    {
        if (!Items.TryGetValue(id, out var item))
        {
            if (Items.Count >= CapturedQuestRewardStats.MaxItems)
            {
                ItemOverflow++;
                return null;
            }
            Items[id] = item = new CapturedOfferedItem { ItemID = id };
        }
        if (!string.IsNullOrWhiteSpace(name))
            item.Name = name;
        return item;
    }

    public void Merge(CapturedTurnInGroup o)
    {
        Normalize();
        TurnIns += o.TurnIns;
        Isolated += o.Isolated;
        Overlapping += o.Overlapping;
        Blocked += o.Blocked;
        BlockedUnclear += o.BlockedUnclear;
        BatchMismatch += o.BatchMismatch;
        ItemOverflow += o.ItemOverflow;
        BoundedCounts.Merge(DistinctItems, o.DistinctItems, MaxDistinctBin + 1);
        BoundedCounts.Merge(DistinctItemsWithWarnings, o.DistinctItemsWithWarnings, MaxDistinctBin + 1);
        BoundedCounts.Merge(Arrival, o.Arrival, MaxArrivalKeys);
        foreach (var (id, src) in o.Items ?? new())
            if (src != null)
                Item(id, src.Name)?.Merge(src);
    }

    public void Normalize()
    {
        DistinctItems ??= new();
        DistinctItemsWithWarnings ??= new();
        Items ??= new();
        Arrival ??= new(StringComparer.Ordinal);
        foreach (var i in Items.Values)
            i?.Normalize();
    }
}

/// <summary>One reward item of a <see cref="CapturedTurnInGroup"/>.</summary>
public sealed class CapturedOfferedItem
{
    public const int MaxQuantities = 40;

    public int ItemID { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Turn-ins that offered the item (contested ones left out). Among overlapping turn-ins of one quest an item is given to the
    /// oldest one that has not offered it yet, so the total stays right.
    /// </summary>
    public long TurnIns { get; set; }

    /// <summary>Packet entries that offered it (more than <see cref="TurnIns"/> when a batch announces it several times).</summary>
    public long Offers { get; set; }

    /// <summary>Units offered, and units in one entry ("dQty", else "iQty") → entries.</summary>
    public long Quantity { get; set; }
    public Dictionary<int, long> Quantities { get; set; } = new();

    /// <summary>Entries by packet.</summary>
    public long ByDropItem { get; set; }
    public long ByAddItems { get; set; }

    /// <summary>
    /// Turn-ins during which something else could also have given this item (another open quest that rewards it, or a kill
    /// of a monster that drops it), whether or not it came. They are not in <see cref="TurnIns"/> and are taken out of the
    /// denominator of this item's rate: see <see cref="Rate"/>.
    /// </summary>
    public long ContestedTurnIns { get; set; }
    public long ContestedOffers { get; set; }

    /// <summary>Share of the turn-ins that offered this item, or null when every turn-in was contested.</summary>
    public double? Rate(CapturedTurnInGroup group)
    {
        var eligible = group.TurnIns - ContestedTurnIns;
        return eligible > 0 ? (double)TurnIns / eligible : null;
    }

    public void Merge(CapturedOfferedItem o)
    {
        Normalize();
        TurnIns += o.TurnIns;
        Offers += o.Offers;
        Quantity += o.Quantity;
        ByDropItem += o.ByDropItem;
        ByAddItems += o.ByAddItems;
        ContestedTurnIns += o.ContestedTurnIns;
        ContestedOffers += o.ContestedOffers;
        BoundedCounts.Merge(Quantities, o.Quantities, MaxQuantities);
    }

    public void Normalize() => Quantities ??= new();
}
