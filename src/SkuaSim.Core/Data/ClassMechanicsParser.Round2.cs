using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

/// <summary>
/// Stage A3 (parsers round 2): reads what round 1 left unparsed. Conditions ("If X is active, …"), stack consumption and
/// removal, procs and triggers, summons, stances, lifesteal, HP costs, the skill's own hit (stated damage, "cannot miss",
/// "always crits") and sentences that complete an aura named elsewhere ("Dragonburn lasts 8 seconds.").
///
/// Rules, on top of round 1's:
/// - The readings go to <c>PendingEffects</c>, which the simulator does not read; round 1's <c>Effects</c> never change.
/// - A gate is read together with everything it gates, or the sentence stays unparsed: no effect ever loses its condition.
/// - A target or aura holder the sentence does not name is <see cref="SpecTarget.Unstated"/>. Another sentence of the same
///   skill set may name it (always the same one); otherwise the sentence is <c>partial</c>, with its text kept.
/// - Aura names are Title Case words; a name that opens a sentence counts only when the set names that aura elsewhere.
/// </summary>
public static partial class ClassMechanicsParser
{
    public const string Round2 = "A3 round 2";

    public const string KindCondition = "condition", KindConsume = "consume", KindRemove = "remove", KindProc = "proc",
        KindTrigger = "trigger", KindSummon = "summon", KindStance = "stance", KindLifesteal = "lifesteal", KindHeal = "heal",
        KindHpCost = "hpCost", KindDamage = "damage", KindHitRule = "hitRule", KindAuraDetail = "auraDetail", KindCooldown = "cooldown", KindFlag = "flag", KindRecorded = "recordedDamage";

    /// <summary>Aura flags round 2 adds.</summary>
    public const string FlagNoHealing = "noHealingExceptLifesteal", FlagTaunt = "taunt", FlagNextHitZero = "nextHitZero";

    /// <summary>The kinds only round 2 produces.</summary>
    public static readonly IReadOnlyList<string> Round2Kinds =
    [
        KindAuraDetail, KindCondition, KindConsume, KindCooldown, KindDamage, KindFlag, KindHeal, KindHitRule, KindHpCost, KindLifesteal,
        KindProc, KindRecorded, KindRemove, KindStance, KindSummon, KindTrigger
    ];

    /// <summary>Runs round 2 over a file <see cref="Apply"/> has read.</summary>
    public static void ApplyRound2(ClassSpecsFile file, AqwClassCatalog catalog)
    {
        if (file.Census.ParsedBy != Round)
            throw new InvalidOperationException("Round 2 reads what round 1 left: run Apply first.");
        var records = new Dictionary<string, WikiClassRecord>(StringComparer.Ordinal);
        foreach (var r in catalog.Classes)
            records.TryAdd(r.Slug, r);

        var kinds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var spec in file.Specs)
        {
            var members = spec.Members.Select(m => records.GetValueOrDefault(m.Slug)).Where(r => r != null).Select(r => r!).ToList();
            if (members.Count == 0)
                continue;
            var names = AuraNamesIn(spec);
            var classPlace = new PlaceParser(spec, null, spec.Sentences, records, kinds);
            foreach (var r in members)
            {
                classPlace.TextRound2(r, "class-description", r.Description, names);
                classPlace.TextRound2(r, "special-effects", r.SpecialEffects, names);
                foreach (var n in r.Notes)
                    classPlace.TextRound2(r, "class-note", n, names);
            }
            for (var i = 0; i < spec.Skills.Count; i++)
            {
                var place = new PlaceParser(spec, spec.Skills[i], spec.Skills[i].Sentences, records, kinds);
                foreach (var r in members)
                {
                    var skills = ClassMechanicsCensus.OrderedSkills(r);
                    if (i >= skills.Count)
                        continue;
                    place.TextRound2(r, "description", skills[i].Description, names);
                    foreach (var n in skills[i].Notes)
                        place.TextRound2(r, "note", n, names);
                }
            }
            ResolveHolders(spec);
            spec.Status = ClassMechanicsCensus.SpecStatusOf(spec);
        }

        var c = file.Census;
        c.ParsedBy = Round + " + " + Round2;
        c.EntriesByStatus.Clear();
        foreach (var s in file.Specs.SelectMany(s => s.Sentences.Concat(s.Skills.SelectMany(k => k.Sentences))))
        {
            c.EntriesByStatus[s.Status] = c.EntriesByStatus.GetValueOrDefault(s.Status) + 1;
            if (!kinds.TryGetValue(s.Id, out var ks))
                continue;
            var byKind = s.Status == SpecStatus.Mapped ? c.Round2MappedByKind : c.Round2PartialByKind;
            foreach (var k in ks)
                byKind[k] = byKind.GetValueOrDefault(k) + 1;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Aura names
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>A Title Case name with small joining words inside ("Touch of Death", "Spirit's Call", "Reverse Time!"); never "and".</summary>
    private const string NameWord = @"(?-i:\+?[A-Z][\w'’\-]*)";
    private const string Name = "(?:" + NameWord + @"(?:\s+(?:(?-i:of|the|in|to|at|for)\s+)*" + NameWord + ")*!?)";

    private static readonly Regex WholeName = new("^" + Name + "$", Rx);

    /// <summary>Capitalised words that are never an aura on their own (or as the first word of one read from text).</summary>
    private static readonly HashSet<string> NotNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "all", "also", "both", "each", "every", "this", "that", "these", "those", "it", "its", "if", "when", "while", "the",
        "your", "you", "their", "they", "effect", "effects", "aura", "auras", "damage", "skill", "skills", "deals", "heal", "heals",
        "healing", "dot", "hot", "dots", "hots", "hp", "mp", "mana", "stack", "stacks", "attack", "attacks", "increases", "reduces",
        "duration", "undead", "dragonkin", "weapon", "auto", "using", "now", "has", "will", "can", "cannot", "summon", "pet", "aoe",
        "spell", "physical", "magical", "magic", "true", "max", "end", "def", "enemy", "enemies", "target", "targets", "damage over time",
        "heal over time", "one", "two", "three", "first", "second", "third", "applies", "gain", "gains", "does", "lasts", "costs"
    };

    private static bool IsName(string name)
    {
        name = name.Trim();
        return WholeName.IsMatch(name) && !NotNames.Contains(name) && !NotNames.Contains(name.Split(' ')[0]) && !StatByPhrase.ContainsKey(name);
    }

    private static readonly Regex NameMention = new(
        @"(?:\b(?:appl(?:y|ies|ying)|inflict(?:s|ing)?|gain(?:s|ing)?|grant(?:s|ing)?(?:\s+you)?|under\s+the\s+effects?\s+of|stacks?\s+of|consum(?:e|es|ing)|" +
        @"remov(?:e|es|ing)|becomes?|afflicted\s+(?:with|by))\s+(?:(?:either|one|an?|the|all|any|\d+)\s+)*(?:stacks?\s+of\s+)?)(?<a>" + Name + @")(?:(?:\s+and\s+|\s+or\s+)(?<b>" + Name + "))?", Rx);

    /// <summary>Every aura name the set's own sentences or round 1 effects use (key: no case, no "!").</summary>
    private static HashSet<string> AuraNamesIn(ClassSpec spec)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in spec.Sentences.Concat(spec.Skills.SelectMany(k => k.Sentences)))
            Harvest(s.Text, names);
        foreach (var e in spec.Effects.Concat(spec.Skills.SelectMany(k => k.Effects)).SelectMany(Flatten))
            if (NameOf(e) is { Length: > 0 } n)
                names.Add(NameKey(n));
        return names;
    }

    private static void Harvest(string text, HashSet<string> names)
    {
        foreach (Match m in NameMention.Matches(text))
            foreach (var g in new[] { m.Groups["a"], m.Groups["b"] })
                if (g.Success && IsName(g.Value))
                    names.Add(NameKey(g.Value));
    }

    private static readonly Regex MidName = new(@"(?<=\w,?\s)" + Name, RegexOptions.CultureInvariant);

    /// <summary>Replaces the aura and skill names inside a sentence (for reports that group wordings).</summary>
    internal static string ReplaceNames(string text, string with) => MidName.Replace(text, m => IsName(m.Value) && m.Value.Length > 1 ? with : m.Value);

    private static string NameKey(string name) => name.Trim().TrimEnd('!').Replace('’', '\'').ToLowerInvariant();

    private static string? NameOf(SpecEffect e) => e switch { ApplyAura a => a.Name, OverTime o => o.AuraName, _ => null };

    /// <summary>The effect and every effect inside it.</summary>
    public static IEnumerable<SpecEffect> Flatten(SpecEffect e) => e switch
    {
        Conditional c => c.Then.Concat(c.Else).SelectMany(Flatten).Prepend(e),
        ConsumeStacks c => c.Then.SelectMany(Flatten).Prepend(e),
        DelayedEffect d => d.Then.SelectMany(Flatten).Prepend(e),
        ApplyAura a => a.OnTick.SelectMany(Flatten).Prepend(e),
        Summon s => s.Effects.SelectMany(Flatten).Prepend(e),
        _ => [e]
    };

    // ------------------------------------------------------------------------------------------------------------
    // Holders the sentence does not name
    // ------------------------------------------------------------------------------------------------------------

    private static bool IsEnemy(string target) => target is SpecTarget.Target or SpecTarget.Enemies;

    /// <summary>
    /// An aura the set applies to one stated kind of holder is on that holder everywhere in the set. A sentence with a
    /// holder still unknown becomes partial and keeps its text.
    /// </summary>
    private static void ResolveHolders(ClassSpec spec)
    {
        var holders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var e in spec.Effects.Concat(spec.PendingEffects)
                     .Concat(spec.Skills.SelectMany(k => k.Effects.Concat(k.PendingEffects))).SelectMany(Flatten))
        {
            var target = e switch { ApplyAura a => a.Target, OverTime o => o.Target, _ => null };
            if (target is null or SpecTarget.Unstated || NameOf(e) is not { Length: > 0 } name)
                continue;
            if (!holders.TryGetValue(NameKey(name), out var set))
                holders[NameKey(name)] = set = new HashSet<string>(StringComparer.Ordinal);
            set.Add(target);
        }

        string Applied(string target, string? name) =>
            target == SpecTarget.Unstated && name != null && holders.TryGetValue(NameKey(name), out var set) && set.Count == 1 ? set.Single() : target;
        // "X is active": any enemy target means the current target, any friendly one that includes the caster means the caster.
        string Held(string on, string name) =>
            on != SpecTarget.Unstated || !holders.TryGetValue(NameKey(name), out var set) ? on
            : set.All(IsEnemy) ? SpecTarget.Target
            : set.All(t => t is SpecTarget.Self or SpecTarget.Party) ? SpecTarget.Self
            : on;
        SpecPredicate When(SpecPredicate p) => p switch
        {
            HasAura h => h with { On = Held(h.On, h.AuraName) },
            NotPredicate n => new NotPredicate { Item = When(n.Item) },
            AnyOf a => new AnyOf { Items = a.Items.Select(When).ToList() },
            AllOf a => new AllOf { Items = a.Items.Select(When).ToList() },
            _ => p
        };
        SpecEffect Fix(SpecEffect e) => e switch
        {
            ApplyAura a => a with { Target = Applied(a.Target, a.Name) },
            OverTime o => o with { Target = Applied(o.Target, o.AuraName) },
            ConsumeStacks c => c with { On = Held(c.On, c.AuraName), Then = c.Then.Select(Fix).ToList() },
            RemoveAura r => r with { On = Held(r.On, r.AuraName) },
            Conditional c => c with { When = When(c.When), Then = c.Then.Select(Fix).ToList(), Else = c.Else.Select(Fix).ToList() },
            _ => e
        };
        bool WhenUnknown(SpecPredicate p) => p switch
        {
            HasAura h => h.On == SpecTarget.Unstated,
            NotPredicate n => WhenUnknown(n.Item),
            AnyOf a => a.Items.Any(WhenUnknown),
            AllOf a => a.Items.Any(WhenUnknown),
            _ => false
        };
        bool Unknown(SpecEffect e) => e switch
        {
            ApplyAura a => a.Target == SpecTarget.Unstated,
            OverTime o => o.Target == SpecTarget.Unstated,
            ConsumeStacks c => c.On == SpecTarget.Unstated,
            RemoveAura r => r.On == SpecTarget.Unstated,
            DirectHeal h => h.Target == SpecTarget.Unstated,
            Conditional c => WhenUnknown(c.When),
            _ => false
        };

        void Place(List<SpecEffect> list, List<SpecSentence> sentences)
        {
            for (var i = 0; i < list.Count; i++)
                list[i] = Fix(list[i]);
            var byId = sentences.ToDictionary(s => s.Id, StringComparer.Ordinal);
            foreach (var id in list.Where(e => Flatten(e).Any(Unknown)).SelectMany(e => e.SentenceIds).Distinct(StringComparer.Ordinal).ToList())
                if (byId.TryGetValue(id, out var s) && s.Status == SpecStatus.Mapped)
                {
                    s.Status = SpecStatus.Partial;
                    list.Add(new Unmodelled { Text = s.Text, SentenceIds = [id] });
                }
        }
        Place(spec.PendingEffects, spec.Sentences);
        foreach (var k in spec.Skills)
            Place(k.PendingEffects, k.Sentences);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Clauses of round 2 (context free)
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>A clause that is one whole effect; the sentence id is added when it is applied.</summary>
    private sealed record EffectClause(string Kind, Func<SentenceCtx, SpecEffect> Make, SpecEffect? Also = null) : Clause;

    /// <summary>A state the aura carries (see the Flag constants).</summary>
    private sealed record FlagClause(string Flag, string? Who, double? Duration) : Clause;

    private static readonly Regex NoHealing = new(
        @"^(?:negat(?:es|ing)|prevent(?:s|ing)?)\s+all\s+non[\s-]lifesteal\s+healing(?:\s+(?<who>you|they)\s+receive|\s+received)?(?:\s+for\s+" + Dur + @"\s+seconds?)?$", Rx);
    private static readonly Regex Taunt = new(@"^forc(?:es|ing)\s+(?:(?:your|the)\s+(?<n>target|targets)|them)\s+to\s+attack\s+only\s+you(?:\s+for\s+the\s+duration)?$", Rx);
    private static readonly Regex NextHitZero = new(@"^reduc(?:es|ing)\s+(?<who>your\s+target's|the\s+target's|their)\s+next\s+(?:hit|attack)\s+to\s+0(?:\s+damage)?$", Rx);

    /// <summary>
    /// Wordings of the same thing, brought to the one round 1's grammar reads. Classification only: quotes and unread text
    /// keep the page's words.
    /// </summary>
    private static readonly (Regex From, string To)[] Wordings =
    [
        (new(@"^(?:which|that)\s+(?=\w+s\b)", Rx), ""),
        (new(@"\bputs\s+(?=\+?[A-Z])", Rx), "applies "),
        (new(@"\b(?:all\s+)?damage\s+dealt\s+by\s+(?:the\s+)?caster\b", Rx), "caster's damage"),
        (new(@"\ball\s+of\s+caster's\s+damage\b", Rx), "caster's damage"),
        (new(@"\bthe\s+(?:amount\s+of\s+)?damage\s+you\s+take\b", Rx), "your damage taken"),
        (new(@"\bthe\s+(?:amount\s+of\s+)?damage\s+they\s+take\b", Rx), "their damage taken"),
        (new(@"\bthe\s+(?:amount\s+of\s+)?damage\s+(your|the)\s+(target|opponent|foe|enemy)\s+takes\b", Rx), "$1 $2's damage taken"),
        (new(@"(?<!\b(?:your|the|their)\s)\b(opponent|enemy)'s\b", Rx), "the $1's"),
        (new(@"\b(?:enemy\s+target|target\s+enemy)'s\b", Rx), "the target's"),
        (new(@"\bDoT\s+done\b", Rx), "DoT damage"),
        (new(@"\ball\s+outgoing\s+(magic|magical|physical)\s+damage\b", Rx), "outgoing $1 damage"),
        (new(@"^(appl(?:y|ies|ying))\s+the\s+(" + Name + @")\s+aura\b", Rx), "$1 $2"),
        (new(@"\bcrit\s+multiplier\b", Rx), "crit modifier"),
        (new(@"\bchance\s+to\s+(hit|crit|dodge)\b", Rx), "$1 chance"),
        (new(@"\bup\s+to\s+two\b", Rx), "up to 2"),
        (new(@"\bup\s+to\s+three\b", Rx), "up to 3"),
        (new(@"\bto\s+the\s+player\b", Rx), "to the caster"),
        (new(@"^further\s+(?=\w+ing\b)", Rx), ""),
        (new(@"^heals\s+(\d+)\s+MP$", Rx), "restores $1 mana"),
        (new(@"^(?:has|with)\s+(?=\d+%\s+chance)", Rx), "has a "),
        (new(@"^(?:create|grant(?:s|ing)?\s+you)\s+(?=(?-i:[A-Z]))", Rx), "gain "),
        (new(@"\bhalf\s+of\s+(?=your\s+missing\b)", Rx), "50% of ")
    ];

    private const string AllyWords = @"(?:of\s+your\s+)?(?:(?:other|additional|nearby|friendly)\s+)*(?:allies|friendly\s+targets|servants)";
    private static readonly Regex YouAndUpTo = new(@"\b(?:you|yourself|(?:the\s+)?caster)\s+and\s+up\s+to\s+(?<n>\d+)\s+" + AllyWords + @"\b", Rx);
    private static readonly Regex UpToAllies = new(@"\bup\s+to\s+(?<n>\d+)\s+(?=(?:(?:other|additional|nearby)\s+)*(?:allies|friendly\s+targets))" + AllyWords + @"\b", Rx);

    /// <summary>Round 1's separators plus a clause that hangs on the aura before it with no comma ("Applies Shocked which reduces…", "a DoT that reduces…").</summary>
    private static readonly Regex SeparatorRound2 = new(
        Separator + @"|\s+(?=which\s+(?:also\s+)?(?:increases|reduces|decreases|lowers|stuns|negates|forces)\b)|\s+(?=that\s+(?:also\s+)?(?:increases|reduces|decreases|lowers)\s+(?!the\b|in\b|as\b))|" +
        @"\s+(?=(?:increasing|reducing|decreasing|lowering|stunning)\s+(?!the\s+(?:lower|higher)\b))", Rx);

    private static string Plain(string text)
    {
        text = text.Replace('’', '\'').Trim();
        foreach (var (from, to) in Wordings)
            text = from.Replace(text, to);
        return text;
    }

    private const string Subject = @"^(?:(?:this|the)\s+(?:skill|attack)|skill|it|you)\s+(?:also\s+)?";
    private static readonly Regex LeadWords = new(@"^(?:(?:also|instead|immediately|additionally|then|further|in\s+addition)\s*,?\s+)+", Rx);
    private static readonly Regex Additional = new(@"\bby\s+(?:an\s+additional|a\s+further|another)\s+(?=\d)", Rx);

    private const string DamageTier = @"(?<tier>light|minor|small|moderate|medium|high|heavy|strong|large|huge|massive|great|incredible|immense|significant|powerful)";
    private const string AtTarget =
        @"(?:\s+to\s+(?<one>(?:your|the|an?|enemy)\s+(?:target|opponent|foe|enemy)|target)|\s+to\s+(?<all>all\s+(?:targets|enemies|foes)|your\s+(?:foes|enemies|opponents|targets))|" +
        @"\s+(?:to\s+)?up\s+to\s+(?<max>\d+)\s+(?:targets|enemies|foes|opponents))?";

    private static readonly Regex DamagePercent = new(
        @"^(?:deal(?:s|ing)?|do(?:es|ing)?)\s+" + Num + @"%\s+(?:of\s+your\s+)?(?<basis>weapon|spell|physical|magical|magic|hybrid)?\s*damage(?<as>\s+as\s+magical\s+damage)?" + AtTarget + "$", Rx);
    private static readonly Regex DamageTimes = new(@"^deal(?:s|ing)?\s+" + Num + @"\s+times\s+the\s+weapon\s+damage$", Rx);
    private static readonly Regex DamageByRace = new(
        @"^deal(?:s|ing)?\s+" + Num + @"%\s+weapon\s+damage\s+to\s+(?<not>non-)?(?<race>undead|dragonkin)(?:\s+(?:enemies|monsters|targets))?$", Rx);
    private const string BasisText =
        @"(?<basis>(?:weapon\s+damage|attack\s+power\s+and\s+spell\s+power|spell\s+power\s+and\s+attack\s+power|both\s+attack\s+power\s+and\s+spell\s+power|attack\s+power|spell\s+power|" +
        @"current\s+(?:health|hp)|missing\s+(?:health|hp)|current\s+(?:mana|mp)|missing\s+(?:mana|mp)))";
    private const string AndAura = @"(?:\s+and\s+(?:the\s+number\s+of\s+)?(?<aura>" + Name + @")(?:\s+stacks(?:\s+you\s+have|\s+on\s+your\s+target)?)?)?";
    private static readonly Regex DamageThat = new(@"^(?<damage>deal(?:s|ing)?\s+.*damage)\s+that\s+(?<rule>.+)$", Rx);
    private static readonly Regex DamageHit = new(
        @"^deal(?:s|ing)?\s+(?:(?:an?\s+)?" + DamageTier + @"\s+)?(?:(?<miss>unavoidable)\s+(?:(?<crit>critical)\s+)?|(?<crit>critical)\s+|(?<nocrit>non-?crit)\s+)(?:(?<type>physical|magical|magic|true)\s+)?damage" + AtTarget +
        @"(?<nocrit>\s+that\s+(?:can't|cannot)\s+crit)?$", Rx);
    private static readonly Regex BonusByRace = new(@"^deal(?:s|ing)?\s+(?<tier>bonus|extra|additional|increased)\s+damage\s+(?:to|against)\s+(?<race>undead|dragonkin)(?:\s+(?:monsters|enemies|targets))?$", Rx);
    private static readonly Regex DamageWords = new(
        @"^(?:deal(?:s|ing)?|do(?:es|ing)?)\s+(?:(?:an?\s+)?" + DamageTier + @"\s+(?:amount\s+of\s+)?)?(?:(?<type>physical|magical|magic|true)\s+)?damage" + AtTarget +
        @"(?:\s+based\s+on\s+(?:your\s+)?(?:" + BasisText + AndAura + @"|(?<aura>" + Name + @")\s+stacks|(?:the\s+)?(?:number\s+of\s+)?stacks\s+of\s+(?<aura>" + Name + ")))?$", Rx);
    private static readonly Regex DamageBasedOn = new(
        @"^damage(?:\s+dealt)?\s+is\s+based\s+on\s+(?:your\s+)?(?:" + BasisText + AndAura + @"|(?<aura>" + Name + @")\s+stacks|stacks\s+of\s+(?<aura>" + Name + "))$", Rx);

    private static readonly Regex DamageScales = new(
        @"^damage\s+(?:dealt\s+)?(?:scales\s+with|increases\s+(?:for|with|by)|is\s+increased\s+(?:for|by|with))\s+(?:each\s+)?stacks?\s+of\s+(?<aura>" + Name + @")(?<consume>\s+and\s+consumes\s+(?:those|the)\s+stacks)?$", Rx);
    private static readonly Regex HitsTargets = new(@"^hits\s+up\s+to\s+(?<max>\d+)\s+(?:targets|enemies|foes|opponents)$", Rx);
    private static readonly Regex DamageRecorded = new(
        @"^deal(?:s|ing)?\s+damage(?:\s+to\s+your\s+target)?\s+based\s+on\s+the\s+(?:amount|damage)\s+you['’]ve\s+dealt\s+in\s+(?:up\s+to\s+)?the\s+(?:past|last)\s+" + Dur + @"\s+seconds\s+while\s+(?:(?<it>it)|(?<aura>" + Name + @"))\s+was\s+active$", Rx);
    /// <summary>Stands for "it" until the gate around the clause names the aura.</summary>
    private const string ItAura = "\u0001it";

    private static readonly Regex HitRuleItem = new(
        @"^(?:(?<miss>(?:can\s*not|can['’]?t|can\s+never|never)\s+miss(?:es)?|never\s+misses|always\s+hits?|(?:is\s+|are\s+)?(?:guaranteed\s+to\s+hit|unavoidable)|can\s*not\s+be\s+(?:avoided|dodged)|can['’]t\s+be\s+(?:avoided|dodged))|" +
        @"(?<canmiss>can\s+miss)|(?<crit>always\s+(?:critically\s+strikes|crits?)|(?:is\s+)?guaranteed\s+to\s+(?:be\s+a\s+)?crit)|(?<nocrit>(?:can\s*not|can['’]?t|never)\s+crits?|(?:is\s+)?guaranteed\s+to\s+non-crit)|(?<cancrit>can\s+crit))$", Rx);
    private static readonly Regex HitRuleShared = new(@"^(?:damage\s+)?(?<a>can\s*not|can['’]?t|always|never|(?:is\s+)?guaranteed\s+to)\s+(?<x>miss|hits?|misses|crits?)\s+(?:and|or|nor)\s+(?<y>miss|hits?|crits?)$", Rx);
    private static readonly Regex HitRuleSplit = new(@"\s*(?:,\s*(?:and|but)?|\s+(?:and|but)(?:\s+also)?)\s+", Rx);
    private static readonly Regex HitDamage = new(
        @"^(?:deal(?:s|ing)?|do(?:es|ing)?)\s+(?:(?<double>double|twice\s+(?:the|as\s+much))|(?<triple>triple)|" + Num + @"%\s+(?:more|additional|increased|extra|bonus)|(?<tier>increased|bonus|additional|extra|more))\s+damage(?:\s+to\s+(?:them|your\s+target|the\s+target))?$", Rx);

    private static readonly Regex HpCostRx = new(@"^(?:cost(?:s|ing)?|sacrific(?:e|es|ing))\s+" + Num + @"%\s+(?:of\s+(?:your\s+)?)?(?<basis>max|maximum|current)\s+(?:hp|health)(?<per>\s+per\s+target)?$", Rx);
    private static readonly Regex LifestealRx = new(
        @"^(?:heal(?:s|ing)?\s+(?:you|yourself|the\s+caster)\s+for|restor(?:es|ing)\s+(?:your\s+)?(?:hp|health)\s+(?:equal\s+to|for))\s+(?:" + Num + @"%\s+of\s+|(?<tier>a\s+portion|some|a\s+small\s+portion)\s+of\s+)(?:the\s+)?damage\s+(?:dealt|done)$", Rx);
    private static readonly Regex HealPercent = new(
        @"^(?:(?:heal(?:s|ing)?)\s+(?<to>you|yourself|the\s+caster|your\s+target)?\s*for|restor(?:es|ing))\s+" + Num + @"%\s+(?:of\s+)?(?:your\s+)?(?<basis>weapon\s+damage|spell\s+damage|hybrid\s+damage|(?:max|maximum)\s+(?:hp|health)|missing\s+(?:hp|health))$", Rx);
    private static readonly Regex HealWords = new(
        @"^heal(?:s|ing)?\s+(?<to>you\s+and\s+(?:all\s+)?(?:your\s+)?allies|you|yourself|the\s+caster|all\s+allies|your\s+allies)(?:\s+for\s+an?\s+(?<tier>small|moderate|large|great|huge|massive)\s+amount)?$", Rx);

    private static readonly Regex StacksOfAura = new(
        @"^(?:appl(?:y|ies|ying)|add(?:s|ing)?|gain(?:s|ing)?|grant(?:s|ing)?(?<you>\s+you)?|inflict(?:s|ing)?)\s+(?<n>an?|one|two|three|\d+)\s+(?:additional\s+|extra\s+)?stacks?\s+of\s+(?<name>" + Name + @")(?:\s+(?:to|on)\s+" + To +
        @")?(?:\s+for\s+" + Dur + @"\s+seconds?)?$", Rx);
    private static readonly Regex ConsumeRx = new(
        @"^consum(?:e|es|ing)\s+(?:(?<n>\d+)\s+)?(?:(?:all|any|its|the|your)\s+)*(?:stacks?\s+(?:of\s+)?(?:the\s+)?)?(?<name>" + Name + @")(?:\s+stacks?)?(?:\s+(?:from|on)\s+" + To + ")?$", Rx);
    private static readonly Regex RemoveRx = new(
        @"^(?:which\s+)?(?:remov(?:e|es|ing)|replac(?<rep>es|ing))\s+(?:(?:all|any|your)\s+)*(?:stacks?\s+of\s+)?(?<name>" + Name + @")(?:\s+stacks?)?(?:\s+from\s+" + To + ")?$", Rx);
    private static readonly Regex StanceRx = new(@"^(?:enter(?:s|ing)?|assum(?:e|es|ing))\s+(?:an?\s+|the\s+)?(?<name>" + Name + @"\s+(?-i:Stance|Form))(?:\s+for\s+" + Dur + @"\s+seconds?)?$", Rx);
    private static readonly Regex SummonRx = new(
        @"^(?:summon(?:s|ing)?\s+(?:an?\s+|the\s+|your\s+)?(?<name>" + Name + @")|(?:the\s+)?(?:pet|summon)\s+is\s+(?:an?\s+|the\s+)?(?<name>" + Name + @")(?:\s+\(temporary\))?|pet\s+(?<name>" + Name + @")(?:\s+\(temporary\))?\s+is\s+summoned)$", Rx);
    private static readonly Regex CooldownReset = new(@"^reset(?:s|ting)?\s+the\s+cooldown\s+of\s+(?<name>" + Name + ")$", Rx);

    private static double Count(string n) => n.ToLowerInvariant() switch { "a" or "an" or "one" => 1, "two" => 2, "three" => 3, _ => ParseNum(n) };

    private static string Capital(string word) => char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant();

    private static string Basis(string text)
    {
        var t = Regex.Replace(text.ToLowerInvariant(), @"\s+", " ").Replace("health", "hp", StringComparison.Ordinal).Replace("mp", "mana", StringComparison.Ordinal);
        return t.Contains("attack power", StringComparison.Ordinal) && t.Contains("spell power", StringComparison.Ordinal) ? SpecBasis.AttackAndSpellPower : t switch
        {
            "weapon" or "weapon damage" => SpecBasis.WeaponDamage,
            "spell" or "spell damage" => SpecBasis.SpellDamage,
            "hybrid" or "hybrid damage" => SpecBasis.HybridDamage,
            "attack power" => SpecBasis.AttackPower,
            "spell power" => SpecBasis.SpellPower,
            "max" or "maximum" or "max hp" or "maximum hp" => SpecBasis.MaxHp,
            "current" or "current hp" => SpecBasis.CurrentHp,
            "missing hp" => SpecBasis.MissingHp,
            "current mana" => SpecBasis.CurrentMana,
            "missing mana" => SpecBasis.MissingMana,
            _ => throw new InvalidOperationException("Unknown basis: " + text)
        };
    }

    /// <summary>Round 2 clauses first, then round 1's with strict aura names. <paramref name="passive"/>: the text is a passive's.</summary>
    private static readonly Regex DotAndReceived = new(@"\bdot\s+damage\s+and\s+heals?(?:ing)?\s+received\b", Rx);

    private static Clause? ClassifyRound2(string seg, bool passive)
    {
        seg = LeadWords.Replace(seg.Trim(), "");
        // "all DoT damage and heals received": the text does not say if the DoT damage is dealt or received as well.
        if (DotAndReceived.IsMatch(seg))
            return null;
        // "Applies X, which deals…" is about X, not about the skill's own hit.
        var relative = Regex.IsMatch(seg, @"^(?:which|that)\b", Rx);
        seg = Plain(Regex.Replace(seg, Subject, "", Rx));
        double? allies = null;
        if (YouAndUpTo.Match(seg) is { Success: true } you)
            (allies, seg) = (ParseNum(you.Groups["n"].Value), YouAndUpTo.Replace(seg, "you and your allies"));
        else if (UpToAllies.Match(seg) is { Success: true } upTo)
            (allies, seg) = (ParseNum(upTo.Groups["n"].Value), UpToAllies.Replace(seg, "your allies"));
        if (allies == null)
            return ClassifyPlain(seg, passive || relative);
        return ClassifyPlain(seg, passive || relative) switch
        {
            EffectClause { Kind: KindHeal } h => h with { Make = ctx => h.Make(ctx) is DirectHeal d ? d with { MaxAllies = ctx.M(allies, "targets") } : throw new InvalidOperationException("heal clause without a heal") },
            StatClause c => c with { MaxAllies = allies },
            AuraClause c => c with { MaxAllies = allies },
            OverTimeClause c => c with { MaxAllies = allies },
            _ => null
        };
    }

    private static Clause? ClassifyPlain(string seg, bool notOwn)
    {
        seg = Additional.Replace(seg, "by ");
        if (seg.Length == 0)
            return null;
        Match m;
        if (!notOwn && Own(seg) is { } own)
            return own;
        if ((m = StacksOfAura.Match(seg)).Success && IsName(m.Groups["name"].Value))
            return new AuraClause(m.Groups["name"].Value, m.Groups["you"].Success ? SpecTarget.Self : WhoToken(m.Groups["to"].Value) ??
                (seg.StartsWith("gain", StringComparison.OrdinalIgnoreCase) ? SpecTarget.Self : null),
                m.Groups["d"].Success ? ParseNum(m.Groups["d"].Value) : null, Count(m.Groups["n"].Value));
        if ((m = ConsumeRx.Match(seg)).Success && IsName(m.Groups["name"].Value))
        {
            var (name, on, count) = (m.Groups["name"].Value, WhoToken(m.Groups["to"].Value) ?? SpecTarget.Unstated, m.Groups["n"]);
            return new EffectClause(KindConsume, ctx => new ConsumeStacks { AuraName = name, On = on, Count = count.Success ? ctx.M(ParseNum(count.Value), "stacks") : null });
        }
        if ((m = RemoveRx.Match(seg)).Success && IsName(m.Groups["name"].Value))
        {
            var (name, on) = (m.Groups["name"].Value, WhoToken(m.Groups["to"].Value) ?? SpecTarget.Unstated);
            return new EffectClause(KindRemove, _ => new RemoveAura { AuraName = name, On = on });
        }
        if ((m = StanceRx.Match(seg)).Success)
        {
            var (name, d) = (m.Groups["name"].Value, m.Groups["d"]);
            return new EffectClause(KindStance, ctx => new StanceChange { Name = name, Group = "stance", Duration = d.Success ? ctx.M(ParseNum(d.Value), "s") : null });
        }
        if ((m = SummonRx.Match(seg)).Success && IsName(m.Groups["name"].Value))
        {
            var name = m.Groups["name"].Value;
            return new EffectClause(KindSummon, _ => new Summon { Name = name });
        }
        if ((m = NoHealing.Match(seg)).Success)
            return new FlagClause(FlagNoHealing, m.Groups["who"].Value.ToLowerInvariant() switch { "you" => SpecTarget.Self, "they" => Pronoun, _ => null },
                m.Groups["d"].Success ? ParseNum(m.Groups["d"].Value) : null);
        if ((m = Taunt.Match(seg)).Success)
            return new FlagClause(FlagTaunt, !m.Groups["n"].Success ? Pronoun : m.Groups["n"].Value.EndsWith('s') ? SpecTarget.Enemies : SpecTarget.Target, null);
        if ((m = NextHitZero.Match(seg)).Success)
            return new FlagClause(FlagNextHitZero, WhoToken(m.Groups["who"].Value), null);
        if ((m = CooldownReset.Match(seg)).Success)
        {
            var name = m.Groups["name"].Value;
            return new EffectClause(KindCooldown, _ => new CooldownChange { Skills = [name], Mode = "reset" });
        }
        return Classify(seg) switch
        {
            AuraClause a when !IsName(a.Name) => null,
            AuraClause { To: null } a when Regex.IsMatch(seg, @"^gain", Rx) => a with { To = SpecTarget.Self },
            ChanceClause { Inner: AuraClause a } when !IsName(a.Name) => null,
            var c => c
        };
    }

    /// <summary>Clauses about the skill's own hit, heal and price (active skills only).</summary>
    private static Clause? Own(string seg)
    {
        Match m;
        if ((m = DamageByRace.Match(seg)).Success)
        {
            var (n, race, not) = (ParseNum(m.Groups["n"].Value), Capital(m.Groups["race"].Value), m.Groups["not"].Success);
            return new EffectClause(KindDamage, ctx => new Conditional
            {
                When = not ? new NotPredicate { Item = new TargetRace { Race = race } } : new TargetRace { Race = race },
                Then = [new DirectDamage { Percent = ctx.M(n, "%"), Basis = SpecBasis.WeaponDamage, SentenceIds = [ctx.Id] }]
            });
        }
        if ((m = BonusByRace.Match(seg)).Success)
        {
            var (tier, race) = (m.Groups["tier"].Value.ToLowerInvariant(), Capital(m.Groups["race"].Value));
            return new EffectClause(KindDamage, ctx => new Conditional
            {
                When = new TargetRace { Race = race }, Then = [new HitRule { DamageBonus = ctx.M(null, "%", tier), SentenceIds = [ctx.Id] }]
            });
        }
        if (DamageThat.Match(seg) is { Success: true } that && HitRuleOf(that.Groups["rule"].Value) is { } rule1)
            return Own(that.Groups["damage"].Value) is not EffectClause { Kind: KindDamage } dealt ? null : dealt.Also switch
            {
                null => dealt with { Also = rule1 },
                // "dealing unavoidable damage that can't crit": one rule from both halves, unless they say different things about the same roll.
                HitRule own when (own.CanMiss == null || rule1.CanMiss == null) && (own.Crit == null || rule1.Crit == null) && own.DamageBonus == null =>
                    dealt with { Also = rule1 with { CanMiss = own.CanMiss ?? rule1.CanMiss, Crit = own.Crit ?? rule1.Crit } },
                _ => null
            };
        if ((m = DamageHit.Match(seg)).Success)
        {
            if (m.Groups["crit"].Success && m.Groups["nocrit"].Success)
                return null;
            var type = m.Groups["type"].Value.ToLowerInvariant();
            return Damage(m, null, type.Length == 0 ? null : type == "magic" ? "magical" : type, null, null) with
            {
                Also = new HitRule { CanMiss = m.Groups["miss"].Success ? false : null, Crit = m.Groups["crit"].Success ? "always" : m.Groups["nocrit"].Success ? "never" : null }
            };
        }
        if ((m = DamagePercent.Match(seg)).Success)
        {
            var kind = m.Groups["basis"].Value.ToLowerInvariant();
            var type = kind == "physical" ? "physical" : kind is "magical" or "magic" || m.Groups["as"].Success ? "magical" : null;
            var basis = kind is "weapon" or "spell" or "hybrid" ? Basis(kind) : null;
            return Damage(m, ParseNum(m.Groups["n"].Value), type, basis, null);
        }
        if ((m = DamageTimes.Match(seg)).Success)
            return Damage(m, 100 * ParseNum(m.Groups["n"].Value), null, SpecBasis.WeaponDamage, null);
        if ((m = DamageWords.Match(seg)).Success || (m = DamageBasedOn.Match(seg)).Success)
        {
            var aura = m.Groups["aura"].Success ? m.Groups["aura"].Value : null;
            if (aura != null && !IsName(aura))
                return null;
            var type = m.Groups["type"].Value.ToLowerInvariant();
            return Damage(m, null, type.Length == 0 ? null : type == "magic" ? "magical" : type, m.Groups["basis"].Success ? Basis(m.Groups["basis"].Value) : null, aura);
        }
        if ((m = DamageScales.Match(seg)).Success && IsName(m.Groups["aura"].Value))
        {
            var damage = Damage(m, null, null, null, m.Groups["aura"].Value);
            return m.Groups["consume"].Success ? damage with { Also = new ConsumeStacks { AuraName = m.Groups["aura"].Value, On = SpecTarget.Unstated } } : damage;
        }
        if (HitsTargets.Match(seg) is { Success: true } hits)
            return Damage(hits, null, null, null, null);
        if ((m = DamageRecorded.Match(seg)).Success && (m.Groups["it"].Success || IsName(m.Groups["aura"].Value)))
        {
            var (window, aura) = (ParseNum(m.Groups["d"].Value), m.Groups["it"].Success ? ItAura : m.Groups["aura"].Value);
            return new EffectClause(KindRecorded, ctx => new RecordedDamage { AuraName = aura, Window = ctx.M(window, "s"), ReleaseAs = "burst" });
        }
        if ((m = HitDamage.Match(seg)).Success)
        {
            var tier = m.Groups["tier"].Success ? m.Groups["tier"].Value.ToLowerInvariant() : null;
            double? bonus = tier != null ? null : m.Groups["double"].Success ? 100 : m.Groups["triple"].Success ? 200 : ParseNum(m.Groups["n"].Value);
            return new EffectClause(KindHitRule, ctx => new HitRule { DamageBonus = ctx.M(bonus, "%", tier) });
        }
        if (HitRuleOf(seg) is { } rule)
            return new EffectClause(KindHitRule, _ => rule);
        if ((m = HpCostRx.Match(seg)).Success)
        {
            var (n, basis, per) = (ParseNum(m.Groups["n"].Value), Basis(m.Groups["basis"].Value), m.Groups["per"].Success);
            return new EffectClause(KindHpCost, ctx => new HpCost { Amount = ctx.M(n, "%"), Basis = basis, PerTarget = per });
        }
        if ((m = LifestealRx.Match(seg)).Success)
        {
            var (n, tier) = (m.Groups["n"], m.Groups["tier"]);
            return new EffectClause(KindLifesteal, ctx => new Lifesteal { Percent = ctx.M(n.Success ? ParseNum(n.Value) : null, "%", tier.Success ? tier.Value.ToLowerInvariant() : null) });
        }
        if ((m = HealPercent.Match(seg)).Success)
        {
            var (n, basis, to) = (ParseNum(m.Groups["n"].Value), Basis(m.Groups["basis"].Value), WhoToken(m.Groups["to"].Value) ??
                (basisIsOwn(m) ? SpecTarget.Self : SpecTarget.Unstated));
            return new EffectClause(KindHeal, ctx => new DirectHeal { Target = to, Percent = ctx.M(n, "%"), Basis = basis });
        }
        if ((m = HealWords.Match(seg)).Success)
        {
            var (to, tier) = (WhoToken(m.Groups["to"].Value)!, m.Groups["tier"]);
            return new EffectClause(KindHeal, ctx => new DirectHeal { Target = to, Percent = ctx.M(null, "%", tier.Success ? tier.Value.ToLowerInvariant() : null) });
        }
        return null;

        // "Restores 15% of your max HP": the caster's own HP.
        static bool basisIsOwn(Match m) => Regex.IsMatch(m.Value, @"\byour\s+(?:max|maximum|missing)\b", Rx);
    }

    private static EffectClause Damage(Match m, double? percent, string? type, string? basis, string? aura)
    {
        var (tier, max) = (m.Groups["tier"], m.Groups["max"]);
        var target = m.Groups["all"].Success || max.Success ? SpecTarget.Enemies : SpecTarget.Target;
        return new EffectClause(KindDamage, ctx => new DirectDamage
        {
            Target = target,
            Percent = percent != null || tier.Success ? ctx.M(percent, "%", tier.Success ? tier.Value.ToLowerInvariant() : null) : null,
            DamageType = type, Basis = basis, ScalesWithAura = aura,
            MaxTargets = max.Success ? ctx.M(ParseNum(max.Value), "targets") : null
        });
    }

    /// <summary>"Cannot Miss and cannot Crit", "Always hits but can't crit", "This attack is unavoidable": every part read, or null.</summary>
    private static HitRule? HitRuleOf(string seg)
    {
        seg = Regex.Replace(seg, @"^damage\s+(?=always\b|never\b|can)", "", Rx);
        var shared = HitRuleShared.Match(seg);
        var items = shared.Success
            ? [shared.Groups["a"].Value + " " + shared.Groups["x"].Value, shared.Groups["a"].Value + " " + shared.Groups["y"].Value]
            : HitRuleSplit.Split(seg);
        bool? miss = null;
        string? crit = null;
        foreach (var item in items)
        {
            var m = HitRuleItem.Match(item.Trim());
            if (!m.Success)
                return null;
            if (m.Groups["miss"].Success || m.Groups["canmiss"].Success)
            {
                if (miss != null) return null;
                miss = m.Groups["canmiss"].Success;
            }
            else
            {
                if (crit != null) return null;
                crit = m.Groups["crit"].Success ? "always" : m.Groups["nocrit"].Success ? "never" : "can";
            }
        }
        return new HitRule { CanMiss = miss, Crit = crit };
    }

    // ------------------------------------------------------------------------------------------------------------
    // Conditions
    // ------------------------------------------------------------------------------------------------------------

    private const string Active = @"(?:active|in\s+effect|in\s+play|present|applied)";
    private static readonly Regex AuraActive = new(
        @"^(?<name>" + Name + @")\s+(?<is>is\s+not|isn['’]t|is)\s+(?:currently\s+|already\s+)?" + Active + @"(?:\s+on\s+" + To + ")?$", Rx);
    private static readonly Regex AnyActive = new(@"^(?:either\s+)?(?<a>" + Name + @")\s+(?<op>or|and)\s+(?<b>" + Name + @")\s+(?:is|are)\s+" + Active + "$", Rx);
    private static readonly Regex YouHave = new(
        @"^(?<who>you|the\s+caster|your\s+target|the\s+target|your\s+opponent|the\s+opponent|your\s+foe)\s+(?<not>do\s+not\s+|don['’]t\s+|does\s+not\s+|doesn['’]t\s+)?" +
        @"(?:has|have|(?:is|are)\s+(?:under\s+the\s+effects?\s+of|afflicted\s+(?:with|by)|affected\s+by))\s+(?:(?<n>\d+)\s+(?:or\s+more\s+)?stacks?\s+of\s+|at\s+least\s+(?<n>\d+)\s+stacks?\s+of\s+|(?:any\s+)?stacks?\s+of\s+)?" +
        @"(?<name>" + Name + @")(?:\s+(?:active|applied|stacks))?$", Rx);
    private static readonly Regex YouHaveStacks = new(@"^you\s+have\s+(?:at\s+least\s+)?(?<n>\d+)\s+(?:or\s+more\s+)?(?<name>" + Name + @")\s+stacks$", Rx);
    private static readonly Regex AtStacks = new(
        @"^(?:(?:used\s+)?at|(?:up)?on\s+reaching|you\s+reach)\s+(?<n>\d+)\s+stacks\s+of\s+(?<name>" + Name + ")$", Rx);
    private static readonly Regex HpCondition = new(
        @"^(?<who>your|your\s+target['’]?s|the\s+target['’]?s|your\s+opponent['’]?s)\s+(?:hp|health)\s+is\s+(?<op>below|under|less\s+than|above|over|more\s+than)\s+" + Num + "%$", Rx);
    private static readonly Regex HpCondition2 = new(
        @"^(?<who>you\s+are|you're|your\s+target\s+is|the\s+target\s+is|your\s+opponent\s+is)\s+(?<op>below|under|above|over)\s+" + Num + @"%\s+(?:of\s+(?:your|their)\s+)?(?:max\s+)?(?:hp|health)$", Rx);
    private static readonly Regex RaceCondition = new(@"^(?:your\s+|the\s+)?target\s+is\s+(?:an?\s+)?(?<race>undead|dragonkin)$", Rx);
    private static readonly Regex StanceCondition = new(@"^you(?:\s+are|'re)\s+in\s+(?:an?\s+|the\s+)?(?<name>" + Name + @"\s+(?-i:Stance|Form))$", Rx);
    private static readonly Regex EventCondition = new(
        @"^(?:(?<crit>you\s+(?:land\s+a\s+)?crit)|(?<dodge>you\s+dodge(?:\s+an?\s+attack)?)|(?<damaged>(?:you\s+are|you're)\s+(?:hit|struck|attacked)))$", Rx);

    /// <summary>A condition read whole, or null. The holder is <see cref="SpecTarget.Unstated"/> when the text names none.</summary>
    private static SpecPredicate? Condition(string text, SentenceCtx ctx, bool eventTrigger)
    {
        text = text.Replace('’', '\'').Trim();
        Match m;
        if ((m = YouHaveStacks.Match(text)).Success && IsName(m.Groups["name"].Value))
            return new HasAura { AuraName = m.Groups["name"].Value, On = SpecTarget.Self, MinStacks = (int)ParseNum(m.Groups["n"].Value) };
        if ((m = EventCondition.Match(text)).Success)
            return !eventTrigger ? null : new OnEvent { Event = m.Groups["crit"].Success ? "crit" : m.Groups["dodge"].Success ? "dodge" : "damaged" };
        if ((m = AnyActive.Match(text)).Success)
        {
            var (a, b) = (m.Groups["a"].Value, m.Groups["b"].Value);
            if (!IsName(a) || !IsName(b)) return null;
            List<SpecPredicate> items = [new HasAura { AuraName = a, On = SpecTarget.Unstated }, new HasAura { AuraName = b, On = SpecTarget.Unstated }];
            return m.Groups["op"].Value.Equals("or", StringComparison.OrdinalIgnoreCase) ? new AnyOf { Items = items } : new AllOf { Items = items };
        }
        if ((m = AuraActive.Match(text)).Success && IsName(m.Groups["name"].Value))
        {
            var has = new HasAura { AuraName = m.Groups["name"].Value, On = Holder(m.Groups["to"].Value) };
            return m.Groups["is"].Value.Equals("is", StringComparison.OrdinalIgnoreCase) ? has : new NotPredicate { Item = has };
        }
        if ((m = YouHave.Match(text)).Success && IsName(m.Groups["name"].Value))
        {
            var has = new HasAura
            {
                AuraName = m.Groups["name"].Value, On = Holder(m.Groups["who"].Value), MinStacks = m.Groups["n"].Success ? (int)ParseNum(m.Groups["n"].Value) : null
            };
            return m.Groups["not"].Success ? new NotPredicate { Item = has } : has;
        }
        if ((m = AtStacks.Match(text)).Success && IsName(m.Groups["name"].Value))
            return new HasAura { AuraName = m.Groups["name"].Value, On = SpecTarget.Unstated, MinStacks = (int)ParseNum(m.Groups["n"].Value) };
        if ((m = HpCondition.Match(text)).Success || (m = HpCondition2.Match(text)).Success)
            return new HpPercent
            {
                Who = m.Groups["who"].Value.ToLowerInvariant() is "your" or "you are" or "you're" ? SpecTarget.Self : SpecTarget.Target,
                Op = m.Groups["op"].Value.ToLowerInvariant() is "below" or "under" or "less than" ? "lt" : "gt",
                Percent = ctx.M(ParseNum(m.Groups["n"].Value), "%")
            };
        if ((m = StanceCondition.Match(text)).Success)
            return new InStance { Name = m.Groups["name"].Value };
        if ((m = RaceCondition.Match(text)).Success)
            return new TargetRace { Race = Capital(m.Groups["race"].Value) };
        return null;

        static string Holder(string who) => WhoToken(who) switch { null => SpecTarget.Unstated, SpecTarget.Party => SpecTarget.Self, SpecTarget.Enemies => SpecTarget.Target, var t => t };
    }

    private static string? SingleAura(SpecPredicate p) => p is HasAura h ? h.AuraName : null;

    private static readonly Regex LeadCondition = new(@"^(?<w>if|when|while|whenever|each\s+time|every\s+time)\s+(?<cond>[^,]+),\s+(?<body>.+)$", Rx);
    private static readonly Regex AtCondition = new(@"^(?:when\s+)?(?<cond>(?:used\s+at|at|upon\s+reaching)\s+\d+\s+stacks\s+of\s+[^,]+),\s+(?<body>.+)$", Rx);
    private static readonly Regex OnCrit = new(@"^on\s+(?:crit|critical\s+hits?),\s+(?<body>.+)$", Rx);
    private static readonly Regex TrailCondition = new(@"^(?<body>.+?)\s+(?<w>if|when|while|whenever|each\s+time|every\s+time)\s+(?<cond>[^,]+)$", Rx);
    /// <summary>"Applies Omni Resplendent to caster for 10 seconds if Resplendent Aura is in play, increasing…".</summary>
    private static readonly Regex MidCondition = new(@"^(?<body>applies\s+[^,]+?)\s+(?:if|when|while)\s+(?<cond>[^,]+),\s+(?<rest>(?:increas|reduc|lower|decreas|stunn)ing\s+.+|an?\s+(?:stun|dot|hot)\b.+)$", Rx);
    private static readonly Regex Otherwise = new(@"(?:,|;)?\s+(?:otherwise|or)(?:,\s*|\s+)(?=appl|deal|heal|gain|increas|reduc)", Rx);
    private static readonly Regex LeadChance = new(@"^(?:also\s+)?has\s+an?\s+(?:" + Num + @"%\s+|(?<tier>(?:very\s+)?(?:small|slight|low|high))\s+)?chance\s+(?:to|of)\s+(?<body>.+)$", Rx);
    private static readonly Regex ItConsumed = new(@"^(?:(?:it|they|them)(?:\s+(?:is|are)|['’](?:s|re))\s+consumed|(?<n>\d+)\s+are\s+consumed|consum(?:e|es|ing)\s+(?:it|them|(?<n>\d+)))(?:\s+(?:to|and)\s+(?<rest>.+)|(?<rest2>,\s+.+))?$", Rx);
    private static readonly Regex ItReplaced = new(@"^it(?:\s+is|['’]s)\s+replaced\s+(?:with|by)\s+(?<new>(?-i:[A-Z]).+)$", Rx);
    private static readonly Regex ConsumeTo = new(@"^(?<lead>consum(?:e|es|ing)\s+.+?)\s+to\s+(?<rest>.+)$", Rx);
    /// <summary>A verb that starts its own statement: after a chance or before a trailing condition, it may not belong to the gate.</summary>
    private static readonly Regex OwnStatement = new(
        @"^(?:also\s+)?(?:it\s+|you\s+|this\s+\w+\s+)?(?:applies|inflicts|deals|does|increases|reduces|decreases|lowers|raises|boosts|heals|restores|gains?|grants|gives|stuns|consumes|removes|lasts|stacks|summons|costs|cannot|can't|can’t|always|never|has)\b", Rx);

    // ------------------------------------------------------------------------------------------------------------
    // Sentences that complete an aura
    // ------------------------------------------------------------------------------------------------------------

    private static readonly Regex DetailSubject = new(
        @"^(?:(?<both>both(?:\s+(?:effects|auras|buffs|debuffs))?|both\s+of\s+these(?:\s+effects)?)|(?<all>(?:all\s+|these\s+|the\s+)?(?:effects|auras|buffs|debuffs)(?:\s+actually)?)|(?<it>it|this|this\s+effect|the\s+effect|effect)|(?<each>each\s+stack)|(?<name>" + Name + @")(?:\s+and\s+(?<name2>" + Name +
        @"))?)\s+(?<rest>.+)$", Rx);
    private static readonly Regex BareDetail = new(@"^(?:last(?:s|ing)?|stack(?:s|ing)?|does\s+not|doesn['’]t|can\s*not\s+be\s+refreshed|refreshes)\b", Rx);
    private static readonly Regex DetailLasts = new(@"^last(?:s|ing)?\s+(?:for\s+)?" + Dur + @"\s+seconds?$", Rx);
    private static readonly Regex DetailStacks = new(@"^stack(?:s|ing)?\s+(?:up\s+)?to\s+" + Num + @"(?:\s+times)?$", Rx);
    private static readonly Regex DetailRule = new(
        @"^(?:(?:(?:is|are)\s+not|can\s*not\s+be|can['’]t\s+be)\s+(?<norefresh>refreshed)(?:\s+when\s+re-?applied)?|(?:do(?:es)?\s+not|do(?:es)?n['’]t)\s+(?:(?<norefresh2>refresh)|(?<nostack>stack))|(?:can\s*not|can['’]t)\s+(?<nostack2>stack)|(?<refresh>refreshes))$", Rx);

    private static List<string> SplitDetail(string rest) =>
        Regex.Split(rest, @"\s*,\s*(?:and\s+|but\s+)?|\s+(?:and|but)\s+(?=last|stack|can|do|refresh|is\b|increas|reduc|decreas|lower|haste\s+by|dodge\s+by|crit[a-z ]*\s+by)", Rx).Where(x => x.Length > 0).ToList();

    // ------------------------------------------------------------------------------------------------------------
    // Reading a sentence
    // ------------------------------------------------------------------------------------------------------------

    private static readonly Regex PassiveShort = new(@"^[+]?" + Num + @"%\s+(?:to\s+|increased\s+)?" + StatList + "$", Rx);
    private static readonly Regex PassiveShortNegative = new(@"^-" + Num + @"%\s+" + StatList + "$", Rx);
    private static readonly Regex PassiveVerbFirst = new(@"^increases?\s+" + StatList + @"\s+" + Num + "%$", Rx);

    private sealed record Reading(List<SpecEffect> Effects, List<string> Unread, HashSet<string> Kinds);

    private sealed partial class PlaceParser
    {
        private List<SpecEffect> PendingList => skill?.PendingEffects ?? spec.PendingEffects;

        /// <summary>Round 2 over one text: every sentence round 1 left unparsed, and the unread clauses of its partial ones.</summary>
        public void TextRound2(WikiClassRecord page, string field, string? text, HashSet<string> names)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            // The auras each earlier sentence of this text put on someone; null = a sentence nobody could read.
            var before = new List<List<string>?>();
            foreach (var s in ClassMechanicsCensus.SplitSentences(text))
            {
                if (!_byKey.TryGetValue(field + "\n" + s, out var entry))
                    continue;
                if (_done.Add(entry.Id))
                {
                    var src = records.GetValueOrDefault(entry.Pages.FirstOrDefault() ?? "") ?? page;
                    var ctx = new SentenceCtx(entry, src);
                    if (entry.Status == SpecStatus.Unparsed)
                        ReadUnparsed(ctx, names, before);
                    else if (entry.Status == SpecStatus.Partial)
                        ReadRemainder(ctx);
                }
                before.Add(entry.Status != SpecStatus.Unparsed ? AurasOf(entry.Id) : MayApply.IsMatch(s) ? null : []);
            }
        }

        /// <summary>An unread sentence with one of these may put an aura on someone; any other is prose for the sentences after it.</summary>
        private static readonly Regex MayApply = new(
            @"\b(?:appl\w+|inflict\w*|grant\w*|gain\w*|giv\w+|becom\w+|effects?|auras?|(?:de)?buffs?|dots?|hots?|over\s+time|stacks?|stacking|increas\w+|reduc\w+|decreas\w+|lower\w*|stun\w*|curs\w+|enter\w*|summon\w*|poison\w*|burn\w*|bleed\w*)\b|%", Rx);

        /// <summary>Named auras with a duration of their own: a later "Effects last N seconds" would contradict it.</summary>
        private bool HasDuration(string aura) =>
            (skill?.Effects ?? spec.Effects).Concat(PendingList).SelectMany(Flatten)
            .Any(e => NameOf(e) is { } n && NameKey(n) == NameKey(aura) && (e is ApplyAura { Duration: not null } or OverTime { Duration: not null }));

        /// <summary>Named auras the sentence applies; an aura without a name is "" (it exists, but nothing can refer to it).</summary>
        private List<string> AurasOf(string sentenceId) =>
            (skill?.Effects ?? spec.Effects).Concat(PendingList).Where(e => e.SentenceIds.Count > 0 && e.SentenceIds[0] == sentenceId).SelectMany(Flatten)
            .Where(e => e is ApplyAura or OverTime).Select(e => NameOf(e) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private void ReadUnparsed(SentenceCtx ctx, HashSet<string> names, List<List<string>?> before)
        {
            var text = ctx.Entry.Text.Trim().TrimEnd('.', '!', ' ').TrimStart('*').Trim();
            if (text.StartsWith('(') && text.EndsWith(')') && text.IndexOf(')') == text.Length - 1)
                text = text[1..^1].Trim().TrimEnd('.');
            if (text.Length == 0)
                return;
            var r = Passive(ctx, text) ?? Detail(ctx, text, names, before) ?? Sentence(ctx, text);
            if (r == null || r.Effects.Count == 0)
                return;
            if (r.Unread.Count > 0)
                r.Effects.Add(new Unmodelled { Text = string.Join(" | ", r.Unread), SentenceIds = [ctx.Id] });
            PendingList.AddRange(r.Effects);
            Mark(ctx.Entry, r.Unread.Count == 0 ? SpecStatus.Mapped : SpecStatus.Partial, r.Kinds.ToArray());
        }

        /// <summary>
        /// A sentence round 1 read in part: when every clause it left is one round 2 knows, the sentence is mapped. Round 1's
        /// effects stay as they are, its <see cref="Unmodelled"/> note included: the simulator's report must go on saying
        /// that this part is not simulated until it reads <c>PendingEffects</c>.
        /// </summary>
        private void ReadRemainder(SentenceCtx ctx)
        {
            var note = (skill?.Effects ?? spec.Effects).OfType<Unmodelled>().FirstOrDefault(u => u.SentenceIds.Contains(ctx.Id));
            if (note == null)
                return;
            var effects = new List<SpecEffect>();
            var ks = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in note.Text.Split(" | "))
            {
                if (ClassifyRound2(part, IsPassive) is not EffectClause ec || Bind(ec.Make(ctx) with { SentenceIds = [ctx.Id] }) is not { } e)
                    return;
                effects.Add(e);
                ks.Add(ec.Kind);
            }
            PendingList.AddRange(effects);
            Mark(ctx.Entry, SpecStatus.Mapped, ks.ToArray());
        }

        /// <summary>A cooldown reset names a skill of the set, or the clause is not read.</summary>
        private SpecEffect? Bind(SpecEffect e) => e is not CooldownChange cd ? e
            : SkillNamed(cd.Skills[0]) is { } s ? cd with { Skills = [s.Name] } : null;

        /// <summary>"+10% haste.", "35% Physical Resistance", "Increase haste 30%": a passive that is only a stat list.</summary>
        private Reading? Passive(SentenceCtx ctx, string text)
        {
            if (!IsPassive || ctx.Entry.Field != "description")
                return null;
            var mods = new List<StatMod>();
            foreach (var part in Regex.Split(text, @"\s*,\s*(?:and\s+)?(?=[+\-]?\d)|\s+and\s+(?=[+\-]?\d)", Rx))
            {
                Match m;
                var sign = 1;
                if (!(m = PassiveShort.Match(part)).Success && !(m = PassiveVerbFirst.Match(part)).Success)
                {
                    if (!(m = PassiveShortNegative.Match(part)).Success)
                        return null;
                    sign = -1;
                }
                foreach (var (stat, value) in Stats(m.Groups["stats"].Value, sign * ParseNum(m.Groups["n"].Value)))
                    mods.Add(new StatMod { Stat = stat, Amount = ctx.M(value, "%") });
            }
            return new Reading([new ApplyAura { Name = skill!.Name, Target = SpecTarget.Self, StatMods = mods, Flags = [FlagPermanent], SentenceIds = [ctx.Id] }],
                [], [KindPassive]);
        }

        /// <summary>"Dragonburn lasts 8 seconds.", "Both effects stack to 5 and last 10 seconds.", "Stacks to 5."</summary>
        private Reading? Detail(SentenceCtx ctx, string text, HashSet<string> names, List<List<string>?> before)
        {
            List<string> auras;
            var perStack = false;
            string rest;
            var last = before.Count > 0 ? before[^1] : null;
            var m = DetailSubject.Match(text);
            var m0 = m;
            if (BareDetail.IsMatch(text))
            {
                if (last is not { Count: 1 }) return null;
                (auras, rest) = (last, text);
            }
            else if (!m.Success)
                return null;
            else
            {
                rest = m.Groups["rest"].Value;
                if (m.Groups["both"].Success || m.Groups["all"].Success)
                {
                    // Every sentence before must be read: an unread one may apply an aura these words include.
                    if (before.Count == 0 || before.Any(b => b == null)) return null;
                    auras = before.SelectMany(b => b!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (auras.Count == 0 || (m.Groups["both"].Success && auras.Count != 2)) return null;
                }
                else if (m.Groups["it"].Success || m.Groups["each"].Success)
                {
                    if (last is not { Count: 1 }) return null;
                    (auras, perStack) = (last, m.Groups["each"].Success);
                }
                else
                {
                    var name = m.Groups["name"].Value;
                    // An aura named after the skill of this very text ("Arcane Ward lasts for 15 seconds."): its duration and stacks only.
                    var own = NameKey(name) == NameKey(skill?.Name ?? "") && !IsPassive && Regex.IsMatch(rest, @"^(?:lasts?|stacks)\b[^,]*$", Rx);
                    if (!IsName(name) || !(own || names.Contains(NameKey(name)))) return null;
                    auras = [name];
                    if (m.Groups["name2"].Success)
                    {
                        var second = m.Groups["name2"].Value;
                        if (!IsName(second) || !names.Contains(NameKey(second))) return null;
                        auras.Add(second);
                    }
                }
            }
            if (auras.Any(a => a.Length == 0))
                return null;

            Magnitude? duration = null, max = null;
            bool? refreshes = null, stacks = null;
            var mods = new List<StatMod>();
            string? target = null;
            rest = Regex.Replace(rest, @"^also\s+", "", Rx);
            foreach (var part in Classify(Plain(rest)) is StatClause { Elided: false } ? [rest] : SplitDetail(rest))
            {
                if ((m = DetailLasts.Match(part)).Success && duration == null)
                    duration = ctx.M(ParseNum(m.Groups["d"].Value), "s");
                else if ((m = DetailStacks.Match(part)).Success && max == null && !perStack)
                    max = ctx.M(ParseNum(m.Groups["n"].Value), "stacks");
                else if ((m = DetailRule.Match(part)).Success)
                {
                    if (m.Groups["refresh"].Success) refreshes = true;
                    else if (m.Groups["norefresh"].Success || m.Groups["norefresh2"].Success) refreshes = false;
                    else stacks = false;
                }
                else if (Regex.IsMatch(part, @"^each\s+stack\s+lasts\b", Rx) && duration == null && DetailLasts.Match(part[(part.IndexOf("stack", StringComparison.OrdinalIgnoreCase) + 6)..]) is { Success: true } each)
                    duration = ctx.M(ParseNum(each.Groups["d"].Value), "s");
                else if (Classify(Plain(part)) is StatClause { ForWhom: null } st && auras.Count == 1 && (!st.Elided || mods.Count > 0))
                {
                    if (st.Elided)
                    {
                        if (st.Who != null || st.Duration != null) return null;
                        var sign = Math.Sign(mods[^1].Amount.Value ?? 1);
                        mods.AddRange(st.Mods.Select(x => new StatMod { Stat = x.Stat, Amount = ctx.M(sign * x.Value, "%"), PerStack = perStack || st.PerStack }));
                        continue;
                    }
                    var who = st.Who == Pronoun ? null : st.Who;
                    if (st.Who == Pronoun || (mods.Count > 0 && who != target) || (st.Duration != null && duration != null))
                        return null;
                    target = who;
                    if (st.Duration is { } sec) duration = ctx.M(sec, "s");
                    mods.AddRange(st.Mods.Select(x => new StatMod { Stat = x.Stat, Amount = ctx.M(x.Value, "%"), PerStack = perStack || st.PerStack }));
                }
                else
                    return null;
            }
            if (perStack && mods.Count == 0 && duration == null)
                return null;
            // Words such as "effects" or "it" only point at auras whose duration is still open.
            if (duration != null && (m0.Groups["both"].Success || m0.Groups["all"].Success || m0.Groups["it"].Success || BareDetail.IsMatch(text)) && auras.Any(HasDuration))
                return null;
            return new Reading([new AuraDetail
            {
                AuraNames = auras, Target = target, Duration = duration, MaxStacks = max, StatMods = mods, Refreshes = refreshes, Stacks = stacks, SentenceIds = [ctx.Id]
            }], [], [KindAuraDetail]);
        }

        /// <summary>A gate with everything it gates, or a plain list of clauses.</summary>
        private Reading? Sentence(SentenceCtx ctx, string text)
        {
            text = Regex.Replace(text, @"^(?:also|additionally|in\s+addition)\s*,?\s+(?=if\b|when\b|while\b|has\b)", "", Rx);
            Match m;
            if ((m = LeadCondition.Match(text)).Success || (m = AtCondition.Match(text)).Success)
            {
                var word = m.Groups["w"].Value.ToLowerInvariant();
                var when = Condition(m.Groups["cond"].Value, ctx, word is not ("" or "if" or "while"));
                return when == null ? null : Gate(ctx, when, m.Groups["body"].Value);
            }
            if ((m = OnCrit.Match(text)).Success)
                return Gate(ctx, new OnEvent { Event = "crit" }, m.Groups["body"].Value);
            if ((m = LeadChance.Match(text)).Success)
            {
                var chance = ctx.M(m.Groups["n"].Success ? ParseNum(m.Groups["n"].Value) : null, "%", m.Groups["tier"].Success ? m.Groups["tier"].Value.ToLowerInvariant() : null);
                return SingleStatement(m.Groups["body"].Value) ? Gate(ctx, new ProcChance { Percent = chance }, m.Groups["body"].Value) : null;
            }
            if ((m = MidCondition.Match(text)).Success)
            {
                var when = Condition(m.Groups["cond"].Value, ctx, eventTrigger: false);
                var body = m.Groups["body"].Value + ", " + m.Groups["rest"].Value;
                return when == null || !SingleStatement(body) ? null : Gate(ctx, when, body);
            }
            if ((m = TrailCondition.Match(text)).Success)
            {
                var when = Condition(m.Groups["cond"].Value, ctx, m.Groups["w"].Value.ToLowerInvariant() is not ("if" or "while"));
                return when == null || !SingleStatement(m.Groups["body"].Value) ? null : Gate(ctx, when, m.Groups["body"].Value);
            }
            var plain = Body(ctx, text, allowUnread: true);
            return plain?.Effects.SelectMany(Flatten).OfType<RecordedDamage>().Any(r => r.AuraName == ItAura) == true ? null : plain;
        }

        /// <summary>True when no later clause starts a statement of its own (the gate then covers the whole body).</summary>
        private static bool SingleStatement(string body) => !Separator.Split(body).Skip(1).Any(x => OwnStatement.IsMatch(x.Trim()));

        private Reading? Gate(SentenceCtx ctx, SpecPredicate when, string body)
        {
            var instead = Regex.IsMatch(body, @"\binstead\b", Rx);
            body = Regex.Replace(body, @",?\s*\binstead\b,?", "", Rx).Trim();
            if (Regex.IsMatch(body, @"\binstead\s+of\b", Rx))
                return null;
            var parts = Otherwise.Split(body);
            if (parts.Length > 2)
                return null;
            var then = GatedBody(ctx, when, parts[0]);
            if (then != null && then.Effects.SelectMany(Flatten).OfType<RecordedDamage>().Any(r => r.AuraName == ItAura))
            {
                if (when is not HasAura { AuraName: var recording } || then.Effects.Any(e => e is ConsumeStacks))
                    return null;
                then = then with { Effects = then.Effects.Select(e => e is RecordedDamage r ? r with { AuraName = recording } : e).ToList() };
            }
            var other = parts.Length == 2 ? Body(ctx, parts[1], allowUnread: false) : null;
            if (then == null || (parts.Length == 2 && other == null))
                return null;
            var ks = new HashSet<string>(then.Kinds.Concat(other?.Kinds ?? []), StringComparer.Ordinal)
            {
                when is ProcChance ? KindProc : when is OnEvent ? KindTrigger : KindCondition
            };
            return new Reading([new Conditional { When = when, Then = then.Effects, Else = other?.Effects ?? [], Instead = instead, SentenceIds = [ctx.Id] }], [], ks);
        }

        /// <summary>The body of a gate: "it is consumed to …" refers to the aura of the condition.</summary>
        private Reading? GatedBody(SentenceCtx ctx, SpecPredicate when, string body)
        {
            if (when is HasAura old && ItReplaced.Match(body) is { Success: true } r)
            {
                // The new aura stands where the old one was, unless its own text names another holder.
                if (Body(ctx, "applies " + r.Groups["new"].Value, allowUnread: false) is not { } put || put.Effects[0] is not ApplyAura { Name.Length: > 0 } aura)
                    return null;
                if (aura.Target == SpecTarget.Unstated)
                    put.Effects[0] = aura with { Target = old.On };
                put.Kinds.Add(KindRemove);
                return put with { Effects = put.Effects.Prepend(new RemoveAura { AuraName = old.AuraName, On = old.On, SentenceIds = [ctx.Id] }).ToList() };
            }
            var m = ItConsumed.Match(body);
            if (!m.Success)
                return Body(ctx, body, allowUnread: false);
            if (when is not HasAura h)
                return null;
            var rest = m.Groups["rest"].Success ? m.Groups["rest"].Value : m.Groups["rest2"].Success ? m.Groups["rest2"].Value.TrimStart(',', ' ') : null;
            var then = rest == null ? new Reading([], [], []) : Body(ctx, rest, allowUnread: false);
            if (then == null)
                return null;
            then.Kinds.Add(KindConsume);
            return then with { Effects = [new ConsumeStacks { AuraName = h.AuraName, On = h.On, Count = m.Groups["n"].Success ? ctx.M(ParseNum(m.Groups["n"].Value), "stacks") : null, Then = then.Effects, SentenceIds = [ctx.Id] }] };
        }

        /// <summary>
        /// A list of clauses with no gate. With <paramref name="allowUnread"/>, plain prose ("Strike your foe") may stay
        /// unread; text that holds a number, a gate or a round 2 word may not.
        /// </summary>
        private Reading? Body(SentenceCtx ctx, string text, bool allowUnread)
        {
            var m = ConsumeTo.Match(text);
            if (m.Success && ClassifyRound2(m.Groups["lead"].Value, IsPassive) is EffectClause { Kind: KindConsume } consume)
            {
                var rest = Body(ctx, m.Groups["rest"].Value, allowUnread: false);
                if (rest == null || consume.Make(ctx) is not ConsumeStacks c)
                    return null;
                rest.Kinds.Add(KindConsume);
                return rest with { Effects = [c with { Then = rest.Effects, SentenceIds = [ctx.Id] }] };
            }
            if (TwoAuras.IsMatch(text))
                return null;
            var segs = Segment(text, s => ClassifyRound2(s, IsPassive), SeparatorRound2);
            if (segs.All(x => x.Clause == null) || segs.Any(x => x.Clause is ChanceClause) && segs.Count > 1)
                return null;
            var read = ReadClauses(ctx, text, segs, [], round2: true);
            if (read.Effects.Count == 0 || read.Unread.Count > 0 && (!allowUnread || read.Unread.Any(NeedsReading)))
                return null;
            // "Summon Alteon and Sepulchure locked in battle": the rest may be part of the name.
            if (read.Unread.Count > 0 && read.Effects.Any(p => p.Effect is Summon))
                return null;
            // "Causes all foes within range to burst into flames, dealing moderate damage": the hit is on the enemies named.
            var prose = string.Join(" ", read.Unread);
            var onAll = EnemyNamedIn(prose) == SpecTarget.Enemies && !OneTarget.IsMatch(prose);
            // "Curse them with a Mark of Death, increasing the damage they take": the prose names the aura the clauses describe.
            if (read.Effects.Any(p => p.Draft is { Named: false }) && Regex.Matches(prose, "(?<!^)" + NameWord + @"(?:\s+(?:of|the)\s+" + NameWord + "|\\s+" + NameWord + ")*", RegexOptions.CultureInvariant)
                    .Any(m => IsName(m.Value)))
                return null;
            var effects = new List<SpecEffect>();
            foreach (var p in read.Effects)
            {
                if (p.Draft is { } d)
                {
                    // A permanent aura is a passive's; anything else without a holder says so.
                    d.Target ??= SpecTarget.Unstated;
                    effects.AddRange(Build(d));
                }
                else if (Bind(p.Effect!) is { } e)
                    effects.Add(onAll && e is DirectDamage { Target: SpecTarget.Target } hit ? hit with { Target = SpecTarget.Enemies } : e);
                else
                    return null;
            }
            return new Reading(effects, read.Unread, read.Kinds);
        }

        private static readonly Regex OneTarget = new(@"\b(?:your|the|an?)\s+(?:target|opponent|foe|enemy)\b", Rx);

        // A bare name is the rest of a list ("Consumes Flash, Revealed, Ichi, Ni, and San"), never prose.
        private static bool NeedsReading(string unread) =>
            Regex.Split(unread, @",\s*(?:and\s+)?|\s+and\s+|\s+stacks?\b").Any(x => IsName(x)) ||
            unread.Any(char.IsDigit) || Blockers.IsMatch(unread) || UnreadQualifier.IsMatch(unread) || OwnStatement.IsMatch(unread);
    }
}
