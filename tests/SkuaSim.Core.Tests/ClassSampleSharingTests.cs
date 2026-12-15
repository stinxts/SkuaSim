using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>Points %LOCALAPPDATA% (where the class sampler keeps its account key) at a test folder.</summary>
internal sealed class LocalAppDataScope : IDisposable
{
    private readonly string? _before = Environment.GetEnvironmentVariable("LOCALAPPDATA");
    public LocalAppDataScope(string folder) => Environment.SetEnvironmentVariable("LOCALAPPDATA", folder);
    public void Dispose() => Environment.SetEnvironmentVariable("LOCALAPPDATA", _before);
}

/// <summary>
/// 48. The class sampler's progress file shared by several clients (PLAN §3.2 item 12). The simulator runs one client at
/// a time, so another client is a prepared record in the file, a piece of code that changes the file while the run is in
/// the middle of a phase, or (for the read-merge-write itself) other processes.
/// </summary>
internal static class ClassSampleSharingTests
{
    public const string ChildArg = "--class-sample-writer";
    private const int ChildWrites = 60;
    private const string UserA = "SecretSampler", UserB = "OtherSecretOne", Ghost = "0123456789ab";
    private static readonly string[] Names = { "Mage", "Rogue", "Warrior" };

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public static void Run(SimulationRunner runner, string tempDir)
    {
        Console.WriteLine("48. Testing the class sampler's progress file shared by several clients...");
        var dir = Path.Combine(tempDir, "class_sample_shared");
        var local = Path.Combine(dir, "local");
        Directory.CreateDirectory(local);
        using var scope = new LocalAppDataScope(local);
        var script = CoreTests.RepoFile("tools", "skua", "SkuaSim_ClassSample.cs");
        var source = File.ReadAllText(script);

        // Weapons with a damage range, as in test 39.
        var data = Path.Combine(dir, "gamedata.json");
        var weapons = new (int Id, string Name, int Range)[] { (990601, "Zz Worn Sword", 10), (990603, "Zz Middle Mace", 20), (990604, "Zz Low Dagger", 5), (990606, "Zz High Staff", 35) };
        File.WriteAllText(data, System.Text.Json.JsonSerializer.Serialize(new
        {
            SchemaVersion = SkuaSim.Collector.Models.GameDatabase.CurrentSchemaVersion,
            Items = weapons.ToDictionary(w => w.Id.ToString(), w => new { ID = w.Id, w.Name, Category = "Sword", ItemGroup = "Weapon", ItemRange = w.Range })
        }));
        ItemSetup Weapon(int id, bool equipped = false) => new() { Name = weapons.Single(w => w.Id == id).Name, Id = id, Category = "Sword", Equipped = equipped };

        // Phases: 1 target and 6 targets, 1 minute each, unless a test changes it. Nobody dies, so the times are exact.
        Scenario Make(string path, string user, int classes, double minutes = 60, params (string, object)[] options)
        {
            var s = CoreTests.ClassSampleScenario(path, false, minutes, new (string, object)[]
                { ("UltraPhase", false), ("MiniBossPhase", false), ("RegenPhase", false), ("WeaponPass", false) }.Concat(options).ToArray());
            s.Player.Username = user;
            s.Player.Invulnerable = true;
            foreach (var name in Names.Skip(1).Take(classes - 1))
                s.Inventory.Add(new() { Name = name, Category = "Class", Quantity = CoreTests.ClassSampleRank10Cp });
            s.Inventory.Add(Weapon(990601, equipped: true));
            return s;
        }
        SimulationReport Sim(Scenario s, string? path = null) => runner.Run(new SimulationRunOptions { ScriptPath = path ?? script, Scenario = s, GameDataPath = data });
        (SimulationReport Report, string Logs) Done(Scenario s, string? path = null)
        {
            var report = Sim(s, path);
            var logs = CoreTests.LogText(report);
            Assert(report.Outcome == SimulationOutcome.Completed, $"The run must complete ({report.Outcome}: {report.StopReason} {report.ExceptionText})\n{logs}");
            return (report, logs);
        }
        string At(string name) => Path.Combine(dir, name);
        JsonObject Load(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        string Phases(JsonObject file, string cls) => string.Join(" ", (file["entries"]?[cls + "|10"]?["phases"] as JsonObject)?.Select(p => $"{p.Key}:{p.Value!["status"]}") ?? []);
        JsonObject Client(string account, string utc, string? cls, string? phase) => new() { ["account"] = account, ["utc"] = utc, ["class"] = cls, ["phase"] = phase };
        const string live = "2026-01-01T12:04:00Z"; // the runs start at 12:00, a client counts for 5 minutes

        // 1. Mage is with a live client, in its first phase: this one does Rogue, then helps with Mage from the end, leaves
        // the phase the other client is in alone, and ends.
        var split = At("split.json");
        var start = new JsonObject { ["entries"] = new JsonObject(), ["clients"] = new JsonObject { [Ghost] = Client("someone", live, "Mage|10", "Mage|10/main") } };
        File.WriteAllText(split, start.ToString());
        var (_, logs1) = Done(Make(split, UserA, 2));
        var file = Load(split);
        Assert(logs1.Contains("2 classes found, 1 to do;") && logs1.Contains("1 other client(s) sampling now, 1 of the unfinished classes") &&
               logs1.Contains("Mage (rank 10) is being sampled by another client; left for later.") && logs1.Contains("Rogue (rank 10): claimed by this client.") &&
               logs1.Contains("Mage (rank 10): no free class left, helping the client that samples it.") &&
               logs1.Contains("Nothing left for this client. Other clients are still finishing: Mage."),
            $"The log says what was claimed, left and helped with:\n{logs1}");
        Assert(Phases(file, "Rogue") == "main:done farm6:done" && Phases(file, "Mage") == "farm6:done" &&
               (file["clients"] as JsonObject)!.Select(p => p.Key).SequenceEqual(new[] { Ghost }) && (string?)file["clients"]![Ghost]!["phase"] == "Mage|10/main",
            $"The phase the other client runs is left to it, and only its record stays: {file}");
        // The other client crashed: its record is too old for the next run, which finishes Mage.
        file["clients"]![Ghost]!["utc"] = "2026-01-01T11:54:00Z";
        File.WriteAllText(split, file.ToString());
        var (_, logs1B) = Done(Make(split, UserB, 2));
        file = Load(split);
        Assert(logs1B.Contains("Mage is free again: the client that had it no longer runs.") && logs1B.Contains("Rogue (rank 10) already done by another account, skipped.") &&
               logs1B.Contains("All classes sampled.") && Phases(file, "Mage") == "farm6:done main:done" && file["clients"] == null && (string?)file["entries"]!["Mage|10"]!["status"] == "done",
            $"An expired claim is free again; a class of another account is skipped: {file}\n{logs1B}");

        // 2. "Repeat classes other accounts already did": the second account samples them itself, once; the shared records stay.
        var accounts = (JsonObject)file["accounts"]!;
        Assert(accounts.Count == 2 && accounts.All(p => p.Key.Length == 12), $"One code per account: {accounts}");
        var codeA = accounts.Single(p => p.Value!["phases"]!["Rogue|10/main"] != null).Key;
        var shared = file["entries"]!.ToString();
        var (_, logsRepeat) = Done(Make(split, UserB, 2, 60, ("RepeatOtherAccounts", true)));
        file = Load(split);
        Assert(logsRepeat.Contains("Rogue (rank 10): 1 target, 60 s") && logsRepeat.Contains("Mage (rank 10): 6 targets, 60 s") && !logsRepeat.Contains("Mage (rank 10): 1 target, 60 s") &&
               JsonNode.DeepEquals(PhasesOnly(JsonNode.Parse(shared)!.AsObject()), PhasesOnly((JsonObject)file["entries"]!)),
            $"Only what this account did not do itself is repeated, and the first records stay: {file["entries"]}\n{logsRepeat}");
        Assert(Done(Make(split, UserB, 2, 60, ("RepeatOtherAccounts", true))).Logs.Contains("2 classes found, 0 to do"), "It is repeated only once");

        // 3. The same account again: a record of an older run of it is a run that is gone, however fresh. The lock was left
        // behind by a client that died with it.
        var again = At("same_account.json");
        File.WriteAllText(again, new JsonObject { ["entries"] = new JsonObject(), ["clients"] = new JsonObject { [Ghost] = Client(codeA, live, "Mage|10", "Mage|10/main") } }.ToString());
        using (var abandoned = new Mutex(false, @"Global\SkuaSim_ClassSample_" +
                   Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(again).ToLowerInvariant())))[..16]))
        {
            var dying = new Thread(() => abandoned.WaitOne());
            dying.Start();
            dying.Join();
            var (_, logsAgain) = Done(Make(again, UserA, 1));
            Assert(logsAgain.Contains("Mage is free again") && Phases(Load(again), "Mage") == "main:done farm6:done" && !logsAgain.Contains("not saved"),
                $"A restarted client goes on at once, also after an abandoned lock:\n{logsAgain}");
        }

        // 4. The file is overwritten in the middle of a phase by a client with an old copy (what version 3 did before this
        // change), or damaged: nothing finished is lost.
        const string anchor = "        StartRotation(name, phase.Type);";
        Assert(source.Contains(anchor), "The anchor line must exist in the script");
        string Variant(string name, string code)
        {
            File.WriteAllText(At(name), source.Replace(anchor, $"        if (name == \"Rogue\" && phase.Key == \"farm6\") {code}\n{anchor}"));
            return At(name);
        }
        var oldCopy = new JsonObject
        {
            ["entries"] = new JsonObject { ["Bard|10"] = new JsonObject { ["class"] = "Bard", ["rank"] = 10, ["status"] = "done", ["phases"] = new JsonObject { ["main"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 } } } },
            ["weaponsOutOfBank"] = new JsonObject { ["338"] = "Giant Lolly Pop" }
        };
        File.WriteAllText(At("old_copy.json"), oldCopy.ToString());
        var overwritten = At("overwritten.json");
        var (_, logsOver) = Done(Make(overwritten, UserA, 2), Variant("OverwriteProbe.cs", $"File.Copy(@\"{At("old_copy.json")}\", _progressPath, true);"));
        file = Load(overwritten);
        Assert(Phases(file, "Mage") == "main:done farm6:done" && Phases(file, "Rogue") == "main:done farm6:done" && Phases(file, "Bard") == "main:done" &&
               (string?)file["weaponsOutOfBank"]!["338"] == "Giant Lolly Pop" && ((JsonObject)file["accounts"]![codeA]!["phases"]!).Count == 4,
            $"Both clients' phases are in the file: {file}\n{logsOver}");
        var damaged = At("damaged.json");
        var (_, logsDamaged) = Done(Make(damaged, UserA, 2), Variant("DamageProbe.cs", "File.WriteAllText(_progressPath, \"{ \\\"entries\\\": {\");"));
        file = Load(damaged);
        Assert(logsDamaged.Contains("Progress file unreadable") && logsDamaged.Contains("going on with what this client knows.") && Directory.GetFiles(dir, "damaged.json.unreadable-*").Length == 1 &&
               Phases(file, "Mage") == "main:done farm6:done" && Phases(file, "Rogue") == "main:done farm6:done",
            $"A file damaged during the run is kept as a copy and written again from memory: {file}\n{logsDamaged}");
        // Damaged before the run: the last good file is used.
        Assert(File.Exists(damaged + ".bak"), "The last good file is kept");
        File.WriteAllText(damaged, "");
        var (_, logsBackup) = Done(Make(damaged, UserA, 2));
        Assert(logsBackup.Contains("using the backup of the last good one.") && Phases(Load(damaged), "Mage") == "main:done farm6:done" && !logsBackup.Contains("Mage (rank 10): 1 target,"),
            $"The backup is used:\n{logsBackup}");
        // A file that cannot be opened is never replaced.
        using (File.Open(damaged, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert(Done(Make(damaged, UserA, 1, 60, ("FarmPhase", false))).Logs.Contains("Progress not saved now ("), "A locked file is reported, and the run goes on");
        Assert(Phases(Load(damaged), "Rogue") == "main:done farm6:done", "The file nobody could open is still whole");

        // 5. Weapons out of the bank belong to an account. A stops with one out; B, sharing the file, leaves A's list alone.
        (string, object)[] weaponOptions = { ("FarmPhase", false), ("WeaponPass", true) };
        var outPath = At("weapons.json");
        Scenario WithWeapons(string user, double minutes, params int[] banked)
        {
            var s = Make(outPath, user, 1, minutes, weaponOptions);
            s.Bank = banked.Select(id => Weapon(id)).ToList();
            return s;
        }
        // Stop time: in the middle of the first weapon's phase, found with a full run on another file.
        var timing = WithWeapons(UserA, 60, 990604, 990606);
        timing.Options["ProgressPath"] = System.Text.Json.JsonSerializer.SerializeToElement(At("timing.json"));
        var full = Done(timing).Report;
        var firstEnd = DateTime.Parse((string)Load(At("timing.json"))["entries"]!["Mage|10|w990604"]!["endUtc"]!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
        var stopped = Sim(WithWeapons(UserA, (firstEnd - full.StartUtc).TotalMinutes - 0.5, 990604, 990606));
        file = Load(outPath);
        Assert(stopped.Outcome == SimulationOutcome.LimitReached && file["clients"] == null && OutOf(file, codeA) == "990604" && (string?)file["entries"]!["Mage|10|w990604"]!["status"] == "partial",
            $"A stop saves the phase, frees the claims and keeps the weapon listed for this account: {file}\n{CoreTests.LogText(stopped)}");
        var (_, logsB) = Done(WithWeapons(UserB, 60));
        file = Load(outPath);
        Assert(OutOf(file, codeA) == "990604" && !logsB.Contains("990604"), $"Another account does not touch the list: {file}\n{logsB}");
        // "Start over" of B: A's weapon list, the weapon ranges and what is not progress stay; the old file is kept.
        var startOver = WithWeapons(UserB, 60);
        startOver.Options["ResetProgress"] = System.Text.Json.JsonSerializer.SerializeToElement(true);
        var (_, logsReset) = Done(startOver);
        file = Load(outPath);
        Assert(logsReset.Contains("Start over: the old progress was kept as") && File.Exists(outPath + ".before-start-over") && logsReset.Contains("Mage (rank 10): 1 target, 60 s") &&
               OutOf(file, codeA) == "990604" && (int?)file["weaponRanges"]?["990604"] == 5 && file["entries"]!["Mage|10|w990604"] == null,
            $"Start over forgets the phases, not the weapons: {file}\n{logsReset}");
        var back = WithWeapons(UserA, 60);
        back.Inventory = stopped.EndScenario!.Inventory;
        back.Bank = stopped.EndScenario.Bank;
        Assert(back.Inventory.Any(i => i.Id == 990604), "After a stop the weapon is still in the inventory");
        var (backRun, logsBack) = Done(back);
        Assert(OutOf(Load(outPath), codeA) == "" && backRun.EndScenario!.Bank.Any(i => i.Name == "Zz Low Dagger") && backRun.EndScenario.Bank.Any(i => i.Name == "Zz High Staff"),
            $"The account itself banks its weapon after its restart: {Load(outPath)}\n{logsBack}");

        // 6. "Start over" while another client is sampling: nothing is forgotten, this client joins it.
        var busy = At("busy.json");
        File.WriteAllText(busy, new JsonObject
        {
            ["entries"] = new JsonObject { ["Mage|10"] = new JsonObject { ["class"] = "Mage", ["rank"] = 10, ["status"] = "done", ["phases"] = new JsonObject { ["main"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 }, ["farm6"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 } } } },
            ["clients"] = new JsonObject { [Ghost] = Client("someone", live, "Rogue|10", "Rogue|10/main") }
        }.ToString());
        var (_, logsBusy) = Done(Make(busy, UserA, 1, 60, ("ResetProgress", true)));
        Assert(logsBusy.Contains("Start over: not done, 1 other client(s) are sampling") && logsBusy.Contains("Mage (rank 10) already done, skipped.") &&
               Load(busy)["clients"]?[Ghost] != null && Phases(Load(busy), "Mage") == "main:done farm6:done",
            $"Start over never wipes the work of a running client:\n{logsBusy}");

        // 6b. One reset for the whole group: another client started over 2 minutes ago, so this one joins without resetting
        // (and says so); a reset marker younger than 15 minutes also stops a restart with the option still on from resetting again.
        var group = At("group.json");
        File.WriteAllText(group, new JsonObject
        {
            ["startedOverUtc"] = "2026-01-01T11:58:00Z", // 2 minutes before the scenario's virtual start (2026-01-01 12:00 UTC)
            ["entries"] = new JsonObject { ["Mage|10"] = new JsonObject { ["class"] = "Mage", ["rank"] = 10, ["status"] = "done", ["phases"] = new JsonObject { ["main"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 }, ["farm6"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 } } } },
            ["clients"] = new JsonObject { [Ghost] = Client("someone", live, "Rogue|10", "Rogue|10/main") }
        }.ToString());
        var (_, logsGroup) = Done(Make(group, UserA, 1, 60, ("ResetProgress", true)));
        Assert(logsGroup.Contains("Start over: already done a moment ago by another client; joining.") && !logsGroup.Contains("not done") && Phases(Load(group), "Mage") == "main:done farm6:done",
            $"A client that finds the group's reset joins it without resetting:\n{logsGroup}");
        File.WriteAllText(group, new JsonObject
        {
            ["startedOverUtc"] = "2026-01-01T11:58:00Z", // 2 minutes before the scenario's virtual start (2026-01-01 12:00 UTC)
            ["entries"] = new JsonObject { ["Mage|10"] = new JsonObject { ["class"] = "Mage", ["rank"] = 10, ["status"] = "done", ["phases"] = new JsonObject { ["main"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 }, ["farm6"] = new JsonObject { ["status"] = "done", ["seconds"] = 60 } } } }
        }.ToString());
        var (_, logsRestart) = Done(Make(group, UserA, 1, 60, ("ResetProgress", true)));
        Assert(logsRestart.Contains("Start over: already done less than 15 minutes ago; not repeated.") && Phases(Load(group), "Mage") == "main:done farm6:done",
            $"A restart with Start over still on does not reset again:\n{logsRestart}");

        // 7. Version 3 files of 2026-12-12 list weapons without an owner: banked once by an account that holds one, not when
        // worn, and the list is left as it is.
        var ownerless = At("ownerless.json");
        File.WriteAllText(ownerless, """
        {"entries":{"Acolyte|10":{"class":"Acolyte","rank":10,"status":"skipped","reason":"member-only class, not a member","scriptVersion":"3","startUtc":"2025-12-12T17:16:55Z","endUtc":"2025-12-12T17:16:55Z"}},
         "scriptVersion":"3","weaponRanges":{"990604":5},"weaponsOutOfBank":{"990601":"Zz Worn Sword","990603":"Zz Middle Mace","990606":"Zz High Staff"}}
        """);
        Scenario Holds(params int[] held)
        {
            var s = Make(ownerless, UserA, 1, 60, ("FarmPhase", false));
            s.Inventory.AddRange(held.Select(id => Weapon(id)));
            return s;
        }
        var (holder, logsHolder) = Done(Holds(990603));
        file = Load(ownerless);
        var checkedIds = (JsonObject)file["accounts"]![codeA]!["ownerlessWeaponsChecked"]!;
        Assert(logsHolder.Contains("Weapon \"Zz Middle Mace\" goes to the bank at the end") && holder.EndScenario!.Bank.Any(i => i.Name == "Zz Middle Mace") &&
               holder.EndScenario.Inventory.Any(i => i.Name == "Zz Worn Sword" && i.Equipped) && ((JsonObject)file["weaponsOutOfBank"]!).Count == 3 &&
               checkedIds.Select(p => p.Key).Order().SequenceEqual(new[] { "990603", "990606" }) && (string?)file["entries"]!["Acolyte|10"]!["status"] == "skipped",
            $"Only the weapon it holds and does not wear is banked; the list stays: {file}\n{logsHolder}");
        // The user took both out (or got one later): they stay where they are now.
        var (later, _) = Done(Holds(990603, 990606));
        Assert(later.EndScenario!.Inventory.Count(i => i.Name is "Zz Middle Mace" or "Zz High Staff") == 2, "A weapon is banked at most once for an entry without an owner");

        // 8. The read-merge-write itself: three processes change one file at the same time.
        var hammer = At("hammer.json");
        var writer = At("WriterProbe.cs");
        const string loop = "        FindOwnerlessWeapons();\n";
        var unix = source.Replace("\r\n", "\n");
        Assert(unix.Contains(loop), "The anchor line must exist in the script");
        File.WriteAllText(writer, unix.Replace(loop, $$"""
                for (var n = 0; n < {{ChildWrites}}; n++)
                {
                    var key = $"{Bot.Player.Username.Length}|{n}";
                    Update(() =>
                    {
                        Entries[key] = new JObject { ["weaponId"] = 1, ["status"] = "done" };
                        _progress["total"] = ((int?)_progress["total"] ?? 0) + 1;
                    });
                }
                return;

        """));
        var children = new[] { "Writer1", "Writer22", "Writer333" }.Select(user => StartChild(writer, hammer, user)).ToList();
        foreach (var child in children)
        {
            var output = child.StandardOutput.ReadToEndAsync();
            if (!child.WaitForExit(180_000))
            {
                child.Kill(entireProcessTree: true);
                throw new Exception("A writer process timed out.");
            }
            Assert(child.ExitCode == 0, $"A writer process failed: {output.Result}");
        }
        file = Load(hammer);
        Assert(((JsonObject)file["entries"]!).Count == 3 * ChildWrites && (int?)file["total"] == 3 * ChildWrites && file["clients"] == null,
            $"No write of any process is lost: {((JsonObject)file["entries"]!).Count} entries, {file["total"]} counted");

        // 9. No name in anything the script wrote.
        var key = Path.Combine(local, "SkuaSim", "class_sample.key");
        Assert(File.ReadAllBytes(key).Length == 32, "The account codes need a random key");
        var written = Directory.GetFiles(dir, "*.json*").Append(key).ToList();
        Assert(written.All(f => new[] { UserA, UserB, "Writer1", "Writer22", "Writer333" }.All(n => !File.ReadAllText(f).Contains(n, StringComparison.OrdinalIgnoreCase))),
            "No account or character name in the progress file, its copies or the key");
        string Plain(string name) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant())))[..12].ToLowerInvariant();
        Assert(codeA != Plain(UserA), "The code is not a plain hash of the name");

        Console.WriteLine($"   OK: classes split and helped with, expired/own/abandoned claims freed, other accounts' classes skipped or repeated, overwritten and damaged files recovered, " +
                          $"weapons and Start over per account, ownerless weapons banked once, 3 processes x {ChildWrites} writes merged, no names");
    }

    /// <summary>The phases of each entry; the entry's own fields name the last client that worked on it.</summary>
    private static JsonObject PhasesOnly(JsonObject entries) =>
        new(entries.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, p.Value!["phases"]?.DeepClone())));

    private static string OutOf(JsonObject file, string account) =>
        string.Join(",", (file["accounts"]?[account]?["weaponsOutOfBank"] as JsonObject)?.Select(p => p.Key) ?? []);

    private static Process StartChild(string script, string progress, string user)
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
        var psi = new ProcessStartInfo(host) { RedirectStandardOutput = true, UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(ClassSampleSharingTests).Assembly.Location);
        foreach (var arg in new[] { ChildArg, script, progress, user })
            psi.ArgumentList.Add(arg);
        return Process.Start(psi) ?? throw new InvalidOperationException("Failed to start a writer process.");
    }

    public static int RunChild(SkuaInstallation installation, string script, string progress, string user)
    {
        var scenario = CoreTests.ClassSampleScenario(progress, false, 60);
        scenario.Player.Username = user;
        var report = new SimulationRunner(installation).Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, GameDataPath = Path.Combine(Path.GetDirectoryName(progress)!, "gamedata.json") });
        Console.WriteLine($"{report.Outcome} {report.StopReason} {report.ExceptionText}\n{CoreTests.LogText(report)}");
        return report.Outcome == SimulationOutcome.Completed ? 0 : 1;
    }
}
