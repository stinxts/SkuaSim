using Newtonsoft.Json;
using Skua.Core.Models.Items;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;

/// <summary>
/// One drop, told twice: by Skua's ItemDropped event and by the packet it was made from. Items and rewards are real packets of the raw
/// archive (bocklinsanctum 2026-12-19, necrodungeon 2026-12-15, brightforest 2026-12-23); only the times, the room they share here and
/// the redacted values of the short "addItems" entry are set.
/// </summary>
internal static class AnnouncedDropTests
{
    private const int Fleur = 93687, Contract = 48557, Incense = 57222, Chest = 8940;

    private const string Join = """
        {"cmd":"moveToArea","strMapName":"bocklinsanctum","areaName":"bocklinsanctum-12345",
        "mondef":[{"sRace":"Undead","strMonFileName":"monster-TarnishedScion.swf","MonID":6029,"strBehave":"walk","intLevel":55,"strLinkage":"TarnishedScion","strMonName":"Tarnished Scion"},
                  {"sRace":"Undead","strMonFileName":"monster-ThroneKeeper.swf","MonID":6030,"strBehave":"walk","intLevel":56,"strLinkage":"ThroneKeeper","strMonName":"Thronekeeper"}],
        "monmap":[{"intRSS":-1,"MonMapID":19,"strFrame":"r10","bRed":false,"MonID":6029},{"intRSS":-1,"MonMapID":20,"strFrame":"r10","bRed":false,"MonID":6030}],
        "monBranch":[{"bRed":false,"MonID":6029,"wDPS":52,"iLvl":55,"MonMapID":19,"intHPMax":9000,"intMP":100,"intHP":9000,"intState":1,"intMPMax":100},
                     {"bRed":false,"MonID":6030,"wDPS":263,"iLvl":56,"MonMapID":20,"intHPMax":300000,"intMP":100,"intHP":300000,"intState":1,"intMPMax":100}]}
        """;

    private const string FleurItem = """{"bUpg":false,"iDPS":0,"sName":"Black Armorial Fleur","bStaff":false,"sES":"None","sType":"Quest Item","metaValues":{},"bPTR":false,"iRng":10,"sFile":"none","sElmt":"None","bCoins":false,"iLvl":1,"ItemID":93687,"bTemp":true,"iCost":0,"sReqQuests":"10266,10267","iQty":1,"sLink":"none","iRty":13,"sIcon":"iibag","iStk":10,"bHouse":false,"iQSValue":0,"iQSIndex":-1}""";
    private const string ContractItem = """{"sType":"Resource","iQSValue":0,"ItemID":48557,"iDPS":0,"bPTR":false,"sElmt":"None","sES":"None","iQty":1,"sLink":"","iLvl":1,"iRty":10,"sName":"Dracolich Contract","bQuest":1,"bUpg":false,"bCoins":true,"bHouse":false,"bTemp":false,"sIcon":"iibag","iQSIndex":-1,"iCost":0,"metaValues":{},"sReqQuests":"6897","bStaff":false,"sDesc":"","iRng":10,"iStk":20000}""";
    private const string OwnedContract = """{"CharItemID":0,"bBank":false,"iQty":5,"iQtyNow":100}""";
    private const string IncenseItem = """{"bUpg":false,"iCost":0,"ItemID":57222,"sName":"Burn the Incense","bPTR":false,"bStaff":false,"iRty":10,"iQty":1,"sIcon":"iibag","iStk":2,"iDPS":0,"bHouse":false,"bCoins":false,"iQSIndex":-1,"sLink":"","iLvl":1,"iQSValue":0,"bTemp":true,"sReqQuests":"7758","iRng":10,"sType":"Quest Item","sElmt":"None","sDesc":"","metaValues":{},"sES":"None"}""";
    private const string ChestItem = """{"sElmt":"None","ItemID":8940,"iRty":12,"sLink":"","iQSValue":0,"bTemp":false,"iStk":250,"sName":"Treasure Chest","iQty":1,"bUpg":false,"iQSIndex":-1,"metaValues":{},"sES":"None","iDPS":0,"sType":"Quest Item","bPTR":false,"bStaff":false,"bCoins":true,"iCost":0,"iRng":10,"bHouse":false,"bQuest":1,"sIcon":"iibag","iLvl":1,"sReqQuests":""}""";

    private sealed class Client
    {
        private readonly DateTime _start = DateTime.UtcNow.AddMinutes(-10);
        private DateTime _now;
        public PacketCollectorEngine Engine { get; }

        public Client(IKillJournal? journal = null)
        {
            _now = _start;
            Engine = new PacketCollectorEngine { KillJournal = journal, CombatClockUtc = () => _now, PresenceClockUtc = () => _now };
            Send(0, Join);
        }

        private void At(int ms, Action work)
        {
            _now = _start.AddMilliseconds(ms);
            Engine.AtPacketTime(_now, work);
        }

        public void Send(int ms, string data) => At(ms, () => Engine.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":" + data + "}}"));
        public void Items(int ms, string command, int id, string item) => Send(ms, "{\"cmd\":\"" + command + "\",\"items\":{\"" + id + "\":" + item + "}}");
        public void Event(int ms, string item) => At(ms, () => Engine.RecordItemDropped(JsonConvert.DeserializeObject<ItemBase>(item), true, 1));
        public void Click(int ms) => At(ms, () => Engine.ProcessClientPacket("%xt%zm%getMapItem%1%7754%"));

        public void Kill(int ms, int slot = 20)
        {
            Send(ms, "{\"cmd\":\"ct\",\"m\":{\"" + slot + "\":{\"intHP\":0}}}");
            Send(ms, $$"""{"intGold":168,"intExp":0,"id":{{slot}},"cmd":"addGoldExp","typ":"m"}""");
        }

        public GameDatabase Take(int ms)
        {
            Send(ms, """{"cmd":"cb"}""");
            return Flush(ms);
        }

        public GameDatabase Flush(int ms)
        {
            GameDatabase? taken = null;
            At(ms, () => taken = Engine.TakeDeltaSnapshot());
            return taken!;
        }
    }

    private static CapturedDropStat? Drop(GameDatabase db, int item, int monster = 6030) =>
        db.Monsters.TryGetValue("id:" + monster, out var m) && m.Drops.TryGetValue(item, out var drop) ? drop : null;

    public static void Run(Action<bool, string> assert)
    {
        Console.WriteLine("49. Testing a drop told by Skua's event and by its packet...");

        void Once(CapturedDropStat? drop, int[] quests, string what) => assert(
            drop is { CreditedDropEvents: 1 } && drop.QuestGated == quests.Length > 0 && drop.RequiredQuestIds.SetEquals(quests),
            $"{what}: one drop with its quests, got {JsonConvert.SerializeObject(drop)}");

        // Alone or with the journal the PC's clients share; the event first (as Skua sends it), last, or missing.
        foreach (var shared in new[] { false, true })
            foreach (var order in new[] { "event first", "packet first", "no event" })
                foreach (var (command, id, item, quests) in new[]
                         {
                             ("addItems", Fleur, FleurItem, new[] { 10266, 10267 }), ("dropItem", Contract, ContractItem, new[] { 6897 }), ("dropItem", Chest, ChestItem, Array.Empty<int>())
                         })
                {
                    var client = new Client(shared ? new InMemoryKillJournal() : null);
                    client.Kill(1000);
                    if (order == "event first")
                        client.Event(1023, item);
                    client.Items(1023, command, id, item);
                    if (order == "packet first")
                        client.Event(1023, item);
                    Once(Drop(client.Take(60_000), id), quests, $"{command} {id}, {order}, shared {shared}");
                }

        // An item the character owns comes back without its quests, and a flush emptied the delta since they were sent.
        var owned = new Client();
        owned.Kill(1000);
        owned.Items(1015, "dropItem", Contract, ContractItem);
        owned.Take(20_000);
        owned.Kill(30_000);
        owned.Event(30_015, ContractItem);
        owned.Items(30_015, "addItems", Contract, OwnedContract);
        var again = Drop(owned.Take(60_000), Contract);
        Once(again, [6897], "An owned item");
        assert(again is { ItemName: "Dracolich Contract", MeasuredQuantity: 5, QuantitySamples: 1 }, "The amount is the packet's");

        // A flush between the event and its packet: the drop waits for the packet.
        var flushed = new Client();
        flushed.Kill(1000);
        flushed.Event(1023, FleurItem);
        var before = flushed.Flush(1023);
        flushed.Items(1023, "addItems", Fleur, FleurItem);
        assert(Drop(before, Fleur) == null, "Not before its packet");
        Once(Drop(flushed.Take(60_000), Fleur), [10266, 10267], "A flush in between");

        // The packet never comes: the event counts, at its own time, for the monster killed before it and not for the next one.
        var alone = new Client();
        alone.Kill(1000);
        alone.Event(1023, FleurItem);
        alone.Kill(3000, slot: 19);
        var aloneDb = alone.Take(60_000);
        Once(Drop(aloneDb, Fleur), [], "An event without its packet");
        assert(Drop(aloneDb, Fleur, 6029) == null && aloneDb.DropAttribution["drops:event_without_packet"] == 1, "It belongs to the kill before it, and is told apart");

        // A map item clicked right after a kill is not a drop of that monster.
        var clicked = new Client();
        clicked.Kill(1000);
        clicked.Click(1500);
        clicked.Event(1682, IncenseItem);
        clicked.Items(1682, "addItems", Incense, IncenseItem);
        var clickedDb = clicked.Take(60_000);
        assert(Drop(clickedDb, Incense) == null && clickedDb.Maps["bocklinsanctum"].MapItems[7754].GrantedItemIDs.Contains(Incense), "A map item is not a drop");

        // Two kills, two drops.
        var two = new Client();
        foreach (var at in new[] { 1000, 5000 })
        {
            two.Kill(at);
            two.Event(at + 23, FleurItem);
            two.Items(at + 23, "addItems", Fleur, FleurItem);
        }
        assert(Drop(two.Take(60_000), Fleur) is { CreditedDropEvents: 2, QuestGated: true }, "Each drop counts");
        Console.WriteLine("   OK: one drop with its quests and amount, whichever comes first; owned items, a missing packet, map items");
    }
}
