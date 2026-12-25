using Newtonsoft.Json.Linq;
using Skua.Core.Models.Items;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// One drop reaches the Collector twice: as Skua's ItemDropped event and as the packet it was made from ("dropItem" or "addItems").
/// Skua subscribed to the Flash calls first, so its event is queued just before the packet. The event knows neither the item's quests
/// nor the amount, so it only announces the drop and the packet right behind it counts it; the event counts by itself when that packet
/// does not come.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private const double AnnouncedDropWaitMs = 1500;

    private readonly List<(ItemBase Item, DateTime AtUtc)> _announcedDrops = new();

    // "sReqQuests" of each item as last sent in this session: "addItems" of an item the character already owns is only
    // { CharItemID, bBank, iQty, iQtyNow }, and a flush empties the delta.
    private readonly Dictionary<int, int[]> _sessionItemQuests = new();

    /// <summary>True when Skua's event announced the item of this packet entry; what the event knows is kept, the packet counts it.</summary>
    private bool TakeAnnouncedDropLocked(JObject itemToken, string key)
    {
        var id = ItemIdOf(itemToken, key);
        var index = _announcedDrops.FindIndex(a => a.Item.ID == id);
        if (index < 0)
            return false;
        UpsertItemFromModel(_announcedDrops[index].Item); // again: the delta may have been flushed in between
        _announcedDrops.RemoveAt(index);
        return true;
    }

    /// <summary>
    /// Counts the announced drops the next packet does not hold (<paramref name="packetItems"/>), each at its own time, before that
    /// packet changes anything. A flush only takes the ones whose packet is overdue.
    /// </summary>
    private void SettleAnnouncedDropsLocked(JObject? packetItems = null, bool onlyOld = false)
    {
        if (_announcedDrops.Count == 0)
            return;
        var coming = packetItems?.Properties().Where(p => p.Value is JObject).Select(p => ItemIdOf((JObject)p.Value, p.Name)).ToHashSet();
        var now = PacketTimeUtc;
        foreach (var announced in _announcedDrops.ToList())
        {
            if (coming?.Contains(announced.Item.ID) == true || (onlyOld && (now - announced.AtUtc).TotalMilliseconds < AnnouncedDropWaitMs))
                continue;
            _announcedDrops.Remove(announced);
            AtPacketTime(announced.AtUtc, () => CountAnnouncedDropLocked(announced.Item));
        }
    }

    private void CountAnnouncedDropLocked(ItemBase item)
    {
        var name = item.Name ?? string.Empty;
        UpsertItemFromModel(item);
        CountDropAttribution("drops:event_without_packet");
        _recentDropItemTimes[item.ID] = PacketTimeUtc;
        if (!TryClaimQuestOfferLocked(item.ID, name, 1, fromDrop: true, fromPacket: false))
            AttributeDropToMonster(item.ID, name, item.Temp, Math.Max(1, item.Quantity), packet: "event");
    }

    private static int ItemIdOf(JObject itemToken, string key) =>
        ParseInt(itemToken["ItemID"]) is > 0 and var id ? id : int.TryParse(key, out var fromKey) ? fromKey : 0;
}
