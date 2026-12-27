using System.Globalization;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>One effect between two players of the run, for the report: a buff or heal the player got, or his debuff that counts for the others.</summary>
public sealed record PlayerEffectUse(string From, string Effect, string On, long Times, string Does, string Unknown);

/// <summary>
/// The effects players have on each other when several accounts share a room (docs/ARMY_DESIGN.md): one rule for every class, all numbers from the data. A run with one account never gets here.
/// <list type="bullet">
/// <item><b>Buffs</b> (<see cref="GameDataCatalog.SharedAurasOf"/>, for a class without captured auras its wiki spec): the living players in the caster's cell get the aura, up to the skill's
/// target count, in the order of their account numbers. It goes to each by an event in his own queue. For the one who gets it it comes from outside his class, so it adds to his numbers by the way
/// of the consumables (<see cref="OutsidePercent"/>). An aura his own class gives him changes nothing more: his captured averages hold it, and a second one of the same name only starts the time again (proven:
/// 144 of 144 Clarity and 105 of 105 Shielded from another player started from the value without it).</item>
/// <item><b>Debuffs</b> on a monster count for everybody who fights it. The caster has them in his own averages, so his copy for the others (<see cref="AuraShare.ForOthers"/>) never counts for him.</item>
/// <item><b>Heals</b>: a friendly skill with a captured heal gives every player it reaches the same as the caster. How much a heal over time gives an ally is not known: reported.</item>
/// </list>
/// Rolls use <see cref="SimContext.AllyRng"/>, so nobody's own luck changes.
/// </summary>
public sealed partial class SimWorld
{
    private readonly Dictionary<(string From, string Effect, string On), (long Times, string Does, string Unknown)> _playerEffects = new();
    private readonly List<(string From, string Effect, string On)> _playerEffectOrder = new();
    private (string? Class, CapturedClassProfile? Captured, IReadOnlyList<SharedAura> Auras) _shared;

    /// <summary>The effects between the player and the other accounts, in the order of the first one.</summary>
    public IReadOnlyList<PlayerEffectUse> PlayerEffects
    {
        get
        {
            lock (Sync)
                return _playerEffectOrder.Select(k => new PlayerEffectUse(k.From, k.Effect, k.On, _playerEffects[k].Times, _playerEffects[k].Does, _playerEffects[k].Unknown)).ToList();
        }
    }

    private bool HasCompany => Room is { Shared: true } room && room.Others(this).Any(p => p.Listed && !p.Ended);

    private string AccountText => string.Create(CultureInfo.InvariantCulture, $"account {Account} ({CurrentClass?.Name ?? _ctx.Scenario.Player.Class})");

    /// <summary>The class's profile and its auras for others from the packets; no profile when nobody captured which auras its skills bring.</summary>
    private (CapturedClassProfile? Captured, IReadOnlyList<SharedAura> Auras) Shared
    {
        get
        {
            var name = CurrentClass?.Name ?? _ctx.Scenario.Player.Class ?? "";
            if (_shared.Class != name)
            {
                var source = ClassClones.CapturedSkillSource(_ctx.ClassCatalog, _ctx.Catalog, name, _ctx.Catalog.FindClassProfile(name)).Source;
                if (source?.Pairing?.SkillAuras is not { Count: > 0 })
                    source = null;
                _shared = (name, source, source == null ? [] : _ctx.Catalog.SharedAurasOf(source, CurrentClassSpec));
            }
            return (_shared.Captured, _shared.Auras);
        }
    }

    /// <summary>The class's captured averages already hold this aura of its own skills.</summary>
    private bool AveragesHold(string aura) =>
        MeasuredWithOwnAuras is { } captured && GameDataCatalog.OwnAuras(captured, "self").Contains(aura);

    private CapturedClassProfile? MeasuredWithOwnAuras => _ctx.Scenario.Player.DamagePerSecond == null && CombatProfile?.MeasuredDamage != null ? Shared.Captured : null;

    /// <summary>The debuffs on monsters his captured averages hold. Only the account itself sets it, with its stats, and never changes the set: the room's host may read it for a monster's attack.</summary>
    private IReadOnlySet<string> _heldOnMonsters = new HashSet<string>();

    private void NoteHeldDebuffs()
    {
        if (_ctx.Rooms.Several)
            _heldOnMonsters = MeasuredWithOwnAuras is { } captured ? GameDataCatalog.OwnAuras(captured, "monster") : new HashSet<string>();
    }

    // ---------------------------------------------------------------- buffs and heals

    /// <summary>A use of a skill: what it gives the others.</summary>
    private void ShareWithAllies(int slot)
    {
        if (!HasCompany || Shared.Captured is not { } captured)
            return;
        foreach (var aura in Shared.Auras.Where(a => a.OnAllies && a.Slot == slot))
        {
            if (!aura.Given)
            {
                NotePlayerEffect($"{aura.Name}:ally", $"'{aura.Name}' of {captured.Name.Trim()} for allies is not given: {string.Join("; ", aura.Unknown)}.");
                continue;
            }
            if (aura.Chance < 1 && _ctx.AllyRng.NextDouble() >= aura.Chance)
                continue;
            GiveAura(aura.Name, aura.DurationMs, aura.MaxStacks, aura.StatsAt, aura.MaxPlayers, aura.Source, aura.Unknown);
        }
        HealAllies(slot, captured);
    }

    /// <summary>The living players in the cell besides the caster, by account number, up to the limit (which counts the caster).</summary>
    private List<SimWorld> Allies(int? limit, string what)
    {
        var here = Room!.Listed.Where(p => p != this && !p.Ended && p.Alive && Eq(p.Cell, Cell)).ToList();
        if (limit == null && here.Count > 0)
            _ctx.Rooms.Assume("ally-count:" + what.ToLowerInvariant(), $"How many players '{what}' reaches is unknown: everybody in the cell gets it.");
        if (limit is { } most && here.Count > most - 1)
        {
            _ctx.Rooms.Assume("ally-limit", "A skill for allies that reaches fewer players than are in the cell takes those with the lowest account numbers, besides its caster: whom the server picks is unknown.");
            here.RemoveRange(Math.Max(0, most - 1), here.Count - Math.Max(0, most - 1));
        }
        if (here.Count > 0)
            _ctx.Rooms.Assume("ally-reach", "A skill for allies reaches every living player in the caster's cell, however far away he stands.");
        return here;
    }

    private void GiveAura(string name, int durationMs, int maxStacks, Func<int, IReadOnlyList<StatMod>> stats, int? limit, string source, IReadOnlyList<string> unknown)
    {
        var (room, cell, caster, from) = (Room!, Cell, Account, AccountText);
        foreach (var other in Allies(limit, name))
            other.Post("combat:ally:" + name, () =>
            {
                lock (other.Sync)
                    if (other.Alive && other.Room == room && Eq(other.Cell, cell))
                        other.TakeAllyAura(caster, from, name, durationMs, maxStacks, stats, source, unknown);
            }, CombatEventOrder.PlayerEffect + caster);
    }

    /// <summary>Another player's aura comes on this one.</summary>
    private void TakeAllyAura(int caster, string from, string name, int durationMs, int maxStacks, Func<int, IReadOnlyList<StatMod>> stats, string source, IReadOnlyList<string> unknown)
    {
        var held = AveragesHold(name);
        AuraInstance aura;
        var isNew = false;
        if (SelfAuras.Find(name, Now, Account) is { Permanent: false, Consumable: null } own)
        {
            // His own one: the same aura again only starts its time again.
            own.ExpiresMs = own.ExpiresMs is { } end ? Math.Max(end, Now + durationMs) : null;
            own.AppliedMs = Now;
            aura = own;
            held = true;
        }
        else
        {
            (aura, isNew) = PutAura(SelfAuras, name, durationMs, maxStacks, 1, [], from, caster: caster, share: AuraShare.FromAlly);
            aura.StatMods = held ? [] : ForPlayer(name, stats(aura.Stacks));
            aura.FromText = source != "packets";
            if (aura.StatMods.Any(m => AttributeStats.Contains(m.Stat)))
            {
                RefreshAttributeBuff();
                _ctx.Clock.Scheduler.Schedule(Now + durationMs, "aura:attributes", () =>
                {
                    lock (Sync)
                        RefreshAttributeBuff();
                }, CombatEventOrder.AuraTick);
            }
        }
        BookPlayerEffect(from, name, "the player", held ? "nothing more: the player's own class gives it too" : EffectText(ForPlayer(name, stats(maxStacks)), maxStacks, source), string.Join("; ", unknown));
        if (unknown.Count > 0)
            NotePlayerEffect($"{name}:ally", $"'{name}' from {from}: {string.Join("; ", unknown)}. Not simulated.");
        _ctx.Rooms.Assume("ally-buffs", "An aura from another player adds to the character's own numbers like a consumable does.");
        if (stats(maxStacks).Any(m => m.Stat == SpecStat.DamageOut))
            _ctx.Rooms.Assume(CombatProfile?.OwnDamageOut == null ? "ally-damage:unknown" : "ally-damage", CombatProfile?.OwnDamageOut == null
                ? "The game adds damage bonuses to those of the class. Where the class's own one was not captured, an ally's is a little too strong here if the class has one."
                : "A damage bonus from an ally adds to the captured one of the class at rest (its passives). Timed damage buffs of the class itself are not in that, so while one runs an ally's is a little too strong here.");
        SendAllyAura(caster, name, durationMs, aura, isNew);
    }

    /// <summary>A text's "Damage Resistance" as the damage taken the character's hits are reckoned with (measured: "50 %" of Shielded is -0.5 of $cai).</summary>
    private IReadOnlyList<StatMod> ForPlayer(string name, IReadOnlyList<StatMod> mods)
    {
        if (!mods.Any(m => m.Stat is SpecStat.AllResist or SpecStat.PhysicalResist or SpecStat.MagicalResist))
            return mods;
        if (mods.Any(m => m.Stat is SpecStat.PhysicalResist or SpecStat.MagicalResist))
            NotePlayerEffect($"{name}:resist", $"'{name}' changes physical or magical resistance: which attacks of a monster are physical is not known, so that part is not simulated.");
        return mods.Where(m => m.Stat is not (SpecStat.PhysicalResist or SpecStat.MagicalResist))
            .Select(m => m.Stat == SpecStat.AllResist ? m with { Stat = SpecStat.DamageIn, Amount = m.Amount with { Value = -m.Amount.Value } } : m).ToList();
    }

    /// <summary>The server's packet, with the keys of a captured one, for the client that shows the aura.</summary>
    private void SendAllyAura(int caster, string name, int durationMs, AuraInstance aura, bool isNew)
    {
        var sent = new JObject
        {
            ["nam"] = name, ["dur"] = durationMs / 1000, ["t"] = "s", ["passive"] = false, ["isNew"] = isNew, ["casterType"] = "p", ["casterId"] = caster,
            ["ts"] = new DateTimeOffset(DateTime.SpecifyKind(_ctx.Clock.Now, DateTimeKind.Utc)).ToUnixTimeMilliseconds()
        };
        if (aura.Stacks > 1)
            sent["stk"] = aura.Stacks;
        SendServerJson(new JObject
        {
            ["cmd"] = "ct",
            ["a"] = new JArray(new JObject { ["cmd"] = "aura+", ["cInf"] = $"p:{caster}", ["tInf"] = "p:1", ["auras"] = new JArray(sent) }) // 1 = Bot.Player.ID
        }, messageForReport: null);
    }

    /// <summary>The captured direct heal of a friendly skill, for the others it reaches.</summary>
    private void HealAllies(int slot, CapturedClassProfile captured)
    {
        if (MeasuredSustain is not { } sustain || slot >= sustain.BySlot.Count || sustain.BySlot[slot] is not { } heal ||
            captured.Skills.Find(s => s.Slot == slot) is not { MaxTargets: > 1 } skill || !string.Equals(skill.TargetType, "f", StringComparison.OrdinalIgnoreCase))
            return;
        var (room, cell, caster, from, name) = (Room!, Cell, Account, AccountText, (skill.Name ?? "").Trim());
        foreach (var other in Allies(skill.MaxTargets, name))
        {
            _ctx.Rooms.Assume("ally-heal", "A healing skill for allies heals each of them like its caster: the captured size is the average over everybody it healed.");
            if (_ctx.AllyRng.NextDouble() >= heal.PerUse)
                continue;
            var shape = heal.Shape.Count == 0 ? 1 : heal.Shape[Math.Min(heal.Shape.Count - 1, (int)(_ctx.AllyRng.NextDouble() * heal.Shape.Count))];
            var amount = heal.Mean * shape * OutsideHealing(slot);
            other.Post("combat:ally:" + name, () =>
            {
                lock (other.Sync)
                    if (other.Alive && other.Room == room && Eq(other.Cell, cell))
                    {
                        other.HealPlayer(amount, $"'{name}' from {from}");
                        other.BookPlayerEffect(from, name, "the player", string.Create(CultureInfo.InvariantCulture, $"heals about {heal.Mean:N0} HP (packets)"), "");
                    }
            }, CombatEventOrder.PlayerEffect + caster);
        }
    }

    /// <summary>An aura for allies in the spec of a class whose auras nobody captured.</summary>
    private void ShareSpecAura(ApplyAura a, string name)
    {
        if (!HasCompany || Shared.Captured != null)
            return;
        if (Ms(a.Duration) is not { } duration)
        {
            NotePlayerEffect($"{name}:ally", $"'{name}' of {AccountText} for allies is not given: no source tells how long it lasts.");
            return;
        }
        // "You and up to 6 allies" is all the wiki ever states, like the target count of every captured skill for a party but one.
        const int party = 7;
        _ctx.Rooms.Assume("ally-count:spec", $"A class whose skills nobody captured: its auras for allies reach up to {party} players, like the captured ones.");
        GiveAura(name, (int)duration, a.MaxStacks?.Value is { } max ? Math.Max(1, (int)max) : 1, _ => a.StatMods, party, "AQW Wiki",
            a.StatMods.Where(m => m.Amount.Value == null).Select(m => $"by how much it changes {m.Stat}").ToList());
    }

    // ---------------------------------------------------------------- debuffs on a monster

    /// <summary>A landed skill of a class with captured auras: its debuffs on the monster, for the others who fight it.</summary>
    private void ShareDebuffs(int slot, SimMonster monster)
    {
        if (!monster.Alive || !HasCompany || Shared.Captured is not { } captured)
            return;
        foreach (var aura in Shared.Auras.Where(a => !a.OnAllies && a.Slot == slot))
        {
            if (aura.Unknown.Count > 0)
                NotePlayerEffect($"{aura.Name}:monster", $"'{aura.Name}' of {captured.Name.Trim()} on a monster: {string.Join("; ", aura.Unknown)}. Not simulated for the others.");
            if (!aura.Given || aura.Stated.Count == 0 && !Eq(aura.Name, TauntAura) && aura.Unknown.Any(u => u.StartsWith("what it is", StringComparison.Ordinal)))
                continue;
            if (aura.Chance < 1 && _ctx.AllyRng.NextDouble() >= aura.Chance)
                continue;
            var (put, _) = PutAura(monster.Auras, aura.Name, aura.DurationMs, aura.MaxStacks, 1, aura.Stated, AccountText, share: AuraShare.ForOthers);
            put.FromText = true;
            if (aura.Stated.Count == 0)
                continue;
            BookPlayerEffect("the player", aura.Name, "monsters, for the others", EffectText(aura.Stated, aura.MaxStacks, aura.Source), string.Join("; ", aura.Stated.Where(m => !MonsterStats.Contains(m.Stat)).Select(m => $"{m.Stat} of a monster")));
            NoteDebuffRules(aura.Stated);
        }
    }

    private static readonly HashSet<string> MonsterStats = new(StringComparer.Ordinal)
    {
        SpecStat.DamageIn, SpecStat.AllResist, SpecStat.PhysicalResist, SpecStat.MagicalResist, SpecStat.Dodge, SpecStat.DamageOut, SpecStat.PhysicalDamageOut, SpecStat.MagicalDamageOut, SpecStat.Hit, SpecStat.Haste
    };

    private void NoteDebuffRules(IReadOnlyList<StatMod> mods)
    {
        _ctx.Rooms.Assume("debuff-stacks", "The same debuff from two players counts once, with the most stacks, and debuffs with different names add up. For auras on players the first is measured, for those on monsters neither.");
        if (mods.Any(m => m.Stat is SpecStat.AllResist or SpecStat.PhysicalResist or SpecStat.MagicalResist))
            _ctx.Rooms.Assume("debuff-resist", "\"Reduces Defense (or Damage Resistance) by 10 %\" on a monster makes the others' hits on it 10 % stronger per stack: supported by packets, not proven. " +
                "The same words about a player do that, and classes with such a debuff hit harder while it is on (ArchPaladin's auto attack 473-479 without, 508-513 in short fights with it, 725 in a long one), but in other rooms and with unknown stacks.");
        if (mods.Any(m => m.Stat == SpecStat.Haste))
            _ctx.Rooms.Assume("debuff-haste", "Less haste makes a monster's attack interval longer by the client's cooldown rule for players: never measured.");
        if (mods.Any(m => !MonsterStats.Contains(m.Stat)))
            _ctx.Rooms.Assume("debuff-crit", "Debuffs on a monster's crits change nothing: its captured average hit does not tell its crits apart.");
    }

    /// <summary>What the debuffs of the others change for this player against one monster, in percent points; <paramref name="OwnTaken"/>, <paramref name="OwnOut"/>: what his averages already hold.</summary>
    private readonly record struct Debuffs(double Taken, double PhysicalTaken, double MagicalTaken, double Dodge, double Out, double Hit, double Haste, double OwnTaken, double OwnPhysical, double OwnMagical, double OwnOut)
    {
        public double TakenFactor(double physical)
        {
            var own = 1 + (OwnTaken + physical * OwnPhysical + (1 - physical) * OwnMagical) / 100;
            var more = (Taken + physical * PhysicalTaken + (1 - physical) * MagicalTaken) / 100;
            return Math.Max(0, 1 + more / Math.Max(LeastLeft, own));
        }

        public double OutFactor => Math.Max(0, 1 + Out / 100 / Math.Max(LeastLeft, 1 + OwnOut / 100));

        private const double LeastLeft = 0.1;
    }

    /// <summary>The active debuffs on the monster that count for one account: its own, and those of the others which its averages do not hold.</summary>
    private static (List<AuraInstance> Own, List<AuraInstance> Others) DebuffsFor(SimMonster monster, long now, int account, IReadOnlySet<string> held)
    {
        var active = monster.Auras.Active(now).Where(a => a.Consumable == null && a.StatMods.Count > 0).ToList();
        var own = active.Where(a => a.Caster == account).ToList();
        return (own, active.Where(a => a.Caster > 0 && a.Caster != account && a.Share != AuraShare.OwnOnly && !own.Any(o => Eq(o.Name, a.Name)) && !held.Contains(a.Name))
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(a => a.Stacks).ThenBy(a => a.Caster).First()).ToList());
    }

    private static double SumOf(IEnumerable<AuraInstance> auras, string stat) =>
        auras.SelectMany(a => a.StatMods.Where(m => m.Stat == stat && m.Amount.Value != null).Select(m => m.Amount.Value!.Value * (m.PerStack ? a.Stacks : 1))).Sum();

    /// <summary>The debuffs other players have on the monster, as this one sees them; null without any.</summary>
    private Debuffs? OthersDebuffs(SimMonster? monster)
    {
        if (monster == null || Room is not { Shared: true } || !monster.Auras.AnyOfOthers(Account, Now))
            return null;
        var (own, others) = DebuffsFor(monster, Now, Account, _heldOnMonsters);
        if (others.Count == 0)
            return null;
        own.RemoveAll(a => a.Share != AuraShare.ForOthers); // an uncaptured class reckons its own ones itself
        // Which attacks of a monster are physical is not known: only what lowers both counts.
        double Out(List<AuraInstance> auras) => SumOf(auras, SpecStat.DamageOut) + Math.Min(0, Math.Max(SumOf(auras, SpecStat.PhysicalDamageOut), SumOf(auras, SpecStat.MagicalDamageOut)));
        return new(SumOf(others, SpecStat.DamageIn) - SumOf(others, SpecStat.AllResist), -SumOf(others, SpecStat.PhysicalResist), -SumOf(others, SpecStat.MagicalResist),
            SumOf(others, SpecStat.Dodge), Out(others), SumOf(others, SpecStat.Hit), SumOf(others, SpecStat.Haste),
            SumOf(own, SpecStat.DamageIn) - SumOf(own, SpecStat.AllResist), -SumOf(own, SpecStat.PhysicalResist), -SumOf(own, SpecStat.MagicalResist), Out(own));
    }

    /// <summary>
    /// The time to the monster's next attack when debuffs of others slow it: by the target it slows least, since a caster's own debuffs count as part of the measured interval.
    /// Runs on the room's host with his time: a target's own clock may be behind.
    /// </summary>
    private int SlowedInterval(SimMonster monster, List<SimWorld> targets, int interval)
    {
        if (targets.Count == 0 || Room is not { Shared: true })
            return interval;
        var haste = targets.Max(t => SumOf(DebuffsFor(monster, Now, t.Account, t._heldOnMonsters).Others, SpecStat.Haste));
        return haste >= 0 ? interval : (int)Math.Round(interval * CoreStatRatings.HasteCooldownCoefficient(haste / 100));
    }

    // ---------------------------------------------------------------- report

    private static string EffectText(IReadOnlyList<StatMod> mods, int stacks, string source) => mods.Count == 0 ? "" :
        string.Join(", ", mods.Select(m => string.Create(CultureInfo.InvariantCulture, $"{m.Stat} {m.Amount.Value:+0.##;-0.##} %{(m.PerStack && stacks > 1 ? " per stack" : "")}"))) +
        (stacks > 1 ? $", up to {stacks} stacks" : "") + (source.Length > 0 ? $" ({source})" : "");

    private void BookPlayerEffect(string from, string effect, string on, string does, string unknown)
    {
        var key = (from, effect, on);
        if (!_playerEffects.TryGetValue(key, out var use))
            _playerEffectOrder.Add(key);
        _playerEffects[key] = (use.Times + 1, does, unknown);
    }

    private void NotePlayerEffect(string key, string text) => Trace.Synthesize("player-effect:" + key.ToLowerInvariant(), text);

    /// <summary>What a hit rests on: numbers of other players' effects that only a text states make it less sure.</summary>
    private Basis HitBasis(SimMonster monster) => _classBasis.State == Knowledge.Known && Room is { Shared: true } && (SelfAuras.AnyFromText(Now) || monster.Auras.AnyOfOthers(Account, Now))
        ? new(Knowledge.Weak, "effects of other players: their sizes come from texts, not from packets") : _classBasis;
}
