using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using SkuaSim.Core.Hosting;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;

/// <summary>
/// 119. The record of a run (Runtime/RunRecorder.cs). <c>SKUASIM_CORE_ONLY=record</c> runs it.
/// </summary>
internal static class RecordTests
{
    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    public const string ChildArg = "--record-fingerprint";

    public static void Run(SkuaInstallation installation, string tempDir)
    {
        Console.WriteLine("119. Testing the record of a run...");
        var dir = Path.Combine(tempDir, "record");
        Directory.CreateDirectory(dir);
        var runner = new SimulationRunner(installation);
        TestHuntAndCorpse(runner, dir);
        TestTimes(runner, dir);
        TestDeaths(runner, dir);
        TestFile(runner, dir);
    }

    // ---------------------------------------------------------------- fixture

    private static SimulationReport Go(SimulationRunner runner, string dir, string name, string body, Action<Scenario>? change = null, string? timeline = null, long? maxEvents = null)
    {
        var script = Path.Combine(dir, name + ".cs");
        File.WriteAllText(script, $$"""
            using System;
            using System.Linq;
            using System.Threading;
            using System.Threading.Tasks;
            using Skua.Core.Interfaces;

            public class {{name}}
            {
                public void ScriptMain(IScriptInterface bot)
                {
                    void Time(string what, Action call)
                    {
                        var start = DateTime.Now;
                        call();
                        bot.Log($"{what}={(long)(DateTime.Now - start).TotalMilliseconds}");
                    }
                    {{body}}
                }
            }
            """);
        var gameData = Path.Combine(dir, "gamedata_record.json");
        var quests = Path.Combine(dir, "QuestData_record.json");
        File.WriteAllText(gameData, """
            { "SchemaVersion": 12, "Items": { "992020": { "ID": 992020, "Name": "Rec Tonic", "Category": "Item", "FileLink": "tonic", "FileName": "ict", "Meta": "305",
              "Description": "Use to increase your endurance by 8% for 5 seconds.", "MaxStack": 99 } } }
            """);
        File.WriteAllText(quests, """
            [ { "ID": 992701, "Name": "Rec Errand", "Requirements": [ { "ItemID": 992010, "sName": "Rec Shard", "iStk": 100, "iQty": 3, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] },
              { "ID": 992702, "Name": "Rec Chore", "Requirements": [ { "ItemID": 992011, "sName": "Rec Never", "iQty": 1, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] } ]
            """);
        var scenario = new Scenario
        {
            Name = "Record",
            Player = new PlayerSetup { Username = "Zztester", Level = 100, Class = "Zz Record Class", ClassRank = 10, DamagePerSecond = 1000, Invulnerable = true, Gold = 1000, IsMember = false },
            Location = new LocationSetup { Map = "reca", Cell = "Enter", Pad = "Spawn" },
            House = [new() { Name = "Rec Shard", Id = 992010, MaxStack = 1000, Category = "Item" }], // gives the drop of the same name its ID
            Maps = new(StringComparer.OrdinalIgnoreCase)
            {
                ["reca"] = new MapSetup { Cells = ["Enter", "r2"] },
                ["recb"] = new MapSetup
                {
                    Cells = ["Enter", "r2"],
                    Monsters = [new() { Name = "Rec Slime", Cell = "Enter", MaxHP = 1, Level = 1, Drops = new() { ["Rec Shard"] = 1.0 } }, new() { Name = "Rec Ogre", Cell = "r2", MaxHP = 50_000_000, Level = 100 }]
                },
                ["recvip"] = new MapSetup { Cells = ["Enter"] }
            },
            World = new WorldSetup { MemberOnlyMaps = ["recvip"], SynthesizeDrops = false, MonsterRespawnSeconds = 5 },
            Limits = new LimitsSetup { MaxVirtualMinutes = 30, MaxRealSeconds = 60, MaxNoProgressMinutes = 5 }
        };
        change?.Invoke(scenario);
        return runner.Run(new SimulationRunOptions { ScriptPath = script, Scenario = scenario, SeedOverride = 7, GameDataPath = gameData, QuestDataPath = quests, TimelineOutputPath = timeline, TimelineMaxEvents = maxEvents ?? RunRecorder.DefaultMaxEvents });
    }

    private static string Log(SimulationReport report) => $"{report.Outcome} {report.ExceptionText ?? report.StopReason}\n" + string.Join("\n", report.ScriptLogs.Select(l => l.Text));

    // ---------------------------------------------------------------- Hunt.Monster and Combat.Attack as in Skua

    private static void TestHuntAndCorpse(SimulationRunner runner, string dir)
    {
        // Respawn 5 s after the death. ScriptHunt._Hunt searches until the slime lives again; the attack kills it at once, ActionDelay 800, then
        // Kill.Monster attacks the corpse and waits 800 more.
        var hunt = Go(runner, dir, "RecordHunt", """
            bot.Map.Join("recb");
            bot.Log("living=" + bot.Combat.Attack("Rec Slime"));
            while (bot.Player.HasTarget) bot.Sleep(10);
            bot.Log($"corpse={bot.Combat.Attack("Rec Slime")}/{bot.Combat.Attack(bot.Monsters.CurrentMonsters[0].MapID)}/{bot.Player.HasTarget}");
            bot.Log($"nobody={bot.Combat.Attack("Rec Ogre")}/{bot.Combat.Attack(987654)}");
            var died = DateTime.Now;
            bot.Hunt.Monster("Rec Slime");
            bot.Log("hunt=" + (long)(DateTime.Now - died).TotalMilliseconds);
            Time("either", () => bot.Hunt.Monster("Rec Nobody|Rec Slime"));
            using var stop = new CancellationTokenSource();
            _ = Task.Run(() => { Thread.Sleep(1000); stop.Cancel(); });
            Time("cancelled", () => bot.Hunt.Monster("Rec Nobody", stop.Token));
            """);
        var log = Log(hunt);
        Assert(hunt.Outcome == SimulationOutcome.Completed && log.Contains("living=True") && log.Contains("corpse=True/True/False") && log.Contains("nobody=False/False"),
            "Combat.Attack is true for a corpse, false for a monster that is not in the cell:\n" + log);
        long Ms(string what) => long.Parse(System.Text.RegularExpressions.Regex.Match(log, what + @"=(\d+)").Groups[1].Value);
        Assert(Ms("hunt") is > 5400 and <= 6620, "A hunt waits for the respawn (5 s, less the time since the death), then 1.6 s:\n" + log);
        Assert(Ms("either") is > 4000 and <= 5000, "'A|B' hunts either name:\n" + log);
        Assert(Ms("cancelled") is >= 1000 and <= 1020, "A cancelled hunt ends at its next look:\n" + log);

        foreach (var (name, call) in new[] { ("RecordHangName", "bot.Hunt.Monster(\"Rec Nobody\")"), ("RecordHangId", "bot.Hunt.Monster(987654)") })
        {
            var hang = Go(runner, dir, name, $"bot.Map.Join(\"recb\"); {call}; bot.Log(\"returned\");");
            Assert(hang.Outcome == SimulationOutcome.Stalled && !Log(hang).Contains("returned") && hang.Warnings.Count(w => w.Text.Contains("searching until one lives")) == 1,
                $"{call} without such a monster hangs in Skua, so the watchdog must stop it:\n{Log(hang)}");
        }
        Console.WriteLine($"   OK: hunt until the respawn {Ms("hunt")} ms, no such monster = stalled, attack on a corpse is true");
    }

    // ---------------------------------------------------------------- the time accounting

    private const string EveryUse = """
        bot.Sleep(1000);
        bot.Map.Join("recb");
        bot.Kill.Monster("Rec Slime");
        bot.Kill.Monster("Rec Slime");
        bot.Sleep(10000);
        bot.Map.Jump("r2", "Left");
        bot.Combat.Attack("Rec Ogre");
        bot.Sleep(2000);
        bot.Combat.Exit();
        var task = Task.Run(() => { Thread.Sleep(300); bot.Log("flow"); });
        Task.WaitAll(task);
        for (var i = 0; i < 1500; i++) _ = bot.Player.Cell;
        """;

    private static void CheckSums(SimulationReport report)
    {
        var time = report.Time;
        Assert(time.TotalMs == (long)report.VirtualDuration.TotalMilliseconds && time.Uses.Values.Sum() == time.TotalMs, $"The uses must add up to the run: {time.Uses.Values.Sum()} of {report.VirtualDuration.TotalMilliseconds} ms");
        foreach (var rows in new[] { time.Maps, time.Monsters, time.Items, time.Quests })
            Assert(rows.Sum(r => r.Ms) == time.TotalMs && rows.All(r => r.ByUse.Values.Sum() == r.Ms), "Every table holds the whole run once");
        Assert(time.SkuaWaits.Sum(w => w.Ms) == time.Uses.GetValueOrDefault(TimeUse.SkuaWait), "Skua's waits by call must add up");
    }

    private static void TestTimes(SimulationRunner runner, string dir)
    {
        var report = Go(runner, dir, "RecordTimes", EveryUse);
        Assert(report.Outcome == SimulationOutcome.Completed, Log(report));
        CheckSums(report);
        string All(SimulationReport r) => string.Join(", ", r.Time.Uses.OrderBy(u => u.Key).Select(u => $"{u.Key} {u.Value}"));
        // The slime dies at once: two kills of 800 ms and 3,400 ms of the script's sleep until it lives again after 5 s; the other 6,600 ms are the
        // script's. Jump 800 and Exit 1,900 are Skua's. The flow takes 6 looks of 50 ms, the polling 6 pushes of 250 ms (one per 500 reads).
        Assert(All(report) == "ChangingMap 3000, Fighting 2000, Respawn 5000, SkuaWait 2700, ScriptSleep 7600, Other 1800", "Where the time went: " + All(report));
        Assert(string.Join(", ", report.Time.SkuaWaits.Select(w => $"{w.Name} {w.Ms}")) == "Bot.Combat.Exit 1900, Bot.Map.Jump 800", "Skua's waits carry the name of the call");
        Assert(report.Time.Monsters.Single(m => m.Name == "Rec Slime").Ms == 5000 && report.Time.Monsters.Single(m => m.Name == "Rec Ogre").Ms == 2000, "Time by monster");

        // Two quests are active; only one needs the shard, so its hunt is that quest's time. Without a wanted item both share one line.
        var quests = Go(runner, dir, "RecordQuests", """
            bot.Quests.EnsureLoad(992701);
            bot.Quests.EnsureLoad(992702);
            bot.Quests.EnsureAccept(992701);
            bot.Quests.EnsureAccept(992702);
            bot.Sleep(1000);
            bot.Map.Join("recb");
            bot.Hunt.ForItem("Rec Slime", "Rec Shard", 3, false);
            bot.Sleep(1000);
            bot.Quests.EnsureComplete(992701);
            bot.Sleep(500);
            """);
        CheckSums(quests);
        long Quest(string name) => quests.Time.Quests.SingleOrDefault(q => q.Name == name)?.Ms ?? 0;
        var item = quests.Time.Items.Single(i => i.Name == "Rec Shard");
        Assert(quests.QuestsCompleted == 1 && item.Ms > 9000 && item.ByUse[TimeUse.Respawn] > 5000 && Quest("992701 Rec Errand") >= item.Ms && Quest("992701 Rec Errand + 992702 Rec Chore") >= 2000 && Quest("992702 Rec Chore") >= 500,
            "Time by item and quest:\n" + string.Join("\n", quests.Time.Items.Concat(quests.Time.Quests).Select(r => $"{r.Name} {r.Ms}")));
        // Looked for once and then never again: not what the script farms.
        var once = Go(runner, dir, "RecordOnce", """
            bot.Drops.Add("Rec Shard");
            bot.Inventory.Contains("Rec Shard", 99);
            bot.Map.Join("recb");
            for (var i = 0; i < 8; i++) bot.Hunt.Monster("Rec Slime");
            """);
        CheckSums(once);
        Assert(once.Time.Items.Single(i => i.Name == "Rec Shard").Ms < once.Time.TotalMs / 2, "An item the script no longer asks for: " + string.Join(", ", once.Time.Items.Select(i => $"{i.Name} {i.Ms}")) + $" of {once.Time.TotalMs}, {once.Kills} kills");
        Assert(report.ToMarkdown().Contains("## Where the time went"), "The report shows it");
        Console.WriteLine($"   OK: {report.Time.TotalMs} ms = {All(report)}");
    }

    // ---------------------------------------------------------------- what led to it

    private static void TestDeaths(SimulationRunner runner, string dir)
    {
        const string body = """
            bot.Map.Join("recb");
            while (bot.Stats.Deaths < 3 && !bot.ShouldExit)
            {
                if (bot.Player.Alive) { if (bot.Player.Cell != "r2") bot.Map.Jump("r2", "Left"); bot.Combat.Attack("Rec Ogre"); }
                bot.Sleep(500);
            }
            throw new InvalidOperationException("nothing in C:\\Users\\Some One\\My Bots\\Zztester.txt for Zztester");
            """;
        var report = Go(runner, dir, "RecordDeaths", body, s => { s.Player.Invulnerable = false; s.Player.MaxHealth = 1200; });
        Assert(report.Outcome == SimulationOutcome.ScriptException && report.Deaths == 3, Log(report));
        CheckSums(report);
        Assert(report.Time.Uses[TimeUse.Dead] > 5000, "Dead time is booked");
        var death = report.LedToIt.Single(i => i.Kind == "death");
        Assert(death.Count == 3 && death.LastMs > death.FirstMs && death.Cause == "killed by Rec Ogre in recb, cell r2", $"Three deaths with one cause are one entry: {death.Count} x {death.Cause}");
        Assert(death.Before.Count is > 3 and <= RunRecorder.RingEvents + 1 && death.Before.Any(l => l.Contains("Rec Ogre hits player for")) && death.Before.Any(l => l.Contains("0 HP left")), "The hits before the death:\n" + string.Join("\n", death.Before));
        var end = report.LedToIt.Single(i => i.Kind == nameof(SimulationOutcome.ScriptException));
        Assert(end.Before.Count > 0 && end.Cause == "InvalidOperationException: nothing in <path> for <player>", "The exception, without path and name: " + end.Cause);
        var text = report.ToMarkdown();
        Assert(text.Contains("## What led to it") && text.Contains("**Death** x3"), "The report shows them");
        Console.WriteLine($"   OK: 3 deaths in one entry of {death.Before.Count} lines; the exception has {end.Before.Count}");
    }

    // ---------------------------------------------------------------- the file

    private static SimulationReport GoFile(SimulationRunner runner, string dir, string? file, long? maxEvents = null) =>
        Go(runner, dir, "RecordFile", EveryUse + """
            bot.Map.Join("recvip");
            bot.Map.Join("zztester-7");
            bot.Drops.Add("Rec Shard");
            bot.Drops.Start();
            bot.Inventory.EquipUsableItem(bot.Inventory.GetItem("Rec Tonic"));
            bot.Sleep(400);
            bot.Skills.UseSkill(5);
            bot.Quests.EnsureAccept(992701);
            bot.Map.Join("recb");
            bot.Hunt.ForItem("Rec Slime", "Rec Shard", 3, false);
            bot.Quests.EnsureComplete(992701);
            bot.Shops.BuyItem("Zztester's Sword");
            bot.Map.Jump("r2", "Left");
            while (bot.Stats.Deaths < 1) { bot.Combat.Attack("Rec Ogre"); bot.Sleep(500); }
            bot.Sleep(20000);
            throw new Exception(@"C:\Users\Some One\x.txt Zztester");
            """, s => { s.Player.Invulnerable = false; s.Player.MaxHealth = 5000; s.Name = "Record of Zztester"; s.Inventory.Add(new() { Name = "Rec Tonic", Id = 992020, Category = "Item", Quantity = 2 }); }, file, maxEvents);

    private static void TestFile(SimulationRunner runner, string dir)
    {
        var path = Path.Combine(dir, "timeline.jsonl");
        SimulationReport without = GoFile(runner, dir, null), with = GoFile(runner, dir, path);
        static string Result(SimulationReport r)
        {
            var json = JsonNode.Parse(r.ToJson())!.AsObject();
            foreach (var own in new[] { "RealDuration", "CompileDuration", "TimelineFilePath", "TimelineEvents", "TimelineCut" })
                json.Remove(own);
            foreach (var list in new[] { "RecentTimeline", "ScriptLogs", "Warnings" })
                foreach (var entry in json[list]!.AsArray())
                    entry!.AsObject().Remove("thread"); // the OS hands the thread IDs out
            return json.ToJsonString();
        }
        Assert(Result(without) == Result(with), "The file must not change the result");
        Assert(with.TimelineCut == null && with.Deaths == 1 && with.QuestsCompleted == 1, Log(with));

        var text = File.ReadAllText(path);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
        string Kind(JsonObject line) => line["kind"]!.GetValue<string>();
        long T(JsonObject line) => line["t"]!.GetValue<long>();
        Assert(Kind(lines[0]) == "header" && lines[0]["format"]!.GetValue<int>() == 1 && lines[0]["script"]!.GetValue<string>() == "RecordFile.cs" && lines[0]["seed"]!.GetValue<int>() == 7 && lines[0]["data"] != null,
            "The header: " + lines[0].ToJsonString());
        var events = lines.Skip(1).SkipLast(1).ToList();
        Assert(events.Count == with.TimelineEvents && events.All(e => e["actor"]!.GetValue<int>() == 1), "Every event has its actor");
        Assert(events.Zip(events.Skip(1)).All(p => T(p.First) <= T(p.Second)), "The events are in the order of time");
        var kinds = events.Select(Kind).ToHashSet();
        foreach (var kind in new[] { "skill", "hit", "monsterDeath", "respawn", "playerDeath", "playerRespawn", "drop", "item", "questAccept", "questComplete", "questTurnIn", "map", "mapLoaded", "cell", "joinRefused", "auraOn", "auraOff", "waitBegin", "waitEnd", "failure", "end" })
            Assert(kinds.Contains(kind), $"No '{kind}' event in: {string.Join(' ', kinds)}");
        var aura = events.First(e => Kind(e) == "auraOn");
        Assert(T(events.First(e => Kind(e) == "auraOff")) == T(aura) + 5000, "An aura ends at its own time");
        var quiet = with.Time.TotalMs - with.Time.Uses[TimeUse.Fighting] - with.Time.Uses[TimeUse.Dead];
        Assert(events.Where(e => Kind(e) == "waitEnd").Sum(e => e["amount"]!.GetValue<long>()) == quiet && events.Count(e => Kind(e) == "waitBegin") == events.Count(e => Kind(e) == "waitEnd"), "The waits add up to the time without a fight");
        Assert(Kind(lines[^1]) == "time" && lines[^1]["uses"]!.AsObject().Sum(u => u.Value!.GetValue<long>()) == with.Time.TotalMs, "The last line holds the time tables");
        foreach (var secret in new[] { "Zztester", "Some One", "C:\\", dir.Replace("\\", "\\\\"), Environment.UserName + "\\\\", "AppData" })
            Assert(!text.Contains(secret, StringComparison.OrdinalIgnoreCase), $"'{secret}' is in the timeline: " + text.Split('\n').FirstOrDefault(l => l.Contains(secret, StringComparison.OrdinalIgnoreCase)));

        var cutPath = Path.Combine(dir, "cut.jsonl");
        var cut = GoFile(runner, dir, cutPath, maxEvents: 5);
        var cutLines = File.ReadAllLines(cutPath);
        Assert(cut.TimelineEvents == 5 && cutLines.Length == 8 && cutLines[6].Contains("\"kind\":\"cut\"") && cutLines[7].Contains("\"kind\":\"time\"") && cut.ToMarkdown().Contains("**cut:"), "A cut file says so, and so does the report:\n" + string.Join("\n", cutLines));

        var (first, second) = (RunChildProcess(Path.Combine(dir, "p1")), RunChildProcess(Path.Combine(dir, "p2")));
        Assert(first == second && first == Fingerprint(path), $"The file must be the same in every process: {first}, {second}, {Fingerprint(path)}");
        Console.WriteLine($"   OK: {events.Count} events of {kinds.Count} kinds, same result without the file, same bytes in 3 processes ({first}), no name or path");
    }

    private static string Fingerprint(string file) => $"FINGERPRINT {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))[..16]}";

    public static int RunChild(SkuaInstallation installation, string work)
    {
        Directory.CreateDirectory(work);
        var file = Path.Combine(work, "timeline.jsonl");
        GoFile(new SimulationRunner(installation), work, file);
        Console.WriteLine(Fingerprint(file));
        return 0;
    }

    private static string RunChildProcess(string work)
    {
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot locate the test executable.");
        var psi = new ProcessStartInfo(processPath) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        if (string.Equals(Path.GetFileNameWithoutExtension(processPath), "dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(RecordTests).Assembly.Location);
        psi.ArgumentList.Add(ChildArg);
        psi.ArgumentList.Add(work);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start the child process.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new Exception("Record child process timed out.");
        }
        var line = stdout.Result.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("FINGERPRINT ", StringComparison.Ordinal));
        Assert(process.ExitCode == 0 && line != null, $"Record child failed (exit {process.ExitCode}): {stdout.Result}\n{stderr.Result}");
        return line!;
    }
}
