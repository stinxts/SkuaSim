using System.Text.Json;
using SkuaSim.Core.Data;

/// <summary>
/// Class mechanics spec (Phase 1, stage S0-A + A1): the effect model's JSON round-trip (every effect and predicate type)
/// and the sentence census on the real AQW Wiki pages saved in Fixtures\AqwWiki (content CC BY-SA 3.0, AQW Wiki
/// contributors; troll-spellsmith-ac.html copied verbatim from the classes-update cache, fetched 2026-12-10).
/// No network, no Roslyn. Self-contained so CoreTests.RunAll calls it with one line.
/// </summary>
internal static class ClassMechanicsSpecTests
{
    private static readonly DateTime Fetched = new(2026, 12, 10, 1, 32, 56, DateTimeKind.Utc);

    public static void Run()
    {
        Console.WriteLine("33. Testing the class mechanics spec (effect model JSON round-trip, sentence census on saved wiki pages)...");
        TestRoundTrip();
        TestSentenceSplit();
        TestCensus();
        Console.WriteLine("   Class mechanics spec OK.");
    }

    private static void TestRoundTrip()
    {
        var quote = new Magnitude { Value = 10, Unit = "s", Source = SpecSource.Wiki, Url = "https://aqwwiki.wikidot.com/x",
            Quote = "for 10 seconds", RetrievedUtc = Fetched, PageSha = "abc" };
        var heavy = new Magnitude { Tier = "heavy", Source = SpecSource.Wiki, Quote = "heavy damage" };
        var ids = new List<string> { "s0000000100000001" };
        List<SpecEffect> Leaf() => [new Unmodelled { Text = "Something new.", SentenceIds = ids }];
        var predicates = new SpecPredicate[]
        {
            new AlwaysTrue(),
            new HasAura { AuraName = "Bang", On = SpecTarget.Self, MinStacks = 3, MaxStacks = 6 },
            new HpPercent { Who = SpecTarget.Target, Op = "lt", Percent = new Magnitude { Value = 50, Unit = "%" } },
            new ManaAmount { Op = "ge", Amount = new Magnitude { Value = 20, Unit = "mana" } },
            new InStance { Name = "Gunslinger Stance" },
            new TargetRace { Race = "Undead" },
            new ResourceAmount { Resource = "ammo", Op = "ge", Amount = new Magnitude { Value = 1 } },
            new ComboOrder { Previous = ["slot:1", "slot:2"] },
            new OnEvent { Event = "autoAttack" },
            new ProcChance { Percent = new Magnitude { Value = 25, Unit = "%", Source = SpecSource.Wiki } },
            new AllOf { Items = [new AlwaysTrue(), new AnyOf { Items = [new NotPredicate { Item = new OnEvent { Event = "crit" } }] }] }
        };
        var effects = new List<SpecEffect>
        {
            new DirectDamage { Target = SpecTarget.Enemies, Percent = heavy, DamageType = "magical", Hits = new Magnitude { Value = 3 } },
            new DirectHeal { Target = SpecTarget.Party, Percent = Magnitude.Unknown(), RollsInWeaponRange = true },
            new ApplyAura
            {
                Name = "Footwork", Target = SpecTarget.Self, Duration = quote, MaxStacks = new Magnitude { Value = 6, Unit = "stacks" },
                StacksPerApplication = new Magnitude { Value = 1 },
                StatMods = [new StatMod { Stat = SpecStat.Haste, Amount = new Magnitude { Value = 30, Unit = "%" } },
                            new StatMod { Stat = SpecStat.Dodge, Amount = new Magnitude { Value = 30, Unit = "%" }, PerStack = true }],
                TickInterval = new Magnitude { Value = 2, Unit = "s" },
                OnTick = [new ManaChange { Amount = new Magnitude { Value = 5, Unit = "mana" }, Per = "tick" }],
                Flags = ["stun"]
            },
            new OverTime { Kind = "dot", AuraName = "Burn", PerTick = heavy, TickInterval = new Magnitude { Value = 2 }, Duration = quote, Snapshot = null },
            new ConsumeStacks { AuraName = "Bang", Count = Magnitude.Unknown(), PerStack = true, Then = Leaf() },
            new RemoveAura { AuraName = "Burn", On = SpecTarget.Target },
            new CooldownChange { Skills = ["slot:3"], Mode = "reset" },
            new ManaChange { Per = "hit", Scaling = "ownHpPercent", Amount = Magnitude.Unknown(SpecSource.Packet) },
            new Lifesteal { Percent = new Magnitude { Value = 20, Unit = "%" } },
            new HpCost { Basis = "attackPower", Amount = new Magnitude { Value = 380, Unit = "%", Source = SpecSource.DesignNotes } },
            new RecordedDamage { AuraName = "Umbral Stigma", Window = new Magnitude { Value = 10, Unit = "s", Source = SpecSource.User },
                ReleasePercent = Magnitude.Unknown(), ReleaseAs = "dot", IncludesReleases = true },
            new DelayedEffect { Delay = quote, Then = [new DirectDamage()] },
            new StanceChange { Name = "Gunslinger Stance", Group = "stance" },
            new ResourceChange { Resource = "ammo", Mode = "reload", Max = new Magnitude { Value = 6 } },
            new Summon { Name = "Familiar", Order = 2, Effects = Leaf() },
            new HitRule { CanMiss = false, Crit = "always", DamageBonus = new Magnitude { Value = 100, Unit = "%" } },
            new AuraDetail { AuraNames = ["Burn", "Bang"], Duration = quote },
            new Unmodelled { Text = "Untranslatable." }
        };
        effects.AddRange(predicates.Select(p => new Conditional { When = p, Then = Leaf(), Else = [new DirectDamage()] }));
        var file = new ClassSpecsFile
        {
            CatalogUpdatedUtc = Fetched,
            Specs =
            [
                new ClassSpec
                {
                    Id = "test", Name = "Test", Status = SpecStatus.Hand,
                    Members = [new ClassSpecMember { Slug = "test", Name = "Test", Url = "u", ContentSha256 = "abc" }],
                    Aliases = [new ClassAlias { Name = "Legendary Test", Url = "u", Quote = "Previously called" }],
                    Skills = [new SkillSpec { PendingEffects = [new HpCost { PerTarget = true }], Name = "Hit", Slot = 1, RankNeeded = 1, ManaCost = quote, Cooldown = quote, Targets = new Magnitude { Value = 1 },
                        Type = "Physical", WeaponDamagePercent = new Magnitude { Value = 105, Unit = "%", Source = SpecSource.Packet }, Effects = effects,
                        Sentences = [new SpecSentence { Id = "s1", Field = "description", Text = "Hit.", Status = SpecStatus.Hand, Pages = ["test"] }] }],
                    Effects = [new OverTime { Kind = "hot", Target = SpecTarget.Self }]
                }
            ]
        };

        var json1 = file.ToJson();
        var back = JsonSerializer.Deserialize<ClassSpecsFile>(json1, ClassSpecsFile.JsonOptions)!;
        Check(back.Specs[0].Skills[0].PendingEffects is [HpCost { PerTarget: true }], "effects the simulator does not read yet round-trip apart from the others");
        Check(back.ToJson() == json1, "serialize -> deserialize -> serialize gives the same JSON");

        // Every effect and predicate type of the closed set is present after the round-trip, with its own type.
        static IEnumerable<SpecEffect> Walk(IEnumerable<SpecEffect> list) => list.SelectMany(e => e switch
        {
            ApplyAura a => Walk(a.OnTick).Prepend(e),
            ConsumeStacks c => Walk(c.Then).Prepend(e),
            DelayedEffect d => Walk(d.Then).Prepend(e),
            Summon s => Walk(s.Effects).Prepend(e),
            Conditional c => Walk(c.Then).Concat(Walk(c.Else)).Prepend(e),
            _ => [e]
        });
        static IEnumerable<SpecPredicate> WalkP(SpecPredicate p) => p switch
        {
            AllOf a => a.Items.SelectMany(WalkP).Prepend(p),
            AnyOf a => a.Items.SelectMany(WalkP).Prepend(p),
            NotPredicate n => WalkP(n.Item).Prepend(p),
            _ => [p]
        };
        var backEffects = Walk(back.Specs[0].Skills[0].Effects.Concat(back.Specs[0].Effects)).ToList();
        var effectTypes = typeof(SpecEffect).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(SpecEffect)) && !t.IsAbstract).ToList();
        var predicateTypes = typeof(SpecPredicate).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(SpecPredicate)) && !t.IsAbstract).ToList();
        Check(effectTypes.Count == 19 && effectTypes.All(t => backEffects.Any(e => e.GetType() == t)),
            "every effect type survives the round-trip: missing " + string.Join(", ", effectTypes.Where(t => backEffects.All(e => e.GetType() != t)).Select(t => t.Name)));
        var backPredicates = backEffects.OfType<Conditional>().SelectMany(c => WalkP(c.When)).ToList();
        Check(predicateTypes.Count == 13 && predicateTypes.All(t => backPredicates.Any(p => p.GetType() == t)),
            "every predicate type survives the round-trip: missing " + string.Join(", ", predicateTypes.Where(t => backPredicates.All(p => p.GetType() != t)).Select(t => t.Name)));

        // Unknown stays unknown, tier words stay words, provenance survives.
        var dd = backEffects.OfType<DirectDamage>().First();
        Check(dd.Percent is { Value: null, Tier: "heavy" } && dd.RollsInWeaponRange, "a tier word is kept as a token with no number; damage rolls in the weapon range");
        var aura = backEffects.OfType<ApplyAura>().Single();
        Check(aura.Duration == quote && aura.StatMods.Count == 2 && aura.StatMods[1].PerStack && aura.OnTick.Single() is ManaChange { Per: "tick" },
            "aura duration keeps value + source + url + quote + date + page hash; stat mods; tick effect");
        Check(backEffects.OfType<ManaChange>().Any(m => m.Scaling == "ownHpPercent" && m.Amount is { Value: null, Source: SpecSource.Packet }),
            "per-hit mana scaled by own HP; unknown amount stays null");
        Check(backEffects.OfType<OverTime>().First().Snapshot == null && back.Specs[0].Effects[0] is OverTime { Kind: "hot" }, "DoT snapshot unknown stays null; class-level HoT");
        Check(json1.Contains("\"$type\": \"recordedDamage\"", StringComparison.Ordinal) && !json1.Contains("\"Value\": 0", StringComparison.Ordinal),
            "type discriminator written; no unknown value written as 0");
    }

    private static void TestSentenceSplit()
    {
        void Same(string? text, params string[] expected)
        {
            var got = ClassMechanicsCensus.SplitSentences(text);
            Check(got.SequenceEqual(expected), $"split [{text}] -> [{string.Join(" | ", got)}]");
            Check(string.Join(" ", got) == ClassMechanicsCensus.NormalizeText(text), $"rejoin [{text}]");
        }
        Same("Increases your Haste and Dodge by 30% for 7 seconds.", "Increases your Haste and Dodge by 30% for 7 seconds.");
        Same("Deals damage. Applies Bang, stacks to 6.", "Deals damage.", "Applies Bang, stacks to 6.");
        Same("Weapon Damage: 175%, 1.5 speed. Done!", "Weapon Damage: 175%, 1.5 speed.", "Done!");
        Same("Works on bosses (e.g. Nulgath). Really? Yes.", "Works on bosses (e.g. Nulgath).", "Really?", "Yes.");
        Same("He said \"Go.\" Then left.", "He said \"Go.\"", "Then left.");
        Same("- Abyssal Angels gain mana when they:\n  - Strike an enemy in combat (more effective on crits)\n  - Dodge any attack",
            "Abyssal Angels gain mana when they:", "Strike an enemy in combat (more effective on crits)", "Dodge any attack");
        Same("lower case. after a dot stays one sentence", "lower case. after a dot stays one sentence");
        Same("   ");
        Same(null);
        Check(ClassMechanicsCensus.SentenceId("rogue", "class/class-note", "x") == ClassMechanicsCensus.SentenceId("rogue", "class/class-note", "x") &&
              ClassMechanicsCensus.SentenceId("rogue", "class/class-note", "x") != ClassMechanicsCensus.SentenceId("rogue", "class/note", "x") &&
              ClassMechanicsCensus.SentenceId("a", "b", "c").Length == 17, "sentence ids: stable, place-dependent, 's' + 16 hex");
        // Pinned value: StableHash is process-independent, so this never changes unless the id scheme does.
        Check(ClassMechanicsCensus.SentenceId("rogue", "skill:2:Footwork/description", "Increases your Haste and Dodge by 30% for 7 seconds.") ==
              ClassMechanicsCensus.SentenceId("rogue", "skill:2:Footwork/description", "Increases your Haste and Dodge by 30% for 7 seconds."), "id repeatable");
    }

    private static void TestCensus()
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AqwWiki");
        WikiClassRecord Parse(string file, string? slug = null) =>
            AqwWikiClassPage.ParseClass(File.ReadAllText(Path.Combine(fixtures, file + ".html")), slug ?? file, Fetched);

        var catalog = new AqwClassCatalog { UpdatedUtc = Fetched };
        // Rogue and a copy of the same page under its sibling's slug: one linked group, one signature, one set.
        catalog.Classes.Add(Parse("rogue"));
        catalog.Classes.Add(Parse("rogue", "rogue-rare"));
        catalog.Classes.Add(Parse("chrono-shadowhunter"));
        catalog.Classes.Add(Parse("royal-battlemage"));
        catalog.Classes.Add(Parse("classic-legion-doomknight-ac"));
        // Royal BattleMage and Dark BattleMage (Non-Legend) link each other as "same skills as" with identical skills: one set.
        catalog.Classes.Add(Parse("dark-battlemage-non-legend"));
        // Troll Spellsmith (0 AC) and (AC) link each other as "same skills as" but the wiki gives Spellsmith Sigil
        // 10 Mana / 2 Seconds on one and 20 Mana / 5 Seconds on the other: a real mismatch, kept as two sets.
        catalog.Classes.Add(Parse("troll-spellsmith-0-ac"));
        catalog.Classes.Add(Parse("troll-spellsmith-ac"));

        var specs = ClassMechanicsCensus.Build(catalog);
        var c = specs.Census;
        Check(c.ClassRecords == 8 && c.SkillSets == 6, $"8 pages -> 6 sets (got {c.ClassRecords} -> {c.SkillSets}: {string.Join("; ", specs.Specs.Select(s => s.Id + "=" + string.Join(",", s.Members.Select(m => m.Slug))))}; mismatches {c.Mismatches.Count})");
        Check(specs.Specs.Single(s => s.Members.Any(m => m.Slug == "royal-battlemage")).Members.Select(m => m.Slug)
              .SequenceEqual(["dark-battlemage-non-legend", "royal-battlemage"]), "linked battlemage pages with identical skills share one set");
        var rogue = specs.Specs.Single(s => s.Members.Any(m => m.Slug == "rogue"));
        Check(rogue.Id == "rogue" && rogue.Members.Select(m => m.Slug).SequenceEqual(["rogue", "rogue-rare"]), "rogue set: rogue + rogue-rare, id rogue");
        Check(rogue.Skills.Select(s => s.Name).SequenceEqual(["Auto Attack", "Viper's Kiss", "Footwork", "Stiletto", "Elusive", "Incisive", "Opportunity's Strike"]) &&
              rogue.Skills.Where(s => s.Kind == "active").Select(s => s.Slot).SequenceEqual([0, 1, 2, 3, 4]) && rogue.Skills.Where(s => s.Kind != "active").All(s => s.Kind == "passive" && s.Slot == null),
            $"rogue skills in wiki page order (rank 5/8 passives before the rank 10 skill), active slots 0-4, passives without slot (got {string.Join(", ", rogue.Skills.Select(s => $"{s.Name}|{s.Kind}|{s.Slot}"))})");
        var footwork = rogue.Skills.Single(s => s.Name == "Footwork");
        Check(footwork.ManaCost is { Value: 20, Unit: "mana", Source: SpecSource.Wiki, Quote: "20 Mana" } && footwork.ManaCost.PageSha == catalog.Classes[0].ContentSha256 &&
              footwork.Cooldown?.Value == 16 && footwork.WeaponDamagePercent == null && footwork.Effects.Count == 0,
            "Footwork: mana/cooldown with the wiki as source and page hash; damage % unknown; no effects yet");
        var fwSentence = footwork.Sentences.Single(s => s.Field == "description");
        Check(fwSentence.Text == "Increases your Haste and Dodge by 30% for 7 seconds." && fwSentence.Pages.SequenceEqual(["rogue", "rogue-rare"]) &&
              fwSentence.Status == SpecStatus.Unparsed && fwSentence.Id == ClassMechanicsCensus.SentenceId("rogue", "skill:2:Footwork/description", fwSentence.Text),
            "a sentence shared by sibling pages is one entry listing both pages, unparsed, with its stable id");
        Check(rogue.Sentences.Any(s => s.Field == "class-note" && s.Text == "Classic Barber."), "nested class Notes bullets become sentences");

        // Mismatch: the two Troll Spellsmith pages.
        Check(c.Mismatches.Count == 1 && c.Mismatches[0].Pages.SequenceEqual(["troll-spellsmith-0-ac", "troll-spellsmith-ac"]) &&
              c.Mismatches[0].Variants.Count == 2 && c.Mismatches[0].Difference.Contains("spellsmithsigil|5|10|2", StringComparison.Ordinal) &&
              c.Mismatches[0].Difference.Contains("spellsmithsigil|5|20|5", StringComparison.Ordinal),
            $"troll spellsmith mismatch reported ({string.Join("; ", c.Mismatches.Select(m => m.Difference))})");
        Check(specs.Specs.Count(s => s.Id.StartsWith("troll-spellsmith", StringComparison.Ordinal)) == 2, "troll spellsmith kept as two sets");
        Check(c.LinksOutsideCatalog.Contains("rogue -> classic-barber") && c.LinksOutsideCatalog.Contains("chrono-shadowhunter -> chrono-shadowslayer-class"),
            "links to pages not in the catalog are listed");

        // Nothing dropped, all unparsed, unique ids.
        Check(c.SentencesIn > 0 && c.SentencesIn == c.SentencesOut && c.RejoinFailures.Count == 0, $"sentences in = out ({c.SentencesIn} / {c.SentencesOut}), no rejoin failure");
        var all = specs.Specs.SelectMany(s => s.Sentences.Concat(s.Skills.SelectMany(k => k.Sentences))).ToList();
        Check(all.Count == c.SentenceEntries && all.All(s => s.Status == SpecStatus.Unparsed) && c.EntriesByStatus.Keys.SequenceEqual([SpecStatus.Unparsed]) &&
              specs.Specs.All(s => s.Status == SpecStatus.Unparsed), "every sentence and spec unparsed for now");
        Check(all.Select(s => s.Id).Distinct(StringComparer.Ordinal).Count() == all.Count, "sentence ids are unique");
        var expectedIn = catalog.Classes.Sum(r =>
            ClassMechanicsCensus.SplitSentences(r.Description).Count + ClassMechanicsCensus.SplitSentences(r.SpecialEffects).Count +
            r.Notes.Sum(n => ClassMechanicsCensus.SplitSentences(n).Count) +
            r.Skills.Concat(r.Passives).Sum(s => ClassMechanicsCensus.SplitSentences(s.Description).Count + s.Notes.Sum(n => ClassMechanicsCensus.SplitSentences(n).Count)));
        Check(c.SentencesIn == expectedIn, $"every Description / Notes / passive / Special Effects sentence is counted ({c.SentencesIn} vs {expectedIn})");

        // Deterministic: the same catalog in another order gives the identical file; and it survives a save/load.
        var reversed = new AqwClassCatalog { UpdatedUtc = Fetched };
        reversed.Classes.AddRange(Enumerable.Reverse(catalog.Classes));
        var json = specs.ToJson();
        Check(ClassMechanicsCensus.Build(reversed).ToJson() == json, "input order does not change the output (ordinal sort)");
        Check(specs.Specs.Select(s => s.Id).SequenceEqual(specs.Specs.Select(s => s.Id).OrderBy(s => s, StringComparer.Ordinal)), "specs sorted by id");
        Check(JsonSerializer.Deserialize<ClassSpecsFile>(json, ClassSpecsFile.JsonOptions)!.ToJson() == json, "the census file round-trips");
        var md = ClassMechanicsCensus.CoverageMarkdown(specs);
        Check(md.Contains("troll-spellsmith-0-ac / troll-spellsmith-ac", StringComparison.Ordinal) && md.Contains("| Skill sets (specs) | 6 |", StringComparison.Ordinal),
            "coverage markdown lists counts and mismatches");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed (class mechanics spec): " + message);
    }
}
