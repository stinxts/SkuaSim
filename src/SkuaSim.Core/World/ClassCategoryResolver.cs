using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>Where a class's category came from, most trusted first.</summary>
public enum ClassCategorySource
{
    /// <summary>The <c>sClassCat</c> of a captured <c>updateClass</c> packet.</summary>
    Packet,
    /// <summary>Captured innate stats (<c>_STR</c>… of full <c>stu</c> packets) that equal one category's <c>getCategoryStats</c>.</summary>
    CapturedInnateStats,
    /// <summary>The AQW Wiki class page's "Stat Model" (data\aqw_classes.json).</summary>
    WikiCatalog,
    /// <summary>SkuaSim's archetype table (invented; reported with <c>Trace.Synthesize</c>).</summary>
    Archetype
}

public sealed record ClassCategoryResolution(ClassCategory Category, ClassCategorySource Source, string Basis)
{
    public bool IsSynthesized => Source == ClassCategorySource.Archetype;
}

/// <summary>
/// Class name → category from the AQW Wiki class catalog (<c>WikiClassRecord.StatModel</c>, the page's "Stat Model"
/// field). The wiki uses the same eight labels as the client's stats panel (<c>getCatDefinition</c>). A name whose
/// pages disagree is left out (ambiguous).
/// </summary>
public sealed class ClassCategoryIndex
{
    private readonly Dictionary<string, (ClassCategory Category, string Page)> _byName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _conflicts = new(StringComparer.Ordinal);

    public int Count => _byName.Count;

    public static ClassCategoryIndex FromCatalog(AqwClassCatalog catalog)
    {
        var index = new ClassCategoryIndex();
        foreach (var record in catalog.Classes)
        {
            if (CoreStatRatings.ParseCategory(record.StatModel) is not { } category)
                continue;
            foreach (var name in new[] { record.Name, record.BaseName }.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal))
                index.Add(name.Trim(), category, record.Url);
        }
        return index;
    }

    public static ClassCategoryIndex? TryLoad(string? path) =>
        AqwClassCatalog.TryLoad(path) is { } catalog ? FromCatalog(catalog) : null;

    public void Add(string name, ClassCategory category, string page)
    {
        if (_conflicts.Contains(name))
            return;
        if (_byName.TryGetValue(name, out var existing) && existing.Category != category)
        {
            _byName.Remove(name);
            _conflicts.Add(name);
            return;
        }
        _byName.TryAdd(name, (category, page));
    }

    /// <summary>The class's category by the catalog's name rules (exact, case, normalized); null when absent or ambiguous.</summary>
    public (ClassCategory Category, string Name, string Page)? Find(string className)
    {
        var (match, _, ambiguous) = AqwClassNames.Find(className, _byName.Keys);
        if (match == null || ambiguous)
            return null;
        var (category, page) = _byName[match];
        return (category, match, page);
    }
}

/// <summary>
/// Picks the class category for <c>applyCoreStatRatings</c>: the packet's <c>sClassCat</c> (once the Collector stores
/// it), else the category whose innate stats equal the captured base stats, else the AQW Wiki's "Stat Model", else
/// the archetype table's stat model (synthesized).
/// </summary>
public static class ClassCategoryResolver
{
    public static ClassCategoryResolution Resolve(
        string className,
        string? packetCategory,
        CapturedClassProfile? captured,
        ClassCategoryIndex? wiki,
        ClassArchetype archetype,
        string archetypeBasis)
    {
        if (CoreStatRatings.ParseCategory(packetCategory) is { } fromPacket)
            return new(fromPacket, ClassCategorySource.Packet, $"captured sClassCat \"{packetCategory}\"");

        if (captured != null && FitInnateStats(captured) is { } fit)
            return new(fit.Category, ClassCategorySource.CapturedInnateStats,
                $"captured innate stats match {fit.Category} in {fit.Votes} of {fit.Decided} snapshots");

        if (wiki?.Find(className) is { } page)
            return new(page.Category, ClassCategorySource.WikiCatalog, $"AQW Wiki \"{page.Name}\" Stat Model ({page.Page})");

        var category = CoreStatRatings.FromStatModel(archetype.StatModel);
        return new(category, ClassCategorySource.Archetype, $"SkuaSim archetype stat model {archetype.StatModel} ({archetypeBasis})");
    }

    /// <summary>
    /// Votes over every captured snapshot with base stats: a snapshot votes when exactly one category's innate stats
    /// equal its <c>_X</c> values at its level. The winner needs more than half of the votes, so a few rows written under
    /// the wrong class during a class change (MECHANICS_RESEARCH.md §2: 124 rows, 0.7 %) cannot decide it.
    /// </summary>
    public static (ClassCategory Category, int Votes, int Decided)? FitInnateStats(CapturedClassProfile captured)
    {
        var votes = new int[Enum.GetValues<ClassCategory>().Length];
        var decided = 0;
        foreach (var snap in captured.StatsByProfile.Values.Concat(captured.StatsByLevel.Values))
        {
            if (snap.BaseStats is not { Count: > 0 } baseStats)
                continue;
            var matches = CoreStatRatings.MatchInnateStats(snap.Level, baseStats);
            if (matches.Count != 1)
                continue;
            votes[(int)matches[0]]++;
            decided++;
        }
        if (decided == 0)
            return null;
        var best = 0;
        for (var i = 1; i < votes.Length; i++)
            if (votes[i] > votes[best])
                best = i;
        return votes[best] * 2 > decided ? ((ClassCategory)best, votes[best], decided) : null;
    }
}
