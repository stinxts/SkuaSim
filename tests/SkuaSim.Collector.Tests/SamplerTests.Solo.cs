using Newtonsoft.Json;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Storage;

/// <summary>
/// 42-46. Schema 12: monster data measured alone in the room beside the totals. Same real samples and identities as the rest
/// of the class; the room lists have the key set of the census ("keys:moveToArea.uoBranch"), only the keys read here.
/// </summary>
internal static partial class SamplerTests
{
    // ct_monster_attack, eridanipast, 2026-11-19T03:55:39.476, 03:55:41.930 and 03:55:45.505: three attacks of m:4 on the own character.
    private const string PastAttack1 = """{"p":{"<SELF>":{"intHP":3348}},"sara":[{"iRes":1,"actionResult":{"hp":117,"cInf":"m:4","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":110,"cInf":"m:6","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":90,"cInf":"m:5","type":"hit","tInf":"p:<SELF>"}}],"anims":[{"cInf":"m:4","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"},{"cInf":"m:6","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"},{"cInf":"m:5","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"}],"cmd":"ct"}""";
    private const string PastAttack2 = """{"p":{"<SELF>":{"intHP":3370}},"sara":[{"iRes":1,"actionResult":{"hp":37,"cInf":"m:4","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":35,"cInf":"m:6","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":31,"cInf":"m:5","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":-125,"typ":"d","tInf":"p:<SELF>"}}],"anims":[{"cInf":"m:4","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"},{"cInf":"m:6","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"},{"cInf":"m:5","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"}],"cmd":"ct"}""";
    private const string PastAttack3 = """{"p":{"<SELF>":{}},"sara":[{"iRes":1,"actionResult":{"hp":0,"cInf":"m:4","type":"dodge","tInf":"p:<SELF>"}}],"anims":[{"cInf":"m:4","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"}],"cmd":"ct"}""";

    // proto_str_respawnMon, faerie, 2026-11-21T00:07:36 (arg0 = MonMapID), as ["respawnMon", room, MonMapID].
    private const string PastRespawn = """["respawnMon","-1","4"]""";

    // proto_str_uotls, ultraezrajal, 2026-12-14T04:30:30: arg0 = a player's name, arg1 = its position.
    private const string AllyMoves = """["uotls","-1","allyone","strFrame:r3,strPad:Left"]""";

    // str:exitArea, census shape "args=2:is": the leaving player's ID and name.
    private const string AllyLeaves = """["exitArea","-1","777001","allyone"]""";

    // sysxml_uER, forge, 2026-11-29T19:44:05: a user element for the room (its content masked in the sample).
    private const string SomebodyEnters = "<msg t='sys'><body action='uER' r='123456'><u i='1'><n><![CDATA[allyone]]></n></u></body></msg>";

    private const string Monster = "id:4019";

    private static GameDatabaseStore Store(string path) => new(path, Array.Empty<string>()) { MutexName = TestMutex.Name };

    private static string PastJoin(params string[] players) =>
        Join("eridanipast-123456").Replace("icestormunder", "eridanipast").Replace("\"r2\"", "\"r3\"").Replace("\"MonMapID\":6", "\"MonMapID\":4")
            .Replace("\"mondef\"", $"\"uoBranch\":[{string.Join(",", players.Select(p => $"{{\"strUsername\":\"{p}\",\"uoName\":\"{p}\",\"entType\":\"p\"}}"))}],\"mondef\"");

    /// <summary>A client in the room with these players listed; <paramref name="count"/> = the first Map.PlayerCount read, 1 s later.</summary>
    private static Rig InRoom(int count, params string[] players)
    {
        var r = new Rig();
        r.At(0, PastJoin(players));
        r.E.AtPacketTime(r.Now, () => r.E.RecordCellChange("eridanipast", "r3", "Left"));
        if (count > 0)
            Count(r, 1, count);
        return r;
    }

    private static void Count(Rig r, double seconds, int players)
    {
        r.Now = r.Now.AddSeconds(seconds);
        r.E.AtPacketTime(r.Now, () => r.E.RecordPlayerCount("eridanipast", players));
    }

    private static void Str(Rig r, double seconds, string parts) => r.Raw(seconds, "{\"params\":{\"type\":\"str\",\"dataObj\":" + parts + "}}");

    private static void KillAndRespawn(Rig r, double respawnSeconds = 2.2)
    {
        r.At(1, MonsterDies);
        Str(r, respawnSeconds, PastRespawn);
    }

    /// <summary>Respawn samples as "total/solo" of the spawn and the monster, which must agree.</summary>
    private static string Respawns(GameDatabase db, Action<bool, string> assert)
    {
        var (spawn, monster) = (db.Maps["eridanipast"].Monsters[4], db.Monsters[Monster]);
        var text = $"{spawn.Respawn.Samples}/{spawn.SoloRespawn?.Samples ?? 0}";
        assert(text == $"{monster.Respawn.Samples}/{monster.SoloRespawn?.Samples ?? 0}", "The spawn and the monster count the same samples");
        assert(monster.SoloRespawn == null || monster.SoloRespawn.HistogramSamples == monster.SoloRespawn.Samples, "The solo histogram holds the same samples");
        return text;
    }

    private static void SoloRespawn(Action<bool, string> assert)
    {
        Console.WriteLine("42. Testing solo respawn: alone counts in both, a group or an unknown count only in the total...");
        var alone = InRoom(1, "selfname");
        KillAndRespawn(alone);
        KillAndRespawn(alone, 0.3); // under the 500 ms floor: histogram only, in both
        var db = alone.Take();
        var solo = db.Monsters[Monster].SoloRespawn!;
        assert(solo is { Samples: 1, TotalMs: 2200, MinMs: 2200, MaxMs: 2200, HistogramSamples: 2, HistogramTotalMs: 2500 } &&
               JsonConvert.SerializeObject(solo) == JsonConvert.SerializeObject(db.Monsters[Monster].Respawn) &&
               JsonConvert.SerializeObject(solo) == JsonConvert.SerializeObject(db.Maps["eridanipast"].Monsters[4].SoloRespawn) &&
               alone.E.SessionSoloRespawnSamples == 2, $"Always alone: the solo data equals the total ({JsonConvert.SerializeObject(solo)})");

        void Only(string expected, string what, Rig r)
        {
            var got = Respawns(r.Take(), assert);
            assert(got == expected, $"{what}: expected {expected}, got {got}");
        }
        var group = InRoom(2, "selfname", "allyone");
        KillAndRespawn(group);
        Only("1/0", "Two in the room", group);
        var unread = InRoom(0, "selfname");
        KillAndRespawn(unread);
        Only("1/0", "The count was never read, even though the room list has only the own character", unread);
        var late = InRoom(0, "selfname");
        late.At(1, MonsterDies);
        Count(late, 1, 1);
        Str(late, 1.2, PastRespawn);
        KillAndRespawn(late);
        Only("2/1", "The count read after the kill proves nothing about the kill", late);
        var stale = InRoom(1, "selfname", "allyone");
        KillAndRespawn(stale);
        Only("1/0", "A read of 1 right after a room list with somebody else (the client still shows the old room)", stale);
        var unnamed = InRoom(1);
        unnamed.At(1, PastJoin().Replace("\"uoBranch\":[],", ""));
        Count(unnamed, 1, 1);
        KillAndRespawn(unnamed);
        Only("1/0", "A join without a room list rules nobody out", unnamed);
        Count(unnamed, 2, 1);
        KillAndRespawn(unnamed);
        Only("1/1", "A later read does", unnamed);
        var next = InRoom(1, "selfname");
        next.At(1, PastJoin("selfname"));
        KillAndRespawn(next);
        Only("1/0", "The proof of one room does not reach the next", next);
        var marked = InRoom(0, "selfname");
        marked.Mark(1, "solo", players: 1);
        KillAndRespawn(marked);
        marked.Mark(0.5, "solo", players: 2);
        KillAndRespawn(marked);
        Only("2/1", "The sampler's own reads (once a second) count as reads", marked);
        Console.WriteLine("   OK: alone 1/1 with an equal histogram; group, unread, late, stale, next room only in the total");
    }

    private static void SoloInterrupted(Action<bool, string> assert)
    {
        Console.WriteLine("43. Testing somebody entering between the kill and the respawn: each packet that shows another player ends the proof...");
        var signs = new (string Name, Action<Rig> Send)[]
        {
            ("count of 2", r => Count(r, 0.5, 2)),
            ("uER", r => { r.Now = r.Now.AddSeconds(0.5); r.E.AtPacketTime(r.Now, () => r.E.ProcessServerXml(SomebodyEnters)); }),
            ("userGone", r => { r.Now = r.Now.AddSeconds(0.5); r.E.AtPacketTime(r.Now, () => r.E.ProcessServerXml("<msg t='sys'><body action='userGone' r='123456'><user id='1' /></body></msg>")); }),
            ("exitArea", r => Str(r, 0.5, AllyLeaves)),
            ("uotls (json)", r => r.At(0.5, AllyDeadUotls)),
            ("uotls (str)", r => Str(r, 0.5, AllyMoves)),
            ("initUserData", r => r.At(0.5, """{"cmd":"initUserData","uid":777001,"strFrame":"Enter","strPad":"Spawn","data":{"strUsername":"allyone","intLevel":100}}""")),
            ("initUserDatas", r => r.At(0.5, """{"cmd":"initUserDatas","a":[{"uid":4242,"data":{"strUsername":"selfname"}},{"uid":777001,"data":{"strUsername":"allyone"}}]}""")),
            ("another player's act", r => r.At(0.5, AllyViperM9)),
            ("another player's state only", r => r.At(0.5, """{"cmd":"ct","p":{"<ALLY_2>":{"intMP":70}}}""")),
            ("packets missed", r => r.E.AtPacketTime(r.Now, r.E.NotePacketsMissed))
        };
        foreach (var (name, send) in signs)
        {
            var r = InRoom(1, "selfname");
            r.At(1, MonsterDies);
            send(r);
            Count(r, 0.5, 1);              // already gone at the next read, but too soon to prove it
            Str(r, 1.2, PastRespawn);
            var got = Respawns(r.Take(), assert);
            assert(got == "1/0", $"{name} in the middle: {got}");
            KillAndRespawn(r);
            Count(r, 1, 1);                // alone again
            KillAndRespawn(r);
            got = Respawns(r.Take(), assert);
            assert(got == "2/1", $"{name}: only the kill after a new read counts ({got})");
        }

        // The own packets are no sign of anybody, the own pet's auras (another casterId) included.
        var own = InRoom(1, "selfname");
        own.At(1, MonsterDies);
        foreach (var packet in new[] { OwnAaM9M8, PetBuffOnSelf, OwnUotls, OwnRespawn, PastAttack2 })
            own.At(0.2, packet);
        own.At(0.2, """{"cmd":"initUserData","uid":4242,"data":{"strUsername":"SelfName"}}""");
        Str(own, 0.2, AllyMoves.Replace("allyone", "selfname"));
        Str(own, 0.5, PastRespawn);
        assert(Respawns(own.Take(), assert) == "1/1", "Own packets do not end the proof");
        Console.WriteLine($"   OK: {signs.Length} signs of another player each end it, the own packets do not");
    }

    private static void SoloAttacks(Action<bool, string> assert)
    {
        Console.WriteLine("44. Testing the monster's solo attacks: hits while alone, intervals alone at both attacks...");
        var r = InRoom(0, "selfname");
        r.At(0, """{"cmd":"stu","sta":{"$cai":0.5,"$tdo":0.2279}}""");
        r.At(1, PastAttack1);              // not proven yet
        Count(r, 1, 1);
        r.At(1.454, PastAttack2);          // alone, but not at the attack before
        r.At(3.576, PastAttack3);          // the real gap: alone at both
        r.At(2, PastAttack1);              // alone at both
        r.At(1, AllyDeadUotls);
        r.At(1, PastAttack2);              // somebody else is here
        Count(r, 2.5, 1);
        r.At(0.5, PastAttack1);            // alone again, but not since the attack before
        var db = Keep(r.Take());
        var m = db.Monsters[Monster];
        assert(m.Combat is { AttacksObserved: 6, Hits: 5, Dodges: 1, TotalDamage: 425, MinDamage: 37, MaxDamage: 117, AttackIntervalSamples: 5, MaxTargetsHit: 1 },
            $"The total counts all: {JsonConvert.SerializeObject(m.Combat)}");
        assert(m.SoloCombat is { AttacksObserved: 4, Hits: 3, Dodges: 1, TotalDamage: 271, MinDamage: 37, MaxDamage: 117, AttackIntervalSamples: 2, TotalAttackIntervalMs: 5576, MaxTargetsHit: 1 },
            $"Solo: 4 attacks, 2 intervals: {JsonConvert.SerializeObject(m.SoloCombat)}");
        var detail = db.CombatWorld.Monsters[Monster];
        assert(detail.Intervals.Total == 5 && detail.SoloIntervals.Total == 2 && detail.SoloIntervalMsSum == 5576 && detail.SoloIntervals["3500"] == 1 && detail.SoloIntervals["2000"] == 1,
            $"The swing series is split the same way: {JsonConvert.SerializeObject(detail)}");
        assert(detail.SoloHitsByCai["0.5"] == 3 && detail.Hits.Values.Sum(b => b.HitsByCai["0.5"]) == 5, "The defense met by the solo hits");

        // The older interval runs on through a death; the swing series does not.
        var death = InRoom(1, "selfname");
        death.At(1, PastAttack3);
        KillAndRespawn(death);
        death.At(1, PastAttack3);
        db = Keep(death.Take());
        assert(db.Monsters[Monster].SoloCombat is { AttackIntervalSamples: 1, TotalAttackIntervalMs: 4200 } && db.Monsters[Monster].Combat.AttackIntervalSamples == 1 &&
               db.CombatWorld.Monsters[Monster].SoloIntervals.IsEmpty, "SoloCombat keeps the total's definition, SoloIntervals restarts at a death");
        foreach (var text in Serialized.Select(TestText.WithoutTimes))
            foreach (var forbidden in ForbiddenTexts.Append("4242"))
                assert(!text.Contains(forbidden, StringComparison.OrdinalIgnoreCase), $"A delta holds \"{forbidden}\"");
        Console.WriteLine("   OK: 6 attacks / 4 solo, 5 intervals / 2 solo in both series, no identity kept");
    }

    private static void SoloMigration(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("45. Testing v11 -> v12: every old value kept, the solo members empty, a dated backup...");
        var r = InRoom(2, "selfname", "allyone");
        r.At(1, PastAttack1);
        r.At(2.454, PastAttack2);
        KillAndRespawn(r);
        var old = r.Take();
        old.SchemaVersion = 11;
        var oldText = JsonConvert.SerializeObject(old, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
        assert(new[] { "SoloRespawn", "SoloCombat", "SoloInterval", "SoloHitsByCai" }.All(name => !oldText.Contains(name)), "Without solo data the members are not written: the file is one a v11 collector could have saved");
        var path = Path.Combine(tempDir, "solo-v11", "gamedata.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, oldText);

        var inMemory = JsonConvert.DeserializeObject<GameDatabase>(oldText)!;
        var log = GameDatabaseMigrations.MigrateToCurrent(inMemory, null);
        assert(inMemory.SchemaVersion == 12 && log.Count == 1 && log[0].Contains("v11->v12") && GameDatabaseMigrations.MigrateToCurrent(inMemory, null).Count == 0 &&
               GameDatabaseMigrations.MigrateToV12(inMemory) == "already v12", "One log line, then nothing");
        inMemory.SchemaVersion = 11;
        inMemory.MigrationLog.Clear();
        assert(JsonConvert.SerializeObject(inMemory, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }) == oldText, "Nothing but the version and the log changed");

        var store = Store(path);
        var after = store.FlushDelta(new GameDatabase());
        assert(store.LastMigrationBackupPath is { } backup && Path.GetFileName(backup).StartsWith("gamedata.v11-backup-") && File.ReadAllText(backup) == oldText,
            "The dated backup is the old file");
        var saved = JsonConvert.DeserializeObject<GameDatabase>(File.ReadAllText(path))!;
        assert(saved.SchemaVersion == 12 && saved.Monsters[Monster] is { SoloRespawn: null, SoloCombat: null } && saved.Maps["eridanipast"].Monsters[4].SoloRespawn == null &&
               JsonConvert.SerializeObject(saved.Monsters) == JsonConvert.SerializeObject(old.Monsters) && JsonConvert.SerializeObject(saved.Maps) == JsonConvert.SerializeObject(old.Maps) &&
               JsonConvert.SerializeObject(saved.CombatWorld) == JsonConvert.SerializeObject(old.CombatWorld), "Saved: every old record as it was, no solo data invented");
        Console.WriteLine("   OK: only the version and one log line change");
    }

    private static void SoloMerge(Action<bool, string> assert, string tempDir)
    {
        Console.WriteLine("46. Testing the merge of old and new files (store, inbox, export)...");
        GameDatabase Delta(bool alone)
        {
            var r = alone ? InRoom(1, "selfname") : InRoom(2, "selfname", "allyone");
            r.At(0, """{"cmd":"stu","sta":{"$cai":0.5,"$tdo":0.2279}}""");
            r.At(1, PastAttack1);
            r.At(2.454, PastAttack2);
            KillAndRespawn(r);
            return r.Take();
        }
        void Check(GameDatabase db, int total, int solo, string what)
        {
            var got = Respawns(db, assert);
            var (m, w) = (db.Monsters[Monster], db.CombatWorld.Monsters[Monster]);
            assert(got == $"{total}/{solo}" && m.Combat.Hits == 2 * total && (m.SoloCombat?.Hits ?? 0) == 2 * solo && m.Combat.AttackIntervalSamples == total &&
                   (m.SoloCombat?.AttackIntervalSamples ?? 0) == solo && w.Intervals.Total == total && w.SoloIntervals.Total == solo &&
                   w.SoloIntervalMsSum == 2454 * solo && w.SoloHitsByCai.Total == 2 * solo, $"{what}: {got}, {JsonConvert.SerializeObject(m.SoloCombat)}");
        }
        var old = Delta(alone: false);
        old.SchemaVersion = 11;
        var oldPath = Path.Combine(tempDir, "solo-old-export.json");
        File.WriteAllText(oldPath, JsonConvert.SerializeObject(old));

        var path = Path.Combine(tempDir, "solo-merge", "gamedata.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(oldPath, path);
        Check(Store(path).FlushDelta(Delta(alone: true)), 2, 1, "A new client on an old file");
        Check(Store(path).FlushDelta(Delta(alone: true)), 3, 2, "A second client adds up");
        Check(Store(path).FlushDelta(Delta(alone: false)), 4, 2, "Group data never reaches the solo members");

        var into = GameDatabaseStore.ReadSharedFile(path);
        GameDatabaseStore.MergeInto(into, GameDatabaseStore.ReadSharedFile(oldPath));
        Check(into, 5, 2, "An old export merged into new data");
        var other = GameDatabaseStore.ReadSharedFile(oldPath);
        GameDatabaseStore.MergeInto(other, GameDatabaseStore.ReadSharedFile(path));
        Check(other, 5, 2, "New data merged into an old export");
        Console.WriteLine("   OK: totals add up everywhere, solo data only from solo deltas, an old export loads");
    }
}
