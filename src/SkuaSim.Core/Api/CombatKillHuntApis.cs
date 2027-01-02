using Skua.Core.Models;
using Skua.Core.Models.Monsters;
using Skua.Core.Models.Skills;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Api;

public sealed class CombatApi : ApiBase
{
    public CombatApi(SimContext ctx) : base(ctx) { }

    public bool EnableCounterHandler { get; set; } = true;
    public bool StopAttacking { get; set; }

    public void ApproachTarget() { }

    public bool Attack(int id)
    {
        if (StopAttacking)
            return false;
        var mon = World.FindMonster(null, mapId: id, currentCellOnly: true, aliveOnly: true)
                  ?? World.MonstersInCell().FirstOrDefault(m => m.Alive && (m.MapID == id || m.MonID == id));
        return AttackOrCorpse(mon, m => m.MapID == id || m.MonID == id);
    }

    /// <summary>The choice of skua.swf's <c>getBestMonsterTarget</c> among the monsters of a name: the living one with the lowest HP.</summary>
    internal static SimMonster? BestTarget(IEnumerable<SimMonster> named) => named.Where(m => m.Alive).MinBy(m => m.HP);

    /// <summary>
    /// skua.swf's <c>attackTarget</c>: true for any matching monster in the cell, a living one first (<c>getBestMonsterTarget</c>). A corpse
    /// becomes the target too, and the client drops it at the next look at it (<c>getTargetMonster</c>): the character fights nobody.
    /// </summary>
    private bool AttackOrCorpse(SimMonster? living, Func<SimMonster, bool> matches)
    {
        if (World.Attack(living))
            return true;
        if (!World.LoggedIn || !World.MapLoaded || !World.MonstersInCell().Any(matches))
            return false;
        if (living == null)
        {
            World.ClearTarget();
            World.NoteAttacked(World.MonstersInCell().First(matches));
        }
        return true;
    }

    public bool Attack(Monster monster) => monster != null && Attack(monster.MapID > 0 ? monster.MapID : monster.ID);

    public bool Attack(string name)
    {
        if (StopAttacking)
            return false;
        World.EnsureRequestedMonster(name);
        return AttackOrCorpse(BestTarget(World.MonstersInCell().Where(m => SimWorld.ClientFinds(m, name))), m => SimWorld.ClientFinds(m, name));
    }

    public bool SelectMonster(int id)
    {
        var mon = World.MonstersInCell().FirstOrDefault(m => m.MapID == id || m.MonID == id);
        World.SelectTarget(mon);
        return mon != null;
    }

    public bool SelectMonster(Monster monster) => monster != null && SelectMonster(monster.MapID > 0 ? monster.MapID : monster.ID);

    public bool SelectMonster(string name)
    {
        var named = World.MonstersInCell().Where(m => SimWorld.ClientFinds(m, name)).ToList();
        var mon = BestTarget(named) ?? named.FirstOrDefault();
        World.SelectTarget(mon);
        return mon != null;
    }

    public bool AttackPlayer(string name) => false;

    // Stops the client's auto attack loop only; CancelTarget drops the target.
    public void CancelAutoAttack() => World.CancelAutoAttack();

    public void CancelTarget() => World.ClearTarget();

    // ScriptCombat.Exit: nothing when idle; else two jumps into the own cell with 300 ms between them, and Wait.ForCombatExit.
    public void Exit()
    {
        if (World.State == 1)
            return;
        World.ClearTarget();
        JumpAndWait(World.Cell, World.Pad);
        SkuaSleep(300);
        JumpAndWait(World.Cell, World.Pad);
        if (MayWait)
            Waits.ForCombatExit(10);
    }

    public void UntargetSelf() { }
}

/// <summary>The items a <c>ForItems</c> call of Kill or Hunt farms: added to the pickup list first, then picked up and counted.</summary>
internal sealed class RequiredItems : IDisposable
{
    private readonly SimWorld _world;
    private readonly List<(string Name, int Quantity, bool Temp)> _items;

    public RequiredItems(SimWorld world, IEnumerable<string> items, IEnumerable<int> quantities, IEnumerable<bool> tempItems)
    {
        _world = world;
        var quantityList = quantities.ToList();
        var tempList = tempItems.ToList();
        _items = [.. items.Select((name, i) => (name, i < quantityList.Count ? quantityList[i] : 1, i < tempList.Count && tempList[i]))];
        foreach (var (name, quantity, temp) in _items)
        {
            _world.NoteItemQuery(name, null, quantity, temp);
            if (!temp)
                lock (_world.Sync)
                {
                    _world.PickupNames.Add(name);
                    _world.PickupAtOnce.Add(name);
                }
        }
    }

    public void Dispose()
    {
        lock (_world.Sync)
            foreach (var (name, _, temp) in _items)
                if (!temp)
                    _world.PickupAtOnce.Remove(name);
    }

    public bool PickupsPending()
    {
        lock (_world.Sync)
            return _world.DropStack.Any(d => _items.Any(i => !i.Temp && SimWorld.Eq(i.Name, d.Name)) && _world.PickupPending(d.ID));
    }

    public bool AllHeld()
    {
        foreach (var (name, quantity, temp) in _items)
        {
            _world.NoteItemQuery(name, null, quantity, temp);
            if (!temp)
                _world.RequestPickup(name, null);
            if (_world.Quantity(temp ? _world.TempInventory : _world.Inventory, name) < quantity)
                return false;
        }
        return true;
    }
}

public sealed class KillApi : ApiBase
{
    public KillApi(SimContext ctx) : base(ctx) { }

    public void Player(string name) => Sleep(500);

    public void Monster(Monster monster) => Monster(monster, null);

    public void Monster(Monster monster, CancellationToken? token)
    {
        if (monster == null)
            return;
        KillLoop(m => m.MapID == monster.MapID, monster.Name, token); // Skua: Monster(monster.MapID, token)
    }

    public void Monster(string name) => Monster(name, null);

    public void Monster(string name, CancellationToken? token)
    {
        World.EnsureRequestedMonster(name);
        World.NoteNameCase(name);
        KillLoop(m => SimWorld.SkuaFinds(m, name), name, token, m => SimWorld.ClientFinds(m, name));
    }

    public void Monster(int id) => Monster(id, null);

    public void Monster(int id, CancellationToken? token)
    {
        KillLoop(m => m.MapID == id || m.MonID == id, $"#{id}", token);
    }

    public void ForItem(string name, string item, int quantity, bool tempItem) =>
        ForItems(new[] { name }, new[] { item }, new[] { quantity }, new[] { tempItem });

    public void ForItem(IEnumerable<string> names, string item, int quantity, bool tempItem) =>
        ForItems(names, new[] { item }, new[] { quantity }, new[] { tempItem });

    public void ForItems(string name, IEnumerable<string> items, IEnumerable<int> quantities, bool tempItems) =>
        ForItems(new[] { name }, items, quantities, tempItems);

    public void ForItems(string name, IEnumerable<string> items, IEnumerable<int> quantities, IEnumerable<bool> tempItems) =>
        ForItems(new[] { name }, items, quantities, tempItems);

    public void ForItems(IEnumerable<string> names, IEnumerable<string> items, IEnumerable<int> quantities, bool tempItems)
    {
        var itemList = items.ToList();
        ForItems(names, itemList, quantities, Enumerable.Repeat(tempItems, itemList.Count));
    }

    public void ForItems(IEnumerable<string> names, IEnumerable<string> items, IEnumerable<int> quantities, IEnumerable<bool> tempItems)
    {
        // ScriptKill.ForItem kills each name in turn, over and over, also when the room never holds one of them.
        var nameList = names.SelectMany(n => n.Split('|')).ToList();
        using var required = new RequiredItems(World, items, quantities, tempItems);

        foreach (var n in nameList)
            World.EnsureRequestedMonster(n);

        bool Wanted(SimMonster m) => nameList.Any(n => SimWorld.ClientFinds(m, n));
        using var search = World.Searching(Wanted, wholeMap: false, string.Join(", ", nameList));
        var noted = false;
        while (!Ctx.StopRequested && !required.AllHeld())
        {
            Ctx.ThrowIfStopping();
            if (!noted && World.MapLoaded && !World.AllMonsters().Any(Wanted))
            {
                noted = true;
                Ctx.NeverEnds = $"no monster [{string.Join(", ", nameList)}] on map '{World.MapName}'";
                Ctx.Trace.Warn($"Kill.ForItem: no monster [{string.Join(", ", nameList)}] on map '{World.MapName}'. Skua goes on trying to kill one, so the script waits here.");
            }
            foreach (var n in nameList)
            {
                Monster(n, null);
                Sleep(Math.Max(1, ActionDelayMs));
                if (required.AllHeld())
                    break;
            }
        }
    }

    /// <summary>
    /// ScriptKill._Kill: Wait.ForMonsterSpawn (up to 10 polls), then the kill. That wait asks Monsters.Exists, which a corpse satisfies until
    /// its respawn; Skua then attacks the corpse (skua.swf's getBestMonsterTarget takes a living one first), sleeps ActionDelay, and has no
    /// living target to wait for. The attack finds more than the wait (<paramref name="attack"/>: part of the name, in any case) and also
    /// comes when the wait found nothing.
    /// </summary>
    internal void KillLoop(Func<SimMonster, bool> matches, string? asked, CancellationToken? token, Func<SimMonster, bool>? attack = null)
    {
        using var search = World.Searching(matches, wholeMap: false, asked);
        Waits.ForTrue(() => token?.IsCancellationRequested == true || NotPlaying || World.MonstersInCell().Any(matches), Waits.Timeout(10, Waits.MonsterActionTimeout));
        var inCell = World.MonstersInCell().Where(attack ?? matches).ToList();
        if ((attack != null ? CombatApi.BestTarget(inCell) : inCell.FirstOrDefault(m => m.Alive)) is { } target)
            KillOne(target, token);
        else if (inCell.Count > 0)
            Sleep(Math.Max(1, ActionDelayMs));
    }

    /// <summary>
    /// The attack, ActionDelay and Wait.ForMonsterDeath (polls of 20 ms). A fight that something interrupts (the player's death, a jump, a lost
    /// target) is taken up again; in Skua the script does that by calling Kill again.
    /// </summary>
    internal void KillOne(SimMonster target, CancellationToken? token)
    {
        var deaths = target.Deaths;
        bool Over() => Ctx.StopRequested || token?.IsCancellationRequested == true || target.Deaths != deaths || !target.Alive;
        while (!Over())
        {
            Ctx.ThrowIfStopping();
            if (!World.Alive)
            {
                Sleep(500);
                continue;
            }
            if (!SimWorld.Eq(World.Cell, target.Cell))
                World.Jump(target.Cell, "Left", autoCorrect: true);

            World.Attack(target);
            Sleep(Math.Max(1, ActionDelayMs));
            while (!Over() && World.Alive && World.Target == target && World.AutoAttacking && SimWorld.Eq(World.Cell, target.Cell))
                Sleep(Math.Max(1, Waits.WAIT_SLEEP / 5));
        }
    }
}

/// <summary>
/// ScriptHunt (VibeSkua 2.1.6, <c>Skua.Core/Scripts/ScriptHunt.cs</c>), loop by loop, with what makes a wrong script hang. Skua looks again at
/// once when it finds nothing; here every 20 ms, the shortest of its own polls, so that virtual time passes and the no-progress watchdog ends a
/// hunt that would hang the game.
/// </summary>
public sealed class HuntApi : ApiBase
{
    private readonly KillApi _kill;
    private readonly CombatApi _combat;
    private readonly MonstersApi _monsters;
    private long? _lastHuntJumpMs;

    public HuntApi(SimContext ctx, KillApi kill, CombatApi combat, MonstersApi monsters) : base(ctx)
    {
        _kill = kill;
        _combat = combat;
        _monsters = monsters;
    }

    private int HuntDelayMs => Ctx.GetBotOption("HuntDelay", 1000);

    public void Monster(string name) => Monster(name, null);

    /// <summary>
    /// _Hunt by name: the cells with a living monster of the name, in the order of the map's monster list. It goes to the first one, also when
    /// one lives in the own cell.
    /// </summary>
    public void Monster(string name, CancellationToken? token)
    {
        var names = (name ?? "").Split('|');
        using var search = World.Searching(m => names.Any(n => SimWorld.SkuaFinds(m, n)), wholeMap: true, $"'{name}'");
        var noted = false;
        while (token?.IsCancellationRequested != true)
        {
            Ctx.ThrowIfStopping();
            foreach (var n in names)
                World.EnsureRequestedMonster(n);
            var cells = CellsOf(names, _monsters.GetLivingMonsterCells);
            if (cells.Count == 0)
                cells = CellsOf(names, _monsters.GetLivingMonsterDataLeafCells);
            foreach (var cell in cells)
            {
                if (token?.IsCancellationRequested == true)
                    break;
                if (!SimWorld.Eq(cell, World.Cell))
                    HuntJump(cell);
                foreach (var n in names)
                {
                    if (token?.IsCancellationRequested == true)
                        break;
                    if (!_monsters.Exists(n) || !_combat.Attack(n))
                        continue;
                    Fight(() => _kill.Monster(n, token));
                    return;
                }
                Sleep(200);
            }
            if (cells.Count == 0)
                NothingLives($"'{name}'", m => names.Any(n => SimWorld.SkuaFinds(m, n)), ref noted);
        }
    }

    public void Monster(int id) => Monster(id, null);

    /// <summary>_Hunt by ID: the monster's own ID, not its place in the map (MonMapID). It stays in the own cell when one lives there.</summary>
    public void Monster(int id, CancellationToken? token)
    {
        // An invented monster has no real ID: there its place in the map counts too.
        bool Wanted(SimMonster m) => m.MonID == id || m.Synthesized && m.MapID == id;
        using var search = World.Searching(Wanted, wholeMap: true, $"with ID {id}");
        var noted = false;
        while (token?.IsCancellationRequested != true)
        {
            Ctx.ThrowIfStopping();
            var cells = World.AllMonsters().Where(m => m.Alive && Wanted(m)).Select(m => m.Cell).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var cell in cells)
            {
                if (token?.IsCancellationRequested == true)
                    break;
                if (!cells.Contains(World.Cell, StringComparer.OrdinalIgnoreCase))
                    HuntJump(cell);
                if (token?.IsCancellationRequested == true)
                    break;
                if (_monsters.Exists(id) && _combat.Attack(id))
                {
                    Fight(() => _kill.Monster(id, token), token);
                    return;
                }
                Sleep(200);
            }
            if (cells.Count == 0)
                NothingLives($"with ID {id}", Wanted, ref noted);
        }
    }

    public void Monster(Monster monster) => Monster(monster, null);

    public void Monster(Monster monster, CancellationToken? token)
    {
        if (monster != null)
            Monster(monster.ID, token);
    }

    // ---------------------------------------------------------------- for items

    public void ForItem(string name, string item, int quantity, bool tempItem) => ForItem(name.Split('|'), item, quantity, tempItem, "Hunt.ForItem");

    public void ForItem(IEnumerable<string> names, string item, int quantity, bool tempItem) =>
        ForItem(names.SelectMany(n => n.Split('|')).ToArray(), item, quantity, tempItem, "Hunt.ForItem");

    public void ForItems(string name, IEnumerable<string> items, IEnumerable<int> quantities, bool tempItems) =>
        ForItems(new[] { name }, items, quantities, tempItems);

    public void ForItems(string name, IEnumerable<string> items, IEnumerable<int> quantities, IEnumerable<bool> tempItems) =>
        ForItems(new[] { name }, items, quantities, tempItems);

    public void ForItems(IEnumerable<string> names, IEnumerable<string> items, IEnumerable<int> quantities, bool tempItems)
    {
        var itemList = items.ToList();
        ForItems(names, itemList, quantities, Enumerable.Repeat(tempItems, itemList.Count));
    }

    /// <summary>One item after the other; each looks for the living monsters anew.</summary>
    public void ForItems(IEnumerable<string> names, IEnumerable<string> items, IEnumerable<int> quantities, IEnumerable<bool> tempItems)
    {
        var nameList = names.SelectMany(n => n.Split('|')).ToArray();
        List<string> itemList = items.ToList();
        List<int> quantityList = quantities.ToList();
        List<bool> tempList = tempItems.ToList();
        if (itemList.Count != quantityList.Count || itemList.Count != tempList.Count)
        {
            Ctx.Trace.Warn("Hunt.ForItems: the item count does not match the quantity or temp item count, so Skua hunts nothing.");
            return;
        }
        for (var i = 0; i < itemList.Count; i++)
            ForItem(nameList, itemList[i], quantityList[i], tempList[i], "Hunt.ForItems");
    }

    /// <summary>
    /// ScriptHunt.ForItem looks for the cells with a living monster <b>once</b>, at the start, and visits them from the last to the first until
    /// it has the item. When none lives at that moment it has no cell to visit and hangs, also after the monster has respawned.
    /// </summary>
    private void ForItem(string[] names, string item, int quantity, bool tempItem, string call)
    {
        using var required = new RequiredItems(World, [item], [quantity], [tempItem]);
        if (required.AllHeld())
            return;
        foreach (var n in names)
            World.EnsureRequestedMonster(n);
        var what = $"'{string.Join("|", names)}'";
        bool Wanted(SimMonster m) => names.Any(n => SimWorld.SkuaFinds(m, n));
        using var search = World.Searching(Wanted, wholeMap: true, what);
        bool Done() => Ctx.StopRequested || required.AllHeld();

        var cells = CellsOf(names, _monsters.GetLivingMonsterDataLeafCells);
        var why = cells.Count > 0 ? "none of the cells it looked up at the start holds one any more"
            : World.AllMonsters().Any(Wanted) ? "none was alive when the call began"
            : "the map has none";
        var noted = false;
        while (!Done())
        {
            Ctx.ThrowIfStopping();
            for (var i = cells.Count - 1; i >= 0 && !Done(); i--)
            {
                if (!SimWorld.Eq(World.Cell, cells[i]))
                    HuntJump(cells[i]);
                foreach (var n in names)
                {
                    if (!_monsters.Exists(n) || !_combat.Attack(n))
                    {
                        cells.RemoveAt(i); // once for each name, as in Skua, whatever cell is at that place by then
                        continue;
                    }
                    Fight(() => _kill.Monster(n, null));
                    Until(() => NotPlaying || !required.PickupsPending(), 10, Waits.WAIT_SLEEP);
                    break;
                }
            }
            if (cells.Count > 0)
                continue;
            if (!noted)
            {
                noted = true;
                Ctx.NeverEnds = $"{call} found no living monster {what} on map '{World.MapName}': {why}";
                Ctx.Trace.Warn($"{call}: no living monster {what} to hunt for '{item}' on map '{World.MapName}': {why}. Skua looks for them only once, at the start of the call, so the script hangs here.");
            }
            Sleep(PollMs);
        }
    }

    // ---------------------------------------------------------------- with priority

    public void WithPriority(string name, HuntPriorities priority) => WithPriority(name, priority, null);

    /// <summary>The only hunt that takes a name in any case.</summary>
    public void WithPriority(string name, HuntPriorities priority, CancellationToken? token)
    {
        if (priority == HuntPriorities.None)
        {
            Monster(name, token);
            return;
        }
        var names = name.Split('|');
        foreach (var n in names)
            World.EnsureRequestedMonster(n);
        ByPriority(m => names.Any(n => n == "*" || SimWorld.Eq(m.Name, n)), $"'{name}'", priority, token, byMapId: true);
    }

    public void WithPriority(Monster monster, HuntPriorities priority) => WithPriority(monster, priority, null);

    public void WithPriority(Monster monster, HuntPriorities priority, CancellationToken? token)
    {
        if (monster != null)
            WithPriority(monster.ID, priority, token);
    }

    public void WithPriority(int id, HuntPriorities priority) => WithPriority(id, priority, null);

    public void WithPriority(int id, HuntPriorities priority, CancellationToken? token)
    {
        if (priority == HuntPriorities.None)
            Monster(id, token);
        else
            ByPriority(m => m.MonID == id || m.Synthesized && m.MapID == id, $"with ID {id}", priority, token, byMapId: false);
    }

    /// <summary>
    /// _HuntWithPriority: by HP, then those of the own cell first (Close). Within HuntDelay of the last hunt jump it does not jump: it calls Kill
    /// for a monster that is not here, which finds nothing, and the hunt returns.
    /// </summary>
    private void ByPriority(Func<SimMonster, bool> wanted, string what, HuntPriorities priority, CancellationToken? token, bool byMapId)
    {
        using var search = World.Searching(wanted, wholeMap: true, what);
        var noted = false;
        while (token?.IsCancellationRequested != true)
        {
            Ctx.ThrowIfStopping();
            IEnumerable<SimMonster> ordered = World.AllMonsters();
            if (priority.HasFlag(HuntPriorities.HighHP))
                ordered = ordered.OrderByDescending(m => m.HP);
            else if (priority.HasFlag(HuntPriorities.LowHP))
                ordered = ordered.OrderBy(m => m.HP);
            if (priority.HasFlag(HuntPriorities.Close))
                ordered = ordered.OrderBy(m => SimWorld.Eq(m.Cell, World.Cell) ? 0 : 1);
            var targets = ordered.Where(m => m.Alive && wanted(m)).ToList();
            foreach (var target in targets)
            {
                if (token?.IsCancellationRequested == true)
                    break;
                var here = _monsters.Exists(target.Name);
                var mayJump = _lastHuntJumpMs is not { } last || Ctx.Clock.NowMs - last >= HuntDelayMs;
                if (!here && mayJump)
                {
                    JumpAndWait(target.Cell, "Left");
                    _lastHuntJumpMs = Ctx.Clock.NowMs;
                }
                _kill.Monster(byMapId && !here && !mayJump ? target.MapID : target.MonID, token);
                return;
            }
            if (!noted && World.MapLoaded && !World.AllMonsters().Any(wanted))
                NothingLives(what, wanted, ref noted);
            Sleep(200);
        }
    }

    // ---------------------------------------------------------------- shared

    private int PollMs => Math.Max(1, Waits.WAIT_SLEEP / 5);

    private static List<string> CellsOf(string[] names, Func<string, List<string>> cells) =>
        names.SelectMany(cells).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>At least HuntDelay between two cell jumps of a hunt.</summary>
    private void HuntJump(string cell)
    {
        var wait = _lastHuntJumpMs is { } last ? HuntDelayMs - (Ctx.Clock.NowMs - last) : 0;
        if (wait > 0)
            Sleep((int)wait);
        JumpAndWait(cell, "Left");
        _lastHuntJumpMs = Ctx.Clock.NowMs;
    }

    /// <summary>
    /// After the attack: ActionDelay, then Kill.Monster with the same name or ID, which attacks and waits once more. When the monster died in
    /// the first delay, that is another monster of the name, or its own corpse; by name it can also be one with less HP by then.
    /// </summary>
    private void Fight(Action kill)
    {
        Sleep(Math.Max(1, ActionDelayMs));
        kill();
    }

    /// <summary>The same by ID, where the fight goes on with the monster it began with.</summary>
    private void Fight(Action kill, CancellationToken? token)
    {
        var target = World.Target;
        var deaths = target?.Deaths;
        Sleep(Math.Max(1, ActionDelayMs));
        if (target is { Alive: true } && target.Deaths == deaths)
            _kill.KillOne(target, token);
        else
            kill();
    }

    /// <summary>Nothing to hunt now: one more look later, and one warning when the map holds no such monster at all.</summary>
    private void NothingLives(string what, Func<SimMonster, bool> wanted, ref bool noted)
    {
        if (!noted && World.MapLoaded && !World.AllMonsters().Any(wanted))
        {
            noted = true;
            Ctx.NeverEnds = $"no monster {what} on map '{World.MapName}'";
            Ctx.Trace.Warn($"Hunt.Monster: no monster {what} on map '{World.MapName}'. Skua goes on searching until one lives, so the script waits here.");
        }
        Sleep(PollMs);
    }
}

public sealed class SkillsApi : ApiBase
{
    public SkillsApi(SimContext ctx) : base(ctx) { }

    public int SkillTimeout
    {
        get => World.SkillTimeout;
        set { lock (World.Sync) World.SkillTimeout = value; }
    }
    public int SkillInterval
    {
        get => World.SkillIntervalMs;
        set { lock (World.Sync) World.SkillIntervalMs = value; }
    }
    public bool TimerRunning => World.SkillExecutorRunning;
    public SkillUseMode SkillUseMode { get; set; } = SkillUseMode.UseIfAvailable;

    // Skua's canUseSkill / useSkill: target, cooldown × haste and the global cooldown (SimWorld.Cooldowns.cs).
    public bool CanUseSkill(int index) => World.CanUseSkill(index);

    public bool UseSkill(int index) => World.UseSkillFromScript(index);

    public void Resume() => World.SetSkillExecutorRunning(true);
    public void Pause() => World.SetSkillExecutorRunning(false);
    // Skua.Core 2.1.6: LoadAdvanced sets SkillTimeout and SkillUseMode from its arguments (string form) or from the class
    // set in UserAdvancedSkills.json (class form); a class missing from the file gets the generic rotation (UseIfAvailable).
    public void LoadAdvanced(string skills, int skillTimeout, SkillUseMode skillMode)
    {
        SkillTimeout = skillTimeout;
        SkillUseMode = skillMode;
        World.SetRotation(SkillRotation.Parse(skills, skillMode.ToString(), skillTimeout), $"skill string \"{skills}\"");
    }
    public void LoadAdvanced(string className, bool autoEquip, ClassUseMode useMode) => LoadAdvanced(className, useMode.ToString(), autoEquip);
    public void LoadAdvanced(string className, string mode, bool autoEquip)
    {
        if (autoEquip && !string.IsNullOrWhiteSpace(className))
        {
            var item = World.Inventory.FirstOrDefault(i => SimWorld.Eq(i.Name, className));
            if (item != null)
            {
                EquipAndWait(item.ID);
                Waits.ForItemEquip(item.ID, 10);
            }
        }
        var rotation = string.Equals(className?.Trim(), "generic", StringComparison.OrdinalIgnoreCase)
            ? SkillRotation.Generic("class name \"generic\"")
            : Ctx.ScenarioRotations.Find(className) ?? Ctx.AdvancedSkills.Find(className, mode);
        if (rotation == null && !string.Equals(className?.Trim(), "generic", StringComparison.OrdinalIgnoreCase) &&
            ClassClones.FindRotation(Ctx.AdvancedSkills, Ctx.ClassCatalog, className, mode) is { } fromClone)
        {
            rotation = fromClone.Rotation;
            Ctx.Trace.Synthesize($"class-clone-rotation:{className!.Trim().ToLowerInvariant()}",
                $"Class '{className.Trim()}' has no entry in (User)AdvancedSkills.json: its rotation comes from its wiki clone '{fromClone.CloneName}' ({fromClone.Rotation.Source}).");
        }
        World.SetRotation(rotation, $"class '{className}' mode {mode}");
        var loaded = World.Rotation!;
        if (Enum.TryParse<SkillUseMode>(loaded.UseMode, true, out var useMode))
            SkillUseMode = useMode;
        if (loaded.SkillTimeout is { } timeout)
            SkillTimeout = timeout;
    }
    // Skua: StartAdvanced = LoadAdvanced + Start (the skill thread). CoreBots.EquipClass uses the class form.
    public void StartAdvanced(string skills, int skillTimeout, SkillUseMode skillMode)
    {
        LoadAdvanced(skills, skillTimeout, skillMode);
        Start();
    }
    public void StartAdvanced(string className, bool autoEquip, ClassUseMode useMode)
    {
        LoadAdvanced(className, autoEquip, useMode);
        Start();
    }
    public void StartAdvanced(string className, string mode, bool autoEquip)
    {
        LoadAdvanced(className, mode, autoEquip);
        Start();
    }
    public void Start() => World.SetSkillExecutorRunning(true);
    public void Stop() => World.StopSkills();
    public void UseBaseProvider() { }
}
