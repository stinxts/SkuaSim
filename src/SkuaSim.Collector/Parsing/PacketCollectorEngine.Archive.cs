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
        // Packets of and inside a house are never stored (same rule as the sampler).
        if (Archive is { Enabled: true } archive && RawPacketArchive.Accepts(direction, command) &&
            !Diagnostics.PacketSchemaSampler.IsHousePayload(payload, map))
            archive.Add(PacketTimeUtc, direction, command, map, payload, NamesToHideLocked());
    }

    private RedactionNames NamesToHideLocked() => new(_selfPlayerEntityId, _selfUsername, _knownPlayerNames);
}
