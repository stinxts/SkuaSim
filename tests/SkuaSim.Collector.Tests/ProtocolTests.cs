using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Diagnostics;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Protocol;
using SkuaSim.Collector.Storage;

/// <summary>The general protocol: registry coverage, packet origin, masking, field register, files and general parsers.</summary>
internal static class ProtocolTests
{
    // Every named case of the client's packet dispatcher (Game4000r9.swf, class Game): JSON and string commands.
    private static readonly string[] ClientJsonCommands =
    {
        "CatchResult", "DuelEX", "PVPC", "PVPE", "PVPI", "PVPQ", "PVPS", "Wheel", "acceptQuest", "addFaction", "addFriend", "addGoldExp", "addItems",
        "addLoadout", "afkGameResponse", "al", "alchComplete", "alchDone", "alchOnStart", "alchStart", "anim", "auSnap", "aura*", "aura+", "aura++",
        "aura+p", "aura-", "aura--", "balance", "bankFromInv", "bankSwapInv", "bankToInv", "buyBagSlots", "buyBankSlots", "buyHouseSlots", "buyItem",
        "buyLoadoutSlots", "callfct", "castWait", "cb", "ccqr", "changeArmorColor", "changeColor", "clearAuras", "clockTick", "cpboost", "ct",
        "dailylogin", "deleteFriend", "di", "dropItem", "enhanceItemLocal", "enhanceItemShop", "equipItem", "event", "forceAddItem", "friends",
        "friendshipChoice", "friendshipGift", "friendshipInfo", "friendshipStats", "friendshipTalk", "gMOTD", "ga", "gboost", "gc", "gd",
        "genderSwap", "getAdData", "getAdReward", "getDrop", "getQuest", "getQuests", "getQuests2", "getScrolls", "getapop", "getinfo", "gettimes",
        "gi", "gr", "guildDelete", "guildhall", "guildinv", "house", "ia", "initInventory", "initMonData", "initUserData", "initUserDatas",
        "interior", "isModerator", "levelUp", "loadBank", "loadEnhShop", "loadFactions", "loadFriendsList", "loadHairShop", "loadHouseInventory",
        "loadInventoryBig", "loadPrefs", "loadQuestStringData", "loadShop", "loadWarVars", "mailBody", "mailClaim", "mailList", "mailNew", "modinc",
        "modinfo", "monsterDrops", "moveToArea", "mtls", "pa", "pc", "pd", "pi", "playerDeath", "powerGem", "pp", "pr", "ps", "pvpbreakdown",
        "referralReward", "reloadmap", "removeItem", "removeLoadout", "repboost", "requestFriend", "sAct", "sar", "sars", "savePrefs", "seia",
        "sellItem", "setAchievement", "showAuraResult", "showQuestLink", "siau", "spellComplete", "spellOnStart", "spellWaitTimer", "stu", "turnIn",
        "turninscroll", "umsg", "unequipItem", "unwearItem", "uotls", "updateClass", "updateFriend", "updateGuild", "updateQuest", "warvalues",
        "wearItem", "wearLoadout", "who", "xpboost"
    };

    private static readonly string[] ClientStringCommands =
    {
        "Dragon Buff", "buyGSlots", "cc", "chatm", "dungeonCompleted", "dungeonMTC", "elmSwitch", "em", "emotea", "exitArea", "fbRes", "frostupdate",
        "gMOTD", "gRename", "gsupdate", "gtc", "hi", "iterator", "loginIterator", "loginMulti", "loginResponse", "logoutWarning", "moderator",
        "mtcid", "mtls", "multiLoginWarning", "mute", "mvna", "mvnb", "notify", "popup", "resTimed", "respawnMon", "server", "serverf", "spcs",
        "trap door", "unmute", "uotls", "warning", "wheel", "whisper"
    };

    public static void Run(Action<bool, string> assert, string tempDir)
    {
        var dir = Path.Combine(tempDir, "protocol");
        Directory.CreateDirectory(dir);
        Console.WriteLine("P1. Testing protocol registry coverage...");
        Coverage(assert);
        Console.WriteLine("P2. Testing the origin of packets (injected, unproven, sent, lost)...");
        Ingress(assert, dir);
        Console.WriteLine("P3. Testing protocol privacy (allowlist masking, field register, export)...");
        Privacy(assert, dir);
        Console.WriteLine("P4. Testing packet_schemas.json safety and the coverage report...");
        Files(assert, dir);
        Console.WriteLine("P5. Testing general parsers (hair shop, worn items, NPC friends, mail, map signals, message templates)...");
        General(assert);
        Console.WriteLine("   OK: protocol coverage, origin, privacy, files and general parsers");
    }

    private static void Coverage(Action<bool, string> assert)
    {
        assert(ClientJsonCommands.Length == 157 && ClientStringCommands.Length == 42, $"the client's command lists are complete ({ClientJsonCommands.Length}, {ClientStringCommands.Length})");
        var missing = ClientJsonCommands.Concat(ClientStringCommands.Select(c => "str:" + c))
            .Where(c => ProtocolRegistry.FindCommand(PacketDirection.Inbound, c) == null).ToList();
        assert(missing.Count == 0, "every command of the client has a registry rule; missing: " + string.Join(", ", missing));

        foreach (var personal in new[] { "friends", "loadBank", "loadHouseInventory", "str:whisper", "str:chatm", "str:loginResponse", "mailBody" })
            assert(ProtocolRegistry.FindCommand(PacketDirection.Inbound, personal) is { CountOnly: true }, $"{personal} is only counted");
    }

    private static string Json(string dataObj) => "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj + "}}";
    private static string Str(string dataObj) => "{\"params\":{\"type\":\"str\",\"dataObj\":" + dataObj + "}}";
    private static string RawOf(string dataObj) => "{\"t\":\"xt\",\"b\":{\"r\":-1,\"o\":" + dataObj + "}}";

    private static (JObject Doc, string Text) Save(PacketCollectorEngine engine, string path)
    {
        engine.SchemaSampler.FlushToFiles(path);
        var text = File.ReadAllText(path);
        return (JObject.Parse(text), text);
    }

    private static PacketCollectorEngine NewEngine()
    {
        var engine = new PacketCollectorEngine();
        engine.SchemaSampler.Enabled = true;
        return engine;
    }

    private static void Ingress(Action<bool, string> assert, string dir)
    {
        var at = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        // CoreBots' injected packet, and a real levelUp (both shapes from samples; the real one carries "xp").
        const string fake = """{"cmd":"levelUp","intExpToLevel":"0","intLevel":100}""";
        const string real = """{"cmd":"levelUp","intLevel":12,"intExpToLevel":3000,"xp":10}""";
        const string hair = """{"cmd":"loadHairShop","HairShopID":"7","hair":[{"HairID":"52","sName":"Bald","sFile":"hair/M/Bald.swf","sGen":"M"}]}""";

        var engine = NewEngine();
        engine.ReceiveRawMessage(RawOf(real), at);
        engine.ReceiveExtensionPacket(Json(fake), at); // injected while the real one is on its way
        engine.ReceiveExtensionPacket(Json(real), at);
        var delta = engine.TakeDeltaSnapshot();
        assert(engine.SessionInjectedPackets == 1 && delta.XpToNextLevel.GetValueOrDefault(12) == 3000, "the real levelUp is used, also with a made-up one in the middle");

        engine = NewEngine();
        engine.ReceiveExtensionPacket(Json(fake), at);
        engine.SetPlayerCombatContext(1, "Mage", level: 100); // the client itself now shows level 100
        engine.ReceiveRawMessage(RawOf(hair), at);
        engine.ReceiveExtensionPacket(Json(hair), at.AddSeconds(1));
        delta = engine.TakeDeltaSnapshot();
        assert(engine.SessionInjectedPackets == 1 && delta.XpToNextLevel.Count == 0, "a packet without a raw server message is not data");
        assert(delta.General.HairShops.Count == 1 && delta.General.HairShops[7].LastSeenUtc == at, "the packet after it is, with the time it arrived");
        var (doc, _) = Save(engine, Path.Combine(dir, "injected.json"));
        assert((long?)doc["CommandCounts"]?["injected:levelUp"] == 1 && doc["CommandCounts"]?["levelUp"] == null, "it is counted as injected");

        // A raw message in a form the matching does not know: the packet is still used.
        engine = NewEngine();
        engine.ReceiveRawMessage("{\"t\":\"xt\",\"b\":{\"o\":{\"CMD\":\"other form\"}}}", at);
        engine.ReceiveExtensionPacket(Json(hair), at);
        engine.ReceiveRawMessage(RawOf(real), at);
        engine.ReceiveExtensionPacket(Json(real), at);
        assert(engine.SessionInjectedPackets == 0 && engine.TakeDeltaSnapshot() is { General.HairShops.Count: 1, XpToNextLevel.Count: 1 }, "a real packet whose message was not matched is not discarded");

        // No raw message at all (another Skua build): different real packets pile up, then all are processed in order.
        engine = NewEngine();
        for (var i = 0; i < 30; i++)
        {
            var packet = (i % 3) switch
            {
                0 => Json(hair.Replace("\"7\"", $"\"{i + 1}\"")),
                1 => Str("""["gsupdate","-1","3"]"""),
                _ => Json("""{"cmd":"umsg","s":"The gate is open."}""")
            };
            engine.ReceiveExtensionPacket(packet, at.AddSeconds(i));
        }
        var injectedBefore = engine.SessionInjectedPackets;
        engine.ReceiveExtensionPacket(Json(fake), at.AddSeconds(31));
        engine.CloseIngress();
        delta = engine.TakeDeltaSnapshot();
        assert(injectedBefore == 0 && delta.XpToNextLevel.Count == 0, "the made-up levelUp is told apart even then");
        (doc, _) = Save(engine, Path.Combine(dir, "unverified.json"));
        assert(delta.General.HairShops.Count == 10 && (long?)doc["CommandCounts"]?["unverified:loadHairShop"] == 10 && engine.SessionInjectedPackets == 1,
            $"without raw messages nothing is lost, and everything is marked; got {delta.General.HairShops.Count} shops");

        // One script repeating one fake packet never looks like that.
        engine = NewEngine();
        for (var i = 0; i < 100; i++)
            engine.ReceiveExtensionPacket(Json(fake), at.AddSeconds(i));
        engine.CloseIngress();
        delta = engine.TakeDeltaSnapshot();
        (doc, _) = Save(engine, Path.Combine(dir, "undecided.json"));
        assert(delta.XpToNextLevel.Count == 0 && (long?)doc["CommandCounts"]?["dropped:undecided:levelUp"] == 100, "a repeated unproven packet is counted, not used");

        // What the client sends: never read beyond its name. The login line is the client's format with made-up values.
        engine = NewEngine();
        engine.ReceiveRawMessage("<msg t='sys'><body action='login' r='0'><login z='zone_master'><nick><![CDATA[SPIDER#0001~SecretHero~3.0]]></nick><pword><![CDATA[SecretToken]]></pword></login></body></msg>\n", at);
        engine.ReceiveRawMessage("%xt%zm%loginExtra%1%SecretHero%\n", at);
        engine.ReceiveRawMessage("<msg t='sys'><body action='joinOK' r='1'><pid id='0'/></body></msg>", at);
        engine.ReceiveExtensionPacket("{broken", at);
        engine.ReceiveExtensionPacket("{\"params\":{\"type\":\"json\",\"dataObj\":{}}}", at);
        engine.ReceiveRawMessage("{\"t\":\"xt\",\"b\":{\"r\":-1,\"o\":{}}}", at);
        engine.ReceiveExtensionPacket("{\"params\":{\"type\":\"json\",\"dataObj\":{}}}", at);
        var (sentDoc, sentText) = Save(engine, Path.Combine(dir, "sent.json"));
        assert(!sentText.Contains("Secret") && !sentText.Contains("SPIDER"), "nothing of a sent login is kept");
        long Count(string name) => (long?)sentDoc["CommandCounts"]?[name] ?? 0;
        assert(Count("sysxml:out:sys:login") == 1 && Count("sysxml:in:sys:joinOK") == 1 && Count("dropped:unreadable-json") == 1 && Count("dropped:no-command") >= 1,
            $"both ways are counted apart and every lost packet has its reason; got {sentDoc["CommandCounts"]}");

        assert(PacketCollectorEngine.SplitClientPacket("%xt%zm%cmd%1%tfer%%battleon-1%Enter%%").SequenceEqual(new[] { "xt", "zm", "cmd", "1", "tfer", "", "battleon-1", "Enter", "" }),
            "an empty argument keeps its place");
    }

    private static void Privacy(Action<bool, string> assert, string dir)
    {
        var engine = NewEngine();
        engine.SetPlayerCombatContext(4242, "Mage", level: 50, selfUsername: "SecretHero");
        void Send(string dataObj) => engine.ProcessExtensionPacketJson(Json(dataObj));

        // Real key sets (uotls on entering a room, addFaction, loadInventoryBig, moveToArea); identity values are made up.
        Send("""{"cmd":"uotls","unm":"SecretHero","o":{"intHP":2635,"entID":4242,"tx":0,"strFrame":"Enter","intSP":100,"showHelm":false,"entType":"p","showCloak":true,"intState":1,"strUsername":"SecretHero","intSPMax":100,"ID":58123456,"intHPMax":2635,"uoName":"secrethero","strPad":"Spawn","intMP":100,"ty":0,"intLevel":50,"intMPMax":100,"afk":false}}""");
        Send("""{"cmd":"addFaction","faction":{"iSpillRep":0,"iRank":4,"iRep":12345,"FactionID":"17","iRepToRank":9600,"sName":"Doomwood","CharFactionID":"58222333"}}""");
        Send("""{"cmd":"loadInventoryBig","bankCount":173,"items":[{"ItemID":1760,"sName":"Hashashin Armor","iQty":7654,"tPurchase":"1795223344556","iHrs":98765,"CharItemID":58999888,"_aqk":"x58999888"}],"factions":[{"iSpillRep":0,"iRank":10,"iRep":777001,"FactionID":17,"iRepToRank":0,"sName":"Doomwood","CharFactionID":58222333}],"hitems":[{"ItemID":5}]}""");
        Send("""{"cmd":"moveToArea","strMapName":"battleon","areaName":"battleon-98761","areaId":185480,"uoBranch":[{"uoName":"roomstranger","strUsername":"RoomStranger","entID":777}],"monBranch":[]}""");
        Send("""{"cmd":"ct","p":{"RoomStranger":{"intHP":500},"SecretHero":{"intHP":2000}},"m":{"1":{"intHP":10,"targets":["RoomStranger","SecretHero"]}}}""");
        // A field and a command nobody registered yet, the second one keyed by a player's name.
        Send("""{"cmd":"newBoss","RoomStranger":{"iScore":918273},"sSecret":"RoomStranger was here"}""");
        engine.ProcessExtensionPacketJson(Str("""["uotls","-1","RoomStranger","afk:true"]"""));
        engine.ProcessClientPacket("%xt%zm%cmd%1%tfer%SecretHero%battleon-98761%Enter%Spawn%");
        engine.ProcessClientPacket("%xt%zm%whisper%1%meet me at noon%RoomStranger%");
        engine.ProcessClientPacket("%xt%zm%loadShop%1%1234%");

        var (doc, text) = Save(engine, Path.Combine(dir, "privacy.json"));
        foreach (var secret in new[] { "SecretHero", "secrethero", "RoomStranger", "roomstranger", "58123456", "4242", "58222333", "58999888", "1795223344556",
                                       "98765", "7654", "777001", "12345", "98761", "185480", "918273", "meet me", "173" })
            assert(!System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![0-9A-Za-z.])" + secret + @"(?![0-9A-Za-z])"), $"'{secret}' must not be written: {System.Text.RegularExpressions.Regex.Match(text, @"(?<![0-9A-Za-z.]).{0,60}" + secret + ".{0,30}")}");
        assert((int?)doc.SelectToken("Categories.proto_uotls_self[0].Payload.o.intHP") == 2635 && text.Contains("battleon-#") && text.Contains("Hashashin Armor"),
            "the game values of the same packets are kept");
        assert(doc.SelectToken("Categories.skeleton_newBoss[0].Payload.sSecret")?.ToString() == "<str:21>", "an unknown field is its type and size");

        var fields = (JObject)doc["Fields"]!;
        var unknown = fields["in:newBoss"] as JObject;
        assert(unknown?["sSecret"]?["Types"]?["str"]?.Value<int>() == 1 && unknown["sSecret"]?["Max"]?.Type is null or JTokenType.Null, $"an unknown field is registered without its value; got {unknown}");
        assert((double?)fields["in:ct"]?["p.<key>.intHP"]?["Max"] == 2000 || (double?)fields["in:ct"]?["p.*.intHP"]?["Max"] == 2000,
            $"a map keyed by names is one field with the range of its game number; got {fields["in:ct"]}");

        // A file an older Collector wrote is cleaned when it is saved again and when it is exported.
        var legacy = new JObject
        {
            ["CommandCounts"] = new JObject { ["sysxml:sys:login"] = 4, ["sysxml:sys:joinOK"] = 2 },
            ["Categories"] = new JObject
            {
                ["proto_uotls_self"] = new JArray(new JObject { ["Command"] = "uotls", ["MapContext"] = "battleon", ["ShapeKey"] = "x",
                    ["Payload"] = JObject.Parse("""{"cmd":"uotls","unm":"<REDACTED>","o":{"ID":58123456,"entID":777,"intHP":10}}""") }),
                ["proto_str_respawnMon"] = new JArray(new JObject { ["Command"] = "respawnMon", ["MapContext"] = "battleon", ["ShapeKey"] = "y",
                    ["Payload"] = JObject.Parse("""{"cmd":"respawnMon","args":["-1","3"]}""") })
            }
        }.ToString();
        var exported = PacketSchemaSampler.RedactDocument(legacy);
        assert(!exported.Contains("58123456") && !WithoutTimes(exported).Contains("777") && PacketSchemaSampler.RedactDocument(exported) == exported, "stored samples are filtered again, and doing it twice changes nothing");
        var clean = JObject.Parse(exported);
        assert((long?)clean["CommandCounts"]?["sysxml:out:sys:login"] == 4 && (long?)clean["CommandCounts"]?["sysxml:in:sys:joinOK"] == 2 &&
               clean.SelectToken("Categories.proto_str_respawnMon[0].Payload.arg0")?.ToString() == "3", $"old counts get a direction and old arguments their names; got {exported}");

        var share = Path.Combine(dir, "share");
        Directory.CreateDirectory(share);
        var store = new GameDatabaseStore(Path.Combine(share, "gamedata.json"), Array.Empty<string>());
        store.FlushDelta(engine.TakeDeltaSnapshot());
        File.WriteAllText(Path.Combine(share, "packet_schemas.json"), legacy);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(store.ExportForSharing(Path.Combine(share, "out"))))
        {
            using var reader = new StreamReader(zip.GetEntry("packet_schemas.json")!.Open());
            assert(!reader.ReadToEnd().Contains("58123456"), "Export for Sharing filters the samples");
        }
        File.WriteAllText(Path.Combine(share, "packet_schemas.json"), "{ cut");
        using (var zip = System.IO.Compression.ZipFile.OpenRead(store.ExportForSharing(Path.Combine(share, "out2"))))
            assert(zip.GetEntry("packet_schemas.json") == null && zip.GetEntry("gamedata.json") != null, "an unreadable sample file stays out of the export");
    }

    private static void Files(Action<bool, string> assert, string dir)
    {
        var path = Path.Combine(dir, "safe", "packet_schemas.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ \"CommandCounts\": { \"ct\": 5 ");
        var sampler = new PacketSchemaSampler { Enabled = true };
        sampler.CountCommand("ct");
        sampler.ObserveFields(PacketDirection.Inbound, "ct", JObject.Parse("""{"cmd":"ct","iBrandNew":1}"""));
        var failed = false;
        try { sampler.FlushToFiles(path); } catch (Newtonsoft.Json.JsonException) { failed = true; }
        assert(failed && File.ReadAllText(path).StartsWith("{ \"CommandCounts\": { \"ct\": 5 ", StringComparison.Ordinal) && sampler.SaveProblem != null && sampler.HasUnsavedData,
            "a file that cannot be read is not replaced, and what is pending stays");
        File.WriteAllText(path, "{ \"CommandCounts\": { \"ct\": 5 } }");
        sampler.FlushToFiles(path);
        var doc = JObject.Parse(File.ReadAllText(path));
        assert((long?)doc["CommandCounts"]?["ct"] == 6 && doc["Fields"]?["in:ct"]?["iBrandNew"] != null && sampler.SaveProblem == null && !sampler.HasUnsavedData,
            "it is saved once the file can be read");

        // The periodic flush may wait for more counts; the last one of a session must not.
        sampler.CountCommand("ct");
        assert(!sampler.HasPendingFlush && sampler.HasUnsavedData, "a known command alone does not trigger a periodic write");
        sampler.FlushToFiles(path);
        assert((long?)JObject.Parse(File.ReadAllText(path))["CommandCounts"]?["ct"] == 7, "the final flush keeps the last counts");

        sampler.CountCommand("neverHeardOf");
        sampler.CountCommand("dropped:unreadable-json");
        sampler.FlushToFiles(path);
        var report = File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, PacketSchemaSampler.CoverageFileName));
        assert(sampler.LastCoverage is { NewCommands: 1, NewFields: 1 } && report.Contains("in:neverHeardOf") && report.Contains("`iBrandNew`") &&
               report.Contains("dropped:unreadable-json") && report.Contains("in:getapop"), $"the report lists what is new, lost and never seen; got {report}");

        assert(sampler.ObserveClientObject("world.cellMap", """{"Enter":{"ias":{"Secret":1}}}""") && !sampler.ObserveClientObject("world.cellMap", "null"), "a client object is registered when it has content");
        sampler.FlushToFiles(path);
        assert(!File.ReadAllText(path).Contains("Secret") && JObject.Parse(File.ReadAllText(path))["Fields"]?["in:client:world.cellMap"] != null, "its keys are registered, a map key as <key>");
    }

    /// <summary>The digits of a save time can contain any short number, so times are cut before looking for one.</summary>
    private static string WithoutTimes(string json) =>
        System.Text.RegularExpressions.Regex.Replace(json, @"\d{4}-\d\d-\d\dT[\d:.]+Z?", "<time>");

    private static void General(Action<bool, string> assert)
    {
        var engine = NewEngine();
        engine.SetPlayerCombatContext(4242, "Mage", level: 50, selfUsername: "SecretHero");
        void Send(string dataObj) => engine.ProcessExtensionPacketJson(Json(dataObj));
        Send("""{"cmd":"moveToArea","strMapName":"yulgar","areaName":"yulgar-1","uoBranch":[],"monBranch":[]}""");

        // Key sets of the loadHairShop, wearItem and unwearItem samples.
        Send("""{"cmd":"loadHairShop","HairShopID":"7","hair":[{"HairID":"52","sName":"Bald","sFile":"hair/M/Bald.swf","sGen":"M"},{"HairID":"53","sName":"Long","sFile":"hair/F/Long.swf","sGen":"F"}]}""");
        Send("""{"cmd":"wearItem","ItemID":1760,"uid":"777","sType":"Armor","msg":"","sES":"co","sFile":"Hashashin2_skin.swf","sLink":"Hashashin2","success":true}""");
        // NOT captured: the shapes read by the client's code (initUserDatas, MailHub) and by CoreDailies.cs (friendshipStats).
        Send("""{"cmd":"initUserDatas","a":[{"uid":888,"data":{"strUsername":"RoomStranger","eqp":{"he":{"ItemID":898,"sFile":"helm.swf","sLink":"Helm","sType":"Helm","sMeta":""},"ho":{"ItemID":73857,"sFile":"house.swf","sType":"House"}}}}]}""");
        Send("""{"cmd":"friendshipStats","friendships":[{"strName":"Twig","strLocation":"farm","iHearts":4,"bTalk":1,"iGifts":2}]}""");
        Send("""{"cmd":"mailList","mails":[{"id":9911,"from":"Artix","subj":"Hello","body":"Dear SecretHero","att":[{"t":"item","iid":1029,"q":3},{"t":"gold","q":5000},{"t":"odd","q":1}]}],"items":{"1029":{"ItemID":1029,"sName":"Fire Imp Tail","sType":"Cape","CharItemID":123}}}""");
        Send("""{"cmd":"umsg","s":"RoomStranger has entered the arena."}""");
        Send("""{"cmd":"umsg","s":"Unmet has opened the gate of wave 3!"}""");
        Send("""{"cmd":"umsg","s":"Unmet wants to join your party."}""");
        Send("""{"cmd":"gettimes","s":"Unmet:12:30"}""");
        engine.ProcessExtensionPacketJson(Str("""["gsupdate","-1","3"]"""));
        engine.ProcessExtensionPacketJson(Str("""["gsupdate","-1","9"]"""));
        engine.ProcessExtensionPacketJson(Str("""["dungeonMTC","-1","true","r5,Left"]"""));

        var delta = engine.TakeDeltaSnapshot();
        var general = delta.General;
        assert(engine.HasPendingChanges() || general.HasData, "general data is saved");
        assert(general.HairShops[7].Hairs is { Count: 2 } hairs && hairs[53] is { Name: "Long", Gender: "F", FileName: "hair/F/Long.swf" } && general.HairShops[7].Maps.Contains("yulgar"), "hair shop");
        assert(general.NpcFriends["twig"] is { Name: "Twig", Location: "farm" }, "an NPC with a friendship level");
        assert(general.MailAttachments.Keys.Order(StringComparer.Ordinal).SequenceEqual(new[] { "gold:0:5000", "item:1029:3" }) && delta.Items[1029].Name == "Fire Imp Tail",
            $"attachments of a known type only; got {string.Join(", ", general.MailAttachments.Keys)}");
        assert(delta.Items[1760] is { ItemGroup: "co", FileLink: "Hashashin2" } && delta.Items[898] is { ItemGroup: "he", FileName: "helm.swf" } && !delta.Items.ContainsKey(73857),
            "worn items enter the catalog, a house never");
        assert(general.MapSignals["yulgar"]["gsupdate"] is { Count: 2, Min: 3, Max: 9 } && general.MapSignals["yulgar"].ContainsKey("dungeonMTC:r5,Left"), "map signals");
        var lines = delta.ServerMessages.Values.Select(m => m.Text).ToList();
        assert(lines.Contains("<PLAYER> has entered the arena.") && lines.Contains("<PLAYER> has opened the gate of wave #!") && lines.Count == 2,
            $"umsg lines are templates without names, social lines and other commands' \"s\" are not stored; got {string.Join(" / ", lines)}");

        var json = WithoutTimes(Newtonsoft.Json.JsonConvert.SerializeObject(delta));
        foreach (var secret in new[] { "SecretHero", "RoomStranger", "Unmet", "9911", "Dear", "Hello", "iHearts", "888", "777" })
            assert(!json.Contains(secret), $"'{secret}' is not game data");

        // A worn item has no name or flags: merging it must not clear what the catalog knows.
        var target = new GameDatabase();
        target.Items[1760] = new CapturedItem { ID = 1760, Name = "Hashashin Armor", Coins = true, Upgrade = true };
        GameDatabaseStore.MergeInto(target, delta);
        GameDatabaseStore.MergeInto(target, delta);
        assert(target.Items[1760] is { Name: "Hashashin Armor", Coins: true, Upgrade: true, FileLink: "Hashashin2" }, "a worn item keeps the known name and flags");
        assert(target.General.MapSignals["yulgar"]["gsupdate"] is { Count: 4, Min: 3, Max: 9 } && target.General.HairShops.Count == 1 && target.General.MailAttachments.Count == 2, "two merges add up");
    }
}
