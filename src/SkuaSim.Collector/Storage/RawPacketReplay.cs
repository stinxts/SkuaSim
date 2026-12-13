using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Storage;

/// <summary>One archived packet, as redacted when it was written.</summary>
public sealed record ArchivedPacket(DateTime Utc, PacketDirection Direction, string Command, string Map, JToken Payload);

/// <summary>
/// Offline reader of <see cref="RawPacketArchive"/>: gives the packets back, or runs them through the current parsers at
/// their original times. Limits: the combat stream and the pickups are not in the archive, so a replay rebuilds the quest,
/// item, shop and drop data, not the combat statistics; every client is replayed alone, so a kill that several clients of
/// the PC saw counts once per client. A replay is for studying, never to be merged into the live database.
/// </summary>
public static class RawPacketReplay
{
    private static readonly Regex Masked = new(@"^<(int|float|bool|str):\d+>$", RegexOptions.CultureInvariant);

    /// <summary>The archive's files, grouped by client session and in writing order.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Sessions(string directory) =>
        Directory.GetFiles(directory, "raw_*")
            .Where(f => f.EndsWith(".jsonl", StringComparison.Ordinal) || f.EndsWith(".jsonl.gz", StringComparison.Ordinal))
            .Select(f => (Path: f, Name: Path.GetFileName(f).Split('.')[0].Split('_')))
            .Where(f => f.Name.Length == 4)
            .GroupBy(f => f.Name[2], StringComparer.Ordinal)
            .Select(g => (IReadOnlyList<string>)g.OrderBy(f => f.Name[3], StringComparer.Ordinal)
                .GroupBy(f => f.Name[3], StringComparer.Ordinal).Select(p => p.First().Path).ToList())
            .OrderBy(g => Path.GetFileName(g[0]), StringComparer.Ordinal)
            .ToList();

    public static IEnumerable<ArchivedPacket> Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using Stream source = path.EndsWith(".gz", StringComparison.Ordinal) ? new GZipStream(file, CompressionMode.Decompress) : file;
        using var reader = new StreamReader(source, Encoding.UTF8);
        var definitions = new Dictionary<string, JToken>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } text)
        {
            JObject line;
            try
            {
                using var json = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
                line = JObject.Load(json);
            }
            catch (JsonException)
            {
                continue; // last line of a client that died while writing
            }
            if (line["format"]?.Value<int>() > RawPacketArchive.FormatVersion)
                throw new InvalidDataException($"{Path.GetFileName(path)} was written by a newer Collector (archive format {line["format"]}).");
            if (line["def"]?.Value<string>() is { } hash)
                definitions[hash] = line["p"]!;
            else if (line["c"]?.Value<string>() is { } command && line["p"] is { } payload)
                yield return new ArchivedPacket(
                    DateTime.Parse(line["t"]!.Value<string>()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                    line["d"]?.Value<string>() == "in" ? PacketDirection.Inbound : PacketDirection.Outbound,
                    command, line["m"]?.Value<string>() ?? string.Empty, Resolve(payload, definitions));
        }
    }

    private static JToken Resolve(JToken token, Dictionary<string, JToken> definitions) => token switch
    {
        JObject obj when obj["$ref"]?.Value<string>() is { } hash => definitions.TryGetValue(hash, out var def) ? def.DeepClone() : new JObject(),
        JObject obj => new JObject(obj.Properties().Select(p => new JProperty(p.Name, Resolve(p.Value, definitions)))),
        JArray arr => new JArray(arr.Select(item => Resolve(item, definitions))),
        _ => token.DeepClone()
    };

    /// <summary>Feeds one archived packet to the parsers at the time it originally arrived.</summary>
    public static void Feed(PacketCollectorEngine engine, ArchivedPacket packet) => engine.AtPacketTime(packet.Utc, () =>
    {
        if (packet.Direction == PacketDirection.Outbound)
        {
            var args = ((JObject)packet.Payload).Properties().Where(p => p.Name != "cmd").Select(p => p.Value.ToString());
            engine.ProcessClientPacket($"%xt%zm%{packet.Command}%0%{string.Join("%", args)}%");
        }
        else if (packet.Command.StartsWith("str:", StringComparison.Ordinal))
        {
            var parts = new JArray(packet.Command[4..], "-1");
            // The only string packet archived is a refused item during a turn-in, without its text: both texts mean the same.
            parts.Add(PacketCollectorEngine.RefusedItemWarnings[0]);
            engine.ProcessExtensionPacketJObject(new JObject { ["params"] = new JObject { ["type"] = "str", ["dataObj"] = parts } });
        }
        else
        {
            engine.ProcessExtensionPacketJObject(new JObject { ["params"] = new JObject { ["type"] = "json", ["dataObj"] = WithoutMasks(packet.Payload) } });
        }
    });

    /// <summary>A masked value ("&lt;int:3&gt;") says nothing, so its key is left out, as if the server had not sent it.</summary>
    private static JToken WithoutMasks(JToken token) => token switch
    {
        JObject obj => new JObject(obj.Properties().Where(p => !IsMask(p.Value)).Select(p => new JProperty(p.Name, WithoutMasks(p.Value)))),
        JArray arr => new JArray(arr.Where(item => !IsMask(item)).Select(WithoutMasks)),
        _ => token.DeepClone()
    };

    private static bool IsMask(JToken token) => token.Type == JTokenType.String && Masked.IsMatch(token.Value<string>()!);

    /// <summary>Runs a whole archive through the current parsers into a new, separate database.</summary>
    public static GameDatabase Rebuild(string directory)
    {
        var db = new GameDatabase();
        foreach (var session in Sessions(directory))
        {
            var engine = new PacketCollectorEngine();
            engine.SchemaSampler.Enabled = false;
            var last = DateTime.MinValue;
            foreach (var packet in session.SelectMany(Read))
            {
                if (packet.Utc > last)
                    last = packet.Utc;
                Feed(engine, packet);
            }
            if (last == DateTime.MinValue)
                continue;
            engine.AtPacketTime(last.AddMinutes(1), () =>
            {
                engine.CloseSession();
                GameDatabaseStore.MergeInto(db, engine.TakeDeltaSnapshot());
            });
        }
        return db;
    }
}
