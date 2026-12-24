using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;

/// <summary>
/// Tests of <see cref="CapturedCombatWorld"/>. Packets named "real" are anonymized samples of packet_schemas.json
/// (2026-11-19 .. 12-11) where "&lt;SELF&gt;" becomes this test's player (entity 4242, "selfname") and "&lt;ALLY_1&gt;" entity 777
/// ("allyname"). Packets named "shape" have the key names and types of a skeleton sample; their values are chosen here.
/// </summary>
internal static class CombatWorldTests
{
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    // Real moveToArea shape (wanders) with the genesisgarden spawns 8 and 9 of the combat samples and the real sExtra of ultradage.
    private const string Garden = """
        {"cmd":"moveToArea","areaId":7,"areaName":"genesisgarden-1234","strMapName":"genesisgarden","strMapFileName":"x.swf","intType":"1","sExtra":"Level:80,NoAFK",
        "uoBranch":[{"uoName":"roomguest","strUsername":"RoomGuest"}],
        "mondef":[{"strLinkage":"2022StrayEnergy","intLevel":70,"strMonFileName":"a.swf","strBehave":"walk","MonID":5256,"strMonName":"Frenzied Mana","sRace":"Elemental"},
                  {"strLinkage":"Guardcorrupt1","intLevel":70,"strMonFileName":"b.swf","strBehave":"walk","MonID":170,"strMonName":"Chaorrupted Knight","sRace":"Chaos"}],
        "monmap":[{"MonID":5256,"bRed":false,"intRSS":-1,"strFrame":"r5","MonMapID":8},{"MonID":170,"bRed":true,"intRSS":-1,"strFrame":"r5","MonMapID":9}],
        "monBranch":[{"intHP":12000,"intHPMax":12000,"intMPMax":100,"MonMapID":8,"MonID":5256,"wDPS":266,"intState":1,"iLvl":70,"intMP":100,"bRed":false,"react":[1,0]},
                     {"intHP":12000,"intHPMax":12000,"intMPMax":100,"MonMapID":9,"MonID":170,"wDPS":266,"intState":1,"iLvl":70,"intMP":100,"bRed":true}]}
        """;

    // Real, genesisgarden: m:9 hits 145 and m:8 is dodged; then 83 / 69 with an own HoT tick; then 50 / 47.
    private const string HitAndDodge = """{"sara":[{"actionResult":{"tInf":"p:<SELF>","type":"hit","hp":145,"cInf":"m:9"},"iRes":1},{"actionResult":{"tInf":"p:<SELF>","type":"dodge","hp":0,"cInf":"m:8"},"iRes":1}],"p":{"<SELF>":{"intHP":3420}},"anims":[{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:9","strFrame":"r5"},{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:8","strFrame":"r5"}],"cmd":"ct"}""";
    private const string HitsAndHot = """{"sara":[{"actionResult":{"tInf":"p:<SELF>","type":"hit","hp":83,"cInf":"m:9"},"iRes":1},{"actionResult":{"tInf":"p:<SELF>","type":"hit","hp":69,"cInf":"m:8"},"iRes":1},{"actionResult":{"tInf":"p:<SELF>","typ":"d","cInf":"p:<SELF>","hp":-83},"iRes":1}],"p":{"<SELF>":{"intHP":3351}},"anims":[{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:9","strFrame":"r5"},{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:8","strFrame":"r5"}],"cmd":"ct"}""";
    private const string TwoHits = """{"sara":[{"actionResult":{"tInf":"p:<SELF>","type":"hit","hp":50,"cInf":"m:9"},"iRes":1},{"actionResult":{"tInf":"p:<SELF>","type":"hit","hp":47,"cInf":"m:8"},"iRes":1}],"p":{"<SELF>":{"intHP":3400}},"anims":[{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:9","strFrame":"r5"},{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:8","strFrame":"r5"}],"cmd":"ct"}""";

    // Real, ultranulgath: a cast announced with ct 4000 and a message (monster ID moved to 9; <SELF> of "p" kept).
    private const string Cast = """{"cmd":"ct","anims":[{"cInf":"m:9","fx":"m","strFrame":"Boss","msg":"Behold the power of the Abyss!","tInf":"p:<SELF>","animStr":"Charge"}],"p":{"<ALLY_1>":{"intHP":5750},"<SELF>":{}},"m":{"8":{"intHP":5791},"9":{"intHP":2854}},"sara":[{"iRes":1,"actionResult":{"hp":0,"cInf":"m:9","type":"cast","tInf":"p:<SELF>","ct":4000}}]}""";

    // Real, genesisgarden: own auto attack that applies Madness (val 0.2) to both monsters.
    private const string Madness = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":854,"actRef":"aa"},{"tInf":"m:8","type":"hit","hp":218,"actRef":"aa"}],"actID":0}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r5","strl":"sp_kaaa","tInf":"m:9,m:8"}],"p":{"<SELF>":{"intState":2}},"m":{"8":{"intHP":7082,"intState":2},"9":{"intHP":5346,"intState":2}},"a":[{"tInf":"m:9","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i","casterId":"<SELF_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"m:8","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i","casterId":"<SELF_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";

    // Real, genesisgarden: Bottom Feeder on self, with dLeaf equal to intMP.
    private const string BottomFeeder = """{"p":{"<SELF>":{"intHP":3420,"intMP":75,"dLeaf":75}},"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"p:<SELF>","type":"none","hp":0,"actRef":"a3"}],"actID":1}],"cmd":"ct","a":[{"tInf":"p:<SELF>","auras":[{"nam":"Bottom Feeder","ts":1795057727306,"passive":false,"t":"s","dur":3,"icon":"i","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Assertion failed: " + message);
    }

    private static string Packet(string dataObj) =>
        "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj.Replace("p:<SELF>", "p:4242").Replace("p:<ALLY_1>", "p:777")
            .Replace("\"<SELF>\"", "\"selfname\"").Replace("\"<ALLY_1>\"", "\"allyname\"").Replace("\"<SELF_ID>\"", "4242") + "}}";

    private static string Str(params string[] parts) =>
        "{\"params\":{\"type\":\"str\",\"dataObj\":" + JsonConvert.SerializeObject(parts) + "}}";

    /// <summary>One simulated client with a clock it shares with the others.</summary>
    private sealed class Client
    {
        public readonly PacketCollectorEngine Engine;

        public Client(Func<DateTime> clock, IKillJournal? journal = null, int entityId = 4242, string name = "selfname", string className = "World Sample", bool join = true)
        {
            Engine = new PacketCollectorEngine { KillJournal = journal, CombatClockUtc = clock, PresenceClockUtc = clock, PresenceRunner = action => action() };
            Engine.SetPlayerCombatContext(selfEntityId: entityId, className: className, level: 50, maxHealth: 4500, selfUsername: name);
            if (!join)
                return;
            Send(Garden);
            Engine.RecordCellChange("genesisgarden", "r5", "Left");
        }

        public void Send(string dataObj) => Engine.ProcessExtensionPacketJson(Packet(dataObj));
        public void SendString(params string[] parts) => Engine.ProcessExtensionPacketJson(Str(parts));
        public CapturedCombatWorld Take() => Engine.TakeDeltaSnapshot().CombatWorld;
    }

    private static string Show(object? o) => JsonConvert.SerializeObject(o);

    public static void Run(string tempDir)
    {
        Console.WriteLine("26. Testing monster attacks, aura effects, skill definitions, own state, map facts and name masking...");
        Primitives();
        MonsterAttacks();
        SharedRoom();
        UnannouncedClient();
        AurasAndStats();
        ClassDefinitions();
        ClassChangeDuringLiveRead();
        OwnState();
        PairingGaps();
        PassivesAfterClassChange();
        MigrationToV10();
        MapsAndBoosts();
        GameTexts();
        RoundTrip(tempDir);
        Console.WriteLine("   OK: swings/intervals/casts, one count per hit with several clients, aura values and stat changes, definitions, state, maps, masking, merge/export");
    }

    private static void Primitives()
    {
        Assert(new long[] { -3, 0, 15, 16, 19, 20, 31, 32, 145, 3777 }.Select(WorldBins.Damage).SequenceEqual(new long[] { 0, 0, 15, 16, 16, 20, 28, 32, 128, 3584 }),
            "Damage bins: exact under 16, then four per doubling");
        for (long v = 1; v < 3_000_000; v = v * 21 / 20 + 1)
            Assert(WorldBins.Damage(v) <= v && v < WorldBins.Damage(v) * 1.25 + 1 && WorldBins.Damage(WorldBins.Damage(v)) == WorldBins.Damage(v), "A bin starts at most 20 % under its value: " + v);

        var t = new Tally(2);
        t.Add("a"); t.Add("b", 2); t.Add("c", 3); t.Add("a");
        var copy = new Tally(2);
        copy.Merge(t);
        copy.Merge(JsonConvert.DeserializeObject<Tally>(JsonConvert.SerializeObject(t))!);
        Assert(copy["a"] == 4 && copy["b"] == 4 && copy.Overflow == 6 && copy.Total == 14, $"A full tally counts what it could not keep, through JSON and merges: {Show(copy)}");
    }

    private static void MonsterAttacks()
    {
        var clock = Start;
        var c = new Client(() => clock);
        c.Send("""{"cmd":"stu","sta":{"$cai":0.5,"$tdo":0.2279}}""");
        void At(double seconds, string packet) { clock = clock.AddMilliseconds(Math.Round(seconds * 1000)); c.Send(packet); }
        At(1, HitAndDodge);
        At(2.5, HitsAndHot);
        At(0.1, HitsAndHot.Replace("83", "13")); // 100 ms later: the same swing in a second packet, but another hit
        At(2.4, TwoHits);
        At(2.5, Cast);
        At(3, TwoHits);                           // first swing after a cast: no interval for m:9, 5.5 s for m:8
        At(1, """{"cmd":"ct","m":{"9":{"intHP":0,"intState":0,"targets":["selfname","allyname"]}}}""");
        At(1, TwoHits);                           // m:9 is back before respawnMon was read: no interval
        c.Engine.RecordCellChange("genesisgarden", "r4", "Left");
        c.Engine.RecordCellChange("genesisgarden", "r5", "Left");
        At(1, TwoHits);                           // cell change: no interval for either
        At(400, TwoHits);                         // a fight left and resumed
        var world = c.Take();
        var knight = world.Monsters["id:170"];
        var mana = world.Monsters["id:5256"];
        var knightHits = knight.Hits["L41-50|Attack1,Attack2"];
        Assert(knight.Hits.Count == 2 && knightHits is { Hits: 8, Crits: 0, Misses: 0, Dodges: 0, Casts: 0, HitDamage: 145 + 83 + 13 + 250 } && knightHits.HitBins["48"] == 5,
            $"m:9: every hit under the own level band and the animation; got {Show(knight)}");
        Assert(knight.Hits["L41-50|Charge"] is { Casts: 1, Hits: 0 } && knight.CastMs["4000"] == 1, "An announced cast is no hit and keeps its time");
        Assert(mana.Hits["L41-50|Attack1,Attack2"] is { Dodges: 1, Hits: 7 } dodged && Math.Abs(dodged.DodgeChanceSum / dodged.DodgeChanceSamples - 0.2279) < 1e-9 &&
               dodged.HitsByCai["0.5"] == 7 && dodged.HitDamageByCai["0.5"] == dodged.HitDamage,
            $"m:8: the dodge is apart, with the own dodge chance and damage taken at the moment; got {Show(mana)}");
        Assert(knight.Intervals.Counts.Keys.SequenceEqual(new[] { "2500" }) && knight.Intervals["2500"] == 2 && knight.IntervalMsSum == 5000,
            $"m:9: two intervals; the cast, the death, the cell change and a 400 s gap give none; got {Show(knight.Intervals)}");
        Assert(mana.Intervals["2500"] == 2 && mana.Intervals["5500"] == 1 && mana.Intervals["2000"] == 1 && mana.Intervals.Total == 4, $"m:8 did not cast or die; got {Show(mana.Intervals)}");
        Assert(knight.AggroAtDeath["2"] == 1 && knight.AggroAlive.IsEmpty && mana.TargetsPerSwing["1"] == mana.Swings["Attack1,Attack2"], "Aggro is a number of players");

        // m:8 and m:9 in one packet: an own death then has two suspects; with one hit it has one.
        c.Send("""{"cmd":"ct","p":{"<SELF>":{"intHP":0,"intState":0}},"sara":[{"iRes":1,"actionResult":{"hp":3777,"cInf":"m:8","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":50,"cInf":"m:9","type":"hit","tInf":"p:<SELF>"}}]}""");
        c.Send("""{"cmd":"ct","p":{"<SELF>":{"intHP":0}},"sara":[{"iRes":1,"actionResult":{"hp":3777,"cInf":"m:8","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":9,"cInf":"m:9","typ":"d","tInf":"p:<ALLY_1>"}}]}""");
        world = c.Take();
        Assert(world.Monsters["id:5256"].OwnKills == 1 && world.Monsters["id:170"] is { OwnKills: 0 } other && other.OtherDotTicks["9"] == 1, "Own death with one attacker only; a DoT tick is no swing");

        // mtls (real oaklore sample keys): back to full without dying.
        clock = clock.AddSeconds(2);
        c.Send("""{"cmd":"ct","m":{"8":{"intHP":6000}}}""");
        c.Send("""{"cmd":"mtls","o":{"intHP":12000,"intState":1,"intMP":100},"id":8}""");
        c.Send("""{"cmd":"cb","p":{"<ALLY_1>":{"intState":2}},"m":{"8":{"intState":2}}}""");
        world = c.Take();
        Assert(world.Monsters["id:5256"] is { HpResets: 1 } reset && reset.States["cb:1>2"] == 1, $"HP reset and state change; got {Show(world.Monsters)}");

        c.Engine.CollectCombatDetails = false;
        c.Send(TwoHits);
        c.Send(Madness);
        Assert(c.Take().IsEmpty, "The combat option off stops all of it");
    }

    /// <summary>Two clients of the same PC in one room receive the same packets: each fact is counted once.</summary>
    private static void SharedRoom()
    {
        var clock = Start;
        var journal = new InMemoryKillJournal();
        var first = new Client(() => clock, journal);
        var second = new Client(() => clock, journal, entityId: 777, name: "allyname");
        var elsewhere = new Client(() => clock, journal, entityId: 900, name: "thirdname", join: false);
        elsewhere.Send(Garden.Replace("genesisgarden-1234", "genesisgarden-9999"));
        elsewhere.Engine.RecordCellChange("genesisgarden", "r5", "Left");
        var both = new[] { first, second };
        var onOther = TwoHits.Replace("p:<SELF>", "p:31337"); // a player none of the clients is

        void Beat(double seconds, params string[] packets)
        {
            clock = clock.AddSeconds(seconds);
            foreach (var packet in packets)
                foreach (var client in both)
                    client.Send(packet);
        }
        for (var i = 0; i < 12; i++)
            Beat(2.5, TwoHits, onOther);
        clock = clock.AddSeconds(11);
        Beat(0, """{"cmd":"ct"}""");
        var worlds = both.Select(c => c.Take()).ToList();
        long Sum(Func<MonsterCombatDetail, long> f) => worlds.Sum(w => w.Monsters.TryGetValue("id:170", out var m) ? f(m) : 0);
        Assert(Sum(m => m.Hits.Where(h => h.Key.StartsWith("L")).Sum(h => h.Value.Hits)) == 12 && first.Engine.SessionRoomFactsDropped > 0,
            $"A hit on one of the two characters is recorded by its own client only; got {Show(worlds.Select(w => w.Monsters))}");
        Assert(Sum(m => m.Hits.GetValueOrDefault("other|Attack1,Attack2")?.Hits ?? 0) == 0, "Hits on others count only while no other collector is in the room");
        var swings = worlds.Select(w => w.Monsters.TryGetValue("id:170", out var m) ? m.Intervals.Total : 0).OrderBy(n => n).ToList();
        Assert(swings[0] == 0 && swings[1] is >= 8 and <= 12 && Sum(m => m.Intervals["2500"]) == swings[1], $"One elected client records the swing intervals; got {string.Join("/", swings)}");

        // The elected one leaves: the other takes over, without the gap of the change, and is alone after the presence expired.
        var elected = string.CompareOrdinal(first.Engine.ClientToken, second.Engine.ClientToken) < 0 ? first : second;
        var stays = elected == first ? second : first;
        elected.Send(Garden.Replace("genesisgarden-1234", "genesisgarden-5555"));
        for (var i = 0; i < 40; i++)
        {
            clock = clock.AddSeconds(2.5);
            stays.Send(onOther);
        }
        var alone = stays.Take().Monsters["id:170"];
        Assert(alone.Intervals.Counts.Keys.SequenceEqual(new[] { "2500" }) && alone.Intervals.Total is >= 15 and <= 35 &&
               alone.Hits["other|Attack1,Attack2"].Hits is >= 15 and <= 35 && !alone.Hits.Keys.Any(k => k.StartsWith("L")),
            $"After the other collector left, its hits on others count; got {Show(alone)}");

        // A short visit between two renewals is still an overlap: nothing seen meanwhile is counted.
        clock = clock.AddSeconds(11);
        stays.Send(onOther);
        stays.Take();
        elected.Send(Garden);
        elected.Send(Garden.Replace("genesisgarden-1234", "genesisgarden-5555"));
        clock = clock.AddSeconds(5);
        stays.Send(onOther);
        clock = clock.AddSeconds(6);
        stays.Send("""{"cmd":"ct"}""");
        Assert(stays.Take().Monsters.Values.All(m => m.Hits.Count == 0), "A client that came and went between two renewals still counts as present");

        // Without a room name (a house or an older server) others are never counted; the own hits always are.
        var noRoom = new Client(() => clock, journal, join: false);
        noRoom.Send(Garden.Replace("\"areaName\":\"genesisgarden-1234\",", ""));
        noRoom.Engine.RecordCellChange("genesisgarden", "r5", "Left");
        for (var i = 0; i < 6; i++)
        {
            clock = clock.AddSeconds(4);
            noRoom.Send(TwoHits);
            noRoom.Send(onOther);
        }
        var unknown = noRoom.Take().Monsters["id:170"];
        Assert(unknown.Hits.Keys.SequenceEqual(new[] { "L41-50|Attack1,Attack2" }) && unknown.Intervals.IsEmpty, $"No room name = not alone and not elected; got {Show(unknown)}");

        // A busy journal loses facts about others, never own ones and never the packet.
        var busy = new Client(() => clock, new BrokenJournal());
        for (var i = 0; i < 8; i++)
        {
            clock = clock.AddSeconds(4);
            busy.Send(TwoHits);
            busy.Send(onOther);
        }
        Assert(busy.Take().Monsters["id:170"] is { } kept && kept.Intervals.IsEmpty && kept.Hits.Count == 1 && kept.Hits.Values.First().Hits == 8, "A journal that fails drops only room facts");

        // Election: no client pair ever shares a role, whatever the order of renewals.
        var rows = new List<RoomPresence>();
        RoomPresenceRules.Renew(rows, "b", "", "", "room-1", "r1", Start);
        RoomPresenceRules.Renew(rows, "a", "", "", "room-1", "r2", Start);
        var b = RoomPresenceRules.Renew(rows, "b", "room-1", "r1", "room-1", "r1", Start.AddSeconds(10));
        var a = RoomPresenceRules.Renew(rows, "a", "room-1", "r2", "room-1", "r2", Start.AddSeconds(10));
        Assert(a == new ObserverRole(false, true, true) && b == new ObserverRole(false, false, true), "One room observer; one per cell");
        Assert(!RoomPresenceRules.Renew(rows, "b", "room-1", "r1", "room-1", "r1", Start.AddSeconds(30)).Alone, "A row lives 30 s");
        Assert(RoomPresenceRules.Renew(rows, "b", "room-1", "r1", "room-1", "r1", Start.AddSeconds(41)).Alone && rows.Count == 1, "Rows expire after 30 s");
        Assert(RoomPresenceRules.Ttl > RoomPresenceRules.MaxBatchAge, "A row outlives every accepted batch");
    }

    /// <summary>A client whose announcement failed (busy journal) was invisible: the time before it is seen is not its to count.</summary>
    private static void UnannouncedClient()
    {
        var rows = new List<RoomPresence>();
        RoomPresenceRules.Renew(rows, "b", "", "", "room-1", "r1", Start);
        // "a" entered at +1 s, but its row was never written. "b" renews, sees nobody and records the room facts...
        Assert(RoomPresenceRules.Renew(rows, "b", "room-1", "r1", "room-1", "r1", Start.AddSeconds(10)).RoomElected, "The only announced client is elected");
        // ...so "a", with the lower token, must not record the same seconds when its next renewal works.
        Assert(RoomPresenceRules.Renew(rows, "a", "room-1", "r1", "room-1", "r1", Start.AddSeconds(11)) == default, "No role for the time a client was not announced");
        Assert(RoomPresenceRules.Renew(rows, "a", "room-1", "r1", "room-1", "r1", Start.AddSeconds(21)).RoomElected, "Once announced it is elected");
    }

    private sealed class BrokenJournal : IKillJournal
    {
        public T Update<T>(Func<KillJournalState, T> action) => throw new IOException("busy");
    }

    private static void AurasAndStats()
    {
        var clock = Start;
        var c = new Client(() => clock);
        c.Send(Madness);
        c.Send(Madness.Replace("\"isNew\":true,", ""));
        c.Send(BottomFeeder);
        // Real manacradle aura of a monster (casterType "m") with a category, on self.
        c.Send("""{"cmd":"ct","a":[{"tInf":"p:<SELF>","auras":[{"cat":"stun","nam":"Stunned","ts":1795060805817,"passive":false,"t":"s","dur":4,"icon":"E","casterId":9,"isNew":true,"casterType":"m"}],"cInf":"m:9","cmd":"aura+"}]}""");
        // Real PvP-free snapshot: Madness is a known aura, "Discordance" was never seen here, and the owner is not read.
        c.Send("""{"cmd":"auSnap","unm":"roomguest","au":[["Madness","some text",2.1,6,0,9],["Discordance","some text",2.1,6,0,9]]}""");
        var auras = c.Take().Auras;
        Assert(auras.Keys.SequenceEqual(new[] { "Madness@self", "Bottom Feeder@self", "Stunned@monster", "Madness@snapshot" }), $"One row per aura and caster kind; got {string.Join(", ", auras.Keys)}");
        Assert(auras["Madness@self"] is var m && m.Applied["aura+|new|monster"] == 2 && m.Applied["aura+|renew|monster"] == 2 && m.Values["0.2"] == 4 && m.Seconds["10"] == 4 && m.Visuals["t=s"] == 4,
            $"Application and renewal are apart, val and duration as sent; got {Show(m)}");
        Assert(auras["Stunned@monster"].Categories["stun"] == 1 && auras["Madness@snapshot"] is var snap && snap.Stacks["6"] == 1 && snap.Seconds["9"] == 1, "Category; snapshot stacks and duration");

        // Numeric effects (shape "skeleton_aura+p": e[] { val, typ, sta, id }).
        c.Send("""{"cmd":"ct","a":[{"cmd":"aura+","cInf":"p:<SELF>","tInf":"p:<SELF>","auras":[{"nam":"Boon","isNew":true,"stk":3,"casterType":"p","casterId":"<SELF_ID>","msgOn":"allyname and selfname shine!","e":[{"val":1.5,"typ":"*","sta":"$cao","id":1},{"val":0.1,"typ":"+","sta":"$thi","id":2},{"val":1,"typ":"a name here","sta":"$thi","id":2}]}]}],"p":{"<ALLY_1>":{"intHP":5}}}""");
        var boon = c.Take().Auras["Boon@self"];
        Assert(boon.Effects.Count == 2 && boon.Effects["$cao|*"]["1.5"] == 1 && boon.Effects["$thi|+"]["0.1"] == 1 && boon.Stacks["3"] == 1 &&
               boon.Texts.Counts.Keys.SequenceEqual(new[] { "<PLAYER> and <SELF> shine!" }), $"Effects by stat and type; the text without names; got {Show(boon)}");

        // Stat changes: real partial stu keys. $cao changes with exactly one aura near it, then with two, then with none.
        void At(double seconds, string packet) { clock = clock.AddMilliseconds(Math.Round(seconds * 1000)); c.Send(packet); }
        string Aura(string name, string extra = "\"isNew\":true") =>
            "{\"cmd\":\"ct\",\"a\":[{\"cmd\":\"aura+\",\"cInf\":\"p:<SELF>\",\"tInf\":\"p:<SELF>\",\"auras\":[{\"nam\":\"" + name + "\",\"casterType\":\"p\",\"casterId\":\"<SELF_ID>\",\"dur\":10," + extra + "}]}]}";
        static string Stu(double cao) => "{\"cmd\":\"stu\",\"sta\":{\"$cao\":" + cao.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}}";
        At(10, Stu(1));
        At(10, Aura("Boon"));
        At(0.2, Stu(1.2));
        At(10, Stu(1.2));
        At(0, Aura("Boon"));                          // applied again: no change of any stat
        At(0.1, Aura("Boon", "\"stk\":1"));           // two own changes together: nothing can be told apart
        At(0.1, Stu(1.5));
        At(10, Stu(1));                                // no aura near
        At(10, """{"cmd":"ct","a":[{"cmd":"aura-","tInf":"p:<SELF>","aura":{"nam":"Boon"}}]}""");
        At(0.3, Stu(0.8));
        At(10, """{"cmd":"ct"}""");
        At(10, """{"cmd":"ct"}""");
        var cls = c.Take().Classes["World Sample"];
        Assert(cls.StatChanges.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(new[] { "Boon@self|apply|1", "Boon@unknown|remove|1" }) &&
               cls.StatChanges["Boon@self|apply|1"] is { Observed: 1 } apply && apply.Stats["$cao"]["1>1.2"] == 1 &&
               cls.StatChanges["Boon@unknown|remove|1"].Stats["$cao"]["1>0.8"] == 1,
            $"A stat change goes to the only aura change near it; got {Show(cls)}");
        Assert(cls is { StatChangesAmbiguous: 1, StatChangesWithoutAura: 1 }, $"Several auras or none: counted, not attributed; got {cls.StatChangesAmbiguous}/{cls.StatChangesWithoutAura}");
    }

    /// <summary>A live read that a class change overtook must not bring the previous class back (real bug: one class held another's skills).</summary>
    private static void ClassChangeDuringLiveRead()
    {
        var clock = Start;
        var c = new Client(() => clock, className: "Blaze Binder");
        // Real updateClass and equipItem (oaklore, 127 ms apart), real Combustion Blaze as the new class's skill.
        const string update = """{"sDesc":"Rogues are quick-moving, deadly fighters.","uid":"<SELF_ID>","iCP":195441,"cmd":"updateClass","sClassCat":"M2","sClassName":"Rogue"}""";
        const string equip = """{"strES":"ar","sType":"Class","sFile":"BaseRogue2xx.swf","uid":"<SELF_ID>","ItemID":15652,"cmd":"equipItem","sMeta":"27","sLink":"Rogue2"}""";
        const string sAct = """{"cmd":"sAct","actions":{"active":[{"typ":"m","mp":10,"tgt":"h","dsrc":"SP1","cd":4000,"id":848,"range":808,"ref":"a1","nam":"Combustion Blaze"}]}}""";
        void Send(string packet) => c.Engine.AtPacketTime(clock, () => c.Send(packet));
        bool Read(string className, DateTime started)
        {
            var accepted = false;
            c.Engine.AtPacketTime(clock, () => accepted = c.Engine.RecordLivePlayerState(4242, className, 50, 1800, null, null, readStartedUtc: started));
            return accepted;
        }

        var started = clock;
        clock = clock.AddMilliseconds(50);
        Send(update);
        Assert(!Read("Blaze Binder", started), "A read that began before the class packet is stale");
        Assert(!Read("Blaze Binder", clock.AddMilliseconds(20)), "Between updateClass and equipItem the client still shows the old class");
        clock = clock.AddMilliseconds(127);
        Send(equip);
        clock = clock.AddMilliseconds(2100); // past the class-sync wait, so the list is taken from the packet
        Send(sAct);
        var classes = c.Engine.TakeDeltaSnapshot().Classes;
        Assert(classes.TryGetValue("Rogue", out var rogue) && rogue.Skills is { Count: 1 } && !(classes.TryGetValue("Blaze Binder", out var old) && old.Skills is { Count: > 0 }),
            $"The new class's skills are filed under the new class only; got {string.Join(", ", classes.Select(p => p.Key + ":" + (p.Value.Skills?.Count ?? 0)))}");

        clock = clock.AddMilliseconds(400);
        Assert(Read("Rogue", clock), "A read after the change that agrees with the packets is kept at once");
        clock = clock.AddSeconds(5);
        Assert(Read("Mage", clock), "Long after the last class packet the client is right (a class packet was missed)");
    }

    private static void ClassDefinitions()
    {
        var clock = Start;
        var c = new Client(() => clock, className: "Rogue");
        c.Engine.SetClassRankHint(4);
        // Real Combustion Blaze (oaklore) and the xDmg / DmgFct / hasPassives fields of the real Shackle (genesisgarden).
        const string sAct = """{"cmd":"sAct","actions":{"active":[{"desc":"Unleash explosive flames.","sArg2":"","mp":10,"tgt":"h","dsrc":"SP1","cd":4000,"id":848,"ts":0,"forceResult":"crit","range":808,"actID":-1,"lock":false,"tgtMax":3,"typ":"m","strl":"sp_ed1","isOK":true,"ref":"a1","sArg1":"","nam":"Combustion Blaze","fx":"m","auras":[{}],"anim":"Castgood","icon":"iel2,ief1","auto":false,"tgtMin":1,"damage":0.65},{"xDmg":0.2,"cd":4000,"typ":"p","id":1842,"forceResult":"crit","range":3000,"ref":"a4","DmgFct":2,"auras":[{},{},{}],"isOK":false,"damage":1.25,"nam":"Shackle","aFieldAddedTomorrow":"selfname"}],"passive":[{"id":1845,"ref":"p1","nam":"Focus","desc":"More mana.","isOK":true,"auras":[{}],"typ":"passive"}]}}""";
        c.Send(sAct);
        // Shape "skeleton_aura+p": casterType is null.
        c.Send("""{"cmd":"aura+p","tInf":"p:<SELF>","auras":[{"passive":true,"nam":"Focus","casterId":"4242","casterType":null,"e":[{"typ":"*","sta":"$cmi","val":1.1,"id":7}]}]}""");
        c.Send("""{"cmd":"aura+p","tInf":"p:<ALLY_1>","auras":[{"passive":true,"nam":"Not mine","casterId":"777","casterType":null,"e":[]}]}""");
        Assert(!c.Take().Classes.ContainsKey("Rogue"), "The definitions wait until the class is certain");
        clock = clock.AddSeconds(3);
        // Real updateClass (oaklore).
        c.Send("""{"sDesc":"Rogues are quick-moving, deadly fighters.","uid":"<SELF_ID>","iCP":195441,"cmd":"updateClass","sClassCat":"M2","aMRM":["Rogues gain mana when they:\r","-Strike an enemy in combat (more effective on crits)\r","-Dodge any attack (restores HP as well)"],"sClassName":"Rogue"}""");
        var rogue = c.Take().Classes["Rogue"];
        Assert(rogue.Skills.Count == 0 && rogue.ManaRules!.Count == 3 && rogue.ManaRules[2] == "-Dodge any attack (restores HP as well)" && rogue.Description!.StartsWith("Rogues"),
            $"Class texts; definitions from well before a class packet belong to the previous class; got {Show(rogue)}");

        c.Send(sAct);
        c.Send("""{"cmd":"aura+p","tInf":"p:<SELF>","auras":[{"passive":true,"nam":"Focus","casterId":"4242","casterType":null,"e":[{"typ":"*","sta":"$cmi","val":1.1,"id":7}]}]}""");
        clock = clock.AddSeconds(3);
        c.Send("""{"cmd":"ct"}""");
        rogue = c.Take().Classes["Rogue"];
        Assert(rogue.Skills.Keys.SequenceEqual(new[] { "a1|848", "a4|1842", "p1|1845" }), $"Actives and passives by ref and ID; got {string.Join(", ", rogue.Skills.Keys)}");
        var blaze = rogue.Skills["a1|848"];
        Assert(blaze.Fields["damage"].Value<double>() == 0.65 && blaze.Fields["forceResult"].ToString() == "crit" && blaze.Fields["dsrc"].ToString() == "SP1" && blaze.Fields["range"].Value<int>() == 808 &&
               blaze is { AuraCount: 1, MaxRankLocked: null } && blaze.MinRankUsable > 0 && rogue.Skills["a4|1842"] is { MinRankUsable: null } shackle && shackle.MaxRankLocked == blaze.MinRankUsable &&
               shackle.Fields["xDmg"].Value<double>() == 0.2 && !shackle.Fields.ContainsKey("aFieldAddedTomorrow"),
            $"Every registered field, the rank that shows the lock, and no field nobody looked at; got {Show(rogue.Skills)}");
        Assert(rogue.Passives.Keys.SequenceEqual(new[] { "Focus" }) && rogue.Passives["Focus"].Effects["$cmi|*"]["1.1"] == 1 && rogue.Passives["Focus"].MinRankSeen == blaze.MinRankUsable, "Own passives with their effects");

        // Shape "skeleton_seia".
        c.Send("""{"iRes":1,"cmd":"seia","o":{"range":808,"anim":"Salute","strl":"sp_p","fx":"m","typ":"ph","tgt":"s","mp":0,"cd":60000,"id":4411}}""");
        Assert(c.Take().Consumables["4411"].Fields["cd"].Value<int>() == 60000, "A consumable's skill");

        // Real stu (icestormarena); its tempSta gets two "$" values as collected from other gear: they keep their decimals.
        c.Send("""{"cmd":"stu","wDPS":56,"tempSta":{"Weapon":{"END":4,"$thi":0.1,"$cai":-0.25}},"sta":{"$tcr":0.296,"$cai":1,"$shb":0,"$END":54,"$INT":22,"$smb":0,"$cdi":1,"_STR":36,"_INT":9,"$WIS":31,"$cmi":0.9423,"_WIS":18,"$chi":1,"$dsh":50,"$cmo":1,"$cho":1,"$cmc":1,"$sp":44,"_END":40,"$tha":0.1181,"$thi":0.1606,"_DEX":60,"$cdo":1,"$DEX":73,"$tdo":0.3325,"$cpo":1,"$STR":49,"$LCK":85,"$cpi":1,"_LCK":18,"$ap":157,"$scm":2.615,"$cao":1}}""");
        var snapshots = c.Engine.TakeDeltaSnapshot().Classes["Rogue"].StatsByProfile.Values;
        Assert(snapshots.Any(s => s.ItemStats?["Weapon"] is { } w && w["$thi"] == 0.1 && w["$cai"] == -0.25 && w["END"] == 4), "Item stats are not rounded");
    }

    // ---- schema v10: censored intervals, implicit zero-mana casts, sar ticks, pairings (requirements 1, 3-9), potions ----

    // Real ct samples (packet_schemas.json, manacradle / sandsea, 2026-12-14), "<SELF>" = this test's player. Void Highlord Shackle (a1,
    // cost 0: the own entry has intHP and dLeaf but no intMP), Void Highlord Insolent Fools (a2, intMP 100 = the pool maximum).
    private const string Shackle = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","actRef":"a1","type":"crit","hp":4395}],"actID":1}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r6","strl":"sp_voidha1","tInf":"m:9"}],"p":{"<SELF>":{"intHP":3384,"dLeaf":100}},"m":{"9":{"intHP":6055}},"a":[{"tInf":"p:<SELF>","auras":[{"nam":"Shackled","ts":1795060600108,"passive":false,"t":"s","dur":15,"icon":"i,i,i,i,i,Voidha1","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"p:<SELF>","auras":[{"nam":"Soul Void","ts":1795060600108,"passive":false,"t":"s","dur":12,"icon":"i,i,i,i,i,Voidha1","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
    private const string InsolentFools = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"actRef":"a2","tInf":"m:10","type":"crit","hp":4570}],"actID":14}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r6","strl":"sp_voidha2","tInf":"m:10"}],"p":{"<SELF>":{"intHP":4969,"intMP":100,"intState":2,"dLeaf":100}},"m":{"10":{"intHP":9430,"intState":2}},"a":[{"tInf":"m:10","auras":[{"nam":"Congealed","ts":1795060608302,"passive":false,"t":"s","dur":6,"icon":"i,i,i,i,i,Voidha2","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"p:<SELF>","auras":[{"nam":"Insolent Fools!","ts":1795060608302,"passive":false,"t":"s","dur":3,"icon":"i,i,i,i,i,Voidha2","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
    // Real sandsea monster attack with an own DoT tick; real classhall / arcangrove "sar" packets (own and ally DoT tick on a monster).
    private const string SandseaHit = """{"anims":[{"cInf":"m:1","fx":"m","tInf":"p:<SELF>","strFrame":"Enter","animStr":"Attack1,Attack2"}],"cmd":"ct","p":{"<SELF>":{"intHP":1387}},"m":{"1":{"intHP":692}},"sara":[{"iRes":1,"actionResult":{"hp":61,"cInf":"m:1","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":51,"typ":"d","tInf":"m:1"}}],"a":[{"aura":{"nam":"Detonate"},"tInf":"m:1","cmd":"aura-"}]}""";
    private const string SarOwnTick = """{"cmd":"sar","actionResult":{"typ":"d","tInf":"m:1","hp":16,"cInf":"p:<SELF>"},"iRes":1}""";
    private const string SarAllyTick = """{"actionResult":{"hp":56,"tInf":"m:8","typ":"d","cInf":"p:<ALLY_1>"},"iRes":1,"cmd":"sar"}""";
    private const string Quiet80 = """{"p":{"<SELF>":{"intHP":4000,"intMP":80,"intState":2}},"cmd":"ct"}""";
    // Real seia sample (proto_seia, item action 303); the i1 result has the shape of the real own self-cast results (type none, hp 0).
    private const string SeiaPotion = """{"iRes":1,"o":{"mp":0,"range":301,"cd":1000,"anim":"Cheer","tgt":"s","strl":"sp_eh1","fx":"w","typ":"m","id":303},"cmd":"seia"}""";
    private const string PotionUse = """{"sarsa":[{"cInf":"p:<SELF>","actID":5,"iRes":1,"a":[{"hp":0,"type":"none","tInf":"p:<SELF>","actRef":"i1"}]}],"cmd":"ct"}""";

    private static void PairingGaps()
    {
        var clock = Start;
        var c = new Client(() => clock);
        c.Engine.SetSelfMaxMana(100);
        void At(double seconds, string packet) { clock = clock.AddMilliseconds(Math.Round(seconds * 1000)); c.Send(packet); }
        At(0, Quiet80);
        At(1, SeiaPotion);
        At(0, PotionUse);                         // potion: no intMP, only cast: an implicit zero in cast:i1
        At(1, Shackle);                           // a1 with no intMP: implicit zero in cast:a1
        At(1, InsolentFools);                     // intMP 100: censored in cast:a2 (80 -> 100, lower bound 20)
        At(0.5, InsolentFools);                   // 100 -> 100: censored 0, and Congealed is on m:10 now
        At(1, SandseaHit);                        // monster hit with Insolent Fools! on self
        At(0.1, SarOwnTick);
        At(0.1, SarAllyTick);
        At(1, TwoHitsOn("m:9"));
        At(0.2, InsolentFools.Replace("m:10", "m:9"));
        At(3, TwoHitsOn("m:9"));                  // 3 s after the first swing, Congealed on m:9
        var delta = c.Engine.TakeDeltaSnapshot();
        var cls = delta.Classes["World Sample"];
        var mana = cls.Mana;

        // G1 + G2
        var a2 = mana.ByCause["cast:a2"];
        Assert(a2.Samples == 0 && a2.CensoredSamples == 3 && a2.CensoredDeltaSum == 20 && mana.EndedAtMax == 3 && a2.CensoredHistogram!.Keys.SequenceEqual(new[] { 0, 20 }),
            $"Intervals that end at the maximum are censored in their cause (lower bound 20, then 0, 0); got {a2.CensoredSamples}/{a2.CensoredDeltaSum}/{mana.EndedAtMax}");
        var a1 = mana.ByCause["cast:a1"];
        Assert(a1 is { Samples: 1, ImplicitUnchanged: 1, Unchanged: 1, ElapsedMs: 0, Events: 1, Crits: 1 } && mana.ByCause["cast:i1"] is { ImplicitUnchanged: 1, Samples: 1, Events: 1 },
            "A cast whose packet has no own intMP files a zero delta (a1 Shackle, potion i1) with no elapsed time");
        Assert(mana.Observations == 4 && mana.ByCause["cast:a1"].ByOwnAuras!.ContainsKey("-"), "Implicit zeros are no observations; the own auras are kept");

        // G4: the own tick of a "sar" packet counts, an ally's does not.
        Assert(cls.SkillCombat.DotTicks is { Ticks: 2 } && cls.Combat.TotalDamageDealt >= 16,
            $"The real sar tick counts like a ct.sara one (sandsea 51 + classhall 16); got {cls.SkillCombat.DotTicks.Ticks}");

        // Requirement 1: skill -> own aura
        var pr = cls.Pairing!;
        Assert(pr.SkillAuras["a1>Shackled@self"].Applied == 1 && pr.SkillAuras["a1>Soul Void@self"].NewApplications == 1 &&
               pr.SkillAuras["a2>Congealed@monster"].Applied == 3 && pr.SkillAuras["a2>Insolent Fools!@self"].Applied == 3,
            $"Skill to aura pairs: {Show(pr.SkillAuras)}");
        // Requirement 3: results by target auras
        Assert(pr.ResultsByTargetAuras["a2|-"] is { Crits: 2, CritDamageSum: 9140 } && pr.ResultsByTargetAuras["a2|Congealed"] is { Crits: 1, CritDamageSum: 4570 },
            $"a2 results by the own auras on the target: {Show(pr.ResultsByTargetAuras)}");
        // Requirement 4: hit taken while Insolent Fools! was on self
        Assert(pr.TakenByOwnAuras["Insolent Fools!@self + Shackled@self + Soul Void@self"] is { Hits: 5, DamageSum: 61 + 2 * (50 + 47) },
            $"Hits taken by own aura signature: {Show(pr.TakenByOwnAuras)}");
        // Requirement 5: gap of 3 s between two swings, by the own auras on the monster
        Assert(pr.StunGaps["Congealed"].Keys.SequenceEqual(new[] { 3000 }) && pr.StunGaps["-"].Keys.SequenceEqual(new[] { 3000 }),
            $"Swing gaps by the own auras on the monster: {Show(pr.StunGaps)}");
        // Requirement 6: ordered own aura events
        Assert(pr.AuraTimeline.Count == 1 && pr.AuraTimeline[0].Contains("+Shackled;") && pr.AuraTimeline[0].IndexOf("+Shackled", StringComparison.Ordinal) < pr.AuraTimeline[0].IndexOf("+Soul Void", StringComparison.Ordinal) &&
               pr.AuraTimeline[0].Contains("+Insolent Fools!"), $"Aura timeline: {Show(pr.AuraTimeline)}");
        // Requirement 7: only "p" and "m" in every real sample, so no other kind
        Assert(pr.OtherCasterKinds.Count == 0, "No caster kind besides p: and m: in the real samples");
        // Requirement 8: damage of the previous 10 s next to each a1..a4 hit
        Assert(pr.WindowDamage["a1"].Count == 1 && pr.WindowDamage["a1"][0][0] == 0 && pr.WindowDamage["a1"][0][1] == 4395 &&
               pr.WindowDamage["a2"][0][0] == 4395 && pr.WindowDamage["a2"][1][0] == 4395 + 4570 && pr.WindowDamage["a2"][0][3] >= 1,
            $"Window damage tuples: {Show(pr.WindowDamage)}");
        // G6: potions
        Assert(pr.ConsumableUses.Count == 1 && pr.ConsumableUses["303"] == 1 && delta.CombatWorld.Consumables["303"].Samples == 1, $"Potion use per consumable: {Show(pr.ConsumableUses)}");

        // Merge: everything adds up, bounded, and survives JSON.
        var path = Path.Combine(Path.GetTempPath(), "pairing_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new GameDatabaseStore(path) { MutexName = TestMutex.Name };
            store.FlushDelta(delta);
            var second = new Client(() => clock);
            second.Engine.SetSelfMaxMana(100);
            clock = clock.AddSeconds(30);
            second.Send(Quiet80);
            clock = clock.AddSeconds(1);
            second.Send(InsolentFools);
            store.FlushDelta(second.Engine.TakeDeltaSnapshot());
            var saved = GameDatabaseStore.ReadSharedFile(path).Classes["World Sample"];
            Assert(saved.Mana.ByCause["cast:a2"].CensoredSamples >= 3 && saved.Pairing!.SkillAuras["a2>Congealed@monster"].Applied == 4 && saved.Pairing.AuraTimeline.Count == 2 &&
                   saved.Pairing.WindowDamage["a1"].Count == 1 && saved.Pairing.ConsumableUses["303"] == 1,
                "The censored counters and the pairings merge by addition and load again");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string TwoHitsOn(string monster) => TwoHits.Replace("\"cInf\":\"m:9\"", $"\"cInf\":\"{monster}\"");

    private static void MigrationToV10()
    {
        // A v9 file (its class has exact mana intervals only) migrates to v10 with every value kept and the new counters at 0; the
        // same step runs on a copy of the live data in "--migrate" (110 MB, 5 s, 0 records changed).
        var db = new GameDatabase { SchemaVersion = 9 };
        var cls = new CapturedClassProfile { Name = "Old Class" };
        cls.Mana = new CapturedManaStats { Observations = 5, EndedAtMax = 2 };
        cls.Mana.GetOrAdd("cast:a1").Record(-10, 1000, 1, 0, 0);
        db.Classes["Old Class"] = cls;
        var log = GameDatabaseMigrations.MigrateToCurrent(db, null);
        var bucket = db.Classes["Old Class"].Mana.ByCause["cast:a1"];
        Assert(db.SchemaVersion == GameDatabase.CurrentSchemaVersion && log.Count == 3 && log[0].Contains("v9->v10") && log[1].Contains("v10->v11") && bucket is { Samples: 1, DeltaSum: -10, CensoredSamples: 0, ImplicitUnchanged: 0 } &&
               db.Classes["Old Class"].Mana.EndedAtMax == 2 && db.Classes["Old Class"].Pairing == null && db.MigrationLog.Count == 3,
            "v9 -> v10 changes no record and adds the new members empty");
        var json = Newtonsoft.Json.JsonConvert.SerializeObject(db);
        Assert(!json.Contains("Censored") && !json.Contains("ImplicitUnchanged"), "Zero censored counters are not written (the file stays the same size)");
    }

    private static void PassivesAfterClassChange()
    {
        // G5: the own passive set (real proto_aura+p keys) arrives, then the class change; the passives belong to the class worn
        // after it, never to the one before. The real updateClass keys: uid, sClassCat, sClassName.
        var clock = Start;
        var c = new Client(() => clock, className: "Old Class");
        const string passives = """{"cmd":"aura+p","tInf":"p:<SELF>","auras":[{"casterId":"<REDACTED_ID>","passive":true,"e":[{"sta":"cai","typ":"+","val":-0.2,"id":217}],"casterType":null,"nam":"Restitution"},{"casterId":"<REDACTED_ID>","passive":true,"e":[{"sta":"END","typ":"*","val":2,"id":647}],"casterType":null,"nam":"Overwhelming Light"}]}""";
        c.Send("""{"cmd":"ct","p":{"<SELF>":{"intHP":3665,"intState":1}}}""");
        clock = clock.AddSeconds(1);
        c.Send(passives);
        clock = clock.AddMilliseconds(4);
        c.Send("""{"uid":"<SELF_ID>","sClassCat":"M3","cmd":"updateClass","sClassName":"New Class"}""");
        clock = clock.AddSeconds(3);
        c.Send("""{"cmd":"ct","p":{"<SELF>":{"intHP":3665,"intState":1}}}""");
        var classes = c.Engine.TakeDeltaSnapshot().Classes;
        Assert(classes.GetValueOrDefault("Old Class")?.OwnAuras.Keys.Any(k => k.StartsWith("Restitution")) != true &&
               classes["New Class"].OwnAuras.Keys.Any(k => k.StartsWith("Restitution@")) && classes["New Class"].OwnAuras.Keys.Any(k => k.StartsWith("Overwhelming Light@")),
            $"Passives before the class change are filed under the new class; got Old [{string.Join(",", classes.GetValueOrDefault("Old Class")?.OwnAuras.Keys ?? Enumerable.Empty<string>())}] New [{string.Join(",", classes["New Class"].OwnAuras.Keys)}]");
    }

    private static void OwnState()
    {
        var clock = Start;
        var c = new Client(() => clock);
        void At(double seconds, string packet) { clock = clock.AddMilliseconds(Math.Round(seconds * 1000)); c.Send(packet); }
        At(0, """{"cmd":"ct","p":{"<SELF>":{"intHP":3665,"intSP":100,"intMP":50,"intState":1}}}""");
        At(1, Madness);
        At(0.4, BottomFeeder);
        At(4, """{"cmd":"ct","p":{"<SELF>":{"intState":1}}}""");                                          // quiet
        At(1, Madness);
        At(1, """{"cmd":"ct","p":{"<SELF>":{"intState":1}},"m":{"9":{"intHP":0,"intState":0}}}""");        // its last monster died
        At(1, Madness);
        clock = clock.AddSeconds(1);
        c.Engine.RecordCellChange("genesisgarden", "r4", "Left");
        At(0.2, """{"cmd":"cb","p":{"<SELF>":{"intState":1},"<ALLY_1>":{"intState":2}}}""");               // shape "skeleton_cb"
        At(1, """{"cmd":"ct","p":{"<SELF>":{"intHP":0,"intState":0}}}""");
        At(0.1, """{"cmd":"playerDeath","entType":"m","did":9,"kid":4242,"monPad":0,"userID":4242}""");    // shape "skeleton_playerDeath"
        At(0.1, """{"cmd":"playerDeath","entType":"m","did":9,"monPad":8,"userID":777}""");
        clock = clock.AddSeconds(9.8);
        c.SendString("resTimed", "-1");
        At(1, """{"cmd":"uotls","unm":"selfname","o":{"intState":1,"intHP":4500,"strFrame":"Enter","strPad":"Spawn"}}""");
        At(1, """{"cmd":"uotls","unm":"allyname","o":{"intState":2,"strFrame":"r2","strPad":"Left"}}""");
        At(1, """{"cmd":"ct","sarsa":[{"cInf":"p:<SELF>","actID":4,"iRes":0,"a":[]}],"sara":[{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":-86,"mp":-5,"typ":"d","tInf":"p:<SELF>"}}],"p":{"<SELF>":{"dLeaf":75}}}""");
        At(1, """{"cmd":"sar","iRes":1,"actionResult":{"tInf":"p:<SELF>","typ":"d","cInf":"m:9","hp":40}}""");        // shape "skeleton_sar"
        At(1, """{"cmd":"sars","cInf":"p:<ALLY_1>","actID":3,"iRes":0,"a":[]}""");                                    // shape "skeleton_sars"
        var db = c.Engine.TakeDeltaSnapshot();
        var s = db.CombatWorld.Character;
        Assert(s.States["ct:1>2"] == 3 && s.States["ct:2>1"] == 2 && s.States["cb:2>1"] == 1 && s.States["ct:1>0"] == 1 && s.States["uotls:0>1"] == 1 && s.States.Total == 8, $"State changes by packet; got {Show(s.States)}");
        Assert(s.CombatExitMs["quiet"]["4000"] == 1 && s.CombatExitMs["kill"]["0"] == 1 && s.CombatExitMs["move"]["200"] == 1, $"How long combat lasted after the last action, kill or move; got {Show(s.CombatExitMs)}");
        Assert(s.DeathToReturnMs["10000"] == 1 && s.DeathToReturnMs.Total == 1, $"Own death to resTimed; got {Show(s.DeathToReturnMs)}");
        Assert(s.Deaths.Counts.Keys.SequenceEqual(new[] { "other|m|did=monster_map|kid=absent|monPad=monster_map", "own|m|did=monster_map|kid=self|monPad=none" }),
            $"playerDeath keeps what each ID is, never the ID; got {Show(s.Deaths)}");
        Assert(s.Leaf["with_mp_equal"] == 1 && s.Leaf["alone_equal"] == 1 && s.Stamina["100"] == 1 && s.TickMana["-5"] == 1 && s.Results["sarsa|0|empty"] == 1 && s.Results["sarsa|1|results"] == 4,
            $"dLeaf, stamina, mana of a tick, results; got {Show(s)}");
        Assert(s.LooseResults["sar|monster>self|-|d|+|iRes=1"] == 1 && s.LooseResults["sars|player|iRes=0|empty"] == 1, $"Loose results by shape; got {Show(s.LooseResults)}");
        Assert(db.Maps["genesisgarden"].Cells.ContainsKey("Enter") && !db.Maps["genesisgarden"].Cells.ContainsKey("r2"), "Own uotls position; another player's is not read");
    }

    private static void MapsAndBoosts()
    {
        var clock = Start;
        var c = new Client(() => clock);
        c.Send("""{"cmd":"event","args":{"zoneSet":"B"}}""");
        c.Send("""{"cmd":"loadWarVars","intWar1":5,"intWarTotal":70}""");                  // shape "skeleton_loadWarVars"
        clock = clock.AddSeconds(5);
        c.Send("""{"cmd":"loadWarVars","intWar1":9,"intWarTotal":60,"intWarAccount":4242}""");
        c.Send("""{"cmd":"castWait","wait":4000,"derp":true}""");                           // shape "skeleton_castWait"
        c.Send("""{"cmd":"setAchievement","field":"ia0","index":7,"value":1}""");            // shape "skeleton_setAchievement"
        c.Send("""{"cmd":"PVPA"}""");
        c.SendString("mtcid", "-1", "3", "1795060805817");
        c.SendString("dungeonCompleted", "-1");
        // Real reward of mountdoomskull (480 XP, 288 gold with 144 bonus) while a gold boost is on, and after it.
        const string reward = """{"intExp":480,"cmd":"addGoldExp","typ":"m","bonusGold":144,"intGold":288,"id":8}""";
        c.Send(reward);
        c.Send("""{"cmd":"gboost","op":"+","bShowShop":false,"iSecsLeft":3599}""");          // shape "skeleton_xpboost"
        c.Send(reward);
        c.Send("""{"cmd":"gboost","op":"-","bShowShop":false}""");
        c.Send(reward);
        c.Send("""{"cmd":"equipItem","strES":"ar","sFile":"VoidArmor.swf","uid":"<SELF_ID>","ItemID":38259,"sMeta":"1857","sLink":"VoidArmor","sType":"Class"}""");
        c.Send("""{"cmd":"equipItem","strES":"he","uid":777,"ItemID":999,"sMeta":"1"}""");
        var world = c.Take();
        var map = world.Maps["genesisgarden"];
        Assert(map.Extra.Counts.Keys.SequenceEqual(new[] { "Level:80", "NoAFK" }) && map.IntType["1"] == 1, $"sExtra as sent; got {Show(map)}");
        Assert(map.Spawns["8"] is { Red: false, Rss: -1, MaxMana: 100, React: "1,0" } && map.Spawns["9"] is { Red: true, React: null }, $"Spawn fields; got {Show(map.Spawns)}");
        Assert(world.Monsters["id:170"] is { Linkage: "Guardcorrupt1", Behave: "walk" }, "Monster definition");
        Assert(map.War.Count == 2 && map.War["intWar1"] is { Min: 5, Max: 9, Last: 9 } war && war.LastUtc.TimeOfDay == TimeSpan.Zero && map.War["intWarTotal"] is { Min: 60, Max: 70, Last: 60 },
            $"War counters, without one the registry does not know and without a time of day; got {Show(map.War)}");
        Assert(map.EventArgs["zoneSet"] == 1 && map.CastWait["4000"] == 1 && map.CastWaitDerp["True"] == 1 && map.Achievements["ia0|7"] == 1 && map is { PvpA: 1, DungeonsCompleted: 1 } && map.CellMoves["3"] == 1,
            $"Events; an achievement without its value; got {Show(map)}");
        Assert(world.Boosts["gboost"] is var boost && boost.Ops["+"] == 1 && boost.Ops["-"] == 1 && boost.BonusRatioWhileOn["1"] == 1 && boost.BonusRatioWhileOn.Total == 1 && !TestText.WithoutTimes(Show(world)).Contains("3599"),
            $"Bonus share only while the boost is on, without the time the account has left; got {Show(world.Boosts)}");
        Assert(world.ItemMeta.Count == 1 && world.ItemMeta["38259"] == "1857", "Own equipment only");

        c.Send(Garden.Replace("\"strMapName\":\"genesisgarden\"", "\"strMapName\":\"house\""));
        c.Send("""{"cmd":"castWait","wait":4000,"derp":true}""");
        Assert(c.Take().Maps.Count == 0, "Nothing about a house");
    }

    private static void GameTexts()
    {
        var clock = Start;
        var c = new Client(() => clock);
        c.Send(Cast.Replace("Behold the power of the Abyss!", "Behold, AllyName! \\\"RoomGuest\\\" and selfname fall, 300 times."));
        var db = c.Engine.TakeDeltaSnapshot();
        var message = db.Monsters["id:170"].SpecialMessages.Keys.Single();
        Assert(message == "Behold, <PLAYER>! \"<PLAYER>\" and <SELF> fall, 300 times.", $"Names of the packet, the room and the own one are masked, the rest stays; got {message}");

        // PVPE val (real: "Restorer"): a role, a monster of the map, or a placeholder.
        foreach (var val in new[] { "Restorer", "Chaorrupted Knight", "", "SomePlayer" })
            c.Send("{\"cmd\":\"PVPE\",\"team\":0,\"unm\":\"roomguest\",\"typ\":\"kill\",\"val\":\"" + val + "\"}");
        var pvp = Show(c.Engine.TakeDeltaSnapshot().Pvp);
        Assert(pvp.Contains("Restorer") && pvp.Contains("Chaorrupted Knight") && pvp.Contains("<other>") && !pvp.Contains("SomePlayer"), "An unknown PVPE value is not kept: " + pvp);
    }

    private static void RoundTrip(string tempDir)
    {
        var dir = Path.Combine(tempDir, "combatworld");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "gamedata.json");
        GameDatabase RunFight(out Client client)
        {
            var clock = Start;
            var c = client = new Client(() => clock);
            foreach (var packet in new[] { HitAndDodge, HitsAndHot, TwoHits, Cast, Madness, BottomFeeder, """{"cmd":"loadWarVars","intWar1":5,"intWarTotal":70}""",
                         """{"cmd":"seia","o":{"cd":60000,"id":4411}}""", """{"cmd":"playerDeath","entType":"m","did":9,"kid":777,"monPad":0,"userID":4242}""",
                         """{"cmd":"auSnap","unm":"roomguest","au":[["Madness","t",2.1,6,0,9]]}""" })
            {
                clock = clock.AddSeconds(2.5);
                c.Send(packet);
            }
            return c.Engine.TakeDeltaSnapshot();
        }

        // A file from before the mask: a name this collector knows leaves it on the next flush, counts add up.
        var old = new GameDatabase();
        old.Monsters["id:170"] = new CapturedMonster { ID = 170, Name = "Chaorrupted Knight" };
        old.Monsters["id:170"].SpecialMessages["Die, RoomGuest!"] = 3;
        old.Monsters["id:170"].SpecialMessages["Die, <PLAYER>!"] = 2;
        old.Monsters["id:170"].SpecialMessages["\"Kneel before a Chaorrupted Knight.\""] = 4;
        old.Monsters["id:170"].SkillEvents["charge|die, roomguest!"] = new CapturedMonsterSkillEvent { Key = "charge|die, roomguest!", Message = "Die, RoomGuest!" };
        new GameDatabaseStore(path) { MutexName = TestMutex.Name }.FlushDelta(old);
        Assert(File.ReadAllText(path).Contains("RoomGuest"), "The old file holds the name");

        var delta = RunFight(out var client);
        var one = JsonConvert.DeserializeObject<CapturedCombatWorld>(JsonConvert.SerializeObject(delta.CombatWorld))!;
        var store = new GameDatabaseStore(path) { MutexName = TestMutex.Name, GameTextMask = client.Engine.MaskGameText };
        store.FlushDelta(delta);
        store.FlushDelta(RunFight(out _));
        var messages = store.LoadCurrent().Monsters["id:170"].SpecialMessages;
        Assert(messages["Die, <PLAYER>!"] == 5 && messages["\"Kneel before a Chaorrupted Knight.\""] == 4, $"Stored texts are masked and their counts merged; got {Show(messages)}");

        var zip = store.ExportForSharing(Path.Combine(dir, "exports"));
        var imported = new GameDatabase();
        GameDatabaseStore.MergeInto(imported, GameDatabaseStore.ReadSharedFile(zip));
        var expected = new CapturedCombatWorld();
        expected.Merge(one);
        expected.Merge(one);
        foreach (var (what, db) in new[] { ("file", GameDatabaseStore.ReadSharedFile(path)), ("import", imported) })
        {
            Assert(JToken.DeepEquals(JObject.FromObject(db.CombatWorld), JObject.FromObject(expected)), $"Two runs add up exactly and survive the {what}; got {Show(db.CombatWorld)} instead of {Show(expected)}");
            Assert(db.SchemaVersion == GameDatabase.CurrentSchemaVersion && db.CombatWorld.Monsters["id:170"].Hits["L41-50|Attack1,Attack2"].Hits == 6, "Current schema; hits add up");
        }
        var text = File.ReadAllText(path);
        Assert(!Regex.IsMatch(text, "selfname|allyname|roomguest", RegexOptions.IgnoreCase) && !Regex.IsMatch(text, @"(?<![0-9.])(4242|777)(?![0-9])") && !text.Contains(client.Engine.ClientToken),
            "No player name, entity ID or client token is written");
        Assert(Regex.IsMatch(text, "\"id:170\": \\{\"Linkage\""), "A row takes one line in the indented file");

        // A file without the section (every collector up to 1.10), and one with nulls in it, load and merge.
        var without = JObject.Parse(text);
        without.Remove("CombatWorld");
        var nulls = JObject.Parse(text);
        nulls["CombatWorld"] = JObject.Parse("""{"Monsters":null,"Classes":null,"Character":null,"Maps":{"a":null}}""");
        foreach (var json in new[] { without, nulls })
        {
            var oldPath = Path.Combine(dir, "old.json");
            File.WriteAllText(oldPath, json.ToString());
            var loaded = GameDatabaseStore.ReadSharedFile(oldPath);
            GameDatabaseStore.MergeInto(loaded, RunFight(out _));
            Assert(loaded.CombatWorld.Monsters["id:170"].Hits.Count > 0, "An older or damaged section takes new data");
        }

        // Bounds: made-up keys never make the section grow past its caps.
        var big = new CapturedCombatWorld();
        for (var i = 0; i < 7000; i++)
        {
            CapturedCombatWorld flood = new();
            flood.Monsters["m" + i] = new MonsterCombatDetail();
            flood.Monsters["m0"] = new MonsterCombatDetail();
            flood.Monsters["m0"].Hits["b" + i] = new MonsterHitBucket { Hits = 1 };
            flood.Monsters["m0"].Intervals.Add("i" + i);
            flood.Auras["a" + i] = new AuraDetail();
            flood.ItemMeta["x" + i] = "1";
            flood.Character.States.Add("s" + i);
            big.Merge(flood);
        }
        Assert(big.Monsters.Count == CapturedCombatWorld.MaxMonsters && big.Auras.Count == CapturedCombatWorld.MaxAuras && big.Monsters["m0"].Hits.Count == MonsterCombatDetail.MaxHitBuckets &&
               big.Monsters["m0"].Intervals is { Counts.Count: 128, Total: 7000 } && big.Character.States.Total == 7000, "Every map and tally is bounded, and a full tally still counts");
    }
}
