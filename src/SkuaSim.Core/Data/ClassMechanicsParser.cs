using System.Globalization;
using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

/// <summary>
/// Stage A2 (parsers round 1): reads the census sentences of <c>aqw_class_specs.json</c> into effects. Round 1 covers
/// stat auras (actives), passive stat lists, max stacks, DoT/HoT, mana (gains, restores, cost changes and the class
/// "gain mana when they:" lists) and stuns. Conditions, alternatives, stack consumption, procs other than a plain
/// "N% chance", summons and lifesteal are round 2 (A3): a sentence with such a marker is left <c>unparsed</c>.
///
/// Rules (Skeletron, data tiers): only what the sentence states. A sentence is <c>mapped</c> when every clause was read,
/// <c>partial</c> when some were (the rest is kept verbatim in an <see cref="Unmodelled"/> effect) and stays
/// <c>unparsed</c> otherwise; no sentence is dropped. Every number is a <see cref="Magnitude"/> with the wiki as source,
/// the page URL, the quoted sentence, the fetch date and the page hash. Unknown amounts stay null (Tier keeps relative
/// words such as "more"). The parser never reads the clock and walks specs, members and texts in file order, so the
/// same census and catalog always give the same file.
/// </summary>
public static partial class ClassMechanicsParser
{
    public const string Round = "A2 round 1";

    /// <summary>Coverage kinds (a sentence counts once under each kind it produced).</summary>
    public const string KindAura = "aura", KindPassive = "passive", KindStacks = "stacks", KindOverTime = "overTime",
        KindMana = "mana", KindStun = "stun";

    /// <summary>Flag on the aura of a passive: always on while the class is equipped.</summary>
    public const string FlagPermanent = "permanent";
    public const string FlagStun = "stun";

    /// <summary>ManaChange.Scaling tokens added by this parser (see <see cref="ManaChange.Scaling"/>).</summary>
    public const string ScalingManaConsumption = "manaConsumption";
    public const string ScalingDamageVsOwnHp = "damageVsOwnMaxHp";

    /// <summary>Reads every unparsed sentence of <paramref name="file"/>; the catalog gives each sentence's page (URL, date, hash).</summary>
    public static void Apply(ClassSpecsFile file, AqwClassCatalog catalog)
    {
        var records = new Dictionary<string, WikiClassRecord>(StringComparer.Ordinal);
        foreach (var r in catalog.Classes)
            records.TryAdd(r.Slug, r);

        var kinds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var spec in file.Specs)
        {
            var members = spec.Members.Select(m => records.GetValueOrDefault(m.Slug)).Where(r => r != null).Select(r => r!).ToList();
            if (members.Count == 0)
                continue;
            var classPlace = new PlaceParser(spec, null, spec.Sentences, records, kinds);
            foreach (var r in members)
            {
                classPlace.Text(r, "class-description", r.Description);
                classPlace.Text(r, "special-effects", r.SpecialEffects);
                foreach (var n in r.Notes)
                    classPlace.Text(r, "class-note", n);
            }
            for (var i = 0; i < spec.Skills.Count; i++)
            {
                var place = new PlaceParser(spec, spec.Skills[i], spec.Skills[i].Sentences, records, kinds);
                foreach (var r in members)
                {
                    var skills = ClassMechanicsCensus.OrderedSkills(r);
                    if (i >= skills.Count)
                        continue;
                    place.Text(r, "description", skills[i].Description);
                    foreach (var n in skills[i].Notes)
                        place.Text(r, "note", n);
                }
            }
            spec.Status = ClassMechanicsCensus.SpecStatusOf(spec);
        }

        var c = file.Census;
        c.ParsedBy = Round;
        c.EntriesByStatus.Clear();
        c.MappedByKind.Clear();
        c.PartialByKind.Clear();
        foreach (var s in file.Specs.SelectMany(s => s.Sentences.Concat(s.Skills.SelectMany(k => k.Sentences))))
        {
            c.EntriesByStatus[s.Status] = c.EntriesByStatus.GetValueOrDefault(s.Status) + 1;
            if (!kinds.TryGetValue(s.Id, out var ks))
                continue;
            var byKind = s.Status == SpecStatus.Mapped ? c.MappedByKind : s.Status == SpecStatus.Partial ? c.PartialByKind : null;
            if (byKind == null)
                continue;
            foreach (var k in ks)
                byKind[k] = byKind.GetValueOrDefault(k) + 1;
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Vocabulary
    // ------------------------------------------------------------------------------------------------------------

    private const RegexOptions Rx = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Stat phrases as the wiki writes them, longest first when matched.</summary>
    private static readonly (string Phrase, string Stat)[] StatWords =
    [
        ("haste", SpecStat.Haste),
        ("crit chance", SpecStat.Crit), ("critical chance", SpecStat.Crit), ("critical strike chance", SpecStat.Crit),
        ("critical hit chance", SpecStat.Crit), ("crit", SpecStat.Crit), ("critical strike", SpecStat.Crit), ("crit rate", SpecStat.Crit),
        ("crit damage", SpecStat.CritDamage), ("critical damage", SpecStat.CritDamage), ("critical strike damage", SpecStat.CritDamage),
        ("crit modifier", SpecStat.CritDamage), ("critical modifier", SpecStat.CritDamage), ("critical hit damage", SpecStat.CritDamage),
        ("hit chance", SpecStat.Hit), ("hit", SpecStat.Hit), ("accuracy", SpecStat.Hit),
        ("dodge", SpecStat.Dodge), ("dodge chance", SpecStat.Dodge), ("evasion", SpecStat.Dodge),
        ("outgoing damage", SpecStat.DamageOut), ("damage output", SpecStat.DamageOut), ("all damage done", SpecStat.DamageOut),
        ("all damage", SpecStat.DamageOut), ("damage dealt", SpecStat.DamageOut), ("damage done", SpecStat.DamageOut),
        ("damage", SpecStat.DamageOut), ("overall damage", SpecStat.DamageOut), ("all outgoing damage", SpecStat.DamageOut),
        ("damage taken", SpecStat.DamageIn), ("incoming damage", SpecStat.DamageIn), ("all incoming damage", SpecStat.DamageIn), ("all damage taken", SpecStat.DamageIn),
        ("damage received", SpecStat.DamageIn),
        ("damage resistance", SpecStat.AllResist), ("defense", SpecStat.AllResist), ("all resistance", SpecStat.AllResist), ("all resistances", SpecStat.AllResist),
        ("physical resistance", SpecStat.PhysicalResist), ("physical damage resistance", SpecStat.PhysicalResist),
        ("magical resistance", SpecStat.MagicalResist), ("magic resistance", SpecStat.MagicalResist),
        ("magical damage resistance", SpecStat.MagicalResist),
        ("outgoing physical damage", SpecStat.PhysicalDamageOut), ("physical damage", SpecStat.PhysicalDamageOut),
        ("outgoing magic damage", SpecStat.MagicalDamageOut), ("outgoing magical damage", SpecStat.MagicalDamageOut),
        ("magic damage", SpecStat.MagicalDamageOut), ("magical damage", SpecStat.MagicalDamageOut),
        ("damage over time", SpecStat.DotOut), ("dot damage", SpecStat.DotOut), ("dot power", SpecStat.DotOut), ("all dot damage", SpecStat.DotOut),
        ("healing", SpecStat.HealOut), ("healing output", SpecStat.HealOut), ("outgoing healing", SpecStat.HealOut),
        ("healing dealt", SpecStat.HealOut), ("healing power", SpecStat.HealOut), ("heal power", SpecStat.HealOut),
        ("healing received", SpecStat.HealIn), ("incoming healing", SpecStat.HealIn), ("heals received", SpecStat.HealIn),
        ("healing taken", SpecStat.HealIn),
        ("mana costs", SpecStat.ManaCost), ("mana cost", SpecStat.ManaCost),
        ("strength", SpecStat.Strength), ("str", SpecStat.Strength), ("intellect", SpecStat.Intellect), ("int", SpecStat.Intellect),
        ("dexterity", SpecStat.Dexterity), ("dex", SpecStat.Dexterity), ("endurance", SpecStat.Endurance), ("end", SpecStat.Endurance),
        ("wisdom", SpecStat.Wisdom), ("wis", SpecStat.Wisdom), ("luck", SpecStat.Luck), ("lck", SpecStat.Luck),
        ("attack power", SpecStat.AttackPower), ("spell power", SpecStat.SpellPower),
        ("max hp", SpecStat.MaxHp), ("maximum hp", SpecStat.MaxHp), ("max health", SpecStat.MaxHp), ("maximum health", SpecStat.MaxHp)
    ];

    private static readonly Dictionary<string, string> StatByPhrase =
        StatWords.ToDictionary(w => w.Phrase, w => w.Stat, StringComparer.OrdinalIgnoreCase);

    private static readonly string Stat =
        "(?:" + string.Join("|", StatWords.Select(w => w.Phrase).OrderByDescending(p => p.Length).ThenBy(p => p, StringComparer.Ordinal)
            .Select(p => Regex.Escape(p).Replace("\\ ", "\\s+"))) + ")";

    private static readonly Regex StatToken = new(@"\b" + Stat + @"\b", Rx);

    private static readonly string StatList =
        $@"(?<stats>{Stat}(?:(?:\s*,\s*(?:and\s+)?|\s+and\s+|\s*&\s*)(?:your\s+)?{Stat})*)";

    private const string Num = @"(?<n>\d+(?:,\d{3})*(?:\.\d+)?)";
    private const string Dur = @"(?<d>\d+(?:\.\d+)?)";

    private const string Who =
        @"(?<who>your\s+own\s+|the\s+caster'?s\s+|caster'?s\s+|your\s+target'?s\s+|the\s+target'?s\s+|target'?s\s+|the\s+enemy'?s\s+|enemy\s+|the\s+enemies'\s+|enemies'\s+|" +
        @"(?:(?:your|the)\s+)?(?:opponent|foe)'?s\s+|their\s+|its\s+|(?:you\s+and\s+)?(?:all\s+)?your\s+allies'\s+|all\s+allies'\s+|allies'\s+|your\s+)";

    private const string Tail =
        @"(?<tail>(?:\s+(?:for\s+\d+(?:\.\d+)?\s+seconds?|per\s+stack|for\s+each\s+stack|for\s+you\s+and\s+(?:all\s+)?(?:your\s+)?allies|" +
        @"for\s+(?:all\s+)?(?:your\s+)?allies|to\s+(?:all\s+)?(?:your\s+)?allies|for\s+the\s+caster|for\s+yourself))*)";

    private const string To =
        @"(?<to>the\s+caster|caster|yourself|you\s+and\s+(?:all\s+)?(?:your\s+)?allies|you|self|" +
        @"(?:the\s+|your\s+|enemy\s+|the\s+enemy\s+|the\s+primary\s+|the\s+first\s+|your\s+primary\s+)?target(?:\s+enemy)?|enemy\s+target|(?:the\s+|your\s+)?(?:opponent|foe)|all\s+targets(?:\s+hit)?|" +
        @"all\s+(?:nearby\s+)?allies|(?:your\s+)?allies|(?:all\s+|target\s+)?enemies|your\s+party|the\s+party)";

    private const string WhoObj =
        @"(?<who>them|it|him|her|the\s+target(?:\s+enemy)?|your\s+target|the\s+enemy|your\s+(?:opponent|oponent|foe|enemy)|" +
        @"the\s+(?:opponent|foe)|target|enemies|all\s+enemies|the\s+opponents|your\s+opponents|all\s+targets|your\s+targets|the\s+targets)";

    private static readonly Regex StatVerb = new(
        @"^(?:also\s+)?(?:which\s+|that\s+)?(?<verb>increas(?:e|es|ing)|rais(?:e|es|ing)|boost(?:s|ing)?|improv(?:e|es|ing)|reduc(?:e|es|ing)|decreas(?:e|es|ing)|lower(?:s|ing)?)\s+" +
        Who + "?" + StatList + By + Tail + "$", Rx);

    private static readonly Regex StatPassive = new(
        "^" + Who + "?" + StatList + @"\s+(?:(?:is|are)\s+)?(?<verb>increased|reduced|decreased|lowered|raised|boosted|improved)\s+(?:by\s+)?" + Num + "%" + Tail + "$", Rx);

    private static readonly Regex StatGrant = new(
        @"^(?:also\s+)?(?:grant(?:s|ing)?|giv(?:e|es|ing))\s+(?:(?<to>you\s+and\s+(?:all\s+)?(?:your\s+)?allies|you|yourself|the\s+caster|all\s+allies|(?:your\s+)?allies)\s+)?\+?" +
        Num + @"%\s+(?:more\s+|additional\s+|increased\s+|bonus\s+|extra\s+)?" + StatList + Tail + "$", Rx);

    private static readonly Regex DealMore = new(
        @"^(?:you\s+deal|deals?|dealing)\s+" + Num + @"%\s+(?:additional|more|increased|extra)\s+damage(?:\s+with\s+(?<kind>physical|magical|magic|all)\s+(?:attacks|skills|abilities))?" + Tail + "$", Rx);

    private static readonly Regex Aura = new(
        @"^(?:also\s+)?(?:appl(?:y|ies|ying)|inflict(?:s|ing)?|grant(?:s|ing)?|gain(?:s|ing)?|giv(?:e|es|ing))\s+(?<name>[^,]+?)(?:\s+(?:to|on)\s+" + To + @")?(?:\s+for\s+" + Dur + @"\s+seconds?)?$", Rx);

    private static readonly Regex StunVerb = new(
        @"^(?:also\s+)?stun(?:s|ning)?(?:\s+" + WhoObj + @")?(?:\s+for\s+" + Dur + @"\s*(?:seconds?|s))?$", Rx);

    private static readonly Regex StunNoun = new(@"^(?:an?\s+)?stun(?:\s+that\s+lasts)?\s+for\s+" + Dur + @"\s+seconds?$", Rx);

    private static readonly Regex Chance = new(@"^(?:also\s+)?(?:has|with|having)\s+an?\s+" + Num + @"%\s+chance\s+(?:to|of)\s+(?<rest>.+)$", Rx);

    private static readonly Regex OverTimeRx = new(
        @"^(?:also\s+)?(?:which\s+|that\s+)?(?:(?:appl(?:y|ies|ying)|inflict(?:s|ing)?|giv(?:e|es|ing)|deal(?:s|ing)?|cast(?:s|ing)?)\s+)?(?:an?\s+)?" +
        @"(?:(?<d1>\d+(?:\.\d+)?)[\s-]second\s+)?(?<tier>light|moderate|heavy|massive|small|large|strong|weak|minor|major)?\s*(?<self>self\s+)?" +
        @"(?<k>dot|hot|damage[\s-]over[\s-]time|heal[\s-]over[\s-]time)(?:\s*\((?:dot|hot)\))?(?:\s+effect)?" +
        @"(?:\s+that\s+ticks\s+(?:every\s+(?<t>\d+(?:\.\d+)?)\s+seconds?|every\s+second|once\s+(?:per|every)\s+second)|" +
        @"\s+(?:for|over|that\s+lasts(?:\s+for)?|lasting(?:\s+for)?)\s+" + Dur + @"\s+seconds?|\s+(?:to|on)\s+" + To + ")*$", Rx);

    /// <summary>A stat change whose verb is carried over from the clause before ("…by 10% and Crit Damage by 15%").</summary>
    private static readonly Regex StatElided = new("^" + Who + "?" + StatList + By + Tail + "$", Rx);

    /// <summary>"Physical and Magical Resistance" = "Physical Resistance and Magical Resistance" (classification only; quotes keep the text).</summary>
    private static readonly Regex SharedHead = new(@"\b(physical|magical|magic)\s+and\s+(physical|magical|magic)\s+(resistance|damage)\b", Rx);

    /// <summary>Unread text that qualifies the read clauses (a chance, a first-time trigger…): the sentence is left unparsed.</summary>
    private static readonly Regex UnreadQualifier = new(@"\b(?:chance\s+(?:to|of)|only|first|against|proportional|whenever|while\s+(?:you|they|in|the)|using|trigger\w*|each|every)\b", Rx);

    /// <summary>"their"/"its"/"them": resolved from the aura or target read before in the sentence, never guessed.</summary>
    private const string Pronoun = "pronoun";

    /// <summary>"Applies Touch of Doom and Touch of Death to…": which aura carries which change is round 2 (case-sensitive names).</summary>
    private static readonly Regex TwoAuras = new(@"\b[Aa]ppl(?:y|ies|ying)\s+[A-Z][^,]*?\s+and\s+[A-Z]", RegexOptions.CultureInvariant);

    /// <summary>The enemy a pronoun refers to when the sentence names only enemies ("Strike your opponent…, reducing their…").</summary>
    private static string? EnemyNamedIn(string sentence)
    {
        if (Regex.IsMatch(sentence, @"\b(?:all(?:y|ies)|party|friend\w*|them\s+all|you\s+and)\b", Rx))
            return null;
        if (Regex.IsMatch(sentence, @"\b(?:foes|enemies|opponents|targets)\b", Rx))
            return SpecTarget.Enemies;
        return Regex.IsMatch(sentence, @"\b(?:opponent|foe|enemy|target)\b", Rx) ? SpecTarget.Target : null;
    }

    private static readonly Regex NameStop = new(@"\b(?:damage|dot|hot|stacks?|chance|seconds?|for|to|by|and|your|effect)\b|%", Rx);

    private static readonly Regex HealOverTime = new(
        @"^(?:also\s+)?heal(?:s|ing)\s+(?<to>you\s+and\s+(?:all\s+)?(?:your\s+)?allies|you|yourself|them|the\s+target|(?:all\s+)?allies)\s+over\s+time(?:\s+for\s+" + Dur + @"\s+seconds?)?$", Rx);

    private static readonly Regex DurationRx = new(
        @"^(?:(?<lead>(?:(?:both|all|the)\s+)?(?:effects?|auras?|buffs?|debuffs?|it|this|each)\s+)?last(?:s|ing)?\s+(?:for\s+)?" + Dur + @"\s+seconds?|for\s+" + Dur + @"\s+seconds?)$", Rx);

    private static readonly Regex StacksRx = new(
        @"^(?:(?:and|which)\s+)?(?:stack(?:s|ing)?\s+(?:up\s+)?to\s+" + Num + @"(?:\s+times)?|up\s+to\s+" + Num + @"\s+(?:stacks|times)|stacks\s+" + Num + @"\s+times|max(?:imum)?\s+(?:of\s+)?" + Num + @"\s+stacks)$", Rx);

    private static readonly Regex ManaGain = new(
        @"^(?:also\s+)?(?:recover(?:s|ing)?|restor(?:e|es|ing)|regain(?:s|ing)?|gain(?:s|ing)?|return(?:s|ing)?|draw(?:s|ing)\s+in|grant(?:s|ing)?\s+you)\s+" +
        Num + @"\s+mana(?:\s+(?:for\s+yourself|to\s+you|to\s+the\s+caster))?(?:\s+(?<per>on\s+hit|per\s+hit|on\s+crit|on\s+critical\s+hits?))?$", Rx);

    private static readonly Regex ManaFull = new(
        @"^(?:also\s+)?(?:fully\s+(?:restor(?:e|es|ing)|recover(?:s|ing)?|replenish(?:es|ing)?)\s+(?:all\s+(?:of\s+)?)?your\s+mana|" +
        @"(?:recover(?:s|ing)?|restor(?:e|es|ing)|refill(?:s|ing)?|replenish(?:es|ing)?)\s+all\s+(?:of\s+)?your\s+mana|" +
        @"(?:restor(?:e|es|ing)|recover(?:s|ing)?)\s+your\s+mana\s+to\s+full)$", Rx);

    /// <summary>Round 2 territory: a sentence with one of these is left unparsed (conditions, alternatives, consumption, scaling).</summary>
    private static readonly Regex Blockers = new(
        @"\b(?:either|or|if|when|whenever|unless|otherwise|instead|after|upon|each\s+time|every\s+time|based\s+on|depending|depends|consum\w*|" +
        @"is\s+active|are\s+active|in\s+effect|afflicted|below|above|during|next|random\w*|one\s+of|doesn't\s+stack|does\s+not\s+stack|" +
        @"not\s+stack|refresh\w*|the\s+(?:lower|higher|more|less)|for\s+each\s+(?!stack)|per\s+(?!stack|hit\b|second\b)|until|except|summon\w*|" +
        @"lifesteal|steal\w*|cannot|can't|immune|block\w*|absorb\w*|shield|first\s+time)\b", Rx);

    // Mana lists: "<Class> gain(s) mana when (they):" then one bullet per way.
    private static readonly Regex ManaHeader = new(@"^(?:.+?\s+)?(?:re)?gains?\s+mana(?:\s+back)?\s+when(?:\s+they)?\s*:$", Rx);
    private static readonly Regex ItemStrike = new(
        @"^strike\s+an?\s+enemy\s+(?:in|on)\s+combat(?:\s*\(more\s+effectives?\s+on\s+crits(?<aa>\s+and\s+auto\s+attacks)?\))?\.?$", Rx);
    private static readonly Regex ItemStruck = new(@"^(?:are|is)\s+struck\s+by\s+an?\s+enemy\s+(?:in|on)\s+combat\.?$", Rx);
    private static readonly Regex ItemDodge = new(@"^dodge\s+(?:any|an)\s+attack(?<hp>\s*\(restores\s+hp\s+as\s+well\))?\.?$", Rx);
    private static readonly Regex ItemUse = new(@"^use\s+(?<skill>.+?)\s+\(restores\s+" + Num + @"\s+mana(?<mc>,\s+affected\s+by\s+mana\s+consumption)?\)\.?$", Rx);
    private static readonly Regex ItemStrikeWith = new(@"^strike\s+an?\s+enemy\s+with\s+(?<skill>.+?)\s+\(recovers\s+" + Num + @"\s+mana\)\.?$", Rx);
    private static readonly Regex ItemAmount = new(
        @"^the\s+amount\s+(?:of\s+mana\s+regained\s+)?(?:depends\s+on|is\s+based\s+on)\s+(?:the\s+)?(?:amount\s+of\s+)?damage\s+(?:done\s+)?relative\s+to\s+[*""“”]?their\s+own[*""“”]?\s+hp\s+total\.?$", Rx);
    private static readonly Regex AllHits = new(
        @"^(?:.+?\s+)?(?:re)?gains?\s+mana\s+from\s+all\s+hits\s+landed\s+in\s+combat(?<crit>,?\s+(?:and\s+)?(?:especially\s+on\s+(?:crits|critical\s+hits)|more\s+if\s+it'?s\s+a\s+critical\s+strike))?\.?$", Rx);
    private static readonly Regex StrikeOrStruck = new(
        @"^.+?\s+gains?\s+mana\s+when\s+they\s+strike\s+an?\s+enemy\s+in\s+combat(?<crit>\s+\(more\s+effective\s+on\s+crits\))?\s+or\s+are\s+struck\s+by\s+an?\s+enemy\s+in\s+combat\.?$", Rx);
    private static readonly Regex AutoAttackMana = new(@"^.+?\s+(?:re)?gains?\s+mana\s+each\s+time\s+they\s+auto\s+attack\.?$", Rx);
    private static readonly Regex StrikingMana = new(@"^.+?\s+(?:re)?gains?\s+mana\s+when\s+striking\s+an?\s+enemy\.?$", Rx);
    private static readonly Regex TwoSkillsMana = new(@"^.+?\s+(?:re)?gains?\s+" + Num + @"\s+mana\s+when\s+using\s+(?<a>.+?)\s+or\s+(?<b>.+?)\.?$", Rx);
    private static readonly Regex FullOnSkill = new(@"^.+?\s+fully\s+restores?\s+their\s+mana\s+upon\s+using\s+(?:the\s+)?(?<skill>.+?)\.?$", Rx);
    private static readonly Regex SkillManaOnHit = new(
        @"^.+?\s+(?:re)?gains?\s+" + Num + @"\s+mana\s+(?:when\s+they\s+strike\s+a\s+target\s+with|each\s+time\s+they)\s+(?<skill>.+?)(?:\s+an\s+enemy)?(?<mc>\s+\(affected\s+by\s+mana\s+consumption\))?\.?$", Rx);
    private static readonly Regex DodgeRestore = new(@"^they\s+restore\s+hp\s+and\s+mana\s+when\s+dodging\.?$", Rx);

    private static readonly Regex Separator = new(
        @",\s+(?:and\s+|while\s+(?:also\s+)?|but\s+)?|\s+(?:and|while(?:\s+also)?|but|plus)\s+", Rx);


    // ------------------------------------------------------------------------------------------------------------
    // Clauses (context free) and their application (with the sentence/text context)
    // ------------------------------------------------------------------------------------------------------------

    private abstract record Clause
    {
        /// <summary>"you and up to N allies" (round 2 only).</summary>
        public double? MaxAllies { get; init; }
    }
    private sealed record StatClause(List<(string Stat, double Value)> Mods, string? Who, double? Duration, bool PerStack, string? ForWhom,
        bool Elided = false) : Clause;
    private sealed record AuraClause(string Name, string? To, double? Duration, double? Stacks = null) : Clause;
    private sealed record StunClause(string? Who, double? Duration) : Clause;
    private sealed record OverTimeClause(string Kind, string? Tier, double? Duration, double? Tick, string? To) : Clause;
    private sealed record DurationClause(double Seconds, bool Lead) : Clause;
    private sealed record StacksClause(double Count) : Clause;
    private sealed record ManaClause(double? Amount, string Unit, string Per) : Clause;
    private sealed record ChanceClause(double Percent, Clause Inner) : Clause;

    private static double ParseNum(string s) => double.Parse(s.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static string? WhoToken(string? who)
    {
        if (string.IsNullOrWhiteSpace(who)) return null;
        var w = Regex.Replace(who.Trim().ToLowerInvariant(), @"\s+", " ");
        if (w is "their" or "its" or "them" or "it") return Pronoun;
        if (w is "your" or "your own" or "you" or "yourself" or "self" or "the caster" or "caster" or "the caster's" or "caster's" or "casters" or "the casters") return SpecTarget.Self;
        if (w.Contains("allies", StringComparison.Ordinal))
            return w.StartsWith("you", StringComparison.Ordinal) ? SpecTarget.Party : SpecTarget.Allies;
        if (w.Contains("party", StringComparison.Ordinal)) return SpecTarget.Party;
        if (w.Contains("enemies", StringComparison.Ordinal) || w.Contains("opponents", StringComparison.Ordinal) ||
            w.Contains("targets", StringComparison.Ordinal)) return SpecTarget.Enemies;
        return SpecTarget.Target;
    }

    private static List<(string, double)> Stats(string stats, double value) =>
        StatToken.Matches(stats).Select(m => (StatByPhrase[Regex.Replace(m.Value, @"\s+", " ")], value)).ToList();

    private static (double? Duration, bool PerStack, string? ForWhom) ParseTail(string tail)
    {
        var d = Regex.Match(tail, @"for\s+(\d+(?:\.\d+)?)\s+seconds?", Rx);
        var forWhom = Regex.Match(tail, @"(?:for|to)\s+(you\s+and\s+(?:all\s+)?(?:your\s+)?allies|(?:all\s+)?(?:your\s+)?allies|the\s+caster|yourself)", Rx);
        return (d.Success ? ParseNum(d.Groups[1].Value) : null,
                Regex.IsMatch(tail, @"per\s+stack|for\s+each\s+stack", Rx),
                forWhom.Success ? WhoToken(forWhom.Groups[1].Value) : null);
    }

    private static Clause? Classify(string seg)
    {
        seg = SharedHead.Replace(seg, "$1 $3 and $2 $3");
        Match m;
        if ((m = StatElided.Match(seg)).Success && !Regex.IsMatch(seg, @"^(?:also\s+)?(?:which\s+|that\s+)?(?:increas|rais|boost|improv|reduc|decreas|lower)", Rx))
        {
            var (d, perStack, forWhom) = ParseTail(m.Groups["tail"].Value);
            return new StatClause(Stats(m.Groups["stats"].Value, ParseNum(m.Groups["n"].Value)), WhoToken(m.Groups["who"].Value), d, perStack, forWhom, Elided: true);
        }
        if ((m = StatVerb.Match(seg)).Success || (m = StatPassive.Match(seg)).Success)
        {
            var verb = m.Groups["verb"].Value.ToLowerInvariant();
            var sign = verb.StartsWith("reduc", StringComparison.Ordinal) || verb.StartsWith("decreas", StringComparison.Ordinal) ||
                       verb.StartsWith("lower", StringComparison.Ordinal) ? -1 : 1;
            var (d, perStack, forWhom) = ParseTail(m.Groups["tail"].Value);
            return new StatClause(Stats(m.Groups["stats"].Value, sign * ParseNum(m.Groups["n"].Value)),
                WhoToken(m.Groups["who"].Value), d, perStack, forWhom);
        }
        if ((m = StatGrant.Match(seg)).Success)
        {
            var (d, perStack, forWhom) = ParseTail(m.Groups["tail"].Value);
            return new StatClause(Stats(m.Groups["stats"].Value, ParseNum(m.Groups["n"].Value)), WhoToken(m.Groups["to"].Value), d, perStack, forWhom);
        }
        if ((m = DealMore.Match(seg)).Success)
        {
            var kind = m.Groups["kind"].Value.ToLowerInvariant();
            var stat = kind == "physical" ? SpecStat.PhysicalDamageOut : kind is "magical" or "magic" ? SpecStat.MagicalDamageOut : SpecStat.DamageOut;
            var (d, perStack, forWhom) = ParseTail(m.Groups["tail"].Value);
            return new StatClause([(stat, ParseNum(m.Groups["n"].Value))], SpecTarget.Self, d, perStack, forWhom);
        }
        if ((m = OverTimeRx.Match(seg)).Success && !Regex.IsMatch(seg, @"^(?:dot|hot|damage\s+over\s+time|heal\s+over\s+time)$", Rx))
        {
            var k = m.Groups["k"].Value.ToLowerInvariant();
            var kind = k.StartsWith("hot", StringComparison.Ordinal) || k.StartsWith("heal", StringComparison.Ordinal) ? "hot" : "dot";
            double? d = m.Groups["d"].Success ? ParseNum(m.Groups["d"].Value) : m.Groups["d1"].Success ? ParseNum(m.Groups["d1"].Value) : null;
            double? tick = m.Groups["t"].Success ? ParseNum(m.Groups["t"].Value) :
                Regex.IsMatch(seg, @"every\s+second|once\s+(?:per|every)\s+second", Rx) ? 1 : null;
            var to = m.Groups["self"].Success ? SpecTarget.Self : WhoToken(m.Groups["to"].Value);
            return new OverTimeClause(kind, m.Groups["tier"].Success ? m.Groups["tier"].Value.ToLowerInvariant() : null, d, tick, to);
        }
        if ((m = HealOverTime.Match(seg)).Success)
        {
            var to = m.Groups["to"].Value.Trim().ToLowerInvariant();
            return new OverTimeClause("hot", null, m.Groups["d"].Success ? ParseNum(m.Groups["d"].Value) : null, null,
                to == "them" ? null : WhoToken(to));
        }
        if ((m = StunVerb.Match(seg)).Success)
            return new StunClause(WhoToken(m.Groups["who"].Value) ?? SpecTarget.Target, m.Groups["d"].Success ? ParseNum(m.Groups["d"].Value) : null);
        if ((m = StunNoun.Match(seg)).Success)
            return new StunClause(null, ParseNum(m.Groups["d"].Value));
        if ((m = DurationRx.Match(seg)).Success)
            return new DurationClause(ParseNum(m.Groups["d"].Value), m.Groups["lead"].Success || seg.TrimStart().StartsWith("last", StringComparison.OrdinalIgnoreCase));
        if ((m = StacksRx.Match(seg)).Success)
            return new StacksClause(ParseNum(m.Groups["n"].Value));
        if ((m = ManaGain.Match(seg)).Success)
        {
            var per = m.Groups["per"].Value.ToLowerInvariant();
            return new ManaClause(ParseNum(m.Groups["n"].Value), "mana", per.Contains("crit", StringComparison.Ordinal) ? "crit" : per.Length > 0 ? "hit" : "cast");
        }
        if (ManaFull.IsMatch(seg))
            return new ManaClause(100, "%", "cast");
        if ((m = Chance.Match(seg)).Success)
        {
            var inner = Classify(m.Groups["rest"].Value);
            return inner is null or ChanceClause or DurationClause or StacksClause ? null : new ChanceClause(ParseNum(m.Groups["n"].Value), inner);
        }
        if ((m = Aura.Match(seg)).Success)
        {
            var name = m.Groups["name"].Value.Trim();
            if (name.Length == 0 || !char.IsUpper(name[0]) || Regex.IsMatch(name, @"^(?:a|an|the|all|your)\s", Rx) ||
                NameStop.IsMatch(name) || name.Any(char.IsDigit))
                return null;
            return new AuraClause(name, WhoToken(m.Groups["to"].Value), m.Groups["d"].Success ? ParseNum(m.Groups["d"].Value) : null);
        }
        return null;
    }

    /// <summary>
    /// Splits a sentence into clauses at ", " / " and " / " while " / " but " (outside brackets) and picks the
    /// segmentation that reads the most text, then the fewest clauses (so "Haste and Dodge" stays one stat list).
    /// </summary>
    private static List<(string Text, Clause? Clause)> Segment(string sentence, Func<string, Clause?>? classify = null, Regex? separator = null)
    {
        classify ??= Classify;
        var seps = new List<(int Start, int End)>();
        foreach (Match m in (separator ?? Separator).Matches(sentence))
        {
            var before = sentence[..m.Index];
            if (before.Count(c => c == '(') > before.Count(c => c == ')'))
                continue;
            seps.Add((m.Index, m.Index + m.Length));
        }
        if (seps.Count > 16)
            seps = [];
        var n = seps.Count + 1; // boundaries 0..n
        int StartOf(int b) => b == 0 ? 0 : seps[b - 1].End;
        int EndOf(int b) => b == n ? sentence.Length : seps[b - 1].Start;
        var cache = new Dictionary<(int, int), Clause?>();
        Clause? Seg(int i, int j)
        {
            if (!cache.TryGetValue((i, j), out var c))
                cache[(i, j)] = c = classify(sentence[StartOf(i)..EndOf(j)].Trim());
            return c;
        }
        var best = new (int Read, int Count, int Prev)[n + 1];
        for (var j = 1; j <= n; j++)
        {
            best[j] = (-1, int.MaxValue, -1);
            for (var i = 0; i < j; i++)
            {
                var len = Seg(i, j) != null ? EndOf(j) - StartOf(i) : 0;
                var cand = (best[i].Read + len, best[i].Count + 1);
                if (i > 0 && best[i].Read < 0) continue;
                var read = i == 0 ? len : cand.Item1;
                var count = i == 0 ? 1 : cand.Item2;
                if (read > best[j].Read || (read == best[j].Read && count < best[j].Count))
                    best[j] = (read, count, i);
            }
        }
        var result = new List<(string, Clause?)>();
        for (var j = n; j > 0; j = best[j].Prev)
        {
            var i = best[j].Prev;
            result.Add((sentence[StartOf(i)..EndOf(j)].Trim(), Seg(i, j)));
        }
        result.Reverse();
        return result;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Per place (class level or one skill): texts in page order, with the context of the text being read
    // ------------------------------------------------------------------------------------------------------------

    private sealed class AuraDraft
    {
        public string Name = "";
        public string? Target;
        public Magnitude? Duration;
        public Magnitude? MaxStacks;
        public Magnitude? PerApplication;
        public Magnitude? MaxAllies;
        public readonly List<StatMod> Mods = new();
        public readonly List<string> Flags = new();
        public readonly List<string> Ids = new();
        public Magnitude? Chance;
        public OverTimeClause? Ot;
        public Magnitude? OtTier, OtTick;
        public bool Named;
    }

    private sealed class Pending
    {
        public AuraDraft? Draft;
        public SpecEffect? Effect;
        public SkillSpec? Skill;
        public bool ManaListItem;
    }

    /// <summary>One sentence being read, with the page its values cite.</summary>
    private sealed class SentenceCtx(SpecSentence entry, WikiClassRecord page)
    {
        public SpecSentence Entry { get; } = entry;
        public string Id => Entry.Id;

        public Magnitude M(double? value, string? unit, string? tier = null) => new()
        {
            Value = value, Unit = unit, Tier = tier, Source = SpecSource.Wiki, Url = page.Url, Quote = Entry.Text,
            RetrievedUtc = page.FetchedUtc, PageSha = page.ContentSha256
        };
    }

    private sealed partial class PlaceParser(ClassSpec spec, SkillSpec? skill, List<SpecSentence> sentences,
        Dictionary<string, WikiClassRecord> records, Dictionary<string, HashSet<string>> kinds)
    {
        private readonly Dictionary<string, SpecSentence> _byKey =
            sentences.GroupBy(s => s.Field + "\n" + s.Text, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        private readonly HashSet<string> _done = new(StringComparer.Ordinal);

        private bool IsPassive => skill?.Kind == "passive";

        public void Text(WikiClassRecord page, string field, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            var pending = new List<Pending>();
            var textDrafts = new List<AuraDraft>();
            SpecSentence? listHeader = null;
            var listItems = new List<Pending>();
            foreach (var s in ClassMechanicsCensus.SplitSentences(text))
            {
                if (!_byKey.TryGetValue(field + "\n" + s, out var entry) || !_done.Add(entry.Id) || entry.Status != SpecStatus.Unparsed)
                {
                    // A list item another page of the set already read (same text): this page's header cites it too.
                    if (entry != null && listHeader != null && entry.Status == SpecStatus.Mapped &&
                        kinds.TryGetValue(entry.Id, out var ks) && ks.Contains(KindMana) && CiteAlso(entry.Id, listHeader.Id, pending))
                        Mark(listHeader, SpecStatus.Mapped, KindMana);
                    else
                        listHeader = null;
                    continue;
                }
                // The sentence's own page (the first page listing it) gives URL, date and hash.
                var src = records.GetValueOrDefault(entry.Pages.FirstOrDefault() ?? "") ?? page;
                var ctx = new SentenceCtx(entry, src);

                if (skill == null && ManaHeader.IsMatch(s))
                {
                    listHeader = entry;
                    listItems = new List<Pending>();
                    continue;
                }
                if (listHeader != null)
                {
                    // An item the parser cannot read stays unparsed; the list goes on ("Land the first strike on combat.").
                    ListItem(ctx, listHeader, listItems, pending);
                    continue;
                }
                var before = pending.Count;
                if (skill == null && ClassManaSentence(ctx, pending))
                {
                    // "X gain mana from all hits…" works like a list header: "The amount depends on…" after it scales it.
                    listHeader = entry;
                    listItems = pending.Skip(before).Where(p => p.ManaListItem).ToList();
                    continue;
                }
                ParseSentence(ctx, pending, textDrafts);
            }
            foreach (var p in pending)
                Emit(p);
        }

        private void Mark(SpecSentence s, string status, params string[] ks)
        {
            s.Status = status;
            if (!kinds.TryGetValue(s.Id, out var set))
                kinds[s.Id] = set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var k in ks)
                set.Add(k);
        }

        private SkillSpec? SkillNamed(string name)
        {
            static string Key(string x) => new(x.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
            var k = Key(name);
            var hits = spec.Skills.Where(s => Key(s.Name) == k).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }

        // ---- class mana lists -------------------------------------------------------------------------------------

        private bool ListItem(SentenceCtx ctx, SpecSentence header, List<Pending> items, List<Pending> pending)
        {
            var s = ctx.Entry.Text;
            var ids = new List<string> { header.Id, ctx.Id };
            var added = new List<Pending>();
            Match m;
            if ((m = ItemStrike.Match(s)).Success)
            {
                added.Add(Item(new ManaChange { Per = "hit", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
                if (s.Contains("crit", StringComparison.OrdinalIgnoreCase))
                    added.Add(Item(new ManaChange { Per = "crit", Amount = ctx.M(null, "mana", "more"), SentenceIds = ids }));
                if (m.Groups["aa"].Success)
                    added.Add(Item(new ManaChange { Per = "autoAttack", Amount = ctx.M(null, "mana", "more"), SentenceIds = ids }));
            }
            else if (ItemStruck.IsMatch(s))
                added.Add(Item(new ManaChange { Per = "damaged", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
            else if ((m = ItemDodge.Match(s)).Success)
            {
                added.Add(Item(new ManaChange { Per = "dodge", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
                if (m.Groups["hp"].Success)
                    added.Add(new Pending { Effect = DodgeHeal(ctx, ids) });
            }
            else if ((m = ItemUse.Match(s)).Success || (m = ItemStrikeWith.Match(s)).Success)
            {
                var target = SkillNamed(m.Groups["skill"].Value);
                if (target == null)
                    return false;
                added.Add(new Pending
                {
                    Skill = target,
                    Effect = new ManaChange
                    {
                        Per = s.StartsWith("use", StringComparison.OrdinalIgnoreCase) ? "cast" : "hit",
                        Amount = ctx.M(ParseNum(m.Groups["n"].Value), "mana"),
                        Scaling = m.Groups["mc"].Success ? ScalingManaConsumption : "none",
                        SentenceIds = ids
                    }
                });
            }
            else if (ItemAmount.IsMatch(s) && items.Count > 0)
            {
                foreach (var p in items)
                    if (p.Effect is ManaChange mc && mc.Per is "hit" or "crit" or "damaged" or "autoAttack" or "dodge")
                        p.Effect = mc with { Scaling = ScalingDamageVsOwnHp, SentenceIds = mc.SentenceIds.Append(ctx.Id).ToList() };
                Mark(ctx.Entry, SpecStatus.Mapped, KindMana);
                return true;
            }
            else
                return false;

            items.AddRange(added.Where(p => p.ManaListItem));
            pending.AddRange(added);
            Mark(ctx.Entry, SpecStatus.Mapped, KindMana);
            Mark(header, SpecStatus.Mapped, KindMana);
            return true;
        }

        private static Pending Item(ManaChange mc) => new() { Effect = mc, ManaListItem = true };

        /// <summary>Adds <paramref name="extraId"/> to the sentence ids of every effect already read from <paramref name="itemId"/>.</summary>
        private bool CiteAlso(string itemId, string extraId, List<Pending> pending)
        {
            SpecEffect With(SpecEffect e) => e.SentenceIds.Contains(extraId) ? e : e with { SentenceIds = e.SentenceIds.Append(extraId).ToList() };
            var found = false;
            foreach (var p in pending)
                if (p.Effect != null && p.Effect.SentenceIds.Contains(itemId)) { p.Effect = With(p.Effect); found = true; }
            foreach (var list in spec.Skills.Select(k => k.Effects).Prepend(spec.Effects))
                for (var i = 0; i < list.Count; i++)
                    if (list[i].SentenceIds.Contains(itemId)) { list[i] = With(list[i]); found = true; }
            return found;
        }

        private static Conditional DodgeHeal(SentenceCtx ctx, List<string> ids) => new()
        {
            When = new OnEvent { Event = "dodge" },
            Then = [new DirectHeal { Target = SpecTarget.Self, Percent = ctx.M(null, "%"), SentenceIds = ids }],
            SentenceIds = ids
        };

        private bool ClassManaSentence(SentenceCtx ctx, List<Pending> pending)
        {
            var s = ctx.Entry.Text;
            var ids = new List<string> { ctx.Id };
            Match m;
            if ((m = AllHits.Match(s)).Success || (m = StrikeOrStruck.Match(s)).Success)
            {
                pending.Add(Item(new ManaChange { Per = "hit", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
                if (m.Groups["crit"].Success)
                    pending.Add(Item(new ManaChange { Per = "crit", Amount = ctx.M(null, "mana", "more"), SentenceIds = ids }));
                if (s.Contains("struck", StringComparison.OrdinalIgnoreCase))
                    pending.Add(Item(new ManaChange { Per = "damaged", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
            }
            else if (AutoAttackMana.IsMatch(s))
                pending.Add(Item(new ManaChange { Per = "autoAttack", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
            else if (StrikingMana.IsMatch(s))
                pending.Add(Item(new ManaChange { Per = "hit", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
            else if ((m = TwoSkillsMana.Match(s)).Success && SkillNamed(m.Groups["a"].Value) is { } sa && SkillNamed(m.Groups["b"].Value) is { } sb)
            {
                foreach (var k in new[] { sa, sb })
                    pending.Add(new Pending { Skill = k, Effect = new ManaChange { Per = "cast", Amount = ctx.M(ParseNum(m.Groups["n"].Value), "mana"), SentenceIds = ids } });
            }
            else if ((m = FullOnSkill.Match(s)).Success && SkillNamed(m.Groups["skill"].Value) is { } full)
                pending.Add(new Pending { Skill = full, Effect = new ManaChange { Per = "cast", Amount = ctx.M(100, "%"), SentenceIds = ids } });
            else if (DodgeRestore.IsMatch(s))
            {
                pending.Add(Item(new ManaChange { Per = "dodge", Amount = ctx.M(null, "mana"), SentenceIds = ids }));
                pending.Add(new Pending { Effect = DodgeHeal(ctx, ids) });
            }
            else if ((m = SkillManaOnHit.Match(s)).Success && SkillNamed(m.Groups["skill"].Value) is { } target)
            {
                pending.Add(new Pending
                {
                    Skill = target,
                    Effect = new ManaChange
                    {
                        Per = "hit", Amount = ctx.M(ParseNum(m.Groups["n"].Value), "mana"),
                        Scaling = m.Groups["mc"].Success ? ScalingManaConsumption : "none", SentenceIds = ids
                    }
                });
            }
            else
                return false;
            Mark(ctx.Entry, SpecStatus.Mapped, KindMana);
            return true;
        }

        // ---- general sentences ------------------------------------------------------------------------------------

        private void ParseSentence(SentenceCtx ctx, List<Pending> pending, List<AuraDraft> textDrafts)
        {
            var text = ctx.Entry.Text.Trim().TrimEnd('.', '!', ' ');
            if (text.Length == 0 || Blockers.IsMatch(text) || TwoAuras.IsMatch(text))
                return;
            var segs = Segment(text);
            if (segs.All(x => x.Clause == null))
                return;
            var read = ReadClauses(ctx, text, segs, textDrafts, round2: false);
            if (read.Effects.Count == 0 && !read.Merged && !textDrafts.Any(d => d.Ids.Contains(ctx.Id)))
                return;
            // Unread text that gates what was read ("with a 20% chance to make your target Flinch, stunning them"): reading
            // the rest alone would state an effect the page does not give unconditionally, so the sentence waits for round 2.
            if (read.Unread.Any(u => UnreadQualifier.IsMatch(u)) && read.Effects.Count > 0)
                return;
            if (read.Unread.Count > 0)
                read.Effects.Add(new Pending { Effect = new Unmodelled { Text = string.Join(" | ", read.Unread), SentenceIds = [ctx.Id] } });
            Mark(ctx.Entry, read.Unread.Count == 0 ? SpecStatus.Mapped : SpecStatus.Partial, read.Kinds.ToArray());
            textDrafts.AddRange(read.Drafts);
            pending.AddRange(read.Effects);
        }

        private sealed record ClauseReading(List<Pending> Effects, List<string> Unread, HashSet<string> Kinds, List<AuraDraft> Drafts, bool Merged);

        /// <summary>
        /// Applies the clauses of one sentence in order. Round 2 (stage A3) also takes the clauses of
        /// <c>ClassMechanicsParser.Round2.cs</c>, keeps an aura whose holder is not stated (the caller marks it) and never
        /// touches the effects round 1 wrote.
        /// </summary>
        private ClauseReading ReadClauses(SentenceCtx ctx, string text, List<(string Text, Clause? Clause)> segs, List<AuraDraft> textDrafts, bool round2)
        {
            var allScope = Regex.IsMatch(text, @"^(?:all|both)\b", Rx);
            var deferred = new List<(DurationClause Clause, string Text)>();
            var sentenceDrafts = new List<AuraDraft>();
            var sentenceKinds = new HashSet<string>(StringComparer.Ordinal);
            var unread = new List<string>();
            var effects = new List<Pending>();
            var draftSegs = new Dictionary<AuraDraft, List<string>>();
            AuraDraft? current = null;
            string? lastTarget = null;
            var lastSign = 0;
            var listStart = 0; // the first stat of the verb that is being read
            var merged = false;

            AuraDraft NewDraft(string name, string? target, bool named)
            {
                var d = new AuraDraft { Name = name, Target = target, Named = named };
                d.Ids.Add(ctx.Id);
                if (IsPassive && !named)
                {
                    d.Name = skill!.Name;
                    d.Target ??= SpecTarget.Self;
                    d.Flags.Add(FlagPermanent);
                }
                sentenceDrafts.Add(d);
                effects.Add(new Pending { Draft = d });
                draftSegs[d] = new List<string>();
                return d;
            }

            bool Apply(Clause clause, string segText, Magnitude? chance)
            {
                switch (clause)
                {
                    case StatClause st:
                    {
                        var target = st.ForWhom ?? st.Who;
                        if (target == Pronoun)
                            target = current?.Target ?? lastTarget ?? EnemyNamedIn(text);
                        if (IsPassive) target ??= SpecTarget.Self;
                        if (target == null && current != null) target = current.Target;
                        target ??= lastTarget;
                        if (target == null && current == null)
                            return false;
                        if (st.Elided && lastSign == 0)
                            return false;
                        var d = current != null && chance == null && (current.Target == null || target == null || current.Target == target)
                            ? current : NewDraft("", target, false);
                        d.Target ??= target;
                        if (st.Duration is { } sec)
                        {
                            d.Duration ??= ctx.M(sec, "s");
                            d.Flags.Remove(FlagPermanent); // a timed effect of a passive is triggered, not always on
                        }
                        // "reducing A by 5%, and B by 10% per stack": one list of one aura, so its end counts for all of it.
                        if (st is { Elided: true, PerStack: true })
                            for (var i = Math.Min(listStart, d.Mods.Count); i < d.Mods.Count; i++)
                                d.Mods[i] = d.Mods[i] with { PerStack = true };
                        else if (!st.Elided)
                            listStart = d.Mods.Count;
                        foreach (var (stat, value) in st.Mods)
                            d.Mods.Add(new StatMod { Stat = stat, Amount = ctx.M(st.Elided ? lastSign * value : value, "%"), PerStack = st.PerStack });
                        if (!st.Elided && st.Mods.Count > 0) lastSign = Math.Sign(st.Mods[0].Value);
                        if (chance != null) d.Chance = chance;
                        current = d;
                        lastTarget = d.Target ?? lastTarget;
                        draftSegs[d].Add(segText);
                        sentenceKinds.Add(IsPassive ? KindPassive : KindAura);
                        if (st.Mods.Any(x => x.Stat == SpecStat.ManaCost)) sentenceKinds.Add(KindMana);
                        if (st.PerStack) sentenceKinds.Add(KindStacks);
                        return true;
                    }
                    case AuraClause au:
                    {
                        var d = NewDraft(au.Name, au.To, true);
                        if (au.Duration is { } sec) d.Duration = ctx.M(sec, "s");
                        if (au.Stacks is { } perUse) d.PerApplication = ctx.M(perUse, "stacks");
                        if (chance != null) d.Chance = chance;
                        current = d;
                        if (d.Target != null) lastTarget = d.Target;
                        draftSegs[d].Add(segText);
                        sentenceKinds.Add(KindAura);
                        return true;
                    }
                    case StunClause sc:
                    {
                        if (IsPassive) return false; // a passive does not stun by itself; round 2 reads its trigger
                        if (sc.Who == Pronoun)
                            sc = sc with { Who = current?.Target ?? lastTarget ?? SpecTarget.Target };
                        // The stun joins a named aura only when it is that aura ("Applies Aghast, stunning the target"):
                        // an aura that already changes stats or ticks keeps its own target and the stun becomes its own effect.
                        var attach = current is { Named: true, Ot: null } c && c.Mods.Count == 0 && chance == null && !c.Flags.Contains(FlagStun) &&
                                     (sc.Who == null || c.Target == null || c.Target == sc.Who || c.Target == SpecTarget.Enemies) &&
                                     c.Target is not (SpecTarget.Self or SpecTarget.Party or SpecTarget.Allies);
                        var d = attach ? current! : NewDraft("", sc.Who ?? SpecTarget.Target, false);
                        d.Target ??= sc.Who ?? SpecTarget.Target;
                        d.Flags.Add(FlagStun);
                        if (sc.Duration is { } sec) d.Duration ??= ctx.M(sec, "s");
                        if (chance != null) d.Chance = chance;
                        current = d;
                        draftSegs[d].Add(segText);
                        sentenceKinds.Add(KindStun);
                        return true;
                    }
                    case OverTimeClause ot:
                    {
                        var attach = current is { Named: true, Ot: null } c && chance == null && (ot.To == null || c.Target == ot.To || (round2 && c.Target == null));
                        var d = attach ? current! : NewDraft("", null, false);
                        d.Target ??= ot.To ?? (ot.Kind == "dot" ? SpecTarget.Target : null);
                        d.Ot = ot;
                        d.OtTier = ot.Tier != null ? ctx.M(null, "%", ot.Tier) : null;
                        d.OtTick = ot.Tick is { } t ? ctx.M(t, "s") : null;
                        if (ot.Duration is { } sec) d.Duration ??= ctx.M(sec, "s");
                        if (chance != null) d.Chance = chance;
                        current = d;
                        draftSegs[d].Add(segText);
                        sentenceKinds.Add(KindOverTime);
                        return true;
                    }
                    case DurationClause du:
                    {
                        var open = sentenceDrafts.Where(x => x.Duration == null && !x.Flags.Contains(FlagPermanent)).ToList();
                        if (open.Count == 0 && du.Lead && sentenceDrafts.Count == 0)
                            open = textDrafts.Where(x => x.Duration == null && !x.Flags.Contains(FlagPermanent)).ToList();
                        if (open.Count == 0)
                            return false;
                        foreach (var x in open)
                        {
                            x.Duration = ctx.M(du.Seconds, "s");
                            if (!x.Ids.Contains(ctx.Id)) x.Ids.Add(ctx.Id);
                        }
                        sentenceKinds.Add(KindAura);
                        return true;
                    }
                    case StacksClause sk:
                    {
                        // "All auras … stack to 4": every aura read so far in this text; otherwise the aura just read.
                        var targets = allScope && sentenceDrafts.Count == 0
                            ? textDrafts.Where(x => x.MaxStacks == null && !x.Flags.Contains(FlagPermanent)).ToList()
                            : (current ?? (sentenceDrafts.Count == 0 ? textDrafts.LastOrDefault() : null)) is { MaxStacks: null } one ? [one] : [];
                        if (targets.Count == 0)
                            return false;
                        foreach (var d in targets)
                        {
                            d.MaxStacks = ctx.M(sk.Count, "stacks");
                            if (!d.Ids.Contains(ctx.Id)) d.Ids.Add(ctx.Id);
                        }
                        sentenceKinds.Add(KindStacks);
                        return true;
                    }
                    case ManaClause mc:
                    {
                        // The same gain stated twice (the class list "Use Thin Air (restores 20 mana…)" and Thin Air's own
                        // text, or two page variants): one effect citing both sentences, so the simulator never counts it twice.
                        // The skill's own text decides when it happens.
                        var twin = chance == null && skill != null && !round2
                            ? skill.Effects.OfType<ManaChange>().FirstOrDefault(x => x.Amount?.Value == mc.Amount && x.Amount?.Unit == mc.Unit && !x.SentenceIds.Contains(ctx.Id))
                            : null;
                        if (twin != null)
                        {
                            skill!.Effects[skill.Effects.IndexOf(twin)] = twin with { Per = mc.Per, SentenceIds = twin.SentenceIds.Append(ctx.Id).ToList() };
                            sentenceKinds.Add(KindMana);
                            merged = true;
                            return true;
                        }
                        SpecEffect e = new ManaChange { Target = SpecTarget.Self, Amount = ctx.M(mc.Amount, mc.Unit), Per = mc.Per, SentenceIds = [ctx.Id] };
                        if (chance != null)
                            e = new Conditional { When = new ProcChance { Percent = chance }, Then = [e], SentenceIds = [ctx.Id] };
                        effects.Add(new Pending { Effect = e });
                        sentenceKinds.Add(KindMana);
                        return true;
                    }
                    case FlagClause fc:
                    {
                        var who = fc.Who == Pronoun ? current?.Target ?? lastTarget ?? EnemyNamedIn(text) : fc.Who;
                        var d = current is { Ot: null } && chance == null && (current.Target == null || who == null || current.Target == who) ? current : NewDraft("", who, false);
                        d.Target ??= who;
                        d.Flags.Add(fc.Flag);
                        if (fc.Duration is { } sec) d.Duration ??= ctx.M(sec, "s");
                        if (chance != null) d.Chance = chance;
                        current = d;
                        draftSegs[d].Add(segText);
                        sentenceKinds.Add(KindFlag);
                        return true;
                    }
                    case EffectClause ec:
                    {
                        if (chance != null) return false;
                        effects.Add(new Pending { Effect = ec.Make(ctx) with { SentenceIds = [ctx.Id] } });
                        if (ec.Also is { } also)
                            effects.Add(new Pending { Effect = also with { SentenceIds = [ctx.Id] } });
                        sentenceKinds.Add(ec.Kind);
                        return true;
                    }
                    case ChanceClause ch:
                    {
                        var before = sentenceDrafts.Count;
                        var savedCurrent = current;
                        current = null; // the chance gates a new effect, never one already read
                        var ok = Apply(ch.Inner, segText, ctx.M(ch.Percent, "%"));
                        if (!ok) current = savedCurrent;
                        return ok && (sentenceDrafts.Count > before || ch.Inner is ManaClause);
                    }
                }
                return false;
            }

            // A duration inside the sentence covers every aura of the sentence, also those read after it
            // ("…to all targets hit, lasting 10 seconds and reducing their Dodge by 20%"): applied last.
            foreach (var (segText, clause) in segs)
            {
                if (clause is DurationClause du && segs.Count > 1)
                    deferred.Add((du, segText));
                else if (clause == null || !Apply(clause, segText, null))
                    unread.Add(segText);
                else if (clause.MaxAllies is { } allies && clause is not EffectClause && current != null)
                    current.MaxAllies = ctx.M(allies, "targets");
            }
            foreach (var (du, segText) in deferred)
                if (!Apply(du, segText, null))
                    unread.Add(segText);

            // Auras whose target the sentence never states are not guessed: their clauses go back to unread text.
            foreach (var d in sentenceDrafts.Where(d => d.Target == null && !round2).ToList())
            {
                unread.AddRange(draftSegs[d]);
                sentenceDrafts.Remove(d);
                effects.RemoveAll(p => p.Draft == d);
            }
            return new ClauseReading(effects, unread, sentenceKinds, sentenceDrafts, merged);
        }

        /// <summary>Two statements of one mana rule: same event and amount (value, unit, tier), or the same on-dodge heal.</summary>
        private static bool SameRule(SpecEffect a, SpecEffect b) => (a, b) switch
        {
            (ManaChange x, ManaChange y) => x.Per == y.Per && x.Target == y.Target && x.Amount?.Value == y.Amount?.Value &&
                                            x.Amount?.Unit == y.Amount?.Unit && x.Amount?.Tier == y.Amount?.Tier &&
                                            (x.Scaling == y.Scaling || x.Scaling == "none" || y.Scaling == "none"),
            (Conditional { When: OnEvent ex, Then: [DirectHeal { Percent.Value: null }] },
             Conditional { When: OnEvent ey, Then: [DirectHeal { Percent.Value: null }] }) => ex.Event == ey.Event,
            _ => false
        };

        private void Emit(Pending p)
        {
            var list = (p.Skill ?? skill)?.Effects ?? spec.Effects;
            if (p.Effect != null)
            {
                // The same mana rule on another page of the set (or written twice with a typo: "Strike a enemy" /
                // "Strike an enemy"): one effect citing every sentence, so the simulator never counts it twice.
                var twin = list.FindIndex(x => SameRule(x, p.Effect));
                if (twin < 0)
                {
                    list.Add(p.Effect);
                    return;
                }
                var old = list[twin];
                var ids = old.SentenceIds.Concat(p.Effect.SentenceIds).Distinct(StringComparer.Ordinal).ToList();
                list[twin] = old is ManaChange om && p.Effect is ManaChange nm && om.Scaling == "none" && nm.Scaling != "none"
                    ? om with { Scaling = nm.Scaling, SentenceIds = ids }
                    : old with { SentenceIds = ids };
                return;
            }
            list.AddRange(Build(p.Draft!));
        }

        /// <summary>The effects of one aura draft: the aura and/or its DoT/HoT, inside its proc chance when it has one.</summary>
        private static List<SpecEffect> Build(AuraDraft d)
        {
            var out1 = new List<SpecEffect>();
            if (d.Mods.Count > 0 || d.Flags.Any(f => f != FlagPermanent) || d.Ot == null)
                out1.Add(new ApplyAura
                {
                    Name = d.Name, Target = d.Target ?? SpecTarget.Self, Duration = d.Duration, MaxStacks = d.MaxStacks,
                    StacksPerApplication = d.PerApplication, MaxAllies = d.MaxAllies,
                    StatMods = d.Mods.ToList(), Flags = d.Flags.ToList(), SentenceIds = d.Ids.ToList()
                });
            if (d.Ot != null)
                out1.Add(new OverTime
                {
                    Kind = d.Ot.Kind, AuraName = d.Name.Length > 0 ? d.Name : null, Target = d.Target ?? SpecTarget.Target,
                    PerTick = d.OtTier, MaxAllies = d.MaxAllies, TickInterval = d.OtTick, Duration = d.Duration,
                    MaxStacks = d.MaxStacks, SentenceIds = d.Ids.ToList()
                });
            return d.Chance != null
                ? [new Conditional { When = new ProcChance { Percent = d.Chance }, Then = out1, SentenceIds = d.Ids.ToList() }]
                : out1;
        }
    }
}
