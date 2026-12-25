using System.Globalization;
using Skua.Core.Models.Monsters;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;

/// <summary>
/// "spcs": another kind of monster takes over a map slot. All packets are real ones of chaoswar (raw archive and packet_schemas.json,
/// 2026-12-16), cut to slots 23 and 24; only the room number, the arrival times and the ID a "spcs" names are set here.
/// </summary>
internal static class MonsterSwapTests
{
    private const int Gorillaphant = 1193, Horcboar = 1194;

    private const string Join = """
        {"cmd":"moveToArea","strMapName":"chaoswar","areaName":"chaoswar-12345",
        "mondef":[{"strLinkage":"ChaosGorillaphant1","strMonFileName":"ChaosGorillaphant1.swf","MonID":1193,"intLevel":33,"strMonName":"Chaos Gorillaphant","strBehave":"walk","sRace":"Chaos"},
                  {"strLinkage":"HorcBoarChaos","strMonFileName":"HorcBoarChaos.swf","MonID":1194,"intLevel":31,"strMonName":"Chaotic Horcboar","strBehave":"walk","sRace":"Chaos"}],
        "monmap":[{"intRSS":-1,"strFrame":"r9","MonMapID":23,"MonID":1194,"bRed":false},{"intRSS":-1,"strFrame":"r9","MonMapID":23,"MonID":1193,"bRed":false},
                  {"intRSS":-1,"strFrame":"r9","MonMapID":24,"MonID":1193,"bRed":false},{"intRSS":-1,"strFrame":"r9","MonMapID":24,"MonID":1194,"bRed":false}],
        "monBranch":[{"MonMapID":23,"MonID":1194,"intMPMax":100,"intState":1,"iLvl":31,"wDPS":95,"intHP":13220,"intHPMax":13220,"intMP":100,"bRed":false},
                     {"MonMapID":24,"MonID":1193,"intMPMax":100,"intState":1,"iLvl":33,"wDPS":98,"intHP":13620,"intHPMax":13620,"intMP":100,"bRed":false}]}
        """;

    // The kill of 00:14:55 (the Horcboar, level 31: 93 gold) and the one of 00:15:31 (the Gorillaphant, level 33: 99), both in slot 23.
    private const string HorcboarGold = """{"intGold":242,"typ":"m","cmd":"addGoldExp","intExp":0,"bonusGold":149,"id":23}""";
    private const string GorillaphantGold = """{"intGold":257,"typ":"m","cmd":"addGoldExp","intExp":0,"bonusGold":158,"id":23}""";

    private sealed class Room
    {
        private static readonly DateTime Start = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        private DateTime _now = Start;
        public PacketCollectorEngine Engine { get; }

        public Room()
        {
            Engine = new PacketCollectorEngine { CombatClockUtc = () => _now };
            Send(0, Join);
        }

        private void Raw(int atMs, string packet)
        {
            _now = Start.AddMilliseconds(atMs);
            Engine.AtPacketTime(_now, () => Engine.ProcessExtensionPacketJson(packet));
        }

        public void Send(int atMs, string data) => Raw(atMs, "{\"params\":{\"type\":\"json\",\"dataObj\":" + data + "}}");
        public void Text(int atMs, params object[] parts) =>
            Raw(atMs, "{\"params\":{\"type\":\"str\",\"dataObj\":[" + string.Join(",", parts.Select(p => string.Create(CultureInfo.InvariantCulture, $"\"{p}\""))) + "]}}");
        public void Swap(int atMs, int monsterId) => Text(atMs, "spcs", "-1", 23, monsterId);
        public void Respawn(int atMs) => Text(atMs, "respawnMon", "-1", 23);

        public void Kill(int atMs, string reward)
        {
            Send(atMs, """{"cmd":"ct","m":{"23":{"intHP":0}}}""");
            Send(atMs + 20, reward);
        }

        public GameDatabase Take()
        {
            Engine.AtPacketTime(_now.AddMinutes(1), () => Engine.ProcessExtensionPacketJson("""{"params":{"type":"json","dataObj":{"cmd":"cb"}}}"""));
            return Engine.TakeDeltaSnapshot();
        }
    }

    public static void Run(Action<bool, string> assert)
    {
        Console.WriteLine("48. Testing a map slot taken over by another monster (spcs)...");

        // Every kill belongs to the monster whose gold it paid, whichever of the two packets comes first.
        foreach (var swapFirst in new[] { true, false })
        {
            var room = new Room();
            room.Kill(1000, HorcboarGold);
            room.Swap(swapFirst ? 3490 : 3510, Gorillaphant);
            room.Respawn(3500);
            room.Kill(9000, GorillaphantGold);
            room.Swap(11500, Horcboar);
            room.Respawn(11500);
            room.Kill(20000, HorcboarGold);
            var db = room.Take();
            var (boar, phant) = (db.Monsters["id:1194"], db.Monsters["id:1193"]);
            assert(boar.CreditedKills == 2 && boar.KillRewards is { Samples: 2, MinBaseGold: 93, MaxBaseGold: 93 } &&
                   phant.CreditedKills == 1 && phant.KillRewards is { Samples: 1, MinBaseGold: 99, MaxBaseGold: 99 },
                $"Kills follow the slot's monster (swap first: {swapFirst}); got {boar.CreditedKills}/{boar.KillRewards.TotalBaseGold} and {phant.CreditedKills}/{phant.KillRewards.TotalBaseGold}");
            assert(boar.Respawn is { Samples: 1, TotalMs: 2500 } && phant.Respawn is { Samples: 1, TotalMs: 2500 },
                "A respawn time belongs to the monster that died");
            var slot = db.Maps["chaoswar"].Monsters[23];
            assert(slot is { MonsterID: Horcboar, Name: "Chaotic Horcboar", MaxHP: 13220, Level: 31, WeaponDps: 95, Cell: "r9", FileName: "HorcBoarChaos.swf" },
                "The slot's record describes one monster, not a mix of two");
            assert(room.Engine.SessionMonsterSwaps == 2 && db.Maps["chaoswar"].Monsters[24].MonsterID == Gorillaphant, "Only the named slot changes");
        }

        // The same kind again: the usual case, nothing changes.
        var same = new Room();
        same.Kill(1000, HorcboarGold);
        same.Swap(3500, Horcboar);
        same.Respawn(3500);
        same.Kill(9000, HorcboarGold);
        assert(same.Take().Monsters["id:1194"].CreditedKills == 2 && same.Engine.SessionMonsterSwaps == 0, "The same monster comes back");

        // The client's list, read while the slot is dead, already shows the next monster: a late credit is still the old one's.
        var early = new Room();
        early.Send(1000, """{"cmd":"ct","m":{"23":{"intHP":0}}}""");
        early.Swap(1010, Gorillaphant);
        void ClientList(int hp) => early.Engine.RecordMapSnapshot("chaoswar", null, "r9", "Left", null,
            new[] { new Monster { MapID = 23, ID = Gorillaphant, Name = "Chaos Gorillaphant", Cell = "r9", HP = hp, MaxHP = 13620 } });
        ClientList(0);
        early.Send(1020, HorcboarGold);
        early.Respawn(3500);
        ClientList(13620);
        early.Kill(9000, GorillaphantGold);
        var earlyDb = early.Take();
        assert(earlyDb.Monsters["id:1194"].KillRewards.TotalBaseGold == 93 && earlyDb.Monsters["id:1193"].KillRewards.TotalBaseGold == 99,
            "A credit after the announcement and before the respawn is about the monster that died");

        // The respawn was not seen: the next health above 0, or the next death, is the new monster's.
        foreach (var hurt in new[] { true, false })
        {
            var missed = new Room();
            missed.Kill(1000, HorcboarGold);
            missed.Swap(3500, Gorillaphant);
            if (hurt)
                missed.Send(8000, """{"cmd":"ct","m":{"23":{"intHP":5000}}}""");
            missed.Kill(9000, GorillaphantGold);
            assert(missed.Take().Monsters["id:1193"].KillRewards.TotalBaseGold == 99, "A missed respawnMon does not keep the old monster in the slot");
        }

        // A monster the room did not describe: its ID only, with nothing of the old one.
        var unknown = new Room();
        unknown.Kill(1000, HorcboarGold);
        unknown.Swap(3500, 999999);
        unknown.Respawn(3500);
        unknown.Kill(9000, GorillaphantGold);
        var stranger = unknown.Take().Monsters["id:999999"];
        assert(stranger is { Name: "", Level: 0, MaxHP: 0, CreditedKills: 1 }, "An undescribed monster takes no value from the one before it");

        // Not for a slot of this room, or unreadable: ignored. Another room starts with its own monsters.
        var odd = new Room();
        odd.Text(100, "spcs", "-1");
        odd.Text(100, "spcs", "-1", "23");
        odd.Text(100, "spcs", "-1", "x", "1193");
        odd.Text(100, "spcs", "-1", "23", "-5");
        odd.Text(100, "spcs", "-1", "77", "1193");
        odd.Kill(1000, HorcboarGold);
        odd.Swap(1500, Gorillaphant);
        odd.Send(2000, Join);
        odd.Kill(9000, HorcboarGold);
        assert(odd.Take().Monsters["id:1194"].KillRewards.Samples == 2 && odd.Engine.SessionMonsterSwaps == 0, "Unusable announcements and left rooms change nothing");
        Console.WriteLine("   OK: kills, respawn times and the slot follow the announced monster in either packet order; late credits, missed respawns, unknown IDs");
    }
}
