using System.Globalization;
using Newtonsoft.Json.Linq;
using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>One effect a monster put on the player during the run, for the report.</summary>
public sealed record MonsterEffectUse(string Monster, string Effect, long Casts, string Does, string Unknown);

/// <summary>
/// The effects monsters put on players (<see cref="GameDataCatalog.EffectsOf"/>): one rule for every monster, all numbers from the collected data.
/// <list type="bullet">
/// <item><b>When:</b> each effect is its own chain of events beside the monster's attacks. It starts with the fight and the first cast comes one measured
/// interval later (a short fight gets fewer casts than the measured average, most of all from a monster that takes turns with several effects): in the data monsters that die sooner than that are almost never seen to cast (Escherion: 18,741 deaths after about 1 s, 27,869 attacks on the
/// collectors' characters, 26 casts). So the clock does not run on over a respawn. A cast outside its HP range waits until the HP is in it.</item>
/// <item><b>On whom:</b> like the monster's attacks (<see cref="ChooseTargets"/>); the data shows no cast that reached several players.</item>
/// <item><b>What:</b> an aura of the monster on the player: its stat changes add to the class's own numbers like a consumable's do (a captured class was measured without
/// them: no monster of the class sampler casts anything on players). It lives on after the monster's death, until its time or the player's own death.</item>
/// <item>An effect whose meaning no packet shows is there for the script (the aura, the server's packet and its text) and changes nothing. It is reported, never guessed.</item>
/// </list>
/// The hit that brought the effect is part of the monster's attacks, so a cast deals no damage of its own, and casts the player dodged are not in the measured interval.
/// </summary>
public sealed partial class SimWorld
{
    private readonly Dictionary<(string Monster, string Effect), (MonsterEffect Effect, long Casts)> _monsterEffects = new();
    private readonly List<(string Monster, string Effect)> _monsterEffectOrder = new();
    private long _cannotActUntilMs = NeverUsedMs;

    /// <summary>The effects monsters put on the player so far, in the order of the first one.</summary>
    public IReadOnlyList<MonsterEffectUse> MonsterEffects
    {
        get
        {
            lock (Sync)
                return _monsterEffectOrder.Select(k => new MonsterEffectUse(k.Monster, k.Effect, _monsterEffects[k].Casts, EffectText(_monsterEffects[k].Effect),
                    string.Join("; ", _monsterEffects[k].Effect.Unknown))).ToList();
        }
    }

    // ---------------------------------------------------------------- when

    /// <summary>The fight with the monster starts: so do the clocks of its effects. They stop with its attacks (<see cref="SimMonster.AttackChain"/>).</summary>
    private void StartMonsterEffects(SimMonster monster)
    {
        if (monster.Data is not { } data)
            return;
        foreach (var effect in _ctx.Catalog.EffectsOf(data))
            if (effect.Cast)
                ScheduleMonsterEffect(monster, monster.AttackChain, effect, Now + effect.IntervalMs);
            else
                Trace.Synthesize($"monster-effect-rare:{monster.Name.ToLowerInvariant()}:{effect.Name.ToLowerInvariant()}",
                    $"{monster.Name} was seen to put '{effect.Name}' on players {effect.TimesSeen} time(s), too rarely to know {(effect.DurationMs == 0 ? "how long it lasts" : "how often it casts it")}: never cast in this run.");
    }

    private void ScheduleMonsterEffect(SimMonster monster, long chain, MonsterEffect effect, long dueMs) =>
        Room?.Schedule(dueMs, "combat:effect:" + effect.Name, host => host.MonsterEffectEvent(monster, chain, effect), MonsterEffectKey(monster));

    private static long MonsterEffectKey(SimMonster monster) => CombatEventOrder.MonsterEffect + Math.Max(0, monster.MapID);

    /// <summary>One cast, then the next one an interval later. Runs on the room's host, who need not be among the targets.</summary>
    private void MonsterEffectEvent(SimMonster monster, long chain, MonsterEffect effect)
    {
        lock (Sync)
        {
            if (chain != monster.AttackChain || !monster.Alive || monster.Fighters.Count == 0)
                return;
            var hp = 100.0 * monster.HP / Math.Max(1, monster.MaxHP);
            if (hp > effect.MaxHpPercent || hp < effect.MinHpPercent)
            {
                ScheduleMonsterEffect(monster, chain, effect, Now + CombatRoundMs); // looks again
                return;
            }
            ScheduleMonsterEffect(monster, chain, effect, Now + effect.IntervalMs);
            var targets = ChooseTargets(monster);
            foreach (var other in targets.Where(t => t != this))
                other.Post("combat:effect:" + effect.Name, () => other.TakePostedEffect(monster, effect), MonsterEffectKey(monster));
            if (targets.Contains(this))
                TakeMonsterEffect(monster, effect);
        }
    }

    private void TakePostedEffect(SimMonster monster, MonsterEffect effect)
    {
        lock (Sync)
            if (Alive && monster.Alive && monster.Fighters.Contains(this))
                TakeMonsterEffect(monster, effect);
    }

    // ---------------------------------------------------------------- what

    private void TakeMonsterEffect(SimMonster monster, MonsterEffect effect)
    {
        if (_ctx.Scenario.Player.Invulnerable)
            return;
        ReportMonsterEffect(monster, effect);
        // Two monsters with the same effect give two auras, as two casters do in the client.
        var caster = AuraInstance.MonsterCaster(monster.MapID);
        var on = SelfAuras.Find(effect.Name, Now, caster) is { FromMonster: true };
        var (aura, isNew) = PutAura(SelfAuras, effect.Name, effect.DurationMs, effect.MaxStacks, on ? 1 : effect.FirstStacks, [], $"monster '{monster.Name}'", caster: caster);
        aura.StatMods = effect.StatsAt(aura.Stacks);
        if (effect.StopsActions)
            _cannotActUntilMs = Math.Max(_cannotActUntilMs, Now + effect.DurationMs);
        if (aura.StatMods.Any(m => AttributeStats.Contains(m.Stat)))
        {
            RefreshAttributeBuff();
            _ctx.Clock.Scheduler.Schedule(Now + effect.DurationMs, "aura:attributes", () =>
            {
                lock (Sync)
                    RefreshAttributeBuff();
            }, CombatEventOrder.AuraTick);
        }
        SendMonsterAura(monster, effect, aura, isNew);
    }

    /// <summary>The server's packet, with the keys of the captured ones (packet_schemas.json, <c>ct_monster_cast_aura</c>); only what is known is filled in.</summary>
    private void SendMonsterAura(SimMonster monster, MonsterEffect effect, AuraInstance aura, bool isNew)
    {
        var sent = new JObject
        {
            ["nam"] = effect.Name, ["dur"] = effect.DurationMs / 1000, ["t"] = "s", ["passive"] = false, ["isNew"] = isNew,
            ["casterType"] = "m", ["casterId"] = monster.MapID,
            ["ts"] = new DateTimeOffset(DateTime.SpecifyKind(_ctx.Clock.Now, DateTimeKind.Utc)).ToUnixTimeMilliseconds()
        };
        if (aura.Stacks > 1)
            sent["stk"] = aura.Stacks;
        if (effect.Category.Length > 0)
            sent["cat"] = effect.Category;
        if (effect.Text.Length > 0)
            sent["msgOn"] = effect.Text;
        SendServerJson(new JObject
        {
            ["cmd"] = "ct",
            ["a"] = new JArray(new JObject { ["cmd"] = "aura+", ["cInf"] = $"m:{monster.MapID}", ["tInf"] = "p:1", ["auras"] = new JArray(sent) }) // 1 = Bot.Player.ID
        }, messageForReport: null);
    }

    /// <summary>A stat's total from the monsters' effects alone, in percent points; 0 without any.</summary>
    private double MonsterEffectPercent(string stat) => SelfAuras.AnyFromMonster(Now) ? SelfAuras.StatPercent(stat, Now, monsters: true) : 0;

    /// <summary>
    /// What outside auras add to a captured haste. The measured one ends at the cap of 50 %, but the server takes the effect off the whole haste: what the gear
    /// gives above the cap goes first.
    /// </summary>
    private double HasteOnMeasured => MonsterEffectPercent(SpecStat.Haste) / 100.0 is < 0 and var lost
        ? OutsideHaste + Math.Min(-lost, Math.Max(0, (CombatProfile?.Stats.Haste ?? 0) - CoreStatRatings.HasteCap))
        : OutsideHaste;

    /// <summary>The client refuses skills and the auto attack ("Cannot act while ..."). Moving stays possible: no source tells.</summary>
    private bool CannotAct => Now < _cannotActUntilMs;

    /// <summary>A mana cost raised above the whole pool stops the skill also for a class whose mana is not modelled.</summary>
    private bool ManaBlockedByMonster(int cost) => cost > PlayerMaxMana && MonsterEffectPercent(SpecStat.ManaCost) > 0;

    /// <summary>
    /// How much more the player's own hits miss. A player misses 10 % minus his <c>$thi</c>, never less than 0 (MECHANICS_RESEARCH.md §1.10), so a class with hit to spare
    /// loses that first.
    /// </summary>
    private double MonsterMissGain
    {
        get
        {
            var change = MonsterEffectPercent(SpecStat.Hit) / 100.0;
            if (change == 0)
                return 0;
            var hit = (CombatProfile?.Derived?.Hit ?? 0) + OutsidePercent(SpecStat.Hit) / 100.0 - change;
            return Math.Clamp(CoreStatRatings.BaseMiss - hit - change, 0, 1) - Math.Clamp(CoreStatRatings.BaseMiss - hit, 0, 1);
        }
    }

    /// <summary>The hits of an uncaptured class never miss by themselves; those a monster's effect makes miss do. No roll without such an effect.</summary>
    private bool MissesByMonsterEffect() => MonsterMissGain is > 0 and var more && _ctx.CombatRng.NextDouble() < more;

    /// <summary>
    /// The average crit of a captured source. An effect that changes the crit multiplier changes it by that many normal hits: below 0 the crit heals.
    /// </summary>
    private double CritDamage(MeasuredClassDamage.Slot source, in ItemBuff buff)
    {
        if (buff.CritShift == 0)
            return source.CritMean;
        var hit = source.HitMean > 0 ? source.HitMean : source.CritMean / Math.Max(1.0, CombatProfile.Stats.CriticalMultiplier);
        return source.CritMean + buff.CritShift * hit / buff.CritMean;
    }

    /// <summary>A landed hit deals at least 1, unless its crit heals.</summary>
    private static int LeastDamage(in ItemBuff buff, int damage) => damage < 0 && buff.CritShift < 0 ? damage : Math.Max(1, damage);

    /// <summary>Damage below 0 heals the monster, at most to its maximum. False for any other damage.</summary>
    private bool HealsMonster(int slot, SimMonster monster, int damage)
    {
        if (damage >= 0)
            return false;
        var healed = Math.Min(monster.MaxHP - monster.HP, -damage);
        monster.HP += healed;
        _kpm.RecordHit(monster, 0, Now);
        Record.Add(new RunEvent(RunEventKind.Heal)
            { Target = monster.Name, TargetId = monster.MapID, Skill = slot, SkillName = SkillNameOf(slot), Amount = healed, HpLeft = monster.HP, Reason = "the player's crit" });
        return true;
    }

    // ---------------------------------------------------------------- report

    private static string EffectText(MonsterEffect effect)
    {
        var parts = new List<string>();
        if (effect.StopsActions)
            parts.Add($"no action ({effect.Category})");
        string Stats(int stacks) => string.Join(", ", effect.StatsAt(stacks).Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Stat} {m.Amount.Value:+0.##;-0.##} %")));
        if (Stats(effect.FirstStacks) is { Length: > 0 } first)
            parts.Add(first);
        if (effect.MaxStacks > effect.FirstStacks && Stats(effect.MaxStacks) is { Length: > 0 } most)
            parts.Add($"with {effect.MaxStacks} stacks {most}");
        return string.Join("; ", parts);
    }

    private void ReportMonsterEffect(SimMonster monster, MonsterEffect effect)
    {
        var key = (monster.Name, effect.Name);
        if (_monsterEffects.TryGetValue(key, out var use))
        {
            _monsterEffects[key] = (effect, use.Casts + 1);
            return;
        }
        _monsterEffects[key] = (effect, 1);
        _monsterEffectOrder.Add(key);
        Trace.World(string.Create(CultureInfo.InvariantCulture, $"{monster.Name} puts '{effect.Name}' on the player for {effect.DurationMs / 1000} s, about every {effect.IntervalMs / 1000.0:0.#} s."));
        Trace.Synthesize("monster-effect-timing", "Monsters put their captured effects on the player at the measured average interval, the first time one interval after the fight started, and stat changes " +
            "of several effects add up. The averages are captured; that the clock starts with each fight comes from monsters that die before their first cast.");
        if (effect.Unknown.Count == 0)
            return;
        Trace.Synthesize($"monster-effect:{effect.Name.ToLowerInvariant()}",
            $"{(effect.Known ? "Effect partly unknown" : "Effect unknown")}: '{effect.Name}' of {monster.Name}: {string.Join("; ", effect.Unknown)}. " +
            (effect.Known ? $"Simulated: {EffectText(effect)}." : "The aura is on the player, but changes nothing.") + (effect.Text.Length > 0 ? $" Its text: \"{effect.Text.TrimStart('@')}\"" : ""));
        if (!effect.Known && BasisOf(monster) is { Attacks.State: Knowledge.Known } basis)
            monster.Basis = basis with { Attacks = new(Knowledge.Weak, $"{monster.Name}: what its effect '{effect.Name}' does is not known") };
    }
}
