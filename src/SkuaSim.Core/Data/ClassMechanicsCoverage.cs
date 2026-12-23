using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Data;

/// <summary>
/// Reports over a parsed specs file: what is left to read by hand (stage A4) and which wordings are left most often. The
/// split between mechanical and other text is a word screen used only to order the work; it changes no status, and the
/// counts say how much text each side holds so nothing disappears.
/// </summary>
public static class ClassMechanicsCoverage
{
    private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static readonly Regex MechanicWords = new(
        @"\d+(?:\.\d+)?\s*%|\b(?:appl(?:y|ies|ying)|stacks?|stacking|consum\w+|deals?|dealing|damage|heal(?:s|ed|ing)?|stun(?:s|ned|ning)?|haste|dodge|crits?|" +
        @"mana|\d+\s+(?:seconds?|mp|hp)|chance|dots?|hots?|summon\w*|cooldown|auras?|refresh\w*|miss|resistance|endurance|targets?|health|hp|mp)\b", Rx);
    private static readonly Regex NotMechanic = new(
        @"^(?:also\s+see|previous(?:ly)?\b|recommended\s+enhancement|list\s+of\s+all|this\s+class\s+has\s+(?:the\s+same|similar)|formerly|old\s+(?:skill\s+)?(?:icon|image)|icon\s+is|" +
        @"required\s+to|must\s+have)|color\s+custom|design\s+notes|patch\s+notes|balance\s+updates|previous\s+update|class\s+(?:buffs|bug)|means\s+[""“]", Rx);

    /// <summary>True when the sentence uses the words of a game mechanic. Class notes are mostly page links: they need a number too.</summary>
    public static bool LooksMechanical(SpecSentence s) =>
        !NotMechanic.IsMatch(s.Text) && MechanicWords.IsMatch(s.Text) && (s.Field != "class-note" || s.Text.Any(char.IsDigit));

    /// <summary>The wording without its numbers and names: "Applies X, increasing your Haste by N% for N seconds".</summary>
    public static string Pattern(string text)
    {
        var t = text.Replace('’', '\'').Trim().TrimEnd('.', '!');
        t = Regex.Replace(t, @"\d+(?:[.,]\d+)*", "N", RegexOptions.CultureInvariant);
        t = ClassMechanicsParser.ReplaceNames(t, "X");
        return t.ToLowerInvariant().Replace("n%", "N%", StringComparison.Ordinal);
    }

    /// <summary>The specs that serve the captured classes (own page, alias or clone), each with the captured names it covers.</summary>
    public static List<(ClassSpec Spec, List<string> Captured)> CapturedSpecs(ClassSpecsFile file, AqwClassCatalog catalog, IEnumerable<string> captured, out List<string> missing)
    {
        var found = new SortedDictionary<string, (ClassSpec Spec, List<string> Names)>(StringComparer.Ordinal);
        missing = new List<string>();
        foreach (var name in captured.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal))
        {
            if (ClassClones.FindSpec(file, catalog, name) is not { } spec) { missing.Add(name); continue; }
            if (!found.TryGetValue(spec.Id, out var entry))
                found[spec.Id] = entry = (spec, new List<string>());
            entry.Names.Add(name);
        }
        return found.Values.Select(v => (v.Spec, v.Names)).ToList();
    }

    private static IEnumerable<(string Where, SpecSentence S)> Sentences(ClassSpec spec) =>
        spec.Sentences.Select(s => ("class", s)).Concat(spec.Skills.SelectMany(k => k.Sentences.Select(s => (k.Name, s))));

    private static bool Open(SpecSentence s) => s.Status is SpecStatus.Unparsed or SpecStatus.Partial;

    /// <summary>Mapped / partial / unparsed entries, and how many of the open ones look mechanical.</summary>
    public static string StatusLine(IEnumerable<ClassSpec> specs)
    {
        var all = specs.SelectMany(Sentences).Select(x => x.S).ToList();
        int N(string status) => all.Count(s => s.Status == status);
        return $"{all.Count} entries: mapped {N(SpecStatus.Mapped)}, partial {N(SpecStatus.Partial)}, unparsed {N(SpecStatus.Unparsed)} " +
               $"({all.Count(s => s.Status == SpecStatus.Unparsed && LooksMechanical(s))} of the unparsed look mechanical)";
    }

    /// <summary>The wordings left unparsed most often, most frequent first (then ordinal).</summary>
    public static List<(string Pattern, int Count, string Example)> TopUnparsed(IEnumerable<ClassSpec> specs, int count) =>
        specs.SelectMany(Sentences).Select(x => x.S).Where(s => s.Status == SpecStatus.Unparsed && LooksMechanical(s))
            .GroupBy(s => Pattern(s.Text), StringComparer.Ordinal)
            .Select(g => (g.Key, g.Count(), g.Select(s => s.Text).OrderBy(t => t, StringComparer.Ordinal).First()))
            .OrderByDescending(g => g.Item2).ThenBy(g => g.Key, StringComparer.Ordinal).Take(count).ToList();

    /// <summary>The stage A4 work list: captured classes, most open mechanical text first, with the sentence ids.</summary>
    public static string A4QueueMarkdown(ClassSpecsFile file, AqwClassCatalog catalog, IReadOnlyCollection<string> captured)
    {
        var specs = CapturedSpecs(file, catalog, captured, out var missing);
        var rows = specs.Select(x => (x.Spec, x.Captured, Open: Sentences(x.Spec).Where(s => Open(s.S) && LooksMechanical(s.S)).ToList()))
            .OrderByDescending(x => x.Open.Count).ThenBy(x => x.Spec.Id, StringComparer.Ordinal).ToList();
        var sb = new StringBuilder();
        void Line(string s = "") => sb.Append(s).Append('\n');
        Line("# Stage A4 input: class texts left to read by hand");
        Line();
        Line($"Made by `skuasim class-specs census --captured <names> --a4-queue <file>` from the class catalog of {file.CatalogUpdatedUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} " +
             $"({file.Census.ParsedBy}). Quoted text: [{WikiSourceInfo.WikiName}]({WikiSourceInfo.BaseUrl}), {WikiSourceInfo.Credit}, {WikiSourceInfo.License}.");
        Line();
        Line("Captured class = a class with class sampler data. Listed: every partial or unparsed sentence that uses the words of a game mechanic (a word " +
             "screen, `ClassMechanicsCoverage.LooksMechanical`); the other open sentences (page links, flavour text) are only counted. A partial sentence is " +
             "read except for its `unmodelled` text, or for the holder of an aura the page does not name (`unstated`).");
        Line();
        Line($"- Captured classes: {captured.Count}, served by {rows.Count} skill sets. {StatusLine(rows.Select(r => r.Spec))}.");
        Line($"- Captured classes with no spec: {(missing.Count == 0 ? "none" : string.Join(", ", missing))}.");
        Line();
        Line("## Partial catalog pages");
        Line();
        Line("The page parser could not place all of their text; read the page itself first.");
        Line();
        foreach (var p in file.Census.PartialPages)
        {
            var slug = p.Split(' ')[0];
            Line($"- **{catalog.Classes.FirstOrDefault(c => c.Slug == slug)?.Name ?? slug}**: {p}");
        }
        if (file.Census.PartialPages.Count == 0) Line("- none");
        Line();
        Line("## Order");
        Line();
        Line("| # | Skill set | Captured as | Partial | Unparsed | Other open text |");
        Line("|---|---|---|---|---|---|");
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var partial = r.Open.Count(s => s.S.Status == SpecStatus.Partial);
            Line($"| {i + 1} | {r.Spec.Name} (`{r.Spec.Id}`) | {string.Join(", ", r.Captured)} | {partial} | {r.Open.Count - partial} | {Sentences(r.Spec).Count(s => Open(s.S)) - r.Open.Count} |");
        }
        Line();
        Line("## Sentences");
        foreach (var r in rows.Where(r => r.Open.Count > 0))
        {
            Line();
            Line($"### {r.Spec.Name} (`{r.Spec.Id}`)");
            Line();
            foreach (var (where, s) in r.Open)
                Line($"- `{s.Id}` {s.Status}, {where}, {s.Field}: {s.Text}");
        }
        return sb.ToString();
    }

    /// <summary>Coverage of the captured classes and the wordings left, for the coverage file.</summary>
    public static string CapturedMarkdown(ClassSpecsFile file, AqwClassCatalog catalog, IReadOnlyCollection<string> captured)
    {
        var specs = CapturedSpecs(file, catalog, captured, out _).Select(x => x.Spec).ToList();
        var sb = new StringBuilder();
        void Line(string s = "") => sb.Append(s).Append('\n');
        Line();
        Line("## Captured classes");
        Line();
        Line($"- All classes: {StatusLine(file.Specs)}.");
        Line($"- Captured classes: {captured.Count}, {specs.Count} skill sets. {StatusLine(specs)}.");
        Line();
        Line("## Unparsed mechanical wordings, most frequent first");
        Line();
        Line("| Entries | Wording (X = a name, N = a number) | Example |");
        Line("|---|---|---|");
        foreach (var (pattern, count, example) in TopUnparsed(file.Specs, 30))
            Line($"| {count} | {pattern.Replace("|", "\\|", StringComparison.Ordinal)} | {example.Replace("|", "\\|", StringComparison.Ordinal)} |");
        return sb.ToString();
    }
}
