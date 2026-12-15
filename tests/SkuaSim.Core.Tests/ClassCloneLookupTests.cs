using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

/// <summary>
/// 58. The simulator uses the wiki's clone groups (World/ClassClones.cs; PLAN §3.2 item 14): a clone class with no rotation
/// of its own takes its clone's, a class with no captured skill damage takes its clone's captured data, a clone with no
/// spec takes the group's. The class pages are the real AQW Wiki ones of test 57 (Fixtures\AqwWiki: Acolyte = Witch,
/// The Collector = Vindicator Of They, the ambiguous Arachnomancer); only the user's skill file and the captured profiles are
/// small structures built here. Never shared: PossibleClones, ambiguous names; without the catalog nothing changes.
/// </summary>
internal static class ClassCloneLookupTests
{
    private static readonly DateTime Fetched = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Slugs =
    [
        "acolyte", "witch", "arachnomancer-0-ac", "arachnomancer-ac", "the-collector-class-ac", "vindicator-of-they-ac", "clawsuit"
    ];

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("58. Testing clone classes in the simulator: rotation, captured skill data and spec fallbacks (own data wins; possible clones and ambiguous names share nothing)...");
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AqwWiki");
        var catalog = new AqwClassCatalog
        {
            Classes = Slugs.Select(s => AqwWikiClassPage.ParseClass(File.ReadAllText(Path.Combine(fixtures, s + ".html")), s, Fetched)).ToList()
        };
        AqwClassClones.Apply(catalog);
        Check(catalog.CloneNamesOf("Witch").SequenceEqual(["Acolyte", "Witch"]), "fixture: Witch and Acolyte are one class");
        var dir = Path.Combine(tempDir, "class_clone_lookup");
        Directory.CreateDirectory(dir);
        var catalogPath = Path.Combine(dir, "aqw_classes.json");
        catalog.Save(catalogPath);

        // --- Helpers: clone names never include the class itself; unknown, ambiguous and catalog-less give nothing.
        Check(ClassClones.OthersOf(catalog, "Witch").SequenceEqual(["Acolyte"]) && ClassClones.OthersOf(catalog, "Acolyte").SequenceEqual(["Witch"]),
            "OthersOf: the other clones, canonical first, never itself");
        Check(ClassClones.OthersOf(catalog, "ClawSuit").Count == 0 && ClassClones.OthersOf(catalog, "No Such Class").Count == 0 &&
              ClassClones.OthersOf(catalog, "Arachnomancer").Count == 0 && ClassClones.OthersOf(null, "Witch").Count == 0,
            "no clone, unknown, ambiguous (Arachnomancer AC / 0 AC are only a possible clone) and a missing catalog share nothing");
        Check(catalog.PossibleClones.Any(p => p.Slugs.Contains("arachnomancer-ac")), "fixture: Arachnomancer is in PossibleClones");

        // --- Rotation: own entry wins, else the first clone's, else nothing.
        var skillsPath = Path.Combine(dir, "UserAdvancedSkills.json");
        File.WriteAllText(skillsPath, """
        { "Acolyte": { "Base": { "skillUseMode": "WaitForCooldown", "skillTimeout": 150, "skills": [ { "skillId": 1 }, { "skillId": 3 } ] } },
          "The Collector": { "Base": { "skillUseMode": "UseIfAvailable", "skillTimeout": 99, "skills": [ { "skillId": 2 } ] } },
          "Arachnomancer": { "Base": { "skills": [ { "skillId": 4 } ] } },
          "ClawSuit": { "Base": { "skills": [ { "skillId": 5 } ] } } }
        """);
        var sets = AdvancedSkillSets.Load([skillsPath]);
        var fromClone = ClassClones.FindRotation(sets, catalog, "Witch", "Base");
        Check(fromClone is { CloneName: "Acolyte" } && fromClone.Value.Rotation.SkillIds.SequenceEqual([1, 3]) &&
              fromClone.Value.Rotation.Source.Contains("Acolyte"), "Witch has no entry: Acolyte's rotation");
        Check(sets.Find("The Collector", "Base")?.SkillIds.SequenceEqual([2]) == true, "own entry exists: Find returns it (the caller never asks the clones)");
        Check(ClassClones.FindRotation(sets, catalog, "Vindicator Of They", "Base") is { CloneName: "The Collector" },
            "a clone group member takes another member's rotation, whichever page is canonical");
        Check(ClassClones.FindRotation(sets, catalog, "Arachnomancer AC", "Base") == null &&
              ClassClones.FindRotation(sets, catalog, "Arachnomancer", "Base") == null, "possible clones and ambiguous names get no rotation");
        Check(ClassClones.FindRotation(sets, null, "Witch", "Base") == null, "no catalog: no clone rotation");

        // --- Captured skill data: own wins, else the first clone that has it, else the own (possibly empty) profile.
        var data = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        CapturedClassProfile Profile(string name, bool withDamage)
        {
            var p = new CapturedClassProfile { Name = name, SamplesObserved = 10 };
            if (withDamage)
                p.SkillCombatByProfile["30|R10|W0:0"] = new CapturedSkillCombat();
            return p;
        }
        data.Classes["Acolyte"] = Profile("Acolyte", true);
        data.Classes["Witch"] = Profile("Witch", false);
        data.Classes["Vindicator Of They"] = Profile("Vindicator Of They", true);
        data.Classes["The Collector"] = Profile("The Collector", true);
        data.Classes["Arachnomancer"] = Profile("Arachnomancer", true);
        data.Classes["Arachnomancer (AC)"] = Profile("Arachnomancer (AC)", true);
        var gamePath = Path.Combine(dir, "gamedata.json");
        File.WriteAllText(gamePath, JsonConvert.SerializeObject(data));
        var gameData = GameDataCatalog.Load(gamePath, null, includeContributions: false);
        (CapturedClassProfile? Source, string? CloneName) Source(string cls, AqwClassCatalog? cat = null) =>
            ClassClones.CapturedSkillSource(cat ?? catalog, gameData, cls, gameData.FindClassProfile(cls));
        Check(Source("Witch") is { CloneName: "Acolyte", Source.Name: "Acolyte" }, "Witch has no captured damage: Acolyte's");
        Check(Source("The Collector") is { CloneName: null, Source.Name: "The Collector" }, "own captured damage always wins, even over the canonical clone");
        Check(Source("Arachnomancer (AC)") is { CloneName: null, Source.Name: "Arachnomancer (AC)" }, "a possible clone with its own data keeps it");
        gameData.Captured.Classes["Arachnomancer (AC)"] = Profile("Arachnomancer (AC)", false);
        Check(Source("Arachnomancer (AC)") is { CloneName: null, Source.Name: "Arachnomancer (AC)" }, "possible clones (Arachnomancer AC / 0 AC) never borrow each other's data");
        Check(Source("Witch", new AqwClassCatalog()) is { CloneName: null, Source.Name: "Witch" }, "an empty catalog: own profile as before");

        // --- Spec: a clone without a spec of its own uses the group's.
        var specs = new ClassSpecsFile
        {
            Specs = [new ClassSpec { Id = "acolyte", Name = "Acolyte", Members = [new ClassSpecMember { Slug = "acolyte", Name = "Acolyte" }] },
                     new ClassSpec { Id = "arachnomancer-0-ac", Name = "Arachnomancer", Members = [new ClassSpecMember { Slug = "arachnomancer-0-ac", Name = "Arachnomancer (0 AC)" }] }]
        };
        Check(ClassClones.FindSpec(specs, catalog, "Witch")?.Id == "acolyte" && ClassClones.FindSpec(specs, null, "Witch") == null,
            "Witch uses Acolyte's spec; without the catalog it has none");
        Check(ClassClones.FindSpec(specs, catalog, "Arachnomancer (AC)") == null, "a possible clone never gets another page's spec");

        // --- End to end in a run: the rotation comes from the clone, reported as synthesized; an own entry stays silent.
        var script = Path.Combine(dir, "CloneBot.cs");
        File.WriteAllText(script, """
        using Skua.Core.Interfaces;
        using Skua.Core.Models.Skills;
        public class CloneBot
        {
            public void ScriptMain(IScriptInterface bot)
            {
                bot.Skills.LoadAdvanced(bot.Player.CurrentClass?.Name, false, ClassUseMode.Base);
                bot.Log($"MODE={bot.Skills.SkillUseMode}/{bot.Skills.SkillTimeout}");
            }
        }
        """);
        SimulationReport Run(string cls, string? catalogFile) => new SimulationRunner(installation).Run(new SimulationRunOptions
        {
            ScriptPath = script,
            GameDataPath = gamePath,
            AdvancedSkillsPaths = [skillsPath],
            ClassCatalogPath = catalogFile ?? Path.Combine(dir, "no_such_catalog.json"),
            Scenario = new Scenario
            {
                Name = "Clone rotation",
                Seed = 7,
                Player = new PlayerSetup { Level = 30, Class = cls, ClassRank = 10, Invulnerable = true },
                Location = new LocationSetup { Map = "dummyarena", Cell = "r1", Pad = "Left" },
                Maps = new Dictionary<string, MapSetup>(StringComparer.OrdinalIgnoreCase)
                {
                    ["dummyarena"] = new MapSetup { Cells = new List<string> { "Enter", "r1" } }
                },
                Limits = new LimitsSetup { MaxVirtualMinutes = 1, MaxRealSeconds = 60 }
            }
        });
        string Mode(SimulationReport r) => r.ScriptLogs.Select(l => l.Text).FirstOrDefault(t => t.StartsWith("MODE=")) ?? "";
        var witch = Run("Witch", catalogPath);
        Check(witch.Outcome == SimulationOutcome.Completed && Mode(witch) == "MODE=WaitForCooldown/150", $"Witch runs Acolyte's rotation: {Mode(witch)} {witch.ExceptionText}");
        Check(witch.SynthesizedData.Any(s => s.Key == "class-clone-rotation:witch" && s.Description.Contains("'Acolyte'")), "the clone rotation is reported as synthesized");
        Check(witch.SynthesizedData.Any(s => s.Key == "class-clone-data:witch" && s.Description.Contains("'Acolyte'")),
            "Witch has no captured skill damage: Acolyte's is used and reported as synthesized");
        var acolyte = Run("Acolyte", catalogPath);
        Check(Mode(acolyte) == "MODE=WaitForCooldown/150" && !acolyte.SynthesizedData.Any(s => s.Key.StartsWith("class-clone-", StringComparison.Ordinal)),
            "a class with its own entry uses it and reports nothing");
        var noCatalog = Run("Witch", null);
        Check(!noCatalog.SynthesizedData.Any(s => s.Key.StartsWith("class-clone-", StringComparison.Ordinal)) && Mode(noCatalog) != "MODE=WaitForCooldown/150",
            $"without the catalog file the old behavior (generic rotation, no clone data): {Mode(noCatalog)}");
        var again = Run("Witch", catalogPath);
        Check(Mode(again) == Mode(witch) && again.FinalState.TotalDamageDealt == witch.FinalState.TotalDamageDealt, "the same run twice is identical");
        Console.WriteLine("   OK: own data wins; clone fallbacks reported; possible clones, ambiguous names and a missing catalog share nothing.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Class clone lookup: " + message);
    }
}
