using System.Net;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;

/// <summary>
/// 118. The AQW Wiki as the last source of consumable effects (Data/UsableItemWiki.cs, UsableItems.cs). The page samples are the
/// description and note lines of real wiki pages (fetched 2026-12-25), cut down; the network is never used.
/// <c>SKUASIM_CORE_ONLY=wikiitems</c> runs it.
/// </summary>
internal static class WikiItemsTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed (wiki items): " + message);
    }

    private static string Page(string description, params string[] notes) =>
        "<div id=\"page-content\"><p>Shop: <a href=\"/some-shop\">Some Shop</a></p><p><strong>Description:</strong> " + description +
        "</p><p><strong>Notes:</strong></p><ul>" + string.Concat(notes.Select(n => $"<li>{n}</li>")) + "<li>Stacks up to 99.</li><li>Thanks to someone.</li></ul></div><div class=\"page-info-break\"></div>";

    private const string SpeedText = "This potion grants 20% additional haste when consumed.";
    private const string RighteousText = "Restores a significant amount of health and applies Righteous increasing all healing received by 25% for 15 seconds.";

    private static readonly Dictionary<string, string> Pages = new()
    {
        ["potion-of-speed"] = Page(SpeedText, "Effect lasts for 15 seconds.", "Effect lasts 15 seconds.", "Cooldown lasts for 60 seconds."),
        ["potent-vigor-potion"] = "<div id=\"page-content\"><p>Potent Vigor Potion usually refers to:</p><a href=\"/potent-vigor-potion-ac\">AC</a><a href=\"/potent-vigor-potion-non-ac\">Non-AC</a></div>",
        ["potent-vigor-potion-ac"] = Page(RighteousText),
        ["potent-vigor-potion-non-ac"] = Page(RighteousText)
    };

    private sealed class Handler : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            var path = request.RequestUri!.AbsolutePath.TrimStart('/');
            return Task.FromResult(path == "robots.txt" || Pages.ContainsKey(path)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Pages.GetValueOrDefault(path, "")) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static string Mods(IEnumerable<StatMod> mods) => string.Join(",", mods.Select(m => $"{m.Stat}{m.Amount.Value:+0;-0}"));

    public static void Run(string tempDir)
    {
        Console.WriteLine("118. Testing wiki texts of consumables...");
        var dir = Path.Combine(tempDir, "wikiitems");
        Directory.CreateDirectory(dir);
        TestLines();
        TestCatalogAndUpdate(dir);
        TestSnapshot(dir);
    }

    private static void TestLines()
    {
        ConsumableText Read(bool hostile, params string[] lines) => ConsumableText.ReadWiki("", lines, hostile);

        var elders = Read(false, "Applies Elders' Despair, increasing Damage Over Time boost by 50%, Crit Chance by 50%, and Haste by 25% for 15 seconds.", "Cooldown lasts 60 seconds.");
        Assert(Mods(elders.StatMods) == "crit+50,haste+25" && elders.DurationMs == 15000 && elders.CooldownMs == 60000 && elders.AuraName == "Elders' Despair" &&
               elders.Words.Contains("damage over time boost"), $"A list of numbers: {Mods(elders.StatMods)}, {elders.AuraName}");
        var cake = Read(false, "Applies Cuppycake, increasing Haste by 25% and reducing Hit Chance by 50% for 16.5 seconds.");
        Assert(Mods(cake.StatMods) == "haste+25,hit-50" && cake.DurationMs == 16500 && cake.Words.Count == 0, "Decimal seconds: " + cake.DurationMs);
        var water = Read(false, "Applies Eau de Vie, applying a small HoT and reducing Incoming Damage by 10% for 20 seconds.");
        Assert(Mods(water.StatMods) == "damageIn-10" && water.Words.Contains("hot"), "A heal over time without a size stays open");

        var mystify = Read(true, "Reduces Hit Chance by 50%.", "Cooldown lasts 45 seconds.");
        Assert(mystify.StatMods.Count == 0 && mystify.TargetMods.Count == 0 && mystify.Words.Any(w => w.Contains("does not apply")), "A target change SkuaSim has no rule for stays open");
        var will = Read(true, "Removes the effects of Eye of the Storm on yourself, while also increasing your Dodge by 6,000% for 3 seconds.", "Cooldown is 16 seconds.");
        Assert(Mods(will.StatMods) == "dodge+6000" && will.DurationMs == 3000 && will.CooldownMs == 16000, "'your' is the player: " + Mods(will.StatMods));

        var mutation = Read(false, "Applies one of the following auras when consumed:");
        var fire = Read(true, "Has a chance to apply Burning to the target, casting a high DoT for 6 seconds.", "Cooldown lasts 20 seconds.");
        Assert(mutation.StatMods.Count == 0 && fire.DurationMs == null && fire.AuraName == null && fire.CooldownMs == 20000, "Chance and random picks give no numbers");
        Assert(ConsumableText.Read("Use to increase your critical strike chance by 20%, but reduces your evasion by 5% for 15 minutes.").Words.Count == 0, "'but' does not join a list");
        Console.WriteLine("   OK: wiki note lines read by rule; chance, random and unapplied target effects stay open");
    }

    /// <summary>A snapshot keeps its own copy of the wiki file; one made without it never reads the live one.</summary>
    private static void TestSnapshot(string dir)
    {
        var data = Path.Combine(dir, "gamedata.json"); // written by the test before, with the wiki file beside it
        var live = Path.Combine(dir, UsableItemWiki.DefaultFileName);
        var root = DataSnapshot.FolderFor(data);
        DataSnapshot Create(string name) => DataSnapshot.Create(name, data, null, null, root, new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc));
        bool Known(DataSnapshot s) => GameDataCatalog.Load(s.GameDataPath, null).Usables.Find(5575, "Potion of Speed", "Item")!.HasKnownEffect;

        File.Move(live, live + ".away");
        var old = Create("without");
        File.Move(live + ".away", live);
        var with = Create("with");
        Assert(with.Manifest.Files.Any(f => f.Name == UsableItemWiki.DefaultFileName && f.Sha256.Length == 64) && with.Verify().Count == 0, "The file is in the manifest");
        Assert(old.Manifest.Files.All(f => f.Name != UsableItemWiki.DefaultFileName) && !Known(old), "A snapshot without the file does not read the live one");

        File.Move(live, live + ".away");
        Assert(Known(with), "The snapshot reads its own copy");
        File.Move(live + ".away", live);
        File.AppendAllText(Path.Combine(with.Directory, UsableItemWiki.DefaultFileName), " ");
        Assert(with.Verify().Single().Contains(UsableItemWiki.DefaultFileName, StringComparison.Ordinal), "A changed file is reported");
        Console.WriteLine("   OK: snapshots freeze the wiki file, report changes to it, and an older one never reads the live file");
    }

    private static void TestCatalogAndUpdate(string dir)
    {
        var db = new GameDatabase { SchemaVersion = GameDatabase.CurrentSchemaVersion };
        void Item(int id, string name, string meta, string text) =>
            db.Items[id] = new() { ID = id, Name = name, Category = "Item", FileLink = "potion", FileName = "icp", Meta = meta, Description = text, MaxStack = 99 };
        Item(5575, "Potion of Speed", "205", SpeedText);
        Item(10819, "Wind at your Back", "205", "This potions grants 20% additional haste when consumed.");
        Item(27205, "Potent Vigor Potion", "455", "");

        var plain = new UsableItemCatalog(db);
        Assert(plain.Find(5575, "Potion of Speed", "Item") is { HasKnownEffect: false, CooldownMs: null, WikiNote: null }, "Without the file nothing changes");

        var handler = new Handler();
        var wiki = new UsableItemWiki();
        UsableItemWiki.UpdateResult Update(int budget)
        {
            using var fetcher = new AqwWikiFetcher(Path.Combine(dir, "cache"), budget, handler: handler, delay: _ => Task.CompletedTask);
            return wiki.UpdateAsync(plain, fetcher).GetAwaiter().GetResult();
        }
        var none = Update(0);
        Assert(none.Written == 0 && handler.Calls == 0, "No budget, no request");
        var result = Update(10);
        Assert(result is { Wanted: 2, Written: 2 } && handler.Calls == 5, $"One page per action, variants that agree: {result.Written}/{result.Wanted}, {handler.Calls} requests");
        Assert(Update(0).Written == 2, "The cache answers a second run");

        var data = Path.Combine(dir, "gamedata.json");
        File.WriteAllText(data, Newtonsoft.Json.JsonConvert.SerializeObject(db));
        wiki.Save(Path.Combine(dir, UsableItemWiki.DefaultFileName));
        var usables = GameDataCatalog.Load(data, null).Usables;
        var speed = usables.Find(5575, "Potion of Speed", "Item")!;
        var wind = usables.Find(10819, "Wind at your Back", "Item")!;
        var vigor = usables.Find(27205, "Potent Vigor Potion", "Item")!;
        Assert(speed is { HasKnownEffect: true, CooldownMs: 60000, CooldownNote: "from the AQW Wiki", Unknown.Count: 0 } && speed.Auras.Single() is { DurationMs: 15000 } &&
               Mods(speed.Auras[0].StatMods) == "haste+20" && speed.WikiNote!.Contains("/potion-of-speed (fetched ", StringComparison.Ordinal), "Speed: " + speed.WikiNote);
        Assert(wind.HasKnownEffect && wind.CooldownMs == 60000, "An item of the same action uses the page");
        Assert(vigor.HasKnownEffect && vigor.Auras.Single() is { Name: "Righteous", DurationMs: 15000 } && vigor.Unknown.Count > 0, "An item without a text reads the page's description");

        // The item's own numbers come before the wiki's.
        wiki.Items[wiki.Items.FindIndex(i => i.Name == "Potion of Speed")] = wiki.Find("Potion of Speed")! with { Notes = ["Applies Fast, increasing Haste by 99% for 15 seconds."] };
        Assert(Mods(new UsableItemCatalog(db, wiki).Find(5575, "Potion of Speed", "Item")!.Auras.Single().StatMods) == "haste+20", "Item text before wiki");
        Console.WriteLine("   OK: update through the fetcher, file read next to gamedata.json, item text first, wiki use noted");
    }
}
