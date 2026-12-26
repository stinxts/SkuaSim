using System.Text;
using System.Text.Json.Nodes;
using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using static ArmyTests;

/// <summary>126. Accounts that look for each other, wait for each other and draw monsters: goto, group, "aggroMon", sync files, mutexes, Butler.</summary>
internal static class MeetingTests
{
    public static void Run(SimulationRunner runner, string dir)
    {
        Console.WriteLine("126. Testing accounts that meet and wait for each other...");
        TestGoto(runner, dir);
        TestParty(runner, dir);
        TestAggro(runner, dir);
        TestFileTimes(runner, dir);
        TestMutex(runner, dir);
        TestParallel(runner, dir);
        TestArmyLibraries(runner, dir);
        Assert(SameEverywhere(runner, dir).SequenceEqual(SameEverywhere(runner, dir)), "The same meeting twice"); // in other processes: test 124
    }

    private static List<AccountSetup> Accounts(int all) => Named([.. new[] { "Bbtwo", "Cc3", "Ddfour", "Eefive", "Ffsix" }.Take(all - 1)]);

    private static void Maps(Scenario s)
    {
        s.Player.MaxHealth = 1_000_000;
        s.Maps["hall"] = new MapSetup { Cells = ["Enter", "r2", "r3"] };
        s.Maps["vault"] = new MapSetup { Cells = ["Enter"] };
        s.Maps["bludrutbrawl"] = new MapSetup { Cells = ["Enter"] };
        s.Maps["pit"] = new MapSetup
        {
            Cells = ["Enter", "r2"],
            Monsters = [new() { Name = "Pit Rat", Cell = "Enter", MaxHP = 1_000_000_000, Level = 20 }, new() { Name = "Pit Slime", Cell = "r2", MaxHP = 2500, Level = 20, Drops = new() { ["Army Shard"] = 1 } }]
        };
        s.World.LockedZoneMaps.Add("vault");
        s.Limits.MaxNoProgressMinutes = 0;
    }

    private const string Members = """
        private static void At(double second) => Thread.Sleep((int)Math.Max(0, (Start.AddSeconds(second) - DateTime.Now).TotalMilliseconds));
        private static string Where => $"{Bot.Map.Name}-{Bot.Map.RoomNumber} {Bot.Player.Cell}/{Bot.Player.Pad}";
        private static int Me => Array.IndexOf(new[] { "Aaone", "Bbtwo", "Cc3", "Ddfour", "Eefive", "Ffsix" }, Bot.Player.Username) + 1;
        """;

    private static SimulationReport Go(SimulationRunner runner, string dir, string name, string body, int accounts, Action<Scenario>? change = null, string? timeline = null, string? data = null)
    {
        var setup = Setup(dir, name, body, accounts == 1 ? null : Accounts(accounts), s => { Maps(s); change?.Invoke(s); }, timeline, Members);
        var r = runner.Run(new SimulationRunOptions { ScriptPath = setup.ScriptPath, Scenario = setup.Scenario, SeedOverride = 7, GameDataPath = data ?? setup.GameDataPath, QuestDataPath = setup.QuestDataPath, TimelineOutputPath = timeline });
        Assert((r.Accounts == null ? [r] : All(r)).All(a => a.Outcome == SimulationOutcome.Completed && a.CutByRealTime == null), Logs(r));
        return r;
    }

    private static string Each(SimulationReport r, string what) => string.Join('|', All(r).Select(a => Said(a, what)));

    // ---------------------------------------------------------------- goto

    private static void TestGoto(SimulationRunner runner, string dir)
    {
        var data = Path.Combine(dir, "gamedata_goto.json");
        File.WriteAllText(data, """{ "SchemaVersion": 12, "RoomCaps": { "hall": { "Cap": 2 } } }""");
        var r = Go(runner, dir, "MeetGoto", """
            string said = "";
            bot.Events.ExtensionPacketReceived += packet => { if ((string)packet["params"].type == "str" && (string)packet["params"].dataObj[0] == "warning") said = (string)packet["params"].dataObj[2]; };
            string Try(string name) { said = ""; bot.Player.Goto(name); Thread.Sleep(5000); return $"{Where} [{said}]"; }
            if (Me == 1) { bot.Map.Join("hall-7", "r2", "Left"); At(30); bot.Map.Jump("r3", "Right"); At(60); bot.Map.Join("vault-3"); At(80); bot.Map.Join("bludrutbrawl-4"); At(100); return; }
            At(20);
            if (Me == 3) { At(22); bot.Log($"full={Try("aaone")}"); return; }
            bot.Log($"other={Try("AAONE")}");
            At(35);
            bot.Log($"same={Try("Aaone")}");
            bot.Log($"nobody={Try("Nobody Here")}");
            At(65);
            bot.Log($"locked={Try("Aaone")}");
            At(85);
            bot.Log($"pvp={Try("Aaone")}");
            """, 3, data: data);
        var two = All(r)[1];
        Assert(Said(two, "other") == "hall-7 r2/Left []" && Said(two, "same") == "hall-7 r3/Right []", "Goto brings into the room and the cell of the other:\n" + Logs(r));
        Assert(Said(two, "nobody") == "hall-7 r3/Right [Player 'nobody here' could not be found.]" && Said(two, "locked") == "hall-7 r3/Right [Cannot goto to player in a Locked zone.]" &&
               Said(two, "pvp") == "hall-7 r3/Right [Cannot goto player in a PvP zone.]", "Refusals with the server's words:\n" + Logs(r));
        Assert(Said(All(r)[2], "full").EndsWith("[Room join failed, destination room is full.]") && Said(All(r)[2], "full").StartsWith("armya-"), Logs(r));
        Assert(r.RoomAssumptions!.Count(a => a.Contains("goto")) == 1, string.Join("\n", r.RoomAssumptions!));

        r = Go(runner, dir, "MeetGotoFight", """
            if (Me == 1) { bot.Map.Join("hall-7", "r2", "Left"); At(30); return; }
            bot.Map.Join("pit-1");
            At(10);
            bot.Combat.Attack("Pit Rat");
            Thread.Sleep(1000);
            bot.Player.Goto("Aaone");
            Thread.Sleep(5000);
            bot.Log($"client={Where} {bot.Player.InCombat}");
            bot.Send.Packet("%xt%zm%cmd%1%goto%aaone%");
            Thread.Sleep(5000);
            bot.Log($"packet={Where}");
            """, 2);
        Assert(Said(All(r)[1], "client") == "pit-1 Enter/Spawn True" && Said(All(r)[1], "packet") == "hall-7 r2/Left", "In a fight only the packet works:\n" + Logs(r));

        var one = Go(runner, dir, "MeetGotoAlone", """
            bot.Events.ExtensionPacketReceived += packet => bot.Log("said=" + (string)packet["params"].dataObj[2]);
            bot.Player.Goto("Bbtwo");
            Thread.Sleep(3000);
            """, 1);
        Assert(Said(one, "said") == "Player 'bbtwo' could not be found.", Logs(one));
        Console.WriteLine("   OK: goto to another room and another cell; unknown player, locked zone, PvP and full room refuse with the server's text");
    }

    // ---------------------------------------------------------------- group

    private static void TestParty(SimulationRunner runner, string dir)
    {
        var r = Go(runner, dir, "MeetParty", """
            string got = "", all = "";
            bot.Events.ExtensionPacketReceived += packet =>
            {
                dynamic p = packet["params"];
                if (p.type != "json") return;
                var d = p.dataObj;
                string cmd = d.cmd;
                if (cmd is not ("pi" or "pa" or "pr" or "pp" or "ps" or "pd" or "pc")) return;
                got += $"{cmd}:{d.owner}{(d.ul != null ? "+" + string.Join('+', ((Newtonsoft.Json.Linq.JArray)d.ul).Select(u => (string)u)) : "")}{(d.unm != null ? "/" + d.unm : "")}{(d.typ != null ? "/" + d.typ : "")}{(d.strF != null ? "@" + d.strF : "")} ";
                if (cmd == "pi") bot.Send.Packet($"%xt%zm%gp%1%{(Me == 6 ? "pd" : "pa")}%{(int)d.pid}%");
                if (cmd == "ps") bot.Send.Packet("%xt%zm%gp%1%psa%");
            };
            void Send(string what) => bot.Send.Packet($"%xt%zm%gp%1%{what}%");
            string Group() => $"{bot.Flash.GetGameObject<string>("world.partyOwner")}:{string.Join(',', bot.Flash.GetGameObject<string[]>("world.partyMembers") ?? new string[0])}:{bot.Flash.GetGameObject<int>("world.partyID") > 0}";
            void Note(string name) { bot.Log($"{name}={Group()} {got.Trim()}"); got = ""; }
            void Step(int second, int who, string what, string name) { At(second); if (Me == who) Send(what); At(second + 3); Note(name); }
            bot.Log("start=" + Group());
            Step(10, 1, "pi%Bbtwo", "invited");
            Step(20, 2, "pi%Cc3", "third");
            Step(30, 1, "pi%Ffsix", "declined");
            Step(40, 2, "ps%Aaone", "summon");
            Step(50, 2, "pp%Cc3", "notowner");
            Step(60, 1, "pp%Cc3", "promoted");
            Step(70, 3, "pk%Bbtwo", "kicked");
            Step(80, 3, "pl", "left");
            """, 6);
        Assert(Each(r, "start") == string.Join('|', Enumerable.Repeat("::False", 6)), Each(r, "start"));
        const string none = "|::False |::False |::False ";
        Assert(Each(r, "invited") == "Aaone:bbtwo:True pa:Aaone+Bbtwo|Aaone:aaone:True pi:Aaone pa:Aaone+Aaone|::False " + none, Each(r, "invited"));
        Assert(Each(r, "third") == "Aaone:bbtwo,cc3:True pa:Aaone+Cc3|Aaone:aaone,cc3:True pa:Aaone+Cc3|Aaone:aaone,bbtwo:True pi:Aaone pa:Aaone+Aaone+Bbtwo" + none, Each(r, "third"));
        Assert(Said(All(r)[0], "declined") == "Aaone:bbtwo,cc3:True pd:/Ffsix" && Said(All(r)[5], "declined") == "::False pi:Aaone", Each(r, "declined"));
        Assert(Said(All(r)[0], "summon").EndsWith("ps:/Bbtwo@Enter") && Said(All(r)[1], "notowner") == "Aaone:aaone,cc3:True ", Each(r, "summon") + Each(r, "notowner"));
        Assert(All(r).Take(3).All(a => Said(a, "promoted").StartsWith("Cc3:") && Said(a, "promoted").EndsWith("pp:Cc3")), Each(r, "promoted"));
        Assert(Each(r, "kicked") == "Cc3:cc3:True pr:Cc3/Bbtwo/k|::False pr:Cc3/Bbtwo/k|Cc3:aaone:True pr:Cc3/Bbtwo/k" + none, Each(r, "kicked"));
        Assert(Each(r, "left") == "::False pr:Aaone/Cc3/l pc:|::False |::False pr:Aaone/Cc3/l" + none, Each(r, "left"));
        Assert(r.RoomAssumptions!.Count(a => a.Contains("Group packets")) == 1, "Said to be assumed once");

        r = Go(runner, dir, "MeetPartyFull", """
            bot.Events.ExtensionPacketReceived += packet => { dynamic d = packet["params"].dataObj; if (packet["params"].type == "json" && d.cmd == "pi") bot.Send.Packet($"%xt%zm%gp%1%pa%{(int)d.pid}%"); };
            At(5);
            if (Me == 1) foreach (var n in new[] { "Bbtwo", "Cc3", "Ddfour", "Eefive", "Ffsix" }) { bot.Send.Packet($"%xt%zm%gp%1%pi%{n}%"); Thread.Sleep(2000); }
            At(30);
            bot.Log($"size={(bot.Flash.GetGameObject<string[]>("world.partyMembers") ?? new string[0]).Length}");
            """, 6);
        Assert(Each(r, "size") == "4|4|4|4|4|0", "A group holds five: " + Each(r, "size"));
        Console.WriteLine("   OK: invite, accept, decline, summon, promote, kick, leave and the limit of five, with the client's packets and fields");
    }

    // ---------------------------------------------------------------- aggro by packet

    private static void TestAggro(SimulationRunner runner, string dir)
    {
        const string body = """
            int kills = 0;
            bot.Events.MonsterKilled += _ => kills++;
            bot.Drops.Add("Army Shard");
            bot.Drops.Start();
            bot.Map.Join("pit-1");
            At(10);
            if (Me == 2) { bot.Map.Jump("r2", "Left"); At(20); while (kills < 5) bot.Kill.Monster("Pit Slime"); }
            else if (Me == 1)
            {
                var ids = string.Join('%', bot.Monsters.MapMonsters.Select(m => m.MapID));
                Task.Run(async () => { while (DateTime.Now < Start.AddSeconds(100)) { bot.Send.Packet($"%xt%zm%aggroMon%{bot.Map.RoomID}%{ids}%"); await Task.Delay(500); } });
                Thread.Sleep(3000);
                bot.Log($"drawn={bot.Player.InCombat} {bot.Player.Cell} {bot.Player.HasTarget}");
            }
            At(100);
            bot.Log($"kills={kills} {bot.Inventory.GetQuantity("Army Shard") > 0}");
            """;
        var file = Path.Combine(dir, "aggro.jsonl");
        var r = Go(runner, dir, "MeetAggro", body, 3, timeline: file);
        Assert(Said(All(r)[0], "drawn") == "True Enter False", Logs(r));
        Assert(Each(r, "kills") == "5 True|5 True|0 False" && r.XpGained > 0, "Who drew it from another cell gets the kill, who only stands there does not:\n" + Logs(r));
        var hits = File.ReadAllLines(file).Skip(1).Select(l => JsonNode.Parse(l)!).Where(e => (string?)e["target"] == "player" && (string?)e["kind"] is "hit" or "miss").ToList();
        var first = hits.Where(e => (int)e["actor"]! == 1).Select(e => (string)e["source"]!).Distinct().Order().ToList();
        Assert(first.SequenceEqual(["Pit Rat", "Pit Slime"]) && hits.All(e => (int)e["actor"]! != 3), "Both attack him in his cell, nobody attacks the third: " + string.Join(',', first));
        Assert(r.RoomAssumptions!.Count(a => a.Contains("aggroMon")) == 1, string.Join("\n", r.RoomAssumptions!));

        var one = Go(runner, dir, "MeetAggroAlone", body, 1);
        Assert(Said(one, "drawn") == "True Enter False" && one.SynthesizedData.Any(s => s.Description.Contains("aggroMon")), "With one account it is among the synthesized data:\n" + Logs(one));
        one = Go(runner, dir, "MeetAggroOwnCell", """
            bot.Map.Join("pit-1");
            bot.Send.Packet($"%xt%zm%aggroMon%1%{bot.Monsters.CurrentMonsters.Single().MapID}%");
            Thread.Sleep(3000);
            bot.Log($"drawn={bot.Player.InCombat}");
            """, 1);
        Assert(Said(one, "drawn") == "True" && !one.SynthesizedData.Any(s => s.Description.Contains("aggroMon")), "The own cell is no guess");
        Console.WriteLine("   OK: \"aggroMon\" draws monsters of other cells: they attack the sender, who gets their kills; said to be assumed");
    }

    // ---------------------------------------------------------------- file times

    private static void TestFileTimes(SimulationRunner runner, string dir)
    {
        var skua = Path.Combine(dir, "times");
        Directory.CreateDirectory(skua);
        foreach (var (name, date) in new[] { ("old", new DateTime(2025, 12, 31, 12, 0, 0, DateTimeKind.Utc)), ("future", new DateTime(2026, 11, 5, 0, 0, 0, DateTimeKind.Utc)) })
        {
            File.WriteAllText(Path.Combine(skua, name + ".txt"), name);
            File.SetLastWriteTimeUtc(Path.Combine(skua, name + ".txt"), date);
        }
        const string body = """
            string P(string name) => Path.Combine(@"SKUA", name);
            string Age(string name) => $"{(DateTime.UtcNow - File.GetLastWriteTimeUtc(P(name))).TotalSeconds:0}/{(DateTime.Now - new FileInfo(P(name)).LastWriteTime).TotalSeconds:0}";
            bot.Log($"before={Age("old.txt")} {Age("future.txt")}");
            File.WriteAllText(P("a.txt"), "1");
            using (var w = new StreamWriter(P("b.txt"))) w.Write("1");
            At(600);
            bot.Log($"written={Age("a.txt")} {Age("b.txt")} {Age("future.txt")}");
            using (var fs = new FileStream(P("a.txt"), FileMode.OpenOrCreate, FileAccess.Read, FileShare.ReadWrite)) using (var sr = new StreamReader(fs)) sr.ReadToEnd();
            File.SetAttributes(P("a.txt"), FileAttributes.Normal);
            using (var fs = new FileStream(P("b.txt"), FileMode.Open, FileAccess.Write)) fs.WriteByte(50);
            using (var fs = new FileStream(P("new.txt"), FileMode.OpenOrCreate, FileAccess.Read)) { }
            bot.Log($"read={Age("a.txt")} {Age("b.txt")} {Age("new.txt")}");
            At(700);
            File.Move(P("b.txt"), P("moved.txt"));
            File.Copy(P("a.txt"), P("copy.txt"));
            File.WriteAllText(P("temp.txt"), "2");
            At(710);
            File.Replace(P("temp.txt"), P("a.txt"), null);
            FileInfo none = null;
            bot.Log($"moved={Age("moved.txt")} {Age("copy.txt")} {Age("a.txt")} {(DateTime.UtcNow - File.GetCreationTimeUtc(P("a.txt"))).TotalSeconds:0} {none?.LastWriteTimeUtc == null} {(DateTime.UtcNow - new FileInfo(P("a.txt"))?.LastWriteTimeUtc)?.TotalSeconds:0}");
            var newest = Directory.GetFiles(@"SKUA").OrderByDescending(File.GetLastWriteTimeUtc).First();
            bot.Log($"newest={Path.GetFileName(newest)} {File.GetLastWriteTimeUtc(P("no.txt")).Year}");
            File.SetLastWriteTimeUtc(P("a.txt"), DateTime.UtcNow.AddMinutes(-30));
            bot.Log($"set={Age("a.txt")}");
            File.Create(P("left open.txt"));
            File.Delete(P("left open.txt"));
            bot.Log($"open={File.Exists(P("left open.txt"))}");
            """;
        var setup = Setup(dir, "MeetTimes", body.Replace("SKUA", skua), null, Maps, null, Members);
        var r = runner.Run(new SimulationRunOptions { ScriptPath = setup.ScriptPath, Scenario = setup.Scenario, SeedOverride = 7, GameDataPath = setup.GameDataPath, QuestDataPath = setup.QuestDataPath, ProtectedDirectories = [skua] });
        Assert(r.Outcome == SimulationOutcome.Completed, Log(r));
        Assert(Said(r, "before") == "86400/86400 86400/86400", "A file from before keeps its date; one from after the start is a day old:\n" + Log(r));
        Assert(Said(r, "written") == "600/600 600/600 87000/87000" && Said(r, "read") == "600/600 0/0 0/0", "Writing gives the virtual time, reading does not:\n" + Log(r));
        Assert(Said(r, "moved") == "110/110 710/710 10/10 710 True 10" && Said(r, "newest") == "a.txt 1601", "A moved, copied or replacing file brings its time along:\n" + Log(r));
        Assert(Said(r, "set") == "1800/1800" && Said(r, "open") == "False", Log(r));
        Assert(Directory.GetFiles(skua).Length == 2, "The folder itself stays as it was");

        // One account's file as another sees it.
        r = Go(runner, dir, "MeetSyncAge", """
            var file = Path.Combine(ClientFileSources.SkuaOptionsDIR, "army.sync");
            if (Me == 1) { At(60); File.WriteAllText(file, "x"); }
            At(60 + 16 * 60);
            bot.Log($"stale={(DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalMinutes}");
            """, 2);
        Assert(Each(r, "stale") == "16|16", Logs(r));
        Console.WriteLine("   OK: files a run writes have virtual times, also when moved or copied; files from before are never newer than the start");
    }

    // ---------------------------------------------------------------- mutexes

    private const string Locks = """
        using var mutex = new Mutex(false, "Global\\SkuaSim_MeetingTest", out var created);
        bot.Log($"created={created}");
        if (Me > 1) Thread.Sleep(Me * 100);
        var got = mutex.WaitOne(TimeSpan.FromSeconds(Me == 4 ? 1 : 60));
        bot.Log($"got={got}@{(DateTime.Now - Start).TotalMilliseconds:0}");
        if (got) { Thread.Sleep(5000); mutex.ReleaseMutex(); }
        """;

    private static void TestMutex(SimulationRunner runner, string dir)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var r = Go(runner, dir, "MeetMutex", Locks, 4);
        Assert(Each(r, "created") == "True|False|False|False" && Each(r, "got") == "True@0|True@5000|True@10000|False@1400", "One after the other, in virtual time:\n" + Logs(r));

        r = Go(runner, dir, "MeetAbandoned", """
            using Mutex mutex = new(false, "Global\\SkuaSim_MeetingTest2");
            var go = new EventWaitHandle(false, EventResetMode.ManualReset, "SkuaSim_MeetingGo");
            if (Me == 1) { mutex.WaitOne(); At(20); go.Set(); return; }
            bot.Log($"go={go.WaitOne(5000)},{go?.WaitOne()}@{(DateTime.Now - Start).TotalSeconds:0}");
            try { mutex.WaitOne(1000); bot.Log("mutex=mine"); } catch (AbandonedMutexException) { bot.Log("mutex=abandoned"); mutex.ReleaseMutex(); }
            """, 2);
        Assert(Said(All(r)[1], "go") == "False,True@20" && Said(All(r)[1], "mutex") == "abandoned", "An event of the run, and the mutex of an account that ended:\n" + Logs(r));

        var one = Go(runner, dir, "MeetOwnTask", """
            var ready = new AutoResetEvent(false);
            using var mutex = new Mutex(false, "SkuaSim_MeetingTest3");
            Task.Run(() => { mutex.WaitOne(); Thread.Sleep(3000); mutex.ReleaseMutex(); ready.Set(); Thread.Sleep(3000); ready.Set(); });
            Thread.Sleep(100);
            var got = mutex.WaitOne(10_000);
            mutex.ReleaseMutex();
            var any = WaitHandle.WaitAny(new WaitHandle[] { new ManualResetEvent(false), ready }, 20_000);
            var second = ready.WaitOne(20_000);
            bot.Log($"task={got} {any} {second} {(DateTime.Now - Start).TotalSeconds:0}");
            """, 1);
        Assert(Said(one, "task") == "True 1 True 6" && one.CutByRealTime == null, "Between a script and its own task too:\n" + Log(one));
        Assert(watch.Elapsed < TimeSpan.FromSeconds(30), "No wait takes real time");
        Console.WriteLine("   OK: a mutex held over a sleep makes the others wait in virtual time; abandoned mutexes, named events and own tasks");
    }

    private static void TestParallel(SimulationRunner runner, string dir)
    {
        var setup = Setup(dir, "MeetParallel", Locks + "\nfor (var i = 0; i < 300; i++) { mutex.WaitOne(); Thread.Sleep(7); mutex.ReleaseMutex(); Thread.Sleep(Me); }\nbot.Log($\"end={(DateTime.Now - Start).TotalMilliseconds:0}\");",
            Accounts(3), Maps, null, Members);
        // The outside world holds a mutex of the same name the whole time.
        using var outside = new Mutex(true, "Global\\SkuaSim_MeetingTest");
        var alone = Logs(runner.Run(setup));
        var runs = Enumerable.Range(0, 3).Select(_ => Task.Factory.StartNew(() => Logs(runner.Run(setup)), TaskCreationOptions.LongRunning)).ToArray();
        Task.WaitAll(runs);
        Assert(alone.Contains("created=True") && alone.Contains("end=") && !alone.Contains("got=False"), alone);
        Assert(runs.All(t => t.Result == alone), "Runs side by side never meet in a mutex:\n" + alone + "\n=====\n" + runs.FirstOrDefault(t => t.Result != alone)?.Result);

        // A run told to share the PC's names waits for the outside world in real time, without spending its own; the short wait gives up.
        var shared = Setup(dir, "MeetShared", """
            using var mutex = new Mutex(false, "Global\\SkuaSim_MeetingShared", out var created);
            var early = mutex.WaitOne(50);
            var got = mutex.WaitOne(TimeSpan.FromSeconds(120));
            bot.Log($"shared={created} {early} {got} {(DateTime.Now - Start).TotalMilliseconds:0}");
            mutex.ReleaseMutex();
            var own = new AutoResetEvent(false);
            Task.Run(() => { Thread.Sleep(5000); own.Set(); });
            bot.Log($"own={own.WaitOne(60_000)} {(DateTime.Now - Start).TotalSeconds:0}");
            """, null, Maps, null, Members);
        var compiled = runner.Compile(shared.ScriptPath);
        var release = new ManualResetEventSlim();
        var holder = new Thread(() => { using var held = new Mutex(true, "Global\\SkuaSim_MeetingShared"); release.Set(); Thread.Sleep(4000); held.ReleaseMutex(); });
        holder.Start();
        release.Wait();
        var met = runner.Run(new SimulationRunOptions { ScriptPath = shared.ScriptPath, Scenario = shared.Scenario, SeedOverride = 7, GameDataPath = shared.GameDataPath, QuestDataPath = shared.QuestDataPath, Compiled = compiled, SharesNamedObjectsWithPc = true });
        holder.Join();
        Assert(Said(met, "shared") == "False False True 0" && Said(met, "own") == "True 5", "The PC's names on request:\n" + Log(met));

        outside.ReleaseMutex();
        Console.WriteLine("   OK: three runs side by side with the same mutex name: the same result as alone; the PC's names and real waits on request");
    }

    // ---------------------------------------------------------------- the user's own army libraries

    /// <summary>CoreArmyLite's WaitForParty with its Butler, and CoreUltra's WaitForArmy: planted scripts over the installed files.</summary>
    private static void TestArmyLibraries(SimulationRunner runner, string dir)
    {
        SimulationReport Library(string name, string include, string body, int accounts, Action<Scenario>? change = null)
        {
            var setup = Setup(dir, name, body, Accounts(accounts), s =>
            {
                Maps(s);
                s.Maps["whitemap"] = new MapSetup { Cells = ["Enter"] };
                s.Player.Class = "Mage";
                change?.Invoke(s);
            }, null, Members + """

                public string OptionsStorage = "MeetLibrary";
                public System.Collections.Generic.List<Skua.Core.Interfaces.IOption> Options = new(Enumerable.Range(1, 6).Select(i => new Skua.Core.Options.Option<string>($"player{i}", $"Account #{i}", "")));
                """);
            var script = File.ReadAllText(setup.ScriptPath);
            File.WriteAllText(setup.ScriptPath, string.Concat(new[] { "CoreBots", "CoreFarms", "CoreAdvanced", "CoreStory", include }.Select(i => $"//cs_include Scripts/{i}.cs\n")) + script);
            var report = runner.Run(setup);
            Assert(report.Accounts != null, Log(report));
            return report;
        }

        const string party = """
            CoreBots.Instance.SetOptions(disableClassSwap: true);
            var army = new CoreArmyLite();
            army.WaitForParty("hall");
            bot.Log($"met={(DateTime.Now - Start).TotalSeconds:0} {Where} {string.Join(',', bot.Map.Players.Select(p => p.Name).Order())}");
            Thread.Sleep(20_000);
            """;
        var r = Library("MeetWait", "Army/CoreArmyLite", party, 3, s => s.Accounts![1].StartDelaySeconds = 20);
        var met = All(r).Select(a => Said(a, "met").Split(' ', 2)).ToList();
        Assert(met.All(m => m.Length == 2 && m[1] == met[0][1] && m[1].EndsWith("Aaone,Bbtwo,Cc3")) && met.All(m => int.Parse(m[0]) is > 20 and < 60), "The first two wait for the third:\n" + Logs(r));

        // The last one comes after 90 s: the others start Butler, which looks for him with goto until he is where they were.
        r = Library("MeetButler", "Army/CoreArmyLite", "if (Me == 3) { bot.Map.Join(\"pit-1\", \"r2\", \"Left\"); At(120); }\n" + party.Replace("\"hall\"", "\"hall\", null, 3"), 3);
        met = All(r).Select(a => Said(a, "met").Split(' ', 2)).ToList();
        Assert(All(r).All(a => a.Outcome == SimulationOutcome.Completed && a.CutByRealTime == null) && All(r).Take(2).All(a => Log(a).Contains("initiating Butler")), Logs(r));
        Assert(met.All(m => m.Length == 2 && m[1] == met[0][1] && m[1].EndsWith("Aaone,Bbtwo,Cc3")) && met.All(m => int.Parse(m[0]) is > 120 and < 240), "Butler finds the third:\n" + Logs(r));
        Assert(All(r).Take(2).All(a => a.Kills > 0) && All(r)[2].Kills == 0, "Butler fights beside the one it follows:\n" + Logs(r));
        Console.WriteLine($"   ... Butler: {string.Join(" | ", met.Select(m => string.Join(' ', m)))}");

        // The first one is where goto leads nobody: Butler searches the locked maps, fights there beside him and follows him out.
        r = Library("MeetLocked", "Army/CoreArmyLite", """
            CoreBots.Instance.SetOptions(disableClassSwap: true);
            var army = new CoreArmyLite();
            if (Me == 1) { bot.Map.Join($"tercessuinotlim-{army.getRoomNr()}"); At(200); bot.Map.Join("hall-7"); At(260); return; }
            At(20);
            army.b_breakOnMap = "hall";
            army.Butler("Aaone", roomNr: army.getRoomNr());
            bot.Log($"followed={(DateTime.Now - Start).TotalSeconds:0} {Where}");
            """, 2, s =>
        {
            s.Maps["tercessuinotlim"] = new MapSetup { Cells = ["Enter"], Monsters = [new() { Name = "Pit Slime", Cell = "Enter", MaxHP = 2500, Level = 20 }] };
            s.World.LockedZoneMaps.Add("tercessuinotlim");
        });
        Assert(All(r).All(a => a.Outcome == SimulationOutcome.Completed && a.CutByRealTime == null) && All(r)[1].Kills > 0 &&
               Said(All(r)[1], "followed").Split(' ', 2) is [var second, "hall-7 Enter/Spawn"] && int.Parse(second) is > 200 and < 260, "Butler in a locked map:\n" + Logs(r));

        // Its aggro task draws the monsters of a cell in which only the second one fights.
        r = Library("MeetAggroTask", "Army/CoreArmyLite", """
            CoreBots.Instance.SetOptions(disableClassSwap: true);
            var army = new CoreArmyLite();
            army.AggroMonCells("r2");
            army.AggroMonStart("pit", "Enter", "Spawn");
            At(60);
            if (Me == 2) { bot.Map.Jump("r2", "Left"); while (!bot.ShouldExit && DateTime.Now < Start.AddSeconds(150)) bot.Kill.Monster("Pit Slime"); }
            At(150);
            army.AggroMonStop(true);
            Thread.Sleep(3000);
            """, 2);
        Assert(All(r).All(a => a.Outcome == SimulationOutcome.Completed && a.CutByRealTime == null && a.Kills > 5), "AggroMonStart gives both the kills:\n" + Logs(r));

        r = Library("MeetArmy", "Ultras/CoreEngine.cs\n//cs_include Scripts/Ultras/CoreUltra", """
            CoreBots.Instance.SetOptions(disableClassSwap: true);
            var ultra = new CoreUltrav1();
            At(Me * 10);
            ultra.WaitForArmy(2, "meeting.sync");
            var at = (DateTime.Now - Start).TotalSeconds;
            bot.Log($"met={at:0.0}");
            var path = ultra.ResolveSyncPath("progress.sync");
            while (!ultra.CheckArmyProgressBool(() => DateTime.Now > Start.AddSeconds(100 + Me * 30), path)) Thread.Sleep(1000);
            bot.Log($"done={(DateTime.Now - Start).TotalSeconds:0}");
            """, 3);
        Assert(All(r).All(a => a.Outcome == SimulationOutcome.Completed && a.CutByRealTime == null), Logs(r));
        Assert(All(r).All(a => double.TryParse(Said(a, "met"), System.Globalization.CultureInfo.InvariantCulture, out var at) && at is > 30 and < 60) &&
               All(r).Any(a => int.TryParse(Said(a, "done"), out var at) && at is >= 190 and < 230), "WaitForArmy waits for the last, and the progress file for the slowest:\n" + Logs(r));
        Console.WriteLine($"   OK: WaitForParty, Butler (also in a locked map) and AggroMonStart of CoreArmyLite, WaitForArmy and CheckArmyProgressBool of CoreUltra ({Each(r, "met")}, {Each(r, "done")})");
    }

    /// <summary>A meeting with goto, packets, files and a mutex, for the comparison of processes (test 124).</summary>
    internal static byte[] SameEverywhere(SimulationRunner runner, string dir)
    {
        var file = Path.Combine(dir, "samemeeting.jsonl");
        var r = Go(runner, dir, "MeetSame", """
            if (Me == 1) bot.Map.Join("pit-1", "r2", "Left");
            else { At(5 + Me); bot.Player.Goto("aaone"); At(12); bot.Map.Jump("Enter", "Spawn"); }
            var file = Path.Combine(ClientFileSources.SkuaOptionsDIR, "same.sync");
            var ids = string.Join('%', bot.Monsters.MapMonsters.Select(m => m.MapID));
            for (var i = 0; i < 40; i++)
            {
                using (var mutex = new Mutex(false, "Global\\SkuaSim_Same"))
                {
                    mutex.WaitOne();
                    bot.Log($"{i}: {(File.Exists(file) ? (DateTime.UtcNow - File.GetLastWriteTimeUtc(file)).TotalMilliseconds : -1)} {Environment.MachineName}");
                    File.AppendAllText(file, Me.ToString());
                    Thread.Sleep(30);
                    mutex.ReleaseMutex();
                }
                bot.Send.Packet($"%xt%zm%aggroMon%1%{ids}%");
                if (Me == 1) bot.Combat.Attack("*");
                Thread.Sleep(new Random().Next(300, 900));
            }
            bot.Log(File.ReadAllText(file));
            """, 3, timeline: file);
        return [.. Encoding.UTF8.GetBytes(string.Concat(All(r).Select(Log)) + string.Join("\n", r.RoomAssumptions!)), .. File.ReadAllBytes(file)];
    }
}
