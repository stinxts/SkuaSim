using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// 1.7.1: the stats of owned items (user decision 2026-12-10: the inventory may be read as game data). Owned weapons never
/// appear in item packets after login, so their iRng/iDPS/iLvl/iRty are read from the client object
/// <c>world.myAvatar.items</c> (the object Skua's own <c>Inventory.Items</c> is bound to, read with Flash GetGameObject:
/// read-only, no packet is sent). Only item-level keys reach the item catalog; per-character keys (CharItemID, iQty,
/// bEquip, bBank, EnhID/EnhLvl/EnhPatternID/EnhDPS..., ProcID, purchase dates) are never read into the catalog, and house
/// items are skipped.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>Client object path of the owned items (Skua binds <c>Inventory.Items</c> to it).</summary>
    public const string OwnedItemsObjectPath = "world.myAvatar.items";

    /// <summary>
    /// The keys of an owned item that describe the item itself (the same for every character), copied to the catalog.
    /// Confirmed by Skua's own InventoryItem/ItemBase JSON names: ItemID, sName, sDesc, sType, iStk, bTemp, bCoins, bUpg,
    /// sES, sFile, sLink, sMeta, iLvl. Assumed (seen in addItems/dropItem item objects, not read by Skua): iRng, iDPS, iRty.
    /// </summary>
    public static readonly IReadOnlyList<string> OwnedItemCatalogKeys = new[]
    {
        "ItemID", "sName", "sDesc", "sType", "iStk", "bTemp", "bCoins", "bUpg", "sES", "sFile", "sLink", "sMeta",
        "iRng", "iDPS", "iLvl", "iRty",
        // v8, all seen in the loadInventoryBig / client_myAvatarItems samples
        "iCost", "sIcon", "sElmt", "bStaff", "bPTR", "bQuest", "iQSIndex", "iQSValue"
    };

    /// <summary>How many owned-item reads were recorded this session.</summary>
    public int OwnedItemReads { get; private set; }

    /// <summary>
    /// Parses the JSON string returned by GetGameObject(<see cref="OwnedItemsObjectPath"/>). Null when it is missing,
    /// not a JSON array or holds no item object (e.g. during login, before the client filled the list).
    /// </summary>
    public static JArray? ParseOwnedItems(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var trimmed = raw.TrimStart();
        if (!trimmed.StartsWith('['))
            return null;
        try
        {
            var arr = JArray.Parse(trimmed);
            return arr.OfType<JObject>().Any(o => o["ItemID"] != null) ? arr : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Upserts the item-level stats of the owned items into the item catalog (and the session's item stats, so the weapon
    /// context of new skill buckets gets iRng/iDPS/iLvl/iRty), then offers a trimmed anonymized sample to the schema
    /// sampler. Returns the number of items upserted.
    /// </summary>
    public int RecordOwnedItems(JArray items, int equippedWeaponId)
    {
        if (items == null)
            return 0;

        lock (_sync)
        {
            var upserted = 0;
            foreach (var obj in items.OfType<JObject>())
            {
                if (Diagnostics.PacketSchemaSampler.IsHouseItemObject(obj))
                    continue;
                var copy = new JObject();
                foreach (var key in OwnedItemCatalogKeys)
                {
                    if (obj[key] is { } value && value.Type != JTokenType.Null)
                        copy[key] = value.DeepClone();
                }
                if (UpsertItemFromJson(copy, null) != null)
                    upserted++;
            }
            OwnedItemReads++;
            SchemaSampler.TryCaptureOwnedItems(items, equippedWeaponId, _selfPlayerEntityId, _selfUsername);
            return upserted;
        }
    }
}
