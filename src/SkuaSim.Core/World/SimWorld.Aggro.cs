namespace SkuaSim.Core.World;

/// <summary>
/// When the player is in combat (AQW <c>intState</c> 2; docs/research/2026-12-12_combat_exit.md). One state for everything:
/// the player is in combat while a living monster has aggro on him.
/// <list type="bullet">
/// <item><b>Enter:</b> the first own action on a monster, also one that is dodged (real <c>ct</c> packets: the same packet
/// sets the player's and the monster's <c>intState</c> to 2).</item>
/// <item><b>Leave by killing:</b> at once. The packet that kills the last monster that has the player among its
/// <c>targets</c> also sets his <c>intState</c> to 1; with another such monster alive the state stays.</item>
/// <item><b>Cancelling the target</b> changes nothing: the client sends no packet for it (World.as setTarget), so the
/// monster keeps attacking.</item>
/// <item><b>Moving</b> to a cell (the own cell too) or a map, dying and logging out drop all aggro. The client also drops
/// its target and stops the auto attack (moveToCell → exitCell → exitCombat). The server's delay after a move is not
/// measured (at most about 1 s in the class sampler's sessions): simulated as none and reported.</item>
/// </list>
/// <para>Leaving the combat alive or dead resets the fight (user, 2026-12-14): with nobody else fighting it, each monster goes
/// back to full HP and loses every aura and DoT at once. While another account fights it, it goes on (SimWorld.Rooms.cs).</para>
/// Every monster with aggro attacks in its own chain (SimWorld.CombatEvents.cs), targeted or not. Not modelled: aggressive
/// monsters and Skua's AggroMonsters options, the server's own "too soon after
/// combat" lock. Callers hold <see cref="Sync"/>.
/// </summary>
public sealed partial class SimWorld
{
    private readonly List<SimMonster> _aggro = new();

    /// <summary>Grows with every reset: a delayed effect of an older fight does nothing.</summary>
    private long _fightResets;

    /// <summary>Living monsters that fight the player.</summary>
    public int MonstersWithAggro => _aggro.Count;

    public bool InCombat => Alive && _aggro.Count > 0;

    private void AddAggro(SimMonster monster)
    {
        if (!Alive || !monster.Alive || _aggro.Contains(monster))
            return;
        var starts = monster.Fighters.Count == 0;
        _aggro.Add(monster);
        SimRoom.Insert(monster.Fighters, this);
        monster.Engaged = true;
        _resting = false;
        UpdateCombatClock();
        StartMonsterAttacks(monster);
        if (starts)
            StartMonsterAuras(monster);
    }

    private void DropAggro(SimMonster monster)
    {
        _aggro.Remove(monster);
        monster.DropFighter(this);
        UpdateCombatClock();
    }

    /// <summary>The player left the combat or died: the monsters that fought him alone start over.</summary>
    private void ResetFight()
    {
        if (_aggro.Count > 0)
            _fightResets++;
        foreach (var monster in _aggro.ToList())
        {
            DropAggro(monster);
            if (monster.Fighters.Count > 0)
            {
                _ctx.Rooms.Assume("left", "A character who died or left before the kill gets nothing for it, and his auras and DoTs on the monster end with him.");
                _kpm.ResetFight(monster);
                monster.ClearEffectsOf(Account);
                Record.AurasRemoved(monster.Auras);
                continue;
            }
            if (monster.HP < monster.MaxHP)
                Trace.World($"{monster.Name} lost its target and is back at full HP ({monster.HP:N0} -> {monster.MaxHP:N0}).");
            monster.HP = monster.MaxHP;
            _kpm.ResetFight(monster);
            ClearEffects(monster);
        }
    }

    /// <summary>Removes every aura and DoT from a monster; their ticks stop by themselves.</summary>
    private void ClearEffects(SimMonster monster)
    {
        monster.ClearEffects();
        Record.AurasRemoved(monster.Auras);
        TellAurasRemoved(monster);
    }

    /// <summary>The player moves away (cell, map) or logs out: no target, no auto attack, no aggro.</summary>
    private void LeaveCombatByMoving()
    {
        if (InCombat)
            Trace.Synthesize("combat-exit-delay",
                "The player left a fight by moving and was out of combat at once: how long the server takes to drop the combat state " +
                "after a move is not measured (at most about 1 s in the class sampler's sessions).");
        Target = null;
        AutoAttacking = false;
        DropSentActions();
        ResetFight();
    }
}
