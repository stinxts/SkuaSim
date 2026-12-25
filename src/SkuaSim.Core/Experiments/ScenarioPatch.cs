using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.Core.Experiments;

/// <summary>
/// A change to a scenario, written as a piece of scenario JSON: objects are merged field by field, anything else replaces what was there, null
/// removes a field (its default counts again), and a list written as <c>"name+"</c> is added to the list instead of replacing it. Field names
/// come from the scenario model itself, so a new scenario field needs no code here.
/// </summary>
public static class ScenarioPatch
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static JsonObject Parse(string json, string what)
    {
        try
        {
            return JsonNode.Parse(json, null, Lenient) as JsonObject ?? throw new InvalidDataException($"{what}: a JSON object is needed.");
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) // ArgumentException: the same field twice
        {
            throw new InvalidDataException($"{what}: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------- merging

    /// <summary>Changes <paramref name="target"/> by <paramref name="patch"/>.</summary>
    public static void Apply(JsonObject target, JsonObject patch)
    {
        foreach (var (written, value) in patch)
        {
            var name = NameOf(written, out var adds);
            var key = KeyOf(target, name) ?? name;
            if (value == null)
                target.Remove(key);
            else if (adds)
            {
                if (target[key] is not JsonArray list)
                    target[key] = list = new JsonArray();
                foreach (var entry in value.AsArray())
                    list.Add(entry?.DeepClone());
            }
            else if (value is JsonObject inner && target[key] is JsonObject existing)
                Apply(existing, inner);
            else if (value is JsonObject fresh)
            {
                var made = new JsonObject();
                target[key] = made;
                Apply(made, fresh); // its own "name+" and null fields mean the same here
            }
            else
                target[key] = value.DeepClone();
        }
    }

    private static string NameOf(string written, out bool adds)
    {
        adds = written.Length > 1 && written[^1] == '+';
        return adds ? written[..^1] : written;
    }

    // Scenario files are read without regard to case.
    private static string? KeyOf(JsonObject target, string name) =>
        target.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The fields a patch sets, as "player.class"; the lists it only adds to are left out.</summary>
    public static IEnumerable<string> FieldsSet(JsonObject patch, string prefix = "")
    {
        foreach (var (written, value) in patch)
        {
            var name = NameOf(written, out var adds);
            if (adds)
                continue;
            var path = prefix + name.ToLowerInvariant();
            if (value is JsonObject { Count: > 0 } inner)
                foreach (var field in FieldsSet(inner, path + "."))
                    yield return field;
            else
                yield return path;
        }
    }

    // ---------------------------------------------------------------- checking

    /// <summary>What is wrong with a patch: fields the scenario does not have, and values of the wrong type.</summary>
    public static List<string> Problems(JsonObject patch)
    {
        var problems = new List<string>();
        Check(patch, typeof(Scenario), "", problems);
        if (problems.Count > 0)
            return problems;
        try
        {
            var applied = new JsonObject();
            Apply(applied, patch);
            applied.Deserialize<Scenario>(Scenario.JsonOptions);
        }
        catch (JsonException ex)
        {
            problems.Add($"a value of the wrong type at {ex.Path?.TrimStart('$', '.')}");
        }
        return problems;
    }

    private static void Check(JsonNode? node, Type type, string path, List<string> problems)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (node == null || type == typeof(JsonElement))
            return;
        if (type != typeof(string) && typeof(IDictionary).IsAssignableFrom(type))
        {
            if (node is JsonObject entries)
                foreach (var (key, value) in entries)
                    Check(value, type.GetGenericArguments()[1], $"{path}{key}.", problems);
            else
                problems.Add($"'{path.TrimEnd('.')}' must be an object");
            return;
        }
        if (type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
        {
            if (node is JsonArray list)
                foreach (var entry in list)
                    Check(entry, type.GetGenericArguments()[0], path, problems);
            else
                problems.Add($"'{path.TrimEnd('.')}' must be a list");
            return;
        }
        if (!type.IsClass || type == typeof(string))
            return;
        if (node is not JsonObject fields)
        {
            problems.Add($"'{path.TrimEnd('.')}' must be an object");
            return;
        }
        var known = type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() == null).ToList();
        foreach (var (written, value) in fields)
        {
            var name = NameOf(written, out var adds);
            if (known.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } property)
                problems.Add($"unknown field '{path}{name}' (known: {string.Join(", ", known.Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)))})");
            else if (adds && value is not JsonArray)
                problems.Add($"'{path}{written}' adds to a list, so it needs a list");
            else
                Check(value, property.PropertyType, $"{path}{name}.", problems);
        }
    }
}
