using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SkuaSim.Core.Data;

/// <summary>
/// Reads the community "Simplified classes guide" spreadsheet (.xlsx) the user keeps locally: per class, the
/// enhancement builds (class / weapon / helm / cape), the consumables, the role text, the star ratings and the explicit
/// skill combos. The guide is only read, never shipped. Two sheet layouts exist, both with fixed cell positions:
/// <list type="bullet">
/// <item>compact: build names in row 2 (F/H/J/L), builds in columns G/I/K/M of rows 5 (class), 11 (weapon), 17 (helm),
/// 23 (cape); consumables in D6/D9/D12; role in A17; tips (with "Combo: [...]") in N4;</item>
/// <item>detailed: an "Ultra Bosses" table in row 57 (build names in E/H/K/N/Q), rows 59/64/69/74 for class/weapon/helm/
/// cape and the consumables in row 82 one column to the left (D/G/J/M/P); role in A17 and A19.</item>
/// </list>
/// The "Chrono Index" sheet adds one build per listed class (A class, C weapon, E class enhancement, G helm, I cape).
/// </summary>
public static class ClassGuide
{
    public const string ChronoIndexSheet = "Chrono Index";

    /// <summary>Sheets that are not one class.</summary>
    private static readonly HashSet<string> NonClassSheets = new(StringComparer.OrdinalIgnoreCase)
    {
        "INTRO", "Progression Checklist", "Assets", ChronoIndexSheet, "Attributes", "Enhancements", "Farming Tierlists", "Template"
    };

    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static GuideReadResult Read(string xlsxPath)
    {
        var sheets = ReadWorkbook(xlsxPath);
        var result = new GuideReadResult();
        foreach (var (name, cells) in sheets)
        {
            if (string.Equals(name, ChronoIndexSheet, StringComparison.OrdinalIgnoreCase))
            {
                ReadChronoIndex(cells, result);
                continue;
            }
            if (NonClassSheets.Contains(name))
                continue;
            var cls = cells.TryGetValue("E2", out var e2) && e2.Trim().Equals("Class", StringComparison.OrdinalIgnoreCase)
                ? ReadDetailed(name, cells)
                : cells.ContainsKey("F2") ? ReadCompact(name, cells) : null;
            if (cls == null)
                result.Unread.Add(name);
            else
                result.Classes.Add(cls);
        }
        return result;
    }

    // ---- layouts ----

    private static GuideClass ReadCompact(string sheet, Dictionary<string, string> cells)
    {
        var cls = NewClass(sheet, cells);
        string[] nameCols = { "F", "H", "J", "L" }, valueCols = { "G", "I", "K", "M" };
        for (var i = 0; i < valueCols.Length; i++)
            AddBuild(cls, Cell(cells, nameCols[i] + "2"), cells, valueCols[i], 5, 11, 17, 23);
        var consumables = new[] { "D6", "D9", "D12" }.Select(c => Alternatives(Cell(cells, c))).ToList();
        AddConsumableSets(cls, consumables);
        cls.Role = Clean(Cell(cells, "A17"));
        cls.Tips = Cell(cells, "N4");
        cls.Combos.AddRange(Combos(cls.Tips));
        ReadRatings(cls, cells);
        return cls;
    }

    private static GuideClass ReadDetailed(string sheet, Dictionary<string, string> cells)
    {
        var cls = NewClass(sheet, cells);
        string[] valueCols = { "E", "H", "K", "N", "Q" }, potionCols = { "D", "G", "J", "M", "P" };
        for (var i = 0; i < valueCols.Length; i++)
        {
            var build = AddBuild(cls, Cell(cells, valueCols[i] + "57"), cells, valueCols[i], 59, 64, 69, 74);
            var potions = Cell(cells, potionCols[i] + "82");
            if (build != null && potions.Length > 0)
                build.Consumables = SplitLines(potions).Select(p => StripNote(p.TrimStart('-', ' '))).Where(IsBenchConsumable).ToList();
        }
        foreach (var set in cls.Builds.Where(b => b.Consumables.Count > 0).Select(b => b.Consumables))
            AddSet(cls, set);
        cls.Role = string.Join(" / ", new[] { Cell(cells, "A17"), Cell(cells, "A19") }.Select(Clean).Where(r => r.Length > 0));
        cls.Tips = Cell(cells, "A46");
        cls.Combos.AddRange(Combos(cls.Tips));
        ReadRatings(cls, cells);
        return cls;
    }

    private static void ReadChronoIndex(Dictionary<string, string> cells, GuideReadResult result)
    {
        foreach (var row in cells.Keys.Select(RowOf).Where(r => r > 1).Distinct().OrderBy(r => r))
        {
            var name = Clean(Cell(cells, "A" + row));
            if (name.Length == 0 || name.Equals("Class", StringComparison.OrdinalIgnoreCase))
                continue;
            var build = new GuideBuild
            {
                Name = ChronoIndexSheet,
                Class = ParseEnhancement(Cell(cells, "E" + row), GuideSlot.Class),
                Weapon = ParseEnhancement(Cell(cells, "C" + row), GuideSlot.Weapon),
                Helm = ParseEnhancement(Cell(cells, "G" + row), GuideSlot.Helm),
                Cape = ParseEnhancement(Cell(cells, "I" + row), GuideSlot.Cape)
            };
            if (build.Class == null && build.Weapon == null && build.Helm == null && build.Cape == null)
                continue;
            result.ChronoIndex.Add(new GuideClassBuild(name, build));
        }
    }

    private static GuideClass NewClass(string sheet, Dictionary<string, string> cells)
    {
        var title = Clean(Cell(cells, "A2"));
        var cls = new GuideClass { Sheet = sheet, Name = title.Length > 0 ? title : sheet };
        return cls;
    }

    private static GuideBuild? AddBuild(GuideClass cls, string buildName, Dictionary<string, string> cells, string col,
        int classRow, int weaponRow, int helmRow, int capeRow)
    {
        var name = StripNote(buildName);
        var classCell = Cell(cells, col + classRow);
        var weaponCell = Cell(cells, col + weaponRow);
        var helmCell = Cell(cells, col + helmRow);
        var capeCell = Cell(cells, col + capeRow);
        if (classCell.Length == 0 && weaponCell.Length == 0 && helmCell.Length == 0 && capeCell.Length == 0)
            return null;
        GuideBuild? first = null;
        // A cell may list alternatives ("Lament / / Vainglory (potions)"): the first is the build, each other one a variant.
        var slots = new[] { (GuideSlot.Class, classCell), (GuideSlot.Weapon, weaponCell), (GuideSlot.Helm, helmCell), (GuideSlot.Cape, capeCell) }
            .Select(s => (s.Item1, Options: Alternatives(s.Item2).Select(o => ParseEnhancement(o, s.Item1)).ToList()))
            .ToList();
        GuideBuild Make(string label, int variantSlot, int variantIndex)
        {
            GuideEnhancement? Pick(int slot) => slots[slot].Options.Count == 0 ? null
                : slots[slot].Options[slot == variantSlot ? variantIndex : 0];
            return new GuideBuild { Name = label, Class = Pick(0), Weapon = Pick(1), Helm = Pick(2), Cape = Pick(3) };
        }
        first = Make(name.Length > 0 ? name : $"Build {cls.Builds.Count + 1}", -1, 0);
        cls.Builds.Add(first);
        for (var s = 0; s < slots.Count; s++)
            for (var v = 1; v < slots[s].Options.Count; v++)
                if (slots[s].Options[v] != null)
                    cls.Builds.Add(Make($"{first.Name} ({slots[s].Options[v]!.Raw})", s, v));
        return first;
    }

    private static void AddConsumableSets(GuideClass cls, List<List<string>> perCategory)
    {
        // One set from the first choice of each line, then one per alternative (same way as the build variants).
        var firsts = perCategory.Where(c => c.Count > 0).Select(c => c[0]).ToList();
        if (firsts.Count == 0)
            return;
        AddSet(cls, firsts);
        for (var c = 0; c < perCategory.Count; c++)
            for (var v = 1; v < perCategory[c].Count; v++)
                AddSet(cls, perCategory.Select((line, i) => line.Count == 0 ? null : i == c ? line[v] : line[0])
                    .Where(x => x != null).Select(x => x!).ToList());
    }

    /// <summary>
    /// A consumable worth a benchmark: not a note ("Exclusive Items", all-caps remarks like "REQUIRED FOR DODGING") and not
    /// situational (user decision 2026-11-28: scrolls, Bananach's Last Will and other fight-specific items are left out).
    /// </summary>
    public static bool IsBenchConsumable(string name) =>
        name.Length > 0 && name.Any(char.IsLower) &&
        !name.Equals("Exclusive Items", StringComparison.OrdinalIgnoreCase) &&
        !name.StartsWith("Scroll ", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("Last Will", StringComparison.OrdinalIgnoreCase);

    private static void AddSet(GuideClass cls, List<string> set)
    {
        var cleaned = set.Select(StripNote).Where(IsBenchConsumable).ToList();
        if (cleaned.Count > 0 && !cls.ConsumableSets.Any(s => s.SequenceEqual(cleaned, StringComparer.OrdinalIgnoreCase)))
            cls.ConsumableSets.Add(cleaned);
    }

    private static void ReadRatings(GuideClass cls, Dictionary<string, string> cells)
    {
        foreach (var (cell, text) in cells.Where(c => ColOf(c.Key) == "A"))
        {
            var label = Clean(text).ToLowerInvariant();
            if (label is not ("difficulty" or "solo" or "farming" or "group"))
                continue;
            var stars = Cell(cells, "B" + RowOf(cell)).Count(ch => ch == '★');
            cls.Ratings[label] = stars;
        }
    }

    // ---- enhancement names ----

    private static readonly string[] Patterns = { "Fighter", "Thief", "Hybrid", "Wizard", "Healer", "SpellBreaker", "Lucky" };

    private static readonly (string Text, string Name)[] WeaponSpecials =
    {
        ("Spiral Carve", "Spiral_Carve"), ("Awe Blast", "Awe_Blast"), ("Health Vamp", "Health_Vamp"), ("Mana Vamp", "Mana_Vamp"),
        ("PowerWord DIE", "Powerword_Die"), ("Powerword Die", "Powerword_Die"), ("Lacerate", "Lacerate"), ("Smite", "Smite"),
        ("Valiance", "Valiance"), ("Arcana's Concerto", "Arcanas_Concerto"), ("Arcanas Concerto", "Arcanas_Concerto"),
        ("Arcana Concerto", "Arcanas_Concerto"), ("Acheron", "Acheron"), ("Archeron", "Acheron"), ("Elysium", "Elysium"),
        ("Praxis", "Praxis"), ("Dauntless", "Dauntless"), ("Ravenous", "Ravenous"), ("Forge", "Forge")
    };

    private static readonly string[] HelmSpecials = { "Forge", "Vim", "Examen", "Anima", "Pneuma", "Hearty" };
    private static readonly string[] CapeSpecials = { "Forge", "Absolution", "Avarice", "Vainglory", "Penitence", "Lament" };

    /// <summary>
    /// "Lucky Spiral Carve" → pattern Lucky + weapon special Spiral_Carve; "Ravenous" → special only (Forge family);
    /// "Wizard" → pattern only. Names follow CoreAdvanced's EnhancementType / WeaponSpecial / HelmSpecial / CapeSpecial.
    /// Null when the text names nothing known (kept in <see cref="GuideEnhancement.Raw"/> of nothing: reported as unread).
    /// </summary>
    public static GuideEnhancement? ParseEnhancement(string text, GuideSlot slot)
    {
        var raw = StripNote(text);
        if (raw.Length == 0)
            return null;
        var rest = raw;
        string? pattern = null;
        foreach (var p in Patterns)
            if (rest.StartsWith(p, StringComparison.OrdinalIgnoreCase) &&
                (rest.Length == p.Length || rest[p.Length] == ' '))
            {
                pattern = p;
                rest = rest[p.Length..].Trim();
                break;
            }
        string? special = null;
        if (rest.Length > 0)
        {
            // "Awe Spiral Carve": the family name before an Awe special (the pattern then comes from the class).
            if (slot == GuideSlot.Weapon && rest.StartsWith("Awe ", StringComparison.OrdinalIgnoreCase) && rest.Length > 4 &&
                !WeaponSpecials.Any(w => rest.Equals(w.Text, StringComparison.OrdinalIgnoreCase)))
                rest = rest[4..].Trim();
            special = slot switch
            {
                GuideSlot.Weapon => WeaponSpecials.FirstOrDefault(w => rest.Equals(w.Text, StringComparison.OrdinalIgnoreCase)).Name,
                GuideSlot.Helm => HelmSpecials.FirstOrDefault(h => rest.Equals(h, StringComparison.OrdinalIgnoreCase)),
                GuideSlot.Cape => CapeSpecials.FirstOrDefault(c => rest.Equals(c, StringComparison.OrdinalIgnoreCase)),
                _ => null
            };
            if (special == null)
                return new GuideEnhancement { Raw = raw, Unknown = true };
        }
        if (pattern == null && special == null)
            return new GuideEnhancement { Raw = raw, Unknown = true };
        return new GuideEnhancement { Raw = raw, Pattern = pattern, Special = special };
    }

    // ---- combos ----

    private static readonly Regex ComboRegex = new(@"Combo\s*:\s*\[([^\]]+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Only explicit "Combo: [54 - 53 - 52]" lines: each group of digits is a sequence of skills ("54" = 5 then 4). The
    /// result is Skua's skill string ("5 | 4 | 5 | 3 | 5 | 2"). Free-text advice is not turned into a rotation.
    /// </summary>
    public static IEnumerable<string> Combos(string text)
    {
        foreach (Match m in ComboRegex.Matches(text ?? ""))
        {
            var skills = Regex.Matches(m.Groups[1].Value, @"\d+").SelectMany(g => g.Value).Where(ch => ch is >= '1' and <= '5').ToList();
            if (skills.Count > 0)
                yield return string.Join(" | ", skills);
        }
    }

    // ---- cell text helpers ----

    private static string Cell(Dictionary<string, string> cells, string reference) =>
        cells.TryGetValue(reference, out var v) ? v.Trim() : "";

    /// <summary>Removes the guide's invisible padding (Hangul fillers U+1160 / U+3164 / U+FFA0) and joins lines.</summary>
    private static string Clean(string text) =>
        Regex.Replace((text ?? "").Replace("ᅠ", "").Replace("ㅤ", "").Replace("ﾠ", "").Replace(' ', ' '),
            @"[ \t\r\n]+", " ").Trim();

    /// <summary>"Battle Elixir (dps)" → "Battle Elixir"; also drops the guide's padding.</summary>
    private static string StripNote(string text) => Regex.Replace(Clean(text), @"\s*\([^)]*\)\s*$", "").Trim();

    private static IEnumerable<string> SplitLines(string text) =>
        (text ?? "").Split(new[] { "\r\n", "\n", " / " }, StringSplitOptions.None).Select(Clean);

    /// <summary>"Lament / / Vainglory (potions)" → ["Lament", "Vainglory (potions)"].</summary>
    private static List<string> Alternatives(string text) =>
        Regex.Split(Clean(text), @"\s*/\s*").Select(Clean).Where(s => s.Length > 0).ToList();

    private static int RowOf(string reference) => int.TryParse(new string(reference.SkipWhile(char.IsLetter).ToArray()), out var r) ? r : 0;
    private static string ColOf(string reference) => new(reference.TakeWhile(char.IsLetter).ToArray());

    // ---- xlsx ----

    /// <summary>Sheet name → cell reference → text, in workbook order (shared and inline strings, numbers as written).</summary>
    public static List<(string Name, Dictionary<string, string> Cells)> ReadWorkbook(string xlsxPath)
    {
        using var zip = ZipFile.OpenRead(xlsxPath);
        XDocument Load(string path)
        {
            var entry = zip.GetEntry(path) ?? throw new InvalidDataException($"{Path.GetFileName(xlsxPath)}: missing {path}");
            using var s = entry.Open();
            return XDocument.Load(s);
        }
        var strings = new List<string>();
        if (zip.GetEntry("xl/sharedStrings.xml") != null)
            foreach (var si in Load("xl/sharedStrings.xml").Root!.Elements(Main + "si"))
                strings.Add(string.Concat(si.Descendants(Main + "t").Select(t => t.Value)));
        var rels = Load("xl/_rels/workbook.xml.rels").Root!.Elements(PkgRel + "Relationship")
            .ToDictionary(r => (string)r.Attribute("Id")!, r => (string)r.Attribute("Target")!);
        var result = new List<(string, Dictionary<string, string>)>();
        foreach (var sheet in Load("xl/workbook.xml").Root!.Element(Main + "sheets")!.Elements(Main + "sheet"))
        {
            var name = (string)sheet.Attribute("name")!;
            var target = rels[(string)sheet.Attribute(RelNs + "id")!].TrimStart('/');
            var path = target.StartsWith("xl/", StringComparison.Ordinal) ? target : "xl/" + target;
            var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in Load(path).Descendants(Main + "c"))
            {
                var reference = (string?)c.Attribute("r");
                if (reference == null)
                    continue;
                var type = (string?)c.Attribute("t");
                var text = type switch
                {
                    "s" => int.TryParse(c.Element(Main + "v")?.Value, out var i) && i >= 0 && i < strings.Count ? strings[i] : "",
                    "inlineStr" => string.Concat(c.Descendants(Main + "t").Select(t => t.Value)),
                    _ => c.Element(Main + "v")?.Value ?? ""
                };
                if (!string.IsNullOrWhiteSpace(text))
                    cells[reference] = text;
            }
            result.Add((name, cells));
        }
        return result;
    }
}

public enum GuideSlot { Class, Weapon, Helm, Cape }

public sealed class GuideReadResult
{
    public List<GuideClass> Classes { get; } = new();
    public List<GuideClassBuild> ChronoIndex { get; } = new();
    /// <summary>Class-like sheets in neither layout.</summary>
    public List<string> Unread { get; } = new();
}

public sealed record GuideClassBuild(string ClassName, GuideBuild Build);

public sealed class GuideClass
{
    public string Sheet { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Tips { get; set; } = "";
    public Dictionary<string, int> Ratings { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<GuideBuild> Builds { get; } = new();
    public List<List<string>> ConsumableSets { get; } = new();
    /// <summary>Skua skill strings from explicit "Combo: [...]" lines.</summary>
    public List<string> Combos { get; } = new();
}

public sealed class GuideBuild
{
    public string Name { get; set; } = "";
    public GuideEnhancement? Class { get; set; }
    public GuideEnhancement? Weapon { get; set; }
    public GuideEnhancement? Helm { get; set; }
    public GuideEnhancement? Cape { get; set; }
    public List<string> Consumables { get; set; } = new();

    public IEnumerable<(GuideSlot Slot, GuideEnhancement Enh)> Slots()
    {
        if (Class != null) yield return (GuideSlot.Class, Class);
        if (Weapon != null) yield return (GuideSlot.Weapon, Weapon);
        if (Helm != null) yield return (GuideSlot.Helm, Helm);
        if (Cape != null) yield return (GuideSlot.Cape, Cape);
    }
}

public sealed class GuideEnhancement
{
    /// <summary>The guide's text, e.g. "Lucky Spiral Carve".</summary>
    public string Raw { get; set; } = "";
    /// <summary>CoreAdvanced EnhancementType name (Lucky, Wizard…), or null for a Forge-family special.</summary>
    public string? Pattern { get; set; }
    /// <summary>CoreAdvanced WeaponSpecial / HelmSpecial / CapeSpecial name, or null.</summary>
    public string? Special { get; set; }
    /// <summary>The text names no known enhancement.</summary>
    public bool Unknown { get; set; }

    public override string ToString() => Raw;
}
