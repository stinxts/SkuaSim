using System.Globalization;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Parsers of the item, crafting and shop answers kept in <see cref="GameDatabase.Economy"/>. Every key read here was seen in
/// a real sample. Called under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>
    /// An item that no kill, turn-in or map item explains: counted with its context instead of being thrown away, and never
    /// used for a rate.
    /// </summary>
    private void RecordUnattributedLocked(int itemId, string name, int quantity, string packet, string? reason = null)
    {
        if (itemId <= 0 || _delta.Economy.GetOrAdd(_delta.Economy.Unattributed, itemId) is not { } item)
            return;
        if (!string.IsNullOrWhiteSpace(name))
            item.Name = name;
        item.Count++;
        item.Quantity += Math.Max(1, quantity);
        var now = PacketTimeUtc;
        var sinceKill = _lastCreditedKill == null ? "no_kill" : (now - _lastCreditedKill.At).TotalSeconds switch
        {
            <= 5 => "0-5s",
            <= 30 => "5-30s",
            _ => "30s+"
        };
        var command = reason ?? ((now - _lastClientCommandUtc).TotalSeconds <= PrecedingCommandWindowSeconds && IsCommandWord(_lastClientCommand)
            ? _lastClientCommand
            : "none");
        BoundedCounts.Add(item.Contexts, $"{packet}|{sinceKill}|{command}", 1, CapturedUnattributedItem.MaxContexts);
        if (!string.IsNullOrEmpty(_currentMapName))
            BoundedCounts.Add(item.Maps, _currentMapName, 1, CapturedUnattributedItem.MaxMaps);
    }

    /// <summary>Parses the item and crafting answers; false when <paramref name="cmd"/> is not one of them.</summary>
    private bool HandleEconomyPacketLocked(string cmd, JObject data)
    {
        switch (cmd)
        {
            case "acceptQuest":
                if (ParseInt(data["QuestID"]) is > 0 and var accepted && ParseInt(data["bSuccess"]) == 1)
                {
                    var quest = GetOrCreateQuest(accepted);
                    quest.Accepts++;
                    quest.LastSeenUtc = PacketTimeUtc;
                }
                return true;
            case "getDrop":
                // The answer to a pickup, never an offer: the drop was already announced by "dropItem".
                RecordResultLocked(_delta.Economy.Pickups, ParseInt(data["ItemID"]), ParseInt(data["bSuccess"]) == 1, ParseInt(data["iQty"]), null);
                return true;
            case "buyItem":
                RecordResultLocked(_delta.Economy.Purchases, ParseInt(data["ItemID"]), ParseInt(data["bitSuccess"]) == 1, ParseInt(data["iQty"]),
                    data["strMessage"]?.ToString());
                return true;
            case "enhanceItemShop":
                HandleEnhancementLocked(data);
                return true;
            case "Wheel":
                HandleWheelLocked(data);
                return true;
            case "alchDone":
                _delta.Economy.Count(_delta.Economy.AlchemyResults,
                    string.Join("|", new[] { "ok", "stat", "derp", "derpNew", "q" }.Select(k => ShortValue(data[k]))));
                return true;
            case "xpboost":
            case "repboost":
            case "cpboost":
            case "gboost":
                _delta.Economy.Count(_delta.Economy.BoostMessages,
                    $"{cmd}|{ShortValue(data["op"])}|{ShortValue(data["iSecsLeft"])}|{ShortValue(data["bShowShop"])}");
                return true;
            default:
                return false;
        }
    }

    /// <summary>A value as a short key part: at most 24 characters, "-" when absent.</summary>
    private static string ShortValue(JToken? token)
    {
        if (token is not JValue { Value: not null } value)
            return "-";
        var text = Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? "-";
        return text.Length > 24 ? text[..24] : text;
    }

    private void RecordResultLocked(Dictionary<int, CapturedItemResults> map, int itemId, bool success, int quantity, string? message)
    {
        if (itemId <= 0 || _delta.Economy.GetOrAdd(map, itemId) is not { } result)
            return;
        if (success)
        {
            result.Succeeded++;
            result.Quantity += Math.Max(1, quantity);
            return;
        }
        result.Failed++;
        if (!string.IsNullOrWhiteSpace(message))
            BoundedCounts.Add(result.Reasons, AnonymizeServerMessage(message, _selfUsername, _knownPlayerNames), 1, CapturedItemResults.MaxReasons);
    }

    private void HandleEnhancementLocked(JObject data)
    {
        RecordProcDefinitionsLocked(data["procs"]);
        var id = ParseInt(data["EnhID"]);
        if (id <= 0 || ParseInt(data["bSuccess"], 1) != 1 || _delta.Economy.GetOrAdd(_delta.Economy.Enhancements, id) is not { } enh)
            return;
        enh.Name = data["EnhName"]?.ToString() ?? enh.Name;
        enh.PatternID = ParseInt(data["EnhPID"]);
        enh.Level = ParseInt(data["EnhLvl"]);
        enh.Dps = ParseInt(data["EnhDPS"]);
        enh.Range = ParseInt(data["EnhRng"]);
        enh.Rarity = ParseInt(data["EnhRty"]);
        if (data["ProcID"] != null)
            enh.ProcID = ParseInt(data["ProcID"]);
        var items = (data["ItemIDs"] as JArray)?.Count ?? 0;
        if (enh.CostByItemCount.ContainsKey(items) || enh.CostByItemCount.Count < CapturedEnhancementItem.MaxCosts)
            enh.CostByItemCount[items] = ParseInt(data["iCost"]);
        enh.Samples++;
        enh.LastSeenUtc = PacketTimeUtc;
    }

    /// <summary>"procs" { "&lt;ProcID&gt;": { nam, ref, cd, damage, typ, range, desc, tgt, pct } } of "enhanceItemShop" and "loadInventoryBig".</summary>
    private void RecordProcDefinitionsLocked(JToken? procs)
    {
        if (procs is not JObject map)
            return;
        foreach (var prop in map.Properties())
        {
            if (prop.Value is not JObject p || ParseInt(prop.Name) is not (> 0 and var id) ||
                _delta.Economy.GetOrAdd(_delta.Economy.ProcDefinitions, id) is not { } def)
                continue;
            def.Name = p["nam"]?.ToString() ?? def.Name;
            def.Ref = p["ref"]?.ToString() ?? def.Ref;
            def.Type = p["typ"]?.ToString() ?? def.Type;
            def.Target = p["tgt"]?.ToString() ?? def.Target;
            def.Description = p["desc"]?.ToString() ?? def.Description;
            def.Damage = NumberOrNull(p["damage"]) ?? def.Damage;
            def.Range = NumberOrNull(p["range"]) ?? def.Range;
            def.Cooldown = NumberOrNull(p["cd"]) ?? def.Cooldown;
            def.Percent = NumberOrNull(p["pct"]) ?? def.Percent;
            def.LastSeenUtc = PacketTimeUtc;
        }
    }

    private static double? NumberOrNull(JToken? token) =>
        token is JValue { Type: JTokenType.Integer or JTokenType.Float or JTokenType.String } &&
        double.TryParse(Convert.ToString(((JValue)token).Value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : null;

    /// <summary>
    /// "Wheel" { Item?, dropItems { "&lt;ItemID&gt;": {…} }, dropQty? }. charItem1/charItem2 and iQty1/iQty2 are the character's
    /// own records and are not read.
    /// </summary>
    private void HandleWheelLocked(JObject data)
    {
        var wheel = _delta.Economy.Wheel;
        wheel.Spins++;
        if (data["Item"] is JObject prize && UpsertItemFromJson(prize, null) is { } item)
            BoundedCounts.Add(wheel.Prizes, item.ID, 1, CapturedWheel.MaxItems);
        else
            wheel.SpinsWithoutPrize++;
        if (data["dropItems"] is JObject extras)
            foreach (var prop in extras.Properties())
                if (prop.Value is JObject extra && UpsertItemFromJson(extra, prop.Name) is { } given)
                    BoundedCounts.Add(wheel.ExtraItems, given.ID, 1, CapturedWheel.MaxItems);
        BoundedCounts.Add(wheel.ExtraQuantity, ParseInt(data["dropQty"]), 1, CapturedWheel.MaxQuantities);
    }

    /// <summary>
    /// "addGoldExp" typ "q": what a turn-in really paid. It names no quest, so only the bonus in percent of the base is kept
    /// (total = base + bonus): the boosts in force, which the simulator sets by hand today.
    /// </summary>
    private void RecordQuestBonusLocked(JObject data)
    {
        foreach (var (name, total, bonus) in new[] { ("exp", "intExp", "bonusExp"), ("gold", "intGold", "bonusGold"), ("rep", "iRep", "bonusRep"), ("cp", "iCP", "bonusCP") })
        {
            var all = ParseInt(data[total]);
            var extra = ParseInt(data[bonus]);
            if (all - extra > 0 && extra >= 0)
                _delta.Economy.Count(_delta.Economy.QuestBonusPercent, FormattableString.Invariant($"{name}:{Math.Round(100.0 * extra / (all - extra))}"));
        }
    }
}
