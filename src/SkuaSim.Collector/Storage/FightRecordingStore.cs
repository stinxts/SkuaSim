using System.Globalization;
using System.Text.RegularExpressions;

namespace SkuaSim.Collector.Storage;

/// <summary>A recording that ended and waits to be written.</summary>
public sealed record FinishedFight(DateTime StartedUtc, int MonsterId, bool Boss, int PartySize, byte[] Content);

/// <summary>
/// The local folder of fight recordings: one compressed file per fight and client, JSON lines (a header, one line per packet,
/// an end line). What a file is about stands in its name, so the limits are kept without opening files and without a
/// lock between clients: each client writes its own files, and two that delete the same old one do no harm. The folder never leaves
/// the PC: it is not part of any export.
/// </summary>
public sealed class FightRecordingStore
{
    public const int FormatVersion = 1;
    public const string DirectoryName = "fights";
    public const long DefaultTotalBytes = 512L * 1024 * 1024;

    /// <summary>
    /// A monster worth many recordings: 100,000 HP or more, or ten times the median HP of its level when that is less. Median max HP
    /// of the 2,781 captured monsters (2026-12-25) by level 1-9, 10-19…: 670, 1,410, 3,210, 3,900, 7,000, then 20,000 and more. 433 monsters
    /// (16 %) pass, with 6 % of all kills, so an ordinary farm does not.
    /// </summary>
    public const int BossHp = 100_000;
    private static readonly int[] BossHpByLevel = { 6_700, 14_100, 32_100, 39_000, 70_000 };

    /// <summary>Recordings of any other monster, whatever the party: enough to see its attacks once.</summary>
    public const int OrdinaryRecordings = 3;

    /// <summary>
    /// Recordings per boss, party size and player of that party: every client of the PC writes its own view of a fight, so ten fights of four
    /// clients are forty files.
    /// </summary>
    public const int BossRecordingsPerPlayer = 10;
    private const int MaxPartyFactor = 7;

    /// <summary>Views of one fight start within this time of each other.</summary>
    private static readonly TimeSpan SameFight = TimeSpan.FromSeconds(60);

    /// <summary>With its places full, a boss that is farmed gets a new recording only this often.</summary>
    private static readonly TimeSpan FullInterval = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan IndexAge = TimeSpan.FromMinutes(5);
    private const int MaxPending = 32;
    private const string TimeFormat = "yyyyMMdd-HHmmssfff";

    private static readonly Regex FileName = new(@"^fight_(\d{8}-\d{9})_(\d{1,9})_([bo])_(\d{1,4})_[0-9a-f]{8}\.jsonl\.gz$", RegexOptions.CultureInvariant);

    private readonly string _directory;
    private readonly long _totalBytes;
    private readonly object _lock = new();
    private readonly object _writeLock = new();
    private readonly List<FinishedFight> _pending = new();
    private Dictionary<int, int> _ordinaryCounts = new();
    private DateTime _indexReadUtc = DateTime.MinValue;

    public FightRecordingStore(string directory, long totalBytes = DefaultTotalBytes)
    {
        _directory = directory;
        _totalBytes = totalBytes;
    }

    public bool Enabled { get; set; } = true;
    public long Written { get; private set; }
    public long Skipped { get; private set; }

    public static bool IsBoss(int level, int maxHp) =>
        maxHp >= BossHp || level > 0 && level / 10 < BossHpByLevel.Length && maxHp >= BossHpByLevel[level / 10];

    /// <summary>True while an ordinary monster has places left, as of the last look at the folder.</summary>
    public bool NeedsOrdinary(int monsterId)
    {
        lock (_lock)
            return _ordinaryCounts.GetValueOrDefault(monsterId) < OrdinaryRecordings;
    }

    /// <summary>Hands over a finished fight; nothing touches the disk before <see cref="Flush"/>.</summary>
    public void Add(FinishedFight fight)
    {
        lock (_lock)
        {
            if (_pending.Count >= MaxPending) // the disk refuses: the newest are kept
            {
                _pending.RemoveAt(0);
                Skipped++;
            }
            _pending.Add(fight);
            if (!fight.Boss)
                _ordinaryCounts[fight.MonsterId] = _ordinaryCounts.GetValueOrDefault(fight.MonsterId) + 1;
        }
    }

    /// <summary>Writes the finished fights the limits allow and deletes what is above them. Throws on disk errors and keeps the rest for the next call.</summary>
    public void Flush()
    {
        lock (_writeLock)
        {
            bool waiting;
            lock (_lock)
                waiting = _pending.Count > 0;
            if (!waiting && DateTime.UtcNow - _indexReadUtc < IndexAge)
                return;
            var files = FilesOf(_directory).Select(ParseName).OfType<FightRecordingInfo>().ToList();
            var written = false;
            while (true)
            {
                FinishedFight fight;
                lock (_lock)
                {
                    if (_pending.Count == 0)
                        break;
                    fight = _pending[0];
                }
                if (HasPlace(fight, files))
                {
                    files.Add(Write(fight));
                    Written++;
                    written = true;
                }
                else
                    Skipped++;
                lock (_lock)
                    _pending.Remove(fight);
            }
            if (written)
                Trim(files);
            lock (_lock)
                _ordinaryCounts = files.Where(f => !f.Boss).GroupBy(f => f.MonsterId).ToDictionary(g => g.Key, g => g.Count());
            _indexReadUtc = DateTime.UtcNow;
        }
    }

    private static int BossPlaces(int partySize) => BossRecordingsPerPlayer * Math.Clamp(partySize, 1, MaxPartyFactor);

    private static bool HasPlace(FinishedFight fight, List<FightRecordingInfo> files)
    {
        var same = files.Where(f => f.MonsterId == fight.MonsterId && f.Boss == fight.Boss).ToList();
        if (!fight.Boss) // one view of a fight is enough
            return same.Count < OrdinaryRecordings && !same.Any(f => (f.StartedUtc - fight.StartedUtc).Duration() < SameFight);
        same = same.Where(f => f.PartySize == fight.PartySize).ToList();
        return same.Count < BossPlaces(fight.PartySize) ||
               !same.Any(f => fight.StartedUtc - f.StartedUtc is var age && age >= SameFight && age < FullInterval);
    }

    private FightRecordingInfo Write(FinishedFight fight)
    {
        Directory.CreateDirectory(_directory);
        var name = string.Create(CultureInfo.InvariantCulture,
            $"fight_{fight.StartedUtc.ToString(TimeFormat, CultureInfo.InvariantCulture)}_{fight.MonsterId}_{(fight.Boss ? 'b' : 'o')}_{Math.Min(fight.PartySize, 9999)}_{Guid.NewGuid().ToString("N")[..8]}.jsonl.gz");
        var path = Path.Combine(_directory, name);
        var temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, fight.Content);
            File.Move(temp, path);
        }
        catch
        {
            try { File.Delete(temp); } catch { /* the reader reports it, a later clean-up deletes it */ }
            throw;
        }
        return new FightRecordingInfo(path, fight.StartedUtc, fight.MonsterId, fight.Boss, fight.PartySize, fight.Content.Length);
    }

    /// <summary>
    /// Deletes the oldest recordings above the places of their monster; then, above the total, the oldest of the group that takes the most
    /// space, so a boss fought every day never pushes out one that was met once.
    /// </summary>
    private void Trim(List<FightRecordingInfo> files)
    {
        var groups = files.GroupBy(f => (f.MonsterId, f.Boss, Size: f.Boss ? f.PartySize : 0))
            .OrderBy(g => g.Key.MonsterId).ThenBy(g => g.Key.Boss).ThenBy(g => g.Key.Size)
            .Select(g => (Places: g.Key.Boss ? BossPlaces(g.Key.Size) : OrdinaryRecordings,
                Files: new Queue<FightRecordingInfo>(g.OrderBy(f => f.StartedUtc).ThenBy(f => f.Path, StringComparer.Ordinal))))
            .ToList();
        void DeleteOldest(Queue<FightRecordingInfo> group)
        {
            var oldest = group.Dequeue();
            files.Remove(oldest);
            Delete(oldest.Path);
        }
        foreach (var (places, group) in groups)
            while (group.Count > places)
                DeleteOldest(group);
        var total = files.Sum(f => f.Bytes);
        while (total > _totalBytes && groups.MaxBy(g => g.Files.Sum(f => f.Bytes)) is { Files.Count: > 0 } largest)
        {
            total -= largest.Files.Peek().Bytes;
            DeleteOldest(largest.Files);
        }
        foreach (var file in FilesOf(_directory).Where(f => f.Name.EndsWith(".tmp", StringComparison.Ordinal)))
            if (file.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1))
                Delete(file.FullName);
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { /* being read; the next clean-up gets it */ }
        catch (UnauthorizedAccessException) { }
    }

    internal static IReadOnlyList<FileInfo> FilesOf(string directory) =>
        Directory.Exists(directory) ? new DirectoryInfo(directory).GetFiles("fight_*").OrderBy(f => f.Name, StringComparer.Ordinal).ToList() : Array.Empty<FileInfo>();

    /// <summary>Null when the name is not that of a finished recording.</summary>
    internal static FightRecordingInfo? ParseName(FileInfo file)
    {
        var match = FileName.Match(file.Name);
        if (!match.Success || !DateTime.TryParseExact(match.Groups[1].Value, TimeFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var started))
            return null;
        long bytes;
        try { bytes = file.Length; }
        catch (IOException) { return null; } // deleted by another client since the folder was listed
        return new FightRecordingInfo(file.FullName, started, int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            match.Groups[3].Value == "b", int.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture), bytes);
    }
}
