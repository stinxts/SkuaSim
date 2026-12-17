using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;

/// <summary>
/// Collector 1.15.0: the passive ping meter. The answers are anonymized real samples of packet_schemas.json with the action ID
/// and the caster set here; the request has the real shape of "out_gar" (action ID first, then texts the sampler redacts).
/// </summary>
internal static class PingTests
{
    // Real (ct_self_cast_avoided, 2026-12-11T02:50:15), cut to its result.
    private const string Landed = """{"cmd":"ct","m":{"6":{"intHP":3901}},"sarsa":[{"cInf":"p:4242","iRes":1,"actID":49,"a":[{"tInf":"m:6","hp":399,"actRef":"aa","type":"hit"}]}]}""";
    // Real (proto_sars, 2026-12-14T04:43:36): a use with no result still carries its action ID.
    private const string Refused = """{"actID":184,"cInf":"p:4242","cmd":"sars","a":[],"iRes":0}""";
    // Real (ct_dot_hot_tick / sar shape): a tick has no action ID.
    private const string Tick = """{"cmd":"sar","actionResult":{"cInf":"p:4242","hp":614,"tInf":"m:6","typ":"d"},"iRes":1}""";

    private static string Wrap(string data) => "{\"params\":{\"type\":\"json\",\"dataObj\":" + data + "}}";
    private static string Use(int actId) => string.Create(CultureInfo.InvariantCulture, $"%xt%zm%gar%1%{actId}%aa>m:6%wvz%");

    private static string Hit(int actId, string caster = "p:4242")
    {
        var packet = JObject.Parse(Landed);
        packet["sarsa"]![0]!["actID"] = actId;
        packet["sarsa"]![0]!["cInf"] = caster;
        return Wrap(packet.ToString(Formatting.None));
    }

    private static string Null(int actId)
    {
        var packet = JObject.Parse(Refused);
        packet["actID"] = actId;
        return Wrap(packet.ToString(Formatting.None));
    }

    private const string Join =
        """{"params":{"type":"json","dataObj":{"cmd":"moveToArea","strMapName":"icestormunder","areaName":"icestormunder-123456","mondef":[{"sRace":"None","strMonName":"Frost Spirit","intLevel":255,"MonID":4019}],"monmap":[{"MonID":4019,"strFrame":"r2","MonMapID":6}],"monBranch":[{"intHP":4300,"intHPMax":4300,"iLvl":255,"wDPS":4,"MonMapID":6,"MonID":4019}]}}}""";

    private static (GameDatabase Db, long? Current) Run(IReadOnlyList<(int AtMs, string Packet)> packets, bool flushEach = false)
    {
        var start = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var now = start;
        var engine = new PacketCollectorEngine { CombatClockUtc = () => now };
        engine.SetPlayerCombatContext(selfEntityId: 4242, className: "Ping Class", level: 100, maxHealth: 4500, selfUsername: "selfname");
        var db = new GameDatabase();
        foreach (var (at, packet) in packets)
        {
            now = start.AddMilliseconds(at);
            if (packet.StartsWith('%'))
                engine.ProcessClientPacket(packet);
            else
                engine.ProcessExtensionPacketJson(packet);
            if (flushEach)
                GameDatabaseStore.MergeInto(db, engine.TakeDeltaSnapshot());
        }
        GameDatabaseStore.MergeInto(db, engine.TakeDeltaSnapshot());
        return (db, engine.CurrentPingMs);
    }

    private static string Show(CapturedPing? p) => p == null ? "none"
        : $"{p.Samples}/{p.SumMs}/{p.Overflow}/{p.Unanswered} [{string.Join(",", (p.Histogram ?? new()).Select(b => b.Key + ":" + b.Value))}]";

    public static void Run(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("29. Testing the passive ping meter (own skill use to its answer by action ID)...");
        void Expect(string name, string expected, params (int, string)[] packets)
        {
            var got = Show(Run(packets).Db.General.Ping);
            assert(got == expected, $"{name}: expected {expected}, got {got}");
        }

        Expect("Match, the second answer with a number counts nothing", "1/305/0/0 [300:1]", (0, Use(49)), (305, Hit(49)), (600, Hit(49)));
        Expect("A refused use made the trip too", "1/180/0/0 [180:1]", (0, Use(184)), (180, Null(184)));
        Expect("Crossed answers", "2/410/0/0 [140:1,260:1]", (0, Use(7)), (100, Use(8)), (250, Hit(8)), (260, Null(7)));
        Expect("Wrap-around", "3/600/0/0 [200:3]", (0, Use(250)), (200, Hit(250)), (1000, Use(0)), (1200, Hit(0)), (60_000, Use(250)), (60_200, Hit(250)));
        Expect("A number used again before its answer", "1/100/0/1 [100:1]", (0, Use(3)), (3000, Use(3)), (3100, Hit(3)));
        Expect("Another player's result with the same number", "1/400/0/0 [400:1]", (0, Use(49)), (50, Hit(49, "p:777001")), (400, Hit(49)));
        Expect("Procs, unasked results and ticks have no number", "none", (0, Use(49)), (50, Hit(-1)), (60, Null(-1)), (70, Wrap(Tick)));
        Expect("No answer in time, seen at the next use or at the late answer", "1/90/0/2 [80:1]",
            (0, Use(1)), (6000, Use(2)), (6090, Hit(2)), (7000, Use(5)), (12_001, Hit(5)));
        Expect("Slow answers are in the overflow", "2/3999/1/0 [1980:1]", (0, Use(1)), (1999, Hit(1)), (3000, Use(2)), (5000, Hit(2)));
        Expect("A map change drops what is open", "none", (0, Use(49)), (100, Join), (300, Hit(49)));

        // Class, profile and bench room next to the total; the refused use has no target, so it is in no room.
        var fight = new List<(int, string)> { (0, Join), (1000, Use(10)), (1300, Hit(10)), (3000, Use(11)), (3310, Null(11)), (5000, Use(12)), (5290, Hit(12)), (9000, Use(13)) };
        var (whole, current) = Run(fight);
        var cls = whole.Classes["Ping Class"];
        var room = cls.BenchRooms!["icestormunder|r2|4019|w0"];
        assert(Show(whole.General.Ping) == "3/900/0/0 [280:1,300:2]" && Show(cls.SkillCombat.Ping) == Show(whole.General.Ping) &&
               Show(cls.SkillCombatByProfile.Single().Value.Ping) == Show(whole.General.Ping) && Show(room.Ping) == "2/590/0/0 [280:1,300:1]",
            $"Total, class, profile and room; got {Show(whole.General.Ping)}, {Show(cls.SkillCombat.Ping)}, {Show(room.Ping)}");
        assert(current == 300, $"The window shows the median of the last uses; got {current}");

        // A flush between a use and its answer, and after each packet, changes nothing.
        var split = Run(fight, flushEach: true).Db;
        string All(GameDatabase db) => string.Join(" ", Show(db.General.Ping), Show(db.Classes["Ping Class"].SkillCombat.Ping),
            Show(db.Classes["Ping Class"].SkillCombatByProfile.Single().Value.Ping), Show(db.Classes["Ping Class"].BenchRooms!.Single().Value.Ping));
        assert(All(split) == All(whole), $"One delta and one per packet are the same; got {All(split)}");

        // Through the file and the export that testers send, and a file without it.
        var dir = Path.Combine(tempDir, "ping");
        Directory.CreateDirectory(dir);
        var store = new GameDatabaseStore(Path.Combine(dir, "gamedata.json")) { MutexName = TestMutex.Name };
        store.FlushDelta(whole);
        var shared = GameDatabaseStore.ReadSharedFile(store.ExportForSharing(Path.Combine(dir, "exports")));
        assert(All(shared) == All(split), $"The export keeps the sender's own values; got {All(shared)}");
        var line = File.ReadAllLines(store.PrimaryFilePath).First(l => l.Contains("\"Ping\""));
        assert(line.Contains("""{"Samples":""") && JObject.Parse(line[line.IndexOf('{')..].TrimEnd(',')).Properties().Select(p => p.Name).SequenceEqual(["Samples", "SumMs", "Histogram"]),
            $"One line with milliseconds and counts only; got {line}");
        var older = new GameDatabase();
        GameDatabaseStore.MergeInto(older, new GameDatabase());
        assert(older.General.Ping == null, "Data without it stays without it");
        Console.WriteLine("   OK: match, refused, wrap-around, other players, timeout, map change, class/profile/room, split deltas, export");
    }
}
