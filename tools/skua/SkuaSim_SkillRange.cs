/*
name: SkuaSim Skill Range
description: Measures how far each skill of every class you own really reaches. It turns "Infinite range" off, goes to a private /mqlesson room (a big empty map, one harmless Asteroid), re-equips the class so the real ranges come back, and casts every skill from marks on the floor, far to near. A skill that the game refuses ("You are out of range!") costs nothing. Results go to VibeSkua\SkuaSim\skill_range.json (class and skill data only, never your name). Nothing is bought, enhanced or changed except the class; Infinite range, Disable collisions and the class you wore are put back at the end (also when you stop the script). About 1-2 minutes per class.
tags: skuasim, collector, class, skill, range, tool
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
using Skua.Core.Options;

/// <summary>
/// SkuaSim skill range tester, version 3. Client rule (Game4000r9.swf, World.actionRangeCheck): a skill that targets the
/// enemy is accepted when range &lt;= 301: |dx| &lt;= range*SCALE and |dy| &lt;= 30*SCALE; range &gt; 301: the distance is
/// &lt;= range*SCALE. Self skills (tgt s/f or tgtMin 0) are never checked. A refused cast sends no packet and changes no
/// cooldown, so a slot is accepted when its <c>ts</c> changes. Marks are in range units (pixels / room scale) on the monster's row.
/// </summary>
public class SkuaSimSkillRange
{
    public const string Version = "3";
    private const string Map = "mqlesson", TestCell = "p1", TestPad = "Left", Hall = "classhall", HallCell = "Enter", HallPad = "Spawn";
    private const int MonMapId = 13;
    /// <summary>Skua's infinite range writes this into every slot's range.</summary>
    private const int InfiniteValue = 20000;
    private const int ManaWaitSeconds = 20, MaxTries = 3;

    private static IScriptInterface Bot => IScriptInterface.Instance;
    private static CoreBots Core => CoreBots.Instance;

    public string OptionsStorage = "SkuaSimSkillRange";
    public bool DontPreconfigure = true;
    public List<IOption> Options = new()
    {
        new Option<string>("OnlyClasses", "Only these classes", "Class names separated by commas (empty = every class you own, inventory and bank).", ""),
        new Option<bool>("SkipKnown", "Skip classes already measured", "A class already in the results file is skipped.", true),
        new Option<string>("ResultPath", "Results file", "%VARIABLES% are expanded (empty = VibeSkua\\SkuaSim\\skill_range.json).", ""),
        CoreBots.Instance.SkipOptions,
    };

    private string _path = "", _only = "";
    private bool _skipKnown;
    private bool _infiniteBefore, _collisionsBefore, _readFailed, _restored, _warmup;
    private int _wornBefore, _rejectedInRow;
    private double _scale;
    private int _monIndex = -1;
    private readonly HashSet<string> _told = new();
    /// <summary>Marks (dx, dy in range units) this class could not be walked to; every slot skips them.</summary>
    private readonly HashSet<(int Dx, int Dy)> _unreachable = new();
    /// <summary>Why each unreachable mark was given up, and how often a walk stopped short in this class; both go into the results file.</summary>
    private readonly Dictionary<string, string> _unreachableWhy = new();
    private int _walkStops;
    private readonly List<(string Class, JObject Entry)> _done = new();

    // ------------------------------------------------------------------ start and end

    public void ScriptMain(IScriptInterface bot)
    {
        _infiniteBefore = Bot.Options.InfiniteRange; // before SetOptions, which turns it on
        _collisionsBefore = Bot.Options.DisableCollisions;
        _wornBefore = Bot.Inventory.Items.FirstOrDefault(i => i.Category == ItemCategory.Class && i.Equipped)?.ID ?? 0;
        // Before CoreBots' own stop handler (subscribed in SetOptions), which moves the character away and re-equips by name.
        Bot.Events.ScriptStopping += RestoreOnStop;
        ReadSettings();
        Core.SetOptions();
        // After CoreBots' stop handler.
        Bot.Events.ScriptStopping += RestoreOptionsOnStop;
        try
        {
            Run();
        }
        finally
        {
            if (!Bot.ShouldExit)
            {
                RestoreWorld();
                RestoreOptions();
            }
        }
    }

    private bool RestoreOnStop(Exception? e)
    {
        Bot.Events.ScriptStopping -= RestoreOnStop;
        try
        {
            RestoreWorld();
        }
        catch (Exception ex)
        {
            Bot.Log($"[SkillRange] Could not wear the class again ({ex.Message}).");
        }
        return true;
    }

    private bool RestoreOptionsOnStop(Exception? e)
    {
        Bot.Events.ScriptStopping -= RestoreOptionsOnStop;
        RestoreOptions();
        return true;
    }

    private void RestoreOptions()
    {
        Bot.Options.DisableCollisions = _collisionsBefore;
        Bot.Options.InfiniteRange = _infiniteBefore;
        Bot.Log($"[SkillRange] Options back: Infinite range {(_infiniteBefore ? "on" : "off")}, Disable collisions {(_collisionsBefore ? "on" : "off")}.");
    }

    /// <summary>Once: collisions as before (the next room load also brings the walls back) and the class worn before the run.</summary>
    private void RestoreWorld()
    {
        if (_restored)
            return;
        _restored = true;
        Bot.Skills.Stop();
        Bot.Options.DisableCollisions = _collisionsBefore;
        if (_wornBefore != 0 && !Bot.Inventory.IsEquipped(_wornBefore))
        {
            Bot.Combat.CancelTarget();
            if (!Bot.Inventory.Contains(_wornBefore) && Bot.Bank.Contains(_wornBefore) && Bot.Inventory.FreeSlots > 0)
                Core.Unbank(_wornBefore);
            Bot.Log(WearItem(_wornBefore) ? "[SkillRange] The class worn before the run is back on." : "[SkillRange] Could not wear the class worn before the run again.");
        }
    }

    private void ReadSettings()
    {
        var config = Bot.Config!;
        _only = (config.Get<string>("OnlyClasses") ?? "").Trim();
        _skipKnown = config.Get<bool>("SkipKnown");
        _path = Environment.ExpandEnvironmentVariables((config.Get<string>("ResultPath") ?? "").Trim());
        if (_path.Length == 0)
            _path = Path.Combine(ClientFileSources.SkuaDIR, "SkuaSim", "skill_range.json");
    }

    private void Run()
    {
        Core.SoloGearOn = false; // the class only, no CBO gear sets
        Core.FarmGearOn = false;
        Bot.Options.InfiniteRange = false; // SetOptions turned it on; the real ranges come back with the next equip

        var wanted = _only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var classes = Bot.Inventory.Items.Concat(Bot.Bank.Items)
            .Where(i => i.Category == ItemCategory.Class && !i.Temp && (wanted.Count == 0 || wanted.Contains(i.Name)))
            .GroupBy(i => i.ID).Select(g => g.First())
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.ID).ToList();
        foreach (var c in classes.Where(c => c.Upgrade && !Bot.Player.IsMember))
            Bot.Log($"[SkillRange] {c.Name}: member-only class on a free account, skipped.");
        classes = classes.Where(c => !c.Upgrade || Bot.Player.IsMember).ToList();
        var known = _skipKnown ? KnownClasses() : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var todo = classes.Where(c => !known.Contains(c.Name)).ToList();
        Bot.Log($"[SkillRange] Version {Version}: {classes.Count} classes, {todo.Count} to measure (about {todo.Count * 2} min). Results: {_path}");
        foreach (var cls in todo)
        {
            if (Bot.ShouldExit || _readFailed)
                break;
            Measure(cls, classes);
        }
        if (!Bot.ShouldExit)
            LogSummary();
    }

    // ------------------------------------------------------------------ one class

    private void Measure(InventoryItem cls, List<InventoryItem> all)
    {
        _unreachable.Clear();
        _unreachableWhy.Clear();
        _walkStops = 0;
        Bot.Log($"[SkillRange] {cls.Name}: equipping with Infinite range off.");
        var slots = WearFresh(cls, all);
        if (slots == null)
            return;
        if (!JoinTestRoom())
        {
            Bot.Log("[SkillRange] STOPPED: could not join a private /mqlesson room.");
            _readFailed = true;
            return;
        }
        slots = ReadSlots(); // the same slots, read where they are used
        if (slots == null || Infinite(slots).Count > 0)
        {
            Bot.Log($"[SkillRange] {cls.Name}: the skills could not be read in the test room{(slots == null ? "" : " (" + string.Join("; ", Infinite(slots)) + ")")}; not recorded.");
            Rejected();
            LeaveTestRoom();
            return;
        }
        _rejectedInRow = 0;
        _warmup = true; // the avatar and the monsters need a moment after the room loads
        var ready = false;
        for (var i = 0; i < 20 && !ready && !Bot.ShouldExit; i++)
        {
            ready = ReadWorld(out _, out _, out _, out _, out _);
            if (!ready)
                Bot.Sleep(500);
        }
        _warmup = false;
        if (!ready && !ReadWorld(out _, out _, out _, out _, out _))
        {
            LeaveTestRoom();
            return;
        }
        Bot.Skills.Stop();
        try
        {
            Sweep(slots);
        }
        finally
        {
            Bot.Combat.CancelTarget();
            LeaveTestRoom();
        }
        if (Bot.ShouldExit)
            return;
        var entry = Entry(slots);
        _done.Add((cls.Name, entry));
        Save(cls.Name, entry);
        Bot.Log($"[SkillRange] {cls.Name}: done.");
    }

    /// <summary>Wears the class in the hall; when a slot still reads 20000 (no new sAct came), wears another class and this one again.</summary>
    private List<Slot>? WearFresh(InventoryItem cls, List<InventoryItem> all)
    {
        if (!WearClass(cls))
            return null;
        var slots = ReadSlots();
        if (slots != null && Infinite(slots).Count > 0)
        {
            Bot.Log($"[SkillRange] {cls.Name}: {string.Join("; ", Infinite(slots))}; wearing another class and this one again.");
            var other = all.FirstOrDefault(c => c.ID != cls.ID && (!c.Upgrade || Bot.Player.IsMember));
            if (other != null && WearClass(other) && WearClass(cls))
                slots = ReadSlots();
        }
        if (slots == null)
        {
            Fail("world.actions.active cannot be read");
            return null;
        }
        if (Infinite(slots).Count > 0)
        {
            Bot.Log($"[SkillRange] {cls.Name}: still {string.Join("; ", Infinite(slots))} (Infinite range is still applied); not recorded.");
            Rejected();
            return null;
        }
        return slots;
    }

    /// <summary>The real skills that read 20000, as log text. The potion action is not a skill and is never listed.</summary>
    private static List<string> Infinite(List<Slot> slots) =>
        SkillRangeLogic.InfiniteSkills(slots.Select(s => (s.Index, s.Ref, s.Name, s.Range)));

    /// <summary>Two classes in a row rejected for the same reason mean the setup is wrong: stop instead of swapping through all classes.</summary>
    private void Rejected()
    {
        if (SkillRangeLogic.ShouldStop(++_rejectedInRow))
        {
            Bot.Log($"[SkillRange] STOPPED: {_rejectedInRow} classes in a row still have real skills at range {InfiniteValue}. Infinite range is probably still applied; nothing more is measured.");
            _readFailed = true;
        }
    }

    /// <summary>Far to near on the monster's row, then (range 301 or less) the vertical marks. Slots already accepted are not tried again.</summary>
    private void Sweep(List<Slot> slots)
    {
        foreach (var s in slots)
        {
            if (s.Range == 0 && !s.Self)
                s.NotTested = "range 0 and not a self skill";
            else if (!s.IsOk || s.Locked)
                s.NotTested = "locked or not OK";
        }
        var pending = slots.Where(s => s.NotTested == null && !s.Self).ToList();
        Bot.Log($"[SkillRange] {slots.Count(s => s.Self)} self skills, {pending.Count} to test: {string.Join(", ", pending.Select(s => $"{s.Name} ({s.Range})"))}.");
        foreach (var mark in SkillRangeLogic.Marks)
        {
            foreach (var s in pending.Where(s => !s.Accepted && s.NotTested == null).ToList())
            {
                if (Bot.ShouldExit || _readFailed)
                    return;
                if (!_unreachable.Contains((mark, 0)))
                    TryCast(s, mark, 0);
            }
        }
        var vertical = pending.Where(s => s.Accepted && s.Range <= SkillRangeLogic.BoxLimit).ToList();
        foreach (var dy in SkillRangeLogic.VerticalMarks)
        {
            foreach (var s in vertical.Where(s => !s.AcceptedVertical && s.NotTested == null).ToList())
            {
                if (Bot.ShouldExit || _readFailed)
                    return;
                if (!_unreachable.Contains(((int)SkillRangeLogic.VerticalDx, dy)))
                    TryCast(s, SkillRangeLogic.VerticalDx, dy);
            }
        }
    }

    /// <summary>One cast of one slot at (dx, dy) range units from the monster. A try on a dead or moving target is made again.</summary>
    private void TryCast(Slot s, double dx, double dy)
    {
        for (var attempt = 0; attempt < MaxTries && !Bot.ShouldExit && s.NotTested == null; attempt++)
        {
            if (!SelectMonster())
            {
                if (!_readFailed && !Bot.ShouldExit)
                    s.NotTested = "the monster could not be selected";
                return;
            }
            if (!GoTo(dx, dy) || !WaitReady(s))
                return;
            if (!ReadWorld(out var mx0, out var my0, out var px0, out var py0, out var hp0))
                return;
            var ts0 = Ts(s.Index);
            Bot.Skills.UseSkill(s.Index);
            Bot.Sleep(150);
            var ts1 = Ts(s.Index);
            Bot.Sleep(450);
            var ts2 = Ts(s.Index);
            if (!ReadWorld(out var mx1, out var my1, out var px1, out var py1, out var hp1))
                return;
            Bot.Combat.CancelTarget(); // stops the auto attack timer a try of slot 0 may have started
            var accepted = ts1 != ts0;
            if (accepted && ts2 == ts0)
            {
                Bot.Log($"[SkillRange] {s.Name}: the game took the cast back (ts reset); tried again.");
                continue;
            }
            if (Math.Abs(mx1 - mx0) > 3 || Math.Abs(my1 - my0) > 3 || (!accepted && (Math.Abs(px1 - px0) > 3 || Math.Abs(py1 - py0) > 3)) || (!accepted && hp1 <= 0))
                continue; // the monster moved or died, or something moved us: the check ran at an unknown distance
            var tryRecord = new SkillRangeLogic.Try(Math.Round(Math.Abs(mx0 - px0) / _scale, 1), Math.Round(Math.Abs(my0 - py0) / _scale, 1), accepted);
            s.Tries.Add(tryRecord);
            if (accepted)
            {
                s.Accepted = true;
                if (dy > 0)
                    s.AcceptedVertical = true;
            }
            return;
        }
        if (s.NotTested == null && !Bot.ShouldExit && !_readFailed && !s.Accepted)
        {
            // This mark gave no result for this slot; the next mark still may.
            s.LeftOut.Add(((int)dx, (int)dy));
            Bot.Log($"[SkillRange] {s.Name}: the monster kept moving or dying around the cast at {dx:0}/{dy:0}; that mark is left out for this skill.");
        }
    }

    // ------------------------------------------------------------------ the world, read through Flash

    /// <summary>Reads the monster, the player and the room scale. False (logged once, and the run stops) when a path does not answer.</summary>
    private bool ReadWorld(out double mx, out double my, out double px, out double py, out double hp)
    {
        (mx, my, px, py, hp) = (double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
        try
        {
            _scale = Number("world.SCALE");
            px = Number("world.myAvatar.pMC.x");
            py = Number("world.myAvatar.pMC.y");
            if (_monIndex < 0 || Number($"world.monsters.{_monIndex}.objData.MonMapID") != MonMapId)
                _monIndex = FindMonster();
            if (_monIndex < 0)
                return Fail("the monster with MonMapID 13 is not in world.monsters");
            mx = Number($"world.monsters.{_monIndex}.pMC.x");
            my = Number($"world.monsters.{_monIndex}.pMC.y");
            hp = Number($"world.monsters.{_monIndex}.dataLeaf.intHP");
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
        if (!(_scale > 0.1 && _scale < 3))
            return Fail($"world.SCALE is {_scale}");
        return true;
    }

    private static double Number(string path)
    {
        var v = Bot.Flash.GetGameObject<double>(path, double.NaN);
        if (double.IsNaN(v) || double.IsInfinity(v))
            throw new InvalidOperationException($"cannot read {path}");
        return v;
    }

    private bool Fail(string why)
    {
        if (_warmup)
            return false;
        if (_told.Add(why))
            Bot.Log($"[SkillRange] STOPPED: {why}. The Flash paths of this client do not answer as expected; nothing more is measured.");
        _readFailed = true;
        return false;
    }

    private static int FindMonster()
    {
        var count = (int)Number("world.monsters.length");
        for (var i = 0; i < count; i++)
            if (Number($"world.monsters.{i}.objData.MonMapID") == MonMapId)
                return i;
        return -1;
    }

    private static long Ts(int index) => (long)Bot.Flash.GetGameObject<double>($"world.actions.active.{index}.ts", 0);

    /// <summary>The six action slots as the game holds them now.</summary>
    private List<Slot>? ReadSlots()
    {
        try
        {
            var array = JArray.Parse(Bot.Flash.GetGameObject("world.actions.active") ?? "");
            var slots = new List<Slot>();
            for (var i = 0; i < Math.Min(6, array.Count); i++)
                if (array[i] is JObject o && !SkillRangeLogic.IsPotion((string?)o["ref"]))
                    slots.Add(new Slot(i, o));
            return slots.Count == 0 ? null : slots;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------ marks, target, readiness

    private bool SelectMonster()
    {
        for (var i = 0; i < 80 && !Bot.ShouldExit; i++) // a respawn takes about 2 s; never count a try on a dead target
        {
            if (ReadWorld(out _, out _, out _, out _, out var hp) && hp > 0 && Bot.Combat.SelectMonster(MonMapId))
                return true;
            if (_readFailed)
                return false;
            Bot.Sleep(250);
        }
        return false;
    }

    /// <summary>
    /// Walks to dx range units left of the monster and dy above or below its row, then checks the real position. The client ends
    /// a walk when two frames give the same rounded position (Game4000r9.swf, AvatarMC.onEnterFrameWalk), so a busy PC stops a
    /// walk anywhere: a walk that stopped short is started again from there. Only a mark outside the stage, or one where the
    /// character no longer gets closer (a wall, a block), is remembered as unreachable and never cast from.
    /// </summary>
    private bool GoTo(double dx, double dy)
    {
        var stopsInPlace = 0;
        for (var walks = 0; !Bot.ShouldExit; walks++)
        {
            if (!ReadWorld(out var mx, out var my, out var px, out var py, out _))
                return false;
            var x = (int)Math.Round(mx - dx * _scale);
            var y = (int)Math.Round(my + (my + dy * _scale <= 495 ? dy : -dy) * _scale);
            if (x < 2 || x > 958 || y < 2 || y > 498)
                return MarkUnreachable(dx, dy, $"it is outside the stage (monster at {mx:0}/{my:0}, scale {_scale:0.##})");
            if (Math.Abs(px - x) <= 1.5 && Math.Abs(py - y) <= 1.5)
                return true;
            if (SkillRangeLogic.GiveUpWalking(walks, stopsInPlace))
                return MarkUnreachable(dx, dy, $"the character stopped at {px:0}/{py:0}, wanted {x}/{y}, after {walks} walks");
            double startX = px, startY = py, lastX = px, lastY = py;
            Bot.Player.WalkTo(x, y);
            var still = 0;
            var arrived = false;
            for (var w = 0; w < 100 && still < 4 && !Bot.ShouldExit; w++) // 4 = about 0.8 s without moving
            {
                Bot.Sleep(200);
                if (!ReadWorld(out _, out _, out px, out py, out _))
                    return false;
                if (arrived = Math.Abs(px - x) <= 1.5 && Math.Abs(py - y) <= 1.5)
                    break;
                still = Math.Abs(px - lastX) < 0.5 && Math.Abs(py - lastY) < 0.5 ? still + 1 : 0;
                (lastX, lastY) = (px, py);
            }
            if (!arrived)
                _walkStops++;
            stopsInPlace = arrived || Math.Abs(px - startX) >= 1 || Math.Abs(py - startY) >= 1 ? 0 : stopsInPlace + 1;
            Bot.Sleep(200);
        }
        return false;
    }

    private bool MarkUnreachable(double dx, double dy, string why)
    {
        _unreachableWhy[$"{(int)dx}/{(int)dy}"] = why;
        if (_unreachable.Add(((int)dx, (int)dy)))
            Bot.Log($"[SkillRange] The mark {dx:0}/{dy:0} cannot be reached: {why}. Skipped for every skill of this class.");
        return false;
    }

    /// <summary>Waits for the slot's own cooldown, the global cooldown and the mana. False (the slot is marked) when it never gets ready.</summary>
    private bool WaitReady(Slot s)
    {
        var limit = Math.Max(ManaWaitSeconds, s.Cooldown / 1000 + 5);
        var sw = Stopwatch.StartNew();
        while (!Bot.ShouldExit)
        {
            if (!Bot.Player.Alive)
            {
                s.NotTested = "the player died";
                return false;
            }
            if (Bot.Player.Mana >= s.Mp && Bot.Skills.CanUseSkill(s.Index))
                return true;
            if (sw.Elapsed.TotalSeconds >= (Bot.Player.Mana < s.Mp ? ManaWaitSeconds : limit))
                break;
            Bot.Sleep(200);
        }
        if (Bot.ShouldExit)
            return false;
        s.NotTested = Bot.Player.Mana < s.Mp ? $"not enough mana after {ManaWaitSeconds} s ({s.Mp} needed)"
            : StunnedNow() ? "the player is stunned" : $"never ready after {sw.Elapsed.TotalSeconds:0} s (cooldown, locked skill or no target)";
        return false;
    }

    private static bool StunnedNow()
    {
        try { return Bot.Self.HasActiveAura("Stun"); }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------ rooms, class

    private static bool InRoom(string map) => string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase) && Bot.Map.PlayerCount <= 1;

    /// <summary>Keeps the current room while nobody else is in it, else joins a new private room map-&lt;6 random digits&gt; (10 tries).</summary>
    private bool EnsureRoom(string map, string cell, string pad)
    {
        var rng = new Random();
        for (var i = 0; i < 10 && !Bot.ShouldExit; i++)
        {
            if (InRoom(map))
                break;
            var room = rng.Next(100000, 1000000);
            Core.PrivateRoomNumber = room;
            if (!string.Equals(Bot.Map.Name, map, StringComparison.OrdinalIgnoreCase))
                Core.Join($"{map}-{room}", cell, pad, ignoreCheck: true);
            else
            {
                Bot.Combat.CancelTarget();
                Bot.Wait.ForActionCooldown(GameActions.Transfer);
                Bot.Map.JoinPacket($"{map}-{room}", cell, pad);
                for (var w = 0; w < 40 && (Bot.Map.RoomNumber != room || !Bot.Map.Loaded) && !Bot.ShouldExit; w++)
                    Bot.Sleep(250);
            }
            Bot.Sleep(1000);
        }
        if (!InRoom(map))
            return false;
        if (!string.Equals(Bot.Player.Cell, cell, StringComparison.OrdinalIgnoreCase))
            Bot.Map.Jump(cell, pad);
        return true;
    }

    private bool GoToHall()
    {
        if (!EnsureRoom(Hall, HallCell, HallPad))
            return false;
        for (var i = 0; i < 40 && Bot.Player.InCombat && !Bot.ShouldExit; i++)
            Bot.Sleep(250);
        return InRoom(Hall);
    }

    /// <summary>The test room, cell p1, pad Left; Disable collisions is on only while the character is there.</summary>
    private bool JoinTestRoom()
    {
        _monIndex = -1;
        if (!EnsureRoom(Map, TestCell, TestPad))
            return false;
        Bot.Options.DisableCollisions = true;
        Bot.Sleep(500);
        return true;
    }

    private void LeaveTestRoom()
    {
        Bot.Options.DisableCollisions = _collisionsBefore;
        Bot.Combat.CancelTarget();
        _monIndex = -1;
    }

    private bool WearClass(InventoryItem cls)
    {
        if (!Bot.Inventory.Contains(cls.ID))
        {
            if (Bot.Inventory.FreeSlots < 1)
            {
                Bot.Log($"[SkillRange] {cls.Name}: in the bank and the inventory is full; skipped.");
                return false;
            }
            Core.Unbank(cls.ID); // classes are not banked again: CoreBots says Game4000 classes cannot be banked
        }
        if (!WearItem(cls.ID))
        {
            Bot.Log($"[SkillRange] {cls.Name}: could not wear the class; skipped in this run.");
            return false;
        }
        Bot.Sleep(1500); // the new sAct packet
        return true;
    }

    /// <summary>Wears an item in a private /classhall room, out of combat. A class already worn is worn again only by <see cref="WearFresh"/>.</summary>
    private bool WearItem(int id)
    {
        if (Bot.Inventory.IsEquipped(id))
            return true;
        if (!GoToHall())
            return false;
        Core.Equip(id);
        for (var i = 0; i < 12 && !Bot.ShouldExit && !Bot.Inventory.IsEquipped(id); i++)
            Bot.Sleep(250);
        return Bot.Inventory.IsEquipped(id);
    }

    // ------------------------------------------------------------------ slots and results

    private sealed class Slot
    {
        public readonly int Index;
        public readonly string Ref, Name, Tgt, Fx;
        public readonly int Range, TgtMin, TgtMax, Cooldown, Mp;
        public readonly bool Auto, IsOk, Locked, Self;
        public readonly List<SkillRangeLogic.Try> Tries = new();
        public readonly HashSet<(int Dx, int Dy)> LeftOut = new();
        public readonly string SelfLabel;
        public bool Accepted, AcceptedVertical;
        public string? NotTested;

        public Slot(int index, JObject o)
        {
            Index = index;
            Ref = (string?)o["ref"] ?? "";
            Name = (string?)o["nam"] ?? Ref;
            Tgt = (string?)o["tgt"] ?? "";
            Fx = (string?)o["fx"] ?? "";
            Range = (int?)o["range"] ?? 0;
            TgtMin = (int?)o["tgtMin"] ?? 1;
            TgtMax = (int?)o["tgtMax"] ?? 1;
            Cooldown = (int?)o["cd"] ?? 0;
            Mp = (int?)o["mp"] ?? 0;
            Auto = (bool?)o["auto"] ?? false;
            IsOk = (bool?)o["isOK"] ?? true;
            Locked = ((bool?)o["lock"] ?? false) || ((bool?)o["skillLock"] ?? false);
            Self = SkillRangeLogic.IsSelf(Tgt, TgtMin);
            SelfLabel = SkillRangeLogic.SelfLabel(Tgt, TgtMin);
        }
    }

    private JObject Entry(List<Slot> slots)
    {
        var list = new JArray();
        var results = new List<string>();
        foreach (var s in slots)
        {
            var left = s.LeftOut.Concat(_unreachable).Distinct().ToList();
            var v = SkillRangeLogic.Judge(s.Range, s.Self, s.Tries, s.NotTested, left.Where(m => m.Dy == 0).Select(m => m.Dx).ToList(), s.SelfLabel);
            if (!s.Self)
                results.Add(v.Result);
            list.Add(new JObject
            {
                ["slot"] = s.Index, ["ref"] = s.Ref, ["skill"] = s.Name, ["range"] = s.Range, ["tgt"] = s.Tgt, ["tgtMin"] = s.TgtMin,
                ["tgtMax"] = s.TgtMax, ["auto"] = s.Auto, ["fx"] = s.Fx, ["cd"] = s.Cooldown, ["mp"] = s.Mp,
                ["maxAccepted"] = v.MaxAccepted, ["minRefused"] = v.MinRefused, ["maxAcceptedDy"] = v.MaxAcceptedDy, ["minRefusedDy"] = v.MinRefusedDy,
                ["result"] = v.Result, ["agrees"] = v.Agrees, ["leftOutMarks"] = new JArray(left.Select(m => $"{m.Dx}/{m.Dy}")),
                ["tries"] = new JArray(s.Tries.Select(t => new JObject { ["dx"] = t.Dx, ["dy"] = t.Dy, ["accepted"] = t.Accepted }))
            });
        }
        return new JObject { ["dateUtc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), ["scriptVersion"] = Version, ["map"] = Map, ["scale"] = Math.Round(_scale, 2), ["complete"] = SkillRangeLogic.Complete(results),
            ["unreachableMarks"] = new JArray(_unreachable.Select(m => $"{m.Dx}/{m.Dy}")),
            ["unreachableWhy"] = JObject.FromObject(_unreachableWhy), ["walkStops"] = _walkStops, ["slots"] = list };
    }

    private void LogSummary()
    {
        if (_done.Count == 0)
        {
            Bot.Log("[SkillRange] Nothing was measured in this run.");
            return;
        }
        foreach (var (name, entry) in _done)
        {
            var slots = entry["slots"]!.OfType<JObject>().ToList();
            Bot.Log($"[SkillRange] {name}: " + string.Join(" | ", slots.OrderBy(s => (bool?)s["agrees"] == false ? 0 : 1)
                .Select(s => $"{(string?)s["skill"]} [{(int?)s["range"]}] {(string?)s["result"]}")));
        }
    }

    private HashSet<string> KnownClasses()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            WithLock(_path, () =>
            {
                if (File.Exists(_path))
                    known = SkillRangeLogic.KnownClasses(File.ReadAllText(_path));
            });
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }
        return known;
    }

    /// <summary>Merges one class into the shared file and replaces it in one step (as the class sampler does).</summary>
    private void Save(string className, JObject entry)
    {
        try
        {
            if (!WithLock(_path, () =>
                {
                    var text = File.Exists(_path) ? File.ReadAllText(_path) : null;
                    var json = SkillRangeLogic.Merge(text, className, entry, Version);
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
                    var tmp = _path + ".new";
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (text != null)
                        File.Copy(_path, _path + ".bak", overwrite: true);
                    File.Move(tmp, _path, overwrite: true);
                }))
                Bot.Log($"[SkillRange] The results file stayed locked for 10 s; {className} was not saved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Bot.Log($"[SkillRange] Could not save {className}: {ex.Message}");
        }
    }

    private static bool WithLock(string path, Action body)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToLowerInvariant())))[..16];
        using var mutex = new Mutex(false, $@"Global\SkuaSim_SkillRange_{id}");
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
}

// BEGIN LOGIC (pure: no Skua types; the SkuaSim tests compile just this block)
/// <summary>The client's range rule, the verdict of a list of tries and the merge of results files.</summary>
public static class SkillRangeLogic
{
    /// <summary>A range of 301 or less is a box; above it, a circle (World.actionRangeCheck).</summary>
    public const int BoxLimit = 301;
    public const double BoxHeight = 30, VerticalDx = 150, Tolerance = 1.5;
    /// <summary>Range units from the monster, far to near: a pair just outside and just inside every known value 301, 400/401/404, 505, 808.</summary>
    public static readonly int[] Marks = { 990, 830, 790, 520, 490, 415, 390, 315, 290, 150 };
    public static readonly int[] VerticalMarks = { 60, 36, 24 };

    public sealed record Try(double Dx, double Dy, bool Accepted);
    public sealed record Verdict(double? MaxAccepted, double? MinRefused, double? MaxAcceptedDy, double? MinRefusedDy, string Result, bool? Agrees);

    /// <summary>tgt "s" or "f" (self, friend-self) and tgtMin 0 are never range checked.</summary>
    public static bool IsSelf(string? tgt, int tgtMin) => tgtMin == 0 || tgt is "s" or "f";

    /// <summary>The client keeps the potion action (ref "i1") when a class is worn, so it keeps Skua's 20000 for good: it is not a skill.</summary>
    public const string PotionRef = "i1";
    public const int InfiniteValue = 20000;

    public static bool IsPotion(string? actionRef) => string.Equals(actionRef, PotionRef, StringComparison.Ordinal);

    /// <summary>Descriptions of the real skills (not the potion) that read 20000.</summary>
    public static List<string> InfiniteSkills(IEnumerable<(int Index, string Ref, string Name, int Range)> slots) =>
        slots.Where(s => !IsPotion(s.Ref) && s.Range == InfiniteValue).Select(s => $"slot {s.Index} {s.Name} ({s.Ref}) reads range {s.Range}").ToList();

    /// <summary>Two classes in a row rejected for a 20000 range stop the whole run.</summary>
    public static bool ShouldStop(int rejectedInRow) => rejectedInRow >= 2;

    /// <summary>"self" for tgt s/f; a hostile skill with tgtMin 0 is not range checked either, but it is not a self skill.</summary>
    public static string SelfLabel(string? tgt, int tgtMin) => tgt is "s" or "f" ? "self" : "no range check";

    /// <summary>A class entry is complete when it has no skill to test or at least one skill gave a result.</summary>
    public static bool Complete(IEnumerable<string> testedSlotResults)
    {
        var list = testedSlotResults.ToList();
        return list.Count == 0 || list.Any(r => !r.StartsWith("not tested", StringComparison.Ordinal));
    }

    /// <summary>Whether a mark is given up: five walks in a row ended where they began, or far more walks than any mark needs.</summary>
    public static bool GiveUpWalking(int walks, int stopsInPlace) => stopsInPlace >= 5 || walks >= 40;

    /// <summary>
    /// The classes of a results file that a later run may skip: entries not marked complete = false. Version 2 gave a mark up at
    /// the first walk the client cut short, so its entries with unreachable marks are measured again.
    /// </summary>
    public static HashSet<string> KnownClasses(string? json)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (json != null && Newtonsoft.Json.Linq.JObject.Parse(json)["entries"] is Newtonsoft.Json.Linq.JObject entries)
                foreach (var p in entries.Properties())
                    if ((bool?)p.Value["complete"] != false
                        && !((string?)p.Value["scriptVersion"] is "1" or "2" && p.Value["unreachableMarks"] is Newtonsoft.Json.Linq.JArray { Count: > 0 }))
                        known.Add(p.Name);
        }
        catch (Newtonsoft.Json.JsonException)
        {
        }
        return known;
    }

    /// <summary>Whether the client accepts the cast at dx, dy range units.</summary>
    public static bool Expected(int range, double dx, double dy) =>
        range <= BoxLimit ? dx <= range && dy <= BoxHeight : Math.Sqrt(dx * dx + dy * dy) <= range;

    /// <summary>The rule with the measuring error: the answers it gives at dx and dy one tolerance nearer and farther.</summary>
    public static bool Matches(int range, Try t) =>
        t.Accepted ? Expected(range, Math.Max(0, t.Dx - Tolerance), Math.Max(0, t.Dy - Tolerance)) : !Expected(range, t.Dx + Tolerance, t.Dy + Tolerance);

    /// <summary><paramref name="leftOut"/> = horizontal marks that were not tried for this slot (unreachable, or no result).</summary>
    public static Verdict Judge(int range, bool self, IReadOnlyList<Try> tries, string? notTested, IReadOnlyCollection<int>? leftOut = null, string selfLabel = "self")
    {
        if (self)
            return new(null, null, null, null, selfLabel, null);
        var horizontal = tries.Where(t => t.Dy < 3).ToList();
        var vertical = tries.Where(t => t.Dy >= 3).ToList();
        double? maxAcc = horizontal.Where(t => t.Accepted).Select(t => (double?)t.Dx).Max(), minRef = horizontal.Where(t => !t.Accepted).Select(t => (double?)t.Dx).Min();
        double? maxAccDy = vertical.Where(t => t.Accepted).Select(t => (double?)t.Dy).Max(), minRefDy = vertical.Where(t => !t.Accepted).Select(t => (double?)t.Dy).Min();
        if (tries.Count == 0)
            return new(null, null, null, null, "not tested: " + (notTested ?? "no mark gave a result"), null);
        if (notTested != null)
        {
            // Keep what was measured and say which part is missing.
            if (!tries.Any(t => t.Accepted))
                return new(maxAcc, minRef, maxAccDy, minRefDy, "not tested: " + notTested, null);
            var part = Judge(range, false, tries, null, leftOut);
            return part with { Result = $"horizontal {part.Result}; vertical not tested: {notTested}" };
        }
        if (!tries.Any(t => t.Accepted))
            return new(maxAcc, minRef, maxAccDy, minRefDy, $"not tested: refused at every mark (captured range {range}; the skill may need a resource or an aura, or the game refused it for another reason)", null);
        var farthest = Marks.Where(m => leftOut == null || !leftOut.Contains(m)).DefaultIfEmpty(0).Max();
        var missing = leftOut is { Count: > 0 } ? $"; marks not tried: {string.Join(", ", leftOut.OrderByDescending(m => m))}" : "";
        if (tries.Any(t => !Matches(range, t)))
            return new(maxAcc, minRef, maxAccDy, minRefDy, $"differs: accepted up to {Fmt(maxAcc)}, refused from {Fmt(minRef)}" +
                (vertical.Count > 0 ? $", vertical accepted up to {Fmt(maxAccDy)} and refused from {Fmt(minRefDy)}" : "") + $" (captured range {range}){missing}", false);
        if (range > farthest)
            return new(maxAcc, minRef, maxAccDy, minRefDy, $"at least {farthest} (captured range {range} is beyond the farthest mark tried){missing}", true);
        return new(maxAcc, minRef, maxAccDy, minRefDy, "agrees" + missing, true);
    }

    private static string Fmt(double? v) => v?.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) ?? "none";

    /// <summary>The results file with one class replaced or added (merge by class name); the other classes stay as they are.</summary>
    public static string Merge(string? existing, string className, Newtonsoft.Json.Linq.JObject entry, string version)
    {
        Newtonsoft.Json.Linq.JObject file;
        try
        {
            file = existing == null ? new() : Newtonsoft.Json.Linq.JObject.Parse(existing);
        }
        catch (Newtonsoft.Json.JsonException)
        {
            file = new();
        }
        if (file["entries"] is not Newtonsoft.Json.Linq.JObject entries)
            file["entries"] = entries = new();
        entries[className] = entry.DeepClone();
        file["scriptVersion"] = version;
        return file.ToString(Newtonsoft.Json.Formatting.Indented);
    }
}
// END LOGIC
