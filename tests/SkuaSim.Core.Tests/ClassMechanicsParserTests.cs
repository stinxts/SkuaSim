using System.Text.Json;
using SkuaSim.Core.Data;

/// <summary>
/// Class mechanics parsers round 1 (Phase 1, stage A2): stat auras, passive stat lists, stacks, DoT/HoT, mana and stuns
/// read from the census sentences. Uses the real AQW Wiki pages saved in Fixtures\AqwWiki and real wiki sentences copied
/// verbatim from the classes-update cache of 2026-12-10 (content CC BY-SA 3.0, AQW Wiki contributors; the class each
/// sentence comes from is named next to it). No network, no Roslyn.
/// </summary>
internal static class ClassMechanicsParserTests
{
    private static readonly DateTime Fetched = new(2026, 12, 10, 1, 32, 56, DateTimeKind.Utc);

    public static void Run()
    {
        Console.WriteLine("38. Testing the class mechanics parsers round 1 (auras, passives, stacks, DoT/HoT, mana, stuns)...");
        TestFixturePages();
        TestRealSentences();
        Console.WriteLine("   Class mechanics parsers OK.");
    }

    private static void TestFixturePages()
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AqwWiki");
        WikiClassRecord Parse(string file, string? slug = null) =>
            AqwWikiClassPage.ParseClass(File.ReadAllText(Path.Combine(fixtures, file + ".html")), slug ?? file, Fetched);
        var catalog = new AqwClassCatalog { UpdatedUtc = Fetched };
        foreach (var f in new[] { "rogue", "chrono-shadowhunter", "royal-battlemage", "classic-legion-doomknight-ac", "dark-battlemage-non-legend",
                     "troll-spellsmith-0-ac", "troll-spellsmith-ac", "archpaladin", "blaze-binder" })
            catalog.Classes.Add(Parse(f));
        catalog.Classes.Add(Parse("rogue", "rogue-rare"));

        var specs = ClassMechanicsCensus.Build(catalog);
        ClassMechanicsParser.Apply(specs, catalog);
        var c = specs.Census;
        Check(c.ParsedBy == ClassMechanicsParser.Round && c.SentencesIn == c.SentencesOut && c.RejoinFailures.Count == 0,
            "parsing keeps every sentence (in = out) and records the round");

        // Rogue Footwork: "Increases your Haste and Dodge by 30% for 7 seconds."
        var rogue = specs.Specs.Single(s => s.Id == "rogue");
        var footwork = rogue.Skills.Single(s => s.Name == "Footwork");
        var fw = footwork.Sentences.Single(s => s.Field == "description");
        var aura = footwork.Effects.OfType<ApplyAura>().SingleOrDefault();
        var rogueRecord = catalog.Classes.First(r => r.Slug == "rogue");
        Check(fw.Status == SpecStatus.Mapped && aura != null && aura.Target == SpecTarget.Self && aura.Duration?.Value == 7 &&
              aura.StatMods.Select(m => (m.Stat, m.Amount.Value)).SequenceEqual([(SpecStat.Haste, (double?)30), (SpecStat.Dodge, 30)]) &&
              aura.SentenceIds.SequenceEqual([fw.Id]),
            $"Footwork: a 7 s self aura, Haste and Dodge +30 % (got {fw.Status}: {Json(footwork.Effects)})");
        var mod = aura!.StatMods[0].Amount;
        Check(mod.Source == SpecSource.Wiki && mod.Url == rogueRecord.Url && mod.Quote == fw.Text && mod.RetrievedUtc == Fetched &&
              mod.PageSha == rogueRecord.ContentSha256 && mod.Unit == "%",
            "every value keeps source, URL, the quoted sentence, date and page hash");

        // Troll Spellsmith: "Troll Spellsmiths gain mana from all hits landed in combat, and especially on crits."
        var troll = specs.Specs.Single(s => s.Id == "troll-spellsmith-ac");
        var mana = troll.Effects.OfType<ManaChange>().ToList();
        Check(mana.Count == 2 && mana[0] is { Per: "hit", Amount.Value: null, Amount.Tier: null } && mana[1] is { Per: "crit", Amount.Value: null, Amount.Tier: "more" } &&
              troll.Sentences.Single(s => s.Text.StartsWith("Troll Spellsmiths gain mana", StringComparison.Ordinal)).Status == SpecStatus.Mapped,
            $"class mana sentence: mana per hit (amount unknown, never 0) and more on crits (got {Json(troll.Effects)})");

        // Chrono ShadowHunter Fire!: "Applies Bang to the caster, stacks to 6."
        var csh = specs.Specs.Single(s => s.Id == "chrono-shadowhunter");
        var bang = csh.Skills.SelectMany(s => s.Effects).OfType<ApplyAura>().SingleOrDefault(a => a.Name == "Bang");
        Check(bang is { Target: SpecTarget.Self, MaxStacks.Value: 6 }, $"named aura with max stacks (got {Json(csh.Skills.SelectMany(s => s.Effects))})");

        // Invariants over the whole file.
        var all = specs.Specs.SelectMany(s => s.Sentences.Concat(s.Skills.SelectMany(k => k.Sentences))).ToList();
        var effects = specs.Specs.SelectMany(s => s.Effects.Concat(s.Skills.SelectMany(k => k.Effects))).SelectMany(Flatten).ToList();
        var cited = effects.SelectMany(e => e.SentenceIds).ToHashSet(StringComparer.Ordinal);
        var ids = all.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        Check(all.All(s => s.Status is SpecStatus.Mapped or SpecStatus.Partial or SpecStatus.Unparsed), "only mapped / partial / unparsed");
        Check(all.Where(s => s.Status != SpecStatus.Unparsed).All(s => cited.Contains(s.Id)) && cited.All(ids.Contains),
            "every read sentence is cited by an effect, and every citation names a real sentence");
        Check(all.Where(s => s.Status == SpecStatus.Partial).All(s => effects.OfType<Unmodelled>().Any(u => u.SentenceIds.Contains(s.Id))),
            "a partial sentence keeps its unread text in an unmodelled effect");
        Check(all.Count(s => s.Status == SpecStatus.Unparsed) > 0 && all.Count(s => s.Status == SpecStatus.Mapped) > 0, "some sentences read, the rest left unparsed");
        var magnitudes = effects.SelectMany(Magnitudes).ToList();
        Check(magnitudes.Count > 0 && magnitudes.All(m => m.Source == SpecSource.Wiki && m.Url != null && m.Quote != null && m.PageSha != null && m.RetrievedUtc == Fetched),
            "no magnitude without its citation");
        Check(c.EntriesByStatus.Values.Sum() == c.SentenceEntries && c.MappedByKind.Keys.All(k => k is ClassMechanicsParser.KindAura or ClassMechanicsParser.KindPassive or
              ClassMechanicsParser.KindStacks or ClassMechanicsParser.KindOverTime or ClassMechanicsParser.KindMana or ClassMechanicsParser.KindStun),
            "status counts add up; kinds are the round-1 kinds");

        // Deterministic and loadable.
        var json = specs.ToJson();
        var reversed = new AqwClassCatalog { UpdatedUtc = Fetched };
        reversed.Classes.AddRange(Enumerable.Reverse(catalog.Classes));
        var again = ClassMechanicsCensus.Build(reversed);
        ClassMechanicsParser.Apply(again, reversed);
        Check(again.ToJson() == json, "the same catalog in another order gives the identical parsed file");
        Check(JsonSerializer.Deserialize<ClassSpecsFile>(json, ClassSpecsFile.JsonOptions)!.ToJson() == json, "the parsed file round-trips");
        var md = ClassMechanicsCensus.CoverageMarkdown(specs);
        Check(md.Contains("## Parsed (A2 round 1)", StringComparison.Ordinal) && md.Contains("## Mana sentences per skill set", StringComparison.Ordinal) &&
              md.Contains("Troll Spellsmiths gain mana", StringComparison.Ordinal), "coverage lists kinds and the mana sentences per class");
    }

    /// <summary>Real wiki sentences (class named in each comment) in small records: the grammar, the blockers and the mana lists.</summary>
    private static void TestRealSentences()
    {
        var page = new WikiClassRecord
        {
            Name = "Test Set", BaseName = "Test Set", Slug = "test-set", Url = "http://aqwwiki.wikidot.com/test-set",
            FetchedUtc = Fetched, ContentSha256 = "sha", ParseStatus = WikiParseStatus.Complete,
            SpecialEffects = string.Join("\n",
                "Chronomancers gain mana when they:",                                       // Chronomancer
                "- Strike an enemy in combat (more effective on crits)",
                "- Are struck by an enemy in combat",
                "- The amount depends on damage relative to *their own* HP total."),       // Arcane Dark Caster
            Skills =
            [
                Skill(0, "Dark Pulse", "Fire out a blast of dark energy, with a 20% chance to make your target Flinch, stunning them for 1 second."), // Arcane Dark Caster
                Skill(1, "Strike of Awe", "Has a 25% chance to apply Awe’d, stunning the target for 2 seconds."),                                     // Antique Hunter
                Skill(2, "Flight", "Applies Vantage Point, increasing Hit Chance and Dodge by 15% for 6 seconds and stunning your oponent for 2 seconds."), // Abyssal Angel's Shadow
                Skill(3, "Crushing Sweep", "Also applies Crushed, reducing the target's outgoing damage by 15% and increasing incoming damage by 10%.\nLasts 10 seconds."), // Classic Defender
                Skill(4, "Rift Collapse", "If Temporal Rift is active, deal damage to your target based on the amount you've dealt in up to the past 10 seconds while it was active."), // Chronomancer
                Skill(5, "Arcane Focus", "Outgoing Magic Damage and Hit Chance increased by 20%.", "passive"),                                        // Arcane Dark Caster
                Skill(6, "Soul Steal", "Applies Dark Wound to the target, a DoT for 8 seconds."),                                                     // DoomKnight
                Skill(7, "Arcane Overwhelming", "You focus intently, completely enveloping yourself in arcane energy and fully restoring your mana.") // Arcane Dark Caster
            ]
        };
        var catalog = new AqwClassCatalog { UpdatedUtc = Fetched, Classes = [page] };
        var specs = ClassMechanicsCensus.Build(catalog);
        ClassMechanicsParser.Apply(specs, catalog);
        var spec = specs.Specs.Single();
        SkillSpec S(string name) => spec.Skills.Single(s => s.Name == name);
        string Status(SkillSpec s) => s.Sentences[0].Status;

        Check(Status(S("Dark Pulse")) == SpecStatus.Unparsed && S("Dark Pulse").Effects.Count == 0,
            $"a stun gated by unread text (a chance to Flinch) is not read as an unconditional stun (got {Json(S("Dark Pulse").Effects)})");
        Check(S("Strike of Awe").Effects.Single() is Conditional { When: ProcChance { Percent.Value: 25 } } cond &&
              cond.Then.Single() is ApplyAura { Name: "Awe’d", Target: SpecTarget.Target, Duration.Value: 2 } awe && awe.Flags.SequenceEqual(["stun"]),
            $"'Has a 25% chance to apply Awe’d, stunning…': a 25 % proc of a 2 s stun aura (got {Json(S("Strike of Awe").Effects)})");
        var flight = S("Flight").Effects;
        Check(Status(S("Flight")) == SpecStatus.Partial && !flight.OfType<ApplyAura>().Any(a => a.Name == "Vantage Point") &&
              flight.OfType<ApplyAura>().Single() is { Target: SpecTarget.Target, Duration.Value: 2 } st && st.Flags.Contains("stun") &&
              flight.OfType<Unmodelled>().Single().Text.Contains("Vantage Point", StringComparison.Ordinal),
            $"an aura whose target the sentence never states is not guessed; the stun on the opponent is its own effect (got {Json(flight)})");
        var crushed = S("Crushing Sweep");
        Check(crushed.Sentences.All(s => s.Status == SpecStatus.Mapped) &&
              crushed.Effects.Single() is ApplyAura { Name: "Crushed", Target: SpecTarget.Target, Duration.Value: 10 } cr &&
              cr.StatMods.Select(m => (m.Stat, m.Amount.Value)).SequenceEqual([(SpecStat.DamageOut, (double?)-15), (SpecStat.DamageIn, 10)]) &&
              cr.SentenceIds.Count == 2,
            $"'Lasts 10 seconds.' completes the aura of the sentence before and is cited (got {Json(crushed.Effects)})");
        Check(Status(S("Rift Collapse")) == SpecStatus.Unparsed && S("Rift Collapse").Effects.Count == 0, "conditions are round 2: left unparsed");
        Check(S("Arcane Focus").Effects.Single() is ApplyAura { Name: "Arcane Focus", Target: SpecTarget.Self, Duration: null } af &&
              af.Flags.SequenceEqual([ClassMechanicsParser.FlagPermanent]) &&
              af.StatMods.Select(m => m.Stat).SequenceEqual([SpecStat.MagicalDamageOut, SpecStat.Hit]),
            "passive stat list: a permanent self aura");
        Check(S("Soul Steal").Effects.Single() is OverTime { Kind: "dot", AuraName: "Dark Wound", Target: SpecTarget.Target, Duration.Value: 8, PerTick: null },
            "DoT: named, on the target, 8 s, per-tick damage unknown (rolls in the weapon range)");
        Check(Status(S("Arcane Overwhelming")) == SpecStatus.Partial &&
              S("Arcane Overwhelming").Effects.OfType<ManaChange>().Single() is { Per: "cast", Amount: { Value: 100, Unit: "%" } },
            "'fully restoring your mana' = 100 % of max mana on cast; the flavor text stays unmodelled");

        // The class mana list: header + items, the amount sentence scales every item of the list.
        var list = spec.Effects.OfType<ManaChange>().ToList();
        Check(list.Select(m => m.Per).SequenceEqual(["hit", "crit", "damaged"]) && list.All(m => m.Scaling == ClassMechanicsParser.ScalingDamageVsOwnHp && m.Amount?.Value == null) &&
              spec.Sentences.All(s => s.Status == SpecStatus.Mapped) &&
              list.All(m => m.SentenceIds.Contains(spec.Sentences[0].Id) && m.SentenceIds.Contains(spec.Sentences[3].Id)),
            $"mana list: per hit, more on crits, when struck; amount relative to own HP; every effect cites the header and the amount sentence (got {Json(spec.Effects)})");
        Check(specs.Census.MappedByKind.GetValueOrDefault(ClassMechanicsParser.KindMana) >= 4 && specs.Census.MappedByKind.GetValueOrDefault(ClassMechanicsParser.KindStun) >= 1 &&
              specs.Census.PartialByKind.GetValueOrDefault(ClassMechanicsParser.KindStun) >= 1, "coverage counts per kind");
    }

    private static WikiSkill Skill(int index, string name, string description, string kind = "active") =>
        new() { PageIndex = index, Name = name, Kind = kind, Description = description };

    private static IEnumerable<SpecEffect> Flatten(SpecEffect e) => e switch
    {
        Conditional c => c.Then.Concat(c.Else).SelectMany(Flatten).Prepend(e),
        _ => [e]
    };

    private static IEnumerable<Magnitude> Magnitudes(SpecEffect e)
    {
        IEnumerable<Magnitude?> list = e switch
        {
            ApplyAura a => a.StatMods.Select(m => (Magnitude?)m.Amount).Append(a.Duration).Append(a.MaxStacks),
            OverTime o => [o.PerTick, o.TickInterval, o.Duration, o.MaxStacks],
            ManaChange m => [m.Amount],
            DirectHeal h => [h.Percent],
            Conditional { When: ProcChance p } => [p.Percent],
            _ => []
        };
        return list.Where(m => m != null).Select(m => m!);
    }

    private static string Json(IEnumerable<SpecEffect> effects) => JsonSerializer.Serialize(effects.ToList(), ClassSpecsFile.JsonOptions);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed (class mechanics parsers): " + message);
    }
}
