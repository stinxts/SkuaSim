using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;
using static ArmyTests;

/// <summary>125. Accounts in one room: its monsters, attacks, kills, drops, limit and player list (docs/ROOM_RULES.md).</summary>
internal static class RoomTests
{
    public static void Run(SimulationRunner runner, string dir)
    {
        Console.WriteLine("125. Testing accounts that share a room...");
        TestKills(runner, dir);
        TestDrops(runner, dir);
        TestAttacks(runner, dir);
        TestTargets();
        TestReset(runner, dir);
        TestLeaving(runner, dir);
        TestLimits(runner, dir);
        TestPlayers(runner, dir);
        TestSleepingHandler(runner, dir);
    }

    private sealed record Seen(long T, string Kind, int Actor, string Source, string Target, long Amount, string Item);

    private static List<Seen> Events(string file) => File.ReadAllLines(file).Skip(1).Where(l => !l.Contains("\"kind\":\"time\"")).Select(l => JsonNode.Parse(l)!).Select(n =>
        new Seen((long)n["t"]!, (string)n["kind"]!, (int)n["actor"]!, (string?)n["source"] ?? "", (string?)n["target"] ?? "", (long?)n["amount"] ?? 0, (string?)n["item"] ?? "")).ToList();

    private static List<AccountSetup> Accounts(int all) => Named([.. new[] { "Bbtwo", "Cc3", "Ddfour", "Eefive", "Ffsix", "Ggseven" }.Take(all - 1)]);

    /// <summary>/hall holds a slime for everybody, /boss one that never dies.</summary>
    private static void Maps(Scenario s)
    {
        s.Location!.Map = "armya-1";
        s.Player.MaxHealth = 1_000_000;
        s.Maps["hall"] = new MapSetup { Cells = ["Enter", "r2"], Monsters = [new() { Name = "Hall Slime", Cell = "Enter", MaxHP = 40_000, Level = 20, Drops = new() { ["Army Shard"] = 0.5 } }] };
        s.Maps["boss"] = new MapSetup { Cells = ["Enter", "r2"], Monsters = [new() { Name = "Army Boss", Cell = "Enter", MaxHP = 1_000_000_000, Level = 20 }] };
        s.Limits.MaxNoProgressMinutes = 0;
    }

    private static SimulationReport Go(SimulationRunner runner, string dir, string name, string body, int accounts, Action<Scenario>? change = null, string? timeline = null, bool ends = true)
    {
        var r = runner.Run(Setup(dir, name, body, accounts == 1 ? null : Accounts(accounts), s => { Maps(s); change?.Invoke(s); }, timeline));
        Assert(!ends || (r.Accounts == null ? [r] : All(r)).All(a => a.Outcome == SimulationOutcome.Completed && a.CutByRealTime == null), Logs(r));
        return r;
    }

    // ---------------------------------------------------------------- one monster, one kill, one roll

    private const string KillTen = """
        int kills = 0, drops = 0;
        bot.Events.MonsterKilled += _ => kills++;
        bot.Drops.Add("Army Shard");
        bot.Drops.Start();
        bot.Map.Join("hall-7");
        while (kills < 10) bot.Kill.Monster("Hall Slime");
        Thread.Sleep(3000);
        bot.Log($"kills={kills}");
        bot.Log($"shards={bot.Inventory.GetQuantity("Army Shard")}");
        """;

    private static void TestKills(SimulationRunner runner, string dir)
    {
        var minutes = new List<double>();
        foreach (var n in new[] { 1, 2, 3, 7 })
        {
            var file = Path.Combine(dir, $"rooms{n}.jsonl");
            var r = Go(runner, dir, "RoomKills", KillTen, n, timeline: file);
            var all = n == 1 ? [r] : All(r);
            var events = Events(file);
            minutes.Add(r.VirtualDuration.TotalMinutes);
            Assert(all.Count == n && all.All(a => a.Kills == 10 && Said(a, "kills") == "10"), $"{n} accounts: everybody who fought gets every kill\n" + Logs(r));
            var deaths = events.Where(e => e.Kind == "monsterDeath").GroupBy(e => e.T).ToList();
            Assert(deaths.Count == 10 && deaths.All(d => d.Select(e => e.Actor).Order().SequenceEqual(Enumerable.Range(1, n))), $"{n} accounts, 10 deaths of one monster, seen by all at the same moment");
            var respawns = events.Where(e => e.Kind == "respawn").GroupBy(e => e.T).ToList();
            Assert(respawns.All(g => g.Count() == n) && respawns.Zip(deaths).All(p => p.First.Key == p.Second.Key + 2000), "One respawn, seen by all");
            var rolls = events.Where(e => e.Kind == "drop").GroupBy(e => e.T).ToList();
            Assert(rolls.Count is > 0 and < 10 && rolls.All(g => g.Count() == n), $"{n} accounts: a drop is for all or for nobody ({string.Join(' ', rolls.Select(g => g.Count()))})");
            Assert(all.All(a => Said(a, "shards") == rolls.Count.ToString()), "And all pick it up:\n" + Logs(r));
            Assert(all.All(a => a.FinalState.Gold == all[0].FinalState.Gold && a.FinalState.Gold > a.InitialState.Gold && a.XpGained == all[0].XpGained && a.XpGained > 0), "Full gold and XP for each");
            if (n == 1)
            {
                Assert(r.Rooms == null && r.RoomAssumptions == null && !r.ToMarkdown().Contains("Room |"), "Nothing about rooms in a run with one account");
                continue;
            }
            Assert(r.Rooms!.Single(x => x.Room == "hall-7") is { Kills: 10, Kpm: > 0 } room && room.MostPlayers == n && room.Accounts.SequenceEqual(Enumerable.Range(1, n)) && room.Items["Army Shard"] == rolls.Count,
                "The room counts a kill and its drop once: " + r.ToMarkdown()[..2500]);
            Assert(r.ToMarkdown().Contains($"| hall-7 | {string.Join(", ", Enumerable.Range(1, n))} | {n} |") && r.RoomAssumptions!.Distinct().Count() == r.RoomAssumptions!.Count && r.RoomAssumptions.Any(a => a.Contains("area attacks")),
                "The report has the room and names what was assumed once:\n" + r.ToMarkdown()[..2500]);
        }
        Assert(minutes[0] > minutes[1] && minutes[1] > minutes[2] && minutes[2] > minutes[3], "More accounts kill faster: " + string.Join(" ", minutes));
        Console.WriteLine($"   OK: 1, 2, 3 and 7 accounts on one monster: one death, one respawn, one roll, full reward for each ({string.Join(" / ", minutes.Select(m => m.ToString("0.00")))} min for 10 kills)");
    }

    private static void TestDrops(SimulationRunner runner, string dir)
    {
        // Account 2 has a full stack, account 3 no quest, account 4 stands there without a hit.
        var data = Path.Combine(dir, "gamedata_rooms.json");
        File.WriteAllText(data, """
            { "SchemaVersion": 12,
              "Monsters": { "9001": { "Key": "9001", "ID": 9001, "Name": "Hall Slime", "Level": 20, "MaxHP": 40000,
                "Drops": { "993011": { "ItemID": 993011, "ItemName": "Army Token", "Temp": true, "QuestGated": true, "RequiredQuestIds": [ 993702 ] } } } },
              "RoomCaps": { "hall": { "Cap": 2 }, "wide": { "Cap": 2 } }, "Maps": { "wide": { "Name": "wide", "PeakPlayersObserved": 3 } } }
            """);
        var file = Path.Combine(dir, "roomdrops.jsonl");
        var setup = Setup(dir, "RoomDrops", """
            var me = bot.Player.Username;
            int kills = 0;
            bot.Events.MonsterKilled += _ => kills++;
            bot.Drops.Add("Army Shard");
            bot.Drops.Start();
            if (me != "Cc3") bot.Quests.EnsureAccept(993702);
            bot.Map.Join("arena-7");
            if (me == "Ddfour") Thread.Sleep(120_000);
            else while (kills < 12) { bot.Kill.Monster("Hall Slime"); if (me == "Bbtwo") bot.Drops.Pickup("Army Shard"); }
            Thread.Sleep(3000);
            bot.Log($"shards={bot.Inventory.GetQuantity("Army Shard")}");
            bot.Log($"tokens={bot.TempInv.GetQuantity("Army Token")}");
            """, Accounts(4), s =>
        {
            Maps(s);
            s.Maps["arena"] = new MapSetup { Cells = ["Enter"], Monsters = [new() { Id = 9001, Name = "Hall Slime", Cell = "Enter", MaxHP = 40_000, Level = 20, Drops = new() { ["Army Shard"] = 0.5 } }] };
            s.Accounts![0].Inventory = [new() { Name = "Army Shard", Id = 993010, Quantity = 1000, MaxStack = 1000, Category = "Item" }];
            s.World.GenericDropChance = 0.5;
        }, file);
        var quests = Path.Combine(dir, "QuestData_rooms.json");
        File.WriteAllText(quests, """
            [ { "ID": 993702, "Name": "Army Tokens", "Gold": 0, "XP": 0, "Requirements": [ { "ItemID": 993011, "sName": "Army Token", "iStk": 1000, "iQty": 1000, "bTemp": true } ], "Rewards": [], "AcceptRequirements": [] },
              { "ID": 993701, "Name": "Army Errand", "Gold": 0, "XP": 0, "Requirements": [ { "ItemID": 993010, "sName": "Army Shard", "iStk": 1000, "iQty": 2, "bTemp": false } ], "Rewards": [], "AcceptRequirements": [] } ]
            """);
        var r = runner.Run(new SimulationRunOptions { ScriptPath = setup.ScriptPath, Scenario = setup.Scenario, SeedOverride = 7, GameDataPath = data, QuestDataPath = quests, TimelineOutputPath = file });
        var all = All(r);
        var events = Events(file);
        List<long> Drops(int actor, string item) => events.Where(e => e.Kind == "drop" && e.Actor == actor && e.Item == item).Select(e => e.T).ToList();
        Assert(all.All(a => a.Outcome == SimulationOutcome.Completed) && all.Take(3).All(a => a.Kills == 12), string.Join('/', all.Select(a => a.Kills)) + "\n" + Logs(r) + "\n" + string.Join("\n", events.Take(60)));
        List<long> tokens = Drops(1, "Army Token"), shards = Drops(1, "Army Shard");
        Assert(tokens.Count is > 0 and < 12 && Drops(2, "Army Token").SequenceEqual(tokens) && Drops(3, "Army Token").Count == 0, "A quest item needs the quest, and is one roll for those who have it");
        Assert(Said(all[0], "tokens") == tokens.Count.ToString() && Said(all[2], "tokens") == "0", Logs(r));
        Assert(shards.Count is > 0 and < 12 && Drops(2, "Army Shard").SequenceEqual(shards) && Drops(3, "Army Shard").SequenceEqual(shards), "The other drop comes to all three at once");
        Assert(Said(all[0], "shards") == shards.Count.ToString() && Said(all[2], "shards") == shards.Count.ToString() && Said(all[1], "shards") == "1000", "A full stack takes no more:\n" + Logs(r));
        Assert(all[3].Kills == 0 && all[3].XpGained == 0 && !events.Any(e => e.Actor == 4 && e.Kind is "hit" or "miss" or "drop" && e.Actor == 4), "Who only stands there gets nothing and is not hit");
        Assert(r.RoomAssumptions!.Any(a => a.Contains("did not hit the monster")), string.Join("\n", r.RoomAssumptions!));
        Console.WriteLine($"   OK: quest items only with the quest, a full stack takes nothing, a bystander gets nothing ({shards.Count} and {tokens.Count} drops of 12 kills)");
    }

    // ---------------------------------------------------------------- whom the monster hits

    private const string Fight = """
        bot.Map.Join("boss-1");
        if (bot.Player.Username == "Ddfour") { Thread.Sleep(300_000); return; }
        var until = DateTime.Now.AddMinutes(5);
        while (DateTime.Now < until) { bot.Combat.Attack("Army Boss"); Thread.Sleep(500); }
        """;

    private static void TestAttacks(SimulationRunner runner, string dir)
    {
        List<Seen> Attacks(int accounts, string name, Action<Scenario>? change = null)
        {
            var file = Path.Combine(dir, name + ".jsonl");
            Go(runner, dir, "RoomFight", Fight, accounts, change, file);
            return Events(file).Where(e => e.Source == "Army Boss" && e.Kind is "hit" or "miss" && e.Target == "player").ToList();
        }
        var alone = Attacks(1, "fight1");
        var single = Attacks(4, "fight4");
        Assert(single.SequenceEqual(Attacks(4, "fight4b")), "The same choices every time");
        var gap = alone[1].T - alone[0].T;
        Assert(alone.Count > 100 && alone.Zip(alone.Skip(1)).All(p => p.Second.T - p.First.T == gap), "One account: an attack every " + gap);
        Assert(single.Zip(single.Skip(1)).All(p => p.Second.T - p.First.T == gap) && Math.Abs(single.Count - alone.Count) <= 1, $"Three fighters: one chain, as fast as with one ({single.Count} and {alone.Count} attacks)");
        var share = Enumerable.Range(1, 4).Select(a => single.Count(e => e.Actor == a)).ToList();
        var again = single.Zip(single.Skip(1)).Count(p => p.First.Actor == p.Second.Actor);
        Assert(share[3] == 0 && share.Take(3).All(n => n > single.Count * 0.2 && n < single.Count * 0.47), "Each fighter gets about a third, the bystander none: " + string.Join('/', share));
        Assert(again > single.Count * 0.2 && again < single.Count * 0.47, $"The same one again in about a third ({again} of {single.Count})");

        var area = Attacks(4, "fightarea", s => s.World.AreaAttackMonsters.Add("Army Boss"));
        Assert(area.GroupBy(e => e.T).All(g => g.Select(e => e.Actor).Order().SequenceEqual([1, 2, 3])) && area.Select(e => e.T).Distinct().Count() == single.Count, "An area attack hits every fighter at once, and nobody else");
        Console.WriteLine($"   OK: one attack every {gap} ms on one of three fighters ({string.Join('/', share)}, again {again}), an area attack on all three");
    }

    private static readonly BindingFlags Inside = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>The order of an area attack and the taunt cannot be read from a run: asked directly.</summary>
    private static void TestTargets()
    {
        var rooms = new SimRooms(7, several: true);
        string[] names = ["Aaone", "Bbtwo", "Cc3"];
        var worlds = new[] { 900, 500, 700 }.Select((hp, i) =>
        {
            var scenario = new Scenario { Player = new PlayerSetup { Username = names[i], MaxHealth = hp, DamagePerSecond = 100 } };
            Maps(scenario);
            scenario.Player.MaxHealth = hp;
            scenario.Location = new LocationSetup { Map = "boss-1", Cell = "Enter", Pad = "Spawn" };
            scenario.World.AreaAttackMonsters.Add("Army Boss");
            var clock = new SimClock(new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc));
            var ctx = new SimContext(scenario, GameDataCatalog.Load(null, null), clock, new SimulationTrace(null, () => clock.NowMs, ms => clock.Format(ms)), 7, "VibeSkua", i + 1, names, rooms);
            ctx.World.InitializeFromScenario();
            return ctx.World;
        }).ToList();
        var boss = worlds[0].Map!.Monsters.Single();
        Assert(worlds.All(w => w.Map!.Monsters.Single() == boss), "The same monster object for all in the room");
        var fighters = (List<SimWorld>)typeof(SimMonster).GetProperty("Fighters", Inside)!.GetValue(boss)!;
        fighters.AddRange(worlds);
        string Targets() => string.Join(' ', ((List<SimWorld>)typeof(SimWorld).GetMethod("ChooseTargets", Inside)!.Invoke(worlds[0], [boss])!).Select(w => w.Username));
        Assert(Targets() == "Bbtwo Cc3 Aaone", "An area attack lists the lowest HP first: " + Targets());
        boss.Auras.Apply("Focus", 0, 4000, null, 1, [], "test", caster: 3);
        Assert(Targets() == "Cc3", "The taunt's caster alone, by an area attack too: " + Targets());
        fighters.Remove(worlds[2]);
        Assert(Targets() == "Bbtwo Aaone", "A taunt of somebody who no longer fights does nothing: " + Targets());
        Console.WriteLine("   OK: area targets from the lowest HP up, a taunt draws every attack to its caster");
    }

    // ---------------------------------------------------------------- leaving

    private static void TestReset(SimulationRunner runner, string dir)
    {
        var r = Go(runner, dir, "RoomReset", """
            var first = bot.Player.Username == "Aaone";
            bool Full() { var m = bot.Monsters.MapMonsters.First(); return m.HP == m.MaxHP; }
            bot.Map.Join("boss-1");
            var until = DateTime.Now.AddSeconds(first ? 10 : 20);
            while (DateTime.Now < until) { bot.Combat.Attack("Army Boss"); Thread.Sleep(200); }
            bot.Log($"fighting={Full()}");
            bot.Combat.CancelTarget();
            bot.Map.Jump("r2", "Left");
            Thread.Sleep(2000);
            bot.Log($"left={Full()}");
            Thread.Sleep(15_000);
            bot.Log($"end={Full()}");
            """, 2);
        Assert(string.Join(' ', All(r).Select(a => $"{Said(a, "fighting")},{Said(a, "left")},{Said(a, "end")}")) == "False,False,True False,True,True", "The monster starts over only when the last fighter has left:\n" + Logs(r));
        Console.WriteLine("   OK: the monster is back at full HP when the last fighter leaves, not before");
    }

    private static void TestLeaving(SimulationRunner runner, string dir)
    {
        // The monster's attack and its respawn wait with account 1, the first in the room, who leaves before they are due.
        var file = Path.Combine(dir, "leaving.jsonl");
        var r = Go(runner, dir, "RoomLeaving", """
            var first = bot.Player.Username == "Aaone";
            if (!first) Thread.Sleep(1000);
            bot.Map.Join("boss-1");
            var until = DateTime.Now.AddSeconds(first ? 20 : 60);
            while (DateTime.Now < until) { bot.Combat.Attack("Army Boss"); Thread.Sleep(200); }
            if (first) { bot.Combat.CancelTarget(); bot.Map.Jump("r2", "Left"); Thread.Sleep(1500); }
            bot.Map.Join("hall-1");
            if (first)
            {
                bot.Kill.Monster("Hall Slime");
                bot.Map.Join("armya-2");
                bot.Log("left=" + (DateTime.Now - Start).TotalMilliseconds);
                Thread.Sleep(60_000);
            }
            else
            {
                Thread.Sleep(5000);
                bot.Log("alive=" + bot.Monsters.MapMonsters.First().Alive);
            }
            """, 2, s => s.World.MonsterRespawnSeconds = 5, file);
        var events = Events(file);
        var attacks = events.Where(e => e.Source == "Army Boss" && e.Kind is "hit" or "miss" && e.Target == "player").ToList();
        var last = attacks.Last(e => e.Actor == 1).T;
        var alone = attacks.Where(e => e.T >= last).Select(e => e.T).ToList();
        Assert(alone.Count > 15 && alone.Zip(alone.Skip(1)).All(p => p.Second - p.First == alone[1] - alone[0]), "The attacks go on in their rhythm for who stays: " + string.Join(' ', alone));

        // The same for a respawn: account 1 kills and is gone, account 2 waits for the monster.
        file = Path.Combine(dir, "leaving2.jsonl");
        r = Go(runner, dir, "RoomLeavingDead", """
            bot.Map.Join("hall-1");
            if (bot.Player.Username == "Aaone")
            {
                Thread.Sleep(1000);
                bot.Kill.Monster("Hall Slime");
                bot.Map.Join("armya-2");
                Thread.Sleep(20_000);
                bot.Log("map=" + bot.Map.Name);
            }
            else
            {
                var monster = bot.Monsters.MapMonsters.First();
                while (monster.HP > 0) { Thread.Sleep(20); monster = bot.Monsters.MapMonsters.First(); }
                bot.Log("others=" + bot.Map.PlayerCount);
                Thread.Sleep(9900);
                bot.Log("before=" + (bot.Monsters.MapMonsters.First().HP > 0));
                Thread.Sleep(200);
                bot.Log($"after={bot.Monsters.MapMonsters.First().HP}/{bot.Map.PlayerCount}");
            }
            """, 2, s => s.World.MonsterRespawnSeconds = 10, file);
        Assert(Said(All(r)[0], "map") == "armya" && Said(All(r)[1], "before") == "False" && Said(All(r)[1], "after") == "40000/1", "The monster comes back at its time for who stays:\n" + Logs(r));
        Assert(Events(file).Where(e => e.Kind == "respawn").Select(e => e.Actor).SequenceEqual([2]), "And only he sees it");

        // Nobody left: the room is gone, a new one starts fresh.
        r = Go(runner, dir, "RoomGone", """
            if (bot.Player.Username == "Aaone")
            {
                bot.Map.Join("hall-1");
                bot.Kill.Monster("Hall Slime");
                bot.Map.Join("armya-2");
            }
            else { Thread.Sleep(400_000); bot.Map.Join("hall-1"); bot.Log("hp=" + bot.Monsters.MapMonsters.First().HP); }
            """, 2, s => s.World.MonsterRespawnSeconds = 3600);
        Assert(Said(All(r)[1], "hp") == "40000", "An empty room is dropped:\n" + Logs(r));
        Console.WriteLine("   OK: attacks and respawns go on when the account they waited with leaves; an empty room starts fresh");
    }

    // ---------------------------------------------------------------- limit and list

    private static void TestLimits(SimulationRunner runner, string dir)
    {
        var data = Path.Combine(dir, "gamedata_rooms.json"); // /hall 2, /wide 2 but 3 were seen
        var setup = Setup(dir, "RoomLimits", """
            bot.Events.ExtensionPacketReceived += packet =>
            {
                string text = packet["params"].dataObj?.ToString() ?? "";
                if (text.Contains("destination room is full")) bot.Log("said=full");
            };
            void At(int second) => Thread.Sleep((int)Math.Max(0, (Start.AddSeconds(second) - DateTime.Now).TotalMilliseconds));
            At(bot.Player.Username switch { "Aaone" => 0, "Bbtwo" => 5, _ => 10 });
            bot.Map.Join("hall-5");
            At(100);
            bot.Log($"hall={bot.Map.Name} {bot.Map.PlayerCount}");
            At(110);
            bot.Map.Join("wide-5");
            At(200);
            bot.Log($"wide={bot.Map.Name} {bot.Map.PlayerCount}");
            At(210);
            bot.Options.PrivateRooms = false;
            bot.Map.Join("hall");
            At(300);
            bot.Log($"open={bot.Map.Name} {bot.Map.PlayerCount}");
            """, Accounts(3), s => { Maps(s); s.Maps["wide"] = new MapSetup { Cells = ["Enter"] }; });
        var r = runner.Run(new SimulationRunOptions { ScriptPath = setup.ScriptPath, Scenario = setup.Scenario, SeedOverride = 7, GameDataPath = data, QuestDataPath = setup.QuestDataPath });
        var all = All(r);
        Assert(all.All(a => a.Outcome == SimulationOutcome.Completed), Logs(r));
        Assert(string.Join('|', all.Select(a => Said(a, "hall"))) == "hall 2|hall 2|armya 1" && string.Join('|', all.Select(a => Said(a, "said"))) == "nothing|nothing|full", "The third is told that the room is full and stays:\n" + Logs(r));
        Assert(all.All(a => Said(a, "wide") == "wide 3"), "A limit below the players seen there is wrong:\n" + Logs(r));
        Assert(string.Join('|', all.Select(a => Said(a, "open")).Order()) == "hall 1|hall 2|hall 2", "Without a number the third gets another room:\n" + Logs(r));
        Assert(r.RoomAssumptions!.Any(a => a.Contains("without a room number")) && r.RoomAssumptions!.Any(a => a.Contains("/armya")) && !r.RoomAssumptions!.Any(a => a.Contains("/hall ")), string.Join("\n", r.RoomAssumptions!));
        Console.WriteLine("   OK: a full room refuses with the server's text, a learned limit below the players seen does not count, an open room gets a second one");
    }

    private static void TestPlayers(SimulationRunner runner, string dir)
    {
        var r = Go(runner, dir, "RoomPlayers", """
            var first = bot.Player.Username == "Aaone";
            if (first)
                bot.Events.ExtensionPacketReceived += packet =>
                {
                    dynamic p = packet["params"];
                    if (p.type == "str" && (string)p.dataObj[0] == "exitArea") bot.Log($"exit={p.dataObj[3]}");
                    else if (p.type == "json" && (string)p.dataObj.cmd == "uotls" && p.dataObj.o.strFrame != null) bot.Log($"enter={p.dataObj.unm}");
                };
            if (first) bot.Map.Join("hall-3");
            else { Thread.Sleep(10_000); bot.Map.Join("hall-3"); bot.Map.Jump("r2", "Left"); }
            Thread.Sleep(first ? 15_000 : 10_000);
            var other = bot.Map.GetPlayer(first ? "bbtwo" : "aaone");
            bot.Log($"names={string.Join(',', bot.Map.PlayerNames)}");
            bot.Log($"other={other?.Name} {other?.Cell} {other?.HP}/{other?.MaxHP} {other?.Level}");
            bot.Log($"cell={string.Join(',', bot.Map.CellPlayers.Select(p => p.Name))}");
            bot.Log($"exists={bot.Map.PlayerExists("Bbtwo")},{bot.Map.PlayerExists("Nobody")}");
            if (first) { Thread.Sleep(20_000); bot.Log($"after={bot.Map.PlayerCount}"); }
            else bot.Map.Join("armya-9");
            """, 2);
        var (one, two) = (All(r)[0], All(r)[1]);
        Assert(Said(one, "names") == "Aaone,Bbtwo" && Said(two, "names") == "Aaone,Bbtwo" && Said(one, "exists") == "True,False", Logs(r));
        Assert(Said(one, "other") == "Bbtwo r2 1000000/1000000 50" && Said(two, "other") == "Aaone Enter 1000000/1000000 50", "The others with their cell, HP and level:\n" + Logs(r));
        Assert(Said(one, "cell") == "Aaone" && Said(two, "cell") == "Bbtwo", "Players of the own cell:\n" + Logs(r));
        Assert(Said(one, "enter") == "Bbtwo" && Said(one, "exit") == "Bbtwo" && Said(one, "after") == "1", "The server tells who comes and goes:\n" + Logs(r));
        Console.WriteLine("   OK: player list, cells, HP and level of the others, the packets of who comes and goes");
    }

    // ---------------------------------------------------------------- handlers that sleep, and other processes

    private static void TestSleepingHandler(SimulationRunner runner, string dir)
    {
        var r = Go(runner, dir, "RoomSleeper", """
            int kills = 0, seen = 0;
            bot.Events.MonsterKilled += _ =>
            {
                kills++;
                Thread.Sleep(bot.Player.Username == "Aaone" ? 700 : 2500);
                seen += bot.Map.Players.Count(p => p.HP > 0) + bot.Monsters.MapMonsters.Count;
            };
            bot.Map.Join("hall-7");
            while (kills < 15) bot.Kill.Monster("Hall Slime");
            Thread.Sleep(5000);
            bot.Log($"kills={kills > 14},{seen > 0}");
            """, 3);
        Assert(All(r).All(a => Said(a, "kills") == "True,True" && a.Kills >= 15), Logs(r));
        Assert(All(r).All(a => a.RealDuration < TimeSpan.FromSeconds(30)), "No account waits for another's lock");
        Console.WriteLine($"   OK: event handlers that sleep hold nobody up ({string.Join('/', All(r).Select(a => a.Kills))} kills)");
    }

    /// <summary>A shared fight, for the comparison of processes (test 124): its report and events.</summary>
    internal static byte[] SameEverywhere(SimulationRunner runner, string dir)
    {
        var file = Path.Combine(dir, "sameroom.jsonl");
        var r = Go(runner, dir, "RoomSame", KillTen, 3, timeline: file);
        return [.. Encoding.UTF8.GetBytes(string.Concat(All(r).Select(Log)) + string.Join("\n", r.RoomAssumptions!)), .. File.ReadAllBytes(file)];
    }
}
