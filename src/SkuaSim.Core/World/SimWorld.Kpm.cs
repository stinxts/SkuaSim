namespace SkuaSim.Core.World;

/// <summary>
/// Kills per minute (docs/research/2026-12-16_kpm_and_guides.md): counters only. The tracker sees the player's hits
/// (SimWorld.CombatEvents.cs), the combat state (SimWorld.Aggro.cs) and the deaths (OnMonsterDeath); it rolls nothing,
/// schedules nothing and reads only the virtual clock.
/// </summary>
public sealed partial class SimWorld
{
    private readonly KpmTracker _kpm = new();

    /// <summary>Virtual ms spent in combat so far (the player's state, <see cref="InCombat"/>).</summary>
    public long CombatMs => _kpm.CombatMs(Now);

    public List<MonsterKpmStats> KpmByMonster()
    {
        lock (Sync)
            return _kpm.Snapshot(Now);
    }

    private void UpdateCombatClock() => _kpm.SetInCombat(InCombat, Now, MapName, Cell);

    private void RecordKill(SimMonster monster, double respawnSeconds)
    {
        var inCell = Map?.Monsters.Count(m => Eq(m.Cell, monster.Cell) && string.Equals(m.Name, monster.Name, StringComparison.OrdinalIgnoreCase)) ?? 1;
        _kpm.RecordKill(monster, MapName, Now, Math.Max(1, inCell), respawnSeconds);
    }
}
