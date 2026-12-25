using Newtonsoft.Json.Linq;
using System.Reflection;
using Skua.Core.Interfaces;
using SkuaSim.Collector;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Parsing;
using SkuaSim.Collector.Storage;

var asmDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VibeSkua", "current", "Assemblies");
AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
{
    var name = new AssemblyName(e.Name).Name + ".dll";
    var p = Path.Combine(asmDir, name);
    return File.Exists(p) ? Assembly.LoadFrom(p) : null;
};

if (OfflineTools.TryRun(args))
    return;

void Assert(bool condition, string message)
{
    if (!condition)
        throw new Exception($"Assertion failed: {message}");
}

// A kill credited to this client: the death in the room plus the server's "addGoldExp" for that MonMapID (real shape,
// sent even with 0 XP/gold). Credited kills stay pending for DropRates.SimultaneousKillWindowMs before they are counted.
void CreditKill(PacketCollectorEngine eng, int monMapId)
{
    eng.RecordMonsterKilled(monMapId);
    eng.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":{\"cmd\":\"addGoldExp\",\"typ\":\"m\",\"intExp\":0,\"intGold\":0,\"id\":" + monMapId + "}}}");
}
const int PendingKillWaitMs = DropRates.SimultaneousKillWindowMs + 100;

Console.WriteLine("1. Verifying plugin discovery (ISkuaPlugin)...");
var pluginAsm = typeof(SkuaSimCollectorPlugin).Assembly;
var pluginTypes = pluginAsm.DefinedTypes.Where(t => typeof(ISkuaPlugin).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract).ToList();
Assert(pluginTypes.Count == 1, $"Expected 1 ISkuaPlugin in assembly, found {pluginTypes.Count}");
var pluginInstance = (ISkuaPlugin)Activator.CreateInstance(pluginTypes[0])!;
Assert(pluginInstance.Name == "SkuaSim Collector", "Plugin name mismatch");
Assert(pluginInstance.Options!.Count == 9, "Expected 9 plugin options");
Console.WriteLine($"   OK: {pluginInstance.Name} ({pluginInstance.Options.Count} options)");

Console.WriteLine("2. Testing packet capture (moveToArea, ct, dropItem, getMapItem, loadShop, getQuests, ccqr)...");
var engine1 = new PacketCollectorEngine();

// Simulate joining ultraezrajal-1234
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "moveToArea",
      "strMapName": "ultraezrajal-1234",
      "strMapFileName": "Map-UltraEzrajal.swf",
      "mondef": [
        {
          "MonID": 4901,
          "strMonName": "Ultra Ezrajal",
          "intLevel": 100,
          "intHP": 15000000,
          "intHPMax": 15000000,
          "strRace": "Chaos",
          "strElement": "Light",
          "strMonFileName": "UltraEzrajal.swf"
        }
      ],
      "monmap": [
        {
          "MonMapID": 1,
          "strFrame": "r2"
        }
      ],
      "monbranch": [
        {
          "MonMapID": 1,
          "MonID": 4901,
          "intHP": 15000000,
          "intHPMax": 15000000
        }
      ]
    }
  }
}
""");

engine1.ProcessClientPacket("%xt%zm%moveToCell%100%r2%Left%");

// Simulate combat tick 1: monster hits player for 4200, crits for 6100, prepares counter attack
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "ct",
      "a": [
        { "cInf": "m:1", "tInf": "p:999", "hp": 4200, "type": "hit" },
        { "cInf": "m:1", "tInf": "p:998", "hp": 6100, "type": "crit" },
        {
          "cInf": "m:1",
          "tInf": "m:1",
          "aura": { "nam": "Counter Attack", "dur": 10, "cat": "buff", "val": 1.0 }
        }
      ],
      "anims": [
        { "cInf": "m:1", "msg": "Ultra Ezrajal prepares a counter attack!" }
      ],
      "m": {
        "1": { "intHP": 5000000 }
      }
    }
  }
}
""");

// Simulate combat tick 2: monster dies (intHP = 0)
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "ct",
      "m": {
        "1": { "intHP": 0 }
      }
    }
  }
}
""");

// The server credits the kill to this client (real addGoldExp shape: sent even with 0 XP/gold)
engine1.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"addGoldExp","typ":"m","intExp":0,"intGold":0,"id":1} } }""");
// Simulate dropItem right after kill
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "dropItem",
      "items": {
        "61890": {
          "ItemID": 61890,
          "sName": "Ezrajal Insignia",
          "sDesc": "Insignia from Ultra Ezrajal.",
          "sType": "Resource",
          "iStk": 100,
          "bTemp": 0,
          "bCoins": 1,
          "bUpg": 0,
          "iQty": 5
        }
      }
    }
  }
}
""");

// Simulate getMapItem + addItems
engine1.ProcessClientPacket("%xt%zm%getMapItem%100%55001%");
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "addItems",
      "items": {
        "77001": {
          "ItemID": 77001,
          "sName": "Ancient Clue",
          "sType": "Quest Item",
          "iStk": 1,
          "bTemp": 1,
          "iQty": 1
        }
      }
    }
  }
}
""");

// Simulate loadShop
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "loadShop",
      "shopinfo": {
        "ShopID": 2031,
        "strName": "Ultra Ezrajal Merge",
        "items": [
          {
            "ShopItemID": 9001,
            "ItemID": 61899,
            "sName": "Empowered Blade",
            "sType": "Sword",
            "iCost": 0,
            "bCoins": 1,
            "iStk": 1,
            "turnin": [
              { "ItemID": 61890, "sName": "Ezrajal Insignia", "iQty": 25 }
            ]
          }
        ]
      }
    }
  }
}
""");

// Simulate getQuests + acceptQuest + ccqr
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "getQuests",
      "quests": {
        "8152": {
          "QuestID": 8152,
          "sName": "Ultra Ezrajal",
          "sDesc": "Defeat Ultra Ezrajal.",
          "bOnce": 0,
          "iLvl": 80,
          "iGold": 250000,
          "iExp": 100000,
          "turnin": [
            { "ItemID": 61891, "iQty": 1 }
          ]
        }
      }
    }
  }
}
""");
engine1.ProcessClientPacket("%xt%zm%acceptQuest%100%8152%");
engine1.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": { "cmd": "acceptQuest", "QuestID": 8152, "bSuccess": 1, "msg": "success" } } }""");
engine1.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "ccqr",
      "QuestID": 8152,
      "bSuccess": 1
    }
  }
}
""");

// Simulate a second client (Army Client 2) killing Ultra Ezrajal again without dropping Insignia
var engine2 = new PacketCollectorEngine();
engine2.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "moveToArea",
      "strMapName": "ultraezrajal-1234",
      "mondef": [ { "MonID": 4901, "strMonName": "Ultra Ezrajal", "intLevel": 100, "intHPMax": 15000000 } ],
      "monmap": [ { "MonMapID": 1, "strFrame": "r2" } ],
      "monbranch": [ { "MonMapID": 1, "MonID": 4901, "intHP": 15000000, "intHPMax": 15000000 } ]
    }
  }
}
""");
engine2.ProcessExtensionPacketJson("""
{
  "params": {
    "type": "json",
    "dataObj": {
      "cmd": "ct",
      "a": [ { "cInf": "m:1", "tInf": "p:777", "hp": 3500, "type": "hit" } ],
      "m": { "1": { "intHP": 0 } }
    }
  }
}
""");

engine2.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"addGoldExp","typ":"m","intExp":0,"intGold":0,"id":1} } }""");
// A death in the room without this client's addGoldExp (another player's kill) is not a kill for drop rates.
var engine3 = new PacketCollectorEngine();
engine3.ProcessExtensionPacketJson("""
{ "params": { "type": "json", "dataObj": { "cmd": "moveToArea", "strMapName": "ultraezrajal-1234",
  "mondef": [ { "MonID": 4901, "strMonName": "Ultra Ezrajal", "intLevel": 100, "intHPMax": 15000000 } ],
  "monmap": [ { "MonMapID": 1, "strFrame": "r2" } ],
  "monbranch": [ { "MonMapID": 1, "MonID": 4901, "intHP": 15000000, "intHPMax": 15000000 } ] } } }
""");
engine3.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": { "cmd": "ct", "m": { "1": { "intHP": 0 } } } } }""");
Thread.Sleep(600); // credited kills stay pending for DropRates.SimultaneousKillWindowMs
Console.WriteLine("3. Testing persistence and multi-client merge in GameDatabaseStore...");
var tempDir = Path.Combine(Path.GetTempPath(), $"skuasim_test_{Guid.NewGuid():N}");
var primaryPath = Path.Combine(tempDir, "gamedata.json");
var mirrorPath = Path.Combine(tempDir, "mirror", "gamedata.json");

try
{
    var store = new GameDatabaseStore(primaryPath, new[] { mirrorPath }) { MutexName = TestMutex.Name };
    store.FlushDelta(engine1.TakeDeltaSnapshot());
    store.FlushDelta(engine2.TakeDeltaSnapshot());
    var merged = store.FlushDelta(engine3.TakeDeltaSnapshot());

    Assert(File.Exists(primaryPath), "Primary gamedata.json not created");
    Assert(File.Exists(mirrorPath), "Mirror gamedata.json not created");
    Assert(merged.TotalFlushesMerged == 3, $"Expected 3 flushes, got {merged.TotalFlushesMerged}");

    var map = merged.Maps["ultraezrajal"];
    Assert(map.Visits == 3, $"Expected 3 map visits, got {map.Visits}");
    Assert(map.Cells.ContainsKey("r2") && map.Cells["r2"].Contains("Left"), "Expected cell r2 with pad Left");
    Assert(map.MapItems[55001].GrantedItemIDs.Contains(77001), "Expected map item 55001 -> item 77001");

    var mon = merged.Monsters["id:4901"];
    Assert(mon.Name == "Ultra Ezrajal", "Monster name mismatch");
    Assert(mon.CreditedKills == 2 && mon.KillCount == 0, $"Expected 2 credited kills across both clients (the uncredited room death is not one), got {mon.CreditedKills} (legacy {mon.KillCount})");
    Assert(mon.Combat.Hits == 2 && mon.Combat.Crits == 1, "Combat hit/crit count mismatch");
    Assert(mon.Combat.MinDamage == 3500 && mon.Combat.MaxDamage == 6100, "Combat min/max damage mismatch");
    Assert(mon.Combat.CounterAttacksObserved >= 1, "Counter-attack not recorded");
    Assert(mon.Auras.ContainsKey("Counter Attack"), "Aura Counter Attack not recorded");
    Assert(mon.Drops[61890].CreditedDropEvents == 1 && mon.Drops[61890].DropEvents == 0 && mon.Drops[61890].RateSource == DropRates.SourceCredited, "Drop count mismatch");
    Assert(mon.Drops[61890].EstimatedDropChance is { } chance61890 && Math.Abs(chance61890 - 0.5) < 0.001, $"Expected 0.5 drop chance (1/2 kills), got {mon.Drops[61890].EstimatedDropChance}");

    Assert(merged.Shops.ContainsKey(2031) && merged.Shops[2031].Items.Count == 1, "Shop 2031 not captured");
    Assert(merged.Quests.ContainsKey(8152) && merged.Quests[8152].Accepts == 1 && merged.Quests[8152].TurnIns == 1 && merged.Quests[8152].AcceptedCount == 0 && merged.Quests[8152].TurnInCount == 0, "Quest 8152 stats mismatch");

    Assert(merged.CollectorVersions.TryGetValue(CollectorInfo.Version, out var flushesByBuild) && flushesByBuild == 3,
        $"Expected 3 flushes recorded for collector {CollectorInfo.Version}");
    Assert(merged.ContributorId == null && merged.ExportedUtc == null, "The collector's own file must not carry a contributor ID");

    // Export for sharing: day-only dates, no migration log, a stable random contributor ID; read back and merge.
    var zipPath = store.ExportForSharing(Path.Combine(tempDir, "exports"));
    Assert(File.Exists(zipPath), "Exported zip not created");
    var shared = GameDatabaseStore.ReadSharedFile(zipPath);
    Assert(Guid.TryParse(shared.ContributorId, out _), "Shared file has no contributor ID");
    Assert(shared.MigrationLog.Count == 0, "Shared file must not carry the migration log");
    Assert(shared.LastUpdatedUtc.TimeOfDay == TimeSpan.Zero && shared.Monsters["id:4901"].LastSeenUtc.TimeOfDay == TimeSpan.Zero,
        "Shared file dates must be cut to the day");
    Assert(shared.Monsters["id:4901"].CreditedKills == 2, "Shared file lost data");
    var zip2 = store.ExportForSharing(Path.Combine(tempDir, "exports2"));
    Assert(GameDatabaseStore.ReadSharedFile(zip2).ContributorId == shared.ContributorId, "Contributor ID must stay the same per install");
    using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
    {
        var gameJson = new StreamReader(archive.GetEntry("gamedata.json")!.Open()).ReadToEnd();
        Assert(!gameJson.Contains("p:777") && !gameJson.Contains(tempDir.Replace("\\", "\\\\")), "Shared file leaked an entity ref or a local path");
    }
    var combined = new GameDatabase();
    GameDatabaseStore.MergeInto(combined, GameDatabaseStore.ReadSharedFile(primaryPath));
    GameDatabaseStore.MergeInto(combined, shared);
    Assert(combined.Monsters["id:4901"].CreditedKills == 4 && combined.CollectorVersions[CollectorInfo.Version] == 6,
        "Two testers' files should add up");
    var bogus = Path.Combine(tempDir, "not_gamedata.json");
    File.WriteAllText(bogus, "{\"hello\": 1}");
    var rejected = false;
    try { GameDatabaseStore.ReadSharedFile(bogus); } catch (InvalidDataException) { rejected = true; }
    Assert(rejected, "A file without collected data must be rejected");

    Console.WriteLine("4. Testing class skills (sAct), stat updates (stu), player combat (ct), enhancements & anonymization...");
    var c1 = new PacketCollectorEngine();
    var c2 = new PacketCollectorEngine();

    c1.SetPlayerCombatContext(
        selfEntityId: 4242,
        className: "Mage",
        level: 10,
        maxHealth: 850,
        weaponEnhPattern: 6, weaponEnhLevel: 10,
        classEnhPattern: 6, classEnhLevel: 10,
        helmEnhPattern: 6, helmEnhLevel: 10,
        capeEnhPattern: 6, capeEnhLevel: 10);

    static string Pext(string dataObj) => "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj + "}}";

    c1.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "sAct",
      "actions": {
        "active": [
          { "id": 1, "actID": 1001, "nam": "Auto attack", "damage": 1.0, "cd": 2000, "mp": 0, "typ": "m", "auto": true },
          { "id": 2, "actID": 1002, "nam": "Fireball", "damage": 1.5, "cd": 3000, "mp": 15, "typ": "m", "desc": "Burns target." },
          { "id": 3, "actID": 1003, "nam": "Arcane Mend", "damage": -1.2, "cd": 8000, "mp": 25, "typ": "h", "desc": "Heals caster." }
        ],
        "passive": [
          { "nam": "Runic Mastery", "desc": "Increases INT by 15%." }
        ]
      }
    }
    """));

    c1.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "stu",
      "sta": {
        "$STR": 12, "$INT": 95, "$END": 40, "$DEX": 25, "$WIS": 60, "$LCK": 18,
        "$ap": 48, "$sp": 210, "$tha": 0.14, "$tcr": 0.11, "$scm": 1.65, "$tdo": 0.08
      }
    }
    """));

    // Outgoing player crit, hit, miss; self heal; incoming monster dodge & hit; another player's ignored hit
    c1.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "a": [
        { "cInf": "p:4242", "tInf": "m:1", "type": "crit", "hp": 320 },
        { "cInf": "p:4242", "tInf": "m:1", "type": "hit", "hp": 180 },
        { "cInf": "p:4242", "tInf": "m:1", "type": "miss", "hp": 0 },
        { "cInf": "p:4242", "tInf": "p:4242", "type": "hit", "hp": -190 },
        { "cInf": "m:1", "tInf": "p:4242", "type": "dodge", "hp": 0 },
        { "cInf": "m:1", "tInf": "p:4242", "type": "hit", "hp": 75 },
        { "cInf": "p:99999", "tInf": "m:1", "type": "crit", "hp": 99999 }
      ]
    }
    """));

    // Verify loadShop captures EnhPatternID & ProcID on shop items
    c2.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "loadShop",
      "shopinfo": {
        "ShopID": 141,
        "sName": "Wizard Enhancements",
        "items": [
          { "ShopItemID": 5001, "ItemID": 51001, "sName": "Wizard Weapon Enh Lv 10", "sType": "Enhancement", "iCost": 250, "iLvl": 10, "EnhPatternID": 6, "ProcID": 0, "sMeta": "Weapon" }
        ]
      }
    }
    """));

    c2.SetPlayerCombatContext(selfEntityId: 8888, className: "Mage", level: 10, maxHealth: 850);
    c2.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "a": [
        { "cInf": "p:8888", "tInf": "m:2", "type": "hit", "hp": 100 },
        { "cInf": "m:2", "tInf": "p:8888", "type": "dodge", "hp": 0 }
      ]
    }
    """));

    store.FlushDelta(c1.TakeDeltaSnapshot());
    var finalDb = store.FlushDelta(c2.TakeDeltaSnapshot());

    Assert(finalDb.Classes.TryGetValue("Mage", out var mage), "Mage class profile missing");
    Assert(mage!.Skills.Count == 3, $"Expected 3 captured skills, got {mage.Skills.Count}");
    Assert(mage.Skills[2].IsHealHint, "Expected Arcane Mend to be flagged IsHealHint");
    Assert(mage.Passives.Count == 1, "Expected 1 passive skill");
    Assert(mage.StatsByLevel.TryGetValue(10, out var lv10) && lv10 is { Intellect: 95, SpellPower: 210 }, "Lv 10 Mage stats mismatch");
    Assert(lv10!.EnhancementSignature == "W6:10|C6:10|H6:10|K6:10", $"Unexpected enh signature: {lv10.EnhancementSignature}");

    // Combat sums across c1 + c2 (notice c1 ignored p:99999)
    Assert(mage.Combat.Crits == 1 && mage.Combat.Hits == 2 && mage.Combat.Misses == 1,
        $"Unexpected Mage hits/crits/misses: {mage.Combat.Hits}/{mage.Combat.Crits}/{mage.Combat.Misses}");
    Assert(mage.Combat.TotalDamageDealt == 600, $"Expected 600 total damage (320+180+100), got {mage.Combat.TotalDamageDealt}");
    Assert(mage.Combat.HealEvents == 1 && mage.Combat.TotalHealingDone == 190, "Expected 1 heal for 190");
    Assert(mage.Combat.AttacksTaken == 3 && mage.Combat.DodgesTaken == 2,
        $"Expected 3 incoming attacks & 2 dodges, got {mage.Combat.AttacksTaken}/{mage.Combat.DodgesTaken}");

    // Combat and stats split by level band, rank (0 = unknown here) and enhancement signature (Phase 3.5 item 16)
    Assert(mage.CombatByProfile.TryGetValue("L1-10|R0|W6:10|C6:10|H6:10|K6:10", out var wizGear)
           && wizGear is { Crits: 1, Hits: 1, Misses: 1, HealEvents: 1, AttacksTaken: 2, DodgesTaken: 1, TotalDamageDealt: 500 },
        $"Wizard-gear combat profile mismatch: {string.Join(", ", mage.CombatByProfile.Keys)}");
    Assert(mage.CombatByProfile.TryGetValue("L1-10|R0|W0:0|C0:0|H0:0|K0:0", out var bare)
           && bare is { Hits: 1, Crits: 0, AttacksTaken: 1, DodgesTaken: 1, TotalDamageDealt: 100 },
        "Unenhanced combat profile mismatch (the second client must not mix into the first one's gear)");
    Assert(mage.CombatByProfile.Count == 2, $"Expected 2 combat profiles, got {mage.CombatByProfile.Count}");
    Assert(mage.StatsByProfile.TryGetValue("10|R0|W6:10|C6:10|H6:10|K6:10", out var lv10Profile) && lv10Profile.Intellect == 95,
        "Stat snapshot by profile missing");
    Assert(ClassProfileKeys.Band(91) == "L91-100" && ClassProfileKeys.Band(100) == "L91-100" && ClassProfileKeys.Band(11) == "L11-20",
        "Level band boundaries");
    // The old pure-set enhancement profile is no longer recorded (replaced by StatsByProfile)
    Assert(!finalDb.Enhancements.ContainsKey(6), "Legacy enhancement profile should not be recorded any more");
    Assert(finalDb.Shops.TryGetValue(141, out var enhShop) && enhShop!.Items[0].EnhancementPatternID == 6,
        "Shop 141 EnhancementPatternID not captured");

    var persistedJson = File.ReadAllText(primaryPath);
    // Match the IDs as standalone numbers only (timestamps such as "...:24.4242123Z" contain the digits by chance).
    static bool ContainsId(string json, string id) =>
        System.Text.RegularExpressions.Regex.IsMatch(json, $@"(?<![\d.]){id}(?!\d)");
    Assert(!ContainsId(persistedJson, "4242") && !ContainsId(persistedJson, "8888"), "Persisted JSON must not leak ephemeral entity IDs");

    Console.WriteLine("5. Testing Army/Ultra upgrades (aura origin, party buffs, animStr, event zones, procs, ct.p deltas & schema sampler)...");
    var bossEng = new PacketCollectorEngine();
    bossEng.SchemaSampler.Enabled = true;
    bossEng.SetPlayerCombatContext(
        selfEntityId: 5050,
        className: "Lord of Order",
        level: 100,
        maxHealth: 3200,
        weaponEnhPattern: 9, weaponEnhLevel: 100,
        selfUsername: "SecretHero",
        weaponProcId: 9); // Valiance

    // Join ultra boss room with Boss (MapID 1, 100000 HP)
    bossEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "moveToArea",
      "strMapName": "ultradage-9999",
      "mondef": [
        { "MonID": 9001, "strMonName": "Dage the Dark Lord", "intLevel": 100, "intHPMax": 100000, "strRace": "Undead" }
      ],
      "monmap": [
        { "MonMapID": 1, "MonID": 9001, "strFrame": "Boss" }
      ],
      "monbranch": [
        { "MonMapID": 1, "MonID": 9001, "intHP": 50000, "intHPMax": 100000, "intLevel": 100 }
      ]
    }
    """));
    bossEng.RecordCellChange("ultradage", "Boss", "Left");

    // Establish initial self HP in ct.p, plus player outgoing hit (counts towards Valiance proc hits) and party buff + Valiance proc + Focus taunt
    bossEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "p": { "SecretHero": { "intHP": 3200, "intState": 2 }, "AllyTwo": { "intHP": 3000, "intState": 2 } },
      "sarsa": [
        {
          "cInf": "p:5050",
          "a": [
            { "tInf": "m:1", "type": "crit", "hp": 4200 },
            { "tInf": "m:1", "type": "hit", "hp": 1800 }
          ]
        }
      ],
      "a": [
        { "cmd": "aura+", "cInf": "p:5050", "tInf": "p:5050,p:6060", "aura": { "nam": "Order of the Lion", "dur": 10, "cat": "buff" } },
        { "cmd": "aura+", "cInf": "p:5050", "tInf": "p:5050", "aura": { "nam": "Valiance", "dur": 12 } },
        { "cmd": "aura+", "cInf": "p:5050", "tInf": "m:1", "aura": { "nam": "Focus", "dur": 6 } },
        { "cmd": "aura++", "cInf": "m:1", "tInf": "p:5050,p:6060", "aura": { "nam": "Noxious Decay", "dur": 8, "stacks": 2 } }
      ],
      "anims": [
        { "cInf": "m:1", "tInf": "p:5050,p:6060", "animStr": "ChargeAttack2", "msg": "Dage charges a dark cleave!" },
        { "cInf": "m:1", "tInf": "p:5050", "animStr": "Attack2" }
      ]
    }
    """));

    // Next ct tick: monster damages self via ct.p delta (-850 HP) + explicit AoE hit on 3 players; then heal via ct.p delta (+500 HP)
    bossEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "p": { "SecretHero": { "intHP": 2350, "intState": 2 } },
      "anims": [
        { "cInf": "m:1", "tInf": "p:5050,p:6060,p:7070", "animStr": "Attack2" }
      ]
    }
    """));
    bossEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "p": { "SecretHero": { "intHP": 2850, "intState": 2 } },
      "a": [
        { "cInf": "m:1", "tInf": "p:5050,p:6060,p:7070", "type": "dodge", "hp": 0 }
      ]
    }
    """));

    // Zone events (A, B, and empty string clear)
    bossEng.ProcessExtensionPacketJson(Pext("""{ "cmd": "event", "args": { "zoneSet": "A" } }"""));
    bossEng.ProcessExtensionPacketJson(Pext("""{ "cmd": "event", "args": { "zoneSet": "B" } }"""));
    bossEng.ProcessExtensionPacketJson(Pext("""{ "cmd": "event", "args": { "zoneSet": "" } }"""));

    var bossDb = store.FlushDelta(bossEng.TakeDeltaSnapshot());
    Assert(bossDb.Monsters.TryGetValue("id:9001", out var dage), "Dage boss record missing");
    // Aura-only entries did NOT pollute AttacksObserved; only the 1 ct.p damage hit (-850) + 1 explicit dodge action were counted!
    Assert(dage!.Combat.Hits == 1 && dage.Combat.TotalDamage == 850 && dage.Combat.Dodges == 1,
        $"Expected Dage Hits=1/Dmg=850/Dodges=1, got Hits={dage.Combat.Hits}/Dmg={dage.Combat.TotalDamage}/Dodges={dage.Combat.Dodges}");
    Assert(dage.Combat.MaxTargetsHit == 3, $"Expected AoE MaxTargetsHit=3, got {dage.Combat.MaxTargetsHit}");

    // Auras separated by CasterType + IsTaunt + Stacking + Boss HP%
    Assert(dage.Auras["Focus"].CasterType == "player" && dage.Auras["Focus"].IsTaunt, "Focus should be player-cast taunt");
    Assert(dage.Auras["Noxious Decay"].CasterType == "monster" && dage.Auras["Noxious Decay"].IsStacking && dage.Auras["Noxious Decay"].MaxStacksObserved == 2,
        "Noxious Decay boss aura metadata mismatch");
    Assert(dage.Auras["Noxious Decay"].MinBossHpPercent is >= 49.0 and <= 51.0,
        $"Expected Boss HP% ~50, got {dage.Auras["Noxious Decay"].MinBossHpPercent}");

    // Boss animStr skill events (both with and without msg!)
    Assert(dage.SkillEvents.ContainsKey("Attack2"), "Attack2 animStr without msg must be captured");
    Assert(dage.SkillEvents.TryGetValue("ChargeAttack2|Dage charges a dark cleave!", out var cleave) &&
           cleave!.AurasInSameTick.Contains("Noxious Decay"),
        "ChargeAttack2 skill event with co-occurring aura missing");

    // Zone events captured on both map and boss
    Assert(bossDb.Maps["ultradage"].ZoneEvents.ContainsKey("A") &&
           bossDb.Maps["ultradage"].ZoneEvents.ContainsKey("B") &&
           bossDb.Maps["ultradage"].ZoneEvents.ContainsKey("(clear)"),
        "Map ZoneEvents A/B/(clear) missing");
    Assert(dage.ZoneEvents.ContainsKey("A"), "Boss ZoneEvents missing");

    // Class party buffs + ct.p heal/damage + dodge attribution
    Assert(bossDb.Classes.TryGetValue("Lord of Order", out var loo), "Lord of Order class missing");
    Assert(loo!.Auras.TryGetValue("Order of the Lion", out var lion) && lion!.IsPartyBuff && lion.TargetScope == "party",
        "Party buff aura not captured on class");
    Assert(loo.Combat.HealEvents == 1 && loo.Combat.TotalHealingDone == 500,
        $"Expected ct.p heal delta 500, got {loo.Combat.HealEvents}x {loo.Combat.TotalHealingDone}");
    Assert(loo.Combat.TotalDamageTaken == 850 && loo.Combat.DodgesTaken == 1,
        $"Expected DmgTaken=850 & Dodges=1, got {loo.Combat.TotalDamageTaken} / {loo.Combat.DodgesTaken}");

    // Procs tracking (Valiance ProcID=9: 2 player hits equipped, 1 proc trigger -> 0.5 rate)
    Assert(bossDb.Procs.TryGetValue(9, out var valiance) &&
           valiance!.Name == "Valiance" &&
           valiance.PlayerHitsWhileEquipped == 2 &&
           valiance.ProcTriggersObserved == 1 &&
           Math.Abs(valiance.EstimatedTriggerRate - 0.5) < 0.001,
        $"Unexpected Valiance proc stats: hits={valiance?.PlayerHitsWhileEquipped}, triggers={valiance?.ProcTriggersObserved}");

    // Packet Schema Sampler anonymization & persistence check
    var schemaPath = Path.Combine(tempDir, "packet_schemas.json");
    bossEng.SchemaSampler.FlushToFiles(schemaPath);
    Assert(File.Exists(schemaPath), "packet_schemas.json not written");
    var schemaText = File.ReadAllText(schemaPath);
    Assert(!schemaText.Contains("SecretHero") && !schemaText.Contains("AllyTwo") && !System.Text.RegularExpressions.Regex.IsMatch(schemaText, @"(?<![0-9.])(5050|6060)(?![0-9])"),
        "packet_schemas.json must redact all player names and entity IDs: " + string.Join(" | ", new[] { "SecretHero", "AllyTwo", "p:5050", "p:6060" }.Where(schemaText.Contains).Select(k => schemaText.Substring(Math.Max(0, schemaText.IndexOf(k) - 120), 160))));
    Assert(schemaText.Contains("<SELF>") && schemaText.Contains("event_zone") && schemaText.Contains("ct_aura_player"),
        "packet_schemas.json missing expected redacted markers or categories");

    var dbTextAfterBoss = File.ReadAllText(primaryPath);
    Assert(!dbTextAfterBoss.Contains("SecretHero") && !dbTextAfterBoss.Contains("AllyTwo") &&
           !System.Text.RegularExpressions.Regex.IsMatch(dbTextAfterBoss, @"(?<![0-9.])5050(?![0-9])"), // not a timestamp's fraction
        "gamedata.json must never leak player names or UIDs");

    Console.WriteLine("6. Testing live AQW protocol fixes (sara actionResult, typ=d HoT, VHL self-dmg guard, stk stacks, updateClass sync, Attack1,Attack2 filter, casterId redaction)...");
    var liveEng = new PacketCollectorEngine();
    liveEng.SchemaSampler.Enabled = true;
    liveEng.SetPlayerCombatContext(
        selfEntityId: 128880,
        className: "Kathool Adept",
        level: 100,
        maxHealth: 3600,
        weaponEnhPattern: 9, weaponEnhLevel: 100,
        selfUsername: "LiveTester",
        weaponProcId: 3); // Awe Blast

    liveEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "moveToArea",
      "strMapName": "genesisgarden-1",
      "mondef": [
        { "MonID": 5160, "strMonName": "Ancient Creature", "intLevel": 90, "intHPMax": 9000, "strRace": "Chaos" },
        { "MonID": 5163, "strMonName": "Long-eared Beast", "intLevel": 90, "intHPMax": 9000, "strRace": "Chaos" }
      ],
      "monmap": [
        { "MonMapID": 8, "MonID": 5160, "strFrame": "r5" },
        { "MonMapID": 9, "MonID": 5163, "strFrame": "r5" }
      ],
      "monbranch": [
        { "MonMapID": 8, "MonID": 5160, "intHP": 9000, "intHPMax": 9000, "intLevel": 90 },
        { "MonMapID": 9, "MonID": 5163, "intHP": 9000, "intHPMax": 9000, "intLevel": 90 }
      ]
    }
    """));
    liveEng.RecordCellChange("genesisgarden", "r5", "Left");

    // Packet A: Player auto + stacking Madness (stk: 4, casterId: 128880) + Awe Blast proc (both actRef="p3", actID=-1 AND aura "Awe Blast" -> count ONCE!)
    liveEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "p": { "LiveTester": { "intHP": 3600, "intState": 2 } },
      "sarsa": [
        { "cInf": "p:128880", "actID": 0, "a": [ { "tInf": "m:9", "type": "crit", "hp": 854, "actRef": "aa" } ] },
        { "cInf": "p:128880", "actID": -1, "a": [ { "tInf": "m:9", "type": "crit", "hp": 1366, "actRef": "p3" } ] }
      ],
      "a": [
        { "cmd": "aura+", "cInf": "p:128880", "tInf": "m:9", "auras": [ { "nam": "Madness", "dur": 10, "stk": 4, "val": 0.8, "casterId": 128880, "casterType": "p" } ] },
        { "cmd": "aura+", "cInf": "p:128880", "tInf": "m:9", "auras": [ { "nam": "Awe Blast", "dur": 10, "casterId": 128880, "casterType": "p" } ] }
      ]
    }
    """));

    // Packet B: Real AQW sara[].actionResult with monster hit (m:9 -> 145), AoE second target (m:9 -> Ally), monster dodge (m:8 -> dodge), HoT (typ="d", hp=-83), and generic "Attack1,Attack2" animStr
    liveEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "p": { "LiveTester": { "intHP": 3538 } },
      "sara": [
        { "actionResult": { "tInf": "p:128880", "type": "hit", "hp": 145, "cInf": "m:9" }, "iRes": 1 },
        { "actionResult": { "tInf": "p:777777", "type": "hit", "hp": 130, "cInf": "m:9" }, "iRes": 1 },
        { "actionResult": { "tInf": "p:128880", "type": "dodge", "hp": 0, "cInf": "m:8" }, "iRes": 1 },
        { "actionResult": { "tInf": "p:128880", "typ": "d", "cInf": "p:128880", "hp": -83 }, "iRes": 1 }
      ],
      "anims": [
        { "tInf": "p:128880", "fx": "m", "animStr": "Attack1,Attack2", "cInf": "m:9" },
        { "tInf": "p:128880", "fx": "m", "animStr": "Attack1,Attack2", "cInf": "m:8" }
      ]
    }
    """));

    // Packet C: Immediate class swap to Void Highlord via updateClass (and ignore another player's updateClass!)
    liveEng.ProcessExtensionPacketJson(Pext("""{ "cmd": "updateClass", "uid": 999999, "sClassName": "Necromancer" }"""));
    liveEng.ProcessExtensionPacketJson(Pext("""{ "cmd": "updateClass", "uid": 128880, "sClassName": "Void Highlord", "iCP": 302500 }"""));

    // Packet D: Immediately after class swap, stu + VHL Shackle self-sacrifice (-1018 HP in ct.p with sarsa player skill, NO monster attack!) + Shackled aura
    liveEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "stu",
      "sta": { "$STR": 300, "$INT": 100, "$END": 420, "$DEX": 210, "$WIS": 120, "$LCK": 350, "$ap": 850, "$sp": 200, "$tha": 0.40, "$tcr": 0.48, "$scm": 1.85, "$tdo": 0.21 }
    }
    """));
    liveEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "p": { "LiveTester": { "intHP": 5090, "intState": 2 } }
    }
    """));
    liveEng.ProcessExtensionPacketJson(Pext("""
    {
      "cmd": "ct",
      "p": { "LiveTester": { "intHP": 4072, "intState": 2 } },
      "sarsa": [
        { "cInf": "p:128880", "actID": 1, "a": [ { "tInf": "m:9", "type": "crit", "hp": 4200, "actRef": "a2" } ] }
      ],
      "a": [
        { "cmd": "aura+", "cInf": "p:128880", "tInf": "p:128880", "auras": [ { "nam": "Shackled", "dur": 15, "casterId": 128880, "casterType": "p" } ] }
      ]
    }
    """));

    // Verify legacy normalization ("Pattern_1" -> "Adventurer" and pruning "Attack1,Attack2" noise)
    var legacyDelta = new GameDatabase();
    legacyDelta.Enhancements[1] = new CapturedEnhancementProfile { PatternID = 1, Name = "Pattern_1", Observations = 5 };
    legacyDelta.Monsters["id:5160"] = new CapturedMonster
    {
        Key = "id:5160",
        ID = 5160,
        Name = "Ancient Creature",
        SkillEvents = new Dictionary<string, CapturedMonsterSkillEvent>(StringComparer.OrdinalIgnoreCase)
        {
            ["Attack1,Attack2"] = new CapturedMonsterSkillEvent { Key = "Attack1,Attack2", AnimStr = "Attack1,Attack2", MaxTargetsHit = 1, TimesObserved = 10 }
        }
    };
    store.FlushDelta(legacyDelta);
    var liveDb = store.FlushDelta(liveEng.TakeDeltaSnapshot());

    // 1. sara[].actionResult hit + AoE MaxTargetsHit + dodge + HoT
    var beast = liveDb.Monsters["id:5163"];
    var creature = liveDb.Monsters["id:5160"];
    Assert(beast.Combat.Hits == 2 && beast.Combat.MinDamage == 130 && beast.Combat.MaxDamage == 145 && beast.Combat.MaxTargetsHit == 2,
        $"Expected Beast sara Hits=2, 130..145, MaxTargets=2 (no VHL 1018 bleed!), got Hits={beast.Combat.Hits}, {beast.Combat.MinDamage}..{beast.Combat.MaxDamage}, MaxTgt={beast.Combat.MaxTargetsHit}");
    Assert(creature.Combat.Dodges == 1 && creature.Combat.Hits == 0,
        $"Expected Creature sara Dodges=1/Hits=0, got Dodges={creature.Combat.Dodges}/Hits={creature.Combat.Hits}");

    // 2. Generic Attack1,Attack2 NOT recorded (and legacy pruned!)
    Assert(!beast.SkillEvents.ContainsKey("Attack1,Attack2") && !creature.SkillEvents.ContainsKey("Attack1,Attack2"),
        "Generic Attack1,Attack2 auto-attack must not pollute SkillEvents");

    // 3. Stacking "stk": 4 parsed on Madness
    Assert(beast.Auras["Madness"].IsStacking && beast.Auras["Madness"].MaxStacksObserved == 4,
        $"Expected Madness IsStacking=true, MaxStacks=4, got {beast.Auras["Madness"].IsStacking}/{beast.Auras["Madness"].MaxStacksObserved}");

    // 4. Class separation (Kathool Adept vs Void Highlord, zero cross-contamination & Necromancer ignored)
    Assert(!liveDb.Classes.ContainsKey("Necromancer"), "Other player's updateClass must be ignored");
    var ka = liveDb.Classes["Kathool Adept"];
    var vhl = liveDb.Classes["Void Highlord"];
    Assert(ka.Auras.ContainsKey("Madness") && !ka.Auras.ContainsKey("Shackled") && !ka.Auras.ContainsKey("Awe Blast"),
        "Kathool Adept auras must contain Madness only (no Shackled cross-bleed, no weapon proc Awe Blast)");
    Assert(ka.Combat.DodgesTaken == 1 && ka.Combat.TotalDamageTaken == 145 && ka.Combat.HealEvents == 1 && ka.Combat.TotalHealingDone == 83,
        $"Expected Kathool sara Dodges=1/DmgTaken=145/Heals=1x83, got Dodges={ka.Combat.DodgesTaken}/Dmg={ka.Combat.TotalDamageTaken}/Heal={ka.Combat.HealEvents}x{ka.Combat.TotalHealingDone}");
    Assert(vhl.Auras.ContainsKey("Shackled") && !vhl.Auras.ContainsKey("Madness") && vhl.InferredStatModel == "Tank Melee",
        $"Expected Void Highlord to cleanly own Shackled + Tank Melee, got model='{vhl.InferredStatModel}'");
    Assert(vhl.Combat.TotalDamageTaken == 0 && vhl.Combat.AttacksTaken == 0,
        $"VHL Shackle -1018 HP sacrifice must NOT count as incoming monster damage, got {vhl.Combat.TotalDamageTaken}");

    // 5. Awe Blast proc counted ONCE (not double-counted by p3 + aura) and p3 hit excluded from denominator
    Assert(liveDb.Procs.TryGetValue(3, out var aweBlast) && aweBlast!.ProcTriggersObserved == 1 && aweBlast.PlayerHitsWhileEquipped == 2,
        $"Expected Awe Blast Triggers=1, EquippedHits=2 (Kathool aa + VHL a2, excluding p3 itself), got Triggers={aweBlast?.ProcTriggersObserved}, Hits={aweBlast?.PlayerHitsWhileEquipped}");

    // 6. Legacy enhancement Pattern_1 normalized to Adventurer
    Assert(liveDb.Enhancements.TryGetValue(1, out var advEnh) && advEnh!.Name == "Adventurer",
        $"Expected Pattern 1 normalized to 'Adventurer', got '{advEnh?.Name}'");

    // 7. PacketSchemaSampler redacts casterId and uid completely AND merges across sessions + retroactively scrubs legacy files
    var liveSchemaPath = Path.Combine(tempDir, "live_packet_schemas.json");
    // Seed a legacy file containing an unredacted numeric casterId and an earlier map sample to verify cross-session merge + scrub
    File.WriteAllText(liveSchemaPath, """
    {
      "Note": "Legacy",
      "LastUpdatedUtc": "2026-11-18T00:00:00Z",
      "Categories": {
        "ct_aura_monster": [
          {
            "CapturedUtc": "2026-11-18T00:00:00Z",
            "Command": "ct",
            "MapContext": "oldmap",
            "Payload": {
              "cmd": "ct",
              "p": { "<SELF>": { "intHP": 3000 } },
              "a": [ { "cmd": "aura+", "cInf": "p:<SELF>", "tInf": "m:1", "auras": [ { "nam": "Madness", "casterId": 555444, "casterType": "p" } ] } ]
            }
          }
        ]
      }
    }
    """);
    liveEng.SchemaSampler.FlushToFiles(liveSchemaPath);
    var liveSchemaText = File.ReadAllText(liveSchemaPath);
    Assert(!TestText.WithoutTimes(liveSchemaText).Contains("128880") && !TestText.WithoutTimes(liveSchemaText).Contains("777777") && !TestText.WithoutTimes(liveSchemaText).Contains("555444") && !liveSchemaText.Contains("LiveTester"),
        "live_packet_schemas.json must redact new and legacy casterId, uid, and username");
    Assert(liveSchemaText.Contains("<SELF_ID>") && liveSchemaText.Contains("updateClass_sample") && liveSchemaText.Contains("oldmap") && liveSchemaText.Contains("genesisgarden"),
        "live_packet_schemas.json must preserve previous session samples while accumulating new maps/categories");

    Console.WriteLine("7. Testing protocol verification sampling (allowlisted packets, command census, skeletons, privacy)...");
    var protoEng = new PacketCollectorEngine();
    protoEng.SchemaSampler.Enabled = true;
    protoEng.SetPlayerCombatContext(
        selfEntityId: 31337, className: "Rogue", level: 20, maxHealth: 1200,
        weaponEnhPattern: 3, weaponEnhLevel: 20, selfUsername: "ProtoTester", weaponProcId: 0);

    void Send(string json) => protoEng.ProcessExtensionPacketJson(json);
    Send("""
    { "params": { "type": "json", "dataObj": {
        "cmd": "moveToArea", "strMapName": "protomap", "strMapFileName": "proto/town.swf",
        "mondef": [ { "MonID": "60", "strMonName": "Proto Skeleton", "iLvl": 3, "sRace": "Undead", "intHPMax": 800 } ],
        "monBranch": [ { "MonMapID": "1", "MonID": "60", "iLvl": 3, "intHP": 800, "intHPMax": 800 } ],
        "uoBranch": [ { "strUsername": "RoomStranger", "uoName": "roomstranger", "entID": 424242, "intLevel": 77 } ]
    } } }
    """);
    Send("""{ "params": { "type": "json", "dataObj": { "cmd": "addGoldExp", "intGold": 12, "intExp": 340, "iCP": 5, "typ": "m", "id": 1 } } }""");
    Send("""{ "params": { "type": "json", "dataObj": { "cmd": "loadInventoryBig", "items": [ { "sName": "SecretPersonalSword", "ItemID": 999001, "CharItemID": 777123, "iRng": 10 } ] } } }""");
    Send("""{ "params": { "type": "json", "dataObj": { "cmd": "mysteryCmd", "someValue": 98765, "label": "SecretValueText", "list": [1, 2, 3] } } }""");
    Send("""{ "params": { "type": "json", "dataObj": { "cmd": "mysteryCmd", "someValue": 1, "label": "x", "list": [] } } }""");
    Send("""{ "params": { "type": "str", "dataObj": [ "respawnMon", "-1", "1" ] } }""");

    var protoSchemaPath = Path.Combine(tempDir, "proto_packet_schemas.json");
    protoEng.SchemaSampler.FlushToFiles(protoSchemaPath);
    var protoText = File.ReadAllText(protoSchemaPath);
    var protoDoc = Newtonsoft.Json.Linq.JObject.Parse(protoText);
    var cats = (Newtonsoft.Json.Linq.JObject)protoDoc["Categories"]!;
    var counts = (Newtonsoft.Json.Linq.JObject)protoDoc["CommandCounts"]!;

    Assert((string?)cats["proto_moveToArea"]?[0]?["Payload"]?["uoBranch"] == "<REDACTED>", "moveToArea must be sampled with the room player list omitted");
    Assert(protoText.Contains("monBranch") && protoText.Contains("iLvl"), "moveToArea sample must keep the monster keys we need to verify");
    Assert(!protoText.Contains("RoomStranger") && !protoText.Contains("roomstranger") && !TestText.WithoutTimes(protoText).Contains("424242") && !protoText.Contains("ProtoTester") && !TestText.WithoutTimes(protoText).Contains("31337"),
        "Protocol samples must not contain other players, the own username or entity IDs");
    Assert(cats["proto_addGoldExp"] != null && protoText.Contains("340"), "addGoldExp must be sampled with its values");
    Assert(cats["proto_loadInventoryBig"] != null && protoText.Contains("SecretPersonalSword") && !TestText.WithoutTimes(protoText).Contains("777123") && cats["skeleton_loadInventoryBig"] == null,
        "The inventory is sampled trimmed (user decision 2026-12-10) with CharItemID redacted");
    Assert(cats["skeleton_mysteryCmd"] != null && !TestText.WithoutTimes(protoText).Contains("98765") && !protoText.Contains("SecretValueText") && protoText.Contains("<int:5>") && protoText.Contains("<str:15>"),
        "Unknown commands must be sampled as value-free skeletons");
    Assert(counts.Value<long>("mysteryCmd") == 2 && counts.Value<long>("loadInventoryBig") == 1 && counts.Value<long>("str:respawnMon") == 1,
        $"Command census must count names only (json and str), got: {counts.ToString(Newtonsoft.Json.Formatting.None)}");

    // A second session merges counts instead of overwriting them.
    var protoEng2 = new PacketCollectorEngine();
    protoEng2.SchemaSampler.Enabled = true;
    protoEng2.ProcessExtensionPacketJson("""{ "params": { "type": "str", "dataObj": [ "respawnMon", "-1", "2" ] } }""");
    protoEng2.SchemaSampler.FlushToFiles(protoSchemaPath);
    var mergedCounts = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(protoSchemaPath))["CommandCounts"]!;
    Assert(mergedCounts.Value<long>("str:respawnMon") == 2 && mergedCounts.Value<long>("mysteryCmd") == 2, "Command counts must accumulate across sessions");
    Console.WriteLine($"   OK: {cats.Count} categories, {counts.Count} command names counted, privacy guarantees held");

    // Fixtures below are REAL anonymized AQW packets captured by the protocol sampler (2026-11-20), trimmed for size.
    Console.WriteLine("8. Testing real-packet parsing (monBranch/iLvl/sRace/wDPS, quest rewards, drop attribution, sampler privacy)...");
    var realEng = new PacketCollectorEngine();
    realEng.SchemaSampler.Enabled = true;
    realEng.ProcessExtensionPacketJson("""
    { "params": { "type": "json", "dataObj":
      {"cmd":"moveToArea","areaId":185480,"areaName":"chaoscrypt-95964","strMapName":"chaoscrypt","strMapFileName":"Mirror/town-ChaosCrypt-22Feb18.swf","intType":1,"sExtra":"",
       "mondef":[{"sRace":"Chaos","strMonName":"Chaorrupted Knight","intLevel":4,"strMonFileName":"Guardcorrupt1.swf","strBehave":"walk","MonID":170,"strLinkage":"Guardcorrupt1"},
                 {"sRace":"Chaos","strMonName":"Chaorrupted Armor","intLevel":5,"strMonFileName":"Seppychaos.swf","strBehave":"walk","MonID":171,"strLinkage":"Seppychaos"}],
       "monmap":[{"MonID":170,"intRSS":-1,"bRed":false,"strFrame":"Crypt","MonMapID":1},{"MonID":170,"intRSS":-1,"bRed":false,"strFrame":"Basement","MonMapID":2}],
       "monBranch":[{"intHP":670,"intHPMax":670,"iLvl":4,"wDPS":9,"MonMapID":1,"MonID":170,"intMP":100,"bRed":false,"intState":1,"intMPMax":100},
                    {"intHP":670,"intHPMax":670,"iLvl":4,"wDPS":9,"MonMapID":2,"MonID":170,"intMP":100,"bRed":false,"intState":1,"intMPMax":100}],
       "uoBranch":[]}
    } }
    """);

    // Real getQuests shape: "reward" rows + "oRewards" item definitions (Elders' Blood quest).
    realEng.ProcessExtensionPacketJson("""
    { "params": { "type": "json", "dataObj": { "cmd": "getQuests", "quests": { "802": {
        "QuestID": 802, "sName": "Elders' Blood", "iExp": 0, "iGold": 0, "iLvl": 1, "bOnce": 0,
        "turnin": [ { "ItemID": 5574, "iQty": 8 } ],
        "oItems": { "5574": { "ItemID": 5574, "sName": "Slain Gorillaphant", "bTemp": true, "sType": "Quest Item", "iStk": 57, "sReqQuests": "795,802" } },
        "reward": [ { "ItemID": 5586, "iType": 0, "iQty": 1, "iRate": 100 } ],
        "oRewards": { "itemsS": { "0": { "ItemID": 5586, "sName": "Elders' Blood", "bTemp": false, "sType": "Item", "iStk": 20, "sReqQuests": "" } } }
    } } } } }
    """);

    // (a) A real monster drop right after a kill is credited to the monster.
    CreditKill(realEng, 1);
    realEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"dropItem","items":{"898":{"ItemID":898,"sName":"Corrupted Armet","sType":"Helm","bTemp":false,"iQty":1,"iStk":1,"sReqQuests":""}}} } }""");
    // (b) The quest reward that arrives right after the turn-in is NOT credited to that same monster.
    realEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"QuestID":802,"msg":"","rewardObj":{"intCoins":0,"intExp":0,"iCP":0,"intGold":0,"typ":"q"},"sName":"Elders' Blood","cmd":"ccqr","bSuccess":1} } }""");
    realEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"dropItem","items":{"5586":{"ItemID":5586,"sName":"Elders' Blood","sType":"Item","bTemp":false,"iQty":1,"iStk":20,"sReqQuests":""}}} } }""");
    // (c) Real addItems carries the player's own inventory state (CharItemID/iQtyNow) — must never reach the samples.
    realEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"msg":"","cmd":"addItems","items":{"8940":{"CharItemID":1483879064,"iQty":1,"bBank":0,"iQtyNow":18}}} } }""");
    // (d) The player's own house must never be sampled; respawnMon (str) is sampled.
    realEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"house","areaName":"house-74055984","areaId":184962,"intType":1,"houseData":{"items":[1,2]},"uoBranch":[]} } }""");
    realEng.ProcessExtensionPacketJson("""{ "params": { "type": "str", "dataObj": [ "respawnMon", "-1", "1" ] } }""");

    Thread.Sleep(PendingKillWaitMs);
    var realDelta = realEng.TakeDeltaSnapshot();
    var knight = realDelta.Monsters["id:170"];
    Assert(knight.Level == 4 && knight.Race == "Chaos" && knight.WeaponDps == 9,
        $"monBranch iLvl / mondef sRace / wDPS must be parsed (got Level={knight.Level}, Race={knight.Race}, WeaponDps={knight.WeaponDps})");
    var cryptSpawn = realDelta.Maps["chaoscrypt"].Monsters[1];
    Assert(cryptSpawn.Level == 4 && cryptSpawn.Cell == "Crypt" && cryptSpawn.WeaponDps == 9, "Map spawn must carry level, cell and wDPS");
    Assert(knight.Drops.ContainsKey(898), "A drop right after a kill must be credited to the killed monster");
    Assert(!knight.Drops.ContainsKey(5586) && realEng.SessionQuestRewardsExcluded >= 1,
        "A quest reward arriving right after the turn-in must not be credited to the monster");
    var eldersQuest = realDelta.Quests[802];
    Assert(eldersQuest.Rewards.Count == 1 && eldersQuest.Rewards[0].ItemID == 5586 && eldersQuest.Rewards[0].ItemName == "Elders' Blood" &&
           eldersQuest.Rewards[0].RewardType == 0 && eldersQuest.Rewards[0].RatePercent == 100,
        "getQuests rewards must be parsed with name, type and rate");

    // (e) Without a recent kill, a drop is never credited to "the first monster in the cell" any more.
    var noKillEng = new PacketCollectorEngine();
    noKillEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"chaoscrypt","mondef":[{"sRace":"Chaos","strMonName":"Chaorrupted Knight","intLevel":4,"MonID":170}],"monmap":[{"MonID":170,"strFrame":"Enter","MonMapID":1}],"monBranch":[{"intHP":670,"intHPMax":670,"iLvl":4,"MonMapID":1,"MonID":170}]} } }""");
    noKillEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"dropItem","items":{"24528":{"ItemID":24528,"sName":"Chaos War Medal","sType":"Resource","bTemp":false,"iQty":1,"iStk":1000}}} } }""");
    var noKillDelta = noKillEng.TakeDeltaSnapshot();
    Assert(noKillDelta.Monsters.Values.All(m => m.Drops.Count == 0) && noKillEng.SessionUnattributedDropsSkipped == 1,
        "A drop with no recent kill must not be attributed to any monster");

    var realSchemaPath = Path.Combine(tempDir, "real_packet_schemas.json");
    realEng.SchemaSampler.FlushToFiles(realSchemaPath);
    var realSchemaText = File.ReadAllText(realSchemaPath);
    Assert(!realSchemaText.Contains("1483879064") && !realSchemaText.Contains("\"iQtyNow\": 18"),
        "addItems samples must not keep CharItemID / iQtyNow");
    Assert(!realSchemaText.Contains("74055984") && !realSchemaText.Contains("houseData\": {"),
        "The player's house must never be sampled");
    Assert(realSchemaText.Contains("proto_str_respawnMon"), "respawnMon string packets must be sampled");

    // Retroactive cleanup: a legacy house sample already on disk is dropped on the next flush.
    var legacyDoc = Newtonsoft.Json.Linq.JObject.Parse(realSchemaText);
    ((Newtonsoft.Json.Linq.JObject)legacyDoc["Categories"]!)["proto_moveToArea"] = Newtonsoft.Json.Linq.JArray.Parse("""
    [ { "CapturedUtc": "2026-11-20T00:00:00Z", "Command": "moveToArea", "MapContext": "house", "ShapeKey": "legacy-house",
        "Payload": { "cmd": "moveToArea", "strMapName": "house", "areaName": "house-74055984", "houseData": { "x": 1 } } } ]
    """);
    legacyDoc.Remove("FilteredWith"); // an older Collector does not write the mark
    File.WriteAllText(realSchemaPath, legacyDoc.ToString());
    var cleanupEng = new PacketCollectorEngine();
    cleanupEng.SchemaSampler.Enabled = true;
    cleanupEng.SchemaSampler.CountCommand("ct");
    cleanupEng.SchemaSampler.FlushToFiles(realSchemaPath);
    Assert(!File.ReadAllText(realSchemaPath).Contains("74055984"), "Legacy house samples must be removed retroactively");
    Console.WriteLine($"   OK: Level/Race/wDPS parsed, quest reward excluded ({realEng.SessionQuestRewardsExcluded}), unattributed drop skipped, privacy rules enforced");

    Console.WriteLine("9. Testing schema v2 (migration + backup, quest-gated rates, passive monsterDrops, map-item quests, occupancy)...");
    // (a) v1 -> v2 migration with a dated backup and provable-error cleanup.
    var v2Dir = Path.Combine(tempDir, "v2");
    Directory.CreateDirectory(v2Dir);
    var v2Path = Path.Combine(v2Dir, "gamedata.json");
    var v1Db = new GameDatabase { SchemaVersion = 1 };
    var viking = new CapturedMonster { Key = "id:700", ID = 700, Name = "Skeletal Viking", KillCount = 100 };
    viking.Drops[1] = new CapturedDropStat { ItemID = 1, ItemName = "Impossible Item", DropEvents = 150, EligibleKills = 150 };
    viking.Drops[2] = new CapturedDropStat { ItemID = 2, ItemName = "Fighter Helm", DropEvents = 40, EligibleKills = 100 };
    viking.Drops[3] = new CapturedDropStat { ItemID = 3, ItemName = "Viking Fragment", Temp = true, DropEvents = 2, EligibleKills = 100 };
    viking.Drops[4] = new CapturedDropStat { ItemID = 4, ItemName = "Bone Dust", DropEvents = 25, EligibleKills = 100 };
    viking.Drops[5] = new CapturedDropStat { ItemID = 5, ItemName = "Treasure Chest", DropEvents = 10, EligibleKills = 100 };
    v1Db.Monsters[viking.Key] = viking;
    v1Db.Items[3] = new CapturedItem { ID = 3, Name = "Viking Fragment", Temp = true };
    File.WriteAllText(v2Path, Newtonsoft.Json.JsonConvert.SerializeObject(v1Db));

    var hints = new SkuaSim.Collector.Storage.QuestCatalogHints();
    hints.RewardItemIds.Add(2);          // Fighter Helm: a quest reward — kept (rewards can also be real drops)
    hints.AddRequirement(3, 500);        // temporary + required by quest 500 -> quest-gated (server sets sReqQuests)
    hints.AddRequirement(5, 600);        // permanent + required by quest 600 -> NOT gated (server leaves sReqQuests empty)
    var v2Store = new GameDatabaseStore(v2Path) { MutexName = TestMutex.Name, QuestHintsProvider = () => hints };
    var migrated = v2Store.FlushDelta(new GameDatabase());
    var mv = migrated.Monsters["id:700"];
    Assert(migrated.SchemaVersion == GameDatabase.CurrentSchemaVersion && migrated.MigrationLog.Count == 11, "Database must be migrated v1->v2->v3->v4->v5->v6->v7->v8->...->v12 with one log entry per step");
    Assert(mv.Drops[4].RateSource == DropRates.SourceLegacy && mv.Drops[3].RateSource == DropRates.SourceNone,
        "Migrated rates are legacy (an unverified one has no source)");
    Assert(v2Store.LastMigrationBackupPath != null && File.Exists(v2Store.LastMigrationBackupPath) &&
           File.ReadAllText(v2Store.LastMigrationBackupPath).Contains("\"SchemaVersion\":1"), "A dated v1 backup must be written before migrating");
    Assert(!mv.Drops.ContainsKey(1), "Impossible drop records (more drops than kills) must be removed");
    Assert(mv.Drops.ContainsKey(2), "Quest rewards that may also be real drops must be kept");
    Assert(mv.Drops[3].QuestGated && mv.Drops[3].RequiredQuestIds.SetEquals(new[] { 500 }) && mv.Drops[3].RateBasis == DropRates.Unverified &&
           mv.Drops[3].EstimatedDropChance == null, "Temporary quest-required drops must become quest-gated with an unverified (null) rate");
    Assert(!mv.Drops[5].QuestGated && mv.Drops[5].RateBasis == DropRates.AllKills, "Permanent quest-required items keep their all-kills rate");
    Assert(mv.Drops[4].RateBasis == DropRates.AllKills && mv.Drops[4].EstimatedDropChance is { } bone && Math.Abs(bone - 0.25) < 0.001, "Normal drops keep their all-kills rate");
    Assert(migrated.Items[3].RequiredByQuestIds.Contains(500), "Items get their requiring quests");
    var backupsBefore = Directory.GetFiles(v2Dir, "gamedata.v1-backup-*.json").Length;
    v2Store.FlushDelta(new GameDatabase());
    Assert(Directory.GetFiles(v2Dir, "gamedata.v1-backup-*.json").Length == backupsBefore, "A v2 file must not be migrated or backed up again");

    // (b) Quest-gated rates are measured only with the quest active (and only once the active list is known).
    var qEng = new PacketCollectorEngine();
    void Join(PacketCollectorEngine e) => e.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"arcangrove","mondef":[{"sRace":"Beast","strMonName":"Gorillaphant","intLevel":10,"MonID":250}],"monmap":[{"MonID":250,"strFrame":"Enter","MonMapID":1}],"monBranch":[{"intHP":900,"intHPMax":900,"iLvl":10,"wDPS":20,"MonMapID":1,"MonID":250}]} } }""");
    Join(qEng);
    CreditKill(qEng, 1); // active list unknown -> not tracked
    qEng.SyncActiveQuests(new[] { 802 });
    Thread.Sleep(450); // the engine deduplicates kills of the same MonMapID reported within 400 ms
    CreditKill(qEng, 1);
    qEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"addItems","items":{"5574":{"ItemID":5574,"sName":"Slain Gorillaphant","bTemp":true,"sType":"Quest Item","iStk":57,"iQty":1,"sReqQuests":"795,802"}}} } }""");
    qEng.SyncActiveQuests(Array.Empty<int>());
    Thread.Sleep(450);
    CreditKill(qEng, 1);
    Thread.Sleep(PendingKillWaitMs);
    var qDelta = qEng.TakeDeltaSnapshot();
    var gorilla = qDelta.Monsters["id:250"];
    var slain = gorilla.Drops[5574];
    Assert(gorilla.CreditedKills == 3 && gorilla.KillCount == 0 && gorilla.CreditedKillsByActiveQuestSet.GetValueOrDefault("802") == 1 &&
           gorilla.CreditedKillsByActiveQuestSet.GetValueOrDefault("") == 1 && gorilla.CreditedKillsByActiveQuestSet.Count == 2,
        $"Kills must be tracked per active quest set only once the list is known (Credited={gorilla.CreditedKills}, sets={string.Join(";", gorilla.CreditedKillsByActiveQuestSet)})");
    Assert(slain.QuestGated && slain.RequiredQuestIds.SetEquals(new[] { 795, 802 }) && slain.CreditedTrackedDropEvents == 1 &&
           slain.CreditedRateBasis == DropRates.QuestActiveKills && slain.RateSource == DropRates.SourceCredited && slain.EstimatedDropChance == 1.0,
        $"A quest-gated drop's rate must use quest-active kills (basis={slain.CreditedRateBasis}, chance={slain.EstimatedDropChance})");

    // (c) Passive official drop list (real monsterDrops shape, items keyed by ItemID): official + gated, no invented rate.
    qEng.ProcessExtensionPacketJson("""
    { "params": { "type": "json", "dataObj": {"cmd":"monsterDrops","MonMapID":1,"items":{
        "104953":{"ItemID":104953,"sName":"Pumpkin Rind","sType":"Quest Item","bTemp":true,"iStk":6,"sReqQuests":"10941","questGated":["Five-Star Service"],"questObjective":["Five-Star Service"]},
        "9001":{"ItemID":9001,"sName":"Gorilla Pelt","sType":"Resource","bTemp":false,"iStk":100,"sReqQuests":""}}} } }
    """);
    var official = qEng.TakeDeltaSnapshot().Monsters["id:250"];
    var rind = official.Drops[104953];
    var pelt = official.Drops[9001];
    Assert(rind.IsOfficialDrop && rind.QuestGated && rind.RequiredQuestIds.Contains(10941) && rind.QuestGatedNames.Contains("Five-Star Service") &&
           rind.DropEvents == 0 && rind.EstimatedDropChance == null, "Official quest-gated drops must be recorded without an invented rate");
    Assert(pelt.IsOfficialDrop && !pelt.QuestGated && pelt.EstimatedDropChance == null && official.OfficialDropsObservedUtc != null,
        "Official drops never observed dropping must have a null rate");

    // (d) Quest-gated map items: requiring quests from sReqQuests + active-quest observations.
    var mEng = new PacketCollectorEngine();
    Join(mEng);
    mEng.SyncActiveQuests(new[] { 7277 });
    mEng.ProcessClientPacket("%xt%zm%getMapItem%1%5044%");
    mEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"addItems","items":{"52566":{"ItemID":52566,"sName":"Star of the Sandsea","bTemp":true,"sType":"Quest Item","iStk":1,"iQty":1,"sReqQuests":"7277"}}} } }""");
    // (e) Room occupancy (peak player count; the client exposes no room cap).
    mEng.RecordPlayerCount("arcangrove-12345", 6);
    mEng.RecordPlayerCount("arcangrove-12345", 4);
    var mDelta = mEng.TakeDeltaSnapshot();
    var mapItem = mDelta.Maps["arcangrove"].MapItems[5044];
    Assert(mapItem.GrantedItemIDs.Contains(52566) && mapItem.RequiredQuestIds.Contains(7277) &&
           mapItem.GrantObservations == 1 && mapItem.ActiveQuestCounts.GetValueOrDefault(7277) == 1, "Map items must record their requiring/active quests");
    Assert(mDelta.Maps["arcangrove"].PeakPlayersObserved == 6 && mDelta.Maps["arcangrove"].PlayerCountSamples == 2, "Peak room occupancy must be recorded");

    // (f) Store merge sums the new counters and recomputes the rate basis from the merged totals.
    var mergeStore = new GameDatabaseStore(Path.Combine(v2Dir, "merge.json")) { MutexName = TestMutex.Name };
    mergeStore.FlushDelta(qDelta);
    mergeStore.FlushDelta(mDelta);
    var mergedV2 = mergeStore.FlushDelta(official.Key == "id:250" ? new GameDatabase { Monsters = { [official.Key] = official } } : new GameDatabase());
    var mg = mergedV2.Monsters["id:250"];
    Assert(mergedV2.SchemaVersion == GameDatabase.CurrentSchemaVersion && mg.CreditedKillsByActiveQuestSet.GetValueOrDefault("802") == 1 && mg.Drops[5574].CreditedRateBasis == DropRates.QuestActiveKills &&
           mg.Drops[104953].IsOfficialDrop && mergedV2.Maps["arcangrove"].PeakPlayersObserved == 6 && mergedV2.Maps["arcangrove"].MapItems[5044].RequiredQuestIds.Contains(7277),
        "Merged database must keep quest-set counters, official flags, map-item quests and peak occupancy");
    Console.WriteLine($"   OK: migrated v1->v2 ({migrated.MigrationLog[0].Split(':').Last().Trim()[..60]}...), gated rates, official drops, map items, peak occupancy");

    Console.WriteLine("10. Testing schema v3 (kill rewards, respawn, quest-set kills, v2->v3 migration)...");
    var v3Eng = new PacketCollectorEngine();
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"chaoscrypt","mondef":[{"sRace":"Chaos","strMonName":"Chaorrupted Wolf","intLevel":12,"MonID":900}],"monmap":[{"MonID":900,"strFrame":"r2","MonMapID":1},{"MonID":900,"strFrame":"r2","MonMapID":2}],"monBranch":[{"intHP":670,"intHPMax":670,"iLvl":12,"wDPS":30,"MonMapID":1,"MonID":900},{"intHP":670,"intHPMax":670,"iLvl":12,"wDPS":30,"MonMapID":2,"MonID":900}]} } }""");

    // (a) Kill rewards from real addGoldExp shapes: totals include the bonus (base = total - bonus); zeros (max level /
    // gold cap) are counted apart; quest rewards (typ "q") are ignored here.
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"bonusGold":18,"intGold":30,"typ":"m","intExp":50,"id":2,"bonusExp":10,"cmd":"addGoldExp"} } }""");
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"intExp":480,"cmd":"addGoldExp","typ":"m","bonusGold":144,"intGold":288,"id":1} } }""");
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"addGoldExp","typ":"m","intExp":0,"intGold":0,"id":1} } }""");
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"typ":"q","intExp":625,"intGold":0,"bonusExp":125,"cmd":"addGoldExp"} } }""");

    // (b) Quest-set kills: an item required by quests 10 and 11 must count a kill with both active only once.
    // Each credited kill adds one more zero-XP/zero-gold reward sample (3 here).
    v3Eng.SyncActiveQuests(new[] { 10, 11 });
    CreditKill(v3Eng, 1);
    CreditKill(v3Eng, 2);
    var respawnFrom = DateTime.UtcNow;
    v3Eng.SyncActiveQuests(new[] { 10 });
    Thread.Sleep(450);
    CreditKill(v3Eng, 1);
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"addItems","items":{"77001":{"ItemID":77001,"sName":"Wolf Fang","bTemp":true,"sType":"Quest Item","iStk":5,"iQty":1,"sReqQuests":"10,11"}}} } }""");

    // (c) Respawn: kill of MonMapID 2 -> ["respawnMon", "-1", "2"] (real str packet layout).
    Thread.Sleep(Math.Max(0, 600 - (int)(DateTime.UtcNow - respawnFrom).TotalMilliseconds));
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "str", "dataObj": [ "respawnMon", "-1", "2" ] } }""");
    v3Eng.ProcessExtensionPacketJson("""{ "params": { "type": "str", "dataObj": [ "respawnMon", "-1", "2" ] } }"""); // duplicate: no pending death
    Thread.Sleep(PendingKillWaitMs);
    var v3Delta = v3Eng.TakeDeltaSnapshot();
    var wolf = v3Delta.Monsters["id:900"];
    var kr = wolf.KillRewards;
    Assert(kr.Samples == 6 && kr.ExpSamples == 2 && kr.TotalBaseExp == 40 + 480 && kr.MinBaseExp == 40 && kr.MaxBaseExp == 480 && kr.ZeroExpSamples == 4 &&
           kr.GoldSamples == 2 && kr.TotalBaseGold == 12 + 144 && kr.ZeroGoldSamples == 4 && Math.Abs(kr.AverageBaseGold - 78) < 0.01,
        $"Kill rewards must store base values and skip zeros (exp={kr.TotalBaseExp}/{kr.ExpSamples}, gold={kr.TotalBaseGold}/{kr.GoldSamples})");
    var fang = wolf.Drops[77001];
    Assert(wolf.CreditedKills == 6 && wolf.CreditedKillsByActiveQuestSet.GetValueOrDefault("10,11") == 2 && wolf.CreditedKillsByActiveQuestSet.GetValueOrDefault("10") == 1 &&
           fang.QuestGated && fang.CreditedEligibleKills == 3 && fang.EstimatedDropChance is { } fangRate && Math.Abs(fangRate - 0.3333) < 0.001,
        $"Each kill must count once for an item required by several active quests (eligible={fang.CreditedEligibleKills}, chance={fang.EstimatedDropChance})");
    var wolfSpawn = v3Delta.Maps["chaoscrypt"].Monsters[2];
    Assert(wolf.Respawn.Samples == 1 && wolfSpawn.Respawn.Samples == 1 && wolfSpawn.Respawn.MinMs >= 500 && wolfSpawn.Respawn.MinMs < 5000,
        $"A respawn sample must be recorded once per death (monster={wolf.Respawn.Samples}, spawn={wolfSpawn.Respawn.Samples}, ms={wolfSpawn.Respawn.MinMs})");

    // (d) v2 -> v3 migration: dated backup, nothing removed, legacy per-quest counts use the max (not the sum).
    var v3Dir = Path.Combine(tempDir, "v3");
    Directory.CreateDirectory(v3Dir);
    var v3Path = Path.Combine(v3Dir, "gamedata.json");
    var legacyDb = new GameDatabase { SchemaVersion = 2 };
    var mumbler = new CapturedMonster { Key = "id:901", ID = 901, Name = "Mumbler", KillCount = 50, TrackedKills = 20 };
    mumbler.KillsWhileQuestActive[10] = 20;
    mumbler.KillsWhileQuestActive[11] = 20;
    mumbler.Drops[77002] = new CapturedDropStat { ItemID = 77002, ItemName = "Mumble", Temp = true, QuestGated = true, RequiredQuestIds = { 10, 11 },
                                                  DropEvents = 10, TrackedDropEvents = 10, EligibleKills = 40, RateBasis = DropRates.QuestActiveKills };
    legacyDb.Monsters[mumbler.Key] = mumbler;
    File.WriteAllText(v3Path, Newtonsoft.Json.JsonConvert.SerializeObject(legacyDb));
    var v3Store = new GameDatabaseStore(v3Path) { MutexName = TestMutex.Name };
    var mergedV3 = v3Store.FlushDelta(v3Delta);
    var mm = mergedV3.Monsters["id:901"].Drops[77002];
    Assert(mergedV3.SchemaVersion == GameDatabase.CurrentSchemaVersion && mergedV3.MigrationLog.Count == 10 && Directory.GetFiles(v3Dir, "gamedata.v2-backup-*.json").Length == 1,
        "A v2 file must be backed up and migrated to v3, then v4 and v5");
    Assert(mm.EligibleKills == 20 && mm.EstimatedDropChance is { } mmRate && Math.Abs(mmRate - 0.5) < 0.001,
        $"Legacy per-quest counts must not be summed (eligible={mm.EligibleKills}, chance={mm.EstimatedDropChance})");
    var mergedWolf = mergedV3.Monsters["id:900"];
    Assert(mergedWolf.KillRewards.TotalBaseExp == 520 && mergedWolf.Respawn.Samples == 1 && mergedV3.Maps["chaoscrypt"].Monsters[2].Respawn.Samples == 1 &&
           mergedWolf.CreditedKillsByActiveQuestSet.GetValueOrDefault("10,11") == 2, "Merge must keep kill rewards, respawn samples and quest-set kills");
    // (e) Base quest reward from the real ccqr rewardObj (quest 7277) and the faction ID -> name catalog from addFaction
    // (keys verified from the live skeleton; the player's rank/rep must not be stored).
    var rewardEng = new PacketCollectorEngine();
    rewardEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"QuestID":7277,"msg":"","rewardObj":{"FactionID":60,"typ":"q","intCoins":0,"intExp":0,"iCP":0,"iRep":150,"intGold":0},"sName":"Star of the Sandsea","cmd":"ccqr","bSuccess":1} } }""");
    rewardEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"addFaction","faction":{"FactionID":"60","CharFactionID":"123456","iRank":"4","iRepToRank":"12500","sName":"Sandsea","iSpillRep":"1500","iRep":"11500","bitSuccess":"1"}} } }""");
    rewardEng.RecordFactionNames(new[] { (13, (string?)"Oasis") });
    // levelUp (keys from the live skeleton): level -> XP to next level; the player's own "xp" is not stored.
    rewardEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"levelUp","intLevel":12,"intExpToLevel":7740,"xp":31} } }""");
    rewardEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"levelUp","intLevel":100,"intExpToLevel":""} } }""");
    var rewardDelta = rewardEng.TakeDeltaSnapshot();
    var obs = rewardDelta.Quests[7277].ObservedReward;
    Assert(obs != null && obs.Rep == 150 && obs.FactionID == 60 && obs.Gold == 0 && obs.Samples == 1, "ccqr rewardObj must be stored as the quest's base reward");
    Assert(rewardDelta.Factions[60].Name == "Sandsea" && rewardDelta.Factions[13].Name == "Oasis", "Faction names must be cataloged");
    Assert(rewardDelta.XpToNextLevel.Count == 1 && rewardDelta.XpToNextLevel[12] == 7740, "levelUp must record level -> XP to next level (cap level skipped)");
    var factionJson = Newtonsoft.Json.JsonConvert.SerializeObject(rewardDelta.Factions);
    Assert(!TestText.WithoutTimes(factionJson).Contains("11500") && !TestText.WithoutTimes(factionJson).Contains("123456") && !factionJson.Contains("iRank"), "The player's faction rank/rep/CharFactionID must never be stored");
    var rewardMerged = new GameDatabase();
    GameDatabaseStore.MergeInto(rewardMerged, rewardDelta);
    GameDatabaseStore.MergeInto(rewardMerged, rewardDelta);
    Assert(rewardMerged.Quests[7277].ObservedReward!.Samples == 2 && rewardMerged.Quests[7277].ObservedReward!.Rep == 150 && rewardMerged.Factions.Count == 2,
        "Merge must keep the latest base reward, count samples and keep faction names");
    // A later turn-in without reputation must not erase the known value (quests 922, 2082... lost theirs), in either merge order,
    // in the engine itself, and with the batch size taken into account (2082: 3 turn-ins paid 2250, one pays 750).
    GameDatabase Rewarded(int rep, int gold, int exp, bool unknown, int minute) => new()
    {
        Quests = { [2082] = new CapturedQuest { ID = 2082, ObservedReward = new CapturedQuestReward { Samples = 1, Rep = rep, FactionID = rep > 0 ? 17 : 0, Gold = gold, Exp = exp, BatchUnknown = unknown,
            LastSeenUtc = new DateTime(2026, 12, 1, 0, minute, 0, DateTimeKind.Utc) } } }
    };
    CapturedQuestReward MergedReward(params GameDatabase[] parts)
    {
        var target = new GameDatabase();
        foreach (var part in parts)
            GameDatabaseStore.MergeInto(target, part);
        return target.Quests[2082].ObservedReward!;
    }
    var paid = Rewarded(750, 2500, 550, false, 0);
    var unpaid = Rewarded(0, 2500, 550, false, 5);
    Assert(MergedReward(paid, unpaid) is { Rep: 750, FactionID: 17, Samples: 2 } && MergedReward(unpaid, paid) is { Rep: 750, FactionID: 17, Samples: 2 }, "A turn-in without reputation keeps the known value");
    Assert(MergedReward(Rewarded(2250, 7500, 1650, true, 0), unpaid) is { Rep: 750, Gold: 2500, BatchUnknown: false }, "A total of unknown batch size is scaled by gold and XP");
    Assert(MergedReward(Rewarded(750, 2500, 550, true, 0), Rewarded(0, 7500, 1650, true, 5)) is { Rep: 2250, Gold: 7500 }, "The scale also works upwards");
    Assert(MergedReward(Rewarded(750, 2500, 551, true, 0), unpaid) is { Rep: 0 }, "Without a common scale the reputation is not guessed");
    rewardEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"QuestID":922,"msg":"","rewardObj":{"FactionID":13,"typ":"q","intCoins":0,"intExp":150,"iCP":0,"iRep":1000,"intGold":150},"sName":"Gift Horse","cmd":"ccqr","bSuccess":1} } }""");
    rewardEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"QuestID":922,"msg":"","rewardObj":{"typ":"q","intCoins":0,"intExp":150,"iCP":0,"intGold":150},"sName":"Gift Horse","cmd":"ccqr","bSuccess":1} } }""");
    Assert(rewardEng.TakeDeltaSnapshot().Quests[922].ObservedReward is { Rep: 1000, FactionID: 13, Gold: 150, Samples: 2 }, "The engine keeps the reputation within one session");

    // (e2) Class points per kill (real addGoldExp sample, Arctic Wolf lv 15) and a sale paired with its request
    // (real sellItem response; the client request carries the item ID, CharItemID/iQtyNow are never stored).
    var cpEng = new PacketCollectorEngine();
    cpEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"icestormarena","mondef":[{"sRace":"None","strMonName":"Arctic Wolf","intLevel":15,"MonID":3986}],"monmap":[{"MonID":3986,"strFrame":"r6","MonMapID":9}],"monBranch":[{"intHP":1130,"intHPMax":1130,"iLvl":15,"wDPS":17,"MonMapID":9,"MonID":3986}]} } }""");
    cpEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"levelUp","intLevel":30,"intExpToLevel":131150,"xp":12} } }""");
    cpEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"updateClass","iCP":10000,"sClassCat":"M2","sClassName":"Rogue","uid":1} } }""");
    cpEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"bonusCP":0,"intGold":90,"bonusGold":45,"cmd":"addGoldExp","id":9,"typ":"m","intExp":150,"iCP":305} } }""");
    cpEng.ProcessClientPacket("%xt%zm%sellItem%1%12345%1%987654%");
    cpEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"bCoins":false,"cmd":"sellItem","intAmount":188,"iQty":1,"iQtyNow":0,"CharItemID":987654} } }""");
    cpEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"bCoins":false,"cmd":"sellItem","intAmount":50,"iQty":1,"iQtyNow":0,"CharItemID":987655} } }"""); // no request: ignored
    var cpDelta = cpEng.TakeDeltaSnapshot();
    var wolfKr = cpDelta.Monsters["id:3986"].KillRewards;
    Assert(wolfKr.CpSamples == 1 && wolfKr.TotalBaseCp == 305 && wolfKr.TotalBaseExp == 150 && wolfKr.TotalBaseGold == 45,
        $"Kill CP must be recorded from iCP - bonusCP (cp={wolfKr.TotalBaseCp}, xp={wolfKr.TotalBaseExp}, gold={wolfKr.TotalBaseGold})");
    Assert(wolfKr.CpByPlayerLevel.Count == 1 && wolfKr.CpByPlayerLevel[30].Samples == 1 && wolfKr.CpByPlayerLevel[30].Average == 305,
        "Kill CP must also be split by the character level (from the last levelUp / live player state)");
    Assert(wolfKr.CpByRankAndLevelGap.Count == 1 && wolfKr.CpByRankAndLevelGap["4|15"].Samples == 1,
        $"Kill CP must be keyed by class rank (10,000 CP = rank 4) and level gap (30 - 15): {string.Join(",", wolfKr.CpByRankAndLevelGap.Keys)}");

    // (e3) Class swap (CoreBots Solo/Farm/Dodge/Boss) and account switch on the same client.
    const string wolfMap = """{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"icestormarena","mondef":[{"sRace":"None","strMonName":"Arctic Wolf","intLevel":15,"MonID":3986}],"monmap":[{"MonID":3986,"strFrame":"r6","MonMapID":9}],"monBranch":[{"intHP":1130,"intHPMax":1130,"iLvl":15,"wDPS":17,"MonMapID":9,"MonID":3986}]} } }""";
    const string wolfKill = """{ "params": { "type": "json", "dataObj": {"bonusCP":0,"intGold":45,"bonusGold":0,"cmd":"addGoldExp","id":9,"typ":"m","intExp":150,"iCP":255} } }""";
    var swapEng = new PacketCollectorEngine();
    swapEng.ProcessExtensionPacketJson(wolfMap);
    swapEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"levelUp","intLevel":30,"intExpToLevel":131150,"xp":12} } }""");
    swapEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"updateClass","iCP":10000,"sClassCat":"M2","sClassName":"Rogue","uid":1} } }""");
    swapEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"updateClass","iCP":0,"sClassCat":"C1","sClassName":"Mage","uid":1} } }""");
    swapEng.ProcessExtensionPacketJson(wolfKill); // the new class (rank 1) earns the CP
    swapEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"loadInventoryBig"} } }"""); // another account logs in
    swapEng.ProcessExtensionPacketJson(wolfMap);
    swapEng.ProcessExtensionPacketJson(wolfKill); // level/rank of the new account not known yet
    var swapKr = swapEng.TakeDeltaSnapshot().Monsters["id:3986"].KillRewards;
    Assert(swapKr.CpSamples == 2 && swapKr.CpByRankAndLevelGap.Count == 1 && swapKr.CpByRankAndLevelGap["1|15"].Samples == 1 &&
           swapKr.CpByPlayerLevel[30].Samples == 1 && swapEng.CharacterContextResets == 1,
        $"A class swap must switch the rank, and a login must drop the previous account's level/rank: {string.Join(",", swapKr.CpByRankAndLevelGap.Keys)}");
    Assert(PacketCollectorEngine.ClassRankForCp(899) == 1 && PacketCollectorEngine.ClassRankForCp(900) == 2 &&
           PacketCollectorEngine.ClassRankForCp(302_499) == 9 && PacketCollectorEngine.ClassRankForCp(302_500) == 10,
        "Class rank thresholds must follow AQW's table (900 … 302,500)");
    var cpMerged = new CapturedKillRewards();
    cpMerged.Merge(wolfKr);
    cpMerged.Merge(wolfKr);
    Assert(cpMerged.CpByPlayerLevel[30].Samples == 2 && cpMerged.CpByPlayerLevel[30].Max == 305, "Per-level CP must merge");
    Assert(cpDelta.SellPrices.Count == 1 && cpDelta.SellPrices[12345].Amount == 188 && !cpDelta.SellPrices[12345].Coins &&
           !Newtonsoft.Json.JsonConvert.SerializeObject(cpDelta.SellPrices).Contains("987654"),
        "A sale must be paired with its request's item ID, without storing CharItemID");

    // (f) A full sample category still accepts a never-seen key set (e.g. a class-points key in addGoldExp), and the
    // key census records key names per command even when samples are full.
    var keySampler = new SkuaSim.Collector.Diagnostics.PacketSchemaSampler { Enabled = true };
    for (var i = 0; i < SkuaSim.Collector.Diagnostics.PacketSchemaSampler.MaxSamplesPerCategory + 3; i++)
        keySampler.TryCaptureProtocol("addGoldExp", Newtonsoft.Json.Linq.JObject.Parse("""{"cmd":"addGoldExp","typ":"m","intExp":50,"intGold":30,"id":2}"""), 0, null, $"map{i}");
    var withCp = Newtonsoft.Json.Linq.JObject.Parse("""{"cmd":"addGoldExp","typ":"m","intExp":50,"intGold":30,"id":2,"iCP":12}""");
    keySampler.TryCaptureProtocol("addGoldExp", withCp, 0, null, "map99");
    keySampler.CountKeySet("addGoldExp", withCp);
    var keyPath = Path.Combine(v3Dir, "key_schemas.json");
    keySampler.FlushToFiles(keyPath);
    var keyDoc = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(keyPath));
    var gExpSamples = (Newtonsoft.Json.Linq.JArray)keyDoc["Categories"]!["proto_addGoldExp"]!;
    Assert(gExpSamples.Count == SkuaSim.Collector.Diagnostics.PacketSchemaSampler.MaxSamplesPerCategory + 1 && gExpSamples.Any(s => s["Payload"]?["iCP"] != null),
        $"A new key set must be sampled even when the category is full (got {gExpSamples.Count})");
    Assert(keyDoc["CommandCounts"]!.Children<Newtonsoft.Json.Linq.JProperty>().Any(p => p.Name == "keys:addGoldExp:cmd,iCP,id,intExp,intGold,typ"),
        "The key census must record the key names of each command");

    // (g) Cell numbers for "move to cell by number" (CoreBots.PvPMove: %xt%zm%mtcid%room%N%), learned from the cell the
    // character is in right after the request (cell names from the collected bludrutbrawl map). A request that did not
    // move the character is not a vote; the most voted name wins after merging.
    var cellEng = new PacketCollectorEngine();
    cellEng.RecordCellNumber("bludrutbrawl-999999", 5, "Enter0", "Morale0C");
    cellEng.RecordCellNumber("bludrutbrawl", 5, "Enter0", "Morale0C");
    cellEng.RecordCellNumber("bludrutbrawl", 4, "Morale0C", "Morale0B");
    cellEng.RecordCellNumber("bludrutbrawl", 7, "Morale0B", "Morale0B"); // did not move: ignored
    cellEng.RecordCellNumber("bludrutbrawl", 4, "Morale0C", "Morale0A"); // a stray vote
    var cellDelta = cellEng.TakeDeltaSnapshot();
    var brawl = cellDelta.Maps["bludrutbrawl"];
    Assert(brawl.CellForNumber(5) == "Morale0C" && brawl.CellNumbers[5]["Morale0C"] == 2 && !brawl.CellNumbers.ContainsKey(7),
        $"Cell numbers must be voted per map (room suffix dropped) and a request without a move ignored: {Newtonsoft.Json.JsonConvert.SerializeObject(brawl.CellNumbers)}");
    var cellDb = new GameDatabase();
    GameDatabaseStore.MergeInto(cellDb, cellDelta);
    var more = new PacketCollectorEngine();
    more.RecordCellNumber("bludrutbrawl", 4, "Morale0C", "Morale0B");
    GameDatabaseStore.MergeInto(cellDb, more.TakeDeltaSnapshot());
    Assert(cellDb.Maps["bludrutbrawl"].CellForNumber(4) == "Morale0B" && cellDb.Maps["bludrutbrawl"].CellNumbers[4]["Morale0B"] == 2,
        "Merged votes must add up and the most voted cell name wins");
    // The mtcid reply and the PvP event/score packets are sampled for verification (real key sets from the census
    // skeletons: PVPE {cmd,team,typ,unm,val}, PVPS {cmd,pvpScore[{k,m,r,v}]}); the player name in "unm" is redacted.
    var pvpSampler = new SkuaSim.Collector.Diagnostics.PacketSchemaSampler { Enabled = true };
    pvpSampler.TryCaptureStringPacket(Newtonsoft.Json.Linq.JArray.Parse("""["mtcid","-1","5"]"""), 0, null, "bludrutbrawl");
    pvpSampler.TryCaptureProtocol("PVPE", Newtonsoft.Json.Linq.JObject.Parse("""{"cmd":"PVPE","team":0,"typ":"kill","unm":"SomePlayer","val":"3"}"""), 0, "SomePlayer", "bludrutbrawl");
    pvpSampler.TryCaptureProtocol("PVPS", Newtonsoft.Json.Linq.JObject.Parse("""{"cmd":"PVPS","pvpScore":[{"k":1,"m":2,"r":3,"v":4},{"k":0,"m":1,"r":0,"v":2}]}"""), 0, null, "bludrutbrawl");
    var pvpPath = Path.Combine(v3Dir, "pvp_schemas.json");
    pvpSampler.FlushToFiles(pvpPath);
    var pvpText = File.ReadAllText(pvpPath);
    Assert(pvpText.Contains("proto_str_mtcid") && pvpText.Contains("proto_PVPE") && pvpText.Contains("proto_PVPS") && !pvpText.Contains("SomePlayer"),
        "mtcid, PVPE and PVPS must be sampled, with the player name redacted");

    // (g2) PvP events and scores are recorded per map (real shapes; the real final-looking sample was
    // [{k:10,m:3,r:4,v:1250},{0,0,0,0}]). A lower score total = a new match; leaving the map ends the match.
    var pvpEng = new PacketCollectorEngine();
    static string PvpPacket(string dataObj) => "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj + "}}";
    pvpEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"moveToArea","strMapName":"bludrutbrawl-100001","strMapFileName":"bludrutbrawl.swf"}"""));
    pvpEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"PVPE","team":0,"typ":"kill","unm":"SomePlayer","val":"Restorer"}"""));
    pvpEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"PVPS","pvpScore":[{"k":1,"m":0,"r":1,"v":100},{"k":0,"m":0,"r":0,"v":0}]}"""));
    pvpEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"PVPS","pvpScore":[{"k":10,"m":3,"r":4,"v":1250},{"k":0,"m":0,"r":0,"v":0}]}"""));
    pvpEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"PVPS","pvpScore":[{"k":0,"m":0,"r":0,"v":0},{"k":1,"m":0,"r":0,"v":50}]}""")); // next match
    pvpEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"moveToArea","strMapName":"battleon-1","strMapFileName":"battleon.swf"}"""));
    var pvpDelta = pvpEng.TakeDeltaSnapshot();
    Assert(pvpDelta.Pvp.TryGetValue("bludrutbrawl", out var brawlPvp), "PvP stats missing for bludrutbrawl");
    Assert(brawlPvp!.Events.GetValueOrDefault("team0:kill:Restorer") == 1 && brawlPvp.ScoreUpdates == 3,
        $"PvP events/score updates mismatch: {Newtonsoft.Json.JsonConvert.SerializeObject(brawlPvp)}");
    Assert(brawlPvp.FinalScores.SequenceEqual(new[] { "10,3,4,1250|0,0,0,0", "0,0,0,0|1,0,0,50" }),
        $"Final scores mismatch: {string.Join(" / ", brawlPvp.FinalScores)}");
    Assert(brawlPvp.Sequence.First() == "E:team0:kill:Restorer" && brawlPvp.Sequence.Count == 4,
        $"PvP sequence mismatch: {string.Join(" ; ", brawlPvp.Sequence)}");
    Assert(!Newtonsoft.Json.JsonConvert.SerializeObject(pvpDelta).Contains("SomePlayer"), "PvP data must not contain player names");
    var pvpDb = new GameDatabase();
    GameDatabaseStore.MergeInto(pvpDb, pvpDelta);
    GameDatabaseStore.MergeInto(pvpDb, pvpDelta);
    Assert(pvpDb.Pvp["bludrutbrawl"].Events["team0:kill:Restorer"] == 2 && pvpDb.Pvp["bludrutbrawl"].FinalScores.Count == 4,
        "Merged PvP stats must add up");

    // (g3) One record per match with the items received in it (to work out the Combat Trophy rule): items during a
    // match go to it; after leaving the map they still count for CapturedPvpMatch.GraceSeconds, then no longer.
    // dropItem/addItems shapes from the real samples (Chaos War Medal dropItem, addItems with iQtyNow).
    var pvpNow = new DateTime(2026, 11, 24, 2, 0, 0, DateTimeKind.Utc);
    var matchEng = new PacketCollectorEngine { PvpClockUtc = () => pvpNow };
    static string TrophyDrop(int dQty) => PvpPacket("{\"cmd\":\"dropItem\",\"items\":{\"4889\":{\"iLvl\":1,\"iStk\":5000,\"ItemID\":4889,\"dID\":4889,\"bCoins\":true,\"iQty\":40,\"dQty\":" + dQty + ",\"sName\":\"Combat Trophy\",\"bTemp\":false,\"sType\":\"Item\",\"sReqQuests\":\"\"}}}");
    matchEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"moveToArea","strMapName":"bludrutbrawl-100001","strMapFileName":"bludrutbrawl.swf"}"""));
    matchEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"PVPE","team":0,"typ":"kill","unm":"SomePlayer","val":"Captain"}"""));
    matchEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"PVPS","pvpScore":[{"k":10,"m":3,"r":4,"v":1250},{"k":0,"m":0,"r":0,"v":0}]}"""));
    matchEng.ProcessExtensionPacketJson(TrophyDrop(3));
    matchEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"PVPS","pvpScore":[{"k":0,"m":0,"r":0,"v":0},{"k":0,"m":0,"r":0,"v":10}]}""")); // next match
    matchEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"addItems","items":{"4889":{"CharItemID":123,"iQty":2,"bBank":false,"iQtyNow":45}}}"""));
    matchEng.ProcessExtensionPacketJson(PvpPacket("""{"cmd":"moveToArea","strMapName":"battleon-1","strMapFileName":"battleon.swf"}"""));
    pvpNow = pvpNow.AddSeconds(5);
    matchEng.ProcessExtensionPacketJson(TrophyDrop(1)); // within the grace window: still the second match
    var midDelta = matchEng.TakeDeltaSnapshot();
    Assert(midDelta.Pvp["bludrutbrawl"].Matches.Count == 1, "A match must stay open for late items until its grace window ends");
    pvpNow = pvpNow.AddSeconds(CapturedPvpMatch.GraceSeconds + 1);
    matchEng.ProcessExtensionPacketJson(TrophyDrop(7)); // too late: not credited
    var matchDb = new GameDatabase();
    GameDatabaseStore.MergeInto(matchDb, midDelta);
    GameDatabaseStore.MergeInto(matchDb, matchEng.TakeDeltaSnapshot());
    var matches = matchDb.Pvp["bludrutbrawl"].Matches;
    Assert(matches.Count == 2, $"Expected 2 matches: {Newtonsoft.Json.JsonConvert.SerializeObject(matches)}");
    Assert(matches[0].FinalScore == "10,3,4,1250|0,0,0,0" && matches[0].Events.GetValueOrDefault("team0:kill:Captain") == 1
        && matches[0].ItemsDropped.GetValueOrDefault("4889:Combat Trophy") == 3 && matches[0].ItemsAdded.Count == 0 && !matches[0].EndedByLeaving,
        $"First match mismatch: {Newtonsoft.Json.JsonConvert.SerializeObject(matches[0])}");
    Assert(matches[1].ItemsAdded.GetValueOrDefault("4889:Combat Trophy") == 2 && matches[1].ItemsDropped.GetValueOrDefault("4889:Combat Trophy") == 1
        && matches[1].EndedByLeaving,
        $"Second match mismatch (late item within the grace window counts, later ones not): {Newtonsoft.Json.JsonConvert.SerializeObject(matches[1])}");
    Assert(!Newtonsoft.Json.JsonConvert.SerializeObject(matchDb).Contains("SomePlayer"), "PvP match data must not contain player names");

    // (h) Drop size: in dropItem, "dQty" is the amount that dropped; "iQty" can be the stack already owned (real samples
    // carry both keys; the legacy sum of iQty gave ~1,400 Undead Energy per drop). Shape from the real Chaos War Medal
    // dropItem sample, with an owned stack of 1,400 and 2 dropped.
    var qtyEng = new PacketCollectorEngine();
    qtyEng.ProcessExtensionPacketJson(wolfMap);
    CreditKill(qtyEng, 9);
    qtyEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"dropItem","items":{"24528":{"iLvl":1,"iStk":1000,"ItemID":24528,"dID":24528,"bCoins":false,"iQty":1400,"dQty":2,"bQuest":1,"sName":"Chaos War Medal","bTemp":false,"sType":"Resource","sReqQuests":""}}} } }""");
    Thread.Sleep(PendingKillWaitMs);
    var medal = qtyEng.TakeDeltaSnapshot().Monsters["id:3986"].Drops[24528];
    Assert(medal.CreditedDropEvents == 1 && medal.QuantitySamples == 1 && medal.AverageQuantity == 2,
        $"The drop size must come from dQty, not from the owned stack in iQty (samples={medal.QuantitySamples}, avg={medal.AverageQuantity})");

    // (i) Server warnings/messages (collector 1.3.0). Shapes and texts from the CoreBots listeners that react to them
    // (MapIsMemberLocked: str ["warning", room, text]; RelogRequieredListener: JSON strMessage); stored anonymized with
    // the preceding client command; messages after a player-targeted command are never stored.
    var msgEng = new PacketCollectorEngine();
    msgEng.SetPlayerCombatContext(1, "Rogue", 50, selfUsername: "SecretHero");
    static string StrPacket(params string[] parts) => "{\"params\":{\"type\":\"str\",\"dataObj\":" + Newtonsoft.Json.JsonConvert.SerializeObject(parts) + "}}";
    msgEng.ProcessExtensionPacketJson(StrPacket("uotls", "-1", "OtherGuy", "afk:false"));
    msgEng.ProcessClientPacket("%xt%zm%cmd%1%tfer%SecretHero%lair-1%Enter%Spawn%");
    msgEng.ProcessExtensionPacketJson(StrPacket("warning", "-1", "\"lair\" is an Membership-Only Map."));
    msgEng.ProcessClientPacket("%xt%zm%cmd%1%tfer%SecretHero%lair-2%Enter%Spawn%");
    msgEng.ProcessExtensionPacketJson(StrPacket("warning", "-1", "\"lair\" is an Membership-Only Map."));
    msgEng.ProcessClientPacket("%xt%zm%buyItem%1%1770%215%4706%");
    msgEng.ProcessExtensionPacketJson("""{"params":{"type":"json","dataObj":{"cmd":"buyItem","bitSuccess":0,"strMessage":"Item is not buyable. Item Inventory full. Re-login to syncronize your real bag slot amount."}}}""");
    msgEng.ProcessExtensionPacketJson(StrPacket("server", "-1", "SecretHero and OtherGuy: 12 seconds left"));
    msgEng.ProcessClientPacket("%xt%zm%whisper%1%hi there%OtherGuy%");
    msgEng.ProcessExtensionPacketJson(StrPacket("warning", "-1", "Player OtherGuy is busy."));
    msgEng.ProcessClientPacket("%xt%zm%cmd%1%goto%SomeoneElse%");
    msgEng.ProcessExtensionPacketJson(StrPacket("warning", "-1", "Player 'SomeoneElse' could not be found."));
    var msgDelta = msgEng.TakeDeltaSnapshot();
    var msgs = msgDelta.ServerMessages;
    string MsgDump() => Newtonsoft.Json.JsonConvert.SerializeObject(msgs.Values.Select(m => $"{m.Kind}|{m.Text}|{string.Join(",", m.PrecededBy.Select(p => p.Key + "=" + p.Value))}"));
    Assert(msgs.TryGetValue("warning|\"<Q>\" is an Membership-Only Map.", out var memberMsg) && memberMsg.Count == 2 && memberMsg.PrecededBy.GetValueOrDefault("cmd:tfer") == 2
        && memberMsg.TargetMaps.GetValueOrDefault("lair") == 2,
        $"The member-map warning must be stored once with count 2 after cmd:tfer: {MsgDump()}");
    Assert(msgs.TryGetValue("json:buyItem|Item is not buyable. Item Inventory full. Re-login to syncronize your real bag slot amount.", out var buyMsg) && buyMsg.PrecededBy.ContainsKey("buyItem"),
        $"A JSON strMessage must be stored with its command and the preceding client command: {MsgDump()}");
    Assert(msgs.ContainsKey("server|<SELF> and <PLAYER>: # seconds left"), $"Own name, room player names and digits must be masked: {MsgDump()}");
    Assert(msgs.Count == 3 && msgEng.SessionServerMessagesSkipped == 2, $"Messages after whisper / slash commands must be skipped: {MsgDump()}");
    var msgJson = Newtonsoft.Json.JsonConvert.SerializeObject(msgDelta);
    Assert(!msgJson.Contains("SecretHero") && !msgJson.Contains("OtherGuy") && !msgJson.Contains("SomeoneElse"), "Server messages must not contain player names");
    var msgDb = new GameDatabase();
    GameDatabaseStore.MergeInto(msgDb, msgDelta);
    GameDatabaseStore.MergeInto(msgDb, msgDelta);
    Assert(msgDb.ServerMessages["warning|\"<Q>\" is an Membership-Only Map."].Count == 4, "Merged server message counts must add up");

    var mergedTwice = v3Store.FlushDelta(new GameDatabase());
    Assert(mergedTwice.Monsters["id:900"].KillRewards.Samples == 6 && Directory.GetFiles(v3Dir, "gamedata.v2-backup-*.json").Length == 1,
        "A current file must not be migrated again and empty flushes must not change counters");
    Console.WriteLine($"   OK: base XP {kr.AverageBaseExp}/kill, base gold {kr.AverageBaseGold}/kill, respawn {wolfSpawn.Respawn.MinMs} ms, quest-set rate {fang.EstimatedDropChance:P1}, v2->v3 migrated");

    Console.WriteLine("11. Testing schema v4 (credited kills, ambiguous AoE kills, legacy vs credited rates, newer-schema guard)...");
    // Sandsea / Enter: Bupers Camel (MonID 531) and Cactus Creeper (532) share the cell. Collector 1.3.x counted every death
    // in the room and credited a drop to the last monster that died, which split each quest item between the two.
    var sEng = new PacketCollectorEngine();
    sEng.ProcessExtensionPacketJson("""{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"sandsea","mondef":[{"sRace":"Beast","strMonName":"Bupers Camel","intLevel":20,"MonID":531},{"sRace":"Plant","strMonName":"Cactus Creeper","intLevel":20,"MonID":532}],"monmap":[{"MonID":531,"strFrame":"Enter","MonMapID":1},{"MonID":532,"strFrame":"Enter","MonMapID":2}],"monBranch":[{"intHP":1000,"intHPMax":1000,"iLvl":20,"MonMapID":1,"MonID":531},{"intHP":1000,"intHPMax":1000,"iLvl":20,"MonMapID":2,"MonID":532}]} } }""");
    const string camelDocument = """{ "params": { "type": "json", "dataObj": {"cmd":"addItems","items":{"6609":{"ItemID":6609,"sName":"Bupers Camel Document","bTemp":true,"sType":"Quest Item","iStk":10,"iQty":1}}} } }""";
    const string creeperHead = """{ "params": { "type": "json", "dataObj": {"cmd":"addItems","items":{"6610":{"ItemID":6610,"sName":"Cactus Creeper Head","bTemp":true,"sType":"Quest Item","iStk":10,"iQty":1}}} } }""";
    // (a) Another player's kill: a death in the room without this client's addGoldExp counts nothing.
    sEng.RecordMonsterKilled(2);
    // (b) A clean credited kill and its drop.
    CreditKill(sEng, 1);
    sEng.ProcessExtensionPacketJson(camelDocument);
    Thread.Sleep(PendingKillWaitMs);
    // (c) One AoE hit kills both monsters: either could have dropped the item, so both kills and the drop are left out.
    CreditKill(sEng, 1);
    CreditKill(sEng, 2);
    sEng.ProcessExtensionPacketJson(creeperHead);
    Thread.Sleep(PendingKillWaitMs);
    // (d) Own camel kill, then another player's creeper dies before the drop arrives: the drop stays with the camel.
    Thread.Sleep(1000); // the same item within 1.5 s is treated as the dropItem/addItems duplicate of one drop
    CreditKill(sEng, 1);
    sEng.RecordMonsterKilled(2);
    sEng.ProcessExtensionPacketJson(camelDocument);
    Thread.Sleep(PendingKillWaitMs);
    var sDelta = sEng.TakeDeltaSnapshot();
    var camel = sDelta.Monsters["id:531"];
    var creeper = sDelta.Monsters["id:532"];
    var doc = camel.Drops[6609];
    Assert(camel.CreditedKills == 2 && camel.AmbiguousCreditedKills == 1 && creeper.CreditedKills == 0 && creeper.AmbiguousCreditedKills == 1 &&
           camel.KillCount == 0 && creeper.KillCount == 0,
        $"Only unambiguous credited kills count (camel {camel.CreditedKills}+{camel.AmbiguousCreditedKills}, creeper {creeper.CreditedKills}+{creeper.AmbiguousCreditedKills})");
    Assert(doc.CreditedDropEvents == 2 && doc.RateSource == DropRates.SourceCredited && doc.EstimatedDropChance == 1.0 && creeper.Drops.Count == 0 && !camel.Drops.ContainsKey(6610),
        $"Drops must follow the credited kill and ambiguous drops must be discarded (doc {doc.CreditedDropEvents}, creeper drops {creeper.Drops.Count})");
    Assert(sDelta.DropAttribution.GetValueOrDefault("kills:ambiguous") == 2 && sDelta.DropAttribution.GetValueOrDefault("drops:ambiguous_discarded") == 1 &&
           sDelta.DropAttribution.GetValueOrDefault("kills:credited") == 2 && sDelta.DropAttribution.Where(p => p.Key.StartsWith("delay_ms:")).Sum(p => p.Value) == 3,
        $"Attribution counters mismatch: {string.Join(", ", sDelta.DropAttribution)}");

    // (e) Rate source: a legacy rate is kept until the credited one rests on enough kills; a measured absence replaces it.
    var mixed = new CapturedMonster { Key = "id:532", ID = 532, Name = "Cactus Creeper", KillCount = 1000, CreditedKills = 20 };
    mixed.Drops[6610] = new CapturedDropStat { ItemID = 6610, ItemName = "Cactus Creeper Head", DropEvents = 250, CreditedDropEvents = 10 };
    mixed.Drops[6609] = new CapturedDropStat { ItemID = 6609, ItemName = "Bupers Camel Document", DropEvents = 260 };
    DropRates.Recompute(mixed);
    Assert(mixed.Drops[6610].RateSource == DropRates.SourceLegacy && mixed.Drops[6610].EstimatedDropChance == 0.25,
        $"Below {DropRates.MinCreditedKillsForRate} credited kills the legacy rate stays (got {mixed.Drops[6610].RateSource} {mixed.Drops[6610].EstimatedDropChance})");
    mixed.CreditedKills = DropRates.MinCreditedKillsForAbsence;
    mixed.Drops[6610].CreditedDropEvents = 150;
    DropRates.Recompute(mixed);
    Assert(mixed.Drops[6610].RateSource == DropRates.SourceCredited && mixed.Drops[6610].EstimatedDropChance == 0.5,
        $"With enough credited kills the credited rate wins (got {mixed.Drops[6610].RateSource} {mixed.Drops[6610].EstimatedDropChance})");
    Assert(mixed.Drops[6609].RateSource == DropRates.SourceCreditedAbsent && mixed.Drops[6609].EstimatedDropChance == null,
        $"An item never dropped in {DropRates.MinCreditedKillsForAbsence} credited kills is absent (got {mixed.Drops[6609].RateSource})");

    // (f) A file written by a newer collector is never rewritten by this one (it would drop the fields it does not know).
    var futurePath = Path.Combine(tempDir, "future", "gamedata.json");
    Directory.CreateDirectory(Path.GetDirectoryName(futurePath)!);
    File.WriteAllText(futurePath, "{\"SchemaVersion\": 99, \"Monsters\": {}}");
    var refusedNewer = false;
    try { new GameDatabaseStore(futurePath) { MutexName = TestMutex.Name }.FlushDelta(sDelta); } catch (InvalidOperationException) { refusedNewer = true; }
    Assert(refusedNewer && File.ReadAllText(futurePath).Contains("99"), "A newer-schema file must not be overwritten");
    Console.WriteLine($"   OK: credited kills camel {camel.CreditedKills} (+{camel.AmbiguousCreditedKills} ambiguous), doc rate {doc.EstimatedDropChance:P0}, legacy/credited/absent sources, newer schema refused");

    Console.WriteLine("12. Testing shared kills across the clients of one PC (one kill, union of drops and quests, respawn, rooms, file journal)...");
    // Real moveToArea shape (chaoscrypt, test 8) with the room instance in "areaName"; MonMapID 3 is a second monster type.
    string CryptRoom(string room) => """
        { "params": { "type": "json", "dataObj": {"cmd":"moveToArea","areaId":185480,"areaName":"ROOM","strMapName":"chaoscrypt",
          "mondef":[{"sRace":"Chaos","strMonName":"Chaorrupted Knight","intLevel":4,"MonID":170},{"sRace":"Chaos","strMonName":"Chaorrupted Armor","intLevel":5,"MonID":171}],
          "monmap":[{"MonID":170,"strFrame":"Crypt","MonMapID":1},{"MonID":170,"strFrame":"Basement","MonMapID":2},{"MonID":171,"strFrame":"Basement","MonMapID":3}],
          "monBranch":[{"intHP":670,"intHPMax":670,"iLvl":4,"wDPS":9,"MonMapID":1,"MonID":170},{"intHP":670,"intHPMax":670,"iLvl":4,"wDPS":9,"MonMapID":2,"MonID":170},
                       {"intHP":900,"intHPMax":900,"iLvl":5,"wDPS":10,"MonMapID":3,"MonID":171}]} } }
        """.Replace("ROOM", room);
    const string GroveRoom = """{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","areaName":"arcangrove-12345","strMapName":"arcangrove","mondef":[{"sRace":"Beast","strMonName":"Gorillaphant","intLevel":10,"MonID":250}],"monmap":[{"MonID":250,"strFrame":"Enter","MonMapID":1}],"monBranch":[{"intHP":900,"intHPMax":900,"iLvl":10,"wDPS":20,"MonMapID":1,"MonID":250}]} } }""";
    const string ArmetDrop = """{ "params": { "type": "json", "dataObj": {"cmd":"dropItem","items":{"898":{"ItemID":898,"sName":"Corrupted Armet","sType":"Helm","bTemp":false,"iQty":1,"iStk":1,"sReqQuests":""}}} } }""";
    const string MedalDrop = """{ "params": { "type": "json", "dataObj": {"cmd":"dropItem","items":{"24528":{"ItemID":24528,"sName":"Chaos War Medal","sType":"Resource","bTemp":false,"iQty":1,"iStk":1000}}} } }""";
    const string SlainAdd = """{ "params": { "type": "json", "dataObj": {"cmd":"addItems","items":{"5574":{"ItemID":5574,"sName":"Slain Gorillaphant","bTemp":true,"sType":"Quest Item","iStk":57,"iQty":1,"sReqQuests":"795,802"}}} } }""";
    void Respawn(PacketCollectorEngine e, int monMapId) => e.ProcessExtensionPacketJson("{ \"params\": { \"type\": \"str\", \"dataObj\": [ \"respawnMon\", \"-1\", \"" + monMapId + "\" ] } }");
    PacketCollectorEngine Client(IKillJournal journal, string joinPacket)
    {
        var e = new PacketCollectorEngine { KillJournal = journal };
        e.ProcessExtensionPacketJson(joinPacket);
        return e;
    }

    var journal = new InMemoryKillJournal();
    var a = Enumerable.Range(0, 3).Select(_ => Client(journal, CryptRoom("chaoscrypt-95964"))).ToArray(); // one army room
    var other = Client(journal, CryptRoom("chaoscrypt-95965"));     // same map, another room
    var again = Client(journal, CryptRoom("chaoscrypt-95967"));     // credited twice without a respawn between
    var aoeX = Client(journal, CryptRoom("chaoscrypt-95966"));
    var aoeY = Client(journal, CryptRoom("chaoscrypt-95966"));
    var noRoom = Client(journal, """{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"chaoscrypt","mondef":[{"sRace":"Chaos","strMonName":"Chaorrupted Knight","intLevel":4,"MonID":170}],"monmap":[{"MonID":170,"strFrame":"Crypt","MonMapID":1}],"monBranch":[{"intHP":670,"intHPMax":670,"iLvl":4,"MonMapID":1,"MonID":170}]} } }""");
    var questA = Client(journal, GroveRoom);
    var questB = Client(journal, GroveRoom);
    var questC = Client(journal, GroveRoom);
    questA.SyncActiveQuests(new[] { 802 });
    questB.SyncActiveQuests(Array.Empty<int>()); // C never syncs: its active quests are unknown
    var journalPath = Path.Combine(tempDir, "journal", FileKillJournal.FileName);
    var f1 = Client(new FileKillJournal(journalPath), CryptRoom("chaoscrypt-95968"));
    var f2 = Client(new FileKillJournal(journalPath), CryptRoom("chaoscrypt-95968"));

    foreach (var e in a) CreditKill(e, 1);
    a[0].ProcessExtensionPacketJson(ArmetDrop); // two clients get the same shared drop, the third is at full stack
    a[1].ProcessExtensionPacketJson(ArmetDrop);
    CreditKill(other, 1);
    CreditKill(again, 2);
    CreditKill(aoeX, 1);
    CreditKill(aoeY, 1);
    CreditKill(aoeY, 3); // a different monster within the ambiguity window on one client: the shared kill is ambiguous
    CreditKill(noRoom, 1);
    CreditKill(questA, 1);
    CreditKill(questB, 1);
    questA.ProcessExtensionPacketJson(SlainAdd);
    CreditKill(f1, 1);
    CreditKill(f2, 1);
    f1.ProcessExtensionPacketJson(ArmetDrop);
    var journalMidway = File.ReadAllText(journalPath);
    Thread.Sleep(PendingKillWaitMs);

    a[2].ProcessExtensionPacketJson(MedalDrop); // late drop (after its own window) still joins the shared kill
    foreach (var e in a.Take(2).Concat(new[] { questA, questB, questC })) Respawn(e, 1);
    foreach (var e in a.Take(2)) CreditKill(e, 1);  // after respawnMon: a new death, shared by two clients
    CreditKill(again, 2);                           // same client again without respawnMon: a new death too
    CreditKill(questA, 1);
    CreditKill(questC, 1);                          // one client with unknown quests: no quest-set entry
    Thread.Sleep(PendingKillWaitMs);

    var crypt = a.Concat(new[] { other, again, aoeX, aoeY, noRoom }).ToList();
    var grove = new[] { questA, questB, questC };
    var later = DateTime.UtcNow.AddSeconds(10);
    foreach (var e in crypt.Concat(grove).Concat(new[] { f1, f2 })) e.CommitDueSharedKills(later);
    var cryptDeltas = crypt.Select(e => e.TakeDeltaSnapshot()).ToList();
    var groveDeltas = grove.Select(e => e.TakeDeltaSnapshot()).ToList();
    var fileDeltas = new[] { f1, f2 }.Select(e => e.TakeDeltaSnapshot()).ToList();
    long Sum(IEnumerable<GameDatabase> ds, Func<GameDatabase, long> f) => ds.Sum(f);
    long Mon(GameDatabase d, string key, Func<CapturedMonster, long> f) => d.Monsters.TryGetValue(key, out var m) ? f(m) : 0;
    long Drop(GameDatabase d, string key, int item, Func<CapturedDropStat, long> f) =>
        d.Monsters.TryGetValue(key, out var m) && m.Drops.TryGetValue(item, out var s) ? f(s) : 0;

    var knightKills = Sum(cryptDeltas, d => Mon(d, "id:170", m => m.CreditedKills));
    Assert(knightKills == 6,
        $"Kills: army room 2 (3 clients, then 2 after respawnMon), other room 1, no-respawn client 2, no room 1 = 6, got {knightKills} " +
        $"[{string.Join("; ", cryptDeltas.Select(d => $"{Mon(d, "id:170", m => m.CreditedKills)}/{string.Join(",", d.DropAttribution.Where(p => p.Key.StartsWith("kills")))}"))}]");
    Assert(Sum(cryptDeltas, d => Mon(d, "id:170", m => m.AmbiguousCreditedKills)) == 1 && Sum(cryptDeltas, d => Mon(d, "id:171", m => m.AmbiguousCreditedKills)) == 1 &&
           Sum(cryptDeltas, d => Mon(d, "id:171", m => m.CreditedKills)) == 0,
        "A kill one client saw as ambiguous is ambiguous for all");
    Assert(Sum(cryptDeltas, d => Drop(d, "id:170", 898, s => s.CreditedDropEvents)) == 1 && Sum(cryptDeltas, d => Drop(d, "id:170", 24528, s => s.CreditedDropEvents)) == 1,
        "A drop received by several clients counts once; a late drop of one client joins the kill");
    // Counted over every client of the journal: crypt 3 + 2 (ambiguous) + 2 (after respawn), grove 2 + 2, single credits 4.
    long Attr(string key) => Sum(cryptDeltas.Concat(groveDeltas), d => d.DropAttribution.GetValueOrDefault(key));
    Assert(Attr("kills:shared_clients:3") == 1 && Attr("kills:shared_clients:2") == 4 && Attr("kills:shared_clients:1") == 4 && journal.OpenKills == 0,
        $"Shared-kill counters: 3 clients {Attr("kills:shared_clients:3")}, 2 clients {Attr("kills:shared_clients:2")}, 1 client {Attr("kills:shared_clients:1")}, open {journal.OpenKills}");

    var journalDeltas = cryptDeltas.Concat(groveDeltas).ToList(); // any client of the journal may commit any room's kill
    var gorillaKills = Sum(journalDeltas, d => Mon(d, "id:250", m => m.CreditedKills));
    var sets = journalDeltas.SelectMany(d => d.Monsters.TryGetValue("id:250", out var m) ? m.CreditedKillsByActiveQuestSet : new Dictionary<string, long>()).ToList();
    Assert(gorillaKills == 2 && sets.Count == 1 && sets[0].Key == "802" && sets[0].Value == 1 &&
           Sum(journalDeltas, d => Drop(d, "id:250", 5574, s => s.CreditedTrackedDropEvents)) == 1,
        $"Active quests are the union of the clients' (802 + none = 802); one unknown list leaves the kill out of the quest sets (kills {gorillaKills}, sets {string.Join(";", sets)})");

    Assert(Sum(fileDeltas, d => Mon(d, "id:170", m => m.CreditedKills)) == 1 && Sum(fileDeltas, d => Drop(d, "id:170", 898, s => s.CreditedDropEvents)) == 1,
        "Two collectors sharing the journal file count one kill");
    Assert(journalMidway.Contains("chaoscrypt-95968") && journalMidway.Contains(f1.ClientToken) && JObject.Parse(File.ReadAllText(journalPath))["Kills"] is JArray { Count: 0 },
        "The journal file holds the open kill (room + anonymous tokens) and is emptied once it is counted");
    Console.WriteLine($"   OK: {knightKills} knight kills from 12 credits, shared drop counted once, quest union, file journal");

    Console.WriteLine("13. Testing schema v5 (merged stu state: partial packets, every stu key, v4->v5 migration)...");
    {
        static string StuPext(string dataObj) => "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj + "}}";
        // Real anonymized stu payloads from packet_schemas.json: a full packet (oaklore, with tempSta and wDPS) and a
        // partial one (ultrawarden: LCK, AP and SP changed, the other primaries omitted).
        const string fullStu = """
        {"tempSta":{"ba":{"INT":47,"LCK":19,"WIS":19,"END":9},"he":{"INT":58,"LCK":23,"WIS":23,"END":12},"Weapon":{"INT":71,"LCK":28,"WIS":28,"END":15},"ar":{"INT":58,"LCK":23,"WIS":23,"END":12}},
         "sta":{"$cdi":1,"$WIS":181,"$cpi":1,"_INT":194,"$ap":70,"$cpo":1,"$cao":1.1,"$tcr":0.2882,"_END":118,"$scm":2.8232,"$cdo":1.2,"$smb":0,"$cai":1,"$LCK":181,"_WIS":88,"$cho":1,"_DEX":65,"$STR":35,"$tha":0.2142,"$chi":1,"$dsh":50,"$cmo":1.6258,"$INT":428,"$sp":983,"$shb":0,"_LCK":88,"$DEX":65,"$cmc":1,"$cmi":0.3742,"_STR":35,"$thi":0.0794,"$END":166,"$tdo":0.1744},
         "cmd":"stu","wDPS":77}
        """;
        const string partialStu = """
        {"cmd":"stu","sta":{"$thi":0.2224,"$tha":0.414,"$LCK":630,"$ap":1073,"$scm":5.5,"$sp":1073,"$tcr":0.3705,"$tdo":0.2519}}
        """;
        PacketCollectorEngine Engine()
        {
            var e = new PacketCollectorEngine();
            e.SetPlayerCombatContext(selfEntityId: 4242, className: "Stu Mage", level: 50, maxHealth: 1800,
                weaponEnhPattern: 6, weaponEnhLevel: 50, classEnhPattern: 6, classEnhLevel: 50);
            return e;
        }

        // Partial packet alone: not every primary stat is known yet, so no snapshot (v4 recorded STR/INT/END/DEX/WIS = 0).
        var alone = Engine();
        alone.ProcessExtensionPacketJson(StuPext(partialStu));
        var aloneDelta = alone.TakeDeltaSnapshot();
        Assert(!aloneDelta.Classes.TryGetValue("Stu Mage", out var aloneCls) || aloneCls.StatsByLevel.Count == 0,
            "A partial stu packet alone must not record a snapshot");

        // Full then partial: the partial packet's keys replace those values, the others stay from the full packet.
        var mergedEngine = Engine();
        mergedEngine.ProcessExtensionPacketJson(StuPext(fullStu));
        mergedEngine.ProcessExtensionPacketJson(StuPext(partialStu));
        var mergedDelta = mergedEngine.TakeDeltaSnapshot();
        var snap = mergedDelta.Classes["Stu Mage"].StatsByLevel[50];
        Assert(snap is { Strength: 35, Intellect: 428, Endurance: 166, Dexterity: 65, Wisdom: 181, Luck: 630, AttackPower: 1073, SpellPower: 1073 } &&
               Math.Abs(snap.Haste - 0.414) < 1e-9 && Math.Abs(snap.CriticalMultiplier - 5.5) < 1e-9 && Math.Abs(snap.HitChance!.Value - 0.2224) < 1e-9,
            $"Merged stats: STR/INT/END/DEX/WIS from the full packet, LCK/AP/SP/haste/crit/hit from the partial one; got STR {snap.Strength} LCK {snap.Luck} AP {snap.AttackPower}");
        Assert(snap.Modifiers != null && snap.Modifiers["cao"] == 1.1 && snap.Modifiers["cdo"] == 1.2 && snap.Modifiers["dsh"] == 50 &&
               snap.Modifiers["cmi"] == 0.3742 && !snap.Modifiers.ContainsKey("STR") && !snap.Modifiers.ContainsKey("tha") && snap.Modifiers.Count == 14,
            $"Every other $ key is kept without the $ (14 in this packet); got [{string.Join(", ", snap.Modifiers?.Keys ?? Enumerable.Empty<string>())}]");
        Assert(snap.BaseStats != null && snap.BaseStats["INT"] == 194 && snap.BaseStats["STR"] == 35 && snap.BaseStats.Count == 6 &&
               snap.ItemStats != null && snap.ItemStats["Weapon"]["INT"] == 71 && snap.ItemStats.Count == 4 && snap.WeaponDps == 77,
            "Base stats (_STR…), per-piece stats (tempSta) and wDPS are kept");

        // Store merge: a newer snapshot without the v5 fields keeps the older ones.
        var dir = Path.Combine(tempDir, "v5");
        Directory.CreateDirectory(dir);
        var v5Store = new GameDatabaseStore(Path.Combine(dir, "gamedata.json")) { MutexName = TestMutex.Name };
        v5Store.FlushDelta(mergedDelta);
        var plain = new GameDatabase();
        plain.Classes["Stu Mage"] = new CapturedClassProfile { Name = "Stu Mage" };
        plain.Classes["Stu Mage"].StatsByLevel[50] = new CapturedLevelStatSnapshot { Level = 50, Samples = 1, Strength = 36, Intellect = 430, Endurance = 166, Dexterity = 65, Wisdom = 181, Luck = 630 };
        var afterPlain = v5Store.FlushDelta(plain).Classes["Stu Mage"].StatsByLevel[50];
        Assert(afterPlain.Strength == 36 && afterPlain.Modifiers?["cao"] == 1.1 && afterPlain.WeaponDps == 77,
            "Merging a snapshot without v5 fields updates the stats and keeps the stu extras");

        // v4 -> v5: only snapshots with 3+ primary stats at 0 (recorded from partial packets) are removed.
        var v4 = new GameDatabase { SchemaVersion = 4 };
        var ap = new CapturedClassProfile { Name = "ArchPaladin" };
        ap.StatsByLevel[100] = new CapturedLevelStatSnapshot { Level = 100, Luck = 629, AttackPower = 966, SpellPower = 966 };
        ap.StatsByLevel[99] = new CapturedLevelStatSnapshot { Level = 99, Strength = 400, Intellect = 120, Endurance = 300, Dexterity = 200, Wisdom = 100, Luck = 0 };
        ap.StatsByProfile["L100|R10|bad"] = new CapturedLevelStatSnapshot { Level = 100, Luck = 629, SpellPower = 966 };
        ap.StatsByProfile["L99|R10|ok"] = new CapturedLevelStatSnapshot { Level = 99, Strength = 400, Intellect = 120, Endurance = 300, Dexterity = 200, Wisdom = 100, Luck = 50 };
        v4.Classes["ArchPaladin"] = ap;
        var log = GameDatabaseMigrations.MigrateToCurrent(v4, null);
        Assert(v4.SchemaVersion == GameDatabase.CurrentSchemaVersion && log.Count == 8 && log[0].Contains("removed 2 stat snapshot") &&
               ap.StatsByLevel.Keys.SequenceEqual(new[] { 99 }) && ap.StatsByProfile.Keys.SequenceEqual(new[] { "L99|R10|ok" }),
            $"v4->v5 removes only the partial-packet snapshots (a single 0 stays); log: {string.Join(" | ", log)}");
        Console.WriteLine("   OK: partial stu packets merge into the full state, every stu key kept, 2 bad v4 snapshots removed");
    }

    Console.WriteLine("14. Testing SmartFox system message sampling (room caps step 1: counted and sampled, names never kept)...");
    {
        var sysEng = new PacketCollectorEngine();
        sysEng.SchemaSampler.Enabled = true;
        sysEng.SetPlayerCombatContext(selfEntityId: 777, className: "Mage", level: 50, selfUsername: "SecretSys");
        // NOT a captured packet: the SmartFox 1.x message format the AQW client's library reads (rmList/roomAdd/joinOK,
        // maxu/ucnt). It only checks counting and privacy; the room-cap parser waits for real samples.
        sysEng.ProcessServerXml("<msg t='sys'><body action='roomAdd' r='0'><rm id='4321' priv='0' temp='1' game='0' ucnt='3' maxu='10' maxs='0'>" +
                                "<n><![CDATA[battleon-12345]]></n><vars><var n='owner' t='s'><![CDATA[SecretSys]]></var></vars></rm></body></msg>");
        sysEng.ProcessServerXml("<msg t='sys'><body action='joinOK' r='4321'><pid id='0'/><vars/><uLs r='4321'>" +
                                "<u i='777' m='0'><n><![CDATA[SecretSys]]></n><vars/></u><u i='888' m='0'><n><![CDATA[OtherPlayer]]></n><vars/></u></uLs></body></msg>");
        sysEng.ProcessServerXml("<msg t='sys'><body action='roomAdd' r='0'><rm id='99' ucnt='1' maxu='10'><n><![CDATA[house-SecretSys]]></n></rm></body></msg>");
        sysEng.ProcessServerXml("<msg t='sys'><body action='pubMsg' r='4321'><user id='888'/><txt><![CDATA[hello SecretSys]]></txt></body></msg>");
        sysEng.ProcessServerXml("not xml at all");
        sysEng.ProcessServerXml("<msg t='sys'><body action='broken'");
        var sysPath = Path.Combine(tempDir, "sys_packet_schemas.json");
        sysEng.SchemaSampler.FlushToFiles(sysPath);
        var sysText = File.ReadAllText(sysPath);
        Assert(!sysText.Contains("SecretSys") && !sysText.Contains("OtherPlayer") && !sysText.Contains("hello") && !sysText.Contains("owner"),
            "SmartFox samples must never keep user names, variables or message text");
        var sysDoc = JObject.Parse(sysText);
        long Count(string k) => (long?)sysDoc["CommandCounts"]?[k] ?? 0;
        Assert(Count("sysxml:in:sys:roomAdd") == 2 && Count("sysxml:in:sys:joinOK") == 1 && Count("sysxml:in:sys:pubMsg") == 1 &&
               Count("dropped:sysxml-unreadable") == 1 && Count("dropped:sysxml-other") == 1,
            $"Every system action is counted by name; got {sysDoc["CommandCounts"]}");
        var roomAdds = sysDoc["Categories"]?["sysxml_roomAdd"] as JArray;
        var rooms = roomAdds?.SelectMany(s => s["Payload"]?["rooms"] as JArray ?? new JArray()).OfType<JObject>().ToList() ?? new();
        Assert(rooms.Any(r => (double?)r["maxu"] == 10 && (double?)r["ucnt"] == 3 && (string?)r["name"] == "battleon-#" && (int?)r["vars"] == 1) &&
               rooms.Any(r => (string?)r["name"] == "<REDACTED>"),
            $"Room numbers are kept, a map room's name as map-#, any other name redacted; got {roomAdds}");
        var joinOk = sysDoc["Categories"]?["sysxml_joinOK"]?[0]?["Payload"];
        Assert((int?)joinOk?["users"] == 2 && sysDoc["Categories"]?["sysxml_pubMsg"] == null,
            $"joinOK keeps only the user count; chat-like actions are never sampled; got {joinOk}");
        Console.WriteLine("   OK: system actions counted, room numbers sampled, names/variables/text never kept");
    }

    Console.WriteLine("15. Testing room caps learned by Army Farmer Joe (ArmyMapCaps.txt: newest value per map, merge by write time)...");
    {
        // Lines from a real ArmyMapCaps.txt (map=cap, appended as CoreArmyFJ learns; the last value of a map counts),
        // plus lines the reader must skip.
        var capLines = new[] { "elemental=6", "elemental=5", "elemental=5", "pyramid=6", "battleoff=5", "battleoff=6", "warhorc=5",
                               "broken line", "bad=x", "zero=0", "=6", "space map=6" };
        var capEng = new PacketCollectorEngine();
        var firstWrite = new DateTime(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc);
        Assert(capEng.ImportArmyMapCaps(capLines, firstWrite) == 4, "Four maps are read; malformed lines are skipped");
        var capDelta = capEng.TakeDeltaSnapshot();
        Assert(capDelta.RoomCaps["elemental"] is { Cap: 5, Measurements: 3, Source: "ArmyMapCaps.txt" } &&
               capDelta.RoomCaps["battleoff"].Cap == 6 && capDelta.RoomCaps["pyramid"].Cap == 6 && capDelta.Maps.Count == 0,
            "The last value of each map wins (elemental 6 -> 5, battleoff 5 -> 6), counted measurements; no map entry is created");

        var capDir = Path.Combine(tempDir, "roomcaps");
        Directory.CreateDirectory(capDir);
        var capStore = new GameDatabaseStore(Path.Combine(capDir, "gamedata.json")) { MutexName = TestMutex.Name };
        capStore.FlushDelta(capDelta);
        var olderEng = new PacketCollectorEngine();
        olderEng.ImportArmyMapCaps(new[] { "elemental=7" }, firstWrite.AddHours(-1));
        var newerEng = new PacketCollectorEngine();
        newerEng.ImportArmyMapCaps(new[] { "pyramid=4" }, firstWrite.AddHours(1));
        capStore.FlushDelta(olderEng.TakeDeltaSnapshot());
        var capDb = capStore.FlushDelta(newerEng.TakeDeltaSnapshot());
        Assert(capDb.RoomCaps["elemental"].Cap == 5 && capDb.RoomCaps["pyramid"].Cap == 4 && capDb.RoomCaps["warhorc"].Cap == 5,
            "Merging keeps the value from the newest file write (an older import never overwrites)");
        Console.WriteLine("   OK: 4 room caps read, newest value per map, merge by write time");
    }
    Console.WriteLine("16. Testing that a database file that does not load is never replaced by an empty one...");
    // Deltas from the real arcangrove moveToArea shape (test 12): map arcangrove + Gorillaphant (id:250).
    GameDatabase GroveDelta()
    {
        var e = new PacketCollectorEngine();
        e.ProcessExtensionPacketJson(GroveRoom);
        return e.TakeDeltaSnapshot();
    }
    var testMutex = $@"Local\SkuaSim_CollectorTests_{Environment.ProcessId}"; // never the live collectors' lock
    GameDatabaseStore NewStore(string path, List<string>? problems = null, string[]? mirrors = null) =>
        new(path, mirrors) { MutexName = testMutex, ReportProblem = p => problems?.Add(p) };
    string[] Unreadable(string dir) => Directory.GetFiles(dir, "gamedata.*unreadable-*.json");
    long Visits(GameDatabase d) => d.Maps.TryGetValue("arcangrove", out var m) ? m.Visits : 0;

    // (a) The crash pattern: gamedata.json zero-filled (renamed before its data reached the disk), good .bak.
    var crashDir = Path.Combine(tempDir, "crash");
    var crashPath = Path.Combine(crashDir, "gamedata.json");
    NewStore(crashPath).FlushDelta(GroveDelta());
    NewStore(crashPath).FlushDelta(GroveDelta()); // now gamedata.json.bak = the first save, and it loads
    var goodBak = File.ReadAllBytes(crashPath + ".bak");
    Assert(Visits(GameDatabaseStore.ReadSharedFile(crashPath + ".bak")) == 1, "The .bak is the previous good save");
    var zeroFilled = new byte[new FileInfo(crashPath).Length];
    File.WriteAllBytes(crashPath, zeroFilled);
    var crashProblems = new List<string>();
    var fromBak = NewStore(crashPath, crashProblems).FlushDelta(GroveDelta());
    var crashCopies = Unreadable(crashDir);
    Assert(Visits(fromBak) == 3 && fromBak.TotalFlushesMerged == 3,
        $"Primary unreadable: the .bak is loaded, and what only the lost primary held is merged again from the inbox (visits {Visits(fromBak)}, flushes {fromBak.TotalFlushesMerged})");
    Assert(crashCopies.Length == 1 && Path.GetFileName(crashCopies[0]).StartsWith("gamedata.unreadable-") &&
           File.ReadAllBytes(crashCopies[0]).SequenceEqual(zeroFilled),
        $"The unreadable primary is kept byte for byte as a dated copy ({string.Join(", ", crashCopies.Select(Path.GetFileName))})");
    Assert(File.ReadAllBytes(crashPath + ".bak").SequenceEqual(goodBak), "The unreadable primary is never rotated into the .bak");
    Assert(crashProblems.Count == 1 && crashProblems[0].Contains("loaded gamedata.json.bak instead") && crashProblems[0].Contains("unreadable-"),
        $"Falling back to the .bak is reported ({string.Join(" | ", crashProblems)})");
    Assert(Visits(GameDatabaseStore.ReadSharedFile(crashPath)) == 3, "The new primary loads");

    // (b) Primary truncated (as the real mirror gamedata.json.27916.tmp of 2026-12-03) and .bak zero-filled: nothing loads.
    var deadDir = Path.Combine(tempDir, "dead");
    var deadPath = Path.Combine(deadDir, "gamedata.json");
    NewStore(deadPath).FlushDelta(GroveDelta());
    var fullJson = File.ReadAllBytes(deadPath);
    var truncated = fullJson.Take(fullJson.Length / 2).ToArray();
    File.WriteAllBytes(deadPath, truncated);
    File.WriteAllBytes(deadPath + ".bak", new byte[fullJson.Length]);
    var deadStore = NewStore(deadPath);
    GameDatabaseUnreadableException? unreadable = null;
    try { deadStore.FlushDelta(GroveDelta()); } catch (GameDatabaseUnreadableException ex) { unreadable = ex; }
    try { deadStore.FlushDelta(GroveDelta()); } catch (GameDatabaseUnreadableException) { } // a retry keeps one copy per file
    var deadCopies = Unreadable(deadDir).Select(Path.GetFileName).OrderBy(n => n).ToList();
    Assert(unreadable != null && unreadable.PreservedCopies.Count == 2, $"Nothing loads: the flush fails loudly ({unreadable?.Message})");
    Assert(File.ReadAllBytes(deadPath).SequenceEqual(truncated) && File.ReadAllBytes(deadPath + ".bak").All(b => b == 0),
        "Nothing is written over gamedata.json or its .bak when neither loads");
    Assert(deadCopies.Count == 2 && deadCopies[0]!.StartsWith("gamedata.bak-unreadable-") && deadCopies[1]!.StartsWith("gamedata.unreadable-"),
        $"Both unreadable files are kept once, dated, even after a retry ({string.Join(", ", deadCopies)})");
    var note = Path.Combine(deadDir, GameDatabaseStore.LoadErrorNoteFileName);
    Assert(File.Exists(note) && File.ReadAllText(note).Contains("do not load"), "The failure is written next to the database");
    Assert(deadStore.HasPendingDelta, "The failed deltas wait in the inbox");
    var loadRefused = false;
    try { deadStore.LoadCurrent(); } catch (GameDatabaseUnreadableException) { loadRefused = true; }
    Assert(loadRefused, "LoadCurrent does not hand out an empty database either");
    // The user moves the bad files away: the next flush starts the new file with both kept deltas.
    var asideDir = Path.Combine(tempDir, "dead-aside");
    Directory.CreateDirectory(asideDir);
    File.Move(deadPath, Path.Combine(asideDir, "gamedata.json"));
    File.Move(deadPath + ".bak", Path.Combine(asideDir, "gamedata.json.bak"));
    var restarted = deadStore.FlushPending();
    Assert(restarted != null && Visits(restarted) == 2 && restarted.TotalFlushesMerged == 2 && !deadStore.HasPendingDelta && !File.Exists(note),
        $"After the user acts, the kept deltas are saved once each (visits {Visits(restarted!)}, flushes {restarted?.TotalFlushesMerged})");
    Assert(deadStore.FlushPending() == null, "Nothing left pending");

    // (c) A file that cannot be read now (held open without sharing) is neither copied nor replaced by the .bak.
    var lockedDir = Path.Combine(tempDir, "locked");
    var lockedPath = Path.Combine(lockedDir, "gamedata.json");
    var lockedStore = NewStore(lockedPath);
    lockedStore.FlushDelta(GroveDelta());
    lockedStore.FlushDelta(GroveDelta());
    var lockedBytes = File.ReadAllBytes(lockedPath);
    var lockedFailed = false;
    using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        try { lockedStore.FlushDelta(GroveDelta()); } catch (GameDatabaseUnreadableException) { lockedFailed = true; }
    }
    Assert(lockedFailed && File.ReadAllBytes(lockedPath).SequenceEqual(lockedBytes) && Unreadable(lockedDir).Length == 0,
        "A read error stops the flush without falling back to the older .bak");
    var afterLock = lockedStore.FlushDelta(GroveDelta());
    Assert(Visits(afterLock) == 4 && afterLock.TotalFlushesMerged == 4, $"The delta kept during the lock is saved later (visits {Visits(afterLock)})");

    // (d) The lock is busy past the wait: no unsynchronized read-merge-write, the delta waits.
    var busyStore = new GameDatabaseStore(lockedPath) { MutexName = testMutex, MutexWait = TimeSpan.FromMilliseconds(200) };
    var beforeBusy = File.ReadAllBytes(lockedPath);
    using (var held = new ManualResetEventSlim())
    using (var release = new ManualResetEventSlim())
    {
        var holder = new Thread(() =>
        {
            using var m = new Mutex(false, testMutex);
            m.WaitOne();
            held.Set();
            release.Wait();
            m.ReleaseMutex();
        });
        holder.Start();
        held.Wait();
        var timedOut = false;
        try { busyStore.FlushDelta(GroveDelta()); } catch (TimeoutException) { timedOut = true; }
        release.Set();
        holder.Join();
        Assert(timedOut && busyStore.HasPendingDelta && File.ReadAllBytes(lockedPath).SequenceEqual(beforeBusy),
            "A busy lock fails the flush instead of writing without it");
    }
    Assert(Visits(busyStore.FlushPending()!) == 5, "The delta that waited for the lock is saved");

    // (e) Mirrors: a truncated mirror is not rotated into the mirror's .bak; no temp file is left behind.
    var brokenMirrorDir = Path.Combine(tempDir, "mirror");
    var brokenMirror = Path.Combine(brokenMirrorDir, "gamedata.json");
    Directory.CreateDirectory(brokenMirrorDir);
    File.WriteAllBytes(brokenMirror, truncated);
    File.WriteAllText(brokenMirror + ".bak", "{\"SchemaVersion\":5}");
    var mirrorProblems = new List<string>();
    var orphan = Path.Combine(lockedDir, $"gamedata.json.{Environment.ProcessId}.tmp"); // a dead collector's leftover with our PID
    File.WriteAllText(orphan, "orphan");
    var withMirror = NewStore(lockedPath, mirrorProblems, new[] { brokenMirror }).FlushDelta(GroveDelta());
    Assert(File.ReadAllText(brokenMirror + ".bak") == "{\"SchemaVersion\":5}" && Visits(GameDatabaseStore.ReadSharedFile(brokenMirror)) == Visits(withMirror),
        "A broken mirror is replaced but never becomes the mirror's .bak");
    Assert(File.ReadAllText(orphan) == "orphan" && Directory.GetFiles(lockedDir, "*.tmp").Length == 1 && mirrorProblems.Count == 0,
        $"Saves leave no temp file and never touch an orphan .tmp ({string.Join(", ", Directory.GetFiles(lockedDir, "*.tmp").Select(Path.GetFileName))})");
    Console.WriteLine($"   OK: zero-filled primary -> .bak used and kept, truncated + zero .bak -> refused and preserved ({deadCopies.Count} copies), read lock and busy mutex keep the delta");

    Console.WriteLine("17. Testing schema v6 (per-actRef skill buckets, DoT/HoT ticks, per-hit samples, sAct keys, aura samples)...");
    {
        // Real anonymized packets from packet_schemas.json (2026-11-19/21). The sampler wrote the player as "p:<SELF>" and
        // the "p" key "<SELF>"; Self() maps them back to this test's player (entity 4242, user "selfname").
        static string Self(string dataObj) =>
            "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj.Replace("p:<SELF>", "p:4242").Replace("\"<SELF>\"", "\"selfname\"") + "}}";
        // sAct_sample, oaklore: Fire Bolt (aa, AP2), Combustion Blaze (a1, forceResult crit), Dark Fire (a4, forceResult hit), Potions (i1).
        const string sAct = """
        {"cmd":"sAct","actions":{"active":[{"typ":"aa","desc":"Blast your opponents at long range with fire bolts.","icon":"iwstaff","isOK":true,"lock":false,"mp":0,"tgt":"h","ref":"aa","dsrc":"AP2","cd":2000,"id":1354,"ts":0,"range":808,"fx":"m","tgtMin":1,"sArg2":"","sArg1":"","nam":"Fire Bolt","anim":"Cast1","actID":-1,"auto":true,"tgtMax":3,"damage":1},{"desc":"Unleash explosive flames on three enemies and then watch them burn with a small DoT for 4 seconds afterwards.","sArg2":"","mp":10,"tgt":"h","dsrc":"SP1","cd":4000,"id":848,"ts":0,"forceResult":"crit","range":808,"actID":-1,"lock":false,"tgtMax":3,"typ":"m","strl":"sp_ed1","isOK":true,"ref":"a1","sArg1":"","nam":"Combustion Blaze","fx":"m","auras":[{}],"anim":"Castgood","icon":"iel2,ief1","auto":false,"tgtMin":1,"damage":0.65},{"typ":"m","desc":"Your smoke is infused with the power of Darkness and causes your opponents to have a reduced chance of hitting you and occasionally stuns them for 3 seconds. Inhaling the smoke also causes a large DoT lasting for 8 seconds.","strl":"sp_ed1","isOK":true,"mp":25,"tgt":"h","ref":"a2","lock":false,"cd":8000,"id":849,"ts":0,"nam":"Choking Shadow Smoke","fx":"m","auras":[{},{}],"tgtMin":1,"sArg2":"","sArg1":"","range":808,"icon":"imp1,ied2","actID":-1,"auto":false,"tgtMax":3},{"typ":"m","desc":"Kindle a flame within you, setting yourself ablaze. Applies Burning Ward which reduces damage taken by 40% while damaging opponents that attack you for 6 seconds, and Blazing Speed which increases haste by 15% for 14 seconds. You also use your darkness powers to restore your life from the ashes around you to apply an HoT for 8 seconds.","strl":"sp_ef4","isOK":true,"mp":30,"tgt":"s","ref":"a3","lock":false,"cd":16000,"id":850,"ts":0,"nam":"Fire in Your Skin","fx":"m","auras":[{},{},{}],"tgtMin":1,"sArg2":"","actID":-1,"sArg1":"","range":301,"anim":"Attack3","icon":"ipn1","auto":false,"tgtMax":1},{"desc":"You unleash a devastating burst of Dark Fire on 3 opponents. They all take heavy damage and continue to burn from a reasonable DoT for 8 seconds. The fire will also apply either a 10% DoT damage taken debuff or a -10% damage debuff to your enemy.","sArg2":"","mp":25,"icon":"ief2,isi1","dsrc":"SP2","cd":12000,"randomAura":true,"id":851,"tgt":"h","forceResult":"hit","ts":0,"actID":-1,"Apply":2,"tgtMax":3,"typ":"m","isOK":true,"lock":false,"ref":"a4","randomLength":1,"sArg1":"","nam":"Dark Fire","fx":"m","auras":[{},{},{}],"range":808,"anim":"Castgood","auto":false,"tgtMin":1,"damage":3.5},{"typ":"i","desc":"Equip a potion or scroll from your inventory to use it here.","strl":"","isOK":true,"mp":0,"tgt":"f","ref":"i1","lock":false,"cd":60000,"anim":"Cheer","sArg1":"","nam":"Potions","fx":"","sArg2":"","ts":0,"range":808,"icon":"icu1","actID":-1,"auto":false}],"passive":[{"typ":"passive","desc":"20% Damage to DoTs","isOK":true,"icon":"isp2","ref":"p1","cd":60000,"id":852,"nam":"Sear Flesh","fx":"m","auras":[{}],"range":301,"tgt":"s"}]}}
        """;
        // ct_sarsa_sample, genesisgarden: auto attack (aa) crit 854 on m:9 and hit 218 on m:8, plus the Madness aura+.
        const string aaTwoTargets = """
        {"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":854,"actRef":"aa"},{"tInf":"m:8","type":"hit","hp":218,"actRef":"aa"}],"actID":0}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r5","strl":"sp_kaaa","tInf":"m:9,m:8"}],"p":{"<SELF>":{"intState":2}},"m":{"8":{"intHP":7082,"intState":2},"9":{"intHP":5346,"intState":2}},"a":[{"tInf":"m:9","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i,i,i,i,i,Kathaa","casterId":"<ALLY_1_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"m:8","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i,i,i,i,i,Kathaa","casterId":"<ALLY_1_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"}]}
        """;
        // eridanipast: auto attack crit 1195 on m:4.
        const string aaCrit = """
        {"sarsa":[{"cInf":"p:<SELF>","actID":19,"iRes":1,"a":[{"hp":1195,"type":"crit","tInf":"m:4","actRef":"aa"}]}],"p":{"<SELF>":{"intState":1}},"m":{"4":{"intHP":0,"targets":["<SELF>"],"intState":0,"intMP":0}},"anims":[{"cInf":"p:<SELF>","strl":"sp_kaaa","tInf":"m:4","strFrame":"r3","fx":"w","animStr":"Cast1"}],"cmd":"ct"}
        """;
        // eridanipast: proc result (actRef p3, actID -1) crit 1496.
        const string procCrit = """
        {"sarsa":[{"cInf":"p:<SELF>","actID":-1,"iRes":1,"a":[{"hp":1496,"type":"crit","tInf":"m:4","actRef":"p3"}]}],"p":{"<SELF>":{}},"m":{"4":{"intHP":0,"targets":["<SELF>"],"intState":0,"intMP":0}},"anims":[{"cInf":"p:<SELF>","fx":"w","strl":"sp_ef2","tInf":"m:4","strFrame":"r3"}],"cmd":"ct"}
        """;
        // eridanipast: a3 self buff, result type "none" hp 0, plus the BottomFeeder aura+.
        const string selfBuff = """
        {"sarsa":[{"cInf":"p:<SELF>","actID":1,"iRes":1,"a":[{"hp":0,"type":"none","tInf":"p:<SELF>","actRef":"a3"}]}],"p":{"<SELF>":{"intHP":3665,"dLeaf":75,"intMP":75}},"anims":[{"cInf":"p:<SELF>","strl":"sp_kaa3","tInf":"p:<SELF>","strFrame":"r3","fx":"m","animStr":"Cast3:PetBuff"}],"cmd":"ct","a":[{"cInf":"p:<SELF>","auras":[{"nam":"BottomFeeder","casterType":"p","dur":3,"casterId":"<SELF_ID>","isNew":true,"icon":"i,i,i,i,i,Katha3","ts":1795060539318,"t":"s","passive":false}],"tInf":"p:<SELF>","cmd":"aura+"}]}
        """;
        // escherion: a2 party heal, two crits of -2806 (self and an ally).
        const string healCrits = """
        {"p":{"<SELF>":{"intHP":3823,"intMP":55,"dLeaf":55},"<ALLY_1>":{"intHP":3801,"dLeaf":96}},"sarsa":[{"cInf":"p:<SELF>","actID":154,"iRes":1,"a":[{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<SELF>"},{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<ALLY_2>"}]}],"cmd":"ct","anims":[{"strFrame":"Boss","tInf":"p:<SELF>,p:<ALLY_2>","animStr":"Castgood","cInf":"p:<SELF>","strl":"sp_eh1","fx":"w"}],"a":[{"cInf":"p:<SELF>","cmd":"aura+","auras":[{"casterId":"<SELF_ID>","nam":"Hymn of Light","isNew":true,"dur":15,"passive":false,"icon":"apal2","casterType":"p","ts":1795256491300,"t":"s"}],"tInf":"p:<SELF>"}]}
        """;
        // manacradle: the player's DoT tick 72 on m:16 and HoT tick -954 on self; then a DoT tick 267.
        const string dotAndHot = """
        {"sara":[{"actionResult":{"tInf":"m:16","typ":"d","cInf":"p:<SELF>","hp":72},"iRes":1},{"actionResult":{"tInf":"p:<SELF>","typ":"d","cInf":"p:<SELF>","hp":-954},"iRes":1}],"p":{"<SELF>":{"intHP":4380}},"m":{"16":{"intHP":1713278}},"anims":[{"fx":"m","animStr":"Idle","msg":"\"Let there be silence.\"","strFrame":"r10","tInf":"m:16","cInf":"m:16"}],"cmd":"ct"}
        """;
        const string dotOnly = """
        {"sara":[{"actionResult":{"tInf":"m:16","typ":"d","cInf":"p:<SELF>","hp":267},"iRes":1}],"anims":[{"fx":"m","animStr":"Idle","msg":"\"Let there be silence.\"","strFrame":"r10","tInf":"m:16","cInf":"m:16"}],"m":{"16":{"intHP":1435912}},"cmd":"ct"}
        """;
        // genesisgarden: a proc animation whose sarsa entry has no results.
        const string emptySarsa = """
        {"anims":[{"strl":"sp_ef2","tInf":"m:9","cInf":"p:<SELF>","strFrame":"r5","fx":"w"}],"cmd":"ct","sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[],"actID":-1}]}
        """;

        PacketCollectorEngine Fed()
        {
            var e = new PacketCollectorEngine();
            e.SetPlayerCombatContext(selfEntityId: 4242, className: "Sample Caster", level: 50, maxHealth: 4500, selfUsername: "selfname");
            var clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            e.CombatClockUtc = () => clock;
            e.ProcessExtensionPacketJson(Self(sAct));
            e.ProcessExtensionPacketJson(Self(aaTwoTargets));
            clock = clock.AddMilliseconds(2000);
            e.ProcessExtensionPacketJson(Self(aaCrit));
            clock = clock.AddSeconds(200); // idle: longer than IdleGapMs, not a rotation interval
            e.ProcessExtensionPacketJson(Self(aaCrit));
            foreach (var p in new[] { procCrit, selfBuff, healCrits, dotAndHot, dotOnly, emptySarsa })
                e.ProcessExtensionPacketJson(Self(p));
            return e;
        }

        var delta = Fed().TakeDeltaSnapshot();
        var cls = delta.Classes["Sample Caster"];
        var skills = cls.Skills.ToDictionary(s => s.Ref, StringComparer.Ordinal);
        Assert(skills["aa"] is { Name: "Fire Bolt", DamageSource: "AP2", TargetType: "h", Fx: "m", ForceResult: "" } &&
               skills["a1"].ForceResult == "crit" && skills["a4"] is { ForceResult: "hit", DamageSource: "SP2" } &&
               skills["a2"].DamageSource == "" && skills["i1"] is { TargetType: "f", Fx: "" },
            $"sAct ref/dsrc/tgt/fx/forceResult kept as sent; got {string.Join(", ", cls.Skills.Select(s => $"{s.Ref}:{s.DamageSource}/{s.TargetType}/{s.Fx}/{s.ForceResult}"))}");

        var agg = cls.SkillCombat;
        var aa = agg.ByActRef["aa"];
        Assert(aa is { Uses: 3, Results: 4, Hits: 1, Crits: 3, HitDamageSum: 218, CritDamageSum: 854 + 1195 + 1195, MaxDamage: 1195, Misses: 0, NoEffect: 0 } &&
               aa is { IntervalSamples: 1, MinIntervalMs: 2000, MaxIntervalMs: 2000, IntervalSumMs: 2000 },
            $"aa: one use per sarsa entry, one result per target, the 200 s idle gap skipped; got uses {aa.Uses} results {aa.Results} hits {aa.Hits} crits {aa.Crits} intervals {aa.IntervalSamples}");
        Assert(agg.ByActRef["p3"] is { Uses: 1, Crits: 1, CritDamageSum: 1496 } && agg.ByActRef["a3"] is { Uses: 1, NoEffect: 1, Hits: 0 } &&
               agg.ByActRef["a2"] is { Uses: 1, HealCrits: 2, HealHits: 0, HealSum: 5612, MaxHeal: 2806, Hits: 0, Crits: 0 } && agg.ByActRef.Count == 4,
            $"Proc, buff and heal buckets; an empty sarsa entry adds none; got [{string.Join(", ", agg.ByActRef.Keys)}]");
        Assert(agg.DotTicks is { Ticks: 2, Sum: 339, Max: 267 } && agg.HotTicks is { Ticks: 1, Sum: 954, Max: 954 },
            $"DoT/HoT ticks in their own buckets; got DoT {agg.DotTicks.Ticks}/{agg.DotTicks.Sum}, HoT {agg.HotTicks.Ticks}/{agg.HotTicks.Sum}");
        Assert(aa.HitSamples == null && aa.CritSamples == null && agg.DotTicks.Samples == null,
            "The class aggregate keeps no per-hit samples");

        Assert(cls.SkillCombatByProfile.Count == 1 && cls.SkillCombatByProfile.Keys.Single().StartsWith("50|R", StringComparison.Ordinal),
            $"One exact level/rank/gear bucket; got [{string.Join(", ", cls.SkillCombatByProfile.Keys)}]");
        var prof = cls.SkillCombatByProfile.Values.Single();
        Assert(prof.ByActRef["aa"].HitSamples!.SequenceEqual(new[] { 218 }) && prof.ByActRef["aa"].CritSamples!.SequenceEqual(new[] { 854, 1195, 1195 }) &&
               prof.ByActRef["a2"].HealSamples!.SequenceEqual(new[] { 2806, 2806 }) && prof.DotTicks.Samples!.SequenceEqual(new[] { 72, 267 }) &&
               prof.HotTicks.Samples!.SequenceEqual(new[] { 954 }) && prof.ByActRef["aa"].Uses == 3,
            "The profile bucket keeps the same counters plus per-hit samples in arrival order");

        Assert(cls.SkillCombatByProfile.Keys.Single().EndsWith("|I0", StringComparison.Ordinal) && prof.Weapon == null,
            "Without a known weapon the bucket key ends with |I0 and has no weapon context");

        // Weapon context: real dropItem packets (faerie: Blue Sneevil Chainsaw 1066, Sword, iRng 10, iDPS 100, iRty 12;
        // wanders: Kalestri Polearm 6953, iRng 10, iDPS 0) give the stats; Skua's equipped item gives the ItemID.
        const string chainsawDrop = """
        {"items":{"1066":{"iRty":12,"sFile":"items/swords/Chainsaw4a.swf","bTemp":false,"sDesc":"Blue is definitely your color. Seems like it doesn't work all the time though...","ItemID":1066,"iStk":1,"sReqQuests":"","bPTR":false,"iQty":1,"metaValues":{},"sLink":"","iCost":5000,"sType":"Sword","sName":"Blue Sneevil Chainsaw","bUpg":false,"iQSIndex":-1,"iQSValue":0,"bStaff":false,"sES":"Weapon","dQty":1,"iDPS":100,"iLvl":1,"iRng":10,"bCoins":false,"sElmt":"None","bHouse":false,"sIcon":"iwsword","dID":1066}},"cmd":"dropItem"}
        """;
        const string polearmDrop = """
        {"cmd":"dropItem","items":{"6953":{"sDesc":"A gilded three-pronged trident. While it was most likely used in cult rituals, it is sturdy enough to snap a sword in two if caught in the prongs.","sFile":"items/polearms/Kalipolearm01.swf","iStk":1,"ItemID":6953,"bPTR":false,"metaValues":{},"iCost":300,"iQty":1,"sType":"Polearm","sLink":"Kalipolearm01","sES":"Weapon","sName":"Kalestri Polearm","bStaff":false,"iLvl":1,"bUpg":false,"sReqQuests":"","dQty":1,"iDPS":0,"iRng":10,"sIcon":"iwpolearm","sElmt":"None","bHouse":false,"iRty":12,"iQSValue":0,"dID":6953,"bCoins":false,"iQSIndex":-1,"bTemp":false}}}
        """;
        var wEng = new PacketCollectorEngine();
        wEng.SetPlayerCombatContext(selfEntityId: 4242, className: "Sample Caster", level: 50, selfUsername: "selfname", weaponItemId: 1066, weaponType: "Sword");
        wEng.ProcessExtensionPacketJson(Self(chainsawDrop));
        wEng.ProcessExtensionPacketJson(Self(polearmDrop));
        wEng.ProcessExtensionPacketJson(Self(aaCrit));
        wEng.SetPlayerCombatContext(selfEntityId: 4242, className: "Sample Caster", level: 50, weaponItemId: 6953, weaponType: "Polearm");
        wEng.ProcessExtensionPacketJson(Self(aaTwoTargets));
        wEng.SetPlayerCombatContext(selfEntityId: 4242, className: "Sample Caster", level: 50); // no weapon info: keeps 6953
        wEng.ProcessExtensionPacketJson(Self(aaCrit));
        var wDelta = wEng.TakeDeltaSnapshot();
        var wBuckets = wDelta.Classes["Sample Caster"].SkillCombatByProfile;
        var chainsaw = wBuckets.Single(p => p.Key.EndsWith("|I1066", StringComparison.Ordinal));
        var polearm = wBuckets.Single(p => p.Key.EndsWith("|I6953", StringComparison.Ordinal)).Value;
        Assert(wBuckets.Count == 2 && chainsaw.Value.Weapon is { ItemID: 1066, Type: "Sword", Range: 10, Dps: 100, Level: 1, Rarity: 12 } &&
               chainsaw.Value.ByActRef["aa"].CritSamples!.SequenceEqual(new[] { 1195 }) &&
               polearm.Weapon is { ItemID: 6953, Type: "Polearm", Range: 10, Dps: 0 } && polearm.ByActRef["aa"] is { Uses: 2, Hits: 1, Crits: 2 },
            $"One bucket per weapon ItemID with that weapon's iRng/iDPS/iLvl/iRty/sType; got [{string.Join(", ", wBuckets.Keys)}]");
        Assert(ClassProfileKeys.StatKeyOfSkillKey(chainsaw.Key) == chainsaw.Key[..chainsaw.Key.LastIndexOf("|I", StringComparison.Ordinal)] &&
               ClassProfileKeys.StatKeyOfSkillKey(chainsaw.Key).StartsWith("50|R", StringComparison.Ordinal),
            "The stat part of a skill key joins StatsByProfile");
        Assert(wDelta.Items[1066] is { ItemRange: 10, ItemDps: 100, ItemLevel: 1, ItemRarity: 12 } && wDelta.Items[6953].ItemDps == 0,
            "The item catalog keeps iRng/iDPS/iLvl/iRty");

        // The v5 aggregate is unchanged in meaning: the DoT ticks still count as hits there (see MigrateToV6).
        Assert(cls.Combat.Hits == 1 + 2 && cls.Combat.Crits == 4,
            $"Legacy class combat counters keep their v5 meaning; got hits {cls.Combat.Hits} crits {cls.Combat.Crits}");

        // Store: two flushes add counters, samples append up to the cap, the file keeps sample lists on one line.
        var dir = Path.Combine(tempDir, "v6");
        Directory.CreateDirectory(dir);
        var v6Path = Path.Combine(dir, "gamedata.json");
        var v6Store = new GameDatabaseStore(v6Path) { MutexName = TestMutex.Name };
        v6Store.FlushDelta(delta);
        var mergedV6 = v6Store.FlushDelta(Fed().TakeDeltaSnapshot()).Classes["Sample Caster"];
        var mProf = mergedV6.SkillCombatByProfile.Values.Single();
        Assert(mergedV6.SkillCombat.ByActRef["aa"] is { Uses: 6, Crits: 6, IntervalSamples: 2 } && mergedV6.SkillCombat.ByActRef["aa"].CritSamples == null &&
               mProf.ByActRef["aa"].CritSamples!.SequenceEqual(new[] { 854, 1195, 1195, 854, 1195, 1195 }) && mProf.DotTicks is { Ticks: 4, Max: 267 },
            "Merging adds counters and appends samples; the aggregate stays sample-free");
        var fileText = File.ReadAllText(v6Path);
        Assert(fileText.Contains("\"CritSamples\": [854,1195,1195,854,1195,1195]") && fileText.Contains("\"Ref\": \"aa\"") &&
               fileText.Contains("\"SchemaVersion\": 12") && !fileText.Contains("selfname") && !System.Text.RegularExpressions.Regex.IsMatch(fileText, @"(?<![0-9.])4242(?![0-9])"),
            "gamedata.json: compact sample lists, sAct keys, schema v11, no player name or entity ID");
        var reread = new GameDatabaseStore(v6Path) { MutexName = TestMutex.Name }.LoadCurrent().Classes["Sample Caster"].SkillCombatByProfile.Values.Single();
        Assert(reread.ByActRef["aa"].CritSamples!.Count == 6 && reread.HotTicks.Samples!.SequenceEqual(new[] { 954, 954 }),
            "Compact sample lists read back");

        var capBucket = new CapturedSkillUseStats();
        for (var i = 0; i < 3; i++)
            capBucket.Add(new CapturedSkillUseStats { Hits = 30, HitSamples = Enumerable.Range(i * 30, 30).ToList() }, keepSamples: true);
        Assert(capBucket.Hits == 90 && capBucket.HitSamples!.Count == CapturedSkillUseStats.MaxSamplesPerKind && capBucket.HitSamples[^1] == CapturedSkillUseStats.MaxSamplesPerKind - 1,
            "Samples stop at the cap (first come), counters keep counting");

        // A skill list without the sAct keys (Skua's live SkillInfo or a pre-1.7.0 file) keeps them from the stored list.
        var liveOnly = new GameDatabase();
        liveOnly.Classes["Sample Caster"] = new CapturedClassProfile
        {
            Name = "Sample Caster",
            Skills = cls.Skills.Select(s => new CapturedClassSkill { Slot = s.Slot, Name = s.Name, ActID = s.ActID, Damage = s.Damage }).ToList()
        };
        var afterLive = v6Store.FlushDelta(liveOnly).Classes["Sample Caster"].Skills;
        Assert(afterLive.Single(s => s.Slot == 0) is { Ref: "aa", DamageSource: "AP2", Fx: "m" } && afterLive.Single(s => s.Slot == 1).ForceResult == "crit",
            "A newer skill list without sAct keys keeps the stored ones");

        // v5 -> v6 deletes nothing.
        var v5 = new GameDatabase { SchemaVersion = 5 };
        var oldCls = new CapturedClassProfile { Name = "Old", SkillCombat = null!, SkillCombatByProfile = null! };
        oldCls.Combat.Hits = 7;
        oldCls.StatsByLevel[60] = new CapturedLevelStatSnapshot { Level = 60, Strength = 100, Intellect = 100, Endurance = 100, Dexterity = 100, Wisdom = 100, Luck = 100 };
        v5.Classes["Old"] = oldCls;
        var v6Log = GameDatabaseMigrations.MigrateToCurrent(v5, null);
        Assert(v5.SchemaVersion == GameDatabase.CurrentSchemaVersion && v6Log.Count == 7 && v6Log[0].Contains("v5->v6: no records removed") &&
               oldCls.SkillCombat != null && oldCls.SkillCombatByProfile != null && oldCls.Combat.Hits == 7 && oldCls.StatsByLevel.Count == 1,
            $"v5->v6 only adds empty buckets; log: {string.Join(" | ", v6Log)}");

        // Aura sampling. Only value-free skeletons of aura-/auSnap exist so far (skeleton_aura-, skeleton_auSnap), so the
        // payloads below use those real shapes with placeholder values: "Madness" (an aura name from the real aura+ above),
        // a player name and entity refs. They check privacy only.
        var auraEng = new PacketCollectorEngine();
        auraEng.SchemaSampler.Enabled = true;
        auraEng.SetPlayerCombatContext(selfEntityId: 4242, className: "Sample Caster", level: 50, selfUsername: "selfname");
        auraEng.ProcessExtensionPacketJson(Self(aaTwoTargets)); // teaches the sampler the aura name "Madness"
        auraEng.ProcessExtensionPacketJson(Self(selfBuff));     // and "BottomFeeder"
        auraEng.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":{\"au\":[[\"Madness\",\"10\"],[\"SecretHero\",\"x\"]],\"unm\":\"SecretHero\",\"cmd\":\"auSnap\"}}}");
        auraEng.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":{\"auras\":[{\"nam\":\"Madness\"}],\"tInf\":\"p:4242\",\"cmd\":\"aura-\"}}}");
        auraEng.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":{\"auras\":[{\"nam\":\"BottomFeeder\"}],\"tInf\":\"p:SecretHero\",\"cmd\":\"aura-\"}}}");
        auraEng.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":{\"cmd\":\"clearAuras\"}}}");
        auraEng.ProcessExtensionPacketJson(Self(dotAndHot));
        var auraPath = Path.Combine(tempDir, "aura_packet_schemas.json");
        auraEng.SchemaSampler.FlushToFiles(auraPath);
        var auraText = File.ReadAllText(auraPath);
        var auraDoc = JObject.Parse(auraText);
        var snap = auraDoc["Categories"]?["proto_auSnap"]?[0]?["Payload"];
        var removals = (auraDoc["Categories"]?["proto_aura-"] as JArray)?.Select(s => (string?)s["Payload"]?["tInf"]).ToList() ?? new();
        Assert(!auraText.Contains("SecretHero") && !auraText.Contains("selfname") && !System.Text.RegularExpressions.Regex.IsMatch(auraText, @"(?<![0-9.])4242(?![0-9])"),
            "Aura samples never keep a player name or entity ID");
        Assert(snap?["au"]?[0]?.ToString(Newtonsoft.Json.Formatting.None) == "[\"Madness\",\"10\"]" &&
               snap?["au"]?[1]?.ToString(Newtonsoft.Json.Formatting.None) == "[\"<str>\",\"<str>\"]" && (string?)snap?["unm"] == "<REDACTED>",
            $"auSnap keeps numbers and known aura names only; got {snap}");
        Assert(removals.Contains("p:<SELF>") && removals.Contains("<ref>") && auraDoc["Categories"]?["proto_clearAuras"] != null &&
               auraDoc["Categories"]?["ct_dot_hot_tick"] != null,
            $"aura-/clearAuras sampled in full, a non-numeric player ref masked, DoT/HoT tick packets sampled; got [{string.Join(", ", removals)}]");

        // Inventory packet (user decision 2026-12-10): trimmed sample, house list omitted. Only the trimming is tested
        // here; the item parser waits for a real loadInventoryBig sample.
        var inv = JObject.Parse("{\"cmd\":\"loadInventoryBig\",\"items\":[{\"ItemID\":1},{\"ItemID\":2},{\"ItemID\":3},{\"ItemID\":4},{\"ItemID\":5}],\"hitems\":[{\"ItemID\":9}]}");
        var trimmed = SkuaSim.Collector.Diagnostics.PacketSchemaSampler.TrimInventoryPayload(inv);
        Assert((trimmed["items"] as JArray)?.Count == SkuaSim.Collector.Diagnostics.PacketSchemaSampler.InventoryItemsPerList && trimmed["items#count"] == null &&
               trimmed["hitems"]?.Type == JTokenType.String,
            $"The inventory sample keeps the first items of each list and omits house items; got {trimmed}");
        Console.WriteLine("   OK: per-actRef uses/hits/crits/heals/intervals, DoT/HoT buckets, capped samples, sAct keys kept, v5->v6 adds only, aura samples private, inventory sample trimmed");
    }

    Console.WriteLine("18. Testing collector 1.7.1 owned items (world.myAvatar.items: catalog stats, weapon context, sample, class-only shared files)...");
    {
        static string Self(string dataObj) =>
            "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj.Replace("p:<SELF>", "p:4242").Replace("\"<SELF>\"", "\"selfname\"") + "}}";
        // Item-level part: real item objects from proto_dropItem samples (packet_schemas.json): Fire Imp Tail 1029 (cape),
        // ShadowBlade Samurai 44504 (armor, AC), Elemental Attempt Guard 73857 (a house floor item, bHouse true), Kalestri
        // Polearm 6953, Blue Sneevil Chainsaw 1066. No real world.myAvatar.items sample exists yet: the per-character keys
        // added by Owned() are the JSON names Skua's own InventoryItem reads from that object (CharItemID, iQty, bEquip,
        // EnhLvl, EnhPatternID, bBank); their values are test values.
        const string cape = """{"iLvl":1,"iDPS":0,"iStk":1,"iQSValue":0,"ItemID":1029,"dID":1029,"sLink":"imptail1","bCoins":false,"sReqQuests":"","iRty":12,"bHouse":false,"sIcon":"iicape","sName":"Fire Imp Tail","iQty":1,"bUpg":true,"iCost":5000,"bTemp":false,"metaValues":{},"iQSIndex":-1,"bPTR":false,"sDesc":"You grow a Fire Imps tail!","sType":"Cape","dQty":1,"bStaff":false,"sES":"ba","iRng":10,"sFile":"items/capes/imptail1-29Jan18.swf","sElmt":"None"}""";
        const string armor = """{"iDPS":0,"iStk":1,"sIcon":"iwarmor","dID":44504,"sLink":"DemonBladeSamurai","bHouse":false,"bCoins":true,"iQty":1,"sFile":"DemonBladeSamurair1.swf","iRty":13,"sName":"ShadowBlade Samurai","bTemp":false,"sReqQuests":"","iCost":0,"ItemID":44504,"sDesc":"These samurai lost their souls thousands of years ago to a vengeful Maou who enslaved them for his mazoku army.","bPTR":false,"metaValues":{},"bUpg":false,"iQSValue":0,"sType":"Armor","sES":"co","dQty":1,"bStaff":false,"iRng":10,"iLvl":1,"iQSIndex":-1,"sElmt":"None"}""";
        const string houseItem = """{"bStaff":false,"sFile":"items/house/ElementalAttemptGuard.swf","iRng":10,"iLvl":1,"ItemID":73857,"sElmt":"None","sLink":"ElementalAttemptGuard","iDPS":0,"bCoins":true,"dQty":1,"iStk":15,"iQSIndex":-1,"sName":"Elemental Attempt Guard","sIcon":"ihfloor","bUpg":false,"dID":73857,"bHouse":true,"iRty":13,"iQty":1,"bTemp":false,"sDesc":"Are you really sure you want this near your home?","iCost":0,"sReqQuests":"","iQSValue":0,"bPTR":false,"metaValues":{},"sType":"Floor Item","sES":"hi"}""";
        const string polearm = """{"sDesc":"A gilded three-pronged trident. While it was most likely used in cult rituals, it is sturdy enough to snap a sword in two if caught in the prongs.","sFile":"items/polearms/Kalipolearm01.swf","iStk":1,"ItemID":6953,"bPTR":false,"metaValues":{},"iCost":300,"iQty":1,"sType":"Polearm","sLink":"Kalipolearm01","sES":"Weapon","sName":"Kalestri Polearm","bStaff":false,"iLvl":1,"bUpg":false,"sReqQuests":"","dQty":1,"iDPS":0,"iRng":10,"sIcon":"iwpolearm","sElmt":"None","bHouse":false,"iRty":12,"iQSValue":0,"dID":6953,"bCoins":false,"iQSIndex":-1,"bTemp":false}""";
        const string chainsaw = """{"iRty":12,"sFile":"items/swords/Chainsaw4a.swf","bTemp":false,"sDesc":"Blue is definitely your color. Seems like it doesn't work all the time though...","ItemID":1066,"iStk":1,"sReqQuests":"","bPTR":false,"iQty":1,"metaValues":{},"sLink":"","iCost":5000,"sType":"Sword","sName":"Blue Sneevil Chainsaw","bUpg":false,"iQSIndex":-1,"iQSValue":0,"bStaff":false,"sES":"Weapon","dQty":1,"iDPS":100,"iLvl":1,"iRng":10,"bCoins":false,"sElmt":"None","bHouse":false,"sIcon":"iwsword","dID":1066}""";
        static string Owned(string item, int charItemId, bool equipped) =>
            "{\"CharItemID\":" + charItemId + ",\"bEquip\":" + (equipped ? "true" : "false") + ",\"EnhLvl\":75,\"EnhPatternID\":9,\"bBank\":false," +
            item[1..].Replace("\"iQty\":1", "\"iQty\":37");
        var ownedJson = "[" + string.Join(",",
            Owned(cape, 481516231, true), Owned(armor, 481516232, true), Owned(houseItem, 481516233, false),
            Owned(polearm, 481516234, false), Owned(chainsaw, 481516235, true)) + "]";

        // Parsing is defensive: anything that is not an array of item objects is "not read yet", never an empty inventory.
        foreach (var bad in new[] { null, "", "null", "{}", "[]", "[1,2]", "[{\"x\":1}]", "[{\"ItemID\":" })
            Assert(PacketCollectorEngine.ParseOwnedItems(bad) == null, $"'{bad}' must not parse as owned items");
        var owned = PacketCollectorEngine.ParseOwnedItems(ownedJson);
        Assert(owned?.Count == 5, "The owned items array must parse");

        var oEng = new PacketCollectorEngine();
        oEng.SchemaSampler.Enabled = true;
        oEng.SetPlayerCombatContext(selfEntityId: 4242, className: "Sample Caster", level: 50, selfUsername: "selfname", weaponItemId: 1066, weaponType: "Sword");
        Assert(oEng.RecordOwnedItems(owned!, 1066) == 4, "Four owned items upserted (the house item is skipped)");
        // eridanipast: auto attack crit 1195 on m:4 (real ct sample, also used by test 17).
        const string aaCrit = """
        {"sarsa":[{"cInf":"p:<SELF>","actID":19,"iRes":1,"a":[{"hp":1195,"type":"crit","tInf":"m:4","actRef":"aa"}]}],"p":{"<SELF>":{"intState":1}},"m":{"4":{"intHP":0,"targets":["<SELF>"],"intState":0,"intMP":0}},"anims":[{"cInf":"p:<SELF>","strl":"sp_kaaa","tInf":"m:4","strFrame":"r3","fx":"w","animStr":"Cast1"}],"cmd":"ct"}
        """;
        oEng.ProcessExtensionPacketJson(Self(aaCrit));
        var oDelta = oEng.TakeDeltaSnapshot();
        Assert(oDelta.Items[1066] is { Name: "Blue Sneevil Chainsaw", Category: "Sword", ItemRange: 10, ItemDps: 100, ItemLevel: 1, ItemRarity: 12, EnhancementPatternID: 0 } &&
               oDelta.Items[44504] is { Coins: true, ItemDps: 0, ItemRarity: 13 } && oDelta.Items[1029].Upgrade && !oDelta.Items.ContainsKey(73857),
            "Owned items give the catalog their item-level stats; the per-character EnhPatternID is never read; house items never");
        var oBucket = oDelta.Classes["Sample Caster"].SkillCombatByProfile.Single(p => p.Key.EndsWith("|I1066", StringComparison.Ordinal)).Value;
        Assert(oBucket.Weapon is { ItemID: 1066, Type: "Sword", Range: 10, Dps: 100, Level: 1, Rarity: 12 },
            $"A new bucket of an owned weapon (never in an item packet) gets iRng/iDPS/iLvl/iRty; got Range={oBucket.Weapon?.Range}");

        // The stored catalog keeps what owned items must not change (enhancement pattern, quest links).
        var target = new SkuaSim.Collector.Models.GameDatabase();
        target.Items[1066] = new SkuaSim.Collector.Models.CapturedItem { ID = 1066, Name = "Blue Sneevil Chainsaw", EnhancementPatternID = 1, RequiredByQuestIds = { 555 } };
        GameDatabaseStore.MergeInto(target, oDelta);
        Assert(target.Items[1066] is { EnhancementPatternID: 1, ItemRange: 10, ItemDps: 100 } && target.Items[1066].RequiredByQuestIds.Contains(555),
            "Merging owned-item stats keeps the catalog's EnhancementPatternID and quest links");

        // Missing or malformed stats stay unknown (null), never 0.
        var partial = PacketCollectorEngine.ParseOwnedItems("[" + Owned(polearm, 1, false).Replace("\"iRty\":12,", "").Replace("\"iDPS\":0", "\"iDPS\":\"n/a\"") + "]")!;
        var pEng = new PacketCollectorEngine();
        pEng.RecordOwnedItems(partial, 0);
        Assert(pEng.TakeDeltaSnapshot().Items[6953] is { ItemRarity: null, ItemDps: null, ItemRange: 10 }, "A missing iRty or a non-number iDPS stays null");

        // The sample: first 3 non-house items + the equipped weapon, per-character amounts and IDs redacted.
        var ownedSchemaPath = Path.Combine(tempDir, "owned_packet_schemas.json");
        oEng.SchemaSampler.FlushToFiles(ownedSchemaPath);
        var ownedText = File.ReadAllText(ownedSchemaPath);
        var ownedSamples = JObject.Parse(ownedText)["Categories"]?[SkuaSim.Collector.Diagnostics.PacketSchemaSampler.OwnedItemsCategory] as JArray;
        var ownedPayload = ownedSamples?[0]?["Payload"];
        var sampledIds = (ownedPayload?["items"] as JArray)?.Select(i => (int?)i["ItemID"]).ToList() ?? new();
        Assert(ownedSamples?.Count == 1 && sampledIds.SequenceEqual(new int?[] { 1029, 44504, 6953, 1066 }) &&
               ownedPayload?["items#count"] == null && (int?)ownedPayload?["equippedWeaponIndex"] == 3,
            $"One sample with the first 3 owned items + the equipped weapon; got [{string.Join(",", sampledIds)}]");
        Assert(!ownedText.Contains("48151623") && !ownedText.Contains("\"iQty\": 37") && !ownedText.Contains("Elemental Attempt Guard") &&
               !ownedText.Contains("selfname") && (string?)ownedPayload?["items"]?[0]?["iQty"] == "<REDACTED>" &&
               (string?)ownedPayload?["items"]?[0]?["CharItemID"] == "<REDACTED>" && (int?)ownedPayload?["items"]?[3]?["iRng"] == 10,
            "The owned-items sample never keeps CharItemID, owned quantities, house items or the username");

        // 1.7.0's loadInventoryBig sample now redacts the owned quantity too.
        var invTrim = SkuaSim.Collector.Diagnostics.PacketSchemaSampler.TrimInventoryPayload(JObject.Parse("{\"cmd\":\"loadInventoryBig\",\"items\":" + ownedJson + "}"));
        Assert((string?)invTrim["items"]?[0]?["iQty"] == "<REDACTED>" && (int?)invTrim["items"]?[0]?["ItemID"] == 1029,
            "The trimmed inventory packet sample redacts iQty");

        // Shared files with class data only (no maps/monsters) are collected data (user decision 2026-12-10).
        var classOnlyPath = Path.Combine(tempDir, "class_only.json");
        var classOnly = new SkuaSim.Collector.Models.GameDatabase { ContributorId = "dddddddddddddddddddddddddddddddd" };
        classOnly.Classes["Sample Caster"] = oDelta.Classes["Sample Caster"];
        GameDatabaseStore.WriteFile(classOnlyPath, classOnly);
        var classOnlyRead = GameDatabaseStore.ReadSharedFile(classOnlyPath);
        Assert(classOnlyRead.Classes.ContainsKey("Sample Caster") && classOnlyRead.Maps.Count == 0, "A class-only shared file must be accepted");
        var emptyPath = Path.Combine(tempDir, "empty_shared.json");
        GameDatabaseStore.WriteFile(emptyPath, new SkuaSim.Collector.Models.GameDatabase { ContributorId = "eeeeeeeeeeeeeeeeeeeeeeeeeeeeeeee" });
        var emptyRejected = false;
        try { GameDatabaseStore.ReadSharedFile(emptyPath); } catch (InvalidDataException) { emptyRejected = true; }
        Assert(emptyRejected, "A file without any collected data is still rejected");
        Console.WriteLine("   OK: owned-item stats in the catalog and weapon context, per-character keys/house items never read, defensive parse, private sample, class-only shared files");
    }

    Console.WriteLine("19. Testing collector 1.8.0 own mana per class (ct.p intMP series by cause, uotls self sample, monster targets privacy)...");
    {
        // Real anonymized ct packets from packet_schemas.json (2026-11-19/21). As in test 17, "p:<SELF>" / "<SELF>" become this
        // test's player (entity 4242, user "selfname"). Other players' names in a monster's "targets" are replaced by the
        // placeholders "someoneelse" / "selfnamef" (the real sample held two real names; they are not copied here).
        static string Self(string dataObj) =>
            "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj.Replace("p:<SELF>", "p:4242").Replace("\"<SELF>\"", "\"selfname\"") + "}}";
        // eridanipast-like room, own a1 cast (crit 603), own mana 77, intState 1; the monster's targets list player names.
        const string castA1 = """
        {"cmd":"ct","p":{"<ALLY_1>":{"intState":1},"<ALLY_2>":{"intState":1},"<SELF>":{"intMP":77,"intState":1}},"m":{"3":{"intHP":0,"intMP":0,"intState":0,"targets":["someoneelse","<SELF>","selfnamef"]}},"anims":[{"strFrame":"r2","fx":"m","animStr":"Castgood","cInf":"p:<SELF>","strl":"sp_ed1","tInf":"m:3,m:1,m:2"}],"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"hp":603,"type":"crit","actRef":"a1","tInf":"m:3"}],"actID":13}]}
        """;
        // sandsea: own DoT tick 51 on m:2 and an aura- on the monster; own mana 33.
        const string ownDotTick = """
        {"p":{"<SELF>":{"intHP":1333,"intSP":100,"intMP":33}},"m":{"2":{"intHP":788}},"sara":[{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":51,"typ":"d","tInf":"m:2"}}],"cmd":"ct","a":[{"aura":{"nam":"Detonate"},"tInf":"m:2","cmd":"aura-"}]}
        """;
        // icestormarena: two monster attacks on self, both dodged; own mana 79, an ally's 73 (must be ignored).
        const string dodgedTwice = """
        {"sara":[{"actionResult":{"tInf":"p:<SELF>","type":"dodge","hp":0,"cInf":"m:9"},"iRes":1},{"actionResult":{"tInf":"p:<SELF>","type":"dodge","hp":0,"cInf":"m:11"},"iRes":1}],"p":{"<ALLY_1>":{"intHP":785,"intMP":73},"<SELF>":{"intHP":656,"intMP":79}},"anims":[{"tInf":"p:<SELF>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:9","strFrame":"r6"},{"tInf":"p:<ALLY_2>","fx":"m","animStr":"Attack1,Attack2","cInf":"m:10","strFrame":"r6"}],"cmd":"ct"}
        """;
        // sandsea (shape ct|sandsea|cmd,p): a tick with nothing but player values.
        const string quiet84 = """{"p":{"<SELF>":{"intHP":1665,"intSP":100,"intMP":84}},"cmd":"ct"}""";
        // icestormarena (shape ct|icestormarena|cmd,p): own 87, the ally's 84.
        const string quiet87 = """{"p":{"<ALLY_1>":{"intHP":817,"intMP":84,"intSP":100},"<SELF>":{"intHP":672,"intMP":87,"intSP":100}},"cmd":"ct"}""";
        // Own HoT tick -124 on self, two aura- on self; own mana 98.
        const string ownHot = """
        {"sara":[{"actionResult":{"tInf":"p:<SELF>","typ":"d","cInf":"p:<SELF>","hp":-124},"iRes":1}],"p":{"<SELF>":{"intHP":3565,"intMP":98}},"cmd":"ct","a":[{"tInf":"p:<SELF>","cmd":"aura-","aura":{"nam":"Symbiogenesis"}},{"tInf":"p:<SELF>","cmd":"aura-","aura":{"nam":"Removes Writhe"}}]}
        """;
        // genesisgarden: own auto attack on two targets; p carries only intState 2 (no mana value).
        const string aaState2 = """
        {"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":854,"actRef":"aa"},{"tInf":"m:8","type":"hit","hp":218,"actRef":"aa"}],"actID":0}],"cmd":"ct","p":{"<SELF>":{"intState":2}},"m":{"8":{"intHP":7082,"intState":2}}}
        """;
        // escherion: own a2 party heal, two crits (self and an ally); own mana 55.
        const string healA2 = """
        {"p":{"<SELF>":{"intHP":3823,"intMP":55,"dLeaf":55},"<ALLY_1>":{"intHP":3801,"dLeaf":96}},"sarsa":[{"cInf":"p:<SELF>","actID":154,"iRes":1,"a":[{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<SELF>"},{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<ALLY_2>"}]}],"cmd":"ct"}
        """;
        // eridanipast: own a3 self buff (type none), own mana 75.
        const string buffA3 = """
        {"sarsa":[{"cInf":"p:<SELF>","actID":1,"iRes":1,"a":[{"hp":0,"type":"none","tInf":"p:<SELF>","actRef":"a3"}]}],"p":{"<SELF>":{"intHP":3665,"dLeaf":75,"intMP":75}},"cmd":"ct"}
        """;
        // genesisgarden: own proc crit (p3), own mana 100 = the pool maximum.
        const string procAtMax = """
        {"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":1366,"actRef":"p3"}],"actID":-1}],"cmd":"ct","p":{"<SELF>":{"intMP":100}},"m":{"9":{"intHP":3562}}}
        """;

        var clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        PacketCollectorEngine NewEngine()
        {
            var e = new PacketCollectorEngine();
            e.SetPlayerCombatContext(selfEntityId: 4242, className: "Mana Sample", level: 50, maxHealth: 4500, selfUsername: "selfname");
            e.SetSelfMaxMana(100);
            e.CombatClockUtc = () => clock;
            return e;
        }
        var me = NewEngine();
        void At(double seconds, string packet) { clock = clock.AddSeconds(seconds); me.ProcessExtensionPacketJson(Self(packet)); }
        At(0, castA1);       // first value: unpaired
        At(2, ownDotTick);   // tick, 77 -> 33
        At(1, dodgedTwice);  // taken (0 landed, 2 avoided), 33 -> 79
        At(3, quiet84);      // quiet:idle (intState 1 from the a1 packet), 79 -> 84
        At(1, quiet87);      // quiet:idle, 84 -> 87 (the ally's 84 ignored)
        At(1, ownHot);       // tick (the HoT wins over its aura-), 87 -> 98
        At(1, aaState2);     // no mana value; intState becomes 2
        At(1, quiet84);      // quiet:combat, 98 -> 84; elapsed 2 s (the aa packet carried no value)
        At(1, healA2);       // cast:a2 (2 results, 2 crits), 84 -> 55
        At(16, quiet84);     // longer than MaxIntervalMs: unpaired
        At(1, buffA3);       // cast:a3, 84 -> 75
        At(1, procAtMax);    // ended at the maximum: left out
        At(1, quiet84);      // quiet:combat, 100 -> 84 (a fall from the maximum still counts)

        var mana = me.TakeDeltaSnapshot().Classes["Mana Sample"].Mana;
        string Hist(CapturedManaBucket b) => string.Join(",", b.Histogram.Select(p => $"{p.Key}x{p.Value}"));
        CapturedManaBucket B(string cause) => mana.ByCause.TryGetValue(cause, out var b) ? b : new CapturedManaBucket();
        Assert(mana.Observations == 12 && mana.Unpaired == 2 && mana.EndedAtMax == 1 && mana.MaxManaSeen == 100,
            $"12 own values (the aa packet has none), 2 unpaired, 1 at the maximum; got {mana.Observations}/{mana.Unpaired}/{mana.EndedAtMax}/{mana.MaxManaSeen}");
        var tick = B(ManaCauses.Tick);
        Assert(tick.Samples == 2 && tick.DeltaSum == -44 + 11 && tick.ElapsedMs == 3000 && Hist(tick) == "-44x1,11x1",
            $"Own DoT/HoT tick packets: 2 intervals (-44, +11); got {tick.Samples} {tick.DeltaSum} {tick.ElapsedMs} [{Hist(tick)}]");
        var taken = B(ManaCauses.Taken);
        Assert(taken.Samples == 1 && taken.DeltaSum == 46 && taken.Events == 0 && taken.Avoided == 2,
            $"Two dodged monster attacks: taken, 0 landed / 2 avoided, +46; got {taken.Samples} {taken.DeltaSum} {taken.Events}/{taken.Avoided}");
        var idle = B(ManaCauses.QuietIdle);
        Assert(idle.Samples == 2 && idle.DeltaSum == 8 && idle.ElapsedMs == 4000 && Hist(idle) == "3x1,5x1",
            $"Player-values-only ticks with intState 1: quiet:idle +5 in 3 s and +3 in 1 s; got {idle.Samples} {idle.DeltaSum} {idle.ElapsedMs} [{Hist(idle)}]");
        var combat = B(ManaCauses.QuietCombat);
        Assert(combat.Samples == 2 && combat.DeltaSum == -14 - 16 && combat.ElapsedMs == 3000,
            $"Player-values-only ticks after intState 2: quiet:combat; got {combat.Samples} {combat.DeltaSum} {combat.ElapsedMs}");
        var a2 = B(ManaCauses.CastPrefix + "a2");
        var a3 = B(ManaCauses.CastPrefix + "a3");
        Assert(a2.Samples == 1 && a2.DeltaSum == -29 && a2.Events == 2 && a2.Crits == 2 && a3.Samples == 1 && a3.DeltaSum == -9 && a3.Events == 1,
            $"Own casts per actRef: a2 -29 (2 results, 2 crits), a3 -9; got a2 {a2.Samples}/{a2.DeltaSum}/{a2.Events}/{a2.Crits}, a3 {a3.Samples}/{a3.DeltaSum}");
        // v10: the p3 proc that ended at the maximum is censored in its own bucket (no exact sample); the aa packet with no
        // intMP is an implicit zero delta of cast:aa.
        var p3 = B(ManaCauses.CastPrefix + "p3");
        var aaCast = B(ManaCauses.CastPrefix + "aa");
        Assert(p3.Samples == 0 && p3.CensoredSamples == 1 && p3.CensoredDeltaSum == 100 - 75 && p3.CensoredElapsedMs == 1000,
            $"An interval that ends at the maximum is censored in its cause bucket (lower bound 25); got {p3.CensoredSamples}/{p3.CensoredDeltaSum}/{p3.CensoredElapsedMs}");
        Assert(aaCast.Samples == 1 && aaCast.ImplicitUnchanged == 1 && aaCast.Unchanged == 1 && aaCast.ElapsedMs == 0 && aaCast.Events == 2 && aaCast.Crits == 1,
            "An own auto attack with no intMP is filed as an implicit zero delta with no elapsed time");
        Assert(!mana.ByCause.ContainsKey(ManaCauses.Mixed) && mana.ByCause.Values.Sum(b => b.Samples) == 10,
            $"Every paired interval below the maximum is in exactly one bucket; got [{string.Join(", ", mana.ByCause.Select(p => $"{p.Key}:{p.Value.Samples}"))}]");

        // A cast and a hit taken in one packet are "mixed"; death and a class change restart the series.
        var mixedEng = NewEngine();
        clock = clock.AddSeconds(1);
        mixedEng.ProcessExtensionPacketJson(Self(buffA3));
        clock = clock.AddSeconds(1);
        var castAndDodge = """
        {"sarsa":[{"cInf":"p:<SELF>","actID":1,"iRes":1,"a":[{"hp":0,"type":"none","tInf":"p:<SELF>","actRef":"a3"}]}],"sara":[{"actionResult":{"tInf":"p:<SELF>","type":"dodge","hp":0,"cInf":"m:9"},"iRes":1}],"p":{"<SELF>":{"intHP":3665,"intMP":66}},"cmd":"ct"}
        """;
        mixedEng.ProcessExtensionPacketJson(Self(castAndDodge));
        clock = clock.AddSeconds(1);
        mixedEng.ProcessExtensionPacketJson(Self("""{"p":{"<SELF>":{"intHP":0,"intMP":60,"intState":0}},"cmd":"ct"}"""));
        clock = clock.AddSeconds(1);
        mixedEng.ProcessExtensionPacketJson(Self(quiet84));
        mixedEng.SetPlayerCombatContext(selfEntityId: 4242, className: "Other Class", level: 50, selfUsername: "selfname");
        clock = clock.AddSeconds(1);
        mixedEng.ProcessExtensionPacketJson(Self(quiet87));
        var mixedDelta = mixedEng.TakeDeltaSnapshot();
        var mixedMana = mixedDelta.Classes["Mana Sample"].Mana;
        Assert(mixedMana.ByCause.TryGetValue(ManaCauses.Mixed, out var mixedBucket) && mixedBucket.Samples == 1 && mixedBucket.DeltaSum == -9 &&
               mixedMana.ByCause.Values.Sum(b => b.Samples) == 1 && mixedMana.Unpaired == 2,
            "A cast with a hit taken is mixed; the value after a death is never paired with the one before");
        Assert(mixedDelta.Classes["Other Class"].Mana.Unpaired == 1 && mixedDelta.Classes["Other Class"].Mana.ByCause.Count == 0,
            "After a class change the first value of the new class is unpaired (never an interval across classes)");

        // Per level/rank/gear profile, merge across flushes and files, JSON round trip.
        var manaStorePath = Path.Combine(tempDir, "mana_gamedata.json");
        var manaStore = new GameDatabaseStore(manaStorePath) { MutexName = TestMutex.Name };
        var replay = NewEngine();
        foreach (var p in new[] { castA1, ownDotTick, dodgedTwice, quiet84, quiet87 })
        {
            clock = clock.AddSeconds(1);
            replay.ProcessExtensionPacketJson(Self(p));
        }
        manaStore.FlushDelta(replay.TakeDeltaSnapshot());
        foreach (var p in new[] { castA1, ownDotTick, dodgedTwice, quiet84, quiet87 })
        {
            clock = clock.AddSeconds(1);
            replay.ProcessExtensionPacketJson(Self(p));
        }
        var manaDb = manaStore.FlushDelta(replay.TakeDeltaSnapshot());
        var reread = GameDatabaseStore.ReadSharedFile(manaStorePath);
        foreach (var db in new[] { manaDb, reread })
        {
            var cls = db.Classes["Mana Sample"];
            var idleMerged = cls.Mana.ByCause[ManaCauses.QuietIdle];
            Assert(idleMerged.Samples == 4 && idleMerged.Histogram[5] == 2 && idleMerged.Histogram[3] == 2 && cls.Mana.Unpaired == 1 &&
                   cls.Mana.ByCause[ManaCauses.CastPrefix + "a1"].DeltaSum == 77 - 87 &&
                   cls.ManaByProfile.Count == 1 && cls.ManaByProfile.Values.Single().ByCause[ManaCauses.QuietIdle].Samples == 4,
                $"Two flushes add up in the class and in its one level/rank/gear profile; got {idleMerged.Samples} [{Hist(idleMerged)}], profiles {cls.ManaByProfile.Count}");
        }
        var manaText = File.ReadAllText(manaStorePath);
        Assert(!manaText.Contains("selfname") && !TestText.WithoutTimes(manaText).Contains("4242") && !manaText.Contains("someoneelse"),
            "The mana data never holds the player name, entity ID or other players' names");

        // A file from before 1.8.0 (no Mana keys) loads with empty buckets.
        var oldClassPath = Path.Combine(tempDir, "pre180.json");
        var oldJson = JObject.Parse(manaText);
        foreach (var c in ((JObject)oldJson["Classes"]!).Properties().Select(p => (JObject)p.Value))
        {
            c.Remove("Mana");
            c.Remove("ManaByProfile");
        }
        File.WriteAllText(oldClassPath, oldJson.ToString());
        var oldRead = GameDatabaseStore.ReadSharedFile(oldClassPath);
        Assert(oldRead.Classes["Mana Sample"].Mana is { Observations: 0 } && oldRead.Classes["Mana Sample"].ManaByProfile.Count == 0 &&
               oldRead.SchemaVersion == GameDatabase.CurrentSchemaVersion && GameDatabase.CurrentSchemaVersion == 12,
            "Additive: a schema 6 file without mana data loads with empty mana buckets (no schema bump)");

        // uotls: the own player's update is read for mana and sampled in full with "unm" redacted; another player's is not.
        // Key set from the real skeleton_uotls sample (cmd, unm, o{intHP, intHPMax, intMPMax, intMP}); 1.7.x kept no values,
        // so the numbers here are placeholders (1.8.0 samples the own packet to confirm what the server sends).
        var uEng = NewEngine();
        uEng.SchemaSampler.Enabled = true;
        clock = clock.AddSeconds(1);
        uEng.ProcessExtensionPacketJson(Self(quiet84));
        clock = clock.AddSeconds(2);
        uEng.ProcessExtensionPacketJson("""{"params":{"type":"json","dataObj":{"cmd":"uotls","unm":"selfname","o":{"intHP":1700,"intHPMax":4500,"intMPMax":100,"intMP":90}}}}""");
        clock = clock.AddSeconds(1);
        uEng.ProcessExtensionPacketJson("""{"params":{"type":"json","dataObj":{"cmd":"uotls","unm":"someoneelse","o":{"intHP":10,"intHPMax":20,"intMPMax":100,"intMP":5}}}}""");
        clock = clock.AddSeconds(1);
        uEng.ProcessExtensionPacketJson(Self(castA1));
        var uMana = uEng.TakeDeltaSnapshot().Classes["Mana Sample"].Mana;
        Assert(uMana.ByCause.TryGetValue(ManaCauses.Uotls, out var uo) && uo.Samples == 1 && uo.DeltaSum == 6 && uo.ElapsedMs == 2000 &&
               uMana.ByCause.TryGetValue(ManaCauses.CastPrefix + "a1", out var ua1) && ua1.DeltaSum == -13 && ua1.ElapsedMs == 2000,
            "The own uotls value is in the series (84 -> 90), another player's is ignored (90 -> 77 for the a1 cast)");
        var uSchemaPath = Path.Combine(tempDir, "uotls_packet_schemas.json");
        uEng.SchemaSampler.FlushToFiles(uSchemaPath);
        var uText = File.ReadAllText(uSchemaPath);
        var uDoc = JObject.Parse(uText);
        var selfSamples = uDoc["Categories"]?[SkuaSim.Collector.Diagnostics.PacketSchemaSampler.OwnUserUpdateCategory] as JArray;
        var uCounts = (JObject)uDoc["CommandCounts"]!;
        Assert(selfSamples?.Count == 1 && (string?)selfSamples[0]?["Payload"]?["unm"] == "<REDACTED>" && (int?)selfSamples[0]?["Payload"]?["o"]?["intMP"] == 90 &&
               uCounts.Value<long>("keys:uotls:self:cmd,o{intHP,intHPMax,intMP,intMPMax},unm") == 1 &&
               uCounts.Value<long>("keys:uotls:other:cmd,o{intHP,intHPMax,intMP,intMPMax},unm") == 1,
            $"The own uotls is sampled with values and unm redacted; the census splits own/other key sets: {uCounts.ToString(Newtonsoft.Json.Formatting.None)}");
        Assert(!uText.Contains("selfname") && !uText.Contains("someoneelse") && !TestText.WithoutTimes(uText).Contains("4242"),
            "No player name or entity ID in the samples: monster targets are aliased, the own name redacted");
        var targets = uText.Contains("\"targets\"") ? Newtonsoft.Json.Linq.JToken.Parse(uText).SelectTokens("$..targets").First() : null;
        Assert(targets == null || targets.Values<string>().All(n => n == "<SELF>" || n!.StartsWith("<ALLY_")),
            $"Monster targets keep only <SELF>/<ALLY_n>, got {targets}");

        // Legacy samples on disk with other players' names in a monster's targets are cleaned on the next flush.
        var legacyPath = Path.Combine(tempDir, "legacy_targets_schemas.json");
        var legacyTargetsDoc = new JObject
        {
            ["Note"] = "legacy",
            ["CommandCounts"] = new JObject(),
            ["Categories"] = new JObject { ["ct_sarsa_sample"] = new JArray(new JObject
            {
                ["CapturedUtc"] = "2026-11-19T03:55:42Z", ["Command"] = "ct", ["MapContext"] = "eridanipast", ["ShapeKey"] = "legacy",
                ["Payload"] = JObject.Parse(castA1)
            }) }
        };
        File.WriteAllText(legacyPath, legacyTargetsDoc.ToString());
        var cleaner = new PacketCollectorEngine();
        cleaner.SchemaSampler.Enabled = true;
        cleaner.ProcessExtensionPacketJson("""{ "params": { "type": "str", "dataObj": [ "respawnMon", "-1", "1" ] } }""");
        cleaner.SchemaSampler.FlushToFiles(legacyPath);
        var cleaned = File.ReadAllText(legacyPath);
        Assert(!cleaned.Contains("someoneelse") && !cleaned.Contains("selfnamef") && cleaned.Contains("<ALLY_"),
            "Legacy monster targets lose other players' names on the next flush");
        Console.WriteLine("   OK: own mana by cause (casts per actRef, ticks, hits taken, quiet idle/combat, uotls), max/gap/death/class resets, profiles, merge, privacy");
    }

    Console.WriteLine("20. Testing collector 1.8.1 mana context (own damage / own HP max, target HP max, HP %, $cmc, all-avoided intervals)...");
    {
        // Real anonymized packets from packet_schemas.json (2026-11-19/21); "<SELF>" becomes this test's player as in test 19.
        static string Self(string dataObj) =>
            "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj.Replace("p:<SELF>", "p:4242").Replace("\"<SELF>\"", "\"selfname\"") + "}}";
        // icestormarena room with its Icewing Grunt at MonMapID 13 (MonID 3987, r7, level 20, intHPMax 1430: the values the
        // collector stored from the real moveToArea in the local gamedata.json; same packet shape as test 8's wolfMap).
        const string iceMap = """{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"icestormarena","mondef":[{"sRace":"Elemental","strMonName":"Icewing Grunt","intLevel":20,"MonID":3987}],"monmap":[{"MonID":3987,"strFrame":"r7","MonMapID":13}],"monBranch":[{"intHP":1430,"intHPMax":1430,"iLvl":20,"wDPS":10,"MonMapID":13,"MonID":3987}]} } }""";
        // icestormarena (shape ct|icestormarena|cmd,p): own HP 672, own mana 87.
        const string quiet87 = """{"p":{"<ALLY_1>":{"intHP":817,"intMP":84,"intSP":100},"<SELF>":{"intHP":672,"intMP":87,"intSP":100}},"cmd":"ct"}""";
        // icestormarena: own a1 hit of 89 on m:13, own mana 79, no own HP in the packet.
        const string a1OnGrunt = """
        {"cmd":"ct","sarsa":[{"iRes":1,"cInf":"p:<SELF>","actID":4,"a":[{"actRef":"a1","tInf":"m:13","hp":89,"type":"hit"}]}],"anims":[{"tInf":"m:13","animStr":"Attack4","cInf":"p:<SELF>","fx":"m","strFrame":"r7"}],"p":{"<SELF>":{"intMP":79}},"m":{"13":{"intHP":748}},"a":[{"tInf":"m:13","cmd":"aura+","auras":[{"nam":"Viper's Kiss","passive":false,"casterType":"p","dur":7,"icon":"isp1","casterId":"<SELF_ID>","isNew":true,"ts":1795060603102,"t":"s"}],"cInf":"p:<SELF>"}]}
        """;
        // oaklore: the full "stu" sent at login ($cmc 1 = Mana Consumption).
        const string stuFull = """
        {"tempSta":{"ba":{"INT":47,"LCK":19,"WIS":19,"END":9},"he":{"INT":58,"LCK":23,"WIS":23,"END":12},"Weapon":{"INT":71,"LCK":28,"WIS":28,"END":15},"ar":{"INT":58,"LCK":23,"WIS":23,"END":12}},"sta":{"$cdi":1,"$WIS":181,"$cpi":1,"_INT":194,"$ap":70,"$cpo":1,"$cao":1.1,"$tcr":0.2882,"_END":118,"$scm":2.8232,"$cdo":1.2,"$smb":0,"$cai":1,"$LCK":181,"_WIS":88,"$cho":1,"_DEX":65,"$STR":35,"$tha":0.2142,"$chi":1,"$dsh":50,"$cmo":1.6258,"$INT":428,"$sp":983,"$shb":0,"_LCK":88,"$DEX":65,"$cmc":1,"$cmi":0.3742,"_STR":35,"$thi":0.0794,"$END":166,"$tdo":0.1744},"cmd":"stu","wDPS":77}
        """;
        // eridanipast: two monster attacks on self, a miss and a dodge; own HP 3665, mana 75.
        const string missAndDodge = """
        {"p":{"<SELF>":{"intHP":3665,"intMP":75}},"sara":[{"iRes":1,"actionResult":{"hp":0,"cInf":"m:6","type":"miss","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":0,"cInf":"m:5","type":"dodge","tInf":"p:<SELF>"}}],"anims":[{"cInf":"m:6","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"},{"cInf":"m:5","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"}],"cmd":"ct","a":[{"aura":{"nam":"Symbiogenesis"},"tInf":"p:<SELF>","cmd":"aura-"},{"aura":{"nam":"Removes Writhe"},"tInf":"p:<SELF>","cmd":"aura-"}]}
        """;
        // eridanipast: a monster hit of 52 on self; own HP 3613, mana 75.
        const string hit52 = """
        {"p":{"<SELF>":{"intHP":3613,"intMP":75}},"sara":[{"iRes":1,"actionResult":{"hp":52,"cInf":"m:4","type":"hit","tInf":"p:<SELF>"}}],"anims":[{"cInf":"m:4","fx":"m","tInf":"p:<SELF>","strFrame":"r3","animStr":"Attack1,Attack2"}],"cmd":"ct","a":[{"aura":{"nam":"Symbiogenesis"},"tInf":"p:<SELF>","cmd":"aura-"},{"aura":{"nam":"Removes Writhe"},"tInf":"p:<SELF>","cmd":"aura-"}]}
        """;
        // escherion: own a2 party heal (negative hp on self and an ally: no damage dealt); own HP 3823, mana 55.
        const string healA2 = """
        {"p":{"<SELF>":{"intHP":3823,"intMP":55,"dLeaf":55},"<ALLY_1>":{"intHP":3801,"dLeaf":96}},"sarsa":[{"cInf":"p:<SELF>","actID":154,"iRes":1,"a":[{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<SELF>"},{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<ALLY_2>"}]}],"cmd":"ct"}
        """;
        // sandsea (shape ct|sandsea|cmd,p): a tick with player values only.
        const string quiet84 = """{"p":{"<SELF>":{"intHP":1665,"intSP":100,"intMP":84}},"cmd":"ct"}""";
        // genesisgarden: own proc crit 1366 on m:9 with mana 100 = the pool maximum.
        const string procAtMax = """
        {"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":1366,"actRef":"p3"}],"actID":-1}],"cmd":"ct","p":{"<SELF>":{"intMP":100}},"m":{"9":{"intHP":3562}}}
        """;

        var clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        PacketCollectorEngine NewEngine()
        {
            var e = new PacketCollectorEngine();
            e.SetPlayerCombatContext(selfEntityId: 4242, className: "Mana Context", level: 50, maxHealth: 4500, selfUsername: "selfname");
            e.SetSelfMaxMana(100);
            e.CombatClockUtc = () => clock;
            return e;
        }
        void Run(PacketCollectorEngine e)
        {
            void At(double seconds, string packet) { clock = clock.AddSeconds(seconds); e.ProcessExtensionPacketJson(packet); }
            At(0, iceMap);
            At(1, Self(quiet87));      // first value: unpaired; own HP 672 is kept
            At(1, Self(a1OnGrunt));    // cast:a1 87 -> 79: damage 89, own ratio 89/4500 = 19 per mille, target 89/1430 = 62, HP 672 = 14 %, $cmc unknown
            At(0.5, Self(stuFull));    // $cmc 1
            At(1, Self(missAndDodge)); // taken 79 -> 75, all avoided, damage 0, HP 3665 = 81 %
            At(1, Self(hit52));        // taken 75 -> 75, damage 52 = 11 per mille, HP 3613 = 80 %
            At(1, Self(healA2));       // cast:a2 75 -> 55, heals are no damage: ratio 0, HP 3823 = 84 %
            At(1, Self(quiet84));      // quiet: no context
            At(1, Self(procAtMax));    // at the maximum: left out
        }
        var eng = NewEngine();
        eng.SchemaSampler.Enabled = true;
        Run(eng);
        var cls = eng.TakeDeltaSnapshot().Classes["Mana Context"];
        var byCause = cls.Mana.ByCause;
        string Hist(CapturedManaCell c) => string.Join(",", c.Histogram.Select(p => $"{p.Key}x{p.Value}"));

        var a1 = byCause[ManaCauses.CastPrefix + "a1"].Context;
        Assert(a1 is { Samples: 1, DamageSum: 89, OwnHpMaxKnown: 1, OwnHpKnown: 1, TargetHpMaxKnown: 1 } &&
               a1.ByOwnHpRatio.Keys.SequenceEqual(new[] { 10 }) && a1.ByOwnHpRatio[10].RatioPermilleSum == 19 && Hist(a1.ByOwnHpRatio[10]) == "-8x1" &&
               a1.ByTargetHpRatio.Keys.SequenceEqual(new[] { 50 }) && a1.ByTargetHpRatio[50].RatioPermilleSum == 62 &&
               a1.ByHpPercent.Keys.SequenceEqual(new[] { 10 }) && a1.ByHpPercent[10].DeltaSum == -8 &&
               a1.ByManaConsumption.Keys.SequenceEqual(new[] { CapturedManaContext.UnknownManaConsumption }) && a1.AllAvoided.Samples == 0,
            $"a1 on the Grunt: damage 89, 19 per mille of own HP max, 62 of the target's, HP from the previous packet (14 %), $cmc not sent yet; got {Newtonsoft.Json.JsonConvert.SerializeObject(a1)}");

        var taken = byCause[ManaCauses.Taken].Context;
        Assert(taken is { Samples: 2, DamageSum: 52, OwnHpMaxKnown: 2, OwnHpKnown: 2, TargetHpMaxKnown: 0 } &&
               taken.ByOwnHpRatio.Keys.SequenceEqual(new[] { 0, 10 }) && taken.ByOwnHpRatio[0].DeltaSum == -4 && taken.ByOwnHpRatio[10].RatioPermilleSum == 11 &&
               taken.ByHpPercent.Keys.SequenceEqual(new[] { 80 }) && taken.ByHpPercent[80].Samples == 2 && Hist(taken.ByHpPercent[80]) == "-4x1,0x1" &&
               taken.ByManaConsumption.Keys.SequenceEqual(new[] { "1" }) && taken.ByManaConsumption["1"].Samples == 2 &&
               taken.AllAvoided is { Samples: 1, DeltaSum: -4 },
            $"Hits taken: the miss+dodge interval is all-avoided (-4), the 52 hit is 11 per mille, both at 80 % HP, $cmc 1; got {Newtonsoft.Json.JsonConvert.SerializeObject(taken)}");

        var a2 = byCause[ManaCauses.CastPrefix + "a2"].Context;
        Assert(a2 is { Samples: 1, DamageSum: 0, TargetHpMaxKnown: 1 } && a2.ByOwnHpRatio.Keys.SequenceEqual(new[] { 0 }) &&
               a2.ByHpPercent.Keys.SequenceEqual(new[] { 80 }) && a2.ByOwnHpRatio[0].DeltaSum == -20 && a2.AllAvoided.Samples == 0,
            "A party heal deals no damage (negative hp is healing): ratio 0, not all-avoided");
        Assert(byCause.Where(p => p.Key != ManaCauses.Taken && !p.Key.StartsWith(ManaCauses.CastPrefix)).All(p => p.Value.Context == null) &&
               (!byCause.TryGetValue(ManaCauses.CastPrefix + "p3", out var p3AtMax) || (p3AtMax.Samples == 0 && p3AtMax.CensoredSamples > 0)) &&
               cls.ManaByProfile.Values.SelectMany(m => m.ByCause.Values).All(b => b.Context == null),
            "Only cast/taken buckets of the class aggregate carry a context (not quiet buckets, not profiles, not intervals at the maximum)");
        // v7: the raw tuple of a single-result cast [damage, own HP max, crit, delta, $cmc x1000 (-1 unknown), target HP max]
        // and the own-aura split (no own aura on self in these packets: "-"; Symbiogenesis' aura- names one never applied).
        var a1Bucket = byCause[ManaCauses.CastPrefix + "a1"];
        Assert(a1Bucket.HpRelTuples is { Count: 1 } && a1Bucket.HpRelTuples[0].SequenceEqual(new[] { 89, 4500, 0, -8, -1, 1430 }) &&
               a1Bucket.ByOwnAuras != null && a1Bucket.ByOwnAuras.Keys.SequenceEqual(new[] { OwnAuraSignatures.None }) &&
               a1Bucket.ByOwnAuras[OwnAuraSignatures.None] is { Samples: 1, DeltaSum: -8 } &&
               byCause[ManaCauses.CastPrefix + "a2"].HpRelTuples == null && byCause[ManaCauses.Taken].HpRelTuples == null,
            $"v7 a1 tuple [89,4500,0,-8,-1,1430] and aura split '-'; a2 (two results) and hits taken keep no tuple; got {Newtonsoft.Json.JsonConvert.SerializeObject(a1Bucket.HpRelTuples)}");

        // Census of own cast result types (confirms the miss vocabulary of own casts when one comes) and no names in it.
        var ctxSchemaPath = Path.Combine(tempDir, "mana_context_schemas.json");
        eng.SchemaSampler.FlushToFiles(ctxSchemaPath);
        var ctxCounts = (JObject)JObject.Parse(File.ReadAllText(ctxSchemaPath))["CommandCounts"]!;
        Assert(ctxCounts.Value<long>("mana:selfResultType:hit") == 1 && ctxCounts.Value<long>("mana:selfResultType:crit") == 3 &&
               ctxCounts.Properties().Count(p => p.Name.StartsWith("mana:selfResultType:")) == 2,
            $"Own cast result types are counted per classified interval (a1 hit, a2 two crits); got {string.Join(", ", ctxCounts.Properties().Where(p => p.Name.StartsWith("mana:")).Select(p => $"{p.Name}={p.Value}"))}");

        // Merge across flushes, JSON round trip, privacy, a 1.8.0 file (no Context) still loads.
        var storePath = Path.Combine(tempDir, "mana_context_gamedata.json");
        var ctxStore = new GameDatabaseStore(storePath) { MutexName = TestMutex.Name };
        var replay = NewEngine();
        Run(replay);
        ctxStore.FlushDelta(replay.TakeDeltaSnapshot());
        Run(replay);
        var ctxMerged = ctxStore.FlushDelta(replay.TakeDeltaSnapshot());
        var reread = GameDatabaseStore.ReadSharedFile(storePath);
        foreach (var db in new[] { ctxMerged, reread })
        {
            var t = db.Classes["Mana Context"].Mana.ByCause[ManaCauses.Taken].Context!;
            var ctxA1 = db.Classes["Mana Context"].Mana.ByCause[ManaCauses.CastPrefix + "a1"].Context!;
            Assert(t.Samples == 4 && t.DamageSum == 104 && t.AllAvoided.Samples == 2 && t.ByHpPercent[80].Histogram[-4] == 2 &&
                   ctxA1.ByTargetHpRatio[50].RatioPermilleSum == 124 && ctxA1.ByManaConsumption.Keys.SequenceEqual(new[] { "1", "?" }),
                $"Two flushes add up (the second run's a1 sees $cmc 1 from the first stu); got taken {t.Samples}/{t.DamageSum}, a1 cmc [{string.Join(",", ctxA1.ByManaConsumption.Keys)}]");
        }
        var text = File.ReadAllText(storePath);
        Assert(!text.Contains("selfname") && !TestText.WithoutTimes(text).Contains("4242"), "The mana context never holds the player name or entity ID");
        var quietJson = JObject.Parse(text)["Classes"]!["Mana Context"]!["Mana"]!["ByCause"]![ManaCauses.QuietIdle] as JObject
                        ?? JObject.Parse(text)["Classes"]!["Mana Context"]!["Mana"]!["ByCause"]![ManaCauses.QuietUnknown] as JObject;
        Assert(quietJson != null && quietJson["Context"] == null, "Buckets without a context write no Context key");
        var oldJson = JObject.Parse(text);
        foreach (var bucket in oldJson.SelectTokens("$.Classes.*.Mana.ByCause.*").OfType<JObject>())
            bucket.Remove("Context");
        var oldPath = Path.Combine(tempDir, "pre181.json");
        File.WriteAllText(oldPath, oldJson.ToString());
        var oldRead = GameDatabaseStore.ReadSharedFile(oldPath);
        Assert(oldRead.Classes["Mana Context"].Mana.ByCause[ManaCauses.Taken] is { Samples: 4, Context: null } &&
               oldRead.SchemaVersion == GameDatabase.CurrentSchemaVersion && GameDatabase.CurrentSchemaVersion == 12,
            "Additive: a 1.8.0 file without contexts loads unchanged (schema stays 6)");

        // Bounds: cost states, cell histograms, and hand-edited keys mapped back onto the grid.
        var bounded = new CapturedManaContext();
        for (var i = 0; i < 40; i++)
            bounded.Record(-i, 10, false, 1000L + i * 97, 10, null, (0.5 + i / 100.0).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert(bounded.ByManaConsumption.Count == CapturedManaContext.MaxManaConsumptionStates + 1 &&
               bounded.ByManaConsumption[CapturedManaContext.OtherManaConsumption].Samples == 40 - CapturedManaContext.MaxManaConsumptionStates &&
               bounded.ByOwnHpRatio.Keys.SequenceEqual(new[] { 1000 }) && bounded.ByOwnHpRatio[1000].Histogram.Count == CapturedManaCell.MaxHistogramValues &&
               bounded.ByOwnHpRatio[1000].HistogramOverflow == 40 - CapturedManaCell.MaxHistogramValues,
            "At most 16 Mana Consumption states (+ other) and 16 delta values per cell; ratios past 1000 per mille share one cell");
        var edited = new CapturedManaContext { ByHpPercent = new() { [57] = new CapturedManaCell { Samples = 1 } }, ByOwnHpRatio = new() { [33] = new CapturedManaCell { Samples = 1 } } };
        edited.Normalize();
        Assert(edited.ByHpPercent.Keys.SequenceEqual(new[] { 50 }) && edited.ByOwnHpRatio.Keys.SequenceEqual(new[] { 30 }),
            "A loaded file's off-grid keys are mapped back onto the grid");
        Assert(CapturedManaContext.HpPercentCell(4500, 4500) == 100 && CapturedManaContext.HpPercentCell(4499, 4500) == 90 &&
               CapturedManaContext.HpPercentCell(9000, 4500) == 100 && CapturedManaContext.RatioCell(0) == 0 && CapturedManaContext.RatioCell(4) == 1,
            "HP cells floor to 10 % (only a full pool is 100); ratio cells take the last edge not above the ratio");
        Console.WriteLine("   OK: cast/taken mana context (damage, own/target HP ratios, HP %, $cmc, all-avoided), census of own result types, merge, bounds, privacy");
    }

    Console.WriteLine("21. Testing collector 1.9 / schema v7 (class category, stat gate, own auras, crit/interval context, fights, DoT by aura, respawn, group drops, v6->v7)...");
    {
        // Real anonymized packets from packet_schemas.json (2026-11-19 .. 12-10): "<SELF>"/"<SELF_ID>" become this test's
        // player (entity 4242, name "selfname"), "<ALLY_1_ID>" another player (777).
        static string Me(string dataObj) =>
            "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj.Replace("p:<SELF>", "p:4242").Replace("\"<SELF_ID>\"", "4242")
                .Replace("\"<ALLY_1_ID>\"", "777").Replace("\"<SELF>\"", "\"selfname\"") + "}}";

        // ---- A. sClassCat and the class-sync guard ----
        // The innate stats ("_" keys) of four real full stu packets fit exactly one category at one level: the model holds.
        Dictionary<string, int> Innate(int str, int end, int dex, int intl, int wis, int lck) =>
            new() { ["STR"] = str, ["END"] = end, ["DEX"] = dex, ["INT"] = intl, ["WIS"] = wis, ["LCK"] = lck };
        var bMageInnate = Innate(35, 118, 65, 194, 88, 88);       // oaklore, with the Mage updateClass (C1)
        var bRogueInnate = Innate(36, 40, 60, 9, 18, 18);         // 11-19 03:57, after the Rogue updateClass (M2)
        var bChuninInnate = Innate(161, 179, 131, 30, 60, 36);    // 11-19 04:10, Imperial Chunin (M1)
        var bApInnate = Innate(143, 119, 119, 143, 42, 30);       // 11-19 04:15, ArchPaladin (M3)
        Assert(ClassCategories.Pool(77) == 588 && ClassCategories.Matching(bMageInnate, 77).SequenceEqual(new[] { "C1" }) &&
               ClassCategories.Matching(bRogueInnate, 23).SequenceEqual(new[] { "M2" }) &&
               ClassCategories.Matching(bChuninInnate, 78).SequenceEqual(new[] { "M1" }) &&
               ClassCategories.Matching(bApInnate, 78).SequenceEqual(new[] { "M3" }) &&
               ClassCategories.Matching(bMageInnate, 76).Count == 0 && !ClassCategories.Contradicts("", bMageInnate, 77) &&
               !ClassCategories.Contradicts("M1", new Dictionary<string, int> { ["STR"] = 35 }, 77),
            "Innate stats = round(ratio x pool(level)) for C1/M2/M1/M3 real samples; unknown category or partial stats prove nothing");

        const string bUpdMage = """{"sDesc":"Mages are the quintessential magic user. They attack from a distance, able to cause great harm or restrict a target's actions.","uid":"<SELF_ID>","iCP":25961,"cmd":"updateClass","sClassCat":"C1","aMRM":["Mages gain mana from all hits landed in combat, and especially on critical hits.  The amount depends on damage relative to *their own* HP total."],"sClassName":"Mage"}""";
        const string bUpdVhl = """{"sDesc":"Nulgath ranks you a Void Highlord and bestows a portion of his power to you.","uid":"<SELF_ID>","sClassName":"Void Highlord","cmd":"updateClass","sClassCat":"M1","iCP":302500,"aMRM":["Void Highlords gain mana from all hits landed in combat, and especially on crits.  The amount depends on damage relative to *their own* HP total"]}""";
        const string bUpdAllyAp = """{"iCP":302500,"cmd":"updateClass","sClassName":"ArchPaladin","sClassCat":"M3","uid":"<ALLY_1_ID>"}""";
        const string bStuMage = """
        {"tempSta":{"ba":{"INT":47,"LCK":19,"WIS":19,"END":9},"he":{"INT":58,"LCK":23,"WIS":23,"END":12},"Weapon":{"INT":71,"LCK":28,"WIS":28,"END":15},"ar":{"INT":58,"LCK":23,"WIS":23,"END":12}},"sta":{"$cdi":1,"$WIS":181,"$cpi":1,"_INT":194,"$ap":70,"$cpo":1,"$cao":1.1,"$tcr":0.2882,"_END":118,"$scm":2.8232,"$cdo":1.2,"$smb":0,"$cai":1,"$LCK":181,"_WIS":88,"$cho":1,"_DEX":65,"$STR":35,"$tha":0.2142,"$chi":1,"$dsh":50,"$cmo":1.6258,"$INT":428,"$sp":983,"$shb":0,"_LCK":88,"$DEX":65,"$cmc":1,"$cmi":0.3742,"_STR":35,"$thi":0.0794,"$END":166,"$tdo":0.1744},"cmd":"stu","wDPS":77}
        """;
        var bCat = new PacketCollectorEngine();
        bCat.SetPlayerCombatContext(selfEntityId: 4242, className: "Mage", level: 77, maxHealth: 3000, selfUsername: "selfname");
        bCat.ProcessExtensionPacketJson(Me(bUpdAllyAp)); // another player's updateClass: ignored
        bCat.ProcessExtensionPacketJson(Me(bUpdMage));
        bCat.ProcessExtensionPacketJson(Me(bStuMage));   // C1 stats under C1: kept
        bCat.ProcessExtensionPacketJson(Me(bUpdVhl));    // class swap; the Mage's stu arrives after it (class-sync race)
        bCat.ProcessExtensionPacketJson(Me(bStuMage));   // C1 innate stats under an M1 class: rejected
        var bCatDb = bCat.TakeDeltaSnapshot();
        Assert(bCatDb.Classes["Mage"] is { ClassCategory: "C1", SamplesObserved: 1, StatSnapshotsRejectedClassSync: 0 } &&
               bCatDb.Classes["Mage"].StatsByLevel.ContainsKey(77) &&
               bCatDb.Classes["Void Highlord"] is { ClassCategory: "M1", StatSnapshotsRejectedClassSync: 1, SamplesObserved: 0 } &&
               bCatDb.Classes["Void Highlord"].StatsByLevel.Count == 0 && bCatDb.Classes["Void Highlord"].StatsByProfile.Count == 0 &&
               !bCatDb.Classes.ContainsKey("ArchPaladin") && bCat.SessionStatSnapshotsGated == 1,
            $"sClassCat kept per own class (ally's ignored); a stu whose innate stats fit another category is not filed under the new class; got VHL rejected {bCatDb.Classes["Void Highlord"].StatSnapshotsRejectedClassSync}, gated {bCat.SessionStatSnapshotsGated}");

        // ---- B. gear-change gate ----
        const string bUpdRogue = """{"sDesc":"Rogues are quick-moving, deadly fighters. They prey on any weakness in their opponent, while using poisons and evasive footwork to their advantage.","uid":"<SELF_ID>","iCP":195441,"cmd":"updateClass","sClassCat":"M2","aMRM":["Rogues gain mana when they:\r"],"sClassName":"Rogue"}""";
        const string bStuRogue = """{"wDPS":56,"cmd":"stu","sta":{"$tcr":0.296,"$cai":1,"$shb":0,"$END":54,"$INT":22,"$smb":0,"$cdi":1,"_STR":36,"_INT":9,"$WIS":31,"$cmi":0.9423,"_WIS":18,"$chi":1,"$dsh":50,"$cmo":1,"$cho":1,"$cmc":1,"$sp":44,"_END":40,"$tha":0.1181,"$thi":0.1606,"_DEX":60,"$cdo":1,"$DEX":73,"$tdo":0.3325,"$cpo":1,"$STR":49,"$LCK":85,"$cpi":1,"_LCK":18,"$ap":157,"$scm":2.615,"$cao":1},"tempSta":{"he":{"END":3,"INT":3,"DEX":3,"LCK":15,"STR":3,"WIS":3},"Weapon":{"END":4,"INT":4,"DEX":4,"LCK":21,"STR":4,"WIS":4},"ar":{"END":4,"INT":3,"DEX":3,"LCK":17,"STR":3,"WIS":3},"ba":{"END":3,"INT":3,"DEX":3,"LCK":14,"STR":3,"WIS":3}}}""";
        const string bEquipClass = """{"strES":"ar","sType":"Class","sFile":"BaseRogue2xx.swf","uid":"<SELF_ID>","ItemID":15652,"cmd":"equipItem","sMeta":"27","sLink":"Rogue2"}""";
        // ultrawarden: LCK/AP/SP only (not every core stat); 11-19 03:56:40, 3 s after a class equip: every core stat, no wDPS.
        const string bStuSomeCore = """{"cmd":"stu","sta":{"$thi":0.2224,"$tha":0.414,"$LCK":630,"$ap":1073,"$scm":5.5,"$sp":1073,"$tcr":0.3705,"$tdo":0.2519}}""";
        const string bStuAllCore = """{"sta":{"$INT":222,"$tha":0.143,"$tdo":0.2279,"$cmi":0.7181,"$DEX":238,"$LCK":412,"$ap":1170,"$scm":4.1159,"$sp":444,"$tcr":0.5786,"$STR":441,"$thi":0.3128,"$END":476,"$WIS":118},"cmd":"stu"}""";
        void RogueContext(PacketCollectorEngine e, int classEnhLevel) =>
            e.SetPlayerCombatContext(selfEntityId: 4242, className: "Rogue", level: 23, maxHealth: 900, classEnhPattern: 2, classEnhLevel: classEnhLevel, selfUsername: "selfname");
        var bGate = new PacketCollectorEngine();
        bGate.SchemaSampler.Enabled = true;
        RogueContext(bGate, 20);
        bGate.ProcessExtensionPacketJson(Me(bUpdRogue));
        bGate.ProcessExtensionPacketJson(Me(bStuRogue));     // login: the gate is open
        bGate.ProcessExtensionPacketJson(Me(bEquipClass));   // own equip of a stat slot: the gate closes
        bGate.ProcessExtensionPacketJson(Me(bUpdRogue));
        bGate.ProcessExtensionPacketJson(Me(bStuSomeCore));  // still partly the old gear's values: skipped and counted
        bGate.ProcessExtensionPacketJson(Me(bStuAllCore));   // the server's answer, before Skua's gear refresh: held
        var bHeldBefore = bGate.TakeDeltaSnapshot().Classes["Rogue"];
        RogueContext(bGate, 30);                             // Skua's refresh (new class enhancement): the held stu is filed now
        var bGateCls = bGate.TakeDeltaSnapshot().Classes["Rogue"];
        var bOld = bHeldBefore.StatsByProfile.Values.Single();
        var bNew = bGateCls.StatsByProfile.Single(p => p.Key.Contains("C2:30")).Value;
        Assert(bHeldBefore is { SamplesObserved: 1, StatSnapshotsGatedAfterGearChange: 1, ClassCategory: "M2" } &&
               bOld is { Strength: 49, WeaponDps: 56 } && bHeldBefore.StatsByProfile.Keys.Single().Contains("C2:20") &&
               bGateCls is { SamplesObserved: 1, StatSnapshotsGatedAfterGearChange: 0 } && bNew is { Strength: 441, AttackPower: 1170, WeaponDps: null } &&
               bGate.SessionStatSnapshotsGated == 1,
            $"Gate: kept at login, skipped after the equip until a stu with every core stat, held until Skua's gear refresh and filed with it (wDPS unknown); got {bGateCls.StatsByProfile.Count} profile(s), gated {bGate.SessionStatSnapshotsGated}");
        var bGatePath = Path.Combine(tempDir, "v7_gate_schemas.json");
        bGate.SchemaSampler.FlushToFiles(bGatePath);
        var bGateSchemas = JObject.Parse(File.ReadAllText(bGatePath));
        var bAfterEquip = bGateSchemas["Categories"]?[PacketCollectorEngine.StuAfterEquipCategory] as JArray;
        Assert(bAfterEquip is { Count: 1 } && bAfterEquip[0]["Payload"]?["sta"]?["$LCK"]?.Value<int>() == 630 &&
               SkuaSim.Collector.Protocol.ProtocolRegistry.FindCommand(SkuaSim.Collector.Protocol.PacketDirection.Inbound, "str:spcs") is { CountOnly: false } && SkuaSim.Collector.Diagnostics.PacketSchemaSampler.ProtocolCommands.Contains("getDrop") &&
               !File.ReadAllText(bGatePath).Contains("selfname"),
            "The first stu after an own equip is sampled (to verify what the server sends); spcs and getDrop are allowlisted");

        // ---- C. skill ranges: Skua's infiniteRange (20000) never replaces the sAct value ----
        var bOlder = new List<CapturedClassSkill> { new() { Slot = 1, Name = "Arcane Bolt", Range = 808 }, new() { Slot = 3, Name = "Old", Range = 505 } };
        var bNewer = new List<CapturedClassSkill>
        {
            new() { Slot = 1, Name = "Arcane Bolt", Range = 20000 }, new() { Slot = 2, Name = "Fresh", Range = 20000 },
            new() { Slot = 3, Name = "Renamed", Range = 20000 }, new() { Slot = 4, Name = "Melee", Range = 301 }
        };
        CapturedClassSkill.CarryPacketFields(bNewer, bOlder);
        Assert(bNewer.Select(s => s.Range).SequenceEqual(new[] { 808, 0, 0, 301 }),
            $"20000 takes the same slot+name's sAct range, else 0 = unknown; real ranges stay; got {string.Join(",", bNewer.Select(s => s.Range))}");

        // ---- D. own auras, crit context, fights, damage windows, DoT ticks by aura (one Void Highlord fight) ----
        // A room with MonMapIDs 9 and 10 (the Icewing Grunt of test 20: intHPMax 1430).
        const string bRoom = """{ "params": { "type": "json", "dataObj": {"cmd":"moveToArea","strMapName":"icestormarena","mondef":[{"sRace":"Elemental","strMonName":"Icewing Grunt","intLevel":20,"MonID":3987}],"monmap":[{"MonID":3987,"strFrame":"r7","MonMapID":9},{"MonID":3987,"strFrame":"r7","MonMapID":10}],"monBranch":[{"intHP":1430,"intHPMax":1430,"iLvl":20,"wDPS":10,"MonMapID":9,"MonID":3987},{"intHP":1430,"intHPMax":1430,"iLvl":20,"wDPS":10,"MonMapID":10,"MonID":3987}]} } }""";
        // Void Highlord packets, server ts 1795060600108 / 605902 / 608302 / 611112 / 613502 (the test clock follows them).
        const string bV1 = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","actRef":"a1","type":"crit","hp":4395}],"actID":1}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r6","strl":"sp_voidha1","tInf":"m:9"}],"p":{"<SELF>":{"intHP":3384,"dLeaf":100}},"m":{"9":{"intHP":6055}},"a":[{"tInf":"p:<SELF>","auras":[{"nam":"Shackled","ts":1795060600108,"passive":false,"t":"s","dur":15,"icon":"i,i,i,i,i,Voidha1","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"p:<SELF>","auras":[{"nam":"Soul Void","ts":1795060600108,"passive":false,"t":"s","dur":12,"icon":"i,i,i,i,i,Voidha1","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
        const string bV2 = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","actRef":"a3","type":"crit","hp":2988}],"actID":10}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast2","cInf":"p:<SELF>","strFrame":"r6","strl":"sp_voidha3","tInf":"m:9"}],"p":{"<SELF>":{"intHP":3504,"intMP":100,"dLeaf":100}},"m":{"9":{"intHP":6617}},"a":[{"tInf":"p:<SELF>","auras":[{"nam":"Soul Void","ts":1795060605902,"passive":false,"dur":12,"casterType":"p","icon":"i,i,i,i,i,Voidha3","casterId":"<SELF_ID>","t":"s"}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"p:<SELF>","aura":{"nam":"Shackled"},"cmd":"aura-"},{"tInf":"p:<SELF>","auras":[{"nam":"Unshackled","ts":1795060605909,"passive":false,"t":"s","dur":15,"icon":"i,i,i,i,i,Voidha3","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
        const string bV3 = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"actRef":"a2","tInf":"m:10","type":"crit","hp":4570}],"actID":14}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r6","strl":"sp_voidha2","tInf":"m:10"}],"p":{"<SELF>":{"intHP":4969,"intMP":100,"intState":2,"dLeaf":100}},"m":{"10":{"intHP":9430,"intState":2}},"a":[{"tInf":"m:10","auras":[{"nam":"Congealed","ts":1795060608302,"passive":false,"t":"s","dur":6,"icon":"i,i,i,i,i,Voidha2","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"p:<SELF>","auras":[{"nam":"Insolent Fools!","ts":1795060608302,"passive":false,"t":"s","dur":3,"icon":"i,i,i,i,i,Voidha2","casterId":"<SELF_ID>","isNew":true,"casterType":"p"}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
        const string bV4 = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"actRef":"aa","tInf":"m:9","type":"hit","hp":2136}],"actID":18}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r6","strl":"sp_voidhaa","tInf":"m:9"}],"p":{"<SELF>":{"intState":2}},"m":{"9":{"intHP":11864,"intState":2}},"a":[{"tInf":"m:9","auras":[{"nam":"Soul Breach","ts":1795060611112,"passive":false,"t":"s","dur":5,"icon":"i,i,i,i,i,Voidhaa","casterId":"<SELF_ID>","isNew":true,"casterType":"p","val":0.5}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
        // ts 1795060613502 on m:19, moved to m:9: a second own aura there.
        const string bV5 = """{"sarsa":[{"cInf":"p:<SELF>","actID":90,"iRes":1,"a":[{"hp":7463,"type":"crit","tInf":"m:9","actRef":"a2"}]}],"anims":[{"cInf":"p:<SELF>","strl":"sp_voidha2","tInf":"m:9","strFrame":"r10","fx":"w","animStr":"Cast1"}],"cmd":"ct","p":{"<SELF>":{"intHP":4725,"intMP":100}},"m":{"9":{"intHP":25056}},"a":[{"cInf":"p:<SELF>","auras":[{"nam":"Congealed","casterType":"p","dur":6,"casterId":"<SELF_ID>","icon":"i,i,i,i,i,Voidha2","ts":1795060613502,"t":"s","passive":false}],"tInf":"m:9","cmd":"aura+"},{"cInf":"p:<SELF>","auras":[{"nam":"Insolent Fools!","casterType":"p","dur":3,"casterId":"<SELF_ID>","icon":"i,i,i,i,i,Voidha2","ts":1795060613502,"t":"s","passive":false}],"tInf":"p:<SELF>","cmd":"aura+"}]}""";
        // genesisgarden: the aura entry's cInf is the player but casterId another player's (8 of ~200 aura entries look so):
        // casterId decides, so "Madness" is not an own aura on m:9.
        const string bAllyMadness = """{"sarsa":[{"iRes":1,"cInf":"p:<SELF>","a":[{"tInf":"m:9","type":"crit","hp":854,"actRef":"aa"},{"tInf":"m:8","type":"hit","hp":218,"actRef":"aa"}],"actID":0}],"cmd":"ct","anims":[{"fx":"w","animStr":"Cast1","cInf":"p:<SELF>","strFrame":"r5","strl":"sp_kaaa","tInf":"m:9,m:8"}],"p":{"<SELF>":{"intState":2}},"m":{"8":{"intHP":7082,"intState":2},"9":{"intHP":5346,"intState":2}},"a":[{"tInf":"m:9","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i,i,i,i,i,Kathaa","casterId":"<ALLY_1_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"},{"tInf":"m:8","auras":[{"nam":"Madness","ts":1795057726908,"passive":false,"t":"s","dur":10,"icon":"i,i,i,i,i,Kathaa","casterId":"<ALLY_1_ID>","isNew":true,"casterType":"p","val":0.2}],"cInf":"p:<SELF>","cmd":"aura+"}]}""";
        // 12-10 own DoT tick (typ "d", no aura name) on m:8, moved to the monster under test.
        static string Dot(int monMapId) => """{"p":{"<ALLY_1>":{"intHP":1437},"<ALLY_2>":{"intMP":89},"<SELF>":{"intMP":89}},"cmd":"ct","sara":[{"iRes":1,"actionResult":{"tInf":"m:MON","typ":"d","cInf":"p:<SELF>","hp":178}}],"anims":[{"tInf":"p:<ALLY_3>","strFrame":"r4","animStr":"Attack1,Attack2","cInf":"m:5","fx":"m"}]}""".Replace("MON", monMapId.ToString());
        const string bQuiet = """{"p":{"<ALLY_1>":{"intHP":817,"intMP":84,"intSP":100},"<SELF>":{"intHP":672,"intMP":87,"intSP":100}},"cmd":"ct"}""";
        const string bClearAuras = """{"cmd":"clearAuras"}""";

        GameDatabase RunVoidFight()
        {
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            var now = t0;
            var e = new PacketCollectorEngine();
            e.SetPlayerCombatContext(selfEntityId: 4242, className: "Void Highlord", level: 80, maxHealth: 5000, selfUsername: "selfname");
            e.CombatClockUtc = () => now;
            void At(double seconds, string packet) { now = t0.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond)); e.ProcessExtensionPacketJson(packet); }
            At(0, bRoom);
            At(0, Me(bStuMage));          // $tcr 0.2882: crit chance cell 25 %
            At(0, Me(bV1));               // a1 crit on m:9 with no own aura; then Shackled (15 s) + Soul Void (12 s) on self
            At(5.794, Me(bV2));           // a3 crit under Shackled + Soul Void; Soul Void again, Shackled off, Unshackled on
            At(8.194, Me(bV3));           // a2 crit on m:10; Congealed (own, 6 s) on m:10, Insolent Fools! (3 s) on self
            At(11.004, Me(bV4));          // aa hit; the 10-s window [0, 10) closes (3 results); Soul Breach (own, 5 s) on m:9
            At(12, Me(Dot(9)));           // m:9 holds one own aura: Soul Breach
            At(12.5, Me(bAllyMadness));   // Insolent Fools! ran out (purged after 1 s grace); Madness is an ally's
            At(13, Me(Dot(9)));           // still only Soul Breach
            At(13.394, Me(bV5));          // a2 crit on m:9; Congealed (own) on m:9 too; Insolent Fools! again
            At(14, Me(Dot(9)));           // two own auras on m:9: ambiguous
            At(15, Me(bClearAuras));      // own auras end
            At(16, Me(Dot(10)));          // Congealed on m:10 ended at 14.194: no own aura
            now = t0.AddSeconds(17);
            e.RecordMonsterKilled(9);     // the fight on m:9 closes with the next ct
            At(17, Me(bQuiet));
            At(18, bRoom);                // map change: the fights on m:10 and m:8 are abandoned
            return e.TakeDeltaSnapshot();
        }
        var bVoid = RunVoidFight().Classes["Void Highlord"];
        var bCombat = bVoid.SkillCombat;
        string CritCells(CapturedSkillUseStats s) =>
            string.Join(";", s.CritByChance?.Select(p => $"{p.Key}={p.Value.Crits}/{p.Value.Results}") ?? Enumerable.Empty<string>()) + "|" +
            string.Join(";", s.CritByOwnAuras?.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value.Crits}/{p.Value.Results}") ?? Enumerable.Empty<string>());
        Assert(CritCells(bCombat.ByActRef["a1"]) == "25=1/1|-=1/1" &&
               CritCells(bCombat.ByActRef["a3"]) == "25=1/1|Shackled@self + Soul Void@self=1/1" &&
               CritCells(bCombat.ByActRef["a2"]) == "25=2/2|Soul Void@self + Unshackled@self=2/2" &&
               CritCells(bCombat.ByActRef["aa"]) == "25=1/3|Insolent Fools!@self + Soul Void@self + Unshackled@self=0/1;Soul Void@self + Unshackled@self=1/2" &&
               bCombat.ByActRef.Values.All(s => s.CritChanceUnknown == 0),
            $"Crit per crit-chance cell and per own-aura signature (auras before the packet's own aura changes); got a1 {CritCells(bCombat.ByActRef["a1"])}, aa {CritCells(bCombat.ByActRef["aa"])}");
        string Dots(CapturedSkillCombat c) => string.Join(";", c.DotTicksByAura!.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value.Ticks}/{p.Value.Sum}"));
        Assert(Dots(bCombat) == $"Soul Breach=2/356;{DotAttribution.Ambiguous}=1/178;{DotAttribution.NoAura}=1/178" && bCombat.DotTicks.Ticks == 4,
            $"DoT ticks: the single own aura on the monster, ambiguous with two, none without; an ally's aura is not counted; got {Dots(bCombat)}");
        var bFights = bCombat.Fights!;
        Assert(bFights is { Fights: 1, DurationMsSum: 17000, OwnDamageSum: 18370, HpMaxKnown: 1, HpMaxSum: 1430, OwnDamageOnKnownHpMax: 18370, Abandoned: 2 } &&
               bFights.DurationHistogram.Keys.SequenceEqual(new[] { 17000 }) &&
               bFights is { Windows: 1, WindowDamageSum: 11953, WindowResults: 3 } &&
               bVoid.SkillCombatByProfile.Values.Sum(p => p.Fights?.Fights ?? 0) == 1,
            $"Fight on m:9: 0 -> death at 17 s, own damage 18370 (hits, crits, DoT ticks); m:10 and m:8 abandoned at the map change; one full 10-s window; got {Newtonsoft.Json.JsonConvert.SerializeObject(bFights)}");
        string Auras(CapturedClassProfile c) => string.Join(";", c.OwnAuras!.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => $"{p.Key}={p.Value.Applied}/{p.Value.Ended}/{p.Value.ActiveMsSum}/{p.Value.MaxDurationSent}"));
        Assert(Auras(bVoid) == "Insolent Fools!@self=2/2/4606/3;Shackled@self=1/1/5794/15;Soul Void@self=1/1/15000/12;Unshackled@self=1/1/9206/15",
            $"Own aura timeline (applied/ended/active ms/max dur): re-application keeps one span, aura- and clearAuras end it, an expired one ends at its end; got {Auras(bVoid)}");

        // ---- E. auto attack / skill intervals split by target change and $tha updates ----
        var bIvT0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var bIvNow = bIvT0;
        var bIv = new PacketCollectorEngine();
        bIv.SetPlayerCombatContext(selfEntityId: 4242, className: "Void Highlord", level: 80, maxHealth: 5000, selfUsername: "selfname");
        bIv.CombatClockUtc = () => bIvNow;
        void IvAt(double seconds, string packet) { bIvNow = bIvT0.AddSeconds(seconds); bIv.ProcessExtensionPacketJson(packet); }
        var bV1On10 = bV1.Replace("m:9", "m:10").Replace("\"9\":", "\"10\":");
        IvAt(0, bRoom);
        IvAt(0, Me(bStuMage));
        IvAt(1, Me(bV1));             // first use
        IvAt(15, Me(bV1));            // same target, no $tha: same 14000
        IvAt(16, Me(bStuSomeCore));   // carries $tha
        IvAt(17, Me(bV1));            // haste 2000
        IvAt(17.5, Me(bV1On10));      // target 500
        IvAt(18.5, Me(bV1On10));      // same 1000
        IvAt(19, Me(bStuSomeCore));
        IvAt(19.5, Me(bV1));          // target+haste 1000
        var bIvA1 = bIv.TakeDeltaSnapshot().Classes["Void Highlord"].SkillCombat.ByActRef["a1"];
        string Splits(CapturedSkillUseStats s) => string.Join(";", s.IntervalHistograms!.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => p.Key + "=" + string.Join(",", p.Value.Select(b => $"{b.Key}x{b.Value}"))));
        Assert(Splits(bIvA1) == "haste=2000x1;same=1000x1,14000x1;target=500x1;target+haste=1000x1" && bIvA1.IntervalHistogramOverflow == 0 &&
               CapturedSkillUseStats.IntervalBin(2999) == 2990 && CapturedSkillUseStats.IntervalBin(14_999) == 14_950 && CapturedSkillUseStats.IntervalBin(15_400) == 15_000,
            $"Intervals split by target change and $tha updates; got {Splits(bIvA1)}");

        // ---- F. respawn: every sample in the unfloored histogram, the legacy counters keep the 500 ms floor ----
        var bResp = new PacketCollectorEngine();
        bResp.ProcessExtensionPacketJson(bRoom);
        CreditKill(bResp, 9);
        bResp.ProcessExtensionPacketJson("""{ "params": { "type": "str", "dataObj": [ "respawnMon", "-1", "9" ] } }""");
        var bRespawn = bResp.TakeDeltaSnapshot().Monsters["id:3987"].Respawn;
        Assert(bRespawn is { HistogramSamples: 1, Samples: 0, HistogramOverflow: 0 } && bRespawn.Histogram!.Single().Key < 500 &&
               CapturedRespawnStats.HistogramBin(499) == 400 && CapturedRespawnStats.HistogramBin(12_345) == 12_000 && CapturedRespawnStats.HistogramBin(75_000) == 70_000,
            $"A respawn under 500 ms is kept in the histogram only; got {Newtonsoft.Json.JsonConvert.SerializeObject(bRespawn)}");

        // ---- G. group drops: kills/drops by number of clients and the per-kill receipt "clients:receivers:eligible" ----
        var bJournal = new InMemoryKillJournal();
        var bArmy = Enumerable.Range(0, 3).Select(_ => Client(bJournal, CryptRoom("chaoscrypt-77001"))).ToArray();
        var bQuestOn = Client(bJournal, GroveRoom);
        var bQuestOff = Client(bJournal, GroveRoom);
        bQuestOn.SyncActiveQuests(new[] { 802 });
        bQuestOff.SyncActiveQuests(Array.Empty<int>());
        foreach (var e in bArmy) CreditKill(e, 1);
        bArmy[0].ProcessExtensionPacketJson(ArmetDrop);   // two of three clients get the Armet (the third: full stack, bank... unknown)
        bArmy[1].ProcessExtensionPacketJson(ArmetDrop);
        CreditKill(bQuestOn, 1);
        CreditKill(bQuestOff, 1);
        bQuestOff.ProcessExtensionPacketJson(SlainAdd);   // the quest item reached the client without its quest active
        Thread.Sleep(PendingKillWaitMs);
        var bGroup = bArmy.Concat(new[] { bQuestOn, bQuestOff }).ToList();
        foreach (var e in bGroup) e.CommitDueSharedKills(DateTime.UtcNow.AddSeconds(10));
        var bGroupDeltas = bGroup.Select(e => e.TakeDeltaSnapshot()).ToList();
        string SumKeys(Func<GameDatabase, Dictionary<string, long>?> f) => string.Join(";", bGroupDeltas.Select(f).Where(m => m != null)
            .SelectMany(m => m!).GroupBy(p => p.Key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}={g.Sum(p => p.Value)}"));
        CapturedDropStat? DropOf(GameDatabase d, string mon, int item) => d.Monsters.TryGetValue(mon, out var m) && m.Drops.TryGetValue(item, out var s) ? s : null;
        Assert(SumKeys(d => d.Monsters.GetValueOrDefault("id:170")?.CreditedKillsByClients) == "3=1" &&
               SumKeys(d => DropOf(d, "id:170", 898)?.CreditedDropsByClients) == "3=1" &&
               SumKeys(d => DropOf(d, "id:170", 898)?.GroupReceipt) == "3:2:3=1" &&
               SumKeys(d => d.Monsters.GetValueOrDefault("id:250")?.CreditedKillsByClients) == "2=1" &&
               SumKeys(d => DropOf(d, "id:250", 5574)?.GroupReceipt) == "2:1:1=1" &&
               bGroupDeltas.Sum(d => DropOf(d, "id:250", 5574)?.CreditedDropsQuestInactive ?? 0) == 1 &&
               bGroupDeltas.Sum(d => DropOf(d, "id:170", 898)?.CreditedDropsQuestInactive ?? 0) == 0 &&
               bGroupDeltas.Sum(d => DropOf(d, "id:170", 898)?.CreditedDropEvents ?? 0) == 1,
            $"One shared kill seen by 3 clients, Armet to 2 of 3 eligible: 3:2:3; Slain Gorillaphant to the client without quest 802: 2:1:1 and one quest-inactive drop; " +
            $"got {SumKeys(d => DropOf(d, "id:170", 898)?.GroupReceipt)} / {SumKeys(d => DropOf(d, "id:250", 5574)?.GroupReceipt)}");

        // ---- H. merge, JSON round trip and privacy ----
        var bStorePath = Path.Combine(tempDir, "v7_gamedata.json");
        var bStore = new GameDatabaseStore(bStorePath) { MutexName = TestMutex.Name };
        bStore.FlushDelta(RunVoidFight());
        bStore.FlushDelta(bCatDb);
        foreach (var d in bGroupDeltas) bStore.FlushDelta(d);
        var bMerged = bStore.FlushDelta(RunVoidFight());
        var bReread = GameDatabaseStore.ReadSharedFile(bStorePath);
        foreach (var db in new[] { bMerged, bReread })
        {
            var bVhl = db.Classes["Void Highlord"];
            Assert(bVhl.SkillCombat.Fights is { Fights: 2, Abandoned: 4, Windows: 2, WindowDamageSum: 23906 } &&
                   bVhl.OwnAuras!["Insolent Fools!@self"] is { Applied: 4, ActiveMsSum: 9212 } &&
                   bVhl.SkillCombat.ByActRef["aa"].CritByChance![25] is { Results: 6, Crits: 2 } &&
                   bVhl.SkillCombat.DotTicksByAura!["Soul Breach"].Ticks == 4 && bVhl.ClassCategory == "M1" &&
                   db.Classes["Mage"].ClassCategory == "C1" &&
                   db.Monsters["id:170"].Drops[898].GroupReceipt!["3:2:3"] == 1 && db.SchemaVersion == GameDatabase.CurrentSchemaVersion,
                $"Two runs add up; category, receipts and new counters survive the file; got fights {bVhl.SkillCombat.Fights?.Fights}");
        }
        var bText = File.ReadAllText(bStorePath);
        Assert(!bText.Contains("selfname") && !System.Text.RegularExpressions.Regex.IsMatch(bText, @"(?<![0-9.])(4242|777)(?![0-9])") &&
               bGroup.All(e => !bText.Contains(e.ClientToken)) && !bText.Contains("casterId"),
            "No player name, entity ID, caster ID or client token is written");

        // ---- I. v6 -> v7 migration ----
        CapturedLevelStatSnapshot Row(int level, Dictionary<string, int>? innate) => new() { Level = level, Samples = 1, BaseStats = innate == null ? null : new(innate) };
        var bOld6 = new GameDatabase { SchemaVersion = 6 };
        var chunin = new CapturedClassProfile { Name = "Imperial Chunin" };
        chunin.Skills = new() { new() { Slot = 1, Name = "s1", Range = 20000 }, new() { Slot = 2, Name = "s2", Range = 808 } };
        for (var i = 0; i < 5; i++) chunin.StatsByProfile[$"78|R10|p{i}"] = Row(78, bChuninInnate);
        chunin.StatsByProfile["77|R10|race"] = Row(77, bMageInnate);  // a Mage stu filed under the Chunin (class-sync race)
        chunin.StatsByLevel[50] = Row(50, null);                       // no innate stats: proves nothing, kept
        var fewRows = new CapturedClassProfile { Name = "Few Rows" };
        for (var i = 0; i < 3; i++) fewRows.StatsByProfile[$"78|R10|p{i}"] = Row(78, bChuninInnate);
        fewRows.StatsByProfile["77|R10|other"] = Row(77, bMageInnate); // 4 single-category rows: below the minimum, kept
        bOld6.Classes[chunin.Name] = chunin;
        bOld6.Classes[fewRows.Name] = fewRows;
        var bLine = GameDatabaseMigrations.MigrateToV7(bOld6);
        Assert(bOld6.SchemaVersion == 7 && chunin.Skills.Select(s => s.Range).SequenceEqual(new[] { 0, 808 }) &&
               chunin.StatsByProfile.Count == 5 && !chunin.StatsByProfile.ContainsKey("77|R10|race") && chunin.StatsByLevel.ContainsKey(50) &&
               fewRows.StatsByProfile.Count == 4 && bLine.Contains("cleared 1 skill range") && bLine.Contains("removed 1 stat snapshot") &&
               GameDatabaseMigrations.MigrateToV7(bOld6) == "already v7",
            $"v6->v7: Skua's 20000 ranges become 0; a row of another category than a clear majority goes; got '{bLine}'");
        Console.WriteLine("   OK: sClassCat + class-sync guard, stat gate, sAct ranges, own auras, crit/interval context, fights + 10-s windows, DoT by aura, unfloored respawn, group receipts, merge, privacy, v6->v7");
    }

    Console.WriteLine("22. Testing own HP by cause, the quiet HP/MP timeline (casts, hits, allies, restRequest, players) and the class test rooms...");
    {
        // Real anonymized ct packets (packet_schemas.json, 2026-11-19 .. 12-11); "<SELF>" becomes this test's player (entity 4242,
        // "selfname"), an ally's entity 777. The quiet packet is the real "cmd,p" shape of ct_player_hp_update (sandsea
        // {intHP 1665, intSP 100, intMP 84}); only its numbers change here, to write a series with a known answer.
        static string Self(string dataObj) =>
            "{\"params\":{\"type\":\"json\",\"dataObj\":" + dataObj.Replace("p:<SELF>", "p:4242").Replace("p:<ALLY_2>", "p:777")
                .Replace("\"<SELF>\"", "\"selfname\"").Replace("\"<SELF_ID>\"", "4242") + "}}";
        static string Quiet(int hp, int mp, int? state = null) =>
            "{\"p\":{\"<SELF>\":{\"intHP\":" + hp + ",\"intSP\":100,\"intMP\":" + mp + (state is { } s ? ",\"intState\":" + s : "") + "}},\"cmd\":\"ct\"}";
        // eridanipast, consecutive: three hits (317); three hits (103) with an own HoT tick (125); an own HoT tick (86).
        const string threeHits = """{"p":{"<SELF>":{"intHP":3348}},"sara":[{"iRes":1,"actionResult":{"hp":117,"cInf":"m:4","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":110,"cInf":"m:6","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":90,"cInf":"m:5","type":"hit","tInf":"p:<SELF>"}}],"cmd":"ct"}""";
        const string hitsAndHot = """{"p":{"<SELF>":{"intHP":3370}},"sara":[{"iRes":1,"actionResult":{"hp":37,"cInf":"m:4","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":35,"cInf":"m:6","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"hp":31,"cInf":"m:5","type":"hit","tInf":"p:<SELF>"}},{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":-125,"typ":"d","tInf":"p:<SELF>"}}],"cmd":"ct"}""";
        const string hotTick = """{"p":{"<SELF>":{"intHP":3456}},"sara":[{"iRes":1,"actionResult":{"cInf":"p:<SELF>","hp":-86,"typ":"d","tInf":"p:<SELF>"}}],"cmd":"ct"}""";
        // eridanipast: own auto attack on three monsters (no own HP or MP, intState 2).
        const string aaThree = """{"sarsa":[{"cInf":"p:<SELF>","actID":0,"iRes":1,"a":[{"hp":212,"type":"hit","tInf":"m:4","actRef":"aa"},{"hp":828,"type":"crit","tInf":"m:6","actRef":"aa"},{"hp":296,"type":"hit","tInf":"m:5","actRef":"aa"}]}],"cmd":"ct","p":{"<SELF>":{"intState":2}},"m":{"4":{"intHP":5788,"intState":2},"5":{"intHP":6704,"intState":2},"6":{"intHP":5172,"intState":2}}}""";
        // somnia: own a1 on three monsters, one dodged.
        const string a1Three = """{"sarsa":[{"iRes":1,"actID":85,"cInf":"p:<SELF>","a":[{"tInf":"m:9","hp":744,"type":"hit","actRef":"a1"},{"tInf":"m:7","hp":554,"type":"hit","actRef":"a1"},{"tInf":"m:8","hp":0,"type":"dodge","actRef":"a1"}]}],"cmd":"ct","p":{"<SELF>":{"intHP":1421,"intMP":99}},"m":{"8":{},"9":{"intHP":1882},"7":{"intHP":1903}}}""";
        // escherion: an a2 party heal, here cast by the ally (the caster entity is swapped; everything else as sampled).
        const string allyHeal = """{"p":{"<SELF>":{"intHP":3823,"intMP":55}},"sarsa":[{"cInf":"p:<ALLY_2>","actID":154,"iRes":1,"a":[{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<SELF>"},{"hp":-2806,"type":"crit","actRef":"a2","tInf":"p:<ALLY_2>"}]}],"cmd":"ct"}""";
        const string rest = "%xt%zm%restRequest%1%%"; // the packet Skua's RestPackets sends (Skua.Core ScriptInterface)

        var clock = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var segments = 100;
        PacketCollectorEngine NewEngine(string className = "Regen Sample")
        {
            var e = new PacketCollectorEngine();
            e.SetPlayerCombatContext(selfEntityId: 4242, className: className, level: 50, maxHealth: 4500, selfUsername: "selfname");
            e.SetSelfMaxMana(100);
            e.CombatClockUtc = () => clock;
            e.TimelineSegmentId = () => ++segments;
            return e;
        }
        int Col(string name) => Array.IndexOf(CapturedVitals.TimelineColumns, name);

        // A. HP by cause: every change that the packet's own actions explain leaves nothing unexplained.
        var eng = NewEngine();
        void At(double seconds, string packet) { clock = clock.AddSeconds(seconds); eng.ProcessExtensionPacketJson(Self(packet)); }
        At(0, Quiet(3665, 50, 2));
        At(1, threeHits);               // taken, 3665 -> 3348 = -317
        At(1, hitsAndHot);              // mixed, +22 = 125 - 103
        At(1, hotTick);                 // hot, +86
        At(1, Quiet(3500, 53));         // quiet:combat, +44: nothing explains it
        At(1, a1Three);                 // cast (no HP result on self), 3500 -> 1421
        At(1, allyHeal);                // ally, +2402 of a 2806 heal
        At(1, Quiet(4500, 60, 1));      // at the max: in no bucket
        var v = eng.TakeDeltaSnapshot().Classes["Regen Sample"].Vitals!;
        CapturedHpBucket Hp(string cause) => v.HpByCause.GetValueOrDefault(cause) ?? new CapturedHpBucket();
        Assert(v is { HpObservations: 8, HpUnpaired: 1, HpEndedAtMax: 1, MaxHpSeen: 4500, RestRequests: 0 } && v.HpByCause.Count == 7 &&
               v.HpByCause.Values.Sum(b => b.Samples) == 6 && Hp(HpCauses.QuietIdle) is { CensoredSamples: 1, CensoredDeltaSum: > 0 },
            $"8 values: 1 first, 1 at the maximum (censored in its cause, v10), 6 in one bucket each; got {v.HpObservations}/{v.HpUnpaired}/{v.HpEndedAtMax} [{string.Join(", ", v.HpByCause.Keys)}]");
        Assert(Hp(HpCauses.Taken) is { DeltaSum: -317, Unexplained: 0, Losses: 1, Histogram: null } && Hp(HpCauses.Mixed) is { DeltaSum: 22, Unexplained: 0 } &&
               Hp(HpCauses.Hot) is { DeltaSum: 86, Unexplained: 0, GainSum: 86 } && Hp(HpCauses.Ally) is { DeltaSum: 2402, UnexplainedLosses: 1 } &&
               Hp(HpCauses.Cast) is { DeltaSum: -2079, Unexplained: -2079 },
            "Hits taken, a hit with a HoT tick, a HoT tick and an ally's heal are separate and add up with the packet's own numbers");
        var quietHp = Hp(HpCauses.QuietCombat);
        Assert(quietHp is { Samples: 1, DeltaSum: 44, Unexplained: 44, UnexplainedGains: 1, ElapsedMs: 1000 } && quietHp.Histogram![44] == 1 &&
               quietHp.PermilleHistogram.Keys.SequenceEqual(new[] { 5 }),
            "A gain with no cause stands alone in quiet:combat with its exact size and its share of the max HP (44 / 4500 = 9 per mille, cell 5)");
        // A hit seen in a packet without the own HP is still explained when the next value arrives.
        At(1, Quiet(4000, 60, 2));
        At(1, threeHits.Replace("\"intHP\":3348", "\"intSP\":100"));
        At(1, Quiet(3690, 60));
        v = eng.TakeDeltaSnapshot().Classes["Regen Sample"].Vitals!;
        Assert(Hp(HpCauses.QuietCombat) is { Samples: 2, DeltaSum: -500 - 310, Unexplained: -500 + 7 },
            $"The 317 damage of a packet with no own HP explains the next change (-310, so +7 is left); got {Hp(HpCauses.QuietCombat).Unexplained}");

        // B. The quiet timeline gives the period of a step: +3 MP every 10 s in combat, with casts, hits and an ally in between.
        eng = NewEngine();
        eng.ProcessExtensionPacketJson("""{"params":{"type":"json","dataObj":{"cmd":"moveToArea","strMapName":"somnia","areaName":"somnia-123456"}}}""");
        eng.RecordPlayerCount("otherroom", 9);   // another map's count is never used
        At(0, Quiet(4000, 40, 2));
        eng.RecordPlayerCount("somnia", 1);
        At(10, Quiet(4000, 43));
        At(4, aaThree);
        At(6, Quiet(4000, 46));
        At(3, threeHits);
        At(7, Quiet(3348, 49));
        At(10, Quiet(3348, 52));
        v = eng.TakeDeltaSnapshot().Classes["Regen Sample"].Vitals!;
        Assert(v.SoloTimeline.Count == 4 && v.GroupTimeline.Count == 1 && v.SoloTimeline.Concat(v.GroupTimeline).All(r => r.Length == CapturedVitals.TimelineColumns.Length),
            $"One row per quiet packet; the one before the room was counted is not solo; got {v.SoloTimeline.Count}/{v.GroupTimeline.Count}");
        int[] C(string name) => v.SoloTimeline.Select(r => r[Col(name)]).ToArray();
        Assert(v.GroupTimeline[0][Col("players")] == -1 && v.GroupTimeline[0][Col("sinceMp")] == -1 && v.GroupTimeline[0][Col("dMp")] == 0 &&
               v.GroupTimeline[0][Col("sinceCast")] == -1 && C("players").All(p => p == 1) && C("seg").Distinct().Count() == 1,
            "Unknown values are -1 and the rows of one stretch share its number");
        Assert(C("t").SequenceEqual(new[] { 10_000, 20_000, 30_000, 40_000 }) && C("dMp").All(d => d == 3) && C("mp").SequenceEqual(new[] { 43, 46, 49, 52 }) &&
               C("sinceCast").SequenceEqual(new[] { -1, 6_000, 16_000, 26_000 }) && C("sinceHit").SequenceEqual(new[] { -1, -1, 7_000, 17_000 }) &&
               C("sinceAlly").All(a => a == -1) && C("sinceRest").All(r => r == -1) && C("state").All(s => s == 2) && C("hpMax").All(h => h == 4500),
            $"t, deltas and the time since the last cast / hit; got cast [{string.Join(",", C("sinceCast"))}], hit [{string.Join(",", C("sinceHit"))}]");
        Assert(v.StepGaps.Count == 1 && v.StepGaps["mp+3|combat|solo|norest"] is { Count: 1 } gaps && gaps[10_000] == 3,
            $"Three gaps of 10 s between the +3 steps; got {string.Join("; ", v.StepGaps.Select(g => g.Key + " " + string.Join(",", g.Value)))}");

        // C. restRequest: only an own one inside the window flags a step; the mana and HP steps after it stay apart.
        eng = NewEngine();
        eng.ProcessExtensionPacketJson("""{"params":{"type":"json","dataObj":{"cmd":"moveToArea","strMapName":"somnia","areaName":"somnia-123456"}}}""");
        eng.RecordPlayerCount("somnia", 2);
        At(0, Quiet(2000, 40, 1));
        At(10, Quiet(2000, 43));
        clock = clock.AddSeconds(5);
        eng.ProcessClientPacket(rest);
        At(0.4, Quiet(2300, 58));
        clock = clock.AddSeconds(0.6);
        eng.ProcessClientPacket("%xt%zm%moveToCell%1%Enter%Spawn%");
        At(4, Quiet(2300, 61));
        v = eng.TakeDeltaSnapshot().Classes["Regen Sample"].Vitals!;
        Assert(v.RestRequests == 1 && v.SoloTimeline.Count == 0 && v.GroupTimeline.Select(r => r[Col("sinceRest")]).SequenceEqual(new[] { -1, -1, 400, 5_000 }) &&
               v.GroupTimeline.All(r => r[Col("players")] == 2),
            $"ms since the own restRequest; got [{string.Join(",", v.GroupTimeline.Select(r => r[Col("sinceRest")]))}]");
        Assert(v.QuietManaByRest["idle|rest"] is { Samples: 1, DeltaSum: 15 } && v.QuietManaByRest["idle|norest"] is { Samples: 2, DeltaSum: 6 } &&
               Hp(HpCauses.QuietIdle + HpCauses.RestSuffix) is { Samples: 1, DeltaSum: 300 } && Hp(HpCauses.QuietIdle) is { Samples: 2, Unchanged: 2 },
            "The +15 MP / +300 HP step right after a restRequest is apart from the idle steps without one");

        // D. Death, a map change and a class change end the stretch; the collector never turns a respawn into a gain.
        eng = NewEngine();
        At(0, Quiet(2000, 40, 2));
        At(1, """{"p":{"<SELF>":{"intHP":0,"intMP":0,"intState":0}},"cmd":"ct"}""");
        At(5, Quiet(4400, 90, 1));
        eng.ProcessExtensionPacketJson("""{"params":{"type":"json","dataObj":{"cmd":"moveToArea","strMapName":"somnia","areaName":"somnia-123456"}}}""");
        At(1, Quiet(4450, 95));
        eng.SetPlayerCombatContext(selfEntityId: 4242, className: "Other Sample", level: 50, maxHealth: 3000, selfUsername: "selfname");
        At(1, Quiet(2900, 99));
        var breaks = eng.TakeDeltaSnapshot();
        v = breaks.Classes["Regen Sample"].Vitals!;
        Assert(v is { HpObservations: 3, HpUnpaired: 3 } && v.HpByCause.Count == 0 && v.StepGaps.Count == 0 &&
               v.GroupTimeline.Select(r => r[Col("seg")]).Distinct().Count() == 3 && v.GroupTimeline.All(r => r[Col("dHp")] == 0 && r[Col("t")] == 0) &&
               breaks.Classes["Other Sample"].Vitals is { HpUnpaired: 1, MaxHpSeen: 3000 },
            "No interval across a death, a map or a class");

        // E. Targets per use, damage per target, and the rooms of /classhall. Room, monster and HP values are those the
        // collector stored from the real moveToArea (gamedata.json Maps/classhall: r4e, Mob Dummy 5139, level 30, 4,000 HP); the
        // two real AoE packets above hit its MonMapIDs 7-9 and 10-12 instead of their own.
        string hall = "{\"params\":{\"type\":\"json\",\"dataObj\":{\"cmd\":\"moveToArea\",\"strMapName\":\"classhall\",\"areaName\":\"classhall-123456\"," +
            "\"mondef\":[{\"sRace\":\"Chaos\",\"strMonName\":\"Mob Dummy\",\"intLevel\":30,\"MonID\":5139}]," +
            "\"monmap\":[" + string.Join(",", Enumerable.Range(7, 6).Select(i => "{\"MonID\":5139,\"strFrame\":\"r4e\",\"MonMapID\":" + i + "}")) + "]," +
            "\"monBranch\":[" + string.Join(",", Enumerable.Range(7, 6).Select(i => "{\"intHP\":4000,\"intHPMax\":4000,\"iLvl\":30,\"wDPS\":4,\"MonMapID\":" + i + ",\"MonID\":5139}")) + "]}}}";
        var aaHall = aaThree.Replace("m:4", "m:10").Replace("m:5", "m:11").Replace("m:6", "m:12").Replace("\"4\":", "\"10\":").Replace("\"5\":", "\"11\":").Replace("\"6\":", "\"12\":");
        CapturedClassProfile RunHall()
        {
            eng = NewEngine("Room Sample");
            eng.ProcessExtensionPacketJson(hall);
            At(1, a1Three);
            At(4, aaHall);
            At(7, aaHall);       // closes the first 10-s window
            At(1, a1Three.Replace("\"9\":{\"intHP\":1882}", "\"9\":{\"intHP\":0,\"intState\":0}")); // m:9 dies: one fight
            return eng.TakeDeltaSnapshot().Classes["Room Sample"];
        }
        var cls = RunHall();
        Assert(cls.SkillCombat.ByActRef["a1"].ByTargetCount is { Count: 1 } a1n && a1n[3] is { Uses: 2, Hits: 4, HitDamageSum: 2596, Crits: 0, Avoided: 2, FirstHits: 2, FirstHitDamageSum: 1488 } &&
               cls.SkillCombat.ByActRef["aa"].ByTargetCount![3] is { Uses: 2, Hits: 4, HitDamageSum: 1016, Crits: 2, CritDamageSum: 1656, FirstHitDamageSum: 424 } &&
               cls.SkillCombatByProfile.Values.SelectMany(p => p.ByActRef.Values).All(s => s.ByTargetCount == null),
            "Uses per number of monsters reached, with hits, crits and avoided results and the first target apart (class aggregate only)");
        var room = cls.BenchRooms!["classhall|r4e|5139|w0"];
        Assert(cls.BenchRooms.Count == 1 && room is { MonsterName: "Mob Dummy", MonsterLevel: 30, MonsterMaxHP: 4000, Hits: 8, HitDamageSum: 3612, Crits: 2, CritDamageSum: 1656, Dodges: 2, Misses: 0 } &&
               room.Fights is { Windows: 1, WindowDamageSum: 1298 + 1336, Fights: 1, OwnDamageSum: 1488, DurationMsSum: 12_000 },
            $"The room has its own results, 10-s window and fight; got {Newtonsoft.Json.JsonConvert.SerializeObject(room)}");
        eng = NewEngine();
        At(1, a1Three);
        Assert(eng.TakeDeltaSnapshot().Classes["Regen Sample"].BenchRooms == null, "Outside the test map nothing is split by room");

        // F. Merge across flushes and clients, class-only shared export, import, bounds, older files.
        GameDatabase RunAll()
        {
            var hallClass = RunHall();
            eng = NewEngine("Room Sample");
            eng.RecordPlayerCount("somnia", 1);
            At(0, Quiet(4000, 40, 2));
            At(10, Quiet(4040, 43));
            eng.ProcessClientPacket(rest);
            At(10, Quiet(4080, 46));
            var delta = eng.TakeDeltaSnapshot();
            delta.Classes["Room Sample"].BenchRooms = hallClass.BenchRooms;
            delta.Classes["Room Sample"].SkillCombat = hallClass.SkillCombat;
            delta.Maps.Clear(); // class data only
            return delta;
        }
        var dir = Path.Combine(tempDir, "vitals");
        Directory.CreateDirectory(dir);
        var storePath = Path.Combine(dir, "gamedata.json");
        new GameDatabaseStore(storePath) { MutexName = TestMutex.Name }.FlushDelta(RunAll());
        var secondClient = new GameDatabaseStore(storePath) { MutexName = TestMutex.Name };
        secondClient.FlushDelta(RunAll());
        var zip = secondClient.ExportForSharing(Path.Combine(dir, "exports"));
        var sharedVitals = GameDatabaseStore.ReadSharedFile(zip);
        var target = new GameDatabase();
        GameDatabaseStore.MergeInto(target, sharedVitals);
        foreach (var db in new[] { GameDatabaseStore.ReadSharedFile(storePath), sharedVitals, target })
        {
            var c = db.Classes["Room Sample"];
            Assert(db.Maps.Count == 0 && c.Vitals is { HpObservations: 6, RestRequests: 2 } cv && cv.GroupTimeline.Count + cv.SoloTimeline.Count == 6 &&
                   cv.GroupTimeline.Select(r => r[Col("seg")]).Distinct().Count() == 2 && cv.HpByCause[HpCauses.QuietCombat] is { Samples: 4, GainSum: 160 } qb && qb.Histogram![40] == 4 &&
                   cv.QuietManaByRest["combat|norest"].Samples == 4 && cv.StepGaps["mp+3|combat|other|norest"][10_000] == 2 &&
                   c.BenchRooms!["classhall|r4e|5139|w0"] is { Hits: 16, Fights.Windows: 2 } && c.SkillCombat.ByActRef["a1"].ByTargetCount![3].Uses == 4,
                $"Two clients' data add up and survive the file, the class-only export and the import; got {Newtonsoft.Json.JsonConvert.SerializeObject(c.Vitals)}");
        }
        var text = File.ReadAllText(storePath);
        Assert(!text.Contains("selfname") && !System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![0-9.])(4242|777)(?![0-9])"), "No player name or entity ID is written");

        var old = JObject.Parse(text);
        foreach (var c in ((JObject)old["Classes"]!).Properties().Select(p => (JObject)p.Value))
        {
            c.Remove("Vitals");
            c.Remove("BenchRooms");
            foreach (var s in c.SelectTokens("SkillCombat.ByActRef.*").OfType<JObject>())
                s.Remove("ByTargetCount");
        }
        var oldPath = Path.Combine(dir, "v190.json");
        File.WriteAllText(oldPath, old.ToString());
        var oldDb = GameDatabaseStore.ReadSharedFile(oldPath);
        Assert(oldDb.SchemaVersion == GameDatabase.CurrentSchemaVersion && oldDb.Classes["Room Sample"] is { Vitals: null, BenchRooms: null }, "A 1.9.0 file loads as it is (additive, no schema change)");
        GameDatabaseStore.MergeInto(oldDb, sharedVitals);
        Assert(oldDb.Classes["Room Sample"].Vitals!.HpObservations == 6 && oldDb.Classes["Room Sample"].BenchRooms!.Count == 1, "New data merges into a 1.9.0 file");

        var big = new CapturedVitals();
        for (var i = 0; i < 2000; i++)
        {
            big.AddRow(Enumerable.Repeat(i, CapturedVitals.TimelineColumns.Length).ToArray(), solo: i % 2 == 0);
            big.RecordStepGap("k" + i, i);
            big.QuietManaCell("q" + i)?.Record(i, null);
            big.HpBucket("made-up" + i).Record(i, 1, 0, 4500, exact: true);
        }
        big.Add(big.Normalized());
        Assert(big.SoloTimeline.Count == CapturedVitals.MaxSoloRows && big.GroupTimeline.Count == CapturedVitals.MaxGroupRows && big.SoloTimeline[^1][0] == 1998 &&
               big.StepGaps.Count == CapturedVitals.MaxStepGapKeys && big.StepGapOverflow > 0 && big.QuietManaByRest.Count == CapturedVitals.MaxQuietManaKeys &&
               big.HpByCause.Keys.SequenceEqual(new[] { HpCauses.Mixed }) && big.HpByCause[HpCauses.Mixed].Histogram!.Count == CapturedHpBucket.MaxHistogramValues &&
               big.HpByCause[HpCauses.Mixed].PermilleHistogram.Count <= CapturedHpBucket.MaxHistogramValues,
            "Every list and map is bounded and the timeline keeps the newest rows");
        var rooms = Enumerable.Range(0, 300).ToDictionary(i => "r" + i + "|1", _ => new CapturedBenchRoom());
        Assert(CapturedBenchRoom.Merge(null, rooms).Count == CapturedBenchRoom.MaxRooms && CapturedBenchRoom.MaxRooms == 128, "At most 128 rooms per class");
        Console.WriteLine("   OK: HP by cause with the unexplained part, +3 step period from the timeline, rest flag, breaks, targets per use, test rooms, merge/export/import, bounds");
    }

    Console.WriteLine("23. Testing test-room keys split by weapon (map|cell|MonID|w<weaponId>, legacy cell|MonID keys still load and merge)...");
    {
        // Same real moveToArea (classhall, Mob Dummy 5139 in r4e) and real own auto attack (eridanipast) as test 22.
        string hall2 = "{\"params\":{\"type\":\"json\",\"dataObj\":{\"cmd\":\"moveToArea\",\"strMapName\":\"classhall\",\"areaName\":\"classhall-123456\"," +
            "\"mondef\":[{\"sRace\":\"Chaos\",\"strMonName\":\"Mob Dummy\",\"intLevel\":30,\"MonID\":5139}]," +
            "\"monmap\":[" + string.Join(",", Enumerable.Range(7, 6).Select(i => "{\"MonID\":5139,\"strFrame\":\"r4e\",\"MonMapID\":" + i + "}")) + "]," +
            "\"monBranch\":[" + string.Join(",", Enumerable.Range(7, 6).Select(i => "{\"intHP\":4000,\"intHPMax\":4000,\"iLvl\":30,\"wDPS\":4,\"MonMapID\":" + i + ",\"MonID\":5139}")) + "]}}}";
        const string aa = """{"sarsa":[{"cInf":"p:4242","actID":0,"iRes":1,"a":[{"hp":212,"type":"hit","tInf":"m:10","actRef":"aa"},{"hp":828,"type":"crit","tInf":"m:12","actRef":"aa"},{"hp":296,"type":"hit","tInf":"m:11","actRef":"aa"}]}],"cmd":"ct","p":{"selfname":{"intState":2}},"m":{"10":{"intHP":5788,"intState":2},"11":{"intHP":6704,"intState":2},"12":{"intHP":5172,"intState":2}}}""";
        var e23 = new PacketCollectorEngine();
        e23.SetPlayerCombatContext(selfEntityId: 4242, className: "Weapon Split", level: 50, maxHealth: 4500, selfUsername: "selfname");
        e23.ProcessExtensionPacketJson(hall2);
        void Fire() => e23.ProcessExtensionPacketJson("{\"params\":{\"type\":\"json\",\"dataObj\":" + aa + "}}");
        Fire();                                                    // weapon unknown
        e23.SetPlayerCombatContext(4242, "Weapon Split", 50, 4500, weaponItemId: 111, weaponType: "Sword");
        Fire(); Fire();
        e23.SetPlayerCombatContext(4242, "Weapon Split", 50, 4500, weaponItemId: 222, weaponType: "Sword");
        Fire();
        var wr = e23.TakeDeltaSnapshot().Classes["Weapon Split"].BenchRooms!;
        Assert(wr.Keys.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(new[] { "classhall|r4e|5139|w0", "classhall|r4e|5139|w111", "classhall|r4e|5139|w222" }) &&
               wr["classhall|r4e|5139|w0"].Hits == 2 && wr["classhall|r4e|5139|w111"].Hits == 4 && wr["classhall|r4e|5139|w222"].Hits == 2,
            $"One room per weapon for the same cell and monster; got {string.Join(", ", wr.Select(kv => kv.Key + "=" + kv.Value.Hits))}");
        Assert(CapturedBenchRoom.RoomKey("ClassHall", "r4e", 5139, 111) == "classhall|r4e|5139|w111" && CapturedBenchRoom.RoomKey("classhall", "r4e", 5139, -5).EndsWith("|w0") &&
               CapturedBenchRoom.RoomKey("a", "r4e", 1, 1) != CapturedBenchRoom.RoomKey("b", "r4e", 1, 1), "The map and weapon are part of the key (map lower-cased, no negative weapon)");

        // A file written before this change holds "cell|MonID" keys: loads, merges and is never dropped.
        var legacyPath = Path.Combine(tempDir, "legacy_rooms.json");
        var legacy = new GameDatabase();
        legacy.Classes["Weapon Split"] = new CapturedClassProfile { BenchRooms = new() { ["r4e|5139"] = new CapturedBenchRoom { MonsterName = "Mob Dummy", Hits = 7 } } };
        File.WriteAllText(legacyPath, Newtonsoft.Json.JsonConvert.SerializeObject(legacy));
        var legacyRoomDb = GameDatabaseStore.ReadSharedFile(legacyPath);
        Assert(legacyRoomDb.Classes["Weapon Split"].BenchRooms!["r4e|5139"].Hits == 7, "A legacy cell|MonID room loads unchanged");
        var mergedRooms = CapturedBenchRoom.Merge(legacyRoomDb.Classes["Weapon Split"].BenchRooms, wr);
        Assert(mergedRooms.Count == 4 && mergedRooms["r4e|5139"].Hits == 7 && mergedRooms["classhall|r4e|5139|w111"].Hits == 4, "Legacy and weapon-split rooms live side by side");
        Console.WriteLine("   OK: rooms per map, cell, monster and weapon; legacy keys kept; 128-room bound");
    }

    QuestEconomyTests.TurnIns(Assert);
    QuestEconomyTests.LateQueue(Assert);
    QuestEconomyTests.ItemsAndMigration(Assert, tempDir);
    QuestEconomyTests.Archive(Assert, tempDir);
    CombatWorldTests.Run(tempDir);
    ProtocolTests.Run(Assert, tempDir);
    InboxTests.Run(Assert, tempDir, realDelta);
    UpdaterTests.Run(Assert, tempDir);
    BenchDetailTests.Run(Assert, tempDir);
    PingTests.Run(Assert, tempDir);
    SamplerTests.Run(Assert, tempDir);
    FightTests.Run(Assert, tempDir);
    MonsterSwapTests.Run(Assert);
    AnnouncedDropTests.Run(Assert);

    Console.WriteLine("   OK: All Collector tests passed successfully!");
}
finally
{
    try { Directory.Delete(tempDir, true); } catch { }
}
