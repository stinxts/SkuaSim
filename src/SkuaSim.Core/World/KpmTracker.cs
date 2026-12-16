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
        public int LastHp = -1;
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

    /// <summary>Virtual ms the player spent in combat (SimWorld.InCombat), counting a fight still open at <paramref name="nowMs"/>.</summary>
    public long CombatMs(long nowMs) => _combatMs + (_combatSinceMs >= 0 ? nowMs - _combatSinceMs : 0);

    public void SetInCombat(bool inCombat, long nowMs)
    {
        if (inCombat && _combatSinceMs < 0)
            _combatSinceMs = nowMs;
        else if (!inCombat && _combatSinceMs >= 0)
        {
            _combatMs += nowMs - _combatSinceMs;
            _combatSinceMs = -1;
        }
    }

    /// <summary>A hit by the player: <paramref name="hpBefore"/> is the monster's HP before it. A HP drop since the last hit that no hit explains (a DoT tick) counts as player damage too.</summary>
    public void RecordHit(SimMonster monster, int hpBefore, int damage, long nowMs)
    {
        var fight = FightOf(monster);
        var effect = fight.LastHp > hpBefore ? fight.LastHp - hpBefore : 0;
        Add(fight, effect + Math.Max(0, damage), nowMs);
        fight.LastHp = Math.Max(0, hpBefore - Math.Max(0, damage));
    }

    /// <summary>The monster is back at full HP and has no memory of the fight.</summary>
    public void ResetFight(SimMonster monster) => _fights.Remove(monster);

    /// <summary>The monster died. HP left that no hit explains went to a DoT tick (its overshoot is not known, so it counts as the remaining HP).</summary>
    public void RecordKill(SimMonster monster, long nowMs, int cellMonsters, double respawnSeconds)
    {
        _fights.TryGetValue(monster, out var fight);
        _fights.Remove(monster);
        if (!_byName.TryGetValue(monster.Name, out var stats))
            _byName[monster.Name] = stats = new PerName();
        stats.Kills++;
        stats.CellKills[monster.Cell] = stats.CellKills.GetValueOrDefault(monster.Cell) + 1;
        stats.CellInfo[monster.Cell] = (cellMonsters, respawnSeconds);
        if (fight == null || fight.FirstHitMs < 0)
            return; // nobody measured how this one died
        if (fight.LastHp > 0)
            fight.Damage += fight.LastHp;
        stats.Measured++;
        stats.KillMsSum += nowMs - fight.FirstHitMs;
        stats.DamageSum += fight.Damage;
        stats.MaxHpSum += monster.MaxHP;
    }

    public List<MonsterKpmStats> Snapshot() => _byName.Select(kv =>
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
            RespawnSeconds = info.RespawnSeconds
        };
    }).ToList();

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
