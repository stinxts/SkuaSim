using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>
/// Clone classes (AQW Wiki: pages whose skills are identical, <see cref="AqwClassCatalog.CloneGroups"/>) work the same way
/// in the simulator. Only skill-level data is shared: the rotation, captured skill damage / mana / sustain and the
/// mechanics spec. Never shared: stat model, category, stat weights, weapon, ranks, price, and anything from
/// <see cref="AqwClassCatalog.PossibleClones"/>. A name that is unknown or ambiguous (<see cref="AqwClassCatalog.CloneNamesOf"/>
/// is empty) shares nothing. Without the catalog (null) everything behaves as before. Data tier: below the class's own
/// captured data, above synthesized fallback (always reported with Trace.Synthesize).
/// </summary>
public static class ClassClones
{
    /// <summary>The clone names to try for <paramref name="className"/>, canonical first, never the class itself.</summary>
    public static IReadOnlyList<string> OthersOf(AqwClassCatalog? catalog, string? className)
    {
        if (catalog == null || string.IsNullOrWhiteSpace(className))
            return [];
        var own = AqwClassNames.Key(AqwClassNames.SplitVariant(className.Trim()).BaseName);
        return catalog.CloneNamesOf(className)
            .Where(n => !string.Equals(AqwClassNames.Key(n), own, StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    /// The captured profile whose skill data (damage per skill, mana, sustain, slots) the class uses. The class's own when it
    /// has captured skill damage; else the first clone (canonical first) that has it, with that clone's name.
    /// </summary>
    public static (CapturedClassProfile? Source, string? CloneName) CapturedSkillSource(
        AqwClassCatalog? classCatalog, GameDataCatalog data, string className, CapturedClassProfile? own)
    {
        if (own?.SkillCombatByProfile is { Count: > 0 })
            return (own, null);
        foreach (var name in OthersOf(classCatalog, className))
            if (data.FindClassProfile(name) is { SkillCombatByProfile.Count: > 0 } clone)
                return (clone, name);
        return (own, null);
    }

    /// <summary>The first clone (canonical first) that has a usable rotation for the mode, when the class has none of its own.</summary>
    public static (SkillRotation Rotation, string CloneName)? FindRotation(
        AdvancedSkillSets sets, AqwClassCatalog? catalog, string? className, string? mode)
    {
        foreach (var clone in OthersOf(catalog, className))
            if (sets.Find(clone, mode) is { } rotation)
                return (rotation, clone);
        return null;
    }

    /// <summary>
    /// The mechanics spec of a class: by a member page name, the spec name or a cited alias (case-insensitive). A clone with
    /// no spec of its own uses the first clone name's spec (<c>spec.Members</c>, compared by <see cref="AqwClassNames.Key"/>).
    /// </summary>
    public static ClassSpec? FindSpec(ClassSpecsFile file, AqwClassCatalog? catalog, string name)
    {
        bool Eq(string? a) => string.Equals(a?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
        var own = file.Specs.FirstOrDefault(s => s.Members.Any(m => Eq(m.Name))) ??
                  file.Specs.FirstOrDefault(s => Eq(s.Name)) ??
                  file.Specs.FirstOrDefault(s => s.Aliases.Any(a => Eq(a.Name)));
        if (own != null)
            return own;
        foreach (var clone in OthersOf(catalog, name))
        {
            var key = AqwClassNames.Key(clone);
            if (file.Specs.FirstOrDefault(s => s.Members.Any(m => AqwClassNames.Key(m.Name) == key)) is { } spec)
                return spec;
        }
        return null;
    }
}
