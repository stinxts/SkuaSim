using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Updating;

/// <summary>The updater against a fake GitHub: what it picks, what it refuses, and replacing a plugin file that is loaded.</summary>
internal static class UpdaterTests
{
    private const string Base = "https://github.com/stinxts/SkuaSim/releases/download/";

    private sealed class FakeGitHub : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = new();
        public JArray Releases { get; } = new();
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request);
            var url = request.RequestUri!.ToString();
            var body = url.StartsWith("https://api.github.com/repos/stinxts/SkuaSim/releases", StringComparison.Ordinal)
                ? System.Text.Encoding.UTF8.GetBytes(Releases.ToString()) : Files.GetValueOrDefault(url);
            return Task.FromResult(body == null ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }

        public void Publish(string tag, byte[] zip, string? signature, string root = Base, bool prerelease = false)
        {
            var url = $"{root}{tag}/SkuaSim_Collector.zip";
            Files[url] = zip;
            var assets = new JArray(new JObject { ["browser_download_url"] = url });
            if (signature != null)
            {
                Files[url + ".sig"] = System.Text.Encoding.ASCII.GetBytes(signature);
                assets.Add(new JObject { ["browser_download_url"] = url + ".sig" });
            }
            Releases.Add(new JObject { ["tag_name"] = tag, ["draft"] = false, ["prerelease"] = prerelease, ["assets"] = assets });
        }
    }

    private static byte[] Dll(string version)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("SkuaSim.Collector") { Version = new Version(version) }, typeof(object).Assembly);
        assembly.DefineDynamicModule("m").DefineType("T").CreateType();
        using var stream = new MemoryStream();
        assembly.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Zip(byte[] dll, string name = CollectorUpdater.DllName)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry(name).Open())
            entry.Write(dll);
        return stream.ToArray();
    }

    public static void Run(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("Updater: testing the release choice, the signature, and replacing a loaded plugin file...");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var foreignKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportPkcs8PrivateKeyPem();
        var publicKey = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var mutex = @"Local\SkuaSimUpdaterTest" + Environment.ProcessId;
        var dir = Path.Combine(tempDir, "updater");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, CollectorUpdater.DllName);
        var original = Dll("1.0.0.0");
        File.WriteAllBytes(target, original);

        CollectorUpdater Updater(FakeGitHub hub, string current = "1.0.0.0") => new(target, new Version(current), dir, hub, publicKey) { MutexName = mutex };
        CollectorRelease? Find(CollectorUpdater updater) => updater.FindAsync().GetAwaiter().GetResult();
        void Refused(byte[] zip, string signature, string what)
        {
            var hub = new FakeGitHub();
            hub.Publish("collector-v1.5.0", zip, signature);
            using var updater = Updater(hub);
            var release = Find(updater)!;
            var refused = false;
            try { updater.InstallAsync(release).GetAwaiter().GetResult(); }
            catch (InvalidDataException) { refused = true; }
            assert(refused && File.ReadAllBytes(target).SequenceEqual(original) && Directory.GetFiles(dir, "*.new").Length == 0 && Directory.GetFiles(dir, "*.old").Length == 0,
                $"{what}: must be refused and change nothing");
        }

        // The highest signed Collector release wins; others, older ones and foreign downloads do not count.
        var github = new FakeGitHub();
        var good = Zip(Dll("1.10.0.0"));
        github.Publish("collector-v1.9.0", Zip(Dll("1.9.0.0")), ReleaseKey.Sign(Zip(Dll("1.9.0.0")), pem));
        github.Publish("collector-v1.10.0", good, ReleaseKey.Sign(good, pem));
        github.Publish("collector-v0.9.0", good, "x");
        github.Publish("collector-v3.0.0", good, "x", prerelease: true);
        github.Publish("collector-v4.0.0", good, "x", root: "https://example.com/");
        github.Publish("collector-v5.0.0", good, signature: null);
        github.Publish("simulator-v9.0.0", good, "x");
        using var first = Updater(github);
        var found = Find(first);
        assert(found?.Version == new Version(1, 10, 0) && first.KnownUpdate == found.Version, $"1.10.0 must be found, found {found?.Version}");
        assert(github.Requests.All(r => r.Method == HttpMethod.Get && r.Content == null && r.Headers.UserAgent.ToString() == "SkuaSim-Collector"), "Only plain downloads, nothing sent");
        using (var newest = Updater(github, "1.10.0.0"))
            assert(Find(newest) == null && newest.KnownUpdate == null, "The running version is no update");
        Find(first);

        // Refused: foreign key, changed content, an old signed file under a new tag, no plugin inside.
        var signed = Zip(Dll("1.5.0.0"));
        Refused(signed, ReleaseKey.Sign(signed, foreignKey.ExportPkcs8PrivateKeyPem()), "A foreign signature");
        Refused(Zip(Dll("1.5.0.1")), ReleaseKey.Sign(signed, pem), "Content changed after signing");
        Refused(signed, "not a signature", "A broken signature");
        var old = Zip(Dll("1.2.0.0"));
        Refused(old, ReleaseKey.Sign(old, pem), "An old release under a new tag");
        var other = Zip(Dll("1.5.0.0"), "sub/" + CollectorUpdater.DllName);
        Refused(other, ReleaseKey.Sign(other, pem), "A zip without the plugin");

        // Replacing the file while it is loaded, as in a running client.
        var context = new AssemblyLoadContext("loaded", isCollectible: true);
        context.LoadFromAssemblyPath(target);
        assert(first.InstallAsync(found!).GetAwaiter().GetResult(), "The update must be installed");
        assert(first.Installed == new Version(1, 10, 0), $"The plugin file must be 1.10.0, is {first.Installed}");
        assert(File.ReadAllBytes(target + ".1.0.0.old").SequenceEqual(original), "The old file must stay for going back");
        assert(Directory.GetFiles(dir, "*.dll").Length == 1, "Skua must find one plugin file only");
        assert(!first.InstallAsync(found!).GetAwaiter().GetResult(), "A second client must not install it again");

        // One check per 4 hours and one question per version for all clients of the PC.
        using var second = Updater(github);
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        assert(first.TakeCheck(now) && !second.TakeCheck(now.AddHours(4).AddSeconds(-1)) && second.TakeCheck(now.AddHours(4)) && !first.TakeCheck(now.AddHours(5)), "One check per 4 hours, shared");
        assert(second.TakeCheck(now.AddDays(-30)), "A clock set back must not stop the checks");
        assert(first.TakeAnnouncement(found!.Version) && !second.TakeAnnouncement(found.Version) && second.TakeAnnouncement(new Version(2, 0, 0)), "One question per version");
        context.Unload();

        assert(ReleaseKey.Public.Length > 100 && !ReleaseKey.Verify(good, ReleaseKey.Sign(good, pem), ReleaseKey.Public), "The real key must be set and refuse other keys");
        Console.WriteLine("   OK: newest signed release, 5 refusals without a trace, loaded file replaced, one check per 4 hours, one question per version");
    }
}
