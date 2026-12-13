using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Diagnostics;

/// <summary>
/// Persistent, cross-process-safe diagnostic sampler that accumulates strictly anonymized sample payloads
/// per combat/boss/event packet category into `packet_schemas.json` across sessions (never touching `gamedata.json`).
/// Deduplicates by (MapContext + structural shape) so new maps, Ultra Bosses, and packet variants accumulate cleanly
/// without unbounded file growth. A value is written only when <see cref="ProtocolRegistry"/> lists its field as game data
/// (<see cref="ProtocolRedactor"/>); the samples already in the file go through the same filter at every flush. The
/// <see cref="ProtocolFieldRegister"/> keeps every field of every command as name, type and count.
/// </summary>
public sealed partial class PacketSchemaSampler
{
    public const int MaxSamplesPerCategory = 12;

    /// <summary>Unknown commands only get a few value-free skeleton samples each.</summary>
    public const int MaxSkeletonSamplesPerCommand = 3;

    /// <summary>Commands whose top-level key sets are counted in the census ("keys:&lt;command&gt;:...").</summary>
    public static readonly IReadOnlySet<string> ProtocolCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "moveToArea", "addGoldExp", "dropItem", "addItems", "ccqr", "getQuests", "monsterDrops",
        // Monster respawn/update candidates (exact name to be confirmed by the command census)
        "mtls", "respawnMon",
        // Sell-back gold (CharItemID / iQtyNow are redacted)
        "sellItem",
        // XP table (intLevel, intExpToLevel)
        "levelUp",
        // PvP (Bludrut Brawl): match events and team scores ("unm" is redacted)
        "PVPE", "PVPS",
        // Aura removal, aura snapshot and aura reset (1.7.0, for the aura timeline): aura names, entity refs (anonymized),
        // "unm" redacted; auSnap's "au" strings are kept only when they are numbers or aura names seen in aura packets.
        "aura-", "auSnap", "clearAuras",
        // 1.9: the server answer to a drop pickup (ItemID, bSuccess, iQty; CharItemID / iQtyNow / bBank redacted), to learn
        // whether a refused pickup ("Already have a full stack…", "Item already in your Bank.") names its item
        "getDrop"
    };

    /// <summary>Aura names seen in aura packets this session (RAM only, bounded): the only words auSnap samples keep.</summary>
    private readonly HashSet<string> _knownAuraNames = new(StringComparer.Ordinal);
    private const int MaxKnownAuraNames = 4096;

    /// <summary>
    /// A command without a registry rule whose name suggests personal or social data is only counted, until someone
    /// classifies it. (A registered command follows its rule, e.g. the NPC "friendship" commands.)
    /// </summary>
    private static readonly Regex PersonalCommandRegex = new(
        "inv|bank|house|friend|chat|whisper|message|msg|guild|mail|login|user|party|ignore|char|account|password|report|trade",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Keys removed from moveToArea before sampling: the other players present in the room.</summary>
    private static readonly string[] RoomPlayerKeys = { "uoBranch", "uoBranchs", "players" };

    private readonly object _sync = new();
    private readonly Dictionary<string, List<PacketSchemaSample>> _pendingBuckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _seenShapesByCategory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<string>> _seenKeySetsByCategory = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Map-independent key signature of a payload: sorted top-level keys, plus the keys of nested objects whose keys are
    /// names (not IDs), e.g. "cmd,id,intExp,intGold,typ" or "QuestID,rewardObj{FactionID,iCP,iRep},...". Key names only.
    /// </summary>
    public static string KeySignature(JObject payload)
    {
        var parts = new List<string>();
        foreach (var prop in payload.Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            if (prop.Value is JObject nested && nested.Properties().Any() && nested.Properties().All(p => p.Name.Length > 0 && !char.IsDigit(p.Name[0]) && p.Name != ProtocolRegistry.IndexSegment))
                parts.Add($"{prop.Name}{{{string.Join(",", nested.Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal))}}}");
            else
                parts.Add(prop.Name);
        }
        return string.Join(",", parts);
    }

    /// <summary>
    /// Counts the key signature of a protocol packet in the command census ("keys:addGoldExp:bonusGold,cmd,..."): key
    /// names and counts only, never values. Reveals new fields (e.g. class points) even when samples are full.
    /// </summary>
    public void CountKeySet(string cmd, JObject dataObj)
    {
        if (Enabled && dataObj != null && cmd != "moveToArea" && (ProtocolCommands.Contains(cmd) || KeyCensusExtraCommands.Contains(cmd)))
            CountCommand($"keys:{cmd}:{KeySignature(KeyNamesOnly(cmd, dataObj))}");
    }

    /// <summary>The first two levels of a payload with every key that may be somebody's name written as "&lt;key&gt;".</summary>
    private static JObject KeyNamesOnly(string cmd, JObject dataObj)
    {
        var shown = new JObject();
        foreach (var prop in dataObj.Properties())
        {
            var key = ProtocolRegistry.DisplayKey(PacketDirection.Inbound, cmd, Array.Empty<string>(), prop.Name, prop.Value is JContainer);
            JToken value = JValue.CreateNull();
            if (prop.Value is JObject nested)
            {
                var names = new JObject();
                foreach (var child in nested.Properties())
                    names[ProtocolRegistry.DisplayKey(PacketDirection.Inbound, cmd, new[] { key }, child.Name, child.Value is JContainer)] = JValue.CreateNull();
                value = names;
            }
            shown[key] = value;
        }
        return shown;
    }

    /// <summary>Player update packet: <c>{cmd, unm, o:{...}}</c> (skeleton sample: o carries intHP/intHPMax/intMP/intMPMax).</summary>
    public const string UserUpdateCommand = "uotls";

    /// <summary>1.8.0: category of the own player's <c>uotls</c> samples (full values, <c>unm</c> redacted).</summary>
    public const string OwnUserUpdateCategory = "proto_uotls_self";

    private static bool IsOwnUserUpdate(JObject dataObj, string? selfUsername) =>
        !string.IsNullOrWhiteSpace(selfUsername) &&
        string.Equals(dataObj["unm"]?.ToString()?.Trim(), selfUsername.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 1.8.0: counts the key names of a <c>uotls</c> packet split by own/other player
    /// ("keys:uotls:self:cmd,o{intHP,intMP},unm"), to learn which updates the server sends for the own player. Key names
    /// and counts only.
    /// </summary>
    public void CountUserUpdateKeySet(JObject dataObj, string? selfUsername)
    {
        if (Enabled && dataObj != null)
            CountCommand($"keys:{UserUpdateCommand}:{(IsOwnUserUpdate(dataObj, selfUsername) ? "self" : "other")}:{KeySignature(KeyNamesOnly(UserUpdateCommand, dataObj))}");
    }

    /// <summary>Non-sampled commands whose key names are counted too (class points / selling / factions).</summary>
    private static readonly HashSet<string> KeyCensusExtraCommands = new(StringComparer.Ordinal)
    {
        "updateClass", "addFaction", "stu"
    };
    private readonly Dictionary<string, long> _pendingCommandCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _commandsSeenThisSession = new(StringComparer.Ordinal);
    private long _countsSinceFlush;
    private int _sessionSamplesCaptured;
    private bool _dirty;

    public bool Enabled { get; set; }

    /// <summary>Names of other players seen in rooms (RAM only): masked wherever they appear in a sampled text.</summary>
    public IReadOnlyCollection<string>? KnownPlayers { get; set; }

    public int TotalSamplesCaptured
    {
        get
        {
            lock (_sync)
                return _sessionSamplesCaptured;
        }
    }

    public bool HasPendingFlush
    {
        get
        {
            lock (_sync)
                return _dirty;
        }
    }

    public void TryCapture(
        string category,
        string cmd,
        JObject dataObj,
        int selfEntityId,
        string? selfUsername,
        string? mapContext = null)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(category) || dataObj == null)
            return;
        NoteAuraNames(dataObj);
        CaptureCore(category, cmd, dataObj, selfEntityId, selfUsername, mapContext, MaxSamplesFor(category));
    }

    private static readonly HashSet<string> AuraCommands = new(StringComparer.Ordinal) { "aura-", "auSnap", "clearAuras" };

    /// <summary>String keys of aura packets whose values are game data (aura fields, entity refs checked separately).</summary>
    private static readonly HashSet<string> AuraStringKeys = new(StringComparer.Ordinal)
    {
        "cmd", "nam", "t", "typ", "icon", "sta", "casterType", "tInf", "cInf"
    };

    private static readonly Regex EntityRefPartRegex = new(@"^[pm]:\d+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Remembers the aura names (<c>auras[].nam</c>, <c>aura.nam</c>, also inside <c>a[]</c>) of a packet.</summary>
    private void NoteAuraNames(JObject dataObj)
    {
        IEnumerable<JObject> Holders()
        {
            yield return dataObj;
            if (dataObj["a"] is JArray actions)
                foreach (var act in actions.OfType<JObject>())
                    yield return act;
        }

        lock (_sync)
        {
            foreach (var holder in Holders())
            {
                var auras = holder["auras"] as JArray ?? (holder["aura"] is JObject single ? new JArray(single) : null);
                if (auras == null)
                    continue;
                foreach (var aura in auras.OfType<JObject>())
                {
                    var name = aura["nam"]?.Type == JTokenType.String ? aura["nam"]!.ToString() : null;
                    if (!string.IsNullOrWhiteSpace(name) && _knownAuraNames.Count < MaxKnownAuraNames)
                        _knownAuraNames.Add(name);
                }
            }
        }
    }

    /// <summary>
    /// Copy of an aura-/auSnap/clearAuras payload whose strings are kept only when provably not personal: the command,
    /// aura fields (<see cref="AuraStringKeys"/>), entity refs made of "p:&lt;number&gt;"/"m:&lt;number&gt;" parts, and in
    /// auSnap's <c>au</c> lists numbers or aura names already seen in aura packets. Anything else becomes "&lt;str&gt;".
    /// Player refs are anonymized afterwards by the normal sanitizer.
    /// </summary>
    internal static JObject MaskAuraPayload(JObject dataObj, IReadOnlySet<string> knownAuraNames)
    {
        JToken Mask(JToken token, string? key, bool insideAu)
        {
            switch (token.Type)
            {
                case JTokenType.Object:
                {
                    var dst = new JObject();
                    foreach (var prop in ((JObject)token).Properties())
                        dst[prop.Name] = Mask(prop.Value, prop.Name, insideAu || prop.Name == "au");
                    return dst;
                }
                case JTokenType.Array:
                    return new JArray(((JArray)token).Select(t => Mask(t, key, insideAu)));
                case JTokenType.String:
                {
                    var s = token.Value<string>() ?? string.Empty;
                    if (s.Length == 0)
                        return token;
                    if (insideAu)
                    {
                        var keep = double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ||
                                   knownAuraNames.Contains(s);
                        return keep ? token : new JValue("<str>");
                    }
                    if (key is "tInf" or "cInf")
                        return s.Split(',').All(part => EntityRefPartRegex.IsMatch(part.Trim())) ? token : new JValue("<ref>");
                    return key != null && AuraStringKeys.Contains(key) ? token : new JValue("<str>");
                }
                default:
                    return token.DeepClone();
            }
        }

        return (JObject)Mask(dataObj, null, insideAu: false);
    }

    /// <summary>
    /// Counts one server command by name only (no payload). Persisted as <see cref="PacketSchemaDocument.CommandCounts"/>
    /// so unhandled packets (e.g. the monster respawn packet) can be discovered without recording their content.
    /// </summary>
    public void CountCommand(string commandName)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(commandName))
            return;

        lock (_sync)
        {
            _pendingCommandCounts[commandName] = _pendingCommandCounts.GetValueOrDefault(commandName) + 1;
            // Mark dirty on a new command name or periodically, not on every packet, to avoid rewriting the file constantly.
            if (_commandsSeenThisSession.Add(commandName) || ++_countsSinceFlush >= 500)
                _dirty = true;
        }
    }

    /// <summary>The login inventory packet (1.7.0: sampled trimmed, see <see cref="TrimInventoryPayload"/>).</summary>
    public const string InventoryCommand = "loadInventoryBig";
    public const int MaxInventorySamples = 3;
    public const int InventoryItemsPerList = 3;

    /// <summary>
    /// Copy of the inventory packet with every list cut to its first <see cref="InventoryItemsPerList"/> entries (how
    /// many the character has is not kept) and any house list ("hitems", or a key containing "house") omitted. The normal
    /// sanitizer then redacts CharItemID, quantities and names as in every sample.
    /// </summary>
    public static JObject TrimInventoryPayload(JObject dataObj)
    {
        var dst = new JObject();
        foreach (var prop in dataObj.Properties())
        {
            if (prop.Name.Equals("hitems", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.Contains("house", StringComparison.OrdinalIgnoreCase))
            {
                dst[prop.Name] = "<OMITTED house items>";
                continue;
            }
            if (prop.Value is JArray list)
            {
                dst[prop.Name] = new JArray(list.Take(InventoryItemsPerList).Select(RedactOwnedItemState));
            }
            else
                dst[prop.Name] = prop.Value.DeepClone();
        }
        return dst;
    }

    /// <summary>
    /// Copy of an owned item with its per-character amounts redacted: every key containing "Qty" (iQty is the owned
    /// stack in the inventory, unlike a drop's iQty) and the purchase date. CharItemID and bBank are redacted later by
    /// the normal sanitizer (<see cref="RedactedKeys"/>).
    /// </summary>
    public static JToken RedactOwnedItemState(JToken item)
    {
        if (item is not JObject obj)
            return item.DeepClone();
        var dst = new JObject();
        foreach (var prop in obj.Properties())
        {
            dst[prop.Name] = prop.Name.Contains("Qty", StringComparison.OrdinalIgnoreCase) ||
                             prop.Name.Equals("dPurchase", StringComparison.OrdinalIgnoreCase)
                ? "<REDACTED>"
                : prop.Value.DeepClone();
        }
        return dst;
    }

    /// <summary>Category of the owned-items sample (client object, not a packet).</summary>
    public const string OwnedItemsCategory = "client_myAvatarItems";
    public const int MaxOwnedItemsSamples = 3;

    /// <summary>
    /// 1.7.1: samples the client's owned items (<c>world.myAvatar.items</c>, read like Skua's Inventory.Items) so the
    /// next session confirms its keys: the first <see cref="InventoryItemsPerList"/> non-house items plus the equipped
    /// weapon, per-character amounts and CharItemID redacted. One sample per equipped
    /// weapon type (kept as the sample's map context), at most <see cref="MaxOwnedItemsSamples"/>.
    /// </summary>
    public void TryCaptureOwnedItems(JArray items, int equippedWeaponId, int selfEntityId, string? selfUsername)
    {
        if (!Enabled || items == null)
            return;

        var owned = items.OfType<JObject>().Where(o => !IsHouseItemObject(o)).ToList();
        var picked = owned.Take(InventoryItemsPerList).ToList();
        var weapon = equippedWeaponId > 0
            ? owned.FirstOrDefault(o => int.TryParse(o["ItemID"]?.ToString(), out var id) && id == equippedWeaponId)
            : null;
        if (weapon != null && !picked.Contains(weapon))
            picked.Add(weapon);

        var payload = new JObject
        {
            ["source"] = "world.myAvatar.items",
            ["items"] = new JArray(picked.Select(RedactOwnedItemState)),
            ["equippedWeaponIndex"] = weapon == null ? -1 : picked.IndexOf(weapon)
        };
        var context = "equipped:" + (weapon?["sType"]?.ToString() ?? "none");
        CaptureCore(OwnedItemsCategory, "world.myAvatar.items", payload, selfEntityId, selfUsername, context,
            MaxOwnedItemsSamples);
    }

    /// <summary>True when a client item object is a house item (never sampled or read).</summary>
    public static bool IsHouseItemObject(JObject item)
    {
        var h = item["bHouse"];
        if (h == null || h.Type == JTokenType.Null)
            return false;
        return h.Type == JTokenType.Boolean ? (bool)h : h.ToString() is "1" or "true" or "True";
    }

    /// <summary>
    /// Samples a JSON server packet. A registered command is sampled with the values its rules allow; a count-only one is
    /// never looked at; one without a rule gets a few samples of types and sizes, unless its name sounds personal.
    /// </summary>
    public void TryCaptureProtocol(string cmd, JObject dataObj, int selfEntityId, string? selfUsername, string? mapContext)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(cmd) || dataObj == null)
            return;
        var rule = ProtocolRegistry.FindCommand(PacketDirection.Inbound, cmd);
        if (rule is { CountOnly: true } || (rule == null && PersonalCommandRegex.IsMatch(cmd)))
            return;

        NoteAuraNames(dataObj);
        if (cmd == "ct")
            return; // sampled by combat situation (ct_* categories)

        var category = (rule == null ? "skeleton_" : "proto_") + ProtocolNames.Safe(cmd);
        var payload = dataObj;
        var max = MaxSamplesFor(category);
        if (cmd == InventoryCommand)
        {
            // User decision 2026-12-10: the inventory may be read (item stats of owned weapons). Sampled trimmed (first
            // items of each list); house items are never sampled.
            payload = TrimInventoryPayload(dataObj);
            max = MaxInventorySamples;
        }
        else if (cmd == UserUpdateCommand && IsOwnUserUpdate(dataObj, selfUsername))
            category = OwnUserUpdateCategory; // 1.8.0: the own mana arrives here
        else if (AuraCommands.Contains(cmd))
        {
            lock (_sync)
                payload = MaskAuraPayload(dataObj, _knownAuraNames);
        }
        else if (cmd == "moveToArea")
        {
            // Never sample the player's own house (layout + owner-specific area name).
            if (IsHousePayload(dataObj, mapContext))
                return;
            payload = (JObject)dataObj.DeepClone();
            foreach (var key in RoomPlayerKeys)
            {
                if (payload[key] is JArray players)
                    payload[key] = $"<OMITTED {players.Count} room player(s)>";
                else if (payload[key] != null)
                    payload[key] = "<OMITTED room players>";
            }
        }
        CaptureCore(category, cmd, payload, selfEntityId, selfUsername, rule == null ? null : mapContext, max);
    }

    /// <summary>
    /// Samples a string (str) server packet, e.g. ["respawnMon", "-1", "3"], as <c>{ "cmd": ..., "arg0": ... }</c> (arg0 = first
    /// argument after the room), under the rules of "str:&lt;command&gt;".
    /// </summary>
    public void TryCaptureStringPacket(JArray parts, int selfEntityId, string? selfUsername, string? mapContext)
    {
        if (!Enabled || parts == null || parts.Count == 0 || parts[0]?.Type != JTokenType.String)
            return;
        var cmd = ProtocolNames.Safe(parts[0]!.ToString());
        var rule = ProtocolRegistry.FindCommand(PacketDirection.Inbound, "str:" + cmd);
        if (rule is { CountOnly: true } || (rule == null && PersonalCommandRegex.IsMatch(cmd)))
            return;
        CaptureCore((rule == null ? "skeleton_str_" : "proto_str_") + cmd, cmd, ArgumentObject(cmd, parts.Skip(2)), selfEntityId, selfUsername,
            mapContext, MaxSamplesPerCategory);
    }

    /// <summary>"{"cmd": name, "arg0": ..., "arg1": ...}": a string or sent packet in the form the registry's paths use.</summary>
    public static JObject ArgumentObject(string command, IEnumerable<JToken> arguments)
    {
        var obj = new JObject { ["cmd"] = command };
        var i = 0;
        foreach (var argument in arguments)
            obj["arg" + i++] = argument.DeepClone();
        return obj;
    }

    internal static bool IsHousePayload(JObject payload, string? mapContext) =>
        string.Equals((mapContext ?? string.Empty).Trim(), "house", StringComparison.OrdinalIgnoreCase) ||
        payload["houseData"] != null ||
        string.Equals(payload["strMapName"]?.ToString(), "house", StringComparison.OrdinalIgnoreCase);

    private void CaptureCore(
        string category,
        string cmd,
        JObject dataObj,
        int selfEntityId,
        string? selfUsername,
        string? mapContext,
        int maxSamples)
    {
        lock (_sync)
        {
            if (!_seenShapesByCategory.TryGetValue(category, out var seenShapes))
            {
                seenShapes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                _seenShapesByCategory[category] = seenShapes;
            }

            if (!_seenKeySetsByCategory.TryGetValue(category, out var seenKeySets))
            {
                seenKeySets = new HashSet<string>(StringComparer.Ordinal);
                _seenKeySetsByCategory[category] = seenKeySets;
            }

            // Full categories still accept a sample with a never-seen key set (e.g. a new reward key), up to 2x the cap,
            // so a new protocol field is never hidden behind per-map samples.
            var newKeySet = !seenKeySets.Contains(KeySignature(dataObj));
            if (seenShapes.Count >= maxSamples && (!newKeySet || seenShapes.Count >= maxSamples * 2))
                return;

            var sanitized = Sanitize(category, cmd, dataObj, new RedactionNames(selfEntityId, selfUsername, KnownPlayers));
            var normalizedMap = (mapContext ?? string.Empty).Trim().ToLowerInvariant();
            var shapeKey = ComputeShapeKey(cmd, normalizedMap, sanitized);

            if (!seenShapes.Add(shapeKey))
                return;
            seenKeySets.Add(KeySignature(dataObj));

            if (!_pendingBuckets.TryGetValue(category, out var list))
            {
                list = new List<PacketSchemaSample>();
                _pendingBuckets[category] = list;
            }

            list.Add(new PacketSchemaSample
            {
                CapturedUtc = DateTime.UtcNow,
                Command = cmd,
                MapContext = normalizedMap,
                ShapeKey = shapeKey,
                Payload = sanitized
            });
            _sessionSamplesCaptured++;
            _dirty = true;
        }
    }

    /// <summary>1.7.0: categories for the aura timeline and DoT attribution keep more samples than the default.</summary>
    public const int MaxAuraTimelineSamplesPerCategory = 48;

    private static readonly HashSet<string> AuraTimelineCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "proto_aura-", "proto_auSnap", "proto_clearAuras", "ct_aura_removed", "ct_dot_hot_tick"
    };

    private static int MaxSamplesFor(string category) =>
        category.StartsWith("skeleton_", StringComparison.OrdinalIgnoreCase) ? MaxSkeletonSamplesPerCommand
        : AuraTimelineCategories.Contains(category) ? MaxAuraTimelineSamplesPerCategory
        : MaxSamplesPerCategory;

    private static string ComputeShapeKey(string cmd, string mapContext, JObject payload)
    {
        var sb = new StringBuilder();
        sb.Append(cmd.ToLowerInvariant()).Append('|').Append(mapContext).Append('|');

        var topKeys = payload.Properties().Select(p => p.Name).OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
        sb.Append(string.Join(',', topKeys));

        // Standalone aura packets (aura-, auSnap): one sample per aura set / snapshot size, not one per map.
        if (payload["auras"] is JArray topAuras)
        {
            var names = topAuras.OfType<JObject>().Select(a => a["nam"]?.ToString() ?? "?")
                .Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal);
            sb.Append("|auras=").Append(string.Join(',', names));
        }
        if (payload["au"] is JArray snapshot)
            sb.Append("|au=").Append(snapshot.Count);

        if (payload["sara"] is JArray saraArr)
        {
            var saraTypes = saraArr.OfType<JObject>()
                .Select(e => e["actionResult"] as JObject ?? e)
                .Select(a => $"{a["type"] ?? a["typ"] ?? "?"}:{(a["cInf"]?.ToString()?.StartsWith("m:", StringComparison.OrdinalIgnoreCase) == true ? "m" : "p")}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
            sb.Append("|sara=").Append(string.Join(',', saraTypes));
        }

        if (payload["a"] is JArray aArr)
        {
            var auraShapes = aArr.OfType<JObject>()
                .Select(a => $"{a["cmd"] ?? "act"}:{(a["cInf"]?.ToString()?.StartsWith("m:", StringComparison.OrdinalIgnoreCase) == true ? "m" : "p")}->{(a["tInf"]?.ToString()?.StartsWith("m:", StringComparison.OrdinalIgnoreCase) == true ? "m" : "p")}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
            sb.Append("|a=").Append(string.Join(',', auraShapes));
        }

        if (payload["anims"] is JArray animArr)
        {
            var animShapes = animArr.OfType<JObject>()
                .Select(a =>
                {
                    var hasMsg = !string.IsNullOrWhiteSpace(a["msg"]?.ToString());
                    var animStr = a["animStr"]?.ToString() ?? string.Empty;
                    return $"{animStr}{(hasMsg ? "+msg" : string.Empty)}";
                })
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
            sb.Append("|anims=").Append(string.Join(',', animShapes));
        }

        if (payload["args"] is JObject argsObj && argsObj["zoneSet"] != null)
        {
            sb.Append("|zone=").Append(argsObj["zoneSet"]?.ToString());
        }

        if (payload["strES"] != null || payload["sES"] != null)
        {
            sb.Append("|es=").Append(payload["strES"] ?? payload["sES"]);
        }

        return sb.ToString();
    }

    private static string BuildMutexName(string filePath)
    {
        var normalized = Path.GetFullPath(filePath).ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return "Local\\SkuaSim_Schemas_" + Convert.ToHexString(hash)[..16];
    }

    private static void WriteAtomic(string filePath, string content)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = filePath + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, filePath, overwrite: true);
    }
}

public sealed class PacketSchemaDocument
{
    public string Note { get; set; } = string.Empty;
    public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
    public int TotalFlushesMerged { get; set; }
    /// <summary><see cref="ProtocolRegistry.Fingerprint"/> the stored samples were last filtered with.</summary>
    public string? FilteredWith { get; set; }
    /// <summary>Server command name -> times seen (names and counts only, no payloads).</summary>
    public Dictionary<string, long> CommandCounts { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Every field seen: "in:ct" / "out:loadShop" / "client:world.mondef" -> path -> types, counts, range of game numbers.</summary>
    public Dictionary<string, Dictionary<string, FieldObservation>> Fields { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, List<PacketSchemaSample>> Categories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class PacketSchemaSample
{
    public DateTime CapturedUtc { get; set; } = DateTime.UtcNow;
    public string Command { get; set; } = string.Empty;
    public string MapContext { get; set; } = string.Empty;
    public string ShapeKey { get; set; } = string.Empty;
    public JObject Payload { get; set; } = new();
}
