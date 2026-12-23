using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkuaSim.Core.Data;

// Phase 1 of "Every AQW class and what it does" (PLAN.md): the typed effect model, data side.
//
// What this file is: what a class's skills DO, written as data (data\aqw_class_specs.json), each number with its
// source. It is filled from the AQW Wiki text (census A1, parsers A2/A3, hand checks A4), the official Design Notes and,
// later, the Collector's packets. It never holds a number nobody stated.
//
// Boundary with the simulator (MoonLord's track, World/):
// - The spec owns WHAT happens and the numbers a source states: which aura, on whom, for how long, how many stacks at
//   most, the tick interval, which predicate gates an effect, a "% weapon damage" the page or a packet gives.
// - The simulator owns HOW it adds up: stacking arithmetic (additive inside a stat, multiplicative between stats), caps
//   (haste, resistances), event timing and ordering, the weapon damage range roll, crits, hit/dodge, the AP/SP formula,
//   the coefficients that come from packets (sAct dsrc, sarsa hits) and the fallback (today's model, reported with
//   Trace.Synthesize) for every magnitude left unknown here.
// - Unknown is null, never 0, never a tier word turned into a number ("heavy damage" stays Tier = "heavy").
// - Practically every damage and heal (direct, DoT, HoT) rolls inside the equipped weapon's damage range (user,
//   2026-12-10): the spec does not carry a separate damage number for that; RollsInWeaponRange tells the simulator to
//   apply the range to the effect.

/// <summary>
/// Where a number comes from, most trusted first (PLAN.md: packet &gt; official Design Notes &gt; wiki &gt; community
/// guide &gt; user statement). <see cref="Hand"/> marks a value a developer entered after reading a cited sentence
/// (stage A4); it still needs <see cref="Magnitude.Url"/> and <see cref="Magnitude.Quote"/>.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SpecSource>))]
public enum SpecSource
{
    Packet = 0,
    DesignNotes = 1,
    Wiki = 2,
    Community = 3,
    User = 4,
    Hand = 5
}

/// <summary>
/// One number with its provenance. <see cref="Value"/> null means unknown (the simulator must never read it as 0).
/// A tier word from the text ("light", "heavy", "massive") is kept in <see cref="Tier"/> as a token and never turned
/// into a number. <see cref="PageSha"/> is the wiki page's content hash at the time the value was read, so the value is
/// flagged stale when the page changes.
/// </summary>
public sealed record Magnitude
{
    public double? Value { get; init; }
    /// <summary>"%", "s", "mana", "stacks", "targets", "hp"… (free token, documented per field).</summary>
    public string? Unit { get; init; }
    public string? Tier { get; init; }
    public SpecSource Source { get; init; } = SpecSource.Wiki;
    public string? Url { get; init; }
    /// <summary>The exact sentence (or packet key) the value was read from.</summary>
    public string? Quote { get; init; }
    public DateTime? RetrievedUtc { get; init; }
    public string? PageSha { get; init; }

    public static Magnitude Unknown(SpecSource source = SpecSource.Wiki) => new() { Source = source };
}

/// <summary>Who an effect lands on (tokens, closed list).</summary>
public static class SpecTarget
{
    public const string Self = "self";
    /// <summary>The current target (single).</summary>
    public const string Target = "target";
    /// <summary>Every enemy the skill hits (AoE); <see cref="SkillSpec.Targets"/> gives how many.</summary>
    public const string Enemies = "enemies";
    public const string Party = "party";
    /// <summary>Party members other than the caster.</summary>
    public const string Allies = "allies";
    /// <summary>
    /// The sentence does not say who (round 2 only). Never a default: the simulator must treat it as unknown, and the
    /// sentence stays <see cref="SpecStatus.Partial"/> until a source tells.
    /// </summary>
    public const string Unstated = "unstated";
}

/// <summary>Stat tokens an aura can change (closed list; anything else goes to <see cref="Unmodelled"/>).</summary>
public static class SpecStat
{
    public const string Haste = "haste";
    public const string Crit = "crit";
    public const string CritDamage = "critDamage";
    public const string Hit = "hit";
    public const string Dodge = "dodge";
    public const string DamageOut = "damageOut";
    public const string DamageIn = "damageIn";
    public const string PhysicalDamageOut = "physicalDamageOut";
    public const string MagicalDamageOut = "magicalDamageOut";
    public const string DotOut = "dotOut";
    public const string HealOut = "healOut";
    public const string HealIn = "healIn";
    public const string ManaCost = "manaCost";
    public const string PhysicalResist = "physicalResist";
    public const string MagicalResist = "magicalResist";
    public const string AllResist = "allResist";
    public const string AttackPower = "attackPower";
    public const string SpellPower = "spellPower";
    public const string Strength = "strength";
    public const string Intellect = "intellect";
    public const string Dexterity = "dexterity";
    public const string Endurance = "endurance";
    public const string Wisdom = "wisdom";
    public const string Luck = "luck";
    public const string MaxHp = "maxHp";

    public static readonly IReadOnlyList<string> All =
    [
        Haste, Crit, CritDamage, Hit, Dodge, DamageOut, DamageIn, PhysicalDamageOut, MagicalDamageOut, DotOut, HealOut,
        HealIn, ManaCost, PhysicalResist, MagicalResist, AllResist, AttackPower, SpellPower, Strength, Intellect, Dexterity,
        Endurance, Wisdom, Luck, MaxHp
    ];
}

/// <summary>Status of a sentence or a spec: how much of the source text the effects cover.</summary>
public static class SpecStatus
{
    /// <summary>A parser turned the sentence into effects.</summary>
    public const string Mapped = "mapped";
    /// <summary>A developer turned it into effects by hand (stage A4), with the quote cited on each value.</summary>
    public const string Hand = "hand";
    /// <summary>
    /// A parser read some clauses into effects; the clauses it could not read are kept verbatim in an
    /// <see cref="Unmodelled"/> effect citing the sentence (stage A2 onward).
    /// </summary>
    public const string Partial = "partial";
    /// <summary>Not yet read into effects.</summary>
    public const string Unparsed = "unparsed";
}

/// <summary>
/// The specs file (<c>data\aqw_class_specs.json</c>): one <see cref="ClassSpec"/> per skill set (pages the wiki says
/// share "the same skills" and whose skill lists match), plus the census of the source sentences.
/// </summary>
public sealed class ClassSpecsFile
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultFileName = "aqw_class_specs.json";
    public const string DefaultCoverageFileName = "aqw_class_specs_coverage.md";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    /// <summary>The catalog's <see cref="AqwClassCatalog.UpdatedUtc"/> this file was built from (no wall clock: rebuilds are identical).</summary>
    public DateTime CatalogUpdatedUtc { get; set; }
    public WikiSourceInfo Source { get; set; } = new();
    public List<SpecSource> SourceConfidenceOrder { get; set; } =
        [SpecSource.Packet, SpecSource.DesignNotes, SpecSource.Wiki, SpecSource.Community, SpecSource.User];
    public ClassSpecCensus Census { get; set; } = new();
    public List<ClassSpec> Specs { get; set; } = new();

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static ClassSpecsFile? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try { return JsonSerializer.Deserialize<ClassSpecsFile>(File.ReadAllText(path), JsonOptions); }
        catch (JsonException) { return null; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ToJson());
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>One skill set: the class pages it serves and what each skill does.</summary>
public sealed class ClassSpec
{
    /// <summary>Stable id: the slug of the set's main page.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>complete | partial | unparsed (from the sentences' status).</summary>
    public string Status { get; set; } = SpecStatus.Unparsed;
    /// <summary>The catalog records (wiki pages) this spec serves.</summary>
    public List<ClassSpecMember> Members { get; set; } = new();
    /// <summary>Other names of the class, each with its citation (e.g. "Legendary ArchFiend", "Previously called").</summary>
    public List<ClassAlias> Aliases { get; set; } = new();
    /// <summary>Actives (page order, auto attack first when listed) then passives.</summary>
    public List<SkillSpec> Skills { get; set; } = new();
    /// <summary>Class-wide effects (Special Effects, class Notes) that belong to no single skill.</summary>
    public List<SpecEffect> Effects { get; set; } = new();
    /// <summary>Round 2 (A3) readings, not simulated yet: see <see cref="SkillSpec.PendingEffects"/>.</summary>
    public List<SpecEffect> PendingEffects { get; set; } = new();
    /// <summary>Class-level source text: page Description, Special Effects, Notes.</summary>
    public List<SpecSentence> Sentences { get; set; } = new();
}

public sealed class ClassSpecMember
{
    public string Slug { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    /// <summary>The page hash the sentences were read from (stale when the catalog's hash differs).</summary>
    public string ContentSha256 { get; set; } = "";
}

public sealed class ClassAlias
{
    public string Name { get; set; } = "";
    public string? Url { get; set; }
    public string? Quote { get; set; }
}

/// <summary>One active skill or passive.</summary>
public sealed class SkillSpec
{
    public string Name { get; set; } = "";
    /// <summary>"active" or "passive".</summary>
    public string Kind { get; set; } = "active";
    /// <summary>
    /// Skua slot (0 = auto attack … 4) for actives when the page lists exactly five actives in order; null otherwise
    /// (the simulator matches by name or by captured <c>sAct</c> then).
    /// </summary>
    public int? Slot { get; set; }
    public int? RankNeeded { get; set; }
    public Magnitude? ManaCost { get; set; }
    /// <summary>Seconds.</summary>
    public Magnitude? Cooldown { get; set; }
    /// <summary>How many targets the skill hits.</summary>
    public Magnitude? Targets { get; set; }
    /// <summary>The page's Type text ("Physical", "Magical", "Passive Ability"…), verbatim.</summary>
    public string? Type { get; set; }
    /// <summary>
    /// The hit's share of weapon damage in % (a packet coefficient or a stated "X% damage"); null = unknown, the
    /// simulator then keeps today's share for the skill, reported with Trace.Synthesize.
    /// </summary>
    public Magnitude? WeaponDamagePercent { get; set; }
    public List<SpecEffect> Effects { get; set; } = new();
    /// <summary>
    /// What round 2 (A3) read, in page order: conditions, consumption, procs, summons, lifesteal, hit rules, stated damage.
    /// Kept apart from <see cref="Effects"/> on purpose: the simulator runs Effects and does not read this list, so the
    /// parser never changes a combat result by itself. Several entries may describe the same thing: every
    /// <see cref="DirectDamage"/> here describes the skill's own hit (not an extra hit), and an <see cref="AuraDetail"/>
    /// completes the aura of that name (never a second aura).
    /// </summary>
    public List<SpecEffect> PendingEffects { get; set; } = new();
    public List<SpecSentence> Sentences { get; set; } = new();
}

/// <summary>One sentence of the source text and how far it has been read into effects.</summary>
public sealed class SpecSentence
{
    /// <summary>Stable id (StableHash of the set, the place and the text; never string.GetHashCode).</summary>
    public string Id { get; set; } = "";
    /// <summary>"description", "note", "special-effects", "class-description", "class-note".</summary>
    public string Field { get; set; } = "";
    public string Text { get; set; } = "";
    public string Status { get; set; } = SpecStatus.Unparsed;
    /// <summary>The member pages whose text holds this exact sentence at this place (ordinal order).</summary>
    public List<string> Pages { get; set; } = new();
}

// ---------------------------------------------------------------------------------------------------------------
// Effects: a closed set. Each one names the sentences it came from (SentenceIds) so a reviewer can check it.
// ---------------------------------------------------------------------------------------------------------------

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(DirectDamage), "directDamage")]
[JsonDerivedType(typeof(DirectHeal), "heal")]
[JsonDerivedType(typeof(ApplyAura), "applyAura")]
[JsonDerivedType(typeof(OverTime), "overTime")]
[JsonDerivedType(typeof(ConsumeStacks), "consumeStacks")]
[JsonDerivedType(typeof(RemoveAura), "removeAura")]
[JsonDerivedType(typeof(CooldownChange), "cooldownChange")]
[JsonDerivedType(typeof(ManaChange), "manaChange")]
[JsonDerivedType(typeof(Lifesteal), "lifesteal")]
[JsonDerivedType(typeof(HpCost), "hpCost")]
[JsonDerivedType(typeof(RecordedDamage), "recordedDamage")]
[JsonDerivedType(typeof(DelayedEffect), "delayed")]
[JsonDerivedType(typeof(StanceChange), "stance")]
[JsonDerivedType(typeof(ResourceChange), "resource")]
[JsonDerivedType(typeof(Summon), "summon")]
[JsonDerivedType(typeof(Conditional), "conditional")]
[JsonDerivedType(typeof(HitRule), "hitRule")]
[JsonDerivedType(typeof(AuraDetail), "auraDetail")]
[JsonDerivedType(typeof(Unmodelled), "unmodelled")]
public abstract record SpecEffect
{
    public List<string> SentenceIds { get; init; } = new();
}

/// <summary>A hit. <see cref="Percent"/> null = the skill's <see cref="SkillSpec.WeaponDamagePercent"/>.</summary>
public sealed record DirectDamage : SpecEffect
{
    public string Target { get; init; } = SpecTarget.Target;
    public Magnitude? Percent { get; init; }
    /// <summary>"physical", "magical", "true" or null when the text does not say.</summary>
    public string? DamageType { get; init; }
    /// <summary>What <see cref="Percent"/> or the damage is measured on, a <see cref="SpecBasis"/> token; null when the text does not say.</summary>
    public string? Basis { get; init; }
    /// <summary>The aura the damage depends on ("dealing damage based on your X stacks"); the curve is not stated.</summary>
    public string? ScalesWithAura { get; init; }
    /// <summary>The most targets the hit reaches, when the sentence states it.</summary>
    public Magnitude? MaxTargets { get; init; }
    public Magnitude? Hits { get; init; }
    public bool RollsInWeaponRange { get; init; } = true;
}

/// <summary>What a damage or heal amount is measured on (closed list).</summary>
public static class SpecBasis
{
    public const string WeaponDamage = "weaponDamage";
    /// <summary>The wiki's "X% Spell Damage".</summary>
    public const string SpellDamage = "spellDamage";
    public const string HybridDamage = "hybridDamage";
    public const string AttackPower = "attackPower";
    public const string SpellPower = "spellPower";
    public const string AttackAndSpellPower = "attackAndSpellPower";
    public const string MaxHp = "maxHp";
    public const string CurrentHp = "currentHp";
    public const string MissingHp = "missingHp";
    public const string CurrentMana = "currentMana";
    public const string MissingMana = "missingMana";
}

public sealed record DirectHeal : SpecEffect
{
    public string Target { get; init; } = SpecTarget.Self;
    public Magnitude? Percent { get; init; }
    /// <summary>A <see cref="SpecBasis"/> token; null when the text does not say.</summary>
    public string? Basis { get; init; }
    /// <summary>The most allies it reaches besides the caster, when stated.</summary>
    public Magnitude? MaxAllies { get; init; }
    public bool RollsInWeaponRange { get; init; } = true;
}

public sealed record StatMod
{
    /// <summary>A <see cref="SpecStat"/> token.</summary>
    public string Stat { get; init; } = "";
    /// <summary>Percent points (+30 = "increases by 30%", -20 = "reduces by 20%").</summary>
    public Magnitude Amount { get; init; } = new();
    /// <summary>True when the amount applies once per stack.</summary>
    public bool PerStack { get; init; }
}

/// <summary>An aura with stat changes and/or a periodic effect. DoT/HoT use <see cref="OverTime"/>.</summary>
public sealed record ApplyAura : SpecEffect
{
    public string Name { get; init; } = "";
    public string Target { get; init; } = SpecTarget.Self;
    public Magnitude? Duration { get; init; }
    public Magnitude? MaxStacks { get; init; }
    /// <summary>Stacks added per application (null = 1 unless a source says otherwise).</summary>
    public Magnitude? StacksPerApplication { get; init; }
    /// <summary>The most allies it reaches besides the caster ("you and up to 6 allies"), when stated.</summary>
    public Magnitude? MaxAllies { get; init; }
    public List<StatMod> StatMods { get; init; } = new();
    /// <summary>Seconds between <see cref="OnTick"/> runs; null when the aura does not tick.</summary>
    public Magnitude? TickInterval { get; init; }
    public List<SpecEffect> OnTick { get; init; } = new();
    /// <summary>Control/state tokens the aura carries: "stun", "immobilize", "silence", "immune", "cleanse"…; round 2 adds "noHealingExceptLifesteal", "taunt", "nextHitZero".</summary>
    public List<string> Flags { get; init; } = new();
}

/// <summary>A damage-over-time or heal-over-time aura.</summary>
public sealed record OverTime : SpecEffect
{
    /// <summary>"dot" or "hot".</summary>
    public string Kind { get; init; } = "dot";
    public string? AuraName { get; init; }
    public string Target { get; init; } = SpecTarget.Target;
    /// <summary>The most allies it reaches besides the caster, when stated.</summary>
    public Magnitude? MaxAllies { get; init; }
    /// <summary>Per tick, % of weapon damage (null = unknown; Tier keeps "light"/"heavy").</summary>
    public Magnitude? PerTick { get; init; }
    public Magnitude? TickInterval { get; init; }
    public Magnitude? Duration { get; init; }
    public Magnitude? MaxStacks { get; init; }
    /// <summary>True: the tick is fixed when applied; false: recomputed each tick; null: unknown.</summary>
    public bool? Snapshot { get; init; }
    public bool RollsInWeaponRange { get; init; } = true;
}

/// <summary>Removes stacks of an aura and runs <see cref="Then"/> (once, or once per stack consumed).</summary>
public sealed record ConsumeStacks : SpecEffect
{
    public string AuraName { get; init; } = "";
    public string On { get; init; } = SpecTarget.Self;
    /// <summary>Stacks consumed; null value = all of them.</summary>
    public Magnitude? Count { get; init; }
    public bool PerStack { get; init; }
    public List<SpecEffect> Then { get; init; } = new();
}

public sealed record RemoveAura : SpecEffect
{
    public string AuraName { get; init; } = "";
    public string On { get; init; } = SpecTarget.Self;
}

public sealed record CooldownChange : SpecEffect
{
    /// <summary>Skill names (or "slot:N"); empty = every skill.</summary>
    public List<string> Skills { get; init; } = new();
    /// <summary>"reset", "reduce", "increase" or "set".</summary>
    public string Mode { get; init; } = "reset";
    /// <summary>Seconds or % (see Unit); null for a reset.</summary>
    public Magnitude? Amount { get; init; }
}

/// <summary>Mana gained (positive) or drained (negative).</summary>
public sealed record ManaChange : SpecEffect
{
    public string Target { get; init; } = SpecTarget.Self;
    /// <summary>Flat mana, or % of max mana when Unit is "%".</summary>
    public Magnitude? Amount { get; init; }
    /// <summary>
    /// When it happens: "cast", "hit", "crit", "dodge", "damaged" (struck by an enemy), "autoAttack", "tick", "kill".
    /// On an active skill "hit"/"crit" mean that skill's hits; in a passive or the class effects, any hit.
    /// </summary>
    public string Per { get; init; } = "cast";
    /// <summary>
    /// "none", "ownHpPercent" (more mana at higher own HP), "ownMissingHp", "manaConsumption" (the wiki says the gain
    /// is "affected by Mana Consumption"), "damageVsOwnMaxHp" (the wiki: "the amount depends on damage relative to
    /// their own HP total"); the curve is the simulator's.
    /// </summary>
    public string Scaling { get; init; } = "none";
}

public sealed record Lifesteal : SpecEffect
{
    /// <summary>% of the damage dealt returned as HP (value null = "a portion", kept in Tier).</summary>
    public Magnitude? Percent { get; init; }
}

/// <summary>
/// How the skill's own hit resolves (round 2): null members are not stated. Inside a <see cref="Conditional"/> the rule
/// holds only while its predicate does.
/// </summary>
public sealed record HitRule : SpecEffect
{
    /// <summary>False: "cannot miss" / "always hits" / "unavoidable". True: "can miss".</summary>
    public bool? CanMiss { get; init; }
    /// <summary>"always", "never" or "can".</summary>
    public string? Crit { get; init; }
    /// <summary>% added to the skill's own damage ("deals double damage" = 100, "25% increased damage" = 25).</summary>
    public Magnitude? DamageBonus { get; init; }
}

/// <summary>
/// A sentence that states properties of auras applied elsewhere ("Dragonburn lasts 8 seconds.", "Both effects stack to 5").
/// It completes the auras of these names; it never applies one.
/// </summary>
public sealed record AuraDetail : SpecEffect
{
    public List<string> AuraNames { get; init; } = new();
    /// <summary>Who the <see cref="StatMods"/> change, when the sentence says so; null = the aura's holder.</summary>
    public string? Target { get; init; }
    public Magnitude? Duration { get; init; }
    public Magnitude? MaxStacks { get; init; }
    public List<StatMod> StatMods { get; init; } = new();
    /// <summary>Applying it again restarts its duration (null = not stated).</summary>
    public bool? Refreshes { get; init; }
    /// <summary>False: "does not stack" (null = not stated).</summary>
    public bool? Stacks { get; init; }
}

/// <summary>HP paid by the caster: % of max/current HP, or a multiple of a stat (SSoT Silhouette: 380 % AP).</summary>
public sealed record HpCost : SpecEffect
{
    public Magnitude? Amount { get; init; }
    /// <summary>"maxHp", "currentHp", "attackPower", "spellPower".</summary>
    public string Basis { get; init; } = "maxHp";
    /// <summary>True when the price is paid once per target hit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PerTarget { get; init; }
}

/// <summary>
/// Damage recorded over a window and released later (ShadowStalker of Time, Umbral Stigma: the damage dealt in the last
/// 10 s). The release re-captures what fell inside the window, previous releases included when
/// <see cref="IncludesReleases"/> is true: that is how the echo ramps in a fast group rotation.
/// </summary>
public sealed record RecordedDamage : SpecEffect
{
    public string? AuraName { get; init; }
    /// <summary>"dealt" or "taken".</summary>
    public string Records { get; init; } = "dealt";
    /// <summary>Seconds looked back (SSoT: 10).</summary>
    public Magnitude? Window { get; init; }
    /// <summary>% of the recorded damage released (unknown for SSoT so far).</summary>
    public Magnitude? ReleasePercent { get; init; }
    /// <summary>"burst" or "dot".</summary>
    public string ReleaseAs { get; init; } = "dot";
    public Magnitude? ReleaseDuration { get; init; }
    public Magnitude? TickInterval { get; init; }
    public bool? IncludesReleases { get; init; }
    public string Target { get; init; } = SpecTarget.Target;
}

/// <summary>Effects that land after a delay (DeathKnight-style delayed damage).</summary>
public sealed record DelayedEffect : SpecEffect
{
    public Magnitude? Delay { get; init; }
    public List<SpecEffect> Then { get; init; } = new();
}

/// <summary>Enters a stance or form; stances of one <see cref="Group"/> exclude each other.</summary>
public sealed record StanceChange : SpecEffect
{
    public string Name { get; init; } = "";
    public string? Group { get; init; }
    public Magnitude? Duration { get; init; }
}

/// <summary>A class resource such as ammo or charges.</summary>
public sealed record ResourceChange : SpecEffect
{
    public string Resource { get; init; } = "";
    /// <summary>"gain", "spend", "set" or "reload" (back to max).</summary>
    public string Mode { get; init; } = "spend";
    public Magnitude? Amount { get; init; }
    public Magnitude? Max { get; init; }
}

/// <summary>Summons a helper; <see cref="Order"/> is its place in a fixed summon sequence (Arcana Invoker).</summary>
public sealed record Summon : SpecEffect
{
    public string Name { get; init; } = "";
    public int? Order { get; init; }
    public Magnitude? Duration { get; init; }
    public List<SpecEffect> Effects { get; init; } = new();
}

/// <summary>Runs <see cref="Then"/> when <see cref="When"/> holds, else <see cref="Else"/>.</summary>
public sealed record Conditional : SpecEffect
{
    /// <summary>True when the text says "instead": <see cref="Then"/> replaces what the skill does otherwise.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Instead { get; init; }
    public SpecPredicate When { get; init; } = new AlwaysTrue();
    public List<SpecEffect> Then { get; init; } = new();
    public List<SpecEffect> Else { get; init; } = new();
}

/// <summary>Text the model cannot express yet, kept verbatim so it is never silently dropped.</summary>
public sealed record Unmodelled : SpecEffect
{
    public string Text { get; init; } = "";
}

// ---------------------------------------------------------------------------------------------------------------
// Predicates for Conditional (closed set).
// ---------------------------------------------------------------------------------------------------------------

[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(AlwaysTrue), "always")]
[JsonDerivedType(typeof(HasAura), "hasAura")]
[JsonDerivedType(typeof(HpPercent), "hpPercent")]
[JsonDerivedType(typeof(ManaAmount), "mana")]
[JsonDerivedType(typeof(InStance), "inStance")]
[JsonDerivedType(typeof(ResourceAmount), "resource")]
[JsonDerivedType(typeof(ComboOrder), "comboOrder")]
[JsonDerivedType(typeof(OnEvent), "onEvent")]
[JsonDerivedType(typeof(ProcChance), "chance")]
[JsonDerivedType(typeof(AllOf), "allOf")]
[JsonDerivedType(typeof(AnyOf), "anyOf")]
[JsonDerivedType(typeof(NotPredicate), "not")]
[JsonDerivedType(typeof(TargetRace), "targetRace")]
public abstract record SpecPredicate;

public sealed record AlwaysTrue : SpecPredicate;

/// <summary>The aura is on <see cref="On"/> with at least <see cref="MinStacks"/> (and at most <see cref="MaxStacks"/>).</summary>
public sealed record HasAura : SpecPredicate
{
    public string AuraName { get; init; } = "";
    public string On { get; init; } = SpecTarget.Self;
    public int? MinStacks { get; init; }
    public int? MaxStacks { get; init; }
}

/// <summary>HP % of <see cref="Who"/> compared with <see cref="Percent"/>; <see cref="Op"/> is "lt", "le", "gt", "ge".</summary>
public sealed record HpPercent : SpecPredicate
{
    public string Who { get; init; } = SpecTarget.Self;
    public string Op { get; init; } = "lt";
    public Magnitude Percent { get; init; } = new();
}

public sealed record ManaAmount : SpecPredicate
{
    public string Op { get; init; } = "ge";
    public Magnitude Amount { get; init; } = new();
}

public sealed record InStance : SpecPredicate
{
    public string Name { get; init; } = "";
}

public sealed record ResourceAmount : SpecPredicate
{
    public string Resource { get; init; } = "";
    public string Op { get; init; } = "ge";
    public Magnitude Amount { get; init; } = new();
}

/// <summary>The skills cast just before, oldest first (skill names or "slot:N").</summary>
public sealed record ComboOrder : SpecPredicate
{
    public List<string> Previous { get; init; } = new();
}

/// <summary>Triggered by an event: "hit", "crit", "dodge", "autoAttack", "kill", "damaged", "cast".</summary>
public sealed record OnEvent : SpecPredicate
{
    public string Event { get; init; } = "";
}

/// <summary>A proc chance; the roll uses the simulator's own RNG domain for procs.</summary>
public sealed record ProcChance : SpecPredicate
{
    public Magnitude Percent { get; init; } = new();
}

public sealed record AllOf : SpecPredicate
{
    public List<SpecPredicate> Items { get; init; } = new();
}

public sealed record AnyOf : SpecPredicate
{
    public List<SpecPredicate> Items { get; init; } = new();
}

public sealed record NotPredicate : SpecPredicate
{
    public SpecPredicate Item { get; init; } = new AlwaysTrue();
}

/// <summary>The target monster is of this race ("Undead", "Dragonkin"), as the wiki writes it.</summary>
public sealed record TargetRace : SpecPredicate
{
    public string Race { get; init; } = "";
}
