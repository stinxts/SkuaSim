using System.Globalization;
using Newtonsoft.Json.Linq;
using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>One aura a monster put on itself during the run, for the report. <paramref name="Amount"/>: damage it absorbed or returned on this character.</summary>
public sealed record MonsterRuleUse(string Monster, string Aura, long Casts, string Does, long Amount, string Unknown);

/// <summary>
/// What monsters do for themselves and for each other (<see cref="MonsterRule"/>): shields, invulnerability, damage returned to who hits them, and
/// protection while another monster lives. One rule for all of them; the numbers come from the fight recordings (<see cref="MonsterRulesReader"/>).
/// <list type="bullet">
/// <item><b>When:</b> each aura is its own chain of events of the room. It starts with the fight and ends with it. An aura that was only seen while (or
/// after) another monster protected its owner keeps to that part of the fight.</item>
/// <item><b>Shield:</b> its owner loses no HP until it is used up; the hit that breaks it does the rest of its damage (42 of 42 in the recordings). DoT ticks use it up too (44 of 44).
/// It belongs to the monster, so all accounts of a room hit the same one.</item>
/// <item><b>Returned damage:</b> at most the aura's value for each landed hit, weapon procs and DoT ticks each count as one; whatever the attacker's defence. It hits the attacker alone.</item>
/// <item>An aura nobody can explain is there for the script and changes nothing; it is reported.</item>
/// </list>
/// A monster without a rule takes the first exit of <see cref="ThroughRules"/>: nothing is rolled, scheduled or recorded for it.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The server's packet for the end of an aura is only sent for one that can end within a fight.</summary>
    private const int LongestEndMs = 600_000;

    private readonly Dictionary<(string Monster, string Aura), MonsterRuleUse> _ruleUses = [];
    private readonly List<(string Monster, string Aura)> _ruleUseOrder = [];

    /// <summary>The damage of each weapon proc of the last use (<see cref="RollProcs"/>).</summary>
    private readonly List<double> _procHits = [];

    /// <summary>The auras monsters put on themselves so far, in the order of the first one.</summary>
    public IReadOnlyList<MonsterRuleUse> MonsterRuleUses
    {
        get
        {
            lock (Sync)
                return _ruleUseOrder.Select(k => _ruleUses[k]).ToList();
        }
    }

    private MonsterRuleSet RulesOf(SimMonster monster) => monster.Rules ??= _ctx.Catalog.MonsterRules.Of(MapName, monster.Name);

    private bool IsProtected(SimMonster monster) => RulesOf(monster).ProtectorOf(monster, Map?.Monsters) != null;

    // ---------------------------------------------------------------- when

    /// <summary>The first character fights the monster.</summary>
    private void StartMonsterAuras(SimMonster monster)
    {
        if (RulesOf(monster).Auras is not { Count: > 0 } rules)
            return;
        var guarded = IsProtected(monster);
        foreach (var rule in rules)
            if (rule.FirstMs is not { } first)
            {
                Trace.Synthesize($"monster-aura-time:{monster.Name.ToLowerInvariant()}:{rule.Aura!.ToLowerInvariant()}",
                    $"{monster.Name} was seen to put '{rule.Aura}' on itself {rule.Evidence?.Casts} time(s), too rarely or too unevenly to know when: never cast in this run.");
                NoteWeakRule(monster, $"when it puts '{rule.Aura}' on itself is not known");
            }
            else if (rule.Phase == null || rule.Phase == "protected" == guarded)
                ScheduleMonsterAura(monster, rule, Now + first);
    }

    private void ScheduleMonsterAura(SimMonster monster, MonsterRule rule, long dueMs)
    {
        var turn = monster.NextRuleTurn(rule);
        Room?.Schedule(dueMs, "combat:self:" + rule.Aura, host => host.MonsterAuraEvent(monster, rule, turn), MonsterAuraKey(monster));
    }

    private static long MonsterAuraKey(SimMonster monster) => CombatEventOrder.MonsterAura + Math.Max(0, monster.MapID);

    /// <summary>One cast, then the next one. Runs on the room's host.</summary>
    private void MonsterAuraEvent(SimMonster monster, MonsterRule rule, long turn)
    {
        lock (Sync)
        {
            if (!monster.IsRuleTurn(rule, turn) || !monster.Alive || monster.Fighters.Count == 0 || rule.Phase != null && rule.Phase == "protected" != IsProtected(monster))
                return;
            if (rule.IntervalMs is { } interval)
                ScheduleMonsterAura(monster, rule, Now + interval);
            foreach (var other in RulesOf(monster).Auras.Where(r => r.EndedBy != null && Eq(r.EndedBy, rule.Aura!)))
            {
                EndMonsterAura(monster, other);
                if (other.AgainMs is { } again)
                    ScheduleMonsterAura(monster, other, Now + again);
            }
            PutMonsterAura(monster, rule);
        }
    }

    /// <summary>A monster died. What it protected goes on without: the auras of the protected part end, those of the other part begin.</summary>
    private void EndProtectionBy(SimMonster dead)
    {
        foreach (var monster in Map?.Monsters ?? [])
        {
            if (monster == dead || !monster.Alive || RulesOf(monster) is not { Protection: { } protection, Auras.Count: > 0 } rules ||
                !protection.Protectors.Any(p => Eq(p, dead.Name)) || !Eq(monster.Cell, dead.Cell) || IsProtected(monster))
                continue;
            foreach (var rule in rules.Auras.Where(r => r.Phase != null))
                if (rule.Phase == "protected")
                    EndMonsterAura(monster, rule);
                else if (rule.FirstMs is { } first && monster.Fighters.Count > 0)
                    ScheduleMonsterAura(monster, rule, Now + first);
        }
    }

    // ---------------------------------------------------------------- the aura

    private AuraInstance? AuraOf(SimMonster monster, MonsterRule rule) => monster.Auras.Find(rule.Aura, Now, AuraInstance.MonsterCaster(monster.MapID)) is { FromMonster: true } on ? on : null;

    private void PutMonsterAura(SimMonster monster, MonsterRule rule)
    {
        var (aura, isNew) = PutAura(monster.Auras, rule.Aura!, rule.DurationMs > 0 ? rule.DurationMs : null, rule.MaxStacks, 1, [], $"monster '{monster.Name}'", caster: AuraInstance.MonsterCaster(monster.MapID));
        if (rule.Kind == MonsterRuleKind.Shield)
            aura.ShieldLeft = rule.Value;
        var sent = new JObject
        {
            ["nam"] = rule.Aura, ["dur"] = rule.DurationMs / 1000, ["t"] = "s", ["passive"] = false, ["isNew"] = isNew, ["casterType"] = "m", ["casterId"] = monster.MapID,
            ["ts"] = new DateTimeOffset(DateTime.SpecifyKind(_ctx.Clock.Now, DateTimeKind.Utc)).ToUnixTimeMilliseconds()
        };
        if (aura.Stacks > 1)
            sent["stk"] = aura.Stacks;
        if (rule.Value != 0)
            sent["val"] = rule.Value;
        if (rule.Category != null)
            sent["cat"] = rule.Category;
        if (rule.Text != null)
            sent["msgOn"] = rule.Text;
        Tell(monster, new JObject { ["cmd"] = "aura++", ["cInf"] = $"m:{monster.MapID}", ["tInf"] = $"m:{monster.MapID}", ["auras"] = new JArray(sent) }, who => who.NoteRuleCast(monster, rule));
        if (rule.DurationMs is <= 0 or > LongestEndMs)
            return;
        var (fight, end) = (monster.FightNumber, aura.ExpiresMs);
        Room?.Schedule(Now + rule.DurationMs, "combat:self-end:" + rule.Aura, host =>
        {
            lock (host.Sync)
                if (monster.FightNumber == fight && aura.ExpiresMs == end && aura.Stacks > 0)
                    host.Tell(monster, AuraGone(monster, rule));
        }, MonsterAuraKey(monster));
    }

    private static JObject AuraGone(SimMonster monster, MonsterRule rule) =>
        new() { ["cmd"] = "aura--", ["tInf"] = $"m:{monster.MapID}", ["aura"] = new JObject { ["nam"] = rule.Aura } };

    /// <summary>Takes the aura off before its time. Every account's record hears of it: the one that wrote its beginning may be another.</summary>
    private void EndMonsterAura(SimMonster monster, MonsterRule rule)
    {
        if (AuraOf(monster, rule) is not { } aura)
            return;
        monster.Auras.Remove(aura.Name, Now, aura.Caster);
        aura.Stacks = 0;
        Record.AurasRemoved(monster.Auras);
        Tell(monster, AuraGone(monster, rule), who => who.Record.AurasRemoved(monster.Auras));
    }

    /// <summary>The monster's own auras went with all others (its death, a reset): the account that wrote their beginning may be another.</summary>
    private void TellAurasRemoved(SimMonster monster)
    {
        if (Room is not { Shared: true } room || RulesOf(monster).Auras.Count == 0)
            return;
        foreach (var other in room.Others(this).ToList())
            other.Post("combat:self-off", () =>
            {
                lock (other.Sync)
                    other.Record.AurasRemoved(monster.Auras);
            }, MonsterAuraKey(monster));
    }

    /// <summary>
    /// The room hears of an aura of the monster. Always as an event of its own, also for this character: a script's handler may sleep, and a hit is
    /// not over yet when it breaks a shield.
    /// </summary>
    private void Tell(SimMonster monster, JObject action, Action<SimWorld>? first = null)
    {
        foreach (var who in Room?.Listed.ToList() ?? [this])
            who.Post("combat:self-packet", () =>
            {
                lock (who.Sync)
                {
                    first?.Invoke(who);
                    who.SendServerJson(new JObject { ["cmd"] = "ct", ["a"] = new JArray(action.DeepClone()) }, messageForReport: null);
                }
            }, MonsterAuraKey(monster));
    }

    // ---------------------------------------------------------------- hits on it

    /// <summary>
    /// What is left of a use's damage on a monster after its rules. <paramref name="procs"/>: the weapon procs that are part of <paramref name="damage"/>; the
    /// server counts each as a hit. <paramref name="tick"/>: a DoT tick. <paramref name="why"/>: an aura that took some of it, for the record.
    /// </summary>
    private int ThroughRules(SimMonster monster, int damage, IReadOnlyList<double>? procs, bool tick, out string? why)
    {
        why = null;
        var rules = RulesOf(monster);
        if (!rules.Any)
            return damage;

        foreach (var rule in rules.Auras)
            if (rule.Kind == MonsterRuleKind.Returns && damage > 0 && AuraOf(monster, rule) != null)
                ReturnDamage(monster, rule, damage, procs, tick);

        var perHit = rules.Fixed?.DamagePerHit;
        var weak = rules.Fixed;
        if (rules.ProtectorOf(monster, Map?.Monsters) is { } protector)
        {
            (perHit, weak) = (rules.Protection!.DamagePerHit ?? 0, rules.Protection);
            if (_lastInvulnerableNote != monster && !tick)
            {
                _lastInvulnerableNote = monster;
                Trace.World(perHit == 0 ? $"{monster.Name} is invulnerable while {protector.Name} (MapID {protector.MapID}) is alive: no damage dealt."
                    : $"{monster.Name} takes {perHit} damage per hit while {protector.Name} (MapID {protector.MapID}) is alive.");
            }
        }
        else
        {
            if (_lastInvulnerableNote == monster && !tick)
                _lastInvulnerableNote = null;
            if (rules.UnclearProtectorOf(monster, Map?.Monsters) is { } other)
            {
                Trace.Synthesize($"monster-protector:{monster.Name.ToLowerInvariant()}:{other.Name.ToLowerInvariant()}",
                    $"{monster.Name} was hit while {other.Name} lived and {string.Join(" and ", rules.Protection!.Protectors)} did not. No recording shows whether {other.Name} protects it alone: simulated as not.");
                NoteWeakRule(monster, $"whether {other.Name} protects it is not known");
            }
        }
        if (perHit is { } most)
        {
            damage = most == 0 ? 0 : Math.Min(damage, most * (1 + (procs?.Count ?? 0)));
            if (weak!.Weak)
                NoteWeakRule(monster, $"that {(weak.Kind == MonsterRuleKind.FixedDamage ? "" : "protected ")}it takes {most} damage per hit was seen in {weak.Evidence!.Fights} fight(s)");
        }
        if (damage <= 0)
            return damage;

        foreach (var rule in rules.Auras)
        {
            if (rule.Kind is not (MonsterRuleKind.Shield or MonsterRuleKind.Invulnerable) || AuraOf(monster, rule) is not { } aura)
                continue;
            var taken = rule.Kind == MonsterRuleKind.Invulnerable ? damage : (int)Math.Min(damage, aura.ShieldLeft);
            damage -= taken;
            aura.ShieldLeft -= taken;
            AddRuleAmount(monster, rule, taken);
            why = rule.Kind == MonsterRuleKind.Invulnerable ? $"'{rule.Aura}' lets nothing through"
                : string.Create(CultureInfo.InvariantCulture, $"'{rule.Aura}' absorbs {taken:N0}, {(damage > 0 ? "breaks" : $"{aura.ShieldLeft:N0} left")}");
            if (rule.Kind == MonsterRuleKind.Shield && damage > 0)
                EndMonsterAura(monster, rule); // used up; one that is used up exactly breaks with the next hit
            if (damage <= 0)
                return 0;
        }
        return damage;
    }

    private void ReturnDamage(SimMonster monster, MonsterRule rule, int damage, IReadOnlyList<double>? procs, bool tick)
    {
        var total = 0;
        foreach (var proc in procs ?? [])
        {
            total += Math.Min(rule.Value, (int)Math.Round(proc));
            damage -= (int)Math.Round(proc);
        }
        total += Math.Clamp(damage, 0, rule.Value);
        if (tick)
            Trace.Synthesize($"monster-return-tick:{rule.Aura!.ToLowerInvariant()}", $"'{rule.Aura}' of {monster.Name} returns a DoT tick's own damage, at most {rule.Value}. " +
                "In the recordings that was the tick's damage before the monster's own defence (up to 3 times what it did); how strong that defence is, is not known.");
        // The server sends it on its own, before the hit. An event of its own here: it can kill the player, and the use is not over yet.
        Post("combat:returned", () => TakeReturnedDamage(monster, rule, total), CombatEventOrder.ReturnedDamage);
    }

    private void TakeReturnedDamage(SimMonster monster, MonsterRule rule, int damage)
    {
        lock (Sync)
        {
            if (!Alive || damage <= 0 || _ctx.Scenario.Player.Invulnerable)
                return;
            PlayerDamageTaken += damage;
            RestsOn.Add(ConfidencePart.DamageTaken, rule.Weak ? new(Knowledge.Weak, WeakAura(monster, rule)) : Basis.Measured, damage);
            AddRuleAmount(monster, rule, damage);
            Health -= damage;
            Record.Add(new RunEvent(RunEventKind.Hit) { Source = monster.Name, SourceId = monster.MapID, Target = RunEvent.Player, Amount = damage, HpLeft = Math.Max(0, Health), Reason = $"returned by '{rule.Aura}'" });
            if (Health <= 0)
                OnPlayerDeath(monster);
        }
    }

    // ---------------------------------------------------------------- report

    private static string WeakAura(SimMonster monster, MonsterRule rule) => $"{monster.Name}: its '{rule.Aura}' was seen in {rule.Evidence!.Fights} fight(s)";

    /// <summary>The fight with the monster rests on something hardly known.</summary>
    private void NoteWeakRule(SimMonster monster, string what)
    {
        if (BasisOf(monster) is { Place.State: Knowledge.Known } basis)
            monster.Basis = basis with { Place = new(Knowledge.Weak, $"{monster.Name}: {what}") };
    }

    private void AddRuleAmount(SimMonster monster, MonsterRule rule, long amount)
    {
        var key = UseOf(monster, rule);
        _ruleUses[key] = _ruleUses[key] with { Amount = _ruleUses[key].Amount + amount };
    }

    private (string, string) UseOf(SimMonster monster, MonsterRule rule)
    {
        var key = (monster.Name, rule.Aura!);
        if (_ruleUses.ContainsKey(key))
            return key;
        _ruleUses[key] = new(monster.Name, rule.Aura!, 0, rule.Kind switch
        {
            MonsterRuleKind.Shield => string.Create(CultureInfo.InvariantCulture, $"absorbs {rule.Value:N0} damage, then breaks"),
            MonsterRuleKind.Invulnerable => "no damage while it is on",
            MonsterRuleKind.Returns => string.Create(CultureInfo.InvariantCulture, $"each hit returns up to {rule.Value:N0} damage"),
            _ => ""
        }, 0, rule.Kind == MonsterRuleKind.Unknown ? "what it does" : "");
        _ruleUseOrder.Add(key);
        return key;
    }

    private void NoteRuleCast(SimMonster monster, MonsterRule rule)
    {
        var key = UseOf(monster, rule);
        var use = _ruleUses[key] = _ruleUses[key] with { Casts = _ruleUses[key].Casts + 1 };
        if (use.Casts > 1)
            return;
        Trace.World(string.Create(CultureInfo.InvariantCulture, $"{monster.Name} puts '{rule.Aura}' on itself for {rule.DurationMs / 1000.0:0.#} s{(rule.IntervalMs is { } every ? $", about every {every / 1000.0:0.#} s" : "")}: {(use.Does.Length > 0 ? use.Does : "what it does is not known")}."));
        Trace.Synthesize("monster-aura-timing", "Monsters put their recorded auras on themselves at the median times of the fight recordings, counted from the first hit (or from the death of the last protector). " +
            "The times are recorded; that they do not depend on the monster's HP is assumed.");
        if (rule.Kind == MonsterRuleKind.Unknown)
        {
            Trace.Synthesize($"monster-aura:{monster.Name.ToLowerInvariant()}:{rule.Aura!.ToLowerInvariant()}", $"Aura unknown: '{rule.Aura}' of {monster.Name}. No recording shows what it does: it is on the monster, but changes nothing." +
                (rule.Text != null ? $" Its text: \"{rule.Text}\"" : ""));
            NoteWeakRule(monster, $"what its aura '{rule.Aura}' does is not known");
        }
        else if (rule.Weak)
            NoteWeakRule(monster, $"its '{rule.Aura}' was seen in {rule.Evidence!.Fights} fight(s)");
    }
}
