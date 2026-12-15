using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

/// <summary>What kind of wiki page a downloaded HTML is.</summary>
public enum WikiPageKind
{
    ClassPage,
    Disambiguation,
    ListPage,
    NotAClass,
    NotFound
}

/// <summary>
/// Parser for AQW Wiki (Wikidot) pages, written against real pages (fixtures in tests\SkuaSim.Core.Tests\Fixtures\AqwWiki).
/// Layout of a class page, inside <c>&lt;div id="page-content"&gt;</c>:
/// <list type="bullet">
/// <item>header: bold labels ("<c>&lt;strong&gt;Weapon Damage:&lt;/strong&gt; 105%, 0.15 speed&lt;br /&gt;</c>"), some followed by
/// <c>&lt;ul&gt;</c> lists (Locations, Price, Special Effects);</item>
/// <item><c>&lt;div class="skills"&gt;</c> with one <c>&lt;div class="collapsible-block-content"&gt;</c> per skill: an underlined bold
/// title, then bold labels (Rank Needed, Mana Cost, Cooldown, Type, Range, Description, Notes/Note);</item>
/// <item>trailer: "Notes:" bullets (Design Notes links, "same skills as"), a male/female image tabview, "Thanks to …".</item>
/// </list>
/// Nothing is interpreted: text stays text, and what is not recognized goes to <c>Unparsed</c>.
/// </summary>
public static partial class AqwWikiClassPage
{
    // ------------------------------------------------------------------ Page-level helpers

    public static WikiPageKind Classify(string html)
    {
        var content = ExtractPageContent(html);
        if (content == null)
            return WikiPageKind.NotFound;
        if (Tags(html).Contains("disambiguation", StringComparer.OrdinalIgnoreCase) ||
            content.Contains("usually refers to:", StringComparison.OrdinalIgnoreCase))
            return WikiPageKind.Disambiguation;
        if (content.Contains("class=\"skills\"", StringComparison.Ordinal) || LabelRegex().Matches(content).Any(m => Clean(m.Groups[1].Value) == "Skills"))
            return WikiPageKind.ClassPage;
        if (content.Contains("does not exist", StringComparison.OrdinalIgnoreCase) && content.Length < 2000)
            return WikiPageKind.NotFound;
        if (content.Contains("list-pages-box", StringComparison.Ordinal))
            return WikiPageKind.ListPage;
        return WikiPageKind.NotAClass;
    }

    /// <summary>The inner HTML of <c>&lt;div id="page-content"&gt;</c>, or null when the page has none.</summary>
    public static string? ExtractPageContent(string html)
    {
        var start = html.IndexOf("<div id=\"page-content\"", StringComparison.Ordinal);
        if (start < 0)
            return null;
        var (inner, _) = BalancedDivInner(html, start);
        return inner;
    }

    /// <summary>SHA-256 (lower-case hex) of the page-content block: ads and tokens around it do not change it.</summary>
    public static string ContentHash(string html)
    {
        var content = ExtractPageContent(html) ?? "";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content.Replace("\r\n", "\n"))));
    }

    public static string? Title(string html)
    {
        var m = PageTitleRegex().Match(html);
        return m.Success ? Clean(m.Groups[1].Value) : null;
    }

    public static List<string> Tags(string html)
    {
        var start = html.IndexOf("<div class=\"page-tags\"", StringComparison.Ordinal);
        if (start < 0)
            return new();
        var (inner, _) = BalancedDivInner(html, start);
        return TagLinkRegex().Matches(inner ?? "").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).Distinct().ToList();
    }

    /// <summary>The page's licence line ("Creative Commons Attribution-ShareAlike 3.0 License").</summary>
    public static string? LicenseText(string html)
    {
        var start = html.IndexOf("<div id=\"license-area\"", StringComparison.Ordinal);
        if (start < 0)
            return null;
        var (inner, _) = BalancedDivInner(html, start);
        // One line: the licence block wraps its text over several source lines.
        var text = string.Join(' ', Clean(StripTags(inner ?? "")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return text.Length == 0 ? null : text;
    }

    // ------------------------------------------------------------------ Disambiguation and list pages

    /// <summary>Targets of a disambiguation page, with the h2 section each link is under.</summary>
    public static List<WikiPageRef> DisambiguationTargets(string html)
    {
        var content = ExtractPageContent(html) ?? "";
        var refs = new List<WikiPageRef>();
        string? section = null;
        foreach (Match m in HeadingOrLinkRegex().Matches(content))
        {
            if (m.Groups["h"].Success)
            {
                section = Clean(StripTags(m.Groups["h"].Value));
                continue;
            }
            if (ToRef(m.Groups["href"].Value, m.Groups["text"].Value) is { } r)
            {
                r.Section = section;
                refs.Add(r);
            }
        }
        return refs;
    }

    /// <summary>
    /// How many pages a paginated list has, from its pager ("page 1 of 2" on /classes, whose per-letter boxes show at
    /// most 50 entries each); 1 when the page has no pager.
    /// </summary>
    public static int ListPageCount(string html)
    {
        var m = PagerRegex().Match(html);
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) && n > 1 ? Math.Min(n, 99) : 1;
    }

    [GeneratedRegex(@"<span class=""pager-no"">page \d+ of (\d+)</span>")]
    private static partial Regex PagerRegex();

    /// <summary>Entries of a list page (inside its list-pages-box, else the whole page content).</summary>
    public static List<WikiPageRef> ListEntries(string html)
    {
        var content = ExtractPageContent(html) ?? "";
        // A list may hold several boxes (/classes: one per letter, the first one empty); read them all.
        var boxes = new System.Text.StringBuilder();
        for (var box = content.IndexOf("<div class=\"list-pages-box\"", StringComparison.Ordinal); box >= 0;)
        {
            var (inner, end) = BalancedDivInner(content, box);
            if (inner == null)
                break;
            boxes.Append(inner).Append('\n');
            box = content.IndexOf("<div class=\"list-pages-box\"", end, StringComparison.Ordinal);
        }
        if (boxes.Length > 0)
            content = boxes.ToString();
        return AnchorRegex().Matches(content)
            .Select(m => ToRef(m.Groups["href"].Value, m.Groups["text"].Value))
            .OfType<WikiPageRef>()
            .GroupBy(r => r.Slug).Select(g => g.First())
            .ToList();
    }

    // ------------------------------------------------------------------ Class page

    /// <summary>Parses a class page. <paramref name="slug"/> and <paramref name="fetchedUtc"/> come from the cache.</summary>
    public static WikiClassRecord ParseClass(string html, string slug, DateTime fetchedUtc)
    {
        var url = WikiSourceInfo.BaseUrl + "/" + slug;
        var title = Title(html) ?? slug;
        var (baseName, markers) = AqwClassNames.SplitVariant(title);
        var content = ExtractPageContent(html) ?? "";
        var record = new WikiClassRecord
        {
            Name = title,
            BaseName = baseName,
            VariantMarkers = markers,
            Slug = slug,
            Url = url,
            FetchedUtc = fetchedUtc,
            ContentSha256 = ContentHash(html),
            Tags = Tags(html),
            Attribution = new WikiAttribution { Url = url, RetrievedUtc = fetchedUtc, PageLicenseText = LicenseText(html) }
        };

        // Split the content: header | skills div | trailer.
        var skillsStart = content.IndexOf("<div class=\"skills\"", StringComparison.Ordinal);
        string header, skillsHtml, trailer;
        if (skillsStart >= 0)
        {
            var (inner, end) = BalancedDivInner(content, skillsStart);
            header = content[..skillsStart];
            skillsHtml = inner ?? "";
            trailer = end < content.Length ? content[end..] : "";
        }
        else if (LegacySkillBlocks(content) is { } legacy)
        {
            // Older pages (e.g. Classic Legion DoomKnight): the same skill blocks follow the "Skills:" label with no wrapper div.
            header = content[..legacy.Start];
            skillsHtml = content[legacy.Start..legacy.End];
            trailer = content[legacy.End..];
        }
        else
        {
            header = content;
            skillsHtml = "";
            trailer = "";
            record.ParseProblems.Add("no <div class=\"skills\"> block");
        }

        // Image tags and design-notes links anywhere on the page.
        record.ImageTags = ImageTagRegex().Matches(header).Select(m => m.Groups[1].Value).Distinct().ToList();
        foreach (Match m in AnchorRegex().Matches(content))
        {
            var href = WebUtility.HtmlDecode(m.Groups["href"].Value);
            if (href.Contains("aq.com/gamedesignnotes", StringComparison.OrdinalIgnoreCase) && record.DesignNotes.All(d => d.Url != href))
                record.DesignNotes.Add(new DesignNotesLink { Title = Clean(StripTags(m.Groups["text"].Value)), Url = href });
        }

        header = ExtractReleases(header, record);
        ParseHeader(header, record);
        ParseSkills(skillsHtml, record);
        ParseTrailer(trailer, record);

        record.HasRank10Passive = record.Passives.Any(p => p.RankNeeded == 10);
        var expectedMissing = record.Skills.Concat(record.Passives)
            .Where(s => s.RankNeeded == null || s.Type == null || s.Description == null)
            .Select(s => s.Name).ToList();
        if (expectedMissing.Count > 0)
            record.ParseProblems.Add("missing Rank Needed / Type / Description in: " + string.Join(", ", expectedMissing));
        var anyUnparsed = record.Unparsed.Count > 0 || record.Skills.Concat(record.Passives).Any(s => s.Unparsed.Count > 0);
        if (anyUnparsed)
            record.ParseProblems.Add("some text was not understood (see Unparsed)");
        record.ParseStatus = record.Skills.Count == 0 && record.Passives.Count == 0 ? WikiParseStatus.Failed
            : record.ParseProblems.Count == 0 ? WikiParseStatus.Complete
            : WikiParseStatus.Partial;
        return record;
    }

    private static readonly string[] HeaderLabels =
        ["Location", "Locations", "Price", "Sellback", "Starting Weapon", "Alpha Starting Weapon", "Weapon Damage", "Description", "Stat Model", "Stat Mode", "Tank Melee", "Special Effects", "Special Effect", "Special Skills", "Skills",
         "Rarity", "Base Level", "Required Reputation", "Required Level", "Required Rank", "Note", "Notes"];

    private static void ParseHeader(string header, WikiClassRecord record)
    {
        var (preamble, fields) = Fields(LinesOf(header));
        // Lines made only of image-tag icons ("[aclarge]") are already in ImageTags.
        foreach (var line in preamble.Where(l => !OnlyImageTagsRegex().IsMatch(l)))
            record.Unparsed.Add(new UnparsedText { Where = "header", Reason = "text before the first label", Text = line });
        foreach (var f in fields)
        {
            if (f.Label == "Skills")
            {
                if (f.Raw.Length > 0)
                    record.Unparsed.Add(new UnparsedText { Where = "header", Reason = "text next to the Skills label", Text = f.Raw });
                continue;
            }
            record.Fields.Add(f);
            if (!HeaderLabels.Contains(f.Label))
                record.Unparsed.Add(new UnparsedText { Where = "header", Reason = "unknown label (kept in Fields)", Text = f.Label + ": " + f.Raw });
            switch (f.Label)
            {
                case "Description": record.Description = f.Raw; break;
                case "Stat Model" or "Stat Mode": record.StatModel = f.Raw; break; // "Stat Mode": SkyGuard Grenadier
                case "Special Effects" or "Special Effect" or "Special Skills": record.SpecialEffects = f.Raw; break; // "Special Skills": the Chrono classes
                case "Weapon Damage":
                    var pct = PercentRegex().Match(f.Raw);
                    record.WeaponDamagePercent = Number(pct.Success ? pct.Groups[1].Value : null, "%", f.Raw, record.Url);
                    var speed = SpeedRegex().Match(f.Raw);
                    record.WeaponSpeed = speed.Success ? Number(speed.Groups[1].Value, "speed", f.Raw, record.Url) : null;
                    break;
            }
        }
    }

    private static readonly string[] SkillLabels = ["Rank Needed", "Mana Cost", "Cooldown", "Cool Down", "Type", "Range", "Description", "Notes", "Note"];

    /// <summary>
    /// Release tabs above the skills (Dark BattleMage Seasonal / 2014 / 2013, Evolved ClawSuit 11 / 10…): every tab of the
    /// header's tab view holds bold-label shop fields. Each tab becomes a <see cref="WikiRelease"/>; the header keeps
    /// only the first tab (the current release). Tab views whose tabs hold no labels (Male/Female pictures) are left alone.
    /// </summary>
    private static string ExtractReleases(string header, WikiClassRecord record)
    {
        var navAttr = header.IndexOf("class=\"yui-navset\"", StringComparison.Ordinal);
        if (navAttr < 0)
            return header;
        var open = header.LastIndexOf("<div", navAttr, StringComparison.Ordinal);
        var (inner, end) = open < 0 ? (null, 0) : BalancedDivInner(header, open);
        if (inner == null)
            return header;
        var names = TabNameRegex().Matches(inner).Select(m => Clean(StripTags(m.Groups[1].Value))).ToList();
        var tabs = new List<string>();
        for (var pos = inner.IndexOf("<div id=\"wiki-tab-", StringComparison.Ordinal); pos >= 0;)
        {
            var (tab, after) = BalancedDivInner(inner, pos);
            if (tab == null)
                break;
            tabs.Add(tab);
            pos = inner.IndexOf("<div id=\"wiki-tab-", after, StringComparison.Ordinal);
        }
        if (names.Count < 2 || tabs.Count != names.Count || tabs.Any(t => !LabelRegex().IsMatch(t)))
            return header;
        for (var i = 0; i < tabs.Count; i++)
        {
            var (preamble, fields) = Fields(LinesOf(tabs[i]));
            foreach (var line in preamble.Where(l => !OnlyImageTagsRegex().IsMatch(l)))
                record.Unparsed.Add(new UnparsedText { Where = "release:" + names[i], Reason = "text before the first label", Text = line });
            record.Releases.Add(new WikiRelease { Name = names[i], Fields = fields });
        }
        return header[..open] + tabs[0] + header[end..];
    }

    /// <summary>The run of top-level collapsible blocks right after a bold "Skills:" label, or null when the page has none.</summary>
    private static (int Start, int End)? LegacySkillBlocks(string content)
    {
        var label = content.IndexOf("<strong>Skills:</strong>", StringComparison.Ordinal);
        if (label < 0)
            return null;
        const string Block = "<div class=\"collapsible-block\">";
        var start = content.IndexOf(Block, label, StringComparison.Ordinal);
        if (start < 0 || StripTags(content[(label + "<strong>Skills:</strong>".Length)..start]).Trim().Length > 0)
            return null; // only markup may sit between the label and the first block
        var end = start;
        while (true)
        {
            var next = end;
            while (next < content.Length && char.IsWhiteSpace(content[next]))
                next++;
            if (!content.AsSpan(next).StartsWith(Block, StringComparison.Ordinal))
                break;
            var (inner, after) = BalancedDivInner(content, next);
            if (inner == null)
                break;
            end = after;
        }
        return end > start ? (start, end) : null;
    }

    /// <summary>
    /// A skill label the page wrote without bold, as its own line: "Rank Needed: 4" / "Type: Passive Ability" before the
    /// first bold label (thief-of-hours-ac, thief-of-hours-0-ac), or "Mana Cost 20 Mana" on the line after a bold
    /// "Rank Needed: 1" (clawsuit). Only short, well-formed values are taken (a whole rank, "N Mana", "N Seconds", a
    /// Type of a few words); anything else stays where it was.
    /// </summary>
    internal static (List<string> Preamble, List<WikiField> Fields) RecoverPlainLabels(List<string> preamble, List<WikiField> fields)
    {
        static WikiField? AsField(string line)
        {
            var m = PlainSkillLabelRegex().Match(line.Trim());
            return m.Success ? new WikiField { Label = m.Groups["label"].Value, Raw = m.Groups["value"].Value.Trim() } : null;
        }
        var recovered = new List<WikiField>();
        var rest = new List<string>();
        foreach (var line in preamble)
            if (AsField(line) is { } f) recovered.Add(f); else rest.Add(line);
        var outFields = new List<WikiField>(recovered);
        foreach (var f in fields)
        {
            var lines = f.Raw.Split('\n');
            var keep = new List<string> { lines[0] };
            var extra = new List<WikiField>();
            for (var i = 1; i < lines.Length; i++)
                if (extra.Count == i - 1 && AsField(lines[i]) is { } g) extra.Add(g); else keep.Add(lines[i]);
            outFields.Add(extra.Count > 0 ? new WikiField { Label = f.Label, Raw = string.Join("\n", keep).Trim() } : f);
            outFields.AddRange(extra);
        }
        return (rest, outFields);
    }

    [GeneratedRegex(@"^(?<label>Rank Needed|Mana Cost|Cooldown|Type):?\s+(?<value>(?<=Rank Needed:?\s+)\d{1,2}|(?<=Mana Cost:?\s+)\d+(?:\.\d+)?\s*Mana|(?<=Cooldown:?\s+)\d+(?:\.\d+)?\s*Seconds?|(?<=Type:?\s+)[A-Za-z]+(?: [A-Za-z]+){0,2})$")]
    private static partial Regex PlainSkillLabelRegex();

    private static void ParseSkills(string skillsHtml, WikiClassRecord record)
    {
        var blocks = new List<string>();
        var pos = 0;
        while ((pos = skillsHtml.IndexOf("<div class=\"collapsible-block-content\"", pos, StringComparison.Ordinal)) >= 0)
        {
            var (inner, end) = BalancedDivInner(skillsHtml, pos);
            blocks.Add(inner ?? "");
            pos = end;
        }
        if (blocks.Count == 0 && skillsHtml.Trim().Length > 0)
        {
            record.Unparsed.Add(new UnparsedText { Where = "skills", Reason = "skills block without collapsible blocks", Text = string.Join("\n", LinesOf(skillsHtml)) });
            return;
        }

        var index = 0;
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            // A collapsible block with no skill title and no bold label is not a skill: glacial-berserker-class-ac opens
            // its skills div with an "Old" item-description block. Keep its text at the class level.
            if (!SkillTitleRegex().IsMatch(block) && !LabelRegex().IsMatch(block))
            {
                foreach (var line in LinesOf(block).Where(l => l.Trim().Length > 0))
                    record.Unparsed.Add(new UnparsedText { Where = "skills", Reason = "collapsible block without a skill title or labels", Text = line });
                continue;
            }
            var skill = new WikiSkill { PageIndex = index++ };
            var icon = IconRegex().Match(block);
            if (icon.Success)
                skill.IconFile = icon.Groups[1].Value;
            var titleMatch = SkillTitleRegex().Match(block);
            if (titleMatch.Success)
            {
                skill.Name = Clean(StripTags(titleMatch.Groups["t"].Value));
                block = block.Remove(titleMatch.Index, titleMatch.Length);
            }
            var where = "skill:" + (skill.Name.Length > 0 ? skill.Name : "#" + i);
            var (preamble, fields) = Fields(LinesOf(block));
            (preamble, fields) = RecoverPlainLabels(preamble, fields);
            foreach (var line in preamble)
                skill.Unparsed.Add(new UnparsedText { Where = where, Reason = "text before the first label", Text = line });
            foreach (var f in fields)
            {
                skill.Fields.Add(f);
                switch (f.Label)
                {
                    case "Rank Needed":
                        // Some pages write "Rank 10" (Troll Spellsmith); the number is the same.
                        var rankText = f.Raw.Trim();
                        if (rankText.StartsWith("Rank ", StringComparison.OrdinalIgnoreCase))
                            rankText = rankText[5..].Trim();
                        skill.RankNeeded = int.TryParse(rankText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rank) ? rank : null;
                        if (skill.RankNeeded == null)
                            skill.Unparsed.Add(new UnparsedText { Where = where, Reason = "Rank Needed is not a whole number", Text = f.Raw });
                        break;
                    case "Mana Cost":
                        skill.ManaCost = LeadingNumber(f.Raw, "Mana", "mana", record.Url);
                        break;
                    case "Cooldown" or "Cool Down": // "Cool Down": SwordMaster
                        skill.CooldownSeconds = LeadingNumber(f.Raw, "Seconds?", "s", record.Url);
                        break;
                    case "Type": skill.Type = f.Raw; break;
                    case "Range": skill.Range = f.Raw; break;
                    case "Description": skill.Description = f.Raw; break;
                    case "Notes":
                    case "Note":
                        foreach (var n in f.Raw.Split('\n'))
                            if (n.Trim().Length > 0)
                                skill.Notes.Add(StripBullet(n));
                        break;
                    default:
                        skill.Unparsed.Add(new UnparsedText { Where = where, Reason = "unknown label (kept in Fields)", Text = f.Label + ": " + f.Raw });
                        break;
                }
            }
            if (skill.Name.Length == 0)
                skill.Unparsed.Add(new UnparsedText { Where = where, Reason = "skill block without an underlined title", Text = "" });
            var passive = skill.Type?.Contains("Passive", StringComparison.OrdinalIgnoreCase) == true;
            skill.Kind = passive ? "passive" : "active";
            (passive ? record.Passives : record.Skills).Add(skill);
        }
    }

    private static void ParseTrailer(string trailer, WikiClassRecord record)
    {
        // Male/female preview images and scripts carry no class data.
        trailer = RemoveDivsWithClass(trailer, "yui-navset");
        trailer = ScriptRegex().Replace(trailer, "");

        var thanks = ThanksRegex().Match(trailer);
        if (thanks.Success)
        {
            record.Attribution.PageThanks = Clean(StripTags(thanks.Value));
            trailer = trailer.Remove(thanks.Index, thanks.Length);
        }

        record.SameSkillsAs = LinksInListItem(trailer, "same skills as");
        record.SimilarSkillsAs = LinksInListItem(trailer, "similar skills as");

        var (preamble, fields) = Fields(LinesOf(trailer));
        foreach (var line in preamble)
            record.Unparsed.Add(new UnparsedText { Where = "trailer", Reason = "text outside the Notes list", Text = line });
        foreach (var f in fields)
        {
            if (f.Label is "Notes" or "Note")
            {
                foreach (var n in f.Raw.Split('\n'))
                    if (n.Trim().Length > 0)
                        record.Notes.Add(StripBullet(n));
            }
            else
            {
                record.Fields.Add(f);
                record.Unparsed.Add(new UnparsedText { Where = "trailer", Reason = "unknown label after the skills (kept in Fields)", Text = f.Label + ": " + f.Raw });
            }
        }
    }

    /// <summary>Links in the list item (with its nested list) whose text contains <paramref name="phrase"/>.</summary>
    private static List<WikiPageRef> LinksInListItem(string html, string phrase)
    {
        var refs = new List<WikiPageRef>();
        var at = 0;
        while ((at = html.IndexOf(phrase, at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            // Walk forward to the </li> closing the item that holds the phrase (nested <li> count).
            var depth = 0;
            var end = html.Length;
            foreach (Match m in LiTagRegex().Matches(html, at))
            {
                if (m.Value.StartsWith("</", StringComparison.Ordinal))
                {
                    if (depth == 0) { end = m.Index; break; }
                    depth--;
                }
                else depth++;
            }
            // "This class formerly (previously) had the same skills as …" is history, not a current link
            // (chaos-avenger-member-preview, glacial-berserker-class-ac, enforcer): skip the whole item.
            var before = html[Math.Max(0, at - 40)..at];
            if (before.Contains("formerly", StringComparison.OrdinalIgnoreCase) || before.Contains("previously", StringComparison.OrdinalIgnoreCase))
            {
                at = Math.Max(end, at + phrase.Length);
                continue;
            }
            foreach (Match a in AnchorRegex().Matches(html[at..end]))
                if (ToRef(a.Groups["href"].Value, a.Groups["text"].Value) is { } r && refs.All(x => x.Slug != r.Slug))
                    refs.Add(r);
            at = end;
        }
        return refs;
    }

    // ------------------------------------------------------------------ Text model

    /// <summary>
    /// HTML fragment → text lines. A bold "Label:" starts a line marked with \u0001Label\u0002; list items become
    /// "- item" lines indented two spaces per nesting level; image-tag icons become "[name]" so nothing silently vanishes.
    /// </summary>
    internal static List<string> LinesOf(string html)
    {
        var s = ScriptRegex().Replace(html, "");
        s = ImageContainerRegex().Replace(s, "");
        s = ImageTagRegex().Replace(s, m => " [" + m.Groups[1].Value + "] ");
        s = ImgRegex().Replace(s, "");
        s = LabelRegex().Replace(s, m => "\n\u0001" + Clean(m.Groups[1].Value) + "\u0002 ");

        var sb = new StringBuilder();
        var depth = 0;
        foreach (Match m in TagOrTextRegex().Matches(s))
        {
            if (m.Groups["text"].Success)
            {
                // Source line breaks are formatting only: lines come from tags.
                sb.Append(m.Value.Replace("\r", " ").Replace('\n', ' '));
                continue;
            }
            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            var closing = m.Value.StartsWith("</", StringComparison.Ordinal);
            switch (tag)
            {
                case "ul" or "ol": depth += closing ? -1 : 1; if (depth < 0) depth = 0; sb.Append('\n'); break;
                case "li" when !closing: sb.Append('\n').Append(new string(' ', Math.Max(0, depth - 1) * 2)).Append("- "); break;
                case "br" or "p" or "div" or "hr" or "h1" or "h2" or "h3" or "h4" or "tr": sb.Append('\n'); break;
                case "td" or "th": sb.Append(' '); break;
            }
        }
        return WebUtility.HtmlDecode(sb.ToString())
            .Replace(' ', ' ')
            .Split('\n')
            .Select(NormalizeLine)
            .Where(l => l.Trim().Length > 0 && l.Trim() != "-")
            .ToList();
    }

    /// <summary>Collapses spaces; keeps the leading indent only in front of a "- " bullet.</summary>
    private static string NormalizeLine(string line)
    {
        var indent = line.Length - line.TrimStart(' ', '\t').Length;
        var body = SpacesRegex().Replace(line.Trim(), " ");
        return body.StartsWith("- ", StringComparison.Ordinal) ? new string(' ', indent) + body : body;
    }

    /// <summary>Groups lines into labelled fields; lines before the first label are returned as the preamble.</summary>
    internal static (List<string> Preamble, List<WikiField> Fields) Fields(List<string> lines)
    {
        var preamble = new List<string>();
        var fields = new List<WikiField>();
        WikiField? current = null;
        var parts = new List<string>();
        void Flush()
        {
            if (current != null)
            {
                current.Raw = string.Join("\n", parts).Trim();
                fields.Add(current);
            }
            parts.Clear();
        }
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith('\u0001'))
            {
                var close = trimmed.IndexOf('\u0002');
                Flush();
                current = new WikiField { Label = trimmed[1..close].Trim() };
                var rest = trimmed[(close + 1)..].Trim();
                if (rest.Length > 0)
                    parts.Add(rest);
                continue;
            }
            if (current == null)
                preamble.Add(line.Trim());
            else
                parts.Add(line.StartsWith(' ') ? line : line.Trim());
        }
        Flush();
        return (preamble, fields);
    }

    /// <summary>"- text" → "text"; "  - nested" → "  nested" (two spaces per nesting level are kept).</summary>
    private static string StripBullet(string line)
    {
        var indent = line.Length - line.TrimStart().Length;
        var t = line.TrimStart();
        if (t.StartsWith("- ", StringComparison.Ordinal))
            t = t[2..];
        return new string(' ', indent) + t.Trim();
    }

    // ------------------------------------------------------------------ Small helpers

    private static SourcedNumber Number(string? value, string unit, string raw, string url) => new()
    {
        Value = value != null && double.TryParse(value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null,
        Unit = unit,
        Raw = raw,
        SourceUrl = url
    };

    /// <summary>"15 Mana" → 15; "0.2 Seconds" → 0.2; anything else keeps only the raw text (Value null).</summary>
    private static SourcedNumber LeadingNumber(string raw, string unitPattern, string unit, string url)
    {
        var m = Regex.Match(raw.Trim(), @"^(\d[\d,]*(?:\.\d+)?)\s*" + unitPattern + @"\.?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Number(m.Success ? m.Groups[1].Value : null, unit, raw, url);
    }

    private static WikiPageRef? ToRef(string href, string text)
    {
        href = WebUtility.HtmlDecode(href).Trim();
        if (!href.StartsWith('/') || href.StartsWith("//", StringComparison.Ordinal))
            return null;
        var slug = href[1..].Split('#', '?')[0];
        if (!AqwClassNames.IsSafeSlug(slug))
            return null;
        return new WikiPageRef { Slug = slug, Url = WikiSourceInfo.BaseUrl + "/" + slug, Title = Clean(StripTags(text)) };
    }

    /// <summary>Inner HTML of the div opening at <paramref name="openIndex"/>, and the index just after its closing tag.</summary>
    internal static (string? Inner, int End) BalancedDivInner(string html, int openIndex)
    {
        var gt = html.IndexOf('>', openIndex);
        if (gt < 0)
            return (null, html.Length);
        var depth = 1;
        foreach (Match m in DivTagRegex().Matches(html, gt + 1))
        {
            depth += m.Value.StartsWith("</", StringComparison.Ordinal) ? -1 : 1;
            if (depth == 0)
                return (html[(gt + 1)..m.Index], m.Index + m.Length);
        }
        return (html[(gt + 1)..], html.Length);
    }

    private static string RemoveDivsWithClass(string html, string cssClass)
    {
        int at;
        while ((at = html.IndexOf("class=\"" + cssClass + "\"", StringComparison.Ordinal)) >= 0)
        {
            var open = html.LastIndexOf("<div", at, StringComparison.Ordinal);
            if (open < 0)
                break;
            var (_, end) = BalancedDivInner(html, open);
            html = html.Remove(open, end - open);
        }
        return html;
    }

    private static string StripTags(string html) => TagRegex().Replace(html, "");

    private static string Clean(string text) =>
        SpacesRegex().Replace(WebUtility.HtmlDecode(text).Replace(' ', ' '), " ").Trim();

    [GeneratedRegex(@"<div id=""page-title"">\s*(.*?)\s*</div>", RegexOptions.Singleline)]
    private static partial Regex PageTitleRegex();
    [GeneratedRegex(@"<a href=""/system:page-tags/tag/([^""#]+)#pages"">")]
    private static partial Regex TagLinkRegex();
    [GeneratedRegex(@"<h2[^>]*>(?<h>.*?)</h2>|<a\s[^>]*?href=""(?<href>[^""]*)""[^>]*>(?<text>.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex HeadingOrLinkRegex();
    [GeneratedRegex(@"<a\s[^>]*?href=""(?<href>[^""]*)""[^>]*>(?<text>.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex AnchorRegex();
    [GeneratedRegex(@"<strong>\s*([^<:]{1,40}?)\s*(?::\s*</strong>|</strong>\s*:)")]
    private static partial Regex LabelRegex();
    // Both nestings occur on the wiki: bold around the underline span (most pages) and the span around the bold (e.g. Royal BattleMage).
    [GeneratedRegex(@"<strong>\s*<span style=""text-decoration: underline;"">(?<t>.*?)</span>\s*</strong>|<span style=""text-decoration: underline;"">\s*<strong>(?<t>.*?)</strong>\s*</span>", RegexOptions.Singleline)]
    private static partial Regex SkillTitleRegex();
    [GeneratedRegex(@"<li[^>]*>\s*<a[^>]*>\s*<em>(.*?)</em>\s*</a>\s*</li>", RegexOptions.Singleline)]
    private static partial Regex TabNameRegex();
    [GeneratedRegex(@"<div class=""image-container[^""]*"">.*?</div>", RegexOptions.Singleline)]
    private static partial Regex ImageContainerRegex();
    [GeneratedRegex(@"<img[^>]*src=""[^""]*/image-tags/([A-Za-z0-9_-]+)\.png""[^>]*/?>")]
    private static partial Regex ImageTagRegex();
    [GeneratedRegex(@"<img[^>]*src=""[^""]*/classes-skills/([^""/]+)""")]
    private static partial Regex IconRegex();
    [GeneratedRegex(@"<img[^>]*>")]
    private static partial Regex ImgRegex();
    [GeneratedRegex(@"<script\b.*?</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ScriptRegex();
    [GeneratedRegex(@"<p>\s*(?:<[^>]+>\s*)*Thanks to\b.*?</p>", RegexOptions.Singleline)]
    private static partial Regex ThanksRegex();
    [GeneratedRegex(@"</?li\b[^>]*>")]
    private static partial Regex LiTagRegex();
    [GeneratedRegex(@"</?div\b[^>]*>")]
    private static partial Regex DivTagRegex();
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex TagRegex();
    [GeneratedRegex(@"</?(?<tag>[A-Za-z][A-Za-z0-9]*)\b[^>]*>|(?<text>[^<]+)")]
    private static partial Regex TagOrTextRegex();
    [GeneratedRegex(@"[ \t\r]+")]
    private static partial Regex SpacesRegex();
    [GeneratedRegex(@"^(\s*\[[A-Za-z0-9_-]+\])+\s*$")]
    private static partial Regex OnlyImageTagsRegex();
    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*%")]
    private static partial Regex PercentRegex();
    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*speed", RegexOptions.IgnoreCase)]
    private static partial Regex SpeedRegex();
}
