/*
name: SkuaSim Class Sample
description: Fights real monsters with every class you own (inventory and bank), alone in private rooms, so the SkuaSim Collector can record how each class really fights. All classes use one weapon with fixed damage (iRng 0 or 1, no boost); if you own none, the script buys Genesis Sword (5,000 gold). Each class has a solo phase (Testing Dummy, or Chaos Lord Alteon for a class with a Dragonkin bonus), four farm phases (/icestormunder, /trygve, /towerofdoom10, /revenant), a hard boss phase (ULTRA Alteon, or ULTRA Sepulchure for a class with a Human bonus; dying there is expected) and a phase that records how HP and mana come back. 3 minutes per phase: about 23 minutes per class. Gear with a damage or race boost is swapped for unboosted gear you own, and everything you wore is put back at the end (also when you stop the script). It uses Skua's skill rotation for each class. "Enhance for each class" SPENDS GOLD (CoreAdvanced's SmartEnhance) and stops below 300,000 gold. Progress is saved after every phase. Several clients can run it at once: they split the classes. Your character name is never written.
tags: skuasim, collector, class, sample, tool
*/
//cs_include Scripts/CoreBots.cs
//cs_include Scripts/CoreFarms.cs
//cs_include Scripts/CoreAdvanced.cs
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Skua.Core.Interfaces;
using Skua.Core.Models;
using Skua.Core.Models.Items;
using Skua.Core.Options;

/// <summary>
/// SkuaSim class sampler, version 6. It only sets up fights; the SkuaSim Collector plugin records them (its bench rooms are
/// keyed "map|cell|MonID|w&lt;weaponId&gt;").
/// <list type="number">
/// <item>Start: an earlier run that never finished is cleaned up (its gear put back, its items banked); what is worn now is
/// remembered (also in the progress file); gear with a combat boost is swapped for unboosted owned gear.</item>
/// <item>One unboosted weapon with iRng 0 or 1 is chosen (or bought) for all classes; then this client claims one class at a time
/// (class|rank) and runs its phases: solo, the farm rooms, hard boss, HP and mana return.</item>
/// <item>End, stop or crash: every slot and the class are put back as they were; items taken out of the bank go back.</item>
/// </list>
/// Gear, weapon and class changes happen only in a private /classhall room (never in a house or a boss cell: real clients
/// could not wear anything in their house after a login, logs of 2026-12-15). Every phase runs in a private room.
/// </summary>
public class SkuaSimClassSample
{
    public const string Version = "6.3";
    private const string Hall = "classhall", HallCell = "Enter", HallPad = "Spawn";
    /// <summary>The most time a phase may add to its own length for deaths, respawns and room changes.</summary>
    private const int ExtraSeconds = 120;
    /// <summary>A client renews its record this often; one silent for longer than the expiry stopped and loses its claim.</summary>
    private const int HeartbeatSeconds = 60, ClientExpirySeconds = 300;
    /// <summary>The most expensive single enhancement (level 100, Collector shop data); less gold left = out of gold.</summary>
    private const int TopEnhancementCost = 300_000;
    /// <summary>
    /// A fight with no damage for this long has stopped: 99.9 % of the captured intervals of each class's steadiest skill are
    /// shorter, deaths and room changes included (1.2 million, 2026-12-16; classes do pause for 12-15 s). A wrong alarm only
    /// attacks again. After so many in a row the phase is given up.
    /// </summary>
    private const int StallSeconds = 20, MaxStalls = 3;
    /// <summary>
    /// Skills.Stop comes back before the skill timer ended when the timer waits for a cooldown: that wait does not see the stop
    /// and lasts up to the rotation's SkillTimeout x 100 ms plus the game calls (100 for most classes, 500 at most in
    /// UserAdvancedSkills.json, 2026-12-24). A Skills.Start until then does nothing at all.
    /// </summary>
    private const int SkillStopSeconds = 90;
    /// <summary>The weapon bought when none is owned: Genesis Sword (iRng 0, level 1, no membership), Free Player Shop in /yulgar.</summary>
    private const int ShopWeapon = 578, ShopWeaponShop = 16, ShopWeaponCost = 5_000;
    /// <summary>The highest iRng of a weapon with fixed damage.</summary>
    private const int MaxRange = 1;
    /// <summary>Weapons tried; each try is at most about 12 s, so the client never stands still for long.</summary>
    private const int MaxWearTries = 3;
    /// <summary>Bank weapons whose iRng is not known yet that one run takes out to read it (about 3 s each, once per weapon).</summary>
    private const int MaxBankScan = 40;
    /// <summary>Out-of-combat HP and mana steps end here at the latest (watchdogs restart a client that stands still for 300 s).</summary>
    private const int MaxIdleStepSeconds = 55;
    private const int RegenSteps = 5;
    private const string AccountKeyFile = @"%LOCALAPPDATA%\SkuaSim\class_sample.key";
    private static readonly TimeSpan StartOverWindow = TimeSpan.FromMinutes(15);

    private static IScriptInterface Bot => IScriptInterface.Instance;
    private static CoreBots Core => CoreBots.Instance;
    private static CoreAdvanced Adv => CoreAdvanced.Instance;

    public string OptionsStorage = "SkuaSimClassSample6"; // new: a "Start over" saved for version 5 must not drop its records
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<int>("MinutesPerPhase", "Minutes per phase", "Length of every phase. With 3 minutes a class takes about 23 minutes (solo, 4 farm rooms, hard boss, HP and mana return). The hard boss phase ends at the first death.", 3),
        new Option<bool>("SoloPhase", "Solo phase", "Solo rotation against the /classhall Testing Dummy (Chaos Lord Alteon in /swordhavenfalls for a class with a Dragonkin bonus).", true),
        new Option<bool>("FarmPhase", "Farm phase", "Farm rotation in four rooms, one phase each: /icestormunder (15 Frost Spirits), /trygve (3 Blood Eagles), /towerofdoom10 (3 Dreadrooms) and /revenant (4 Forgotten Souls).", true),
        new Option<bool>("HardPhase", "Hard phase", "ULTRA Alteon (/alteonbattle), or ULTRA Sepulchure (/sepulchurebattle) for a class with a Human bonus. Dying is expected: the phase ends at the first death and the time is recorded.", true),
        new Option<bool>("RegenPhase", "HP/mana return", "5 short steps in /classhall (auto attack only, in combat without attacking, idle, resting, resting with Skua's Rest packets).", true),
        new Option<bool>("BankWeapons", "Use bank weapons", "Also choose the weapon (and unboosted gear) from the bank. They are taken out while needed and banked again.", true),
        new Option<bool>("UnboostedGear", "Unboosted gear", "Gear with a damage, race or class boost (dmgAll, Undead, Chaos...; gold, rep, cp and exp boosts are fine) is swapped for owned gear of the same slot without one. A slot without such gear keeps its item and the log says so. Everything is put back at the end.", true),
        new Option<bool>("AutoEnhance", "Enhance for each class", "Enhance the worn gear and the weapon for each class with CoreAdvanced's SmartEnhance. This SPENDS GOLD and changes your items' enhancements for good. Below 300,000 gold the script stops and tells you.", true),
        new Option<bool>("RepeatOtherAccounts", "Repeat classes other accounts already did", "Off: a class one of your accounts finished at the same rank is skipped by the others. On: this account samples all its classes itself.", false),
        new Option<bool>("ResetProgress", "Start over", "Forget the saved progress and sample everything again. Start all clients together with it on: the first one starts over, the others join it (nothing is reset again within 15 minutes).", false),
        new Option<string>("RedoClasses", "Redo classes", "Class names, separated by commas: all their phases are done again, once (for example after a balance change). Empty = none. To redo a class another time, start once without its name.", ""),
        new Option<string>("ProgressPath", "Progress file", "Where progress is saved; %VARIABLES% are expanded (empty = VibeSkua\\SkuaSim\\class_sample_progress.json).", ""),
        CoreBots.Instance.SkipOptions,
    };

    // ------------------------------------------------------------------ targets and weapon

    /// <summary>One fight target. Ids are the monsters' MonMapIDs from the Collector's data; null = any monster of the cell.</summary>
    private sealed record Target(string Kind, string Map, string Cell, string Pad, int[]? Ids, string Name)
    {
        public bool Has(Skua.Core.Models.Monsters.Monster m) => Ids == null || Ids.Contains(m.MapID);
    }

    // THE target table. Every map must be in the Collector's CapturedBenchRoom.BenchMaps (a Core test reads these lines).
    private static readonly Target SoloDummy = new("solo", "classhall", "r4", "Left", null, "Testing Dummy");
    private static readonly Target SoloDragonkin = new("solo", "swordhavenfalls", "r10", "Left", new[] { 1 }, "Chaos Lord Alteon");
    private static readonly Target HardAlteon = new("hard", "alteonbattle", "Enter", "Spawn", new[] { 1 }, "ULTRA Alteon");
    private static readonly Target HardSepulchure = new("hard", "sepulchurebattle", "Enter", "Spawn", new[] { 1 }, "ULTRA Sepulchure");
    /// <summary>The farm rooms, by monster HP and pack size (4,300, 4,000, 19,810 and 31,460 HP), all race None. Core.Join holds their access steps.</summary>
    private static readonly Target[] Farms =
    {
        new("farm", "icestormunder", "r2", "Top", Enumerable.Range(1, 15).ToArray(), "Frost Spirits"),
        new("farm", "trygve", "r3", "Left", new[] { 6, 7, 8 }, "Blood Eagles"),
        new("farm", "towerofdoom10", "r8", "Left", new[] { 22, 23, 24 }, "Dreadrooms"),
        new("farm", "revenant", "r2", "Left", new[] { 1, 2, 3, 4 }, "Forgotten Souls"),
    };
    /// <summary>Not the Testing Dummy: its room (r4) is the solo room, and auto-attack-only steps there lowered the recorded solo damage.</summary>
    private static readonly Target RegenDummy = new("regen", "classhall", "r4c", "Right", new[] { 3 }, "Boss Dummy");

    /// <summary>
    /// Classes with bonus damage against Dragonkin (the Testing Dummy is Dragonkin) or Human (ULTRA Alteon is Human), by name:
    /// the bonus is in a passive or skill text, never in the class item's description (AQW Wiki and Collector data, 2026-12-16).
    /// </summary>
    private static bool BonusVsDragonkin(string cls) =>
        cls.Contains("Dragonslayer", StringComparison.OrdinalIgnoreCase) || cls.Contains("ShadowFlame DragonLord", StringComparison.OrdinalIgnoreCase);

    private static bool BonusVsHuman(string cls) => cls.Contains("PaladinSlayer", StringComparison.OrdinalIgnoreCase);

    /// <summary>The target of a phase for a class: only its race bonus chooses.</summary>
    private static (Target Target, string Why) TargetFor(string phase, string cls) => phase switch
    {
        "solo" => BonusVsDragonkin(cls) ? (SoloDragonkin, "bonus vs Dragonkin") : (SoloDummy, "no Dragonkin bonus"),
        "regen" => (RegenDummy, "HP and mana return"),
        _ when Farms.FirstOrDefault(t => FarmPhase(t) == phase) is { } room => (room, "farm room"),
        _ => BonusVsHuman(cls) ? (HardSepulchure, "bonus vs Human") : (HardAlteon, "no Human bonus"),
    };

    /// <summary>The phase of a farm room. Version 5's single "farm" stays in the file under its own name and is not used.</summary>
    private static string FarmPhase(Target room) => "farm-" + room.Map;

    private sealed record Weapon(int Id, string Name, int Range);

    private static readonly HashSet<string> WeaponCategories = new(StringComparer.OrdinalIgnoreCase)
        { "Sword", "Axe", "Dagger", "Gun", "HandGun", "Rifle", "Bow", "Mace", "Polearm", "Staff", "Wand", "Whip", "Gauntlet" };

    /// <summary>A real weapon: weapon group and category, not a lore scroll (those are staves of the weapon group).</summary>
    private static bool IsWeapon(InventoryItem i) =>
        string.Equals(i.ItemGroup, "Weapon", StringComparison.OrdinalIgnoreCase) && WeaponCategories.Contains(i.CategoryString ?? "")
        && !(i.Name ?? "").Contains("Lore Scroll", StringComparison.OrdinalIgnoreCase);

    /// <summary>What this character may wear: not temporary, not a house item, no ghost, not member-only on a free account.</summary>
    private bool Wearable(InventoryItem i) => !i.Temp && !i.House && !IsGhost(i) && (!i.Upgrade || Bot.Player.IsMember);

    /// <summary>
    /// CoreBots' GhostItem: exists only in this client. Core.Join adds item 47465 to open /revenant, but that is also a real class
    /// (Infinite Legion Dark Caster): it is a ghost by its text, or when the account did not own it at the start of the run. The
    /// text also tells a ghost that an earlier run left in this client.
    /// </summary>
    private bool IsGhost(InventoryItem i) => HasGhostText(i) || i.ID == GhostClass && !_ownsGhostClass;

    private static bool HasGhostText(InventoryItem i) => (i.Description ?? "").StartsWith("A Ghost Item", StringComparison.OrdinalIgnoreCase);
    private const int GhostClass = 47465;

    /// <summary>The equipment slot of an item ("weapon", "class", "armor", "helm", "cape", "pet", ...).</summary>
    private static string Slot(InventoryItem i) =>
        WeaponCategories.Contains(i.CategoryString ?? "") ? "weapon"
        : (i.CategoryString ?? "") is "Amulet" or "Necklace" ? "amulet"
        : (i.CategoryString ?? "item").ToLowerInvariant();

    /// <summary>Meta keys that change no fight: gold, reputation, class point and experience boosts, and "chance".</summary>
    private static readonly string[] HarmlessBoosts = { "gold", "rep", "cp", "exp", "chance" };

    /// <summary>
    /// Whether an item's Meta (real values: "dmgAll:1.30", "Undead:1.20", "Chaos:1.15,gold:1.30") holds a boost that changes a
    /// fight: any "key:number" whose key is not one of <see cref="HarmlessBoosts"/>.
    /// </summary>
    internal static bool HasCombatBoost(string? meta)
    {
        foreach (var part in (meta ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':');
            if (colon > 0 && double.TryParse(part[(colon + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                && !HarmlessBoosts.Contains(part[..colon].Trim(), StringComparer.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ state

    private readonly Random _rng = new();
    private readonly string _clientId = Guid.NewGuid().ToString("N")[..12];
    private string _path = "";
    private string? _account;
    private int _phaseSeconds;
    private bool _solo, _farm, _hard, _regen, _bank, _unboosted, _enhance, _repeat;
    /// <summary>Why the run cannot go on (gold, inventory, weapon); shown in a message box after the gear is back.</summary>
    private string? _stopped;
    /// <summary>The weapon of all phases; it stays out of the bank until the end.</summary>
    private Weapon? _weapon;
    /// <summary>Whether the account owns the real item <see cref="GhostClass"/>, read once before the first join of /revenant.</summary>
    private bool _ownsGhostClass;
    /// <summary>What this client claims now (class|rank) and the phase it runs, for the other clients.</summary>
    private string? _unit, _phase;
    /// <summary>The SkuaSim Collector in this Skua process reads this variable: the phase, regen step and time, never a name.</summary>
    private const string SamplerMark = "SKUASIM_CLASS_SAMPLER";
    /// <summary>The regen step running now (null outside <see cref="Step"/>).</summary>
    private string? _step;

    /// <summary>Tells the SkuaSim Collector in this process which phase runs (phase, regen step, time); null when none.</summary>
    private void Mark() => Environment.SetEnvironmentVariable(SamplerMark,
        _phase == null ? null : $"1|{_phase}|{_step}|{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
    /// <summary>Worn before the run: slot -> item ID (the class too). Put back by <see cref="Restore"/>.</summary>
    private Dictionary<string, int> _wornBefore = new();
    /// <summary>Per slot what the unboosted swap did; copied into every phase record.</summary>
    private JObject _gearNote = new();
    private int _restoring;
    private bool _restPackets;
    private readonly HashSet<string> _skipped = new(), _told = new(), _unreachable = new();

    // ------------------------------------------------------------------ start and end

    public void ScriptMain(IScriptInterface bot)
    {
        _restPackets = Bot.Options.RestPackets; // before SetOptions, which changes it
        // Before CoreBots' own stop handler (subscribed in SetOptions), which moves the character away and re-equips by name.
        Bot.Events.ScriptStopping += RestoreOnStop;
        ReadSettings();
        // Before SetOptions: CoreBots remembers the gear worn then and puts it back on a stop, so it must be the right gear.
        if (_account != null && Mine()["wornBefore"] != null)
        {
            if (GoToHall())
                RecoverEarlierRun();
            else
                Bot.Log("[ClassSample] Could not join a private /classhall room to put back the gear of an earlier run.");
        }
        Core.SetOptions();
        // After CoreBots' stop handler, which turns Rest packets off.
        Bot.Events.ScriptStopping += RestoreRestPackets;
        try
        {
            Run();
        }
        finally
        {
            if (!Bot.ShouldExit)
            {
                Restore();
                Bot.Options.RestPackets = _restPackets;
            }
            if (_path.Length > 0)
                Update(Leave);
            if (_stopped != null && !Bot.ShouldExit)
                Bot.ShowMessageBox(_stopped, "SkuaSim Class Sample stopped");
        }
    }

    private bool RestoreOnStop(Exception? e)
    {
        Bot.Events.ScriptStopping -= RestoreOnStop;
        try
        {
            Restore();
        }
        catch (Exception ex)
        {
            Bot.Log($"[ClassSample] Could not put the gear back ({ex.Message}); the next run does it.");
        }
        if (_path.Length > 0)
            Update(Leave);
        return true;
    }

    private bool RestoreRestPackets(Exception? e)
    {
        Bot.Events.ScriptStopping -= RestoreRestPackets;
        Bot.Options.RestPackets = _restPackets;
        return true;
    }

    /// <summary>Reads the options, makes the account code and joins the progress file (Start over included).</summary>
    private void ReadSettings()
    {
        var config = Bot.Config!;
        _phaseSeconds = Math.Max(1, config.Get<int>("MinutesPerPhase")) * 60;
        (_solo, _farm, _hard, _regen) = (config.Get<bool>("SoloPhase"), config.Get<bool>("FarmPhase"), config.Get<bool>("HardPhase"), config.Get<bool>("RegenPhase"));
        _bank = config.Get<bool>("BankWeapons");
        _unboosted = config.Get<bool>("UnboostedGear");
        _enhance = config.Get<bool>("AutoEnhance") && !(Core.CBOBool("DisableAutoEnhance", out var off) && off);
        _repeat = config.Get<bool>("RepeatOtherAccounts");
        _path = Environment.ExpandEnvironmentVariables((config.Get<string>("ProgressPath") ?? "").Trim());
        if (_path.Length == 0)
            _path = Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim", "class_sample_progress.json");
        _account = AccountCode();
        if (_account == null)
            Bot.Log("[ClassSample] This account cannot be told apart from others on this PC: bank items are not used.");
        StartOver(config.Get<bool>("ResetProgress"));
        Redo(config.Get<string>("RedoClasses") ?? "");
    }

    private void Run()
    {
        Core.SoloGearOn = false; // the class only, no CBO gear sets
        Core.FarmGearOn = false;
        Bot.Options.RestPackets = false; // only the last HP and mana step turns it on

        _ownsGhostClass = Bot.Inventory.Items.Concat(Bot.Bank.Items).Any(i => i.ID == GhostClass && !HasGhostText(i));
        var classes = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => i.Category == ItemCategory.Class && !i.Temp && !IsGhost(i))
            .GroupBy(i => i.ID).Select(g => g.First())
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ID).ToList();
        foreach (var c in classes.Where(c => c.Upgrade && !Bot.Player.IsMember))
            Bot.Log($"[ClassSample] {c.Name}: member-only class on a free account, skipped.");
        classes = classes.Where(c => !c.Upgrade || Bot.Player.IsMember).ToList();
        var left = classes.Where(HasWork).ToList();
        var phases = left.Sum(c => PhaseKeys().Count(p => !PhaseDone(Unit(c), p)));
        Bot.Log($"[ClassSample] Version {Version}: {classes.Count} classes, {left.Count} to do; {phases} phases of {_phaseSeconds / 60} min left " +
                $"(about {(phases * _phaseSeconds / 60 + left.Count * 2) / 60.0:0.#} h with the changes for this client alone; a whole class is {PhaseKeys().Count} phases).");
        if (phases == 0)
        {
            Bot.Log("[ClassSample] All classes sampled.");
            return;
        }

        if (!GoToHall())
        {
            Bot.Log("[ClassSample] STOPPED: could not join a private /classhall room, where gear is changed.");
            return;
        }
        RememberGear();
        if (_unboosted)
            WearUnboosted();

        if (!PrepareWeapon())
            return;
        while (!Bot.ShouldExit && _stopped == null && Claim(classes) is { } cls)
        {
            SampleClass(cls);
            if (HasWork(cls))
                _skipped.Add(cls.Name); // something failed (the log says what): not claimed again in this run
        }
        if (!Bot.ShouldExit && _stopped == null)
        {
            var notDone = classes.Where(HasWork).Select(c => c.Name).ToList();
            Bot.Log(notDone.Count == 0 ? "[ClassSample] All classes sampled."
                : $"[ClassSample] Nothing left for this client. Not finished yet (held by other clients or skipped): {string.Join(", ", notDone)}.");
        }
    }

    /// <summary>Ends the run with a message: in the log now, in a box after the gear is back.</summary>
    private bool Stop(string message)
    {
        _stopped = message + " The progress is saved: start the script again to continue.";
        Bot.Log($"[ClassSample] STOPPED: {_stopped}");
        return false;
    }

    // ------------------------------------------------------------------ classes

    private static int Rank(InventoryItem item)
    {
        // Rank r (2..10) needs (5·r·(r+1))² class points: rank 2 = 900, rank 10 = 302,500.
        var rank = 1;
        while (rank < 10 && item.Quantity >= (int)Math.Pow(5.0 * (rank + 1) * (rank + 2), 2))
            rank++;
        return rank;
    }

    private static string ClassKey(InventoryItem cls) => $"{cls.Name}|{Rank(cls)}";
    /// <summary>The key of a class's records; version 5 wrote one per weapon test, and its "fixed" ones go on here.</summary>
    private static string Unit(InventoryItem cls) => $"{ClassKey(cls)}|fixed";

    private List<string> PhaseKeys()
    {
        var keys = new List<string>();
        if (_solo) keys.Add("solo");
        if (_farm) keys.AddRange(Farms.Select(FarmPhase));
        if (_hard) keys.Add("hard");
        if (_regen) keys.Add("regen");
        return keys;
    }

    /// <summary>
    /// Whether a phase counts as finished for this client: done (or skipped, an unreachable target) by any account, or with
    /// "Repeat classes other accounts already did" on, by this account itself. An <see cref="Outdated"/> record never counts.
    /// </summary>
    private bool PhaseDone(string unit, string phase)
    {
        var record = _view["entries"]?[unit]?["phases"]?[phase];
        if (!_repeat)
            return Finished(record) && !Outdated(unit, phase, record);
        return _view["accounts"]?[_account ?? "-"]?["done"]?[$"{unit}/{phase}"] != null
               && !((string?)record?["account"] == _account && Outdated(unit, phase, record));
    }

    private static bool Finished(JToken? record) => (string?)record?["status"] is "done" or "skipped";

    /// <summary>
    /// A record of another fight than this version's: against another target (version 5 first sent the classes with a Dragonkin
    /// bonus to the Testing Dummy, which doubled their damage) or with a boosted or random weapon. Such a phase is done again and
    /// its record replaced. HP and mana return is the same in any room and with any weapon. The farm rooms of version 6.0 and older
    /// waited for the respawn of a dead monster beside living ones (<see cref="AttackAny"/>), so their kills per minute are too low.
    /// Version 6.2 fought the phases of <see cref="NoSkills62"/> without skills.
    /// </summary>
    private static bool Outdated(string unit, string phase, JToken? record) =>
        (string?)record?["scriptVersion"] == "6.2" && NoSkills62.Contains($"{unit.Split('|')[0]}/{phase}") ||
        phase.StartsWith("farm-", StringComparison.Ordinal) && record != null && (string?)record["scriptVersion"] is null or "6.0" || phase != "regen" && ((string?)record?["target"] is { } target && target != TargetFor(phase, unit.Split('|')[0]).Target.Name
                             || (bool?)record?["weaponBoosted"] == true || (int?)record?["weaponRange"] > MaxRange);

    /// <summary>
    /// The phases version 6.2 saved as done although the skills were missing in the Collector's data (2026-12-24): at most one skill
    /// use in the whole phase, or for Bard no skills in about half of the time of its 4 runs together. The rotation was started
    /// while the one before it still ended (<see cref="SkillStopSeconds"/>).
    /// </summary>
    private static readonly HashSet<string> NoSkills62 = new(StringComparer.OrdinalIgnoreCase)
    {
        "Vindicator Of They/farm-icestormunder",
        "Chaos Shaper/farm-trygve", "Chrono Assassin/farm-trygve", "Exalted Harbinger/farm-trygve", "Flame Dragon Warrior/farm-trygve",
        "Immortal Chronomancer/farm-trygve", "Yami no Ronin/farm-trygve", "Bard/farm-trygve",
        "Chrono DataKnight/farm-towerofdoom10", "Dark Legendary Hero/farm-towerofdoom10", "Exalted Soul Cleaver/farm-towerofdoom10",
        "Hollowborn Vindicator/farm-towerofdoom10", "Legion SwordMaster Assassin/farm-towerofdoom10", "Lycan/farm-towerofdoom10",
        "Master Ranger/farm-towerofdoom10", "Mythic Elemental Warrior/farm-towerofdoom10", "Naval Commander/farm-towerofdoom10",
        "TimeKeeper/farm-towerofdoom10",
        "Phantasm Chronomancer/farm-revenant", "The Collector/farm-revenant", "ShadowStalker of Time/farm-revenant",
        "Doom Metal Necro/hard",
    };

    private bool HasWork(InventoryItem cls) => PhaseKeys().Any(p => !PhaseDone(Unit(cls), p));

    /// <summary>0 = this account already started the class (same gear for the rest), 1 = nobody did, 2 = only other accounts did.</summary>
    private int StartedBy(InventoryItem cls, JObject file)
    {
        var accounts = ((file["entries"]?[Unit(cls)]?["phases"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
            .Select(p => (string?)p.Value["account"]).ToList();
        return accounts.Count == 0 ? 1 : _account != null && accounts.Contains(_account) ? 0 : 2;
    }

    /// <summary>
    /// Claims a class that is not done and that no other running client holds: first the classes this
    /// account already started, then the untouched ones, then those other accounts left unfinished.
    /// </summary>
    private InventoryItem? Claim(List<InventoryItem> classes)
    {
        InventoryItem? claimed = null;
        var held = new List<string>();
        Update(f =>
        {
            claimed = null;
            held.Clear();
            foreach (var c in classes.OrderBy(c => StartedBy(c, f)))
            {
                var key = ClassKey(c);
                if (_skipped.Contains(c.Name) || !HasWork(c))
                    continue;
                if (LiveOthers(f).Any(o => (string?)o["unit"] == key))
                {
                    held.Add(key);
                    continue;
                }
                claimed = c;
                _unit = key;
                _phase = null;
                Me(f)["unit"] = key;
                return;
            }
            _unit = null;
            Me(f).Remove("unit");
        });
        foreach (var key in held.Where(u => _told.Add(u)))
            Bot.Log($"[ClassSample] {key.Replace("|", " / ")} is being sampled by another client; left to it.");
        if (claimed != null)
            Bot.Log($"[ClassSample] {claimed.Name} (rank {Rank(claimed)}): claimed by this client; phases: " +
                    $"{string.Join(", ", PhaseKeys().Where(p => !PhaseDone(Unit(claimed), p)))}.");
        return claimed;
    }

    /// <summary>The phases of one class that are not done.</summary>
    private void SampleClass(InventoryItem cls)
    {
        var weapon = _weapon!;
        if (!WearClass(cls))
            return;
        try
        {
            // The weapon first: SmartEnhance enhances the worn one (and may wear another, so it is checked again after it).
            var worn = WearItem(weapon.Id);
            if (worn && !Enhance(cls.Name))
                return;
            if (!worn || !WearItem(weapon.Id))
            {
                Bot.Log($"[ClassSample] {cls.Name}: the weapon {weapon.Name} could not be worn; the class is left for later.");
                return;
            }
            Bot.Sleep(3000); // the Collector reads the worn class and weapon in a 2 s window
            foreach (var phase in PhaseKeys().Where(p => !PhaseDone(Unit(cls), p)))
            {
                if (Bot.ShouldExit)
                    return;
                _phase = phase;
                Mark();
                if (phase == "regen")
                    RegenPhase(cls);
                else
                    FightPhase(cls, phase);
            }
        }
        finally
        {
            _phase = null;
            _step = null;
            Mark();
            if (!Bot.ShouldExit)
                LeaveFight();
        }
    }

    /// <summary>Takes the class out of the bank if needed and wears it in a private /classhall room. False (and a log line) when it fails.</summary>
    private bool WearClass(InventoryItem cls)
    {
        if (!Bot.Inventory.Contains(cls.ID))
        {
            if (Bot.Inventory.FreeSlots < 1)
            {
                Bot.Log($"[ClassSample] {cls.Name}: in the bank and the inventory is full; skipped.");
                return false;
            }
            Core.Unbank(cls.ID); // classes are not banked again: CoreBots says Game4000 classes cannot be banked
        }
        if (!WearItem(cls.ID))
        {
            Bot.Log($"[ClassSample] {cls.Name}: could not wear the class; skipped in this run.");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Starts Skua's rotation for the worn class through CoreBots, as any script does. The mode comes from Skua's own skill
    /// file: solo and hard = Base (or the class's first listed mode), farm = Farm, else Base, else the first listed mode.
    /// False = not started, because the rotation before it never ended.
    /// </summary>
    private bool StartRotation(string name, bool farm)
    {
        var mode = RotationMode(name, farm);
        var useMode = Enum.TryParse<ClassUseMode>(mode, true, out var parsed) ? parsed : ClassUseMode.Base;
        if (!StopSkills()) // otherwise EquipClass keeps the rotation of the class worn before
            return false;
        if (farm)
        {
            Core.FarmClass = name;
            Core.FarmUseMode = useMode;
            Core.EquipClass(ClassType.Farm);
        }
        else
        {
            Core.SoloClass = name;
            Core.SoloUseMode = useMode;
            Core.EquipClass(ClassType.Solo);
        }
        return true;
    }

    /// <summary>Stops the rotation and waits until its timer ended (<see cref="SkillStopSeconds"/>), so that the next start works. False = it still runs.</summary>
    private bool StopSkills()
    {
        Bot.Skills.Stop();
        var wait = Stopwatch.StartNew();
        while (Bot.Skills.TimerRunning && !Bot.ShouldExit && wait.Elapsed.TotalSeconds < SkillStopSeconds)
        {
            Heartbeat();
            Bot.Sleep(250);
        }
        if (!Bot.Skills.TimerRunning)
            return true;
        if (!Bot.ShouldExit)
            Bot.Log($"[ClassSample] Skua's skill timer still runs {SkillStopSeconds} s after its stop: no rotation can be started.");
        return false;
    }

    /// <summary>Skua reads only UserAdvancedSkills.json (made from AdvancedSkills.json when missing). "generic" = class not in it.</summary>
    internal static string RotationMode(string name, bool farm)
    {
        var user = Path.Combine(ClientFileSources.SkuaDIR, "UserAdvancedSkills.json");
        var file = File.Exists(user) ? user : ClientFileSources.SkuaAdvancedSkillsFile;
        List<string>? modes = null;
        try
        {
            if (File.Exists(file) && JObject.Parse(File.ReadAllText(file)).GetValue(name, StringComparison.OrdinalIgnoreCase) is JObject set)
                modes = set.Properties().Select(p => p.Name).ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        if (modes == null || modes.Count == 0)
            return "generic";
        string? Has(string m) => modes.FirstOrDefault(x => string.Equals(x, m, StringComparison.OrdinalIgnoreCase));
        return (farm ? Has("Farm") : null) ?? Has("Base") ?? modes[0];
    }

    /// <summary>
    /// CoreAdvanced's SmartEnhance for the class (worn gear and weapon). With less than <see cref="TopEnhancementCost"/> gold,
    /// before or after, an enhancement may not have been paid: the run ends with a message (after the gear is back).
    /// </summary>
    private bool Enhance(string name)
    {
        if (!_enhance)
            return true;
        if (Bot.Player.Gold >= TopEnhancementCost)
        {
            Heartbeat();
            Adv.SmartEnhance(name);
            Heartbeat();
        }
        var gold = Bot.Player.Gold;
        if (Bot.ShouldExit || gold >= TopEnhancementCost)
            return true;
        return Stop($"Out of gold while enhancing for {name}: {gold:N0} left, and one enhancement costs up to {TopEnhancementCost:N0}.");
    }

    // ------------------------------------------------------------------ fights

    /// <summary>Clocks of one phase: counted time (alive, alone, in the cell, with a target), real time, deaths, stopped fights.</summary>
    private sealed class PhaseRun
    {
        public readonly Stopwatch Counted = new(), Wall = Stopwatch.StartNew();
        public int Before, Deaths;
        public int? FirstDeathAt;
        public bool WasAlive = true;
        /// <summary>Counted time at the last damage seen, and the counted time lost in fights that had stopped.</summary>
        public TimeSpan LastDamage, Lost;
        public int StallsInRow;
        /// <summary>Counted time at the last look with the skill timer on, and the part of <see cref="Lost"/> without skills.</summary>
        public TimeSpan SkillsOn, NoSkills;
        /// <summary>Times the skill timer was found off, those in a row (each within <see cref="StallSeconds"/> of the one before), real time of the last.</summary>
        public int SkillStops, SkillStopsInRow;
        public TimeSpan LastSkillStop;
        /// <summary>The rotation could not be started or did not stay on: the phase is not good.</summary>
        public bool SkillsFailed;
        public readonly Dictionary<int, int> MonsterHp = new();
        public double Fought => (Counted.Elapsed - Lost).TotalSeconds;
        public int Seconds => Before + (int)Fought;
    }

    private void FightPhase(InventoryItem cls, string kind)
    {
        var unit = Unit(cls);
        var (target, why) = TargetFor(kind, cls.Name);
        var label = $"{cls.Name} (rank {Rank(cls)}), {kind}";
        var record = PhaseRecord(target, why);
        var problem = _unreachable.Contains(target.Map) ? $"/{target.Map} could not be entered earlier in this run" : Enter(target);
        if (problem != null)
        {
            _unreachable.Add(target.Map);
            Bot.Log($"[ClassSample] {label}: target {target.Name} (/{target.Map} {target.Cell}) skipped: {problem}.");
            record["reason"] = problem;
            SavePhase(unit, kind, record, "skipped", DateTime.UtcNow);
            return;
        }
        var mode = RotationMode(cls.Name, target.Kind == "farm");
        record["mode"] = mode;
        var started = StartRotation(cls.Name, target.Kind == "farm");
        var run = new PhaseRun { Before = PartialSeconds(unit, kind), SkillsFailed = !started };
        Bot.Log($"[ClassSample] {label}: {target.Name} (/{target.Map} {target.Cell}, {why}), {_phaseSeconds - run.Before} s, {mode} rotation.");
        var start = DateTime.UtcNow;
        try
        {
            if (started)
                Fight(run, target, _phaseSeconds - run.Before, endAtDeath: kind == "hard");
        }
        finally
        {
            // Also when a stop cancels the script in the middle: saved as partial.
            run.Counted.Stop();
            record["seconds"] = run.Seconds;
            record["deaths"] = run.Deaths;
            if (run.FirstDeathAt != null)
                record["firstDeathSeconds"] = run.FirstDeathAt;
            var noDamage = run.Lost - run.NoSkills;
            if (noDamage > TimeSpan.Zero)
                record["noDamageSeconds"] = (int)noDamage.TotalSeconds;
            if (run.SkillStops > 0)
            {
                record["skillStops"] = run.SkillStops;
                record["noSkillsSeconds"] = Math.Round(run.NoSkills.TotalSeconds, 1);
            }
            var full = run.Seconds >= _phaseSeconds;
            var (status, reason) = full ? ("done", (string?)null)
                : kind == "hard" && run.Deaths > 0 ? ("done", $"died after {run.FirstDeathAt} s (the hard phase ends at the first death)")
                : Bot.ShouldExit ? ("partial", "script stopped")
                : run.SkillsFailed ? ("failed", started ? $"the skills stopped {run.SkillStops} times" : "the skills could not be started")
                : noDamage > TimeSpan.Zero ? ("failed", $"the fight stopped: {noDamage.TotalSeconds:0} s without damage")
                : ("done", $"time cap reached after {run.Deaths} deaths");
            if (reason != null)
                record["reason"] = reason;
            if (status == "failed")
                Bot.Log($"[ClassSample] {label}: not finished, {reason}; left for the next run.");
            SavePhase(unit, kind, record, status, start);
        }
    }

    private JObject PhaseRecord(Target target, string why) => new()
    {
        ["weaponId"] = _weapon!.Id, ["weaponRange"] = _weapon.Range,
        ["target"] = target.Name, ["map"] = target.Map, ["cell"] = target.Cell, ["why"] = why,
        ["gear"] = _gearNote.DeepClone(),
    };

    private int PartialSeconds(string unit, string phase)
    {
        var rec = _view["entries"]?[unit]?["phases"]?[phase];
        return (string?)rec?["status"] == "partial" && (string?)rec?["account"] == _account && !Outdated(unit, phase, rec) ? Math.Clamp((int?)rec?["seconds"] ?? 0, 0, _phaseSeconds - 1) : 0;
    }

    /// <summary>
    /// Fights until the counted time, the time cap (<see cref="ExtraSeconds"/> more), the first death (hard phase), a fight
    /// that stays stopped, skills that do not stay on, or a stop. Only time alive, alone in the room, in the cell, with a
    /// target, with the skills on and with damage counts.
    /// </summary>
    private void Fight(PhaseRun run, Target target, int seconds, bool endAtDeath)
    {
        var cap = TimeSpan.FromSeconds(seconds + ExtraSeconds);
        while (!Bot.ShouldExit && run.Fought < seconds && run.Wall.Elapsed < cap)
        {
            Heartbeat();
            if (!Bot.Player.Alive)
            {
                run.Counted.Stop();
                if (run.WasAlive)
                {
                    run.Deaths++;
                    run.FirstDeathAt ??= run.Seconds;
                }
                run.WasAlive = false;
                if (endAtDeath)
                    break;
                Bot.Sleep(500);
                continue;
            }
            run.WasAlive = true;
            if (!InRoom(target.Map) || !string.Equals(Bot.Player.Cell, target.Cell, StringComparison.OrdinalIgnoreCase))
            {
                run.Counted.Stop();
                if (!InRoom(target.Map))
                    EnsureRoom(target.Map);
                Bot.Combat.CancelTarget();
                Bot.Map.Jump(target.Cell, target.Pad);
                Bot.Sleep(500);
                continue;
            }
            if (Bot.Skills.TimerRunning)
                run.SkillsOn = run.Counted.Elapsed;
            else if (!RestartSkills(run))
                break;
            if (SawDamage(run, target))
            {
                run.LastDamage = run.Counted.Elapsed;
                run.StallsInRow = 0;
            }
            else if ((run.Counted.Elapsed - run.LastDamage).TotalSeconds >= StallSeconds && !Reattack(run, target))
                break;
            if (!Bot.Player.HasTarget && !AttackAny(target))
            {
                run.Counted.Stop(); // every target is dead: wait for the respawn
                Bot.Sleep(250);
                continue;
            }
            run.Counted.Start();
            Bot.Sleep(250);
        }
        run.Counted.Stop();
    }

    /// <summary>
    /// Whether a target has less HP than at the last look (4 times per second). The character is alone in the room, so that is its
    /// own damage; a death is a fall to 0, and a respawn only raises the HP.
    /// </summary>
    private static bool SawDamage(PhaseRun run, Target target)
    {
        var seen = false;
        foreach (var m in Bot.Monsters.CurrentMonsters.Where(target.Has))
        {
            seen |= run.MonsterHp.TryGetValue(m.MapID, out var before) && m.HP < before;
            run.MonsterHp[m.MapID] = m.HP;
        }
        return seen;
    }

    /// <summary>
    /// The skill timer is off in a fight (an error in it ends it without a word): only the auto attack goes on, which still does
    /// damage. The time since it was last seen on is taken back and the same rotation starts again. False = given up.
    /// </summary>
    private static bool RestartSkills(PhaseRun run)
    {
        run.Counted.Stop();
        var off = run.Counted.Elapsed - run.SkillsOn;
        run.SkillsOn = run.Counted.Elapsed;
        run.Lost += off;
        run.NoSkills += off;
        // Not taken back a second time by Reattack.
        run.LastDamage = run.LastDamage + off < run.Counted.Elapsed ? run.LastDamage + off : run.Counted.Elapsed;
        run.SkillStopsInRow = run.SkillStops > 0 && (run.Wall.Elapsed - run.LastSkillStop).TotalSeconds < StallSeconds ? run.SkillStopsInRow + 1 : 1;
        run.SkillStops++;
        run.LastSkillStop = run.Wall.Elapsed;
        run.SkillsFailed = run.SkillStopsInRow >= MaxStalls;
        Bot.Log($"[ClassSample] The skills were off in the fight ({off.TotalSeconds:0.0} s, not counted): {(run.SkillsFailed ? $"{MaxStalls} times in a row, given up" : "started again")}.");
        if (run.SkillsFailed)
            return false;
        Bot.Skills.Start();
        Bot.Sleep(1000);
        return true;
    }

    /// <summary>The fight stopped although a target is selected: that time is taken back and the attack starts anew, on another monster if there is one. False = given up.</summary>
    private static bool Reattack(PhaseRun run, Target target)
    {
        run.Counted.Stop();
        run.Lost += run.Counted.Elapsed - run.LastDamage;
        run.LastDamage = run.Counted.Elapsed;
        var old = Bot.Player.Target;
        Bot.Log($"[ClassSample] No damage for {StallSeconds} s (target {(old == null ? "none" : $"{old.Name} #{old.MapID}, {old.HP:N0} HP")}; mana {Bot.Player.Mana}/{Bot.Player.MaxMana}; " +
                $"skills {(Bot.Skills.TimerRunning ? "on" : "off")}): attacking again; this time does not count.");
        if (++run.StallsInRow >= MaxStalls)
            return false;
        Bot.Combat.CancelTarget();
        Bot.Sleep(500);
        AttackAny(target, old?.MapID);
        return true;
    }

    /// <summary>Attacks a living monster of the target. Skua's CurrentAvailableMonsters also holds the dead ones, so their HP is checked: up to 6.0 the script waited for the first one's respawn beside living monsters.</summary>
    private static bool AttackAny(Target target, int? last = null)
    {
        var monster = Bot.Monsters.CurrentAvailableMonsters.Where(m => m.HP > 0 && target.Has(m)).OrderBy(m => m.MapID == last ? 1 : 0).ThenBy(m => m.MapID).FirstOrDefault();
        if (monster == null)
            return false;
        Bot.Combat.Attack(monster.MapID);
        return true;
    }

    private string LastProblem = "";

    /// <summary>Joins an empty private room of the target's map and its cell, and checks the monster is there. Null = ready.</summary>
    private string? Enter(Target target)
    {
        Bot.Skills.Stop();
        Bot.Combat.CancelTarget();
        LastProblem = "";
        if (!EnsureRoom(target.Map))
            return LastProblem = $"could not join an empty /{target.Map} room";
        StopSkills(); // the wait for the old rotation's end is spent here, not idle in front of the monsters
        Bot.Map.Jump(target.Cell, target.Pad);
        for (var i = 0; i < 16 && !Bot.ShouldExit && !string.Equals(Bot.Player.Cell, target.Cell, StringComparison.OrdinalIgnoreCase); i++)
            Bot.Sleep(250);
        if (!string.Equals(Bot.Player.Cell, target.Cell, StringComparison.OrdinalIgnoreCase))
            return LastProblem = $"after the jump to {target.Cell} (pad {target.Pad}) the player is in cell {Bot.Player.Cell}";
        Bot.Sleep(500);
        if (!Bot.Monsters.CurrentMonsters.Any(target.Has))
            return LastProblem = $"monster(s) {(target.Ids == null ? "" : string.Join("/", target.Ids.Take(3)) + (target.Ids.Length > 3 ? "..." : ""))} not in cell {target.Cell}";
        return null;
    }

    private static bool InRoom(string map) => string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase) && Bot.Map.PlayerCount <= 1;

    /// <summary>
    /// Keeps the current room while nobody else is in it, else joins a new private room map-&lt;6 random digits&gt; (10 tries).
    /// Map.Join does nothing when the map is already loaded, so a room change inside a map sends the join directly.
    /// </summary>
    private bool EnsureRoom(string map)
    {
        for (var i = 0; i < 10 && !Bot.ShouldExit; i++)
        {
            if (InRoom(map))
                return true;
            Heartbeat();
            var room = _rng.Next(100000, 1000000);
            Core.PrivateRoomNumber = room;
            if (!string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase))
                Core.Join($"{map}-{room}", HallCell, HallPad, ignoreCheck: true);
            else
            {
                Bot.Combat.CancelTarget();
                Bot.Wait.ForActionCooldown(GameActions.Transfer);
                Bot.Map.JoinPacket($"{map}-{room}", HallCell, HallPad);
                for (var w = 0; w < 40 && (Bot.Map.RoomNumber != room || !Bot.Map.Loaded) && !Bot.ShouldExit; w++)
                    Bot.Sleep(250);
            }
            Mark(); // a join and its wait can take longer than the 10 s between marks
            Bot.Sleep(1000);
            if (InRoom(map))
            {
                Bot.Log($"[ClassSample] Joined {map}-{Bot.Map.RoomNumber}.");
                return true;
            }
        }
        return InRoom(map);
    }

    /// <summary>A private /classhall room, at its entry cell, out of combat: the only place gear is changed.</summary>
    private bool GoToHall()
    {
        if (!EnsureRoom(Hall))
            return false;
        if (!string.Equals(Bot.Player.Cell, HallCell, StringComparison.OrdinalIgnoreCase))
            Bot.Map.Jump(HallCell, HallPad);
        for (var i = 0; i < 40 && Bot.Player.InCombat && !Bot.ShouldExit; i++)
            Bot.Sleep(250);
        return InRoom(Hall);
    }

    /// <summary>Stops the rotation, waits for a respawn (at most 30 s) and goes back to the private /classhall room.</summary>
    private void LeaveFight()
    {
        Bot.Skills.Stop();
        Bot.Combat.CancelTarget();
        for (var i = 0; i < 60 && !Bot.Player.Alive && !Bot.ShouldExit; i++)
            Bot.Sleep(500);
        GoToHall();
    }

    // ------------------------------------------------------------------ HP and mana return

    /// <summary>
    /// How HP and mana come back, one condition at a time, in /classhall in front of the Boss Dummy (killed, it is back in about 3 s; time without
    /// it does not count): (1) auto attack only; (2) in combat without attacking;
    /// (3) idle; (4) resting (a rest request every 5 s); (5) resting with Skua's Rest packets option. The phase time is split over
    /// the steps; the out-of-combat steps end 3 s after HP and mana are full and never last more than <see cref="MaxIdleStepSeconds"/>.
    /// Before each step that would start full, mana is spent with the rotation (at most 15 s).
    /// </summary>
    private void RegenPhase(InventoryItem cls)
    {
        var unit = Unit(cls);
        var seconds = Math.Max(1, _phaseSeconds / RegenSteps);
        var steps = new JObject();
        var record = PhaseRecord(RegenDummy, "HP and mana return");
        record["stepSeconds"] = seconds;
        record["steps"] = steps;
        record["mode"] = RotationMode(cls.Name, false);
        Bot.Log($"[ClassSample] {cls.Name} (rank {Rank(cls)}): HP and mana return, {RegenSteps} steps of up to {seconds} s.");
        var start = DateTime.UtcNow;
        var total = new PhaseRun();
        var finished = false;
        var skillsFailed = false;
        bool SpendMana(double below) => !(skillsFailed = !Spend(cls.Name, below));
        try
        {
            if (Enter(RegenDummy) != null)
            {
                Bot.Log($"[ClassSample] {cls.Name}: HP and mana return skipped: {LastProblem}.");
                record["reason"] = LastProblem;
                SavePhase(unit, "regen", record, "skipped", start);
                return;
            }
            if (!SpendMana(0.6) || (skillsFailed = !StopSkills())) // a late skill would not be auto attack only
                return;
            Step(total, steps, "autoOnly", inCombat: true, seconds, () => Bot.Player.HasTarget || AttackAny(RegenDummy));
            var attacks = 0;
            Step(total, steps, "combatNoAttack", inCombat: true, seconds, () =>
            {
                if (!Bot.Player.InCombat)
                {
                    if (!AttackAny(RegenDummy))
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
            if (!SpendMana(0.65))
                return;
            Step(total, steps, "idle", inCombat: false, seconds, OutOfCombat);
            if (!SpendMana(0.65))
                return;
            var rests = 0;
            var sinceRest = new Stopwatch();
            Step(total, steps, "manualRest", inCombat: false, seconds, () =>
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
            if (!SpendMana(0.65))
                return;
            Bot.Options.RestPackets = true;
            Step(total, steps, "restPackets", inCombat: false, seconds, OutOfCombat);
            finished = !Bot.ShouldExit;
        }
        finally
        {
            Bot.Options.RestPackets = false;
            if (!record.ContainsKey("reason") || finished)
            {
                record["seconds"] = total.Seconds;
                record["deaths"] = total.Deaths;
                skillsFailed &= !Bot.ShouldExit;
                if (skillsFailed)
                {
                    record["reason"] = "the skills that spend the mana could not be started or did not stay on";
                    Bot.Log($"[ClassSample] {cls.Name}: HP and mana return not finished, {record["reason"]}; left for the next run.");
                }
                SavePhase(unit, "regen", record, skillsFailed ? "failed" : finished ? "done" : "partial", start);
            }
        }
    }

    private static bool OutOfCombat()
    {
        if (Bot.Player.HasTarget)
            Bot.Combat.CancelTarget();
        return !Bot.Player.InCombat;
    }

    /// <summary>When mana is not below the share yet: 15 s against the dummy with the farm rotation, then the skills stop. False = without its skills.</summary>
    private bool Spend(string name, double below)
    {
        if (Bot.Player.Mana < Bot.Player.MaxMana * below)
            return true;
        if (!StartRotation(name, farm: true))
            return false;
        var run = new PhaseRun();
        Fight(run, RegenDummy, 15, endAtDeath: true);
        Bot.Skills.Stop();
        Bot.Combat.CancelTarget();
        return !run.SkillsFailed;
    }

    /// <summary>One measured step: <paramref name="tick"/> keeps the condition and says whether the time counts.</summary>
    private void Step(PhaseRun total, JObject steps, string key, bool inCombat, int seconds, Func<bool> tick)
    {
        var (cell, pad) = inCombat ? (RegenDummy.Cell, RegenDummy.Pad) : (HallCell, HallPad);
        if (!inCombat)
            seconds = Math.Min(seconds, MaxIdleStepSeconds);
        _step = key;
        Mark();
        var step = new JObject
        {
            ["hpStart"] = Bot.Player.Health, ["mpStart"] = Bot.Player.Mana, ["hpMax"] = Bot.Player.MaxHealth, ["mpMax"] = Bot.Player.MaxMana,
            ["end"] = "stopped",
        };
        steps[key] = step;
        var run = new PhaseRun();
        var cap = TimeSpan.FromSeconds(seconds + 30);
        var full = new Stopwatch();
        var end = "time";
        while (!Bot.ShouldExit && run.Counted.Elapsed.TotalSeconds < seconds)
        {
            Heartbeat();
            if (run.Wall.Elapsed >= cap)
            {
                end = "cap";
                break;
            }
            if (!Bot.Player.Alive)
            {
                run.Counted.Stop();
                if (run.WasAlive)
                    run.Deaths++;
                run.WasAlive = false;
                Bot.Sleep(500);
                continue;
            }
            run.WasAlive = true;
            if (!InRoom(Hall) || !string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase))
            {
                run.Counted.Stop();
                if (!InRoom(Hall))
                    EnsureRoom(Hall);
                Bot.Combat.CancelTarget();
                Bot.Map.Jump(cell, pad);
                Bot.Sleep(500);
                continue;
            }
            if (!tick())
            {
                run.Counted.Stop();
                Bot.Sleep(250);
                continue;
            }
            run.Counted.Start();
            if (!inCombat && Bot.Player.Health >= Bot.Player.MaxHealth && Bot.Player.Mana >= Bot.Player.MaxMana)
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
        run.Counted.Stop();
        _step = null;
        Mark();
        total.Before += run.Seconds;
        total.Deaths += run.Deaths;
        if (!Bot.ShouldExit)
            step["end"] = end;
        step["seconds"] = run.Seconds;
        step["deaths"] = run.Deaths;
        step["hpEnd"] = Bot.Player.Health;
        step["mpEnd"] = Bot.Player.Mana;
    }

    // ------------------------------------------------------------------ weapon

    /// <summary>
    /// Chooses and wears the weapon of all phases: an owned real weapon (inventory, and the bank when "Use bank weapons" is on) with
    /// iRng 0 or 1 and no combat boost, the lowest iRng first, then the lowest ID. Up to <see cref="MaxWearTries"/> are tried; one
    /// that cannot be worn is noted for this account and not chosen again. Without one, the shop's is bought. False = the run stops.
    /// </summary>
    private bool PrepareWeapon()
    {
        var banked = _bank && _account != null ? Bot.Bank.Items.Where(i => IsWeapon(i) && Wearable(i)).ToList() : new List<InventoryItem>();
        var ranges = ReadRanges(banked);
        var bad = Mine()["unwearable"] as JObject;
        var candidates = Bot.Inventory.Items.Where(i => IsWeapon(i) && Wearable(i)).Concat(banked).GroupBy(i => i.ID).Select(g => g.First())
            .Where(i => ranges.TryGetValue(i.ID, out var range) && range <= MaxRange && !HasCombatBoost(i.Meta) && bad?[i.ID.ToString()] == null)
            .Select(i => new Weapon(i.ID, i.Name, ranges[i.ID]))
            .OrderBy(w => w.Range).ThenBy(w => w.Id).ToList();
        foreach (var weapon in candidates.Take(MaxWearTries))
        {
            if (Bot.ShouldExit)
                return false;
            if (!Bot.Inventory.Contains(weapon.Id) && !TakeOut(weapon.Id, weapon.Name))
                continue;
            if (Use(weapon))
                return true;
            Bot.Log($"[ClassSample] Could not wear {weapon.Name} (iRng {weapon.Range}) in a private /classhall room; not chosen again.");
            Update(f => Mine(f, "unwearable")[weapon.Id.ToString()] = true);
            BankBack();
        }
        return !Bot.ShouldExit && BuyWeapon();
    }

    private bool Use(Weapon weapon)
    {
        if (!WearItem(weapon.Id))
            return false;
        _weapon = weapon;
        Bot.Log($"[ClassSample] Weapon for all classes: {weapon.Name} (iRng {weapon.Range}).");
        return true;
    }

    /// <summary>Buys the shop weapon; it stays in the inventory, also after the run.</summary>
    private bool BuyWeapon()
    {
        const string need = "No usable unboosted weapon with fixed damage (iRng 0 or 1) is owned, and Genesis Sword (/yulgar shop 16)";
        if (Bot.Player.Gold < ShopWeaponCost)
            return Stop($"{need} costs {ShopWeaponCost:N0} gold: {Bot.Player.Gold:N0} left.");
        if (Bot.Inventory.FreeSlots < 1)
            return Stop($"{need} needs a free inventory slot: the inventory is full.");
        Bot.Log($"[ClassSample] {need} costs {ShopWeaponCost:N0} gold: buying it. It stays in the inventory." +
                (_enhance ? "" : " \"Enhance for each class\" is off: without an enhancement of your level its damage is low."));
        Core.BuyItem("yulgar", ShopWeaponShop, ShopWeapon);
        return Bot.Inventory.Contains(ShopWeapon) && Use(new Weapon(ShopWeapon, "Genesis Sword", 0))
               || !Bot.ShouldExit && Stop($"{need} could not be bought or worn.");
    }

    /// <summary>
    /// ItemID -> iRng of the owned weapons: the client's item objects (inventory and loaded bank), then the ranges this file
    /// already knows. Bank weapons still without one are taken out (one at a time, at most <see cref="MaxBankScan"/> per run),
    /// read and banked again; the range is kept in the file, so each weapon is read once.
    /// </summary>
    private Dictionary<int, int> ReadRanges(List<InventoryItem> banked)
    {
        var ranges = ClientRanges("world.myAvatar.items");
        foreach (var (id, range) in ClientRanges("world.bankinfo.items"))
            ranges.TryAdd(id, range);
        foreach (var p in (_view["weaponRanges"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
            if (int.TryParse(p.Name, out var id) && (int?)p.Value is int r && r >= 0)
                ranges.TryAdd(id, r);
        var unknown = banked.Where(i => !ranges.ContainsKey(i.ID) && _view["weaponRanges"]?[i.ID.ToString()] == null).Take(MaxBankScan).ToList();
        if (unknown.Count == 0)
            return ranges;
        Bot.Log($"[ClassSample] Reading the damage range of {unknown.Count} bank weapon(s); each weapon is read only once.");
        foreach (var item in unknown)
        {
            if (Bot.ShouldExit || Bot.Inventory.FreeSlots < 2)
                break;
            if (!TakeOut(item.ID, item.Name))
                continue;
            var read = ClientRanges("world.myAvatar.items").TryGetValue(item.ID, out var r) ? r : -1;
            if (read >= 0)
                ranges[item.ID] = read;
            Update(f => Child(f, "weaponRanges")[item.ID.ToString()] = read);
            BankBack();
        }
        return ranges;
    }

    private static Dictionary<int, int> ClientRanges(string path)
    {
        var ranges = new Dictionary<int, int>();
        try
        {
            var raw = Bot.Flash.GetGameObject(path);
            if (string.IsNullOrWhiteSpace(raw) || !raw.TrimStart().StartsWith('['))
                return ranges;
            foreach (var obj in JArray.Parse(raw).OfType<JObject>())
                if ((int?)obj["ItemID"] is int id && id > 0 && obj["iRng"] is { Type: JTokenType.Integer or JTokenType.Float or JTokenType.String } rng
                    && int.TryParse(rng.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    ranges[id] = value;
        }
        catch (Exception ex) when (ex is JsonException or InvalidCastException or FormatException)
        {
        }
        return ranges;
    }

    // ------------------------------------------------------------------ gear: wear, swap, restore

    /// <summary>Wears an item in a private /classhall room; CoreBots' Equip tries 5 times, then the worn state is read for 3 s.</summary>
    private bool WearItem(int id)
    {
        if (Bot.Inventory.IsEquipped(id))
            return true;
        if (!GoToHall())
            return false;
        Core.Equip(id);
        // The restore runs from the stop handler, where ShouldExit is already true: it must still wait for the server's
        // answer. On 2026-12-17 the armor was reported "could not put back" before the answer came, and went on seconds later.
        for (var i = 0; i < 12 && (!Bot.ShouldExit || Volatile.Read(ref _restoring) == 1) && !Bot.Inventory.IsEquipped(id); i++)
            Thread.Sleep(250);
        return Bot.Inventory.IsEquipped(id);
    }

    /// <summary>Takes an item out of the bank; it is listed for this account first, so a stop in the middle still banks it later.</summary>
    private bool TakeOut(int id, string name)
    {
        if (_account == null || Bot.Inventory.FreeSlots < 1)
        {
            Bot.Log($"[ClassSample] {name} is in the bank and {(_account == null ? "bank items are not used" : "the inventory is full")}; not used.");
            return false;
        }
        Update(f => Mine(f, "outOfBank")[id.ToString()] = name);
        Core.Unbank(id);
        if (Bot.Inventory.Contains(id))
            return true;
        Bot.Log($"[ClassSample] Could not take {name} out of the bank.");
        Update(f => Mine(f, "outOfBank").Remove(id.ToString()));
        return false;
    }

    /// <summary>Banks every item this account took out that is in the inventory, not worn and not the weapon of the run (Skua's own call: CoreBots' ToBank refuses non-AC weapons).</summary>
    private void BankBack()
    {
        if (_account == null)
            return;
        foreach (var p in (Mine()["outOfBank"] as JObject)?.Properties().ToList() ?? new List<JProperty>())
        {
            if (!int.TryParse(p.Name, out var id) || Bot.Inventory.IsEquipped(id) || _weapon?.Id == id)
                continue;
            if (Bot.Inventory.Contains(id))
                Bot.Inventory.EnsureToBank(id);
            if (Bot.ShouldExit && !Bot.Bank.Contains(id))
                return;
            if (Bot.Inventory.Contains(id))
                Bot.Log($"[ClassSample] Could not bank {p.Value} again; it stays in the inventory.");
            else
                Update(f => Mine(f, "outOfBank").Remove(p.Name));
        }
    }

    private static Dictionary<string, int> WornNow() => Bot.Inventory.Items.Where(i => i.Equipped)
        .GroupBy(Slot).ToDictionary(g => g.Key, g => g.First().ID);

    /// <summary>
    /// Remembers every worn slot. It is also written to the progress file, so a run that is killed (no stop handler) is
    /// cleaned up by the next one (<see cref="RecoverEarlierRun"/>).
    /// </summary>
    private void RememberGear()
    {
        _wornBefore = WornNow();
        var worn = new JObject(_wornBefore.Select(p => new JProperty(p.Key, p.Value)));
        if (_account != null)
            Update(f => Mine(f)["wornBefore"] = worn);
    }

    /// <summary>A run of this account that never put its gear back (killed, crashed): put it back and bank what it took out.</summary>
    private void RecoverEarlierRun()
    {
        if (_account == null || Mine()["wornBefore"] is not JObject left)
            return;
        Bot.Log("[ClassSample] An earlier run did not finish: putting its gear back first.");
        _wornBefore = left.Properties().Where(p => (int?)p.Value is > 0).ToDictionary(p => p.Name, p => (int)p.Value);
        PutGearBack();
        BankBack();
    }

    /// <summary>
    /// For each worn slot (not the class, not the weapon: the phases have their own) whose item has a combat boost, wears an owned
    /// unboosted item of the same slot (inventory first, then the bank). A slot without one keeps its item; the log and the phase
    /// records say so.
    /// </summary>
    private void WearUnboosted()
    {
        _gearNote = new JObject();
        var useBank = _bank && _account != null;
        foreach (var worn in Bot.Inventory.Items.Where(i => i.Equipped).ToList())
        {
            var slot = Slot(worn);
            if (slot is "class" or "weapon")
                continue;
            if (!HasCombatBoost(worn.Meta))
            {
                _gearNote[slot] = new JObject { ["state"] = "ok", ["id"] = worn.ID };
                continue;
            }
            bool Fits(InventoryItem i) => Slot(i) == slot && !i.Equipped && Wearable(i) && !HasCombatBoost(i.Meta);
            var other = Bot.Inventory.Items.Where(Fits).OrderBy(i => i.ID).FirstOrDefault()
                        ?? (useBank ? Bot.Bank.Items.Where(Fits).OrderBy(i => i.ID).FirstOrDefault() : null);
            if (other != null && (Bot.Inventory.Contains(other.ID) || TakeOut(other.ID, other.Name)) && WearItem(other.ID))
            {
                _gearNote[slot] = new JObject { ["state"] = "swapped", ["from"] = worn.ID, ["to"] = other.ID };
                Bot.Log($"[ClassSample] Unboosted gear: {slot} {worn.Name} ({worn.Meta}) swapped for {other.Name} until the end.");
                continue;
            }
            _gearNote[slot] = new JObject { ["state"] = "boosted", ["id"] = worn.ID };
            Bot.Log($"[ClassSample] Unboosted gear: no unboosted {slot} {(other == null ? "owned" : "could be worn")}; {worn.Name} ({worn.Meta}) stays on.");
        }
    }

    /// <summary>
    /// Puts every slot back as it was, then the class, banks what this account took out and forgets the remembered gear when
    /// all is back. Once per run: from the end of <see cref="ScriptMain"/> or from the stop handler, whichever comes first.
    /// </summary>
    private void Restore()
    {
        if (Interlocked.Exchange(ref _restoring, 1) == 1)
            return;
        Bot.Skills.Stop();
        Bot.Options.RestPackets = _restPackets;
        if (_wornBefore.Count == 0)
            return;
        if (_wornBefore.Values.Any(id => !Bot.Inventory.IsEquipped(id)))
            LeaveFight();
        var allBack = PutGearBack();
        _weapon = null; // it goes back to the bank too
        BankBack();
        if (allBack && _account != null)
            Update(f => Mine(f).Remove("wornBefore"));
        Bot.Log(allBack ? "[ClassSample] The gear worn before the run is back on." : "[ClassSample] Some of the gear worn before the run could not be put back; the next run tries again.");
    }

    /// <summary>Wears every remembered slot item that is not worn, the class last. True when everything is back on.</summary>
    private bool PutGearBack()
    {
        var order = _wornBefore.OrderBy(p => p.Key == "class" ? 1 : 0).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
        // Two passes: right after the fight the server refuses equips for a moment ("too soon after combat").
        for (var pass = 1; pass <= 2; pass++)
        {
            if (pass == 2)
            {
                if (order.All(p => Bot.Inventory.IsEquipped(p.Value)))
                    break;
                Thread.Sleep(1500);
            }
            foreach (var (slot, id) in order)
            {
                if (Bot.Inventory.IsEquipped(id))
                    continue;
                if (!Bot.Inventory.Contains(id) && Bot.Bank.Contains(id) && Bot.Inventory.FreeSlots > 0)
                    Core.Unbank(id);
                if (!WearItem(id) && pass == 2)
                    Bot.Log($"[ClassSample] Could not put the {slot} (item #{id}) back on.");
            }
        }
        return order.All(p => Bot.Inventory.IsEquipped(p.Value));
    }

    // ------------------------------------------------------------------ progress file (shared by the clients of this PC)

    /// <summary>The progress file as this client last read it, with its own changes.</summary>
    private JObject _view = new() { ["entries"] = new JObject() };
    /// <summary>Changes not written yet (the file could not be opened); they go with the next write.</summary>
    private readonly List<Action<JObject>> _pending = new();
    private readonly Stopwatch _sinceUpdate = new();
    private bool _readOnce, _saveWarned;

    private static JObject Child(JObject parent, string name)
    {
        if (parent[name] is not JObject child)
            parent[name] = child = new JObject();
        return child;
    }

    private JObject Mine() => _view["accounts"]?[_account ?? "-"] as JObject ?? new JObject();

    private JObject Mine(JObject file, string? section = null)
    {
        var account = Child(Child(file, "accounts"), _account ?? "-");
        return section == null ? account : Child(account, section);
    }

    private JObject Me(JObject file) => Child(Child(file, "clients"), _clientId);

    private void SavePhase(string unit, string phase, JObject record, string status, DateTime start)
    {
        record["status"] = status;
        record["account"] = _account;
        record["scriptVersion"] = Version;
        record["startUtc"] = Utc(start);
        record["endUtc"] = Utc(DateTime.UtcNow);
        Update(f =>
        {
            var entry = Child(Child(f, "entries"), unit);
            var parts = unit.Split('|');
            entry["class"] = parts[0];
            entry["rank"] = int.Parse(parts[1], CultureInfo.InvariantCulture);
            entry["tier"] = parts[2];
            var phases = Child(entry, "phases");
            // The first finished record stays; a finished one replaces a partial one or an outdated one.
            if (!Finished(phases[phase]) || Outdated(unit, phase, phases[phase]))
                phases[phase] = record;
            if (status is "done" or "skipped")
                Mine(f, "done")[$"{unit}/{phase}"] = Utc(DateTime.UtcNow);
        });
    }

    private static string Utc(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static DateTime? ParseUtc(string? text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    /// <summary>Other clients still running: a fresh heartbeat, and another account (an account is in the game only once).</summary>
    private IEnumerable<JObject> LiveOthers(JObject file) =>
        ((file["clients"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
        .Where(p => p.Name != _clientId && p.Value is JObject c && IsLive(c)).Select(p => (JObject)p.Value);

    private bool IsLive(JObject client) =>
        (_account == null || (string?)client["account"] != _account) &&
        ParseUtc((string?)client["utc"]) is { } utc && Math.Abs((DateTime.UtcNow - utc).TotalSeconds) <= ClientExpirySeconds;

    private void Heartbeat()
    {
        Mark();
        if (!_sinceUpdate.IsRunning || _sinceUpdate.Elapsed.TotalSeconds >= HeartbeatSeconds)
            Update();
    }

    private void Leave(JObject file)
    {
        var clients = Child(file, "clients");
        clients.Remove(_clientId);
        if (clients.Count == 0)
            file.Remove("clients");
    }

    /// <summary>
    /// "Start over": forgets the phases while no other client is sampling. A reset less than 15 minutes old is the group's
    /// reset: a client started with the others (or restarted) joins it instead of resetting again. Weapon ranges, the
    /// accounts' items out of the bank and the remembered gear stay; the old file is kept next to it.
    /// </summary>
    private void StartOver(bool reset)
    {
        var outcome = "";
        Update(f =>
        {
            if (!reset)
                return;
            var others = LiveOthers(f).Count();
            if (ParseUtc((string?)f["startedOverUtc"]) is { } at && DateTime.UtcNow - at < StartOverWindow && at - DateTime.UtcNow < TimeSpan.FromMinutes(1))
            {
                outcome = others > 0 ? "Start over: already done a moment ago by another client; joining." : "Start over: already done less than 15 minutes ago; not repeated.";
                return;
            }
            if (others > 0)
            {
                outcome = $"Start over: not done, {others} other client(s) are sampling with this progress file and none of them started over in the last 15 minutes. " +
                          "Stop all clients, then start them together with Start over on.";
                return;
            }
            if (File.Exists(_path) && (f["entries"] as JObject)?.Count > 0)
            {
                File.Copy(_path, _path + ".before-start-over", overwrite: true);
                outcome = $"Start over: the old progress was kept as {_path}.before-start-over.";
            }
            else
                outcome = "Start over: nothing saved yet.";
            f["entries"] = new JObject();
            foreach (var account in ((f["accounts"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()).Select(p => p.Value).OfType<JObject>())
                account.Remove("done");
            f["startedOverUtc"] = Utc(DateTime.UtcNow);
        });
        if (outcome.Length > 0)
            Bot.Log($"[ClassSample] {outcome}");
    }

    /// <summary>
    /// "Redo classes": forgets the records of the named classes once. The file remembers which names were asked for, so the other
    /// clients (the option is the same for all of them) and later starts do not do it again; a name taken out is forgotten.
    /// </summary>
    private void Redo(string text)
    {
        var names = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var log = new List<string>();
        Update(f =>
        {
            log.Clear();
            var asked = Child(f, "redone");
            foreach (var old in asked.Properties().Where(p => !names.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList())
                old.Remove();
            foreach (var name in names)
            {
                if (asked.GetValue(name, StringComparison.OrdinalIgnoreCase) is { } at)
                {
                    log.Add($"Redo classes: {name} was already set to be done again ({at}).");
                    continue;
                }
                var records = new[] { f["entries"] }.Concat(((f["accounts"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()).Select(a => a.Value["done"]))
                    .OfType<JObject>().SelectMany(o => o.Properties())
                    .Where(p => p.Name.StartsWith(name + "|", StringComparison.OrdinalIgnoreCase) && p.Name.Split('/')[0].EndsWith("|fixed", StringComparison.Ordinal)).ToList();
                foreach (var record in records)
                    record.Remove();
                asked[name] = Utc(DateTime.UtcNow);
                log.Add(records.Count > 0 ? $"Redo classes: {name} is done again." : $"Redo classes: nothing is saved for a class named {name}.");
            }
            if (asked.Count == 0)
                f.Remove("redone");
        });
        foreach (var line in log)
            Bot.Log($"[ClassSample] {line}");
    }

    /// <summary>
    /// Every change of the progress goes through here: under a lock all clients of this PC share, the file is read again, the
    /// expired clients are dropped, this client's record is renewed, the change is applied to what was read and the file is
    /// replaced in one step. Nothing another client wrote is lost, because nothing is written from an old copy. When the
    /// file cannot be opened now, the change is kept and goes with the next write.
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
                    Apply(file);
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
            // Applied to this client's copy too, so its own decisions see the change; written with the next update.
            change?.Invoke(_view);
            if (!_saveWarned)
                Bot.Log($"[ClassSample] Progress not saved now ({problem}); it goes with the next change.");
        }
        _saveWarned = problem != null;
    }

    private void Apply(JObject file)
    {
        var clients = Child(file, "clients");
        foreach (var p in clients.Properties().Where(p => p.Name != _clientId && !(p.Value is JObject c && IsLive(c))).ToList())
        {
            p.Remove();
            if ((string?)p.Value["unit"] is { Length: > 0 } unit)
                Bot.Log($"[ClassSample] {unit.Replace("|", " / ")} is free again: the client that had it no longer runs.");
        }
        var me = Me(file);
        me["account"] = _account;
        me["utc"] = Utc(DateTime.UtcNow);
        me["unit"] = _unit;
        me["phase"] = _phase;
        foreach (var change in _pending)
            change(file);
        if (clients.Count == 0)
            file.Remove("clients");
    }

    /// <summary>
    /// Runs <paramref name="body"/> as the only client on this PC that does so for <paramref name="path"/>; false when the lock
    /// stays taken for 10 s. A client that died with the lock leaves it abandoned: Windows hands it on, and the file is whole
    /// because it is only ever replaced in one step.
    /// </summary>
    private static bool WithLock(string path, Action body)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..16];
        using var mutex = new Mutex(false, $@"Global\SkuaSim_ClassSample_{id}");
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

    /// <summary>
    /// The file and its text. No file = a new one. A damaged file is copied aside first; then the last good file (the backup)
    /// is used at the start, else what this client knows.
    /// </summary>
    private (JObject File, string? Text) ReadFile()
    {
        if (!File.Exists(_path))
            return (new JObject { ["entries"] = new JObject() }, null);
        var text = File.ReadAllText(_path);
        try
        {
            var parsed = Parse(text);
            _readOnce = true;
            return (parsed, text);
        }
        catch (JsonException ex)
        {
            var kept = $"{_path}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            File.Copy(_path, kept, overwrite: true);
            JObject? backup = null;
            if (!_readOnce && File.Exists(_path + ".bak"))
            {
                try { backup = Parse(File.ReadAllText(_path + ".bak")); }
                catch (JsonException) { }
            }
            Bot.Log($"[ClassSample] Progress file unreadable ({ex.Message}); kept as {kept}; " +
                    (backup != null ? "using the backup of the last good one." : _readOnce ? "going on with what this client knows." : "starting a new one."));
            _readOnce = true;
            return (backup ?? (JObject)_view.DeepClone(), null);
        }
    }

    /// <summary>Dates stay the text they are, so a file nobody changed is written back the same.</summary>
    private static JObject Parse(string text)
    {
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader);
    }

    /// <summary>Replaces the file in one step when something changed; the file as it was becomes the backup.</summary>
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
        if (text != null)
            File.Copy(_path, _path + ".bak", overwrite: true);
        File.Move(tmp, _path, overwrite: true);
    }

    /// <summary>
    /// A code that is the same every time this account runs the script on this PC and cannot be traced back to the name: the
    /// name hashed with a random key kept in this PC's local folder (<see cref="AccountKeyFile"/>), never next to the progress
    /// file. Null when the name or the key is not available.
    /// </summary>
    private static string? AccountCode()
    {
        var name = Bot.Player.Username;
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var path = Environment.ExpandEnvironmentVariables(AccountKeyFile);
        byte[]? key = null;
        try
        {
            WithLock(path, () =>
            {
                if (File.Exists(path) && File.ReadAllBytes(path) is { Length: 32 } saved)
                {
                    key = saved;
                    return;
                }
                var made = RandomNumberGenerator.GetBytes(32);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, made);
                key = made;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return key == null ? null : Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(name.Trim().ToLowerInvariant())))[..12].ToLowerInvariant();
    }
}
