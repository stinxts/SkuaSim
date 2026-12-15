/*
name: SkuaSim Class Sample
description: Fights real monsters with every class you own (inventory and bank), alone in a private room, so the SkuaSim Collector can record how each class really fights. Version 4 runs the same phases three times, once with your fixed-damage weapon, once with a medium one and once with a high-damage-range one (chosen by iRng from the inventory and bank). In each test every class fights a solo target (the /classhall Testing Dummy, or Chaos Lord Alteon for a class with a Dragonkin bonus), the 15 Frost Spirits of /icestormunder (farm) and a hard-hitting boss (ULTRA Alteon, or ULTRA Sepulchure for a class with a Human bonus; dying there is expected and recorded). A screen your account cannot enter is logged and skipped. Once per class (with the fixed weapon) it also records how HP and mana come back. 3 minutes per phase: 10 phases per class, about 30 minutes. It uses your CoreBots setup (Skua's skill rotation for the class), no gear set and no consumables. It enhances the gear you wear for each class with CoreAdvanced's SmartEnhance, which SPENDS GOLD (option "Enhance for each class"), and stops with a message when less than 300,000 gold is left. Progress is saved after every phase, so you can stop at any time and continue another day. Several clients can run it at once: they split the classes between them. Your character name is never written.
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
/// SkuaSim class sampler, version 4. For each class item in the inventory and bank (sorted by name) it equips the class
/// with CoreBots' real path (SoloClass/FarmClass + EquipClass) and runs the phases below alone in a private room of the
/// phase's map, all with the same length (<c>MinutesPerPhase</c>). The Collector plugin records the fights (its rooms are
/// keyed by map, cell, monster and weapon); this script only sets up the conditions. No boost of any kind is considered:
/// targets are chosen by fight type only.
/// <para>
/// The phases run three times in sequence, the weapon tests (<see cref="Tiers"/>): with the account's fixed-damage weapon
/// (iRng 5 or less), a medium one (iRng 20-60, nearest 35) and a high one (iRng 80 or more, the highest). A tier without such a
/// weapon is logged and skipped. Per tier:
/// </para>
/// <list type="bullet">
/// <item>a solo, a farm and a hard-boss phase, each against the target <see cref="TargetFor"/> gives from the table above
/// (the class item's description only decides Dragonkin / Human / Undead bonuses, see <see cref="RaceBonus"/>). A target that cannot
/// be entered (cell or monster not there after the jump) is logged and skipped for this run; the hard phase ends at the class's
/// first death; the phase record says which target was used and why;</item>
/// <item>fixed-weapon tier only, once per class: regeneration (see <see cref="RegenPhase"/>), one phase split over five
/// steps: auto attack only, in combat without attacking, idle, manual rest requests and Skua's "Rest packets" option.</item>
/// </list>
/// <para>
/// The /classhall dummy phases of version 3 and its "other weapons" pass are only used when the option "Weapon tests" is off.
/// A class without a Farm mode in Skua's skill file gets the mode Skua itself falls back to; the progress file records it.
/// </para>
/// Before a class fights, and again for each weapon of the weapon pass, CoreAdvanced's SmartEnhance gives the worn gear the
/// class's enhancement (see <see cref="Enhance"/>; option <c>AutoEnhance</c>, and CBO's DisableAutoEnhance is respected).
/// The run ends with a message when the gold does not pay for it.
/// <para>
/// Progress is a small JSON file: one entry per "class|rank" with one object per phase, and one entry per
/// "class|rank|w&lt;ItemID&gt;". A fight phase stopped in the middle continues with the time it still misses. Files of
/// versions 1 and 2 still load: a main sample at least as long as today's phases counts as the main phase and a done
/// weapon entry counts as one of the class's weapons. The version 2 mana phase does not count as the regeneration phase
/// (most classes were at full mana in it).
/// </para>
/// <para>
/// Several clients may share the file (see <see cref="Update"/>): every write reads it again and merges, under a lock all
/// clients use. Besides the entries it holds <c>clients</c> (who is sampling which class and phase right now, with a
/// heartbeat) and <c>accounts</c> (what is only true for one account: its weapons out of the bank, why it could not sample
/// a class, which phases it did itself). An account is a code made from its name and a random key that stays on this PC,
/// outside the file (<see cref="AccountCode"/>); the name itself is never written.
/// </para>
/// </summary>
public class SkuaSimClassSample
{
    public const string Version = "4";
    private const string LegacyMap = "classhall";
    private const string SafeCell = "Enter";
    private const string SafePad = "Spawn";
    private const string MainKey = "main";
    private const string RegenKey = "regen";
    private const string ReloadKey = "reload", ReloadClass = "Chrono ShadowHunter";
    /// <summary>Reason of a target phase that could not start; the second one counts as done (like a time cap).</summary>
    private const string TargetUnreachable = "target unreachable: ";
    /// <summary>The weapon tests in running order (see <see cref="PrepareTier"/>).</summary>
    private static readonly string[] Tiers = { "fixed", "medium", "high" };
    private const string Stopped = "script stopped", CapReached = "time cap reached";
    private const int RegenSteps = 5;
    /// <summary>Equip, cell and rotation changes and room joins per class, for the time estimate only.</summary>
    private const int OverheadSeconds = 45;
    /// <summary>Equip, weapon read and cell change per weapon, for the time estimate only.</summary>
    private const int WeaponOverheadSeconds = 10;
    /// <summary>Usual time of the spend steps per class, for the time estimate only, and the most they may fight.</summary>
    private const int SpendEstimateSeconds = 25, SpendMaxSeconds = 90;
    /// <summary>Usual dead time of the Ultra Dummy phase (it kills most classes again and again), for the time estimate only.</summary>
    private const int UltraDeadSeconds = 90;
    /// <summary>A phase that reached its time cap because the class keeps dying counts as done: a repeat ends the same way.</summary>
    private const int DeathsExcuseCap = 3;
    /// <summary>A phase that ran into its time cap this often counts as done, so it is not repeated by every run.</summary>
    private const int MaxCapTries = 2;
    /// <summary>
    /// The spend step aims below these shares of the pools, and stops the rotation when HP is below its one too. Out of
    /// combat 15 % of the max HP and mana came back about every 6 s (Collector timeline of Alpha DOOMmega, 2026-12-12), so
    /// from half the HP three or four steps can be seen. One hit in <see cref="SpendRoom"/> took 234 to 918 HP.
    /// </summary>
    private const double SpendMpBelow = 0.6, SpendHpBelow = 0.5;
    /// <summary>Shares under which a resource is already low enough, before a step in combat and before one out of combat.</summary>
    private const double CombatStepBelow = 0.8, RestStepBelow = 0.65;
    /// <summary>A resource that stays above this share is one the class cannot get down.</summary>
    private const double NearlyFull = 0.95;
    /// <summary>A running client renews its record in the progress file this often; one silent for longer than
    /// <see cref="ClientExpirySeconds"/> was closed or crashed and loses its claims. Longer than any step without a
    /// renewal (CoreBots' equip waits up to about 2 minutes).</summary>
    private const int HeartbeatSeconds = 60, ClientExpirySeconds = 300;
    /// <summary>Random key for <see cref="AccountCode"/>. Not next to the progress file: sending someone that file or its folder does not send the key.</summary>
    private const string AccountKeyFile = @"%LOCALAPPDATA%\SkuaSim\class_sample.key";

    private static IScriptInterface Bot => IScriptInterface.Instance;
    private static CoreBots Core => CoreBots.Instance;
    private static CoreAdvanced Adv => CoreAdvanced.Instance;

    // Not version 3's storage name: Skua keeps saved option values by name, and the old ones would hide the new defaults.
    public string OptionsStorage = "SkuaSimClassSample4";
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<int>("MinutesPerPhase", "Minutes per phase", "Length of every phase below. With 3 minutes and the default phases a class takes about 30 minutes (10 phases: 4 + 3 + 3; the hard boss phase ends at the first death). You can stop at any time: the next run continues where this one stopped.", 3),
        new Option<bool>("TargetSolo", "Solo target", "One phase per weapon test: solo rotation against the /classhall Testing Dummy (Chaos Lord Alteon in /swordhavenfalls for a class with a Dragonkin bonus).", true),
        new Option<bool>("TargetFarm", "Farm target", "One phase per weapon test: farm rotation against the 15 Frost Spirits of /icestormunder.", true),
        new Option<bool>("TargetHard", "Hard boss", "One phase per weapon test: ULTRA Alteon (/alteonbattle), ULTRA Sepulchure (/sepulchurebattle) for a class with a Human bonus. Dying is expected: the phase ends at the first death and it is recorded.", true),
        new Option<bool>("RegenPhase", "HP and mana return", "One phase per class (with the fixed-damage weapon only), split in 5 steps: auto attack only, in combat without attacking, idle, resting by request, resting with Skua's Rest packets option.", true),
        new Option<bool>("WeaponPassFromBank", "Weapons: use the bank", "Also look at bank weapons: each is taken out once to read its damage range and banked again (the weapon of a weapon test stays out while the test runs).", true),
        new Option<int>("WeaponPassBankScan", "Weapons: bank weapons to check", "At most this many bank weapons are checked (only once, about 5 s each; needs 2 free inventory slots).", 60),
        new Option<bool>("UnboostedGear", "Unboosted gear", "Before a class fights, wears owned weapon, armor, helm and cape without damage, race or class boosts (Meta tags such as dmgAll:1.30 or Undead:1.20; gold, rep, cp and exp boosts are fine), so the samples carry no gear boost. A slot with no such item in the inventory keeps what is worn and the progress file says so. The gear worn before is put back when the script ends (CoreBots puts it back on a stop).", true),
        new Option<bool>("ReloadPhase", "Chrono ShadowHunter: Reload with 4 Temporal Rifts", "Only for Chrono ShadowHunter. One phase: builds 4 Temporal Rifts with FMJ Rounds, Reloads (the case that costs mana), then fires Silver Bullet, again and again with the skills used by hand.", true),
        new Option<bool>("AutoEnhance", "Enhance for each class (spends gold)", "Enhance the worn gear and the sampled weapons for each class with CoreAdvanced's SmartEnhance. This spends gold and changes the enhancements of your items for good. With less than 300,000 gold left the script stops and tells you. Does nothing when auto enhance is off in your CBO.", true),
        new Option<int>("PhaseExtraSeconds", "Waiting limit per phase (s)", "Time spent dead, waiting for dummies or changing rooms does not count as phase time. This is the most of it a phase may add.", 120),
        new Option<string>("ProgressPath", "Progress file",
            "Where progress is saved; %VARIABLES% are expanded (empty = VibeSkua\\SkuaSim\\class_sample_progress.json).", ""),
        new Option<bool>("RepeatOtherAccounts", "Repeat classes other accounts already did", "Off: a class that one of your accounts finished at the same rank is skipped by the others, and clients running at the same time split the classes. On: this account samples all its classes itself.", false),
        new Option<bool>("ResetProgress", "Start over", "Forget saved progress and sample every class again. Start all clients together with it on: the first resets, the others join it (within 15 minutes of a reset nothing is reset again). If others are already sampling and none of them started over, nothing is reset.", false),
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

    /// <summary>
    /// <paramref name="Kind"/> = a slot of the target table ("solo", "farm" or "hard"): the target is chosen when the phase runs.
    /// <paramref name="Ids"/> are the MonMapIDs to attack (null = any monster of the cell); <paramref name="Verify"/> = the
    /// screen may be closed to the account, so the phase checks the cell and the monster after the jump and skips when they
    /// are not there (<see cref="PrepareTarget"/>).
    /// </summary>
    private sealed record FightPhase(string Key, string Option, string Label, string Cell, string Pad, ClassType Type,
        string Map = LegacyMap, int[]? Ids = null, bool Verify = false, string? Kind = null);

    /// <summary>One entry of the target table.</summary>
    private sealed record Target(string Key, string Map, string Cell, string Pad, int[]? Ids, ClassType Type);

    /// <summary>
    /// THE target table, the only place to change targets (user decision 2026-12-15). Every Map here must be in the Collector's
    /// CapturedBenchRoom.BenchMaps (Core test 29 checks it by reading this file). Ids are the monsters' real MonMapIDs from the
    /// Collector's data (not the MonsterIDs).
    /// </summary>
    private static readonly Target SoloDummy = new("classhall-r4", LegacyMap, "r4", "Left", null, ClassType.Solo);
    private static readonly Target SoloDragonkin = new("swordhavenfalls-r10", "swordhavenfalls", "r10", "Left", new[] { 1 }, ClassType.Solo); // Chaos Lord Alteon
    private static readonly Target Farm = new("icestormunder-r2", "icestormunder", "r2", "Top", Enumerable.Range(1, 15).ToArray(), ClassType.Farm); // 15 Frost Spirits
    private static readonly Target HardAlteon = new("alteonbattle-enter", "alteonbattle", "Enter", "Spawn", new[] { 1 }, ClassType.Solo); // ULTRA Alteon (Human)
    private static readonly Target HardSepulchure = new("sepulchurebattle-enter", "sepulchurebattle", "Enter", "Spawn", new[] { 1 }, ClassType.Solo); // ULTRA Sepulchure (Undead)

    /// <summary>The phases of a weapon test, in running order; each takes its target from <see cref="TargetFor"/>.</summary>
    private static readonly FightPhase[] TargetPhases =
    {
        new("solo1", "TargetSolo", "solo", "", "", ClassType.Solo, Kind: "solo"),
        new("farm1", "TargetFarm", "farm", "", "", ClassType.Farm, Kind: "farm"),
        new("hard1", "TargetHard", "hard", "", "", ClassType.Solo, Kind: "hard"),
    };

    /// <summary>The races a class item's description says it deals bonus damage to ("Deals bonus damage to Undead monsters"), lower case.</summary>
    internal static HashSet<string> RaceBonus(string? description)
    {
        var races = new HashSet<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(description ?? "",
                     @"bonus damage (?:to|against|vs\.?)\s+([A-Za-z' ,/&]+?)(?=\s+(?:monsters?|enemies|mobs|creatures)\b|[.;:!]|$)",
                     System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            foreach (var part in System.Text.RegularExpressions.Regex.Split(m.Groups[1].Value, @"\s*(?:,|/|&|\band\b|\bor\b)\s*", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                if (part.Trim().Length > 0)
                    races.Add(part.Trim().ToLowerInvariant());
        return races;
    }

    /// <summary>The class being sampled now: the races its item description gives a damage bonus against.</summary>
    private static HashSet<string> _classRaces = new();

    /// <summary>Which target a kind uses for the class: only the race bonus chooses; no other boost logic.</summary>
    private static (Target Target, string Why) TargetFor(string kind)
    {
        bool Has(string race) => _classRaces.Contains(race);
        switch (kind)
        {
            case "solo":
                return Has("dragonkin") || Has("dragon") ? (SoloDragonkin, "bonus vs Dragonkin: Chaos Lord Alteon") : (SoloDummy, "Testing Dummy (no Dragonkin bonus)");
            case "farm":
                return (Farm, "farm target");
            default:
                return Has("human") && !Has("undead") ? (HardSepulchure, "bonus vs Human: Ultra Sepulchure") : (HardAlteon, Has("undead") ? "bonus vs Undead: Ultra Alteon" : "default: Ultra Alteon");
        }
    }

    /// <summary>Where the HP and mana step and the Reload phase fight: the /classhall Testing Dummy.</summary>
    private static FightPhase RegenRoom => new("t-regen", "RegenPhase", SoloDummy.Key, SoloDummy.Cell, SoloDummy.Pad, SoloDummy.Type, SoloDummy.Map, SoloDummy.Ids);

    /// <summary>The map, and the monsters of it, the fight steps work in now (set by <see cref="SetRoom"/>).</summary>
    private static string _map = LegacyMap;
    private static int[]? _ids;
    /// <summary>The weapon test running now ("fixed", "medium", "high"); null = the older /classhall flow. Part of every progress key.</summary>
    private static string? _tier;

    private static void SetRoom(FightPhase room)
    {
        _map = room.Map;
        _ids = room.Ids;
    }

    /// <summary>The single-target room (the /classhall Testing Dummy in the weapon tests), also used for the steps that need a target with light hits.</summary>
    private static FightPhase MainRoom => _tier != null ? RegenRoom : AllPhases[0];
    /// <summary>Where the spend step loses HP and mana: monsters that hit back, but not deadly ones.</summary>
    private static FightPhase SpendRoom => _tier != null ? RegenRoom : AllPhases[^1];

    /// <summary>An owned weapon for the weapon pass; <see cref="Range"/> is the client's <c>iRng</c> (null = not sent).</summary>
    private sealed record WeaponChoice(int Id, string Name, int? Range);

    /// <summary>
    /// What a client claims and runs at a time: one phase of a class at a rank. A fight phase, a weapon, or (both null)
    /// the regeneration phase.
    /// </summary>
    private sealed record Unit(string Name, int Rank, string Step, FightPhase? Fight = null, WeaponChoice? Weapon = null)
    {
        public string Key => $"{SkuaSimClassSample.Key(Name, Rank)}/{Step}";
    }

    /// <summary>The clocks of one phase or step: time that counts, real time and deaths.</summary>
    private sealed class PhaseRun
    {
        public readonly Stopwatch Clock = new Stopwatch();
        public readonly Stopwatch Wall = Stopwatch.StartNew();
        public int Deaths;
        public bool WasAlive = true;
        /// <summary>Phase seconds at the first death, null = none.</summary>
        public int? FirstDeathAt;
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
    /// <summary>The progress as this client last saw it, with its own changes; <see cref="Update"/> merges it with the file.</summary>
    private JObject _progress = new() { ["entries"] = new JObject() };
    /// <summary>This run's name in <c>clients</c>: random, new in every run.</summary>
    private readonly string _clientId = Guid.NewGuid().ToString("N")[..12];
    /// <summary>The account's code; null = it could not be made, and then nothing account-specific is kept.</summary>
    private string? _account;
    private bool _joined, _repeat, _saveWarned;
    private readonly Stopwatch _sinceUpdate = new Stopwatch();
    /// <summary>Phases this run already ran once, classes it worked on, and classes it already said another client has.</summary>
    private readonly HashSet<string> _tried = new(), _worked = new(), _told = new();
    private readonly List<int> _ownerless = new();
    private readonly List<FightPhase> _phases = new();
    private readonly List<int> _fromBank = new();
    private List<WeaponChoice> _weapons = new();
    private InventoryItem? _baseWeapon;
    private bool _weaponsNamed;
    private bool _regen, _weaponPass, _enhance, _unboosted, _reloadPhase, _gearSwapped, _tiers;
    /// <summary>The weapon of the running weapon test, and whether this script took it out of the bank.</summary>
    private WeaponChoice? _tierWeapon;
    private bool _tierFromBank;
    private Func<string, bool> _optionOn = _ => false;
    private bool RegenOn => _regen && (_tier == null || _tier == Tiers[0]);
    private bool ReloadOn => _reloadPhase && (_tier == null || _tier == Tiers[0]);
    private InventoryItem? _originalBaseWeapon;
    /// <summary>What the last <see cref="WearUnboosted"/> did per slot; copied into every phase record (item IDs only, no names).</summary>
    private JObject _unboostedNote = new();
    /// <summary>Set when an enhancement could not be paid: the message for the user; the run ends.</summary>
    private string? _outOfGold;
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
        _originalBaseWeapon = _baseWeapon;
        try
        {
            Run();
        }
        finally
        {
            // On a stop, CoreBots' ScriptStopping handler (StopBotEvent) runs SetOptions(false) and StopBot, which
            // puts back the gear worn before SetOptions(); nothing more is sent from here. Weapons still out of the
            // bank are listed in the progress file and banked by the next run.
            try
            {
                if (!Bot.ShouldExit)
                {
                    Cleanup(originalClass);
                    Bot.Options.RestPackets = restPackets;
                }
            }
            finally
            {
                if (_progressPath.Length > 0)
                    Update(Leave); // also on a stop: frees what this client had claimed (only a file write)
            }
            // Last, because the box waits for the user: the gear is back on and the other clients can go on.
            if (_outOfGold != null && !Bot.ShouldExit)
                Bot.ShowMessageBox(_outOfGold, "SkuaSim Class Sample: out of gold");
        }
    }

    private void Cleanup(string? originalClass)
    {
        LeaveCombat();
        // Put the class worn before the run back on, so the last sampled class is no longer worn and can be banked.
        if (!string.IsNullOrEmpty(originalClass) && Bot.Player.CurrentClass?.Name != originalClass)
            Core.Equip(originalClass);
        if (_gearSwapped)
        {
            // The gear CoreBots saw worn in SetOptions (armor, helm, cape, weapon, class), put back by CoreBots' own method.
            _baseWeapon = _originalBaseWeapon;
            Core.EquipCached();
            _gearSwapped = false;
        }
        EquipBaseWeapon();
        ReturnToBank();
        ReturnWeaponsToBank();
        Core.SetOptions(false);
    }

    /// <summary>Options of the old /classhall flow (version 3): no longer offered, only the tests set them. Not set = this default.</summary>
    private static readonly HashSet<string> LegacyOn = new() { "MainPhase", "UltraPhase", "FarmPhase", "MiniBossPhase" };

    private static T Hidden<T>(string name, T fallback) where T : IConvertible
    {
        // Only the SkuaSim tests set these (environment variable SKUASIM_CLASSSAMPLE_LEGACY, a JSON object): Skua users cannot.
        try
        {
            if (JObject.Parse(Environment.GetEnvironmentVariable("SKUASIM_CLASSSAMPLE_LEGACY") ?? "{}")[name] is { Type: not JTokenType.Null } token)
                return (T)Convert.ChangeType(token.ToObject<object>(), typeof(T), CultureInfo.InvariantCulture);
        }
        catch { }
        return fallback;
    }

    private void Run()
    {
        var config = Bot.Config!;
        _phaseSeconds = Math.Max(1, config.Get<int>("MinutesPerPhase")) * 60;
        _optionOn = o => TargetPhases.Any(p => p.Option == o) ? config.Get<bool>(o) : Hidden(o, LegacyOn.Contains(o));
        _tiers = !Hidden("LegacyDummyFlow", false);
        _regen = config.Get<bool>("RegenPhase");
        _unboosted = config.Get<bool>("UnboostedGear");
        _reloadPhase = config.Get<bool>("ReloadPhase");
        _weaponPass = !_tiers && Hidden("WeaponPass", false);
        _enhance = config.Get<bool>("AutoEnhance") && !(Core.CBOBool("DisableAutoEnhance", out var off) && off);
        _weaponMax = Math.Max(1, Hidden("WeaponPassMaxWeapons", 2));
        _extraSeconds = Math.Max(10, config.Get<int>("PhaseExtraSeconds"));
        _progressPath = Environment.ExpandEnvironmentVariables((config.Get<string>("ProgressPath") ?? "").Trim());
        if (_progressPath.Length == 0)
            _progressPath = Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim", "class_sample_progress.json");
        _repeat = config.Get<bool>("RepeatOtherAccounts");
        Join(config.Get<bool>("ResetProgress"));
        FindOwnerlessWeapons();
        Bot.Options.RestPackets = false; // only the last regeneration step turns it on

        Core.SoloGearOn = false;   // the class only: no gear set from CBO
        Core.FarmGearOn = false;
        Core.SoloUseMode = ClassUseMode.Base;
        Core.FarmUseMode = ClassUseMode.Farm;

        var classes = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => i.Category == ItemCategory.Class && !i.Temp)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ID)
            .ToList();
        var bankScan = config.Get<bool>("WeaponPassFromBank") && _account != null ? Math.Max(0, config.Get<int>("WeaponPassBankScan")) : 0;
        if (!_tiers)
        {
            SetPhases();
            // The weapons are only chosen (and the bank only looked through) when some class still misses one.
            if (_weaponPass && classes.Any(c => Playable(c) && WeaponsDone(c.Name, Rank(c)) < _weaponMax))
                _weapons = ChooseWeapons(Hidden("WeaponPassWeapons", "") ?? "", bankScan);
            RunClasses(classes);
            return;
        }
        LogPlan();
        foreach (var tier in Tiers)
        {
            if (Bot.ShouldExit || _outOfGold != null)
                break;
            _tier = tier;
            try
            {
                if (!PrepareTier(tier, bankScan))
                    continue;
                SetPhases();
                RunClasses(classes);
            }
            finally
            {
                EndTier();
            }
        }
        _tier = null;
    }

    private static bool Playable(InventoryItem i) => !i.Upgrade || Bot.Player.IsMember;

    /// <summary>The fight phases of the current flow that their options switch on.</summary>
    private void SetPhases()
    {
        _phases.Clear();
        _phases.AddRange((_tier != null ? TargetPhases : AllPhases).Where(p => _optionOn(p.Option)));
    }

    /// <summary>Samples every class of <paramref name="classes"/> that still misses phases, in the current weapon test (or the older flow).</summary>
    private void RunClasses(List<InventoryItem> classes)
    {
        LogEstimate(classes.Where(Playable).ToList(), classes.Count);
        var left = classes.ToList();
        foreach (var item in classes.Where(c => !Playable(c) && Units(c.Name, Rank(c)).Count > 0))
        {
            Skip(item.Name, Rank(item), "member-only class, not a member");
            left.Remove(item);
        }
        while (!Bot.ShouldExit)
        {
            var (item, helping) = ClaimNext(left);
            if (item == null)
                break;
            if (!SampleClass(item, helping))
                left.Remove(item);
            if (_outOfGold != null)
            {
                Bot.Log($"[ClassSample] STOPPED: {_outOfGold}");
                return;
            }
        }
        if (Bot.ShouldExit)
            return;
        var busy = left.Where(c => HeldByOther(Key(c.Name, Rank(c))) || (!_repeat && Others().Any(o => WorksOn(o, Key(c.Name, Rank(c))))))
            .Select(c => c.Name).ToList();
        Bot.Log(busy.Count == 0
            ? $"[ClassSample] {TierText}All classes sampled."
            : $"[ClassSample] {TierText}Nothing left for this client. Other clients are still finishing: {string.Join(", ", busy)}.");
    }

    private string TierText => _tier == null || _tierWeapon == null ? "" : $"{_tier} weapon test ({_tierWeapon.Name}, iRng {RangeText(_tierWeapon)}): ";

    /// <summary>The phases each weapon test runs per class and the time they need, once at the start.</summary>
    private void LogPlan()
    {
        var perClass = Tiers.Select(t => TargetPhases.Count(p => _optionOn(p.Option)) + (t == Tiers[0] && _regen ? 1 : 0)).ToList();
        Bot.Log($"[ClassSample] Weapon tests: {string.Join(", ", Tiers.Select((t, i) => $"{t} {perClass[i]} phases"))} per class; " +
                $"{perClass.Sum()} phases, about {perClass.Sum() * _phaseSeconds / 60.0:0} min per class at {_phaseSeconds / 60} min per phase (plus switching).");
    }

    /// <summary>
    /// Logs the expected time: of one class with every phase, and of everything that is still missing if this client did
    /// it alone (clients running together split it).
    /// </summary>
    private void LogEstimate(List<InventoryItem> playable, int found)
    {
        int Seconds(Unit unit, int done) =>
            unit.Weapon != null ? _phaseSeconds - done + WeaponOverheadSeconds
            : unit.Fight == null ? _phaseSeconds + SpendEstimateSeconds
            : _phaseSeconds - done + (unit.Fight.Key == "ultra" ? Math.Min(UltraDeadSeconds, _extraSeconds) : 0);
        var full = OverheadSeconds + _phases.Sum(p => Seconds(new Unit("", 0, p.Key, p), 0)) +
                   (RegenOn ? Seconds(new Unit("", 0, RegenKey), 0) : 0) + _weapons.Sum(w => Seconds(WeaponUnit("", 0, w), 0));
        double total = 0;
        int todo = 0, elsewhere = 0;
        foreach (var item in playable)
        {
            var units = Units(item.Name, Rank(item));
            if (units.Count == 0)
                continue;
            if (HeldByOther(Key(item.Name, Rank(item))))
            {
                elsewhere++;
                continue;
            }
            todo++;
            total += OverheadSeconds + units.Sum(u => Seconds(u, SecondsDone(Record(u))));
        }
        Bot.Log($"[ClassSample] {TierText}{found} classes found, {todo} to do; {_phaseSeconds / 60} min per phase, about {Math.Ceiling(full / 60.0):0} min per class, " +
                $"about {Math.Ceiling(total / 60):0} min ({total / 3600:0.0} h) for this client alone. Stop any time: the next run continues. Progress: {_progressPath}");
        var others = Others().Count();
        if (others > 0 && !_repeat)
            Bot.Log($"[ClassSample] {others} other client(s) sampling now, {elsewhere} of the unfinished classes of this account are with them. The clients split the work, so it takes less time than that.");
    }

    /// <summary>
    /// Claims the next class in one step under the file's lock: the first unfinished one nobody has; when there is none,
    /// one that another client is still sampling, to help with its free phases (the class with the fewest clients first).
    /// Classes already done leave <paramref name="left"/>. Null = nothing left for this client.
    /// </summary>
    private (InventoryItem? Item, bool Helping) ClaimNext(List<InventoryItem> left)
    {
        InventoryItem? item = null;
        var helping = false;
        var log = new List<string>();
        Update(() =>
        {
            foreach (var i in left.ToList())
            {
                var key = Key(i.Name, Rank(i));
                if (Units(i.Name, Rank(i)).Count == 0)
                {
                    left.Remove(i);
                    if (!_worked.Contains(key))
                        log.Add($"{i.Name} (rank {Rank(i)}) already done{(DoneByOther(key) ? " by another account" : "")}, skipped.");
                }
                else if (HeldByOther(key))
                {
                    if (_told.Add(key))
                        log.Add($"{i.Name} (rank {Rank(i)}) is being sampled by another client; left for later.");
                }
                else if (Units(i.Name, Rank(i), free: true).Count > 0)
                {
                    item = i;
                    break;
                }
            }
            if (item == null)
            {
                item = left.Where(i => Units(i.Name, Rank(i), free: true).Count > 0)
                    .OrderBy(i => Others().Count(c => WorksOn(c, Key(i.Name, Rank(i))))).FirstOrDefault();
                helping = item != null;
            }
            Me["class"] = item == null || helping ? null : Key(item.Name, Rank(item));
            Me["phase"] = null;
        });
        foreach (var line in log)
            Bot.Log($"[ClassSample] {line}");
        if (item != null)
        {
            _worked.Add(Key(item.Name, Rank(item)));
            Bot.Log(helping
                ? $"[ClassSample] {item.Name} (rank {Rank(item)}): no free class left, helping the client that samples it."
                : $"[ClassSample] {item.Name} (rank {Rank(item)}): claimed by this client.");
        }
        return (item, helping);
    }

    /// <summary>
    /// Claims the next phase of the class that is missing and that no other client runs; null = none. The client that has
    /// the class goes through the phases in order and a helper from the end, so they meet in the middle.
    /// </summary>
    private Unit? ClaimUnit(string name, int rank, bool helping)
    {
        Unit? unit = null;
        Update(() =>
        {
            var free = Units(name, rank, free: true);
            unit = helping ? free.LastOrDefault() : free.FirstOrDefault();
            Me["phase"] = unit?.Key;
            if (unit != null)
                _tried.Add(unit.Key);
        });
        return unit;
    }

    /// <summary>Samples what is free of a class; false = this run can do nothing more for it.</summary>
    private bool SampleClass(InventoryItem item, bool helping)
    {
        ReturnToBank();
        var name = item.Name;
        _classRaces = RaceBonus(item.Description);
        var cpRank = Rank(item);

        // Take the class out of the bank ourselves, so a full inventory is a reason instead of a CoreBots loop.
        if (!Bot.Inventory.Contains(item.ID))
        {
            if (Bot.Inventory.FreeSlots < 1)
            {
                Skip(name, cpRank, "inventory full, class is in the bank");
                return false;
            }
            Core.Unbank(item.ID);
            if (!Bot.Inventory.Contains(item.ID))
            {
                Skip(name, cpRank, "could not take the class out of the bank");
                return false;
            }
            _fromBank.Add(item.ID);
        }

        SetRoom(MainRoom);
        EnsureSoloRoom();
        LeaveCombat();
        EquipBaseWeapon();
        StartRotation(name, ClassType.Solo);
        if (Bot.ShouldExit)
            return false;
        if (!string.Equals(Bot.Player.CurrentClass?.Name, name, StringComparison.OrdinalIgnoreCase))
        {
            Skip(name, cpRank, "equip failed");
            return false;
        }
        var rank = Bot.Player.CurrentClassRank;
        if (rank != cpRank)
        {
            // The entry goes under the rank the client shows, so that is what has to be claimed.
            Update(() =>
            {
                helping = HeldByOther(Key(name, rank));
                Me["class"] = helping ? null : Key(name, rank);
            });
            if (Units(name, rank).Count == 0)
            {
                Bot.Log($"[ClassSample] {name} (rank {rank}) already done, skipped.");
                return false;
            }
        }
        if (_unboosted)
            WearUnboosted(name);
        if (!Enhance(name))
            return false;
        Bot.Sleep(3000); // the Collector reads the equipped class and weapon in a 2 s window

        while (!Bot.ShouldExit && _outOfGold == null && ClaimUnit(name, rank, helping) is { } unit)
        {
            if (unit.Weapon != null)
            {
                WeaponPhase(unit);
                continue;
            }
            if (!BaseWeaponWorn) // a helper does the weapons first
            {
                LeaveCombat();
                EquipBaseWeapon();
                Bot.Sleep(3000);
            }
            if (unit.Fight != null)
                RunFightPhase(unit, unit.Fight);
            else if (unit.Step == ReloadKey)
                ReloadPhase(unit);
            else
                RegenPhase(unit);
        }
        if (!Bot.ShouldExit)
            LeaveCombat();
        return rank == cpRank;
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

    // ------------------------------------------------------------------ enhancements

    /// <summary>The most expensive single enhancement (Vainglory, Penitence, Vim, Anima… at level 100; Collector shop data).</summary>
    private const int TopEnhancementCost = 300_000;

    /// <summary>
    /// Enhances the worn gear for the class with CoreAdvanced's SmartEnhance (called directly: its EquipClass hook is
    /// commented out in CoreAdvanced). SmartEnhance does not say when the gold was missing, but with at least
    /// <see cref="TopEnhancementCost"/> left afterwards every enhancement was paid. Less than that = out of gold: false,
    /// and the run ends with a message.
    /// </summary>
    private bool Enhance(string name)
    {
        if (!_enhance)
            return true;
        Heartbeat();
        Adv.SmartEnhance(name);
        Heartbeat();
        var gold = Bot.Player.Gold;
        if (Bot.ShouldExit || gold >= TopEnhancementCost)
            return true;
        _outOfGold = $"Out of gold while enhancing for {name}: {gold:N0} left, and one enhancement costs up to {TopEnhancementCost:N0}. " +
                     "The progress is saved: get more gold and start the script again to continue.";
        return false;
    }

    // ------------------------------------------------------------------ fights

    private void RunFightPhase(Unit unit, FightPhase phase)
    {
        var (name, rank) = (unit.Name, unit.Rank);
        string? target = null, why = null;
        if (phase.Kind != null)
        {
            var pick = ChooseTarget(name, rank, phase.Kind, phase);
            if (pick.Phase == null)
            {
                Bot.Log($"[ClassSample] {name} (rank {rank}): {phase.Kind} phase skipped: {pick.Reason}.");
                var skipRun = new PhaseRun();
                skipRun.Clock.Stop();
                SavePhase(unit, phase.Kind, new JObject { ["kind"] = phase.Kind }, skipRun, DateTime.UtcNow, ("partial", TargetUnreachable + pick.Reason));
                return;
            }
            (phase, target, why) = (pick.Phase!, pick.Phase!.Label, pick.Reason);
        }
        StartRotation(name, phase.Type);
        var (requested, used) = RotationMode(name, phase.Type);
        var run = new PhaseRun { Before = SecondsDone(Record(unit)) };
        Bot.Log($"[ClassSample] {name} (rank {rank}): {phase.Label}, {_phaseSeconds - run.Before} s, {used} rotation{(why == null ? "" : $" ({why})")}.");
        var record = new JObject { ["cell"] = phase.Cell, ["modeRequested"] = requested, ["modeUsed"] = used };
        if (phase.Map != LegacyMap)
            record["map"] = phase.Map;
        if (target != null)
        {
            record["kind"] = phase.Kind;
            record["target"] = target;
            record["selectorReason"] = why;
        }
        AddGearNote(record);
        var start = DateTime.UtcNow;
        if (Bot.ShouldExit)
            return;
        try
        {
            Fight(run, phase, _phaseSeconds - run.Before, phase.Kind == "hard" ? () => run.Deaths > 0 : null);
        }
        finally
        {
            // Also runs when a stop cancels the script in the middle (Skua cancels a Sleep): saved as partial.
            run.Clock.Stop();
            if (run.FirstDeathAt != null)
                record["firstDeathSeconds"] = run.FirstDeathAt;
            SavePhase(unit, phase.Label, record, run, start, FightResult(run, phase.Kind == "hard"));
        }
    }

    private readonly HashSet<string> _unreachable = new();

    /// <summary>
    /// The target of the kind for the class (<see cref="TargetFor"/>), entered with <see cref="PrepareTarget"/>. One that cannot be
    /// entered is logged, remembered for this run and skipped (Phase null). The reason is recorded in the phase.
    /// </summary>
    private (FightPhase? Phase, int Index, string Reason) ChooseTarget(string name, int rank, string kind, FightPhase slot)
    {
        var (t, why) = TargetFor(kind);
        if (_unreachable.Contains(t.Key))
            return (null, 0, $"{t.Key} not reachable earlier");
        var phase = slot with { Label = t.Key, Cell = t.Cell, Pad = t.Pad, Type = t.Type, Map = t.Map, Ids = t.Ids };
        var problem = PrepareTarget(phase);
        if (problem == null)
            return (phase, 0, why);
        _unreachable.Add(t.Key);
        Bot.Log($"[ClassSample] {name} (rank {rank}): target {t.Key} skipped: {problem}.");
        return (null, 0, $"{t.Key}: {problem}");
    }

    private (string Status, string? Reason) FightResult(PhaseRun run, bool endsAtDeath = false) =>
        run.Before + run.Clock.Elapsed.TotalSeconds >= _phaseSeconds ? ("done", null)
        : endsAtDeath && run.Deaths > 0 ? ("done", $"the class died after {run.FirstDeathAt} s (hard target: the phase ends at the first death)")
        : Bot.ShouldExit ? ("partial", Stopped)
        : run.Deaths >= DeathsExcuseCap ? ("done", $"{CapReached} after {run.Deaths} deaths")
        : ("partial", CapReached);

    /// <summary>
    /// Fights the dummies of <paramref name="room"/> until the fighting time, the time cap, <paramref name="stopWhen"/> or
    /// a stop. Only time alive, alone in the room, in the cell and with a dummy alive counts.
    /// </summary>
    private void Fight(PhaseRun run, FightPhase room, double seconds, Func<bool>? stopWhen = null)
    {
        SetRoom(room);
        var active = TimeSpan.FromSeconds(seconds);
        var cap = TimeSpan.FromSeconds(seconds + _extraSeconds);
        while (!Bot.ShouldExit && run.Clock.Elapsed < active && run.Wall.Elapsed < cap && (stopWhen == null || !stopWhen()))
        {
            Heartbeat();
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
        var target = Bot.Monsters.CurrentAvailableMonsters.Where(m => _ids == null || _ids.Contains(m.MapID)).OrderBy(m => m.MapID).FirstOrDefault();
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
            {
                run.Deaths++;
                run.FirstDeathAt ??= run.Seconds;
            }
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
    /// Joins an empty private room of the phase's map, jumps to its cell and pad and checks that the player is in the cell
    /// and the monster is there. Null = ready; else the reason, and the caller logs it and skips the phase: no retry, no
    /// crash. Whether a free account may enter the screens of the hard-hitting bosses is not verified, which is why this runs
    /// for every target phase; the pads are the ones the Collector captured.
    /// </summary>
    private string? PrepareTarget(FightPhase phase)
    {
        SetRoom(phase);
        Bot.Skills.Stop();
        Bot.Combat.CancelTarget();
        EnsureSoloRoom();
        if (Bot.ShouldExit)
            return null;
        if (!IsAlone())
            return $"could not join an empty /{phase.Map} room";
        Bot.Map.Jump(phase.Cell, phase.Pad);
        for (var i = 0; i < 16 && !Bot.ShouldExit && !string.Equals(Bot.Player.Cell, phase.Cell, StringComparison.OrdinalIgnoreCase); i++)
            Bot.Sleep(250);
        if (Bot.ShouldExit)
            return null;
        if (!string.Equals(Bot.Player.Cell, phase.Cell, StringComparison.OrdinalIgnoreCase))
            return $"after the jump to {phase.Cell} (pad {phase.Pad}) the player is in cell {Bot.Player.Cell}";
        Bot.Sleep(500);
        if (!Bot.Monsters.CurrentMonsters.Any(m => phase.Ids == null || phase.Ids.Contains(m.MapID)))
            return $"monster(s) {(phase.Ids == null ? "" : string.Join("/", phase.Ids))} not in cell {phase.Cell}";
        return null;
    }

    /// <summary>
    /// Stops the skills, goes to the map's entry cell (no dummies) and waits until the fight is over, at most 10 s.
    /// CoreBots' JumpWait remembers its last jump and does nothing when asked for the same cell again, after which its
    /// equip waits about 2 minutes in front of the dummy; leaving first avoids that.
    /// </summary>
    private void LeaveCombat()
    {
        Bot.Skills.Stop();
        // A target map's boss stands in its entry cell (ULTRA Alteon, ULTRA Sepulchure) and keeps the player in combat: leave the map.
        if (!string.Equals(_map, LegacyMap, StringComparison.OrdinalIgnoreCase))
        {
            SetRoom(RegenRoom);
            EnsureSoloRoom();
        }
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
        string.Equals(Bot.Map.Name, _map, StringComparison.OrdinalIgnoreCase) && Bot.Map.PlayerCount <= 1;

    /// <summary>
    /// Keeps the current private room while nobody else is in it, else joins a new one (random number, up to 10 tries).
    /// Skua's Map.Join does nothing when the map is already loaded, so a room change inside the map sends the join
    /// request directly and checks the room number. The skills are left as they are.
    /// </summary>
    private void EnsureSoloRoom()
    {
        for (var i = 0; i < 10 && !Bot.ShouldExit; i++)
        {
            if (IsAlone())
                return;
            Heartbeat();
            var room = _rng.Next(100000, 1000000);
            Core.PrivateRoomNumber = room;
            if (!string.Equals(Bot.Map.Name, _map, StringComparison.OrdinalIgnoreCase))
                Core.Join($"{_map}-{room}", SafeCell, SafePad, ignoreCheck: true);
            else
            {
                JumpToSafety();
                Bot.Wait.ForActionCooldown(GameActions.Transfer);
                Bot.Map.JoinPacket($"{_map}-{room}", SafeCell, SafePad);
                for (var w = 0; w < 40 && (Bot.Map.RoomNumber != room || !Bot.Map.Loaded) && !Bot.ShouldExit; w++)
                    Bot.Sleep(250);
                Bot.Sleep(1000);
            }
            if (IsAlone())
            {
                Bot.Log($"[ClassSample] Joined {_map}-{Bot.Map.RoomNumber}.");
                return;
            }
        }
        if (!Bot.ShouldExit)
            Bot.Log($"[ClassSample] Could not find an empty /{_map} room after 10 tries.");
    }

    // ------------------------------------------------------------------ HP and mana return

    /// <summary>
    /// How HP and mana come back, one condition at a time, for the Collector's HP and mana timeline; the phase's time is
    /// split evenly over (1) auto attack only; (2) in combat without attacking; (3) out of combat; (4) out of combat with a
    /// rest request every 5 s; (5) out of combat with Skua's "Rest packets" option on. At full HP and mana nothing can
    /// come back, so before a step that would start full the spend step fights in <see cref="SpendRoom"/> (extra time,
    /// limited). The start and end of each step are recorded, with whether each resource really was below its maximum. HP and
    /// mana come back by themselves as soon as the fight is over, so a step out of combat takes its start values before it
    /// leaves the fight.
    /// </summary>
    private void RegenPhase(Unit unit)
    {
        var (name, rank) = (unit.Name, unit.Rank);
        var seconds = _phaseSeconds / RegenSteps;
        SetRoom(MainRoom);
        Bot.Log($"[ClassSample] {name} (rank {rank}): HP and mana return, {RegenSteps} steps of {seconds} s.");
        var steps = new JObject();
        var record = new JObject { ["stepSeconds"] = seconds, ["steps"] = steps };
        AddGearNote(record);
        var run = new PhaseRun();
        var start = DateTime.UtcNow;
        var spend = new SpendState();
        var finished = false;
        try
        {
            Spend(name, spend, SpendMpBelow, CombatStepBelow);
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

            Spend(name, spend, RestStepBelow, RestStepBelow);
            RegenStep(run, steps, "idle", SafeCell, SafePad, seconds, untilFull: true, OutOfCombat);

            Spend(name, spend, RestStepBelow, RestStepBelow);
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

            Spend(name, spend, RestStepBelow, RestStepBelow);
            Bot.Options.RestPackets = true;
            RegenStep(run, steps, "restPackets", SafeCell, SafePad, seconds, untilFull: true, OutOfCombat);
            finished = !Bot.ShouldExit;
        }
        finally
        {
            Bot.Options.RestPackets = false;
            run.Clock.Stop();
            var capped = steps.Properties().Any(p => (string?)p.Value["end"] == "cap");
            SavePhase(unit, "HP and mana return", record, run, start,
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
    /// <paramref name="untilFull"/> (a step out of combat) the start values are the ones of the fight it leaves, and it ends
    /// 3 s after HP and mana are full (nothing more to see).
    /// </summary>
    private void RegenStep(PhaseRun total, JObject steps, string key, string cell, string pad, int seconds, bool untilFull, Func<bool> tick)
    {
        var run = new PhaseRun();
        var cap = TimeSpan.FromSeconds(seconds + _extraSeconds);
        while (!Bot.ShouldExit && run.Wall.Elapsed < cap && (!untilFull || !Bot.Player.Alive) && !Ready(run, cell, pad)) { }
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
            Heartbeat();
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
            Fight(run, SpendRoom, Math.Min(15, state.SecondsLeft), () => run.Deaths > 0 || MpLow(SpendMpBelow) || HpLow(SpendHpBelow));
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

    /// <summary>The class fought again with one of the chosen weapons, in the single-target room with the solo rotation.</summary>
    // ------------------------------------------------------------------ unboosted gear

    /// <summary>Meta keys that change no fight: the gold, reputation, class point and experience boosts and "chance".</summary>
    private static readonly string[] HarmlessBoosts = { "gold", "rep", "cp", "exp", "chance" };

    /// <summary>
    /// Whether an item's <c>Meta</c> (the real item field, e.g. "dmgAll:1.30", "Undead:1.20", "Chaos:1.15,gold:1.30") holds a boost
    /// that can change the damage of a fight: any "key:number" whose key is not one of <see cref="HarmlessBoosts"/>. In the
    /// collected data the keys are dmgAll and the races Chaos, Human, Elemental, Undead, Dragonkin, Drakath and Orc.
    /// </summary>
    private static bool HasCombatBoost(string? meta)
    {
        if (string.IsNullOrWhiteSpace(meta))
            return false;
        foreach (var part in meta.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = part.IndexOf(':');
            if (colon <= 0 || !double.TryParse(part[(colon + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                continue;
            if (!HarmlessBoosts.Contains(part[..colon].Trim(), StringComparer.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Wears, for each of weapon, armor, helm and cape, an owned item of the inventory without a combat boost when the worn one
    /// has one. Among the candidates it takes the one closest to the worn item for the class's enhancement (same enhancement
    /// pattern, then the higher level, then the lower ID), so SmartEnhance goes on working on whatever is worn. A slot with no
    /// such item keeps what is worn; <see cref="_unboostedNote"/> records "ok", "swapped" (item IDs), "none", "empty" or "failed"
    /// per slot. Bank items are not used. The gear is put back by <see cref="Cleanup"/> (CoreBots' EquipCached) or, on a stop, by
    /// CoreBots itself.
    /// </summary>
    private void WearUnboosted(string className)
    {
        var slots = new (string Name, Func<InventoryItem, bool> Is)[]
        {
            ("weapon", IsWeapon),
            ("armor", i => i.Category == ItemCategory.Armor),
            ("helm", i => i.Category == ItemCategory.Helm),
            ("cape", i => i.Category == ItemCategory.Cape),
        };
        var note = new JObject();
        foreach (var (slot, isSlot) in slots)
        {
            var worn = Bot.Inventory.Items.FirstOrDefault(i => i.Equipped && isSlot(i));
            if (worn == null)
            {
                note[slot] = new JObject { ["state"] = "empty" };
                continue;
            }
            if (slot == "weapon" && _tier != null)
            {
                note[slot] = new JObject { ["state"] = "tier", ["id"] = worn.ID }; // the weapon test chose it by damage range
                continue;
            }
            if (!HasCombatBoost(worn.Meta))
            {
                note[slot] = new JObject { ["state"] = "ok", ["id"] = worn.ID };
                continue;
            }
            var candidate = Bot.Inventory.Items
                .Where(i => isSlot(i) && !i.Equipped && !i.Temp && !i.House && (!i.Upgrade || Bot.Player.IsMember) && !HasCombatBoost(i.Meta))
                .OrderBy(i => i.EnhancementPatternID == worn.EnhancementPatternID ? 0 : 1)
                .ThenByDescending(i => i.Level)
                .ThenBy(i => i.ID)
                .FirstOrDefault();
            if (candidate == null)
            {
                note[slot] = new JObject { ["state"] = "none", ["id"] = worn.ID };
                continue;
            }
            Core.Equip(candidate.ID);
            if (Bot.Inventory.Items.Any(i => i.ID == candidate.ID && i.Equipped))
            {
                _gearSwapped = true;
                if (slot == "weapon")
                    _baseWeapon = Bot.Inventory.Items.First(i => i.ID == candidate.ID);
                note[slot] = new JObject { ["state"] = "swapped", ["from"] = worn.ID, ["to"] = candidate.ID };
            }
            else
            {
                note[slot] = new JObject { ["state"] = "failed", ["id"] = worn.ID };
            }
        }
        _unboostedNote = note;
        var unboosted = note.Properties().Where(p => (string?)p.Value["state"] is "ok" or "swapped" or "empty").Select(p => p.Name).ToList();
        var boosted = note.Properties().Where(p => (string?)p.Value["state"] is "none" or "failed").Select(p => p.Name).ToList();
        Bot.Log($"[ClassSample] {className}: unboosted gear: {(unboosted.Count == 0 ? "no slot" : string.Join(", ", unboosted))}" +
                $"{(boosted.Count == 0 ? "." : $"; still boosted (no unboosted item): {string.Join(", ", boosted)}.")}");
    }

    private void AddGearNote(JObject record)
    {
        if (_unboosted)
            record["unboostedGear"] = _unboostedNote.DeepClone();
    }

    // ------------------------------------------------------------------ Chrono ShadowHunter: Reload with 4 Temporal Rifts

    /// <summary>
    /// Chrono ShadowHunter's skills by slot, from the Collector's captured skill list (aa Fire!, 1 Reload, 2 Tracer Rounds,
    /// 3 FMJ Rounds, 4 Silver Bullet). Each cycle builds Temporal Rifts with FMJ Rounds (Tracer Rounds when FMJ is on its
    /// cooldown) up to the 4 that make Reload enter Gunslinger Stance, waits so that the rifts do not run out (10 s) before
    /// Reload is ready (6 s), uses Reload with Skua's own UseSkill, and 2.5 s later Silver Bullet. Fire! is not used: the
    /// rotation is stopped (as in the regeneration phase) so the skills happen in this order.
    /// </summary>
    private void ReloadPhase(Unit unit)
    {
        var (name, rank) = (unit.Name, unit.Rank);
        var start = DateTime.UtcNow;
        var before = SecondsDone(Record(unit));
        var record = new JObject { ["cell"] = MainRoom.Cell, ["skills"] = "FMJ Rounds x4, Reload, Silver Bullet" };
        AddGearNote(record);
        SetRoom(MainRoom);
        StartRotation(name, ClassType.Solo);
        Bot.Skills.Stop();
        Bot.Log($"[ClassSample] {name} (rank {rank}): Reload with 4 Temporal Rifts, {_phaseSeconds - before} s.");
        var run = new PhaseRun { Before = before };
        var sinceReload = Stopwatch.StartNew();
        int reloads = 0, withFour = 0;
        var silverDone = true;
        try
        {
            var active = TimeSpan.FromSeconds(_phaseSeconds - before);
            var cap = TimeSpan.FromSeconds(_phaseSeconds - before + _extraSeconds);
            while (!Bot.ShouldExit && run.Clock.Elapsed < active && run.Wall.Elapsed < cap)
            {
                Heartbeat();
                if (!Ready(run, MainRoom.Cell, MainRoom.Pad))
                    continue;
                if (!Bot.Player.HasTarget && !AttackAny())
                {
                    run.Clock.Stop();
                    Bot.Sleep(250);
                    continue;
                }
                run.Clock.Start();
                var rifts = Bot.Self.GetAuraStacks("Temporal Rift");
                if (rifts >= 4 && Bot.Skills.CanUseSkill(1))
                {
                    if (Bot.Skills.UseSkill(1))
                    {
                        reloads++;
                        withFour++;
                        sinceReload.Restart();
                        silverDone = false;
                        Bot.Sleep(2500); // Gunslinger Stance lasts 2 s
                        continue;
                    }
                }
                else if (!silverDone && sinceReload.ElapsedMilliseconds >= 2500)
                {
                    if (Bot.Skills.CanUseSkill(4))
                        Bot.Skills.UseSkill(4);
                    silverDone = true;
                }
                else if (rifts < 4 && silverDone && sinceReload.ElapsedMilliseconds >= 2000)
                {
                    if (Bot.Skills.CanUseSkill(3))
                        Bot.Skills.UseSkill(3);
                    else if (Bot.Skills.CanUseSkill(2))
                        Bot.Skills.UseSkill(2);
                }
                Bot.Sleep(250);
            }
        }
        finally
        {
            run.Clock.Stop();
            record["reloadsWithFourRifts"] = withFour;
            record["reloads"] = reloads;
            SavePhase(unit, "Reload with 4 Temporal Rifts", record, run, start, FightResult(run));
        }
    }

    private void WeaponPhase(Unit unit)
    {
        var (name, rank, weapon) = (unit.Name, unit.Rank, unit.Weapon!);
        var (requested, used) = RotationMode(name, ClassType.Solo);
        var start = DateTime.UtcNow;
        var before = SecondsDone(Record(unit));
        var record = new JObject
        {
            ["weaponId"] = weapon.Id, ["weaponName"] = weapon.Name, ["weaponRange"] = weapon.Range, ["cell"] = MainRoom.Cell,
            ["modeRequested"] = requested, ["modeUsed"] = used
        };
        AddGearNote(record);
        SetRoom(MainRoom);
        LeaveCombat();
        if (!Bot.Inventory.Contains(weapon.Id))
        {
            var banked = Bot.Bank.Items.FirstOrDefault(i => i.ID == weapon.Id);
            if (banked == null || !TakeWeaponFromBank(banked))
            {
                SkipWeapon(unit, "weapon not in the inventory");
                return;
            }
        }
        Core.Equip(weapon.Id);
        if (!Bot.Inventory.Items.Any(i => i.ID == weapon.Id && i.Equipped))
        {
            SkipWeapon(unit, "weapon equip failed");
            return;
        }
        if (!Enhance(name)) // the same enhancement as the worn weapon: only the weapon itself differs
            return;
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
            SavePhase(unit, $"weapon {weapon.Name}", record, run, start, FightResult(run));
        }
    }

    private static string RangeText(WeaponChoice weapon) => weapon.Range?.ToString() ?? "unknown";

    /// <summary>
    /// The weapons the class still has to fight with: none once it has its number of done weapons. With
    /// <paramref name="free"/> a weapon another client is using for the class now counts as done.
    /// </summary>
    private List<WeaponChoice> WeaponsLeft(string name, int rank, bool free)
    {
        var claimed = free && !_repeat
            ? Others().Select(c => (string?)c["phase"] ?? "").Where(p => p.StartsWith($"{Key(name, rank)}/w", StringComparison.Ordinal)).ToHashSet()
            : new HashSet<string>();
        var left = _weapons.Where(w => !IsDone(Record(WeaponUnit(name, rank, w))) && !claimed.Contains(WeaponUnit(name, rank, w).Key)).ToList();
        return _weaponsNamed ? left : left.Take(Math.Max(0, _weaponMax - WeaponsDone(name, rank) - claimed.Count)).ToList();
    }

    private static Unit WeaponUnit(string name, int rank, WeaponChoice weapon) => new(name, rank, $"w{weapon.Id}", null, weapon);

    private int WeaponsDone(string name, int rank) => _repeat && _account != null
        ? Properties(Peek("phases")).Count(p => p.Name.StartsWith($"{Key(name, rank)}/w", StringComparison.Ordinal) && IsDone(p.Value))
        : Entries.Properties().Count(p => p.Name.StartsWith($"{Key(name, rank)}|w", StringComparison.Ordinal) && IsDone(p.Value));

    private static readonly HashSet<string> WeaponCategories = new(StringComparer.OrdinalIgnoreCase)
        { "Sword", "Axe", "Dagger", "Gun", "HandGun", "Rifle", "Bow", "Mace", "Polearm", "Staff", "Wand", "Whip", "Gauntlet" };

    /// <summary>A real weapon: the weapon group, a weapon category (lore scrolls and the like are in the weapon group too).</summary>
    private static bool IsWeapon(InventoryItem item) =>
        string.Equals(item.ItemGroup, "Weapon", StringComparison.OrdinalIgnoreCase) && WeaponCategories.Contains(item.Category.ToString())
        && !item.Name.Contains("Lore Scroll", StringComparison.OrdinalIgnoreCase);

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
            var read = ReadWeaponRanges().TryGetValue(item.ID, out var range) ? range : -1;
            Update(() => KnownRanges[item.ID.ToString()] = read);
            BankWeapon(item.ID);
            done++;
        }
        Bot.Log($"[ClassSample] Checked {done} bank weapon(s).");
    }

    /// <summary>ItemID → damage range: a fact of the game, so all accounts share it.</summary>
    private JObject KnownRanges => Child(_progress, "weaponRanges");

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

    private const string OutOfBank = "weaponsOutOfBank", OwnerlessChecked = "ownerlessWeaponsChecked";

    /// <summary>Takes a weapon out of the bank and remembers it for this account, so it is banked again at the end, or by the next run after a stop.</summary>
    private bool TakeWeaponFromBank(InventoryItem item)
    {
        if (Bot.Inventory.FreeSlots < 1)
            return false;
        Update(() => Mine(OutOfBank)[item.ID.ToString()] = item.Name); // written first: a stop during the move must not lose it
        Core.Unbank(item.ID);
        if (Bot.Inventory.Contains(item.ID))
            return true;
        if (!Bot.ShouldExit)
        {
            Bot.Log($"[ClassSample] Could not take weapon \"{item.Name}\" out of the bank.");
            Update(() => Mine(OutOfBank).Remove(item.ID.ToString()));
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
        Update(() => Peek(OutOfBank)?.Remove(id.ToString()));
    }

    private void ReturnWeaponsToBank()
    {
        foreach (var id in Properties(Peek(OutOfBank)).Select(p => int.Parse(p.Name)).ToList())
            BankWeapon(id);
        foreach (var id in _ownerless)
        {
            BankWeapon(id);
            if (!Bot.ShouldExit && !Bot.Inventory.Contains(id))
                Update(() => Mine(OwnerlessChecked)[id.ToString()] = true);
        }
    }

    /// <summary>
    /// Files written before 2026-12-12 list weapons out of the bank without saying whose they are. Each account looks at
    /// such a weapon once, and that list itself is never changed:
    /// <list type="bullet">
    /// <item>not in its inventory: it is not this account's. Noted, so one it gets later is left alone;</item>
    /// <item>in its inventory and worn: left alone, and looked at again by the next run;</item>
    /// <item>in its inventory, not worn: banked at the end, once. The account may keep it there for its own reasons, but
    /// nothing in the file tells the two cases apart, a weapon in the bank is not lost, and the log names it. If the user
    /// takes it out again it stays out.</item>
    /// </list>
    /// </summary>
    private void FindOwnerlessWeapons()
    {
        if (_account == null || !Bot.Inventory.Items.Any())
            return;
        var notOurs = new List<string>();
        foreach (var entry in Properties(_progress[OutOfBank]).Where(p => Peek(OwnerlessChecked)?[p.Name] == null && Peek(OutOfBank)?[p.Name] == null))
        {
            if (!int.TryParse(entry.Name, out var id))
                continue;
            if (!Bot.Inventory.Contains(id))
                notOurs.Add(entry.Name);
            else if (!Bot.Inventory.Items.Any(i => i.ID == id && i.Equipped))
            {
                _ownerless.Add(id);
                Bot.Log($"[ClassSample] Weapon \"{entry.Value}\" goes to the bank at the end: it is in the inventory, and an earlier run took it out of the bank of an account it did not note.");
            }
        }
        if (notOurs.Count > 0)
            Update(() =>
            {
                foreach (var id in notOurs)
                    Mine(OwnerlessChecked)[id] = true;
            });
    }

    /// <summary>
    /// Wears a weapon. CoreBots' Equip already tries 5 times (about 8 s); the inventory is then read again for up to 3 s,
    /// because the equip is asynchronous. One call only, so a weapon that cannot be worn costs about 11 s, not more.
    /// </summary>
    private static bool WearWeapon(int id)
    {
        Core.Equip(id);
        for (var i = 0; i < 12 && !Bot.ShouldExit; i++)
        {
            if (Bot.Inventory.Items.Any(x => x.ID == id && x.Equipped))
                return true;
            Bot.Sleep(250);
        }
        return Bot.Inventory.Items.Any(x => x.ID == id && x.Equipped);
    }

    /// <summary>At most this many weapons are tried per weapon test, so the client never stands still long enough for a watchdog to step in.</summary>
    private const int MaxWearTries = 3;

    /// <summary>
    /// Wears the weapon of a weapon test: of the inventory and the bank (<c>iRng</c> read as for <see cref="ChooseWeapons"/>;
    /// bank weapons are checked once, up to <paramref name="bankScan"/>), fixed = the lowest range of 5 or less, medium = the
    /// range from 20 to 60 nearest 35, high = the highest range of 80 or more. A weapon without a combat boost (Meta) is
    /// preferred; a boosted one is used only when it is the only one of the range, and the log says so. It becomes
    /// <see cref="_baseWeapon"/>. False (and a log line) when there is none: that test is skipped, nothing is farmed.
    /// </summary>
    private bool PrepareTier(string tier, int bankScan)
    {
        var text = tier switch { "fixed" => "iRng 5 or less", "medium" => "iRng 20 to 60", _ => "iRng 80 or more" };
        LeaveCombat();
        var owned = Bot.Inventory.Items.Where(Usable).ToList();
        var banked = bankScan > 0 ? Bot.Bank.Items.Where(Usable).OrderBy(i => i.ID).ToList() : new List<InventoryItem>();
        if (owned.Count > 0 && ReadWeaponRanges().Count == 0)
        {
            Bot.Log($"[ClassSample] no {tier} weapon ({text}): the client's items carry no weapon range (iRng). {tier} weapon test skipped.");
            return false;
        }
        ScanBank(banked, bankScan);
        var ranges = ReadWeaponRanges();
        var candidates = owned.Concat(banked).GroupBy(i => i.ID).Select(g => g.First())
            .Select(i => (Item: i, Range: ranges.TryGetValue(i.ID, out var r) ? r : KnownRange(i.ID)))
            .Where(c => c.Range is int r && (tier switch { "fixed" => r <= 5, "medium" => r >= 20 && r <= 60, _ => r >= 80 }))
            .Select(c => (c.Item, Range: c.Range!.Value))
            .ToList();
        var ordered = candidates
            .OrderBy(c => HasCombatBoost(c.Item.Meta) ? 1 : 0)
            .ThenBy(c => tier switch { "fixed" => c.Range, "medium" => Math.Abs(c.Range - 35), _ => -c.Range })
            .ThenBy(c => c.Item.ID)
            .ToList();
        if (ordered.Count == 0)
        {
            Bot.Log($"[ClassSample] no {tier} weapon ({text}): {tier} weapon test skipped.");
            return false;
        }
        // The best weapon that can be worn; one that cannot is logged and the next is tried, at most MaxWearTries.
        var tries = 0;
        foreach (var (item, range) in ordered)
        {
            if (Bot.ShouldExit || tries++ >= MaxWearTries)
                break;
            if (HasCombatBoost(item.Meta))
                Bot.Log($"[ClassSample] {tier} weapon test: {item.Name} has a combat boost; used because no unboosted weapon of that range could be worn.");
            var fromBank = false;
            if (!Bot.Inventory.Contains(item.ID))
            {
                if (!TakeWeaponFromBank(item))
                {
                    Bot.Log($"[ClassSample] {tier} weapon test: could not take {item.Name} out of the bank (needs a free inventory slot); trying the next weapon.");
                    continue;
                }
                fromBank = true;
            }
            // A weapon cannot be worn everywhere (in a house after the login or after a watchdog rescue the equip never shows up):
            // change it in a private /classhall room.
            if (!Bot.Inventory.IsEquipped(item.ID) && !string.Equals(Bot.Map.Name, LegacyMap, StringComparison.OrdinalIgnoreCase))
            {
                SetRoom(RegenRoom);
                EnsureSoloRoom();
                JumpToSafety();
            }
            if (!WearWeapon(item.ID))
            {
                Bot.Log($"[ClassSample] {tier} weapon test: could not wear {item.Name} (iRng {range}; member item {item.Upgrade}, player level {Bot.Player.Level}, member {Bot.Player.IsMember}, map {Bot.Map.Name}): Skua did not show it worn; trying the next weapon.");
                if (fromBank)
                    BankWeapon(item.ID);
                continue;
            }
            _tierFromBank = fromBank;
            _baseWeapon = Bot.Inventory.Items.First(i => i.ID == item.ID);
            _tierWeapon = new WeaponChoice(item.ID, item.Name, range);
            Bot.Log($"[ClassSample] {tier} weapon test: {item.Name} (iRng {range}){(_tierFromBank ? ", taken out of the bank" : "")}.");
            Bot.Sleep(3000); // the Collector reads the equipped weapon in a 2 s window
            return true;
        }
        Bot.Log($"[ClassSample] no {tier} weapon could be worn: {tier} weapon test skipped.");
        return false;
    }

    /// <summary>Puts the weapon worn before the run back on and the test's weapon back in the bank, if the script took it out.</summary>
    private void EndTier()
    {
        var weapon = _tierWeapon;
        var fromBank = _tierFromBank;
        _tierWeapon = null;
        _tierFromBank = false;
        if (weapon == null)
            return;
        _baseWeapon = _originalBaseWeapon;
        if (Bot.ShouldExit)
            return;
        LeaveCombat();
        EquipBaseWeapon();
        if (fromBank)
            BankWeapon(weapon.Id);
    }

    /// <summary>Whether the weapon worn at the start is on (or there is none to put back on).</summary>
    private bool BaseWeaponWorn =>
        _baseWeapon == null || !Bot.Inventory.Contains(_baseWeapon.ID) || Bot.Inventory.Items.Any(i => i.ID == _baseWeapon.ID && i.Equipped);

    private void EquipBaseWeapon()
    {
        if (!BaseWeaponWorn)
            Core.Equip(_baseWeapon!.ID);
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

    // ------------------------------------------------------------------ progress: what is done

    private JObject Entries => Child(_progress, "entries");

    private static JObject Child(JObject parent, string name)
    {
        if (parent[name] is JObject child)
            return child;
        child = new JObject();
        parent[name] = child;
        return child;
    }

    private static IEnumerable<JProperty> Properties(JToken? section) => (section as JObject)?.Properties() ?? Enumerable.Empty<JProperty>();

    /// <summary>A section of this account's own part of the file, created when missing; not kept when there is no account code.</summary>
    private JObject Mine(string section) =>
        _account == null ? new JObject() : Child(Child(Child(_progress, "accounts"), _account), section);

    /// <summary>The same section, read only: null when missing.</summary>
    private JObject? Peek(string section) => _account == null ? null : _progress["accounts"]?[_account]?[section] as JObject;

    /// <summary>
    /// The progress key of a class at a rank. In a weapon test it carries the tier ("Mage|10|tfixed"), so the three tests are
    /// apart from each other and from the unsuffixed entries of version 3, which keep their keys.
    /// </summary>
    private static string Key(string name, int rank) => _tier == null ? $"{name}|{rank}" : $"{name}|{rank}|t{_tier}";

    /// <summary>
    /// What is known of a phase. With "Repeat classes other accounts already did" off: what any account did. The Collector
    /// merges the fights of all clients by class, and the rank is part of the key, so a second account adds little.
    /// </summary>
    private JToken? Record(Unit unit) =>
        _repeat && _account != null ? Peek("phases")?[unit.Key]
        : unit.Weapon != null ? Entries[$"{Key(unit.Name, unit.Rank)}|{unit.Step}"]
        : (Entries[Key(unit.Name, unit.Rank)] as JObject)?["phases"]?[unit.Step];

    private static bool IsDone(JToken? record) =>
        record is JObject r && ((string?)r["status"] == "done" || ((int?)r["capTries"] ?? 0) >= MaxCapTries);

    /// <summary>Fighting time a stopped version 3 phase already has; less than the phase length of this run.</summary>
    private int SecondsDone(JToken? record) => Math.Clamp((int?)(record as JObject)?["seconds"] ?? 0, 0, _phaseSeconds - 1);

    /// <summary>
    /// The phases the class still misses, in running order. With <paramref name="free"/> only those this run has not run
    /// yet and no other client is running now.
    /// </summary>
    private List<Unit> Units(string name, int rank, bool free = false)
    {
        var units = _phases.Select(p => new Unit(name, rank, p.Key, p)).ToList();
        if (RegenOn)
            units.Add(new Unit(name, rank, RegenKey));
        if (ReloadOn && string.Equals(name, ReloadClass, StringComparison.OrdinalIgnoreCase))
            units.Add(new Unit(name, rank, ReloadKey));
        units.RemoveAll(u => IsDone(Record(u)) || (free && !_repeat && Others().Any(c => (string?)c["phase"] == u.Key)));
        units.AddRange(WeaponsLeft(name, rank, free).Select(w => WeaponUnit(name, rank, w)));
        if (free)
            units.RemoveAll(u => _tried.Contains(u.Key));
        return units;
    }

    /// <summary>Whether another account did phases of the class and this one did none (files before 2026-12-12 do not say who did them).</summary>
    private bool DoneByOther(string key)
    {
        bool Did(JToken? account) =>
            Properties((account as JObject)?["phases"]).Any(p => p.Name.StartsWith(key + "/", StringComparison.Ordinal) && IsDone(p.Value));
        return _account != null && !Did(_progress["accounts"]?[_account]) && Properties(_progress["accounts"]).Any(p => Did(p.Value));
    }

    /// <summary>
    /// A class this account could not sample at all; tried again by the next run. Kept with the account: a member-only
    /// class, a full inventory or a bank that did not answer says nothing about the other accounts.
    /// </summary>
    private void Skip(string name, int rank, string reason)
    {
        Update(() => Mine("skipped")[Key(name, rank)] = new JObject { ["reason"] = reason, ["utc"] = Utc(DateTime.UtcNow) });
        Bot.Log($"[ClassSample] {name} (rank {rank}): skipped ({reason}).");
    }

    private void SkipWeapon(Unit unit, string reason)
    {
        Update(() =>
        {
            Mine("skipped")[unit.Key] = new JObject { ["reason"] = reason, ["utc"] = Utc(DateTime.UtcNow) };
            Me["phase"] = null;
        });
        Bot.Log($"[ClassSample] {unit.Name} (rank {unit.Rank}): weapon {unit.Weapon!.Name} skipped ({reason}).");
    }

    /// <summary>Saves a phase that ended or was stopped, and gives its claim back, in one write.</summary>
    private void SavePhase(Unit unit, string label, JObject record, PhaseRun run, DateTime start, (string Status, string? Reason) result)
    {
        var key = Key(unit.Name, unit.Rank);
        Update(() =>
        {
            Fill(record, Record(unit), run, start, result);
            if (unit.Weapon == null && _tier != null)
            {
                record["tier"] = _tier;
                if (_tierWeapon != null)
                {
                    record["weaponId"] = _tierWeapon.Id;
                    record["weaponName"] = _tierWeapon.Name;
                    record["weaponRange"] = _tierWeapon.Range;
                }
            }
            if (unit.Weapon != null)
            {
                record["class"] = unit.Name;
                record["rank"] = unit.Rank;
                record["scriptVersion"] = Version;
                var weaponKey = $"{key}|{unit.Step}";
                Entries[weaponKey] = Better(Entries[weaponKey], record);
            }
            else
            {
                var entry = Touch(unit.Name, unit.Rank);
                var phases = Child(entry, "phases");
                phases[unit.Step] = Better(phases[unit.Step], record);
                // The entry is done when its phases are; the weapons have their own entries.
                if (_phases.All(p => IsDone(phases[p.Key])) && (!RegenOn || IsDone(phases[RegenKey])))
                    entry["status"] = "done";
            }
            Mine("phases")[unit.Key] = new JObject { ["status"] = record["status"], ["seconds"] = record["seconds"], ["capTries"] = record["capTries"] };
            Peek("skipped")?.Remove(key);
            Peek("skipped")?.Remove(unit.Key);
            Me["phase"] = null;
        });
        var reason = (string?)record["reason"];
        Bot.Log($"[ClassSample] {unit.Name} (rank {unit.Rank}): {label}: {record["status"]}, {record["seconds"]} s, {record["deaths"]} deaths{(reason == null ? "" : $" ({reason})")}.");
    }

    private static void Fill(JObject record, JToken? previous, PhaseRun run, DateTime start, (string Status, string? Reason) result)
    {
        record["status"] = result.Status;
        record["reason"] = result.Reason;
        // The regeneration steps have their own times.
        record["seconds"] = record["steps"] is JObject steps ? steps.Properties().Sum(p => (int?)p.Value["seconds"] ?? 0) : run.Seconds;
        record["wallSeconds"] = (int)run.Wall.Elapsed.TotalSeconds;
        record["deaths"] = run.Deaths;
        record["capTries"] = ((int?)(previous as JObject)?["capTries"] ?? 0) +
                             (result.Reason == CapReached || result.Reason?.StartsWith(TargetUnreachable, StringComparison.Ordinal) == true ? 1 : 0);
        record["startUtc"] = Utc(start);
        record["endUtc"] = Utc(DateTime.UtcNow);
    }

    private static string Utc(DateTime time) => time.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    /// <summary>The class's entry (created when missing), stamped with this version and time; older fields are kept.</summary>
    private JObject Touch(string name, int rank)
    {
        var key = Key(name, rank);
        if (Entries[key] is not JObject)
            Entries[key] = new JObject { ["class"] = name, ["rank"] = rank, ["startUtc"] = Utc(DateTime.UtcNow) };
        var entry = (JObject)Entries[key]!;
        entry["status"] = "partial";
        entry["reason"] = null;
        entry["rotationSource"] = RotationSource(name);
        entry["scriptVersion"] = Version;
        entry["endUtc"] = Utc(DateTime.UtcNow);
        return entry;
    }

    // ------------------------------------------------------------------ progress: the file and the other clients

    /// <summary>This client's record in <c>clients</c>.</summary>
    private JObject Me => Child(Child(_progress, "clients"), _clientId);

    /// <summary>The records of the other clients that are still running.</summary>
    private IEnumerable<JObject> Others() =>
        Properties(_progress["clients"]).Where(p => p.Name != _clientId && IsLive(p.Value)).Select(p => (JObject)p.Value);

    /// <summary>An account is in the game only once, so a record of this account by another run is a run that is gone.</summary>
    private bool IsLive(JToken? client) =>
        client is JObject c && (_account == null || (string?)c["account"] != _account) &&
        DateTime.TryParse((string?)c["utc"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal, out var utc) &&
        Math.Abs((DateTime.UtcNow - utc).TotalSeconds) <= ClientExpirySeconds;

    private bool HeldByOther(string key) => !_repeat && Others().Any(c => (string?)c["class"] == key);

    private static bool WorksOn(JObject client, string key) => ((string?)client["phase"])?.StartsWith(key + "/", StringComparison.Ordinal) == true;

    private void Heartbeat()
    {
        if (_sinceUpdate.Elapsed.TotalSeconds >= HeartbeatSeconds)
            Update();
    }

    private void Leave()
    {
        var clients = Child(_progress, "clients");
        clients.Remove(_clientId);
        if (clients.Count == 0)
            _progress.Remove("clients");
    }

    /// <summary>
    /// Loads the progress and announces this client. "Start over" forgets the entries only while nobody else is sampling:
    /// when several clients start with it on, the first one starts over and the others join it. What is not progress
    /// stays: the weapons still out of each account's bank, the weapon ranges and the other clients' records. The file as
    /// it was is kept next to it.
    /// </summary>
    private static readonly TimeSpan StartOverWindow = TimeSpan.FromMinutes(15);

    private void Join(bool reset)
    {
        _account = AccountCode();
        if (_account == null)
            Bot.Log("[ClassSample] This account cannot be told apart from the others on this PC: bank weapons are left alone.");
        var outcome = "";
        Update(() =>
        {
            if (!reset)
                return;
            if (!_joined)
            {
                outcome = "Start over: not done, the progress file cannot be used now.";
                return;
            }
            var others = Others().Count();
            var doneAt = DateTime.TryParse((string?)_progress["startedOverUtc"], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t) ? t : (DateTime?)null;
            if (doneAt != null && DateTime.UtcNow - doneAt.Value < StartOverWindow && DateTime.UtcNow >= doneAt.Value - TimeSpan.FromMinutes(1))
            {
                // One reset for the whole group: the first client did it, the others (and a restart) join the new progress.
                outcome = others > 0 ? "Start over: already done a moment ago by another client; joining." : "Start over: already done less than 15 minutes ago; not repeated.";
                return;
            }
            if (others > 0)
            {
                outcome = $"Start over: not done, {others} other client(s) are sampling with this progress file and none of them started over in the last 15 minutes. " +
                          "Stop all clients, then start them together with Start over on (the first one resets, the others join it).";
                return;
            }
            if (File.Exists(_progressPath) && Entries.Count > 0)
            {
                var kept = _progressPath + ".before-start-over";
                File.Copy(_progressPath, kept, overwrite: true);
                outcome = $"Start over: the old progress was kept as {kept}.";
            }
            _progress["entries"] = new JObject();
            foreach (var account in Properties(_progress["accounts"]).Select(p => p.Value).OfType<JObject>())
            {
                account.Remove("phases");
                account.Remove("skipped");
            }
            _progress["startedOverUtc"] = Utc(DateTime.UtcNow);
        });
        if (outcome.Length > 0)
            Bot.Log($"[ClassSample] {outcome}");
    }

    /// <summary>
    /// Every change of the progress goes through here: under a lock all clients on this PC share, it reads the file again,
    /// merges it with what this client knows (<see cref="Merge"/>), renews this client's heartbeat, applies
    /// <paramref name="change"/> and replaces the file in one step. When the file cannot be read or written now, the change
    /// stays in memory and goes with the next one.
    /// </summary>
    private void Update(Action? change = null)
    {
        _sinceUpdate.Restart();
        var applied = false;
        string? problem = null;
        void Apply()
        {
            applied = true;
            foreach (var client in Properties(_progress["clients"]).Where(p => p.Name != _clientId && !IsLive(p.Value)).ToList())
            {
                client.Remove();
                var held = (client.Value as JObject)?["class"] ?? (client.Value as JObject)?["phase"];
                if ((string?)held is { Length: > 0 } name)
                    Bot.Log($"[ClassSample] {name.Split('|')[0]} is free again: the client that had it no longer runs.");
            }
            Me["account"] = _account;
            Me["utc"] = Utc(DateTime.UtcNow);
            change?.Invoke();
        }
        try
        {
            var locked = WithLock(_progressPath, () =>
            {
                var (file, text) = ReadProgress();
                if (file != null)
                    _progress = Merge(file, _progress);
                _joined = true;
                Apply();
                WriteProgress(text);
            });
            if (!locked)
                problem = "another client keeps it locked";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
        }
        if (!applied)
            Apply();
        if (problem != null && !_saveWarned)
            Bot.Log($"[ClassSample] Progress not saved now ({problem}); trying again with the next change.");
        _saveWarned = problem != null;
    }

    /// <summary>
    /// Runs <paramref name="body"/> as the only client on this PC that does so for <paramref name="path"/>; false when the
    /// lock stays taken. A client that died with the lock leaves it abandoned: Windows hands it on, and the file is whole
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
    /// The file's content and text (null text: do not keep it as the backup). No content = nothing to merge: there is no
    /// file yet, or it is damaged. A damaged file is copied first (when that fails nothing is written at all); then this
    /// client goes on with what it knows, or at the start with the backup of the last good file.
    /// </summary>
    private (JObject? File, string? Text) ReadProgress()
    {
        if (!File.Exists(_progressPath))
            return (null, null);
        var text = File.ReadAllText(_progressPath);
        try
        {
            return (Parse(text), text);
        }
        catch (JsonException ex)
        {
            var kept = $"{_progressPath}.unreadable-{DateTime.UtcNow:yyyyMMddHHmmss}";
            File.Copy(_progressPath, kept, overwrite: true);
            JObject? backup = null;
            try
            {
                if (!_joined && File.Exists(BackupPath))
                    backup = Parse(File.ReadAllText(BackupPath));
            }
            catch (JsonException)
            {
            }
            Bot.Log($"[ClassSample] Progress file unreadable ({ex.Message}); kept as {kept}; " +
                    (_joined ? "going on with what this client knows." : backup != null ? "using the backup of the last good one." : "starting over."));
            return (backup, null);
        }
    }

    private string BackupPath => _progressPath + ".bak";

    /// <summary>Dates stay the text they are, so a file that nobody changes is written back the same.</summary>
    private static JObject Parse(string text)
    {
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader);
    }

    /// <summary>Replaces the file in one step when something changed; <paramref name="text"/> is its present content.</summary>
    private void WriteProgress(string? text)
    {
        _progress["scriptVersion"] = Version;
        var json = _progress.ToString(Formatting.Indented);
        if (json == text)
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_progressPath))!);
        var tmp = _progressPath + ".new";
        using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(json));
            stream.Flush(flushToDisk: true);
        }
        if (text != null)
            File.Copy(_progressPath, BackupPath, overwrite: true);
        File.Move(tmp, _progressPath, overwrite: true);
    }

    /// <summary>
    /// The file plus what only this client knows. Nothing finished is lost, also when another client (or an older version
    /// of this script, which writes back its own old copy) overwrote it: of two records of a phase the better one stays.
    /// This account's own part and this client's record come from this client; the rest from the file.
    /// </summary>
    private JObject Merge(JObject file, JObject known)
    {
        CountOldSamples(file);
        if (_joined && (string?)file["startedOverUtc"] != (string?)known["startedOverUtc"] && file["startedOverUtc"] != null)
        {
            // Another client started over while this one was silent for too long: its old view must not bring that back.
            known["entries"] = new JObject();
            Peek("phases")?.RemoveAll();
        }
        var entries = Child(file, "entries");
        foreach (var pair in Properties(known["entries"]))
        {
            if (pair.Value is not JObject entry)
                continue;
            if (entries[pair.Name] is not JObject other)
                entries[pair.Name] = entry;
            else if (entry["weaponId"] != null)
                entries[pair.Name] = Better(other, entry);
            else
            {
                var newer = string.CompareOrdinal((string?)entry["endUtc"], (string?)other["endUtc"]) > 0;
                foreach (var field in entry.Properties())
                {
                    if (field.Name != "phases" && (newer || other[field.Name] == null))
                        other[field.Name] = field.Value;
                }
                foreach (var phase in Properties(entry["phases"]).Where(p => p.Value is JObject))
                {
                    var phases = Child(other, "phases");
                    phases[phase.Name] = Better(phases[phase.Name], (JObject)phase.Value);
                }
            }
        }
        foreach (var range in Properties(known["weaponRanges"]))
        {
            if (((int?)file["weaponRanges"]?[range.Name] ?? -1) < 0)
                Child(file, "weaponRanges")[range.Name] = range.Value;
        }
        foreach (var account in Properties(known["accounts"]))
        {
            var accounts = Child(file, "accounts");
            if (accounts[account.Name] is not JObject other || (account.Name == _account && _joined))
                accounts[account.Name] = account.Value;
            else if (account.Name == _account)
                other.Merge(account.Value);
        }
        if (known["clients"]?[_clientId] is { } me)
            Child(file, "clients")[_clientId] = me;
        return file;
    }

    /// <summary>The better of two records of one phase: a finished one, else the one with more time, else the newer one.</summary>
    private static JObject Better(JToken? old, JObject record)
    {
        if (old is not JObject other)
            return record;
        int Level(JObject r) => (string?)r["status"] == "done" ? 2 : IsDone(r) ? 1 : 0;
        int Value(JObject r, string name) => (int?)r[name] ?? 0;
        if (Level(other) != Level(record))
            return Level(other) > Level(record) ? other : record;
        if (Level(other) < 2 && Value(other, "seconds") <= Value(record, "seconds"))
            return record;
        if (Value(record, "capTries") > Value(other, "capTries"))
            other["capTries"] = record["capTries"]; // it keeps the time, but the tries still count
        return other;
    }

    /// <summary>Versions 1 and 2 kept only the main sample, in the entry itself: a long enough one counts as the main phase.</summary>
    private void CountOldSamples(JObject file)
    {
        foreach (var entry in Child(file, "entries").Properties().Select(p => p.Value).OfType<JObject>())
        {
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

    /// <summary>
    /// A code that is the same every time this account runs the script on this PC and that cannot be traced back to the
    /// name: the name hashed with a random key. Without the key nobody can check a guessed name against the code, and the
    /// key stays in this PC's local folder (<see cref="AccountKeyFile"/>). Null when the name or the key is not available.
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

    private static int Rank(InventoryItem item) => RankFromClassPoints(item.Quantity);

    /// <summary>Rank of a class from its total CP: rank r (2..10) needs (5·r·(r+1))² points (rank 2 = 900, rank 10 = 302,500).</summary>
    private static int RankFromClassPoints(int cp)
    {
        var rank = 1;
        while (rank < 10 && cp >= (int)Math.Pow(5.0 * (rank + 1) * (rank + 2), 2))
            rank++;
        return rank;
    }
}
