using System.Net;
using SkuaSim.Core.Data;

/// <summary>
/// AQW Wiki class catalog (Phase 0): the page parser and the polite updater, on real AQW Wiki pages saved on
/// 2026-12-10 (Fixtures\AqwWiki, verbatim downloads with the server's CRLF line endings; content CC BY-SA 3.0,
/// AQW Wiki contributors, https://aqwwiki.wikidot.com). Every expected value below was checked against the raw HTML.
/// No network: the updater talks to a fake handler that serves the same files and fails the test on anything else.
/// Self-contained so it can be called from CoreTests.RunAll with one line.
/// </summary>
internal static class AqwWikiClassCatalogTests
{
    private static readonly DateTime Fetched = new(2026, 12, 10, 1, 32, 56, DateTimeKind.Utc);

    public static void Run(string tempDir)
    {
        Console.WriteLine("32. Testing the AQW Wiki class catalog (parser on saved wiki pages, polite cached updater, offline rebuild)...");
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AqwWiki");
        Check(Directory.Exists(fixtures), $"fixtures folder missing: {fixtures}");
        string Page(string slug) => File.ReadAllText(Path.Combine(fixtures, slug + ".html"));

        // --- Rogue: a base class, no rank 10 passive, auto attack listed, long Notes with nested bullets.
        var rogueHtml = Page("rogue");
        Check(AqwWikiClassPage.Classify(rogueHtml) == WikiPageKind.ClassPage, "rogue is a class page");
        var rogue = AqwWikiClassPage.ParseClass(rogueHtml, "rogue", Fetched);
        Check(rogue.Name == "Rogue" && rogue.BaseName == "Rogue" && rogue.VariantMarkers.Count == 0, "rogue title");
        Check(rogue.ParseStatus == WikiParseStatus.Complete && rogue.ParseProblems.Count == 0,
            $"rogue parses completely ({rogue.ParseStatus}: {string.Join(" | ", rogue.ParseProblems)})");
        Check(rogue.WeaponDamagePercent?.Value == 175 && rogue.WeaponSpeed?.Value == 1.5 && rogue.WeaponDamagePercent.Raw == "175%, 1.5 speed",
            "rogue Weapon Damage: 175%, 1.5 speed");
        Check(rogue.StatModel == "Dodge Melee", $"rogue stat model ({rogue.StatModel})");
        Check(rogue.Tags.Contains("nr10p") && !rogue.HasRank10Passive, "rogue: tag nr10p and no rank 10 passive");
        Check(rogue.Skills.Select(s => s.Name).SequenceEqual(["Auto Attack", "Viper's Kiss", "Footwork", "Stiletto", "Opportunity's Strike"]),
            "rogue active skills in page order: " + string.Join(", ", rogue.Skills.Select(s => s.Name)));
        Check(rogue.Passives.Select(s => s.Name).SequenceEqual(["Elusive", "Incisive"]) && rogue.Passives.All(p => p.RankNeeded == 4 && p.Kind == "passive"),
            "rogue passives Elusive / Incisive at rank 4");
        var footwork = rogue.Skills.Single(s => s.Name == "Footwork");
        Check(footwork.RankNeeded == 2 && footwork.ManaCost?.Value == 20 && footwork.ManaCost.Raw == "20 Mana" &&
              footwork.CooldownSeconds?.Value == 16 && footwork.Type == "Physical" && footwork.IconFile == "Skill08.png",
            "Footwork: rank 2, 20 Mana, 16 Seconds, Physical");
        Check(footwork.Description == "Increases your Haste and Dodge by 30% for 7 seconds.", $"Footwork description verbatim ({footwork.Description})");
        Check(rogue.Skills.Concat(rogue.Passives).All(s => s.Magnitude == null),
            "no magnitude is ever filled from wiki words (unknown stays unknown)");
        Check(rogue.SameSkillsAs.Select(r => r.Slug).SequenceEqual(["classic-alpha-pirate", "classic-barber", "classic-pirate-class", "rogue-rare"]),
            "rogue 'same skills as' siblings: " + string.Join(", ", rogue.SameSkillsAs.Select(r => r.Slug)));
        Check(rogue.SimilarSkillsAs.Select(r => r.Slug).SequenceEqual(["renegade"]), "rogue 'similar skills as' Renegade (not the same spec)");
        Check(rogue.Notes.Contains("  Classic Barber."), "nested Notes bullets are indented");
        Check(rogue.DesignNotes.Count == 3 && rogue.DesignNotes.All(d => d.Url.StartsWith("https://www.aq.com/gamedesignnotes/", StringComparison.Ordinal)),
            "rogue links 3 Design Notes posts");
        Check(rogue.Attribution.PageThanks?.StartsWith("Thanks to Ana_Maria", StringComparison.Ordinal) == true, "page contributors credited");
        Check(rogue.Attribution.PageLicenseText?.Contains("Creative Commons Attribution-ShareAlike 3.0 License", StringComparison.Ordinal) == true &&
              !rogue.Attribution.PageLicenseText.Contains('\n'), $"licence line, one line ({rogue.Attribution.PageLicenseText})");

        // --- Chrono ShadowHunter: rank 10 passive, decimal cooldown, a Design Notes link with a text fragment.
        var csh = AqwWikiClassPage.ParseClass(Page("chrono-shadowhunter"), "chrono-shadowhunter", Fetched);
        Check(csh.ParseStatus == WikiParseStatus.Complete, $"chrono shadowhunter complete ({string.Join(" | ", csh.ParseProblems)})");
        Check(csh.WeaponDamagePercent?.Value == 105 && csh.WeaponSpeed?.Value == 0.15 && csh.StatModel == "Luck Hybrid", "CSH weapon / stat model");
        var fire = csh.Skills[0];
        Check(fire.Name == "Fire!" && fire.RankNeeded == 0 && fire.ManaCost?.Value == 15 && fire.CooldownSeconds?.Value == 0.2 && fire.Notes.Count == 4,
            "CSH auto attack 'Fire!': 15 Mana, 0.2 Seconds, 4 notes");
        Check(csh.HasRank10Passive && csh.Passives.Single(p => p.RankNeeded == 10).Name == "Blessed Ammunition", "CSH rank 10 passive Blessed Ammunition");
        var silver = csh.Skills.Single(s => s.Name == "Silver Bullet");
        Check(silver.PageIndex == 6 && silver.RankNeeded == 5, "PageIndex keeps the page order (passives sit between skills 4 and 5)");
        Check(csh.SameSkillsAs.Select(r => r.Slug).SequenceEqual(["chrono-shadowslayer-class"]), "CSH same skills as Chrono ShadowSlayer (Class)");

        // --- The content hash ignores line endings (git may check the fixture out as LF or CRLF).
        Check(AqwWikiClassPage.ContentHash(rogueHtml) == AqwWikiClassPage.ContentHash(rogueHtml.Replace("\r\n", "\n")) &&
              AqwWikiClassPage.ContentHash(rogueHtml.Replace("\r\n", "\n")) == AqwWikiClassPage.ContentHash(rogueHtml.Replace("\r\n", "\n").Replace("\n", "\r\n")),
            "content hash is the same for LF and CRLF copies");

        // --- Disambiguation pages lead to their class variants, with the section they are listed under.
        var ap = Page("archpaladin");
        Check(AqwWikiClassPage.Classify(ap) == WikiPageKind.Disambiguation, "archpaladin is a disambiguation page");
        var apTargets = AqwWikiClassPage.DisambiguationTargets(ap);
        Check(apTargets.Select(t => t.Slug).SequenceEqual(["archpaladin-0-ac", "archpaladin-ac"]) && apTargets.All(t => t.Section == "Classes"),
            "archpaladin -> (0 AC) / (AC) under 'Classes'");
        Check(AqwWikiClassPage.DisambiguationTargets(Page("blaze-binder")).Select(t => t.Title).SequenceEqual(["Blaze Binder (AC)", "Blaze Binder (Merge)"]),
            "blaze binder -> (AC) / (Merge)");
        Check(AqwClassNames.SplitVariant("Blaze Binder (Merge)") is ("Blaze Binder", ["Merge"]), "variant marker split");

        // --- A list page.
        var listHtml = Page("classes-with-no-rank-10-passive");
        Check(AqwWikiClassPage.Classify(listHtml) == WikiPageKind.ListPage, "no-rank-10 list is a list page");
        var entries = AqwWikiClassPage.ListEntries(listHtml);
        Check(entries.Count == 58 && entries.Any(e => e.Slug == "rogue") && entries.Select(e => e.Slug).Distinct().Count() == entries.Count,
            $"list entries: 58 unique incl. rogue (got {entries.Count})");

        // --- /classes, the full class list: 27 list boxes (one per letter, the first one empty) are all read.
        var all = AqwWikiClassPage.ListEntries(Page("classes"));
        Check(all.Count == 373 && all.Any(e => e.Title == "Dark BattleMage (Non-Legend)") && all.Any(e => e.Slug == "classic-legion-doomknight-ac"),
            $"/classes: 373 unique entries from every list box (got {all.Count})");
        // Its pager says "page 1 of 2": letter C holds more than 50 classes, the rest are on /classes/p/2.
        Check(AqwWikiClassPage.ListPageCount(Page("classes")) == 2 && AqwWikiClassPage.ListPageCount(listHtml) == 1,
            "/classes has 2 pages; a list without a pager has 1");
        Check(AqwClassNames.IsListPagePath("classes/p/2") && !AqwClassNames.IsListPagePath("classes/p/1") &&
              !AqwClassNames.IsListPagePath("classes/p/2/p/3") && !AqwClassNames.IsListPagePath("../p/2") &&
              AqwClassNames.CacheFileStem("classes/p/2") == "classes_p_2", "only '<slug>/p/<2..99>' list pages are fetchable");

        // --- Page variants met in the first full download (2026-12-10).
        // Royal BattleMage: the underline span wraps the bold skill title (other pages: bold around the span).
        var rbm = AqwWikiClassPage.ParseClass(Page("royal-battlemage"), "royal-battlemage", Fetched);
        Check(rbm.ParseStatus == WikiParseStatus.Complete &&
              rbm.Skills.Select(s => s.Name).SequenceEqual(["Arcane Strike", "Arcane Devastation", "Arcane Fire", "Explosive Shield", "Enchanted Blade"]),
            "Royal BattleMage skill titles in both nestings: " + string.Join(", ", rbm.Skills.Select(s => s.Name)));
        // Classic Legion DoomKnight (AC): no skills div, the skill blocks follow the bold "Skills:" label.
        var cldk = AqwWikiClassPage.ParseClass(Page("classic-legion-doomknight-ac"), "classic-legion-doomknight-ac", Fetched);
        Check(cldk.ParseStatus == WikiParseStatus.Complete &&
              cldk.Skills.Select(s => s.Name).SequenceEqual(["Auto Attack", "Touch of Doom", "Soul Siphon", "Legion Dark Blast", "Imminent Doom"]) &&
              cldk.Passives.Select(p => p.Name).SequenceEqual(["Dages' Favor", "Strength of the Legion", "Doom Armor"]) && cldk.HasRank10Passive,
            $"CLDK legacy layout ({cldk.ParseStatus}: {string.Join(" | ", cldk.ParseProblems)})");
        // Troll Spellsmith (0 AC): "Rank Needed: Rank 10".
        var troll = AqwWikiClassPage.ParseClass(Page("troll-spellsmith-0-ac"), "troll-spellsmith-0-ac", Fetched);
        Check(troll.ParseStatus == WikiParseStatus.Complete && troll.Passives.Single(p => p.Name == "Troll Control").RankNeeded == 10,
            "Troll Control: 'Rank 10' read as rank 10");
        // Dark BattleMage (Non-Legend): three release tabs with shop fields above one shared skill list.
        var dbm = AqwWikiClassPage.ParseClass(Page("dark-battlemage-non-legend"), "dark-battlemage-non-legend", Fetched);
        Check(dbm.ParseStatus == WikiParseStatus.Complete && dbm.Skills.Count == 5 && dbm.Passives.Count == 3,
            $"DBM complete with one skill list ({dbm.ParseStatus}: {string.Join(" | ", dbm.ParseProblems)})");
        Check(dbm.Releases.Select(r => r.Name).SequenceEqual(["Dark BattleMage (Seasonal Version)", "Dark BattleMage (2014 Version)", "Dark BattleMage (2013 Version)"]),
            "DBM releases: " + string.Join(", ", dbm.Releases.Select(r => r.Name)));
        Check(dbm.Releases[2].Fields.Any(f => f.Label == "Note" && f.Raw.Contains("Dark BattleMage 13", StringComparison.Ordinal)) &&
              dbm.Releases[1].Fields.Any(f => f.Label == "Locations") && dbm.Releases[1].Fields.All(f => f.Label != "Stat Model"),
            "each release keeps its own fields (2013: Note; 2014: Locations, no Stat Model)");
        Check(dbm.StatModel == "Power Caster" && dbm.Fields.Count(f => f.Label == "Price") == 1 && dbm.Fields.Single(f => f.Label == "Price").Raw == "2,000 AC",
            "the header holds the first (current) release only");
        Check(rogue.Releases.Count == 0 && cldk.Releases.Count == 0, "pages without release tabs have no releases");

        // --- robots.txt as served on 2026-12-10: class pages allowed, the paging patterns disallowed.
        var robots = RobotsRules.Parse(File.ReadAllText(Path.Combine(fixtures, "robots.txt")), AqwWikiFetcher.UserAgent);
        Check(robots.Allows("/rogue") && !robots.Allows("/classes/p/2/p/3/"), "robots.txt rules");

        TestUpdater(fixtures, Path.Combine(tempDir, "aqw_wiki"));
        Console.WriteLine("   AQW Wiki class catalog OK.");
    }

    /// <summary>Budget, resume, cache reuse, pacing and the offline rebuild, through a fake transport.</summary>
    private static void TestUpdater(string fixtures, string root)
    {
        var cacheDir = Path.Combine(root, "cache");
        var clock = Fetched;
        var waits = new List<TimeSpan>();
        Task Delay(TimeSpan t) { waits.Add(t); clock += t; return Task.CompletedTask; }
        var handler = new FixtureHandler(fixtures);
        var captured = new List<CapturedClassInfo> { new("Chrono ShadowHunter", 6, 120, ["gamedata.json"]) };
        var rotations = new List<RotationClassInfo> { new("Rogue", ["AdvancedSkills.json"]) };
        var catalog = new AqwClassCatalog();

        // Run 1: budget 2 = robots.txt + Rogue; the captured class must wait (pending, resumable).
        using (var fetcher = new AqwWikiFetcher(cacheDir, 2, handler: handler, delay: Delay, utcNow: () => clock))
        {
            var r1 = new AqwClassCatalogUpdater(fetcher).UpdateAsync(catalog,
                new ClassCatalogUpdateOptions { ClassNames = ["Rogue"], MaxRequests = 2 }, captured, rotations, clock).GetAwaiter().GetResult();
            Check(r1.RequestedUrls.SequenceEqual(["https://aqwwiki.wikidot.com/robots.txt", "https://aqwwiki.wikidot.com/rogue"]),
                "run 1 requests: " + string.Join(", ", r1.RequestedUrls));
            Check(r1.Pending == 1 && catalog.Classes.Select(c => c.Slug).SequenceEqual(["rogue"]), $"run 1: Rogue parsed, 1 pending ({r1.Pending})");
            Check(waits.Count == 1 && waits[0] >= AqwWikiFetcher.MinInterval - TimeSpan.FromMilliseconds(1), "a pause of 3 s before the 2nd request");
            Check(catalog.Classes[0].Links.AdvancedSkills?.Name == "Rogue", "Rogue linked to its Skua rotation");
        }

        // Run 2: new process-like fetcher, same cache: robots.txt and Rogue come from disk, only the new page is requested,
        // and the pause holds across runs (timestamp file).
        waits.Clear();
        using (var fetcher = new AqwWikiFetcher(cacheDir, 2, handler: handler, delay: Delay, utcNow: () => clock))
        {
            var r2 = new AqwClassCatalogUpdater(fetcher).UpdateAsync(catalog,
                new ClassCatalogUpdateOptions { ClassNames = ["Rogue"], MaxRequests = 2 }, captured, rotations, clock).GetAwaiter().GetResult();
            Check(r2.RequestedUrls.SequenceEqual(["https://aqwwiki.wikidot.com/chrono-shadowhunter"]), "run 2 requests: " + string.Join(", ", r2.RequestedUrls));
            Check(r2.Pending == 0 && catalog.Classes.Count == 2, "run 2: both classes, nothing pending");
            Check(waits.Count == 1, "the 3 s pause also holds across runs");
            Check(catalog.Classes.Single(c => c.Slug == "chrono-shadowhunter").Links.Captured?.Name == "Chrono ShadowHunter", "CSH linked to the captured class");
        }

        // Run 3: offline rebuild: no request at all (the handler fails the test if called), same parsed records.
        var catalogPath = Path.Combine(root, AqwClassCatalog.DefaultFileName);
        catalog.Save(catalogPath);
        var reloaded = AqwClassCatalog.TryLoad(catalogPath)!;
        handler.Forbidden = true;
        using (var fetcher = new AqwWikiFetcher(cacheDir, 0, handler: handler, delay: Delay, utcNow: () => clock))
        {
            var r3 = new AqwClassCatalogUpdater(fetcher).UpdateAsync(reloaded, new ClassCatalogUpdateOptions { Offline = true },
                captured, rotations, clock).GetAwaiter().GetResult();
            Check(r3.RequestsMade == 0 && handler.Calls == 3, "offline: no request");
        }
        Check(reloaded.Classes.Select(c => (c.Slug, c.ParseStatus, c.ContentSha256)).SequenceEqual(catalog.Classes.Select(c => (c.Slug, c.ParseStatus, c.ContentSha256))),
            "offline rebuild gives the same records");
        var coverage = AqwClassCatalogUpdater.CoverageMarkdown(reloaded);
        Check(coverage.Contains("Rogue", StringComparison.Ordinal) && coverage.Contains("Chrono ShadowHunter", StringComparison.Ordinal), "coverage lists both classes");
    }

    /// <summary>Serves the saved pages as the wiki would (200 + the file); anything else fails the test.</summary>
    private sealed class FixtureHandler(string folder) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public bool Forbidden { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Check(!Forbidden, $"unexpected network request: {request.RequestUri}");
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            var file = Path.Combine(folder, path == "robots.txt" ? path : path + ".html");
            Check(File.Exists(file), $"the test asked for a page with no saved copy: {request.RequestUri}");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(File.ReadAllText(file)) });
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed (AQW Wiki class catalog): " + message);
    }
}
