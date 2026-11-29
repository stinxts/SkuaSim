using System.Globalization;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

public sealed partial class PacketCollectorEngine
{
    public const string ArmyMapCapsFileName = "ArmyMapCaps.txt";

    /// <summary>
    /// Reads Army Farmer Joe's learned room caps (ArmyMapCaps.txt lines "map=cap", appended as it learns; CoreArmyFJ keeps
    /// the last value of a map, which can be lower: a refused join proves the room was full with that many players). Only
    /// map names and numbers are read. Returns the number of maps recorded in the delta.
    /// </summary>
    public int ImportArmyMapCaps(IEnumerable<string> lines, DateTime fileWriteUtc)
    {
        var last = new Dictionary<string, (int Cap, int Count)>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var parts = line.Split('=');
            if (parts.Length != 2)
                continue;
            var map = parts[0].Trim().ToLowerInvariant();
            if (map.Length == 0 || !map.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
                !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cap) || cap <= 0 || cap > 1000)
                continue;
            last[map] = (cap, last.TryGetValue(map, out var prev) ? prev.Count + 1 : 1);
        }
        lock (_sync)
        {
            foreach (var (map, (cap, count)) in last)
                _delta.RoomCaps[map] = new CapturedRoomCap
                {
                    Cap = cap,
                    Source = ArmyMapCapsFileName,
                    UpdatedUtc = fileWriteUtc,
                    Measurements = count
                };
        }
        return last.Count;
    }
}
