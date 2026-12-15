using System.Text;
using System.Text.Json;

namespace SkuaSim.Core.Data;

/// <summary>Class names seen by the Collector (read only), merged over several gamedata files.</summary>
public sealed record CapturedClassInfo(string Name, int Skills, long CombatHits, List<string> Files);

/// <summary>Rotation class names from Skua's AdvancedSkills.json / UserAdvancedSkills.json (read only).</summary>
public sealed record RotationClassInfo(string Name, List<string> Files);

public sealed class ClassCatalogUpdateOptions
{
    /// <summary>Most HTTP requests this run (robots.txt included). Default 20, never above <see cref="AqwClassCatalogUpdater.HardMaxRequests"/>.</summary>
    public int MaxRequests { get; set; } = 20;
    /// <summary>Names asked on the command line (processed first).</summary>
    public List<string> ClassNames { get; set; } = new();
    /// <summary>Wiki list pages to read (only on explicit request); their entries become requests.</summary>
    public List<string> WikiLists { get; set; } = new();
    /// <summary>Queue the classes captured by the Collector (the default source).</summary>
    public bool IncludeCaptured { get; set; } = true;
    /// <summary>Also fetch every variant of a disambiguation page, not only the first.</summary>
    public bool AllVariants { get; set; }
    /// <summary>Revalidate cached pages (conditional GET) for the requests processed this run.</summary>
    public bool Refresh { get; set; }
    /// <summary>No network at all: rebuild the catalog from the cache.</summary>
    public bool Offline { get; set; }
}

public sealed class ClassCatalogUpdateResult
{
    public int RequestsMade { get; set; }
    public List<string> RequestedUrls { get; set; } = new();
    public string? StopReason { get; set; }
    public int Pending { get; set; }
    public List<string> Log { get; set; } = new();
}

/// <summary>
/// Builds <see cref="AqwClassCatalog"/>: queues the names to look up (captured classes by default), resolves each to
/// wiki pages through the polite <see cref="AqwWikiFetcher"/> (budgeted, cached, resumable), then rebuilds every record
/// from the cache, links it to the rotations and captured classes and computes the coverage table.
/// </summary>
public sealed class AqwClassCatalogUpdater
{
    public const int HardMaxRequests = 50;

    private readonly AqwWikiFetcher _fetcher;
    private readonly Func<string, WikiFetchResult?> _fromCache;

    public AqwClassCatalogUpdater(AqwWikiFetcher fetcher)
    {
        _fetcher = fetcher;
        _fromCache = fetcher.FromCache;
    }

    public async Task<ClassCatalogUpdateResult> UpdateAsync(AqwClassCatalog catalog, ClassCatalogUpdateOptions options,
        IReadOnlyList<CapturedClassInfo> captured, IReadOnlyList<RotationClassInfo> rotations, DateTime nowUtc)
    {
        var result = new ClassCatalogUpdateResult();
        var fetcher = _fetcher;

        // 1. Requests: CLI names, captured classes, then explicit list pages.
        foreach (var name in options.ClassNames)
            AddRequest(catalog, name, "cli", null);
        if (options.IncludeCaptured)
            foreach (var c in captured.Where(c => c.Name != "No Class").OrderBy(c => c.Name, StringComparer.Ordinal))
                AddRequest(catalog, c.Name, "captured", null);

        foreach (var listSlug in options.WikiLists)
        {
            if (!AqwClassNames.IsSafeSlug(listSlug))
            {
                result.Log.Add($"Skipped list '{listSlug}': not a plain wiki page name.");
                continue;
            }
            var page = await Get(fetcher, listSlug, options).ConfigureAwait(false);
            if (page.Html == null)
            {
                result.Log.Add($"List /{listSlug}: {page.Outcome}.");
                continue;
            }
            var entries = AqwWikiClassPage.ListEntries(page.Html);
            // A paginated list (/classes shows at most 50 classes per letter on one page): read its later pages too.
            var pageCount = AqwWikiClassPage.ListPageCount(page.Html);
            var complete = true;
            for (var n = 2; n <= pageCount; n++)
            {
                var more = await Get(fetcher, $"{listSlug}/p/{n}", options).ConfigureAwait(false);
                if (more.Html == null)
                {
                    complete = false;
                    result.Log.Add($"List /{listSlug}/p/{n}: {more.Outcome} (run again to read the rest of the list).");
                    break;
                }
                foreach (var e in AqwWikiClassPage.ListEntries(more.Html))
                    if (entries.All(x => x.Slug != e.Slug))
                        entries.Add(e);
            }
            catalog.Lists.RemoveAll(l => l.Slug == listSlug);
            catalog.Lists.Add(new WikiClassList
            {
                Slug = listSlug, Url = WikiSourceInfo.BaseUrl + "/" + listSlug, FetchedUtc = page.FetchedUtc ?? nowUtc, Entries = entries,
                Attribution = new WikiAttribution { Url = WikiSourceInfo.BaseUrl + "/" + listSlug, RetrievedUtc = page.FetchedUtc ?? nowUtc,
                    PageLicenseText = AqwWikiClassPage.LicenseText(page.Html) }
            });
            foreach (var e in entries)
                AddRequest(catalog, e.Title, "list:" + listSlug, e.Slug);
            result.Log.Add($"List /{listSlug}: {entries.Count} entries queued" + (pageCount > 1 ? $" from {pageCount} pages" : "") +
                (complete ? "." : " (incomplete)."));
        }

        // 2. Resolve requests in a fixed order: CLI, captured, lists; by name inside each.
        if (options.Refresh)
            foreach (var r in catalog.Requests)
                r.Status = ClassRequestStatus.Pending;
        var queue = catalog.Requests.Where(r => r.Status == ClassRequestStatus.Pending)
            .OrderBy(r => OriginRank(r.Origin)).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
        foreach (var request in queue)
        {
            if (fetcher.Stopped)
                break;
            await ResolveAsync(request, fetcher, options, result).ConfigureAwait(false);
        }

        Rebuild(catalog, captured, rotations, nowUtc);
        result.RequestsMade = fetcher.RequestsMade;
        result.RequestedUrls = fetcher.RequestLog.ToList();
        result.StopReason = fetcher.StopReason;
        result.Pending = catalog.Requests.Count(r => r.Status == ClassRequestStatus.Pending);
        return result;
    }

    private static int OriginRank(string origin) => origin == "cli" ? 0 : origin == "captured" ? 1 : 2;

    private static void AddRequest(AqwClassCatalog catalog, string name, string origin, string? slug)
    {
        name = name.Trim();
        if (name.Length == 0)
            return;
        var existing = catalog.Requests.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.Ordinal) && r.Slug == slug);
        if (existing == null)
            catalog.Requests.Add(new ClassRequest { Name = name, Origin = origin, Slug = slug });
        else if (OriginRank(origin) < OriginRank(existing.Origin))
            existing.Origin = origin;
    }

    private static async Task<WikiFetchResult> Get(AqwWikiFetcher fetcher, string slug, ClassCatalogUpdateOptions options)
    {
        if (options.Offline)
            return fetcher.FromCache(slug) ?? new WikiFetchResult(slug, WikiFetchOutcome.BudgetExhausted, null, null);
        return await fetcher.GetPageAsync(slug, options.Refresh).ConfigureAwait(false);
    }

    /// <summary>
    /// Name → page: the exact slug when known, else slugify(name); a disambiguation page leads to its class targets
    /// (first one, or all with AllVariants); a page that is missing or not a class tries "&lt;slug&gt;-class" once.
    /// When the budget runs out the request stays pending and resumes next run from the cache.
    /// </summary>
    private async Task ResolveAsync(ClassRequest request, AqwWikiFetcher fetcher, ClassCatalogUpdateOptions options, ClassCatalogUpdateResult result)
    {
        var candidates = request.Slug != null
            ? new List<string> { request.Slug }
            : new List<string> { AqwClassNames.Slugify(request.Name), AqwClassNames.Slugify(request.Name) + "-class" };
        candidates = candidates.Where(AqwClassNames.IsSafeSlug).Distinct().ToList();
        if (candidates.Count == 0)
        {
            request.Status = ClassRequestStatus.NotFound;
            request.Note = "the name gives no wiki page name";
            return;
        }

        var sawNotAClass = false;
        foreach (var slug in candidates)
        {
            var page = await Get(fetcher, slug, options).ConfigureAwait(false);
            if (!Visit(request, page, out var pending))
            {
                if (pending)
                    return; // budget / stop / offline without cache: resume later
                continue;
            }
            if (page.Outcome == WikiFetchOutcome.NotFound)
                continue;
            switch (AqwWikiClassPage.Classify(page.Html!))
            {
                case WikiPageKind.ClassPage:
                    request.ResolvedSlugs = [slug];
                    request.Status = ClassRequestStatus.Resolved;
                    request.Note = null;
                    result.Log.Add($"{request.Name} -> /{slug}");
                    return;
                case WikiPageKind.Disambiguation:
                    var targets = AqwWikiClassPage.DisambiguationTargets(page.Html!);
                    var classTargets = targets.Where(t => t.Section?.Contains("Class", StringComparison.OrdinalIgnoreCase) == true).ToList();
                    if (classTargets.Count == 0)
                        classTargets = targets;
                    var resolved = new List<string>();
                    foreach (var target in options.AllVariants ? classTargets : classTargets.Take(1))
                    {
                        var tp = await Get(fetcher, target.Slug, options).ConfigureAwait(false);
                        if (!Visit(request, tp, out var tPending))
                        {
                            if (tPending)
                                return;
                            continue;
                        }
                        if (tp.Html != null && AqwWikiClassPage.Classify(tp.Html) == WikiPageKind.ClassPage)
                            resolved.Add(target.Slug);
                    }
                    if (resolved.Count > 0)
                    {
                        request.ResolvedSlugs = resolved;
                        request.Status = ClassRequestStatus.Resolved;
                        request.Note = $"via disambiguation /{slug}";
                        result.Log.Add($"{request.Name} -> /{slug} -> {string.Join(", ", resolved.Select(s => "/" + s))}");
                        return;
                    }
                    sawNotAClass = true;
                    break;
                default:
                    sawNotAClass = true;
                    break;
            }
        }
        request.Status = sawNotAClass ? ClassRequestStatus.NotAClass : ClassRequestStatus.NotFound;
        request.Note = $"tried {string.Join(", ", candidates.Select(c => "/" + c))}";
        result.Log.Add($"{request.Name}: {request.Status} ({request.Note})");
    }

    /// <summary>Records the visit. False when there is no page to read; <paramref name="pending"/> says whether to retry later.</summary>
    private static bool Visit(ClassRequest request, WikiFetchResult page, out bool pending)
    {
        pending = false;
        switch (page.Outcome)
        {
            case WikiFetchOutcome.BudgetExhausted:
            case WikiFetchOutcome.Stopped:
                if (page.Html == null)
                {
                    pending = true;
                    return false;
                }
                break;
            case WikiFetchOutcome.Disallowed:
                request.Status = ClassRequestStatus.Blocked;
                request.Note = $"robots.txt disallows /{page.Slug}";
                pending = true; // stop this request; it is not retried automatically
                return false;
        }
        if (!request.VisitedSlugs.Contains(page.Slug))
            request.VisitedSlugs.Add(page.Slug);
        return true;
    }

    // ------------------------------------------------------------------ Rebuild from the cache (no network)

    /// <summary>Re-parses every visited page from the cache and recomputes links, divergences and coverage.</summary>
    public void Rebuild(AqwClassCatalog catalog, IReadOnlyList<CapturedClassInfo> captured, IReadOnlyList<RotationClassInfo> rotations, DateTime nowUtc)
    {
        catalog.Classes.Clear();
        catalog.Disambiguations.Clear();
        catalog.OtherPages.Clear();
        catalog.Divergences.Clear();

        var slugs = catalog.Requests.SelectMany(r => r.VisitedSlugs).Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
        foreach (var slug in slugs)
        {
            var page = _fromCache(slug);
            if (page == null)
                continue;
            var url = WikiSourceInfo.BaseUrl + "/" + slug;
            if (page.Outcome == WikiFetchOutcome.NotFound || page.Html == null)
            {
                catalog.OtherPages.Add(new WikiOtherPage { Name = slug, Slug = slug, Url = url, Kind = "not-found" });
                continue;
            }
            var fetched = page.FetchedUtc ?? nowUtc;
            switch (AqwWikiClassPage.Classify(page.Html))
            {
                case WikiPageKind.ClassPage:
                    catalog.Classes.Add(AqwWikiClassPage.ParseClass(page.Html, slug, fetched));
                    break;
                case WikiPageKind.Disambiguation:
                    catalog.Disambiguations.Add(new WikiDisambiguation
                    {
                        Name = AqwWikiClassPage.Title(page.Html) ?? slug, Slug = slug, Url = url, FetchedUtc = fetched,
                        ContentSha256 = AqwWikiClassPage.ContentHash(page.Html), Targets = AqwWikiClassPage.DisambiguationTargets(page.Html),
                        Attribution = new WikiAttribution { Url = url, RetrievedUtc = fetched, PageLicenseText = AqwWikiClassPage.LicenseText(page.Html) }
                    });
                    break;
                default:
                    catalog.OtherPages.Add(new WikiOtherPage
                    {
                        Name = AqwWikiClassPage.Title(page.Html) ?? slug, Slug = slug, Url = url, Kind = "not-a-class",
                        Tags = AqwWikiClassPage.Tags(page.Html)
                    });
                    break;
            }
        }

        var fetchedSlugs = catalog.Classes.Select(c => c.Slug).ToHashSet(StringComparer.Ordinal);
        foreach (var d in catalog.Disambiguations)
            foreach (var t in d.Targets)
                t.Fetched = fetchedSlugs.Contains(t.Slug);
        foreach (var record in catalog.Classes)
        {
            foreach (var r in record.SameSkillsAs.Concat(record.SimilarSkillsAs))
                r.Fetched = fetchedSlugs.Contains(r.Slug);
            // Variants: the other class targets of any disambiguation page that lists this page.
            record.Variants = catalog.Disambiguations
                .Where(d => d.Targets.Any(t => t.Slug == record.Slug))
                .SelectMany(d => d.Targets.Where(t => t.Slug != record.Slug && t.Section?.Contains("Class", StringComparison.OrdinalIgnoreCase) == true))
                .GroupBy(t => t.Slug).Select(g => g.First()).ToList();
            record.RequestedAs = catalog.Requests.Where(r => r.ResolvedSlugs.Contains(record.Slug)).Select(r => r.Name)
                .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        Link(catalog, captured, rotations);
        AqwClassClones.Apply(catalog);
        catalog.ResetLookup();
        catalog.Coverage = BuildCoverage(catalog, captured, rotations);
        catalog.UpdatedUtc = nowUtc;
        catalog.SchemaVersion = AqwClassCatalog.CurrentSchemaVersion;
        catalog.Requests = catalog.Requests.OrderBy(r => OriginRank(r.Origin)).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    private static void Link(AqwClassCatalog catalog, IReadOnlyList<CapturedClassInfo> captured, IReadOnlyList<RotationClassInfo> rotations)
    {
        var rotationNames = rotations.Select(r => r.Name).ToList();
        var capturedNames = captured.Select(c => c.Name).ToList();
        foreach (var record in catalog.Classes)
        {
            record.Links = new ClassLinks();
            var (rot, rotTier, rotAmb) = AqwClassNames.Find(record.Name, rotationNames);
            if (rot != null)
            {
                record.Links.AdvancedSkills = new NameLink { Name = rot, Match = rotTier, Files = rotations.First(r => r.Name == rot).Files };
                if (rotTier != "exact")
                    catalog.Divergences.Add(Divergence(rotTier == "case" ? "case-match" : "normalized-match", record.Name, rot, "advanced-skills"));
            }
            else if (rotAmb)
                catalog.Divergences.Add(Divergence("ambiguous", record.Name, string.Join(" | ", rotationNames.Where(n => AqwClassNames.Key(n) == AqwClassNames.Key(record.Name))), "advanced-skills"));

            var (cap, capTier, capAmb) = AqwClassNames.Find(record.Name, capturedNames);
            if (cap != null)
            {
                var info = captured.First(c => c.Name == cap);
                record.Links.Captured = new CapturedClassLink { Name = cap, Match = capTier, Files = info.Files, CapturedSkills = info.Skills, CombatHits = info.CombatHits };
                if (capTier != "exact")
                    catalog.Divergences.Add(Divergence(capTier == "case" ? "case-match" : "normalized-match", record.Name, cap, "captured"));
            }
            else if (capAmb)
                catalog.Divergences.Add(Divergence("ambiguous", record.Name, string.Join(" | ", capturedNames.Where(n => AqwClassNames.Key(n) == AqwClassNames.Key(record.Name))), "captured"));

            foreach (var asked in record.RequestedAs.Where(a => AqwClassNames.Key(a) != AqwClassNames.Key(record.Name)))
                catalog.Divergences.Add(Divergence("request-resolved-elsewhere", record.Name, asked, "request"));
        }
    }

    private static NameDivergence Divergence(string kind, string wiki, string other, string source) => new()
    {
        Kind = kind,
        WikiName = wiki,
        OtherName = other,
        OtherSource = source,
        Note = kind switch
        {
            "ambiguous" => "several names match at the same tier: not linked",
            "request-resolved-elsewhere" => "the requested name led to a page with a different name (check by hand)",
            _ => "linked, but the spelling differs: check it is the same class"
        }
    };

    private static List<ClassCoverageRow> BuildCoverage(AqwClassCatalog catalog, IReadOnlyList<CapturedClassInfo> captured, IReadOnlyList<RotationClassInfo> rotations)
    {
        var rows = new Dictionary<string, ClassCoverageRow>(StringComparer.Ordinal);
        ClassCoverageRow Row(string name)
        {
            var key = AqwClassNames.Key(name);
            if (!rows.TryGetValue(key, out var row))
                rows[key] = row = new ClassCoverageRow { Name = AqwClassNames.SplitVariant(name).BaseName };
            return row;
        }
        foreach (var r in catalog.Classes)
        {
            var row = Row(r.Name);
            row.WikiSlugs.Add(r.Slug);
            row.Wiki = Best(row.Wiki, r.ParseStatus);
            if (r.CloneOfSlug != null && catalog.Classes.FirstOrDefault(c => c.Slug == r.CloneOfSlug) is { } original &&
                AqwClassNames.Key(original.BaseName) != AqwClassNames.Key(r.BaseName))
                row.CloneOf ??= original.BaseName;
        }
        foreach (var rot in rotations)
            Row(rot.Name).RotationName ??= rot.Name;
        foreach (var c in captured.Where(c => c.Name != "No Class"))
        {
            var row = Row(c.Name);
            row.CapturedName ??= c.Name;
            row.CapturedSkills = Math.Max(row.CapturedSkills, c.Skills);
            row.CombatHits = Math.Max(row.CombatHits, c.CombatHits);
        }
        foreach (var req in catalog.Requests.Where(r => r.Status != ClassRequestStatus.Resolved))
        {
            if (!rows.TryGetValue(AqwClassNames.Key(req.Name), out var row) || row.WikiSlugs.Count > 0)
                continue;
            row.Wiki = req.Status;
        }
        return rows.Values.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    private static string Best(string a, string b)
    {
        static int Rank(string s) => s switch { WikiParseStatus.Complete => 3, WikiParseStatus.Partial => 2, WikiParseStatus.Failed => 1, _ => 0 };
        return Rank(b) > Rank(a) ? b : a;
    }

    // ------------------------------------------------------------------ Local inputs (read only)

    /// <summary>
    /// Class names from gamedata files (the Collector's live file and its recovered copies). Opened read-only with full
    /// sharing, since the Collector may be writing; only names and two counts are read; file names (no folders) are kept.
    /// </summary>
    public static List<CapturedClassInfo> ReadCapturedClasses(IEnumerable<string> gameDataPaths, Action<string>? warn = null)
    {
        var merged = new Dictionary<string, CapturedClassInfo>(StringComparer.Ordinal);
        foreach (var path in gameDataPaths.Where(File.Exists))
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                if (!doc.RootElement.TryGetProperty("Classes", out var classes) || classes.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var c in classes.EnumerateObject())
                {
                    var name = c.Name.Trim();
                    if (name.Length == 0)
                        continue;
                    var skills = c.Value.TryGetProperty("Skills", out var s) && s.ValueKind == JsonValueKind.Array ? s.GetArrayLength() : 0;
                    long hits = c.Value.TryGetProperty("Combat", out var combat) && combat.TryGetProperty("Hits", out var h) && h.TryGetInt64(out var hv) ? hv : 0;
                    var file = Path.GetFileName(path);
                    merged[name] = merged.TryGetValue(name, out var old)
                        ? old with { Skills = Math.Max(old.Skills, skills), CombatHits = Math.Max(old.CombatHits, hits), Files = old.Files.Append(file).Distinct().ToList() }
                        : new CapturedClassInfo(name, skills, hits, [file]);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                warn?.Invoke($"Could not read classes from '{Path.GetFileName(path)}': {ex.Message}");
            }
        }
        return merged.Values.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Top-level class keys of Skua's rotation files (read only).</summary>
    public static List<RotationClassInfo> ReadRotationClasses(IEnumerable<string> paths, Action<string>? warn = null)
    {
        var merged = new Dictionary<string, RotationClassInfo>(StringComparer.Ordinal);
        foreach (var path in paths.Where(File.Exists))
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    var name = p.Name.Trim();
                    if (name.Length == 0 || p.Value.ValueKind != JsonValueKind.Object)
                        continue;
                    var file = Path.GetFileName(path);
                    merged[name] = merged.TryGetValue(name, out var old)
                        ? old with { Files = old.Files.Append(file).Distinct().ToList() }
                        : new RotationClassInfo(name, [file]);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                warn?.Invoke($"Could not read rotations from '{Path.GetFileName(path)}': {ex.Message}");
            }
        }
        return merged.Values.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    // ------------------------------------------------------------------ Report

    /// <summary>Markdown coverage report: per class, wiki page / rotation / captured skills / captured combat.</summary>
    public static string CoverageMarkdown(AqwClassCatalog catalog)
    {
        var sb = new StringBuilder();
        var rows = catalog.Coverage;
        sb.AppendLine("# AQW class catalog coverage");
        sb.AppendLine();
        sb.AppendLine($"Updated {catalog.UpdatedUtc:u}. Source: {catalog.Source.Name} ({catalog.Source.Url}), {catalog.Source.LicenseName}, credit: {catalog.Source.CreditLine}.");
        sb.AppendLine();
        sb.AppendLine($"- Classes known: {rows.Count}");
        sb.AppendLine($"- With a wiki page parsed: {rows.Count(r => r.WikiSlugs.Count > 0)} (complete {rows.Count(r => r.Wiki == WikiParseStatus.Complete)}, partial {rows.Count(r => r.Wiki == WikiParseStatus.Partial)}, failed {rows.Count(r => r.Wiki == WikiParseStatus.Failed)})");
        sb.AppendLine($"- With a rotation (AdvancedSkills): {rows.Count(r => r.RotationName != null)}");
        sb.AppendLine($"- Captured: {rows.Count(r => r.CapturedName != null)} (with skills {rows.Count(r => r.CapturedSkills > 0)}, with combat {rows.Count(r => r.CombatHits > 0)})");
        sb.AppendLine($"- Requests pending: {catalog.Requests.Count(r => r.Status == ClassRequestStatus.Pending)}; not found: {catalog.Requests.Count(r => r.Status == ClassRequestStatus.NotFound)}; not a class: {catalog.Requests.Count(r => r.Status == ClassRequestStatus.NotAClass)}; blocked: {catalog.Requests.Count(r => r.Status == ClassRequestStatus.Blocked)}");
        sb.AppendLine();
        if (catalog.Divergences.Count > 0)
        {
            sb.AppendLine("## Name divergences");
            sb.AppendLine();
            foreach (var d in catalog.Divergences)
                sb.AppendLine($"- {d.Kind}: wiki '{d.WikiName}' vs {d.OtherSource} '{d.OtherName}' ({d.Note})");
            sb.AppendLine();
        }
        sb.AppendLine("## Classes");
        sb.AppendLine();
        sb.AppendLine("| Class | Wiki | Pages | Rotation | Captured | Skills | Combat hits | Clone of |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var r in rows)
            sb.AppendLine($"| {r.Name} | {r.Wiki} | {string.Join(", ", r.WikiSlugs)} | {(r.RotationName != null ? "yes" : "-")} | {(r.CapturedName != null ? "yes" : "-")} | {r.CapturedSkills} | {r.CombatHits} | {r.CloneOf ?? "-"} |");
        sb.AppendLine();
        sb.AppendLine("## Clone groups");
        sb.AppendLine();
        sb.AppendLine($"{catalog.CloneGroups.Count} groups, {catalog.CloneGroups.Sum(g => g.Members.Count)} pages " +
                      $"({catalog.CloneGroups.Sum(g => g.Members.Select(m => AqwClassNames.Key(AqwClassNames.SplitVariant(m.Title).BaseName)).Distinct().Count())} base names). " +
                      $"Canonical page: {AqwClassClones.CanonicalRule} (a label, not a claim of which item came first).");
        sb.AppendLine();
        sb.AppendLine("| Canonical | Pages | Members | Evidence |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var g in catalog.CloneGroups)
            sb.AppendLine($"| {g.CanonicalName} | {g.Members.Count} | {string.Join(", ", g.Members.Select(m => m.Title))} | " +
                          $"{g.Evidence.Count(e => e.StartsWith("wiki", StringComparison.Ordinal))} wiki, {g.Evidence.Count(e => e.StartsWith("identical", StringComparison.Ordinal))} identical |");
        sb.AppendLine();
        sb.AppendLine("## Possible clones (not grouped; for review)");
        sb.AppendLine();
        foreach (var p in catalog.PossibleClones)
            sb.AppendLine($"- [{p.Kind}] {string.Join(", ", p.Slugs)}: {p.Reason.Replace("|", "/")}");
        if (catalog.PossibleClones.Count == 0)
            sb.AppendLine("- none");
        return sb.ToString();
    }
}
