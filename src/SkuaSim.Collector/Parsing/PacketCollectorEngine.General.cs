using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// General packets: hair shops, NPC friendships, mail attachments, worn items and map signals. The keys come from samples
/// (loadHairShop, wearItem, unwearItem), from the client's own code (Game4000r9.swf: initUserData(s), mailList/mailNew in
/// MailHub, gsupdate, gtc, dungeonMTC) or from a script (friendshipStats: CoreDailies.cs). Whoever a packet is about is
/// never kept.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private static readonly string[] WornItemKeys = { "ItemID", "sType", "sES", "sFile", "sLink", "sMeta" };

    /// <summary>Equipment slots of an avatar (client: eqp[slot]). The house slots ("ho", "hi") are left out.</summary>
    private static readonly string[] WornSlots = { "Weapon", "ar", "co", "he", "ba", "pe", "am", "mi" };

    private static readonly HashSet<string> MailAttachmentTypes = new(StringComparer.Ordinal) { "item", "gold", "ac", "xp", "rep", "cp" };

    private static readonly Regex CellTarget = new(@"^[\w \-]{1,40}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private const int MaxSignalsPerMap = 60;

    private void HandleGeneralPacketLocked(string cmd, JObject dataObj)
    {
        switch (cmd)
        {
            case "loadHairShop":
                RecordHairShop(dataObj);
                break;
            case "friendshipStats":
                foreach (var npc in (dataObj["friendships"] as JArray ?? new JArray()).OfType<JObject>())
                    if (npc["strName"]?.ToString().Trim() is { Length: > 0 } name)
                        _delta.General.NpcFriends[name] = new CapturedNpcFriend
                        {
                            Name = name,
                            Location = npc["strLocation"]?.ToString().Trim() ?? string.Empty,
                            LastSeenUtc = PacketTimeUtc
                        };
                break;
            case "mailList":
            case "mailNew":
                RecordMailAttachments(dataObj);
                break;
            case "wearItem":
            case "unwearItem":
                CatalogWornItem(dataObj, null);
                break;
            case "initUserData":
                CatalogWornItems(dataObj["data"]);
                break;
            case "initUserDatas":
                foreach (var entry in (dataObj["a"] as JArray ?? new JArray()).OfType<JObject>())
                    CatalogWornItems(entry["data"]);
                break;
        }
    }

    private void RecordHairShop(JObject dataObj)
    {
        var id = ParseInt(dataObj["HairShopID"]);
        if (id <= 0 || dataObj["hair"] is not JArray hairs)
            return;
        if (!_delta.General.HairShops.TryGetValue(id, out var shop))
            _delta.General.HairShops[id] = shop = new CapturedHairShop { ID = id };
        foreach (var hair in hairs.OfType<JObject>())
        {
            var hairId = ParseInt(hair["HairID"]);
            if (hairId > 0)
                shop.Hairs[hairId] = new CapturedHair
                {
                    ID = hairId,
                    Name = hair["sName"]?.ToString() ?? string.Empty,
                    FileName = hair["sFile"]?.ToString() ?? string.Empty,
                    Gender = hair["sGen"]?.ToString() ?? string.Empty
                };
        }
        if (!string.IsNullOrEmpty(_currentMapName) && _currentMapName != "house")
            shop.Maps.Add(_currentMapName);
        shop.LastSeenUtc = PacketTimeUtc;
    }

    /// <summary>The attachments of letters only: the client joins "att[].iid" with the packet's "items" map.</summary>
    private void RecordMailAttachments(JObject dataObj)
    {
        foreach (var prop in (dataObj["items"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
            if (prop.Value is JObject definition)
                CatalogItemDefinition(definition, prop.Name);

        var mails = (dataObj["mails"] as JArray ?? new JArray()).OfType<JObject>();
        if (dataObj["mail"] is JObject single)
            mails = mails.Append(single);
        foreach (var attachment in mails.SelectMany(m => (m["att"] as JArray ?? new JArray()).OfType<JObject>()))
        {
            var type = attachment["t"]?.ToString() ?? string.Empty;
            if (!MailAttachmentTypes.Contains(type))
                continue;
            var itemId = ParseInt(attachment["iid"]);
            var quantity = ParseInt(attachment["q"], 1);
            _delta.General.MailAttachments.TryAdd($"{type}:{itemId}:{quantity}",
                new CapturedMailAttachment { Type = type, ItemID = itemId, Quantity = quantity, FirstSeenUtc = PacketTimeUtc });
        }
    }

    private void CatalogWornItems(JToken? avatar)
    {
        if (avatar is not JObject || avatar["eqp"] is not JObject equipment)
            return;
        foreach (var slot in WornSlots)
            if (equipment[slot] is JObject item)
                CatalogWornItem(item, slot);
    }

    private void CatalogWornItem(JObject worn, string? slot)
    {
        var item = new JObject();
        foreach (var key in WornItemKeys)
            if (worn[key] is JValue { Type: not JTokenType.Null } value)
                item[key] = value.DeepClone();
        if (slot != null)
            item["sES"] = slot;
        UpsertItemFromJson(item, null);
    }

    /// <summary>An item definition without the fields that belong to its owner.</summary>
    private void CatalogItemDefinition(JObject definition, string? id)
    {
        var copy = new JObject();
        foreach (var key in OwnedItemCatalogKeys)
            if (definition[key] is JValue { Type: not JTokenType.Null } value)
                copy[key] = value.DeepClone();
        UpsertItemFromJson(copy, id);
    }

    /// <summary>String packets the client hands to the map: gsupdate (a kill count), gtc and dungeonMTC (a cell to move to).</summary>
    private void HandleMapSignalLocked(JArray strParts)
    {
        var cmd = strParts[0]!.ToString();
        if (cmd is not ("gsupdate" or "gtc" or "dungeonMTC") || string.IsNullOrEmpty(_currentMapName) || _currentMapName == "house")
            return;
        string Argument(int i) => strParts.Count > i + 2 ? strParts[i + 2]!.ToString() : string.Empty;

        var signal = cmd;
        int? number = null;
        if (cmd == "gsupdate")
            number = int.TryParse(Argument(0), out var n) ? n : null;
        else
        {
            var target = cmd == "gtc" ? new[] { Argument(0), Argument(1) } : Argument(1).Split(',');
            if (target.All(t => t.Length == 0 || CellTarget.IsMatch(t)))
                signal = $"{cmd}:{string.Join(",", target.Where(t => t.Length > 0))}";
        }

        if (!_delta.General.MapSignals.TryGetValue(_currentMapName, out var signals))
            _delta.General.MapSignals[_currentMapName] = signals = new Dictionary<string, CapturedMapSignal>(StringComparer.Ordinal);
        if (!signals.TryGetValue(signal, out var seen))
        {
            if (signals.Count >= MaxSignalsPerMap)
                return;
            signals[signal] = seen = new CapturedMapSignal();
        }
        seen.Count++;
        if (number is { } value)
        {
            seen.Min = Math.Min(seen.Min ?? value, value);
            seen.Max = Math.Max(seen.Max ?? value, value);
        }
    }

    /// <summary>Names of the players a packet is about, remembered (RAM only) before anything is sampled, to mask them.</summary>
    private void NotePlayersOfPacketLocked(string cmd, JObject dataObj)
    {
        switch (cmd)
        {
            case "moveToArea":
                foreach (var player in (dataObj["uoBranch"] as JArray ?? new JArray()).OfType<JObject>())
                    NotePlayerNameLocked((player["strUsername"] ?? player["uoName"])?.ToString());
                break;
            case "initUserData":
                NotePlayerNameLocked((dataObj["data"] as JObject)?["strUsername"]?.ToString());
                break;
            case "initUserDatas":
                foreach (var entry in (dataObj["a"] as JArray ?? new JArray()).OfType<JObject>())
                    NotePlayerNameLocked((entry["data"] as JObject)?["strUsername"]?.ToString());
                break;
        }
    }

    private void NotePlayersOfStringPacketLocked(JArray strParts)
    {
        if (strParts[0]!.ToString() != "exitArea")
            return;
        foreach (var part in strParts.Skip(2).Where(p => p.Type == JTokenType.String && !long.TryParse(p.ToString(), out _)))
            NotePlayerNameLocked(part.ToString());
    }
}
