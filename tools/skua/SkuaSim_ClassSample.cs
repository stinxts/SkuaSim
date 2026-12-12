/*
name: SkuaSim Class Sample
description: Fights the test dummies in /classhall with every class you own (inventory and bank), alone in a private room, so the SkuaSim Collector can record how each class really fights. 3 minutes per phase, about 24 minutes per class with the default options: one target, a very strong target, groups of 6 and 3 targets with the class's farm rotation, how HP and mana come back, and 2 other weapons. It uses your CoreBots setup (Skua's skill rotation for the class), no gear set and no consumables. Progress is saved after every phase, so you can stop at any time and continue another day. Your character name is never written.
tags: skuasim, collector, class, sample, tool
*/
//cs_include Scripts/CoreBots.cs
using System.Diagnostics;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Core.Options;

/// <summary>
/// SkuaSim class sampler, version 3. For each class item in the inventory and bank (sorted by name) it equips the class
/// with CoreBots' real path (SoloClass/FarmClass + EquipClass) and runs these phases alone in a private /classhall room,
/// each with its own on/off option and all with the same length (<c>MinutesPerPhase</c>). The Collector plugin records the
/// fights; this script only sets up the conditions.
/// <list type="bullet">
/// <item>solo rotation: r4 (Testing Dummy, 1 target), r4h (Ultra Dummy, it hits hard), optional r4c (Boss Dummy);</item>
/// <item>farm rotation: r4e (6 Mob Dummies), r4g (3 Mini Boss Dummies), optional r4d (3 Mob) and r4f (3 Elite). A class
/// without a Farm mode in Skua's skill file gets the mode Skua itself falls back to; the progress file records it;</item>
/// <item>regeneration (see <see cref="RegenPhase"/>), one phase split over five steps: auto attack only, in combat without
/// attacking, idle, manual rest requests and Skua's "Rest packets" option;</item>
/// <item>weapons: the class fought again with the owned weapons of the lowest and the highest damage range (<c>iRng</c>).</item>
/// </list>
/// Progress is a small JSON file written atomically: one entry per "class|rank" with one object per phase, and one entry
/// per "class|rank|w&lt;ItemID&gt;". A fight phase stopped in the middle continues with the time it still misses. Files of
/// versions 1 and 2 still load: a main sample at least as long as today's phases counts as the main phase and a done
/// weapon entry counts as one of the class's weapons. The version 2 mana phase does not count as the regeneration phase
/// (most classes were at full mana in it).
/// </summary>
public class SkuaSimClassSample
{
    public const string Version = "3";
    private const string Map = "classhall";
    private const string SafeCell = "Enter";
    private const string SafePad = "Spawn";
    private const string MainKey = "main";
    private const string RegenKey = "regen";
    private const string Stopped = "script stopped", CapReached = "time cap reached";
    private const int RegenSteps = 5;
    /// <summary>Equip, cell and rotation changes and room joins per class, for the time estimate only.</summary>
    private const int OverheadSeconds = 45;
    /// <summary>Equip, weapon read and cell change per weapon, for the time estimate only.</summary>
    private const int WeaponOverheadSeconds = 10;
    /// <summary>Usual time of the spend steps per class, for the time estimate only, and the most they may fight.</summary>
    private const int SpendEstimateSeconds = 25, SpendMaxSeconds = 60;
    /// <summary>Usual dead time of the Ultra Dummy phase (it kills most classes again and again), for the time estimate only.</summary>
    private const int UltraDeadSeconds = 90;
    /// <summary>A phase that reached its time cap because the class keeps dying counts as done: a repeat ends the same way.</summary>
    private const int DeathsExcuseCap = 3;
    /// <summary>A phase that ran into its time cap this often counts as done, so it is not repeated by every run.</summary>
    private const int MaxCapTries = 2;
    /// <summary>The spend step aims below these shares of the pools, and stops the rotation under <see cref="LeaveHpBelow"/>.</summary>
    private const double SpendMpBelow = 0.6, SpendHpBelow = 0.8, LeaveHpBelow = 0.5;
    /// <summary>A resource above this share counts as full: a step that measures its return needs a spend step first.</summary>
    private const double NearlyFull = 0.95;

    private static IScriptInterface Bot => IScriptInterface.Instance;
    private static CoreBots Core => CoreBots.Instance;

    // Not version 2's storage name: Skua keeps saved option values by name, and the old ones would hide the new defaults.
    public string OptionsStorage = "SkuaSimClassSample3";
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<int>("MinutesPerPhase", "Minutes per phase", "Length of every phase below. With 3 minutes and the default phases a class takes about 24 minutes. You can stop at any time: the next run continues where this one stopped.", 3),
        new Option<bool>("MainPhase", "1 target", "One phase: solo rotation against the Testing Dummy.", true),
        new Option<bool>("UltraPhase", "Ultra Dummy", "One phase: solo rotation against the Ultra Dummy, which hits very hard (dying there is normal).", true),
        new Option<bool>("FarmPhase", "6 targets", "One phase: farm rotation against 6 Mob Dummies.", true),
        new Option<bool>("MiniBossPhase", "3 strong targets", "One phase: farm rotation against 3 Mini Boss Dummies.", true),
        new Option<bool>("RegenPhase", "HP and mana return", "One phase split in 5 steps: auto attack only, in combat without attacking, idle, resting by request, resting with Skua's Rest packets option.", true),
        new Option<bool>("WeaponPass", "Other weapons", "One phase per weapon: solo rotation with your weapons of the lowest and highest damage range.", true),
        new Option<int>("WeaponPassMaxWeapons", "Other weapons: per class", "At most this many weapons per class.", 2),
        new Option<string>("WeaponPassWeapons", "Other weapons: names", "Optional: weapon names separated by commas (empty = chosen by damage range).", ""),
        new Option<bool>("WeaponPassFromBank", "Other weapons: use the bank", "Also look at bank weapons: each is taken out once to read its damage range and banked again.", true),
        new Option<int>("WeaponPassBankScan", "Other weapons: bank weapons to check", "At most this many bank weapons are checked (only once, about 5 s each; needs 2 free inventory slots).", 20),
        new Option<bool>("BossPhase", "Extra: Boss Dummy", "Off by default. One phase: solo rotation against the Boss Dummy.", false),
        new Option<bool>("MobPhase", "Extra: 3 weak targets", "Off by default. One phase: farm rotation against 3 Mob Dummies.", false),
        new Option<bool>("ElitePhase", "Extra: 3 Elite Dummies", "Off by default. One phase: farm rotation against 3 Elite Dummies.", false),
        new Option<int>("PhaseExtraSeconds", "Waiting limit per phase (s)", "Time spent dead, waiting for dummies or changing rooms does not count as phase time. This is the most of it a phase may add.", 120),
        new Option<string>("ProgressPath", "Progress file",
            "Where progress is saved; %VARIABLES% are expanded (empty = VibeSkua\\SkuaSim\\class_sample_progress.json).", ""),
        new Option<bool>("ResetProgress", "Start over", "Forget saved progress and sample every class again.", false),
        CoreBots.Instance.SkipOptions,
    };

    /// <summary>
    /// The fight phases in running order. Cells, dummies and pads are the ones the Collector captured for /classhall; no
    /// pad was captured for r4f, so it uses the one of its sibling cells (Skua corrects a wrong pad).
    /// </summary>
    private static readonly FightPhase[] AllPhases =
    {
        new(MainKey, "MainPhase", "1 target", "r4", "Left", ClassType.Solo),
        new("ultra", "UltraPhase", "Ultra Dummy", "r4h", "Right", ClassType.Solo),
        new("boss", "BossPhase", "Boss Dummy", "r4c", "Right", ClassType.Solo),
        new("farm6", "FarmPhase", "6 targets", "r4e", "Right", ClassType.Farm),
        new("farm3", "MobPhase", "3 weak targets", "r4d", "Right", ClassType.Farm),
        new("elite3", "ElitePhase", "3 Elite Dummies", "r4f", "Right", ClassType.Farm),
        new("miniboss3", "MiniBossPhase", "3 strong targets", "r4g", "Right", ClassType.Farm),
    };

    private sealed record FightPhase(string Key, string Option, string Label, string Cell, string Pad, ClassType Type);

    /// <summary>The single-target room, also used for the weapons and for the steps that need a dummy with light hits.</summary>
    private static FightPhase MainRoom => AllPhases[0];
    /// <summary>Where the spend step loses HP and mana: three dummies that hit back, but not deadly ones.</summary>
    private static FightPhase SpendRoom => AllPhases[^1];

    /// <summary>An owned weapon for the weapon pass; <see cref="Range"/> is the client's <c>iRng</c> (null = not sent).</summary>
    private sealed record WeaponChoice(int Id, string Name, int? Range);

    /// <summary>The clocks of one phase or step: time that counts, real time and deaths.</summary>
    private sealed class PhaseRun
    {
        public readonly Stopwatch Clock = new Stopwatch();
        public readonly Stopwatch Wall = Stopwatch.StartNew();
        public int Deaths;
        public bool WasAlive = true;
        /// <summary>Seconds already done by earlier, stopped runs of the same phase.</summary>
        public int Before;
        public int Seconds => Before + (int)Clock.Elapsed.TotalSeconds;
    }

    /// <summary>What the spend step learned about the class: a goal it could not reach is not tried again.</summary>
    private sealed class SpendState
    {
        public bool MpHopeless, HpHopeless;
        public double SecondsLeft = SpendMaxSeconds;
    }

    private readonly Random _rng = new();
    private string _progressPath = "";
    private JObject _progress = new();
    private readonly List<FightPhase> _phases = new();
    private readonly List<int> _fromBank = new();
    private List<WeaponChoice> _weapons = new();
    private InventoryItem? _baseWeapon;
    private bool _weaponsNamed;
    private bool _regen, _weaponPass;
    private int _phaseSeconds, _weaponMax, _extraSeconds;

    // ------------------------------------------------------------------ start, stop, class loop

    public void ScriptMain(IScriptInterface bot)
    {
        var originalClass = Bot.Player.CurrentClass?.Name;
        var restPackets = Bot.Options.RestPackets; // before SetOptions, which overwrites it
        Core.SetOptions();
        // Subscribed after CoreBots' own handler, so on a stop it runs after CoreBots has reset the options.
        bool RestoreRestPackets(Exception? _)
        {
            Bot.Events.ScriptStopping -= RestoreRestPackets;
            Bot.Options.RestPackets = restPackets;
            return true;
        }
        Bot.Events.ScriptStopping += RestoreRestPackets;
        _baseWeapon = Bot.Inventory.Items.FirstOrDefault(i => i.Equipped && IsWeapon(i));
        try
        {
            Run();
        }
        finally
        {
            // On a stop, CoreBots' ScriptStopping handler (StopBotEvent) runs SetOptions(false) and StopBot, which
            // puts back the gear worn before SetOptions(); nothing more is sent from here. Weapons still out of the
            // bank are listed in the progress file and banked by the next run.
            if (!Bot.ShouldExit)
            {
                Cleanup(originalClass);
                Bot.Options.RestPackets = restPackets;
            }
        }
    }

    private void Cleanup(string? originalClass)
    {
        LeaveCombat();
        // Put the class worn before the run back on, so the last sampled class is no longer worn and can be banked.
        if (!string.IsNullOrEmpty(originalClass) && Bot.Player.CurrentClass?.Name != originalClass)
            Core.Equip(originalClass);
        EquipBaseWeapon();
        ReturnToBank();
        ReturnWeaponsToBank();
        Core.SetOptions(false);
    }

    private void Run()
    {
        var config = Bot.Config!;
        _phaseSeconds = Math.Max(1, config.Get<int>("MinutesPerPhase")) * 60;
        _phases.AddRange(AllPhases.Where(p => config.Get<bool>(p.Option)));
        _regen = config.Get<bool>("RegenPhase");
        _weaponPass = config.Get<bool>("WeaponPass");
        _weaponMax = Math.Max(1, config.Get<int>("WeaponPassMaxWeapons"));
        _extraSeconds = Math.Max(10, config.Get<int>("PhaseExtraSeconds"));
        _progressPath = Environment.ExpandEnvironmentVariables((config.Get<string>("ProgressPath") ?? "").Trim());
        if (_progressPath.Length == 0)
            _progressPath = Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim", "class_sample_progress.json");
        LoadProgress(config.Get<bool>("ResetProgress"));
        Bot.Options.RestPackets = false; // only the last regeneration step turns it on

        Core.SoloGearOn = false;   // the class only: no gear set from CBO
        Core.FarmGearOn = false;
        Core.SoloUseMode = ClassUseMode.Base;
        Core.FarmUseMode = ClassUseMode.Farm;

        var classes = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => i.Category == ItemCategory.Class && !i.Temp)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ID)
            .ToList();
        bool Playable(InventoryItem i) => !i.Upgrade || Bot.Player.IsMember;

        // The weapons are only chosen (and the bank only looked through) when some class still misses one.
        if (_weaponPass && classes.Any(c => Playable(c) && WeaponsDone(c.Name, RankFromClassPoints(c.Quantity)) < _weaponMax))
            _weapons = ChooseWeapons(config.Get<string>("WeaponPassWeapons") ?? "",
                config.Get<bool>("WeaponPassFromBank") ? Math.Max(0, config.Get<int>("WeaponPassBankScan")) : 0);
        LogEstimate(classes.Where(Playable).ToList(), classes.Count);

        foreach (var item in classes)
        {
            if (Bot.ShouldExit)
                return;
            SampleClass(item, Playable(item));
        }
        Bot.Log("[ClassSample] All classes sampled.");
    }

    /// <summary>Logs the expected time: of one class with every phase, and of everything that is still missing.</summary>
    private void LogEstimate(List<InventoryItem> playable, int found)
    {
        int Fights(IEnumerable<(FightPhase Phase, int Done)> phases) =>
            phases.Sum(p => _phaseSeconds - p.Done + (p.Phase.Key == "ultra" ? Math.Min(UltraDeadSeconds, _extraSeconds) : 0));
        int Seconds(int fights, bool regen, int weapons) =>
            OverheadSeconds + fights + (regen ? _phaseSeconds + SpendEstimateSeconds : 0) + weapons * (_phaseSeconds + WeaponOverheadSeconds);
        var full = Seconds(Fights(_phases.Select(p => (p, 0))), _regen, _weapons.Count);
        double total = 0;
        var todo = 0;
        foreach (var item in playable)
        {
            var rank = RankFromClassPoints(item.Quantity);
            if (!NeedsWork(item.Name, rank))
                continue;
            todo++;
            total += Seconds(Fights(_phases.Where(p => !IsPhaseDone(item.Name, rank, p.Key)).Select(p => (p, SecondsDone(PhaseRecord(item.Name, rank, p.Key))))),
                _regen && !IsPhaseDone(item.Name, rank, RegenKey), WeaponsLeft(item.Name, rank).Count);
        }
        Bot.Log($"[ClassSample] {found} classes found, {todo} to do; {_phaseSeconds / 60} min per phase, about {Math.Ceiling(full / 60.0):0} min per class, " +
                $"about {Math.Ceiling(total / 60):0} min ({total / 3600:0.0} h) in total. Stop any time: the next run continues. Progress: {_progressPath}");
    }

    private void SampleClass(InventoryItem item, bool playable)
    {
        ReturnToBank();
        var name = item.Name;
        var cpRank = RankFromClassPoints(item.Quantity);
        if (!NeedsWork(name, cpRank))
        {
            Bot.Log($"[ClassSample] {name} (rank {cpRank}) already done, skipped.");
            return;
        }
        if (!playable)
        {
            Skip(name, cpRank, "member-only class, not a member");
            return;
        }

        // Take the class out of the bank ourselves, so a full inventory is a reason instead of a CoreBots loop.
        if (!Bot.Inventory.Contains(item.ID))
        {
            if (Bot.Inventory.FreeSlots < 1)
            {
                Skip(name, cpRank, "inventory full, class is in the bank");
                return;
            }
            Core.Unbank(item.ID);
            if (!Bot.Inventory.Contains(item.ID))
            {
                Skip(name, cpRank, "could not take the class out of the bank");
                return;
            }
            _fromBank.Add(item.ID);
        }

        EnsureSoloRoom();
        LeaveCombat();
        EquipBaseWeapon();
        StartRotation(name, ClassType.Solo);
        if (Bot.ShouldExit)
            return;
        if (!string.Equals(Bot.Player.CurrentClass?.Name, name, StringComparison.OrdinalIgnoreCase))
        {
            Skip(name, cpRank, "equip failed");
            return;
        }
        var rank = Bot.Player.CurrentClassRank;
        if (rank != cpRank && !NeedsWork(name, rank))
        {
            Bot.Log($"[ClassSample] {name} (rank {rank}) already done, skipped.");
            return;
        }
        Bot.Sleep(3000); // the Collector reads the equipped class and weapon in a 2 s window

        foreach (var phase in _phases)
        {
            if (Bot.ShouldExit)
                return;
            if (!IsPhaseDone(name, rank, phase.Key))
                RunFightPhase(name, rank, phase);
        }
        if (_regen && !Bot.ShouldExit && !IsPhaseDone(name, rank, RegenKey))
            RegenPhase(name, rank);
        if (_weaponPass && !Bot.ShouldExit)
            WeaponPass(name, rank);
        LeaveCombat();
    }

    /// <summary>
    /// Wears the class and starts Skua's rotation for it, through CoreBots as any script does (EquipClass → Skua's
    /// AdvancedSkills, which falls back to the class's first listed mode when the asked one is missing).
    /// </summary>
    private static void StartRotation(string name, ClassType type)
    {
        if (type == ClassType.Farm)
            Core.FarmClass = name;
        else
            Core.SoloClass = name;
        Core.EquipClass(type);
    }

    // ------------------------------------------------------------------ fights

    private void RunFightPhase(string name, int rank, FightPhase phase)
    {
        StartRotation(name, phase.Type);
        var (requested, used) = RotationMode(name, phase.Type);
        var run = new PhaseRun { Before = SecondsDone(PhaseRecord(name, rank, phase.Key)) };
        Bot.Log($"[ClassSample] {name} (rank {rank}): {phase.Label}, {_phaseSeconds - run.Before} s, {used} rotation.");
        var record = new JObject { ["cell"] = phase.Cell, ["modeRequested"] = requested, ["modeUsed"] = used };
        var start = DateTime.UtcNow;
        try
        {
            Fight(run, phase, _phaseSeconds - run.Before);
        }
        finally
        {
            // Also runs when a stop cancels the script in the middle (Skua cancels a Sleep): saved as partial.
            run.Clock.Stop();
            SavePhase(name, rank, phase.Key, phase.Label, record, run, start, FightResult(run));
        }
    }

    private (string Status, string? Reason) FightResult(PhaseRun run) =>
        run.Before + run.Clock.Elapsed.TotalSeconds >= _phaseSeconds ? ("done", null)
        : Bot.ShouldExit ? ("partial", Stopped)
        : run.Deaths >= DeathsExcuseCap ? ("done", $"{CapReached} after {run.Deaths} deaths")
        : ("partial", CapReached);

    /// <summary>
    /// Fights the dummies of <paramref name="room"/> until the fighting time, the time cap, <paramref name="stopWhen"/> or
    /// a stop. Only time alive, alone in the room, in the cell and with a dummy alive counts.
    /// </summary>
    private void Fight(PhaseRun run, FightPhase room, double seconds, Func<bool>? stopWhen = null)
    {
        var active = TimeSpan.FromSeconds(seconds);
        var cap = TimeSpan.FromSeconds(seconds + _extraSeconds);
        while (!Bot.ShouldExit && run.Clock.Elapsed < active && run.Wall.Elapsed < cap && (stopWhen == null || !stopWhen()))
        {
            if (!Ready(run, room.Cell, room.Pad))
                continue;
            if (!Bot.Player.HasTarget && !AttackAny())
            {
                run.Clock.Stop(); // every dummy is dead: wait for the respawn
                Bot.Sleep(250);
                continue;
            }
            run.Clock.Start();
            Bot.Sleep(250);
        }
        run.Clock.Stop();
    }

    /// <summary>Attacks the first living dummy of the cell; false when there is none.</summary>
    private static bool AttackAny()
    {
        var target = Bot.Monsters.CurrentAvailableMonsters.OrderBy(m => m.MapID).FirstOrDefault();
        if (target == null)
            return false;
        Bot.Combat.Attack(target.MapID);
        return true;
    }

    /// <summary>
    /// Whether the player is alive, alone in /classhall and in the cell. When not, stops the clock, does one step towards
    /// it and returns false.
    /// </summary>
    private bool Ready(PhaseRun run, string cell, string pad)
    {
        if (!Bot.Player.Alive)
        {
            run.Clock.Stop();
            if (run.WasAlive)
                run.Deaths++;
            run.WasAlive = false;
            Bot.Sleep(500);
            return false;
        }
        run.WasAlive = true;
        if (!IsAlone())
        {
            run.Clock.Stop();
            EnsureSoloRoom();
            Bot.Sleep(250);
            return false;
        }
        if (!string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase))
        {
            run.Clock.Stop();
            Bot.Combat.CancelTarget();
            Bot.Map.Jump(cell, pad);
            Bot.Sleep(500);
            return false;
        }
        return true;
    }

    /// <summary>
    /// Stops the skills, goes to the map's entry cell (no dummies) and waits until the fight is over, at most 10 s.
    /// CoreBots' JumpWait remembers its last jump and does nothing when asked for the same cell again, after which its
    /// equip waits about 2 minutes in front of the dummy; leaving first avoids that.
    /// </summary>
    private static void LeaveCombat()
    {
        Bot.Skills.Stop();
        for (var i = 0; i < 60 && !Bot.Player.Alive && !Bot.ShouldExit; i++)
            Bot.Sleep(500);
        JumpToSafety();
    }

    private static void JumpToSafety()
    {
        Bot.Combat.CancelTarget();
        if (!string.Equals(Bot.Player.Cell, SafeCell, StringComparison.OrdinalIgnoreCase))
            Bot.Map.Jump(SafeCell, SafePad);
        for (var i = 0; i < 40 && Bot.Player.InCombat && !Bot.ShouldExit; i++)
            Bot.Sleep(250);
    }

    private static bool IsAlone() =>
        string.Equals(Bot.Map.Name, Map, StringComparison.OrdinalIgnoreCase) && Bot.Map.PlayerCount <= 1;

    /// <summary>
    /// Keeps the current private room while nobody else is in it, else joins a new one (random number, up to 10 tries).
    /// Skua's Map.Join does nothing when the map is already loaded, so a room change inside /classhall sends the join
    /// request directly and checks the room number. The skills are left as they are.
    /// </summary>
    private void EnsureSoloRoom()
    {
        for (var i = 0; i < 10 && !Bot.ShouldExit; i++)
        {
            if (IsAlone())
                return;
            var room = _rng.Next(100000, 1000000);
            Core.PrivateRoomNumber = room;
            if (!string.Equals(Bot.Map.Name, Map, StringComparison.OrdinalIgnoreCase))
                Core.Join($"{Map}-{room}", SafeCell, SafePad, ignoreCheck: true);
            else
            {
                JumpToSafety();
                Bot.Wait.ForActionCooldown(GameActions.Transfer);
                Bot.Map.JoinPacket($"{Map}-{room}", SafeCell, SafePad);
                for (var w = 0; w < 40 && (Bot.Map.RoomNumber != room || !Bot.Map.Loaded) && !Bot.ShouldExit; w++)
                    Bot.Sleep(250);
                Bot.Sleep(1000);
            }
            if (IsAlone())
            {
                Bot.Log($"[ClassSample] Joined {Map}-{Bot.Map.RoomNumber}.");
                return;
            }
        }
        if (!Bot.ShouldExit)
            Bot.Log("[ClassSample] Could not find an empty /classhall room after 10 tries.");
    }

    // ------------------------------------------------------------------ HP and mana return

    /// <summary>
    /// How HP and mana come back, one condition at a time, for the Collector's HP and mana timeline; the phase's time is
    /// split evenly over (1) auto attack only; (2) in combat without attacking; (3) out of combat; (4) out of combat with a
    /// rest request every 5 s; (5) out of combat with Skua's "Rest packets" option on. At full HP and mana nothing can
    /// come back, so before a step that would start full the spend step fights in <see cref="SpendRoom"/> (extra time,
    /// limited). The start and end of each step are recorded, with whether each resource really was below its maximum.
    /// </summary>
    private void RegenPhase(string name, int rank)
    {
        var seconds = _phaseSeconds / RegenSteps;
        Bot.Log($"[ClassSample] {name} (rank {rank}): HP and mana return, {RegenSteps} steps of {seconds} s.");
        var steps = new JObject();
        var record = new JObject { ["stepSeconds"] = seconds, ["steps"] = steps };
        var run = new PhaseRun();
        var start = DateTime.UtcNow;
        var spend = new SpendState();
        var finished = false;
        try
        {
            Spend(name, spend, SpendMpBelow, SpendHpBelow);
            Bot.Skills.Stop();
            RegenStep(run, steps, "autoOnly", MainRoom.Cell, MainRoom.Pad, seconds, untilFull: false, () => Bot.Player.HasTarget || AttackAny());

            var attacks = 0;
            RegenStep(run, steps, "combatNoAttack", MainRoom.Cell, MainRoom.Pad, seconds, untilFull: false, () =>
            {
                if (!Bot.Player.InCombat)
                {
                    // One attack starts (or restarts) the fight; the dummy's hits keep it going.
                    if (!AttackAny())
                        return false;
                    attacks++;
                    for (var i = 0; i < 8 && !Bot.Player.InCombat; i++)
                        Bot.Sleep(250);
                }
                Bot.Combat.CancelAutoAttack();
                if (Bot.Player.HasTarget)
                    Bot.Combat.CancelTarget();
                return Bot.Player.InCombat;
            });
            steps["combatNoAttack"]!["attacks"] = attacks;

            Spend(name, spend, NearlyFull, NearlyFull);
            LeaveCombat();
            RegenStep(run, steps, "idle", SafeCell, SafePad, seconds, untilFull: true, OutOfCombat);

            Spend(name, spend, NearlyFull, NearlyFull);
            LeaveCombat();
            var rests = 0;
            var sinceRest = new Stopwatch();
            RegenStep(run, steps, "manualRest", SafeCell, SafePad, seconds, untilFull: true, () =>
            {
                if (!OutOfCombat())
                    return false;
                if (!sinceRest.IsRunning || sinceRest.Elapsed.TotalSeconds >= 5)
                {
                    Bot.Player.Rest();
                    rests++;
                    sinceRest.Restart();
                }
                return true;
            });
            steps["manualRest"]!["restRequests"] = rests;

            Spend(name, spend, NearlyFull, NearlyFull);
            LeaveCombat();
            Bot.Options.RestPackets = true;
            RegenStep(run, steps, "restPackets", SafeCell, SafePad, seconds, untilFull: true, OutOfCombat);
            finished = !Bot.ShouldExit;
        }
        finally
        {
            Bot.Options.RestPackets = false;
            run.Clock.Stop();
            var capped = steps.Properties().Any(p => (string?)p.Value["end"] == "cap");
            SavePhase(name, rank, RegenKey, "HP and mana return", record, run, start,
                !finished ? ("partial", Stopped) : capped ? ("partial", CapReached) : ("done", null));
        }
    }

    private static bool OutOfCombat()
    {
        if (Bot.Player.HasTarget)
            Bot.Combat.CancelTarget();
        return !Bot.Player.InCombat;
    }

    /// <summary>
    /// One measured step: <paramref name="tick"/> keeps the condition and says whether the time counts. With
    /// <paramref name="untilFull"/> the step ends 3 s after HP and mana are full (nothing more to see).
    /// </summary>
    private void RegenStep(PhaseRun total, JObject steps, string key, string cell, string pad, int seconds, bool untilFull, Func<bool> tick)
    {
        var run = new PhaseRun();
        var cap = TimeSpan.FromSeconds(seconds + _extraSeconds);
        while (!Bot.ShouldExit && run.Wall.Elapsed < cap && !Ready(run, cell, pad)) { }
        int hp = Bot.Player.Health, mp = Bot.Player.Mana, maxHp = Bot.Player.MaxHealth, maxMp = Bot.Player.MaxMana;
        var step = new JObject
        {
            ["hpStart"] = hp, ["mpStart"] = mp, ["hpMax"] = maxHp, ["mpMax"] = maxMp,
            ["hpBelowMax"] = hp < maxHp, ["mpBelowMax"] = mp < maxMp, ["end"] = "stopped"
        };
        steps[key] = step;
        var full = new Stopwatch();
        var end = "time";
        while (!Bot.ShouldExit && run.Clock.Elapsed.TotalSeconds < seconds)
        {
            if (run.Wall.Elapsed >= cap)
            {
                end = "cap";
                break;
            }
            if (!Ready(run, cell, pad))
                continue;
            if (!tick())
            {
                run.Clock.Stop();
                Bot.Sleep(250);
                continue;
            }
            run.Clock.Start();
            if (untilFull && Bot.Player.Health >= Bot.Player.MaxHealth && Bot.Player.Mana >= Bot.Player.MaxMana)
            {
                full.Start();
                if (full.Elapsed.TotalSeconds >= 3)
                {
                    end = "full";
                    break;
                }
            }
            else
                full.Reset();
            Bot.Sleep(250);
        }
        run.Clock.Stop();
        total.Deaths += run.Deaths;
        if (!Bot.ShouldExit)
            step["end"] = end;
        step["seconds"] = run.Seconds;
        step["deaths"] = run.Deaths;
        step["hpEnd"] = Bot.Player.Health;
        step["mpEnd"] = Bot.Player.Mana;
    }

    /// <summary>
    /// Brings mana (by fighting with the farm rotation) and then HP (skills stopped, still being hit) below the given
    /// shares. Does nothing for a resource already below its share, or one this class could not get down before (a class
    /// that refunds its mana or heals itself). Limited per class; the rotation stops when HP gets low.
    /// </summary>
    private void Spend(string name, SpendState state, double mpBelow, double hpBelow)
    {
        bool MpLow(double share) => Bot.Player.Mana < Math.Max(1, Bot.Player.MaxMana) * share;
        bool HpLow(double share) => Bot.Player.Health < Math.Max(1, Bot.Player.MaxHealth) * share;
        if (!Bot.ShouldExit && state.SecondsLeft >= 3 && !state.MpHopeless && !MpLow(mpBelow))
        {
            StartRotation(name, ClassType.Farm);
            var run = new PhaseRun();
            Fight(run, SpendRoom, Math.Min(15, state.SecondsLeft), () => run.Deaths > 0 || MpLow(SpendMpBelow) || HpLow(LeaveHpBelow));
            state.SecondsLeft -= run.Clock.Elapsed.TotalSeconds;
            state.MpHopeless = !MpLow(NearlyFull);
        }
        Bot.Skills.Stop();
        if (!Bot.ShouldExit && state.SecondsLeft >= 3 && !state.HpHopeless && !HpLow(hpBelow))
        {
            var run = new PhaseRun();
            Fight(run, SpendRoom, Math.Min(15, state.SecondsLeft), () => run.Deaths > 0 || HpLow(SpendHpBelow));
            state.SecondsLeft -= run.Clock.Elapsed.TotalSeconds;
            state.HpHopeless = !HpLow(NearlyFull);
        }
    }

    // ------------------------------------------------------------------ weapons

    /// <summary>The class fought again with each chosen weapon, in the single-target room with the solo rotation.</summary>
    private void WeaponPass(string name, int rank)
    {
        var (requested, used) = RotationMode(name, ClassType.Solo);
        foreach (var weapon in WeaponsLeft(name, rank))
        {
            if (Bot.ShouldExit)
                return;
            var start = DateTime.UtcNow;
            var before = SecondsDone(Entries[WeaponKey(name, rank, weapon.Id)]);
            var record = new JObject
            {
                ["weaponId"] = weapon.Id, ["weaponName"] = weapon.Name, ["weaponRange"] = weapon.Range, ["cell"] = MainRoom.Cell,
                ["modeRequested"] = requested, ["modeUsed"] = used
            };
            LeaveCombat();
            if (!Bot.Inventory.Contains(weapon.Id))
            {
                var banked = Bot.Bank.Items.FirstOrDefault(i => i.ID == weapon.Id);
                if (banked == null || !TakeWeaponFromBank(banked))
                {
                    SaveWeapon(name, rank, weapon, record, new PhaseRun { Before = before }, start, ("skipped", "weapon not in the inventory"));
                    continue;
                }
            }
            Core.Equip(weapon.Id);
            if (!Bot.Inventory.Items.Any(i => i.ID == weapon.Id && i.Equipped))
            {
                SaveWeapon(name, rank, weapon, record, new PhaseRun { Before = before }, start, ("skipped", "weapon equip failed"));
                continue;
            }
            StartRotation(name, ClassType.Solo);
            Bot.Sleep(3000); // the Collector reads the equipped weapon in a 2 s window
            Bot.Log($"[ClassSample] {name} (rank {rank}): weapon {weapon.Name} (range {RangeText(weapon)}), {_phaseSeconds - before} s.");
            var run = new PhaseRun { Before = before };
            try
            {
                Fight(run, MainRoom, _phaseSeconds - before);
            }
            finally
            {
                run.Clock.Stop();
                SaveWeapon(name, rank, weapon, record, run, start, FightResult(run));
            }
        }
    }

    private static string RangeText(WeaponChoice weapon) => weapon.Range?.ToString() ?? "unknown";

    /// <summary>The weapons the class still has to fight with: none once it has its number of done weapons.</summary>
    private List<WeaponChoice> WeaponsLeft(string name, int rank)
    {
        var left = _weapons.Where(w => !IsDone(Entries[WeaponKey(name, rank, w.Id)])).ToList();
        return _weaponsNamed ? left : left.Take(Math.Max(0, _weaponMax - WeaponsDone(name, rank))).ToList();
    }

    private int WeaponsDone(string name, int rank) =>
        Entries.Properties().Count(p => p.Name.StartsWith($"{Key(name, rank)}|w", StringComparison.Ordinal) && IsDone(p.Value));

    private static bool IsWeapon(InventoryItem item) =>
        string.Equals(item.ItemGroup, "Weapon", StringComparison.OrdinalIgnoreCase);

    private static bool Usable(InventoryItem i) => IsWeapon(i) && !i.Temp && (!i.Upgrade || Bot.Player.IsMember);

    /// <summary>
    /// The weapons of the pass: the ones named in <paramref name="names"/>, else the lowest and the highest damage range
    /// (<c>iRng</c> of the client's item object <c>world.myAvatar.items</c>, read only; the lowest ItemID of each value)
    /// and then, if more are allowed, the ones between. The range of the weapon worn now is left out: the main phase
    /// already used it. The client only knows the range of inventory items, so up to <paramref name="bankScan"/> bank
    /// weapons are taken out one at a time, read and banked again; the ranges are kept in the progress file, so a weapon
    /// is checked once. Weapons the character cannot use (member-only without membership) are left out.
    /// </summary>
    private List<WeaponChoice> ChooseWeapons(string names, int bankScan)
    {
        var baseId = _baseWeapon?.ID ?? 0;
        var owned = Bot.Inventory.Items.Where(Usable).ToList();
        var banked = bankScan > 0 ? Bot.Bank.Items.Where(Usable).OrderBy(i => i.ID).ToList() : new List<InventoryItem>();
        var ranges = ReadWeaponRanges();
        var wanted = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _weaponsNamed = wanted.Length > 0;
        WeaponChoice Choice(InventoryItem i) => new(i.ID, i.Name, ranges.TryGetValue(i.ID, out var r) ? r : KnownRange(i.ID));
        var chosen = new List<WeaponChoice>();
        if (_weaponsNamed)
        {
            foreach (var n in wanted)
            {
                var item = owned.Concat(banked).FirstOrDefault(i => string.Equals(i.Name, n, StringComparison.OrdinalIgnoreCase));
                if (item == null)
                    Bot.Log($"[ClassSample] Weapon \"{n}\" is not a usable weapon in the inventory{(bankScan > 0 ? " or the bank" : "")}; left out.");
                else if (item.ID != baseId && chosen.All(c => c.Id != item.ID))
                    chosen.Add(Choice(item));
            }
        }
        else
        {
            if (owned.Count > 0 && ranges.Count == 0)
                Bot.Log("[ClassSample] The client's items carry no weapon range (iRng): write weapon names in \"Other weapons: names\" to use them.");
            else
                ScanBank(banked, bankScan);
            int? baseRange = ranges.TryGetValue(baseId, out var br) ? br : null;
            var byRange = owned.Concat(banked).Select(Choice)
                .Where(w => w.Id != baseId && w.Range != null && w.Range != baseRange)
                .GroupBy(w => w.Range!.Value).OrderBy(g => g.Key)
                .Select(g => g.OrderBy(w => w.Id).First()).ToList();
            if (byRange.Count > 0)
                chosen.Add(byRange[0]);
            if (byRange.Count > 1)
                chosen.Add(byRange[^1]);
            chosen.AddRange(byRange.Skip(1).SkipLast(1));
        }
        chosen = chosen.Take(_weaponMax).ToList();
        Bot.Log($"[ClassSample] Other weapons: {chosen.Count}{(chosen.Count == 0 ? "" : " (" + string.Join("; ", chosen.Select(c => $"{c.Name}, range {RangeText(c)}")) + ")")}.");
        return chosen;
    }

    /// <summary>Reads the range of bank weapons not checked yet; -1 = the client gave no range for it.</summary>
    private void ScanBank(List<InventoryItem> banked, int limit)
    {
        var left = banked.Where(i => KnownRanges[i.ID.ToString()] == null).ToList();
        left = left.Take(Math.Max(0, limit - (banked.Count - left.Count))).ToList();
        if (left.Count == 0)
            return;
        LeaveCombat();
        Bot.Log($"[ClassSample] Checking the damage range of {left.Count} bank weapon(s); this is done only once.");
        var done = 0;
        foreach (var item in left)
        {
            if (Bot.ShouldExit)
                return;
            if (Bot.Inventory.FreeSlots < 2)
            {
                Bot.Log("[ClassSample] Fewer than 2 free inventory slots: no more bank weapons checked.");
                break;
            }
            if (!TakeWeaponFromBank(item))
                continue;
            KnownRanges[item.ID.ToString()] = ReadWeaponRanges().TryGetValue(item.ID, out var range) ? range : -1;
            BankWeapon(item.ID); // also writes the progress file
            done++;
        }
        Bot.Log($"[ClassSample] Checked {done} bank weapon(s).");
    }

    private JObject KnownRanges => Section("weaponRanges");

    private int? KnownRange(int id) => (int?)KnownRanges[id.ToString()] is int range && range >= 0 ? range : null;

    /// <summary>ItemID → <c>iRng</c> of the owned items, from the client object Skua's Inventory.Items is bound to.</summary>
    private static Dictionary<int, int> ReadWeaponRanges()
    {
        var ranges = new Dictionary<int, int>();
        try
        {
            var raw = Bot.Flash.GetGameObject("world.myAvatar.items");
            if (string.IsNullOrWhiteSpace(raw) || !raw.TrimStart().StartsWith('['))
                return ranges;
            foreach (var obj in JArray.Parse(raw).OfType<JObject>())
            {
                var id = (int?)obj["ItemID"] ?? 0;
                if (id > 0 && obj["iRng"] is { Type: JTokenType.Integer or JTokenType.Float or JTokenType.String } rng &&
                    int.TryParse(rng.ToString(), out var value))
                    ranges[id] = value;
            }
        }
        catch (Exception ex)
        {
            Bot.Log($"[ClassSample] Could not read the weapon ranges ({ex.Message}).");
        }
        return ranges;
    }

    /// <summary>The weapons this script took out of the bank (by ItemID), saved so a stopped run's are banked by the next one.</summary>
    private JObject WeaponsOut => Section("weaponsOutOfBank");

    /// <summary>Takes a weapon out of the bank and remembers it so it is banked again at the end.</summary>
    private bool TakeWeaponFromBank(InventoryItem item)
    {
        if (Bot.Inventory.FreeSlots < 1)
            return false;
        WeaponsOut[item.ID.ToString()] = item.Name; // written first: a stop during the move must not lose it
        WriteProgress();
        Core.Unbank(item.ID);
        if (Bot.Inventory.Contains(item.ID))
            return true;
        if (!Bot.ShouldExit)
        {
            Bot.Log($"[ClassSample] Could not take weapon \"{item.Name}\" out of the bank.");
            WeaponsOut.Remove(item.ID.ToString());
            WriteProgress();
        }
        return false;
    }

    /// <summary>
    /// Banks a weapon this script took out (not while worn). Through Skua itself: CoreBots' ToBank refuses weapons that
    /// are not AC items, which would leave every checked weapon in the inventory.
    /// </summary>
    private void BankWeapon(int id)
    {
        if (Bot.Inventory.Items.Any(i => i.ID == id && i.Equipped))
            return;
        if (Bot.Inventory.Contains(id))
            Bot.Inventory.EnsureToBank(id);
        if (Bot.ShouldExit)
            return;
        if (Bot.Inventory.Contains(id))
            Bot.Log($"[ClassSample] Weapon #{id} was taken from the bank and stays in the inventory.");
        WeaponsOut.Remove(id.ToString());
        WriteProgress();
    }

    private void ReturnWeaponsToBank()
    {
        foreach (var id in WeaponsOut.Properties().Select(p => int.Parse(p.Name)).ToList())
            BankWeapon(id);
    }

    private void EquipBaseWeapon()
    {
        if (_baseWeapon == null || Bot.Inventory.Items.Any(i => i.ID == _baseWeapon.ID && i.Equipped))
            return;
        if (Bot.Inventory.Contains(_baseWeapon.ID))
            Core.Equip(_baseWeapon.ID);
    }

    /// <summary>
    /// Tries once to bank again each class this script took out of the bank (not while worn). CoreBots' ToBank refuses
    /// classes on the Game4000 client, so such a class stays in the inventory; that is logged.
    /// </summary>
    private void ReturnToBank()
    {
        foreach (var id in _fromBank.ToList())
        {
            if (Bot.Inventory.Items.Any(i => i.ID == id && i.Equipped))
                continue;
            _fromBank.Remove(id);
            Core.ToBank(id);
            if (Bot.Inventory.Contains(id))
                Bot.Log($"[ClassSample] Class #{id} was taken from the bank and stays in the inventory.");
        }
    }

    // ------------------------------------------------------------------ progress

    private JObject Entries => Section("entries");

    private JObject Section(string name)
    {
        if (_progress[name] is JObject section)
            return section;
        section = new JObject();
        _progress[name] = section;
        return section;
    }

    private static string Key(string name, int rank) => $"{name}|{rank}";
    private static string WeaponKey(string name, int rank, int weaponId) => $"{name}|{rank}|w{weaponId}";

    private JToken? PhaseRecord(string name, int rank, string phase) => (Entries[Key(name, rank)] as JObject)?["phases"]?[phase];

    private static bool IsDone(JToken? record) =>
        record is JObject r && ((string?)r["status"] == "done" || ((int?)r["capTries"] ?? 0) >= MaxCapTries);

    private bool IsPhaseDone(string name, int rank, string phase) => IsDone(PhaseRecord(name, rank, phase));

    /// <summary>Fighting time a stopped version 3 phase already has; less than the phase length of this run.</summary>
    private int SecondsDone(JToken? record) => Math.Clamp((int?)(record as JObject)?["seconds"] ?? 0, 0, _phaseSeconds - 1);

    /// <summary>Whether the class still has a step to do: a fight phase, the regeneration phase or a weapon.</summary>
    private bool NeedsWork(string name, int rank) =>
        _phases.Any(p => !IsPhaseDone(name, rank, p.Key)) ||
        (_regen && !IsPhaseDone(name, rank, RegenKey)) ||
        WeaponsLeft(name, rank).Count > 0;

    private void LoadProgress(bool reset)
    {
        _progress = new JObject { ["entries"] = new JObject() };
        if (!File.Exists(_progressPath))
            return;
        try
        {
            var loaded = JObject.Parse(File.ReadAllText(_progressPath));
            if (!reset)
                _progress = loaded;
            else if (loaded["weaponsOutOfBank"] is JObject weaponsOut)
                _progress["weaponsOutOfBank"] = weaponsOut; // still has to go back to the bank
        }
        catch (Exception ex)
        {
            Bot.Log($"[ClassSample] Progress file unreadable ({ex.Message}); starting over.");
        }
        foreach (var entry in Entries.Properties().Select(p => p.Value).OfType<JObject>())
        {
            // Versions 1 and 2 kept only the main sample, in the entry itself.
            if (entry["phases"] != null || entry["weaponId"] != null || ((int?)entry["activeSeconds"] ?? 0) < _phaseSeconds)
                continue;
            entry["phases"] = new JObject
            {
                [MainKey] = new JObject
                {
                    ["status"] = "done", ["reason"] = $"from version {(string?)entry["scriptVersion"] ?? "1"}",
                    ["seconds"] = entry["activeSeconds"], ["deaths"] = entry["deaths"]
                }
            };
        }
    }

    /// <summary>A class that could not be sampled at all; tried again by the next run.</summary>
    private void Skip(string name, int rank, string reason)
    {
        Touch(name, rank, "skipped", reason);
        WriteProgress();
        Bot.Log($"[ClassSample] {name} (rank {rank}): skipped ({reason}).");
    }

    private void SavePhase(string name, int rank, string key, string label, JObject record, PhaseRun run, DateTime start, (string Status, string? Reason) result)
    {
        var entry = Touch(name, rank, "partial", null);
        if (entry["phases"] is not JObject)
            entry["phases"] = new JObject();
        var phases = (JObject)entry["phases"]!;
        Fill(record, phases[key], run, start, result);
        phases[key] = record;
        // The entry is done when its phases are; the weapons have their own entries.
        if (_phases.All(p => IsPhaseDone(name, rank, p.Key)) && (!_regen || IsPhaseDone(name, rank, RegenKey)))
            entry["status"] = "done";
        WriteProgress();
        LogResult($"{name} (rank {rank}): {label}", record);
    }

    private void SaveWeapon(string name, int rank, WeaponChoice weapon, JObject record, PhaseRun run, DateTime start, (string Status, string? Reason) result)
    {
        var key = WeaponKey(name, rank, weapon.Id);
        record["class"] = name;
        record["rank"] = rank;
        record["scriptVersion"] = Version;
        Fill(record, Entries[key], run, start, result);
        Entries[key] = record;
        WriteProgress();
        LogResult($"{name} (rank {rank}): weapon {weapon.Name}", record);
    }

    private static void Fill(JObject record, JToken? previous, PhaseRun run, DateTime start, (string Status, string? Reason) result)
    {
        record["status"] = result.Status;
        record["reason"] = result.Reason;
        // The regeneration steps have their own times.
        record["seconds"] = record["steps"] is JObject steps ? steps.Properties().Sum(p => (int?)p.Value["seconds"] ?? 0) : run.Seconds;
        record["wallSeconds"] = (int)run.Wall.Elapsed.TotalSeconds;
        record["deaths"] = run.Deaths;
        record["capTries"] = ((int?)(previous as JObject)?["capTries"] ?? 0) + (result.Reason == CapReached ? 1 : 0);
        record["startUtc"] = Utc(start);
        record["endUtc"] = Utc(DateTime.UtcNow);
    }

    private static void LogResult(string what, JObject record)
    {
        var reason = (string?)record["reason"];
        Bot.Log($"[ClassSample] {what}: {record["status"]}, {record["seconds"]} s, {record["deaths"]} deaths{(reason == null ? "" : $" ({reason})")}.");
    }

    private static string Utc(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    /// <summary>The class's entry (created when missing), stamped with this version and time; older fields are kept.</summary>
    private JObject Touch(string name, int rank, string status, string? reason)
    {
        var key = Key(name, rank);
        if (Entries[key] is not JObject)
            Entries[key] = new JObject { ["class"] = name, ["rank"] = rank, ["startUtc"] = Utc(DateTime.UtcNow) };
        var entry = (JObject)Entries[key]!;
        entry["status"] = status;
        entry["reason"] = reason;
        entry["rotationSource"] = RotationSource(name);
        entry["scriptVersion"] = Version;
        entry["endUtc"] = Utc(DateTime.UtcNow);
        return entry;
    }

    private void WriteProgress()
    {
        _progress["scriptVersion"] = Version;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_progressPath))!);
        var tmp = _progressPath + ".tmp";
        File.WriteAllText(tmp, _progress.ToString(Formatting.Indented));
        File.Move(tmp, _progressPath, overwrite: true);
    }

    // ------------------------------------------------------------------ Skua's skill files (read only, for the report)

    private static string UserSkillsFile => Path.Combine(ClientFileSources.SkuaDIR, "UserAdvancedSkills.json");

    /// <summary>
    /// Which Skua skill file has a rotation for the class (only reported; Skua's own skill loader picks the skills):
    /// "UserAdvancedSkills", "AdvancedSkills" or "none".
    /// </summary>
    private static string RotationSource(string className) =>
        ClassModes(UserSkillsFile, className) != null ? "UserAdvancedSkills"
        : ClassModes(ClientFileSources.SkuaAdvancedSkillsFile, className) != null ? "AdvancedSkills" : "none";

    /// <summary>
    /// The mode asked for and the one Skua's loader uses: the asked one when the class has it, else its first listed mode,
    /// else "generic" (Skua's 0-1-2-3-4 for a class without a rotation). Skua loads only the user's file, which it
    /// creates from the default one.
    /// </summary>
    private static (string Requested, string Used) RotationMode(string className, ClassType type)
    {
        var requested = type == ClassType.Farm ? "Farm" : "Base";
        var modes = ClassModes(File.Exists(UserSkillsFile) ? UserSkillsFile : ClientFileSources.SkuaAdvancedSkillsFile, className);
        return (requested, modes == null || modes.Count == 0 ? "generic"
            : modes.FirstOrDefault(m => string.Equals(m, requested, StringComparison.OrdinalIgnoreCase)) ?? modes[0]);
    }

    private static List<string>? ClassModes(string path, string className)
    {
        try
        {
            return File.Exists(path) &&
                   JObject.Parse(File.ReadAllText(path)).GetValue(className, StringComparison.OrdinalIgnoreCase) is JObject modes
                ? modes.Properties().Select(p => p.Name).ToList()
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Rank of a class from its total CP: rank r (2..10) needs (5·r·(r+1))² points (rank 2 = 900, rank 10 = 302,500).</summary>
    private static int RankFromClassPoints(int cp)
    {
        var rank = 1;
        while (rank < 10 && cp >= (int)Math.Pow(5.0 * (rank + 1) * (rank + 2), 2))
            rank++;
        return rank;
    }
}
