using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Storage;

/// <summary>
/// How any number of clients save at the same time: each one writes its new data to a small file of its own in the inbox
/// folder (<c>gamedata.inbox</c>, no lock, so no client waits for another), and whichever client finds the database free
/// merges the files of all clients into gamedata.json in one read-merge-write.
/// <para>
/// A file is merged exactly once: gamedata.json lists the ones it holds (<see cref="GameDatabase.MergedDeltas"/>, saved in
/// the same atomic swap). A merged file stays as <c>.merged</c> for one more merge, until the .bak holds it too, so falling
/// back to the .bak loses nothing. The extension is only a hint of "nothing new"; the list in the database decides.
/// </para>
/// </summary>
public sealed partial class GameDatabaseStore
{
    private const string NewDeltaExtension = ".json";
    private const string MergedDeltaExtension = ".merged";
    private const string BadDeltaExtension = ".bad";

    /// <summary>Least time between two background merges, whatever the number of clients (the whole database is rewritten).</summary>
    public TimeSpan MergeInterval { get; init; } = TimeSpan.FromSeconds(55);

    /// <summary>Temporary files this old belong to a client that was closed or killed while writing.</summary>
    private static readonly TimeSpan OrphanTempAge = TimeSpan.FromMinutes(10);

    // Random, not the PID: names this store's files without saying anything about the PC or the player.
    private readonly string _inboxToken = Guid.NewGuid().ToString("N")[..12];
    private int _inboxSequence;

    public string InboxDirectory => Path.Combine(
        Path.GetDirectoryName(PrimaryFilePath) ?? ".", Path.GetFileNameWithoutExtension(PrimaryFilePath) + ".inbox");

    private readonly record struct InboxFile(string Name, string FilePath, bool IsNew);

    /// <summary>
    /// Writes the delta to the inbox, where it survives this client. Never waits for another client. When the write fails
    /// (disk full...) it throws and the delta is kept in memory and written with the next one.
    /// </summary>
    public void SaveDelta(GameDatabase delta) => SaveToInbox(delta);

    /// <summary>Writes the data of earlier failed <see cref="SaveDelta"/> calls, when there is any.</summary>
    public void SavePending() => SaveToInbox(null);

    private void SaveToInbox(GameDatabase? delta)
    {
        lock (_flushLock)
        {
            var batch = _pendingDelta ?? delta;
            if (batch == null)
                return;
            if (_pendingDelta != null && delta != null)
                MergeInto(_pendingDelta, delta); // older data first, so "latest wins" fields keep their order
            var flushes = _pendingFlushes + (delta == null ? 0 : 1);

            try
            {
                batch.SchemaVersion = GameDatabase.CurrentSchemaVersion;
                batch.TotalFlushesMerged = flushes;
                MaskStoredGameTexts(batch); // the player names this client knows; the client that merges may not
                WriteInboxFile(batch);
                _pendingDelta = null;
                _pendingFlushes = 0;
            }
            catch
            {
                _pendingDelta = batch;
                _pendingFlushes = flushes;
                throw;
            }
        }
    }

    private void WriteInboxFile(GameDatabase batch)
    {
        Directory.CreateDirectory(InboxDirectory);
        // The time comes first: the files are merged in name order, so the newest value wins.
        var name = string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{_inboxToken}-{++_inboxSequence:D6}");
        var path = Path.Combine(InboxDirectory, name + NewDeltaExtension);
        var tmp = path + ".tmp";
        WriteJsonToDisk(tmp, batch, Formatting.None);
        File.Move(tmp, path);
    }

    /// <summary>
    /// Background merge: does nothing (null) when nothing is new, when gamedata.json was saved less than
    /// <see cref="MergeInterval"/> ago or when another client is merging. Throws when the database cannot be read or written;
    /// the inbox files then stay for the next merge.
    /// </summary>
    public GameDatabase? MergeInboxIfDue()
    {
        if (!MergeIsDue())
            return null;
        TryWithMutex(TimeSpan.Zero, () => MergeIsDue() ? MergeInboxAndSave() : null, out var saved);
        return saved;
    }

    /// <summary>Merges the inbox now, waiting up to <see cref="MutexWait"/> for another client's merge. Null when nothing is new.</summary>
    public GameDatabase? MergeInboxNow()
    {
        if (!HasNewInboxFiles())
            return null;
        if (!TryWithMutex(MutexWait, () => HasNewInboxFiles() ? MergeInboxAndSave() : null, out var saved))
            throw new TimeoutException(
                $"another collector held the database lock for more than {MutexWait.TotalSeconds:0} s; the data stays in {InboxDirectory} and the next merge takes it.");
        return saved;
    }

    /// <summary>FAT32 and exFAT keep a file's time rounded up to 2 s, so one just written can look like it is from the future.</summary>
    private static readonly TimeSpan FileTimeRounding = TimeSpan.FromSeconds(2);

    /// <summary>True when there is new data and gamedata.json was not saved within <see cref="MergeInterval"/>.</summary>
    public bool MergeIsDue()
    {
        if (!HasNewInboxFiles())
            return false;
        if (!File.Exists(PrimaryFilePath))
            return true;
        var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(PrimaryFilePath);
        return age < -FileTimeRounding || age >= MergeInterval; // negative: the PC clock was set back
    }

    private bool HasNewInboxFiles() => InboxFiles().Any(f => f.IsNew);

    /// <summary>The finished files of the inbox, oldest first.</summary>
    private List<InboxFile> InboxFiles()
    {
        if (!Directory.Exists(InboxDirectory))
            return new List<InboxFile>();
        return Directory.EnumerateFiles(InboxDirectory)
            .Select(path => (Path: path, Extension: Path.GetExtension(path)))
            .Where(f => f.Extension is NewDeltaExtension or MergedDeltaExtension)
            .Select(f => new InboxFile(Path.GetFileNameWithoutExtension(f.Path), f.Path, f.Extension == NewDeltaExtension))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>One read-merge-write of gamedata.json with every inbox file it does not hold yet. Runs under the mutex.</summary>
    private GameDatabase MergeInboxAndSave()
    {
        var loaded = LoadFromDiskInternal(PrimaryFilePath);
        var current = loaded.Db;
        // A newer collector wrote this file: saving it with this build's model would silently drop the fields this
        // build does not know (e.g. a 1.3.x collector erasing the v4 credited-kill counters). The inbox keeps the data.
        if (current.SchemaVersion > GameDatabase.CurrentSchemaVersion)
            throw new InvalidOperationException(
                $"gamedata.json is schema v{current.SchemaVersion}, newer than this collector (v{GameDatabase.CurrentSchemaVersion}): update the collector.");
        var loadedVersion = current.SchemaVersion;
        if (loadedVersion < GameDatabase.CurrentSchemaVersion)
            GameDatabaseMigrations.MigrateToCurrent(current, SafeHints());

        var held = (current.MergedDeltas ?? new()).ToHashSet(StringComparer.Ordinal);
        var alreadyHeld = new List<InboxFile>();
        var merged = new List<InboxFile>();
        long flushes = 0;
        foreach (var file in InboxFiles())
        {
            if (held.Contains(file.Name))
            {
                alreadyHeld.Add(file);
                continue;
            }
            // No database at all: the user started a new one, and what the old one held does not belong in it.
            if (loaded.SourcePath == null && !file.IsNew)
            {
                TryDelete(file.FilePath);
                continue;
            }
            if (ReadInboxFile(file) is not { } delta)
                continue;
            MergeInto(current, delta);
            flushes += delta.TotalFlushesMerged;
            merged.Add(file);
        }
        if (merged.Count == 0)
        {
            MarkMerged(alreadyHeld); // a client died between saving the database and renaming them
            return current;
        }

        MaskStoredGameTexts(current);
        current.MergedDeltas = alreadyHeld.Concat(merged).Select(f => f.Name).ToList();
        current.TotalFlushesMerged += flushes;
        current.LastUpdatedUtc = DateTime.UtcNow;

        if (loadedVersion < GameDatabase.CurrentSchemaVersion && loaded.SourcePath != null)
        {
            var backup = Path.Combine(
                Path.GetDirectoryName(PrimaryFilePath) ?? ".",
                $"gamedata.v{loadedVersion}-backup-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
            File.Copy(loaded.SourcePath, backup, overwrite: false);
            LastMigrationBackupPath = backup;
        }

        // The .bak is rotated only from a primary that was just read successfully: a file that does not load must
        // never replace the last good backup.
        SaveToDiskAtomic(PrimaryFilePath, current, backupExisting: loaded.LoadedPrimary);
        ClearLoadErrorNote(PrimaryFilePath);

        // Both gamedata.json and its .bak hold these now.
        foreach (var file in alreadyHeld)
            TryDelete(file.FilePath);
        MarkMerged(merged);

        foreach (var mirrorPath in MirrorFilePaths)
        {
            try
            {
                CopyToDiskAtomic(PrimaryFilePath, mirrorPath);
            }
            catch (Exception ex)
            {
                // A mirror is only a copy: its failure never stops the primary, but it is reported.
                Report($"mirror {mirrorPath} not updated: {ex.GetType().Name}: {ex.Message}");
            }
        }
        DeleteOrphanTempFiles();
        return current;
    }

    /// <summary>The delta in an inbox file, or null when it cannot be merged now (it is never deleted for that).</summary>
    private GameDatabase? ReadInboxFile(InboxFile file)
    {
        GameDatabase? delta;
        try
        {
            delta = ReadDatabaseFile(file.FilePath) ?? throw new InvalidDataException("empty file or JSON null");
        }
        catch (Exception ex) when (IsBadContent(ex))
        {
            Report($"{file.FilePath} does not load ({ex.GetType().Name}: {ex.Message}); kept as {BadDeltaExtension}, not merged.");
            TryRename(file.FilePath, BadDeltaExtension);
            return null;
        }
        catch (Exception ex)
        {
            Report($"{file.FilePath} could not be read now ({ex.GetType().Name}: {ex.Message}); the next merge retries.");
            return null;
        }
        if (delta.SchemaVersion > GameDatabase.CurrentSchemaVersion)
        {
            Report($"{file.FilePath} is schema v{delta.SchemaVersion}, newer than this collector (v{GameDatabase.CurrentSchemaVersion}); it waits for an updated one.");
            return null;
        }
        NormalizeLoadedDatabase(delta);
        if (delta.SchemaVersion < GameDatabase.CurrentSchemaVersion)
            GameDatabaseMigrations.MigrateToCurrent(delta, SafeHints());
        return delta;
    }

    private static void MarkMerged(IEnumerable<InboxFile> files)
    {
        foreach (var file in files.Where(f => f.IsNew))
            TryRename(file.FilePath, MergedDeltaExtension);
    }

    private static void TryRename(string path, string extension)
    {
        try { File.Move(path, Path.ChangeExtension(path, extension), overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The database's own list decides what is merged; the next merge renames it.
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Listed as merged for as long as it exists: the next merge deletes it.
        }
    }

    /// <summary>
    /// Deletes the temporary files of clients that were closed while saving (each up to the size of the database). Runs
    /// under the mutex, so no live client is writing one of the database's.
    /// </summary>
    private void DeleteOrphanTempFiles()
    {
        foreach (var target in MirrorFilePaths.Prepend(PrimaryFilePath))
        {
            var ours = new Regex("^" + Regex.Escape(Path.GetFileName(target)) + @"(\.bak)?\.\d+-\d{14}\.tmp$", RegexOptions.IgnoreCase);
            DeleteOld(Path.GetDirectoryName(target) ?? ".", ours.IsMatch);
        }
        DeleteOld(InboxDirectory, _ => true);

        static void DeleteOld(string directory, Func<string, bool> isOurs)
        {
            try
            {
                foreach (var path in Directory.GetFiles(directory, "*.tmp"))
                    if (isOurs(Path.GetFileName(path)) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > OrphanTempAge)
                        TryDelete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only housekeeping: the next merge tries again.
            }
        }
    }

    private static void WriteJsonToDisk(string path, GameDatabase db, Formatting formatting)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        using (var writer = new StreamWriter(fs, new UTF8Encoding(false), 1 << 16, leaveOpen: true))
        {
            var serializer = JsonSerializer.Create(JsonSettings);
            serializer.Formatting = formatting;
            serializer.Serialize(writer, db);
        }
        fs.Flush(flushToDisk: true);
    }
}
