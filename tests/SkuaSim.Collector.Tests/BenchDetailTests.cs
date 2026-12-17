using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;

/// <summary>
/// Collector 1.15.0: the bench rooms per skill (hit order on a monster's life, targets, intervals, kill to next use) and per DoT.
/// The packets are anonymized real samples of packet_schemas.json; as in test 22 they are aimed at the monsters of a bench room
/// (icestormunder r2, Frost Spirit 4019, level 255, 4,300 HP: gamedata.json Maps), so MonMapIDs, amounts and HP are set here.
/// </summary>
internal static class BenchDetailTests
{
    private const string Room = "icestormunder|r2|4019|w0";
    private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    // Real (ct_self_cast_avoided, 2026-12-11T02:50:15): own auto attack, one hit that kills and one dodge.
    private const string Cast = """{"cmd":"ct","anims":[{"animStr":"FistweaponAttack1","cInf":"p:<SELF>","strFrame":"West4","strl":"sp_EDoT_aa","tInf":"m:6,m:7","fx":"w"}],"p":{"<SELF>":{"intMP":19}},"m":{"6":{"intHP":0,"targets":["<ALLY_1>","<SELF>"],"intState":0,"intMP":0},"7":{}},"sarsa":[{"cInf":"p:<SELF>","iRes":1,"actID":49,"a":[{"tInf":"m:6","hp":399,"actRef":"aa","type":"hit"},{"tInf":"m:7","hp":0,"actRef":"aa","type":"dodge"}]}]}""";
    // Real (ct_dot_hot_tick, 2026-12-10T17:21:23): one own DoT tick.
    private const string Tick = """{"m":{"9":{"intHP":2463}},"sara":[{"actionResult":{"cInf":"p:<SELF>","hp":614,"tInf":"m:9","typ":"d"},"iRes":1}],"cmd":"ct"}""";
    // Real aura entry (ultranulgath, 2026-11-19, Void Highlord "aa"): Soul Breach, 5 s, from the own player on a monster.
    private const string Aura = """{"tInf":"m:9","auras":[{"nam":"Soul Breach","ts":1795060611112,"passive":false,"t":"s","dur":5,"icon":"i","casterId":"<SELF_ID>","isNew":true,"casterType":"p","val":0.5}],"cInf":"p:<SELF>","cmd":"aura+"}""";

    private static string Wrap(JObject data) =>
        "{\"params\":{\"type\":\"json\",\"dataObj\":" + data.ToString(Formatting.None).Replace("p:<SELF>", "p:4242").Replace("\"<SELF>\"", "\"selfname\"")
            .Replace("\"<SELF_ID>\"", "4242").Replace("<ALLY_1>", "allyname") + "}}";

    private static string Hits(string actRef, params (int Mon, string Type, int Damage, int? Hp)[] results) => Wrap(HitsData(actRef, results));

    private static JObject HitsData(string actRef, params (int Mon, string Type, int Damage, int? Hp)[] results)
    {
        var packet = JObject.Parse(Cast);
        var template = (JObject)packet["sarsa"]![0]!["a"]![0]!;
        packet["sarsa"]![0]!["a"] = new JArray(results.Select(r => new JObject(template) { ["tInf"] = "m:" + r.Mon, ["type"] = r.Type, ["hp"] = r.Damage, ["actRef"] = actRef }));
        packet["m"] = new JObject(results.Select(r => new JProperty(r.Mon.ToString(CultureInfo.InvariantCulture), r.Hp is { } hp ? new JObject { ["intHP"] = hp } : new JObject())));
        return packet;
    }

    private static string WithAura(string actRef, int mon, int damage, int hp, params string[] auras)
    {
        var packet = HitsData(actRef, (mon, "hit", damage, hp));
        packet["a"] = new JArray(auras.Select(name =>
        {
            var aura = JObject.Parse(Aura);
            aura["tInf"] = "m:" + mon;
            aura["auras"]![0]!["nam"] = name;
            return aura;
        }));
        return Wrap(packet);
    }

    private static string Dot(int mon, int damage, int hp)
    {
        var packet = JObject.Parse(Tick);
        packet["m"] = new JObject { [mon.ToString(CultureInfo.InvariantCulture)] = new JObject { ["intHP"] = hp } };
        packet["sara"]![0]!["actionResult"]!["tInf"] = "m:" + mon;
        packet["sara"]![0]!["actionResult"]!["hp"] = damage;
        return Wrap(packet);
    }

    private static string Respawn(int mon) => "{\"params\":{\"type\":\"str\",\"dataObj\":[\"respawnMon\",\"-1\",\"" + mon + "\"]}}";

    private static readonly string Join =
        "{\"params\":{\"type\":\"json\",\"dataObj\":{\"cmd\":\"moveToArea\",\"strMapName\":\"icestormunder\",\"areaName\":\"icestormunder-123456\"," +
        "\"mondef\":[{\"sRace\":\"None\",\"strMonName\":\"Frost Spirit\",\"intLevel\":255,\"MonID\":4019}]," +
        "\"monmap\":[" + string.Join(",", Enumerable.Range(1, 15).Select(i => "{\"MonID\":4019,\"strFrame\":\"r2\",\"MonMapID\":" + i + "}")) + "]," +
        "\"monBranch\":[" + string.Join(",", Enumerable.Range(1, 15).Select(i => "{\"intHP\":4300,\"intHPMax\":4300,\"iLvl\":255,\"wDPS\":4,\"MonMapID\":" + i + ",\"MonID\":4019}")) + "]}}}";

    /// <summary>Runs the packets and flushes after each one whose index is in <paramref name="flushAfter"/> (null: once, at the end).</summary>
    private static CapturedBenchRoom Run(IReadOnlyList<(double At, string Packet)> packets, Func<int, bool>? flushAfter = null)
    {
        var now = Start;
        var engine = new PacketCollectorEngine { CombatClockUtc = () => now };
        engine.SetPlayerCombatContext(selfEntityId: 4242, className: "Bench Detail", level: 100, maxHealth: 4500, selfUsername: "selfname");
        var db = new GameDatabase();
        for (var i = 0; i < packets.Count; i++)
        {
            now = Start.AddSeconds(packets[i].At);
            engine.ProcessExtensionPacketJson(packets[i].Packet);
            if (flushAfter?.Invoke(i) == true)
                GameDatabaseStore.MergeInto(db, engine.TakeDeltaSnapshot());
        }
        GameDatabaseStore.MergeInto(db, engine.TakeDeltaSnapshot());
        return db.Classes["Bench Detail"].BenchRooms!.Single(r => r.Key == Room).Value;
    }

    private static string Show(object? o) => JsonConvert.SerializeObject(o);

    private static readonly List<(double At, string Packet)> Fight = new()
    {
        (0, Join),
        (1, Hits("aa", (1, "hit", 300, 4000), (2, "dodge", 0, null))),              // 1: first hit; 2: avoided first
        (2, Hits("a1", (1, "hit", 700, 3300), (2, "hit", 500, 3800))),              // 1: second; 2: still the first
        (3, Hits("aa", (1, "crit", 800, 2500), (2, "hit", 200, 3600))),             // third; second. Same target: 2000 ms
        (4, WithAura("a2", 1, 100, 2400, "Soul Breach")),                           // fourth; the aura comes on
        (5, Dot(1, 50, 2350)),                                                      // Soul Breach, tick 1
        (6, WithAura("a2", 1, 100, 2250, "Soul Breach")),                           // fifth; a refresh
        (6.5, Dot(1, 60, 2190)),                                                    // tick 2, not 1
        (7, Hits("aa", (1, "hit", 2500, 0), (2, "miss", 0, null))),                 // sixth, kills 1. Same target: 4000 ms
        (8, Hits("aa", (2, "hit", 250, 3350))),                                     // 2: third. Target died: 1000 ms after
        (9.5, Respawn(1)),
        (10, Hits("aa", (1, "hit", 310, 3990))),                                    // 1 is new: first again. Target changed, not killed: 2000 ms
        (10.5, Dot(1, 70, 3920)),                                                   // no aura on the new life: life tick 1
        (11, WithAura("a1", 1, 400, 3520, "Soul Breach", "Congealed")),             // second
        (12, Dot(1, 80, 3440)),                                                     // two own auras: ambiguous, life tick 2
        (13, Hits("aa", (3, "hit", 320, 1000))),                                    // 3 had lost 2,980 HP to someone else
        (14, Hits("aa", (3, "hit", 330, 670))),                                     // and stays that way. Same target: 1000 ms
    };

    public static void Run(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("28. Testing bench rooms per skill and per DoT (hit and tick order, targets, intervals, kill to next use, merge, caps)...");

        var room = Run(Fight);
        string Cells(string actRef) => string.Join(" ", room.ByActRef![actRef].ByOrder.Select(c => $"{c.Key}:{c.Value.Hits}/{c.Value.HitDamageSum},{c.Value.Crits}/{c.Value.CritDamageSum},{c.Value.Misses},{c.Value.Dodges}"));
        assert(Cells("aa") == "0:2/650,0/0,0,0 1:2/610,0/0,0,1 2:1/200,0/0,0,0 3:1/250,1/800,1,0 6:1/2500,0/0,0,0" &&
               Cells("a1") == "1:1/500,0/0,0,0 2:2/1100,0/0,0,0" && Cells("a2") == "4:2/200,0/0,0,0",
            $"Own landed hits are numbered per life of the monster, again from 1 after its death; a life others hit is in cell 0; got aa {Cells("aa")} | a1 {Cells("a1")} | a2 {Cells("a2")}");
        var totals = room.ByActRef!.Values.Select(s => s.Total()).ToList();
        assert(totals.Sum(t => t.Hits) == room.Hits && totals.Sum(t => t.HitDamageSum) == room.HitDamageSum && totals.Sum(t => t.Crits) == room.Crits &&
               totals.Sum(t => t.CritDamageSum) == room.CritDamageSum && totals.Sum(t => t.Misses) == room.Misses && totals.Sum(t => t.Dodges) == room.Dodges &&
               room.DotByAura!.Values.Sum(d => d.Ticks) == room.DotTicks && room.DotByAura.Values.Sum(d => d.ByOrder.Values.Sum(c => c.DamageSum)) == room.DotDamageSum,
            "The cells add up to the totals of the room");
        string Dots() => string.Join(" ", room.DotByAura!.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => d.Key + "=" + string.Join(",", d.Value.ByOrder.Select(c => $"{c.Key}:{c.Value.Ticks}/{c.Value.DamageSum}"))));
        assert(Dots() == "Soul Breach=1:1/50,2:1/60 ambiguous=2:1/80 none=1:1/70", $"Ticks since the aura came on (a refresh goes on counting), else since the life began; got {Dots()}");
        var aa = room.ByActRef["aa"];
        assert(aa.Uses == 7 && aa.ByTargetCount[2] is { Uses: 3, Hits: 3, Crits: 1, Avoided: 2 } && aa.ByTargetCount[1].Uses == 4 && room.ByActRef["a1"].ByTargetCount[2].Uses == 1,
            $"Uses by number of targets; got {Show(aa.ByTargetCount)}");
        assert(Show(aa.Intervals) == """{"same":{"1000":1,"2000":1,"4000":1},"target":{"1000":1,"2000":1,"3000":1}}""" && Show(aa.KillToNextUse) == """{"1000":1}""",
            $"Intervals on the same target, after a change or a kill, and the time from the kill to the next use; got {Show(aa.Intervals)} {Show(aa.KillToNextUse)}");
        assert(Show(room.ByActRef["a2"].Intervals) == """{"same":{"2000":1}}""" && Show(room.ByActRef["a1"].Intervals) == """{"target":{"9000":1}}""" && room.ByActRef["a1"].KillToNextUse.Keys.Single() == 4000,
            "Every skill has its own last target: a1's died 4 s before its next use, on the same MonMapID but a new life");

        // The death can also come from Skua's event only, and a new join forgets every monster and every last use.
        var again = new List<(double, string)> { (0, Join), (1, Hits("aa", (1, "hit", 300, 4000))), (2, Join), (3, Hits("aa", (1, "hit", 310, 3990))) };
        var rejoined = Run(again).ByActRef!["aa"];
        assert(rejoined is { Uses: 2, Intervals.Count: 0, KillToNextUse.Count: 0 } && rejoined.ByOrder.Keys.SequenceEqual(new[] { 1 }), "A new room starts every monster and interval again");

        // A weapon proc (real: its own packet after the hit, actRef "p3") is in the cell of that hit and does not count on.
        var proc = Run(new List<(double, string)> { (0, Join), (1, Hits("aa", (1, "hit", 300, 4000))), (1.1, Hits("p3", (1, "crit", 900, 3100))), (3, Hits("aa", (1, "hit", 300, 2800))) }).ByActRef!;
        assert(proc["p3"] is { Uses: 1, Intervals.Count: 0 } && proc["p3"].ByOrder.Keys.Single() == 1 && proc["aa"].ByOrder.Keys.SequenceEqual(new[] { 1, 2 }), "A proc belongs to the hit before it");

        // Cell borders.
        assert(Enumerable.Range(0, 12).Select(i => BenchOrder.Cell(i)).SequenceEqual(new[] { 0, 1, 2, 3, 4, 4, 6, 6, 6, 9, 9, 9 }), "Cells 1, 2, 3, 4-5, 6-8, 9+");

        // However the packets are split into deltas, the merged room is the same.
        var whole = Show(Run(Fight));
        foreach (var (name, flush) in new (string, Func<int, bool>)[] { ("every packet", _ => true), ("every third packet", i => i % 3 == 0), ("one save in the fight", i => i == 7) })
            assert(JToken.DeepEquals(JToken.Parse(whole), JToken.Parse(Show(Run(Fight, flush)))), $"One delta and a flush after {name} give the same room");

        // Through the file, the import and an old file without the fields.
        var dir = Path.Combine(tempDir, "benchdetail");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "gamedata.json");
        GameDatabase Db() => new() { Classes = { ["Bench Detail"] = new CapturedClassProfile { Name = "Bench Detail", BenchRooms = new() { [Room] = JsonConvert.DeserializeObject<CapturedBenchRoom>(whole)! } } } };
        new GameDatabaseStore(path) { MutexName = TestMutex.Name }.FlushDelta(Db());
        var text = File.ReadAllText(path);
        var read = GameDatabaseStore.ReadSharedFile(path).Classes["Bench Detail"].BenchRooms![Room];
        assert(JToken.DeepEquals(JToken.Parse(Show(read)), JToken.Parse(whole)), "The file keeps every field");
        assert(text.Split('\n').Count(l => l.Contains("\"ByOrder\"")) == 6 && !text.Contains("selfname") && !text.Contains("p:4242"), "One line per skill and per DoT, no player in it");

        var old = JObject.Parse(text);
        var oldRoom = (JObject)old["Classes"]!["Bench Detail"]!["BenchRooms"]![Room]!;
        foreach (var field in new[] { "ByActRef", "DotByAura" })
            assert(oldRoom.Remove(field), "The field was there: " + field);
        var oldPath = Path.Combine(dir, "v1140.json");
        File.WriteAllText(oldPath, old.ToString());
        var oldDb = GameDatabaseStore.ReadSharedFile(oldPath);
        var loaded = oldDb.Classes["Bench Detail"].BenchRooms![Room];
        assert(loaded is { ByActRef: null, DotByAura: null } && JToken.DeepEquals(JObject.Parse(JsonConvert.SerializeObject(loaded, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore })), oldRoom),
            "A 1.14.0 room loads and is written back as it was");
        GameDatabaseStore.MergeInto(oldDb, Db());
        assert(oldDb.SchemaVersion == GameDatabase.CurrentSchemaVersion && oldDb.Classes["Bench Detail"].BenchRooms![Room] is { } both && both.Hits == 2 * room.Hits && both.ByActRef!["aa"].Uses == 7,
            "New data merges into a 1.14.0 room: its totals add up, the split holds what was split");

        // Caps: what finds no place is counted, live and in a merge, and a damaged file cannot grow the room.
        var full = new CapturedBenchRoom();
        for (var i = 0; i < CapturedBenchRoom.MaxSkills + 3; i++)
        {
            var skill = new CapturedBenchSkill { Uses = 2 };
            BenchOrder.At(skill.ByOrder, 1).Record("hit", 10);
            full.Add(new CapturedBenchRoom { ByActRef = new() { ["x" + i] = skill }, DotByAura = new() { ["d" + i] = Ticks(4) } });
        }
        assert(full.ByActRef!.Count == CapturedBenchRoom.MaxSkills && full.ByActRefDropped == 3 * 3 && full.DotByAura!.Count == CapturedBenchRoom.MaxDots &&
               full.DotByAuraDropped == 4 * (CapturedBenchRoom.MaxSkills + 3 - CapturedBenchRoom.MaxDots), $"Full rooms count what they leave out; got {full.ByActRefDropped} and {full.DotByAuraDropped}");
        var crowded = Run(Enumerable.Range(0, CapturedBenchRoom.MaxSkills + 1).Select(i => (1.0 + i, Hits("x" + i, (1, "hit", 1, 4299 - i)))).Prepend((0, Join)).ToList());
        assert(crowded.ByActRef!.Count == CapturedBenchRoom.MaxSkills && crowded.ByActRefDropped == 2 && crowded.Hits == CapturedBenchRoom.MaxSkills + 1, "One use and one result dropped; the room's totals keep them");
        var damaged = JsonConvert.DeserializeObject<CapturedBenchRoom>("""{"ByActRef":{"aa":{"Uses":1,"ByOrder":{"7":{"Hits":1},"55":{"Hits":2},"3":null},"ByTargetCount":{"99":{"Uses":1}},"Intervals":{"made-up":{"10":4},"same":{"1234":1},"target":null},"KillToNextUse":null},"a1":null},"DotByAura":{"x":null}}""")!;
        var repaired = new CapturedBenchRoom();
        repaired.Add(damaged);
        assert(repaired.ByActRef!.Keys.Single() == "aa" && repaired.ByActRef["aa"] is { HistogramOverflow: 4 } fixedSkill && fixedSkill.ByOrder.Keys.SequenceEqual(new[] { 6, 9 }) &&
               fixedSkill.ByTargetCount.Keys.Single() == CapturedSkillUseStats.MaxTargetCount && fixedSkill.Intervals.Keys.Single() == "same" && fixedSkill.Intervals["same"].Keys.Single() == 1230 && repaired.DotByAura == null,
            $"A damaged room is brought back into its cells; got {Show(repaired)}");

        foreach (var map in new[] { "trygve", "towerofdoom10", "revenant" })
            assert(CapturedBenchRoom.BenchMaps.Contains(map), "A bench map: " + map);
        Console.WriteLine("   OK: order cells with respawn, foreign hits apart, DoT order, targets, intervals, exact merge of split deltas, 1.14.0 files, caps");
    }

    private static CapturedBenchDot Ticks(int n)
    {
        var dot = new CapturedBenchDot();
        dot.Record(1, n, 10);
        return dot;
    }
}
