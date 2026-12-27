using SkuaSim.Core.Runtime;
using Skua.Core.Models.Items;
using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>What attributes changed from outside (consumables, monsters) change for a captured class: the ratio of each damage power and the gains of the chances.</summary>
public sealed record AttributeBuff(MeasuredClassDamage.DamagePower Power, double CritGain, double CritMultiplierRatio, double HasteGain, double HitGain)
{
    internal static AttributeBuff Of(MeasuredClassDamage.DamagePower plain, MeasuredClassDamage.DamagePower raised, DerivedStats plainStats, DerivedStats raisedStats, double critMultiplierRatio) =>
        new(new(raised.Attack / plain.Attack, raised.Spell / plain.Spell, raised.Both / plain.Both, 1),
            raisedStats.Crit - plainStats.Crit, critMultiplierRatio, raisedStats.Haste - plainStats.Haste, raisedStats.Hit - plainStats.Hit);
}

/// <summary>One consumable the run used, for the report.</summary>
public sealed record ConsumableUse(int ItemId, string Name, long Uses, string Effect, string Unknown);

/// <summary>
/// Potions, elixirs, tonics and scrolls (<see cref="UsableItemCatalog"/>): equipped into action slot 5 (<c>i1</c>) and used from there. The
/// client's rules (Game4000r9.swf, decompiled with FFDec; World.as <c>equipUseableItem</c>, <c>testAction</c>, <c>doAction</c>; Game.as <c>seia</c>):
/// <list type="bullet">
/// <item>Without an item in the slot nothing is sent and no global cooldown starts ("No item assigned to that slot!").</item>
/// <item>The slot obeys the global cooldown and starts it. Its cooldown is the item's, with haste. A hostile one needs a target and turns the auto attack on.</item>
/// <item>A new item takes the slot over with its own cooldown; while the old cooldown still runs, that one goes on. Until the server's answer the slot is locked.</item>
/// <item>One item of the stack goes per accepted use; with the last one the slot is empty.</item>
/// </list>
/// <para>
/// Effects are auras (<see cref="AuraInstance.Consumable"/>). A captured class was measured without them, so they multiply its numbers through
/// the gear's scaling; without an active one every number is exactly the plain one. Percentages of one stat add up. The same aura starts its time
/// again (real packets: "renew"); different ones run side by side (captured: a tonic with an elixir and a potion).
/// </para>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The action slot of the usable items.</summary>
    public const int ItemSlot = 5;

    private static readonly string[] AttributeStats =
        [SpecStat.Strength, SpecStat.Endurance, SpecStat.Dexterity, SpecStat.Intellect, SpecStat.Wisdom, SpecStat.Luck];

    private readonly List<(UsableItem Item, long Uses)> _consumablesUsed = new();
    private PrimaryStats? _attributePercent;
    private long _itemLockedUntilMs = NeverUsedMs;
    private bool _itemSent;

    /// <summary>The consumables used so far, in the order of their first use.</summary>
    public IReadOnlyList<ConsumableUse> ConsumablesUsed
    {
        get
        {
            lock (Sync)
                return _consumablesUsed.Select(c => new ConsumableUse(c.Item.ItemId, c.Item.Name, c.Uses, EffectText(c.Item), string.Join("; ", c.Item.Unknown))).ToList();
        }
    }

    /// <summary>The usable item in slot 5; null when the slot is empty.</summary>
    internal (InventoryItem Owned, UsableItem Usable)? ItemInSlot =>
        Inventory.FirstOrDefault(i => i.Equipped && EquipGroup(i.CategoryString) == "consumable") is { } owned &&
        _ctx.Catalog.Usables.Find(owned.ID, owned.Name, owned.CategoryString) is { } usable ? (owned, usable) : null;

    /// <summary>The slot shows the item's cooldown and mana cost; an unknown cooldown leaves the empty slot's.</summary>
    private void ShowItemSlot()
    {
        if (Skills.Length <= ItemSlot || ItemInSlot is not { } item)
            return;
        Skills[ItemSlot].Cooldown = item.Usable.CooldownMs ?? Skills[ItemSlot].Cooldown;
        Skills[ItemSlot].MP = item.Usable.ManaCost;
    }

    /// <summary>A usable item was put into the slot: the running cooldown of the last one goes on, any other starts ready.</summary>
    private void TakeOverItemSlot(long oldReadyMs)
    {
        _skillUsedAtMs[ItemSlot] = oldReadyMs > Now ? oldReadyMs - EffectiveCooldownMs(ItemSlot) : NeverUsedMs;
        _itemLockedUntilMs = Now + (PingMs ?? 0);
    }

    /// <summary>Takes a usable item out of the slot (the <c>unequipItem</c> packet scripts send). False when it is not in it.</summary>
    public bool UnequipUsable(int id)
    {
        lock (Sync)
        {
            if (ItemInSlot is not { } item || item.Owned.ID != id)
                return false;
            item.Owned.Equipped = false;
            Trace.World($"Unequipped {item.Owned.Name}.");
            Record.Add(new RunEvent(RunEventKind.Unequip) { Item = item.Owned.Name, ItemId = id });
            return true;
        }
    }

    /// <summary>The game's <c>World.testAction</c> for the item slot. False when the client refuses it.</summary>
    public bool UseItemSlot()
    {
        lock (Sync)
        {
            if (!Alive || !LoggedIn || CannotAct || _itemSent || Now < _itemLockedUntilMs || Now < SkillReadyAtMs(ItemSlot))
                return false;
            if (ItemInSlot is not { } item)
            {
                Trace.Info("Slot 5 used without an item in it: the client sends nothing (\"No item assigned to that slot!\").");
                return false;
            }
            SimMonster? target = null;
            if (item.Usable.NeedsTarget)
            {
                if (Target is not { Alive: true } monster || !Eq(monster.Cell, Cell))
                    return false;
                target = monster;
            }
            if (!TrySpendMana(ItemSlot, spend: false))
                return false;

            var stamp = _skillUsedAtMs[ItemSlot];
            var sent = Now;
            _skillUsedAtMs[ItemSlot] = _gcdStartMs = Now;
            if (ItemSlot < Skills.Length)
                Skills[ItemSlot].LastUse = Now;
            if (target != null)
                EngageWithSkill(target);
            if (PingMs is not { } ping || ping <= 0)
                UseItem(item.Owned, item.Usable, target);
            else
            {
                _itemSent = true;
                _ctx.Clock.Scheduler.Schedule(Now + ping, "combat:item", () =>
                {
                    lock (Sync)
                    {
                        _itemSent = false;
                        var accepted = Alive && Inventory.Contains(item.Owned) && (target == null || target.Alive && Eq(target.Cell, Cell));
                        if (_skillUsedAtMs[ItemSlot] >= sent) // a class change in between made the slot ready
                            _skillUsedAtMs[ItemSlot] = accepted ? sent + Math.Max(ping - ping / 2, MinLatencyOneWayMs) : stamp;
                        if (accepted)
                            UseItem(item.Owned, item.Usable, target);
                    }
                }, CombatEventOrder.ServerAnswer);
            }
            if (target is { Alive: true })
                StartAutoAttackAfterSkill(target);
            return true;
        }
    }

    /// <summary>The server accepted the use: one item goes, its effects start.</summary>
    private void UseItem(InventoryItem owned, UsableItem item, SimMonster? target)
    {
        TrySpendMana(ItemSlot);
        SkillUses[ItemSlot]++;
        RecordSkill(ItemSlot, target);
        var index = _consumablesUsed.FindIndex(c => c.Item.ItemId == item.ItemId);
        if (index < 0)
        {
            _consumablesUsed.Add((item, 1));
            ReportConsumable(item);
        }
        else
            _consumablesUsed[index] = (item, _consumablesUsed[index].Uses + 1);
        RemoveItem(null, owned.ID, 1, temp: false, "used");

        if (item.RestoresAllMana)
            RefillMana();
        if (item.RestoresAllHealth)
            HealPlayer(MaxHealth, item.Name);
        foreach (var aura in item.Auras)
        {
            if (aura.DurationMs is not { } duration || (aura.OnTarget ? target?.Auras : SelfAuras) is not { } on)
                continue;
            var source = $"item '{item.Name}'";
            if (on.Find(aura.Name, Now) is { } same && same.Source != source)
            {
                on.Remove(aura.Name, Now); // another item with the same aura: its numbers count now
                Record.AurasRemoved(on);
            }
            if (on.Active(Now).FirstOrDefault(a => a.Consumable == item.Kind && !Eq(a.Name, aura.Name) && a.Source != source) is { } other)
                Trace.Synthesize("consumable-stacking", $"Two {item.Kind}s run at the same time ('{other.Name}' and '{aura.Name}'). No packet shows whether the second one replaces the first; " +
                    "SkuaSim lets both run and adds their numbers up.");
            PutAura(on, aura.Name, duration, null, 1, aura.StatMods, source, consumable: item.Kind, persist: item.Persists);
            if (aura.StatMods.Any(m => AttributeStats.Contains(m.Stat)))
                _ctx.Clock.Scheduler.Schedule(Now + duration, "aura:attributes", () =>
                {
                    lock (Sync)
                        RefreshAttributeBuff();
                }, CombatEventOrder.AuraTick);
        }
        RefreshAttributeBuff();
    }

    /// <summary>Recalculates the character when the attribute percentages of the active consumables and monster effects changed.</summary>
    private void RefreshAttributeBuff()
    {
        PrimaryStats? now = null;
        if (SelfAuras.AnyOutside(Now))
        {
            var p = AttributeStats.Select(OutsidePercent).ToArray();
            if (p.Any(v => v != 0))
                now = new(p[0], p[1], p[2], p[3], p[4], p[5]);
        }
        if (now == _attributePercent)
            return;
        _attributePercent = now;
        RecalculateStats();
    }

    // ---------------------------------------------------------------- effect on the fight

    /// <summary>A stat's total from the player's active consumables, monster effects and other players' auras, in percent points; 0 without any.</summary>
    private double OutsidePercent(string stat) => SelfAuras.AnyOutside(Now) ? SelfAuras.StatPercent(stat, Now, outside: true) : 0;

    /// <summary>Haste a captured class gets on top of its measured one.</summary>
    private double OutsideHaste => OutsidePercent(SpecStat.Haste) / 100.0 + (CombatProfile?.Attributes?.HasteGain ?? 0);

    /// <summary>
    /// What the consumables and the monsters' effects (SimWorld.MonsterEffects.cs) change for one source of a captured class. <see cref="None"/> leaves every number exactly as it is.
    /// </summary>
    private readonly record struct ItemBuff(double Damage, double CritMean, double CritChance, double Hit, double CritShift = 0)
    {
        public static readonly ItemBuff None = new(1, 1, 0, 0);
    }

    /// <summary>The buff of a slot's damage; slot -1 = weapon procs and DoT ticks, which use the power of the class.</summary>
    private ItemBuff OutsideBuff(int slot, SimMonster? monster)
    {
        var onMonster = monster != null && monster.Auras.AnyOutside(Now);
        var others = OthersDebuffs(monster);
        if (!onMonster && others == null && CombatProfile?.Attributes == null && !SelfAuras.AnyOutside(Now))
            return ItemBuff.None;
        var profile = CombatProfile!;
        var physical = PhysicalShare(slot);
        // The game adds all-damage bonuses to the class's own ($cao 1.2 to 1.4), and its measured hits hold that one. $cmo also carries the attributes, so what the class adds to magical (or physical) damage
        // itself is not known apart: those bonuses count as if it had none.
        var dealt = OutsidePercent(SpecStat.DamageOut) / Math.Max(0.1, profile.OwnDamageOut ?? 1) + physical * OutsidePercent(SpecStat.PhysicalDamageOut) + (1 - physical) * OutsidePercent(SpecStat.MagicalDamageOut);
        var taken = onMonster ? monster!.Auras.StatPercent(SpecStat.DamageIn, Now, outside: true) : 0;
        var critShift = MonsterEffectPercent(SpecStat.CritDamage) / 100.0;
        var critDamage = OutsidePercent(SpecStat.CritDamage) / 100.0 - critShift;
        var multiplier = Math.Max(1.0, profile.Stats.CriticalMultiplier);
        return new(Math.Max(0, 1 + dealt / 100.0) * Math.Max(0, 1 + taken / 100.0) * (others?.TakenFactor(physical) ?? 1) * AttributePower(slot),
            (profile.Attributes?.CritMultiplierRatio ?? 1) * Math.Max(1, multiplier + critDamage) / multiplier,
            OutsidePercent(SpecStat.Crit) / 100.0 + (profile.Attributes?.CritGain ?? 0),
            (OutsidePercent(SpecStat.Hit) - MonsterEffectPercent(SpecStat.Hit)) / 100.0 + (profile.Attributes?.HitGain ?? 0) - MonsterMissGain, critShift);
    }

    /// <summary>How much more a slot does (damage or healing) with the attributes raised by consumables.</summary>
    private double AttributePower(int slot) =>
        CombatProfile?.Attributes is { } raised ? raised.Power.For(slot >= 0 && slot < CombatProfile.SkillPowers.Count ? CombatProfile.SkillPowers[slot].Source : null, CombatProfile.MagicClass) : 1;

    /// <summary>
    /// The physical part of a slot's damage: by its captured type (p, m, pm), else by its damage source (AP, SP, both), else by the class's
    /// category. A hybrid hit counts half as physical and half as magical (SkuaSim's assumption).
    /// </summary>
    private double PhysicalShare(int slot)
    {
        var profile = CombatProfile!;
        var (type, source) = slot >= 0 && slot < profile.SkillPowers.Count ? profile.SkillPowers[slot] : ("", "");
        return type switch
        {
            "p" => 1,
            "m" => 0,
            "pm" or "mp" => 0.5,
            _ when source.StartsWith("APSP", StringComparison.Ordinal) || source.StartsWith("SPAP", StringComparison.Ordinal) => 0.5,
            _ when source.StartsWith("AP", StringComparison.Ordinal) || source is "BTX" or "BT1" => 1,
            _ when source.StartsWith("SP", StringComparison.Ordinal) => 0,
            _ => profile.MagicClass ? 0 : 1
        };
    }

    /// <summary>What consumables do to the heals of the class's own skills.</summary>
    private double OutsideHealing(int slot) => (1 + OutsidePercent(SpecStat.HealOut) / 100.0) * AttributePower(slot);

    // ---------------------------------------------------------------- report

    private static string EffectText(UsableItem item)
    {
        var parts = new List<string>();
        if (item.RestoresAllMana)
            parts.Add("restores all mana");
        if (item.RestoresAllHealth)
            parts.Add("restores all health");
        foreach (var aura in item.Auras)
            if (aura.DurationMs is { } ms)
                parts.Add($"'{aura.Name}'{(aura.OnTarget ? " on the target" : "")} for {ms / 1000} s" + (aura.StatMods.Count == 0 ? "" : ": " +
                    string.Join(", ", aura.StatMods.Select(m => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{m.Stat} {m.Amount.Value:+0.##;-0.##} %")))));
        return string.Join("; ", parts);
    }

    /// <summary>Reports, at an item's first use, everything about it that no source tells.</summary>
    private void ReportConsumable(UsableItem item)
    {
        var key = item.Name.ToLowerInvariant();
        if (item.WikiNote is { } wiki)
            Trace.Synthesize($"consumable-wiki:{key}", $"{item.Name}: {wiki}.");
        if (item.Unknown.Count > 0)
            Trace.Synthesize($"consumable-effect:{key}", $"{item.Name}: {string.Join("; ", item.Unknown)}. " +
                $"{(item.HasKnownEffect ? "That part is" : "It is used up, but its effect is")} not simulated." + (item.Text.Length > 0 ? $" Its text: \"{item.Text}\"" : ""));
        if (item.CooldownNote is { } note)
            Trace.Synthesize($"consumable-cooldown:{key}", $"{item.Name}: its cooldown was not captured; {note} ({(ItemSlot < Skills.Length ? Skills[ItemSlot].Cooldown : 0) / 1000.0:0.#} s).");
        foreach (var aura in item.Auras.Where(a => !a.NameKnown && a.DurationMs != null))
            Trace.Synthesize($"consumable-aura:{key}", $"{item.Name}: the name of its aura was not captured, so Bot.Self/Target.Auras shows it as '{aura.Name}'.");
        var stats = item.Auras.Where(a => a.DurationMs != null).SelectMany(a => a.StatMods).Select(m => m.Stat).ToHashSet(StringComparer.Ordinal);
        if (stats.Count == 0)
            return;
        Trace.Synthesize("consumable-numbers", "The sizes of consumable effects come from the items' texts, else from their AQW Wiki pages (no packet carries them). SkuaSim's reading: percentages of one stat add up, an attribute's percentage raises " +
            "its total, crit chance, hit, dodge and haste are percentage points, crit damage is added to the crit multiplier, a hybrid hit counts half as physical and half as magical, " +
            "and the effect multiplies the captured damage, which was measured without consumables.");
        if (item.Persists)
            Trace.Synthesize("consumable-persist", "Tonics and elixirs carry the server's 'persist' flag, so SkuaSim keeps them over death, moves and a relogin until their time ends. No packet shows a death with one yet.");
        if (stats.Contains(SpecStat.Hit) && MeasuredDamage == null)
            Trace.Synthesize("consumable-hit", "This class was not captured and its simulated hits never miss, so more hit chance changes nothing.");
    }
}
