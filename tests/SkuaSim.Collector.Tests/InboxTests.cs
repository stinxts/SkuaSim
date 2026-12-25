using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Storage;

/// <summary>Any number of clients saving at once: every delta written to the inbox is in gamedata.json exactly once.</summary>
internal static class InboxTests
{
    public const string ClientArgument = "--inbox-client";
    private const int Clients = 20;
    private const int KilledClients = 6;
    private const int SavesPerClient = 25;
    private const int EndlessSaves = 100_000; // a client to be killed never finishes first

    /// <summary>One client process of the stress test: a line on stdout for each save that returned.</summary>
    public static void RunClient(string database, string mutex, string id, int saves)
    {
        var store = new GameDatabaseStore(database) { MutexName = mutex, MergeInterval = TimeSpan.Zero };
        for (var i = 0; i < saves; i++)
        {
            store.SaveDelta(Delta($"c{id}x{i}"));
            Console.WriteLine(i);
            store.MergeInboxIfDue();
            store.LoadCurrent(); // a reader without the lock must never break a swap
        }
    }

    private static GameDatabase Delta(string map)
    {
        var db = new GameDatabase();
        db.Maps[map] = new CapturedMap { Name = map, Visits = 1 };
        db.Maps["shared"] = new CapturedMap { Name = "shared", Visits = 1 };
        return db;
    }

    public static void Run(Action<bool, string> assert, string tempDir, GameDatabase realDelta)
    {
        Console.WriteLine("Inbox: testing that any number of clients save at once and nothing is lost or counted twice...");
        GameDatabaseStore Store(string path, List<string>? problems = null, string? mirror = null) =>
            new(path, mirror == null ? null : new[] { mirror }) { MutexName = TestMutex.Name, ReportProblem = p => problems?.Add(p) };
        string NewDatabase(string name)
        {
            var dir = Path.Combine(tempDir, "inbox-" + name);
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "gamedata.json");
        }
        long Shared(GameDatabase db) => db.Maps["shared"].Visits;

        // A delta that went through its file gives the same data as one merged straight from memory.
        {
            var direct = new GameDatabase();
            GameDatabaseStore.MergeInto(direct, realDelta);
            var expected = Data(direct);
            var viaFile = Store(NewDatabase("same")).FlushDelta(realDelta);
            var difference = Difference(expected, Data(viaFile));
            assert(difference == null, $"The inbox file keeps everything the delta had ({difference})");
        }

        // Saving does not wait for the client that is merging, and the background merge gives up at once.
        {
            var path = NewDatabase("busy");
            var store = Store(path);
            store.FlushDelta(Delta("first"));
            using var held = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var holder = new Thread(() =>
            {
                using var m = new Mutex(false, TestMutex.Name);
                m.WaitOne();
                held.Set();
                release.Wait();
                m.ReleaseMutex();
            });
            holder.Start();
            held.Wait();
            // The lock stays held until both calls are back, so a call that waits for it never returns. The minute only
            // ends a hanging test; a slow disk or a busy PC does not fail it.
            var other = new GameDatabaseStore(path) { MutexName = TestMutex.Name, MergeInterval = TimeSpan.Zero, MutexWait = Timeout.InfiniteTimeSpan };
            var client = Task.Run(() =>
            {
                other.SaveDelta(Delta("second"));
                return other.MergeInboxIfDue();
            });
            var returned = Task.WhenAny(client, Task.Delay(TimeSpan.FromMinutes(1))).Result == client;
            release.Set();
            holder.Join();
            assert(returned && client.Result == null && other.HasPendingDelta, "A busy database does not hold the client");
            // That client closes here; another one merges its file.
            assert(Shared(Store(path).MergeInboxNow()!) == 2, "The file of a closed client is merged by the next one");
            store.SaveDelta(Delta("third"));
            assert(!store.MergeIsDue() && store.MergeInboxIfDue() == null && Store(path).MergeInboxNow() != null,
                "The background merge waits for its interval, the one the user asks for does not");
            // FAT32 rounds the file's time up to 2 s: that is a file just written, not a clock that was set back.
            store.SaveDelta(Delta("fourth"));
            // The next even second is what such a disk would store, so the test is the same on every disk; it is taken over 1 s ahead.
            while (DateTime.UtcNow.Ticks % (2 * TimeSpan.TicksPerSecond) > TimeSpan.TicksPerSecond)
                Thread.Sleep(20);
            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(path, now.AddTicks(2 * TimeSpan.TicksPerSecond - now.Ticks % (2 * TimeSpan.TicksPerSecond)));
            assert(!store.MergeIsDue(), "A file time rounded up to 2 s does not make the merge due");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            assert(store.MergeIsDue(), "A file time further ahead is a clock that was set back: the merge is due");
            assert(Store(path).MergeInboxNow() != null, "The merge after it");
        }

        // A client dies after saving gamedata.json and before cleaning up: its files are new again by name, not by content.
        {
            var path = NewDatabase("died");
            var store = Store(path);
            store.FlushDelta(Delta("a"));
            foreach (var file in Directory.GetFiles(store.InboxDirectory, "*.merged"))
                File.Move(file, Path.ChangeExtension(file, ".json"));
            assert(store.HasPendingDelta && Shared(store.MergeInboxNow()!) == 1 && !store.HasPendingDelta, "A merged file is not counted again");
            assert(Shared(store.FlushDelta(Delta("b"))) == 2 && Directory.GetFiles(store.InboxDirectory).Length == 1,
                "A file is deleted once gamedata.json and its .bak both hold it");
        }

        // Somebody reads gamedata.json (SkuaSim, a client that starts) while it is saved twice: the open file is the .bak by then.
        {
            var path = NewDatabase("reader");
            var folder = Path.GetDirectoryName(path)!;
            var store = Store(path);
            FileStream Open(string file, FileShare share) => new(file, FileMode.Open, FileAccess.Read, share);
            store.FlushDelta(Delta("a"));
            store.FlushDelta(Delta("b"));
            var before = File.ReadAllBytes(path);
            using (var reader = Open(path, FileShare.ReadWrite | FileShare.Delete))
            {
                store.FlushDelta(Delta("c"));
                var third = File.ReadAllBytes(path);
                assert(Shared(store.FlushDelta(Delta("d"))) == 4 && Shared(store.FlushDelta(Delta("e"))) == 5, "A reader does not stop the saves");
                assert(!third.SequenceEqual(before) && Shared(GameDatabaseStore.ReadSharedFile(path + ".bak")) == 4, "The .bak is the save before the last");
                using var copy = new MemoryStream();
                reader.CopyTo(copy);
                assert(copy.ToArray().SequenceEqual(before), "The reader reads the file it opened to its end");
            }
            assert(Directory.GetFiles(folder, "*.tmp").Length == 0, "The .bak that stepped aside is deleted");

            // A program that does not share the .bak: that save fails, nothing changes, and the next one takes the data.
            var (primary, backup) = (File.ReadAllBytes(path), File.ReadAllBytes(path + ".bak"));
            var failed = false;
            using (Open(path + ".bak", FileShare.Read))
                try { store.FlushDelta(Delta("f")); } catch (IOException) { failed = true; }
            assert(failed && File.ReadAllBytes(path).SequenceEqual(primary) && File.ReadAllBytes(path + ".bak").SequenceEqual(backup) &&
                   store.HasPendingDelta && Shared(store.MergeInboxNow()!) == 6, "A .bak that cannot be moved costs no data");
        }

        // Files that cannot be merged are kept and do not stop the others.
        {
            var path = NewDatabase("bad");
            var problems = new List<string>();
            var store = Store(path, problems, mirror: NewDatabase("mirror"));
            store.SaveDelta(Delta("good"));
            File.WriteAllText(Path.Combine(store.InboxDirectory, "20260101000000000-cut-000001.json"), "{\"Maps\":{\"x\":");
            File.WriteAllText(Path.Combine(store.InboxDirectory, "20260101000000000-new-000001.json"),
                $"{{\"SchemaVersion\":{GameDatabase.CurrentSchemaVersion + 1}}}");
            var orphans = new[]
            {
                path + ".14272-20261214044552.tmp", path + ".bak.14272-20261214044552.tmp", store.MirrorFilePaths[0] + ".1-20261214044552.tmp",
                Path.Combine(store.InboxDirectory, "x.json.tmp")
            };
            var kept = new[] { path + ".99-20261214044552.tmp", Path.Combine(Path.GetDirectoryName(path)!, "mine.tmp") };
            foreach (var tmp in orphans.Concat(kept))
                File.WriteAllText(tmp, "{");
            foreach (var tmp in orphans.Append(kept[1]))
                File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow.AddHours(-1));
            assert(Shared(store.MergeInboxNow()!) == 1 && problems.Count == 2, $"The good file is merged, the others reported ({string.Join(" | ", problems)})");
            assert(File.Exists(Path.Combine(store.InboxDirectory, "20260101000000000-cut-000001.bad")) &&
                   File.Exists(Path.Combine(store.InboxDirectory, "20260101000000000-new-000001.json")), "Neither is deleted");
            assert(!orphans.Any(File.Exists) && kept.All(File.Exists), "Old temporary files of closed clients go; recent ones and other files stay");
            assert(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(store.MirrorFilePaths[0])), "The mirror is the same file");

            var zip = store.ExportForSharing(Path.Combine(Path.GetDirectoryName(path)!, "exports"));
            assert(store.LoadCurrent().MergedDeltas is { Count: > 0 } && GameDatabaseStore.ReadSharedFile(zip).MergedDeltas == null,
                "The export does not carry the save file names and times");
        }

        // The inbox cannot be written: the data waits in memory.
        {
            var path = NewDatabase("disk");
            var store = Store(path);
            File.WriteAllText(store.InboxDirectory, "a file where the folder should be");
            var failed = false;
            try { store.SaveDelta(Delta("a")); } catch (IOException) { failed = true; }
            try { store.SaveDelta(Delta("b")); } catch (IOException) { }
            assert(failed && store.HasPendingDelta, "A failed save keeps the data");
            File.Delete(store.InboxDirectory);
            var saved = store.FlushPending()!;
            assert(Shared(saved) == 2 && saved.TotalFlushesMerged == 2, "Both deltas are saved once the folder works again");
        }

        Stress(assert, NewDatabase("stress"), Shared);
        Console.WriteLine($"   OK: {Clients} client processes at once, {KilledClients} of them killed, every save exactly once; crashes, bad files, orphans, full disk");
    }

    private static void Stress(Action<bool, string> assert, string path, Func<GameDatabase, long> shared)
    {
        var processes = new List<(Process Process, List<int> Saved)>();
        for (var c = 0; c < Clients; c++)
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in new[] { typeof(InboxTests).Assembly.Location, ClientArgument, path, TestMutex.Name, c.ToString(), (c < KilledClients ? EndlessSaves : SavesPerClient).ToString() })
                start.ArgumentList.Add(argument);
            var saved = new List<int>();
            var process = Process.Start(start)!;
            process.OutputDataReceived += (_, e) => { if (int.TryParse(e.Data, out var i)) lock (saved) saved.Add(i); };
            process.BeginOutputReadLine();
            processes.Add((process, saved));
        }
        // The first clients are killed at different moments, wherever they are (saving, merging, renaming).
        for (var c = 0; c < KilledClients; c++)
        {
            while (!processes[c].Process.HasExited && Count(processes[c].Saved) < 2 + c * 2)
                Thread.Sleep(1);
            processes[c].Process.Kill();
        }
        foreach (var (process, _) in processes)
        {
            var errors = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (errors.Length > 0)
                throw new Exception("Assertion failed: a client of the stress test failed: " + errors);
        }

        var store = new GameDatabaseStore(path) { MutexName = TestMutex.Name };
        var db = store.MergeInboxNow() ?? store.LoadCurrent();
        var expected = processes.SelectMany((p, c) => p.Saved.Select(i => $"c{c}x{i}")).ToList();
        var stored = db.Maps.Where(m => m.Key != "shared").ToDictionary(m => m.Key, m => m.Value.Visits);
        assert(processes.Skip(KilledClients).All(p => p.Saved.Count == SavesPerClient), "Every client that was not killed made all its saves");
        assert(processes.Take(KilledClients).All(p => p.Process.ExitCode != 0), "The other clients were really killed");
        var missing = expected.Where(m => !stored.ContainsKey(m)).ToList();
        assert(missing.Count == 0, $"Every save that returned is in the database (missing: {string.Join(", ", missing)})");
        assert(stored.Values.All(v => v == 1) && shared(db) == stored.Count && db.TotalFlushesMerged == stored.Count,
            $"No save is counted twice ({stored.Count} saves, shared {shared(db)}, flushes {db.TotalFlushesMerged})");
        // A client killed between its save and the line that confirms it: at most one each.
        assert(stored.Count - expected.Count is >= 0 and <= KilledClients, $"{stored.Count} stored, {expected.Count} confirmed");
        assert(!store.HasPendingDelta, "Nothing is left in the inbox");

        static int Count(List<int> list) { lock (list) return list.Count; }
    }

    /// <summary>The first place where two JSON trees differ.</summary>
    private static string? Difference(JToken a, JToken? b)
    {
        if (a is JObject x && b is JObject y)
            return x.Properties().Select(p => p.Name).Union(y.Properties().Select(p => p.Name))
                .Select(n => x[n] is { } value ? Difference(value, y[n]) : $"{y.Path}.{n}: only after the file")
                .FirstOrDefault(d => d != null);
        return JToken.DeepEquals(a, b) ? null : $"{a.Path}: {a.ToString(Formatting.None)} became {b?.ToString(Formatting.None) ?? "nothing"}";
    }

    /// <summary>The database without what differs between two saves of the same data.</summary>
    private static JObject Data(GameDatabase db)
    {
        var json = JObject.Parse(JsonConvert.SerializeObject(db, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
        // A new record's dates start at the time of the merge, so they differ between any two merges.
        foreach (var property in json.Descendants().OfType<JProperty>().Where(p => p.Name.EndsWith("Utc", StringComparison.Ordinal)).ToList())
            property.Remove();
        json.Remove(nameof(GameDatabase.TotalFlushesMerged));
        json.Remove(nameof(GameDatabase.MergedDeltas));
        return json;
    }
}
