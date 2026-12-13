using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SkuaSim.Collector.Protocol;

/// <summary>How a JSON key may be written: a key can be a field name or, in a map, somebody's name.</summary>
public static partial class ProtocolRegistry
{
    public const string IndexSegment = "#";
    public const string DynamicKey = "<key>";

    // AQW's field names carry a type prefix (intHP, strFrame, bSuccess, sName, iQty, aMRM, dCreated).
    private static readonly Regex FieldName = new(@"^(int|str|obj|arr|b|s|i|d|a|o|t|w|n)[A-Z][A-Za-z0-9]{0,30}$", RegexOptions.CultureInvariant);
    private static readonly Regex Identifier = new(@"^[A-Za-z_][A-Za-z0-9_]{0,31}$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> PlayerMaps = new(StringComparer.OrdinalIgnoreCase) { "p", "targets", "players", "users", "uoTree", "avatars" };
    private static HashSet<string>? _knownSegments;

    /// <summary>
    /// Field names that have no game rule on purpose: entity references (written as aliases) and free text that can name a
    /// player. They are known, so the coverage report does not list them as new.
    /// </summary>
    public static readonly IReadOnlySet<string> KnownWithoutValue = new HashSet<string>(StringComparer.Ordinal) { "tInf", "cInf", "msg", "msgOn", "msgOff" };

    /// <summary>Every literal segment of a registered path: the field names somebody checked.</summary>
    private static HashSet<string> KnownSegments =>
        _knownSegments ??= KnownWithoutValue.Concat(FieldRules.Values.SelectMany(r => r).SelectMany(r => r.Path).Where(s => s is not "*" and not IndexSegment)).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The segment to write for <paramref name="key"/> below <paramref name="parent"/>: "#" for a number, the key itself when
    /// it is a field name, otherwise <see cref="DynamicKey"/>. A registered literal is a field name and a "*" rule marks a
    /// map. An unregistered key is written only at the top level of a packet (field names; a capitalized container could still be
    /// somebody) or when it cannot be a
    /// map entry: a known segment, or a plain value whose name follows AQW's type prefixes.
    /// </summary>
    public static string DisplayKey(PacketDirection direction, string command, IReadOnlyList<string> parent, string key, bool isContainer)
    {
        if (NormalizeSegment(key) == IndexSegment)
            return IndexSegment;
        if (key == DynamicKey)
            return key;

        var map = false;
        if (FieldRules.TryGetValue((direction, command), out var rules))
        {
            foreach (var (path, _) in rules)
            {
                if (path.Length <= parent.Count || !Matches(path[..parent.Count], parent))
                    continue;
                if (string.Equals(path[parent.Count], key, StringComparison.Ordinal))
                    return key;
                map |= path[parent.Count] == "*";
            }
        }
        if (map || !Identifier.IsMatch(key.TrimEnd('#')))
            return DynamicKey;
        if (parent.Count == 0)
            return isContainer && char.IsUpper(key[0]) && !KnownSegments.Contains(key) ? DynamicKey : key;
        if (PlayerMaps.Contains(parent[^1]))
            return DynamicKey;
        return KnownSegments.Contains(key) || (!isContainer && FieldName.IsMatch(key)) ? key : DynamicKey;
    }

    private static string? _fingerprint;

    /// <summary>Changes with any rule (or with <see cref="ProtocolRedactor.Version"/>): stored samples filtered under another one are filtered again.</summary>
    public static string Fingerprint
    {
        get
        {
            if (_fingerprint != null)
                return _fingerprint;
            var rules = CommandRules.Values.Select(c => $"{c.Direction} {c.Command} {c.CountOnly}")
                .Concat(FieldRules.SelectMany(f => f.Value.Select(r => $"{f.Key.Item1} {f.Key.Item2} {string.Join('.', r.Path)} {r.Verdict}")))
                .Order(StringComparer.Ordinal);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(ProtocolRedactor.Version + "\n" + string.Join('\n', rules)));
            return _fingerprint = Convert.ToHexString(hash)[..16];
        }
    }

    /// <summary>True when a rule has a numeric key or array index below <paramref name="parent"/>.</summary>
    public static bool ExpectsIndex(PacketDirection direction, string command, IReadOnlyList<string> parent) =>
        FieldRules.TryGetValue((direction, command), out var rules) &&
        rules.Any(r => r.Path.Length > parent.Count && r.Path[parent.Count] == IndexSegment && Matches(r.Path[..parent.Count], parent));
}
