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
    public IReadOnlyList<StatMod> StatMods { get; init; } = [];
    /// <summary>True for an aura that never expires on its own (a passive).</summary>
    public bool Permanent { get; init; }
    /// <summary>Id of the aura's running tick chain (a re-application keeps the chain, a new instance gets a new one).</summary>
    internal long TickChain { get; set; }

    public bool ActiveAt(long nowMs) => Stacks > 0 && (ExpiresMs is not { } end || nowMs < end);
}

/// <summary>
/// The auras on one entity, in application order (deterministic: a list, never a hash-ordered set). Names compare
/// case-insensitively like Skua's <c>GetAuraSnapshot</c>/<c>GetAura</c>. Expired auras are dropped lazily on read.
/// </summary>
public sealed class AuraState
{
    private readonly List<AuraInstance> _auras = new();

    public IReadOnlyList<AuraInstance> Active(long nowMs)
    {
        Purge(nowMs);
        return _auras.ToList();
    }

    public AuraInstance? Find(string? name, long nowMs)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        Purge(nowMs);
        return _auras.FirstOrDefault(a => string.Equals(a.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Skua's <c>GetAuraStacks</c>: the stack count, 0 when absent.</summary>
    public int Stacks(string? name, long nowMs) => Find(name, nowMs)?.Stacks ?? 0;

    /// <summary>
    /// Applies <paramref name="stacks"/> stacks: a new aura, or more stacks on the same one (capped at its max stacks,
    /// 1 when unknown) with its duration started again. Returns the instance and whether it is new.
    /// </summary>
    public (AuraInstance Aura, bool IsNew) Apply(string name, long nowMs, long? durationMs, int? maxStacks, int stacks,
        IReadOnlyList<StatMod> statMods, string source, bool permanent = false)
    {
        var existing = Find(name, nowMs);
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
            Permanent = permanent
        };
        _auras.Add(aura);
        return (aura, true);
    }

    /// <summary>Removes <paramref name="count"/> stacks (null = all); returns how many were removed.</summary>
    public int Consume(string name, int? count, long nowMs)
    {
        var aura = Find(name, nowMs);
        if (aura == null)
            return 0;
        var removed = count is { } c ? Math.Min(Math.Max(0, c), aura.Stacks) : aura.Stacks;
        aura.Stacks -= removed;
        if (aura.Stacks <= 0)
            _auras.Remove(aura);
        return removed;
    }

    public bool Remove(string name, long nowMs)
    {
        var aura = Find(name, nowMs);
        return aura != null && _auras.Remove(aura);
    }

    /// <summary>Drops every aura except the permanent ones (passives), e.g. on death.</summary>
    public void ClearTemporary() => _auras.RemoveAll(a => !a.Permanent);

    public void ClearAll() => _auras.Clear();

    /// <summary>Removes the permanent auras that came from <paramref name="sourcePrefix"/> (a class change drops its passives).</summary>
    public void RemovePermanent(Func<AuraInstance, bool> match) => _auras.RemoveAll(a => a.Permanent && match(a));

    /// <summary>Sum of a stat's known amounts in percent points (per stack where the spec says so); unknown amounts are skipped. Permanent auras only with <paramref name="passives"/>.</summary>
    public double StatPercent(string stat, long nowMs, Action<AuraInstance, StatMod>? unknown = null, bool passives = true)
    {
        Purge(nowMs);
        var total = 0.0;
        foreach (var aura in _auras.Where(a => passives || !a.Permanent))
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

    private void Purge(long nowMs) => _auras.RemoveAll(a => !a.ActiveAt(nowMs));
}
