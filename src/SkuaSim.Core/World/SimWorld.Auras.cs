using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>
/// Auras, stacks, DoT/HoT ticks and class effects (Phase 1 stage B3), run from the frozen effect model
/// (<see cref="ClassSpecsFile"/>, data\aqw_class_specs.json): when a skill fires, the effects its <see cref="SkillSpec"/>
/// lists run; passives are permanent self auras. The simulator never invents a class number: an effect or magnitude the
/// spec leaves unknown is not applied (or applied without that part) and reported with <c>Trace.Synthesize</c>.
/// <list type="bullet">
/// <item>Stat changes add up inside a stat (percent points, per stack when the spec says so). Simulated stats: haste
/// (cooldowns and GCD), crit, damage dealt (all / physical / magical by the class's damage kind), damage taken (self:
/// incoming hits; on a monster: the player's damage to it) and mana cost. Other stats are reported, not applied.</item>
/// <item>A re-application adds its stacks (capped at the spec's max stacks; 1 when unknown) and starts the duration again.</item>
/// <item>DoT/HoT tick every <c>TickInterval</c> from the application while the aura is on; one tick is its per-tick
/// percent of one "100 % weapon damage" hit (<see cref="WeaponDamageUnit"/>) times the stacks.</item>
/// </list>
/// Determinism: auras live in lists in application order, every tick is a scheduler event in a stable order key,
/// proc chances roll <c>ProcRng</c> and damage rolls <c>CombatRng</c>; all under <see cref="Sync"/>.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The player's own auras (Bot.Self).</summary>
    public AuraState SelfAuras { get; } = new();

    /// <summary>DoT ticks dealt and HoT ticks healed (B3), for the report and tests.</summary>
    public long AuraTicks { get; private set; }
    public long AuraTickDamage { get; private set; }
    public long AuraTickHealing { get; private set; }

    private string? _specClassName;
    private ClassSpec? _classSpec;
    private HashSet<string>? _specAuraNames;
    private string? _passivesClass;
    private long _auraChain;

    private static readonly HashSet<string> SimulatedStats = new(StringComparer.Ordinal)
    {
        SpecStat.Haste, SpecStat.Crit, SpecStat.DamageOut, SpecStat.PhysicalDamageOut, SpecStat.MagicalDamageOut,
        SpecStat.DamageIn, SpecStat.ManaCost
    };

    /// <summary>
    /// Re-reads the class mechanics after <c>SimContext.ClassSpecs</c> is set (the runner loads the specs after the
    /// world exists): drops the cached spec and applies the class passives again.
    /// </summary>
    public void ReloadClassMechanics()
    {
        lock (Sync)
        {
            _specClassName = null;
            _classSpec = null;
            _specAuraNames = null;
            _passivesClass = null;
            SelfAuras.RemovePermanent(_ => true);
            Record.AurasRemoved(SelfAuras);
            RefreshClassPassives();
        }
    }

    // ---------------------------------------------------------------- spec lookup

    /// <summary>The spec of the equipped class: by a member page name, the spec name or a cited alias (case-insensitive).</summary>
    internal ClassSpec? CurrentClassSpec
    {
        get
        {
            var name = CurrentClass?.Name ?? _ctx.Scenario.Player.Class;
            if (string.Equals(name, _specClassName, StringComparison.Ordinal))
                return _classSpec;
            _specClassName = name;
            _classSpec = FindClassSpec(name);
            _specAuraNames = null;
            return _classSpec;
        }
    }

    private ClassSpec? FindClassSpec(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || _ctx.ClassSpecs is not { } file)
            return null;
        return ClassClones.FindSpec(file, _ctx.ClassCatalog, name);
    }

    /// <summary>The active skill spec for a slot: the spec's own slot, else the captured skill name.</summary>
    internal SkillSpec? SpecForSlot(int slot)
    {
        if (CurrentClassSpec is not { } spec)
            return null;
        var actives = spec.Skills.Where(s => string.Equals(s.Kind, "active", StringComparison.OrdinalIgnoreCase)).ToList();
        return actives.FirstOrDefault(s => s.Slot == slot) ??
               (slot < Skills.Length
                   ? actives.FirstOrDefault(s => s.Slot == null && string.Equals(s.Name.Trim(), Skills[slot].Name?.Trim(), StringComparison.OrdinalIgnoreCase))
                   : null);
    }

    /// <summary>Every aura name the class spec can put on anyone (for the rules report).</summary>
    internal bool SpecCanApplyAura(string name)
    {
        if (CurrentClassSpec is not { } spec)
            return false;
        if (_specAuraNames == null)
        {
            _specAuraNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Walk(IEnumerable<SpecEffect> effects)
            {
                foreach (var e in effects)
                    switch (e)
                    {
                        case ApplyAura a: _specAuraNames.Add(a.Name); Walk(a.OnTick); break;
                        case OverTime o when o.AuraName != null: _specAuraNames.Add(o.AuraName); break;
                        case ConsumeStacks c: Walk(c.Then); break;
                        case DelayedEffect d: Walk(d.Then); break;
                        case Conditional c: Walk(c.Then); Walk(c.Else); break;
                        case Summon s: Walk(s.Effects); break;
                    }
            }
            Walk(spec.Effects);
            foreach (var s in spec.Skills)
                Walk(s.Effects);
        }
        return _specAuraNames.Contains(name.Trim());
    }

    // ---------------------------------------------------------------- stats

    /// <summary>A stat's total from the player's auras, in percent points; unknown amounts are reported, not applied.</summary>
    internal double AuraStatPercent(string stat) => StatPercentOf(SelfAuras, stat);

    private double StatPercentOf(AuraState auras, string stat, bool passives = true) =>
        auras.StatPercent(stat, Now, (aura, mod) => Trace.Synthesize($"aura-amount:{aura.Name.ToLowerInvariant()}:{mod.Stat}",
            $"Aura '{aura.Name}' ({aura.Source}) changes {mod.Stat} by an amount no source states: not applied."), passives, caster: Account);

    /// <summary>Damage dealt multiplier from the player's auras and the target's "damage taken" auras (1 when none).</summary>
    private double AuraDamageMultiplier(SimMonster? target)
    {
        var pct = AuraStatPercent(SpecStat.DamageOut);
        var kind = CombatProfile?.DamageKind;
        if (kind == ClassDamageKind.Physical)
            pct += AuraStatPercent(SpecStat.PhysicalDamageOut);
        else if (kind == ClassDamageKind.Magic)
            pct += AuraStatPercent(SpecStat.MagicalDamageOut);
        else
            pct += (OutsidePercent(SpecStat.PhysicalDamageOut) + OutsidePercent(SpecStat.MagicalDamageOut)) / 2;
        var taken = target != null ? StatPercentOf(target.Auras, SpecStat.DamageIn) : 0;
        var others = OthersDebuffs(target)?.TakenFactor(kind == ClassDamageKind.Physical ? 1 : kind == ClassDamageKind.Magic ? 0 : 0.5) ?? 1;
        if (pct == 0 && taken == 0)
            return others;
        ReportBelowDisplayCap("all-out", 1 + pct / 100.0, CoreStatRatings.DisplayAllOutFloor, "all-out damage", "0.1 all-out floor");
        return Math.Max(0, 1 + pct / 100.0) * Math.Max(0, 1 + taken / 100.0) * others;
    }

    /// <summary>An uncaptured class deals a fixed DPS however fast it attacks: haste from outside (consumables, monsters) changes it.</summary>
    private double InventedHasteGain => OutsidePercent(SpecStat.Haste) is not 0 and var more && ((CombatProfile?.Stats.Haste ?? 0) + AuraStatPercent(SpecStat.Haste) / 100.0) is var haste
        ? CoreStatRatings.HasteCooldownCoefficient(haste - more / 100.0) / CoreStatRatings.HasteCooldownCoefficient(haste)
        : 1;

    // ---------------------------------------------------------------- effects

    private sealed record EffectContext(string ClassName, string SkillName, SimMonster? Target);

    /// <summary>Runs the spec effects of a skill that has just fired (after its hit).</summary>
    private void OnSkillFired(int slot, SimMonster target)
    {
        ShareWithAllies(slot);
        FollowAreaRemoval(slot); // after the hits: the skill that starts or ends it still hits as before
        if (SpecForSlot(slot) is not { } skill || skill.Effects.Count == 0)
            return;
        RunEffects(skill.Effects, new EffectContext(CurrentClassSpec!.Name, skill.Name, target));
    }

    /// <summary>The class's passives and class-wide effects as permanent self auras, refreshed when the class changes.</summary>
    private void RefreshClassPassives()
    {
        var name = CurrentClass?.Name ?? _ctx.Scenario.Player.Class;
        if (string.Equals(name, _passivesClass, StringComparison.Ordinal))
            return;
        if (_passivesClass != null)
        {
            SelfAuras.RemovePermanent(_ => true);
            Record.AurasRemoved(SelfAuras);
        }
        _passivesClass = name;
        if (CurrentClassSpec is not { } spec)
            return;
        void Passive(IEnumerable<SpecEffect> effects, string from)
        {
            foreach (var effect in effects)
                if (effect is ApplyAura { TickInterval: null } a && a.OnTick.Count == 0 && a.Flags.Count == 0)
                    PutAura(SelfAuras, a.Name.Length > 0 ? a.Name : from, null, null, 1, a.StatMods,
                        $"class '{spec.Name}'/{from} (passive)", permanent: true);
                else
                    ReportNotSimulated(spec.Name, from, effect, "passive effects other than a plain stat aura");
        }
        foreach (var skill in spec.Skills.Where(s => string.Equals(s.Kind, "passive", StringComparison.OrdinalIgnoreCase)))
            Passive(skill.Effects, skill.Name);
        Passive(spec.Effects, "class effects");
    }

    private void RunEffects(IEnumerable<SpecEffect> effects, EffectContext ctx)
    {
        foreach (var effect in effects)
        {
            switch (effect)
            {
                case DirectDamage:
                    // The hit itself is the skill's share of the class DPS (DealSourceDamage); B4 brings the weapon range.
                    break;
                case ApplyAura a:
                    ApplyAuraEffect(a, ctx);
                    break;
                case OverTime o:
                    ApplyOverTime(o, ctx);
                    break;
                case ConsumeStacks c:
                {
                    var on = AurasFor(c.On, ctx);
                    var removed = on?.Consume(c.AuraName, c.Count?.Value is { } v ? (int)Math.Round(v) : null, Now, Account) ?? 0;
                    if (removed > 0)
                        Record.AurasRemoved(on!);
                    if (removed > 0)
                        for (var i = 0; i < (c.PerStack ? removed : 1); i++)
                            RunEffects(c.Then, ctx);
                    break;
                }
                case RemoveAura r:
                    if (AurasFor(r.On, ctx) is { } from && from.Remove(r.AuraName, Now, Account))
                        Record.AurasRemoved(from);
                    break;
                case ManaChange m when m.Per == "cast" && m.Scaling == "none":
                    if (MeasuredMana != null)
                        break; // the captured mana of each cast already includes it
                    if (m.Amount?.Value is not { } amount)
                        ReportUnknown(ctx, "mana change", "its amount");
                    else if (ManaModelled && m.Target is SpecTarget.Self or SpecTarget.Party)
                        SetMana(CurrentMana() + (m.Amount.Unit == "%" ? PlayerMaxMana * amount / 100.0 : amount));
                    break;
                case CooldownChange cd when cd.Mode is "reset" or "reduce":
                    ChangeCooldowns(cd, ctx);
                    break;
                case DelayedEffect d:
                    if (Ms(d.Delay) is not { } delay)
                        ReportUnknown(ctx, "delayed effect", "its delay");
                    else
                    {
                        var (generation, resets) = (_combatGeneration, _fightResets);
                        _ctx.Clock.Scheduler.Schedule(Now + delay, "aura:delayed", () =>
                        {
                            lock (Sync)
                                if (Alive && generation == _combatGeneration && resets == _fightResets)
                                    RunEffects(d.Then, ctx);
                        }, CombatEventOrder.DelayedEffect);
                    }
                    break;
                case Conditional c:
                    switch (Evaluate(c.When, ctx))
                    {
                        case true: RunEffects(c.Then, ctx); break;
                        case false: RunEffects(c.Else, ctx); break;
                    }
                    break;
                default:
                    ReportNotSimulated(ctx.ClassName, ctx.SkillName, effect, "this effect");
                    break;
            }
        }
    }

    private AuraState? AurasFor(string who, EffectContext ctx)
    {
        switch (who)
        {
            case SpecTarget.Self:
                return SelfAuras;
            case SpecTarget.Party: // only its owner's part is simulated
                NotePartyEffect();
                return SelfAuras;
            case SpecTarget.Target:
                return ctx.Target is { Alive: true } t ? t.Auras : null;
            case SpecTarget.Enemies:
                Trace.Synthesize($"aura-aoe:{ctx.ClassName.ToLowerInvariant()}:{ctx.SkillName.ToLowerInvariant()}",
                    $"Class '{ctx.ClassName}', skill '{ctx.SkillName}': an effect on every enemy hit lands on the current target only (other monsters are not modelled as hit).");
                return ctx.Target is { Alive: true } e ? e.Auras : null;
            default: // allies: SimWorld.PlayerEffects.cs brings them what the packets show
                NotePartyEffect();
                return null;
        }
    }

    private static long? Ms(Magnitude? m) =>
        m?.Value is not { } v || v < 0 ? null : (long)Math.Round(string.Equals(m.Unit, "ms", StringComparison.OrdinalIgnoreCase) ? v : v * 1000);

    private void ApplyAuraEffect(ApplyAura a, EffectContext ctx)
    {
        var name = a.Name.Length > 0 ? a.Name : ctx.SkillName;
        if (a.Target is SpecTarget.Party or SpecTarget.Allies)
            ShareSpecAura(a, name);
        if ((a.Target == SpecTarget.Party ? SelfAuras : a.Target == SpecTarget.Allies ? null : AurasFor(a.Target, ctx)) is not { } on)
            return;
        var duration = Ms(a.Duration);
        if (duration == null)
            ReportUnknown(ctx, $"aura '{name}'", "its duration (it lasts until removed or death)");
        if (a.MaxStacks?.Value == null && a.StacksPerApplication?.Value is > 1)
            ReportUnknown(ctx, $"aura '{name}'", "its max stacks (it keeps 1 stack)");
        var stacks = a.StacksPerApplication?.Value is { } s ? Math.Max(1, (int)Math.Round(s)) : 1;
        var (aura, isNew) = PutAura(on, name, duration, a.MaxStacks?.Value is { } max ? (int)max : null, stacks, a.StatMods,
            $"class '{ctx.ClassName}'/skill '{ctx.SkillName}'", share: !ReferenceEquals(on, SelfAuras) && Shared.Captured != null ? AuraShare.OwnOnly : AuraShare.None);
        foreach (var mod in a.StatMods.Where(m => !SimulatedStats.Contains(m.Stat)))
            Trace.Synthesize($"aura-stat:{mod.Stat}",
                $"Aura '{name}' ({aura.Source}) changes '{mod.Stat}', which the simulator does not apply yet.");
        foreach (var flag in a.Flags)
            Trace.Synthesize($"aura-flag:{flag}", $"Aura '{name}' ({aura.Source}) carries '{flag}', which the simulator does not apply yet.");
        if (a.OnTick.Count > 0)
        {
            if (Ms(a.TickInterval) is not { } tick || tick <= 0)
                ReportUnknown(ctx, $"aura '{name}'", "its tick interval (its periodic effects do not run)");
            else if (isNew)
                StartTicks(on, aura, tick, () => RunEffects(a.OnTick, ctx));
        }
    }

    private void ApplyOverTime(OverTime o, EffectContext ctx)
    {
        var name = o.AuraName ?? $"{ctx.SkillName} ({o.Kind})";
        var who = o.Kind == "hot" && o.Target == SpecTarget.Target ? SpecTarget.Self : o.Target;
        if (AurasFor(who, ctx) is not { } on)
            return;
        var duration = Ms(o.Duration);
        if (duration == null)
            ReportUnknown(ctx, $"{o.Kind} '{name}'", "its duration (it ticks until removed or death)");
        var (aura, isNew) = PutAura(on, name, duration, o.MaxStacks?.Value is { } max ? (int)max : null, 1, [],
            $"class '{ctx.ClassName}'/skill '{ctx.SkillName}'");
        if (Ms(o.TickInterval) is not { } tick || tick <= 0)
        {
            ReportUnknown(ctx, $"{o.Kind} '{name}'", "its tick interval (no ticks)");
            return;
        }
        if (o.PerTick?.Value is not { } perTick)
        {
            ReportUnknown(ctx, $"{o.Kind} '{name}'", "its damage per tick" + (o.PerTick?.Tier is { } tier ? $" (only \"{tier}\")" : "") + " (the aura is on but deals nothing)");
            return;
        }
        if (!isNew)
            return; // the running chain keeps ticking with the refreshed duration and new stacks
        var target = ctx.Target;
        StartTicks(on, aura, tick, () =>
        {
            // DoT ticks never crit (official stats guide, https://www.aq.com/lore/guides/stats: "DoTs cannot crit"). It does not
            // mention heals over time, so those still roll one.
            var amount = WeaponDamageUnit(target, canCrit: o.Kind == "hot") * perTick / 100.0 * aura.Stacks;
            if (aura.Stacks > 1)
                Trace.Synthesize($"aura-tickstacks:{name.ToLowerInvariant()}",
                    $"{o.Kind} '{name}' has {aura.Stacks} stacks: each tick is its per-tick amount times the stacks (no source states how stacks scale ticks).");
            if (o.Kind == "hot" && MeasuredSustain != null)
                return; // the captured heal ticks run instead (SimWorld.MeasuredSustain.cs)
            AuraTicks++;
            if (o.Kind == "hot")
            {
                var heal = Math.Max(0, (int)Math.Round(amount));
                AuraTickHealing += heal;
                var before = Health;
                Health = Math.Min(MaxHealth, Health + heal);
                RecordHeal(before, name);
            }
            else if (target != null && MeasuredDamage == null) // the captured ticks run instead (SimWorld.MeasuredExtras.cs)
                DealEffectDamage(target, (int)Math.Round(amount * AuraDamageMultiplier(target)));
        });
    }

    /// <summary>Runs <paramref name="tick"/> every <paramref name="intervalMs"/> while this aura instance stays on.</summary>
    private void StartTicks(AuraState on, AuraInstance aura, long intervalMs, Action tick)
    {
        var chain = ++_auraChain;
        aura.TickChain = chain;
        _ctx.Clock.Scheduler.ScheduleRecurring(Now + intervalMs, intervalMs, "aura:tick:" + aura.Name, () =>
        {
            lock (Sync)
            {
                if (aura.TickChain != chain || !aura.ActiveAt(Now) || !ReferenceEquals(on.Find(aura.Name, Now, Account), aura))
                    return false;
                if (ReferenceEquals(on, SelfAuras) && !Alive)
                    return false;
                tick();
                return aura.ActiveAt(Now);
            }
        }, CombatEventOrder.AuraTick);
    }

    /// <summary>
    /// One "100 % weapon damage" hit until B4 models the weapon range: the class DPS share divided by the firing skills'
    /// damage per second (their captured coefficients), i.e. what a coefficient-1 skill deals per use. Rolls CombatRng.
    /// </summary>
    private double WeaponDamageUnit(SimMonster? target, bool canCrit)
    {
        var split = DamageSourceSplit();
        var perSecond = 0.0;
        for (var i = 0; i < DamageSourceSlots; i++)
            if (split.Fractions[i] > 0 && SkillWeight(i) is { } w)
                perSecond += w;
        Trace.Synthesize("weapon-unit",
            "Until the weapon damage range is modelled (B4), one 100 % weapon damage hit of a DoT/HoT is the class DPS divided by the " +
            "firing skills' damage per second (captured skill coefficients); without any known coefficient it is one second of class DPS.");
        var roll = RollCombatDamageTick(target, out _, canCrit);
        return perSecond > 0 ? roll * split.Fractions.Take(DamageSourceSlots).Sum() / perSecond : roll;
    }

    /// <summary>Damage from an effect (a DoT tick): counted, may kill the monster, never lifesteal.</summary>
    private void DealEffectDamage(SimMonster target, int damage)
    {
        if (!target.Alive)
            return;
        if (BossMechanics.ProtectorFor(MapName, target, Map?.Monsters) != null)
            damage = 0;
        damage = Math.Max(0, damage);
        AuraTickDamage += damage;
        TotalDamageDealt += damage;
        _kpm.RecordHit(target, damage, Now);
        target.HP = Math.Max(0, target.HP - damage); // a tick gives no aggro by itself: no source says it does
        RecordHit(-1, target, damage, crit: false, "damage over time");
        if (target.HP > 0)
            return;
        EndAttackOn(target);
        OnMonsterDeath(target);
    }

    private void ChangeCooldowns(CooldownChange cd, EffectContext ctx)
    {
        var slots = cd.Skills.Count == 0
            ? Enumerable.Range(1, 4).ToList()
            : cd.Skills.Select(s => s.StartsWith("slot:", StringComparison.OrdinalIgnoreCase) && int.TryParse(s[5..], out var n) ? n
                    : Array.FindIndex(Skills, k => string.Equals(k.Name, s, StringComparison.OrdinalIgnoreCase)))
                .Where(n => n is >= 0 and <= 5).ToList();
        // No client counterpart (MECHANICS_RESEARCH.md §2): the client only zeroes cooldowns on a class change
        // (Game.as:4199-4229) and no captured packet resets or reduces a cooldown. Applied from the wiki text, reported.
        Trace.Synthesize($"cooldown-change:{ctx.ClassName.ToLowerInvariant()}:{ctx.SkillName.ToLowerInvariant()}:{cd.Mode}",
            $"Class '{ctx.ClassName}', skill '{ctx.SkillName}': the cooldown {cd.Mode} comes from the AQW Wiki text only; the game client " +
            "has no handler that resets or reduces a cooldown (only a class change zeroes them) and no packet shows it yet.");
        if (cd.Mode == "reset")
        {
            foreach (var s in slots)
                _skillUsedAtMs[s] = NeverUsedMs;
            return;
        }
        if (cd.Amount?.Value is not { } amount || cd.Amount.Unit == "%")
        {
            ReportUnknown(ctx, "cooldown reduction", "its amount in seconds");
            return;
        }
        foreach (var s in slots)
            _skillUsedAtMs[s] -= (long)Math.Round(amount * 1000);
    }

    /// <summary>A spec predicate: true / false, or null when the simulator cannot tell (reported; neither branch runs).</summary>
    private bool? Evaluate(SpecPredicate p, EffectContext ctx)
    {
        switch (p)
        {
            case AlwaysTrue:
                return true;
            case HasAura h:
            {
                var stacks = AurasFor(h.On, ctx)?.Stacks(h.AuraName, Now, Account) ?? 0;
                return stacks >= Math.Max(1, h.MinStacks ?? 1) && (h.MaxStacks is not { } max || stacks <= max);
            }
            case HpPercent hp when hp.Percent.Value is { } pct:
            {
                double? who = hp.Who switch
                {
                    SpecTarget.Self => MaxHealth > 0 ? 100.0 * Health / MaxHealth : null,
                    SpecTarget.Target => ctx.Target is { MaxHP: > 0 } t ? 100.0 * t.HP / t.MaxHP : null,
                    _ => null
                };
                return who is not { } v ? null : hp.Op switch
                {
                    "lt" => v < pct, "le" => v <= pct, "gt" => v > pct, "ge" => v >= pct, _ => null
                };
            }
            case ManaAmount m when m.Amount.Value is { } amount:
            {
                var mana = ManaModelled ? CurrentMana() : PlayerMaxMana;
                if (m.Amount.Unit == "%")
                    mana = 100.0 * mana / PlayerMaxMana;
                return m.Op switch { "lt" => mana < amount, "le" => mana <= amount, "gt" => mana > amount, "ge" => mana >= amount, _ => null };
            }
            case ProcChance c when c.Percent.Value is { } chance:
                return _ctx.ProcRng.NextDouble() * 100.0 < chance;
            case AllOf all:
            {
                var results = all.Items.Select(i => Evaluate(i, ctx)).ToList();
                return results.Any(r => r == false) ? false : results.Any(r => r == null) ? null : true;
            }
            case AnyOf any:
            {
                var results = any.Items.Select(i => Evaluate(i, ctx)).ToList();
                return results.Any(r => r == true) ? true : results.Any(r => r == null) ? null : false;
            }
            case NotPredicate not:
                return Evaluate(not.Item, ctx) is { } b ? !b : null;
            default:
                Trace.Synthesize($"predicate:{ctx.ClassName.ToLowerInvariant()}:{p.GetType().Name.ToLowerInvariant()}",
                    $"Class '{ctx.ClassName}', skill '{ctx.SkillName}': a condition ({p.GetType().Name}) the simulator cannot evaluate " +
                    "(or whose number no source states): neither of its branches runs.");
                return null;
        }
    }

    private void ReportUnknown(EffectContext ctx, string what, string part) =>
        Trace.Synthesize($"spec-unknown:{ctx.ClassName.ToLowerInvariant()}:{ctx.SkillName.ToLowerInvariant()}:{what.ToLowerInvariant()}:{part.Split(' ')[1]}",
            $"Class '{ctx.ClassName}', skill '{ctx.SkillName}': {what} has no source for {part}.");

    private void ReportNotSimulated(string className, string skillName, SpecEffect effect, string what)
    {
        var kind = effect.GetType().Name;
        Trace.Synthesize($"effect:{className.ToLowerInvariant()}:{skillName.ToLowerInvariant()}:{kind.ToLowerInvariant()}",
            $"Class '{className}', skill '{skillName}': {what} ({kind}" +
            (effect is Unmodelled u ? $": \"{u.Text}\"" : "") + ") is not simulated yet.");
    }
}
