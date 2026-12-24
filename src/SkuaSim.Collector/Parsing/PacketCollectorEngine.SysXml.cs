using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Parsing;

public sealed partial class PacketCollectorEngine
{
    /// <summary>
    /// SmartFox system messages whose room elements are sampled. The AQW client's SmartFox library reads a room cap from
    /// them ("maxu" on &lt;rm&gt;, beside "ucnt" = users in the room: Game4000r9 strings rmList / roomAdd / joinOK, maxu,
    /// maxs, ucnt). Whether AQW's server sends them for map rooms is not known yet: this only samples them (step 1 of the
    /// room cap, verify before parsing); nothing is stored in gamedata.json from them.
    /// </summary>
    private static readonly HashSet<string> SampledSysActions = new(StringComparer.Ordinal)
        { "rmList", "roomAdd", "roomDel", "joinOK", "joinKO", "uCount", "userGone", "uER", "createRmKO" };

    /// <summary>Room attributes kept in samples: numbers and flags only.</summary>
    private static readonly string[] RoomAttributes = { "id", "maxu", "maxs", "ucnt", "scnt", "priv", "temp", "game", "lmb" };

    private static readonly Regex SentActionName = new("^\\s*<msg t=['\"]sys['\"]><body action=['\"]([A-Za-z]{1,24})['\"]", RegexOptions.CultureInvariant);

    private static readonly Regex MapRoomName = new(@"^([a-z0-9_]+)-\d+$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>
    /// A raw message from the server (Skua's "packetFromServer" flash call). Only SmartFox XML system messages are read
    /// here (JSON and str extension packets arrive through "pext"): each action is counted by name, and the allowlisted
    /// ones are sampled as a skeleton of numbers — room IDs, caps and user counts, the room name reduced to
    /// "map-#" — never user names, user/room variables or message text.
    /// </summary>
    /// <remarks>
    /// <paramref name="sent"/>: a message the client sent (Skua's event carries both ways). Only its action name is read,
    /// by pattern and without parsing the rest, because the login message holds the account's credentials.
    /// </remarks>
    public void ProcessServerXml(string raw, bool sent = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return;
        if (sent)
        {
            var sentAction = SentActionName.Match(raw.Length > 200 ? raw[..200] : raw);
            lock (_sync)
                SchemaSampler.CountCommand("sysxml:out:sys:" + (sentAction.Success ? sentAction.Groups[1].Value : "<other>"));
            return;
        }
        var text = raw.TrimStart();
        if (raw.Length > 200_000 || !text.StartsWith("<msg", StringComparison.Ordinal))
        {
            lock (_sync)
                SchemaSampler.CountCommand(raw.Length > 200_000 ? "dropped:sysxml-too-long" : "dropped:sysxml-other");
            return;
        }

        XElement msg;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                ConformanceLevel = ConformanceLevel.Fragment
            });
            msg = XElement.Load(reader);
        }
        catch (XmlException)
        {
            lock (_sync)
                SchemaSampler.CountCommand("dropped:sysxml-unreadable");
            return;
        }

        var body = msg.Element("body");
        var action = (string?)body?.Attribute("action") ?? "";
        var type = (string?)msg.Attribute("t") ?? "";
        lock (_sync)
        {
            SchemaSampler.CountCommand($"sysxml:in:{Protocol.ProtocolNames.Safe(type)}:{(action.Length > 0 ? Protocol.ProtocolNames.Safe(action) : "<none>")}");
            if (action is "uER" or "userGone")
                EndAloneLocked(); // somebody entered or left a room; whose, the message does not say
            if (body == null || !SampledSysActions.Contains(action))
                return;
            var sample = SysSkeleton(action, body);
            SchemaSampler.ObserveFields(Protocol.PacketDirection.System, action, sample);
            // One sample per room map (the cap may differ per map); other messages per current map.
            var roomMap = (sample["rooms"] as JArray)?.Select(r => (string?)r["name"]).FirstOrDefault(n => n != null && n.EndsWith("-#", StringComparison.Ordinal));
            var context = roomMap != null ? roomMap[..^2] : (sample["rooms"] != null ? "<other room>" : _currentMapName);
            SchemaSampler.TryCapture("sysxml_" + action, "sysxml:" + action, sample, _selfPlayerEntityId, _selfUsername, context);
        }
    }

    private static JObject SysSkeleton(string action, XElement body)
    {
        var sample = new JObject { ["action"] = action };
        if (int.TryParse((string?)body.Attribute("r"), out var r))
            sample["r"] = r;
        var rooms = new JArray();
        foreach (var rm in body.Descendants("rm"))
        {
            var room = new JObject();
            foreach (var name in RoomAttributes)
                if ((string?)rm.Attribute(name) is { } v && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d))
                    room[name] = d == Math.Floor(d) && Math.Abs(d) < long.MaxValue ? (JToken)(long)d : d;
            var roomName = rm.Element("n")?.Value?.Trim() ?? "";
            room["name"] = MapRoomName.Match(roomName) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() + "-#"
                : roomName.Length == 0 ? "" : "<REDACTED>";
            room["vars"] = rm.Element("vars")?.Elements().Count() ?? 0;
            rooms.Add(room);
        }
        if (rooms.Count > 0)
            sample["rooms"] = rooms;
        var users = body.Descendants("u").Count();
        if (users > 0)
            sample["users"] = users;
        // Element names of the body (structure only), e.g. "pid,vars,uLs".
        sample["elements"] = string.Join(",", body.Elements().Select(e => e.Name.LocalName).Distinct());
        return sample;
    }
}
