using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Protocol;

/// <summary>What the filter needs from the fight being recorded: the players' numbers and the masking of texts.</summary>
public interface IFightContext
{
    /// <summary>The number ("p1") of a player named in the packet.</summary>
    string PlayerByName(string name);

    /// <summary>The number of the player with this entity ID.</summary>
    string PlayerById(int entityId);

    /// <summary>True when the entity ID is a player's: the caster ID of an aura can also be something else's (a pet).</summary>
    bool IsPlayer(int entityId);

    /// <summary>A game text with the names of players masked.</summary>
    string MaskText(string text);

    /// <summary>A key or value that was not kept; <paramref name="path"/> never holds a value or a player's name.</summary>
    void Dropped(string path);
}

/// <summary>
/// The allowlist of the fight recordings (<see cref="Storage.FightRecordingStore"/>): copies only the fields listed here, each
/// with the kind of value it may hold, and gives players a number. Anything else is dropped and only its name is reported.
/// Unlike <see cref="ProtocolRedactor"/>, which writes placeholders, nothing of an unknown field is written. Every key comes from the
/// samples and the field register of packet_schemas.json (2026-12-25).
/// </summary>
public static class FightPacketFilter
{
    private const int MaxText = 300;
    private const int MaxCode = 100;

    private static readonly Regex Code = new(@"^[^\p{C}<>{}]*$", RegexOptions.CultureInvariant);
    private static readonly Regex Numeric = new(@"^-?\d{1,18}(\.\d{1,9})?$", RegexOptions.CultureInvariant);

    private abstract record Field;
    private sealed record Number : Field;
    /// <summary>An aura's <c>val</c>: a number, or in a few auras a text (samples "Commandment", "Arcana's Concerto").</summary>
    private sealed record NumberOrText : Field;
    /// <summary>A word of the game's own data: animation, cell, aura name, result type (gamedata.json has aura names like "The Moon (-22% Haste)").</summary>
    private sealed record Word : Field;
    /// <summary>Free text: kept with the players' names masked.</summary>
    private sealed record Text : Field;
    /// <summary>Free text kept only when a monster says it (the <c>cInf</c> next to it).</summary>
    private sealed record MonsterText : Field;
    /// <summary>"m:9,p:123": monster slots stay, players become their number.</summary>
    private sealed record Entities : Field;
    /// <summary><c>casterId</c>: a map slot when <c>casterType</c> is "m", otherwise an entity ID.</summary>
    private sealed record Caster : Field;
    private sealed record PlayerName : Field;
    private sealed record PlayerId : Field;
    private sealed record Group(Dictionary<string, Field> Fields) : Field;
    private sealed record List(Field Item) : Field;
    private sealed record ByPlayer(Group Item) : Field;
    private sealed record ByMonster(Group Item) : Field;
    /// <summary>A list whose positions have a meaning; a null position is written as null.</summary>
    private sealed record Row(params Field?[] Cells) : Field;

    private static readonly Field N = new Number();
    private static readonly Field W = new Word();
    private static readonly Field Refs = new Entities();

    private static Group Of(params (string Names, Field Kind)[] fields) =>
        new(fields.SelectMany(f => f.Names.Split(' ').Select(name => (name, f.Kind))).ToDictionary(f => f.name, f => f.Kind, StringComparer.Ordinal));

    private static readonly Group Aura = Of(
        ("nam icon cat casterType t s fx spellOn animOn", W), ("val", new NumberOrText()), ("dur stk stacks ts passive isNew catTinted", N),
        ("casterId", new Caster()), ("msgOn msgOff", new Text()), ("e", new List(Of(("sta typ", W), ("val id", N)))));

    private static readonly Group ActionResult = Of(("tInf cInf", Refs), ("type typ actRef", W), ("hp mp ct", N));

    private static readonly Group AuraChange = Of(("cmd", W), ("tInf cInf", Refs), ("auras", new List(Aura)), ("aura", Aura));

    private static readonly Dictionary<string, Group> Commands = new(StringComparer.Ordinal)
    {
        ["ct"] = Of(
            ("p", new ByPlayer(Of(("intHP intMP intSP intSG intState dLeaf", N)))),
            ("m", new ByMonster(Of(("intHP intMP intSG intState", N), ("targets", new List(new PlayerName()))))),
            ("anims", new List(Of(("animStr fx strFrame strl", W), ("cInf tInf", Refs), ("msg", new MonsterText())))),
            ("a", new List(AuraChange)),
            ("sara", new List(Of(("iRes", N), ("cInf", Refs), ("actionResult", ActionResult)))),
            ("sarsa", new List(Of(("iRes actID", N), ("cInf", Refs), ("a", new List(ActionResult)))))),
        ["cb"] = Of(("p", new ByPlayer(Of(("intState", N)))), ("m", new ByMonster(Of(("intState", N))))),
        ["sar"] = Of(("iRes", N), ("actionResult", ActionResult)),
        ["sars"] = Of(("iRes actID", N), ("cInf", Refs), ("a", new List(ActionResult))),
        ["mtls"] = Of(("id", N), ("o", Of(("intHP intMP intState intSG intAct", N)))),
        ["uotls"] = Of(("unm", new PlayerName()), ("o", Of(("intHP intHPMax intMP intMPMax intSP intSPMax intState intLevel", N), ("strFrame strPad", W)))),
        ["aura+"] = AuraChange, ["aura++"] = AuraChange, ["aura+p"] = AuraChange, ["aura-"] = AuraChange, ["aura="] = AuraChange,
        ["aura*"] = Of(("tInf", Refs)),
        ["clearAuras"] = Of(),
        // [name, text, seconds left, stacks, ?, duration]; the text was never read, so it stays out.
        ["auSnap"] = Of(("unm", new PlayerName()), ("au", new List(new Row(W, null, N, N, N, N)))),
        ["updateClass"] = Of(("uid", new PlayerId()), ("sClassName", W)),
        ["playerDeath"] = Of(("entType", W)), // its IDs can be account IDs; the death itself is in the health of ct and uotls
        ["event"] = Of(("args", Of(("zoneSet", W))))
    };

    /// <summary>Commands whose presence is the information, also with nothing in them.</summary>
    private static readonly HashSet<string> Signals = new(StringComparer.Ordinal) { "clearAuras" };

    public static bool Accepts(string command) => Commands.ContainsKey(command);

    /// <summary>The allowed copy of a packet without its <c>cmd</c>, or null when nothing in it is kept.</summary>
    public static JObject? Filter(string command, JObject packet, IFightContext fight)
    {
        if (!Commands.TryGetValue(command, out var rule))
            return null;
        var copy = CopyGroup(rule, packet, command, new List<string>(), fight, top: true);
        return copy.Count > 0 || Signals.Contains(command) ? copy : null;
    }

    private static JObject CopyGroup(Group rule, JObject source, string command, List<string> path, IFightContext fight, bool top = false)
    {
        var copy = new JObject();
        foreach (var property in source.Properties())
        {
            if (top && property.Name == "cmd")
                continue;
            if (!rule.Fields.TryGetValue(property.Name, out var kind))
            {
                fight.Dropped(Name(command, path, ProtocolRegistry.DisplayKey(PacketDirection.Inbound, command, path, property.Name, property.Value is JContainer)));
                continue;
            }
            if (property.Value.Type == JTokenType.Null)
                continue;
            path.Add(property.Name);
            if (Copy(kind, property.Value, source, command, path, fight) is { } value)
                copy[property.Name] = value;
            path.RemoveAt(path.Count - 1);
        }
        return copy;
    }

    private static string Name(string command, IEnumerable<string> path, string key) => $"{command}:{string.Join('.', path.Append(key))}";

    /// <summary>Null = not kept: empty, or not the kind of value the field may hold (reported).</summary>
    private static JToken? Copy(Field kind, JToken value, JObject owner, string command, List<string> path, IFightContext fight)
    {
        JToken? Refuse()
        {
            fight.Dropped(Name(command, path, "<value>"));
            return null;
        }

        switch (kind)
        {
            case NumberOrText when value.Type == JTokenType.String && !Numeric.IsMatch(value.ToString()):
                return Short(fight.MaskText(value.ToString()));
            case Number or NumberOrText:
                if (value.Type is JTokenType.Integer or JTokenType.Float or JTokenType.Boolean)
                    return value.DeepClone();
                return value.Type == JTokenType.String && Numeric.IsMatch(value.ToString()) &&
                       decimal.TryParse(value.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
                    ? new JValue(number == decimal.Truncate(number) ? (object)(long)number : (double)number)
                    : Refuse();
            case Word:
                return value.Type == JTokenType.String && value.ToString() is { Length: <= MaxCode } word && Code.IsMatch(word) ? word : Refuse();
            case Text:
                return value.Type == JTokenType.String ? Short(fight.MaskText(value.ToString())) : Refuse();
            case MonsterText:
                return value.Type == JTokenType.String && owner["cInf"]?.ToString().StartsWith("m:", StringComparison.Ordinal) == true
                    ? Short(fight.MaskText(value.ToString()))
                    : Refuse();
            case Entities:
                return value.Type == JTokenType.String && CopyEntities(value.ToString(), fight) is { } refs ? refs : Refuse();
            case Caster:
                if (value.Type != JTokenType.Integer || value.Value<long>() is <= 0 or > int.MaxValue)
                    return null; // passive auras carry 0
                return owner["casterType"]?.ToString() == "m" ? value.DeepClone()
                    : fight.IsPlayer(value.Value<int>()) ? fight.PlayerById(value.Value<int>()) : "other";
            case PlayerName:
                return value.Type == JTokenType.String && value.ToString().Length > 0 ? fight.PlayerByName(value.ToString()) : Refuse();
            case PlayerId:
                return value.Type == JTokenType.Integer && value.Value<long>() is > 0 and <= int.MaxValue ? fight.PlayerById(value.Value<int>()) : Refuse();
            case Group group:
                return value is not JObject obj ? Refuse() : CopyGroup(group, obj, command, path, fight) is { Count: > 0 } copied ? copied : null;
            case List list:
                if (value is not JArray items)
                    return Refuse();
                path.Add(ProtocolRegistry.IndexSegment);
                var kept = new JArray();
                foreach (var item in items)
                    if (Copy(list.Item, item, owner, command, path, fight) is { } entry)
                        kept.Add(entry);
                path.RemoveAt(path.Count - 1);
                // An empty target list says that the monster lost everybody; any other empty list says nothing.
                return kept.Count > 0 || path[^1] == "targets" ? kept : null;
            case Row row:
                if (value is not JArray cells)
                    return Refuse();
                var line = new JArray();
                for (var i = 0; i < row.Cells.Length && i < cells.Count; i++)
                    line.Add(row.Cells[i] is { } cell ? Copy(cell, cells[i], owner, command, path, fight) ?? JValue.CreateNull() : JValue.CreateNull());
                return line;
            case ByPlayer players:
                return CopyMap(players.Item, value, command, path, fight, name => fight.PlayerByName(name));
            case ByMonster monsters:
                return CopyMap(monsters.Item, value, command, path, fight, slot => int.TryParse(slot, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? slot : null);
            default:
                return Refuse();
        }
    }

    private static JObject? CopyMap(Group item, JToken value, string command, List<string> path, IFightContext fight, Func<string, string?> key)
    {
        if (value is not JObject map)
            return null;
        var copy = new JObject();
        path.Add(ProtocolRegistry.DynamicKey);
        foreach (var entry in map.Properties())
            // The key is asked for only when something of it is kept, so a player who is merely listed gets no number.
            if (entry.Value is JObject state && CopyGroup(item, state, command, path, fight) is { Count: > 0 } kept && key(entry.Name) is { } name)
                copy[name] = kept;
        path.RemoveAt(path.Count - 1);
        return copy.Count > 0 ? copy : null;
    }

    private static string? CopyEntities(string refs, IFightContext fight)
    {
        var copy = new List<string>();
        foreach (var part in refs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length < 3 || part[1] != ':')
                return null;
            var id = part[2..];
            var number = int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n);
            if (part[0] is 'm' or 'M' && number)
                copy.Add("m:" + n.ToString(CultureInfo.InvariantCulture));
            else if (part[0] is 'p' or 'P')
                copy.Add(number ? fight.PlayerById(n) : fight.PlayerByName(id));
            else
                return null;
        }
        return copy.Count > 0 ? string.Join(',', copy) : null;
    }

    private static JToken? Short(string text)
    {
        text = text.Trim();
        return text.Length == 0 ? null : text.Length > MaxText ? text[..MaxText] : text;
    }

    /// <summary>A cell, pad or other word of the game, or null when it does not look like one.</summary>
    public static string? GameWord(string? text) => text is { Length: > 0 and <= MaxCode } && Code.IsMatch(text) ? text : null;
}
