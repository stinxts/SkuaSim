using System.Text.Json;
using System.Text.Json.Serialization;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Data;

/// <summary>What a rule of a monster is about.</summary>
public enum MonsterRuleKind
{
    /// <summary>An aura on itself that swallows <see cref="MonsterRule.Value"/> damage, then breaks; the rest of the hit that breaks it goes through.</summary>
    Shield,
    /// <summary>An aura on itself while which no hit does damage.</summary>
    Invulnerable,
    /// <summary>An aura on itself: everybody who hits it takes up to <see cref="MonsterRule.Value"/> damage for each hit.</summary>
    Returns,
    /// <summary>While another monster lives, a hit on this one does <see cref="MonsterRule.DamagePerHit"/>, whatever its size (0: none).</summary>
    Protected,
    /// <summary>Every hit on it does <see cref="MonsterRule.DamagePerHit"/>, whatever its size.</summary>
    FixedDamage,
    /// <summary>An aura on itself of which no recording shows what it does.</summary>
    Unknown
}

/// <summary>What a rule was read from. <see cref="Against"/>: hits that do not fit it.</summary>
public sealed record MonsterRuleEvidence(int Fights, int Casts, int Hits, int Against);

/// <summary>One thing a monster does for itself on one map, read from fight recordings by <see cref="MonsterRulesReader"/> or known otherwise (<see cref="Source"/>).</summary>
public sealed record MonsterRule
{
    /// <summary>A rule from fewer fights is only weakly measured.</summary>
    public const int EnoughFights = 3;

    public MonsterRuleKind Kind { get; init; }
    public string Map { get; init; } = "";
    public string Monster { get; init; } = "";

    // ---- an aura on itself
    public string? Aura { get; init; }
    /// <summary>The server's <c>val</c>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Value { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int DurationMs { get; init; }
    public int MaxStacks { get; init; } = 1;
    /// <summary>The server's <c>msgOn</c>, <c>cat</c>.</summary>
    public string? Text { get; init; }
    public string? Category { get; init; }

    /// <summary>From the start of the fight to the first cast; with <see cref="Phase"/> "unprotected" from the end of the protection. Null = not known, then it is never cast.</summary>
    public int? FirstMs { get; init; }
    /// <summary>From one cast to the next; null = one cast per fight.</summary>
    public int? IntervalMs { get; init; }
    /// <summary>"protected" / "unprotected": cast only while / only after another monster protected it; its aura ends with a protection it belongs to.</summary>
    public string? Phase { get; init; }
    /// <summary>The own aura whose cast takes this one off, and after which it comes again (<see cref="AgainMs"/> after that cast).</summary>
    public string? EndedBy { get; init; }
    public int? AgainMs { get; init; }

    // ---- protected
    /// <summary>Each of these protects it alone while it lives in the same cell.</summary>
    public IReadOnlyList<string> Protectors { get; init; } = [];
    /// <summary>Seen alive only together with a protector: nobody knows whether they protect too.</summary>
    public IReadOnlyList<string> Unclear { get; init; } = [];
    public int? DamagePerHit { get; init; }

    /// <summary>Null for a rule that does not come from recordings.</summary>
    public MonsterRuleEvidence? Evidence { get; init; }
    public string Source { get; init; } = "";

    [JsonIgnore] public bool IsAura => Aura != null;
    [JsonIgnore] public bool Weak => Evidence is { Fights: < EnoughFights };
}

/// <summary>The rules of one monster on one map.</summary>
public sealed class MonsterRuleSet(IReadOnlyList<MonsterRule> rules)
{
    public static readonly MonsterRuleSet None = new([]);

    public IReadOnlyList<MonsterRule> Auras { get; } = [.. rules.Where(r => r.IsAura)];
    public MonsterRule? Protection { get; } = rules.FirstOrDefault(r => r.Kind == MonsterRuleKind.Protected);
    public MonsterRule? Fixed { get; } = rules.FirstOrDefault(r => r.Kind == MonsterRuleKind.FixedDamage);
    public bool Any => Auras.Count > 0 || Protection != null || Fixed != null;

    /// <summary>The living monster that protects <paramref name="target"/> right now, or null.</summary>
    public SimMonster? ProtectorOf(SimMonster target, IEnumerable<SimMonster>? mapMonsters) => Protection is { } rule ? Living(rule.Protectors, target, mapMonsters) : null;

    /// <summary>A living one of which nobody knows whether it protects.</summary>
    public SimMonster? UnclearProtectorOf(SimMonster target, IEnumerable<SimMonster>? mapMonsters) => Protection is { Unclear.Count: > 0 } rule ? Living(rule.Unclear, target, mapMonsters) : null;

    private static SimMonster? Living(IReadOnlyList<string> names, SimMonster target, IEnumerable<SimMonster>? monsters)
    {
        if (monsters == null)
            return null;
        foreach (var name in names)
            if (monsters.FirstOrDefault(m => m.Alive && SimWorld.Eq(m.Name, name) && SimWorld.Eq(m.Cell, target.Cell)) is { } living)
                return living;
        return null;
    }
}

/// <summary>
/// The rules of monsters: a small embedded list (<c>Data/monster_rules.default.json</c>), and what <c>skuasim monster-rules-update</c> read from the fight
/// recordings of this PC into <c>monster_rules.json</c> next to <c>gamedata.json</c>. A rule of the file takes the place of the same one of the list.
/// Runs read only these; the recordings are private and change while the user plays.
/// </summary>
public sealed class MonsterRulesFile
{
    public const string DefaultFileName = "monster_rules.json";
    public const int CurrentFormat = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public int Format { get; set; } = CurrentFormat;
    public string Source { get; set; } = "";
    public List<MonsterRule> Rules { get; set; } = [];
    /// <summary>What looked like a rule and had too little evidence, for the reader; no run uses it.</summary>
    public List<string> Dropped { get; set; } = [];

    public static MonsterRulesFile Default { get; } = ReadDefault();

    private static MonsterRulesFile ReadDefault()
    {
        using var stream = typeof(MonsterRulesFile).Assembly.GetManifestResourceStream("SkuaSim.Core.Data.monster_rules.default.json")
                           ?? throw new InvalidOperationException("The embedded monster rules are missing.");
        return JsonSerializer.Deserialize<MonsterRulesFile>(stream, Json)!;
    }

    /// <summary>Null without the file. A file that cannot be read stops the run: it would silently have other rules.</summary>
    public static MonsterRulesFile? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            var file = JsonSerializer.Deserialize<MonsterRulesFile>(File.ReadAllText(path), Json);
            if (file is not { Format: >= 1 and <= CurrentFormat })
                throw new GameDataUnavailableException($"The monster rules {path} have an unknown format; run 'skuasim monster-rules-update' again.");
            return file;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new GameDataUnavailableException($"The monster rules {path} could not be read: {ex.Message}", ex);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json).Replace("\r\n", "\n") + "\n";
    public void Save(string path) => File.WriteAllText(path, ToJson());
}

/// <summary>The rules of all monsters of a run, by map and monster.</summary>
public sealed class MonsterRuleCatalog
{
    private readonly Dictionary<(string Map, string Monster), MonsterRuleSet> _sets;

    public static MonsterRuleCatalog Default { get; } = new(null);

    public MonsterRuleCatalog(MonsterRulesFile? file)
    {
        static (string, string) Place(MonsterRule r) => (r.Map.Trim().ToLowerInvariant(), r.Monster.Trim().ToLowerInvariant());
        var measured = file?.Rules ?? [];
        var replaced = measured.Select(r => (Place(r), r.Kind, r.Aura?.ToLowerInvariant())).ToHashSet();
        _sets = measured.Concat(MonsterRulesFile.Default.Rules.Where(r => !replaced.Contains((Place(r), r.Kind, r.Aura?.ToLowerInvariant()))))
            .GroupBy(Place).ToDictionary(g => g.Key, g => new MonsterRuleSet([.. g]));
    }

    public MonsterRuleSet Of(string? map, string? monster) => _sets.GetValueOrDefault(((map ?? "").Trim().ToLowerInvariant(), (monster ?? "").Trim().ToLowerInvariant()), MonsterRuleSet.None);
}
