using System.Text.Json;
using SkuaSim.Core.Data;

/// <summary>
/// Clone classes in the AQW class catalog (<see cref="AqwClassClones"/>, <see cref="AqwClassCatalog.OriginalOf"/>) and
/// the parser fixes found while importing the whole class list, on real AQW Wiki pages copied from the importer cache
/// (Fixtures\AqwWiki, downloaded 2026-12-10; content CC BY-SA 3.0, AQW Wiki contributors, https://aqwwiki.wikidot.com).
/// Every expected value was checked against the raw HTML. No network.
/// </summary>
internal static class ClassClonesTests
{
    private static readonly DateTime Fetched = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    private static readonly string[] Slugs =
    [
        "acolyte", "witch", "archpaladin-0-ac", "archpaladin-ac", "arachnomancer-0-ac", "arachnomancer-ac",
        "the-collector-class-ac", "vindicator-of-they-ac", "infinite-dark-caster-ac", "evolved-dark-caster",
        "glacial-berserker-class-0-ac", "glacial-berserker-class-ac", "chaos-avenger-member-preview", "thief-of-hours-ac", "clawsuit"
    ];

    public static void Run(string tempDir)
    {
        Console.WriteLine("57. Testing clone classes in the AQW class catalog (wiki 'same skills as', identical skills, OriginalOf) and the import parser fixes...");
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AqwWiki");
        WikiClassRecord Parse(string slug) => AqwWikiClassPage.ParseClass(File.ReadAllText(Path.Combine(fixtures, slug + ".html")), slug, Fetched);

        // --- Parser fixes from real page shapes.
        var preview = Parse("chaos-avenger-member-preview");
        Check(preview.SameSkillsAs.All(l => l.Slug != "chaos-avenger"),
            "'This class formerly had the same skills as Chaos Avenger' is history, not a link: " + string.Join(", ", preview.SameSkillsAs.Select(l => l.Slug)));
        Check(preview.SameSkillsAs.Select(l => l.Slug).SequenceEqual(["berserker", "beta-berserker", "brutal-berserker-class"]),
            "the current 'same skills as' list stays");
        var thief = Parse("thief-of-hours-ac");
        var exterminate = thief.Passives.SingleOrDefault(p => p.Name == "EXTERMINATE");
        Check(exterminate is { RankNeeded: 4, Kind: "passive" }, "plain 'Rank Needed: 4' / 'Type: Passive Ability' lines are read (thief-of-hours-ac)");
        Check(thief.ParseStatus == WikiParseStatus.Complete, $"thief-of-hours-ac complete ({string.Join(" | ", thief.ParseProblems)})");
        var claw = Parse("clawsuit").Skills.Single(s => s.Name == "Jacknife Frost");
        Check(claw.RankNeeded == 1 && claw.ManaCost?.Value == 20, "'Rank Needed: 1' followed by a plain 'Mana Cost 20 Mana' line (clawsuit)");
        var glacialAc = Parse("glacial-berserker-class-ac");
        var glacial0 = Parse("glacial-berserker-class-0-ac");
        Check(glacialAc.Skills.Concat(glacialAc.Passives).All(s => s.Name.Length > 0) &&
              glacialAc.Skills.Count + glacialAc.Passives.Count == glacial0.Skills.Count + glacial0.Passives.Count &&
              glacialAc.Skills[0].Name == glacial0.Skills[0].Name && glacialAc.Skills[0].PageIndex == 0,
            "the 'Old' item-description block in the skills div is not a skill (glacial-berserker-class-ac)");
        Check(glacialAc.Unparsed.Any(u => u.Text.StartsWith("The ice crystals", StringComparison.Ordinal)), "its text is kept, not dropped");

        // --- Clone groups.
        var catalog = new AqwClassCatalog { Classes = Slugs.Select(Parse).ToList() };
        AqwClassClones.Apply(catalog);
        ClassCloneGroup? GroupOf(string slug) => catalog.CloneGroups.SingleOrDefault(g => g.Members.Any(m => m.Slug == slug));
        WikiClassRecord Rec(string slug) => catalog.Classes.Single(c => c.Slug == slug);

        var witchGroup = GroupOf("witch");
        Check(witchGroup != null && witchGroup.Members.Select(m => m.Slug).SequenceEqual(["acolyte", "witch"]) && witchGroup.CanonicalSlug == "acolyte",
            "Acolyte and Witch are one class (wiki: 'This class has the same skills as Witch.')");
        Check(Rec("witch").CloneOf == "Acolyte" && Rec("acolyte").CloneOf == null &&
              Rec("witch").CloneEvidence.Contains("wiki (Acolyte): \"This class has the same skills as Witch.\""),
            "Witch.CloneOf = Acolyte with the wiki quote: " + string.Join(" | ", Rec("witch").CloneEvidence));
        Check(GroupOf("archpaladin-ac")?.Members.Count == 2 && Rec("archpaladin-ac").CloneOfSlug == "archpaladin-0-ac",
            "the AC and 0 AC pages of ArchPaladin are one class");
        Check(GroupOf("arachnomancer-ac") == null &&
              catalog.PossibleClones.Any(p => p.Kind == "wiki-says-same-skills-differ" && p.Slugs.SequenceEqual(["arachnomancer-0-ac", "arachnomancer-ac"])),
            "Arachnomancer AC / 0 AC: the wiki says 'same skills' but Spider Bite's cooldown differs (2 vs 1.5 s): possible clone only");
        var collector = Rec("the-collector-class-ac");
        Check(collector.CloneOfSlug == "vindicator-of-they-ac" && collector.CloneEvidence.Any(e => e.EndsWith("(skill names differ, numbers match)", StringComparison.Ordinal)),
            "The Collector = Vindicator Of They (renamed skills, same numbers): " + string.Join(" | ", collector.CloneEvidence));
        Check(Rec("infinite-dark-caster-ac").CloneOfSlug == "evolved-dark-caster" &&
              Rec("infinite-dark-caster-ac").CloneEvidence.Any(e => e.Contains("[This item has the same skills as the Evolved Dark Caster Class]".Trim('[', ']'), StringComparison.Ordinal)),
            "the description's '[This item has the same skills as the Evolved Dark Caster Class]' is wiki evidence too");
        Check(Rec("glacial-berserker-class-ac").CloneOfSlug == "glacial-berserker-class-0-ac", "Glacial Berserker AC / 0 AC grouped after the parser fix");
        Check(Rec("clawsuit").CloneOf == null && GroupOf("clawsuit") == null, "a class without a clone stays alone");
        Check(catalog.CloneGroups.All(g => g.Evidence.Count > 0 && g.Members.Count > 1), "every group carries its evidence");

        // --- Lookup.
        Check(catalog.OriginalOf("Witch") == "Acolyte" && catalog.OriginalOf("Acolyte") == "Acolyte", "OriginalOf(Witch) = Acolyte");
        Check(catalog.OriginalOf("ArchPaladin") == "ArchPaladin" && catalog.OriginalOf("ArchPaladin (AC)") == "ArchPaladin",
            "a base name covers its AC and 0 AC pages");
        Check(catalog.OriginalOf("the collector") == "Vindicator Of They", "names match like the rest of the catalog (case, spacing)");
        Check(catalog.CloneNamesOf("The Collector").SequenceEqual(["Vindicator Of They", "The Collector"]), "CloneNamesOf: canonical first");
        Check(catalog.OriginalOf("Arachnomancer") == null && catalog.CloneNamesOf("Arachnomancer").Count == 0,
            "an ambiguous name (two pages of different classes) is never resolved by guessing");
        Check(catalog.OriginalOf("ClawSuit") == "ClawSuit" && catalog.OriginalOf("No Such Class") == null && catalog.OriginalOf(null) == null,
            "own name for a class without clones; null when unknown");

        // --- Deterministic: the same groups whatever the page order.
        var shuffled = new AqwClassCatalog { Classes = Slugs.Reverse().Select(Parse).ToList() };
        AqwClassClones.Apply(shuffled);
        Check(JsonSerializer.Serialize(shuffled.CloneGroups) == JsonSerializer.Serialize(catalog.CloneGroups) &&
              JsonSerializer.Serialize(shuffled.PossibleClones) == JsonSerializer.Serialize(catalog.PossibleClones),
            "clone groups do not depend on page order");

        // --- Schema 1 files still load (the new fields start empty).
        var oldPath = Path.Combine(tempDir, "aqw_classes_v1.json");
        File.WriteAllText(oldPath, "{\"SchemaVersion\":1,\"Classes\":[{\"Name\":\"Witch\",\"BaseName\":\"Witch\",\"Slug\":\"witch\"}]}");
        var old = AqwClassCatalog.TryLoad(oldPath);
        Check(old != null && old.SchemaVersion == 1 && old.CloneGroups.Count == 0 && old.Classes[0].CloneOf == null &&
              old.Classes[0].CloneEvidence.Count == 0 && old.OriginalOf("Witch") == "Witch", "a version-1 catalog loads; no clone data until rebuilt");
        Check(AqwClassCatalog.CurrentSchemaVersion == 2, "schema version 2");

        Console.WriteLine($"   -> {catalog.CloneGroups.Count} clone groups and {catalog.PossibleClones.Count} possible clones on {Slugs.Length} real pages.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Class clones: " + message);
    }
}
