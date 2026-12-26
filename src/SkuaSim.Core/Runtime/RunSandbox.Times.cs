namespace SkuaSim.Runtime;

/// <summary>
/// File times as a script sees them. What the run writes gets the virtual time, so a script that asks how old a file is gets the same answer on
/// every PC and every day. A file that was there before the run keeps its date. When that date lies after the run's start (the default start is a
/// fixed day that has passed), it was written a day before the start: a client finds the files of an earlier session old, and a sync file that
/// looked fresh would make the accounts meet somebody who is not there. Its real age is not carried over: it would be another one tomorrow.
/// </summary>
public sealed partial class RunSandbox
{
    internal sealed record FileTimes(DateTime Created, DateTime Written);

    // By the path the file really is at (the overlay's for a protected one).
    private readonly Dictionary<string, FileTimes> _times = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The run's virtual start; null while no run uses the sandbox.</summary>
    public DateTime? StartUtc { get; set; }

    /// <summary>The script opens the file to write it now. For a stream that stays open this moment counts, not its last write.</summary>
    internal void NoteWritten(string at)
    {
        if (StartUtc == null || Full(at) is not { } full)
            return;
        var now = SimHooks.UtcNow;
        lock (_gate)
            _times[full] = new(File.Exists(full) ? TimesOf(full).Created : now, now);
    }

    internal void SetTimes(string at, Func<FileTimes, FileTimes> change)
    {
        if (StartUtc != null && Full(at) is { } full)
            lock (_gate)
                _times[full] = change(TimesOf(full));
    }

    /// <summary>Of a path that <see cref="Read"/> or <see cref="Write"/> gave.</summary>
    internal FileTimes TimesOf(string at)
    {
        var full = Full(at) ?? at;
        lock (_gate)
            if (_times.TryGetValue(full, out var own) && File.Exists(full))
                return own;
        var real = new FileTimes(File.GetCreationTimeUtc(at), File.GetLastWriteTimeUtc(at));
        return StartUtc is { } start ? new(Before(real.Created, start), Before(real.Written, start)) : real;
    }

    private static DateTime Before(DateTime time, DateTime start) => time <= start ? time : start.AddDays(-1);
}

public static partial class SimFiles
{
    /// <summary>The path to change a file at without writing its content (attributes, a removal).</summary>
    public static string Change(string path) => Web(path) ?? SimHooks.Sandbox?.Write(path) ?? path;

    /// <summary>A stream that only reads but may create the file.</summary>
    public static string OpenToRead(string path)
    {
        var at = Read(path);
        return at != null && File.Exists(at) ? at : Write(path);
    }

    private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);

    // A script's DateTime.Now is the virtual time as it is: the PC's time zone plays no part, here neither.
    private static DateTime Local(DateTime utc) => SimHooks.Sandbox?.StartUtc != null ? utc : utc.ToLocalTime();
    private static DateTime FromLocal(DateTime time) => SimHooks.Sandbox?.StartUtc != null ? Utc(time) : time.ToUniversalTime();

    private static RunSandbox.FileTimes TimesOf(string path)
    {
        var at = Read(path);
        return SimHooks.Sandbox?.TimesOf(at) ?? new(File.GetCreationTimeUtc(at), File.GetLastWriteTimeUtc(at));
    }

    public static DateTime GetLastWriteTimeUtc(string path) => TimesOf(path).Written;
    public static DateTime GetLastWriteTime(string path) => Local(TimesOf(path).Written);
    public static DateTime GetLastAccessTimeUtc(string path) => TimesOf(path).Written;
    public static DateTime GetLastAccessTime(string path) => Local(TimesOf(path).Written);
    public static DateTime GetCreationTimeUtc(string path) => TimesOf(path).Created;
    public static DateTime GetCreationTime(string path) => Local(TimesOf(path).Created);

    public static void SetLastWriteTimeUtc(string path, DateTime lastWriteTimeUtc)
    {
        var at = Change(path);
        File.SetLastWriteTimeUtc(at, lastWriteTimeUtc);
        SimHooks.Sandbox?.SetTimes(at, t => t with { Written = Utc(lastWriteTimeUtc) });
    }

    public static void SetLastWriteTime(string path, DateTime lastWriteTime) => SetLastWriteTimeUtc(path, FromLocal(lastWriteTime));

    public static void SetCreationTimeUtc(string path, DateTime creationTimeUtc)
    {
        var at = Change(path);
        File.SetCreationTimeUtc(at, creationTimeUtc);
        SimHooks.Sandbox?.SetTimes(at, t => t with { Created = Utc(creationTimeUtc) });
    }

    public static void SetCreationTime(string path, DateTime creationTime) => SetCreationTimeUtc(path, FromLocal(creationTime));

    // A moved, copied or replacing file brings the time of its last write along.
    public static void Move(string sourceFileName, string destFileName) => Move(sourceFileName, destFileName, false);

    public static void Move(string sourceFileName, string destFileName, bool overwrite)
    {
        var (from, to) = (Change(sourceFileName), Change(destFileName));
        var times = SimHooks.Sandbox?.TimesOf(from);
        File.Move(from, to, overwrite);
        if (times != null)
            SimHooks.Sandbox!.SetTimes(to, _ => times);
    }

    public static void Copy(string sourceFileName, string destFileName) => Copy(sourceFileName, destFileName, false);

    public static void Copy(string sourceFileName, string destFileName, bool overwrite)
    {
        var (from, to) = (Read(sourceFileName), Change(destFileName));
        var times = SimHooks.Sandbox?.TimesOf(from);
        var created = File.Exists(to) ? SimHooks.Sandbox?.TimesOf(to).Created : null;
        File.Copy(from, to, overwrite);
        if (times != null)
            SimHooks.Sandbox!.SetTimes(to, _ => times with { Created = created ?? SimHooks.UtcNow });
    }

    public static void Replace(string sourceFileName, string destinationFileName, string? destinationBackupFileName) =>
        Replace(sourceFileName, destinationFileName, destinationBackupFileName, false);

    public static void Replace(string sourceFileName, string destinationFileName, string? destinationBackupFileName, bool ignoreMetadataErrors)
    {
        var (from, to, backup) = (Change(sourceFileName), Change(destinationFileName), destinationBackupFileName == null ? null : Change(destinationBackupFileName));
        var (times, replaced) = (SimHooks.Sandbox?.TimesOf(from), SimHooks.Sandbox?.TimesOf(to));
        File.Replace(from, to, backup, ignoreMetadataErrors);
        if (times == null)
            return;
        SimHooks.Sandbox!.SetTimes(to, _ => times with { Created = replaced!.Created });
        if (backup != null)
            SimHooks.Sandbox.SetTimes(backup, _ => replaced!);
    }

    /// <summary>The times of a FileInfo or DirectoryInfo.</summary>
    public static SimFileTimes? Times(FileSystemInfo? info) => info == null ? null : new(info.FullName);

    public sealed class SimFileTimes(string at)
    {
        public DateTime LastWriteTimeUtc => GetLastWriteTimeUtc(at);
        public DateTime LastWriteTime => GetLastWriteTime(at);
        public DateTime LastAccessTimeUtc => GetLastAccessTimeUtc(at);
        public DateTime LastAccessTime => GetLastAccessTime(at);
        public DateTime CreationTimeUtc => GetCreationTimeUtc(at);
        public DateTime CreationTime => GetCreationTime(at);
    }

    /// <summary>
    /// A stream the script opened and never keeps ("File.Create(path);") stays open until the garbage collector finds it, at some moment of real
    /// time, and until then nobody can delete the file. Here it is closed at once.
    /// </summary>
    public static void Close(IDisposable? stream) => stream?.Dispose();
}
