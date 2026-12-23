using System.Globalization;
using System.Text;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Data;

/// <summary>Counts of the A1 sentence census, written in the specs file so a reader needs no code to check them.</summary>
public sealed class ClassSpecCensus
{
    public int ClassRecords { get; set; }
    /// <summary>Groups of pages joined by the wiki's "same skills as" links (a page with no link is its own group).</summary>
    public int LinkedGroups { get; set; }
    public int SkillSets { get; set; }
    public int ActiveSkills { get; set; }
    public int Passives { get; set; }
    /// <summary>Sentences split from every page's text (each page counted, also when siblings repeat the text).</summary>
    public int SentencesIn { get; set; }
    /// <summary>Sum of <see cref="SpecSentence.Pages"/> over the file: must equal <see cref="SentencesIn"/>.</summary>
    public int SentencesOut { get; set; }
    /// <summary>Sentence entries in the file (identical text at the same place of sibling pages is one entry).</summary>
    public int SentenceEntries { get; set; }
    public SortedDictionary<string, int> EntriesByStatus { get; set; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> EntriesByField { get; set; } = new(StringComparer.Ordinal);
    /// <summary>The parser round that read the sentences (null: census only, every entry unparsed).</summary>
    public string? ParsedBy { get; set; }
    /// <summary>Mapped entries per parser kind (aura, passive, stacks, overTime, mana, stun); an entry counts once per kind it produced.</summary>
    public SortedDictionary<string, int> MappedByKind { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Partial entries per parser kind (some clauses read, the rest kept in an Unmodelled effect).</summary>
    public SortedDictionary<string, int> PartialByKind { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Entries round 2 (A3) mapped, per kind it produced; <see cref="MappedByKind"/> keeps round 1's counts.</summary>
    public SortedDictionary<string, int> Round2MappedByKind { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Entries round 2 (A3) read in part, per kind.</summary>
    public SortedDictionary<string, int> Round2PartialByKind { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Linked pages whose skill lists differ: split into one set per signature, listed for review.</summary>
    public List<SkillSetMismatch> Mismatches { get; set; } = new();
    /// <summary>Pages with an identical skill signature but no "same skills as" link between them (review hint only).</summary>
    public List<List<string>> UnlinkedSameSignature { get; set; } = new();
    /// <summary>"same skills as" links to pages the catalog does not hold.</summary>
    public List<string> LinksOutsideCatalog { get; set; } = new();
    /// <summary>Source texts whose sentences do not rejoin into the text (must stay empty: nothing dropped).</summary>
    public List<string> RejoinFailures { get; set; } = new();
    /// <summary>Pages the catalog marks partial, with their problems (text the page parser could not place).</summary>
    public List<string> PartialPages { get; set; } = new();
}

public sealed class SkillSetMismatch
{
    /// <summary>Every page of the linked group, ordinal order.</summary>
    public List<string> Pages { get; set; } = new();
    /// <summary>One entry per distinct signature: the pages that share it.</summary>
    public List<List<string>> Variants { get; set; } = new();
    /// <summary>The first difference between the first two variants, readable.</summary>
    public string Difference { get; set; } = "";
}

/// <summary>
/// Stage A1: turns the class catalog into the specs file with every source sentence listed and none read yet.
/// Pages are grouped into skill sets by the wiki's "same skills as" links, kept together only when their skill
/// signatures (kind, name, rank, mana, cooldown per skill, page order) match. Every Description, Notes, passive and
/// Special Effects text is split into sentences with a stable id; identical sentences at the same place of sibling pages
/// become one entry listing the pages. Nothing is dropped: the census checks that every text's sentences rejoin into it
/// and that the sentence count in equals the count out. Output is ordinal-sorted and uses no clock: the same catalog
/// always gives the same file.
/// </summary>
public static class ClassMechanicsCensus
{
    public static ClassSpecsFile Build(AqwClassCatalog catalog)
    {
        var census = new ClassSpecCensus();
        var file = new ClassSpecsFile { CatalogUpdatedUtc = catalog.UpdatedUtc, Census = census };

        var records = new SortedDictionary<string, WikiClassRecord>(StringComparer.Ordinal);
        foreach (var r in catalog.Classes)
            records.TryAdd(r.Slug, r);
        census.ClassRecords = records.Count;

        // Union the "same skills as" links (both directions; links to pages the catalog lacks are listed, not followed).
        var parent = records.Keys.ToDictionary(k => k, k => k, StringComparer.Ordinal);
        string Find(string s) { while (parent[s] != s) s = parent[s] = parent[parent[s]]; return s; }
        var outside = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var r in records.Values)
            foreach (var link in r.SameSkillsAs)
            {
                if (!records.ContainsKey(link.Slug)) { outside.Add($"{r.Slug} -> {link.Slug}"); continue; }
                var (a, b) = (Find(r.Slug), Find(link.Slug));
                if (a != b) { if (string.CompareOrdinal(a, b) < 0) parent[b] = a; else parent[a] = b; }
            }
        census.LinksOutsideCatalog = outside.ToList();

        var groups = records.Keys.GroupBy(Find, StringComparer.Ordinal)
            .Select(g => g.OrderBy(s => s, StringComparer.Ordinal).ToList())
            .OrderBy(g => g[0], StringComparer.Ordinal).ToList();
        census.LinkedGroups = groups.Count;

        var signatureOf = records.ToDictionary(kv => kv.Key, kv => Signature(kv.Value), StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var bySignature = group.GroupBy(s => signatureOf[s], StringComparer.Ordinal)
                .Select(g => g.ToList()).OrderBy(g => g[0], StringComparer.Ordinal).ToList();
            if (bySignature.Count > 1)
                census.Mismatches.Add(new SkillSetMismatch
                {
                    Pages = group,
                    Variants = bySignature,
                    Difference = DescribeDifference(records[bySignature[0][0]], records[bySignature[1][0]])
                });
            foreach (var members in bySignature)
                file.Specs.Add(BuildSpec(members.Select(s => records[s]).ToList(), census));
        }

        // Identical signatures in different linked groups: a hint for the reviewer, never merged automatically.
        census.UnlinkedSameSignature = file.Specs
            .GroupBy(s => signatureOf[s.Members[0].Slug], StringComparer.Ordinal)
            .Where(g => g.Count() > 1 && g.Key.Length > 0)
            .Select(g => g.SelectMany(s => s.Members.Select(m => m.Slug)).OrderBy(s => s, StringComparer.Ordinal).ToList())
            .OrderBy(g => g[0], StringComparer.Ordinal).ToList();

        census.PartialPages = records.Values.Where(r => r.ParseStatus != WikiParseStatus.Complete)
            .Select(r => $"{r.Slug} ({r.ParseStatus}): {string.Join(" | ", r.ParseProblems)}").ToList();

        file.Specs.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        census.SkillSets = file.Specs.Count;
        var all = file.Specs.SelectMany(s => s.Sentences.Concat(s.Skills.SelectMany(k => k.Sentences))).ToList();
        census.SentenceEntries = all.Count;
        census.SentencesOut = all.Sum(s => s.Pages.Count);
        foreach (var s in all)
        {
            census.EntriesByStatus[s.Status] = census.EntriesByStatus.GetValueOrDefault(s.Status) + 1;
            census.EntriesByField[s.Field] = census.EntriesByField.GetValueOrDefault(s.Field) + 1;
        }
        var duplicateIds = all.GroupBy(s => s.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicateIds.Count > 0)
            throw new InvalidOperationException("Sentence id collision: " + string.Join(", ", duplicateIds));
        return file;
    }

    private static ClassSpec BuildSpec(List<WikiClassRecord> members, ClassSpecCensus census)
    {
        var main = members
            .OrderByDescending(r => r.SameSkillsAs.Count(l => members.Any(m => m.Slug == l.Slug)))
            .ThenBy(r => r.VariantMarkers.Count)
            .ThenBy(r => r.Slug, StringComparer.Ordinal).First();
        var spec = new ClassSpec
        {
            Id = main.Slug,
            Name = main.BaseName.Length > 0 ? main.BaseName : main.Name,
            Members = members.Select(r => new ClassSpecMember { Slug = r.Slug, Name = r.Name, Url = r.Url, ContentSha256 = r.ContentSha256 }).ToList()
        };

        // Class-level text, one place per field.
        var place = new SentencePlace(spec.Id, "class", census);
        foreach (var r in members)
        {
            place.Add(r.Slug, "class-description", r.Description);
            place.Add(r.Slug, "special-effects", r.SpecialEffects);
            foreach (var n in r.Notes)
                place.Add(r.Slug, "class-note", n);
        }
        spec.Sentences = place.Sentences;

        var mainSkills = OrderedSkills(main);
        var activeCount = mainSkills.Count(s => s.Kind != "passive");
        var activeIndex = 0;
        for (var i = 0; i < mainSkills.Count; i++)
        {
            var w = mainSkills[i];
            var isPassive = w.Kind == "passive";
            var skill = new SkillSpec
            {
                Name = w.Name,
                Kind = isPassive ? "passive" : "active",
                Slot = !isPassive && activeCount == 5 ? activeIndex : null,
                RankNeeded = w.RankNeeded,
                ManaCost = ToMagnitude(w.ManaCost, "mana", main),
                Cooldown = ToMagnitude(w.CooldownSeconds, "s", main),
                Type = w.Type
            };
            if (!isPassive) activeIndex++;
            if (isPassive) census.Passives++; else census.ActiveSkills++;

            var skillPlace = new SentencePlace(spec.Id, $"skill:{i}:{w.Name}", census);
            foreach (var r in members)
            {
                var ws = OrderedSkills(r)[i]; // same signature => same skill list in the same order
                skillPlace.Add(r.Slug, "description", ws.Description);
                foreach (var n in ws.Notes)
                    skillPlace.Add(r.Slug, "note", n);
            }
            skill.Sentences = skillPlace.Sentences;
            spec.Skills.Add(skill);
        }
        spec.Status = SpecStatusOf(spec);
        return spec;
    }

    /// <summary>complete when every sentence is mapped or hand-checked, partial when some are, else unparsed.</summary>
    public static string SpecStatusOf(ClassSpec spec)
    {
        var all = spec.Sentences.Concat(spec.Skills.SelectMany(s => s.Sentences)).ToList();
        var read = all.Count(s => s.Status != SpecStatus.Unparsed);
        var full = all.Count(s => s.Status is SpecStatus.Mapped or SpecStatus.Hand);
        return all.Count > 0 && full == all.Count ? "complete" : read > 0 ? "partial" : SpecStatus.Unparsed;
    }

    internal static List<WikiSkill> OrderedSkills(WikiClassRecord r) =>
        r.Skills.Concat(r.Passives).OrderBy(s => s.PageIndex).ToList();

    private static Magnitude? ToMagnitude(SourcedNumber? n, string unit, WikiClassRecord page) =>
        n == null ? null : new Magnitude
        {
            Value = n.Value,
            Unit = unit,
            Source = SpecSource.Wiki,
            Url = n.SourceUrl ?? page.Url,
            Quote = n.Raw,
            RetrievedUtc = page.FetchedUtc,
            PageSha = page.ContentSha256
        };

    /// <summary>
    /// Kind, name (letters and digits only, lower case: "Heart Beat" = "Heartbeat"), rank, mana and cooldown of every
    /// skill and passive in page order.
    /// </summary>
    public static string Signature(WikiClassRecord r) =>
        string.Join("\n", OrderedSkills(r).Select(SkillKey));

    private static string SkillKey(WikiSkill s) => string.Join("|",
        s.Kind, new string(s.Name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray()),
        s.RankNeeded?.ToString(CultureInfo.InvariantCulture) ?? "?",
        s.ManaCost?.Value?.ToString(CultureInfo.InvariantCulture) ?? "?",
        s.CooldownSeconds?.Value?.ToString(CultureInfo.InvariantCulture) ?? "?");

    internal static string DescribeDifference(WikiClassRecord a, WikiClassRecord b)
    {
        var (sa, sb) = (OrderedSkills(a), OrderedSkills(b));
        for (var i = 0; i < Math.Max(sa.Count, sb.Count); i++)
        {
            var ka = i < sa.Count ? SkillKey(sa[i]) : "(none)";
            var kb = i < sb.Count ? SkillKey(sb[i]) : "(none)";
            if (ka != kb)
                return $"skill {i}: {a.Slug} [{ka}] vs {b.Slug} [{kb}] (kind|name|rank|mana|cooldown)";
        }
        return "";
    }

    /// <summary>Collects the sentences of one place (class level or one skill) across the member pages.</summary>
    private sealed class SentencePlace(string setId, string place, ClassSpecCensus census)
    {
        private readonly Dictionary<string, SpecSentence> _byKey = new(StringComparer.Ordinal);
        public List<SpecSentence> Sentences { get; } = new();

        public void Add(string page, string field, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            var sentences = SplitSentences(text);
            if (string.Join(" ", sentences) != NormalizeText(text))
                census.RejoinFailures.Add($"{setId} / {place} / {field} @ {page}");
            census.SentencesIn += sentences.Count;
            foreach (var s in sentences)
            {
                var key = field + "\n" + s;
                if (!_byKey.TryGetValue(key, out var entry))
                {
                    entry = new SpecSentence { Id = SentenceId(setId, place + "/" + field, s), Field = field, Text = s };
                    _byKey[key] = entry;
                    Sentences.Add(entry);
                }
                entry.Pages.Add(page); // a page that repeats the sentence here is listed once per repeat
            }
        }
    }

    /// <summary>
    /// "s" + 16 hex digits: two <see cref="StableHash"/> values over the set, the place and the text, so the id is the
    /// same in every process and changes only when one of those does.
    /// </summary>
    public static string SentenceId(string setId, string place, string text)
    {
        var key = setId + "\n" + place + "\n" + text;
        return "s" + StableHash.Of("a\n" + key).ToString("x8", CultureInfo.InvariantCulture) +
               StableHash.Of("b\n" + key).ToString("x8", CultureInfo.InvariantCulture);
    }

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "e.g", "i.e", "vs", "approx", "mr", "mrs", "ms", "dr", "st", "lv", "lvl", "ft"
    };

    /// <summary>
    /// Splits a text into sentences: every line on its own (a leading "- " / "* " bullet mark removed), then at ". ",
    /// "! " or "? " (closing quotes/brackets kept with the sentence) when the next word starts with a capital, a digit or
    /// an opening quote/bracket and the word before is not an abbreviation. Whitespace is collapsed; nothing else changes,
    /// so the sentences joined by spaces equal <see cref="NormalizeText"/> of the input.
    /// </summary>
    public static List<string> SplitSentences(string? text)
    {
        var result = new List<string>();
        foreach (var line in Lines(text))
        {
            var start = 0;
            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] is not ('.' or '!' or '?'))
                    continue;
                var j = i + 1;
                while (j < line.Length && line[j] is ')' or ']' or '"' or '\'' or '”' or '’')
                    j++;
                if (j >= line.Length || line[j] != ' ')
                    continue;
                var k = j + 1;
                if (k >= line.Length)
                    continue;
                var next = line[k];
                if (!(char.IsUpper(next) || char.IsDigit(next) || next is '"' or '(' or '[' or '“' or '\''))
                    continue;
                if (line[i] == '.' && Abbreviations.Contains(WordBefore(line, i)))
                    continue;
                result.Add(line[start..j]);
                start = k;
                i = j;
            }
            if (start < line.Length)
                result.Add(line[start..]);
        }
        return result;
    }

    /// <summary>The text as the census compares it: lines trimmed, bullet marks removed, whitespace collapsed, joined by spaces.</summary>
    public static string NormalizeText(string? text) => string.Join(" ", Lines(text));

    private static IEnumerable<string> Lines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = Collapse(raw);
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
                line = line[2..];
            if (line.Length > 0)
                yield return line;
        }
    }

    private static string WordBefore(string line, int dot)
    {
        var b = dot;
        while (b > 0 && (char.IsLetter(line[b - 1]) || line[b - 1] == '.'))
            b--;
        return line[b..dot];
    }

    private static string Collapse(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var c in s.Trim())
        {
            if (char.IsWhiteSpace(c)) { space = true; continue; }
            if (space) { sb.Append(' '); space = false; }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>A short coverage report of the census (markdown).</summary>
    public static string CoverageMarkdown(ClassSpecsFile file)
    {
        var c = file.Census;
        var sb = new StringBuilder();
        sb.AppendLine(file.Census.ParsedBy == null ? "# AQW class specs: sentence census (stage A1)" : $"# AQW class specs: sentence census and parsers ({file.Census.ParsedBy})");
        sb.AppendLine();
        sb.AppendLine($"Built from the class catalog of {file.CatalogUpdatedUtc:yyyy-MM-dd HH:mm} UTC. Text from the " +
                      $"[{WikiSourceInfo.WikiName}]({WikiSourceInfo.BaseUrl}), {WikiSourceInfo.Credit}, {WikiSourceInfo.License}.");
        sb.AppendLine();
        sb.AppendLine("| Count | Value |");
        sb.AppendLine("|---|---|");
        void Row(string k, object v) => sb.AppendLine($"| {k} | {v} |");
        Row("Class pages", c.ClassRecords);
        Row("Linked groups (\"same skills as\")", c.LinkedGroups);
        Row("Skill sets (specs)", c.SkillSets);
        Row("Signature mismatches (groups split)", c.Mismatches.Count);
        Row("Active skills / passives (one per set)", $"{c.ActiveSkills} / {c.Passives}");
        Row("Sentences in (every page)", c.SentencesIn);
        Row("Sentences out (sum of pages per entry)", c.SentencesOut);
        Row("Sentence entries", c.SentenceEntries);
        foreach (var (k, v) in c.EntriesByStatus) Row($"Entries {k}", v);
        foreach (var (k, v) in c.EntriesByField) Row($"Entries in {k}", v);
        Row("Rejoin failures (must be 0)", c.RejoinFailures.Count);
        Row("Specs complete / partial / unparsed",
            $"{file.Specs.Count(s => s.Status == "complete")} / {file.Specs.Count(s => s.Status == "partial")} / {file.Specs.Count(s => s.Status == SpecStatus.Unparsed)}");
        if (c.ParsedBy != null)
        {
            sb.AppendLine();
            sb.AppendLine($"## Parsed ({c.ParsedBy})");
            sb.AppendLine();
            sb.AppendLine("Entries per kind (an entry counts once under each kind it produced). Partial: some clauses read, the rest kept verbatim in an `unmodelled` effect.");
            sb.AppendLine();
            sb.AppendLine("| Kind | Mapped | Partial |");
            sb.AppendLine("|---|---|---|");
            foreach (var k in c.MappedByKind.Keys.Union(c.PartialByKind.Keys).OrderBy(k => k, StringComparer.Ordinal))
                sb.AppendLine($"| {k} | {c.MappedByKind.GetValueOrDefault(k)} | {c.PartialByKind.GetValueOrDefault(k)} |");
            if (c.Round2MappedByKind.Count + c.Round2PartialByKind.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine($"Read by {ClassMechanicsParser.Round2} (kept in `PendingEffects`, not simulated yet):");
                sb.AppendLine();
                sb.AppendLine("| Kind | Mapped | Partial |");
                sb.AppendLine("|---|---|---|");
                foreach (var k in c.Round2MappedByKind.Keys.Union(c.Round2PartialByKind.Keys).OrderBy(k => k, StringComparer.Ordinal))
                    sb.AppendLine($"| {k} | {c.Round2MappedByKind.GetValueOrDefault(k)} | {c.Round2PartialByKind.GetValueOrDefault(k)} |");
            }
            sb.AppendLine();
            sb.AppendLine("## Mana sentences per skill set");
            sb.AppendLine();
            sb.AppendLine("Every sentence that mentions mana, with its status: what the wiki says about mana gain, regeneration and costs per class.");
            sb.AppendLine();
            foreach (var spec in file.Specs)
            {
                var lines = spec.Sentences.Select(s => (Where: "class", S: s))
                    .Concat(spec.Skills.SelectMany(k => k.Sentences.Select(s => (Where: k.Name, S: s))))
                    .Where(x => x.S.Text.Contains("mana", StringComparison.OrdinalIgnoreCase)).ToList();
                if (lines.Count == 0)
                    continue;
                sb.AppendLine($"- **{spec.Name}** ({spec.Id})");
                foreach (var (where, s) in lines)
                    sb.AppendLine($"  - [{s.Status}] {where}: {s.Text}");
            }
        }
        sb.AppendLine();
        sb.AppendLine("## Signature mismatches");
        sb.AppendLine();
        sb.AppendLine("Pages the wiki links as \"same skills as\" whose skill lists differ (kind, name, rank, mana, cooldown): one set per variant.");
        sb.AppendLine();
        foreach (var m in c.Mismatches)
            sb.AppendLine($"- {string.Join(" / ", m.Variants.Select(v => string.Join(", ", v)))}: {m.Difference}");
        if (c.Mismatches.Count == 0) sb.AppendLine("- none");
        sb.AppendLine();
        sb.AppendLine("## Same signature, not linked (review hint)");
        sb.AppendLine();
        foreach (var g in c.UnlinkedSameSignature) sb.AppendLine("- " + string.Join(", ", g));
        if (c.UnlinkedSameSignature.Count == 0) sb.AppendLine("- none");
        sb.AppendLine();
        sb.AppendLine("## \"Same skills as\" links to pages not in the catalog");
        sb.AppendLine();
        foreach (var l in c.LinksOutsideCatalog) sb.AppendLine("- " + l);
        if (c.LinksOutsideCatalog.Count == 0) sb.AppendLine("- none");
        sb.AppendLine();
        sb.AppendLine("## Partial pages (hand review)");
        sb.AppendLine();
        foreach (var p in c.PartialPages) sb.AppendLine("- " + p);
        if (c.PartialPages.Count == 0) sb.AppendLine("- none");
        if (c.RejoinFailures.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Rejoin failures");
            sb.AppendLine();
            foreach (var f in c.RejoinFailures) sb.AppendLine("- " + f);
        }
        return sb.ToString();
    }
}
