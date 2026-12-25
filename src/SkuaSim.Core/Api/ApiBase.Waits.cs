using Skua.Core.Models.Items;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Api;

/// <summary>
/// The waits inside Skua's own API calls, as Skua.Core has them (VibeSkua 2.1.6, <c>Skua.Core/Scripts</c>): its sleeps, its polls for the
/// server's answer and the client's action locks. A script's event handler runs on the game's thread in Skua and does not hold up the
/// script, so the calls it makes wait for nothing here; its own Sleep still does.
/// </summary>
public abstract partial class ApiBase
{
    protected WaitApi Waits => Ctx.WaitHandler!;

    /// <summary>False in an event handler, and while this thread holds the world (time must not move under its lock).</summary>
    protected bool MayWait => !Ctx.InEventHandler && !Monitor.IsEntered(World.Sync);

    protected int ActionDelayMs => Math.Max(0, Ctx.GetBotOption("ActionDelay", 800));

    /// <summary>A sleep in Skua's own code.</summary>
    protected void SkuaSleep(int ms)
    {
        if (ms > 0 && MayWait)
            Sleep(ms);
    }

    protected void SleepActionDelay() => SkuaSleep(ActionDelayMs);

    /// <summary>One of Skua's waits inside an API call; without waiting it is just the question whether the thing has happened.</summary>
    protected bool Until(Func<bool> done, int polls, int pollMs) => MayWait ? Waits.ForTrue(done, polls, pollMs) : done();

    /// <summary>Skua's <c>Wait.ForActionCooldown</c> before it uses a client function with an action lock.</summary>
    protected void AwaitClientLock(string action) => Until(() => World.ClientActionFree(action), Waits.Timeout(40, Waits.GameActionTimeout), Waits.WAIT_SLEEP);

    protected bool NotPlaying => !World.Alive || !World.LoggedIn;

    /// <summary>Skua's retry loop of bank and house moves: up to MaximumTries attempts, ActionDelay apart.</summary>
    protected bool Retry(Func<bool> attempt)
    {
        var tries = Ctx.GetBotOption("MaximumTries", 10);
        for (var i = 0; ;)
        {
            if (attempt())
                return true;
            if (Ctx.StopRequested || !MayWait || ++i >= tries)
                return false;
            SleepActionDelay();
        }
    }

    // ---------------------------------------------------------------- cells, bank, equipping: used by more than one API

    /// <summary>ScriptMap._jump: the client moves at once, then ActionDelay and Wait.ForCellChange.</summary>
    protected void JumpAndWait(string cell, string? pad, bool autoCorrect = true)
    {
        World.Jump(cell, pad ?? "", autoCorrect);
        SleepActionDelay();
        if (MayWait)
            Waits.ForCellChange(cell);
    }

    /// <summary>ScriptBank.Load.</summary>
    protected void LoadBank(bool wait = true)
    {
        if (World.BankWindowOpen)
            return;
        World.RequestBank();
        if (wait && MayWait)
            Waits.ForBankLoad(20);
    }

    protected bool HasSpaceFor(int id) =>
        World.Quantity(World.Inventory, null, id) > 0 || World.Inventory.Count < Ctx.Scenario.Player.InventorySlots;

    /// <summary>ScriptBank.ToInventory: nothing is sent without a free slot.</summary>
    protected bool BankToInventory(int id)
    {
        if (World.Quantity(World.Bank, null, id) <= 0)
            return false;
        if (!HasSpaceFor(id))
            return World.ToInventory(id); // refused, with its warning
        World.AnswerLater("bankToInv", () => World.ToInventory(id));
        return Until(() => NotPlaying || World.Quantity(World.Inventory, null, id) > 0, Waits.Timeout(14, Waits.ItemActionTimeout), Waits.WAIT_SLEEP / 2)
               && World.Quantity(World.Inventory, null, id) > 0;
    }

    /// <summary>ScriptInventory.ToBank.</summary>
    protected bool InventoryToBank(int id)
    {
        if (World.Inventory.FirstOrDefault(i => i.ID == id) is not { } item)
            return false;
        if (item.Equipped)
            return World.ToBank(id); // refused, with its reason
        World.AnswerLater("bankFromInv", () => World.ToBank(id));
        return Until(() => NotPlaying || World.Quantity(World.Inventory, null, id) <= 0, Waits.Timeout(14, Waits.ItemActionTimeout), Waits.WAIT_SLEEP / 2)
               && World.Quantity(World.Inventory, null, id) <= 0;
    }

    /// <summary>
    /// ScriptInventory.Equip.cs: nothing for a class that is already on; else out of combat first (at most 5 s), the client's equip lock
    /// (1.5 s after the last equip) and up to 10 polls for the answer. <paramref name="usable"/>: a slot 5 item, which the client puts in
    /// its slot itself, without the lock.
    /// </summary>
    protected void EquipAndWait(int id, bool usable = false)
    {
        var item = World.Inventory.FirstOrDefault(i => i.ID == id);
        if (item == null || item is { Equipped: true, Category: ItemCategory.Class })
        {
            if (item == null)
                World.Equip(id); // refused, with its reason
            return;
        }
        if (MayWait)
        {
            for (var waited = 0; waited < 5000 && !NotPlaying && World.InCombat; waited += 100)
                Sleep(100);
            AwaitClientLock("equipItem");
        }
        if (usable)
        {
            World.Equip(id);
            return;
        }
        if (!item.Equipped)
        {
            World.TakeClientLock("equipItem");
            World.AnswerLater("equipItem", () => World.Equip(id));
        }
        Until(() => NotPlaying || World.Inventory.Any(i => i.ID == id && i.Equipped), Waits.Timeout(10, Waits.ItemActionTimeout), Waits.WAIT_SLEEP);
    }
}
