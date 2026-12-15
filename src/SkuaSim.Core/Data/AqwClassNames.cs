using System.Text;
using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

/// <summary>
/// Class name rules shared by the wiki importer and the linker. No fuzzy matching: a name links only when it is equal,
/// equal ignoring letter case, or equal after the documented normalization; the last two are listed as divergences.
/// </summary>
public static partial class AqwClassNames
{
    public const string MatchingRules =
        "Names link in three tiers, first that applies: 'exact' (ordinal), 'case' (ordinal ignoring case), " +
        "'normalized' (base name = page title without trailing '(...)' groups such as '(Class)', '(AC)', '(Merge)', " +
        "'(0 AC)'; then lower-case and keep only letters and digits, e.g. 'ShadowStalker of Time' = 'Shadow Stalker " +
        "of Time'). 'case' and 'normalized' links are listed in Divergences; a name matching more than one candidate " +
        "at the same tier is not linked and is listed as 'ambiguous'. Nothing else (no edit distance, no prefixes).";

    [GeneratedRegex(@"\s*\(([^()]*)\)\s*$")]
    private static partial Regex TrailingParens();

    /// <summary>"Blaze Binder (AC)" → ("Blaze Binder", ["AC"]); "Lycan (Class) (0 AC)" → ("Lycan", ["Class", "0 AC"]).</summary>
    public static (string BaseName, List<string> Markers) SplitVariant(string title)
    {
        var markers = new List<string>();
        var name = (title ?? "").Trim();
        while (TrailingParens().Match(name) is { Success: true } m && m.Index > 0)
        {
            markers.Insert(0, m.Groups[1].Value.Trim());
            name = name[..m.Index].TrimEnd();
        }
        return (name, markers);
    }

    /// <summary>The 'normalized' tier key: base name, lower-case, letters and digits only.</summary>
    public static string Key(string name)
    {
        var (baseName, _) = SplitVariant(name);
        var sb = new StringBuilder(baseName.Length);
        foreach (var c in baseName)
            if (char.IsLetterOrDigit(c))
                sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>
    /// Wikidot's page name rule: lower-case, every run of characters other than a-z / 0-9 becomes one '-', no '-' at
    /// the ends ("King's Echo" → "king-s-echo", as the wiki's "metrea-s-shop" shows).
    /// </summary>
    public static string Slugify(string name)
    {
        var sb = new StringBuilder(name.Length);
        var dash = false;
        foreach (var raw in name.Trim().ToLowerInvariant())
        {
            if (raw is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                if (dash && sb.Length > 0)
                    sb.Append('-');
                sb.Append(raw);
                dash = false;
            }
            else
                dash = true;
        }
        return sb.ToString();
    }

    /// <summary>Slugs the importer will fetch: lower-case letters, digits and single dashes only (safe as file names).</summary>
    public static bool IsSafeSlug(string? slug) =>
        !string.IsNullOrEmpty(slug) && slug.Length <= 120 && slug.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')
        && !slug.StartsWith('-') && !slug.EndsWith('-');

    /// <summary>
    /// A later page of a paginated wiki list, "&lt;slug&gt;/p/&lt;n&gt;" with n from 2 to 99 (e.g. "classes/p/2": the
    /// /classes list shows at most 50 classes per letter on one page). Allowed by the wiki's robots.txt, which only
    /// disallows doubled pager paths ("/*/p/*/p/").
    /// </summary>
    public static bool IsListPagePath(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return false;
        var at = path.IndexOf("/p/", StringComparison.Ordinal);
        if (at <= 0 || !IsSafeSlug(path[..at]))
            return false;
        var number = path[(at + 3)..];
        return number.Length is 1 or 2 && number.All(char.IsAsciiDigit) && int.Parse(number) is >= 2 and <= 99;
    }

    /// <summary>A plain slug, or a later page of a list (<see cref="IsListPagePath"/>).</summary>
    public static bool IsFetchablePath(string? path) => IsSafeSlug(path) || IsListPagePath(path);

    /// <summary>The cache file stem of a fetchable path: "classes/p/2" becomes "classes_p_2" ('_' never occurs in a slug).</summary>
    public static string CacheFileStem(string path) => path.Replace('/', '_');

    /// <summary>
    /// Finds <paramref name="name"/> among <paramref name="candidates"/> by the three tiers. Returns the match and its
    /// tier, or null with <c>ambiguous</c> set when one tier has several candidates.
    /// </summary>
    public static (string? Match, string Tier, bool Ambiguous) Find(string name, IEnumerable<string> candidates)
    {
        var list = candidates.Distinct(StringComparer.Ordinal).ToList();
        var (baseName, _) = SplitVariant(name);
        foreach (var probe in new[] { name, baseName }.Distinct(StringComparer.Ordinal))
            if (list.Contains(probe, StringComparer.Ordinal))
                return (probe, "exact", false);
        foreach (var probe in new[] { name, baseName }.Distinct(StringComparer.Ordinal))
        {
            var byCase = list.Where(c => string.Equals(c, probe, StringComparison.OrdinalIgnoreCase)).ToList();
            if (byCase.Count == 1)
                return (byCase[0], "case", false);
            if (byCase.Count > 1)
                return (null, "case", true);
        }
        var key = Key(name);
        if (key.Length == 0)
            return (null, "", false);
        var byKey = list.Where(c => Key(c) == key).ToList();
        return byKey.Count switch
        {
            1 => (byKey[0], "normalized", false),
            > 1 => (null, "normalized", true),
            _ => (null, "", false)
        };
    }
}
