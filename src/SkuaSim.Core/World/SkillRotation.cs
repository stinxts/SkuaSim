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
    public bool HasRules { get; init; }

    public bool UsesSlot0 => SkillIds.Contains(0);

    public string Describe() =>
        $"{Source} [{string.Join(" | ", SkillIds)}]{(UseMode != null ? $" {UseMode}" : "")}{(HasRules ? " (rules not simulated)" : "")}";

    /// <summary>
    /// Parses Skua's rotation text (<c>"4 | 1 | 3M&lt;30 | 2H&lt;30"</c>): each '|' part starts with the skill slot.
    /// Null when no part starts with a slot number.
    /// </summary>
    public static SkillRotation? Parse(string? skills, string? useMode = null)
    {
        if (string.IsNullOrWhiteSpace(skills))
            return null;
        var ids = new List<int>();
        var hasRules = false;
        foreach (var part in skills.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var digits = 0;
            while (digits < part.Length && char.IsAsciiDigit(part[digits]))
                digits++;
            if (digits == 0 || !int.TryParse(part.AsSpan(0, digits), out var id) || id is < 0 or > 5)
                continue;
            ids.Add(id);
            if (digits < part.Length)
                hasRules = true;
        }
        return ids.Count == 0
            ? null
            : new SkillRotation { SkillIds = ids, Source = $"skill string \"{skills.Trim()}\"", UseMode = useMode, HasRules = hasRules };
    }
}

/// <summary>
/// Skua's class rotations (<c>UserAdvancedSkills.json</c>, then <c>AdvancedSkills.json</c>): the first file that has the
/// class and mode wins. Read once per run from the Skua data folder or from a data snapshot's copies.
/// </summary>
public sealed class AdvancedSkillSets
{
    private readonly List<(string FileName, Dictionary<string, JObject> Classes)> _files = new();

    public IReadOnlyList<string> Files => _files.Select(f => f.FileName).ToList();
    public static AdvancedSkillSets Empty { get; } = new();

    /// <summary>Loads the files that exist, in priority order; a file that does not parse is skipped with a warning.</summary>
    public static AdvancedSkillSets Load(IEnumerable<string> paths, Action<string>? warn = null)
    {
        var sets = new AdvancedSkillSets();
        foreach (var path in paths.Where(File.Exists))
        {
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
                warn?.Invoke($"Skill rotations file '{path}' could not be read ({ex.Message}); it is ignored.");
            }
        }
        return sets;
    }

    /// <summary>
    /// The rotation for a class and mode (<c>Base</c>, <c>Farm</c>, <c>Solo</c>…). A class listed without that mode
    /// falls back to its <c>Base</c> rotation; null when no file lists the class.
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
                : FindMode(modes, "Base") is { } fallback ? ("Base", fallback)
                : (null, null);
            if (set == null)
                continue;
            var ids = new List<int>();
            var hasRules = false;
            if (set["skills"] is JArray skills)
                foreach (var s in skills.OfType<JObject>())
                {
                    if (s["skillId"]?.Type != JTokenType.Integer)
                        continue;
                    var id = s["skillId"]!.Value<int>();
                    if (id is < 0 or > 5)
                        continue;
                    ids.Add(id);
                    if (s["rules"] is JArray rules && rules.OfType<JObject>().Any(r => !string.Equals((string?)r["type"], "None", StringComparison.OrdinalIgnoreCase)))
                        hasRules = true;
                }
            if (ids.Count == 0)
                continue;
            var fellBack = !string.Equals(modeName, mode, StringComparison.OrdinalIgnoreCase);
            return new SkillRotation
            {
                SkillIds = ids,
                Source = $"{fileName}: {className.Trim()}/{modeName}{(fellBack ? $" (no '{mode}' mode)" : "")}",
                UseMode = (string?)set["skillUseMode"],
                HasRules = hasRules
            };
        }
        return null;
    }

    private static JObject? FindMode(JObject modes, string mode) =>
        modes.Properties().FirstOrDefault(p => string.Equals(p.Name, mode, StringComparison.OrdinalIgnoreCase))?.Value as JObject;
}
