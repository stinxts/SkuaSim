namespace SkuaSim.Core.World;

/// <summary>
/// Skua's two background loops, with its own delays: the drop pickup (ScriptDrop.HandleDrops, a 1 s timer) and the registered quests
/// (ScriptQuest._Poll, every RegisterCompleteInterval). They run as world events, beside the script; each sleep of a loop is one event.
/// </summary>
public sealed partial class SimWorld
{
    private const int LoopPollMs = 100; // ScriptWait.WAIT_SLEEP

    /// <summary>Items a running Kill.ForItem or Hunt.ForItem picks up in the moment they drop (ScriptKill.ItemDropped). One entry per call.</summary>
    public List<string> PickupAtOnce { get; } = new();

    private bool _dropLoopActive;
    private int _questLoop;
    private int _questItemsTask;
    private bool _questLoopActive;
    private readonly HashSet<int> _pickupsSent = new();
    private readonly HashSet<int> _acceptedOnRegister = new();

    /// <summary>Runs a loop that yields its sleeps in ms.</summary>
    private void RunLoop(string name, IEnumerator<int> steps)
    {
        void Step()
        {
            if (steps.MoveNext())
                _ctx.Clock.Scheduler.Schedule(Now + steps.Current, name, Step);
        }
        Step();
    }

    // ---------------------------------------------------------------- drops

    /// <summary>
    /// Asks the server for a drop. Returns its item ID, or 0 when it is not in the drop list and nothing is sent. The drop stays in the list
    /// until the server's answer (<see cref="PickupPending"/>).
    /// </summary>
    public int RequestPickup(string? name, int? id)
    {
        int dropId;
        lock (Sync)
        {
            if (DropStack.FirstOrDefault(d => Matches(d, name, id)) is not { } drop)
                return 0;
            dropId = drop.ID;
            _pickupsSent.Add(dropId);
        }
        AnswerLater("getDrop", () =>
        {
            lock (Sync)
                _pickupsSent.Remove(dropId);
            Pickup(null, dropId);
        });
        return dropId;
    }

    public bool PickupPending(int id)
    {
        lock (Sync)
            return _pickupsSent.Contains(id);
    }

    public bool DropListed(string? name, int? id)
    {
        lock (Sync)
            return DropStack.Any(d => Matches(d, name, id));
    }

    public void StartDrops()
    {
        lock (Sync)
        {
            DropsEnabled = true;
            if (_dropLoopActive)
                return;
            _dropLoopActive = true;
        }
        RunLoop("drops", DropLoop());
    }

    public void StopDrops()
    {
        lock (Sync)
            DropsEnabled = false;
    }

    /// <summary>What a refused pickup depended on (ScriptDrop.Refusal): the free slots and the quantity held in inventory, bank and temp.</summary>
    private (int Free, int Held) PickupConditions(int id)
    {
        lock (Sync)
            return (_ctx.Scenario.Player.InventorySlots - Inventory.Count, Quantity(Inventory, null, id) + Quantity(Bank, null, id) + Quantity(TempInventory, null, id));
    }

    private IEnumerator<int> DropLoop()
    {
        const int TimerMs = 1000;
        var refused = new Dictionary<int, (int Free, int Held)>();
        var due = Now + TimerMs;
        while (true)
        {
            yield return (int)Math.Max(0, due - Now);
            due += TimerMs + (Now - due) / TimerMs * TimerMs; // ticks missed while the loop was busy count as one
            if (DropInterval > 0)
                yield return DropInterval;
            lock (Sync)
            {
                if (!DropsEnabled)
                {
                    _dropLoopActive = false;
                    yield break;
                }
            }
            if (!Alive || !LoggedIn)
                continue;

            // ScriptDrop.HandleDrops: accept all; else AC drops, then reject all, else the pickup lists and RejectElse. With AcceptACDrops on
            // (Skua's default) an AC drop is never rejected.
            var acceptAll = _ctx.GetBotOption("AcceptAllDrops", false);
            var acceptAc = _ctx.GetBotOption("AcceptACDrops", true);
            var rejectAll = _ctx.GetBotOption("RejectAllDrops", false);
            List<Skua.Core.Models.Items.ItemBase> drops;
            var asked = new List<int>();
            lock (Sync)
                drops = DropStack.ToList();
            foreach (var drop in drops)
            {
                bool wanted;
                lock (Sync)
                    wanted = acceptAll || (acceptAc && drop.Coins) || (!rejectAll && (PickupNames.Contains(drop.Name) || PickupIds.Contains(drop.ID)));
                if (!wanted)
                {
                    if (rejectAll || RejectElse)
                        Reject(drop.Name, drop.ID);
                    continue;
                }
                // ScriptDrop.CanRetry: the loop asks again for a refused drop only when what refused it has changed.
                if (refused.TryGetValue(drop.ID, out var then) && PickupConditions(drop.ID) is var now &&
                    now.Held == then.Held && (then.Held > 0 || now.Free <= then.Free))
                    continue;
                refused.Remove(drop.ID);
                var sent = RequestPickup(null, drop.ID);
                asked.Add(drop.ID);
                for (var poll = 0; !acceptAll && poll < 10 && sent > 0 && PickupPending(sent) && DropsEnabled; poll++)
                    yield return LoopPollMs; // one request at a time; AcceptAllDrops sends them all at once
            }
            for (var poll = 0; acceptAll && poll < 10 && drops.Any(d => PickupPending(d.ID)) && DropsEnabled; poll++)
                yield return LoopPollMs;
            foreach (var id in asked)
                if (!PickupPending(id) && DropListed(null, id))
                    refused[id] = PickupConditions(id);
        }
    }

    // ---------------------------------------------------------------- registered quests

    public void RegisterQuests(IEnumerable<(int Id, int Reward)> quests)
    {
        int loop;
        lock (Sync)
        {
            foreach (var (id, reward) in quests)
                RegisteredQuests[id] = reward;
            if (_questLoopActive || RegisteredQuests.Count == 0)
                return;
            _questLoopActive = true;
            loop = ++_questLoop;
        }
        _ctx.Clock.Scheduler.Schedule(Now, "registered-quests", () => RunLoop("registered-quests", RegisteredQuestLoop(loop)));
    }

    /// <summary>
    /// The background task of ScriptQuest.RegisterQuests: one quest after the other, its non-temporary requirements and accept requirements go
    /// on the pickup list, 1 s later for a quest that was not loaded (Quests.EnsureLoad). A later registration or UnregisterAllQuests ends it
    /// before its next quest. Nothing takes the items off the list again or stops the pickup: unregistering leaves both as they are.
    /// </summary>
    public void AddQuestItemsToPickup(IReadOnlyList<(int Id, bool Loaded)> quests)
    {
        int task;
        lock (Sync)
            task = ++_questItemsTask;
        IEnumerator<int> Steps()
        {
            foreach (var (id, loaded) in quests)
            {
                if (task != _questItemsTask)
                    yield break;
                if (!loaded)
                    yield return 1000;
                lock (Sync)
                {
                    var quest = GetOrLoadQuest(id)!;
                    foreach (var item in quest.Requirements.Concat(quest.AcceptRequirements ?? []))
                        if (item is { Temp: false, ID: > 0 })
                            PickupIds.Add(item.ID);
                }
            }
        }
        _ctx.Clock.Scheduler.Schedule(Now, "registered-quest-items", () => RunLoop("registered-quest-items", Steps()));
    }

    /// <summary>The accept Skua's loop starts with, done by the fake API when the script registers a quest.</summary>
    public void AcceptOnRegister(int id)
    {
        if (ActiveQuests.Contains(id) || !AcceptQuest(id, log: false))
            return;
        lock (Sync)
            _acceptedOnRegister.Add(id);
    }

    /// <summary>ScriptQuest.UnregisterAllQuests: also ends the loop, at whatever wait it is.</summary>
    public void UnregisterAllQuests()
    {
        lock (Sync)
        {
            RegisteredQuests.Clear();
            _acceptedOnRegister.Clear();
            _questLoopActive = false;
            _questLoop++;
            _questItemsTask++;
        }
    }

    /// <summary>
    /// Like Skua's quest registration: only quests registered with Bot.Quests.RegisterQuests are completed (and re-accepted) automatically.
    /// Quests that are merely active wait for the script's own EnsureComplete; completing them here consumed the items the script was about to
    /// check (map items, single quest drops) and caused loops.
    /// </summary>
    private IEnumerator<int> RegisteredQuestLoop(int loop)
    {
        var triedAtMs = new Dictionary<int, long>();
        var acceptedAtMs = new Dictionary<int, long>();
        int ActionDelay() => Math.Max(0, _ctx.GetBotOption("ActionDelay", 800));

        while (true)
        {
            var started = Now;
            List<(int Id, int Reward)> registered;
            lock (Sync)
                registered = Alive && LoggedIn ? RegisteredQuests.Select(kv => (kv.Key, kv.Value)).ToList() : [];
            foreach (var (id, reward) in registered)
            {
                if (triedAtMs.TryGetValue(id, out var tried) && started - tried < 3000)
                    continue;
                bool justAccepted, active;
                lock (Sync)
                {
                    justAccepted = _acceptedOnRegister.Remove(id);
                    active = ActiveQuests.Contains(id);
                }
                if (!active)
                {
                    if (acceptedAtMs.TryGetValue(id, out var accepted) && started - accepted < 2000)
                        continue;
                    AcceptQuest(id, log: false);
                    acceptedAtMs[id] = Now;
                }
                if (!active || justAccepted)
                {
                    yield return ActionDelay();
                    if (loop != _questLoop)
                        yield break;
                }
                if (!CanComplete(id))
                    continue;

                var turnIns = MaxTurnIns(id);
                AnswerLater("tryQuestComplete", () => CompleteQuest(id, reward, log: false, turnIns));
                triedAtMs[id] = Now;
                for (var poll = 0; poll < 20 && ActiveQuests.Contains(id); poll++)
                {
                    yield return LoopPollMs;
                    if (loop != _questLoop)
                        yield break;
                }
                yield return ActionDelay();
                if (loop != _questLoop)
                    yield break;
                if (!_ctx.GetLiteFlag("ReacceptQuest"))
                {
                    AcceptQuest(id, log: false);
                    acceptedAtMs[id] = Now;
                    yield return ActionDelay();
                    if (loop != _questLoop)
                        yield break;
                }
                break; // one turn-in per cycle
            }
            yield return Math.Max(1, RegisterCompleteInterval);
            if (loop != _questLoop)
                yield break;
        }
    }

    /// <summary>The client's <c>world.maximumQuestTurnIns</c>: how often the held items suffice, at most 250; once for one-time and daily quests.</summary>
    public int MaxTurnIns(int id, int least = 1)
    {
        lock (Sync)
        {
            var q = GetOrLoadQuest(id)!;
            if (q.Once || !string.IsNullOrEmpty(q.Field) || q.Requirements.Count == 0)
                return 1;
            var times = q.Requirements.Min(r => Quantity(r.Temp ? TempInventory : Inventory, r.Name, r.ID) / Math.Max(1, r.Quantity));
            return Math.Clamp(times, least, 250);
        }
    }
}
