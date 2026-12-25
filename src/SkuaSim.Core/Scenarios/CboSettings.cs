using System.Text.Json;

namespace SkuaSim.Core.Scenarios;

/// <summary>The four class slots of CoreBots (<c>ClassType</c>) and their keys in a CBO file.</summary>
public sealed record CboSlot(string Name, int GearNumber)
{
    public string ClassKey => $"{Name}ClassSelect";
    public string ModeKey => $"{Name}ModeSelect";
    public string GearOnKey => $"{Name}EquipCheck";
    public IEnumerable<string> GearKeys => CboSettings.GearKinds.Select(k => $"{k}{GearNumber}Select");
}

/// <summary>
/// CoreBots settings (CBO): the text file <c>CBO_Storage(&lt;username&gt;).txt</c> of the game, one "Key: Value" per line
/// (CoreBots.cs ReadCBO/CBOString). This class reads such a file, merges the scenario's <c>cbo</c> values over it and
/// produces the lines a run writes into its private options folder. It never writes to a user folder.
/// Error texts never contain the file name: real CBO file names hold the account name.
/// </summary>
public static class CboSettings
{
    public static readonly IReadOnlyList<CboSlot> Slots = [new("Solo", 1), new("Farm", 2), new("Dodge", 3), new("Boss", 4)];

    /// <summary>Gear kinds of one class slot, in the order CoreBots reads them.</summary>
    public static readonly IReadOnlyList<string> GearKinds = ["Helm", "Armor", "Cape", "Weapon", "Pet", "GroundItem"];

    /// <summary>Flags CoreBots reads ("True" / "False"), shown by the UI.</summary>
    public static readonly IReadOnlyList<string> BoolKeys =
    [
        "PrivateRooms", "PublicDifficult", "BankMiscAC", "BankUnenhancedACGear", "LoggerInChat", "MessageBoxCheck", "RestCheck",
        "DisableAutoEnhance", "DisableBestGear", "AntiLag", "IncognitoMode", "doGoldBoost", "doClassBoost", "doRepBoost", "doExpBoost"
    ];

    public static readonly IReadOnlyList<string> NumberKeys =
        ["PrivateRoomNr", "ActionDelayNr", "ExitCombatNr", "HuntDelayNr", "QuestTriesNr", "QuestMaxNr"];

    /// <summary>Spelling of the keys CoreBots reads, so a scenario key typed in another case still matches (CoreBots is case-sensitive).</summary>
    private static readonly IReadOnlyList<string> KnownKeys =
    [
        .. Slots.SelectMany(s => new[] { s.ClassKey, s.ModeKey, s.GearOnKey }.Concat(s.GearKeys)),
        .. BoolKeys, .. NumberKeys, "StopLocationSelect"
    ];

    public static bool IsGiven(Scenario scenario) => scenario.Cbo != null || !string.IsNullOrWhiteSpace(scenario.CboFile);

    /// <summary>
    /// The lines of the run's CBO file: the lines of <see cref="Scenario.CboFile"/> (unknown keys and odd lines kept),
    /// with the values of <see cref="Scenario.Cbo"/> replacing the matching keys and new keys appended in key order.
    /// Problems (a missing or unreadable file, a value with a line break) are added to <paramref name="problems"/>.
    /// </summary>
    public static List<string> Resolve(Scenario scenario, ICollection<string> problems)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(scenario.CboFile))
        {
            var fileLines = ReadFile(ResolvePath(scenario.CboFile, scenario.SourcePath), problems);
            if (fileLines != null)
                lines.AddRange(fileLines);
        }

        var values = Values(scenario.Cbo, problems);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Count; i++)
        {
            if (KeyOf(lines[i]) is { } key && values.TryGetValue(key, out var v))
            {
                lines[i] = $"{key}: {v}";
                used.Add(key);
            }
        }
        foreach (var (key, value) in values.Where(kv => !used.Contains(kv.Key)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            lines.Add($"{CanonicalKey(key)}: {value}");
        return lines;
    }

    /// <summary>The scenario values as text, in the form CoreBots compares ("True"/"False" for flags).</summary>
    private static Dictionary<string, string> Values(Dictionary<string, JsonElement>? cbo, ICollection<string> problems)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, element) in (cbo ?? []).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var value = element.ValueKind switch
            {
                JsonValueKind.True => "True",
                JsonValueKind.False => "False",
                JsonValueKind.String => element.GetString() ?? "",
                JsonValueKind.Null or JsonValueKind.Undefined => "",
                _ => element.GetRawText()
            };
            if (BoolKeys.Contains(key, StringComparer.OrdinalIgnoreCase) && bool.TryParse(value, out var flag))
                value = flag ? "True" : "False";
            if (key.IndexOfAny(['\r', '\n', ':']) >= 0 || value.IndexOfAny(['\r', '\n']) >= 0)
            {
                problems.Add($"CBO key '{key.ReplaceLineEndings(" ")}' was ignored: a key cannot hold ':' and no key or value can hold a line break.");
                continue;
            }
            result[key.Trim()] = value;
        }
        return result;
    }

    /// <summary>The key of a "Key: Value" line, or null for any other line.</summary>
    public static string? KeyOf(string line)
    {
        var at = line.IndexOf(": ", StringComparison.Ordinal);
        return at > 0 ? line[..at] : null;
    }

    public static string CanonicalKey(string key) =>
        KnownKeys.FirstOrDefault(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) ?? key;

    /// <summary>A file's "Key: Value" lines as a scenario map (values as strings, later lines of a key win).</summary>
    public static Dictionary<string, JsonElement> ParseFile(string path, ICollection<string> problems)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ReadFile(path, problems) ?? [])
        {
            if (KeyOf(line) is { } key)
                map[key] = ToElement(line[(key.Length + 2)..]);
        }
        return map;
    }

    /// <summary>The resolved lines as a scenario map, for an exported scenario (values only, no path).</summary>
    public static Dictionary<string, JsonElement> ToMap(IEnumerable<string> lines)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            // CoreBots takes the first line that starts with a key, so the first one wins here too.
            if (KeyOf(line) is { } key && !map.ContainsKey(key))
                map[key] = ToElement(line[(key.Length + 2)..]);
        }
        return map;
    }

    public static JsonElement ToElement(string value) => JsonSerializer.SerializeToElement(value);

    /// <summary>The value CoreBots reads for a key: the first line starting with it, the part between the first and second ": ".</summary>
    public static string? Read(IReadOnlyList<string> lines, string key)
    {
        var line = lines.FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal));
        var parts = line?.Split(": ");
        return parts is { Length: >= 2 } && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : null;
    }

    public static string ResolvePath(string file, string? scenarioPath)
    {
        if (Path.IsPathRooted(file))
            return file;
        var folder = string.IsNullOrEmpty(scenarioPath) ? null : Path.GetDirectoryName(scenarioPath);
        if (folder != null && File.Exists(Path.Combine(folder, file)))
            return Path.Combine(folder, file);
        return Path.GetFullPath(file);
    }

    private static string[]? ReadFile(string path, ICollection<string> problems)
    {
        try
        {
            return File.ReadAllLines(path);
        }
        catch (Exception ex)
        {
            // Only the exception type: its message carries the path, and CBO file names hold the account name.
            problems.Add($"The CBO file could not be read ({ex.GetType().Name}); its values are not used. The file name is left out on purpose.");
            return null;
        }
    }
}
