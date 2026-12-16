namespace SkuaSim.Core.World;

/// <summary>One monster name's kills-per-minute figures of a run (counters only: no roll, no scheduling).</summary>
public sealed class MonsterKpmStats
{
    public string Name { get; init; } = "";
    public int Kills { get; init; }
    /// <summary>Kills whose fight is measured (the player did damage first): the denominator of the average kill time and of the overkill.</summary>
    public int MeasuredKills { get; init; }
    public double AverageKillSeconds { get; init; }
    /// <summary>Player damage dealt to the monsters that died / their max HP (full hits, not cut at the remaining HP).</summary>
    public double Overkill { get; init; }
    /// <summary>The cell with most kills of this monster, the monsters standing in it and its respawn seconds (0 = unknown).</summary>
    public string TopCell { get; init; } = "";
    public int CellMonsters { get; init; }
    public double RespawnSeconds { get; init; }
    /// <summary>Kills of this monster in <see cref="TopCell"/> and the minutes the player spent in combat in that cell.</summary>
    public int TopCellKills { get; init; }
    public double TopCellCombatMinutes { get; init; }
    /// <summary>Kills per minute in combat in the top cell (only this monster's kills, only that cell's combat time); null when unmeasured.</summary>
    public double? FightingKpmInCell => TopCellKills > 0 && TopCellCombatMinutes > 0 ? TopCellKills / TopCellCombatMinutes : null;
    /// <summary>Monsters in the cell x 60 / respawn seconds; 0 when the respawn is unknown.</summary>
    public double RespawnCeilingKpm => RespawnSeconds > 0 ? CellMonsters * 60.0 / RespawnSeconds : 0;
}

/// <summary>The kill-time and combat-time counters of a run (SimWorld hooks; see SimWorld.Kpm.cs).</summary>
public sealed class KpmTracker
{
    private sealed class Fight
    {
        public long FirstHitMs = -1;
        public long Damage;
    }

    private sealed class PerName
    {
        public int Kills, Measured;
        public long KillMsSum, DamageSum, MaxHpSum;
        public readonly SortedDictionary<string, int> CellKills = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, (int Monsters, double RespawnSeconds)> CellInfo = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly Dictionary<SimMonster, Fight> _fights = new(ReferenceEqualityComparer.Instance);
    private readonly SortedDictionary<string, PerName> _byName = new(StringComparer.OrdinalIgnoreCase);
    private long _combatMs;
    private long _combatSinceMs = -1;
    private string _combatCell = "";
    private readonly SortedDictionary<string, long> _combatMsByCell = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Virtual ms the player spent in combat (SimWorld.InCombat), counting a fight still open at <paramref name="nowMs"/>.</summary>
    public long CombatMs(long nowMs) => _combatMs + (_combatSinceMs >= 0 ? nowMs - _combatSinceMs : 0);

    /// <summary>
    /// The combat clock. The time is credited to the cell the combat started in: moving to another cell ends the combat
    /// (SimWorld.Aggro.cs), so one stretch of combat never spans two cells.
    /// </summary>
    public void SetInCombat(bool inCombat, long nowMs, string map, string cell)
    {
        if (inCombat && _combatSinceMs < 0)
        {
            _combatSinceMs = nowMs;
            _combatCell = Key(map, cell);
        }
        else if (!inCombat && _combatSinceMs >= 0)
        {
            _combatMs += nowMs - _combatSinceMs;
            _combatMsByCell[_combatCell] = _combatMsByCell.GetValueOrDefault(_combatCell) + nowMs - _combatSinceMs;
            _combatSinceMs = -1;
        }
    }

    private long CombatMsInCell(string cell, long nowMs) =>
        _combatMsByCell.GetValueOrDefault(cell) + (_combatSinceMs >= 0 && string.Equals(_combatCell, cell, StringComparison.OrdinalIgnoreCase) ? nowMs - _combatSinceMs : 0);

    /// <summary>A hit or a DoT tick by the player: <paramref name="damage"/> in full, not cut at the HP left.</summary>
    public void RecordHit(SimMonster monster, int damage, long nowMs)
    {
        var fight = FightOf(monster);
        Add(fight, Math.Max(0, damage), nowMs);
    }

    /// <summary>The monster is back at full HP and has no memory of the fight.</summary>
    public void ResetFight(SimMonster monster) => _fights.Remove(monster);

    /// <summary>The monster died.</summary>
    public void RecordKill(SimMonster monster, string map, long nowMs, int cellMonsters, double respawnSeconds)
    {
        _fights.TryGetValue(monster, out var fight);
        _fights.Remove(monster);
        if (!_byName.TryGetValue(monster.Name, out var stats))
            _byName[monster.Name] = stats = new PerName();
        stats.Kills++;
        var cellKey = Key(map, monster.Cell);
        stats.CellKills[cellKey] = stats.CellKills.GetValueOrDefault(cellKey) + 1;
        stats.CellInfo[cellKey] = (cellMonsters, respawnSeconds);
        if (fight == null || fight.FirstHitMs < 0)
            return; // nobody measured how this one died
        stats.Measured++;
        stats.KillMsSum += nowMs - fight.FirstHitMs;
        stats.DamageSum += fight.Damage;
        stats.MaxHpSum += monster.MaxHP;
    }

    public List<MonsterKpmStats> Snapshot(long nowMs) => _byName.Select(kv =>
    {
        var s = kv.Value;
        var top = s.CellKills.OrderByDescending(c => c.Value).First().Key; // ties: first in cell-name order
        var info = s.CellInfo[top];
        return new MonsterKpmStats
        {
            Name = kv.Key,
            Kills = s.Kills,
            MeasuredKills = s.Measured,
            AverageKillSeconds = s.Measured > 0 ? s.KillMsSum / 1000.0 / s.Measured : 0,
            Overkill = s.MaxHpSum > 0 ? (double)s.DamageSum / s.MaxHpSum : 0,
            TopCell = top,
            CellMonsters = info.Monsters,
            RespawnSeconds = info.RespawnSeconds,
            TopCellKills = s.CellKills[top],
            TopCellCombatMinutes = CombatMsInCell(top, nowMs) / 60000.0
        };
    }).ToList();

    /// <summary>Cell names repeat across maps ("r2"), so every per-cell figure is keyed by map and cell, shown as "map r2".</summary>
    private static string Key(string map, string cell) => $"{map.ToLowerInvariant()} {cell}";

    private Fight FightOf(SimMonster monster)
    {
        if (!_fights.TryGetValue(monster, out var fight))
            _fights[monster] = fight = new Fight();
        return fight;
    }

    private static void Add(Fight fight, long damage, long nowMs)
    {
        if (damage <= 0)
            return;
        if (fight.FirstHitMs < 0)
            fight.FirstHitMs = nowMs;
        fight.Damage += damage;
    }
}
