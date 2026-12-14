using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Updating;

/// <summary>A published Collector release newer than the running one.</summary>
public sealed record CollectorRelease(Version Version, Uri Zip, Uri Signature);

/// <summary>
/// Finds and installs new Collector releases from the project's GitHub page. It only downloads: nothing about the game, the
/// account or the PC is sent. A release is installed only when its zip is signed with the project's own key, so access to the
/// GitHub account alone is not enough to run code on the testers' PCs.
/// </summary>
/// <remarks>
/// Windows keeps a loaded DLL from being overwritten but lets it be renamed, so the new file takes its place while clients run;
/// each client uses it from its next start (Skua loads plugins with <c>Assembly.LoadFrom</c> and never unloads them).
/// </remarks>
public sealed class CollectorUpdater : IDisposable
{
    public const string TagPrefix = "collector-v";
    public const string DllName = "SkuaSim.Collector.dll";
    public const string SignatureExtension = ".sig";
    public const string StateFileName = "collector_update.json";

    private const string Repository = "stinxts/SkuaSim";
    private const string ReleaseList = "https://api.github.com/repos/" + Repository + "/releases?per_page=30";
    private const string DownloadPrefix = "https://github.com/" + Repository + "/releases/download/";
    private const int MaxDownloadBytes = 20 * 1024 * 1024;

    /// <summary>How often the clients of this PC look for a release, all together.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly HttpClient _http;
    private readonly string _publicKey;
    private readonly string _statePath;

    /// <summary>Shared by every client of the PC; tests use their own.</summary>
    public string MutexName { get; init; } = @"Global\SkuaSimCollectorUpdate";

    /// <summary>The plugin file to replace and the version that runs now.</summary>
    public string TargetPath { get; }
    public Version Current { get; }

    public CollectorUpdater(string targetPath, Version current, string dataDirectory, HttpMessageHandler? handler = null, string? publicKey = null)
    {
        TargetPath = targetPath;
        Current = ThreeParts(current);
        _statePath = Path.Combine(dataDirectory, StateFileName);
        _publicKey = publicKey ?? ReleaseKey.Public;
        _http = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(60);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("SkuaSim-Collector"); // GitHub refuses requests without one
    }

    public void Dispose() => _http.Dispose();

    private sealed class State
    {
        public DateTime LastCheckUtc { get; set; }
        public string Latest { get; set; } = "";
        public string Announced { get; set; } = "";
    }

    /// <summary>The newest version the last check found, when it is newer than the running one.</summary>
    public Version? KnownUpdate => Version.TryParse(Read().Latest, out var v) && v > Current ? v : null;

    /// <summary>The version of the plugin file in the folder; it is newer than <see cref="Current"/> until the client restarts.</summary>
    public Version? Installed => VersionOf(TargetPath);

    /// <summary>True for one client per interval; it notes the time first, so a failing check is not repeated by every client.</summary>
    public bool TakeDailyCheck(DateTime nowUtc)
    {
        return Exclusive(() =>
        {
            var state = Read();
            if (nowUtc >= state.LastCheckUtc && nowUtc - state.LastCheckUtc < CheckInterval)
                return false;
            state.LastCheckUtc = nowUtc;
            Write(state);
            return true;
        }, TimeSpan.FromSeconds(2), busy: false);
    }

    /// <summary>True once per version: only one client asks about it.</summary>
    public bool TakeAnnouncement(Version version)
    {
        return Exclusive(() =>
        {
            var state = Read();
            if (state.Announced == version.ToString())
                return false;
            state.Announced = version.ToString();
            Write(state);
            return true;
        }, TimeSpan.FromSeconds(2), busy: false);
    }

    /// <summary>The newest signed release above the running version, or null.</summary>
    public async Task<CollectorRelease?> FindAsync(CancellationToken token = default)
    {
        var json = System.Text.Encoding.UTF8.GetString(await DownloadAsync(new Uri(ReleaseList), token).ConfigureAwait(false));
        CollectorRelease? best = null;
        foreach (var release in JArray.Parse(json).OfType<JObject>())
        {
            var tag = (string?)release["tag_name"] ?? "";
            if ((bool?)release["draft"] == true || (bool?)release["prerelease"] == true ||
                !tag.StartsWith(TagPrefix, StringComparison.Ordinal) || !Version.TryParse(tag[TagPrefix.Length..], out var parsed))
                continue;
            var version = ThreeParts(parsed);
            if (version <= Current || version <= best?.Version)
                continue;
            var urls = (release["assets"] as JArray ?? []).Select(a => (string?)a["browser_download_url"] ?? "")
                .Where(u => u.StartsWith(DownloadPrefix, StringComparison.Ordinal)).ToList();
            var zip = urls.FirstOrDefault(u => u.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            if (zip != null && urls.Contains(zip + SignatureExtension))
                best = new CollectorRelease(version, new Uri(zip), new Uri(zip + SignatureExtension));
        }
        Exclusive(() =>
        {
            var state = Read();
            state.Latest = best?.Version.ToString() ?? "";
            Write(state);
            return true;
        }, TimeSpan.FromSeconds(2), busy: false);
        return best;
    }

    /// <summary>
    /// Downloads, checks and puts the release in place. Throws without having changed anything when the signature, the version or the
    /// content is wrong. False = another client had already installed it.
    /// </summary>
    public async Task<bool> InstallAsync(CollectorRelease release, CancellationToken token = default)
    {
        var zip = await DownloadAsync(release.Zip, token).ConfigureAwait(false);
        var signature = System.Text.Encoding.ASCII.GetString(await DownloadAsync(release.Signature, token).ConfigureAwait(false));
        if (!ReleaseKey.Verify(zip, signature, _publicKey))
            throw new InvalidDataException("The release is not signed with the SkuaSim key. Nothing was installed.");
        var dll = ReadDll(zip);
        return Exclusive(() => Replace(dll, release.Version), TimeSpan.FromSeconds(30), busy: null as bool?)
            ?? throw new IOException("Another client is installing an update. Try again in a moment.");
    }

    private bool Replace(byte[] dll, Version expected)
    {
        if (Installed is { } there && there >= expected)
            return false;
        RemoveOldFiles(keepNewest: false);
        var fresh = TargetPath + ".new"; // Skua loads only *.dll
        File.WriteAllBytes(fresh, dll);
        try
        {
            // The tag names the version, the signed file proves it: an old signed release under a new tag is refused.
            if (VersionOf(fresh) is not { } version || version != expected)
                throw new InvalidDataException($"The release says {expected}, its plugin file does not. Nothing was installed.");
            var old = $"{TargetPath}.{Installed ?? Current}.old";
            if (File.Exists(old))
                old = $"{TargetPath}.{Installed ?? Current}-{DateTime.UtcNow:yyyyMMddHHmmss}.old"; // still loaded by a running client
            File.Move(TargetPath, old);
            try
            {
                File.Move(fresh, TargetPath);
            }
            catch
            {
                File.Move(old, TargetPath);
                throw;
            }
            return true;
        }
        finally
        {
            try { File.Delete(fresh); } catch { }
        }
    }

    /// <summary>Deletes replaced plugin files that no client has loaded any more; the newest one stays for going back.</summary>
    public void RemoveOldFiles(bool keepNewest = true)
    {
        try
        {
            var old = new DirectoryInfo(Path.GetDirectoryName(TargetPath)!).GetFiles(Path.GetFileName(TargetPath) + ".*.old")
                .OrderByDescending(f => f.LastWriteTimeUtc).Skip(keepNewest ? 1 : 0);
            foreach (var file in old)
            {
                try { file.Delete(); } catch { } // loaded by a running client
            }
        }
        catch { }
    }

    private static byte[] ReadDll(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var entry = archive.Entries.FirstOrDefault(e => e.FullName == DllName)
            ?? throw new InvalidDataException($"The release has no {DllName}. Nothing was installed.");
        if (entry.Length > MaxDownloadBytes)
            throw new InvalidDataException("The plugin file in the release is too large. Nothing was installed.");
        using var content = new MemoryStream();
        using var stream = entry.Open();
        stream.CopyTo(content);
        return content.ToArray();
    }

    private async Task<byte[]> DownloadAsync(Uri uri, CancellationToken token)
    {
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"GitHub answered {(int)response.StatusCode}.");
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            content.Write(buffer, 0, read);
            if (content.Length > MaxDownloadBytes)
                throw new InvalidDataException("The download is too large.");
        }
        return content.ToArray();
    }

    /// <summary>Reads the version without loading the file.</summary>
    private static Version? VersionOf(string path)
    {
        try
        {
            return AssemblyName.GetAssemblyName(path) is { Name: "SkuaSim.Collector", Version: { } v } ? ThreeParts(v) : null;
        }
        catch
        {
            return null;
        }
    }

    private static Version ThreeParts(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    private State Read()
    {
        try { return JsonConvert.DeserializeObject<State>(File.ReadAllText(_statePath)) ?? new State(); }
        catch { return new State(); }
    }

    private void Write(State state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
            File.WriteAllText(_statePath, JsonConvert.SerializeObject(state, Formatting.Indented));
        }
        catch { }
    }

    private T Exclusive<T>(Func<T> action, TimeSpan wait, T busy)
    {
        using var mutex = new Mutex(false, MutexName);
        var owned = false;
        try
        {
            try { owned = mutex.WaitOne(wait); }
            catch (AbandonedMutexException) { owned = true; }
            return owned ? action() : busy;
        }
        finally
        {
            if (owned)
                mutex.ReleaseMutex();
        }
    }
}
