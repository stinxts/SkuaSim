using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>For whom an aura counts when several accounts share a room.</summary>
public enum AuraShare
{
    /// <summary>For everybody it can concern.</summary>
    None,
    /// <summary>For its caster only: he has another one there for the others.</summary>
    OwnOnly,
    /// <summary>A captured class's debuff on a monster as the packets show it: for everybody but the caster, whose measured damage holds it.</summary>
    ForOthers,
    /// <summary>On a player, from another one.</summary>
    FromAlly
}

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
    public AuraShare Share { get; init; }
    /// <summary>Its numbers come from a text, not from packets.</summary>
    public bool FromText { get; internal set; }
    /// <summary>Not from the class itself: a captured class was measured without it (consumables, monsters, other players).</summary>
    public bool Outside => Consumable != null || FromMonster || Share == AuraShare.FromAlly;
    /// <summary>Kept when the auras are cleared (death): the server's <c>persist</c> flag, seen on every tonic and elixir.</summary>
    public bool Persist { get; init; }
    /// <summary>The damage a monster's shield still absorbs (SimWorld.MonsterRules.cs).</summary>
    internal long ShieldLeft { get; set; }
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

    /// <summary>The auras one account's client shows: not the caster's second one for the others, and for the others only that one.</summary>
    public IReadOnlyList<AuraInstance> SeenBy(int account, long nowMs)
    {
        Purge(nowMs);
        bool Twice(AuraInstance a, AuraShare other) => _auras.Any(o => o.Share == other && o.Caster == a.Caster && Same(o, a.Name));
        return _auras.Where(a => a.Share switch
        {
            AuraShare.ForOthers => a.Caster != account || !Twice(a, AuraShare.OwnOnly),
            AuraShare.OwnOnly => a.Caster == account || !Twice(a, AuraShare.ForOthers),
            _ => true
        }).ToList();
    }

    private static bool Same(AuraInstance aura, string name) => string.Equals(aura.Name, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>With <paramref name="caster"/> 0 the first one of that name. An account's own ones do not include what it put there for the others or got from them: those are asked for by <paramref name="share"/>.</summary>
    public AuraInstance? Find(string? name, long nowMs, int caster = 0, AuraShare share = AuraShare.None)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        Purge(nowMs);
        return _auras.FirstOrDefault(a => Same(a, name.Trim()) && share switch
        {
            AuraShare.FromAlly => a.Share == share, // the same aura from a second player is the same one
            AuraShare.ForOthers => a.Share == share && a.Caster == caster,
            _ => caster == 0 || a.Share is not (AuraShare.ForOthers or AuraShare.FromAlly) && Of(a, caster)
        });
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
        IReadOnlyList<StatMod> statMods, string source, bool permanent = false, string? consumable = null, bool persist = false, int caster = 0, AuraShare share = AuraShare.None)
    {
        var existing = Find(name, nowMs, caster, share);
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
            Caster = caster,
            Share = share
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
            RemoveWithCopy(aura);
        return removed;
    }

    public bool Remove(string name, long nowMs, int caster = 0)
    {
        var aura = Find(name, nowMs, caster);
        return aura != null && RemoveWithCopy(aura);
    }

    private bool RemoveWithCopy(AuraInstance aura)
    {
        _auras.RemoveAll(a => a.Share == AuraShare.ForOthers && a.Caster == aura.Caster && Same(a, aura.Name));
        return _auras.Remove(aura);
    }

    /// <summary>The player's own aura takes the place of the same one from another player. True when there was one.</summary>
    internal bool RemoveFromAllies(string name) => _auras.RemoveAll(a => a.Share == AuraShare.FromAlly && Same(a, name.Trim())) > 0;

    /// <summary>Drops every aura except the permanent ones (passives) and those the server keeps, e.g. on death.</summary>
    public void ClearTemporary() => _auras.RemoveAll(a => !a.Permanent && !a.Persist);

    public void ClearAll() => _auras.Clear();

    /// <summary>Drops the auras one account put there.</summary>
    internal void RemoveBy(int caster) => _auras.RemoveAll(a => a.Caster == caster);

    /// <summary>Removes the permanent auras that came from <paramref name="sourcePrefix"/> (a class change drops its passives).</summary>
    public void RemovePermanent(Func<AuraInstance, bool> match) => _auras.RemoveAll(a => a.Permanent && match(a));

    /// <summary>Sum of a stat's known amounts in percent points (per stack where the spec says so); unknown amounts are skipped. Permanent auras only with <paramref name="passives"/>, only what comes from outside the class with <paramref name="outside"/>, only the monsters' with <paramref name="monsters"/>. A monster's aura and one from another player count for everybody.</summary>
    public double StatPercent(string stat, long nowMs, Action<AuraInstance, StatMod>? unknown = null, bool passives = true, bool outside = false, int caster = 0, bool monsters = false)
    {
        Purge(nowMs);
        var total = 0.0;
        foreach (var aura in _auras.Where(a => a.Share != AuraShare.ForOthers && (Of(a, caster) || a.FromMonster || a.Share == AuraShare.FromAlly) && (passives || !a.Permanent) && (!outside || a.Outside) && (!monsters || a.FromMonster)))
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

    /// <summary>True while an aura of a consumable, a monster or another player is on.</summary>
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

    /// <summary>On a monster: a stat change from another account than this one is on.</summary>
    public bool AnyOfOthers(int account, long nowMs)
    {
        foreach (var aura in _auras)
            if (aura.Caster > 0 && aura.Caster != account && aura.Consumable == null && aura.Share != AuraShare.OwnOnly && aura.StatMods.Count > 0 && aura.ActiveAt(nowMs))
                return true;
        return false;
    }

    /// <summary>On a player: a stat change from another player whose size only a text states is on.</summary>
    public bool AnyFromText(long nowMs)
    {
        foreach (var aura in _auras)
            if (aura.FromText && aura.StatMods.Count > 0 && aura.ActiveAt(nowMs))
                return true;
        return false;
    }

    private void Purge(long nowMs) => _auras.RemoveAll(a => !a.ActiveAt(nowMs));
}
