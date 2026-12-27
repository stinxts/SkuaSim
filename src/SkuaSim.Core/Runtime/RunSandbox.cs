using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security;
using System.Text.RegularExpressions;
using Skua.Core.Interfaces;

namespace SkuaSim.Runtime;

/// <summary>
/// What a run may touch outside itself: nothing on the network, and nothing written in the Skua folders. Compiled scripts
/// reach it through <see cref="SimNet"/>, <see cref="SimFiles"/> and <see cref="SimDirectory"/> (Compilation/SandboxRewriter).
/// Writes under a protected root go to a private overlay; a path the run wrote or deleted is read from the overlay from
/// then on, every other path from the real folder.
/// </summary>
public sealed partial class RunSandbox
{
    private readonly object _gate = new();
    private readonly string _overlay;
    private readonly List<string> _roots = new();
    private readonly HashSet<string> _owned = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(SimHooks.RunSlot? By, string Call)> _blocked = new();

    public RunSandbox(string overlayDirectory)
    {
        _overlay = overlayDirectory;
        Protect(Skua.Core.Models.ClientFileSources.SkuaDIR, Skua.Core.Models.ClientFileSources.SkuaScriptsDIR,
            Skua.Core.Models.ClientFileSources.VibeSkuaDIR, Skua.Core.Models.ClientFileSources.LegacySkuaDIR);
    }

    /// <summary>Called once per account for each distinct refused network call, with the API and the host only.</summary>
    public Action<string>? OnBlocked { get; set; }

    /// <summary>The refused network calls of one account, each once, in the order they were first made. The accounts of a run share this sandbox; a thread that is known to no run counts for all of them.</summary>
    internal List<string> BlockedCallsOf(SimHooks.RunSlot account)
    {
        lock (_gate)
            return _blocked.Where(b => b.By == null || b.By == account).Select(b => b.Call).Distinct().ToList();
    }

    /// <summary>Adds folders whose files the run must not change. A folder inside another protected one is already covered.</summary>
    public void Protect(params string?[] directories)
    {
        lock (_gate)
        {
            foreach (var directory in directories)
            {
                if (string.IsNullOrWhiteSpace(directory) || Full(directory) is not { } full)
                    continue;
                full = Path.TrimEndingDirectorySeparator(full);
                if (_roots.Any(r => IsUnder(full, r)))
                    continue;
                // Roots already in use keep their overlay number, so a wider one is only allowed before the first write.
                if (_owned.Count == 0)
                    _roots.RemoveAll(r => IsUnder(r, full));
                _roots.Add(full);
            }
        }
    }

    public void Block(string api, string host)
    {
        var entry = host.Length == 0 ? api : $"{api} {host}";
        var by = SimHooks.Current;
        lock (_gate)
        {
            if (_blocked.Contains((by, entry)))
                return;
            _blocked.Add((by, entry));
        }
        OnBlocked?.Invoke(entry);
    }

    public bool IsProtected(string? path) => path != null && Full(path) is { } full && Map(full) != null;

    /// <summary>The path to read <paramref name="path"/> from.</summary>
    public string Read(string path)
    {
        if (Full(path) is not { } full || Map(full) is not { } overlay)
            return path;
        lock (_gate)
        {
            if (_owned.Contains(full))
                return overlay;
        }
        return !File.Exists(full) && !Directory.Exists(full) && Directory.Exists(overlay) ? overlay : path;
    }

    /// <summary>The path to change <paramref name="path"/> at: the overlay, holding a copy of the real file if there is one.</summary>
    public string Write(string path)
    {
        if (Full(path) is not { } full || Map(full) is not { } overlay)
            return path;
        lock (_gate)
        {
            if (Directory.Exists(full))
            {
                Directory.CreateDirectory(overlay);
                return overlay;
            }
            var parent = Path.GetDirectoryName(full);
            var overlayParent = Path.GetDirectoryName(overlay)!;
            // A write into a folder that does not exist fails as it would for real.
            if (parent != null && (Directory.Exists(parent) || Directory.Exists(overlayParent)))
                Directory.CreateDirectory(overlayParent);
            if (_owned.Add(full))
            {
                if (File.Exists(overlay))
                    File.Delete(overlay);
                if (File.Exists(full) && Directory.Exists(overlayParent))
                    File.Copy(full, overlay);
            }
            return overlay;
        }
    }

    public string CreateDirectory(string path) => Full(path) is { } full && Map(full) is { } overlay ? overlay : path;

    /// <summary>A folder of the real installation is not deleted: the overlay only knows single files.</summary>
    public string DeleteDirectory(string path)
    {
        if (Full(path) is not { } full || Map(full) is not { } overlay)
            return path;
        if (Directory.Exists(full))
            throw new IOException("SkuaSim: a simulated run does not delete a folder of the Skua installation.");
        return overlay;
    }

    /// <summary>Refused when <paramref name="path"/> is protected (folder moves, DirectoryInfo changes).</summary>
    public string Refuse(string path) => IsProtected(path)
        ? throw new IOException("SkuaSim: a simulated run does not change a folder of the Skua installation.")
        : path;

    /// <summary>Directory listing of a protected folder: the real entries the run did not replace, plus its own.</summary>
    public string[] List(string path, Func<string, IEnumerable<string>> list, bool files, bool directories)
    {
        if (Full(path) is not { } full || Map(full) is not { } overlay)
            return list(path).ToArray();
        var real = Directory.Exists(full);
        var own = Directory.Exists(overlay);
        if (!real && !own)
            return list(path).ToArray(); // the usual DirectoryNotFoundException
        var result = new List<string>();
        var added = false;
        lock (_gate)
        {
            if (real)
                result.AddRange(list(full).Where(entry => !_owned.Contains(entry)).Select(entry => Path.Combine(path, Path.GetRelativePath(full, entry))));
            if (own)
            {
                var seen = new HashSet<string>(result, StringComparer.OrdinalIgnoreCase);
                foreach (var entry in list(overlay))
                {
                    var name = Path.Combine(path, Path.GetRelativePath(overlay, entry));
                    var isDirectory = Directory.Exists(entry);
                    if ((isDirectory ? directories : files) && seen.Add(name))
                    {
                        result.Add(name);
                        added = true;
                    }
                }
            }
        }
        if (added)
            result.Sort(StringComparer.OrdinalIgnoreCase);
        return result.ToArray();
    }

    private static string? Full(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null; // the real API takes or refuses it ("File.Replace(a, b, null)")
        try
        {
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                path = path[4..];
            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null; // the real API reports it
        }
    }

    private static bool IsUnder(string full, string root) =>
        full.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
        (full.Length == root.Length || full[root.Length] is '\\' or '/' || root[^1] is '\\' or '/');

    private string? Map(string full)
    {
        lock (_gate)
        {
            for (var i = 0; i < _roots.Count; i++)
                if (IsUnder(full, _roots[i]))
                    return Path.TrimEndingDirectorySeparator(Path.Combine(_overlay, i.ToString(), full[_roots[i].Length..].TrimStart('\\', '/')));
        }
        return null;
    }
}

/// <summary>Path redirection for the file APIs of compiled scripts.</summary>
public static partial class SimFiles
{
    public static string Read(string path) => Web(path) ?? SimHooks.Sandbox?.Read(path) ?? path;
    public static string Write(string path)
    {
        var at = Change(path);
        SimHooks.Sandbox?.NoteWritten(at);
        return at;
    }

    public static string CreateDirectory(string path) => SimHooks.Sandbox?.CreateDirectory(path) ?? path;
    public static string DeleteDirectory(string path) => SimHooks.Sandbox?.DeleteDirectory(path) ?? path;
    public static string MoveDirectory(string path) => SimHooks.Sandbox?.Refuse(path) ?? path;

    /// <summary>A FileInfo about to be changed: its overlay copy. A protected DirectoryInfo is not changed.</summary>
    public static T Writable<T>(T info) where T : class
    {
        if (info is not FileSystemInfo entry || SimHooks.Sandbox is not { } sandbox || !sandbox.IsProtected(entry.FullName))
            return info;
        if (entry is FileInfo)
            return (T)(object)new FileInfo(sandbox.Write(entry.FullName));
        sandbox.Refuse(entry.FullName);
        return info;
    }

    /// <summary>A FileInfo whose content is about to be written.</summary>
    public static T Written<T>(T info) where T : class
    {
        var at = Writable(info);
        if (at is FileInfo file)
            SimHooks.Sandbox?.NoteWritten(file.FullName);
        return at;
    }

    // XML and similar APIs take an address where a path is expected.
    private static string? Web(string? path)
    {
        if (path != null && (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                             path.StartsWith("ftp://", StringComparison.OrdinalIgnoreCase)))
            SimNet.Refuse("WebRequest", path);
        return null;
    }
}

/// <summary>The listing members of <see cref="Directory"/>, with the run's own files merged in.</summary>
public static class SimDirectory
{
    public static string[] GetFiles(string path) => Files(path, p => Directory.GetFiles(p));
    public static string[] GetFiles(string path, string searchPattern) => Files(path, p => Directory.GetFiles(p, searchPattern));
    public static string[] GetFiles(string path, string searchPattern, SearchOption searchOption) => Files(path, p => Directory.GetFiles(p, searchPattern, searchOption));
    public static string[] GetFiles(string path, string searchPattern, EnumerationOptions enumerationOptions) => Files(path, p => Directory.GetFiles(p, searchPattern, enumerationOptions));

    public static IEnumerable<string> EnumerateFiles(string path) => GetFiles(path);
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern) => GetFiles(path, searchPattern);
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption) => GetFiles(path, searchPattern, searchOption);
    public static IEnumerable<string> EnumerateFiles(string path, string searchPattern, EnumerationOptions enumerationOptions) => GetFiles(path, searchPattern, enumerationOptions);

    public static string[] GetDirectories(string path) => Folders(path, p => Directory.GetDirectories(p));
    public static string[] GetDirectories(string path, string searchPattern) => Folders(path, p => Directory.GetDirectories(p, searchPattern));
    public static string[] GetDirectories(string path, string searchPattern, SearchOption searchOption) => Folders(path, p => Directory.GetDirectories(p, searchPattern, searchOption));
    public static string[] GetDirectories(string path, string searchPattern, EnumerationOptions enumerationOptions) => Folders(path, p => Directory.GetDirectories(p, searchPattern, enumerationOptions));

    public static IEnumerable<string> EnumerateDirectories(string path) => GetDirectories(path);
    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern) => GetDirectories(path, searchPattern);
    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption) => GetDirectories(path, searchPattern, searchOption);
    public static IEnumerable<string> EnumerateDirectories(string path, string searchPattern, EnumerationOptions enumerationOptions) => GetDirectories(path, searchPattern, enumerationOptions);

    public static string[] GetFileSystemEntries(string path) => Entries(path, p => Directory.GetFileSystemEntries(p));
    public static string[] GetFileSystemEntries(string path, string searchPattern) => Entries(path, p => Directory.GetFileSystemEntries(p, searchPattern));
    public static string[] GetFileSystemEntries(string path, string searchPattern, SearchOption searchOption) => Entries(path, p => Directory.GetFileSystemEntries(p, searchPattern, searchOption));
    public static string[] GetFileSystemEntries(string path, string searchPattern, EnumerationOptions enumerationOptions) => Entries(path, p => Directory.GetFileSystemEntries(p, searchPattern, enumerationOptions));

    public static IEnumerable<string> EnumerateFileSystemEntries(string path) => GetFileSystemEntries(path);
    public static IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern) => GetFileSystemEntries(path, searchPattern);
    public static IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern, SearchOption searchOption) => GetFileSystemEntries(path, searchPattern, searchOption);
    public static IEnumerable<string> EnumerateFileSystemEntries(string path, string searchPattern, EnumerationOptions enumerationOptions) => GetFileSystemEntries(path, searchPattern, enumerationOptions);

    private static string[] Files(string path, Func<string, IEnumerable<string>> list) => SimHooks.Sandbox?.List(path, list, true, false) ?? list(path).ToArray();
    private static string[] Folders(string path, Func<string, IEnumerable<string>> list) => SimHooks.Sandbox?.List(path, list, false, true) ?? list(path).ToArray();
    private static string[] Entries(string path, Func<string, IEnumerable<string>> list) => SimHooks.Sandbox?.List(path, list, true, true) ?? list(path).ToArray();
}

/// <summary>
/// Every network API of compiled scripts ends here and fails at once, as on a PC without internet: the exception is of the
/// type the API normally throws, no connection is opened and no real time passes. Compiled scripts never reach the network,
/// with or without a running simulation. Only the API and the host are recorded, never a path, a query, a body or a name.
/// </summary>
public static class SimNet
{
    private const string Offline = "No such host is known. (SkuaSim: a simulated run has no network)";

    /// <summary>Records and throws while evaluating one operand of a network call (its receiver, host or first argument).</summary>
    public static T Guard<T>(string api, T operand)
    {
        if (operand is null)
            return operand; // "x?.Connect()" on null does nothing
        throw Refuse(api, operand);
    }

    /// <summary>For a network method used as a delegate.</summary>
    public static T Blocked<T>(string api) => throw Refuse(api, null);

    public static Exception Refuse(string api, object? operand)
    {
        SimHooks.Sandbox?.Block(api, Host(operand));
        var socket = new SocketException((int)SocketError.HostNotFound);
        Exception error = api.Split('.', ' ')[0] switch
        {
            "WebRequest" or "WebClient" => new WebException(Offline, socket, WebExceptionStatus.NameResolutionFailure, null),
            "Ping" => new PingException(Offline, socket),
            "SmtpClient" => new SmtpException(Offline, socket),
            "ClientWebSocket" => new WebSocketException(Offline, socket),
            "HttpClient" or "HttpClients" or "ValidatedHttpExtensions" => new HttpRequestException(Offline, socket),
            _ => socket
        };
        throw error;
    }

    /// <summary>Replaces the handler a script gives an HttpClient (or adds one), so every request fails.</summary>
    public static HttpMessageHandler Handler() => new OfflineHandler();
    public static HttpMessageHandler Handler(HttpMessageHandler replaced) => new OfflineHandler();

    /// <summary>Stands in for an HttpClient that Skua itself provides.</summary>
    public static HttpClient Client(HttpClient? replaced = null) => new(new OfflineHandler()) { BaseAddress = replaced?.BaseAddress };

    private static readonly Regex HostName = new(@"^[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*$", RegexOptions.CultureInvariant);

    internal static string Host(object? operand)
    {
        var host = operand switch
        {
            Uri uri => uri.IsAbsoluteUri ? uri.Host : "",
            IPEndPoint ip => ip.Address.ToString(),
            DnsEndPoint dns => dns.Host,
            IPAddress address => address.ToString(),
            WebRequest request => request.RequestUri.Host,
            ProcessStartInfo info => Program(info.FileName),
            string text => Uri.TryCreate(text, UriKind.Absolute, out var parsed) && parsed.Host.Length > 0 ? parsed.Host : Program(text),
            _ => ""
        };
        return string.Equals(host, Environment.MachineName, StringComparison.OrdinalIgnoreCase) ? "this computer" : host;
    }

    // A host name or a bare program name; anything with a folder or a file name in it is not written down.
    private static string Program(string text) =>
        text.Length == 0 ? "" : HostName.IsMatch(text) || IPAddress.TryParse(text, out _) ? text : "a local file or address";

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(Fail(request));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => throw Fail(request);

        private static Exception Fail(HttpRequestMessage request)
        {
            SimHooks.Sandbox?.Block($"HttpClient {request.Method}", Host(request.RequestUri));
            return new HttpRequestException(Offline, new SocketException((int)SocketError.HostNotFound));
        }
    }
}

/// <summary>
/// A simulated run starts no program and opens no link. Nothing is thrown, as a PC without internet would not throw:
/// "Process.Start" returns null (false on an instance) and Skua's process service does nothing. Each is listed once.
/// </summary>
public static class SimProcess
{
    public static Process? Start(ProcessStartInfo startInfo) => Nothing("Process.Start", startInfo);
    public static Process? Start(string fileName) => Nothing("Process.Start", fileName);
    public static Process? Start(string fileName, string arguments) => Nothing("Process.Start", fileName);
    public static Process? Start(string fileName, IEnumerable<string> arguments) => Nothing("Process.Start", fileName);
    public static Process? Start(string fileName, string userName, SecureString password, string domain) => Nothing("Process.Start", fileName);
    public static Process? Start(string fileName, string arguments, string userName, SecureString password, string domain) => Nothing("Process.Start", fileName);

    /// <summary>Stands in for the receiver of an instance "Start()".</summary>
    public static UnstartedProcess? Instance(Process? process) => process == null ? null : new UnstartedProcess(process);

    /// <summary>Stands in for Skua's ProcessStartService when one of its methods is used.</summary>
    public static UnstartedService? Service(IProcessService? service) => service == null ? null : new UnstartedService();

    internal static Process? Nothing(string api, object? target)
    {
        SimHooks.Sandbox?.Block(api, SimNet.Host(target));
        return null;
    }
}

public sealed class UnstartedProcess(Process process)
{
    public bool Start()
    {
        SimProcess.Nothing("Process.Start", process.StartInfo);
        return false;
    }
}

public sealed class UnstartedService
{
    public void OpenLink(string link) => SimProcess.Nothing("ProcessStartService.OpenLink", link);
    public void OpenVSC() => SimProcess.Nothing("ProcessStartService.OpenVSC", null);
    public void OpenVSC(string path) => SimProcess.Nothing("ProcessStartService.OpenVSC", null);
}

/// <summary>Base class of a script's own HttpClient subclass.</summary>
public class SimHttpClient : HttpClient
{
    public SimHttpClient() : base(SimNet.Handler()) { }
    public SimHttpClient(HttpMessageHandler handler) : base(SimNet.Handler(handler)) { }
    public SimHttpClient(HttpMessageHandler handler, bool disposeHandler) : base(SimNet.Handler(handler), disposeHandler) { }
}

/// <summary>WebClient of a compiled script: every transfer asks for a request first, and gets none.</summary>
#pragma warning disable SYSLIB0014 // scripts still use WebClient
public class SimWebClient : WebClient
{
    protected override WebRequest GetWebRequest(Uri address) => throw SimNet.Refuse("WebClient", address);
}
#pragma warning restore SYSLIB0014
