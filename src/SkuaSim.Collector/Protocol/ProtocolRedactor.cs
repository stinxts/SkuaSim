using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Protocol;

/// <summary>The names and entity ID that must never be written, also inside a string that is game data.</summary>
public sealed record RedactionNames(int SelfEntityId = 0, string? SelfName = null, IReadOnlyCollection<string>? OtherPlayers = null);

/// <summary>
/// Copies a packet keeping only what <see cref="ProtocolRegistry"/> allows. A registered game value is kept; any other value
/// becomes its type and size (<c>&lt;int:3&gt;</c>, <c>&lt;str:12&gt;</c>), an account value <c>&lt;REDACTED&gt;</c>, and a key that may
/// be somebody's name <c>&lt;key&gt;</c>. Running it again on its own output changes nothing.
/// </summary>
public static class ProtocolRedactor
{
    /// <summary>Raise it when the masking itself changes, so the stored samples are filtered again.</summary>
    public const int Version = 1;

    public const string Redacted = "<REDACTED>";

    private static readonly Regex Placeholder = new(@"^<[^<>]{1,80}>$", RegexOptions.CultureInvariant);
    private static readonly Regex Masked = new(@"^<(int|float|bool|str):\d+>$", RegexOptions.CultureInvariant);
    private static readonly Regex PlayerRef = new(@"\bp:(\d+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex EntityRefs = new(@"^[pm]:(\d+|<[^<>]+>)(\s*,\s*[pm]:(\d+|<[^<>]+>))*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex RoomNumber = new(@"-\d+$", RegexOptions.CultureInvariant);

    /// <summary>Never written whatever a rule says: a second lock on names and per-character records.</summary>
    private static readonly HashSet<string> NeverKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "strUsername", "uoName", "unm", "pnm", "guild", "strGuild", "gName", "guildID", "owner", "chat", "sToken", "token",
        "userId", "charId", "intCharID", "CharItemID", "CharFactionID", "iQtyNow", "bBank", "houseData", "entID"
    };

    private static readonly HashSet<string> EntityIdKeys = new(StringComparer.OrdinalIgnoreCase) { "uid", "casterId" };

    public static JToken Redact(PacketDirection direction, string command, JToken payload, RedactionNames? names = null, int maxArrayItems = int.MaxValue) =>
        new Run(direction, command, names ?? new RedactionNames(), maxArrayItems).Copy(payload, new List<string>(), null, null);

    /// <summary>
    /// True when a stored copy masks a value that is registered as game data today: that sample is outdated and a new one
    /// should take its place.
    /// </summary>
    public static bool HidesGameData(PacketDirection direction, string command, JToken payload)
    {
        bool Walk(JToken token, List<string> path)
        {
            if (token is JObject obj)
            {
                foreach (var prop in obj.Properties())
                {
                    path.Add(ProtocolRegistry.NormalizeSegment(prop.Name));
                    if (Walk(prop.Value, path))
                        return true;
                    path.RemoveAt(path.Count - 1);
                }
                return false;
            }
            if (token is JArray arr)
            {
                path.Add(ProtocolRegistry.IndexSegment);
                var hidden = arr.Any(item => Walk(item, path));
                path.RemoveAt(path.Count - 1);
                return hidden;
            }
            return token.Type == JTokenType.String && Masked.IsMatch(token.Value<string>()!) &&
                   ProtocolRegistry.Classify(direction, command, path) == DataVerdict.Game;
        }
        return Walk(payload, new List<string>());
    }

    /// <summary>The type and size of a value, never the value: "&lt;int:3&gt;", "&lt;str:12&gt;".</summary>
    public static string TypeAndSize(JToken value)
    {
        var text = Convert.ToString(((JValue)value).Value, CultureInfo.InvariantCulture) ?? string.Empty;
        return value.Type switch
        {
            JTokenType.Integer => $"<int:{text.TrimStart('-').Length}>",
            JTokenType.Float => $"<float:{text.Length}>",
            JTokenType.Boolean => "<bool:1>",
            _ => $"<str:{text.Length}>"
        };
    }

    private sealed class Run(PacketDirection direction, string command, RedactionNames names, int maxArrayItems)
    {
        private readonly Dictionary<string, string> _aliases = new(StringComparer.OrdinalIgnoreCase);

        public JToken Copy(JToken token, List<string> path, string? key, JObject? owner)
        {
            if (key != null && NeverKeys.Contains(key))
                return Redacted;
            var verdict = path.Count == 0 ? DataVerdict.Unknown : ProtocolRegistry.Classify(direction, command, path);
            if (key != null && EntityIdKeys.Contains(key) && token is JValue)
                return EntityAlias(token, key, owner);
            // A monster's targets (ct.m.<id>.targets) are player names: aliases still tell the own character from the others.
            if (string.Equals(key, "targets", StringComparison.OrdinalIgnoreCase) && token is JArray targets)
                return new JArray(targets.Take(maxArrayItems).Select(t => t.Type == JTokenType.String ? Alias(t.Value<string>()!) : Redacted));
            if (verdict == DataVerdict.Account)
                return Redacted;

            switch (token)
            {
                case JObject obj:
                    return CopyObject(obj, path);
                case JArray arr:
                {
                    var copy = new JArray();
                    path.Add(ProtocolRegistry.IndexSegment);
                    foreach (var item in arr.Take(maxArrayItems))
                        copy.Add(Copy(item, path, null, null));
                    path.RemoveAt(path.Count - 1);
                    return copy;
                }
                case JValue { Type: JTokenType.Null }:
                    return JValue.CreateNull();
                case JValue { Type: JTokenType.String } text:
                    return CopyText(text.Value<string>()!, path, key, verdict);
                default:
                    return verdict == DataVerdict.Game ? token.DeepClone() : TypeAndSize(token);
            }
        }

        private JObject CopyObject(JObject obj, List<string> path)
        {
            var copy = new JObject();
            foreach (var prop in obj.Properties())
            {
                var shown = ProtocolRegistry.DisplayKey(direction, command, path, prop.Name, prop.Value is JContainer);
                path.Add(shown);
                var value = Copy(prop.Value, path, prop.Name, obj);
                path.RemoveAt(path.Count - 1);

                var name = shown == ProtocolRegistry.IndexSegment ? IndexKey(path, prop.Name)
                    : shown != ProtocolRegistry.DynamicKey ? shown
                    : path is ["p"] ? Alias(prop.Name) : shown;
                for (var n = 2; copy.ContainsKey(name); n++)
                    name = $"<key{n}>";
                copy[name] = value;
            }
            return copy;
        }

        /// <summary>A numeric key is kept only where a rule expects one (item, quest or monster slot); it could be an account ID.</summary>
        private string IndexKey(List<string> path, string key) =>
            ProtocolRegistry.ExpectsIndex(direction, command, path) ? key : "<#>";

        private JToken CopyText(string text, List<string> path, string? key, DataVerdict verdict)
        {
            if (text.Length == 0 || Placeholder.IsMatch(text))
                return text;
            if (path is ["cmd"])
                return ProtocolNames.Safe(text);
            // Who acted on whom: the monster slots are game data, the players become aliases.
            if (key is "tInf" or "cInf" && EntityRefs.IsMatch(text))
                return MaskPlayerRefs(text);
            if (verdict != DataVerdict.Game)
                return TypeAndSize(new JValue(text));
            if (key is "areaName" or "strAreaName")
                text = RoomNumber.Replace(text, "-#");
            return MaskNames(MaskPlayerRefs(text));
        }

        private string MaskPlayerRefs(string text) => PlayerRef.Replace(text, m =>
            int.TryParse(m.Groups[1].Value, out var id) && names.SelfEntityId > 0 && id == names.SelfEntityId
                ? "p:<SELF>"
                : "p:" + AliasFor("uid:" + m.Groups[1].Value, "ALLY_", ""));

        private string MaskNames(string text)
        {
            if (!string.IsNullOrWhiteSpace(names.SelfName) && text.Contains(names.SelfName.Trim(), StringComparison.OrdinalIgnoreCase))
                text = Regex.Replace(text, Regex.Escape(names.SelfName.Trim()), "<SELF>", RegexOptions.IgnoreCase);
            foreach (var name in names.OtherPlayers ?? Array.Empty<string>())
                if (name.Length >= 3 && text.Contains(name, StringComparison.OrdinalIgnoreCase))
                    text = Regex.Replace(text, @"(?<![\p{L}\p{N}_])" + Regex.Escape(name) + @"(?![\p{L}\p{N}_])", "<PLAYER>", RegexOptions.IgnoreCase);
            return text;
        }

        private JToken EntityAlias(JToken value, string key, JObject? owner)
        {
            // A monster caster is its map slot, which is game data.
            if (key.Equals("casterId", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(owner?["casterType"]?.ToString(), "m", StringComparison.OrdinalIgnoreCase))
                return value.DeepClone();
            var text = value.ToString();
            if (Placeholder.IsMatch(text))
                return text;
            if (!int.TryParse(text, out var id) || id <= 0)
                return "<REDACTED_ID>";
            return names.SelfEntityId > 0 && id == names.SelfEntityId ? "<SELF_ID>" : AliasFor("uid:" + id, "ALLY_", "_ID");
        }

        private string Alias(string playerName) =>
            Placeholder.IsMatch(playerName) ? playerName
            : string.Equals(playerName, names.SelfName?.Trim(), StringComparison.OrdinalIgnoreCase) ? "<SELF>"
            : AliasFor("name:" + playerName, "ALLY_", "");

        private string AliasFor(string identity, string prefix, string suffix)
        {
            if (!_aliases.TryGetValue(identity, out var alias))
                _aliases[identity] = alias = $"<{prefix}{_aliases.Count + 1}{suffix}>";
            return alias;
        }
    }
}

/// <summary>Command names as they may be written: a script or a typed "/command" can put any text there.</summary>
public static class ProtocolNames
{
    private static readonly Regex Valid = new(@"^[A-Za-z0-9_+*=\- ]{1,32}$", RegexOptions.CultureInvariant);

    public static string Safe(string? command) => command != null && Valid.IsMatch(command) ? command : "<invalid>";
}
