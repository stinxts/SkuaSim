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
        return World.Attack(mon);
    }

    public bool Attack(Monster monster) => monster != null && Attack(monster.MapID > 0 ? monster.MapID : monster.ID);

    public bool Attack(string name)
    {
        if (StopAttacking)
            return false;
        World.EnsureRequestedMonster(name);
        var mon = World.FindMonster(name, currentCellOnly: true, aliveOnly: true);
        return World.Attack(mon);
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
        var mon = World.FindMonster(name, currentCellOnly: true, aliveOnly: false);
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
internal sealed class RequiredItems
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
                    _world.PickupNames.Add(name);
        }
    }

    /// <summary>Asks for the drops of the kill just made (ScriptKill.ItemDropped picks them up in the same moment).</summary>
    public void RequestPickups()
    {
        foreach (var (name, _, temp) in _items)
            if (!temp)
                _world.RequestPickup(name, null);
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
        KillLoop(() => World.MonstersInCell().FirstOrDefault(m => m.Alive && (m.MapID == monster.MapID || SimWorld.Eq(m.Name, monster.Name))), token);
    }

    public void Monster(string name) => Monster(name, null);

    public void Monster(string name, CancellationToken? token)
    {
        World.EnsureRequestedMonster(name);
        KillLoop(() => World.FindMonster(name, currentCellOnly: true, aliveOnly: true), token);
    }

    public void Monster(int id) => Monster(id, null);

    public void Monster(int id, CancellationToken? token)
    {
        KillLoop(() => World.MonstersInCell().FirstOrDefault(m => m.Alive && (m.MapID == id || m.MonID == id)), token);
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
        var nameList = names.ToList();
        var required = new RequiredItems(World, items, quantities, tempItems);

        foreach (var n in nameList)
            World.EnsureRequestedMonster(n);

        var missingWarned = false;
        while (!Ctx.StopRequested && !required.AllHeld())
        {
            Ctx.ThrowIfStopping();
            var target = World.MonstersInCell().FirstOrDefault(m => m.Alive && nameList.Any(n => SimWorld.NameMatches(m.Name, n)));
            if (target == null)
            {
                var anywhere = World.AllMonsters().FirstOrDefault(m => nameList.Any(n => SimWorld.NameMatches(m.Name, n)));
                if (anywhere == null)
                {
                    if (!missingWarned)
                    {
                        missingWarned = true;
                        Ctx.Trace.Warn($"Kill.ForItems: monster [{string.Join(", ", nameList)}] does not exist on map '{World.MapName}'.");
                    }
                    return;
                }
                Waits.ForMonsterSpawn(nameList.FirstOrDefault() ?? "*", 10);
                Sleep(ActionDelayMs);
                continue;
            }
            KillOne(target, null);
            required.RequestPickups();
            Sleep(ActionDelayMs);
        }
    }

    /// <summary>ScriptKill._Kill: up to 10 polls for a living monster, then the kill.</summary>
    internal void KillLoop(Func<SimMonster?> selector, CancellationToken? token)
    {
        SimMonster? target = null;
        Waits.ForTrue(() => token?.IsCancellationRequested == true || (target = selector()) != null, Waits.Timeout(10, Waits.MonsterActionTimeout));
        if (target != null)
            KillOne(target, token);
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

public sealed class HuntApi : ApiBase
{
    private readonly KillApi _kill;
    private long? _lastHuntJumpMs;

    public HuntApi(SimContext ctx, KillApi kill) : base(ctx) => _kill = kill;

    public void Monster(string name) => Monster(name, null);

    public void Monster(string name, CancellationToken? token)
    {
        World.EnsureRequestedMonster(name);
        var mon = FindAndJump(m => SimWorld.NameMatches(m.Name, name));
        if (mon != null)
            HuntDown(mon, () => World.FindMonster(name, currentCellOnly: true, aliveOnly: true), token);
        else
            Sleep(250);
    }

    public void Monster(int id) => Monster(id, null);

    public void Monster(int id, CancellationToken? token)
    {
        var mon = FindAndJump(m => m.MonID == id || m.MapID == id);
        if (mon != null)
            HuntDown(mon, () => World.MonstersInCell().FirstOrDefault(m => m.Alive && (m.MonID == id || m.MapID == id)), token);
        else
            Sleep(250);
    }

    public void Monster(Monster monster) => Monster(monster, null);

    public void Monster(Monster monster, CancellationToken? token)
    {
        if (monster == null)
            return;
        Monster(monster.MapID > 0 ? monster.MapID : monster.ID, token);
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
        var nameList = names.ToList();
        var required = new RequiredItems(World, items, quantities, tempItems);

        foreach (var n in nameList)
            World.EnsureRequestedMonster(n);

        while (!Ctx.StopRequested && !required.AllHeld())
        {
            Ctx.ThrowIfStopping();
            var mon = FindAndJump(m => nameList.Any(n => SimWorld.NameMatches(m.Name, n)));
            if (mon == null)
            {
                if (!World.AllMonsters().Any(m => nameList.Any(n => SimWorld.NameMatches(m.Name, n))))
                {
                    Ctx.Trace.Warn($"Hunt.ForItems: monster [{string.Join(", ", nameList)}] does not exist on map '{World.MapName}'.");
                    return;
                }
                Sleep(500);
                continue;
            }
            HuntDown(mon, () => World.MonstersInCell().FirstOrDefault(m => m.Alive && SimWorld.Eq(m.Name, mon.Name)), null);
            required.RequestPickups();
            Until(() => NotPlaying || !required.PickupsPending(), 10, Waits.WAIT_SLEEP);
        }
    }

    public void WithPriority(string name, HuntPriorities priority) => Monster(name, null);
    public void WithPriority(string name, HuntPriorities priority, CancellationToken? token) => Monster(name, token);
    public void WithPriority(Monster monster, HuntPriorities priority) => Monster(monster, null);
    public void WithPriority(Monster monster, HuntPriorities priority, CancellationToken? token) => Monster(monster, token);
    public void WithPriority(int id, HuntPriorities priority) => Monster(id, null);
    public void WithPriority(int id, HuntPriorities priority, CancellationToken? token) => Monster(id, token);

    /// <summary>
    /// ScriptHunt._Hunt: the attack and ActionDelay, then Kill.Monster with the same name, which attacks and waits once more. When the monster
    /// died in the first delay, that is another monster of the name.
    /// </summary>
    private void HuntDown(SimMonster monster, Func<SimMonster?> next, CancellationToken? token)
    {
        var deaths = monster.Deaths;
        if (World.Attack(monster))
            Sleep(Math.Max(1, ActionDelayMs));
        if (monster.Deaths == deaths)
            _kill.KillOne(monster, token);
        else
            _kill.KillLoop(next, token);
    }

    private SimMonster? FindAndJump(Func<SimMonster, bool> predicate)
    {
        var all = World.AllMonsters().Where(predicate).ToList();
        var target = all.FirstOrDefault(m => m.Alive && SimWorld.Eq(m.Cell, World.Cell))
                     ?? all.FirstOrDefault(m => m.Alive);
        if (target != null && !SimWorld.Eq(World.Cell, target.Cell))
        {
            // Skua.Core ScriptHunt: at least HuntDelay between two cell jumps of a hunt.
            var wait = _lastHuntJumpMs is { } last ? Ctx.GetBotOption("HuntDelay", 1000) - (Ctx.Clock.NowMs - last) : 0;
            if (wait > 0)
                Sleep((int)wait);
            JumpAndWait(target.Cell, "Left");
            _lastHuntJumpMs = Ctx.Clock.NowMs;
        }
        return target;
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
            : Ctx.AdvancedSkills.Find(className, mode);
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
