using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>
/// One active aura on the player or a monster (Phase 1 stage B3). Built only from a class mechanics spec
/// (<see cref="ClassSpecsFile"/>): the simulator never invents an aura. Stacks and expiry are virtual time.
/// </summary>
public sealed class AuraInstance
{
    public required string Name { get; init; }
    public int Stacks { get; internal set; }
    public long AppliedMs { get; internal set; }
    /// <summary>Virtual time the aura ends; null when no source gives its duration (it then lasts until removed, death or combat end).</summary>
    public long? ExpiresMs { get; internal set; }
    /// <summary>Max stacks from the spec; null = unknown (the aura then does not stack, reported).</summary>
    public int? MaxStacks { get; init; }
    /// <summary>The spec effect that applied it, e.g. <c>class 'Zz'/skill 'Burn'</c>.</summary>
    public string Source { get; init; } = "";
    public IReadOnlyList<StatMod> StatMods { get; internal set; } = [];
    /// <summary>True for an aura that never expires on its own (a passive).</summary>
    public bool Permanent { get; init; }
    /// <summary>The kind of the consumable that applied it (tonic, elixir, potion, scroll); null for a class aura.</summary>
    public string? Consumable { get; init; }
    /// <summary>The number of the account that put it there; 0 = unknown, everybody's; below 0 = a monster (<see cref="MonsterCaster"/>).</summary>
    public int Caster { get; init; }
    /// <summary>The <see cref="Caster"/> of an aura a monster puts on a player: never the class's own aura of the same name.</summary>
    public static int MonsterCaster(int mapId) => -1 - Math.Max(0, mapId);
    public bool FromMonster => Caster < 0;
    /// <summary>Not from the class itself: a captured class was measured without it (consumables, monsters).</summary>
    public bool Outside => Consumable != null || FromMonster;
    /// <summary>Kept when the auras are cleared (death): the server's <c>persist</c> flag, seen on every tonic and elixir.</summary>
    public bool Persist { get; init; }
    /// <summary>Id of the aura's running tick chain (a re-application keeps the chain, a new instance gets a new one).</summary>
    internal long TickChain { get; set; }

    public bool ActiveAt(long nowMs) => Stacks > 0 && (ExpiresMs is not { } end || nowMs < end);
}

/// <summary>
/// The auras on one entity, in application order (deterministic: a list, never a hash-ordered set). Names compare
/// case-insensitively like Skua's <c>GetAuraSnapshot</c>/<c>GetAura</c>. Expired auras are dropped lazily on read.
/// Two accounts can have the same aura on one monster: each has his own, with its own stacks (how the game stacks them is not known). The
/// <c>caster</c> of a question limits it to one account's; without one the first aura of that name answers.
/// </summary>
public sealed class AuraState
{
    private readonly List<AuraInstance> _auras = new();

    public IReadOnlyList<AuraInstance> Active(long nowMs)
    {
        Purge(nowMs);
        return _auras.ToList();
    }

    public AuraInstance? Find(string? name, long nowMs, int caster = 0)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        Purge(nowMs);
        return _auras.FirstOrDefault(a => Of(a, caster) && string.Equals(a.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static bool Of(AuraInstance aura, int caster) => caster == 0 || aura.Caster == 0 || aura.Caster == caster;

    /// <summary>This very instance is on, or was until its time ended and nobody has looked since.</summary>
    internal bool Holds(AuraInstance aura) => _auras.Contains(aura);

    /// <summary>Skua's <c>GetAuraStacks</c>: the stack count, 0 when absent.</summary>
    public int Stacks(string? name, long nowMs, int caster = 0) => Find(name, nowMs, caster)?.Stacks ?? 0;

    /// <summary>
    /// Applies <paramref name="stacks"/> stacks: a new aura, or more stacks on the same one (capped at its max stacks,
    /// 1 when unknown) with its duration started again. Returns the instance and whether it is new.
    /// </summary>
    public (AuraInstance Aura, bool IsNew) Apply(string name, long nowMs, long? durationMs, int? maxStacks, int stacks,
        IReadOnlyList<StatMod> statMods, string source, bool permanent = false, string? consumable = null, bool persist = false, int caster = 0)
    {
        var existing = Find(name, nowMs, caster);
        var cap = Math.Max(1, maxStacks ?? 1);
        if (existing != null)
        {
            existing.Stacks = Math.Min(cap, existing.Stacks + Math.Max(1, stacks));
            existing.AppliedMs = nowMs;
            existing.ExpiresMs = durationMs is { } d ? nowMs + d : null;
            return (existing, false);
        }
        var aura = new AuraInstance
        {
            Name = name.Trim(),
            Stacks = Math.Min(cap, Math.Max(1, stacks)),
            AppliedMs = nowMs,
            ExpiresMs = permanent ? null : durationMs is { } dur ? nowMs + dur : null,
            MaxStacks = maxStacks,
            Source = source,
            StatMods = statMods,
            Permanent = permanent,
            Consumable = consumable,
            Persist = persist,
            Caster = caster
        };
        _auras.Add(aura);
        return (aura, true);
    }

    /// <summary>Removes <paramref name="count"/> stacks (null = all); returns how many were removed.</summary>
    public int Consume(string name, int? count, long nowMs, int caster = 0)
    {
        var aura = Find(name, nowMs, caster);
        if (aura == null)
            return 0;
        var removed = count is { } c ? Math.Min(Math.Max(0, c), aura.Stacks) : aura.Stacks;
        aura.Stacks -= removed;
        if (aura.Stacks <= 0)
            _auras.Remove(aura);
        return removed;
    }

    public bool Remove(string name, long nowMs, int caster = 0)
    {
        var aura = Find(name, nowMs, caster);
        return aura != null && _auras.Remove(aura);
    }

    /// <summary>Drops every aura except the permanent ones (passives) and those the server keeps, e.g. on death.</summary>
    public void ClearTemporary() => _auras.RemoveAll(a => !a.Permanent && !a.Persist);

    public void ClearAll() => _auras.Clear();

    /// <summary>Drops the auras one account put there.</summary>
    internal void RemoveBy(int caster) => _auras.RemoveAll(a => a.Caster == caster);

    /// <summary>Removes the permanent auras that came from <paramref name="sourcePrefix"/> (a class change drops its passives).</summary>
    public void RemovePermanent(Func<AuraInstance, bool> match) => _auras.RemoveAll(a => a.Permanent && match(a));

    /// <summary>Sum of a stat's known amounts in percent points (per stack where the spec says so); unknown amounts are skipped. Permanent auras only with <paramref name="passives"/>, only what comes from outside the class with <paramref name="outside"/>, only the monsters' with <paramref name="monsters"/>. A monster's aura counts for everybody.</summary>
    public double StatPercent(string stat, long nowMs, Action<AuraInstance, StatMod>? unknown = null, bool passives = true, bool outside = false, int caster = 0, bool monsters = false)
    {
        Purge(nowMs);
        var total = 0.0;
        foreach (var aura in _auras.Where(a => (Of(a, caster) || a.FromMonster) && (passives || !a.Permanent) && (!outside || a.Outside) && (!monsters || a.FromMonster)))
            foreach (var mod in aura.StatMods)
            {
                if (!string.Equals(mod.Stat, stat, StringComparison.Ordinal))
                    continue;
                if (mod.Amount.Value is not { } v)
                {
                    unknown?.Invoke(aura, mod);
                    continue;
                }
                total += mod.PerStack ? v * aura.Stacks : v;
            }
        return total;
    }

    /// <summary>True while an aura of a consumable or a monster is on.</summary>
    public bool AnyOutside(long nowMs)
    {
        foreach (var aura in _auras)
            if (aura.Outside && aura.ActiveAt(nowMs))
                return true;
        return false;
    }

    /// <summary>True while an aura of a monster is on.</summary>
    public bool AnyFromMonster(long nowMs)
    {
        foreach (var aura in _auras)
            if (aura.FromMonster && aura.ActiveAt(nowMs))
                return true;
        return false;
    }

    private void Purge(long nowMs) => _auras.RemoveAll(a => !a.ActiveAt(nowMs));
}
