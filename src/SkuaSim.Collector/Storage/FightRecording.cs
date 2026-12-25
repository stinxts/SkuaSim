using System.IO.Compression;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Storage;

/// <summary>A monster of the fight's cell as it was when the recording started. <paramref name="Slot"/> is its MonMapID ("m:&lt;slot&gt;" in the events).</summary>
public sealed record FightMonster(int Slot, int Id, string Name, int Level, int MaxHp, int Hp);

/// <summary>A player of one recording. The number means nothing outside it. Class, level and rank are the last known ones; empty or 0 = not received.</summary>
public sealed record FightPlayer(string Player, bool Own, string Class, int Level, int Rank, string? SameAs = null);

/// <summary>One recorded packet: milliseconds since the start, the packet's command and its allowed fields.</summary>
public sealed record FightEvent(long AtMs, string Command, JObject Payload);

/// <summary>
/// One fight as one client saw it, in the order the packets came. <see cref="End"/>: "killed", "reset" (the monsters went back
/// to full health), "left" (the character went elsewhere), "quiet", "limit" (the next recording goes on), "gap" (packets were missed) or "closed".
/// </summary>
public sealed record FightRecording(
    int Format, string Collector, DateTime StartedUtc, string Map, string Cell, int RoomPlayers, int MonsterId, IReadOnlyList<FightMonster> Monsters,
    string End, long DurationMs, int PartySize, long? PingMs, IReadOnlyList<FightPlayer> Players, IReadOnlyDictionary<string, int> DroppedFields,
    IReadOnlyList<FightEvent> Events);

/// <summary>What the name of a recording says, without opening it.</summary>
public sealed record FightRecordingInfo(string Path, DateTime StartedUtc, int MonsterId, bool Boss, int PartySize, long Bytes);

/// <summary>Reads the files of <see cref="FightRecordingStore"/>. It gives back what was recorded and interprets nothing.</summary>
public static class FightRecordingReader
{
    /// <summary>The finished recordings of a folder, oldest first; <paramref name="unfinished"/>: files a client left behind while writing.</summary>
    public static IReadOnlyList<FightRecordingInfo> List(string directory, out IReadOnlyList<string> unfinished)
    {
        var files = FightRecordingStore.FilesOf(directory);
        unfinished = files.Where(f => FightRecordingStore.ParseName(f) == null).Select(f => f.FullName).Order(StringComparer.Ordinal).ToList();
        return files.Select(FightRecordingStore.ParseName).OfType<FightRecordingInfo>().ToList();
    }

    /// <summary>False with the reason when the file is damaged, unfinished or of a newer format.</summary>
    public static bool TryRead(string path, out FightRecording? recording, out string problem)
    {
        try
        {
            recording = Read(path);
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            recording = null;
            problem = $"{Path.GetFileName(path)}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Throws <see cref="InvalidDataException"/> for a damaged or unfinished file and for one of a newer format.</summary>
    public static FightRecording Read(string path)
    {
        JObject? header = null, end = null;
        var events = new List<FightEvent>();
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var zip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(zip, Encoding.UTF8);
            while (reader.ReadLine() is { } text)
            {
                using var json = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
                var line = JObject.Load(json);
                if (header == null)
                {
                    header = line;
                    if ((int?)line["format"] is not { } format || format < 1)
                        throw new InvalidDataException("not a fight recording");
                    if (format > FightRecordingStore.FormatVersion)
                        throw new InvalidDataException($"written by a newer Collector (format {format})");
                }
                else if (end != null)
                    throw new InvalidDataException("data after the end of the recording");
                else if (line["end"] != null)
                    end = line;
                else
                    events.Add(new FightEvent((long)line["t"]!, (string)line["c"]!, (JObject)line["p"]!));
            }
            if (header == null || end == null)
                throw new InvalidDataException("the recording is not finished");
            return new FightRecording((int)header["format"]!, (string)header["collector"]!,
                DateTime.Parse((string)header["startedUtc"]!, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal),
                (string)header["map"]!, (string)header["cell"]!, (int)header["roomPlayers"]!, (int)end["monsterId"]!,
                header["monsters"]!.ToObject<List<FightMonster>>()!, (string)end["end"]!, (long)end["t"]!, (int)end["partySize"]!, (long?)end["pingMs"],
                end["players"]!.ToObject<List<FightPlayer>>()!, end["dropped"]!.ToObject<Dictionary<string, int>>()!, events);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or InvalidCastException or OverflowException)
        {
            throw new InvalidDataException("damaged: " + ex.Message, ex);
        }
    }
}
