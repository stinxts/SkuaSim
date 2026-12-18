/*
name: SkuaSim Relic of Chaos Test
description: An army test (1 to 7 clients) that measures which Nation farm drops the most Relic of Chaos: Hydra (/hydrachallenge), Ultra Chaos Alteon (/ultraalteon), Escherion (/escherion) and, as an option, the Tainted Elemental (/evilmarsh, every player alone in a private room). Each phase lasts 10 minutes and all clients start it at the same time. The boss farms use rooms of at most 6 players (7 players = 4 + 3) and the log compares the rooms. Quest 2857 "Supplies to Spin The Wheel of Chance" is turned in all the time, so the Relic of Chaos never stops dropping at its limit of 13. The clients coordinate through one small JSON file on this PC; start every client with the same options (player 1, the first one that registers, decides the plan). Player and account names are never written. It fights with the class composition of Army Farmer Joe (the same class pools by seat in the room; the Hydra uses the Farm composition, the other farms the Boss one) through CoreBots' SetOptions/EquipClass and AdvancedSkills; classes are never ranked up here.
tags: skuasim, nation, relic of chaos, army, test, tool
*/
//cs_include Scripts/CoreBots.cs
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Core.Models.Monsters;
using Skua.Core.Options;

/// <summary>
/// SkuaSim Relic of Chaos test. Every phase is a fixed window that all clients start together; what is counted comes only from
/// Skua events inside the window (<c>ItemDropped</c> "Relic of Chaos", <c>MonsterKilled</c> of the phase target, <c>QuestTurnedIn</c> 2857).
/// <list type="number">
/// <item>Every client registers in the shared file (player number = order of registration). Player 1 waits for the army, then writes the plan.</item>
/// <item>Per phase: every client marks itself ready; player 1 writes a common start a few seconds ahead; each client joins its private room,
/// fights until the end of the window and writes its numbers; player 1 prints the table of the phase.</item>
/// <item>At the end every client prints the comparison of the farms; player 1 also writes the result file (json and markdown).</item>
/// </list>
/// </summary>
public class SkuaSimRelicOfChaos
{
    public const string Version = "1";
    private const string Relic = "Relic of Chaos";
    private const int SuppliesQuest = 2857, RelicStack = 13;
    /// <summary>A client renews its record this often; one silent for longer than the expiry stopped.</summary>
    private const int HeartbeatSeconds = 60, ClientExpirySeconds = 300;
    /// <summary>The solo rooms of the Tainted Elemental phase are room base + this + player index (the boss rooms are base + room index).</summary>
    private const int SoloRoomOffset = 10;
    private const int FirstRoom = 1001, LastRoom = 999_000;
    private const string DefaultFile = "relic_test.json";

    private static IScriptInterface Bot => IScriptInterface.Instance;
    private static CoreBots Core => CoreBots.Instance;

    public string OptionsStorage = "SkuaSimRelicOfChaos1";
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<int>("ArmySize", "Army size (clients)", "How many clients run this script together (1 to 7). Start them all with the same options; the first one to start decides the plan for all.", 7),
        new Option<int>("RoomCap", "Players per room (boss farms)", "At most this many players share a room in the Hydra, Alteon and Escherion phases. 7 players with 6 = rooms of 4 and 3.", 6),
        new Option<int>("MinutesPerPhase", "Minutes per phase", "Length of every phase, counted from the common start.", 10),
        new Option<int>("Rounds", "Rounds", "How many times the whole list of phases is repeated (more rounds average out luck and server time).", 1),
        new Option<bool>("HydraPhase", "Hydra phase", "/hydrachallenge, cell h90, the Hydra Head 90.", true),
        new Option<bool>("AlteonPhase", "Alteon phase", "/ultraalteon, cell r10, Ultra Chaos Alteon.", true),
        new Option<bool>("EscherionPhase", "Escherion phase", "/escherion, cell Boss, the Staff of Inversion first, then Escherion.", true),
        new Option<bool>("TaintedPhase", "Tainted Elemental phase", "/evilmarsh, cell End, the Tainted Elemental. Every player is alone in a private room of its own.", true),
        new Option<int>("RoomBase", "Room number base", "First private room number (1001 to 999000). 0 = player 1's CoreBots private room number (option PrivateRoomNr), or a random one when that is still the CoreBots default 100000, so other players do not share your room.", 0),
        new Option<int>("LeadSeconds", "Seconds before a phase starts", "After everyone is ready, the phase starts this many seconds later, so every client can join its room.", 45),
        new Option<int>("WaitMinutes", "Minutes to wait for the army", "How long to wait for the other clients (at the start and before every phase) before going on with the ones that are there.", 10),
        new Option<string>("SharedPath", "Shared file", "The file the clients of this PC share; %VARIABLES% are expanded (empty = VibeSkua\\SkuaSim\\relic_test.json). The result files are written next to it.", ""),
        CoreBots.Instance.SkipOptions,
    };

    // ------------------------------------------------------------------ the phases

    /// <summary>One phase. <paramref name="Targets"/> are the names of the monsters whose kills are counted.</summary>
    private sealed record Phase(string Key, string Title, string Map, string Cell, string Pad, string[] Targets, bool Solo);

    private static readonly Phase Hydra = new("hydra", "Hydra", "hydrachallenge", "h90", "Left", new[] { "Hydra Head 90" }, false);
    private static readonly Phase Alteon = new("alteon", "Ultra Alteon", "ultraalteon", "r10", "Left", new[] { "Ultra Chaos Alteon" }, false);
    private static readonly Phase Escherion = new("escherion", "Escherion", "escherion", "Boss", "Left", new[] { "Escherion" }, false);
    private static readonly Phase Tainted = new("tainted", "Tainted Elemental", "evilmarsh", "End", "Left", new[] { "Tainted Elemental" }, true);
    private static readonly Phase[] AllPhases = { Hydra, Alteon, Escherion, Tainted };

    private static Phase PhaseOf(string key) => AllPhases.First(p => p.Key == key);

    // ------------------------------------------------------------------ the class pools of ArmyFarmerJoe
    // Copied verbatim from ArmyFarmerJoeDoAll.cs (SetClass region, "Party Role Composition"), so this test fights with the composition
    // the army really uses. Roles follow the SEAT inside the room (0-based position in its room), not the player number:
    //   seat 0 DPS | 1 StoneCrusher (ArchPaladin in a room of 2) | 2 ArchPaladin | 3 Lord of Order | 4 Verus | 5 Bard | 6+ Shaman.

    private static readonly string[] DpsClasses =
    {
        "Phantasm Chronomancer",
        "Phantom Chronomancer",
        "Legion Revenant",
        "Chaos Avenger",
        "Arcana Invoker",
        "King's Echo",
        "Verus DoomKnight",
        "Guardian",
        "Chrono ShadowHunter",
        "Chrono ShadowSlayer",
        "Void Highlord",
        "Void Highlord (IoDA)",
        "Debris Highlord",
        "Kathool Adept",
        "Dragon of Time",
        "Martial Artist",
        "Master Martial Artist",
        "Chaos Slayer Berserker",
        "Chaos Slayer Mystic",
        "Chaos Slayer Cleric",
        "Chaos Slayer Thief",
        "Scion of Flames",
        "Frost SpiritReaver",
        "Cryomancer",
        "Dragonslayer General",
        "Glacial Berserker",
        "Dragonslayer",
        "Ninja",
        "Rogue",
    };

    private static readonly string[] StoneCrusherSeatClasses =
    {
        "StoneCrusher",
        "Infinity Titan",
        "Bard",
        "Troubador of Love",
        "Oracle",
        "Healer (Rare)",
        "Healer",
    };

    private static readonly string[] ArchPaladinSeatClasses =
    {
        "ArchPaladin",
        "Paladin Chronomancer",
        "Healer (Rare)",
        "Oracle",
        "Healer",
    };

    private static readonly string[] LordOfOrderSeatClasses =
    {
        "Lord of Order",
        "Archfiend",
        "Arachnomancer",
        "Shaman",
        "Mage (Rare)",
        "Mage",
        "Oracle",
    };

    private static readonly string[] VerusSeatClasses =
    {
        "Verus DoomKnight",
        "Kathool Adept",
        "Glacial Berserker",
        "ShadowScythe General",
        "Evolved Shaman",
        "Master Ranger",
        "Oracle",
        "Healer (Rare)",
        "Healer",
    };

    private static readonly string[] BardSeatClasses =
    {
        "Bard",
        "Troubador of Love",
        "Oracle",
        "Healer (Rare)",
        "Healer",
    };

    private static readonly string[] ShamanSeatClasses =
    {
        "Shaman",
        "Evolved Shaman",
        "Healer (Rare)",
        "Healer",
    };

    // Second farm support when all 7 share one room (seat 5).
    private static readonly string[] FarmSecondSupportClasses =
    {
        "Lord of Order",
        "StoneCrusher",
        "Infinity Titan",
        "ArchPaladin",
        "Bard",
        "Oracle",
        "Evolved Shaman",
        "Healer (Rare)",
        "Healer",
    };

    private static readonly string[] FarmClasses =
    {
        "Legion Revenant",
        "ArchMage",
        "King's Echo",
        "Arcana Invoker",
        "Dragon of Time",
        "Kathool Adept",
        "Archfiend",
        "Necrotic Chronomancer",
        "Abyssal Angel",
        "Daimon",
        "Blaze Binder",
        "Eternal Inversionist",
        "Firelord Summoner",
        "Scarlet Sorceress",
        "ShadowScythe General",
        "Darkblood StormKing",
        "Chaos Slayer Berserker",
        "Chaos Slayer Mystic",
        "Chaos Slayer Cleric",
        "Chaos Slayer Thief",
        "Pyromancer",
        "Shaman",
        "Evolved Shaman",
        "Imperial Chunin",
        "Master Ranger",
        "Royal BattleMage",
        "Mage",
    };

    // /hydrachallenge (4 + 3 rooms): Dragon of Time burns 10% of its own health per target hit, so with 3 heads
    // a room of only DoT + StoneCrusher still loses players. ArchPaladin heals the room, weakens the 3 heads and
    // hits all of them; accounts without it keep their Farm class.
    private static readonly string[] HydraThirdSeatClasses = new[] { "ArchPaladin" }
        .Concat(FarmClasses)
        .ToArray();

    // ------------------------------------------------------------------ the composition (ArmyFarmerJoe's GetRoleBossPool, GetRoleFarmPool, ResolveClass, SetClassInner)

    private const int Rank10ClassPoints = 302500;

    internal static string[] BossPool(int seat, int roomSize) => seat switch
    {
        0 => DpsClasses,
        1 => roomSize == 2 ? ArchPaladinSeatClasses : StoneCrusherSeatClasses,
        2 => ArchPaladinSeatClasses,
        3 => LordOfOrderSeatClasses,
        4 => VerusSeatClasses,
        5 => BardSeatClasses,
        _ => ShamanSeatClasses,
    };

    internal static string[] FarmPool(int seat, int roomSize, string map)
    {
        if (seat == 1)
            return StoneCrusherSeatClasses;
        if (seat == 4 && roomSize >= 7)
            return FarmSecondSupportClasses;
        if (seat == 2 && string.Equals(map, "hydrachallenge", StringComparison.OrdinalIgnoreCase))
            return HydraThirdSeatClasses;
        return FarmClasses;
    }

    private static InventoryItem? OwnedClass(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null
        : Bot.Inventory?.Items.FirstOrDefault(i => i.Category == ItemCategory.Class && i.Name?.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>The first class of the pool that is owned and at rank 10, else the first owned, else "Generic".</summary>
    private static string ResolveClass(string[] pool) =>
        pool.FirstOrDefault(c => OwnedClass(c) is { } i && i.Quantity >= Rank10ClassPoints)
        ?? pool.FirstOrDefault(c => OwnedClass(c) != null) ?? "Generic";

    private bool _cboRead;

    /// <summary>
    /// Sets the class of the phase like ArmyFarmerJoe's SetClass does: Boss composition (Solo, Dodge and Boss class) and Farm composition
    /// from the pools of this seat, the Hydra with the Farm composition and every other farm with the Boss one. Classes are never
    /// ranked up. Done outside combat before joining the room.
    /// </summary>
    private (string Class, string Mode) PrepareClass(Phase phase, int seat, int roomSize)
    {
        if (!_cboRead)
        {
            Core.ReadCBO();
            _cboRead = true;
        }
        Core.SoloUseMode = Core.FarmUseMode = Core.DodgeUseMode = Core.BossUseMode = ClassUseMode.Base;
        var solo = ResolveClass(BossPool(seat, roomSize));
        var farm = ResolveClass(FarmPool(seat, roomSize, phase.Map));
        Core.SoloClass = Core.DodgeClass = Core.BossClass = solo;
        Core.FarmClass = farm;

        var target = phase.Key == "hydra" ? ClassType.Farm : ClassType.Solo;
        string desired;
        ClassType type;
        if (target == ClassType.Farm && !CoreBots.IsGenericClass(farm) && !string.IsNullOrWhiteSpace(farm) && OwnedClass(farm) != null)
        {
            type = ClassType.Farm;
            desired = farm;
        }
        else
        {
            type = target == ClassType.Farm && !string.Equals(farm, solo, StringComparison.OrdinalIgnoreCase) ? ClassType.Solo : target;
            desired = solo;
        }
        if (!CoreBots.IsGenericClass(desired) && OwnedClass(desired) is { } owned && owned.Quantity < Rank10ClassPoints)
            Bot.Log($"[RelicTest] WARNING: {desired} is below rank 10 (this test does not rank classes up).");
        // Leave the fight of the previous room the CoreBots way (JumpWait: to a cell without monsters, aggro off); Equip does not leave combat itself.
        if (Bot.Player.InCombat)
            Core.JumpWait();
        for (var i = 0; i < 40 && Bot.Player.InCombat && !Bot.ShouldExit; i++)
            Bot.Sleep(500);
        if (!CoreBots.IsGenericClass(desired) && OwnedClass(desired) is { } item
            && !string.Equals(Bot.Player.CurrentClass?.Name, desired, StringComparison.OrdinalIgnoreCase))
        {
            // By item ID first, as ArmyFarmerJoe does: a class named like a cosmetic armor would be equipped as the armor.
            if (!Bot.Inventory.IsEquipped(item.ID))
            {
                Core.Equip(item.ID);
                Bot.Wait.ForTrue(() => Bot.Inventory.IsEquipped(item.ID), 20);
            }
            if (!Bot.Inventory.IsEquipped(item.ID))
                Bot.Log($"[RelicTest] WARNING: could not equip {desired}; keeping {Bot.Player.CurrentClass?.Name}.");
        }
        Core.EquipClass(type);
        return (Bot.Player.CurrentClass?.Name ?? desired, type == ClassType.Farm ? "farm" : "boss");
    }

    // ------------------------------------------------------------------ the room split

    /// <summary>
    /// The sizes of the rooms: groups = ceil(n / cap), as equal as possible, the bigger ones first (ArmyFarmerJoe's rule).
    /// 7 at 6 = 4 + 3; 6 at 6 = 6; 5 at 6 = 5; 7 at 3 = 3 + 2 + 2.
    /// </summary>
    internal static int[] Split(int players, int cap)
    {
        players = Math.Max(0, players);
        cap = Math.Max(1, cap);
        if (players == 0)
            return Array.Empty<int>();
        var groups = (players + cap - 1) / cap;
        var size = players / groups;
        var extra = players % groups;
        return Enumerable.Range(0, groups).Select(g => size + (g < extra ? 1 : 0)).ToArray();
    }

    /// <summary>The room (0-based) of a player (0-based): contiguous players, the bigger rooms first.</summary>
    internal static int RoomOf(int player, int players, int cap)
    {
        var start = 0;
        var sizes = Split(players, cap);
        for (var g = 0; g < sizes.Length; g++)
        {
            start += sizes[g];
            if (player < start)
                return g;
        }
        return Math.Max(0, sizes.Length - 1);
    }

    private static string Letter(int room) => ((char)('A' + room)).ToString();

    // ------------------------------------------------------------------ state

    private readonly Random _rng = new();
    private readonly string _clientId = Guid.NewGuid().ToString("N")[..12];
    private string _path = "";
    private int _order;
    private int _armySize, _cap, _minutes, _rounds, _lead, _waitMinutes, _roomBaseOption;
    private readonly List<Phase> _phases = new();
    private bool _giveUp;
    private readonly object _count = new();
    private int _relics, _drops, _kills, _turnIns;
    private long _windowStart, _windowEnd;
    private string[] _targets = Array.Empty<string>();
    private string? _roomLabel;
    private string _key = "";
    private bool _started, _aggroBefore;
    /// <summary>The class, seat, room size and composition of the running phase (written with the numbers).</summary>
    private (string Class, int Seat, int RoomSize, string Mode) _info = ("", 0, 0, "");

    // ------------------------------------------------------------------ start and end

    public void ScriptMain(IScriptInterface bot)
    {
        ReadSettings();
        Core.SetOptions();
        Bot.Events.ItemDropped += OnDrop;
        Bot.Events.MonsterKilled += OnKill;
        Bot.Events.QuestTurnedIn += OnTurnIn;
        _aggroBefore = Bot.Options.AggroMonsters;
        try
        {
            Run();
        }
        finally
        {
            try { Bot.Options.AggroMonsters = _aggroBefore; } catch (Exception) { }
            Bot.Events.ItemDropped -= OnDrop;
            Bot.Events.MonsterKilled -= OnKill;
            Bot.Events.QuestTurnedIn -= OnTurnIn;
            try { Core.CancelRegisteredQuests(); }
            catch (Exception ex) { Bot.Log($"[RelicTest] Could not cancel the registered quests: {ex.Message}"); }
            if (_path.Length > 0 && _started)
                Update(Leave);
        }
    }

    private void ReadSettings()
    {
        var config = Bot.Config!;
        _armySize = Math.Clamp(config.Get<int>("ArmySize"), 1, 7);
        _cap = Math.Clamp(config.Get<int>("RoomCap"), 1, 7);
        _minutes = Math.Max(1, config.Get<int>("MinutesPerPhase"));
        _rounds = Math.Max(1, config.Get<int>("Rounds"));
        _lead = Math.Clamp(config.Get<int>("LeadSeconds"), 10, 600);
        _waitMinutes = Math.Max(1, config.Get<int>("WaitMinutes"));
        _roomBaseOption = config.Get<int>("RoomBase");
        foreach (var (option, phase) in new[] { ("HydraPhase", Hydra), ("AlteonPhase", Alteon), ("EscherionPhase", Escherion), ("TaintedPhase", Tainted) })
            if (config.Get<bool>(option))
                _phases.Add(phase);
        _path = Environment.ExpandEnvironmentVariables((config.Get<string>("SharedPath") ?? "").Trim());
        if (_path.Length == 0)
            _path = Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim", DefaultFile);
    }

    private void Run()
    {
        var sizes = Split(_armySize, _cap);
        Bot.Log($"[RelicTest] Version {Version}: army of {_armySize}, rooms of at most {_cap} in the boss phases = " +
                $"{string.Join(" + ", sizes)} ({string.Join(", ", sizes.Select((s, g) => $"room {Letter(g)} {s} players"))}); " +
                $"phases: {(_phases.Count == 0 ? "none" : string.Join(", ", _phases.Select(p => p.Title)))}; {_minutes} min each, {_rounds} round(s).");
        if (_phases.Count == 0)
        {
            Bot.Log("[RelicTest] No phase is turned on: nothing to do.");
            return;
        }
        if (!Register())
            return;
        if (!MakePlan(out var plan))
            return;

        var size = (int)plan["size"]!;
        var roomBase = (int)plan["base"]!;
        var phases = plan["phases"]!.Select(t => PhaseOf((string)t!)).ToList();
        var minutes = (int)plan["minutes"]!;
        var rounds = (int)plan["rounds"]!;
        var cap = (int)plan["cap"]!;
        Bot.Log($"[RelicTest] I am player P{_order} of {size}; rooms {string.Join(" + ", Split(size, cap))}; room numbers from {roomBase}; " +
                $"about {(rounds * phases.Count * (minutes + _lead / 60.0 + 2)):0} min for {rounds} round(s) x {phases.Count} phases of {minutes} min.");
        if (_order != 1 && ((int)plan["minutes"]! != _minutes || (int)plan["rounds"]! != _rounds || (int)plan["cap"]! != _cap))
            Bot.Log("[RelicTest] Player 1's plan (minutes, rounds, room cap, phases) is used, not the options of this client.");

        // Quest 2857 is turned in the whole run, so the Relic of Chaos never waits at its limit of 13.
        Core.AddDrop(Core.QuestRewards(SuppliesQuest).Concat(new[] { Relic }).Distinct().ToArray());
        Core.RegisterQuests(SuppliesQuest);

        for (var round = 1; round <= rounds && !Bot.ShouldExit && !_giveUp; round++)
            foreach (var phase in phases)
            {
                if (Bot.ShouldExit || _giveUp)
                    break;
                RunPhase(round, phase, size, roomBase, cap, minutes);
            }
        if (!Bot.ShouldExit)
            FinalReport();
    }

    // ------------------------------------------------------------------ registration and plan

    private bool Register()
    {
        string? refused = null;
        for (var attempt = 0; attempt < 6 && !Bot.ShouldExit; attempt++)
        {
            try
            {
                var done = WithLock(_path, () =>
                {
                    var (file, text) = ReadFile();
                    var clients = Child(file, "clients");
                    var live = clients.Properties().Where(p => IsLive(p.Value as JObject)).ToList();
                    if (live.Count == 0)
                        foreach (var p in file.Properties().ToList())
                            p.Remove(); // no client of an earlier run is left: a new run
                    clients = Child(file, "clients");
                    if (live.Count > 0 && file["plan"]?["sealed"]?.Value<bool>() == true)
                    {
                        refused = "a run is already underway on this file (its clients are still alive)";
                        return;
                    }
                    if (live.Count >= _armySize)
                    {
                        refused = $"the army is full ({live.Count} of {_armySize} clients registered)";
                        return;
                    }
                    _order = clients.Properties().Select(p => (int?)p.Value["order"] ?? 0).DefaultIfEmpty(0).Max() + 1;
                    var me = Child(clients, _clientId);
                    me["order"] = _order;
                    me["utc"] = Utc(DateTime.UtcNow);
                    WriteFile(file, text);
                    _view = file;
                });
                if (done)
                {
                    _started = refused == null;
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Bot.Log($"[RelicTest] The shared file is not available yet ({ex.Message}).");
            }
            Bot.Sleep(2000);
        }
        if (refused != null)
            Bot.Log($"[RelicTest] STOPPED: {refused}.");
        else if (!_started)
            Bot.Log($"[RelicTest] STOPPED: could not use the shared file {_path}.");
        _sinceUpdate.Restart();
        return _started;
    }

    /// <summary>Player 1 waits for the army and writes the plan; the others wait for the plan.</summary>
    private bool MakePlan(out JObject plan)
    {
        plan = new JObject();
        var deadline = DateTime.UtcNow.AddMinutes(_waitMinutes);
        if (_order == 1)
        {
            Bot.Log($"[RelicTest] Waiting up to {_waitMinutes} min for {_armySize} clients to register...");
            while (!Bot.ShouldExit && LiveClients(_view).Count < _armySize && DateTime.UtcNow < deadline)
            {
                Bot.Sleep(2000);
                Refresh();
                Heartbeat();
            }
            var size = Math.Max(1, Math.Min(_armySize, LiveClients(_view).Count));
            if (size < _armySize)
                Bot.Log($"[RelicTest] Only {size} of {_armySize} clients registered: going on with {size}.");
            var roomBase = ChooseRoomBase(size);
            if (roomBase == 0)
            {
                Bot.Log("[RelicTest] STOPPED: no valid room number base.");
                return false;
            }
            var made = new JObject
            {
                ["sealed"] = true,
                ["size"] = size,
                ["cap"] = _cap,
                ["minutes"] = _minutes,
                ["rounds"] = _rounds,
                ["base"] = roomBase,
                ["lead"] = _lead,
                ["waitMinutes"] = _waitMinutes,
                ["phases"] = new JArray(_phases.Select(p => p.Key)),
                ["createdUtc"] = Utc(DateTime.UtcNow),
                ["scriptVersion"] = Version,
            };
            Update(f => f["plan"] = made.DeepClone());
            plan = made;
            return true;
        }
        Bot.Log("[RelicTest] Waiting for player 1's plan...");
        deadline = deadline.AddMinutes(2);
        while (!Bot.ShouldExit)
        {
            Refresh();
            Heartbeat();
            if (_view["plan"] is JObject sealedPlan && sealedPlan["sealed"]?.Value<bool>() == true)
            {
                plan = (JObject)sealedPlan.DeepClone();
                return true;
            }
            if (!PlayerOneAlive())
            {
                Bot.Log("[RelicTest] STOPPED: player 1 is not running.");
                return false;
            }
            if (DateTime.UtcNow > deadline)
            {
                Bot.Log("[RelicTest] STOPPED: player 1 did not write the plan in time.");
                return false;
            }
            Bot.Sleep(2000);
        }
        return false;
    }

    /// <summary>The first room number of the run: the option, else player 1's private room number, else a random one.</summary>
    private int ChooseRoomBase(int size)
    {
        var lastNeeded = SoloRoomOffset + size;
        var number = _roomBaseOption;
        if (number == 0)
        {
            number = Core.PrivateRoomNumber;
            if (number == 100000) // the CoreBots default: other players use it too
            {
                number = _rng.Next(100_000, 990_000);
                Bot.Log($"[RelicTest] Room numbers start at a random {number} (CoreBots' own 100000 is shared with other players).");
            }
        }
        if (number < FirstRoom || number + lastNeeded > LastRoom)
        {
            Bot.Log($"[RelicTest] Room number base {number} is not valid (must be {FirstRoom} to {LastRoom - lastNeeded}).");
            return 0;
        }
        return number;
    }

    private static List<JProperty> LiveClients(JObject file) =>
        ((file["clients"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()).Where(p => IsLive(p.Value as JObject)).ToList();

    private bool PlayerOneAlive() =>
        LiveClients(_view).Any(p => ((int?)p.Value["order"] ?? 0) == 1);

    // ------------------------------------------------------------------ one phase

    private void RunPhase(int round, Phase phase, int size, int roomBase, int cap, int minutes)
    {
        var key = $"r{round}|{phase.Key}";
        _key = key;
        var player = _order - 1;
        var room = phase.Solo ? player : RoomOf(player, size, cap);
        var roomNumber = phase.Solo ? roomBase + SoloRoomOffset + player : roomBase + room;
        _roomLabel = phase.Solo ? $"P{_order}" : Letter(room);
        lock (_count)
        {
            _relics = _drops = _kills = _turnIns = 0;
        }
        _windowStart = _windowEnd = 0;
        _targets = phase.Targets;
        var sizes = Split(size, cap);
        var roomSize = phase.Solo ? 1 : sizes[room];
        var seat = phase.Solo ? 0 : player - sizes.Take(room).Sum();

        // 1. Ready, and the common start.
        Update(f => Child(Child(f, "ready"), key)[_clientId] = true);
        var start = _order == 1 ? AnnounceStart(key) : WaitForStart(key);
        if (start == null)
        {
            _giveUp = true;
            return;
        }
        var end = start.Value.AddMinutes(minutes);
        Bot.Log($"[RelicTest] r{round} {phase.Title}: room {(phase.Solo ? "alone" : _roomLabel)} ({phase.Map}-{roomNumber}), starts {Utc(start.Value)}, ends {Utc(end)}.");

        // 2. The class of this seat, then join the room and wait for the start.
        var (className, mode) = PrepareClass(phase, seat, roomSize);
        _info = (className, seat, roomSize, mode);
        Bot.Log($"[RelicTest] r{round} {phase.Title}: P{_order} is seat {seat} of {roomSize} in {(phase.Solo ? "its own room" : "room " + _roomLabel)}, {mode} composition, class {className}.");
        var joined = JoinRoom(phase, roomNumber, end);
        while (!Bot.ShouldExit && DateTime.UtcNow < start.Value)
        {
            Heartbeat();
            Bot.Sleep(250);
        }
        _windowStart = start.Value.Ticks;
        _windowEnd = end.Ticks;

        // 3. Fight until the end of the window.
        if (joined && !Bot.ShouldExit && DateTime.UtcNow < end)
            Fight(phase, roomNumber, end);
        else if (!joined)
            Bot.Log($"[RelicTest] r{round} {phase.Title}: could not join {phase.Map}-{roomNumber}; nothing counted.");
        _windowEnd = 0;
        try { Bot.Combat.CancelTarget(); } catch (Exception) { }
        if (phase.Key == "escherion")
            Bot.Options.AggroMonsters = _aggroBefore; // Fight turned it on, as CoreBots.KillEscherion does
        if (Bot.ShouldExit)
            return;

        // 4. Write and show the numbers.
        var (relics, drops, kills, turnIns) = Snapshot();
        Update(f => WriteCounts(f, key, relics, drops, kills, turnIns, final: true));
        var stack = Bot.Inventory.GetQuantity(Relic);
        Bot.Log($"[RelicTest] r{round} {phase.Title}, P{_order} ({(phase.Solo ? "alone" : "room " + _roomLabel)}): {relics} {Relic} dropped ({drops} drop events), " +
                $"{kills} kills of {string.Join("/", phase.Targets)}, {turnIns} turn-ins of quest {SuppliesQuest} in {minutes} min.");
        if (stack >= RelicStack)
            Bot.Log($"[RelicTest] WARNING: the Relic of Chaos stack is at its limit ({stack}); quest {SuppliesQuest} is not being turned in (a reward item may be at its maximum). The numbers may be too low.");
        if (_order == 1)
            ShowPhase(round, phase, key, size, cap, minutes);
    }

    private DateTime? AnnounceStart(string key)
    {
        var deadline = DateTime.UtcNow.AddMinutes(_waitMinutes);
        while (!Bot.ShouldExit)
        {
            Refresh();
            Heartbeat();
            var ready = ReadyIds(key);
            var live = LiveClients(_view).Select(p => p.Name).ToList();
            if (live.All(ready.Contains))
                break;
            if (DateTime.UtcNow > deadline)
            {
                Bot.Log($"[RelicTest] {key}: only {live.Count(ready.Contains)} of {live.Count} clients are ready after {_waitMinutes} min: going on with them.");
                break;
            }
            Bot.Sleep(2000);
        }
        if (Bot.ShouldExit)
            return null;
        var start = DateTime.UtcNow.AddSeconds(_lead);
        Update(f => Child(f, "starts")[key] = Utc(start));
        return ParseUtc(Utc(start));
    }

    private DateTime? WaitForStart(string key)
    {
        var deadline = DateTime.UtcNow.AddMinutes(_waitMinutes + 2);
        while (!Bot.ShouldExit)
        {
            Refresh();
            Heartbeat();
            if (ParseUtc((string?)_view["starts"]?[key]) is { } start)
                return start;
            if (!PlayerOneAlive())
            {
                Bot.Log("[RelicTest] STOPPED: player 1 is not running.");
                return null;
            }
            if (DateTime.UtcNow > deadline)
            {
                Bot.Log($"[RelicTest] STOPPED: player 1 did not announce the start of {key} in time.");
                return null;
            }
            Bot.Sleep(2000);
        }
        return null;
    }

    private HashSet<string> ReadyIds(string key) =>
        ((_view["ready"]?[key] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()).Select(p => p.Name).ToHashSet();

    private static bool InRoom(string map, int room) =>
        string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase) && Bot.Map.RoomNumber == room && Bot.Map.Loaded;

    /// <summary>Joins the private room map-room at the phase's cell (10 tries, never past the end of the window).</summary>
    private bool JoinRoom(Phase phase, int room, DateTime end)
    {
        for (var i = 0; i < 10 && !Bot.ShouldExit && DateTime.UtcNow < end; i++)
        {
            if (InRoom(phase.Map, room))
                return true;
            Heartbeat();
            Core.PrivateRoomNumber = room;
            if (!string.Equals(Bot.Map.Name, phase.Map, StringComparison.OrdinalIgnoreCase))
                Core.Join($"{phase.Map}-{room}", phase.Cell, phase.Pad, ignoreCheck: true);
            else
            {
                Bot.Combat.CancelTarget();
                Bot.Wait.ForActionCooldown(GameActions.Transfer);
                Bot.Map.JoinPacket($"{phase.Map}-{room}", phase.Cell, phase.Pad);
                for (var w = 0; w < 40 && (Bot.Map.RoomNumber != room || !Bot.Map.Loaded) && !Bot.ShouldExit; w++)
                    Bot.Sleep(250);
            }
            Bot.Sleep(1000);
        }
        return InRoom(phase.Map, room);
    }

    /// <summary>The fight of the phase: the same attacks CoreNation and CoreBots use, in a loop that ends at the end of the window.</summary>
    private void Fight(Phase phase, int room, DateTime end)
    {
        if (phase.Key == "escherion")
            Bot.Options.AggroMonsters = true; // as CoreBots.KillEscherion does
        while (!Bot.ShouldExit && DateTime.UtcNow < end)
        {
            Heartbeat();
            if (!Bot.Player.Alive)
            {
                Bot.Wait.ForTrue(() => Bot.Player.Alive, 20);
                continue;
            }
            if (!InRoom(phase.Map, room) && !JoinRoom(phase, room, end))
                break;
            if (!string.Equals(Bot.Player.Cell, phase.Cell, StringComparison.OrdinalIgnoreCase))
            {
                Core.Jump(phase.Cell, phase.Pad);
                Bot.Wait.ForCellChange(phase.Cell);
                Bot.Player.SetSpawnPoint();
            }
            if (phase.Key != "escherion")
                Core.CanWeAggro();
            switch (phase.Key)
            {
                case "hydra":
                    if (!Bot.Player.HasTarget)
                        Bot.Combat.Attack("*");
                    break;
                case "escherion":
                    AttackEscherion();
                    break;
                default:
                    if (!Bot.Player.HasTarget)
                        Bot.Combat.Attack(phase.Targets[0]);
                    break;
            }
            Bot.Sleep(500);
        }
    }

    /// <summary>CoreBots.KillEscherion's choice of target: MonMapID 2 = Staff of Inversion, 3 = Escherion (invulnerable while the Staff lives).</summary>
    private static void AttackEscherion()
    {
        if (!Bot.Player.HasTarget)
            Bot.Combat.Attack(3);
        else if (Bot.Player.Target?.MapID == 3 && Bot.Player.Target?.State == 2
                 && Bot.Monsters.MapMonsters.FirstOrDefault(x => x != null && x.MapID == 2)?.Alive == true)
            Bot.Combat.Attack(2);
        else if (Bot.Player.Target?.MapID == 2 && Bot.Player.Target?.HP > 0)
            Bot.Combat.Attack(2);
        else
            Bot.Combat.Attack(3);
    }

    // ------------------------------------------------------------------ counting

    private bool Counting()
    {
        var now = DateTime.UtcNow.Ticks;
        return _windowEnd != 0 && now >= _windowStart && now < _windowEnd;
    }

    private void OnDrop(ItemBase? item, bool addedToInv, int quantityNow)
    {
        if (item == null || !Counting() || !string.Equals(item.Name, Relic, StringComparison.OrdinalIgnoreCase))
            return;
        lock (_count)
        {
            _drops++;
            _relics += Math.Max(1, item.Quantity);
        }
    }

    private void OnKill(int mapId)
    {
        if (!Counting())
            return;
        var name = Bot.Monsters.MapMonsters.FirstOrDefault(m => m != null && m.MapID == mapId)?.Name;
        if (name == null || !_targets.Any(t => string.Equals(t, name, StringComparison.OrdinalIgnoreCase)))
            return;
        lock (_count)
            _kills++;
    }

    private void OnTurnIn(int questId)
    {
        if (questId != SuppliesQuest || !Counting())
            return;
        lock (_count)
            _turnIns++;
    }

    private (int Relics, int Drops, int Kills, int TurnIns) Snapshot()
    {
        lock (_count)
            return (_relics, _drops, _kills, _turnIns);
    }

    private void WriteCounts(JObject file, string key, int relics, int drops, int kills, int turnIns, bool final)
    {
        var rec = Child(Child(Child(file, "counts"), key), _clientId);
        rec["player"] = _order;
        rec["room"] = _roomLabel;
        rec["relics"] = relics;
        rec["drops"] = drops;
        rec["kills"] = kills;
        rec["turnIns"] = turnIns;
        rec["final"] = final;
        rec["class"] = _info.Class;
        rec["seat"] = _info.Seat;
        rec["roomSize"] = _info.RoomSize;
        rec["mode"] = _info.Mode;
    }

    // ------------------------------------------------------------------ results

    private sealed class PlayerRes
    {
        public int Player, Relics, Drops, Kills, TurnIns, Seat, RoomSize;
        public string Room = "", Class = "", Mode = "";
        public bool Reported, Final;
    }

    private sealed class RoomRes
    {
        public string Room = "";
        public int Players, Relics, Drops, Kills, TurnIns;
        public List<int> Members = new();
    }

    private sealed class PhaseRes
    {
        public string Key = "", Title = "";
        public int Round, Minutes, Expected, Reported, Relics, Drops, Kills, TurnIns;
        public bool Solo;
        public List<RoomRes> Rooms = new();
        public List<PlayerRes> Players = new();
    }

    /// <summary>The numbers of one phase from the shared file. A room's kills are what its players saw (the most any one of them saw: they share every kill).</summary>
    private static PhaseRes Build(JObject file, int round, Phase phase, int size, int cap, int minutes)
    {
        var key = $"r{round}|{phase.Key}";
        var res = new PhaseRes { Key = phase.Key, Title = phase.Title, Round = round, Minutes = minutes, Solo = phase.Solo, Expected = size };
        var byPlayer = new Dictionary<int, JObject>();
        foreach (var p in ((file["counts"]?[key] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()))
            if (p.Value is JObject rec && (int?)rec["player"] is { } n)
                byPlayer[n] = rec;
        for (var n = 1; n <= size; n++)
        {
            var room = phase.Solo ? $"P{n}" : Letter(RoomOf(n - 1, size, cap));
            byPlayer.TryGetValue(n, out var rec);
            res.Players.Add(new PlayerRes
            {
                Player = n, Room = room, Reported = rec != null, Final = rec?["final"]?.Value<bool>() == true,
                Class = (string?)rec?["class"] ?? "", Mode = (string?)rec?["mode"] ?? "", Seat = (int?)rec?["seat"] ?? 0, RoomSize = (int?)rec?["roomSize"] ?? 0,
                Relics = (int?)rec?["relics"] ?? 0, Drops = (int?)rec?["drops"] ?? 0, Kills = (int?)rec?["kills"] ?? 0, TurnIns = (int?)rec?["turnIns"] ?? 0,
            });
        }
        foreach (var group in res.Players.GroupBy(p => p.Room))
        {
            var reported = group.Where(p => p.Reported).ToList();
            res.Rooms.Add(new RoomRes
            {
                Room = group.Key, Members = group.Select(p => p.Player).ToList(), Players = reported.Count,
                Relics = reported.Sum(p => p.Relics), Drops = reported.Sum(p => p.Drops), TurnIns = reported.Sum(p => p.TurnIns),
                Kills = phase.Solo ? reported.Sum(p => p.Kills) : reported.Select(p => p.Kills).DefaultIfEmpty(0).Max(),
            });
        }
        res.Reported = res.Players.Count(p => p.Reported);
        res.Relics = res.Rooms.Sum(r => r.Relics);
        res.Drops = res.Rooms.Sum(r => r.Drops);
        res.TurnIns = res.Rooms.Sum(r => r.TurnIns);
        res.Kills = res.Rooms.Sum(r => r.Kills);
        return res;
    }

    private static string F(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Per(int a, int b) => b > 0 ? F((double)a / b) : "n/a";
    private static string Members(RoomRes r) => r.Members.Count == 1 ? $"P{r.Members[0]}" : $"P{r.Members.First()}-P{r.Members.Last()}";

    /// <summary>The lines of the table of a phase (Tainted: per player; boss phases: per room and per player, and the rooms against each other).</summary>
    private static List<string> PhaseLines(PhaseRes p)
    {
        var lines = new List<string> { $"[RelicTest] ===== Round {p.Round}: {p.Title} ({p.Minutes} min) =====" };
        foreach (var room in p.Rooms)
        {
            if (!p.Solo)
                lines.Add($"[RelicTest] Room {room.Room} ({Members(room)}, {room.Players} of {room.Members.Count} players reported): {room.Relics} {Relic}, {room.Kills} kills, " +
                          $"{Per(room.Relics, room.Players)} per player, {Per(room.Relics, room.Kills)} per kill, {F(room.Relics / (double)p.Minutes)} per minute");
            foreach (var pl in p.Players.Where(x => x.Room == room.Room))
                lines.Add(pl.Reported
                    ? $"[RelicTest]   P{pl.Player} (seat {pl.Seat} of {pl.RoomSize}, {pl.Mode} composition, {pl.Class}): {pl.Relics} {Relic} ({pl.Drops} drop events), {pl.Kills} kills seen, {pl.TurnIns} turn-ins{(pl.Final ? "" : " (no final report)")}"
                    : $"[RelicTest]   P{pl.Player}: no report");
        }
        lines.Add($"[RelicTest] {p.Title} total: {p.Relics} {Relic} from {p.Reported} of {p.Expected} players, {p.Kills} kills, {Per(p.Relics, p.Reported)} per player, " +
                  $"{Per(p.Relics, p.Kills)} per kill, {F(p.Relics / (double)p.Minutes)} per minute, {p.TurnIns} turn-ins.");
        if (!p.Solo && p.Rooms.Count > 1)
            lines.AddRange(RoomDifference(p.Rooms, p.Title));
        return lines;
    }

    private static IEnumerable<string> RoomDifference(List<RoomRes> rooms, string title)
    {
        var a = rooms[0];
        foreach (var b in rooms.Skip(1))
        {
            var perA = a.Players > 0 ? (double)a.Relics / a.Players : 0;
            var perB = b.Players > 0 ? (double)b.Relics / b.Players : 0;
            yield return $"[RelicTest] {title}: room {a.Room} - room {b.Room} = {a.Relics - b.Relics:+0;-0;0} {Relic} " +
                         $"({a.Players} against {b.Players} players); per player {F(perA)} against {F(perB)} = {perA - perB:+0.00;-0.00;0.00}.";
        }
    }

    private void ShowPhase(int round, Phase phase, string key, int size, int cap, int minutes)
    {
        // Wait (at most 90 s) until every client that was ready has handed in its final numbers.
        var waited = 0;
        while (!Bot.ShouldExit && waited < 90)
        {
            Refresh();
            var ready = ReadyIds(key);
            var done = (_view["counts"]?[key] as JObject)?.Properties().Where(p => p.Value["final"]?.Value<bool>() == true).Select(p => p.Name).ToHashSet() ?? new HashSet<string>();
            if (ready.All(done.Contains))
                break;
            Bot.Sleep(2000);
            waited += 2;
        }
        var result = Build(_view, round, phase, size, cap, minutes);
        foreach (var line in PhaseLines(result))
            Bot.Log(line);
        WriteResult(partial: true);
    }

    private List<PhaseRes> AllResults()
    {
        var plan = (JObject)_view["plan"]!;
        var size = (int)plan["size"]!;
        var cap = (int)plan["cap"]!;
        var minutes = (int)plan["minutes"]!;
        var rounds = (int)plan["rounds"]!;
        var list = new List<PhaseRes>();
        for (var round = 1; round <= rounds; round++)
            foreach (var phase in plan["phases"]!.Select(t => PhaseOf((string)t!)))
                if (_view["counts"]?[$"r{round}|{phase.Key}"] != null)
                    list.Add(Build(_view, round, phase, size, cap, minutes));
        return list;
    }

    /// <summary>The comparison of the farms: every phase over all rounds, the best first.</summary>
    private static List<string> SummaryLines(List<PhaseRes> results)
    {
        var lines = new List<string> { "[RelicTest] ===== Summary of the farms (best first) =====" };
        var groups = results.GroupBy(r => r.Key).Select(g =>
        {
            var minutes = g.Sum(r => r.Minutes);
            var relics = g.Sum(r => r.Relics);
            var players = g.Average(r => (double)r.Reported);
            return (Key: g.Key, Title: g.First().Title, Solo: g.First().Solo, Results: g.ToList(), Minutes: minutes, Relics: relics, Kills: g.Sum(r => r.Kills),
                    Players: players, Per10: minutes > 0 ? relics * 10.0 / minutes : 0);
        }).OrderByDescending(g => g.Per10).ToList();
        foreach (var g in groups)
            lines.Add($"[RelicTest] {g.Title}: {g.Relics} {Relic} in {g.Minutes} min = {F(g.Per10)} per 10 min for the army, " +
                      $"{(g.Players > 0 ? F(g.Per10 / g.Players) : "n/a")} per player per 10 min ({F(g.Players)} players), {Per(g.Relics, g.Kills)} per kill ({g.Kills} kills).");
        foreach (var g in groups.Where(g => !g.Solo))
        {
            var rooms = g.Results.SelectMany(r => r.Rooms).GroupBy(r => r.Room).OrderBy(r => r.Key)
                .Select(r => new RoomRes { Room = r.Key, Players = (int)Math.Round(r.Average(x => (double)x.Players)), Relics = r.Sum(x => x.Relics), Kills = r.Sum(x => x.Kills), Members = r.First().Members }).ToList();
            if (rooms.Count > 1)
                lines.AddRange(RoomDifference(rooms, g.Title));
        }
        if (results.Any(r => r.Reported < r.Expected))
            lines.Add("[RelicTest] Some players did not report in some phases: their numbers are missing from the totals above.");
        return lines;
    }

    private void FinalReport()
    {
        if (_order == 1)
        {
            // The last numbers of the other clients.
            var waited = 0;
            while (!Bot.ShouldExit && waited < 90 && !AllFinal())
            {
                Bot.Sleep(2000);
                Refresh();
                waited += 2;
            }
        }
        else
        {
            Bot.Sleep(5000);
            Refresh();
        }
        var results = AllResults();
        foreach (var line in SummaryLines(results))
            Bot.Log(line);
        if (_order == 1)
        {
            var written = WriteResult(partial: false);
            if (written != null)
                Bot.Log($"[RelicTest] The result was written to {written} (and the .md next to it).");
        }
    }

    private bool AllFinal()
    {
        var plan = _view["plan"] as JObject;
        if (plan == null)
            return true;
        var live = LiveClients(_view).Select(p => p.Name).ToHashSet();
        foreach (var counts in (_view["counts"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
            foreach (var rec in (counts.Value as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                if (live.Contains(rec.Name) && rec.Value["final"]?.Value<bool>() != true)
                    return false;
        return true;
    }

    /// <summary>The result as json and markdown next to the shared file; null when it cannot be written.</summary>
    private string? WriteResult(bool partial)
    {
        try
        {
            if (_view["plan"] is not JObject plan)
                return null;
            var results = AllResults();
            var stamp = (ParseUtc((string?)plan["createdUtc"]) ?? DateTime.UtcNow).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var directory = Path.GetDirectoryName(Path.GetFullPath(_path))!;
            var jsonPath = Path.Combine(directory, $"relic_test_result_{stamp}.json");
            var json = new JObject
            {
                ["scriptVersion"] = Version,
                ["partial"] = partial,
                ["plan"] = plan.DeepClone(),
                ["note"] = "Relic of Chaos counted from ItemDropped events inside each phase window; kills of a room are the most any of its players saw.",
                ["phases"] = new JArray(results.Select(r => JObject.FromObject(r))),
            };
            File.WriteAllText(jsonPath, json.ToString(Formatting.Indented));
            var md = new StringBuilder("# Relic of Chaos test\n\n");
            md.Append($"Army {(int)plan["size"]!}, rooms {string.Join(" + ", Split((int)plan["size"]!, (int)plan["cap"]!))}, {(int)plan["minutes"]!} min per phase, {(int)plan["rounds"]!} round(s)")
              .Append(partial ? " (not finished yet)\n\n" : "\n\n");
            foreach (var r in results)
                md.Append("```\n").Append(string.Join("\n", PhaseLines(r).Select(l => l.Replace("[RelicTest] ", "")))).Append("\n```\n\n");
            md.Append("```\n").Append(string.Join("\n", SummaryLines(results).Select(l => l.Replace("[RelicTest] ", "")))).Append("\n```\n");
            File.WriteAllText(Path.ChangeExtension(jsonPath, ".md"), md.ToString());
            return jsonPath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Bot.Log($"[RelicTest] The result file could not be written ({ex.Message}).");
            return null;
        }
    }

    // ------------------------------------------------------------------ shared file (one JSON file for the clients of this PC)

    private JObject _view = new();
    private readonly List<Action<JObject>> _pending = new();
    private readonly Stopwatch _sinceUpdate = new();
    private bool _saveWarned;

    private static JObject Child(JObject parent, string name)
    {
        if (parent[name] is not JObject child)
            parent[name] = child = new JObject();
        return child;
    }

    private static string Utc(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static DateTime? ParseUtc(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    private static bool IsLive(JObject? client) =>
        ParseUtc((string?)client?["utc"]) is { } utc && Math.Abs((DateTime.UtcNow - utc).TotalSeconds) <= ClientExpirySeconds;

    /// <summary>Renews this client's record and its running numbers once a minute.</summary>
    private void Heartbeat()
    {
        if (_started && (!_sinceUpdate.IsRunning || _sinceUpdate.Elapsed.TotalSeconds >= HeartbeatSeconds))
        {
            if (Counting())
            {
                var (relics, drops, kills, turnIns) = Snapshot();
                var key = _key;
                Update(f => WriteCounts(f, key, relics, drops, kills, turnIns, final: false));
            }
            else
                Update();
        }
    }

    private void Leave(JObject file)
    {
        var clients = Child(file, "clients");
        clients.Remove(_clientId);
    }

    /// <summary>Reads the file into this client's view without writing it (the waiting loops poll with this).</summary>
    private void Refresh()
    {
        try
        {
            WithLock(_path, () => _view = ReadFile().File);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the next poll tries again
        }
    }

    /// <summary>
    /// Applies a change under the lock: read, change, write. When the file cannot be opened the change is kept (and applied to this
    /// client's view) and goes with the next write.
    /// </summary>
    private void Update(Action<JObject>? change = null)
    {
        _sinceUpdate.Restart();
        if (change != null)
            _pending.Add(change);
        string? problem = null;
        try
        {
            if (!WithLock(_path, () =>
                {
                    var (file, text) = ReadFile();
                    Child(Child(file, "clients"), _clientId)["utc"] = Utc(DateTime.UtcNow);
                    Child(Child(file, "clients"), _clientId)["order"] = _order;
                    foreach (var pending in _pending)
                        pending(file);
                    WriteFile(file, text);
                    _view = file;
                    _pending.Clear();
                }))
                problem = "another client keeps it locked";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
        }
        if (problem != null)
        {
            change?.Invoke(_view);
            if (!_saveWarned)
                Bot.Log($"[RelicTest] The shared file was not saved now ({problem}); it goes with the next change.");
        }
        _saveWarned = problem != null;
    }

    /// <summary>Runs <paramref name="body"/> as the only client on this PC that does so for <paramref name="path"/>; false when the lock stays taken for 10 s.</summary>
    private static bool WithLock(string path, Action body)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..16];
        using var mutex = new Mutex(false, $@"Global\SkuaSim_RelicOfChaos_{id}");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10)))
                return false;
        }
        catch (AbandonedMutexException)
        {
        }
        try
        {
            body();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
        return true;
    }

    /// <summary>The file and its text. No file = a new one; a damaged file is copied aside and a new one is started.</summary>
    private (JObject File, string? Text) ReadFile()
    {
        if (!File.Exists(_path))
            return (new JObject(), null);
        var text = File.ReadAllText(_path);
        try
        {
            using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
            return (JObject.Load(reader), text);
        }
        catch (JsonException ex)
        {
            var kept = $"{_path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            File.Copy(_path, kept, overwrite: true);
            Bot.Log($"[RelicTest] The shared file is unreadable ({ex.Message}); kept as {kept}; starting a new one.");
            return (new JObject(), null);
        }
    }

    /// <summary>Replaces the file in one step when something changed.</summary>
    private void WriteFile(JObject file, string? text)
    {
        file["scriptVersion"] = Version;
        var json = file.ToString(Formatting.Indented);
        if (json == text)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var tmp = _path + ".new";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(json));
            stream.Flush(flushToDisk: true);
        }
        File.Move(tmp, _path, overwrite: true);
    }
}
