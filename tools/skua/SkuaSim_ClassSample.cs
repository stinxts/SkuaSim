/*
name: SkuaSim Class Sample
description: Fights the Testing Dummy in /classhall with every class you own (inventory and bank) for a few minutes each, in a fresh private room, so the SkuaSim Collector can record how each class really fights. Then a short mana phase per class (auto attack only, the rotation, then idle out of combat) and a weapon pass (the class fought again with owned weapons of different damage ranges). It uses your CoreBots solo setup (Skua's skill rotation for the class), no gear set and no consumables. Progress is saved after every step, so a stopped run resumes where it left off. Your character name is never written.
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
/// SkuaSim class sampler. For each class item in the inventory and bank (sorted by name) it joins a new private
/// /classhall room, equips the class with CoreBots' real path (SoloClass + EquipClass), then attacks the Testing Dummy
/// (r4, Left) for <c>MinutesPerClass</c> minutes of active time: alive, target present and alone in the room. The Collector
/// plugin records the fight. Version 2 adds, per class:
/// <list type="bullet">
/// <item>a mana phase for the Collector's mana study (1.8.0): the auto attack alone (skills stopped), the rotation again
/// until the mana is below 60 % (at most 20 s), then idle out of combat (in the map's Enter cell, away from the dummy) so the regeneration shows;</item>
/// <item>a weapon pass: the class fought again with owned weapons (inventory, then bank weapons taken out to read their
/// range when <c>WeaponPassFromBank</c> is on), one per distinct <c>iRng</c> value of the
/// client's item object (the weapon's damage range, per the AQW Wiki ranges; the weapon worn for the main sample is the
/// baseline), or the weapons named in <c>WeaponPassWeapons</c>.</item>
/// </list>
/// Progress (one entry per "class|rank", the mana phase inside it, one entry per "class|rank|w&lt;ItemID&gt;") is a small
/// JSON file written atomically.
/// </summary>
public class SkuaSimClassSample
{
    public const string Version = "2";
    private const string Map = "classhall";
    private const string Cell = "r4";
    private const string Pad = "Left";
    private const string Target = "Testing Dummy";
    private const string Mode = "Base";
    /// <summary>Where the idle step of the mana phase waits: the map's entry cell, away from the dummy (r4).</summary>
    private const string IdleCell = "Enter";
    private const string IdlePad = "Spawn";
    /// <summary>The mana phase's rotation step stops when the mana falls below this share of the pool (room to regenerate).</summary>
    private const double SpendBelow = 0.6;
    private static readonly TimeSpan SpendCap = TimeSpan.FromSeconds(20);

    private static IScriptInterface Bot => IScriptInterface.Instance;
    private static CoreBots Core => CoreBots.Instance;

    public string OptionsStorage = "SkuaSimClassSample";
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<int>("MinutesPerClass", "Minutes per class", "Active fighting time per class (dead, alone-in-room checks and room changes don't count).", 5),
        new Option<int>("WallCapMinutes", "Time cap per class (min)", "Real time limit per class; when reached the class is saved as partial.", 10),
        new Option<bool>("ManaPhase", "Mana phase", "After the main sample: auto attack only, the rotation, then idle out of combat (for the Collector's mana study).", true),
        new Option<int>("ManaPhaseSeconds", "Mana phase seconds", "Active seconds of the auto-attack-only step and of the idle step.", 30),
        new Option<bool>("WeaponPass", "Weapon pass", "Fight each class again with owned inventory weapons of different damage ranges.", true),
        new Option<int>("WeaponPassMinutes", "Weapon pass minutes", "Active fighting time per class and weapon.", 2),
        new Option<int>("WeaponPassMaxWeapons", "Weapons per class", "At most this many extra weapons per class (one per damage range).", 5),
        new Option<string>("WeaponPassWeapons", "Weapons to use", "Optional: inventory weapon names separated by commas (empty = one weapon per damage range found).", ""),
        new Option<bool>("WeaponPassFromBank", "Weapons from the bank", "Also look at bank weapons: each is taken out to read its damage range, kept for the pass when its range is new, and banked again at the end.", true),
        new Option<int>("WeaponPassBankScan", "Bank weapons to check", "At most this many bank weapons are taken out to read their damage range (needs 2 free inventory slots).", 20),
        new Option<string>("ProgressPath", "Progress file",
            "Where progress is saved; %VARIABLES% are expanded (empty = VibeSkua\\SkuaSim\\class_sample_progress.json).", ""),
        new Option<bool>("ResetProgress", "Start over", "Forget saved progress and sample every class again.", false),
        CoreBots.Instance.SkipOptions,
    };

    private string _progressPath = "";
    private JObject _progress = new();
    private readonly List<int> _fromBank = new();
    /// <summary>Bank weapons taken out for the weapon pass; banked again when the run ends.</summary>
    private readonly List<int> _weaponsFromBank = new();
    private readonly Random _rng = new();
    private bool _manaPhase;
    private int _manaSeconds;
    private bool _weaponPass;
    private int _weaponMinutes;
    private List<WeaponChoice> _weapons = new();
    private InventoryItem? _baseWeapon;

    /// <summary>An owned weapon for the weapon pass; <see cref="Range"/> is the client's <c>iRng</c> (null = not sent).</summary>
    private sealed record WeaponChoice(int Id, string Name, int? Range);

    public void ScriptMain(IScriptInterface bot)
    {
        var originalClass = Bot.Player.CurrentClass?.Name;
        Core.SetOptions();
        _baseWeapon = Bot.Inventory.Items.FirstOrDefault(i => i.Equipped && IsWeapon(i));
        try
        {
            Run();
        }
        finally
        {
            // On a stop, CoreBots' ScriptStopping handler (StopBotEvent) runs SetOptions(false) and StopBot, which
            // puts back the gear worn before SetOptions(); nothing more is sent from here.
            if (!Bot.ShouldExit)
                Cleanup(originalClass);
        }
    }

    private void Cleanup(string? originalClass)
    {
        Bot.Skills.Stop();
        Core.JumpWait();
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
        var minutes = Math.Max(1, Bot.Config!.Get<int>("MinutesPerClass"));
        var capMinutes = Math.Max(minutes, Bot.Config.Get<int>("WallCapMinutes"));
        _manaPhase = Bot.Config.Get<bool>("ManaPhase");
        _manaSeconds = Math.Max(5, Bot.Config.Get<int>("ManaPhaseSeconds"));
        _weaponPass = Bot.Config.Get<bool>("WeaponPass");
        _weaponMinutes = Math.Max(1, Bot.Config.Get<int>("WeaponPassMinutes"));
        _progressPath = Environment.ExpandEnvironmentVariables((Bot.Config.Get<string>("ProgressPath") ?? "").Trim());
        if (_progressPath.Length == 0)
            _progressPath = Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim", "class_sample_progress.json");
        LoadProgress(Bot.Config.Get<bool>("ResetProgress"));
        if (_weaponPass)
            _weapons = ChooseWeapons(Math.Max(1, Bot.Config.Get<int>("WeaponPassMaxWeapons")), Bot.Config.Get<string>("WeaponPassWeapons") ?? "",
                Bot.Config.Get<bool>("WeaponPassFromBank") ? Math.Max(0, Bot.Config.Get<int>("WeaponPassBankScan")) : 0);

        Core.SoloGearOn = false;   // the class only: no gear set from CBO
        Core.SoloUseMode = ClassUseMode.Base;

        var classes = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => i.Category == ItemCategory.Class && !i.Temp)
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ID)
            .ToList();
        Bot.Log($"[ClassSample] {classes.Count} classes, {minutes} min each; progress: {_progressPath}");

        foreach (var item in classes)
        {
            if (Bot.ShouldExit)
                return;
            ReturnToBank();

            var cpRank = RankFromClassPoints(item.Quantity);
            if (!NeedsWork(item.Name, cpRank))
            {
                Bot.Log($"[ClassSample] {item.Name} (rank {cpRank}) already done, skipped.");
                continue;
            }
            var start = DateTime.UtcNow;
            if (item.Upgrade && !Bot.Player.IsMember)
            {
                Save(item.Name, cpRank, "skipped", 0, 0, start, "member-only class, not a member");
                continue;
            }

            // Take the class out of the bank ourselves, so a full inventory is a reason instead of a CoreBots loop.
            if (!Bot.Inventory.Contains(item.ID))
            {
                if (Bot.Inventory.FreeSlots < 1)
                {
                    Save(item.Name, cpRank, "skipped", 0, 0, start, "inventory full, class is in the bank");
                    continue;
                }
                Core.Unbank(item.ID);
                if (!Bot.Inventory.Contains(item.ID))
                {
                    Save(item.Name, cpRank, "skipped", 0, 0, start, "could not take the class out of the bank");
                    continue;
                }
                _fromBank.Add(item.ID);
            }

            JoinSoloRoom();
            Core.SoloClass = item.Name;
            Core.SoloUseMode = ClassUseMode.Base;
            Core.EquipClass(ClassType.Solo);
            if (Bot.ShouldExit)
                return;
            if (!string.Equals(Bot.Player.CurrentClass?.Name, item.Name, StringComparison.OrdinalIgnoreCase))
            {
                Save(item.Name, cpRank, "skipped", 0, 0, start, "equip failed");
                continue;
            }
            var rank = Bot.Player.CurrentClassRank;
            if (rank != cpRank && !NeedsWork(item.Name, rank))
            {
                Bot.Log($"[ClassSample] {item.Name} (rank {rank}) already done, skipped.");
                continue;
            }

            var key = Key(item.Name, rank);
            if (!IsDone(key))
                Sample(item.Name, rank, start, TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(capMinutes));
            if (_manaPhase && IsDone(key) && !IsManaDone(key) && !Bot.ShouldExit)
                ManaPhase(item.Name, rank);
            if (_weaponPass && IsDone(key) && !Bot.ShouldExit)
                WeaponPass(item.Name, rank, TimeSpan.FromMinutes(capMinutes));

            // Between classes: stop the skills, leave combat and put the weapon of the main sample back on.
            Bot.Skills.Stop();
            Bot.Combat.CancelTarget();
            Core.JumpWait();
            EquipBaseWeapon();
        }
        Bot.Log("[ClassSample] All classes sampled.");
    }

    private static string Key(string name, int rank) => $"{name}|{rank}";
    private static string WeaponKey(string name, int rank, int weaponId) => $"{name}|{rank}|w{weaponId}";

    /// <summary>Whether the class still has a step to do: the main sample, the mana phase or a weapon of the pass.</summary>
    private bool NeedsWork(string name, int rank)
    {
        var key = Key(name, rank);
        if (!IsDone(key))
            return true;
        if (_manaPhase && !IsManaDone(key))
            return true;
        return _weaponPass && _weapons.Any(w => !IsDone(WeaponKey(name, rank, w.Id)));
    }

    /// <summary>Fights the dummy until <paramref name="active"/> of active time, the wall cap, or a stop.</summary>
    private void Sample(string name, int rank, DateTime start, TimeSpan active, TimeSpan cap)
    {
        Bot.Map.Jump(Cell, Pad);
        Bot.Sleep(3000); // the Collector reads the equipped class in a 2 s window

        var clock = new Stopwatch();
        var wall = Stopwatch.StartNew();
        var deaths = 0;
        Bot.Log($"[ClassSample] {name} (rank {rank}): sampling {active.TotalMinutes:0} min.");
        try
        {
            RunPhase(clock, wall, active, cap, fight: true, ref deaths);
        }
        finally
        {
            // Also runs when a stop cancels the script in the middle (Skua cancels a Sleep): saved as partial.
            clock.Stop();
            var seconds = (int)clock.Elapsed.TotalSeconds;
            if (clock.Elapsed >= active)
                Save(name, rank, "done", seconds, deaths, start, null);
            else
                Save(name, rank, "partial", seconds, deaths, start, Bot.ShouldExit ? "script stopped" : "time cap reached");
        }
    }

    /// <summary>
    /// The mana phase, after the main sample (the mana is usually spent by then): the auto attack alone with the skills
    /// stopped, the rotation again until the mana is below <see cref="SpendBelow"/> of the pool (at most
    /// <see cref="SpendCap"/>), then idle out of combat. The Collector files each own mana change by its cause; this
    /// script only sets up clean conditions and records the phase times and the mana at each step's end in the class entry.
    /// </summary>
    private void ManaPhase(string name, int rank)
    {
        var key = Key(name, rank);
        var step = TimeSpan.FromSeconds(_manaSeconds);
        var cap = TimeSpan.FromSeconds(_manaSeconds * 4);
        var deaths = 0;
        var result = new JObject { ["status"] = "partial" };
        Bot.Log($"[ClassSample] {name} (rank {rank}): mana phase, {_manaSeconds} s auto attack only, then the rotation, then {_manaSeconds} s idle.");
        try
        {
            // 1. Auto attack only.
            Bot.Skills.Stop();
            Bot.Map.Jump(Cell, Pad);
            var clock = new Stopwatch();
            RunPhase(clock, Stopwatch.StartNew(), step, cap, fight: true, ref deaths);
            result["autoSeconds"] = (int)clock.Elapsed.TotalSeconds;
            result["manaAfterAuto"] = Bot.Player.Mana;
            if (Bot.ShouldExit)
                return;

            // 2. The rotation (CoreBots restarts Skua's skills for the worn class) until the mana has room to regenerate.
            Core.EquipClass(ClassType.Solo);
            clock = new Stopwatch();
            var maxMana = Math.Max(1, Bot.Player.MaxMana);
            RunPhase(clock, Stopwatch.StartNew(), SpendCap, cap, fight: true, ref deaths,
                stopWhen: () => Bot.Player.Mana < maxMana * SpendBelow);
            result["spendSeconds"] = (int)clock.Elapsed.TotalSeconds;
            result["manaAfterSpend"] = Bot.Player.Mana;
            if (Bot.ShouldExit)
                return;

            // 3. Idle out of combat.
            Bot.Skills.Stop();
            Bot.Combat.CancelTarget();
            Bot.Map.Jump(IdleCell, IdlePad);
            clock = new Stopwatch();
            RunPhase(clock, Stopwatch.StartNew(), step, cap, fight: false, ref deaths);
            result["idleSeconds"] = (int)clock.Elapsed.TotalSeconds;
            result["manaAfterIdle"] = Bot.Player.Mana;
            result["maxMana"] = Bot.Player.MaxMana;
            result["status"] = (int)result["autoSeconds"]! >= _manaSeconds && (int)result["idleSeconds"]! >= _manaSeconds ? "done" : "partial";
        }
        finally
        {
            result["deaths"] = deaths;
            if (_progress["entries"]?[key] is JObject entry)
            {
                entry["mana"] = result;
                WriteProgress();
            }
            Bot.Log($"[ClassSample] {name} (rank {rank}): mana phase {result["status"]}.");
        }
    }

    /// <summary>The class fought again with each chosen weapon; the class's rotation runs as in the main sample.</summary>
    private void WeaponPass(string name, int rank, TimeSpan cap)
    {
        foreach (var weapon in _weapons)
        {
            var key = WeaponKey(name, rank, weapon.Id);
            if (Bot.ShouldExit)
                return;
            if (IsDone(key))
                continue;
            var start = DateTime.UtcNow;
            var extra = new JObject { ["weaponId"] = weapon.Id, ["weaponName"] = weapon.Name, ["weaponRange"] = weapon.Range };
            if (!Bot.Inventory.Contains(weapon.Id))
            {
                SaveEntry(key, name, rank, "skipped", 0, 0, start, "weapon not in the inventory", extra);
                continue;
            }
            Core.Equip(weapon.Name);
            if (!Bot.Inventory.Items.Any(i => i.ID == weapon.Id && i.Equipped))
            {
                SaveEntry(key, name, rank, "skipped", 0, 0, start, "weapon equip failed", extra);
                continue;
            }
            Core.EquipClass(ClassType.Solo); // restarts the rotation if the mana phase stopped it
            Bot.Map.Jump(Cell, Pad);
            Bot.Sleep(3000); // the Collector reads the equipped weapon in a 2 s window

            var active = TimeSpan.FromMinutes(_weaponMinutes);
            var clock = new Stopwatch();
            var deaths = 0;
            Bot.Log($"[ClassSample] {name} (rank {rank}): weapon pass with {weapon.Name} (range {weapon.Range?.ToString() ?? "unknown"}), {_weaponMinutes} min.");
            try
            {
                RunPhase(clock, Stopwatch.StartNew(), active, cap, fight: true, ref deaths);
            }
            finally
            {
                clock.Stop();
                var seconds = (int)clock.Elapsed.TotalSeconds;
                if (clock.Elapsed >= active)
                    SaveEntry(key, name, rank, "done", seconds, deaths, start, null, extra);
                else
                    SaveEntry(key, name, rank, "partial", seconds, deaths, start, Bot.ShouldExit ? "script stopped" : "time cap reached", extra);
            }
        }
    }

    /// <summary>
    /// Counts active time until <paramref name="active"/>, the wall cap, <paramref name="stopWhen"/> or a stop. Fighting:
    /// alive, in /classhall alone, in the dummy's cell with the dummy present, attacking it. Idle: alive and away from the
    /// dummy's cell (the Enter cell), nothing targeted.
    /// </summary>
    private void RunPhase(Stopwatch clock, Stopwatch wall, TimeSpan active, TimeSpan cap, bool fight, ref int deaths, Func<bool>? stopWhen = null)
    {
        var wasAlive = true;
        while (!Bot.ShouldExit && clock.Elapsed < active && wall.Elapsed < cap && (stopWhen == null || !stopWhen()))
        {
            if (!Bot.Player.Alive)
            {
                clock.Stop();
                if (wasAlive)
                    deaths++;
                wasAlive = false;
                Bot.Sleep(500);
                continue;
            }
            wasAlive = true;
            if (!string.Equals(Bot.Map.Name, Map, StringComparison.OrdinalIgnoreCase) || Bot.Map.PlayerCount > 1)
            {
                clock.Stop();
                JoinSoloRoom();
                if (fight)
                    Bot.Map.Jump(Cell, Pad);
                else
                    Bot.Map.Jump(IdleCell, IdlePad);
                continue;
            }
            if (!fight)
            {
                if (string.Equals(Bot.Player.Cell, Cell, StringComparison.OrdinalIgnoreCase) || Bot.Player.HasTarget)
                {
                    clock.Stop();
                    Bot.Combat.CancelTarget();
                    Bot.Map.Jump(IdleCell, IdlePad);
                    Bot.Sleep(500);
                    continue;
                }
                clock.Start();
                Bot.Sleep(500);
                continue;
            }
            if (!string.Equals(Bot.Player.Cell, Cell, StringComparison.OrdinalIgnoreCase))
            {
                clock.Stop();
                Bot.Map.Jump(Cell, Pad);
                Bot.Sleep(500);
                continue;
            }
            if (!Bot.Monsters.CurrentAvailableMonsters.Any(m => m.Name == Target))
            {
                clock.Stop();
                Bot.Sleep(500);
                continue;
            }
            if (!Bot.Player.HasTarget)
                Bot.Combat.Attack(Target);
            clock.Start();
            Bot.Sleep(500);
        }
        clock.Stop();
    }

    // ------------------------------------------------------------------ weapons

    private static bool IsWeapon(InventoryItem item) =>
        string.Equals(item.ItemGroup, "Weapon", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The weapons of the pass: the ones named in <paramref name="names"/> (inventory, else taken out of the bank when
    /// <paramref name="bankScan"/> &gt; 0), else one weapon per distinct <c>iRng</c> of the client's item object
    /// (<c>world.myAvatar.items</c>, read only; the lowest ItemID of each value), skipping the value of the weapon worn now
    /// (the main sample already used it). With <paramref name="bankScan"/> &gt; 0, up to that many bank weapons are then
    /// taken out one at a time (the client only knows the range of inventory items): one with a new range is kept for the
    /// pass, the others go straight back. Weapons the character cannot use (temporary, member-only without membership)
    /// are left out.
    /// </summary>
    private List<WeaponChoice> ChooseWeapons(int max, string names, int bankScan)
    {
        bool Usable(InventoryItem i) => IsWeapon(i) && !i.Temp && (!i.Upgrade || Bot.Player.IsMember);
        var owned = Bot.Inventory.Items.Where(Usable).ToList();
        var ranges = ReadWeaponRanges();
        var baseId = _baseWeapon?.ID ?? 0;
        List<WeaponChoice> chosen;
        var wanted = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (wanted.Length > 0)
        {
            chosen = new List<WeaponChoice>();
            foreach (var n in wanted)
            {
                var item = owned.FirstOrDefault(i => string.Equals(i.Name, n, StringComparison.OrdinalIgnoreCase));
                if (item == null && bankScan > 0)
                {
                    var banked = Bot.Bank.Items.FirstOrDefault(i => Usable(i) && string.Equals(i.Name, n, StringComparison.OrdinalIgnoreCase));
                    if (banked != null && TakeWeaponFromBank(banked))
                    {
                        item = banked;
                        ranges = ReadWeaponRanges();
                    }
                }
                if (item == null)
                    Bot.Log($"[ClassSample] Weapon \"{n}\" is not a usable weapon in the inventory{(bankScan > 0 ? " or the bank" : "")}; left out.");
                else if (item.ID != baseId && chosen.All(c => c.Id != item.ID))
                    chosen.Add(new WeaponChoice(item.ID, item.Name, ranges.TryGetValue(item.ID, out var r) ? r : null));
            }
        }
        else
        {
            int? baseRange = ranges.TryGetValue(baseId, out var br) ? br : null;
            chosen = owned
                .Where(i => i.ID != baseId && ranges.ContainsKey(i.ID) && ranges[i.ID] != baseRange)
                .GroupBy(i => ranges[i.ID])
                .OrderBy(g => g.Key)
                .Select(g => g.OrderBy(i => i.ID).First())
                .Select(i => new WeaponChoice(i.ID, i.Name, ranges[i.ID]))
                .ToList();
            if (owned.Count > 0 && ranges.Count == 0)
                Bot.Log("[ClassSample] The client's items carry no weapon range (iRng): name weapons in \"Weapons to use\" for the weapon pass.");
            else if (bankScan > 0 && chosen.Count < max)
            {
                // Bank weapons: the range is only known once the item is in the inventory.
                var seen = new HashSet<int>(chosen.Select(c => c.Range!.Value));
                if (baseRange != null)
                    seen.Add(baseRange.Value);
                var checkedCount = 0;
                foreach (var banked in Bot.Bank.Items.Where(Usable).OrderBy(i => i.ID).ToList())
                {
                    if (Bot.ShouldExit || chosen.Count >= max || checkedCount >= bankScan)
                        break;
                    if (Bot.Inventory.FreeSlots < 2)
                    {
                        Bot.Log("[ClassSample] Fewer than 2 free inventory slots: no more bank weapons checked.");
                        break;
                    }
                    checkedCount++;
                    if (!TakeWeaponFromBank(banked))
                        continue;
                    if (ReadWeaponRanges().TryGetValue(banked.ID, out var range) && seen.Add(range))
                        chosen.Add(new WeaponChoice(banked.ID, banked.Name, range));
                    else
                        BankWeapon(banked.ID);
                }
                Bot.Log($"[ClassSample] Checked {checkedCount} bank weapon(s) for new damage ranges.");
            }
        }
        chosen = chosen.Take(max).ToList();
        Bot.Log($"[ClassSample] Weapon pass: {chosen.Count} weapon(s){(chosen.Count == 0 ? "" : ": " + string.Join(", ", chosen.Select(c => $"{c.Name} (range {c.Range?.ToString() ?? "unknown"})")))}.");
        return chosen;
    }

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

    /// <summary>Takes a weapon out of the bank and remembers it so it is banked again at the end.</summary>
    private bool TakeWeaponFromBank(InventoryItem item)
    {
        if (Bot.Inventory.FreeSlots < 1)
            return false;
        Core.Unbank(item.ID);
        if (!Bot.Inventory.Contains(item.ID))
        {
            Bot.Log($"[ClassSample] Could not take weapon \"{item.Name}\" out of the bank.");
            return false;
        }
        _weaponsFromBank.Add(item.ID);
        return true;
    }

    private void BankWeapon(int id)
    {
        if (Bot.Inventory.Items.Any(i => i.ID == id && i.Equipped))
            return;
        Core.ToBank(id);
        if (!Bot.Inventory.Contains(id))
            _weaponsFromBank.Remove(id);
        else
            Bot.Log($"[ClassSample] Weapon #{id} was taken from the bank and stays in the inventory.");
    }

    private void ReturnWeaponsToBank()
    {
        foreach (var id in _weaponsFromBank.ToList())
            BankWeapon(id);
    }

    private void EquipBaseWeapon()
    {
        if (_baseWeapon == null || Bot.Inventory.Items.Any(i => i.ID == _baseWeapon.ID && i.Equipped))
            return;
        if (Bot.Inventory.Contains(_baseWeapon.ID))
            Core.Equip(_baseWeapon.Name);
    }

    /// <summary>Joins a new private /classhall room (random number) and retries while someone else is there.</summary>
    private void JoinSoloRoom()
    {
        for (var i = 0; i < 10 && !Bot.ShouldExit; i++)
        {
            Core.PrivateRoomNumber = _rng.Next(100000, 1000000);
            Core.Join($"{Map}-{Core.PrivateRoomNumber}", "Enter", "Spawn", ignoreCheck: true);
            if (string.Equals(Bot.Map.Name, Map, StringComparison.OrdinalIgnoreCase) && Bot.Map.PlayerCount <= 1)
            {
                Bot.Log($"[ClassSample] Joined {Map}-{Core.PrivateRoomNumber}.");
                return;
            }
        }
        Bot.Log("[ClassSample] Could not find an empty /classhall room after 10 tries.");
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

    private void LoadProgress(bool reset)
    {
        _progress = new JObject { ["entries"] = new JObject() };
        if (reset || !File.Exists(_progressPath))
            return;
        try
        {
            var loaded = JObject.Parse(File.ReadAllText(_progressPath));
            if (loaded["entries"] is JObject)
                _progress = loaded;
        }
        catch (Exception ex)
        {
            Bot.Log($"[ClassSample] Progress file unreadable ({ex.Message}); starting over.");
        }
    }

    private bool IsDone(string key) => (string?)_progress["entries"]?[key]?["status"] == "done";

    private bool IsManaDone(string key) => (string?)_progress["entries"]?[key]?["mana"]?["status"] == "done";

    private void Save(string name, int rank, string status, int activeSeconds, int deaths, DateTime start, string? reason) =>
        SaveEntry(Key(name, rank), name, rank, status, activeSeconds, deaths, start, reason, null);

    private void SaveEntry(string key, string name, int rank, string status, int activeSeconds, int deaths, DateTime start, string? reason, JObject? extra)
    {
        var entry = new JObject
        {
            ["class"] = name,
            ["rank"] = rank,
            ["status"] = status,
            ["activeSeconds"] = activeSeconds,
            ["deaths"] = deaths,
            ["rotationSource"] = RotationSource(name),
            ["mode"] = Mode,
            ["reason"] = reason,
            ["scriptVersion"] = Version,
            ["startUtc"] = start.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            ["endUtc"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")
        };
        foreach (var prop in extra?.Properties() ?? Enumerable.Empty<JProperty>())
            entry[prop.Name] = prop.Value.DeepClone();
        // A redone main sample keeps the mana phase already recorded for the class.
        if (_progress["entries"]?[key]?["mana"] is JObject mana)
            entry["mana"] = mana;
        ((JObject)_progress["entries"]!)[key] = entry;
        WriteProgress();
        var with = extra?["weaponName"] is JToken weapon ? $" with {weapon}" : "";
        Bot.Log($"[ClassSample] {name} (rank {rank}){with}: {status}, {activeSeconds} s active, {deaths} deaths{(reason == null ? "" : $" ({reason})")}.");
    }

    private void WriteProgress()
    {
        _progress["scriptVersion"] = Version;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_progressPath))!);
        var tmp = _progressPath + ".tmp";
        File.WriteAllText(tmp, _progress.ToString(Formatting.Indented));
        File.Move(tmp, _progressPath, overwrite: true);
    }

    /// <summary>
    /// Which Skua skill file has a rotation for the class (only reported; Skua's own skill loader picks the skills):
    /// "UserAdvancedSkills", "AdvancedSkills" or "none".
    /// </summary>
    private static string RotationSource(string className)
    {
        if (HasClass(Path.Combine(ClientFileSources.SkuaDIR, "UserAdvancedSkills.json"), className))
            return "UserAdvancedSkills";
        if (HasClass(ClientFileSources.SkuaAdvancedSkillsFile, className))
            return "AdvancedSkills";
        return "none";
    }

    private static bool HasClass(string path, string className)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            var skills = JObject.Parse(File.ReadAllText(path));
            return skills.Properties().Any(p => string.Equals(p.Name, className, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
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
