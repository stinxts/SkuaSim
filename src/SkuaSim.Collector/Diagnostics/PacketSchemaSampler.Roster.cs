using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Diagnostics;

/// <summary>
/// Collector 1.16 (PLAN §3.2 item 19, part P4): a key-only census of the room roster packets, which are never sampled
/// (they name players): the key names of each <c>moveToArea.uoBranch</c> entry, the keys of <c>str:uotls</c>'s second
/// argument and the shape of <c>str:exitArea</c>. Only names that pass <see cref="IsCensusKey"/> and are no known player's
/// name are kept, never a value; anything else turns the whole line into <see cref="Unparsed"/>.
/// </summary>
public sealed partial class PacketSchemaSampler
{
    public const string Unparsed = "<unparsed>";
    private const int MaxCensusKeys = 40;

    private static readonly Regex CensusKey = new(@"^[A-Za-z_$][A-Za-z0-9_]{0,31}\z", RegexOptions.CultureInvariant);

    /// <summary>A key name as the census keeps it: an identifier of at most 32 characters.</summary>
    public static bool IsCensusKey(string? key) => key != null && CensusKey.IsMatch(key);

    /// <summary>The kept signature of some key names ("{a,b,c}" sorted), or <see cref="Unparsed"/> when one fails the filter.</summary>
    public string CensusSignature(IEnumerable<string> keys, string? selfUsername)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
        {
            if (!IsCensusKey(key) || IsPlayerName(key, selfUsername) || names.Count >= MaxCensusKeys && !names.Contains(key))
                return Unparsed;
            names.Add(key);
        }
        return names.Count == 0 ? Unparsed : "{" + string.Join(",", names) + "}";
    }

    private bool IsPlayerName(string key, string? selfUsername) =>
        !string.IsNullOrWhiteSpace(selfUsername) && string.Equals(key, selfUsername.Trim(), StringComparison.OrdinalIgnoreCase) ||
        KnownPlayers?.Any(n => string.Equals(n, key, StringComparison.OrdinalIgnoreCase)) == true;

    /// <summary><c>moveToArea</c>: the key names of each room player entry (<c>uoBranch</c>), once per distinct set and packet.</summary>
    public void CountRosterKeys(JObject dataObj, string? selfUsername)
    {
        if (!Enabled || dataObj["uoBranch"] is not JArray players)
            return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var player in players)
        {
            var signature = player is JObject entry ? CensusSignature(entry.Properties().Select(p => p.Name), selfUsername) : Unparsed;
            if (seen.Add(signature))
                CountCommand("keys:moveToArea.uoBranch:" + signature);
        }
    }

    /// <summary>
    /// String packets <c>["cmd", "-1", args...]</c>: <c>uotls</c>'s second argument read as "key:value,key:value" (keys only;
    /// a part without ':' or a key that fails the filter gives <see cref="Unparsed"/>), and <c>exitArea</c>'s argument count and
    /// kinds (i = integer, s = text).
    /// </summary>
    public void CountStringPacketShape(JArray strParts, string? selfUsername)
    {
        if (!Enabled || strParts.Count == 0)
            return;
        var cmd = strParts[0]?.ToString();
        var args = strParts.Skip(2).Select(t => t?.ToString() ?? string.Empty).ToList();
        if (cmd == "uotls")
        {
            if (args.Count < 2)
            {
                CountCommand($"keys:str:uotls.arg1:{Unparsed}");
                return;
            }
            var parts = args[1].Split(',');
            var keys = parts.Select(p => p.IndexOf(':') is var i and > 0 ? p[..i] : null).ToList();
            CountCommand("keys:str:uotls.arg1:" + (keys.Any(k => k == null) ? Unparsed : CensusSignature(keys!, selfUsername)));
        }
        else if (cmd == "exitArea")
        {
            var kinds = string.Concat(args.Take(MaxCensusKeys).Select(a => long.TryParse(a, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _) ? 'i' : 's'));
            CountCommand($"shape:str:exitArea:args={args.Count}:{kinds}");
        }
    }
}
