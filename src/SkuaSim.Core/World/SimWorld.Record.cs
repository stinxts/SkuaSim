using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>
/// What the run record (<see cref="RunRecorder"/>) needs from the world: the owner of the time that is about to pass, and short helpers for
/// the events with many fields. Nothing here changes the world, rolls or schedules.
/// </summary>
public sealed partial class SimWorld
{
    private RunRecorder Record => _ctx.Record;

    // ---------------------------------------------------------------- what the script wants

    private sealed class Search(SimWorld world, Func<SimMonster, bool> wanted, bool wholeMap, string? asked) : IDisposable
    {
        public readonly Func<SimMonster, bool> Wanted = wanted;
        public readonly bool WholeMap = wholeMap;
        public readonly string? Asked = asked;

        public void Dispose()
        {
            lock (world.Sync)
                world._searches.Remove(this);
            if (!world._ctx.StopRequested)
                world._ctx.NeverEnds = null;
            world.LifeChanged();
        }
    }

    private readonly List<Search> _searches = new();
    private SimMonster? _lastAttacked;
    private string? _killedBy;

    /// <summary>A Kill or Hunt call runs until the result is disposed: it wants these monsters, in the cell or on the whole map.</summary>
    public IDisposable Searching(Func<SimMonster, bool> wanted, bool wholeMap, string? asked)
    {
        var search = new Search(this, wanted, wholeMap, asked);
        lock (Sync)
            _searches.Add(search);
        LifeChanged();
        return search;
    }

    /// <summary>The script attacked this monster, living or not: it goes on wanting its kind until it leaves the cell.</summary>
    public void NoteAttacked(SimMonster monster)
    {
        if (ReferenceEquals(_lastAttacked, monster))
            return;
        _lastAttacked = monster;
        LifeChanged();
    }

    // ---------------------------------------------------------------- what is missing to respawn

    private string? _mapSeen;
    private string _mapShown = ""; // a house is named after its owner
    private bool _missingKnown;
    private string? _missingForCall, _missingForScript;

    /// <summary>A monster died or respawned, the character moved, or the script wants another one.</summary>
    private void LifeChanged() => _missingKnown = false;

    /// <summary>
    /// The monsters nobody can attack now: those of a running Kill or Hunt call when none of them lives, and the kind the script attacked last
    /// when all of it in the cell is dead (scripts that attack in a loop of their own).
    /// </summary>
    private void FindMissing()
    {
        _missingKnown = true;
        _missingForCall = _missingForScript = null;
        _missingMonsters = [];
        if (Map is not { } map)
            return;
        var everyCallWaits = _searches.Count > 0;
        foreach (var search in _searches)
            everyCallWaits &= !map.Monsters.Any(m => m.Alive && (search.WholeMap || Eq(m.Cell, Cell)) && search.Wanted(m));
        if (everyCallWaits)
        {
            var search = _searches[^1];
            _missingMonsters = map.Monsters.Where(m => (search.WholeMap || Eq(m.Cell, Cell)) && search.Wanted(m)).ToList();
            var names = _missingMonsters.Select(m => m.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToList();
            _missingForCall = names.Count switch
            {
                0 => $"{Record.Clean(search.Asked) ?? "?"} (not here)",
                <= 3 => string.Join(" + ", names),
                _ => $"any of {names.Count} kinds"
            };
        }
        if (_lastAttacked is { } last && Eq(last.Cell, Cell) && map.Monsters.Contains(last) &&
            !map.Monsters.Any(m => m.Alive && Eq(m.Cell, Cell) && Eq(m.Name, last.Name)))
        {
            _missingForScript = last.Name;
            if (_missingForCall == null)
                _missingMonsters = [last];
        }
    }

    // ---------------------------------------------------------------- the owner of the time

    /// <summary>
    /// To whom the next step of virtual time belongs, by the state of the world and the API call the main thread waits in. The clock asks
    /// without <see cref="Sync"/>: the main thread has the turn, and a flow that holds the lock while it waits would never give it back.
    /// </summary>
    internal TimeOwner TimeOwnerNow()
    {
        var call = Record.Call;
        var ownSleep = call is null or "Bot.Sleep" or "Bot.SleepAsync";
        if (!_missingKnown)
            Observe(FindMissing, ref _missingKnown);
        var (use, waiting, monster) =
            !Alive ? (TimeUse.Dead, null, _killedBy)
            : !MapLoaded || !LoggedIn || call != null && call.StartsWith("Bot.Map.Join", StringComparison.Ordinal) ? (TimeUse.ChangingMap, null, null)
            : _combatTickerActive && Target is { Alive: true } target ? (TimeUse.Fighting, null, target.Name)
            : _missingForCall != null ? (TimeUse.Respawn, null, _missingForCall)
            : _missingForScript != null && ownSleep ? (TimeUse.Respawn, null, _missingForScript)
            : Record.OtherWait is { } other ? (TimeUse.Other, other, null)
            : ownSleep ? (TimeUse.ScriptSleep, null, null)
            : (TimeUse.SkuaWait, call, (string?)null);
        if (!_questKeyKnown)
            Observe(FindQuestKey, ref _questKeyKnown);
        if (!ReferenceEquals(_mapSeen, MapName))
            (_mapSeen, _mapShown) = (MapName, Record.Clean(MapName));
        return new TimeOwner(use, waiting, _mapShown, monster, _wantedItem?.Name, _questKey);
    }

    /// <summary>
    /// A flow that lost its turn (the reported detach fallback) can change a list while it is read here without the lock. The record then
    /// asks again at the next step; it must never end the run.
    /// </summary>
    private static void Observe(Action look, ref bool known)
    {
        try
        {
            look();
        }
        catch (InvalidOperationException)
        {
            known = false;
        }
    }

    // ---------------------------------------------------------------- the wanted item and the quests

    private (string Name, string Key, bool Temp, int Quantity)? _wantedItem;
    private const int UnaskedKills = 3;
    private int _killsUnasked;
    private long _lastKillMs = -1;
    private bool _questKeyKnown;
    private string? _questKey;

    /// <summary>
    /// The script asked for an item that it lets Skua pick up, or a temporary one: the last one it asked for and lacks is what it farms,
    /// as long as it goes on asking (<see cref="WantedItemUnasked"/>).
    /// </summary>
    private void NoteWantedItem(string key, string? name, int? id, int quantity, bool temp)
    {
        var byId = id is > 0;
        if (_wantedItem?.Key == key)
            _killsUnasked = 0;
        if (!temp && !(byId ? PickupIds.Contains(id!.Value) : PickupNames.Contains(name!.Trim())))
            return;
        if (Quantity(temp ? TempInventory : Inventory, name, id) >= quantity)
        {
            if (_wantedItem?.Key == key)
                SetWantedItem(null);
            return;
        }
        if (_wantedItem is { } same && same.Key == key && same.Temp == temp && same.Quantity == quantity)
            return;
        var shown = byId ? _ctx.Catalog.FindItem(id!.Value)?.Name ?? (string.IsNullOrWhiteSpace(name) ? key : name.Trim()) : Record.Clean(name!.Trim());
        SetWantedItem((shown, key, temp, quantity));
    }

    private void SetWantedItem((string Name, string Key, bool Temp, int Quantity)? item)
    {
        _wantedItem = item;
        _killsUnasked = 0;
        _questKeyKnown = false;
    }

    /// <summary>
    /// A monster died. A script that farms an item asks for it again after a kill; one that only looked once whether it owns a sword does not,
    /// so after some kills without a question the item is no longer the wanted one. Monsters that die together are one kill.
    /// </summary>
    private void WantedItemUnasked()
    {
        if (_wantedItem == null || _lastKillMs == Now)
            return;
        _lastKillMs = Now;
        if (++_killsUnasked >= UnaskedKills)
            SetWantedItem(null);
    }

    /// <summary>Items came in: the wanted one may be complete, and a quest may have all of its items.</summary>
    private void ItemsGained(string name, int id)
    {
        if (_wantedItem is { } wanted && (wanted.Key == "#" + id || Eq(wanted.Key, name)) &&
            Quantity(wanted.Temp ? TempInventory : Inventory, name, id) >= wanted.Quantity)
            SetWantedItem(null);
        foreach (var quest in ActiveQuests)
            if (LoadedQuests.TryGetValue(quest, out var q) && q.Requirements.Any(r => r.ID == id))
                NoteQuestItems(quest);
    }

    private readonly HashSet<int> _questsWithItems = new();

    /// <summary>The first moment an active quest could be turned in.</summary>
    private void NoteQuestItems(int id)
    {
        if (!_questsWithItems.Contains(id) && CanComplete(id) && _questsWithItems.Add(id))
            Record.Add(new RunEvent(RunEventKind.QuestComplete) { QuestId = id, Quest = LoadedQuests[id].Name });
    }

    /// <summary>A quest was accepted, turned in or abandoned.</summary>
    internal void QuestsChanged(int id)
    {
        _questKeyKnown = false;
        if (!ActiveQuests.Contains(id))
            _questsWithItems.Remove(id);
    }

    /// <summary>
    /// The active quest; of several, those that need the wanted item. When more than one is left the time cannot be told apart, so it
    /// belongs to all of them together, once.
    /// </summary>
    private void FindQuestKey()
    {
        _questKeyKnown = true;
        var quests = ActiveQuests.Order().ToList();
        if (quests.Count > 1 && _wantedItem is { } wanted)
        {
            var needing = quests.Where(id => LoadedQuests.TryGetValue(id, out var q) && q.Requirements.Any(r => wanted.Key == "#" + r.ID || Eq(wanted.Name, r.Name))).ToList();
            if (needing.Count > 0)
                quests = needing;
        }
        _questKey = quests.Count == 0 ? null : string.Join('+', quests);
    }

    /// <summary>The names of the quests of a <see cref="TimeOwner.Quest"/> key.</summary>
    internal string QuestLabel(string key)
    {
        var ids = key.Split('+');
        var shown = ids.Take(3).Select(id => LoadedQuests.TryGetValue(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture), out var q) ? $"{id} {q.Name}" : id);
        return string.Join(" + ", shown) + (ids.Length > 3 ? $" + {ids.Length - 3} more ({string.Join(' ', ids.Skip(3))})" : "");
    }

    // ---------------------------------------------------------------- events with many fields

    private string? SkillNameOf(int slot) => slot >= 0 && slot < Skills.Length ? Skills[slot].Name : null;

    private void RecordSkill(int slot, SimMonster? target) => Record.Add(new RunEvent(RunEventKind.Skill)
        { Source = RunEvent.Player, Target = target?.Name, TargetId = target?.MapID ?? 0, Skill = slot, SkillName = SkillNameOf(slot) });

    /// <summary>The player's damage, after it was taken off the monster. <paramref name="slot"/> -1: an effect, named by <paramref name="effect"/>.</summary>
    private void RecordHit(int slot, SimMonster monster, int damage, bool crit, string? effect = null)
    {
        RestsOn.Add(ConfidencePart.DamageDealt, HitBasis(monster), damage);
        if ((monster.HitBy & 1 << Account) == 0)
        {
            monster.HitBy |= 1 << Account;
            Fought.Add(new(Record.Clean(MapName) ?? "", monster.Name));
        }
        Record.Add(new RunEvent(RunEventKind.Hit)
        {
            Source = RunEvent.Player, Target = monster.Name, TargetId = monster.MapID, Skill = slot, SkillName = SkillNameOf(slot),
            Amount = damage, Crit = crit, HpLeft = monster.HP, Reason = effect
        });
    }

    private void RecordMiss(int slot, SimMonster monster) => Record.Add(new RunEvent(RunEventKind.Miss)
        { Source = RunEvent.Player, Target = monster.Name, TargetId = monster.MapID, Skill = slot, SkillName = SkillNameOf(slot) });

    /// <summary>HP the player got since <paramref name="before"/>.</summary>
    private void RecordHeal(int before, string reason)
    {
        if (Health > before)
            Record.Add(new RunEvent(RunEventKind.Heal) { Target = RunEvent.Player, Amount = Health - before, HpLeft = Health, Reason = reason });
    }

    private void RecordItem(string name, int id, int quantity, string reason) =>
        Record.Add(new RunEvent(RunEventKind.Item) { Item = name, ItemId = id, Quantity = quantity, Reason = reason });

    /// <summary>Something the script asked for did not happen. The item's name may be the script's own text.</summary>
    private void RecordFailure(string action, string reason, string? item = null, int quest = 0) => Record.Add(new RunEvent(RunEventKind.Failure)
        { Source = action, Item = Record.Clean(item), QuestId = quest, Quest = quest > 0 && LoadedQuests.TryGetValue(quest, out var q) ? q.Name : null, Reason = reason });

    /// <summary><see cref="AuraState.Apply"/> with its event.</summary>
    private (AuraInstance Aura, bool IsNew) PutAura(AuraState on, string name, long? durationMs, int? maxStacks, int stacks,
        IReadOnlyList<Data.StatMod> statMods, string source, bool permanent = false, string? consumable = null, bool persist = false, int? caster = null, AuraShare share = AuraShare.None)
    {
        var before = on.Find(name, Now, caster ?? Account, share)?.Stacks ?? 0;
        var put = on.Apply(name, Now, durationMs, maxStacks, stacks, statMods, source, permanent, consumable, persist, caster ?? Account, share);
        if (share == AuraShare.None && caster == null && ReferenceEquals(on, SelfAuras) && on.RemoveFromAllies(name))
            Record.AurasRemoved(on);
        var monster = ReferenceEquals(on, SelfAuras) ? null : Map?.Monsters.FirstOrDefault(m => ReferenceEquals(m.Auras, on));
        Record.AuraOn(on, put.Aura, put.IsNew, before, monster?.Name ?? RunEvent.Player, monster?.MapID ?? 0);
        return put;
    }
}
