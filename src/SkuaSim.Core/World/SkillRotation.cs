using Newtonsoft.Json.Linq;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.Core.World;

/// <summary>
/// A skill rotation as Skua's advanced skill executor runs it: skill slots in order (0 = the slot-0 attack, the
/// "auto attack") and the use rules of each entry, evaluated by the executor (SimWorld.Rules.cs, stage B3).
/// </summary>
public sealed class SkillRotation
{
    public required IReadOnlyList<int> SkillIds { get; init; }
    /// <summary>Where the rotation came from, e.g. <c>UserAdvancedSkills.json: Chrono ShadowHunter/Farm</c>.</summary>
    public required string Source { get; init; }
    public string? UseMode { get; init; }

    /// <summary>WaitForCooldown: the executor waits for the entry's skill. UseIfAvailable moves on (SimWorld.Rules.cs).</summary>
    public bool WaitsForCooldown => string.Equals(UseMode, "WaitForCooldown", StringComparison.OrdinalIgnoreCase);
    /// <summary>The class set's <c>skillTimeout</c> (a number of looks, one per SkillInterval) from the rotations file; null when the file has none.</summary>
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
        Rules = Enumerable.Repeat(new[] { SkillUseRule.None }, 5).ToList(),
        Source = $"generic rotation ({reason})",
        UseMode = "UseIfAvailable",
        IsGeneric = true
    };

    /// <summary>
    /// Per rotation entry, its use rules as Skua parses them (<see cref="SkuaRuleText"/>); <see cref="SkillUseRule.None"/>
    /// alone = no rule. Same order as <see cref="SkillIds"/>; a missing entry means no rule.
    /// </summary>
    public IReadOnlyList<SkillUseRule[]> Rules { get; init; } = [];

    /// <summary>
    /// Per rotation entry: true when the entry has a use rule (Aura, MultiAura, Health, Mana, Wait...). Same order as
    /// <see cref="SkillIds"/>; a missing flag means no rule.
    /// </summary>
    public IReadOnlyList<bool> RuleFlags => Rules.Select(r => r.Length > 0 && r[0].Kind != SkillRuleKind.None).ToList();

    /// <summary>The rules of entry <paramref name="index"/> (<see cref="SkillUseRule.None"/> when it has none).</summary>
    public SkillUseRule[] RulesAt(int index) => index >= 0 && index < Rules.Count ? Rules[index] : [SkillUseRule.None];

    /// <summary>Rules that do not do what they seem to say (<see cref="SkuaRuleText.Doubts"/>), for the report; the run follows Skua all the same.</summary>
    public IReadOnlyList<string> Doubts { get; init; } = [];

    /// <summary>Skill 0 is in the rotation at all, with or without a rule.</summary>
    public bool UsesSlot0 => SkillIds.Contains(0);

    /// <summary>Skill 0 is in the rotation without a rule: the executor uses it every time its turn comes.</summary>
    public bool UsesSlot0Always => SkillIds.Where((id, i) => id == 0 && !(i < RuleFlags.Count && RuleFlags[i])).Any();

    /// <summary>
    /// Skill 0 is in the rotation only with rules, e.g. AdvancedSkills.json "Archivist of Time/Solo": skill 0 only while
    /// the self aura "Lore Inscribed" has fewer than 1 stack. The executor evaluates the rules (B3); how often it fires
    /// depends on the auras a class spec gives.
    /// </summary>
    public bool UsesSlot0Conditionally => UsesSlot0 && !UsesSlot0Always;

    public string Describe() =>
        $"{Source} [{string.Join(" | ", SkillIds)}]{(UseMode != null ? $" {UseMode}" : "")}{(HasRules ? " (with use rules)" : "")}";

    /// <summary>
    /// Parses Skua's rotation text (<c>"4 | 1 | 3M&lt;30 | 2H&lt;30"</c>): each '|' part starts with the skill slot.
    /// Like Skua.Core 2.1.6, only the first character is the skill id (one digit: "12" is skill 1 followed by rule text
    /// "2"); the rest of the part is its rule text (<see cref="SkuaRuleText.ParseUseRule"/>). Null when no part starts
    /// with a slot number 0-5.
    /// </summary>
    public static SkillRotation? Parse(string? skills, string? useMode = null, int? skillTimeout = null) =>
        string.IsNullOrWhiteSpace(skills) ? null : FromText(skills, $"skill string \"{skills.Trim()}\"", useMode, skillTimeout);

    /// <summary>Builds a rotation from Skua's text form; slots past 5 are dropped. Null when no slot 0-5 is left.</summary>
    internal static SkillRotation? FromText(string skills, string source, string? useMode, int? skillTimeout)
    {
        var entries = SkuaRuleText.ParseSkills(skills).Where(e => e.SkillId <= 5).ToList();
        if (entries.Count == 0)
            return null;
        var rules = entries.Select(e => e.Rules).ToList();
        return new SkillRotation
        {
            SkillIds = entries.Select(e => e.SkillId).ToList(), Source = source, UseMode = useMode, SkillTimeout = skillTimeout,
            Rules = rules, HasRules = rules.Any(r => r[0].Kind != SkillRuleKind.None), Doubts = SkuaRuleText.Doubts(skills)
        };
    }
}

/// <summary>The rotations a scenario gives (<see cref="Scenario.Rotations"/>), checked and read once per run.</summary>
public sealed class ScenarioRotations
{
    private readonly Dictionary<string, SkillRotation> _byClass = new(StringComparer.OrdinalIgnoreCase);

    public static ScenarioRotations None { get; } = new();

    /// <summary>
    /// Skua skips a part it cannot read and a class without a usable rotation gets the generic one. Here that would quietly compare something
    /// else than what was written, so it is an error (<see cref="InvalidDataException"/>).
    /// </summary>
    public static ScenarioRotations Read(Scenario scenario)
    {
        if (scenario.Rotations is not { Count: > 0 } given)
            return None;
        var read = new ScenarioRotations();
        foreach (var (name, setup) in given)
        {
            var where = $"The scenario's rotation for '{name}'";
            var parts = (setup?.Skills ?? "").Split('|').Select(p => p.Trim()).ToList();
            if (parts.FirstOrDefault(p => p.Length == 0 || p[0] is < '0' or > '5') is { } wrong)
                throw new InvalidDataException($"{where}: every part between '|' starts with a skill slot from 0 to 5, not '{wrong}'.");
            if (setup!.UseMode is { } mode && !UseModes.Contains(mode, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"{where}: \"useMode\" is {string.Join(" or ", UseModes)}, not '{mode}'.");
            SkillRotation rotation;
            try { rotation = SkillRotation.FromText(setup.Skills, $"scenario rotation for {name.Trim()}", setup.UseMode ?? UseModes[0], setup.Timeout ?? -1)!; }
            catch (OverflowException) { throw new InvalidDataException($"{where} has a rule with a number that is too large."); }
            if (!read._byClass.TryAdd(name.Trim(), rotation))
                throw new InvalidDataException($"{where} is given twice.");
        }
        return read;
    }

    private static readonly string[] UseModes = ["UseIfAvailable", "WaitForCooldown"];

    private readonly HashSet<string> _used = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The classes whose rotation the script never loaded, e.g. a misspelled name: the run used another rotation than the scenario seems to say.</summary>
    public IEnumerable<string> Unused => _byClass.Keys.Where(name => !_used.Contains(name));

    public SkillRotation? Find(string? className)
    {
        if (className == null || !_byClass.TryGetValue(className.Trim(), out var rotation))
            return null;
        _used.Add(className.Trim());
        return rotation;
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
        lock (_files) // runs in parallel share it, and a JObject builds its index when it is first read
            return FindLocked(className, mode);
    }

    private SkillRotation? FindLocked(string className, string mode)
    {
        foreach (var (fileName, classes) in _files)
        {
            if (!classes.TryGetValue(className.Trim(), out var modes))
                continue;
            var (modeName, set) = FindMode(modes, mode) is { } exact ? (mode, exact)
                : modes.Properties().FirstOrDefault(p => p.Value is JObject) is { } first ? (first.Name, (JObject)first.Value)
                : (null, null);
            if (set == null)
                continue;
            // Skua turns the JSON set into its text form and parses that (AdvancedSkillContainer.ConvertSkillsToString,
            // then AdvancedSkillProvider.Load), so the simulator does the same.
            var text = set["skills"] is JArray skills
                ? SkuaRuleText.FromJson(new JArray(skills.OfType<JObject>().Where(s => s["skillId"]?.Type == JTokenType.Integer && s["skillId"]!.Value<int>() >= 0)))
                : "";
            var fellBack = !string.Equals(modeName, mode, StringComparison.OrdinalIgnoreCase);
            var rotation = SkillRotation.FromText(text,
                $"{fileName}: {className.Trim()}/{modeName}{(fellBack ? $" (no '{mode}' mode, first mode used)" : "")}",
                (string?)set["skillUseMode"],
                set["skillTimeout"]?.Type == JTokenType.Integer ? set["skillTimeout"]!.Value<int>() : null);
            if (rotation == null)
                continue;
            return rotation;
        }
        return null;
    }

    /// <summary>The class is listed with this mode (<c>Farm</c>, <c>Base</c>…).</summary>
    public bool HasMode(string className, string mode)
    {
        lock (_files)
            return _files.Any(f => f.Classes.TryGetValue(className.Trim(), out var modes) && FindMode(modes, mode) != null);
    }

    private static JObject? FindMode(JObject modes, string mode) =>
        modes.Properties().FirstOrDefault(p => string.Equals(p.Name, mode, StringComparison.OrdinalIgnoreCase))?.Value as JObject;
}
