using Newtonsoft.Json.Linq;

namespace SkuaSim.Core.World;

/// <summary>
/// A skill rotation as Skua's advanced skill executor runs it: skill slots in order (0 = the slot-0 attack, the
/// "auto attack"). The simulator reads only which slots the rotation fires; rules (aura, health, mana) are kept as a
/// flag because auras are not simulated.
/// </summary>
public sealed class SkillRotation
{
    public required IReadOnlyList<int> SkillIds { get; init; }
    /// <summary>Where the rotation came from, e.g. <c>UserAdvancedSkills.json: Chrono ShadowHunter/Farm</c>.</summary>
    public required string Source { get; init; }
    public string? UseMode { get; init; }
    /// <summary>The class set's <c>skillTimeout</c> (ms) from the rotations file; null when the file has none.</summary>
    public int? SkillTimeout { get; init; }
    public bool HasRules { get; init; }

    /// <summary>True for Skua's generic rotation (<see cref="Generic"/>).</summary>
    public bool IsGeneric { get; init; }

    /// <summary>
    /// Skua's generic rotation <c>0 | 1 | 2 | 3 | 4</c> (UseIfAvailable), confirmed in Skua.Core 2.1.6 (PLAN.md): used for
    /// a class missing from UserAdvancedSkills.json, for the class name "generic", and by <c>Skills.Start()</c> with
    /// nothing loaded.
    /// </summary>
    public static SkillRotation Generic(string reason) => new()
    {
        SkillIds = [0, 1, 2, 3, 4],
        RuleFlags = [false, false, false, false, false],
        Source = $"generic rotation ({reason})",
        UseMode = "UseIfAvailable",
        IsGeneric = true
    };

    /// <summary>
    /// Per rotation entry: true when the entry has a use rule (Aura, MultiAura, Health, Mana, Wait...; type "None" is no
    /// rule). Same order as <see cref="SkillIds"/>; a missing flag means no rule.
    /// </summary>
    public IReadOnlyList<bool> RuleFlags { get; init; } = [];

    /// <summary>Skill 0 is in the rotation at all, with or without a rule.</summary>
    public bool UsesSlot0 => SkillIds.Contains(0);

    /// <summary>Skill 0 is in the rotation without a rule: the executor uses it every time its turn comes.</summary>
    public bool UsesSlot0Always => SkillIds.Where((id, i) => id == 0 && !(i < RuleFlags.Count && RuleFlags[i])).Any();

    /// <summary>
    /// Skill 0 is in the rotation only with rules, e.g. AdvancedSkills.json "Archivist of Time/Solo": skill 0 only while
    /// the self aura "Lore Inscribed" has fewer than 1 stack. The simulator does not evaluate rules (auras are not
    /// simulated yet), so whether and how often it fires is unknown.
    /// </summary>
    public bool UsesSlot0Conditionally => UsesSlot0 && !UsesSlot0Always;

    public string Describe() =>
        $"{Source} [{string.Join(" | ", SkillIds)}]{(UseMode != null ? $" {UseMode}" : "")}{(HasRules ? " (rules not simulated)" : "")}";

    /// <summary>
    /// Parses Skua's rotation text (<c>"4 | 1 | 3M&lt;30 | 2H&lt;30"</c>): each '|' part starts with the skill slot.
    /// Like Skua.Core 2.1.6, only the first character is the skill id (one digit: "12" is skill 1 followed by rule text
    /// "2"); the rest of the part is its rule text. Null when no part starts with a slot number 0-5.
    /// </summary>
    public static SkillRotation? Parse(string? skills, string? useMode = null, int? skillTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(skills))
            return null;
        var ids = new List<int>();
        var flags = new List<bool>();
        foreach (var part in skills.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!char.IsAsciiDigit(part[0]))
                continue;
            var id = part[0] - '0';
            if (id > 5)
                continue;
            ids.Add(id);
            flags.Add(part.Length > 1);
        }
        return ids.Count == 0
            ? null
            : new SkillRotation
            {
                SkillIds = ids, Source = $"skill string \"{skills.Trim()}\"", UseMode = useMode, SkillTimeout = skillTimeout,
                HasRules = flags.Contains(true), RuleFlags = flags
            };
    }
}

/// <summary>
/// Skua's class rotations as Skua.Core 2.1.6 reads them (PLAN.md, decompiled 2026-12-09): only
/// <c>UserAdvancedSkills.json</c> is read; <c>AdvancedSkills.json</c> is only the seed copy Skua makes the User file from
/// when it is missing, so the first file of the priority list that exists is the only one used. A file that does not
/// parse leaves the list empty, so every class gets the generic rotation. Read once per run from the Skua data folder or
/// from a data snapshot's copies.
/// </summary>
public sealed class AdvancedSkillSets
{
    private readonly List<(string FileName, Dictionary<string, JObject> Classes)> _files = new();

    /// <summary>The file read: none, or one (the User file, else its seed copy).</summary>
    public IReadOnlyList<string> Files => _files.Select(f => f.FileName).ToList();
    public static AdvancedSkillSets Empty { get; } = new();

    /// <summary>
    /// Reads the first file of <paramref name="paths"/> (priority order) that exists; later paths are never read, as
    /// Skua never reads past the User file. A file that does not parse is reported and leaves the list empty.
    /// </summary>
    public static AdvancedSkillSets Load(IEnumerable<string> paths, Action<string>? warn = null)
    {
        var sets = new AdvancedSkillSets();
        var path = paths.FirstOrDefault(File.Exists);
        if (path == null)
            return sets;
        try
        {
            var root = JObject.Parse(File.ReadAllText(path));
            var classes = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in root.Properties())
                if (prop.Value is JObject modes && !string.IsNullOrWhiteSpace(prop.Name))
                    classes.TryAdd(prop.Name.Trim(), modes);
            sets._files.Add((Path.GetFileName(path), classes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Newtonsoft.Json.JsonException)
        {
            warn?.Invoke($"Skill rotations file '{path}' could not be read ({ex.Message}): like Skua, no class rotation is " +
                         "loaded and every class uses the generic rotation 0 | 1 | 2 | 3 | 4.");
        }
        return sets;
    }

    /// <summary>
    /// The rotation for a class and mode (<c>Base</c>, <c>Farm</c>, <c>Solo</c>…). A class listed without that mode
    /// falls back to its first mode in file order (Skua.Core 2.1.6; many classes have no Base). Null when the class is
    /// not listed or its set has no usable skill: the caller then uses <see cref="SkillRotation.Generic"/>.
    /// </summary>
    public SkillRotation? Find(string? className, string? mode)
    {
        if (string.IsNullOrWhiteSpace(className))
            return null;
        mode = string.IsNullOrWhiteSpace(mode) ? "Base" : mode.Trim();
        foreach (var (fileName, classes) in _files)
        {
            if (!classes.TryGetValue(className.Trim(), out var modes))
                continue;
            var (modeName, set) = FindMode(modes, mode) is { } exact ? (mode, exact)
                : modes.Properties().FirstOrDefault(p => p.Value is JObject) is { } first ? (first.Name, (JObject)first.Value)
                : (null, null);
            if (set == null)
                continue;
            var ids = new List<int>();
            var flags = new List<bool>();
            if (set["skills"] is JArray skills)
                foreach (var s in skills.OfType<JObject>())
                {
                    if (s["skillId"]?.Type != JTokenType.Integer)
                        continue;
                    var id = s["skillId"]!.Value<int>();
                    if (id is < 0 or > 5)
                        continue;
                    ids.Add(id);
                    flags.Add(s["rules"] is JArray rules && rules.OfType<JObject>().Any(r => !string.Equals((string?)r["type"], "None", StringComparison.OrdinalIgnoreCase)));
                }
            if (ids.Count == 0)
                continue;
            var fellBack = !string.Equals(modeName, mode, StringComparison.OrdinalIgnoreCase);
            return new SkillRotation
            {
                SkillIds = ids,
                Source = $"{fileName}: {className.Trim()}/{modeName}{(fellBack ? $" (no '{mode}' mode, first mode used)" : "")}",
                UseMode = (string?)set["skillUseMode"],
                SkillTimeout = set["skillTimeout"]?.Type == JTokenType.Integer ? set["skillTimeout"]!.Value<int>() : null,
                HasRules = flags.Contains(true),
                RuleFlags = flags
            };
        }
        return null;
    }

    private static JObject? FindMode(JObject modes, string mode) =>
        modes.Properties().FirstOrDefault(p => string.Equals(p.Name, mode, StringComparison.OrdinalIgnoreCase))?.Value as JObject;
}
