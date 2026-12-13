using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Diagnostics;

/// <summary>
/// The field register, and packet_schemas.json on disk. Everything written passes the registry's allowlist, the stored
/// samples included, so a rule that gets stricter also cleans what older builds kept. A file that cannot be read is never
/// replaced: what is pending stays in memory and the problem is reported.
/// </summary>
public sealed partial class PacketSchemaSampler
{
    public const string CoverageFileName = "coverage_report.md";

    private readonly ProtocolFieldRegister _register = new();
    private Dictionary<string, Dictionary<string, FieldObservation>> _unsavedFields = new(StringComparer.Ordinal);

    /// <summary>Summary of the last coverage report written, for the plugin's menu.</summary>
    public CoverageSummary? LastCoverage { get; private set; }

    /// <summary>Why packet_schemas.json could not be saved last time; null when it was.</summary>
    public string? SaveProblem { get; private set; }

    /// <summary>True when anything is unsaved, also counts that do not justify a periodic write yet (end of session).</summary>
    public bool HasUnsavedData
    {
        get
        {
            lock (_sync)
                return _pendingBuckets.Count > 0 || _pendingCommandCounts.Count > 0 || _unsavedFields.Count > 0;
        }
    }

    /// <summary>Registers the fields of one packet (names, types, counts; never a value except the range of game numbers).</summary>
    public void ObserveFields(PacketDirection direction, string command, JObject payload)
    {
        if (!Enabled || payload == null || IsHousePayload(payload, null))
            return;
        if (command == InventoryCommand)
            payload = TrimInventoryPayload(payload);
        lock (_sync)
            _register.Observe(direction, command, payload);
    }

    /// <summary>Registers and samples a packet sent by the client, given as <see cref="ArgumentObject"/>.</summary>
    public void ObserveOutbound(string command, JObject payload, int selfEntityId, string? selfUsername, string? mapContext)
    {
        if (!Enabled || ProtocolRegistry.FindCommand(PacketDirection.Outbound, command) is { CountOnly: true })
            return;
        ObserveFields(PacketDirection.Outbound, command, payload);
        CaptureCore("out_" + command, command, payload, selfEntityId, selfUsername, mapContext: null, MaxSkeletonSamplesPerCommand);
    }

    /// <summary>Registers the keys of an object read from the client's memory. False when there was nothing to read.</summary>
    public bool ObserveClientObject(string path, string? json)
    {
        JToken token;
        try
        {
            token = JToken.Parse(string.IsNullOrWhiteSpace(json) ? "null" : json);
        }
        catch (JsonException)
        {
            return false;
        }
        if (token is not JContainer { HasValues: true })
            return false;
        ObserveFields(PacketDirection.Inbound, ProtocolRegistry.ClientObjectPrefix + path, token as JObject ?? new JObject { ["list"] = token });
        return true;
    }

    private static (PacketDirection Direction, string Command) CommandOf(string category, string command) =>
        category.StartsWith("out_", StringComparison.Ordinal) ? (PacketDirection.Outbound, command)
        : command.StartsWith("sysxml:", StringComparison.Ordinal) ? (PacketDirection.System, command["sysxml:".Length..])
        : category.StartsWith("proto_str_", StringComparison.Ordinal) || category.StartsWith("skeleton_str_", StringComparison.Ordinal)
            ? (PacketDirection.Inbound, "str:" + command)
            : (PacketDirection.Inbound, command);

    private static JObject Sanitize(string category, string command, JObject payload, RedactionNames names)
    {
        var (direction, name) = CommandOf(category, command);
        if (category.StartsWith("proto_str_", StringComparison.Ordinal) && payload["args"] is JArray legacyArguments)
            payload = ArgumentObject(command, legacyArguments.Skip(1));
        var copy = (JObject)ProtocolRedactor.Redact(direction, name, payload, names, maxArrayItems: 8);
        // MaskAuraPayload already reduced these lists to numbers and aura names seen in aura packets.
        if (command == "auSnap" && payload["au"] is JArray auras)
            copy["au"] = new JArray(auras.Take(8).Select(a => a.DeepClone()));
        return copy;
    }

    public void FlushToFiles(string primarySchemaPath, IEnumerable<string>? mirrorSchemaPaths = null)
    {
        Dictionary<string, List<PacketSchemaSample>> samples;
        Dictionary<string, long> counts;
        Dictionary<string, Dictionary<string, FieldObservation>> fields;
        lock (_sync)
        {
            MergeFields(_unsavedFields, _register.TakeDelta());
            if (_pendingBuckets.Count == 0 && _pendingCommandCounts.Count == 0 && _unsavedFields.Count == 0)
                return;
            samples = new Dictionary<string, List<PacketSchemaSample>>(_pendingBuckets, StringComparer.OrdinalIgnoreCase);
            counts = new Dictionary<string, long>(_pendingCommandCounts, StringComparer.Ordinal);
            fields = _unsavedFields;
            _pendingBuckets.Clear();
            _pendingCommandCounts.Clear();
            _unsavedFields = new(StringComparer.Ordinal);
            _countsSinceFlush = 0;
            _dirty = false;
        }

        try
        {
            Save(primarySchemaPath, mirrorSchemaPaths, samples, counts, fields);
            SaveProblem = null;
        }
        catch (Exception ex)
        {
            SaveProblem = $"{ex.GetType().Name}: {ex.Message}";
            lock (_sync)
            {
                foreach (var (category, list) in samples)
                    _pendingBuckets[category] = _pendingBuckets.TryGetValue(category, out var newer) ? list.Concat(newer).ToList() : list;
                foreach (var (name, count) in counts)
                    _pendingCommandCounts[name] = _pendingCommandCounts.GetValueOrDefault(name) + count;
                MergeFields(_unsavedFields, fields);
                _dirty = true;
            }
            throw;
        }
    }

    private void Save(string primarySchemaPath, IEnumerable<string>? mirrorSchemaPaths, Dictionary<string, List<PacketSchemaSample>> samples,
        Dictionary<string, long> counts, Dictionary<string, Dictionary<string, FieldObservation>> fields)
    {
        using var mutex = new Mutex(false, BuildMutexName(primarySchemaPath));
        bool owned;
        try
        {
            owned = mutex.WaitOne(TimeSpan.FromSeconds(10));
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }
        if (!owned)
            throw new TimeoutException("another client is writing packet_schemas.json");

        try
        {
            var doc = LoadDocument(primarySchemaPath);
            if (doc.FilteredWith != ProtocolRegistry.Fingerprint) // an older Collector writing the file drops the mark
                CleanStoredSamples(doc);
            foreach (var (category, list) in samples)
                AddSamples(doc, category, list);
            DropReplacedSkeletons(doc);
            foreach (var (name, count) in counts)
                doc.CommandCounts[name] = doc.CommandCounts.GetValueOrDefault(name) + count;
            MergeFields(doc.Fields, fields);

            doc.Note = "Anonymized AQW protocol data accumulated across sessions. A value is kept only when its field is registered as game data; anything else is its type and size. 'Fields' lists every field seen, 'CommandCounts' holds names and counts only.";
            doc.LastUpdatedUtc = DateTime.UtcNow;
            doc.TotalFlushesMerged++;
            doc.CommandCounts = doc.CommandCounts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

            var text = JsonConvert.SerializeObject(doc, Formatting.Indented);
            var (report, summary) = ProtocolCoverage.Build(doc);
            LastCoverage = summary;
            WriteAtomic(primarySchemaPath, text);
            TryWriteReport(primarySchemaPath, report);
            foreach (var mirror in mirrorSchemaPaths ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(mirror) ||
                    string.Equals(Path.GetFullPath(mirror), Path.GetFullPath(primarySchemaPath), StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    WriteAtomic(mirror, text);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue; // a mirror is a copy: the next flush writes it again
                }
                TryWriteReport(mirror, report);
            }
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static void TryWriteReport(string schemaPath, string report)
    {
        try
        {
            WriteAtomic(Path.Combine(Path.GetDirectoryName(schemaPath) ?? ".", CoverageFileName), report);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // open in an editor: it is rebuilt from packet_schemas.json at every flush
        }
    }

    /// <summary>The stored document; a new one only when there is no file. Throws when the file cannot be read.</summary>
    private static PacketSchemaDocument LoadDocument(string path)
    {
        if (!File.Exists(path))
            return new PacketSchemaDocument();
        return Parse(File.ReadAllText(path, Encoding.UTF8));
    }

    private static PacketSchemaDocument Parse(string json)
    {
        var doc = JsonConvert.DeserializeObject<PacketSchemaDocument>(json) ?? throw new InvalidDataException("packet_schemas.json is empty");
        doc.Categories = new Dictionary<string, List<PacketSchemaSample>>(doc.Categories ?? new(), StringComparer.OrdinalIgnoreCase);
        doc.Fields = new Dictionary<string, Dictionary<string, FieldObservation>>(doc.Fields ?? new(), StringComparer.Ordinal);
        var storedCounts = doc.CommandCounts ?? new();
        doc.CommandCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (name, count) in storedCounts)
        {
            var directed = WithDirection(name);
            doc.CommandCounts[directed] = doc.CommandCounts.GetValueOrDefault(directed) + count;
        }
        return doc;
    }

    /// <summary>Builds before 1.11 counted what the client sent as received: "sysxml:sys:login" becomes "sysxml:out:sys:login".</summary>
    private static string WithDirection(string countName)
    {
        const string old = "sysxml:sys:";
        if (!countName.StartsWith(old, StringComparison.Ordinal))
            return countName;
        var action = countName[old.Length..];
        return SmartFoxActions.SentOnly.Contains(action) ? "sysxml:out:sys:" + action
            : SmartFoxActions.Both.Contains(action) ? countName // an old count of these cannot be told apart
            : "sysxml:in:sys:" + action;
    }

    /// <summary>
    /// The text of packet_schemas.json with every stored sample filtered by the current rules: used before it leaves the
    /// PC (Export for Sharing). Throws when the text is not a readable document.
    /// </summary>
    public static string RedactDocument(string json)
    {
        var doc = Parse(json);
        CleanStoredSamples(doc);
        return JsonConvert.SerializeObject(doc, Formatting.Indented);
    }

    private static void CleanStoredSamples(PacketSchemaDocument doc)
    {
        foreach (var category in doc.Categories.Keys.ToList())
        {
            var stored = doc.Categories[category];
            doc.Categories[category] = new List<PacketSchemaSample>(stored.Count);
            var cleaned = new List<PacketSchemaSample>(stored.Count);
            foreach (var sample in stored)
            {
                // The player's own house was sampled by old builds.
                if (sample?.Payload == null || IsHousePayload(sample.Payload, sample.MapContext))
                    continue;
                var (direction, command) = CommandOf(category, sample.Command);
                if (ProtocolRegistry.FindCommand(direction, command) is { CountOnly: true })
                    continue;
                sample.Payload = Sanitize(category, sample.Command, sample.Payload, new RedactionNames());
                // A sample taken before its field was registered gives its place to a new, readable one.
                if (ProtocolRedactor.HidesGameData(direction, command, sample.Payload))
                    continue;
                sample.MapContext = (sample.MapContext ?? string.Empty).Trim().ToLowerInvariant();
                sample.ShapeKey = string.Empty;
                cleaned.Add(sample);
            }
            AddSamples(doc, category, cleaned);
            if (doc.Categories[category].Count == 0)
                doc.Categories.Remove(category);
        }
        DropReplacedSkeletons(doc);
        doc.FilteredWith = ProtocolRegistry.Fingerprint;
    }

    private static void DropReplacedSkeletons(PacketSchemaDocument doc)
    {
        // Once a command is registered its readable samples replace the older value-free ones.
        foreach (var category in doc.Categories.Keys.Where(c => c.StartsWith("skeleton_", StringComparison.OrdinalIgnoreCase)).ToList())
            if (doc.Categories.ContainsKey("proto_" + category["skeleton_".Length..]))
                doc.Categories.Remove(category);
    }

    private static void AddSamples(PacketSchemaDocument doc, string category, List<PacketSchemaSample> samples)
    {
        if (!doc.Categories.TryGetValue(category, out var stored))
            doc.Categories[category] = stored = new List<PacketSchemaSample>();
        var shapes = stored.Select(s => s.ShapeKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keySets = stored.Select(s => KeySignature(s.Payload)).ToHashSet(StringComparer.Ordinal);
        var max = MaxSamplesFor(category);
        foreach (var sample in samples)
        {
            if (string.IsNullOrWhiteSpace(sample.ShapeKey))
                sample.ShapeKey = ComputeShapeKey(sample.Command, sample.MapContext, sample.Payload);
            var keySet = KeySignature(sample.Payload);
            if ((stored.Count < max || (!keySets.Contains(keySet) && stored.Count < max * 2)) && shapes.Add(sample.ShapeKey))
            {
                stored.Add(sample);
                keySets.Add(keySet);
            }
        }
    }

    private static void MergeFields(Dictionary<string, Dictionary<string, FieldObservation>> target,
        Dictionary<string, Dictionary<string, FieldObservation>> source)
    {
        foreach (var (command, fields) in source)
        {
            if (!target.TryGetValue(command, out var known))
                target[command] = known = new Dictionary<string, FieldObservation>(StringComparer.Ordinal);
            foreach (var (path, observation) in fields)
            {
                if (known.TryGetValue(path, out var stored))
                    stored.Merge(observation);
                else
                    known[path] = observation;
            }
        }
    }
}

/// <summary>SmartFox actions the AQW client sends (SmartFoxClient.send in Game4000r9.swf) and those that go both ways.</summary>
public static class SmartFoxActions
{
    public static readonly IReadOnlySet<string> SentOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "verChk", "login", "getRmList", "autoJoin", "joinRoom", "createRoom", "setRvars", "setUvars", "setBvars", "loadB", "addB", "clearB",
        "setB", "asObj", "asObjG", "roundTrip", "xtReq"
    };

    public static readonly IReadOnlySet<string> Both = new HashSet<string>(StringComparer.Ordinal)
    {
        "logout", "pubMsg", "prvMsg", "modMsg", "rndK", "leaveRoom", "swSpec", "roomB", "remB", "bPrm"
    };
}
