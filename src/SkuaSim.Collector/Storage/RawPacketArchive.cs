using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Storage;

/// <summary>
/// Local archive of redacted low-frequency packets, so data a parser missed can be read again later. Each client writes
/// its own files (<c>raw_&lt;start&gt;_&lt;session&gt;_&lt;part&gt;.jsonl</c>, then <c>.jsonl.gz</c>), so clients never wait for each other.
/// A file is self-contained: a header line, "def" lines with the large objects that repeat (quests, shop items), and one
/// line per packet. The archive never leaves the PC: it is not part of any export.
/// </summary>
public sealed class RawPacketArchive : IDisposable
{
    public const int FormatVersion = 1;
    public const string DirectoryName = "archive";
    public const long DefaultTotalBytes = 256L * 1024 * 1024;
    public const long DefaultFileBytes = 8L * 1024 * 1024;

    /// <summary>Text waiting for the next flush; above it packets are dropped and counted, never queued without limit.</summary>
    private const int MaxBufferedChars = 8 * 1024 * 1024;
    private const int MinDefinitionChars = 200;

    /// <summary>
    /// What is archived: packets that come at most a few times per second. The combat stream ("ct", "cb", "stu", "mtls",
    /// "uotls", "sar"…) and the pickups ("getDrop") are left out; addGoldExp, dropItem and addItems are here because the
    /// item parsers need their order.
    /// </summary>
    private static readonly HashSet<string> InboundCommands = new(StringComparer.Ordinal)
    {
        "moveToArea", "dropItem", "addItems", "addGoldExp", "addFaction", "levelUp", "ccqr", "turnIn", "acceptQuest", "getQuests",
        "monsterDrops", "loadShop", "buyItem", "sellItem", "enhanceItemShop", "loadInventoryBig", "Wheel", "alchStart", "alchDone",
        "xpboost", "gboost", "repboost", "cpboost", "updateClass", "event", "PVPS", "forceAddItem", "powerGem", "referralReward",
        "friendshipInfo", "friendshipTalk", "friendshipChoice", "friendshipGift",
        "CatchResult", "alchOnStart", "alchComplete", "spellOnStart", "spellComplete"
    };

    private static readonly HashSet<string> OutboundCommands = new(StringComparer.Ordinal)
    {
        "tryQuestComplete", "acceptQuest", "getMapItem", "sellItem", "buyItem", "serverUseItem", "getQuests", "loadShop", "moveToCell"
    };

    private readonly object _lock = new();
    private readonly string _directory;
    private readonly string _collectorVersion;
    private readonly long _totalBytes;
    private readonly long _fileBytes;
    private readonly string _session = $"{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..8]}";
    private readonly StringBuilder _buffer = new();
    private readonly HashSet<string> _definitions = new(StringComparer.Ordinal);
    private FileStream? _file;
    private int _part;
    private long _droppedSinceFlush;

    public RawPacketArchive(string directory, string collectorVersion, long totalBytes = DefaultTotalBytes, long fileBytes = DefaultFileBytes)
    {
        _directory = directory;
        _collectorVersion = collectorVersion;
        _totalBytes = totalBytes;
        _fileBytes = fileBytes;
    }

    public bool Enabled { get; set; } = true;
    public long PacketsArchived { get; private set; }
    public long PacketsDropped { get; private set; }

    /// <summary>True when the command is in the archive's list and the registry allows its payload to be read.</summary>
    public static bool Accepts(PacketDirection direction, string command) =>
        (direction == PacketDirection.Inbound ? InboundCommands : OutboundCommands).Contains(command) &&
        ProtocolRegistry.FindCommand(direction, command) is { CountOnly: false };

    /// <summary>Redacts and buffers one packet; nothing touches the disk before <see cref="Flush"/>.</summary>
    public void Add(DateTime utc, PacketDirection direction, string command, string? map, JToken payload, RedactionNames names)
    {
        if (!Enabled)
            return;
        var redacted = ProtocolRedactor.Redact(direction, command, payload, names);
        lock (_lock)
        {
            if (_buffer.Length >= MaxBufferedChars)
            {
                PacketsDropped++;
                _droppedSinceFlush++;
                return;
            }
            var line = new JObject
            {
                ["t"] = utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
                ["d"] = direction == PacketDirection.Inbound ? "in" : "out",
                ["c"] = command
            };
            if (!string.IsNullOrEmpty(map))
                line["m"] = map;
            line["p"] = Intern(redacted, 0);
            AppendLine(line);
            PacketsArchived++;
        }
    }

    /// <summary>Replaces large objects below the first level by {"$ref": hash}, writing each of them once per file.</summary>
    private JToken Intern(JToken token, int depth)
    {
        if (token is JObject obj)
        {
            if (depth >= 2)
            {
                var text = obj.ToString(Formatting.None);
                if (text.Length >= MinDefinitionChars)
                {
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 12).ToLowerInvariant();
                    if (_definitions.Add(hash))
                        AppendLine(new JObject { ["def"] = hash, ["p"] = obj });
                    return new JObject { ["$ref"] = hash };
                }
            }
            var copy = new JObject();
            foreach (var prop in obj.Properties())
                copy[prop.Name] = Intern(prop.Value, depth + 1);
            return copy;
        }
        return token is JArray arr ? new JArray(arr.Select(item => Intern(item, depth + 1))) : token;
    }

    private void AppendLine(JObject line) => _buffer.Append(line.ToString(Formatting.None)).Append('\n');

    /// <summary>Appends the buffered packets to this client's file; starts a new file when it is full. Throws on disk errors.</summary>
    public void Flush()
    {
        lock (_lock)
        {
            if (_buffer.Length == 0)
                return;
            if (_file == null)
                OpenNextFile();
            if (_droppedSinceFlush > 0)
                AppendLine(new JObject { ["dropped"] = _droppedSinceFlush });
            var start = _file!.Length;
            try
            {
                _file.Write(Encoding.UTF8.GetBytes(_buffer.ToString()));
                _file.Flush();
            }
            catch
            {
                try { _file.SetLength(start); } catch { /* the reader skips a broken last line */ }
                throw;
            }
            _buffer.Clear();
            _droppedSinceFlush = 0;
            if (_file.Length >= _fileBytes)
            {
                CloseFile();
                Maintain();
            }
        }
    }

    private void OpenNextFile()
    {
        Directory.CreateDirectory(_directory);
        if (_part == 0)
            Maintain();
        var now = DateTime.UtcNow;
        // Open for the whole life of the file and never shared for writing: a file that can be opened for writing has no owner.
        _file = new FileStream(Path.Combine(_directory, FormattableString.Invariant($"raw_{now:yyyyMMdd-HHmmssfff}_{_session}_{++_part:0000}.jsonl")),
            FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        var header = new JObject { ["format"] = FormatVersion, ["session"] = _session, ["part"] = _part, ["collector"] = _collectorVersion };
        _file.Write(Encoding.UTF8.GetBytes(header.ToString(Formatting.None) + "\n"));
    }

    private void CloseFile()
    {
        _file?.Dispose();
        _file = null;
        _definitions.Clear(); // the next file repeats what it needs
    }

    /// <summary>Compresses the files no client is writing any more and deletes the oldest ones above the size limit.</summary>
    private void Maintain()
    {
        foreach (var path in Directory.GetFiles(_directory, "raw_*.jsonl"))
        {
            try
            {
                var temp = $"{path}.{Guid.NewGuid():N}.tmp";
                using (var source = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
                {
                    using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    using (var zip = new GZipStream(target, CompressionLevel.Optimal))
                        source.CopyTo(zip);
                    File.Move(temp, path + ".gz", overwrite: true);
                    File.Delete(path); // still held here, so no other client can compress it twice
                }
            }
            catch (IOException) { /* another client is writing or compressing it */ }
            catch (UnauthorizedAccessException) { }
        }

        var files = new DirectoryInfo(_directory).GetFiles("raw_*").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList();
        long total = 0;
        foreach (var file in files)
        {
            try
            {
                total += file.Length;
                var abandoned = file.Name.EndsWith(".tmp", StringComparison.Ordinal) && file.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1);
                if (total > _totalBytes || abandoned)
                    file.Delete();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        lock (_lock)
            CloseFile();
    }
}
