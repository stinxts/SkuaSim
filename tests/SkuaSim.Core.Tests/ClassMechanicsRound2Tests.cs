using System.Text.Json;
using SkuaSim.Core.Data;

/// <summary>
/// Class mechanics parsers round 2 (Phase 1, stage A3): conditions, procs, stack consumption, removals, stances, summons,
/// the skill's own hit, HP costs and heals, read into <c>PendingEffects</c>, which the simulator does not read yet. Real wiki
/// sentences copied verbatim from the classes-update cache of 2026-12-10 (content CC BY-SA 3.0, AQW Wiki contributors;
/// the class each sentence comes from is named next to it). No network, no Roslyn.
/// </summary>
internal static class ClassMechanicsRound2Tests
{
    private static readonly DateTime Fetched = new(2026, 12, 10, 1, 32, 56, DateTimeKind.Utc);

    public static void Run()
    {
        Console.WriteLine("100. Testing the class mechanics parsers round 2 (conditions, procs, consume, stances, summons, own hit)...");
        TestReadSentences();
        TestUnreadSentences();
        TestHolders();
        TestAccountingAndIdentity();
        Console.WriteLine("   Class mechanics parsers round 2 OK.");
    }

    /// <summary>One real sentence per kind, each in a skill set of its own so nothing but its text explains the reading.</summary>
    private static void TestReadSentences()
    {
        Reads("Can't miss.", // DeathKnight
            e => e is [HitRule { CanMiss: false, Crit: null }]);
        Reads("Always crits and can't miss.", // Legion BladeMaster Assassin
            e => e is [HitRule { CanMiss: false, Crit: "always" }]);
        Reads("Deals 125% weapon damage.", // Debris Highlord
            e => e is [DirectDamage { Target: SpecTarget.Target, Percent: { Value: 125, Unit: "%" }, Basis: SpecBasis.WeaponDamage }]);
        Reads("Deals massive damage that always crits and never misses.", // HighSeas Commander: a tier word is not a number
            e => e is [DirectDamage { Percent: { Value: null, Tier: "massive" } }, HitRule { CanMiss: false, Crit: "always" }]);
        Reads("Deals unavoidable damage that can't crit and applies Enrage, increasing your outgoing damage by 50% and removing Frostval Gifts from yourself.", // Frostval Barbarian
            e => e is [DirectDamage, HitRule { CanMiss: false, Crit: "never" }, ApplyAura { Name: "Enrage", Target: SpecTarget.Self }, RemoveAura { AuraName: "Frostval Gifts", On: SpecTarget.Self }]);
        Reads("Deals 375% Weapon Damage to Undead enemies.", // ArchPaladin
            e => e is [Conditional { When: TargetRace { Race: "Undead" } } c] && c.Then is [DirectDamage { Percent.Value: 375 }]);
        Reads("Deals 100% weapon damage to Non-Undead targets.", // UndeadSlayer
            e => e is [Conditional { When: NotPredicate { Item: TargetRace { Race: "Undead" } } } c] && c.Then is [DirectDamage { Percent.Value: 100 }]);
        Reads("Costs 20% of your max HP.", // Blood Ancient
            e => e is [HpCost { Amount.Value: 20, Basis: SpecBasis.MaxHp }]);
        Reads("Deals damage and heals you for 300% weapon damage.", // Classic Exalted Soul Cleaver
            e => e is [DirectDamage { Percent: null }, DirectHeal { Target: SpecTarget.Self, Percent.Value: 300, Basis: SpecBasis.WeaponDamage }]);
        Reads("Heals 20 MP.", // Darkblood StormKing
            e => e is [ManaChange { Target: SpecTarget.Self, Per: "cast", Amount: { Value: 20, Unit: "mana" } }]);
        Reads("Summon is Battle Boar.", // Horc Evader
            e => e is [Summon { Name: "Battle Boar" }]);
        Reads("Also resets the cooldown of Technique.", // BladeMaster
            e => e is [CooldownChange { Mode: "reset", Skills: ["Technique"] }],
            "Applies Dark Wound to the target, a DoT for 8 seconds."); // the set needs a skill of that name: see Parse
        Reads("Resonance and Dissonance last for 10 seconds.", // StoneCrusher: completes both auras, applies neither
            e => e is [AuraDetail { AuraNames: ["Resonance", "Dissonance"], Duration.Value: 10 }],
            "Applies Resonance to the caster.", "Applies Dissonance to the target.");
        Reads("Applies Focus to your target for 4 seconds, forcing them to attack only you for the duration.", // ShadowFlame DragonLord
            e => e is [ApplyAura { Name: "Focus", Target: SpecTarget.Target, Duration.Value: 4, Flags: [ClassMechanicsParser.FlagTaunt] }]);
        Reads("Has a 25% chance to apply Magnitude, which increases all outgoing magic damage by 275% for 2 seconds.", // StoneCrusher
            e => e is [Conditional { When: ProcChance { Percent.Value: 25 } } c] && c.Then is [ApplyAura { Name: "Magnitude", Target: SpecTarget.Self }],
            "Has a 25% chance to apply Magnitude for 2 seconds, increasing your outgoing magical damage by 275%."); // the sentence of a sibling page that names the holder
        Reads("Has a chance to apply Insolent Fools to Caster for 4 seconds, increasing caster's Endurance by 30% and applying an HoT to the caster.", // Debris Highlord: chance unknown, never 0 or 100
            e => e is [Conditional { When: ProcChance { Percent.Value: null } } c] && c.Then is [ApplyAura { Target: SpecTarget.Self } a, OverTime { Kind: "hot", Target: SpecTarget.Self }] &&
                 a.StatMods is [{ Stat: SpecStat.Endurance }]);
        Reads("If you are in Defensive Stance, applies Castellan Doctrine, further increasing your END by 50%.", // Sentinel
            e => e is [Conditional { When: InStance { Name: "Defensive Stance" } } c] && c.Then is [ApplyAura { Name: "Castellan Doctrine", Target: SpecTarget.Self }]);
        Reads("Applies Stunned to the target when Dark Wound is not active, a stun for 3 seconds.", // Classic DoomKnight (Dark Wound: "to the target")
            e => e is [Conditional { When: NotPredicate { Item: HasAura { AuraName: "Dark Wound", On: SpecTarget.Target } } } c] &&
                 c.Then is [ApplyAura { Name: "Stunned", Target: SpecTarget.Target, Duration.Value: 3, Flags: ["stun"] }],
            "Applies Dark Wound to the target, a DoT for 8 seconds.");
    }

    /// <summary>A gate, a name or a subject the grammar cannot read leaves the whole sentence alone: nothing is half read as if it always happened.</summary>
    private static void TestUnreadSentences()
    {
        foreach (var text in new[]
                 {
                     // StoneCrusher: a gate with an unread outcome
                     "Magnitude in turn, also has a 25% chance to apply per ally affected by Echoing Earth or Land's Embrace.",
                     // Arcane Dark Caster: an event and a stacking cost
                     "Each time you form a Pact with your minion, your mana costs increase by 20% for 15 seconds, up to 5 times.",
                     // ArchMage: a stance shift described in prose
                     "Casting Sigil in Corporeal Ascension shifts you into Astral Ascension, granting you rapid mana regen, 60% DoT damage, 20% Dodge, 5% Haste, and a small rapid HoT based on your mana when you cast.",
                     // DeathKnight: DoT damage dealt or received? The text does not say.
                     "Also applies Frozen Core which increases all DoT damage and heals received by 5% for 16 seconds and stacks to 5.",
                     // Blood Ancient: gated by a state the class text does not name as an aura
                     "While empowered, all non lifesteal healing you receive is negated."
                 })
        {
            var (skill, _) = Parse(text);
            Check(skill.Sentences[0].Status == SpecStatus.Unparsed && skill.Sentences[0].Text == text && skill.PendingEffects.Count == 0 && skill.Effects.Count == 0,
                $"'{text}' stays unparsed, verbatim, with no effect (got {skill.Sentences[0].Status}: {Json(skill.PendingEffects)})");
        }
    }

    /// <summary>The holder of a condition's aura is only known when the sentence, or the same skill set, names it.</summary>
    private static void TestHolders()
    {
        const string text = "If Temporal Rift is active, deal damage to your target based on the amount you've dealt in up to the past 10 seconds while it was active."; // Chronomancer
        var (alone, _) = Parse(text);
        Check(alone.Sentences[0].Status == SpecStatus.Partial &&
              alone.PendingEffects.OfType<Conditional>().Single().When is HasAura { On: SpecTarget.Unstated } &&
              alone.PendingEffects.OfType<Unmodelled>().Any(u => u.Text == text),
            $"nobody says who holds Temporal Rift: partial, holder unstated, full text kept (got {Json(alone.PendingEffects)})");

        var (known, _) = Parse(text, "Applies Temporal Rift to the caster for 10 seconds.");
        Check(known.Sentences[0].Status == SpecStatus.Mapped &&
              known.PendingEffects is [Conditional { When: HasAura { AuraName: "Temporal Rift", On: SpecTarget.Self } } c] &&
              c.Then is [RecordedDamage { AuraName: "Temporal Rift", Records: "dealt", Window.Value: 10, ReleaseAs: "burst", Target: SpecTarget.Target }],
            $"another skill of the set applies it to the caster: resolved to self (got {Json(known.PendingEffects)})");

        var (split, _) = Parse(text, "Applies Temporal Rift to the caster for 10 seconds.", "Applies Temporal Rift to the target for 10 seconds.");
        Check(split.Sentences[0].Status == SpecStatus.Partial, $"two different holders in the set: not resolved (got {Json(split.PendingEffects)})");

        // Chrono Assassin: consumption feeds what it pays for.
        var (consume, _) = Parse("At 5 stacks of Deadlock, 4 are consumed to apply Reverse Time to caster for 10 seconds.", "Applies Deadlock to the caster, stacks to 5.");
        Check(consume.PendingEffects is [Conditional { When: HasAura { AuraName: "Deadlock", MinStacks: 5, On: SpecTarget.Self } } d] &&
              d.Then is [ConsumeStacks { AuraName: "Deadlock", Count.Value: 4 } spent] && spent.Then is [ApplyAura { Name: "Reverse Time", Target: SpecTarget.Self, Duration.Value: 10 }],
            $"at 5 stacks, 4 are consumed to apply an aura (got {Json(consume.PendingEffects)})");

        // Abyssal Angel, round 1: "caster's" is the caster, not the monster.
        var (veil, _) = Parse("Applies Clean Cut to caster, increasing caster's crit chance by 15% for 7 seconds.");
        Check(veil.Effects is [ApplyAura { Name: "Clean Cut", Target: SpecTarget.Self, Duration.Value: 7, StatMods: [{ Stat: SpecStat.Crit, Amount.Value: 15 }] }] && veil.PendingEffects.Count == 0,
            $"a buff on the caster's own stat stays on the caster (got {Json(veil.Effects)})");
    }

    private static void TestAccountingAndIdentity()
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AqwWiki");
        var catalog = new AqwClassCatalog { UpdatedUtc = Fetched };
        foreach (var f in new[] { "rogue", "chrono-shadowhunter", "royal-battlemage", "classic-legion-doomknight-ac", "dark-battlemage-non-legend",
                     "troll-spellsmith-0-ac", "troll-spellsmith-ac", "archpaladin", "blaze-binder" })
            catalog.Classes.Add(AqwWikiClassPage.ParseClass(File.ReadAllText(Path.Combine(fixtures, f + ".html")), f, Fetched));

        var specs = ClassMechanicsCensus.Build(catalog);
        var refused = false;
        try { ClassMechanicsParser.ApplyRound2(specs, catalog); } catch (InvalidOperationException) { refused = true; }
        Check(refused, "round 2 needs round 1 first");
        ClassMechanicsParser.Apply(specs, catalog);
        string Round1() => string.Join("\n", specs.Specs.Select(s => Json(s.Effects) + string.Join("\n", s.Skills.Select(k => Json(k.Effects)))));
        var (before, mappedBefore) = (Round1(), specs.Census.EntriesByStatus.GetValueOrDefault(SpecStatus.Mapped));
        var entries = specs.Census.SentenceEntries;
        ClassMechanicsParser.ApplyRound2(specs, catalog);

        var c = specs.Census;
        Check(Round1() == before, "round 2 does not touch the effects the simulator reads");
        Check(c.SentencesIn == c.SentencesOut && c.RejoinFailures.Count == 0 && c.SentenceEntries == entries && c.EntriesByStatus.Values.Sum() == entries,
            "every sentence is still accounted for");
        Check(c.EntriesByStatus.GetValueOrDefault(SpecStatus.Mapped) > mappedBefore, "round 2 reads sentences round 1 left");
        Check(c.Round2MappedByKind.Count > 0 && c.ParsedBy!.Contains(ClassMechanicsParser.Round2, StringComparison.Ordinal), "the census counts round 2 apart and names it");

        var all = specs.Specs.SelectMany(s => s.Sentences.Concat(s.Skills.SelectMany(k => k.Sentences))).ToDictionary(s => s.Id, StringComparer.Ordinal);
        var pending = specs.Specs.SelectMany(s => s.PendingEffects.Concat(s.Skills.SelectMany(k => k.PendingEffects))).SelectMany(ClassMechanicsParser.Flatten).ToList();
        var cited = specs.Specs.SelectMany(s => s.Effects.Concat(s.Skills.SelectMany(k => k.Effects))).SelectMany(ClassMechanicsParser.Flatten).Concat(pending)
            .SelectMany(e => e.SentenceIds).ToHashSet(StringComparer.Ordinal);
        Check(pending.Count > 0 && pending.All(e => e.SentenceIds.Count > 0 && e.SentenceIds.All(all.ContainsKey)), "every pending effect cites a real sentence");
        Check(all.Values.All(s => s.Status == SpecStatus.Unparsed != cited.Contains(s.Id)), "read sentences are cited, unparsed ones are not");

        var json = specs.ToJson();
        var reversed = new AqwClassCatalog { UpdatedUtc = Fetched };
        reversed.Classes.AddRange(Enumerable.Reverse(catalog.Classes));
        var again = ClassMechanicsCensus.Build(reversed);
        ClassMechanicsParser.Apply(again, reversed);
        ClassMechanicsParser.ApplyRound2(again, reversed);
        Check(again.ToJson() == json, "the same catalog in another order gives the identical file");
        Check(JsonSerializer.Deserialize<ClassSpecsFile>(json, ClassSpecsFile.JsonOptions)!.ToJson() == json, "the file round-trips");
    }

    private static void Reads(string text, Func<List<SpecEffect>, bool> expected, params string[] others)
    {
        var (skill, _) = Parse(text, others);
        Check(skill.Sentences.Count == 1 && skill.Sentences[0].Status == SpecStatus.Mapped && expected(skill.PendingEffects) &&
              skill.PendingEffects.SelectMany(ClassMechanicsParser.Flatten).All(e => e.SentenceIds.SequenceEqual([skill.Sentences[0].Id])),
            $"'{text}' (got {skill.Sentences[0].Status}: {Json(skill.PendingEffects)})");
    }

    private static (SkillSpec Skill, ClassSpecsFile File) Parse(string text, params string[] others)
    {
        var page = new WikiClassRecord
        {
            Name = "Test Set", BaseName = "Test Set", Slug = "test-set", Url = "http://aqwwiki.wikidot.com/test-set",
            FetchedUtc = Fetched, ContentSha256 = "sha", ParseStatus = WikiParseStatus.Complete,
            Skills = others.Prepend(text).Select((t, i) => new WikiSkill { PageIndex = i, Name = i == 1 ? "Technique" : "Skill " + i, Kind = "active", Description = t }).ToList()
        };
        var catalog = new AqwClassCatalog { UpdatedUtc = Fetched, Classes = [page] };
        var specs = ClassMechanicsCensus.Build(catalog);
        ClassMechanicsParser.Apply(specs, catalog);
        ClassMechanicsParser.ApplyRound2(specs, catalog);
        return (specs.Specs.Single().Skills.Single(s => s.Name == "Skill 0"), specs);
    }

    private static string Json(IEnumerable<SpecEffect> effects) => JsonSerializer.Serialize(effects.ToList(), ClassSpecsFile.JsonOptions);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed (class mechanics round 2): " + message);
    }
}
