using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Protocol;
using SkuaSim.Collector.Storage;

/// <summary>
/// Schema v8: turn-ins, rewards, items without an explanation, crafting answers and the raw archive. Payloads are real
/// samples of packet_schemas.json (long texts cut) and reward lists are real rows of gamedata.json; only the moments at
/// which they arrive are chosen here. Where only a value-free skeleton exists, the test says so.
/// </summary>
internal static class QuestEconomyTests
{
    private const string Quest8814 = """
        {"cmd":"getQuests","quests":{"8814":{"iLvl":0,"oRewards":{"itemsR":{"0":{"iDPS":0,"iRng":10,"bCoins":true,"ItemID":71952,"sElmt":"None","bHouse":false,"iStk":2000,"iRty":13,"iQty":1,"sLink":"","sIcon":"iibag","bTemp":false,"bUpg":false,"sDesc":" ","iQSIndex":-1,"sName":"Prismatic Seams","bQuest":1,"bPTR":false,"iCost":0,"iQSValue":0,"sType":"Resource","sES":"None","metaValues":{"autoadd":true},"bStaff":false,"iLvl":1,"sReqQuests":"","sMeta":"AutoAdd"}}},"iExp":4000,"iRep":0,"FactionID":1,"turnin":[{"ItemID":71812,"iQty":5}],"iClass":0,"sName":"Timestream Medals","bUpg":false,"iWar":0,"bGuild":false,"iReqRep":0,"bOnce":false,"iSlot":471,"metaValues":{},"bStaff":false,"iValue":21,"iGold":1000,"sFaction":"None","QuestID":8814,"reward":[{"ItemID":71952,"iType":1,"iQty":1,"iRate":15}],"iReqCP":0}}}
        """;
    private const string Seams = """{"items":{"71952":{"CharItemID":"<REDACTED>","iQty":1,"bBank":"<REDACTED>","iQtyNow":"<REDACTED>"}},"cmd":"addItems","msg":""}""";
    private const string Ccqr8814 = """{"cmd":"ccqr","rewardObj":{"iCP":0,"intCoins":0,"intGold":1000,"typ":"q","intExp":4000},"bSuccess":1,"sName":"Timestream Medals","QuestID":8814,"msg":""}""";
    private const string TreasureChest = """
        {"cmd":"dropItem","items":{"8940":{"dQty":1,"iDPS":0,"iRng":10,"bCoins":true,"ItemID":8940,"sElmt":"None","bHouse":false,"iStk":250,"dID":8940,"iRty":12,"iQty":1,"sLink":"","sIcon":"iibag","bTemp":false,"bUpg":false,"sDesc":"You have found a Treasure Chest!","iQSIndex":-1,"sName":"Treasure Chest","bPTR":false,"iCost":0,"iQSValue":0,"sType":"Quest Item","sES":"None","metaValues":{},"bStaff":false,"iLvl":1,"sReqQuests":""}}}
        """;

    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private sealed class Session
    {
        public PacketCollectorEngine Engine { get; } = new();
        public void In(double ms, string json) => Engine.AtPacketTime(T0.AddMilliseconds(ms), () =>
            Engine.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":" + json + "}}"));
        public void Warn(double ms, string text) => Engine.AtPacketTime(T0.AddMilliseconds(ms), () =>
            Engine.ProcessExtensionPacketJObject(new JObject { ["params"] = new JObject { ["type"] = "str", ["dataObj"] = new JArray("warning", "-1", text) } }));
        public void Out(double ms, string packet) => Engine.AtPacketTime(T0.AddMilliseconds(ms), () => Engine.ProcessClientPacket(packet));
        public void TurnIn(double ms, int quest, int chosen = -1, int batch = 1) => Out(ms, $"%xt%zm%tryQuestComplete%77%{quest}%{chosen}%false%{batch}%wvz%");
        public GameDatabase End(double ms)
        {
            GameDatabase? db = null;
            Engine.AtPacketTime(T0.AddMilliseconds(ms), () => db = Engine.TakeDeltaSnapshot());
            return db!;
        }
    }

    private static CapturedItemRequirement Row(int id, int type, double rate, int qty) => new() { ItemID = id, RewardType = type, RatePercent = rate, Quantity = qty };

    /// <summary>Real rows of the collected database: quests 2082, 3319 and part of 2857, and Dark Makai's Essence of Nulgath.</summary>
    private static GameDatabase Saved()
    {
        var db = new GameDatabase();
        db.Quests[2082] = new CapturedQuest { ID = 2082, Gold = 2500, XP = 550, Rewards = { Row(12184, 3, 100, 5) } };
        db.Quests[3319] = new CapturedQuest { ID = 3319, Gold = 3000, XP = 3000, Rewards = { Row(4769, 2, 100, 40), Row(4770, 2, 100, 40), Row(22332, 2, 100, 10) } };
        db.Quests[2857] = new CapturedQuest { ID = 2857, Gold = 1000, XP = 100, Rewards = { Row(4700, 1, 2, 1), Row(4709, 1, 10, 1), Row(5356, 1, 5, 1) } };
        var makai = new CapturedMonster { ID = 219, Key = "id:219", Name = "Dark Makai" };
        makai.Drops[5356] = new CapturedDropStat { ItemID = 5356, ItemName = "Essence of Nulgath", IsOfficialDrop = true };
        db.Monsters[makai.Key] = makai;
        return db;
    }

    private static string AddItems(int id, int qty) => Seams.Replace("71952", id.ToString()).Replace("\"iQty\":1", $"\"iQty\":{qty}");
    private static string Ccqr(int quest, int gold, int exp) => Ccqr8814.Replace("8814", quest.ToString()).Replace("\"intGold\":1000", $"\"intGold\":{gold}").Replace("\"intExp\":4000", $"\"intExp\":{exp}");

    public static void TurnIns(Action<bool, string> assert)
    {
        Console.WriteLine("23. Testing quest turn-ins (counted once, every offer, quick and batch turn-ins, choice, AutoAdd, blocked, contested)...");

        // Two turn-ins far apart: one gave the AutoAdd item 17 ms before its ccqr (the real order), the other nothing.
        var s = new Session();
        s.In(0, Quest8814);
        s.Out(10, "%xt%zm%acceptQuest%77%8814%");
        s.In(100, """{"cmd":"acceptQuest","QuestID":8814,"bSuccess":1,"msg":"success"}""");
        s.TurnIn(1000, 8814);
        s.In(1173, Seams);
        s.In(1190, Ccqr8814);
        s.TurnIn(9000, 8814);
        s.In(9190, Ccqr8814);
        // Skua repeats both packets as events; they must not count again.
        var model = new Skua.Core.Models.Quests.Quest { ID = 8814, Name = "Timestream Medals" };
        s.Engine.RecordQuestModel(model, accepted: true, turnedIn: false);
        s.Engine.RecordQuestModel(model, accepted: false, turnedIn: true);
        var q = s.End(20_000).Quests[8814];
        assert(q is { Accepts: 1, TurnIns: 2, AcceptedCount: 0, TurnInCount: 0, Daily: null } && q.BatchMultiples![1] == 2 &&
               q.ObservedReward is { Samples: 2, Gold: 1000, Exp: 4000, BatchUnknown: false }, "One accept and two turn-ins, counted from the server's answers only");
        var g = q.RewardStats!.Groups.Single();
        assert(g.Value is { Batch: 1, ChosenItemID: 0, TurnIns: 2, Isolated: 2, Overlapping: 0 } && g.Value.DistinctItems[0] == 1 && g.Value.DistinctItems[1] == 1 &&
               g.Value.Items[71952] is { TurnIns: 1, Offers: 1, Quantity: 1, ByAddItems: 1, ByDropItem: 0 } && g.Value.Arrival.Keys.Single().StartsWith("addItems:before:"),
            $"An item given before the ccqr belongs to its turn-in and a turn-in without items counts: {Newtonsoft.Json.JsonConvert.SerializeObject(q.RewardStats)}");
        assert(q.Rewards.Single().RewardGroup == "itemsR" && q.Faction == "None" && q.War == 0 && q.Guild == false, "getQuests v8 fields");

        // Three turn-ins 100 ms apart with two items: exact totals, no guess about which turn-in gave what.
        s = new Session();
        s.In(0, Quest8814);
        for (var i = 0; i < 3; i++) s.TurnIn(1000 + i * 100, 8814);
        s.In(1180, Seams); s.In(1190, Ccqr8814);
        s.In(1290, Ccqr8814);
        s.In(1385, Seams); s.In(1390, Ccqr8814);
        q = s.End(20_000).Quests[8814];
        var quick = q.RewardStats!.Groups.Single().Value;
        assert(q.TurnIns == 3 && quick is { TurnIns: 3, Overlapping: 3, Isolated: 0 } && quick.DistinctItems.Count == 0 && quick.Items[71952] is { TurnIns: 2, Offers: 2 },
            "Quick turn-ins: 2 items in 3 turn-ins and no histogram");

        // Batch of 3 (real case: 2082 pays 7500 gold and 1650 XP for 3) and the chosen Tainted Gem of 3319.
        s = new Session();
        s.Engine.LearnFrom(Saved());
        s.TurnIn(0, 2082, batch: 3);
        s.In(150, AddItems(12184, 15));
        s.In(170, Ccqr(2082, 7500, 1650));
        s.TurnIn(10_000, 3319, chosen: 4769);
        s.In(10_150, AddItems(4769, 40));
        s.In(10_170, Ccqr(3319, 3000, 3000));
        var db = s.End(20_000);
        q = db.Quests[2082];
        assert(q.ObservedReward is { Gold: 2500, Exp: 550, BatchUnknown: false } && q.BatchMultiples![3] == 1 && q.TurnIns == 1 &&
               q.RewardStats!.Groups.Values.Single() is { Batch: 3, BatchMismatch: 0 } b3 && b3.Items[12184].Quantities[15] == 1, "A batch is stored as one turn-in's reward plus its size");
        assert(db.Quests[3319].RewardStats!.Groups.Values.Single() is { ChosenItemID: 4769, Batch: 1 } chosen && chosen.Items[4769].Quantity == 40, "The chosen item has its own group");

        // The server paid 1 although 3 were asked for: the paid multiple wins and the contradiction is counted.
        s = new Session();
        s.Engine.LearnFrom(Saved());
        s.TurnIn(0, 2082, batch: 3);
        s.In(170, Ccqr(2082, 2500, 550));
        assert(s.End(20_000).Quests[2082].RewardStats!.Groups.Values.Single() is { Batch: 1, BatchMismatch: 1 }, "The multiple the server paid decides the batch");

        // Essence of Nulgath is in 2857's list and is a Dark Makai drop: with a kill in the window it proves nothing.
        s = new Session();
        s.Engine.LearnFrom(Saved());
        s.In(0, """{"cmd":"moveToArea","strMapName":"tercessuinotlim-1","mondef":[{"MonID":219,"strMonName":"Dark Makai","intLevel":20,"intHPMax":4000}],"monmap":[{"MonMapID":1,"strFrame":"m1"}],"monbranch":[{"MonMapID":1,"MonID":219,"intHP":4000,"intHPMax":4000}]}""");
        s.In(1000, """{"cmd":"ct","m":{"1":{"intHP":0}}}""");
        s.In(1000, """{"cmd":"addGoldExp","typ":"m","intExp":0,"intGold":0,"id":1}""");
        s.TurnIn(1100, 2857);
        s.In(1200, Ccqr(2857, 1000, 100));
        s.In(1250, TreasureChest.Replace("8940", "5356"));
        s.In(1260, TreasureChest.Replace("8940", "4709"));
        db = s.End(20_000);
        var mixed = db.Quests[2857].RewardStats!.Groups.Values.Single();
        assert(mixed is { TurnIns: 1, Isolated: 0 } && mixed.Items[5356] is { TurnIns: 0, ContestedTurnIns: 1, ContestedOffers: 1 } && mixed.Items[4709] is { TurnIns: 1, ByDropItem: 1 } &&
               mixed.Items[5356].Rate(mixed) == null && db.Monsters["id:219"].Drops.Values.All(d => d.CreditedDropEvents == 0),
            "An item the killed monster also drops is kept apart; the others count, and none is a monster drop");

        // Refused items: named by nobody, so the turn-in is marked. A pickup in between makes the warning ambiguous.
        s = new Session();
        s.Engine.LearnFrom(Saved());
        s.TurnIn(0, 2857); s.Warn(100, "Already have a full stack of that item."); s.In(170, Ccqr(2857, 1000, 100));
        s.TurnIn(10_000, 2857); s.In(10_170, Ccqr(2857, 1000, 100)); s.In(10_180, TreasureChest.Replace("8940", "4709"));
        s.Out(10_300, "%xt%zm%getDrop%77%4709%"); s.Warn(10_400, "Item already in your Bank.");
        s.In(10_500, """{"cmd":"getDrop","ItemID":4709,"bSuccess":1,"iQty":1,"showDrop":1}""");
        db = s.End(20_000);
        mixed = db.Quests[2857].RewardStats!.Groups.Values.Single();
        assert(mixed is { TurnIns: 2, Blocked: 1, BlockedUnclear: 1, Isolated: 0 } && mixed.DistinctItemsWithWarnings[0] == 1 && mixed.DistinctItemsWithWarnings[1] == 1 &&
               mixed.Items[4709].Offers == 1 && db.Economy.Pickups[4709] is { Succeeded: 1 }, "Blocked turn-ins are apart, and a pickup is not a second offer");

        // A refused turn-in (real answer of quest 10301), one nobody answered, and a ccqr whose request was not seen.
        s = new Session();
        s.Engine.LearnFrom(Saved());
        s.TurnIn(0, 10301);
        s.In(150, """{"msg":"Missing Badge","cmd":"ccqr","bSuccess":0,"QuestID":10301,"sName":"Resuscitated Hope"}""");
        s.TurnIn(5000, 2857);
        s.In(40_000, Ccqr(2857, 1000, 100));
        db = s.End(60_000);
        assert(db.Quests[10301] is { TurnIns: 0 } refused && refused.RewardStats!.Failures["Missing Badge"] == 1 && refused.RewardStats.Groups.Count == 0 &&
               db.Quests[2857] is { TurnIns: 1, RewardStats: null } && db.DropAttribution["turnins:no_answer"] == 1 && db.DropAttribution["turnins:request_not_seen"] == 1,
            "Only a successful answer is a turn-in, and only a watched one has reward statistics");

        // A flush in the middle of a turn-in loses nothing.
        s = new Session();
        s.In(0, Quest8814);
        s.TurnIn(1000, 8814);
        s.In(1173, Seams);
        var first = s.End(1180);
        s.In(1190, Ccqr8814);
        GameDatabaseStore.MergeInto(first, s.End(20_000));
        GameDatabaseStore.MergeInto(first, new GameDatabase());
        assert(first.Quests[8814] is { TurnIns: 1 } split && split.RewardStats!.Groups.Values.Single().Items[71952].Offers == 1, "A turn-in across a flush counts once, with its item");
        Console.WriteLine("   OK: one count per server answer, offers before/after the ccqr, zero-item, quick, batch, chosen, contested, blocked, refused, unanswered, across a flush");
    }

    /// <summary>
    /// The worker can be late: packets keep their arrival time, the save timer may run while some are still queued, and other
    /// clients go on. The result must be the one of a worker that is never late.
    /// </summary>
    public static void LateQueue(Action<bool, string> assert)
    {
        Console.WriteLine("27. Testing a late work queue (same windows, saves in between, shared kills of a late client)...");
        const string room = """{"cmd":"moveToArea","strMapName":"streamwar","areaName":"streamwar-1","mondef":[{"MonID":1,"strMonName":"A","intLevel":5,"intHPMax":10},{"MonID":2,"strMonName":"B","intLevel":5,"intHPMax":10}],"monmap":[{"MonMapID":1,"strFrame":"r1"},{"MonMapID":2,"strFrame":"r1"}],"monbranch":[{"MonMapID":1,"MonID":1,"intHP":10,"intHPMax":10},{"MonMapID":2,"MonID":2,"intHP":10,"intHPMax":10}]}""";
        static string Dead(int id) => "{\"cmd\":\"ct\",\"m\":{\"" + id + "\":{\"intHP\":0}}}";
        static string Credit(int id) => "{\"cmd\":\"addGoldExp\",\"typ\":\"m\",\"intExp\":0,\"intGold\":0,\"id\":" + id + "}";
        (double Ms, string Packet)[] packets =
        {
            (0, room), (1000, Dead(1)), (1000, Credit(1)), (1100, TreasureChest),       // a clean kill with its drop
            (9000, Dead(1)), (9000, Credit(1)), (9200, Dead(2)), (9200, Credit(2)),     // two kills 200 ms apart: ambiguous
            (9300, TreasureChest), (20_000, TreasureChest)                              // discarded; and one without a kill
        };
        GameDatabase Play(bool savesBetween, bool tellQueue)
        {
            var s = new Session();
            var total = new GameDatabase();
            var left = packets.Length;
            if (tellQueue)
                s.Engine.WorkQueued = () => left > 0;
            foreach (var (ms, packet) in packets)
            {
                s.In(ms, packet); // handled now, months after T0: as late as it gets
                left--;
                if (savesBetween)
                    GameDatabaseStore.MergeInto(total, s.Engine.TakeDeltaSnapshot());
            }
            GameDatabaseStore.MergeInto(total, s.End(60_000));
            return total;
        }
        static string Facts(GameDatabase db) => string.Join("; ", db.Monsters.Values.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m =>
            $"{m.Key} credited {m.CreditedKills} ambiguous {m.AmbiguousCreditedKills} chest {m.Drops.GetValueOrDefault(8940)?.CreditedDropEvents ?? 0}")) +
            $"; unexplained {db.Economy.Unattributed.GetValueOrDefault(8940)?.Count ?? 0}";
        var onTime = Facts(Play(savesBetween: false, tellQueue: true));
        assert(onTime == "id:1 credited 1 ambiguous 1 chest 1; id:2 credited 0 ambiguous 1 chest 0; unexplained 1", $"On time: {onTime}");
        assert(Facts(Play(savesBetween: true, tellQueue: true)) == onTime, $"Saves while packets are queued change nothing; got {Facts(Play(true, true))}");
        assert(Facts(Play(savesBetween: true, tellQueue: false)) != onTime, "Without knowing about the queue the save timer closes windows too early (what this test guards)");

        // Two clients see the same deaths; the second handles everything 3 s later, after the respawn and the next death.
        var journal = new InMemoryKillJournal();
        var wall = T0;
        var clients = new[] { new Session(), new Session() };
        foreach (var c in clients)
        {
            c.Engine.KillJournal = journal;
            c.Engine.PresenceClockUtc = () => wall;
            c.Engine.PresenceRunner = action => action();
        }
        void Death(Session c, double ms)
        {
            c.In(ms, Dead(1));
            c.In(ms, Credit(1));
            c.In(ms + 100, TreasureChest);
        }
        void Respawn(Session c, double ms) => c.Engine.AtPacketTime(T0.AddMilliseconds(ms), () => c.Engine.ProcessExtensionPacketJObject(
            JObject.Parse("""{"params":{"type":"str","dataObj":["respawnMon","-1","1"]}}""")));
        foreach (var c in clients) c.In(0, room);
        wall = T0.AddMilliseconds(1000); Death(clients[0], 1000);
        wall = T0.AddMilliseconds(2500); Respawn(clients[0], 2500);
        wall = T0.AddMilliseconds(3000); Death(clients[0], 3000);
        wall = T0.AddMilliseconds(6000); Death(clients[1], 1000); Respawn(clients[1], 2500); Death(clients[1], 3000);
        wall = T0.AddMilliseconds(30_000);
        var shared = new GameDatabase();
        foreach (var c in clients) GameDatabaseStore.MergeInto(shared, c.End(30_000));
        var a = shared.Monsters["id:1"];
        assert(a.CreditedKills == 2 && a.Drops[8940].CreditedDropEvents == 2 && shared.DropAttribution["kills:shared_clients:2"] == 2 && !shared.DropAttribution.ContainsKey("drops:shared_late"),
            $"A late client joins the right deaths: {Facts(shared)}; {string.Join(", ", shared.DropAttribution.Select(p => p.Key + "=" + p.Value))}");

        // Known only to a late client: its drop, handled 1 s after the credit, still finds the kill although 6 s have passed since the death.
        wall = T0.AddMilliseconds(60_000);
        clients[1].In(50_000, Dead(1));
        clients[1].In(50_000, Credit(1));
        wall = T0.AddMilliseconds(61_000);
        GameDatabaseStore.MergeInto(shared, clients[0].End(61_000));
        clients[1].In(50_100, TreasureChest);
        wall = T0.AddMilliseconds(80_000);
        GameDatabaseStore.MergeInto(shared, clients[1].End(80_000));
        assert(shared.Monsters["id:1"] is { CreditedKills: 3 } late && late.Drops[8940].CreditedDropEvents == 3, $"The commit delay runs from the contribution: {Facts(shared)}");
        Console.WriteLine("   OK: windows follow the arrival times, saves wait for the queue, late clients join the right kill");
    }

    public static void ItemsAndMigration(Action<bool, string> assert, string directory)
    {
        Console.WriteLine("24. Testing unexplained items, ambiguous kills, monsterDrops/item fields, crafting answers and the v7->v8 migration...");
        var s = new Session();
        s.In(0, """{"cmd":"moveToArea","strMapName":"streamwar-1","mondef":[{"MonID":1,"strMonName":"A","intLevel":5,"intHPMax":10},{"MonID":2,"strMonName":"B","intLevel":5,"intHPMax":10}],"monmap":[{"MonMapID":1,"strFrame":"r1"},{"MonMapID":2,"strFrame":"r1"}],"monbranch":[{"MonMapID":1,"MonID":1,"intHP":10,"intHPMax":10},{"MonMapID":2,"MonID":2,"intHP":10,"intHPMax":10}]}""");
        s.In(500, TreasureChest);
        s.In(600, Seams);
        s.In(10_000, """{"cmd":"ct","m":{"1":{"intHP":0},"2":{"intHP":0}}}""");
        s.In(10_000, """{"cmd":"addGoldExp","typ":"m","intExp":0,"intGold":0,"id":1}""");
        s.In(10_010, """{"cmd":"addGoldExp","typ":"m","intExp":0,"intGold":0,"id":2}""");
        s.In(10_050, TreasureChest);
        // Real samples of "loweviathan", "thevoid" and "eventhub" (texts cut), here for one monster.
        s.In(30_000, """
            {"cmd":"monsterDrops","MonMapID":1,"items":{
            "11286":{"iDPS":0,"iStk":10000,"bVaryQty":false,"sIcon":"iibag","sLink":"","bHouse":false,"bCoins":true,"bQuest":1,"iQSIndex":79,"iRty":13,"sName":"Dark Energy","iQty":1,"bTemp":false,"sDesc":"","iCost":0,"iQSValue":5,"bPTR":false,"metaValues":{},"bUpg":true,"ItemID":11286,"sType":"Resource","sES":"None","sReqQuests":"","bStaff":false,"bQuestGated":true,"iRng":10,"iLvl":1,"sElmt":"None"},
            "40070":{"sES":"None","iQSIndex":-1,"iStk":1000,"ItemID":40070,"iLvl":1,"bVaryQty":true,"sLink":"","sIcon":"iibag","iDPS":0,"bHouse":false,"sReqQuests":"","iRty":13,"sName":"Void Energy","iQty":15,"bUpg":false,"bCoins":true,"sElmt":"None","bTemp":false,"sDesc":"","iCost":0,"bPTR":false,"metaValues":{},"sType":"Resource","iQSValue":0,"bStaff":false,"iRng":10},
            "96653":{"sFile":"items/pets/NekomancerKittenBlack.swf","iStk":1,"ItemID":96653,"iQSIndex":-1,"sDesc":"","iCost":0,"sType":"Pet","iQty":1,"sLink":"NekomancerKittenBlack","sReqQuests":"","metaValues":{},"sName":"Shadow Catmera","bUpg":false,"bEventDrop":true,"bPTR":false,"iQSValue":0,"iLvl":1,"iDPS":0,"iRng":10,"sES":"pe","bCoins":true,"bStaff":false,"bHouse":false,"sIcon":"iipet","bVaryQty":false,"sElmt":"None","bTemp":false,"iRty":50}}}
            """);
        // Real addGoldExp of quest 7277: 390 reputation, 240 of them bonus.
        s.In(31_000, """{"FactionID":60,"typ":"q","bonusRep":240,"intExp":0,"cmd":"addGoldExp","iRep":390,"intGold":0}""");
        // Only skeletons exist for enhanceItemShop; the proc values are the real ones of the loadInventoryBig sample.
        s.In(32_000, """{"cmd":"enhanceItemShop","bSuccess":1,"EnhID":1955,"EnhPID":1,"EnhName":"x","EnhLvl":100,"EnhDPS":100,"EnhRng":10,"EnhRty":1,"iCost":10,"ItemIDs":[1],"ProcID":2,"procs":{"2":{"range":3000,"ref":"aa","damage":2,"cd":0,"nam":"Spiral Carve","desc":"","pct":15,"typ":"pm","tgt":"h"}}}""");
        var db = s.End(60_000);
        var a = db.Monsters["id:1"];
        assert(db.Economy.Unattributed[8940] is { Count: 1 } chest && chest.Contexts.ContainsKey("dropItem|no_kill|none") && chest.Maps.ContainsKey("streamwar") &&
               db.Economy.Unattributed[71952].Contexts.ContainsKey("addItems|no_kill|none") && db.DropAttribution["drops:no_credited_kill"] == 1 && db.DropAttribution["items:outside_kill_window"] == 1,
            $"Items nothing explains are kept with their context: {Newtonsoft.Json.JsonConvert.SerializeObject(db.Economy.Unattributed)}");
        var groups = db.Monsters.Values.Where(m => m.AmbiguousKillGroups != null).ToList();
        assert(groups.Count == 2 && a.AmbiguousKillGroups!["id:2"].Kills == 1 && groups.Sum(m => m.AmbiguousKillGroups!.Values.Sum(x => x.Items.GetValueOrDefault(8940))) == 1 &&
               a.CreditedKills == 0 && !a.Drops.ContainsKey(8940), "An ambiguous kill names its partner and keeps its items, outside every rate");
        assert(a.Drops[11286] is { StoryGated: true, QuestGated: false } && a.Drops[40070] is { VaryQuantity: true, OfficialQuantity: 15 } && a.Drops[96653].EventDrop &&
               db.Items[11286] is { QuestStringIndex: 79, QuestStringValue: 5, Quest: true, Icon: "iibag" }, "monsterDrops and item fields");
        assert(db.Economy.QuestBonusPercent.Single() is { Key: "rep:160", Value: 1 } && db.Economy.Enhancements[1955] is { ProcID: 2, Level: 100 } && db.Economy.Enhancements[1955].CostByItemCount[1] == 10 &&
               db.Economy.ProcDefinitions[2] is { Name: "Spiral Carve", Percent: 15, Damage: 2 }, "Quest bonus percent, enhancement and proc catalog");

        var v7 = Saved();
        v7.SchemaVersion = 7;
        v7.Quests[2082].ObservedReward = new CapturedQuestReward { Samples = 44, Exp = 1650, Gold = 7500 };
        v7.Quests[2082].TurnInCount = 88;
        v7.Quests[2857].ObservedReward = new CapturedQuestReward { Samples = 10060, Exp = 100, Gold = 1000 };
        var path = Path.Combine(directory, "v7", "gamedata.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, Newtonsoft.Json.JsonConvert.SerializeObject(v7));
        var saved = new GameDatabaseStore(path) { MutexName = TestMutex.Name }.FlushDelta(db);
        assert(saved.SchemaVersion == GameDatabase.CurrentSchemaVersion && Directory.GetFiles(Path.GetDirectoryName(path)!, "gamedata.v7-backup-*.json").Length == 1 &&
               saved.Quests[2082] is { TurnIns: 44, TurnInsBeforeV8: 44, TurnInCount: 88, ObservedReward: { Gold: 2500, Exp: 550 } } && saved.Quests[2082].BatchMultiples!.ContainsKey(3) &&
               saved.Quests[2857] is { TurnIns: 10060, ObservedReward: { Gold: 1000, Exp: 100 }, BatchMultiples: null } && saved.Economy.Unattributed.Count == 2,
            $"v7->v8 keeps the old counters, restarts the turn-ins and divides proven batch totals: {saved.MigrationLog.LastOrDefault()}");
        assert(GameDatabaseMigrations.RewardMultiple(2500, 550, 7500, 1650) == 3 && GameDatabaseMigrations.RewardMultiple(2500, 550, 7500, 550) == 0 &&
               GameDatabaseMigrations.RewardMultiple(0, 7500, 0, 22500) == 3 && GameDatabaseMigrations.RewardMultiple(0, 0, 0, 0) == null, "Batch multiple needs gold and XP to agree");

        var many = new CapturedEconomy();
        for (var i = 1; i < 200_000; i++)
            many.GetOrAdd(many.Unattributed, i);
        var stats = new CapturedQuestRewardStats();
        for (var i = 1; i < 5000; i++)
            stats.Group(i, i, "x");
        assert(many.Unattributed.Count < 100_000 && many.Overflow > 0 && stats.Groups.Count < 1000 && stats.GroupOverflow > 0, "The new maps are bounded and say when they are full");
        Console.WriteLine("   OK: context of unexplained items, ambiguous partners, story/event/quantity drop fields, crafting catalog, v7->v8 with backup, bounds");
    }

    public static void Archive(Action<bool, string> assert, string directory)
    {
        Console.WriteLine("25. Testing the raw packet archive (privacy, several clients, rotation, size limit, replay through the parsers)...");
        var dir = Path.Combine(directory, RawPacketArchive.DirectoryName);
        const string self = "Artix Von Testa";
        var sessions = Enumerable.Range(0, 2).Select(_ => new Session()).ToList();
        foreach (var s in sessions)
        {
            s.Engine.Archive = new RawPacketArchive(dir, "test");
            s.In(0, Quest8814);
            s.In(1, """{"cmd":"getQuests","quests":{}}""");
            s.In(2, Quest8814);
            s.In(3, Seams.Replace("\"CharItemID\":\"<REDACTED>\"", "\"CharItemID\":987654321").Replace("\"iQtyNow\":\"<REDACTED>\"", "\"iQtyNow\":424242").Replace("\"msg\":\"\"", $"\"msg\":\"{self}\",\"newKey\":\"{self}\""));
            s.In(3, """{"cmd":"loadInventoryBig","items":[{"ItemID":71952,"sName":"Prismatic Seams","iQty":777,"CharItemID":987654321}],"hitems":[{"ItemID":555001,"sName":"Sofa of Somebody","iQty":1,"CharItemID":987654321}]}""");
            s.In(4, """{"cmd":"getDrop","ItemID":4709,"bSuccess":1,"iQty":1,"showDrop":1}""");
        }
        // A visit to a house leaves nothing.
        sessions[0].In(5, """{"cmd":"moveToArea","strMapName":"house","areaName":"house-4242424","houseData":"x"}""");
        sessions[0].In(6, """{"cmd":"addGoldExp","typ":"m","intExp":0,"intGold":0,"id":1}""");
        sessions[0].In(7, """{"cmd":"moveToArea","strMapName":"streamwar","areaName":"streamwar-1"}""");
        // Two clients write at the same time, each in its own file, in several flushes.
        foreach (var s in sessions) s.Engine.Archive!.Flush();
        foreach (var s in sessions)
        {
            s.TurnIn(1000, 8814);
            s.In(1173, Seams);
            s.Warn(1180, "Item already in your Bank.");
            s.In(1190, Ccqr8814);
            s.Engine.Archive!.Flush();
        }
        assert(Directory.GetFiles(dir, "*.jsonl").Length == 2, "One file per client");
        string ReadAll(string p) { using var r = new StreamReader(new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return r.ReadToEnd(); }
        var text = string.Concat(Directory.GetFiles(dir, "*.jsonl").Select(ReadAll));
        assert(!text.Contains("Artix") && !TestText.WithoutTimes(text).Contains("987654321") && !TestText.WithoutTimes(text).Contains("424242") && !text.Contains("getDrop") && !text.Contains("house") && !text.Contains("Sofa") && !TestText.WithoutTimes(text).Contains("555001") && text.Contains("<str:15>"),
            "No name, CharItemID or owned quantity is written; an unknown key keeps only its type; pickups are not archived: " + string.Join("\n", text.Split('\n').Where(l => l.Contains("addItems"))));
        assert(text.Split("\"def\"").Length - 1 < 2 * 4 && text.Split("$ref").Length > text.Split("\"def\"").Length, "Repeated objects are written once per file");

        // The archive, read by the same parsers, gives what the live session gave.
        var live = sessions[0].End(20_000).Quests[8814];
        var replayed = RawPacketReplay.Rebuild(dir);
        var r8814 = replayed.Quests[8814];
        assert(r8814.TurnIns == 2 * live.TurnIns && live.TurnIns == 1 && r8814.Gold == live.Gold && r8814.Rewards.Single().RatePercent == live.Rewards.Single().RatePercent &&
               r8814.RewardStats!.Groups.Keys.SequenceEqual(live.RewardStats!.Groups.Keys) && r8814.RewardStats.Groups.Values.Single().Items[71952].Offers == 2 && r8814.RewardStats.Groups.Values.Single().Blocked == 2 &&
               replayed.Items[71952].Name == "Prismatic Seams" && r8814.ObservedReward is { Gold: 1000, Exp: 4000 },
            "A replay of both clients rebuilds quests, rewards and turn-ins at their original times");

        // A client that ends (or dies) leaves a plain file; the next one compresses it and it still reads the same.
        foreach (var s in sessions) s.Engine.Archive!.Dispose();
        File.AppendAllText(Directory.GetFiles(dir, "*.jsonl")[0], "{\"t\":\"2026-12-01T1");
        var next = new RawPacketArchive(dir, "test", fileBytes: 1);
        next.Add(T0, PacketDirection.Inbound, "ccqr", "streamwar", JObject.Parse(Ccqr8814), new RedactionNames());
        next.Flush();
        assert(Directory.GetFiles(dir, "*.jsonl").Length == 0 && Directory.GetFiles(dir, "*.jsonl.gz").Length == 3 && RawPacketReplay.Rebuild(dir).Quests[8814].TurnIns == 3,
            "Finished files are compressed, a cut last line is skipped");

        // Over the limit the oldest files go, and every file reads alone.
        next.Dispose();
        dir = Path.Combine(directory, "small");
        var small = new RawPacketArchive(dir, "test", totalBytes: 3000, fileBytes: 2000);
        for (var i = 0; i < 40; i++)
        {
            small.Add(T0.AddSeconds(i), PacketDirection.Inbound, "getQuests", "streamwar", JObject.Parse(Quest8814.Replace("\"iSlot\":471", $"\"iSlot\":{i}")), new RedactionNames());
            small.Flush();
        }
        small.Dispose();
        var files = new DirectoryInfo(dir).GetFiles("raw_*");
        assert(files.Where(f => f.Name.EndsWith(".gz")).Sum(f => f.Length) <= 3000 && files.Length is > 0 and < 20 &&
               files.Max(f => RawPacketReplay.Read(f.FullName).Max(p => p.Utc)) == T0.AddSeconds(39) && files.All(f => RawPacketReplay.Read(f.FullName).All(p => p.Payload["quests"]?["8814"]?["sName"] != null)),
            $"The size limit holds for finished files ({string.Join(",", files.Select(f => f.Length))}) and each file carries its own definitions");
        Console.WriteLine("   OK: redacted, one file per client, definitions once, compressed leftovers, size limit, replay = live result");
    }
}
