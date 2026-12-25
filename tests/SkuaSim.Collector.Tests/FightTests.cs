using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;

/// <summary>
/// Fight recordings. Packets are the anonymized samples of packet_schemas.json (ultranulgath 2026-11-21, ultratyndarius 2026-11-19,
/// ultradage 2026-12-18, icestormunder 2026-12-14, genesisgarden 2026-11-19) with made-up names and IDs in place of the placeholders. The masked
/// boss texts are the ones gamedata.json holds for the same animation; monsters, levels and health are its records of these maps.
/// </summary>
internal static class FightTests
{
    public const string ClientArgument = "--fight-client";

    private const string Self = "Artix Von Testa";
    private const int SelfId = 41001;
    private static readonly string[] Allies = { "Zorbak Fan", "Cysero_77", "Dilligaf", "Lady Of Tests", "Sir Nobody", "Twilly99" };
    private static readonly DateTime T0 = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);

    private const string Nulgath = """{"cmd":"moveToArea","uoBranch":<ROSTER>,"sExtra":"Level:80,NoAFK","strMapName":"ultranulgath","monBranch":[{"intHP":1000000,"intHPMax":1000000,"intMP":100,"bRed":false,"MonMapID":1,"MonID":5141,"intMPMax":100,"iLvl":100,"intState":1,"wDPS":714},{"intHP":10000000,"intHPMax":10000000,"intMP":100,"bRed":false,"MonMapID":2,"MonID":5140,"intMPMax":100,"iLvl":100,"intState":1,"wDPS":714}],"mondef":[{"strMonName":"Overfiend Blade","intLevel":100,"MonID":5141},{"strMonName":"Nulgath the Archfiend","intLevel":100,"MonID":5140}],"areaName":"ultranulgath-90210","intType":"1","areaId":48213,"monmap":[{"MonID":5141,"intRSS":-1,"bRed":false,"strFrame":"Boss","MonMapID":1},{"MonID":5140,"intRSS":-1,"bRed":false,"strFrame":"Boss","MonMapID":2}]}""";

    private const string ChargeAlly = """{"p":{"<SELF>":{"intHP":3840},"<ALLY_1>":{"intHP":5750},"<ALLY_2>":{"intHP":3200},"<ALLY_3>":{"intHP":5120}},"cmd":"ct","m":{"2":{"intHP":5716342}},"anims":[{"cInf":"m:2","fx":"m","strFrame":"Boss","msg":"Behold the power of the Abyss!","tInf":"p:<ALLY_4>","animStr":"Charge"}]}""";
    private const string ChargeSelf = """{"cmd":"ct","anims":[{"cInf":"m:2","fx":"m","strFrame":"Boss","msg":"Behold the power of the Abyss!","tInf":"p:<SELF>","animStr":"Charge"}],"p":{"<ALLY_1>":{"intHP":5750},"<ALLY_2>":{"intHP":3200},"<SELF>":{}},"m":{"1":{"intHP":579191},"2":{"intHP":2854627}},"sara":[{"iRes":1,"actionResult":{"hp":0,"cInf":"m:2","type":"cast","tInf":"p:<SELF>","ct":4000}}],"a":[{"cmd":"aura-","aura":{"nam":"Decay"},"tInf":"m:1"},{"cmd":"aura-","aura":{"nam":"Decay"},"tInf":"m:2"}]}""";
    private const string Ticks = """{"cmd":"ct","anims":[{"cInf":"m:2","fx":"m","strFrame":"Boss","msg":"Behold the power of the Abyss!","tInf":"p:<ALLY_1>","animStr":"Charge"}],"p":{"<SELF>":{"intHP":3200},"<ALLY_2>":{},"<ALLY_3>":{"intHP":5750}},"m":{"1":{"intHP":579191},"2":{"intHP":2854627}},"sara":[{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":2009,"tInf":"m:1","typ":"d"}},{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":3229,"tInf":"m:2","typ":"d"}},{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":-213,"tInf":"p:<SELF>","typ":"d"}}],"a":[{"cmd":"aura-","aura":{"nam":"Decay"},"tInf":"m:1"},{"cmd":"aura-","aura":{"nam":"Decay"},"tInf":"m:2"}]}""";
    private const string Melt = """{"sara":[{"actionResult":{"tInf":"p:<SELF>","type":"hit","hp":104,"cInf":"m:1"},"iRes":1}],"anims":[{"tInf":"p:<SELF>","animStr":"Melt","cInf":"m:1","strFrame":"Boss","fx":"w"}],"p":{"<ALLY_2>":{},"<SELF>":{"intHP":5646}},"m":{"1":{},"2":{}},"cmd":"ct","a":[{"auras":[{"nam":"Melting","passive":false,"t":"s","dur":25,"ts":1795095817231,"casterId":1,"isNew":true,"casterType":"m"}],"tInf":"p:<SELF>","cmd":"aura+","cInf":"m:1"}]}""";
    private const string BottomFeeder = """{"p":{"<SELF>":{"intHP":3420,"intMP":75,"dLeaf":75}},"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"p:<SELF>","type":"none","hp":0,"actRef":"a3"}],"actID":1}],"cmd":"ct","a":[{"tInf":"p:<SELF>","auras":[{"nam":"Bottom Feeder","ts":1795057727306,"passive":false,"t":"s","dur":3,"icon":"i,i,i,i,i,Katha3","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
    private const string Kill = """{"cmd":"ct","p":{"<ALLY_1>":{"intMP":100}},"m":{"1":{"targets":["<ALLY_1>","<ALLY_2>","<SELF>"],"intHP":0,"intMP":0,"intState":0},"2":{"targets":["<ALLY_1>","<ALLY_2>","<ALLY_3>","<SELF>"],"intHP":0,"intMP":0,"intState":0}}}""";

    // icestormunder, real shape of uotls for a player who comes into view.
    private const string Uotls = """{"cmd":"uotls","unm":"<ALLY_2>","o":{"strFrame":"Boss","intMPMax":100,"intLevel":100,"intState":1,"showHelm":true,"entID":<ALLY_2_ID>,"intSPMax":100,"intHPMax":3670,"strUsername":"<ALLY_2>","tx":517,"uoName":"<ALLY_2>","entType":"p","showCloak":true,"intSP":100,"ID":88112233,"strPad":"Spawn","intHP":3670,"afk":false,"intMP":100,"ty":391}}""";
    private const string UserDatas = """{"cmd":"initUserDatas","a":[{"data":{"iCurCP":0,"intAccessLevel":1,"intLevel":100,"iRank":10,"strUsername":"<ALLY_1>","iCP":302500,"strGender":"F","strClassName":"Legion Revenant","iUpgDays":-1,"guild":{"Name":"Secret Guild"},"eqp":{"ar":{"ItemID":48571}}},"uid":<ALLY_1_ID>}]}""";

    /// <summary>One client in a room, with a clock of its own.</summary>
    private sealed class Client
    {
        public readonly PacketCollectorEngine Engine = new();
        public readonly FightRecordingStore Store;

        public Client(string directory, bool enabled = true)
        {
            Engine.Fights = Store = new FightRecordingStore(directory) { Enabled = enabled };
            Engine.SetPlayerCombatContext(selfEntityId: SelfId, className: "ArchPaladin", level: 100, selfUsername: Self);
        }

        public static string Fill(string json)
        {
            json = json.Replace("p:<SELF>", $"p:{SelfId}").Replace("\"<SELF_ID>\"", SelfId.ToString()).Replace("<SELF>", Self)
                .Replace("<ROSTER>", JsonConvert.SerializeObject(Allies.Take(3).Select((n, i) => new { strUsername = n.ToUpperInvariant(), uoName = n.ToLowerInvariant(), entID = 70001 + i, intLevel = 90 + i, strFrame = "Enter", tx = 5 })));
            for (var i = 0; i < Allies.Length; i++)
                json = json.Replace($"p:<ALLY_{i + 1}>", $"p:{70001 + i}").Replace($"<ALLY_{i + 1}_ID>", $"{70001 + i}").Replace($"<ALLY_{i + 1}>", Allies[i]);
            return json;
        }

        public void In(double ms, string json, DateTime? start = null) => Engine.AtPacketTime((start ?? T0).AddMilliseconds(ms), () =>
            Engine.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":" + Fill(json) + "}}"));

        public void Text(double ms, params string[] parts) => Engine.AtPacketTime(T0.AddMilliseconds(ms), () =>
            Engine.ProcessExtensionPacketJObject(new JObject { ["params"] = new JObject { ["type"] = "str", ["dataObj"] = new JArray(parts.Cast<object>().ToArray()) } }));

        public void Cell(double ms, string map, string cell) => Engine.AtPacketTime(T0.AddMilliseconds(ms), () => Engine.RecordCellChange(map, cell, "Left"));

        public void Save(double ms)
        {
            Engine.AtPacketTime(T0.AddMilliseconds(ms), Engine.SettleFights);
            Store.Flush();
        }
    }

    private static string Content(string path)
    {
        using var zip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        return new StreamReader(zip, Encoding.UTF8).ReadToEnd();
    }

    private static List<FightRecording> ReadAll(string directory) =>
        FightRecordingReader.List(directory, out _).Select(f => FightRecordingReader.Read(f.Path)).ToList();

    public static void Run(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("47. Testing fight recordings (order, header, privacy, start and end, limits, several processes, damaged files, option)...");
        string New(string name) => Path.Combine(tempDir, "fights-" + name, FightRecordingStore.DirectoryName);
        WholeFight(assert, New("whole"));
        StartAndEnd(assert, New);
        Limits(assert, New);
        Damaged(assert, New("damaged"));
        Processes(assert, New("processes"));
        NotShared(assert, tempDir);
        Console.WriteLine("   OK: one file per fight, players as numbers, unknown fields only by name, places per monster and party, total size, no lock between clients");
    }

    private static void WholeFight(Action<bool, string> assert, string dir)
    {
        var c = new Client(dir);
        c.In(0, Nulgath);
        c.In(50, UserDatas);
        c.Cell(500, "ultranulgath", "Boss");
        c.Text(900, "server", "-1", "You joined \"ultranulgath-90210\"!");
        c.In(1000, """{"p":{"<ALLY_1>":{"intState":2}},"m":{"1":{"intState":2},"2":{"intState":2}},"cmd":"cb"}""");
        c.In(1010, """{"cmd":"cb","p":{"<ALLY_1>":{}},"m":{"1":{},"2":{}}}""");
        c.In(1500, ChargeAlly);
        c.In(1600, Uotls);
        c.In(2000, BottomFeeder);
        c.In(16573, ChargeSelf);
        c.Text(16574, "chatm", "-1", "zone~the password is swordfish", Allies[1]);
        c.In(16576, Ticks.Replace("\"cmd\":\"ct\"", $"\"cmd\":\"ct\",\"brandNew\":\"{Allies[0]}\",\"{Allies[2]}\":{{\"x\":1}}").Replace("\"typ\":\"d\"}}]", $"\"typ\":\"d\",\"sWho\":\"{Allies[4]}\"}}}}]"));
        c.In(17000, Melt.Replace("\"dur\":25", "\"dur\":25,\"val\":\"Commandment\"").Replace("\"animStr\":\"Melt\"", $"\"animStr\":\"Melt\",\"msg\":\"{Allies[1]}, your soul is mine, {Self}!\""));
        c.In(17100, """{"cmd":"event","args":{"zoneSet":"B"}}""");
        c.In(17200, "{\"cmd\":\"umsg\",\"s\":\"Nulgath the Archfiend is protected from massive damage!\"}");
        c.In(17300, $"{{\"cmd\":\"umsg\",\"s\":\"{Allies[5]} has joined the party\"}}");
        c.In(17350, """{"cmd":"mtls","o":"?","id":2}""");
        c.In(17400, """{"cmd":"playerDeath","monPad":12345678,"entType":"p","did":87654321,"kid":11223344,"userID":99887766}""");
        c.In(17500, """{"cmd":"addItems","items":{"5356":{"ItemID":5356,"CharItemID":987654321,"iQtyNow":424242}}}""");
        c.Text(17600, "exitArea", "-1", "70002", Allies[1]);
        c.In(20000, Kill);
        c.In(20500, """{"cmd":"umsg","s":"So this is how it ends..."}""");
        c.Store.Flush();
        assert(FightRecordingReader.List(dir, out _).Count == 0, "A fight that goes on is not on the disk");
        c.Save(21600);

        var file = FightRecordingReader.List(dir, out var unfinished).Single();
        assert(unfinished.Count == 0 && file is { MonsterId: 5140, Boss: true, PartySize: 5 } && file.StartedUtc == T0.AddSeconds(1), $"The file is named after the strongest monster, its start and its party: {file}");
        var fight = FightRecordingReader.Read(file.Path);
        assert(fight is { Format: 1, Map: "ultranulgath", Cell: "Boss", End: "killed", DurationMs: 19500, PartySize: 5, RoomPlayers: 3, MonsterId: 5140, PingMs: null } && fight.Collector == SkuaSim.Collector.CollectorInfo.Version,
            $"Header and end: {JsonConvert.SerializeObject(fight with { Events = Array.Empty<FightEvent>() })}");
        assert(fight.Monsters.SequenceEqual(new[] { new FightMonster(1, 5141, "Overfiend Blade", 100, 1000000, 1000000), new FightMonster(2, 5140, "Nulgath the Archfiend", 100, 10000000, 10000000) }), "The monsters of the cell with ID, level and health");

        var sequence = string.Join(" ", fight.Events.Select(e => $"{e.AtMs}:{e.Command}"));
        assert(sequence == "0:cb 500:ct 600:uotls 1000:ct 15573:ct 15576:ct 16000:ct 16100:event 16200:umsg 16400:playerDeath 16600:exitArea 19000:ct 19500:umsg", "Every packet of the fight in order with its time: " + sequence);
        var first = fight.Events[1].Payload;
        // p1 is the own character; others get their number as they show up, whether a packet names them by name or by ID.
        assert(JToken.DeepEquals(first, JObject.Parse("""{"p":{"p1":{"intHP":3840},"p2":{"intHP":5750},"p3":{"intHP":3200},"p4":{"intHP":5120}},"m":{"2":{"intHP":5716342}},"anims":[{"cInf":"m:2","fx":"m","strFrame":"Boss","msg":"Behold the power of the Abyss!","tInf":"p5","animStr":"Charge"}]}""")),
            "Cue, target and health as sent: " + first.ToString(Formatting.None));
        var cast = fight.Events[4].Payload;
        assert(JToken.DeepEquals(cast["sara"]![0]!["actionResult"], JObject.Parse("""{"hp":0,"cInf":"m:2","type":"cast","tInf":"p1","ct":4000}""")) && (string?)cast["a"]![1]!["aura"]!["nam"] == "Decay" && cast["p"]!["p1"] == null,
            "The announced cast, the aura that ended, and no empty state: " + cast.ToString(Formatting.None));
        assert((string?)fight.Events[5].Payload["anims"]![0]!["tInf"] == "p2", "An ally's ID and name are the same player");
        var own = fight.Events[3].Payload;
        assert((string?)own["a"]![0]!["auras"]![0]!["casterId"] == "p1" && (int?)own["p"]!["p1"]!["intMP"] == 75, "The own aura has the own number: " + own.ToString(Formatting.None));
        var melt = fight.Events[6].Payload;
        assert((int?)melt["a"]![0]!["auras"]![0]!["casterId"] == 1 && (string?)melt["a"]![0]!["auras"]![0]!["val"] == "Commandment" && (string?)melt["anims"]![0]!["msg"] == "<PLAYER>, your soul is mine, <SELF>!", "A monster caster stays its slot; names in a boss line are masked: " + melt.ToString(Formatting.None));
        assert(fight.Events[2].Payload.ToString(Formatting.None) == """{"unm":"p3","o":{"strFrame":"Boss","intMPMax":100,"intLevel":100,"intState":1,"intSPMax":100,"intHPMax":3670,"intSP":100,"strPad":"Spawn","intHP":3670,"intMP":100}}""", "uotls: " + fight.Events[2].Payload.ToString(Formatting.None));
        assert(fight.Players.Count == 5 && fight.Players[0] == new FightPlayer("p1", true, "ArchPaladin", 100, 0) && fight.Players[1] == new FightPlayer("p2", false, "Legion Revenant", 100, 10) &&
               fight.Players[2] == new FightPlayer("p3", false, "", 100, 0) && fight.Players[3].Level == 92 && fight.Players[4] == new FightPlayer("p5", false, "", 0, 0),
            "Class, level and rank as far as they were received: " + JsonConvert.SerializeObject(fight.Players));

        // Nothing personal, and an unknown field only by its name.
        var text = Content(file.Path);
        foreach (var name in Allies.Append(Self))
            foreach (var word in name.Split(' ').Where(w => w.Length > 3))
                assert(!text.Contains(word, StringComparison.OrdinalIgnoreCase), $"The name \"{word}\" is not in the file");
        var numbers = Regex.Matches(TestText.WithoutTimes(text), @"\d+").Select(m => m.Value).ToHashSet();
        foreach (var id in new[] { SelfId, 70001, 70002, 70003, 70004, 88112233, 12345678, 87654321, 11223344, 99887766, 987654321, 424242, 90210, 48213, 517, 391, 48571, 302500 })
            assert(!numbers.Contains(id.ToString()), $"The number {id} is not in the file");
        foreach (var word in new[] { "swordfish", "chatm", "Guild", "party has", "joined", "CharItemID", "iQtyNow", "addItems" })
            assert(!text.Contains(word), $"\"{word}\" is not in the file");
        assert(fight.DroppedFields.GetValueOrDefault("ct:brandNew") == 1 && fight.DroppedFields.GetValueOrDefault("ct:<key>") == 1 && fight.DroppedFields.GetValueOrDefault("ct:sara.#.actionResult.sWho") == 1 &&
               fight.DroppedFields.GetValueOrDefault("playerDeath:userID") == 1 && fight.DroppedFields.GetValueOrDefault("uotls:o.tx") == 1 && fight.DroppedFields.GetValueOrDefault("mtls:<unreadable>") == 1 && fight.DroppedFields.GetValueOrDefault("umsg:text") == 1,
            "What was left out is counted by name: " + JsonConvert.SerializeObject(fight.DroppedFields));

        // The same players fight again in another order: the numbers start over.
        c.Text(23000, "respawnMon", "-1", "1");
        c.Text(23000, "respawnMon", "-1", "2");
        c.In(24000, ChargeAlly.Replace("<ALLY_4>", "<ALLY_3>").Replace("\"<ALLY_1>\":{\"intHP\":5750},", ""));
        c.In(24500, Kill);
        c.Save(30000);
        var again = ReadAll(dir)[1];
        assert((int?)again.Events[0].Payload["p"]!["p2"]!["intHP"] == 3200 && again.Players[1].Class == "" && again.Players[3].Class == "Legion Revenant",
            "A player's number says nothing in the next fight: " + JsonConvert.SerializeObject(again.Players));

        // Two clients of the PC in one room: each writes its own view.
        var other = new Client(dir);
        other.In(0, Nulgath);
        other.Cell(500, "ultranulgath", "Boss");
        other.In(1500, ChargeAlly);
        other.In(20000, Kill);
        other.Save(22000);
        assert(FightRecordingReader.List(dir, out _).Count == 3, "Views are not merged");
    }

    // genesisgarden: ordinary monsters, two in the cell of the character and one elsewhere.
    private const string Garden = """{"cmd":"moveToArea","strMapName":"genesisgarden","areaName":"genesisgarden-7","monmap":[{"MonID":5001,"strFrame":"r5","MonMapID":8},{"MonID":5002,"strFrame":"r5","MonMapID":9},{"MonID":5003,"strFrame":"r9","MonMapID":3}],"monBranch":[{"intHP":7300,"intHPMax":7300,"MonMapID":8,"MonID":5001,"iLvl":70},{"intHP":7300,"intHPMax":7300,"MonMapID":9,"MonID":5002,"iLvl":70},{"intHP":9000,"intHPMax":9000,"MonMapID":3,"MonID":5003,"iLvl":70}],"mondef":[{"MonID":5001,"strMonName":"Undead Garde","intLevel":70},{"MonID":5002,"strMonName":"Undead Bruiser","intLevel":70},{"MonID":5003,"strMonName":"Far Away","intLevel":70}]}""";
    private const string TwoAttack = """{"sara":[{"actionResult":{"tInf":"p:<SELF>","type":"hit","hp":145,"cInf":"m:9"},"iRes":1},{"actionResult":{"tInf":"p:<SELF>","type":"dodge","hp":0,"cInf":"m:8"},"iRes":1}],"p":{"<SELF>":{"intHP":3420}},"anims":[{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:9","strFrame":"r5"},{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:8","strFrame":"r5"}],"cmd":"ct"}""";
    private const string TwoDie = """{"cmd":"ct","m":{"8":{"targets":["<SELF>"],"intHP":0,"intMP":0,"intState":0},"9":{"targets":["<SELF>"],"intHP":0,"intMP":0,"intState":0}}}""";

    private static void StartAndEnd(Action<bool, string> assert, Func<string, string> folder)
    {
        Client InGarden(string name, bool enabled = true)
        {
            var c = new Client(folder(name), enabled);
            c.In(0, Garden);
            c.Cell(100, "genesisgarden", "r5");
            return c;
        }
        Client AtNulgath(string name)
        {
            var c = new Client(folder(name));
            c.In(0, Nulgath);
            c.Cell(100, "ultranulgath", "Boss");
            c.In(1000, ChargeAlly);
            return c;
        }

        // Ordinary monsters: the first fights only, also with no save in between.
        var farm = InGarden("farm");
        for (var i = 0; i < 8; i++)
        {
            var at = 100_000 * i;
            farm.In(at + 1000, TwoAttack);
            farm.In(at + 2000, """{"cmd":"ct","sara":[{"iRes":1,"actionResult":{"tInf":"p:<ALLY_1>","type":"hit","hp":60,"cInf":"m:3"}}],"m":{"3":{"intHP":8000}}}""");
            farm.In(at + 3000, TwoDie);
            farm.In(at + 3100, """{"cmd":"ct","sara":[{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":56,"tInf":"m:8","typ":"d"}}]}""");
            farm.Text(at + 5200, "respawnMon", "-1", "8");
            farm.Text(at + 5200, "respawnMon", "-1", "9");
        }
        farm.Save(900_000);
        var farmed = ReadAll(folder("farm"));
        assert(farmed.Count(f => f.MonsterId == 5001) == FightRecordingStore.OrdinaryRecordings && farmed.Count(f => f.MonsterId == 5002) == FightRecordingStore.OrdinaryRecordings && farmed.Count == 6,
            "An ordinary monster is recorded three times, then no more: " + string.Join(", ", farmed.Select(f => f.MonsterId)));
        assert(farmed.All(f => f is { End: "killed", PartySize: 1 } && f.Events.Select(e => e.AtMs).SequenceEqual(new long[] { 0, 2000, 2100 }) && f.Monsters.Count == 2),
            "The last ticks belong to the fight, another cell's fight does not: " + JsonConvert.SerializeObject(farmed[0]));

        // A boss that went back to full health.
        var reset = AtNulgath("reset");
        reset.In(5000, """{"cmd":"mtls","o":{"intHP":10000000,"intState":1,"intMP":100},"id":2}""");
        reset.In(9000, """{"cmd":"event","args":{"zoneSet":"A"}}""");
        reset.Save(9001);
        assert(ReadAll(folder("reset")).Single() is { End: "reset", Events.Count: 2 }, "Everybody died and the boss is whole again");

        // The own character dies, returns through the first cell and goes on: one fight.
        var back = AtNulgath("back");
        back.In(2000, """{"unm":"<SELF>","cmd":"uotls","o":{"intHP":0,"intState":0}}""");
        back.Text(12000, "resTimed", "-1");
        back.Cell(12100, "ultranulgath", "Enter");
        back.In(13000, ChargeSelf);
        back.Cell(15000, "ultranulgath", "Boss");
        back.In(20000, Kill);
        // The boss comes back before the fight's tail is over: what follows is not this fight.
        back.Text(21000, "respawnMon", "-1", "2");
        back.In(21100, """{"cmd":"event","args":{"zoneSet":"A"}}""");
        back.Save(21200);
        var returned = ReadAll(folder("back")).Single();
        assert(string.Join(" ", returned.Events.Select(e => e.Command)) == "ct uotls resTimed cell ct cell ct" && returned.End == "killed" && (string?)returned.Events[3].Payload["cell"] == "Enter",
            "A death and the way back stay in the fight; the boss's next life does not: " + string.Join(" ", returned.Events.Select(e => e.Command)));

        // Nobody sees the boss any more; the room is left; packets were missed; the client closes.
        var quiet = AtNulgath("quiet");
        quiet.Save(20_000);
        assert(ReadAll(folder("quiet")).Count == 0, "A pause is not an end");
        quiet.Save(32_000);
        var left = AtNulgath("left");
        left.In(3000, Garden);
        left.Save(3001);
        var gap = AtNulgath("gap");
        gap.Engine.NotePacketsMissed();
        gap.Save(1500);
        var closed = AtNulgath("closed");
        closed.Engine.CloseSession();
        closed.Save(1500);
        foreach (var name in new[] { "quiet", "left", "gap", "closed" })
            assert(ReadAll(folder(name)).Single().End == name, $"End \"{name}\"");

        // A very long fight goes on in the next file.
        var limit = AtNulgath("limit");
        for (var minute = 0; minute <= 31; minute++)
            for (var half = 0; half < 3; half++)
                limit.In(2000 + minute * 60_000 + half * 20_000, ChargeAlly);
        limit.Engine.CloseSession();
        limit.Save(2_000_000);
        var parts = ReadAll(folder("limit"));
        assert(parts.Count == 2 && parts[0].End == "limit" && parts[1].End == "closed" && parts.Sum(p => p.Events.Count) == 1 + 32 * 3, "Nothing is lost between the two");

        // A player known by ID alone gets a name later.
        var late = AtNulgath("late");
        late.In(1100, ChargeAlly.Replace("<ALLY_4>", "<ALLY_5>"));
        late.In(1200, """{"cmd":"ct","p":{"<ALLY_5>":{"intHP":100}}}""");
        late.In(1300, UserDatas.Replace("<ALLY_1>", "<ALLY_5>").Replace("<ALLY_1_ID>", "<ALLY_5_ID>"));
        late.In(1400, UserDatas.Replace("<ALLY_1>", "<ALLY_4>").Replace("<ALLY_1_ID>", "<ALLY_4_ID>"));
        late.In(1500, ChargeAlly.Replace("<ALLY_4>", "<ALLY_5>"));
        late.In(1600, ChargeAlly);
        late.Engine.CloseSession();
        late.Save(1700);
        var linked = ReadAll(folder("late")).Single();
        string Target(int i) => (string)linked.Events[i].Payload["anims"]![0]!["tInf"]!;
        assert(Target(0) == "p5" && Target(1) == "p6" && Target(3) == "p7" && Target(4) == "p5" && linked.Players[5].SameAs == "p7" && linked.Players[4] is { SameAs: null, Class: "Legion Revenant" } && linked.Players[6].Class == "Legion Revenant",
            "One player under two numbers is said to be one: " + JsonConvert.SerializeObject(linked.Players));

        // Nothing without a fight, in a house, without knowing who the own character is, or with the option off.
        var idle = InGarden("none");
        idle.In(1000, """{"cmd":"mtls","o":{"intHP":7300,"intState":1,"intMP":100},"id":8}""");
        idle.In(2000, """{"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r5","strl":"sp_kaaa","tInf":"m:9,m:8"}],"m":{"8":{"intHP":0,"intState":0},"9":{"intHP":0,"intState":0}}}""");
        idle.Save(10_000);
        var house = new Client(folder("none"));
        house.In(0, Nulgath.Replace("\"strMapName\":\"ultranulgath\"", "\"strMapName\":\"house\"").Replace("ultranulgath-90210", "house-4242424"));
        house.Cell(100, "house", "Boss");
        house.In(1000, ChargeAlly);
        house.Engine.CloseSession();
        house.Save(5000);
        var off = InGarden("none", enabled: false);
        off.In(1000, TwoAttack);
        off.Engine.CloseSession();
        off.Save(5000);
        var turnedOff = InGarden("none");
        turnedOff.In(1000, TwoAttack);
        turnedOff.Store.Enabled = false;
        turnedOff.Save(1500);
        turnedOff.Store.Enabled = true;
        turnedOff.Engine.CloseSession();
        turnedOff.Save(5000);
        assert(!Directory.Exists(folder("none")), "No fight, a monster that did nothing, a house and the option off leave no file, not even a folder");
    }

    private static FinishedFight Fight(DateTime start, int monster, bool boss, int party, int bytes = 100) => new(start, monster, boss, party, new byte[bytes]);

    private static void Limits(Action<bool, string> assert, Func<string, string> folder)
    {
        assert(FightRecordingStore.IsBoss(65, 1200000) && FightRecordingStore.IsBoss(100, 100000) && FightRecordingStore.IsBoss(12, 14100) && !FightRecordingStore.IsBoss(70, 7300) && !FightRecordingStore.IsBoss(0, 90000) && !FightRecordingStore.IsBoss(255, 99999),
            "A boss has much health, or much for its level");

        // Places: ten per player of the party; the newest stay. Another party size has its own.
        var store = new FightRecordingStore(folder("places"));
        void Save(params FinishedFight[] fights)
        {
            foreach (var f in fights)
            {
                store.Add(f);
                store.Flush();
            }
        }
        for (var i = 0; i < 13; i++)
            Save(Fight(T0.AddMinutes(11 * i), 5545, true, 1));
        Save(Fight(T0, 5545, true, 4), Fight(T0.AddSeconds(2), 5545, true, 4));
        List<FightRecordingInfo> Of(string name, int monster, int party) => FightRecordingReader.List(folder(name), out _).Where(f => f.MonsterId == monster && f.PartySize == party).ToList();
        assert(Of("places", 5545, 1).Select(f => f.StartedUtc).SequenceEqual(Enumerable.Range(3, 10).Select(i => T0.AddMinutes(11 * i))) && Of("places", 5545, 4).Count == 2, "The ten newest of a solo boss, both views of a party");
        // With its places full a farmed boss is recorded only now and then, but every client's view of that fight counts.
        var last = T0.AddMinutes(11 * 12);
        Save(Fight(last.AddMinutes(3), 5545, true, 1), Fight(last.AddMinutes(12), 5545, true, 1), Fight(last.AddMinutes(12).AddSeconds(5), 5545, true, 1));
        assert(Of("places", 5545, 1).TakeLast(2).Select(f => f.StartedUtc).SequenceEqual(new[] { last.AddMinutes(12), last.AddMinutes(12).AddSeconds(5) }) && Of("places", 5545, 1).Count == 10 && store.Skipped == 1, "Three minutes after the last one is too soon");
        // An ordinary monster: three fights, one view each.
        Save(Enumerable.Range(0, 6).Select(i => Fight(T0.AddSeconds(40 * i), 77, false, 1 + i % 2)).ToArray());
        assert(FightRecordingReader.List(folder("places"), out _).Count(f => f.MonsterId == 77) == 3 && !store.NeedsOrdinary(77) && store.NeedsOrdinary(78), "Three of an ordinary monster, whatever the party");
        var next = new FightRecordingStore(folder("places"));
        next.Flush();
        assert(!next.NeedsOrdinary(77), "A new session knows what the folder holds");

        // Total size: the group that takes the most space gives way, a boss met once stays.
        store = new FightRecordingStore(folder("total"), totalBytes: 5000);
        Save(Fight(T0.AddDays(-30), 1, true, 7, 900));
        for (var i = 0; i < 9; i++)
            Save(Fight(T0.AddMinutes(20 * i), 2, true, 1, 1000));
        var kept = FightRecordingReader.List(folder("total"), out _);
        assert(kept.Sum(f => f.Bytes) <= 5000 && kept[0].MonsterId == 1 && kept.Count == 5 && kept[^1].StartedUtc == T0.AddMinutes(160), "The oldest fight with a rare boss outlives the farmed one: " + string.Join(", ", kept.Select(f => f.MonsterId)));

        // The folder cannot be written: the fight waits.
        var blocked = folder("blocked");
        Directory.CreateDirectory(Path.GetDirectoryName(blocked)!);
        File.WriteAllText(blocked, "a file where the folder should be");
        store = new FightRecordingStore(blocked);
        store.Add(Fight(T0, 5, true, 1));
        var failed = false;
        try { store.Flush(); } catch (IOException) { failed = true; }
        File.Delete(blocked);
        store.Flush();
        assert(failed && FightRecordingReader.List(blocked, out _).Count == 1, "A failed write is tried again");
    }

    private static void Damaged(Action<bool, string> assert, string dir)
    {
        var c = new Client(dir);
        c.In(0, Nulgath);
        c.Cell(100, "ultranulgath", "Boss");
        c.In(1000, ChargeAlly);
        c.In(2000, Kill);
        c.Save(9000);
        var good = FightRecordingReader.List(dir, out _).Single().Path;
        var bytes = File.ReadAllBytes(good);
        var text = Content(good);
        string Put(int n, byte[] content)
        {
            var path = Path.Combine(dir, $"fight_20261225-13000000{n}_5140_b_1_0000000{n}.jsonl.gz");
            File.WriteAllBytes(path, content);
            return path;
        }
        static byte[] Zip(string t)
        {
            var m = new MemoryStream();
            using (var z = new GZipStream(m, CompressionLevel.Fastest))
                z.Write(Encoding.UTF8.GetBytes(t));
            return m.ToArray();
        }
        var lines = text.TrimEnd('\n').Split('\n');
        var bad = new[]
        {
            Put(1, bytes[..(bytes.Length / 2)]), Put(2, Array.Empty<byte>()), Put(3, Encoding.UTF8.GetBytes("no gzip at all")), Put(4, Zip(string.Join('\n', lines[..^1]))),
            Put(5, Zip(text.Replace("\"format\":1", "\"format\":99"))), Put(6, Zip("{\"a\":1}\n")), Put(7, Zip(text.Replace("\"t\":1000", "\"t\":\"x\""))), Put(8, Zip(text + lines[1] + "\n"))
        };
        foreach (var path in bad)
            assert(!FightRecordingReader.TryRead(path, out var none, out var problem) && none == null && problem.StartsWith(Path.GetFileName(path), StringComparison.Ordinal), "Refused with its name and reason: " + Path.GetFileName(path));
        assert(FightRecordingReader.TryRead(good, out var read, out _) && read!.Events.Count == 2, "The good one still reads");
        FightRecordingReader.TryRead(bad[4], out _, out var newer);
        assert(newer.Contains("newer Collector"), newer);

        // What a crash leaves while writing is reported, not read, and cleaned up later.
        var leftover = good + ".tmp";
        File.WriteAllBytes(leftover, bytes[..20]);
        assert(FightRecordingReader.List(dir, out var unfinished).Count == 9 && unfinished.Single() == leftover, "An unfinished file is reported apart");
        File.SetLastWriteTimeUtc(leftover, DateTime.UtcNow.AddHours(-2));
        c.Store.Add(Fight(T0.AddDays(1), 9, true, 1));
        c.Store.Flush();
        FightRecordingReader.List(dir, out unfinished);
        assert(unfinished.Count == 0, "An old one is deleted");
    }

    private const int Clients = 5;
    private const int FightsPerClient = 12;

    /// <summary>Another process: a client that fights the same bosses and saves after each fight.</summary>
    public static void RunClient(string directory, int id, int fights)
    {
        var c = new Client(directory);
        for (var i = 0; i < fights; i++)
        {
            var at = i * 700_000d + id;
            c.In(at, Nulgath);
            c.Cell(at + 1, "ultranulgath", "Boss");
            c.In(at + 1000, ChargeAlly);
            c.In(at + 2000, ChargeSelf);
            c.In(at + 3000, Kill);
            c.Save(at + 6000);
            Console.WriteLine(i);
        }
    }

    private static void Processes(Action<bool, string> assert, string dir)
    {
        var processes = Enumerable.Range(0, Clients).Select(id =>
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in new[] { typeof(FightTests).Assembly.Location, ClientArgument, dir, id.ToString(), FightsPerClient.ToString() })
                start.ArgumentList.Add(argument);
            return Process.Start(start)!;
        }).ToList();
        foreach (var process in processes)
        {
            var errors = process.StandardError.ReadToEndAsync();
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            assert(process.ExitCode == 0 && errors.Result.Length == 0, "A client failed: " + errors.Result);
        }
        // Party of five (p1 to p5 are named in the samples): fifty places for sixty recordings. Two clients that saved last at the
        // same moment may not have seen each other's file; the next save settles it.
        var store = new FightRecordingStore(dir);
        store.Add(Fight(T0, 1, true, 1));
        store.Flush();
        var files = FightRecordingReader.List(dir, out var unfinished).Where(f => f.MonsterId == 5140).ToList();
        assert(unfinished.Count == 0 && files.Count == FightRecordingStore.BossRecordingsPerPlayer * 5, $"Clients that write and clean up at once keep to the places: {files.Count} files, {unfinished.Count} unfinished");
        assert(files.All(f => FightRecordingReader.Read(f.Path) is { End: "killed", Events.Count: 3 }), "Every file is whole");
        assert(files.Max(f => f.StartedUtc) > T0.AddMilliseconds((FightsPerClient - 1) * 700_000d), "The newest are kept");
    }

    private static void NotShared(Action<bool, string> assert, string tempDir)
    {
        var dataDir = Path.Combine(tempDir, "fights-share");
        var c = new Client(Path.Combine(dataDir, FightRecordingStore.DirectoryName));
        c.In(0, Nulgath);
        c.Cell(100, "ultranulgath", "Boss");
        c.In(1000, ChargeAlly);
        c.In(2000, Kill);
        c.Save(9000);
        var store = new GameDatabaseStore(Path.Combine(dataDir, "gamedata.json")) { MutexName = TestMutex.Name };
        store.FlushDelta(c.Engine.TakeDeltaSnapshot());
        using var zip = ZipFile.OpenRead(store.ExportForSharing(Path.Combine(dataDir, "exports")));
        assert(Directory.GetFiles(Path.Combine(dataDir, FightRecordingStore.DirectoryName)).Length == 1 && zip.Entries.All(e => e.FullName is "gamedata.json" or "packet_schemas.json" or "manifest.json"), "The export holds no recording");
    }
}
