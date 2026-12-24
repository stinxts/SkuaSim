using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;

/// <summary>
/// 30-41. Collector 1.16.0 and 1.16.1 / schema 11 (PLAN §3.2 item 19): the class sampler's data apart. Every combat packet is a real
/// anonymized sample of packet_schemas.json (category, map and capture time quoted); its placeholders are replaced by fixed
/// test identities: &lt;SELF&gt; = entity 4242 / name "selfname", &lt;ALLY_n&gt; = entity 77700n / name "allyn",
/// &lt;SELF_ID&gt; = 4242, &lt;REDACTED_ID&gt; = 777999, &lt;ALLY_1_ID&gt; = 777101. The moveToArea packets have the real key shape
/// of PingTests' join. Times are fixed, so every run is identical.
/// </summary>
internal static partial class SamplerTests
{
    private const string ClassName = "Sampler Class";
    private static readonly DateTime T0 = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    // ct_self_cast_avoided, 2026-12-11T02:50:15 (as PingTests, cut to its result): own aa hit 399 on m:6.
    private const string OwnHitM6 = """{"cmd":"ct","m":{"6":{"intHP":3901}},"sarsa":[{"cInf":"p:<SELF>","iRes":1,"actID":49,"a":[{"tInf":"m:6","hp":399,"actRef":"aa","type":"hit"}]}]}""";

    // ct_sarsa_sample, genesisgarden, 2026-11-19T03:08:46: own aa crit 854 on m:9 and hit 218 on m:8, plus "Madness" on both
    // monsters under the own cInf with another casterId (a pet's aura: not a third party's).
    private const string OwnAaM9M8 = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":854,"actRef":"aa"},{"tInf":"m:8","type":"hit","hp":218,"actRef":"aa"}],"actID":0}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r5","strl":"sp_kaaa","tInf":"m:9,m:8"}],"p":{"<SELF>":{"intState":2}},"m":{"8":{"intHP":7082,"intState":2},"9":{"intHP":5346,"intState":2}},"a":[{"tInf":"m:9","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i,i,i,i,i,Kathaa","casterId":"<ALLY_1_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"m:8","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i,i,i,i,i,Kathaa","casterId":"<ALLY_1_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";

    // ct_aura_monster, icestormarena, 2026-11-21T04:52:10.96: another player's "Viper's Kiss" on m:9 and its attack animation.
    private const string AllyViperM9 = """{"anims":[{"tInf":"m:9","fx":"m","animStr":"Attack4","cInf":"p:<ALLY_1>","strFrame":"r6"}],"p":{"<ALLY_2>":{"intMP":70}},"m":{"9":{"intHP":827}},"cmd":"ct","a":[{"tInf":"m:9","auras":[{"nam":"Viper's Kiss","icon":"isp1","t":"s","dur":7}],"cInf":"p:<ALLY_1>","cmd":"aura+"}]}""";

    // ct_sarsa_sample-like own proc crit 1366 on m:9 (genesisgarden, the "procAtMax" sample of the mana test).
    private const string OwnProcM9 = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":1366,"actRef":"p3"}],"actID":-1}],"cmd":"ct","p":{"<SELF>":{"intMP":100}},"m":{"9":{"intHP":3562}}}""";

    // ct_aura_monster, nightmarewar, 2026-11-19T03:56:55: own proc hit 427 on m:2 and an own aura on it.
    private const string OwnHitM2 = """{"sarsa":[{"cInf":"p:<SELF>","actID":-1,"iRes":1,"a":[{"hp":427,"type":"hit","actRef":"p10","tInf":"m:2"}]}],"cmd":"ct","anims":[{"cInf":"p:<SELF>","fx":"w","strl":"sp_ssorc1","tInf":"m:2","strFrame":"Enter"}],"p":{"<SELF>":{}},"m":{"2":{"intHP":1974}},"a":[{"cInf":"p:<SELF>","cmd":"aura+","auras":[{"nam":"Arcana's Concerto","casterType":"p","dur":22,"casterId":"<SELF_ID>","isNew":true,"icon":"i,i,i,i,i,ArcInvp1","ts":1795060615182,"t":"s","passive":false}],"tInf":"m:2"}]}""";

    // ct_aura_monster, bloodtuskwar, 2026-11-21T04:53:08.19: another player's "Castgood" on m:1, m:3, m:2 and its "Combustion Blaze" on each.
    private const string AllyBlazeM123 = """{"p":{"<ALLY_1>":{"intMP":95}},"cmd":"ct","m":{"1":{"intHP":2987},"2":{"intHP":2270},"3":{"intHP":1956}},"anims":[{"cInf":"p:<ALLY_2>","strl":"sp_ed1","fx":"m","strFrame":"r2","tInf":"m:1,m:3,m:2","animStr":"Castgood"}],"a":[{"cInf":"p:<ALLY_2>","cmd":"aura+","auras":[{"nam":"Combustion Blaze","casterType":"p","dur":4,"casterId":"<REDACTED_ID>","isNew":true,"icon":"iel2,ief1","ts":1795236788189,"t":"s","passive":false}],"tInf":"m:1"},{"cInf":"p:<ALLY_2>","cmd":"aura+","auras":[{"nam":"Combustion Blaze","casterType":"p","dur":4,"casterId":"<REDACTED_ID>","isNew":true,"icon":"iel2,ief1","ts":1795236788189,"t":"s","passive":false}],"tInf":"m:3"},{"cInf":"p:<ALLY_2>","cmd":"aura+","auras":[{"nam":"Combustion Blaze","casterType":"p","dur":4,"casterId":"<REDACTED_ID>","isNew":true,"icon":"iel2,ief1","ts":1795236788189,"t":"s","passive":false}],"tInf":"m:2"}]}""";

    // ct_sarsa_sample, icestormunder, 2026-11-21T13:08:41: another player's heal on the group and its "Refreshing Rain" on each, the own player too.
    private const string AllyRainOnSelf = """{"cmd":"ct","p":{"<ALLY_1>":{"intHP":2613},"<ALLY_2>":{"intHP":1545,"intMP":83},"<SELF>":{"intHP":2445,"intMP":65},"<ALLY_3>":{"intHP":4031}},"sarsa":[{"iRes":1,"cInf":"p:<ALLY_4>","actID":87,"a":[{"actRef":"a3","tInf":"p:<ALLY_4>","hp":-606,"type":"hit"},{"actRef":"a3","tInf":"p:<SELF>","hp":-878,"type":"crit"},{"actRef":"a3","tInf":"p:<ALLY_5>","hp":-1564,"type":"crit"},{"actRef":"a3","tInf":"p:<ALLY_6>","hp":-541,"type":"hit"}]}],"a":[{"tInf":"p:<ALLY_4>","cmd":"aura+","auras":[{"nam":"Refreshing Rain","casterId":"<REDACTED_ID>","isNew":true,"dur":10,"ts":1795266521088,"icon":"iew1","passive":false,"casterType":"p","t":"s"}],"cInf":"p:<ALLY_4>"},{"tInf":"p:<SELF>","cmd":"aura+","auras":[{"nam":"Refreshing Rain","casterId":"<REDACTED_ID>","isNew":true,"dur":10,"ts":1795266521088,"icon":"iew1","passive":false,"casterType":"p","t":"s"}],"cInf":"p:<ALLY_4>"},{"tInf":"p:<ALLY_5>","cmd":"aura+","auras":[{"nam":"Refreshing Rain","casterId":"<REDACTED_ID>","isNew":true,"dur":10,"ts":1795266521088,"icon":"iew1","passive":false,"casterType":"p","t":"s"}],"cInf":"p:<ALLY_4>"},{"tInf":"p:<ALLY_6>","cmd":"aura+","auras":[{"nam":"Refreshing Rain","casterId":"<REDACTED_ID>","isNew":true,"dur":10,"ts":1795266521088,"icon":"iew1","passive":false,"casterType":"p","t":"s"}],"cInf":"p:<ALLY_4>"}],"anims":[{"tInf":"p:<ALLY_4>,p:<SELF>,p:<ALLY_5>,p:<ALLY_6>","fx":"w","strFrame":"r2","animStr":"Cast2","cInf":"p:<ALLY_4>","strl":"sp_ei3"}]}""";

    // ct_aura_player, genesisgarden, 2026-11-19T03:08:47: the own pet buff "Bottom Feeder", own cInf, another casterId.
    private const string PetBuffOnSelf = """{"anims":[{"fx":"m","animStr":"Cast3:PetBuff","cInf":"p:<SELF>","strFrame":"r5","strl":"sp_kaa3","tInf":"p:<SELF>"}],"p":{"<SELF>":{"intHP":3420,"intMP":75,"dLeaf":75}},"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"p:<SELF>","type":"none","hp":0,"actRef":"a3"}],"actID":1}],"cmd":"ct","a":[{"tInf":"p:<SELF>","auras":[{"nam":"Bottom Feeder","ts":1795057727306,"passive":false,"t":"s","dur":3,"icon":"i,i,i,i,i,Katha3","casterId":"<ALLY_1_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";

    // ct_aura_player, manacradle, 2026-11-19T03:56:40: the own "Valiance" (20 s) on self.
    private const string OwnValiance = """{"anims":[{"strl":"sp_qchronoa2","tInf":"p:<SELF>","fx":"p","cInf":"p:<SELF>","strFrame":"r6"}],"p":{"<SELF>":{"intHP":4380,"dLeaf":100}},"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"p:<SELF>","actRef":"p9","type":"none","hp":0}],"actID":-1}],"cmd":"ct","a":[{"tInf":"p:<SELF>","auras":[{"nam":"Valiance","ts":1795060600060,"passive":false,"t":"s","dur":20,"icon":"dai2","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";

    // proto_uotls_self, classhall, 2026-12-11T02:15:02: the own HP/MP (unm redacted in the sample).
    private const string OwnUotls = """{"cmd":"uotls","unm":"<SELF>","o":{"intHP":2635,"intHPMax":2635,"intMP":100,"intMPMax":100}}""";

    // ct_aura_monster, icestormarena, 2026-11-19T03:56:43: own a1 hit 89 on m:13, own mana 79, own "Viper's Kiss" on m:13.
    private const string OwnCastA1 = """{"cmd":"ct","sarsa":[{"iRes":1,"cInf":"p:<SELF>","actID":4,"a":[{"actRef":"a1","tInf":"m:13","hp":89,"type":"hit"}]}],"anims":[{"tInf":"m:13","animStr":"Attack4","cInf":"p:<SELF>","fx":"m","strFrame":"r7"}],"p":{"<SELF>":{"intMP":79}},"m":{"13":{"intHP":748}},"a":[{"tInf":"m:13","cmd":"aura+","auras":[{"nam":"Viper's Kiss","passive":false,"casterType":"p","dur":7,"icon":"isp1","casterId":"<SELF_ID>","isNew":true,"ts":1795060603102,"t":"s"}],"cInf":"p:<SELF>"}]}""";

    // ct_aura_monster, arcangrove, 2026-11-21T05:06:35.48: a monster's crit 109 on the own player, whose HP is 1064 after it.
    private const string OwnHurt = """{"cmd":"ct","p":{"<SELF>":{"intHP":1064}},"sara":[{"actionResult":{"cInf":"m:9","type":"crit","tInf":"p:<SELF>","hp":109},"iRes":1}],"anims":[{"strFrame":"LeftBack","tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:9"}],"a":[{"cmd":"aura-","tInf":"m:9","aura":{"nam":"Scorched"}}]}""";

    // DERIVED, not a sample: no ct with an own death was kept, so this is OwnHurt with only intHP changed to 0. That a ct tells
    // it is counted (States "ct:2>0" + "ct:1>0" = 6,862 for 6,857 returns "uotls:0>1", gamedata.json 2026-12-23).
    private static readonly string OwnFallInTick = OwnHurt.Replace("1064", "0");

    // proto_uotls_self, ultradage, 2026-12-11T12:45:52: a real own death (unm redacted in the sample).
    private const string OwnDeadUotls = """{"unm":"<SELF>","cmd":"uotls","o":{"intHP":0,"intState":0}}""";

    // proto_uotls_self, frozenlair, 2026-12-11T03:30:57: the own respawn.
    private const string OwnRespawn = """{"unm":"<SELF>","o":{"intState":1,"strPad":"Spawn","intHP":2658,"strFrame":"Enter","intMP":100,"intSP":100},"cmd":"uotls"}""";

    // proto_uotls, bosschallenge, 2026-12-14T20:31:46: another player's death.
    private const string AllyDeadUotls = """{"cmd":"uotls","o":{"intState":0,"intHP":0},"unm":"<ALLY_1>"}""";

    // ct_sarsa_sample, eridanipast, 2026-11-19T03:55:42: an own crit kills m:4.
    private const string MonsterDies = """{"sarsa":[{"cInf":"p:<SELF>","actID":-1,"iRes":1,"a":[{"hp":1496,"type":"crit","tInf":"m:4","actRef":"p3"}]}],"p":{"<SELF>":{}},"m":{"4":{"intHP":0,"targets":["<SELF>"],"intState":0,"intMP":0}},"anims":[{"cInf":"p:<SELF>","fx":"w","strl":"sp_ef2","tInf":"m:4","strFrame":"r3"}],"cmd":"ct"}""";

    // proto_playerDeath, icestormunder, 2026-12-14T04:44:50 (userID redacted in the sample: here the own entity).
    private const string OwnDeath = """{"monPad":2,"entType":"m","cmd":"playerDeath","userID":4242,"did":8}""";

    // The real moveToArea key shape (PingTests): a private icestormunder room with Frost Spirit m:6.
    private static string Join(string area) =>
        """{"cmd":"moveToArea","strMapName":"icestormunder","areaName":"AREA","mondef":[{"sRace":"None","strMonName":"Frost Spirit","intLevel":255,"MonID":4019}],"monmap":[{"MonID":4019,"strFrame":"r2","MonMapID":6}],"monBranch":[{"intHP":4300,"intHPMax":4300,"iLvl":255,"wDPS":4,"MonMapID":6,"MonID":4019}]}""".Replace("AREA", area);

    private static readonly string[] ForbiddenTexts = { "selfname", "allyone", "allytwo", "777001", "777002", "777004", "777999", "777101", "SkuaSim_ClassSample", "Other.cs" };

    private static string Wrap(string data)
    {
        var text = data.Replace("<SELF_ID>", "4242").Replace("<REDACTED_ID>", "777999").Replace("<ALLY_1_ID>", "777101")
            .Replace("p:<SELF>", "p:4242").Replace("\"<SELF>\"", "\"selfname\"");
        string[] names = { "one", "two", "three", "four", "five", "six" };
        for (var i = 1; i <= 6; i++)
            text = text.Replace($"p:<ALLY_{i}>", $"p:77700{i}").Replace($"\"<ALLY_{i}>\"", $"\"ally{names[i - 1]}\"");
        return "{\"params\":{\"type\":\"json\",\"dataObj\":" + text + "}}";
    }

    /// <summary>One client: a fixed clock, the own entity 4242 "selfname" wearing <see cref="ClassName"/> at level 100.</summary>
    private sealed class Rig
    {
        public DateTime Now = T0;
        public readonly PacketCollectorEngine E;

        public Rig(string className = ClassName)
        {
            E = new PacketCollectorEngine();
            E.CombatClockUtc = () => Now;
            E.AtPacketTime(Now, () => E.SetPlayerCombatContext(selfEntityId: 4242, className: className, level: 100, maxHealth: 4500,
                selfUsername: "selfname", weaponItemId: 1066, weaponType: "Sword"));
            E.SetSelfMaxMana(100);
        }

        public void At(double seconds, string packet)
        {
            Now = Now.AddSeconds(seconds);
            E.AtPacketTime(Now, () => E.ProcessExtensionPacketJson(Wrap(packet)));
        }

        public void Raw(double seconds, string json)
        {
            Now = Now.AddSeconds(seconds);
            E.AtPacketTime(Now, () => E.ProcessExtensionPacketJson(json));
        }

        /// <summary>A read of the mark: <paramref name="phase"/> null = no variable; the stamp is <paramref name="age"/> s old.</summary>
        public void Mark(double seconds, string? phase, string step = "", double age = 0, bool running = true, string? script = "SkuaSim_ClassSample.cs", int players = 1)
        {
            Now = Now.AddSeconds(seconds);
            var raw = phase == null ? null : Text(phase, step, age);
            E.AtPacketTime(Now, () => E.NoteSamplerMark(raw, running, script, players));
        }

        public string Text(string phase, string step = "", double age = 0) =>
            string.Create(CultureInfo.InvariantCulture, $"1|{phase}|{step}|{new DateTimeOffset(Now.AddSeconds(-age)).ToUnixTimeMilliseconds()}");

        public void RawMark(double seconds, string? raw, bool running = true, string? script = "SkuaSim_ClassSample.cs")
        {
            Now = Now.AddSeconds(seconds);
            E.AtPacketTime(Now, () => E.NoteSamplerMark(raw, running, script, 1));
        }

        public GameDatabase Take()
        {
            GameDatabase snapshot = null!;
            E.AtPacketTime(Now, () => snapshot = E.TakeDeltaSnapshot());
            return snapshot;
        }
    }

    private static long Hits(CapturedClassProfile? p, string actRef = "aa") =>
        p?.SkillCombat?.ByActRef.TryGetValue(actRef, out var s) == true ? s.Hits + s.Crits : 0;

    private static CapturedClassProfile? Phase(GameDatabase db, string phase) =>
        db.Classes.TryGetValue(ClassName, out var c) && c.SamplerByPhase?.TryGetValue(phase, out var p) == true ? p : null;

    private static readonly List<string> Serialized = new();

    private static GameDatabase Keep(GameDatabase db)
    {
        Serialized.Add(JsonConvert.SerializeObject(db));
        return db;
    }

    public static void Run(Action<bool, string> assert, string tempDir)
    {
        Routing(assert);
        StaleAndRejected(assert);
        PhaseChange(assert);
        Mana(assert);
        SelfChecks(assert);
        OutsideTheSampler(assert);
        MergeAndMigration(assert, tempDir);
        Privacy(assert);
        Determinism(assert);
        Census(assert, tempDir);
        OwnDeaths(assert);
        PrivateRooms(assert);
        SoloRespawn(assert);
        SoloInterrupted(assert);
        SoloAttacks(assert);
        SoloMigration(assert, tempDir);
        SoloMerge(assert, tempDir);
    }

    // ------------------------------------------------------------------ 30

    private static void Routing(Action<bool, string> assert)
    {
        Console.WriteLine("30. Testing the class sampler mark: routing, the 2 s boundary and the double flush (each result exactly once per sink)...");
        var r = new Rig();
        r.At(0, Join("icestormunder-123456"));
        r.At(1, OwnHitM6);              // no mark: the totals only
        r.Mark(1, "solo");              // the mark turns on (t = 2 s)
        r.At(1, OwnHitM6);              // t = 3 s: inside the boundary, a boundary result
        r.At(2, OwnHitM6);              // t = 5 s: the solo phase
        r.Mark(0.5, "solo");
        r.At(0.5, OwnHitM6);            // t = 6 s
        var first = Keep(r.Take());
        var totals = first.Classes[ClassName];
        var solo = Phase(first, "solo");
        assert(Hits(totals) == 4 && Hits(solo) == 2,
            $"The totals hold all 4 hits, the solo phase the 2 after the boundary (got {Hits(totals)} / {Hits(solo)})");
        assert(solo!.SamplerInfo is { Runs: 1, BoundaryResults: 1, MarkedReads: 2 } && totals.SamplerInfo == null && solo.SamplerByPhase == null,
            $"Phase counters only on the phase profile: {JsonConvert.SerializeObject(solo.SamplerInfo)}");
        assert(solo.SamplerInfo!.MarkedMs == 3500, $"Marked time from read to read: {solo.SamplerInfo.MarkedMs}");
        var soloBucket = solo.SkillCombatByProfile.Values.Single();
        var totalBucket = totals.SkillCombatByProfile.Values.Single();
        assert(soloBucket.ByActRef["aa"].HitSamples?.Count == 2 && totalBucket.ByActRef["aa"].HitSamples?.Count == 4 &&
               solo.SkillCombatByProfile.Keys.Single() == totals.SkillCombatByProfile.Keys.Single(),
            "Per-hit samples: 2 in the phase bucket, 4 in the totals bucket, same level/rank/gear/weapon key");
        var room = "icestormunder|r2|4019|w1066";
        assert(solo.BenchRooms?[room].Hits == 2 && totals.BenchRooms?[room].Hits == 4, "The test-map room is split the same way");

        r.Mark(1, "solo");
        r.At(1, OwnHitM6);              // the next flush holds only what came after the first
        var second = Keep(r.Take());
        assert(Hits(second.Classes[ClassName]) == 1 && Hits(Phase(second, "solo")) == 1, "A flush never repeats what an earlier one held");
        var db = new GameDatabase();
        GameDatabaseStore.MergeInto(db, first);
        GameDatabaseStore.MergeInto(db, second);
        assert(Hits(db.Classes[ClassName]) == 5 && Hits(db.Classes[ClassName].SamplerByPhase!["solo"]) == 3 &&
               db.Classes[ClassName].SamplerByPhase!["solo"].SamplerInfo!.MarkedReads == 3,
            "Merged: 5 hits in the totals, 3 in the solo phase, counters added");
        Console.WriteLine("   OK: totals 4, solo 2 (1 boundary result), samples and rooms split, a second flush adds only new results");
    }

    // ------------------------------------------------------------------ 31

    private static void StaleAndRejected(Action<bool, string> assert)
    {
        Console.WriteLine("31. Testing stale, stopped, foreign-script and malformed marks (never sampler data, counted once each)...");
        foreach (var raw in new[] { "1|solo||1766000000000", "1|farm-towerofdoom10|autoOnly|1766000000000", "1|hard|manualRest|0", "1|regen|restPackets|253402300799999" })
            assert(SamplerMark.TryParse(raw, out _, out _, out _), $"A sampler mark parses: {raw}");
        var bad = new[]
        {
            "2|solo||1766000000000", "1|Solo||1766000000000", "1|farm||1766000000000", "1|solo|bad step|1766000000000", "1|bossfight||1766000000000",
            "1|solo||", "1|solo|| 1766000000000", "1|solo||1766000000000|x", "1|solo||1766000000000\n", "1|farm-Tower||1766000000000",
            "1|selfname||1766000000000", "1|solo|selfname-account|1766000000000", "1|solo||1234567890123456", new string('1', 100)
        };
        foreach (var raw in bad)
            assert(!SamplerMark.TryParse(raw, out _, out _, out _), $"Not a sampler mark: {raw}");
        assert(SamplerMark.IsPrivateRoom("classhall-123456") && SamplerMark.IsPrivateRoom("towerofdoom10-999999") && !SamplerMark.IsPrivateRoom("ultradage-12345") &&
               !SamplerMark.IsPrivateRoom("classhall-012345") && !SamplerMark.IsPrivateRoom("") && !SamplerMark.IsPrivateRoom("battleon-1"),
            "Private rooms are <map>-<90000-99999 or 6 digits>");

        var r = new Rig();
        r.At(0, Join("icestormunder-123456"));
        r.Mark(1, "solo", age: 31);            // too old
        r.Mark(1, "solo", age: 32);            // the same text (its stamp did not move): counted once
        assert(r.E.SamplerPhase == null, "A stale mark is not accepted");
        r.At(3, OwnHitM6);
        r.Mark(1, "solo");                     // fresh: accepted (t = 6 s)
        r.At(3, OwnHitM6);                     // solo
        r.At(31, OwnHitM6);                    // 31 s without a read: the mark ends before this packet (stale), the hit is in the totals
        assert(r.E.SamplerPhase == null, "A mark whose reads stopped ends by itself");
        r.Mark(1, "solo", running: false);     // Skua's script stopped: a fresh stamp does not count
        var stampBeforeStop = r.Text("solo", age: 1);
        r.RawMark(0, stampBeforeStop);         // running again, stamped before the stop: still not counted
        r.At(3, OwnHitM6);
        r.Mark(1, "solo");                     // stamped after the stop: accepted again
        r.At(3, OwnHitM6);                     // solo
        r.Mark(1, "solo", script: "Other.cs"); // another script loaded under the same mark
        r.At(3, OwnHitM6);                     // the totals
        r.Mark(1, null, script: "Other.cs");   // the variable is gone: the remembered script is forgotten
        r.Mark(1, "solo", script: "Other.cs"); // a new sampler start under this name is accepted
        r.At(3, OwnHitM6);                     // solo
        foreach (var raw in bad)
            r.RawMark(1, raw);                 // each malformed text, while solo is active: counted on solo, the phase ends
        r.At(3, OwnHitM6);                     // the totals
        r.RawMark(1, null);
        foreach (var raw in bad.Take(3))
            r.RawMark(1, raw);                 // no phase active: counted in the session only
        var db = Keep(r.Take());
        var solo = Phase(db, "solo")!;
        assert(Hits(db.Classes[ClassName]) == 8 && Hits(solo) == 3,
            $"8 hits in the totals, 3 under an accepted mark (got {Hits(db.Classes[ClassName])} / {Hits(solo)})");
        assert(solo.SamplerInfo is { StaleMarks: 4, LoadedScriptMismatch: 1, RejectedMarks: 1, Runs: 3 },
            $"Stale: too old, reads stopped, script stopped, stamped before the stop; one mismatch; one rejected (the first ends the phase): {JsonConvert.SerializeObject(solo.SamplerInfo)}");
        assert(r.E.SessionSamplerMarksRejected == bad.Length - 1 + 3, $"Malformed marks with no phase: session count only ({r.E.SessionSamplerMarksRejected})");
        var text = JsonConvert.SerializeObject(db);
        assert(!text.Contains("bossfight") && !text.Contains("bad step") && !text.Contains("\"Solo\"") && !text.Contains("|Solo") && !text.Contains("Tower") && !text.Contains("Other.cs"),
            "Nothing of a rejected mark or of the loaded script is stored");
        Console.WriteLine("   OK: 4 stale, 1 script mismatch, rejected texts never stored; 3 of 8 hits under an accepted mark");
    }

    // ------------------------------------------------------------------ 32

    private static void PhaseChange(Action<bool, string> assert)
    {
        Console.WriteLine("32. Testing a phase change mid-fight (clean cut), regen steps and the own aura timeline split at each route change...");
        var r = new Rig();
        r.At(0, Join("classhall-123456"));
        r.At(1, OwnValiance);           // t = 1 s: own 20 s aura, totals route
        r.Mark(1, "solo");              // t = 2 s
        r.At(3, OwnHitM6);              // t = 5 s: solo, opens a fight on m:6
        r.Mark(1, "regen", "autoOnly"); // t = 6 s: the cut abandons the open fight in solo
        r.At(1, OwnHitM6);              // t = 7 s: boundary of regen
        r.At(2, OwnHitM6);              // t = 9 s: regen, a new fight
        r.Mark(1, "regen", "autoOnly"); // t = 10 s
        r.Mark(1, "regen", "autoOnly"); // t = 11 s
        r.Mark(1, "regen", "idle");     // t = 12 s: a step change cuts too
        r.Mark(1.5, "regen", "idle");   // t = 13.5 s
        r.Mark(1, null);                // t = 14.5 s: the class ends
        var db = Keep(r.Take());
        var totals = db.Classes[ClassName];
        var solo = Phase(db, "solo")!;
        var regen = Phase(db, "regen")!;
        assert(solo.SkillCombat.Fights?.Abandoned == 1 && Hits(solo) == 1, $"The solo fight open at the change is abandoned in solo: {JsonConvert.SerializeObject(solo.SkillCombat.Fights)}");
        assert(Hits(regen) == 1 && regen.SamplerInfo is { BoundaryResults: 1, Runs: 1 } && Hits(totals) == 3, "Regen: 1 boundary result, 1 hit after it; totals all 3");
        assert(regen.SamplerInfo!.StepMs?["autoOnly"] == 5000 && regen.SamplerInfo.StepMs?["idle"] == 1500 && regen.SamplerInfo.MarkedMs == 6500,
            $"Regen step time from read to read: {JsonConvert.SerializeObject(regen.SamplerInfo.StepMs)} / {regen.SamplerInfo.MarkedMs}");
        // The cut at 6 s forgets the 5 s use, so solo keeps no interval and the totals none across the cut; the 7 s use (in the
        // boundary, after the cut) starts a chain inside regen, so its 2 s interval to the 9 s use is regen data.
        var regenAa = regen.SkillCombat.ByActRef["aa"];
        assert(solo.SkillCombat.ByActRef["aa"].IntervalSamples == 0 && regenAa.IntervalSamples == 1 && regenAa.IntervalSumMs == 2000 &&
               totals.SkillCombat.ByActRef["aa"].IntervalSamples == 1,
            $"No time between uses spans a cut: solo {solo.SkillCombat.ByActRef["aa"].IntervalSamples}, regen {regenAa.IntervalSamples}/{regenAa.IntervalSumMs}, totals {totals.SkillCombat.ByActRef["aa"].IntervalSamples}");

        // Valiance (t = 1 s .. the end of the mark at 14.5 s): totals 1-4 s (solo boundary), solo 4-6 s, totals 6-8 s (regen
        // boundary), regen 8-12 s, totals 12-14 s (the step change is a mark change with its own boundary), regen 14-14.5 s;
        // it is still on after the mark, so the last totals segment stays open.
        var v = "Valiance@self";
        assert(solo.OwnAuras[v] is { Applied: 1, Ended: 1, ActiveMsSum: 2000 } && regen.OwnAuras[v] is { Applied: 2, Ended: 2, ActiveMsSum: 4500 },
            $"Each phase holds its own part of the aura: solo {JsonConvert.SerializeObject(solo.OwnAuras[v])}, regen {JsonConvert.SerializeObject(regen.OwnAuras[v])}");
        assert(totals.OwnAuras[v] is { Applied: 7, Ended: 6, ActiveMsSum: 13500 },
            $"The totals hold every segment (3 + 2 + 2 + 4 + 2 + 0.5 s, the last one open): {JsonConvert.SerializeObject(totals.OwnAuras[v])}");
        Console.WriteLine("   OK: fight abandoned at the cut, boundary result counted, steps 5 s / 1.5 s, aura time exact per route");
    }

    // ------------------------------------------------------------------ 33

    private static void Mana(Action<bool, string> assert)
    {
        Console.WriteLine("33. Testing that the own mana under the mark reaches the phase's mana buckets...");
        var r = new Rig();
        r.At(0, Join("classhall-123456"));
        r.Mark(1, "solo");
        r.At(3, OwnUotls);              // own MP 100
        r.At(1, OwnCastA1);             // own a1 cast, MP 79
        var db = Keep(r.Take());
        var solo = Phase(db, "solo")!;
        var totals = db.Classes[ClassName];
        var cast = ManaCauses.CastPrefix + "a1";
        assert(solo.Mana.ByCause.TryGetValue(cast, out var a1) && a1.DeltaSum == -21 && solo.ManaByProfile.Count == 1 &&
               solo.ManaByProfile.Values.Single().ByCause[cast].DeltaSum == -21 && totals.Mana.ByCause[cast].DeltaSum == -21,
            $"The a1 cast (100 -> 79) is in the phase's Mana and ManaByProfile and in the totals: {JsonConvert.SerializeObject(solo.Mana.ByCause.Keys)}");
        Console.WriteLine("   OK: cast:a1 -21 in Mana, ManaByProfile and the totals");
    }

    // ------------------------------------------------------------------ 34

    private static void SelfChecks(Action<bool, string> assert)
    {
        Console.WriteLine("34. Testing the self-check counters: third-party auras on self and target, another player acting, players, rooms...");
        var r = new Rig();
        r.At(0, Join("icestormunder-12345"));     // a public-looking room (5 digits)
        r.Mark(1, "hard", players: 2);            // t = 1 s: run start; 2 players, not a private room
        r.At(3, OwnAaM9M8);                       // own fights on m:9 and m:8 ("Madness" is the own pet's: not a third party's)
        r.At(0.5, AllyViperM9);                   // another player's aura and animation on m:9
        r.At(0.5, OwnProcM9);                     // own crit on m:9 under "Viper's Kiss"
        r.At(0.5, OwnHitM2);                      // own fight on m:2
        r.At(0.5, AllyBlazeM123);                 // another player on m:1, m:3, m:2 (only m:2 is fought)
        r.Mark(0.5, "hard", players: 1);
        r.At(10, AllyRainOnSelf);                 // another player's "Refreshing Rain" on the own player
        r.Mark(0, "hard");
        r.At(0.5, OwnHitM6);                      // an own hit under it: counted, and still filed
        var db = Keep(r.Take());
        var hard = Phase(db, "hard")!;
        var info = hard.SamplerInfo!;
        assert(info is { ResultsUnderThirdPartyAuraOnTarget: 1, ResultsUnderAllyAuraOnSelf: 1, FightsWithForeignAction: 2, PlayerCountAboveOne: 1, NonPrivateRoomReads: 3, MarkedReads: 3 },
            $"Self-checks: {JsonConvert.SerializeObject(info)}");
        assert(Hits(hard) == 3 && Hits(hard, "p3") == 1 && Hits(hard, "p10") == 1 && hard.SkillCombat.ByActRef.ContainsKey("aa"),
            $"The checked results are still filed in the phase (the mark is the definition): aa {Hits(hard)} p3 {Hits(hard, "p3")} p10 {Hits(hard, "p10")} keys {string.Join(",", hard.SkillCombat.ByActRef.Keys)}");
        var auras = hard.ThirdPartyMonsterAuras!;
        assert(auras.Count == 2 && auras["Viper's Kiss"] is { Applications: 1, OwnResultsUnder: 1 } && auras["Combustion Blaze"] is { Applications: 1, OwnResultsUnder: 0 } &&
               !auras.ContainsKey("Madness") && !auras.ContainsKey("Refreshing Rain") && !auras.ContainsKey("Arcana's Concerto"),
            $"Third-party monster auras by name: {JsonConvert.SerializeObject(auras)}");
        assert(db.Classes[ClassName].ThirdPartyMonsterAuras?["Viper's Kiss"].OwnResultsUnder == 1, "The totals get them too");
        Console.WriteLine("   OK: aura on target 1, ally aura on self 1, foreign fights 2, players 1, rooms 3");
    }

    // ------------------------------------------------------------------ 35

    private static void OutsideTheSampler(Action<bool, string> assert)
    {
        Console.WriteLine("35. Testing Phase 4 outside the sampler and the own pet's aura (not a third party's)...");
        var r = new Rig();
        r.At(0, Join("icestormunder-123456"));
        r.At(1, OwnAaM9M8);
        r.At(0.5, AllyViperM9);
        r.At(0.5, OwnProcM9);
        var db = Keep(r.Take());
        var totals = db.Classes[ClassName];
        assert(totals.SamplerByPhase == null && totals.ThirdPartyMonsterAuras?["Viper's Kiss"] is { Applications: 1, OwnResultsUnder: 1 } &&
               totals.ThirdPartyMonsterAuras.Count == 1, $"No mark: the class totals only: {JsonConvert.SerializeObject(totals.ThirdPartyMonsterAuras)}");

        var pet = new Rig();
        pet.At(0, Join("icestormunder-123456"));
        pet.Mark(1, "solo");
        pet.At(3, PetBuffOnSelf);       // own cInf, another casterId
        pet.At(0.5, OwnHitM6);
        var petDb = Keep(pet.Take());
        var solo = Phase(petDb, "solo")!;
        assert(solo.SamplerInfo!.ResultsUnderAllyAuraOnSelf == 0 && solo.OwnAuras.ContainsKey("Bottom Feeder@ally") && Hits(solo) == 1,
            $"The pet buff is not a third party's (the existing caster kind stays): {JsonConvert.SerializeObject(solo.OwnAuras.Keys)}");
        Console.WriteLine("   OK: Viper's Kiss in the totals without a mark; Bottom Feeder not counted as third-party");
    }

    // ------------------------------------------------------------------ 36

    private static GameDatabase SoloDelta(int hits)
    {
        var r = new Rig();
        r.At(0, Join("icestormunder-123456"));
        r.Mark(1, "solo");
        r.At(2.5, OwnHitM6);
        for (var i = 1; i < hits; i++)
            r.At(0.5, OwnHitM6);
        return r.Take();
    }

    private static void MergeAndMigration(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("36. Testing the merge of sampler profiles (clients, contributor files), the v10->v11 migration and the newer-schema refusal...");
        GameDatabaseStore Store(string path) => new(path) { MutexName = TestMutex.Name };
        var dir = Path.Combine(tempDir, "sampler-merge");
        Directory.CreateDirectory(dir);

        // Two clients save into one file.
        var shared = Path.Combine(dir, "gamedata.json");
        Store(shared).FlushDelta(SoloDelta(2));
        var merged = Store(shared).FlushDelta(SoloDelta(3));
        var cls = merged.Classes[ClassName];
        assert(Hits(cls) == 5 && Hits(cls.SamplerByPhase!["solo"]) == 5 && cls.SamplerByPhase["solo"].SamplerInfo!.Runs == 2,
            $"Two clients: the solo phase adds up per phase ({Hits(cls.SamplerByPhase!["solo"])} hits, {cls.SamplerByPhase["solo"].SamplerInfo!.Runs} runs)");

        // A contributor file: its phases merge; a nested phase, an unknown phase name and counters on the totals are ignored.
        var contrib = JObject.Parse(JsonConvert.SerializeObject(SoloDelta(1)));
        var phase = (JObject)contrib["Classes"]![ClassName]!["SamplerByPhase"]!["solo"]!;
        phase["SamplerByPhase"] = new JObject { ["hard"] = phase.DeepClone() };
        contrib["Classes"]![ClassName]!["SamplerByPhase"]!["bossfight"] = phase.DeepClone();
        contrib["Classes"]![ClassName]!["SamplerInfo"] = JObject.FromObject(new CapturedSamplerPhaseInfo { Runs = 99 });
        var contribPath = Path.Combine(dir, "contrib.json");
        File.WriteAllText(contribPath, contrib.ToString());
        var read = GameDatabaseStore.ReadSharedFile(contribPath);
        var plain = SoloDelta(1);
        plain.Classes[ClassName].SamplerByPhase = null; // a file from an older collector
        GameDatabaseStore.MergeInto(merged, read);
        GameDatabaseStore.MergeInto(merged, plain);
        cls = merged.Classes[ClassName];
        assert(Hits(cls) == 7 && Hits(cls.SamplerByPhase!["solo"]) == 6 && cls.SamplerByPhase.Count == 1 &&
               cls.SamplerByPhase["solo"].SamplerByPhase == null && cls.SamplerInfo == null && cls.SamplerByPhase["solo"].SamplerInfo!.Runs == 3,
            $"Contributor phase merged, nested/unknown phases and totals counters ignored, an older file adds to the totals only ({Hits(cls)} / {Hits(cls.SamplerByPhase!["solo"])}, phases {string.Join(",", cls.SamplerByPhase.Keys)})");

        // v10 -> v11: changes no record, idempotent, dated backup before the store writes.
        var plainDelta = new Rig("Old Class");
        plainDelta.At(0, Join("icestormunder-123456"));
        plainDelta.At(1, OwnHitM6);
        plainDelta.At(1, AllyViperM9);
        var v10 = plainDelta.Take();
        v10.SchemaVersion = 10;
        var v10Path = Path.Combine(dir, "v10", "gamedata.json");
        Directory.CreateDirectory(Path.GetDirectoryName(v10Path)!);
        File.WriteAllText(v10Path, JsonConvert.SerializeObject(v10));
        var before = JsonConvert.SerializeObject(GameDatabaseStore.ReadSharedFile(v10Path).Classes);
        var inMemory = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(v10Path))!;
        var log = GameDatabaseMigrations.MigrateToCurrent(inMemory, null);
        assert(inMemory.SchemaVersion == GameDatabase.CurrentSchemaVersion && log.Count == 2 && log[0].Contains("v10->v11") && inMemory.MigrationLog.Count == 2 &&
               GameDatabaseMigrations.MigrateToCurrent(inMemory, null).Count == 0 && GameDatabaseMigrations.MigrateToV11(inMemory) == "already v11" &&
               inMemory.MigrationLog.Count == 2, "One log line per step, then nothing: idempotent");
        var store = Store(v10Path);
        var after = store.FlushDelta(SoloDelta(1));
        assert(store.LastMigrationBackupPath is { } backup && Path.GetFileName(backup).StartsWith("gamedata.v10-backup-") && File.Exists(backup) &&
               File.ReadAllText(backup).Contains("\"SchemaVersion\":10"), "A dated v10 backup is written before the migration");
        after.Classes.Remove(ClassName);
        assert(after.SchemaVersion == GameDatabase.CurrentSchemaVersion && JsonConvert.SerializeObject(after.Classes) == before && after.Classes["Old Class"].SamplerByPhase == null,
            "No v10 record changed, and none became sampler data");

        // A file of a newer schema is never written over.
        var newer = Path.Combine(dir, "newer", "gamedata.json");
        Directory.CreateDirectory(Path.GetDirectoryName(newer)!);
        var newerText = $"{{\"SchemaVersion\":{GameDatabase.CurrentSchemaVersion + 1}}}";
        File.WriteAllText(newer, newerText);
        var refused = false;
        try { Store(newer).FlushDelta(SoloDelta(1)); }
        catch (Exception) { refused = true; }
        assert(refused && File.ReadAllText(newer) == newerText, "A newer schema is refused and its file left as it was");
        Console.WriteLine("   OK: phases add up across clients and files; v10 -> v11 with backup, nothing changed; newer schema refused");
    }

    // ------------------------------------------------------------------ 37

    private static void Privacy(Action<bool, string> assert)
    {
        Console.WriteLine("37. Testing that no delta of tests 30-36 holds a player name, entity ID, caster ID, script name or mark text...");
        foreach (var text in Serialized.Select(TestText.WithoutTimes))
            foreach (var forbidden in ForbiddenTexts.Append("4242").Append("1|solo"))
                assert(!text.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"A delta holds \"{forbidden}\"");
        Console.WriteLine($"   OK: {Serialized.Count} deltas, no name, entity ID, caster ID, script name or mark");
    }

    // ------------------------------------------------------------------ 38

    private static string Script()
    {
        var r = new Rig();
        r.At(0, Join("icestormunder-123456"));
        r.At(1, OwnValiance);
        r.Mark(1, "solo");
        r.At(3, OwnAaM9M8);
        r.At(0.5, AllyViperM9);
        r.At(0.5, OwnProcM9);
        r.Mark(1, "regen", "autoOnly");
        r.At(3, OwnHitM6);
        r.At(1, OwnFallInTick);
        r.Mark(1, null);
        return JsonConvert.SerializeObject(r.Take().Classes);
    }

    private static void Determinism(Action<bool, string> assert)
    {
        Console.WriteLine("38. Testing that two engines fed the same samples and marks give identical JSON...");
        var a = Script();
        var b = Script();
        assert(a == b && a.Contains("SamplerByPhase") && a.Contains("Viper's Kiss"), "Two engines, the same JSON");
        Console.WriteLine($"   OK: {a.Length} characters, identical");
    }

    // ------------------------------------------------------------------ 39

    private static void Census(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("39. Testing the key-only census of room roster packets (uoBranch keys, str:uotls arg1 keys, str:exitArea shape)...");
        // The real key set of a full json uotls object (proto_uotls, ultraezrajal, 2026-12-14T04:30:29): values here are placeholders.
        string[] keys = { "ID", "afk", "entID", "entType", "intHP", "intHPMax", "intLevel", "intMP", "intMPMax", "intSP", "intSPMax", "intState", "showCloak", "showHelm", "strFrame", "strPad", "strUsername", "tx", "ty", "uoName" };
        var expected = "{" + string.Join(",", keys.OrderBy(k => k, StringComparer.Ordinal)) + "}";
        JObject Player(string name) => new(keys.Select(k => new JProperty(k, k is "strUsername" or "uoName" ? name : k == "entID" ? "777001" : (JToken)3670)));
        var e = new PacketCollectorEngine();
        e.SetPlayerCombatContext(selfEntityId: 4242, className: ClassName, level: 100, selfUsername: "selfname");
        e.SchemaSampler.Enabled = true;
        e.SchemaSampler.KnownPlayers = new[] { "allyone" };
        var join = JObject.Parse(Wrap(Join("icestormunder-123456")));
        join["params"]!["dataObj"]!["uoBranch"] = new JArray(Player("allyone"), Player("allytwo"));
        e.ProcessExtensionPacketJson(join.ToString(Formatting.None));
        string Str(params string[] parts) => new JObject { ["params"] = new JObject { ["type"] = "str", ["dataObj"] = new JArray(parts) } }.ToString(Formatting.None);
        e.ProcessExtensionPacketJson(Str(new[] { "uotls", "-1", "allyone", string.Join(",", keys.Select(k => k + ":3670")) }));
        e.ProcessExtensionPacketJson(Str("uotls", "-1", "allyone", "intHP:3670,intMP:100"));
        e.ProcessExtensionPacketJson(Str("uotls", "-1", "allyone", "allytwo,intHP:3670"));   // a part without ':'
        e.ProcessExtensionPacketJson(Str("uotls", "-1", "allyone", "allyone:3670"));         // a known player's name as a key
        e.ProcessExtensionPacketJson(Str("uotls", "-1", "allyone", "1x:3670"));              // not an identifier
        e.ProcessExtensionPacketJson(Str("exitArea", "-1", "777001", "allyone"));
        var path = Path.Combine(tempDir, "sampler_census_schemas.json");
        e.SchemaSampler.FlushToFiles(path);
        var text = File.ReadAllText(path);
        var counts = (JObject)JObject.Parse(text)["CommandCounts"]!;
        long Count(string name) => counts.Value<long?>(name) ?? 0;
        assert(Count("keys:moveToArea.uoBranch:" + expected) == 1, $"Two room players with the same keys: one count per packet ({string.Join(" | ", counts.Properties().Where(p => p.Name.Contains("uoBranch")).Select(p => p.Name))})");
        assert(Count("keys:str:uotls.arg1:" + expected) == 1 && Count("keys:str:uotls.arg1:{intHP,intMP}") == 1 &&
               Count("keys:str:uotls.arg1:" + PacketSchemaSamplerUnparsed) == 3,
            $"arg1 keys kept, anything else <unparsed>: {string.Join(" | ", counts.Properties().Where(p => p.Name.Contains("arg1")).Select(p => p.Name + "=" + p.Value))}");
        assert(Count("shape:str:exitArea:args=2:is") == 1, "exitArea: two arguments, an integer and a text");
        var names = string.Join("\n", counts.Properties().Select(p => p.Name));
        assert(!names.Contains("allyone") && !names.Contains("allytwo") && !names.Contains("777001") && !names.Contains("3670"),
            "The census holds key names only: no name, ID or value");
        Console.WriteLine("   OK: uoBranch and arg1 key sets counted, malformed lines <unparsed>, exitArea shape, no values");
    }

    // ------------------------------------------------------------------ 40

    private static void OwnDeaths(Action<bool, string> assert)
    {
        Console.WriteLine("40. Testing the sampler's own deaths: one per fall of the own HP to 0, armed again by HP above 0...");
        CapturedSamplerPhaseInfo Info(Rig r, string phase = "hard") => Phase(Keep(r.Take()), phase)!.SamplerInfo!;
        Rig Started()
        {
            var r = new Rig();
            r.At(0, Join("icestormunder-97291"));
            r.Mark(1, "hard");
            r.At(3, OwnHurt);
            return r;
        }

        // One death, told four times: the fatal tick, the uotls after it, playerDeath and the uotls again.
        var once = Started();
        once.At(3.5, OwnFallInTick);              // 6.5 s after the run start
        once.At(0.1, OwnDeadUotls);
        once.At(0.1, OwnDeath);
        once.At(0.1, """{"cmd":"ct","p":{"<SELF>":{"intMP":70}}}""");  // no HP in it: still the same death (own entry as in OwnCastA1)
        once.At(0.1, OwnDeadUotls);
        var info = Info(once);
        assert(info is { Deaths: 1, FirstDeaths: 1, FirstDeathMsSum: 6500 }, $"One death counts once, 6.5 s after the start: {JsonConvert.SerializeObject(info)}");

        // The real uotls alone, playerDeath before it.
        var alone = Started();
        alone.At(1, OwnDeath);
        alone.At(0.1, OwnDeadUotls);
        info = Info(alone);
        assert(info is { Deaths: 1, FirstDeaths: 1, FirstDeathMsSum: 4100 }, $"A death first seen in uotls: {JsonConvert.SerializeObject(info)}");

        // Two deaths with the respawn between them; then the next phase is a run of its own.
        var twice = Started();
        twice.At(1, OwnFallInTick);               // 4 s after the start
        twice.At(0.1, OwnDeadUotls);
        twice.At(9.9, OwnRespawn);
        twice.At(5, OwnFallInTick);
        twice.Mark(1, "solo");
        twice.At(0.1, OwnDeadUotls);              // the old death told again inside the new phase
        twice.At(9, OwnRespawn);
        twice.At(0.9, OwnFallInTick);             // 10 s after the new phase's start
        var db = Keep(twice.Take());
        assert(Phase(db, "hard")!.SamplerInfo is { Deaths: 2, FirstDeaths: 1, FirstDeathMsSum: 4000 }, $"Two deaths, one first death: {JsonConvert.SerializeObject(Phase(db, "hard")!.SamplerInfo)}");
        assert(Phase(db, "solo")!.SamplerInfo is { Deaths: 1, FirstDeaths: 1, FirstDeathMsSum: 10000 }, $"The next phase counts from its own start: {JsonConvert.SerializeObject(Phase(db, "solo")!.SamplerInfo)}");

        // Not an own death: a monster's, another player's, and playerDeath by itself.
        var others = Started();
        others.At(1, MonsterDies);
        others.At(1, AllyDeadUotls);
        others.At(1, OwnFallInTick.Replace("\"<SELF>\"", "\"<ALLY_1>\"").Replace("p:<SELF>", "p:<ALLY_1>"));
        others.At(1, OwnDeath.Replace("4242", "777001"));
        info = Info(others);
        assert(info is { Deaths: 0, FirstDeaths: 0, FirstDeathMsSum: 0 }, $"Only the own HP counts: {JsonConvert.SerializeObject(info)}");

        // No mark: nothing is counted, and a death before the mark is not counted when it is told again under it.
        var before = new Rig();
        before.At(0, Join("icestormunder-97291"));
        before.At(1, OwnHurt);
        before.At(1, OwnFallInTick);
        assert(Keep(before.Take()).Classes.Values.All(c => c.SamplerByPhase == null), "A death without a mark makes no sampler data");
        before.Mark(1, "hard");
        before.At(0.1, OwnDeadUotls);
        info = Info(before);
        assert(info is { Deaths: 0, FirstDeaths: 0 }, $"A death from before the mark: {JsonConvert.SerializeObject(info)}");

        foreach (var text in Serialized.Select(TestText.WithoutTimes))
            foreach (var forbidden in ForbiddenTexts.Append("4242"))
                assert(!text.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"A delta holds \"{forbidden}\"");
        Console.WriteLine("   OK: once per death, two with a respawn between, first-death delays, none for others or without a mark, no identity kept");
    }

    // ------------------------------------------------------------------ 41

    private static void PrivateRooms(Action<bool, string> assert)
    {
        Console.WriteLine("41. Testing the private room numbers: the server's 90000-99999 and 6 digits...");
        foreach (var room in new[] { "classhall-97291", "trygve-95954", "classhall-90000", "towerofdoom10-99999", "classhall-100000", "towerofdoom10-999999" })
            assert(SamplerMark.IsPrivateRoom(room), $"Private: {room}");
        foreach (var room in new[] { "battleon-1", "classhall-9999", "classhall-89999", "ultradage-12345", "classhall-097291", "classhall-1000000", "classhall-97291x", "classhall-97291\n", "classhall", "97291", "", null })
            assert(!SamplerMark.IsPrivateRoom(room), $"Not private: {room}");
        var r = new Rig();
        r.At(0, Join("icestormunder-97291"));
        r.Mark(1, "hard");
        r.Mark(1, "hard");
        r.At(0.5, Join("icestormunder-1"));
        r.Mark(0.5, "hard");
        var info = Phase(Keep(r.Take()), "hard")!.SamplerInfo!;
        assert(info is { MarkedReads: 3, NonPrivateRoomReads: 1 }, $"Only the read in the public room counts: {JsonConvert.SerializeObject(info)}");
        Console.WriteLine("   OK: 6 private and 12 other names; 1 of 3 reads outside a private room");
    }

    private const string PacketSchemaSamplerUnparsed = SkuaSim.Collector.Diagnostics.PacketSchemaSampler.Unparsed;
}
