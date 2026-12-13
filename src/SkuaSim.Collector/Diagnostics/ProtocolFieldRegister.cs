using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Diagnostics;

/// <summary>What was seen of one field: how often per JSON type, and the range of a registered numeric game field.</summary>
public sealed class FieldObservation
{
    /// <summary>JSON type (int, float, str, bool, null, obj, arr) -> times seen.</summary>
    public SortedDictionary<string, long> Types { get; set; } = new(StringComparer.Ordinal);

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public double? Min { get; set; }

    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public double? Max { get; set; }

    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;

    public void Merge(FieldObservation other)
    {
        foreach (var (type, count) in other.Types)
            Types[type] = Types.GetValueOrDefault(type) + count;
        Min = other.Min is { } min ? Math.Min(Min ?? min, min) : Min;
        Max = other.Max is { } max ? Math.Max(Max ?? max, max) : Max;
        if (other.FirstSeenUtc < FirstSeenUtc)
            FirstSeenUtc = other.FirstSeenUtc;
    }
}

/// <summary>
/// Every field of every command that is not count-only, kept as names, types and counts (plus the range of numbers that are
/// registered game data). It is how a new command or a new field shows up by itself. Each command owns a tree that grows
/// once per distinct field, so a repeated packet only increments counters. Not thread safe: the sampler locks around it.
/// </summary>
internal sealed class ProtocolFieldRegister
{
    private const int MaxDepth = 10;
    private const int MaxChildren = 400;
    private static readonly string[] TypeNames = { "obj", "arr", "int", "float", "str", "bool", "null" };

    private sealed class Node(Node? parent, string segment, DataVerdict verdict)
    {
        public readonly Node? Parent = parent;
        public readonly string Segment = segment;
        public readonly DataVerdict Verdict = verdict;
        public readonly long[] Counts = new long[TypeNames.Length];
        public double Min = double.PositiveInfinity, Max = double.NegativeInfinity;
        public DateTime FirstSeenUtc = DateTime.UtcNow;
        public Dictionary<string, Node>? Children;
    }

    private readonly Dictionary<(PacketDirection Direction, string Command), Node> _roots = new();

    public void Observe(PacketDirection direction, string command, JObject payload)
    {
        if (ProtocolRegistry.FindCommand(direction, command) is { CountOnly: true })
            return;
        if (!_roots.TryGetValue((direction, command), out var root))
            _roots[(direction, command)] = root = new Node(null, string.Empty, DataVerdict.Unknown);
        Walk(direction, command, root, payload, 0);
    }

    private static void Walk(PacketDirection direction, string command, Node node, JToken token, int depth)
    {
        var type = TypeIndex(token.Type);
        node.Counts[type]++;
        if (node.Verdict == DataVerdict.Account || depth >= MaxDepth)
            return; // an account value keeps its type only, and nothing below it is looked at

        if (node.Verdict == DataVerdict.Game && type is 2 or 3)
        {
            var value = token.Value<double>();
            node.Min = Math.Min(node.Min, value);
            node.Max = Math.Max(node.Max, value);
        }
        else if (token is JObject obj)
        {
            foreach (var prop in obj.Properties())
                Walk(direction, command, Child(direction, command, node, prop.Name, prop.Value is JContainer), prop.Value, depth + 1);
        }
        else if (token is JArray arr)
        {
            foreach (var item in arr)
                Walk(direction, command, Child(direction, command, node, "0", item is JContainer), item, depth + 1);
        }
    }

    private static Node Child(PacketDirection direction, string command, Node parent, string key, bool isContainer)
    {
        // Only display names are stored in the tree, so a player's name (a map key) is never kept, not even in memory.
        var segment = ProtocolRegistry.NormalizeSegment(key);
        if (parent.Children != null && parent.Children.TryGetValue(segment, out var known))
            return known;

        var path = PathOf(parent);
        segment = ProtocolRegistry.DisplayKey(direction, command, path, key, isContainer);
        parent.Children ??= new Dictionary<string, Node>(StringComparer.Ordinal);
        if (!parent.Children.TryGetValue(segment, out var child))
        {
            if (parent.Children.Count >= MaxChildren)
                segment = ProtocolRegistry.DynamicKey;
            if (!parent.Children.TryGetValue(segment, out child))
            {
                path.Add(segment);
                child = new Node(parent, segment, ProtocolRegistry.Classify(direction, command, path));
                parent.Children[segment] = child;
            }
        }
        return child;
    }

    private static List<string> PathOf(Node node)
    {
        var path = new List<string>();
        for (var n = node; n?.Parent != null; n = n.Parent)
            path.Insert(0, n.Segment);
        return path;
    }

    /// <summary>Takes what was observed since the last call: "in:ct" -> "m.#.intHP" -> observation. Keeps the trees.</summary>
    public Dictionary<string, Dictionary<string, FieldObservation>> TakeDelta()
    {
        var result = new Dictionary<string, Dictionary<string, FieldObservation>>(StringComparer.Ordinal);
        foreach (var ((direction, command), root) in _roots)
        {
            var fields = new Dictionary<string, FieldObservation>(StringComparer.Ordinal);
            Array.Clear(root.Counts);
            foreach (var child in root.Children?.Values ?? Enumerable.Empty<Node>())
                Drain(child, child.Segment, fields);
            if (fields.Count > 0)
                result[CommandKey(direction, command)] = fields;
        }
        return result;
    }

    private static void Drain(Node node, string path, Dictionary<string, FieldObservation> fields)
    {
        var seen = new FieldObservation { FirstSeenUtc = node.FirstSeenUtc };
        for (var i = 0; i < TypeNames.Length; i++)
            if (node.Counts[i] > 0)
                seen.Types[TypeNames[i]] = node.Counts[i];
        if (node.Max >= node.Min)
            (seen.Min, seen.Max) = (node.Min, node.Max);
        if (seen.Types.Count > 0)
            fields[path] = seen;
        Array.Clear(node.Counts);
        (node.Min, node.Max) = (double.PositiveInfinity, double.NegativeInfinity);
        foreach (var child in node.Children?.Values ?? Enumerable.Empty<Node>())
            Drain(child, path + "." + child.Segment, fields);
    }

    public static string CommandKey(PacketDirection direction, string command) => direction switch
    {
        PacketDirection.Outbound => "out:" + command,
        PacketDirection.System => "sys:" + command,
        _ => "in:" + command
    };

    public static (PacketDirection Direction, string Command) ParseCommandKey(string key) =>
        key.StartsWith("out:", StringComparison.Ordinal) ? (PacketDirection.Outbound, key[4..])
        : key.StartsWith("sys:", StringComparison.Ordinal) ? (PacketDirection.System, key[4..])
        : (PacketDirection.Inbound, key.StartsWith("in:", StringComparison.Ordinal) ? key[3..] : key);

    private static int TypeIndex(JTokenType type) => type switch
    {
        JTokenType.Object => 0,
        JTokenType.Array => 1,
        JTokenType.Integer => 2,
        JTokenType.Float => 3,
        JTokenType.Boolean => 5,
        JTokenType.Null or JTokenType.Undefined => 6,
        _ => 4
    };
}
