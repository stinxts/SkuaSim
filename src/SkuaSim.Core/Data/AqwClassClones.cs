using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

/// <summary>
/// A set of class pages that are the same class under other names or items (AC / 0 AC / Merge / Legend pages, renamed
/// items, recolors). Built by <see cref="AqwClassClones.Apply"/> from the wiki's own words first, then from identical
/// parsed skills; an uncertain match never enters a group (it goes to <see cref="AqwClassCatalog.PossibleClones"/>).
/// </summary>
public sealed class ClassCloneGroup
{
    /// <summary>The page every other member points to with <see cref="WikiClassRecord.CloneOf"/>.</summary>
    public string CanonicalName { get; set; } = "";
    public string CanonicalSlug { get; set; } = "";
    /// <summary>
    /// How the canonical page was chosen. The wiki says "same skills as" in both directions and does not say which page
    /// came first, so the canonical page is a stable label (the same rule as the spec id of <c>class-specs census</c>),
    /// not a claim about which item is the original.
    /// </summary>
    public string CanonicalRule { get; set; } = AqwClassClones.CanonicalRule;
    /// <summary>Every page of the group (canonical included), by slug.</summary>
    public List<WikiPageRef> Members { get; set; } = new();
    /// <summary>One line per link that joined two pages: <c>wiki (&lt;page&gt;): "&lt;quote&gt;"</c> or <c>identical skills: a = b</c>.</summary>
    public List<string> Evidence { get; set; } = new();
}

/// <summary>Pages that may be the same class but are not grouped: listed for a human, never used by the simulator.</summary>
public sealed class PossibleClone
{
    public List<string> Slugs { get; set; } = new();
    /// <summary>"wiki-says-same-skills-differ", "same-skills-other-text", "same-base-name", "wiki-duplicate-of", "wiki-unresolved-name".</summary>
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
}

/// <summary>
/// Clone detection over the class catalog (offline, deterministic: ordinal ordering everywhere).
/// <list type="number">
/// <item>Wiki words: the page's "This class has the same skills as …" links (<see cref="WikiClassRecord.SameSkillsAs"/>,
/// "formerly/previously had" excluded) and a bracketed "[This item has the same skills as the X Class]" in the
/// description when X names exactly one base name of the catalog.</item>
/// <item>Identical skills: same kind, name, rank, mana, cooldown and description for every skill and passive in page
/// order (at least one skill).</item>
/// </list>
/// A wiki link joins two pages only when their parsed skill lists (kind, name, rank, mana, cooldown) also match; a link
/// whose pages differ is listed as a possible clone (the wiki may be out of date, or the pages show different ranks).
/// </summary>
public static partial class AqwClassClones
{
    public const string CanonicalRule =
        "most 'same skills as' links inside the group, then fewest variant markers, then slug (ordinal)";

    public static void Apply(AqwClassCatalog catalog)
    {
        var records = new SortedDictionary<string, WikiClassRecord>(StringComparer.Ordinal);
        foreach (var r in catalog.Classes)
            records.TryAdd(r.Slug, r);
        foreach (var r in records.Values)
        {
            r.CloneOf = null;
            r.CloneOfSlug = null;
            r.CloneEvidence = new List<string>();
        }
        var loose = records.ToDictionary(kv => kv.Key, kv => ClassMechanicsCensus.Signature(kv.Value), StringComparer.Ordinal);
        var strict = records.ToDictionary(kv => kv.Key, kv => StrictSignature(kv.Value), StringComparer.Ordinal);
        var possible = new List<PossibleClone>();

        var parent = records.Keys.ToDictionary(k => k, k => k, StringComparer.Ordinal);
        string Find(string s) { while (parent[s] != s) s = parent[s] = parent[parent[s]]; return s; }
        void Union(string a, string b)
        {
            var (x, y) = (Find(a), Find(b));
            if (x != y) { if (string.CompareOrdinal(x, y) < 0) parent[y] = x; else parent[x] = y; }
        }
        var edges = new List<(string A, string B, string Evidence)>();
        var reportedPairs = new HashSet<string>(StringComparer.Ordinal);
        string PairKey(string a, string b) => string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;

        // 1. Wiki words.
        foreach (var r in records.Values)
        {
            var statements = r.SameSkillsAs.Where(l => l.Slug != r.Slug)
                .Select(l => (Target: records.GetValueOrDefault(l.Slug), Title: l.Title, Quote: QuoteFor(r, l.Title)))
                .ToList();
            foreach (var (name, quote) in BracketStatements(r))
            {
                var matches = records.Values.Where(x => x.Slug != r.Slug &&
                        string.Equals(x.BaseName, name, StringComparison.OrdinalIgnoreCase))
                    .Select(x => x.Slug).Distinct().ToList();
                if (matches.Count == 0)
                {
                    possible.Add(new PossibleClone { Slugs = [r.Slug], Kind = "wiki-unresolved-name",
                        Reason = $"wiki ({r.Name}): \"{quote}\" names no class page in the catalog" });
                    continue;
                }
                foreach (var m in matches)
                    statements.Add((records[m], name, quote));
            }
            foreach (var (target, title, quote) in statements)
            {
                if (target == null)
                    continue; // link to a page outside the catalog (a disambiguation, listed by the census)
                var evidence = $"wiki ({r.Name}): \"{quote}\"";
                if (Compatible(r, target, out var renamed))
                {
                    edges.Add((r.Slug, target.Slug, renamed ? evidence + " (skill names differ, numbers match)" : evidence));
                    Union(r.Slug, target.Slug);
                }
                else if (reportedPairs.Add("w:" + PairKey(r.Slug, target.Slug)))
                    possible.Add(new PossibleClone
                    {
                        Slugs = new[] { r.Slug, target.Slug }.OrderBy(s => s, StringComparer.Ordinal).ToList(),
                        Kind = "wiki-says-same-skills-differ",
                        Reason = $"{evidence}, but the parsed skills differ: {ClassMechanicsCensus.DescribeDifference(r, target)}"
                    });
            }
        }

        // 2. Identical skills (names, numbers and descriptions), pages the wiki did not link.
        foreach (var same in records.Keys.Where(s => strict[s].Length > 0).GroupBy(s => strict[s], StringComparer.Ordinal)
                     .Select(g => g.ToList()).Where(g => g.Count > 1))
            for (var i = 1; i < same.Count; i++)
                if (Find(same[0]) != Find(same[i]))
                {
                    edges.Add((same[0], same[i], $"identical skills: {records[same[0]].Name} = {records[same[i]].Name}"));
                    Union(same[0], same[i]);
                }

        // 3. Groups and the canonical page of each.
        var groups = records.Keys.GroupBy(Find, StringComparer.Ordinal).Select(g => g.ToList()).Where(g => g.Count > 1)
            .ToList();
        catalog.CloneGroups = new List<ClassCloneGroup>();
        foreach (var members in groups)
        {
            var set = members.ToHashSet(StringComparer.Ordinal);
            var canonical = members.Select(s => records[s])
                .OrderByDescending(r => r.SameSkillsAs.Count(l => set.Contains(l.Slug) && l.Slug != r.Slug))
                .ThenBy(r => r.VariantMarkers.Count)
                .ThenBy(r => r.Slug, StringComparer.Ordinal).First();
            var groupEdges = edges.Where(e => set.Contains(e.A)).ToList();
            var group = new ClassCloneGroup
            {
                CanonicalName = canonical.Name,
                CanonicalSlug = canonical.Slug,
                Members = members.Select(s => new WikiPageRef { Title = records[s].Name, Slug = s, Url = records[s].Url, Fetched = true }).ToList(),
                Evidence = groupEdges.Select(e => e.Evidence).Distinct(StringComparer.Ordinal).ToList()
            };
            catalog.CloneGroups.Add(group);
            foreach (var s in members)
            {
                var r = records[s];
                r.CloneEvidence = groupEdges.Where(e => e.A == s || e.B == s).Select(e => e.Evidence)
                    .Distinct(StringComparer.Ordinal).ToList();
                if (s == canonical.Slug)
                    continue;
                r.CloneOf = canonical.Name;
                r.CloneOfSlug = canonical.Slug;
            }
        }
        catalog.CloneGroups = catalog.CloneGroups
            .OrderByDescending(g => g.Members.Count).ThenBy(g => g.CanonicalSlug, StringComparer.Ordinal).ToList();

        // 4. Hints for a human: same skill names and numbers but other descriptions; same base name; "[Duplicate of X]".
        foreach (var same in records.Keys.Where(s => loose[s].Length > 0).GroupBy(s => loose[s], StringComparer.Ordinal)
                     .Select(g => g.ToList()).Where(g => g.Count > 1))
        {
            var apart = same.GroupBy(Find, StringComparer.Ordinal).Select(g => g.First()).ToList();
            if (apart.Count > 1)
                possible.Add(new PossibleClone { Slugs = apart, Kind = "same-skills-other-text",
                    Reason = "same skill names, ranks, mana and cooldowns in page order, but other description text and no wiki link" });
        }
        foreach (var byBase in records.Values.GroupBy(r => r.BaseName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var apart = byBase.GroupBy(r => Find(r.Slug), StringComparer.Ordinal).Select(g => g.First().Slug).ToList();
            if (apart.Count > 1 && !reportedPairs.Contains("w:" + PairKey(apart[0], apart[1])))
                possible.Add(new PossibleClone { Slugs = apart, Kind = "same-base-name",
                    Reason = $"pages named '{byBase.Key}' whose skills differ and that the wiki does not link: " +
                             ClassMechanicsCensus.DescribeDifference(records[apart[0]], records[apart[1]]) });
        }
        foreach (var r in records.Values)
            foreach (Match m in DuplicateOfRegex().Matches(r.Description ?? ""))
            {
                var name = m.Groups["name"].Value.Trim();
                var target = records.Values.Where(x => string.Equals(x.BaseName, name, StringComparison.OrdinalIgnoreCase)).ToList();
                if (target.Any(t => Find(t.Slug) == Find(r.Slug)) || records.Keys.Any(k => k != r.Slug && Find(k) == Find(r.Slug)))
                    continue; // grouped by its own "same skills" statement: "[Duplicate of X]" then names the item, not the skills
                possible.Add(new PossibleClone { Slugs = [r.Slug, .. target.Select(t => t.Slug)], Kind = "wiki-duplicate-of",
                    Reason = $"wiki ({r.Name}): \"{m.Value}\" (may name the item it copies, not its skills; not grouped)" });
            }
        catalog.PossibleClones = possible.OrderBy(p => p.Kind, StringComparer.Ordinal)
            .ThenBy(p => p.Slugs[0], StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Whether a wiki "same skills" link is backed by the parsed pages: the same number of skills and passives, the same
    /// kind in page order, and no rank, mana or cooldown that both pages state and that differs. Skill names may differ
    /// (a renamed recolor: The Collector / Vindicator of They); <paramref name="renamed"/> says so.
    /// </summary>
    public static bool Compatible(WikiClassRecord a, WikiClassRecord b, out bool renamed)
    {
        renamed = false;
        var (sa, sb) = (ClassMechanicsCensus.OrderedSkills(a), ClassMechanicsCensus.OrderedSkills(b));
        if (sa.Count == 0 || sa.Count != sb.Count)
            return false;
        static bool Same(double? x, double? y) => x == null || y == null || x == y;
        for (var i = 0; i < sa.Count; i++)
        {
            var (x, y) = (sa[i], sb[i]);
            if (x.Kind != y.Kind || x.Name.Length == 0 || y.Name.Length == 0 ||
                !Same(x.RankNeeded, y.RankNeeded) || !Same(x.ManaCost?.Value, y.ManaCost?.Value) ||
                !Same(x.CooldownSeconds?.Value, y.CooldownSeconds?.Value))
                return false;
            if (NameKey(x.Name) != NameKey(y.Name))
                renamed = true;
        }
        return true;
    }

    private static string NameKey(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Every skill and passive in page order: kind, name, rank, mana, cooldown and the description text.</summary>
    public static string StrictSignature(WikiClassRecord r)
    {
        var skills = ClassMechanicsCensus.OrderedSkills(r);
        if (skills.Count == 0)
            return "";
        var sb = new StringBuilder(ClassMechanicsCensus.Signature(r));
        foreach (var s in skills)
            sb.Append('\n').Append(SpaceRegex().Replace(s.Description ?? "", " ").Trim().ToLowerInvariant());
        return sb.ToString();
    }

    /// <summary>The note line that says "same skills as", with the target title when the line ends in a list.</summary>
    private static string QuoteFor(WikiClassRecord r, string title)
    {
        var lines = r.Notes.Where(n => n.Contains("same skills as", StringComparison.OrdinalIgnoreCase) &&
                                       !n.Contains("formerly", StringComparison.OrdinalIgnoreCase) &&
                                       !n.Contains("previously", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.Trim()).ToList();
        var line = lines.FirstOrDefault(n => n.Contains(title, StringComparison.OrdinalIgnoreCase))
                   ?? lines.FirstOrDefault(n => n.EndsWith(':')) ?? lines.FirstOrDefault() ?? "This class has the same skills as";
        if (!line.EndsWith(':'))
            return line;
        return line.EndsWith(':') ? $"{line} {title}" : line;
    }

    /// <summary>"[This item has the same skills as the Evolved Dark Caster Class]" in a description (infinite-dark-caster-ac).</summary>
    private static IEnumerable<(string Name, string Quote)> BracketStatements(WikiClassRecord r)
    {
        foreach (Match m in BracketRegex().Matches(r.Description ?? ""))
            yield return (m.Groups["name"].Value.Trim(), m.Value.Trim('[', ']').Trim());
    }

    [GeneratedRegex(@"\[This (?:item|class) has the same skills as (?:the )?(?<name>[^\]]+?)(?: Class)?\.?\]", RegexOptions.IgnoreCase)]
    private static partial Regex BracketRegex();

    [GeneratedRegex(@"\[Duplicate of (?<name>[^\]]+?)(?: Class)?\]", RegexOptions.IgnoreCase)]
    private static partial Regex DuplicateOfRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
