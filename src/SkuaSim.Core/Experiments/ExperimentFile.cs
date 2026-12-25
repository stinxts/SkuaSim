using System.Globalization;
using System.Text.Json.Nodes;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.Core.Experiments;

/// <summary>One thing that varies: its name and its values, each a patch on the scenario (<see cref="ScenarioPatch"/>).</summary>
public sealed record ExperimentPart(string Name, IReadOnlyList<(string Name, JsonObject Patch)> Values);

/// <summary>One choice of a value for every part. <see cref="Number"/> counts from 1 in the order of the file, the last part fastest.</summary>
public sealed class ExperimentCombination
{
    public required long Number { get; init; }
    public required int[] Choice { get; init; }
    public required string ScriptPath { get; init; }
    /// <summary>The scenario of this combination as JSON; every run reads its own copy.</summary>
    public required string ScenarioJson { get; init; }
}

/// <summary>
/// An experiment (JSON): a script, a base scenario, what varies and how often each combination runs. An unknown field is an error, because a
/// typing mistake that is ignored would compare two equal runs.
/// </summary>
public sealed class ExperimentFile
{
    private const int DefaultSeeds = 5;
    private static readonly string[] Fields = ["name", "description", "script", "scenario", "limits", "seeds", "vary", "mode", "goal"];

    public string Name { get; private init; } = "";
    public string? Description { get; private init; }
    public string? ScenarioPath { get; private init; }
    public IReadOnlyList<ExperimentPart> Parts { get; private init; } = [];
    public IReadOnlyList<int> Seeds { get; private init; } = [];
    /// <summary>The file names every seed, so no others are added for a closer look.</summary>
    public bool SeedsAreListed { get; private init; }
    /// <summary>"all", "step" or null (chosen by the number of combinations).</summary>
    public string? Mode { get; private init; }
    public IReadOnlyList<ExperimentGoal> Goals { get; private init; } = [];
    public IReadOnlyList<string> Notes { get; private init; } = [];

    private JsonObject _base = new();
    private Func<string, string> _resolveScript = s => s;

    public long Combinations => Parts.Aggregate(1L, (n, p) => checked(n * p.Values.Count));

    /// <param name="resolveScript">Finds a script the way the CLI does (relative to Skua's Scripts folder).</param>
    public static ExperimentFile Load(string path, Func<string, string> resolveScript)
    {
        var json = ScenarioPatch.Parse(File.ReadAllText(path), Path.GetFileName(path));
        var problems = json.Select(f => f.Key).Where(k => !Fields.Contains(k)).Select(k => $"unknown field '{k}' (known: {string.Join(", ", Fields)})").ToList();
        var notes = new List<string>();
        T? Read<T>(string field) where T : class
        {
            if (json[field] is not { } node)
                return null;
            if (typeof(T) == typeof(string) && node is JsonValue value && value.TryGetValue<string>(out var text))
                return (T)(object)text;
            if (node is T typed && typeof(T) != typeof(string))
                return typed;
            problems.Add($"'{field}' has the wrong type");
            return null;
        }

        var scenarioPath = Read<string>("scenario") is { } relative ? Path.GetFullPath(relative, Path.GetDirectoryName(Path.GetFullPath(path))!) : null;
        var scenario = new JsonObject();
        if (scenarioPath != null)
        {
            if (File.Exists(scenarioPath))
                scenario = ScenarioPatch.Parse(File.ReadAllText(scenarioPath), Path.GetFileName(scenarioPath));
            else
                problems.Add($"scenario file not found: {scenarioPath}");
        }

        var limits = Read<JsonObject>("limits");
        void CheckPatch(JsonObject patch, string where)
        {
            problems.AddRange(ScenarioPatch.Problems(patch).Select(p => $"{where}: {p}"));
            foreach (var field in ScenarioPatch.FieldsSet(patch))
                if (field == "seed")
                    problems.Add($"{where}: the seeds are the experiment's own (\"seeds\"), so that all combinations run under the same luck");
                else if (field == "limits.maxrealseconds")
                    problems.Add($"{where}: a limit of real time would make the result depend on how busy the PC is; use maxVirtualMinutes");
        }
        if (limits != null)
        {
            var patch = new JsonObject { ["limits"] = limits.DeepClone() };
            CheckPatch(patch, "limits");
            ScenarioPatch.Apply(scenario, patch);
        }
        if (Read<string>("script") is { } script)
            ScenarioPatch.Apply(scenario, new JsonObject { ["script"] = script });

        var goals = ReadGoals(json["goal"], problems);
        var mode = Read<string>("mode");
        if (mode is not (null or "all" or "step"))
            problems.Add($"'mode' is \"all\" or \"step\", not \"{mode}\"");
        var parts = ReadParts(Read<JsonArray>("vary"), CheckPatch, problems);

        var probe = new Scenario();
        if (problems.Count == 0)
        {
            try
            {
                probe = Scenario.FromJson(scenario.ToJsonString(), scenarioPath);
            }
            catch (System.Text.Json.JsonException ex)
            {
                problems.Add($"the scenario cannot be read: {ex.Message}");
            }
        }
        if (string.IsNullOrWhiteSpace(probe.Script) && problems.Count == 0 && !parts.Any(p => p.Values.All(v => ScenarioPatch.FieldsSet(v.Patch).Contains("script"))))
            problems.Add("no \"script\", neither in the experiment nor in the scenario");
        if (probe.Limits.MaxRealSeconds > 0)
            notes.Add($"The scenario's limit of {probe.Limits.MaxRealSeconds:0.#} s of real time is not used: it would make the result depend on how busy the PC is.");
        var seeds = ReadSeeds(json["seeds"], probe.Seed ?? SimulationRunner.DefaultSeed, out var listed, problems);

        if (problems.Count > 0)
            throw new InvalidDataException($"{Path.GetFileName(path)}:\n" + string.Join("\n", problems.Distinct().Select(p => "  - " + p)));

        // One start for all runs, whenever each of them begins.
        if (probe.StartAtCurrentTime)
            ScenarioPatch.Apply(scenario, new JsonObject { ["startAtCurrentTime"] = false, ["startDate"] = Iso(probe.ResolveStartUtc()) });

        return new ExperimentFile
        {
            Name = Read<string>("name") ?? Path.GetFileNameWithoutExtension(path), Description = Read<string>("description"), ScenarioPath = scenarioPath, Parts = parts, Seeds = seeds,
            SeedsAreListed = listed, Mode = mode, Goals = goals, Notes = notes, _base = scenario, _resolveScript = resolveScript
        };
    }

    /// <summary>An experiment made by code: the same rules without a file.</summary>
    public static ExperimentFile Of(string name, JsonObject scenario, string? scenarioPath, string script, IReadOnlyList<int> seeds, IReadOnlyList<ExperimentPart> parts)
    {
        ScenarioPatch.Apply(scenario, new JsonObject { ["script"] = script });
        return new ExperimentFile { Name = name, ScenarioPath = scenarioPath, Seeds = seeds, SeedsAreListed = true, Mode = "all", Parts = parts, Goals = DefaultGoals, _base = scenario };
    }

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static List<ExperimentPart> ReadParts(JsonArray? vary, Action<JsonObject, string> checkPatch, List<string> problems)
    {
        var parts = new List<ExperimentPart>();
        foreach (var node in vary ?? [])
        {
            var name = (node as JsonObject)?["name"] is JsonValue n && n.TryGetValue<string>(out var text) ? text.Trim() : "";
            if (node is not JsonObject part || name == "" || part["values"] is not JsonObject { Count: > 0 } values)
            {
                problems.Add("each entry of 'vary' needs a \"name\" and \"values\": { \"value name\": { scenario fields }, ... }");
                continue;
            }
            foreach (var key in part.Select(f => f.Key).Where(k => k is not ("name" or "values")))
                problems.Add($"vary '{name}': unknown field '{key}' (known: name, values)");
            if (parts.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                problems.Add($"vary: two parts are called '{name}'");
            var patches = new List<(string, JsonObject)>();
            foreach (var (value, patch) in values)
            {
                if (patch is not JsonObject fields)
                {
                    problems.Add($"vary '{name}' / '{value}': an object with scenario fields is needed ({{}} leaves the scenario as it is)");
                    continue;
                }
                checkPatch(fields, $"vary '{name}' / '{value}'");
                patches.Add((value, fields));
            }
            parts.Add(new ExperimentPart(name, patches));
        }

        // Two parts that set the same field: the table would name a value that was not in the run.
        for (var a = 0; a < parts.Count; a++)
            for (var b = a + 1; b < parts.Count; b++)
            {
                var first = parts[a].Values.SelectMany(v => ScenarioPatch.FieldsSet(v.Patch)).ToHashSet();
                var both = parts[b].Values.SelectMany(v => ScenarioPatch.FieldsSet(v.Patch)).Distinct()
                    .FirstOrDefault(f => first.Any(o => o == f || o.StartsWith(f + ".", StringComparison.Ordinal) || f.StartsWith(o + ".", StringComparison.Ordinal)));
                if (both != null)
                    problems.Add($"vary: '{parts[a].Name}' and '{parts[b].Name}' both set '{both}', so one would undo the other; put them into one part");
            }
        return parts;
    }

    private static List<int> ReadSeeds(JsonNode? node, int first, out bool listed, List<string> problems)
    {
        listed = node is JsonArray;
        if (node is JsonArray list)
        {
            var seeds = new List<int>();
            foreach (var entry in list)
                if (entry is JsonValue v && v.TryGetValue<int>(out var seed) && !seeds.Contains(seed))
                    seeds.Add(seed);
                else
                    problems.Add("'seeds' as a list needs different whole numbers");
            if (list.Count == 0)
                problems.Add("'seeds' is empty");
            return seeds;
        }
        var count = DefaultSeeds;
        if (node != null && !(node is JsonValue value && value.TryGetValue(out count) && count is >= 1 and <= 10_000))
            problems.Add("'seeds' is a number from 1 to 10000 or a list of seeds");
        return SeedsFrom(first, Math.Max(1, Math.Min(count, 10_000)));
    }

    public static List<int> SeedsFrom(int first, int count) => Enumerable.Range(0, count).Select(i => unchecked(first + i)).ToList();

    private static readonly IReadOnlyList<ExperimentGoal> DefaultGoals = [ExperimentGoal.Parse("success", null), ExperimentGoal.Parse("time", null)];

    private static IReadOnlyList<ExperimentGoal> ReadGoals(JsonNode? node, List<string> problems)
    {
        if (node == null)
            return DefaultGoals;
        var goals = new List<ExperimentGoal>();
        foreach (var entry in node is JsonArray list ? list.ToList() : [node])
        {
            try
            {
                if (entry is JsonValue v && v.TryGetValue<string>(out var name))
                    goals.Add(ExperimentGoal.Parse(name, null));
                else if (entry is JsonObject o && o["number"] is JsonValue n && n.TryGetValue<string>(out var number) && o.All(f => f.Key is "number" or "best"))
                    goals.Add(ExperimentGoal.Parse(number, o["best"]?.ToString()));
                else
                    problems.Add("'goal' is a name, { \"number\": ..., \"best\": \"high\" or \"low\" }, or a list of these");
            }
            catch (InvalidDataException ex)
            {
                problems.Add(ex.Message);
            }
        }
        if (goals.Count == 0 && problems.Count == 0)
            problems.Add("'goal' is empty");
        return goals;
    }

    // ---------------------------------------------------------------- combinations

    public ExperimentCombination Combination(int[] choice)
    {
        var scenario = (JsonObject)_base.DeepClone();
        long number = 0;
        for (var i = 0; i < Parts.Count; i++)
        {
            number = number * Parts[i].Values.Count + choice[i];
            ScenarioPatch.Apply(scenario, Parts[i].Values[choice[i]].Patch);
        }
        var json = scenario.ToJsonString();
        return new ExperimentCombination { Number = number + 1, Choice = [.. choice], ScenarioJson = json, ScriptPath = _resolveScript(Scenario.FromJson(json, ScenarioPath).Script ?? "") };
    }

    public int[] ChoiceOf(long number)
    {
        if (number < 1 || number > Combinations)
            throw new InvalidDataException($"There is no combination {number}: this experiment has {Combinations}.");
        var rest = number - 1;
        var choice = new int[Parts.Count];
        for (var i = Parts.Count - 1; i >= 0; i--)
            (rest, choice[i]) = (rest / Parts[i].Values.Count, (int)(rest % Parts[i].Values.Count));
        return choice;
    }
}
