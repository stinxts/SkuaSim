using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Protocol;
using SkuaSim.Collector.Storage;

namespace SkuaSim.Collector.Parsing;

public sealed partial class PacketCollectorEngine
{
    /// <summary>Local archive of redacted packets (null = none, as in tests and replays).</summary>
    public RawPacketArchive? Archive { get; set; }

    private void ArchiveLocked(PacketDirection direction, string command, JObject payload, string? map)
    {
        if (Archive is { Enabled: true } archive && RawPacketArchive.Accepts(direction, command))
            archive.Add(PacketTimeUtc, direction, command, map, payload, NamesToHideLocked());
    }

    private RedactionNames NamesToHideLocked() => new(_selfPlayerEntityId, _selfUsername, _knownPlayerNames);

    /// <summary>Positional arguments as the registry names them: arg0 is the first one after the room ID.</summary>
    private static JObject ArgumentObject(IEnumerable<string> args)
    {
        var obj = new JObject();
        foreach (var arg in args)
            obj[$"arg{obj.Count}"] = long.TryParse(arg, out var number) ? number : arg;
        return obj;
    }
}
