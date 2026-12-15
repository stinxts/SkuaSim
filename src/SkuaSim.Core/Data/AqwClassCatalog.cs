using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkuaSim.Core.Data;

/// <summary>
/// Where a value comes from, in decreasing order of trust (PLAN.md, "Every AQW class", revised 2026-12-09):
/// a captured packet beats the official Design Notes, which beat the AQW Wiki, then a community guide, then a user
/// statement. Phase 0 fills only <see cref="Wiki"/>; later phases add packet values next to the wiki ones and the
/// more trusted source wins.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<DataSourceKind>))]
public enum DataSourceKind
{
    Packet = 0,
    DesignNotes = 1,
    Wiki = 2,
    Guide = 3,
    User = 4
}

/// <summary>
/// Local catalog of AQW classes built from the AQW Wiki (<c>skuasim classes-update</c>, <c>data\aqw_classes.json</c>).
/// Phase 0 of the class plan: what each class page says, kept as text, with no mechanic interpreted. Every record
/// carries the wiki credit (CC BY-SA 3.0). Simulations only read the local file; the network is touched only by the
/// explicit command, a few pages at a time (see <see cref="AqwWikiFetcher"/>).
/// </summary>
public sealed class AqwClassCatalog
{
    /// <summary>
    /// Version of this file's schema. Bump it (and document the change) when a field changes meaning.
    /// 2 (2026-12-14): clone groups (<see cref="CloneGroups"/>, <see cref="PossibleClones"/>,
    /// <see cref="WikiClassRecord.CloneOf"/>). A version-1 file still loads: the new fields start empty and the next
    /// <c>classes-update</c> (also <c>--offline</c>) fills them.
    /// </summary>
    public const int CurrentSchemaVersion = 2;
    public const string DefaultFileName = "aqw_classes.json";
    public const string DefaultCacheFolderName = "aqw_wiki_cache";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public DateTime UpdatedUtc { get; set; }
    public WikiSourceInfo Source { get; set; } = new();

    /// <summary>The source scale, most trusted first, written out so a reader of the file needs no code to know it.</summary>
    public List<DataSourceKind> SourceConfidenceOrder { get; set; } =
        [DataSourceKind.Packet, DataSourceKind.DesignNotes, DataSourceKind.Wiki, DataSourceKind.Guide, DataSourceKind.User];

    /// <summary>How names are matched between the wiki, AdvancedSkills.json and the captured data (documentation).</summary>
    public string NameMatching { get; set; } = AqwClassNames.MatchingRules;

    /// <summary>What the user asked for and how far each request got (resumable: pending requests run next time).</summary>
    public List<ClassRequest> Requests { get; set; } = new();

    /// <summary>Class pages, one per wiki page (variants such as "(AC)" / "(Merge)" are separate pages), by slug.</summary>
    public List<WikiClassRecord> Classes { get; set; } = new();

    /// <summary>Disambiguation pages met while resolving a name (e.g. "ArchPaladin usually refers to: …").</summary>
    public List<WikiDisambiguation> Disambiguations { get; set; } = new();

    /// <summary>Pages fetched that are neither a class page nor a disambiguation (kept so nothing is silently dropped).</summary>
    public List<WikiOtherPage> OtherPages { get; set; } = new();

    /// <summary>Wiki list pages fetched with <c>--wiki-list</c> (only on explicit request).</summary>
    public List<WikiClassList> Lists { get; set; } = new();

    /// <summary>Names that match only after normalization, or that match more than one record: never linked silently.</summary>
    public List<NameDivergence> Divergences { get; set; } = new();

    /// <summary>One row per class known by any source: wiki page, rotation, captured class, captured combat.</summary>
    public List<ClassCoverageRow> Coverage { get; set; } = new();

    /// <summary>Pages that are the same class (see <see cref="AqwClassClones"/>), largest group first.</summary>
    public List<ClassCloneGroup> CloneGroups { get; set; } = new();

    /// <summary>Uncertain matches, for a human only: never used to share data between classes.</summary>
    public List<PossibleClone> PossibleClones { get; set; } = new();

    // ------------------------------------------------------------------ Clone lookup (no network, no state change)

    private Dictionary<string, List<WikiClassRecord>>? _byKey;

    /// <summary>Forgets the name index (call after <see cref="Classes"/> changes).</summary>
    internal void ResetLookup() => _byKey = null;

    /// <summary>
    /// The class pages a name refers to: an exact page title first ("ArchPaladin (AC)"), else every page whose base name
    /// matches by <see cref="AqwClassNames.Key"/> ("ArchPaladin" = both its AC and 0 AC pages). Empty when unknown.
    /// </summary>
    public IReadOnlyList<WikiClassRecord> PagesNamed(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return [];
        var exact = Classes.Where(c => string.Equals(c.Name, name.Trim(), StringComparison.Ordinal)).ToList();
        if (exact.Count > 0)
            return exact;
        _byKey ??= Classes.GroupBy(c => AqwClassNames.Key(c.BaseName), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Slug, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        return _byKey.TryGetValue(AqwClassNames.Key(name), out var list) ? list : [];
    }

    /// <summary>
    /// The canonical page of the class a name refers to: the page itself when it is no clone, else its group's
    /// canonical page. Null when the name is unknown, or when its pages belong to different classes (e.g. "Warrior" =
    /// "Warrior (Class)" and "Warrior (Rare)" if their skills differ): ambiguous names are never resolved by guessing.
    /// </summary>
    public WikiClassRecord? CanonicalPageOf(string? name)
    {
        var canonical = PagesNamed(name).Select(p => p.CloneOfSlug ?? p.Slug).Distinct(StringComparer.Ordinal).ToList();
        return canonical.Count == 1 ? Classes.FirstOrDefault(c => c.Slug == canonical[0]) : null;
    }

    /// <summary>
    /// The class name (base name, no variant markers) the simulator should look up for <paramref name="name"/>:
    /// "Acolyte" gives the base name of its group's canonical page. Null when unknown or ambiguous
    /// (<see cref="CanonicalPageOf"/>); a class with no clone gives its own base name.
    /// </summary>
    public string? OriginalOf(string? name) => CanonicalPageOf(name)?.BaseName;

    /// <summary>
    /// Every base name of the clone group of <paramref name="name"/>, canonical first, then ordinal: the names to try
    /// in turn when looking for a rotation or captured data. Empty when unknown or ambiguous.
    /// </summary>
    public IReadOnlyList<string> CloneNamesOf(string? name)
    {
        var canonical = CanonicalPageOf(name);
        if (canonical == null)
            return [];
        var names = Classes.Where(c => c.Slug == canonical.Slug || c.CloneOfSlug == canonical.Slug)
            .Select(c => c.BaseName).Where(n => n != canonical.BaseName).Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal).ToList();
        return [canonical.BaseName, .. names];
    }

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static AqwClassCatalog? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try { return JsonSerializer.Deserialize<AqwClassCatalog>(File.ReadAllText(path), JsonOptions); }
        catch (JsonException) { return null; }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>The site, its licence and the credit every record repeats.</summary>
public sealed class WikiSourceInfo
{
    public const string WikiName = "AQW Wiki (AQWorlds Wiki)";
    public const string BaseUrl = "https://aqwwiki.wikidot.com";
    public const string Credit = "AQW Wiki contributors";
    public const string License = "CC BY-SA 3.0";
    public const string LicenseUrl = "https://creativecommons.org/licenses/by-sa/3.0/";

    public string Name { get; set; } = WikiName;
    public string Url { get; set; } = BaseUrl;
    public string CreditLine { get; set; } = Credit;
    public string LicenseName { get; set; } = License;
    public string LicenseLink { get; set; } = LicenseUrl;
    public string Note { get; set; } =
        "Text in this catalog is copied from the AQW Wiki and stays under its licence; each record links its page.";
}

/// <summary>Credit for one page, as CC BY-SA 3.0 asks: who, which licence, where, and when it was copied.</summary>
public sealed class WikiAttribution
{
    public string Credit { get; set; } = WikiSourceInfo.Credit;
    public string License { get; set; } = WikiSourceInfo.License;
    public string LicenseUrl { get; set; } = WikiSourceInfo.LicenseUrl;
    public string Url { get; set; } = "";
    public DateTime RetrievedUtc { get; set; }

    /// <summary>The licence text the page itself shows (license-area), to notice if a page is ever licensed otherwise.</summary>
    public string? PageLicenseText { get; set; }

    /// <summary>The page's own "Thanks to …" line naming its wiki contributors, verbatim, when it has one.</summary>
    public string? PageThanks { get; set; }
}

/// <summary>A number the page states explicitly ("15 Mana", "0.2 Seconds", "105%"), with the text it came from.</summary>
public sealed class SourcedNumber
{
    /// <summary>Null when the text holds no single plain number: the raw text is then the only truth.</summary>
    public double? Value { get; set; }
    public string Unit { get; set; } = "";
    public string Raw { get; set; } = "";
    public DataSourceKind Source { get; set; } = DataSourceKind.Wiki;
    public string? SourceUrl { get; set; }
}

/// <summary>A bold "Label:" on the page and everything after it up to the next label, as plain text.</summary>
public sealed class WikiField
{
    public string Label { get; set; } = "";
    public string Raw { get; set; } = "";
}

/// <summary>Text the parser did not understand. Kept verbatim, never dropped.</summary>
public sealed class UnparsedText
{
    /// <summary>Where it was: "header", "skill:&lt;name&gt;", "trailer", "skills".</summary>
    public string Where { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Text { get; set; } = "";
}

/// <summary>A link to another wiki page.</summary>
public sealed class WikiPageRef
{
    public string Title { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>For disambiguation targets: the section heading the link is under ("Classes", "Armors"…).</summary>
    public string? Section { get; set; }
    /// <summary>Whether this run's catalog holds the page (only the first class variant is fetched by default).</summary>
    public bool Fetched { get; set; }
}

/// <summary>A link to an official aq.com Design Notes post found on the page.</summary>
public sealed class DesignNotesLink
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}

/// <summary>
/// One class page. Text fields are verbatim; the only numbers parsed are the ones the page states as fields (rank,
/// mana, cooldown, weapon damage). Phase 1 reads <see cref="WikiSkill.Description"/> and <see cref="WikiSkill.Notes"/>
/// to build the effect model; nothing here interprets them.
/// </summary>
public sealed class WikiClassRecord
{
    /// <summary>Page title, e.g. "Chrono ShadowHunter" or "Blaze Binder (AC)".</summary>
    public string Name { get; set; } = "";
    /// <summary>The title without trailing "(…)" variant markers, e.g. "Blaze Binder"; the name used to link.</summary>
    public string BaseName { get; set; } = "";
    /// <summary>The trailing "(…)" markers of the title, e.g. ["AC"] or ["Class", "0 AC"].</summary>
    public List<string> VariantMarkers { get; set; } = new();
    public string Slug { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime FetchedUtc { get; set; }
    /// <summary>SHA-256 (hex) of the page-content block, to notice when the wiki page changes.</summary>
    public string ContentSha256 { get; set; } = "";
    /// <summary>complete | partial | failed (see <see cref="WikiParseStatus"/>).</summary>
    public string ParseStatus { get; set; } = "";
    public List<string> ParseProblems { get; set; } = new();
    public WikiAttribution Attribution { get; set; } = new();

    /// <summary>The page's wiki tags (e.g. "class", "ac", "nr10p" = no rank 10 passive, "luck-hybrid").</summary>
    public List<string> Tags { get; set; } = new();
    /// <summary>Image-tag icons shown at the top of the page (e.g. "aclarge", "legendlarge").</summary>
    public List<string> ImageTags { get; set; } = new();

    /// <summary>Every bold label above the skills (Locations, Price, Sellback, Weapon Damage, Description, Stat Model, Special Effects…).</summary>
    public List<WikiField> Fields { get; set; } = new();
    public SourcedNumber? WeaponDamagePercent { get; set; }
    public SourcedNumber? WeaponSpeed { get; set; }
    public string? Description { get; set; }
    public string? StatModel { get; set; }
    public string? SpecialEffects { get; set; }

    /// <summary>Active skills in page order (auto attack first when the page lists it).</summary>
    public List<WikiSkill> Skills { get; set; } = new();
    /// <summary>Passives ("Type: Passive Ability") in page order.</summary>
    public List<WikiSkill> Passives { get; set; } = new();
    /// <summary>True when a passive needs rank 10; false when none does (the wiki tag "nr10p" says the same).</summary>
    public bool HasRank10Passive { get; set; }

    /// <summary>The page's "Notes:" bullets, verbatim; nested bullets are indented by two spaces per level.</summary>
    public List<string> Notes { get; set; } = new();
    /// <summary>Pages the wiki says have "the same skills as" this one: one skill spec serves them all.</summary>
    public List<WikiPageRef> SameSkillsAs { get; set; } = new();
    /// <summary>Pages the wiki says have "similar skills": related, not the same spec.</summary>
    public List<WikiPageRef> SimilarSkillsAs { get; set; } = new();
    /// <summary>Other pages of the same class (from the disambiguation page that led here).</summary>
    public List<WikiPageRef> Variants { get; set; } = new();
    /// <summary>Official Design Notes posts linked from the page (higher confidence than the wiki: read them in Phase 1).</summary>
    public List<DesignNotesLink> DesignNotes { get; set; } = new();

    public List<UnparsedText> Unparsed { get; set; } = new();

    /// <summary>
    /// Releases shown as tabs above the skills (e.g. Dark BattleMage Seasonal / 2014 / 2013): each tab holds only its
    /// shop fields (Location, Price, Sellback, Note…) and every release shares the page's one skill list. The first tab
    /// (the current release) also fills the record's own header fields. Empty for pages without such tabs.
    /// </summary>
    public List<WikiRelease> Releases { get; set; } = new();

    /// <summary>Names that asked for this page (captured class names, CLI names, list entries).</summary>
    public List<string> RequestedAs { get; set; } = new();
    public ClassLinks Links { get; set; } = new();

    /// <summary>
    /// Name of the canonical page of this page's clone group (<see cref="AqwClassCatalog.CloneGroups"/>); null when the
    /// page is the canonical one or has no clone. Set only from the wiki's words or identical parsed skills.
    /// </summary>
    public string? CloneOf { get; set; }
    public string? CloneOfSlug { get; set; }
    /// <summary>Why this page is grouped: <c>wiki (&lt;page&gt;): "&lt;quote&gt;"</c> or <c>identical skills: a = b</c>.</summary>
    public List<string> CloneEvidence { get; set; } = new();
}

/// <summary>One skill or passive block of a class page.</summary>
/// <summary>One release tab of a class page: its tab title and its bold-label fields, verbatim.</summary>
public sealed class WikiRelease
{
    public string Name { get; set; } = "";
    public List<WikiField> Fields { get; set; } = new();
}

public sealed class WikiSkill
{
    /// <summary>0-based position among the page's skill blocks (actives and passives together, page order).</summary>
    public int PageIndex { get; set; }
    public string Name { get; set; } = "";
    /// <summary>"active" or "passive" (from "Type: Passive Ability").</summary>
    public string Kind { get; set; } = "active";
    /// <summary>The skill icon file name (e.g. "cssa1.png"), when the page shows one.</summary>
    public string? IconFile { get; set; }
    /// <summary>Every bold label of the block, verbatim, in page order.</summary>
    public List<WikiField> Fields { get; set; } = new();
    public int? RankNeeded { get; set; }
    public SourcedNumber? ManaCost { get; set; }
    public SourcedNumber? CooldownSeconds { get; set; }
    public string? Type { get; set; }
    public string? Range { get; set; }
    /// <summary>Description text; paragraphs after the label are joined with "\n".</summary>
    public string? Description { get; set; }
    /// <summary>"Notes:" bullets and any inline "Note:" text, verbatim.</summary>
    public List<string> Notes { get; set; } = new();
    /// <summary>
    /// Damage / effect magnitude. Always null in Phase 0: the wiki states damage in words ("heavy damage", "a DoT"),
    /// and an unknown magnitude must stay unknown (never 0, never a made-up number) until a packet or Design Notes
    /// gives it.
    /// </summary>
    public SourcedNumber? Magnitude { get; set; }
    public List<UnparsedText> Unparsed { get; set; } = new();
}

public sealed class WikiDisambiguation
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime FetchedUtc { get; set; }
    public string ContentSha256 { get; set; } = "";
    public List<WikiPageRef> Targets { get; set; } = new();
    public WikiAttribution Attribution { get; set; } = new();
}

public sealed class WikiOtherPage
{
    public string Name { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>"not-a-class" (exists, no skills block) or "not-found" (the wiki has no such page).</summary>
    public string Kind { get; set; } = "";
    public List<string> Tags { get; set; } = new();
}

public sealed class WikiClassList
{
    public string Slug { get; set; } = "";
    public string Url { get; set; } = "";
    public DateTime FetchedUtc { get; set; }
    public List<WikiPageRef> Entries { get; set; } = new();
    public WikiAttribution Attribution { get; set; } = new();
}

/// <summary>A class the user (or the captured data) asked for, and how far resolving it got.</summary>
public sealed class ClassRequest
{
    public string Name { get; set; } = "";
    /// <summary>"cli", "captured" or "list:&lt;slug&gt;".</summary>
    public string Origin { get; set; } = "";
    /// <summary>The exact slug when known (list entries); else slugs are derived from the name.</summary>
    public string? Slug { get; set; }
    /// <summary>pending | resolved | not-found | not-a-class | blocked (see <see cref="ClassRequestStatus"/>).</summary>
    public string Status { get; set; } = ClassRequestStatus.Pending;
    /// <summary>Every page visited for this request, in order (cached pages are reused on later runs).</summary>
    public List<string> VisitedSlugs { get; set; } = new();
    /// <summary>The class pages this request ended on.</summary>
    public List<string> ResolvedSlugs { get; set; } = new();
    public string? Note { get; set; }
}

public static class ClassRequestStatus
{
    public const string Pending = "pending";
    public const string Resolved = "resolved";
    public const string NotFound = "not-found";
    public const string NotAClass = "not-a-class";
    public const string Blocked = "blocked";
}

public static class WikiParseStatus
{
    /// <summary>Every skill block had a name, rank, type and description; nothing left unparsed.</summary>
    public const string Complete = "complete";
    /// <summary>Skills were found but some text was not understood or an expected field is missing (see ParseProblems).</summary>
    public const string Partial = "partial";
    /// <summary>The page looks like a class page but no skill could be read.</summary>
    public const string Failed = "failed";
}

/// <summary>Where this class appears outside the wiki.</summary>
public sealed class ClassLinks
{
    /// <summary>The class key in AdvancedSkills.json / UserAdvancedSkills.json (Skua's rotations), when one matches.</summary>
    public NameLink? AdvancedSkills { get; set; }
    /// <summary>The class name in the Collector's captured data (gamedata.json and recovered copies), when one matches.</summary>
    public CapturedClassLink? Captured { get; set; }
}

public class NameLink
{
    public string Name { get; set; } = "";
    /// <summary>"exact", "case" (only letter case differs) or "normalized" (see <see cref="AqwClassNames.MatchingRules"/>).</summary>
    public string Match { get; set; } = "";
    /// <summary>The file names (no folders) the name was found in.</summary>
    public List<string> Files { get; set; } = new();
}

public sealed class CapturedClassLink : NameLink
{
    /// <summary>Skills captured from sAct (0 when the class was only seen, not played with the updated collector).</summary>
    public int CapturedSkills { get; set; }
    /// <summary>Hits in the captured combat stats (0 = no combat sample).</summary>
    public long CombatHits { get; set; }
}

public sealed class NameDivergence
{
    /// <summary>"normalized-match", "ambiguous", "request-resolved-elsewhere".</summary>
    public string Kind { get; set; } = "";
    public string WikiName { get; set; } = "";
    public string OtherName { get; set; } = "";
    /// <summary>"advanced-skills", "captured" or "request".</summary>
    public string OtherSource { get; set; } = "";
    public string Note { get; set; } = "";
}

public sealed class ClassCoverageRow
{
    public string Name { get; set; } = "";
    public List<string> WikiSlugs { get; set; } = new();
    /// <summary>Best parse status among the class's wiki pages, or "none" / "pending" / "not-found".</summary>
    public string Wiki { get; set; } = "none";
    public string? RotationName { get; set; }
    public string? CapturedName { get; set; }
    public int CapturedSkills { get; set; }
    public long CombatHits { get; set; }
    /// <summary>Base name of the canonical class when this class is a clone of another base name, else null.</summary>
    public string? CloneOf { get; set; }
}
