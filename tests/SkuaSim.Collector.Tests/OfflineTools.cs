using System.Diagnostics;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;
using SkuaSim.Collector.Updating;

/// <summary>
/// Developer modes of this runner, on files given by path:
/// <c>--bench packet_schemas.json</c> (cost per packet), <c>--migrate copy-of-gamedata.json</c> (what a migration changes; never
/// give it the live file), <c>--restore-rep gamedata.json backup.json...</c> (gives quests whose reputation is 0 the value an
/// older backup still has; run it once, with the game clients closed; <c>--copy</c> before the path: a copy, no shared lock) and <c>--replay archive-folder out.json</c> (the raw archive through the current parsers).
/// Releases: <c>--sign-release zip</c> writes <c>zip.sig</c>, which must be uploaded next to the zip; <c>--new-release-key</c> makes
/// the key once (see <see cref="ReleaseKey"/>); <c>--check-release</c> shows what installed Collectors find on GitHub and tries its installation in a temporary folder.
/// </summary>
internal static class OfflineTools
{
    public static bool TryRun(string[] args)
    {
        switch (args)
        {
            case ["--bench", var samples]: Bench(samples); return true;
            case ["--migrate", var copy]: Migrate(copy); return true;
            case ["--restore-rep", "--copy", var target, .. var backups]: RestoreReputation(target, backups, TestMutex.Name); return true;
            case ["--restore-rep", var target, .. var backups]: RestoreReputation(target, backups, GameDatabaseStore.DefaultMutexName); return true;
            case ["--replay", var archive, var output]:
                File.WriteAllText(output, JsonConvert.SerializeObject(RawPacketReplay.Rebuild(archive), Formatting.Indented));
                Console.WriteLine($"Written: {output}");
                return true;
            case ["--new-release-key"]: NewReleaseKey(); return true;
            case ["--check-release"]: CheckRelease(); return true;
            case ["--sign-release", var zip]: SignRelease(zip); return true;
            case [InboxTests.ClientArgument, var database, var mutex, var id, var saves]: InboxTests.RunClient(database, mutex, id, int.Parse(saves)); return true;
            case [FightTests.ClientArgument, var folder, var id, var fights]: FightTests.RunClient(folder, int.Parse(id), int.Parse(fights)); return true;
            default: return false;
        }
    }

    private static string ReleaseKeyPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".skuasim", "collector-release-key.pem");

    /// <summary>Never replaces a key: installed Collectors accept only the one they know.</summary>
    private static void NewReleaseKey()
    {
        if (File.Exists(ReleaseKeyPath))
            throw new InvalidOperationException($"There is already a key: {ReleaseKeyPath}");
        Directory.CreateDirectory(Path.GetDirectoryName(ReleaseKeyPath)!);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(ReleaseKeyPath, key.ExportPkcs8PrivateKeyPem());
        Console.WriteLine($"Private key written to {ReleaseKeyPath}. Public key for ReleaseKey.cs:");
        Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static void CheckRelease()
    {
        var dir = Directory.CreateTempSubdirectory("skuasim-release-").FullName;
        try
        {
            var target = Path.Combine(dir, CollectorUpdater.DllName);
            File.WriteAllText(target, "");
            using var updater = new CollectorUpdater(target, new Version(0, 0, 0), dir);
            var release = updater.FindAsync().GetAwaiter().GetResult();
            Console.WriteLine(release == null ? "No signed release on GitHub." : $"Found {release.Version}: {release.Zip}");
            if (release != null)
                Console.WriteLine($"Installed in a temporary folder: {updater.InstallAsync(release).GetAwaiter().GetResult()}, version {updater.Installed}");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void SignRelease(string zip)
    {
        var data = File.ReadAllBytes(zip);
        var signature = ReleaseKey.Sign(data, File.ReadAllText(ReleaseKeyPath));
        if (!ReleaseKey.Verify(data, signature, ReleaseKey.Public))
            throw new InvalidOperationException("The key on this PC is not the one in ReleaseKey.cs: installed Collectors would refuse this release.");
        File.WriteAllText(zip + CollectorUpdater.SignatureExtension, signature);
        Console.WriteLine($"Signed: {zip + CollectorUpdater.SignatureExtension}");
    }

    /// <summary>Feeds the stored samples of each command again and again; placeholders are dropped, numbers stay real.</summary>
    private static void Bench(string samplesPath)
    {
        JObject root;
        using (var reader = new JsonTextReader(File.OpenText(samplesPath)) { DateParseHandling = DateParseHandling.None })
            root = JObject.Load(reader);
        var byCommand = ((JObject)root["Categories"]!).Properties().Where(p => !p.Name.StartsWith("skeleton_", StringComparison.Ordinal))
            .SelectMany(p => p.Value.OfType<JObject>())
            .Where(s => s["Payload"] is JObject payload && payload["cmd"]?.Type == JTokenType.String && !payload["cmd"]!.ToString().StartsWith('<'))
            .GroupBy(s => s["Payload"]!["cmd"]!.ToString())
            .ToDictionary(g => g.Key, g => g.Select(s => new JObject { ["params"] = new JObject { ["type"] = "json", ["dataObj"] = s["Payload"]!.DeepClone() } }).ToList());

        Console.WriteLine($"{"command",-18}{"samples",8}{"archive",9}{"us/packet",11}{"KB/packet",11}");
        foreach (var (command, packets) in byCommand.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var archive in new[] { false, true })
            {
                var engine = new PacketCollectorEngine { KillJournal = null };
                engine.SchemaSampler.Enabled = false;
                if (archive)
                    engine.Archive = new RawPacketArchive(Path.Combine(Path.GetTempPath(), "skuasim-bench-never-flushed"), "bench");
                // A room and the class of the samples first, so the combat path really finds its monsters.
                foreach (var context in new[] { "moveToArea", "updateClass" })
                    if (byCommand.TryGetValue(context, out var first))
                        engine.ProcessExtensionPacketJObject(first[0]);
                void Feed(int count)
                {
                    for (var i = 0; i < count; i++)
                        engine.ProcessExtensionPacketJObject(packets[i % packets.Count]);
                }
                Feed(2000);
                engine.TakeDeltaSnapshot();
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                Feed(5000);
                watch.Stop();
                allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
                Console.WriteLine($"{command,-18}{packets.Count,8}{(archive ? "on" : "off"),9}{watch.Elapsed.TotalMicroseconds / 5000,11:F1}{allocated / 5000.0 / 1024,11:F1}");
                if (!archive && !RawPacketArchive.Accepts(SkuaSim.Collector.Protocol.PacketDirection.Inbound, command))
                    break;
            }
        }
    }

    private static void RestoreReputation(string target, string[] backups, string mutexName)
    {
        var store = new GameDatabaseStore(target, Array.Empty<string>()) { MutexName = mutexName };
        var current = store.LoadCurrent();
        var delta = new GameDatabase();
        foreach (var path in backups)
        {
            var old = new GameDatabaseStore(path, Array.Empty<string>()) { MutexName = TestMutex.Name }.LoadCurrent(); // migrated in memory, so batch totals are already split
            foreach (var (id, quest) in old.Quests)
                if (quest.ObservedReward is { Rep: > 0 } known && current.Quests.GetValueOrDefault(id) is { ObservedReward.Rep: 0 } now)
                {
                    known.Samples = 0; // the same turn-ins are already counted
                    delta.Quests[id] = new CapturedQuest { ID = id, Once = now.Once, Upgrade = now.Upgrade, LastSeenUtc = quest.LastSeenUtc, ObservedReward = known };
                }
        }
        var after = store.FlushDelta(delta);
        foreach (var id in delta.Quests.Keys.Order())
            Console.WriteLine($"quest {id}: reputation 0 -> {after.Quests[id].ObservedReward!.Rep} (faction {after.Quests[id].ObservedReward!.FactionID})");
    }

    private static void Migrate(string copy)
    {
        var before = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(copy))!;
        var watch = Stopwatch.StartNew();
        var after = new GameDatabaseStore(copy) { MutexName = TestMutex.Name }.FlushDelta(new GameDatabase());
        Console.WriteLine($"v{before.SchemaVersion} -> v{after.SchemaVersion} in {watch.Elapsed.TotalSeconds:F1} s; file {new FileInfo(copy).Length / 1e6:F1} MB; backups: {string.Join(", ", Directory.GetFiles(Path.GetDirectoryName(copy)!, "*backup*").Select(Path.GetFileName))}");
        Console.WriteLine(after.MigrationLog.LastOrDefault());
        Console.WriteLine($"quests {before.Quests.Count}/{after.Quests.Count}, monsters {before.Monsters.Count}/{after.Monsters.Count}, items {before.Items.Count}/{after.Items.Count}, classes {before.Classes.Count}/{after.Classes.Count}, shops {before.Shops.Count}/{after.Shops.Count}");
        foreach (var (id, quest) in after.Quests)
        {
            var old = before.Quests[id].ObservedReward;
            if (old != null && (old.Gold != quest.ObservedReward!.Gold || old.Exp != quest.ObservedReward.Exp))
                Console.WriteLine($"  reward of {id}: gold {old.Gold} -> {quest.ObservedReward.Gold}, XP {old.Exp} -> {quest.ObservedReward.Exp}");
        }
        var changed = 0;
        foreach (var (key, monster) in before.Monsters)
            foreach (var (item, drop) in monster.Drops)
                if (after.Monsters[key].Drops[item] is var now && (now.EstimatedDropChance != drop.EstimatedDropChance || now.CreditedDropEvents != drop.CreditedDropEvents))
                    if (changed++ < 10)
                        Console.WriteLine($"  drop {key}/{item}: {drop.EstimatedDropChance} ({drop.RateSource}) -> {now.EstimatedDropChance} ({now.RateSource})");
        Console.WriteLine($"drop rates changed: {changed}");
    }
}
