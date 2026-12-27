using System.Globalization;
using Skua.Core.Models.Items;
using Skua.Core.Models.Players;
using Skua.Core.Models.Skills;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;
using SkuaSim.Core.Scenarios;

namespace SkuaSim.Core.World;

public enum AqwStatModel
{
    PowerMelee,
    TankMelee,
    DodgeMelee,
    OffensiveCaster,
    PowerCaster,
    DefensiveCaster,
    FullHybrid,
    LuckHybrid
}

public enum ClassDamageKind
{
    Physical,
    Magic,
    Hybrid
}

public sealed record ClassArchetype(
    AqwStatModel StatModel,
    ClassDamageKind DamageKind,
    double BaseDpsMultiplier,
    double SelfHealCoefficient,
    double PassiveCritBonus,
    double PassiveCritMultBonus,
    double PassiveHasteBonus,
    double PassiveDodgeBonus,
    double DamageReduction);

/// <summary>
/// How AQW reward boosts stack: bonuses are added to the base, not multiplied. The gear bonus is the highest one of
/// that type (gear of the same type never stacks), the consumable boost adds +100 % and the server boost +100 %.
/// Example: 1000 rep + server rep boost = 2000; 1000 XP with an XP boost and +50 % XP gear = 1000 + 1500 = 2500.
/// Matches the live data: base gold 210 with +100 % server Double Gold and +50 % gear arrived as 525 (210 × 2.5).
/// </summary>
public static class RewardBoosts
{
    public static double Combine(double gearMultiplier, bool consumableBoost, bool serverBoost) =>
        1.0 + Math.Max(0.0, gearMultiplier - 1.0) + (consumableBoost ? 1.0 : 0.0) + (serverBoost ? 1.0 : 0.0);
}

public sealed class GearBoostProfile
{
    public double DamageAllMultiplier { get; init; } = 1.0;
    public double XpMultiplier { get; init; } = 1.0;
    public double ClassPointsMultiplier { get; init; } = 1.0;
    public double GoldMultiplier { get; init; } = 1.0;
    public double RepMultiplier { get; init; } = 1.0;
    public IReadOnlyDictionary<string, double> RaceDamageMultipliers { get; init; } = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

    public double GetRaceMultiplier(string? race)
    {
        if (string.IsNullOrWhiteSpace(race))
            return 1.0;
        return RaceDamageMultipliers.TryGetValue(race.Trim(), out var mult) ? Math.Max(1.0, mult) : 1.0;
    }
}

public sealed class ScenarioStatsPreview
{
    public int ComputedMaxHealth { get; init; }
    public double EffectiveDps { get; init; }
    public double CriticalChance { get; init; }
    public double CriticalMultiplier { get; init; } = 1.5;
    public double Haste { get; init; }
    public double EvasionChance { get; init; }
    public string StatModel { get; init; } = "";
    public bool UsesCapturedClassData { get; init; }
    public int CapturedSkillCount { get; init; }
    public long CapturedSamples { get; init; }
    public GearBoostProfile GearBoosts { get; init; } = new();
}

/// <summary>
/// One phase of the class sampler scaled to the character: its damage and healing. <paramref name="MonsterHp"/>: the HP of the monsters it was
/// measured on. The mana gains come from all phases together (<see cref="ComputedCombatProfile.MeasuredMana"/>): a gain is stored against the
/// hit's damage, so it does not depend on the fight, and one phase of five minutes is too short for it. <paramref name="ManaCostFactors"/>: the
/// average Mana Consumption (<c>$cmc</c>) at each slot's casts, which does depend on it: the auras behind it end with short fights (Frostval
/// Barbarian pays 0.41 of its costs against the dummy and all of them in the farm rooms). Null for a slot with too few casts.
/// </summary>
public sealed record MeasuredFight(string Phase, MeasuredClassDamage Damage, double MonsterHp, IReadOnlyList<double?> ManaCostFactors);

public sealed class ComputedCombatProfile
{
    public required PlayerStats Stats { get; init; }
    public required int ComputedMaxHealth { get; init; }
    public required double EffectiveDps { get; init; }
    public required double CombatHealPerSecond { get; init; }
    public required double LifestealRatio { get; init; }
    /// <summary>Class and cape together; below 0 when the character takes more damage.</summary>
    public required double DamageReduction { get; init; }
    /// <summary>How the class took the monsters' attacks in the class sampler; its values are already in the dodge, max HP and <see cref="DamageReduction"/>. Null without sampler data that fits the character.</summary>
    public MeasuredClassDefense? Defense { get; init; }
    /// <summary>True when <see cref="DamageReduction"/> was captured with the class passives on, so they must not count again.</summary>
    public bool ReductionIncludesPassives { get; init; }
    /// <summary>The character's all-damage multiplier (<c>$cao</c>) without buffs: the class's captured one and the worn cape's; null when it was not captured.</summary>
    public double? OwnDamageOut { get; init; }
    /// <summary>HP per captured Health Vamp proc; 0 without the proc on the weapon.</summary>
    public double HealthVampHeal { get; init; }
    public required double IncomingDamageMultiplier { get; init; }
    public required AqwStatModel StatModel { get; init; }
    /// <summary>The class category the stat model used and where it came from.</summary>
    public ClassCategoryResolution? Category { get; init; }
    /// <summary>Every stat of the client's applyCoreStatRatings, raw (before forge/proc bonuses and blends).</summary>
    public DerivedStats? Derived { get; init; }
    /// <summary>The client's wDPS: weapon part from the weapon's enhancement level + round(AP/10).</summary>
    public int WeaponDps { get; init; }
    /// <summary>The client's mDPS: weapon part + round(SP/10).</summary>
    public int MagicDps { get; init; }
    /// <summary>Enhancement level the weapon part used (1 for none).</summary>
    public int WeaponEnhancementLevel { get; init; } = 1;
    /// <summary>The weapon's <c>iRng</c> (± % damage range) from the captured item catalog; null = unknown.</summary>
    public int? WeaponRangePercent { get; init; }
    public string? WeaponName { get; init; }
    /// <summary>Crit / dodge rates of the matching collected combat profile, for comparison only (not blended); null = none.</summary>
    public double? ObservedCritRate { get; init; }
    public double? ObservedDodgeRate { get; init; }
    public required ClassDamageKind DamageKind { get; init; }
    /// <summary>The captured damage per skill scaled to this character; null when the class has none (then <see cref="EffectiveDps"/> is the invented estimate).</summary>
    public MeasuredClassDamage? MeasuredDamage { get; init; }
    /// <summary>The class sampler's phases on their own, scaled to this character; empty for group data. See <see cref="FightAgainst"/>.</summary>
    public IReadOnlyList<MeasuredFight> Fights { get; init; } = [];

    /// <summary>
    /// The sampler phase that shows how the class hits a monster with this max HP: the one with the closest fight length. The length decides
    /// because most classes build up damage on a monster and lose it when it dies: against the dummy, a hit was worth 0.89 on monsters of
    /// 4,000 HP, 0.94 at 20,000, 0.96 at 31,000 and 0.97 at 201,000 (medians of 108 classes, 2026-12-23). The number of targets does not
    /// explain it: the first three are all packs.
    /// A character that hits half as hard fights twice as long, so the captured HP is scaled by its damage. Null without sampler phases.
    /// </summary>
    public MeasuredFight? FightAgainst(double monsterMaxHp) => // the first of equals, and Fights is in ordinal order
        Fights.Count == 0 ? null : Fights.MinBy(f => Math.Abs(Math.Log(Math.Max(1, monsterMaxHp) / (f.MonsterHp * f.Damage.PowerScale))));
    /// <summary>The captured mana gains and costs of the class; null when they were not captured.</summary>
    public MeasuredClassMana? MeasuredMana { get; init; }
    public required IReadOnlyList<SkillInfo> Skills { get; init; }
    /// <summary>
    /// Per slot 0-5, the captured sAct <c>tgt</c>: "h" hostile, "f" friendly, "s" self (the cases of the game client's
    /// <c>World.testAction</c> target switch, Game4000r9.swf); empty when not captured.
    /// </summary>
    public IReadOnlyList<string> SkillTargetKinds { get; init; } = [];
    /// <summary>Per slot 0-5, the captured damage type (sAct <c>typ</c>: p, m, pm, aa) and damage source (<c>dsrc</c>); empty when not captured.</summary>
    public IReadOnlyList<(string Type, string Source)> SkillPowers { get; init; } = [];
    /// <summary>The class's category is one of the casters: its codes without a known power use the spell power.</summary>
    public bool MagicClass { get; init; }
    /// <summary>What attributes raised by consumables change for the captured numbers; null without any.</summary>
    public AttributeBuff? Attributes { get; init; }
    public string EnhancementSummary { get; init; } = string.Empty;
    public GearBoostProfile GearBoosts { get; init; } = new();
    public bool UsesCapturedClassData { get; init; }
    /// <summary>
    /// The wiki clone whose captured skill data stands in for this class's own (no captured damage, or only group data while the clone has
    /// class sampler data); null when the class's own is used.
    /// </summary>
    public string? CapturedDataFromClone { get; init; }
    /// <summary>Which captured fights the damage, mana and sustain were read from; null when no captured skill damage is used.</summary>
    public ClassDataSource? ClassData { get; init; }
    public int CapturedSkillCount { get; init; }
    public long CapturedSamples { get; init; }
    /// <summary>The invented archetype values the profile used (see <see cref="StatEngine.ResolveArchetype(string, CapturedClassProfile?, out string)"/>).</summary>
    public ClassArchetype? Archetype { get; init; }
    /// <summary>How the archetype was chosen, e.g. <c>table row "mage"</c>.</summary>
    public string ArchetypeBasis { get; init; } = string.Empty;
    /// <summary>Which collected combat profile was blended (empty = none compatible with this character).</summary>
    public string ObservedCombatMatch { get; init; } = string.Empty;
}

/// <summary>
/// Implements AQW stat progression, enhancement pattern distributions (Standard, Awe, Forge),
/// class archetype scaling, dodge/crit/haste formulas, and skill/combat calibration from Collector data.
/// </summary>
public static class StatEngine
{
    private static int RoundStat(double value) => Math.Max(1, (int)Math.Round(value));

    /// <summary>AQW Wiki level stat pool: 15 + 747 * (Level - 1) / 99 (15 at Lv 1 -> 762 at Lv 100).</summary>
    public static double StatPoolForLevel(int level)
    {
        var lvl = Math.Clamp(level, 1, 100);
        return 15.0 + 747.0 * (lvl - 1) / 99.0;
    }

    /// <summary>What a cape enhancement adds to the share of damage taken (Penitence −25 %, Avarice +35 %), also as the server sends it.</summary>
    internal static double CapeDamageTaken(int pattern) => pattern switch { 29 => -0.25, 12 => 0.35, _ => 0 };

    /// <summary>What a cape enhancement adds to the character's all-damage multiplier (Vainglory +15 %), also as the server sends it (<c>$cao</c>).</summary>
    internal static double CapeDamageDone(int pattern) => pattern == 24 ? 0.15 : 0;

    /// <summary>What a weapon with Lacerate (proc 7) does to the monsters' attacks: their hit chance, and their haste as less damage.</summary>
    internal const double LacerateDodge = 0.10, LacerateDamageTaken = 1.0 / 1.10;

    /// <summary>The stats under the buff of a Valiance weapon (proc 9).</summary>
    internal static PrimaryStats Valiance(PrimaryStats s) => new(s.Str * 1.30, s.End * 1.30, s.Dex * 1.30, s.Int * 1.30, s.Wis * 1.30, s.Lck * 1.15);

    /// <summary>Base HP before Endurance, rounded as the client's getBaseHPByLevel (360 at Lv 1 -> 2,000 at Lv 100).</summary>
    public static double BaseHealthForLevel(int level) => CoreStatRatings.BaseHp(level);

    public static ComputedCombatProfile ComputeProfile(
        int level,
        string? className,
        int classRank,
        IEnumerable<InventoryItem> equippedItems,
        GameDataCatalog catalog,
        ClassCategoryIndex? categoryIndex = null,
        AqwClassCatalog? classCatalog = null,
        PrimaryStats? attributePercent = null)
    {
        var lvl = Math.Clamp(level, 1, 100);
        var rank = Math.Clamp(classRank, 1, 10);
        var normalizedClass = string.IsNullOrWhiteSpace(className) ? "Warrior" : className.Trim();

        var capturedClass = catalog.FindClassProfile(normalizedClass);
        // Skill damage, mana, sustain and skill slots: the class's own capture, else a wiki clone's (ClassClones). Stats,
        // category, archetype and gear scaling always stay the class's own.
        var (skillSource, cloneName) = ClassClones.CapturedSkillSource(classCatalog, catalog, normalizedClass, capturedClass);
        var archetype = ResolveArchetype(normalizedClass, capturedClass, out var archetypeBasis);
        // The class category of the client's stat model: the captured sClassCat (Collector 1.9+) first.
        var category = ClassCategoryResolver.Resolve(normalizedClass, capturedClass?.ClassCategory, capturedClass, categoryIndex, archetype, archetypeBasis);

        InventoryItem? weapon = null, clsItem = null, helm = null, cape = null;
        foreach (var item in equippedItems)
        {
            if (item == null || !item.Equipped)
                continue;
            var group = SimWorld.EquipGroup(item.CategoryString);
            switch (group)
            {
                case "weapon": weapon ??= item; break;
                case "class": clsItem ??= item; break;
                case "helm": helm ??= item; break;
                case "cape": cape ??= item; break;
            }
        }

        // 1. Innate stats of the class category at the player's level (client getCategoryStats, Game.as:8130-8143).
        var pool = StatPoolForLevel(lvl);
        var innate = CoreStatRatings.CategoryInnateStats(category.Category, lvl);
        double str = innate.Str;
        double intl = innate.Int;
        double end = innate.End;
        double dex = innate.Dex;
        double wis = innate.Wis;
        double lck = innate.Lck;

        // 2. Enhancement contributions from Weapon, Class/Armor, Helm, Cape: exact AQW Wiki tables (AqwEnhancementTable).
        double healMultiplier = 1.0;
        double forgeOutDamageMultiplier = 1.0;
        double incomingDamageMultiplier = 1.0;
        double bonusCrit = 0.0;
        double bonusCritMult = 0.0;
        double bonusHaste = 0.0;
        double bonusDodge = 0.0;
        double forgeDrBonus = 0.0;
        double procDpsFactor = 1.0;
        double lifestealRatio = 0.0;

        void ApplyEnhancementSlot(InventoryItem? gear, EnhancementSlot slot)
        {
            if (gear == null || gear.EnhancementLevel <= 0 || gear.EnhancementPatternID <= 0)
                return;

            var enhLvl = Math.Clamp(gear.EnhancementLevel, 1, lvl);
            var add = AqwEnhancementTable.StatsFor(gear.EnhancementPatternID, enhLvl, slot,
                slot == EnhancementSlot.Weapon ? gear.ProcID : 0);
            str += add.Str;
            intl += add.Int;
            end += add.End; // negative for Vim/Examen/Pneuma/Anima helms: that is how they lower max HP
            dex += add.Dex;
            wis += add.Wis;
            lck += add.Lck;

            // Forge helm/cape passives, from the AQW Wiki (forge-helmet-enhancements, forge-cape-enhancements).
            // Not modeled (no mana or hit-chance model): Vim/Examen "-33% Mana Consumption", Anima/Pneuma "+10% Hit
            // Chance", Penitence "-25% DoT boost".
            switch (gear.EnhancementPatternID)
            {
                case 11: // Absolution: +50% Healing Boost, -20% Physical Boost
                    healMultiplier *= 1.50;
                    forgeOutDamageMultiplier *= archetype.DamageKind switch
                    {
                        ClassDamageKind.Physical => 0.80,
                        ClassDamageKind.Magic => 1.00,
                        _ => 0.90
                    };
                    break;
                case 12: // Avarice: +10% Haste, -35% Damage Resistance
                    bonusHaste += 0.10;
                    forgeDrBonus -= CapeDamageTaken(12);
                    break;
                case 24: // Vainglory: +15% Damage Boost, -50% Healing Intake
                    forgeOutDamageMultiplier *= 1.15;
                    healMultiplier *= 0.50;
                    break;
                case 29: // Penitence: +25% Damage Resistance
                    forgeDrBonus -= CapeDamageTaken(29);
                    break;
                case 30: // Lament: +20% Critical Chance, -5% Haste
                    bonusCrit += 0.20;
                    bonusHaste -= 0.05;
                    break;
            }
        }

        ApplyEnhancementSlot(weapon, EnhancementSlot.Weapon);
        ApplyEnhancementSlot(clsItem, EnhancementSlot.Armor);
        ApplyEnhancementSlot(helm, EnhancementSlot.Helm);
        ApplyEnhancementSlot(cape, EnhancementSlot.Cape);

        // Weapon procs (AQW Wiki: wizard-awe-enh / lucky-awe-enh for the Awe procs, forge-weapon-enhancements for the
        // Forge ones). Stat and buff effects follow the wiki; the extra proc damage itself is an average estimate
        // (procDpsFactor) because the simulator does not roll procs hit by hit.
        if (weapon is { ProcID: > 0 })
        {
            // Chance that a proc on auto attack (one every ~2 s) is active during a buff of `seconds`.
            static double Uptime(double chance, double seconds) => 1.0 - Math.Pow(1.0 - chance, seconds / 2.0);
            switch (weapon.ProcID)
            {
                case 2: // Spiral Carve: 15% on auto attack, 200% hybrid damage, +25% Crit Chance for 10 s
                    bonusCrit += 0.25 * Uptime(0.15, 10);
                    procDpsFactor *= 1.12;
                    break;
                case 3: // Awe Blast: 30% on auto attack, 100% hybrid damage, target -15% Damage Resistance for 10 s
                    procDpsFactor *= 1.0 + 0.15 * Uptime(0.30, 10);
                    break;
                case 4: // Health Vamp: 50% on auto attack, 80% true damage, heals 125% of the base damage dealt
                    procDpsFactor *= 1.05;
                    lifestealRatio += 0.14;
                    break;
                case 5: // Mana Vamp: 80% on auto attack, 50% true damage, +10 mana
                    procDpsFactor *= 1.08;
                    break;
                case 7: // Lacerate: 2nd skill (2 s cooldown), target -10% Hit Chance and -10% Haste for 15 s (kept up)
                    procDpsFactor *= 1.10;
                    bonusDodge += LacerateDodge;
                    incomingDamageMultiplier *= LacerateDamageTaken;
                    break;
                case 8: // Smite: 5th skill (15 s cooldown), 500% hybrid damage
                    procDpsFactor *= 1.14;
                    break;
                case 9: // Valiance: auto attack, 15 s cooldown, 20 s buff (always up): x1.3 STR/INT/DEX/WIS/END, x1.15 LCK
                    (str, end, dex, intl, wis, lck) = Valiance(new(str, end, dex, intl, wis, lck));
                    break;
                case 10: // Arcana's Concerto: 50% on auto attack, 50% hybrid damage, target -2% resistances per stack (11)
                    procDpsFactor *= 1.22;
                    break;
                case 11: // Acheron: 3rd skill, 80% magic damage to 2 targets, Stygian DoT + up to +30% Damage Boost
                    procDpsFactor *= 1.24;
                    break;
                case 12: // Elysium: 3rd skill, 500-2250% magic damage, up to 3 stacks of +10% Damage Boost
                    procDpsFactor *= 1.25;
                    lifestealRatio += 0.08;
                    break;
                case 13: // Praxis: 2nd skill (4 s cooldown), 70% hybrid damage growing per hit on the same target
                    procDpsFactor *= 1.22;
                    break;
                case 14: // Dauntless: 2nd skill (3 s cooldown), 12 s buff (always up): +15% Crit, +25% Haste; lifesteal
                    procDpsFactor *= 1.30;
                    bonusHaste += 0.25;
                    bonusCrit += 0.15;
                    lifestealRatio += 0.16;
                    break;
                case 15: // Ravenous: 3rd skill, 75-338% hybrid damage, +10% Damage Boost and +25% Crit for 10 s
                    procDpsFactor *= 1.20;
                    bonusCrit += 0.25;
                    break;
            }
        }

        // Consumables raise the attributes in percent (tonics). The captured damage was measured without them, so the class's data is
        // read with the plain stats and AttributeBuff says what the higher ones change.
        PrimaryStats? plainStats = null;
        if (attributePercent is { } pct)
        {
            plainStats = new(RoundStat(str), RoundStat(end), RoundStat(dex), RoundStat(intl), RoundStat(wis), RoundStat(lck));
            (str, end, dex, intl, wis, lck) = (str * (1 + pct.Str / 100), end * (1 + pct.End / 100), dex * (1 + pct.Dex / 100),
                intl * (1 + pct.Int / 100), wis * (1 + pct.Wis / 100), lck * (1 + pct.Lck / 100));
        }

        // Round primary stats (minimum 1)
        var iStr = Math.Max(1, (int)Math.Round(str));
        var iInt = Math.Max(1, (int)Math.Round(intl));
        var iEnd = Math.Max(1, (int)Math.Round(end));
        var iDex = Math.Max(1, (int)Math.Round(dex));
        var iWis = Math.Max(1, (int)Math.Round(wis));
        var iLck = Math.Max(1, (int)Math.Round(lck));

        // 3. Derived stats: the client's applyCoreStatRatings (CoreStatRatings; MECHANICS_RESEARCH.md §1.1), raw values as
        // the server sends them. Caps (PLAN.md §3.2 item 1, supersedes the 2026-12-09 list): the 50 % haste cap is applied
        // only in the cooldown math (CoreStatRatings.HasteCooldownCoefficient), the 80 % damage reduction and 0.1 all-out
        // floors are display-only in the client and not applied; crit and dodge are chances, bounded to [0, 1] when used.
        // The archetype table's passive crit/haste/dodge/crit-multiplier bonuses had no source and are no longer added:
        // real class passives come from the class specs (auras) or stay unknown.
        var derived = CoreStatRatings.Apply(category.Category, lvl, new PrimaryStats(iStr, iEnd, iDex, iInt, iWis, iLck));
        var ap = derived.AttackPower;
        var sp = derived.SpellPower;
        var plain = plainStats is { } p0 ? CoreStatRatings.Apply(category.Category, lvl, p0) : derived;
        const double MaxChance = 1.0;
        var haste = (float)(derived.Haste + bonusHaste);
        var critChance = (float)Math.Clamp(derived.Crit + bonusCrit, 0.0, MaxChance);
        var critMult = (float)Math.Max(1.0, derived.CritMultiplier + bonusCritMult);
        var evasion = (float)Math.Clamp(derived.Dodge + bonusDodge, 0.0, MaxChance);

        // Collected combat of characters in the same level band with the same enhancement patterns (Phase 3.5 item 16).
        // Its crit/dodge rates are no longer blended into the stats (director decision 2026-12-11): they include auras
        // the simulator now models, so blending would count them twice. They are shown next to the model in the trace.
        var enhSig = ClassProfileKeys.EnhancementSignature(
            weapon?.EnhancementPatternID ?? 0, weapon?.EnhancementLevel ?? 0, clsItem?.EnhancementPatternID ?? 0, clsItem?.EnhancementLevel ?? 0,
            helm?.EnhancementPatternID ?? 0, helm?.EnhancementLevel ?? 0, cape?.EnhancementPatternID ?? 0, cape?.EnhancementLevel ?? 0);
        var observedMatch = ClassCombatProfileMatch.Find(catalog.SamplerFights(capturedClass)?.Profile, lvl, rank, enhSig) ??
                            ClassCombatProfileMatch.Find(capturedClass, lvl, rank, enhSig);
        var observed = observedMatch?.Stats;
        double? observedCrit = observed is { } oc && oc.Hits + oc.Crits >= 20 ? oc.ObservedCritRate : null;
        double? observedDodge = observed is { } od && od.AttacksTaken >= 20 ? od.ObservedDodgeRate : null;

        // Max HP: the client's getBaseHPByLevel + intHPperEND (5) × END.
        var computedMaxHp = Math.Max(100, CoreStatRatings.MaxHp(lvl, iEnd));

        // Weapon DPS as the client computes it (wDPS/mDPS; Game.as:7996-7997) from the weapon's enhancement level (EnhDPS
        // is not exposed by Skua's InventoryItem: the client's default 100 is used), and the weapon's damage range iRng
        // from the captured item catalog (null = unknown).
        var weaponEnhLvl = Math.Max(1, weapon?.EnhancementLevel ?? 0);
        var weaponDps = CoreStatRatings.WeaponDps(weaponEnhLvl, ap);
        var magicDps = CoreStatRatings.MagicDps(weaponEnhLvl, sp);
        int? weaponRange = weapon != null && catalog.Captured.Items.TryGetValue(weapon.ID, out var capturedWeapon)
            ? capturedWeapon.ItemRange
            : null;

        // 4. Primary Offensive Power -> Effective DPS
        double primaryPower = archetype.DamageKind switch
        {
            ClassDamageKind.Physical => ap,
            ClassDamageKind.Magic => sp,
            _ => (ap + sp) * 0.65
        };

        // Rank factor: Rank 1 only has skills 1-2 (~0.68x kit potential); Rank 5 unlocks all passives & ultimate skill (~1.0x)
        var rankScale = rank switch
        {
            1 => 0.68,
            2 => 0.78,
            3 => 0.85,
            4 => 0.93,
            _ => 1.00 + (rank - 5) * 0.01
        };

        var critExpectedMult = 1.0 + critChance * Math.Max(0.0, critMult - 1.0);
        // Uses per second scale with the cooldown coefficient, where the client applies the 50 % haste cap.
        var hasteAttackMult = 1.0 / CoreStatRatings.HasteCooldownCoefficient(haste);

        // Weapon enhancement level penalty if severely under-enhanced vs player level (real AQW early-game feel)
        var enhPenalty = 1.0;
        if (lvl >= 5)
        {
            var avgEnhLvl = new[] { weapon?.EnhancementLevel ?? 0, clsItem?.EnhancementLevel ?? 0 }.Average();
            if (avgEnhLvl <= 0)
                enhPenalty = 0.72; // Totally unenhanced gear past Lv 5 noticeably weakens output
            else if (avgEnhLvl < lvl * 0.6)
                enhPenalty = 0.85;
        }

        // Compute equipped gear boost multipliers (AQW non-stacking rule: highest boost per category wins)
        var gearBoosts = EvaluateGearBoosts(equippedItems);

        // Base weapon-per-second damage scales roughly linearly with AQW PrimaryPower * 0.75 * class multiplier
        var baseAutoSkillDps = Math.Max(8.0, (primaryPower * 0.75 + 10.0) * archetype.BaseDpsMultiplier * rankScale);
        var effectiveDps = baseAutoSkillDps * critExpectedMult * hasteAttackMult * procDpsFactor * forgeOutDamageMultiplier * enhPenalty * gearBoosts.DamageAllMultiplier;

        // If Collector captured real class combat damage for this class, gently calibrate with level-normalized observed DPS
        // (only used when no per-skill damage was captured, see MeasuredClassDamage below).
        if (observed is { } clsCombat && clsCombat.Hits + clsCombat.Crits >= 10 && clsCombat.AverageDamagePerHit > 0)
        {
            var obsPool = StatPoolForLevel((int)Math.Clamp(Math.Round(clsCombat.AverageDamageSampleLevel), 1, 100));
            var levelScale = pool / Math.Max(15.0, obsPool);
            var obsDpsEstimate = clsCombat.AverageDamagePerHit * 0.8 * levelScale * gearBoosts.DamageAllMultiplier;
            effectiveDps = Math.Clamp(effectiveDps * 0.7 + obsDpsEstimate * 0.3, effectiveDps * 0.4, effectiveDps * 1.8);
        }

        // 5. Combat Healing & Sustainment
        // Rank 1-2 starter classes often haven't unlocked all utility skills unless Rank >= 2
        var healUnlockFactor = rank >= 2 ? 1.0 : 0.65;
        var combatHealPerSec = archetype.SelfHealCoefficient > 0
            ? Math.Max(0.0, (sp * 0.55 + ap * 0.15 + computedMaxHp * 0.015) * archetype.SelfHealCoefficient * healMultiplier * hasteAttackMult * healUnlockFactor)
            : 0.0;

        if (observed is { } healObs && healObs.HealEvents >= 5 && healObs.AverageHealPerEvent > 0 && combatHealPerSec > 0)
        {
            var obsPool = StatPoolForLevel((int)Math.Clamp(Math.Round(healObs.AverageHealSampleLevel), 1, 100));
            var obsHealEstimate = (healObs.AverageHealPerEvent / 4.0) * (pool / Math.Max(15.0, obsPool)) * healMultiplier;
            combatHealPerSec = combatHealPerSec * 0.6 + obsHealEstimate * 0.4;
        }

        var skills = BuildSkills(normalizedClass, rank, archetype, skillSource);

        // The damage the class's skills really dealt replaces the invented class DPS. The class sampler's fights only when they fit this
        // character (compatible class rank, gear with known stats), else all captured fights, which also hold group play. Never both together.
        var magic = category.Category is ClassCategory.C1 or ClassCategory.C2 or ClassCategory.C3;
        var plainCritMult = plainStats == null ? critMult : (float)Math.Max(1.0, plain.CritMultiplier + bonusCritMult);
        var plainPower = MeasuredClassDamage.DamagePower.Of(weaponEnhLvl, plain.AttackPower, plain.SpellPower, gearBoosts.DamageAllMultiplier);
        MeasuredClassDamage? Measured(CapturedClassProfile? source, CapturedClassProfile? wider = null, SamplerView? view = null) => MeasuredClassDamage.Find(source, lvl, rank, enhSig, weapon?.ID ?? 0, magic,
            plainPower, plainCritMult, plain.Haste, category.Category, skills, catalog, wider, view?.Steady, view);
        var sampler = catalog.SamplerFights(skillSource);
        var measured = Measured(sampler?.Profile, null, sampler);
        // A clone has the same skills, and the sampler's data is only the class: better than the class's own group data (user decision).
        if (measured == null)
            foreach (var name in ClassClones.OthersOf(classCatalog, normalizedClass))
                if (catalog.SamplerFights(catalog.FindClassProfile(name)) is { } clone && (measured = Measured(clone.Profile, null, clone)) != null)
                {
                    (sampler, cloneName) = (clone, name);
                    break;
                }
        var fights = new List<MeasuredFight>();
        if (measured != null)
        {
            foreach (var (phase, profile, hp) in sampler!.Fights)
                if (Measured(profile, sampler.Profile, sampler) is { } damage)
                    fights.Add(new(phase, damage, hp, MeasuredClassMana.CostFactors(profile)));
            // The longest fight stands for the class outside a fight (DPS estimate, attack pace).
            measured = fights.MaxBy(f => f.MonsterHp)?.Damage ?? measured;
        }
        var classData = measured != null ? sampler!.Profile : skillSource; // damage, mana, sustain and damage reduction: one source for all
        ClassDataSource? dataSource = null;
        if (measured != null)
            dataSource = new(true, $"class sampler data, phases {string.Join(", ", sampler!.Phases)} ({SamplerView.Results(sampler.Profile):N0} results)" + (fights.Count > 1 ? "; each monster takes the hits of the phase with the closest fight length" : ""));
        else if ((measured = Measured(skillSource)) != null)
            dataSource = new(false, $"no {(sampler == null ? "class sampler data" : "class sampler data that fits this character (other class rank, or gear with unknown stats)")}, damage from group data ({SamplerView.Results(skillSource!):N0} results)");
        if (measured != null)
            effectiveDps = ExpectedDps(measured, skills, CoreStatRatings.HasteCooldownCoefficient(measured.Haste ?? haste));

        // Damage reduction: the class's own captured one, else (captured damage only) what its passives in the class catalog say,
        // else the invented archetype's. The server adds the cape's and the auras' parts to it and stops at 80 % (SimWorld).
        var restingTaken = MeasuredClassDamage.RestingDamageTaken(classData, rank);
        var totalDr = (restingTaken is { } taken ? 1 - taken : measured != null ? 0 : archetype.DamageReduction) + forgeDrBonus;

        // What really happened to the class in the sampler's rooms comes before all of that, scaled to this character's gear and level.
        var defense = dataSource is { FromSampler: true } ? MeasuredClassDefense.Of(sampler, catalog, category.Category) : null;
        if (defense?.DodgeWith(evasion) is { } dodge)
            evasion = (float)dodge;
        if (defense?.DamageTakenWith(-forgeDrBonus) is { } share)
            totalDr = 1 - share;
        if (defense?.EnduranceHealth is { } health)
            computedMaxHp = Math.Max(100, CoreStatRatings.MaxHp(lvl, iEnd * health));
        if (defense != null)
            dataSource = dataSource! with { Description = dataSource.Description + "; " + defense.Describe() };

        // Captured Health Vamp procs heal one by one instead of as a share of all damage.
        var healthVampHeal = weapon is { ProcID: 4 } && measured?.Procs.Any(p => p.Id == "p4") == true
            ? MeasuredClassDamage.HealthVampHeal(MeasuredClassDamage.DamagePower.Of(weaponEnhLvl, ap, sp, 1))
            : 0;
        // What the sampler shows of a lifesteal proc's healing (SimWorld.RollProcs) replaces the estimate.
        if (healthVampHeal > 0 || measured?.Sustain.MeasuredLifestealProcs.Contains($"p{weapon?.ProcID}") == true)
            lifestealRatio = 0;

        var stats = new PlayerStats
        {
            Strength = iStr,
            Intellect = iInt,
            Endurance = iEnd,
            Dexterity = iDex,
            Wisdom = iWis,
            Luck = iLck,
            AttackPower = ap,
            SpellPower = sp,
            Haste = haste,
            CriticalChance = critChance,
            CriticalMultiplier = critMult,
            EvasionChance = evasion
        };

        return new ComputedCombatProfile
        {
            Stats = stats,
            ComputedMaxHealth = computedMaxHp,
            EffectiveDps = Math.Max(1.0, effectiveDps),
            CombatHealPerSecond = combatHealPerSec,
            LifestealRatio = lifestealRatio,
            DamageReduction = totalDr,
            ReductionIncludesPassives = restingTaken != null || defense?.DamageTaken != null,
            Defense = defense,
            OwnDamageOut = MeasuredClassDamage.RestingDamageDone(classData, rank) + CapeDamageDone(cape?.EnhancementLevel > 0 ? cape.EnhancementPatternID : 0),
            HealthVampHeal = healthVampHeal,
            IncomingDamageMultiplier = incomingDamageMultiplier,
            StatModel = CoreStatRatings.ToStatModel(category.Category),
            Category = category,
            Derived = derived,
            WeaponDps = weaponDps,
            MagicDps = magicDps,
            WeaponEnhancementLevel = weaponEnhLvl,
            WeaponRangePercent = weaponRange,
            WeaponName = weapon?.Name,
            ObservedCritRate = observedCrit,
            ObservedDodgeRate = observedDodge,
            DamageKind = archetype.DamageKind,
            MeasuredDamage = measured,
            Fights = fights,
            MeasuredMana = MeasuredClassMana.Find(classData, lvl, rank, enhSig),
            Skills = skills,
            SkillTargetKinds = Enumerable.Range(0, 6)
                .Select(i => skillSource?.Skills.FirstOrDefault(s => s.Slot == i)?.TargetType ?? "")
                .ToArray(),
            SkillPowers = Enumerable.Range(0, 6)
                .Select(i => skillSource?.Skills.FirstOrDefault(s => s.Slot == i) is { } s ? (s.Type ?? "", s.DamageSource ?? "") : ("", ""))
                .ToArray(),
            MagicClass = magic,
            Attributes = plainStats == null ? null : AttributeBuff.Of(plainPower,
                MeasuredClassDamage.DamagePower.Of(weaponEnhLvl, ap, sp, gearBoosts.DamageAllMultiplier), plain, derived, critMult / plainCritMult),
            EnhancementSummary = enhSig,
            GearBoosts = gearBoosts,
            UsesCapturedClassData = capturedClass != null,
            CapturedDataFromClone = cloneName,
            ClassData = dataSource,
            CapturedSkillCount = capturedClass?.Skills.Count ?? 0,
            CapturedSamples = capturedClass?.SamplesObserved ?? 0,
            Archetype = archetype,
            ArchetypeBasis = archetypeBasis,
            ObservedCombatMatch = observedMatch?.Description ?? string.Empty
        };
    }

    /// <summary>
    /// SkuaSim's built-in class archetype table, matched by substring in this order. Its numbers (DPS multiplier,
    /// self-heal, passive crit/haste/dodge bonuses, damage reduction) have no captured or wiki source, so the simulator
    /// reports them with <c>Trace.Synthesize("class-archetype:&lt;class&gt;")</c> until the class effect model replaces them.
    /// </summary>
    private static readonly (string[] Keys, ClassArchetype Archetype)[] ArchetypeTable =
    {
        (["yami no ronin"], new(AqwStatModel.DodgeMelee, ClassDamageKind.Physical, 2.55, 0.06, 0.10, 0.25, 0.20, 0.55, 0.10)),
        (["chrono assassin", "horc evader", "great thief"], new(AqwStatModel.DodgeMelee, ClassDamageKind.Physical, 2.00, 0.08, 0.12, 0.20, 0.25, 0.48, 0.10)),
        (["void highlord"], new(AqwStatModel.TankMelee, ClassDamageKind.Physical, 3.20, 0.35, 0.18, 0.45, 0.25, 0.08, 0.45)),
        (["chaos avenger", "verus doomknight"], new(AqwStatModel.TankMelee, ClassDamageKind.Physical, 3.10, 0.30, 0.16, 0.40, 0.20, 0.05, 0.40)),
        (["legion revenant"], new(AqwStatModel.OffensiveCaster, ClassDamageKind.Magic, 2.95, 0.32, 0.15, 0.35, 0.25, 0.12, 0.30)),
        (["archmage"], new(AqwStatModel.OffensiveCaster, ClassDamageKind.Magic, 3.30, 0.22, 0.15, 0.40, 0.25, 0.12, 0.25)),
        (["archpaladin", "paladin"], new(AqwStatModel.TankMelee, ClassDamageKind.Hybrid, 1.95, 0.48, 0.12, 0.20, 0.12, 0.06, 0.42)),
        (["lord of order"], new(AqwStatModel.DefensiveCaster, ClassDamageKind.Hybrid, 1.65, 0.50, 0.15, 0.25, 0.20, 0.10, 0.35)),
        (["stonecrusher"], new(AqwStatModel.PowerCaster, ClassDamageKind.Magic, 2.15, 0.40, 0.18, 0.35, 0.22, 0.08, 0.25)),
        (["lightcaster"], new(AqwStatModel.PowerCaster, ClassDamageKind.Magic, 2.65, 0.35, 0.15, 0.25, 0.22, 0.10, 0.20)),
        (["blaze binder", "pyromancer", "shaman"], new(AqwStatModel.OffensiveCaster, ClassDamageKind.Magic, 1.80, 0.16, 0.10, 0.15, 0.12, 0.06, 0.15)),
        (["scarlet sorceress", "blood sorceress", "vampire lord"], new(AqwStatModel.FullHybrid, ClassDamageKind.Magic, 1.85, 0.32, 0.10, 0.20, 0.15, 0.08, 0.18)),
        (["archfiend", "master ranger", "eternal inversionist"], new(AqwStatModel.LuckHybrid, ClassDamageKind.Hybrid, 2.05, 0.14, 0.15, 0.30, 0.18, 0.12, 0.12)),
        (["oracle"], new(AqwStatModel.DefensiveCaster, ClassDamageKind.Magic, 1.05, 0.42, 0.08, 0.10, 0.08, 0.12, 0.25)),
        (["healer", "acolyte", "bard"], new(AqwStatModel.DefensiveCaster, ClassDamageKind.Magic, 0.90, 0.48, 0.05, 0.05, 0.06, 0.05, 0.15)),
        (["rogue", "ninja", "pirate", "assassin", "swordmaster"], new(AqwStatModel.DodgeMelee, ClassDamageKind.Physical, 1.05, 0.00, 0.08, 0.15, 0.15, 0.26, 0.05)),
        // The necromancer shared the caster row with a 0.22 self-heal (any name with "necromancer" got it): same values.
        (["necromancer"], new(AqwStatModel.OffensiveCaster, ClassDamageKind.Magic, 1.00, 0.22, 0.05, 0.10, 0.06, 0.05, 0.10)),
        (["mage", "sorcerer", "dark caster"], new(AqwStatModel.OffensiveCaster, ClassDamageKind.Magic, 1.00, 0.00, 0.05, 0.10, 0.06, 0.05, 0.10)),
        (["warrior", "knight", "berserker", "dragonslayer"], new(AqwStatModel.PowerMelee, ClassDamageKind.Physical, 1.00, 0.05, 0.06, 0.10, 0.06, 0.05, 0.18)),
        (["no class"], new(AqwStatModel.FullHybrid, ClassDamageKind.Physical, 0.55, 0.00, 0.00, 0.00, 0.00, 0.00, 0.00)),
    };

    public static ClassArchetype ResolveArchetype(string className, CapturedClassProfile? captured) =>
        ResolveArchetype(className, captured, out _);

    /// <summary>
    /// The class archetype and, in <paramref name="basis"/>, how it was chosen: the matched table key, the stat model the
    /// collector inferred, or the generic default. Every path uses invented multipliers; only that stat model is captured.
    /// </summary>
    public static ClassArchetype ResolveArchetype(string className, CapturedClassProfile? captured, out string basis)
    {
        var n = className.Trim().ToLowerInvariant();

        foreach (var (keys, archetype) in ArchetypeTable)
            foreach (var key in keys)
                if (n.Contains(key, StringComparison.Ordinal))
                {
                    basis = $"table row \"{key}\"";
                    return archetype;
                }

        // If unknown class name, infer from Collector's captured stat model / skill hints
        if (captured != null)
        {
            var hasHeal = captured.Skills.Any(s => s.IsHealHint) || captured.Combat.HealEvents > 0;
            var model = captured.InferredStatModel switch
            {
                "Offensive Caster" => AqwStatModel.OffensiveCaster,
                "Power Caster" => AqwStatModel.PowerCaster,
                "Defensive Caster" => AqwStatModel.DefensiveCaster,
                "Dodge Melee" => AqwStatModel.DodgeMelee,
                "Tank Melee" => AqwStatModel.TankMelee,
                "Power Melee" => AqwStatModel.PowerMelee,
                "Luck Hybrid" => AqwStatModel.LuckHybrid,
                _ => AqwStatModel.FullHybrid
            };
            var kind = model is AqwStatModel.OffensiveCaster or AqwStatModel.PowerCaster or AqwStatModel.DefensiveCaster
                ? ClassDamageKind.Magic
                : model is AqwStatModel.FullHybrid or AqwStatModel.LuckHybrid
                    ? ClassDamageKind.Hybrid
                    : ClassDamageKind.Physical;
            basis = $"collector stat model \"{captured.InferredStatModel}\" with generic multipliers";
            return new(model, kind, 1.25, hasHeal ? 0.25 : 0.05, 0.06, 0.15, 0.08, model == AqwStatModel.DodgeMelee ? 0.28 : 0.06, 0.12);
        }

        basis = "generic default (no table row, not captured)";
        return new(AqwStatModel.PowerMelee, ClassDamageKind.Physical, 1.15, 0.05, 0.05, 0.10, 0.05, 0.05, 0.10);
    }

    /// <summary>The range Skua's InfiniteRange option writes into every skill slot (skua.swf api/Combat.as infiniteRange()).</summary>
    public const int SkuaInfiniteRange = 20000;

    /// <summary>
    /// Whether a stored skill range is a game value: schema v7 stores 0 for "unknown", and older data holds Skua's own
    /// <see cref="SkuaInfiniteRange"/> where the real range was never seen.
    /// </summary>
    public static bool IsKnownSkillRange(int range) => range > 0 && range != SkuaInfiniteRange;

    /// <summary>SkuaSim's own range for a skill whose real range is unknown (no source): callers must report it.</summary>
    public static int InventedSkillRange(ClassArchetype? archetype) =>
        archetype?.DamageKind == ClassDamageKind.Magic ? 800 : 300;

    /// <summary>
    /// Single-target DPS when every skill is used as soon as it is ready (the fight itself uses the rotation): each slot at its
    /// cooldown, the non-auto skills together at most one per global cooldown.
    /// </summary>
    private static double ExpectedDps(MeasuredClassDamage measured, IReadOnlyList<SkillInfo> skills, double hasteCoefficient)
    {
        var gcd = SimWorld.BaseGlobalCooldownMs * hasteCoefficient;
        double autoDps = 0, skillDps = 0, skillRate = 0;
        for (var i = 0; i < measured.BySlot.Count && i < skills.Count; i++)
        {
            if (measured.BySlot[i] is not { } slot || skills[i].Locked || !skills[i].IsOk)
                continue;
            var auto = i == 0 && skills[0].Auto;
            var perSecond = 1000.0 / Math.Max(100, auto ? measured.AutoIntervalMs ?? skills[i].Cooldown * hasteCoefficient : Math.Max(gcd, skills[i].Cooldown * hasteCoefficient));
            var dps = (slot.Expected > 0 ? slot.Expected + measured.ExtraPerHit * (1 - slot.AvoidChance) : 0) * perSecond;
            if (auto)
                autoDps += dps;
            else
            {
                skillDps += dps;
                skillRate += perSecond;
            }
        }
        var limit = 1000.0 / Math.Max(100, gcd);
        return autoDps + (skillRate > limit ? skillDps * limit / skillRate : skillDps);
    }

    private static List<SkillInfo> BuildSkills(
        string className,
        int rank,
        ClassArchetype archetype,
        CapturedClassProfile? captured)
    {
        if (captured is { Skills.Count: > 0 })
        {
            var list = new List<SkillInfo>(6);
            for (var i = 0; i < 6; i++)
            {
                var c = captured.Skills.FirstOrDefault(s => s.Slot == i);
                if (c != null)
                {
                    list.Add(new SkillInfo
                    {
                        ID = c.SkillID > 0 ? c.SkillID : i + 1,
                        ActID = c.ActID > 0 ? c.ActID : i + 1,
                        Name = c.Name,
                        Description = c.Description,
                        Icon = c.Icon,
                        Type = c.Type,
                        Damage = c.Damage,
                        Cooldown = c.CooldownMs > 0 ? c.CooldownMs : (i == 0 ? 2000 : 3000 + i * 1500),
                        MP = c.MpCost,
                        Range = IsKnownSkillRange(c.Range) ? c.Range : 0, // 0 = unknown (SimWorld.SkillsForScripts)
                        MinTargets = c.MinTargets,
                        MaxTargets = c.MaxTargets,
                        // As captured (the packet's "auto"): a non-automatic slot 0 only fires when the rotation uses it.
                        Auto = c.Auto,
                        IsOk = SkillUnlocked(i, rank),
                        Locked = !SkillUnlocked(i, rank)
                    });
                }
                else
                {
                    list.Add(DefaultSkillSlot(i, className, rank, archetype));
                }
            }
            return list;
        }

        return Enumerable.Range(0, 6)
            .Select(i => DefaultSkillSlot(i, className, rank, archetype))
            .ToList();
    }

    /// <summary>
    /// The class rank that unlocks each slot. Captured: no class used slot 2 below rank 2, slot 3 below rank 3 or slot 4 below
    /// rank 5, and the server's "isOK" flags agree; slot 5 (the potion) never depends on the rank.
    /// </summary>
    internal static bool SkillUnlocked(int slot, int rank) => slot switch
    {
        2 => rank >= 2,
        3 => rank >= 3,
        4 => rank >= 5,
        _ => true
    };

    private static SkillInfo DefaultSkillSlot(int slot, string className, int rank, ClassArchetype archetype)
    {
        var unlocked = SkillUnlocked(slot, rank);

        var typ = archetype.DamageKind == ClassDamageKind.Magic ? "m" : "p";
        var (name, dmg, cd, mp) = slot switch
        {
            0 => ("Auto attack", 1.0, 2000, 0),
            1 => ($"{className} Strike", 1.4, 3000, 10),
            2 => (archetype.SelfHealCoefficient >= 0.30 ? "Mend / Sustain" : $"{className} Blast", archetype.SelfHealCoefficient >= 0.30 ? -1.0 : 1.35, 6000, 15),
            3 => ($"{className} Focus", 1.6, 8000, 20),
            4 => ($"{className} Surge", 2.2, 12000, 30),
            _ => ("Potion", 0.0, 30000, 0)
        };

        return new SkillInfo
        {
            ID = slot + 1,
            ActID = slot + 1,
            Name = name,
            Description = "",
            Auto = slot == 0,
            Type = slot == 2 && archetype.SelfHealCoefficient >= 0.30 ? "h" : typ,
            Damage = dmg,
            Cooldown = cd,
            MP = mp,
            Range = 0, // unknown (SimWorld.SkillsForScripts)
            MinTargets = 1,
            MaxTargets = archetype.DamageKind == ClassDamageKind.Magic ? 3 : 1,
            IsOk = unlocked,
            Locked = !unlocked
        };
    }

    private static readonly string[] AllAqwRaces = { "Undead", "Chaos", "Dragonkin", "Human", "Elemental", "Drakath", "Orc" };

    /// <summary>
    /// Converts a user-friendly scenario slot boost into the exact AQW item Meta string
    /// (compatible with CoreBots.GetBoostFloat / CoreAdvanced.HasMinimalBoost).
    /// </summary>
    public static string BuildBoostMeta(string? boostType, int percent)
    {
        if (string.IsNullOrWhiteSpace(boostType) ||
            boostType.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            percent <= 0)
        {
            return string.Empty;
        }

        var factor = (1.0 + percent / 100.0).ToString("0.##", CultureInfo.InvariantCulture);
        var key = boostType.Trim();

        if (key.Equals("AllResources", StringComparison.OrdinalIgnoreCase))
            return $"exp:{factor},cp:{factor},gold:{factor},rep:{factor}";

        if (key.Equals("AllRaces", StringComparison.OrdinalIgnoreCase))
            return string.Join(",", AllAqwRaces.Select(r => $"{r}:{factor}"));

        return $"{key}:{factor}";
    }

    /// <summary>
    /// Parses AQW item Meta tags across all equipped items using AQW's non-stacking rule
    /// (highest boost per boost type wins; dmgAll multiplies with matching race boost).
    /// </summary>
    public static GearBoostProfile EvaluateGearBoosts(IEnumerable<InventoryItem> equippedItems)
    {
        double dmgAll = 1.0, exp = 1.0, cp = 1.0, gold = 1.0, rep = 1.0;
        var raceMults = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in equippedItems)
        {
            if (item == null || !item.Equipped || string.IsNullOrWhiteSpace(item.Meta))
                continue;

            var parts = item.Meta.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var part in parts)
            {
                var sep = part.IndexOf(':');
                if (sep <= 0 || sep >= part.Length - 1)
                    continue;

                var tag = part[..sep].Trim();
                if (!double.TryParse(part[(sep + 1)..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || val <= 1.0)
                    continue;

                if (tag.Equals("dmgAll", StringComparison.OrdinalIgnoreCase))
                    dmgAll = Math.Max(dmgAll, val);
                else if (tag.Equals("exp", StringComparison.OrdinalIgnoreCase))
                    exp = Math.Max(exp, val);
                else if (tag.Equals("cp", StringComparison.OrdinalIgnoreCase))
                    cp = Math.Max(cp, val);
                else if (tag.Equals("gold", StringComparison.OrdinalIgnoreCase))
                    gold = Math.Max(gold, val);
                else if (tag.Equals("rep", StringComparison.OrdinalIgnoreCase))
                    rep = Math.Max(rep, val);
                else if (AllAqwRaces.Any(r => r.Equals(tag, StringComparison.OrdinalIgnoreCase)))
                    raceMults[tag] = Math.Max(raceMults.GetValueOrDefault(tag, 1.0), val);
            }
        }

        return new GearBoostProfile
        {
            DamageAllMultiplier = dmgAll,
            XpMultiplier = exp,
            ClassPointsMultiplier = cp,
            GoldMultiplier = gold,
            RepMultiplier = rep,
            RaceDamageMultipliers = raceMults
        };
    }

    /// <summary>
    /// Selects sensible default starting enhancement patterns &amp; weapon proc from the scenario's
    /// unlocked Awe/Forge checklists for a given class archetype so starting stats match real AQW loadouts.
    /// </summary>
    public static (int BasePattern, int WeaponPattern, int WeaponProcId, int HelmPattern, int CapePattern)
        PickStartingEnhancementsForClass(string? className, GameDataCatalog catalog, EnhancementsSetup? enhSetup)
    {
        var archetype = ResolveArchetype(string.IsNullOrWhiteSpace(className) ? "Warrior" : className, catalog.FindClassProfile(className));
        var isCaster = archetype.DamageKind == ClassDamageKind.Magic ||
                       archetype.StatModel is AqwStatModel.OffensiveCaster or AqwStatModel.PowerCaster or AqwStatModel.DefensiveCaster;
        var basePat = isCaster ? 6 : 9; // Wizard for casters, Lucky for melee/hybrid

        if (enhSetup == null || (enhSetup.UnlockedAwe.Count == 0 && enhSetup.UnlockedForge.Count == 0))
            return (basePat, basePat, 0, basePat, basePat);

        var unlockedForge = new HashSet<string>(enhSetup.UnlockedForge, StringComparer.OrdinalIgnoreCase);
        var unlockedAwe = new HashSet<string>(enhSetup.UnlockedAwe, StringComparer.OrdinalIgnoreCase);

        // Best weapon proc (Forge > Awe)
        int weaponPat = basePat;
        int procId = 0;
        string[] weaponPriority = isCaster
            ? new[] { "Elysium", "Valiance", "Arcana's Concerto", "Acheron", "Dauntless", "Ravenous", "Praxis", "Smite", "Lacerate", "Forge (Weapon)" }
            : new[] { "Ravenous", "Dauntless", "Valiance", "Praxis", "Arcana's Concerto", "Smite", "Lacerate", "Elysium", "Acheron", "Forge (Weapon)" };

        foreach (var wName in weaponPriority)
        {
            if (unlockedForge.Contains(wName) && EnhancementUnlockCatalog.Find(wName) is { } info)
            {
                weaponPat = info.PatternId;
                procId = info.ProcId;
                break;
            }
        }
        if (procId == 0)
        {
            foreach (var aName in new[] { "Spiral Carve", "Awe Blast", "Health Vamp", "Mana Vamp", "Powerword Die" })
            {
                if (unlockedAwe.Contains(aName) && EnhancementUnlockCatalog.Find(aName) is { } info)
                {
                    weaponPat = basePat;
                    procId = info.ProcId;
                    break;
                }
            }
        }

        // Best helm
        int helmPat = basePat;
        string[] helmPriority = isCaster
            ? new[] { "Pneuma", "Examen", "Forge (Helm)", "Vim", "Anima", "Hearty" }
            : archetype.StatModel == AqwStatModel.DodgeMelee
                ? new[] { "Vim", "Anima", "Forge (Helm)", "Examen", "Pneuma", "Hearty" }
                : new[] { "Anima", "Vim", "Forge (Helm)", "Hearty", "Examen", "Pneuma" };

        foreach (var hName in helmPriority)
        {
            if (unlockedForge.Contains(hName) && EnhancementUnlockCatalog.Find(hName) is { } info)
            {
                helmPat = info.PatternId;
                break;
            }
        }

        // Best cape
        int capePat = basePat;
        string[] capePriority = new[] { "Vainglory", "Lament", "Penitence", "Avarice", "Absolution", "Forge (Cape)" };
        foreach (var cName in capePriority)
        {
            if (unlockedForge.Contains(cName) && EnhancementUnlockCatalog.Find(cName) is { } info)
            {
                capePat = info.PatternId;
                break;
            }
        }

        return (basePat, weaponPat, procId, helmPat, capePat);
    }

    /// <summary>
    /// Builds a preview CombatProfile directly from a Scenario + GameDataCatalog for live UI display
    /// before starting a run (matches what SimWorld.InitializeFromScenario equips at t=0).
    /// </summary>
    public static ComputedCombatProfile PreviewScenarioProfile(Scenario scenario, GameDataCatalog catalog, ClassCategoryIndex? categoryIndex = null)
    {
        var level = Math.Clamp(scenario.Player.Level, 1, 100);
        var className = string.IsNullOrWhiteSpace(scenario.Player.Class) ? "Warrior" : scenario.Player.Class.Trim();
        var rank = Math.Clamp(scenario.Player.ClassRank, 1, 10);

        var hasEnhUnlocks = scenario.Enhancements.UnlockedAwe.Count > 0 || scenario.Enhancements.UnlockedForge.Count > 0;
        var hasGearBoosts = scenario.Boosts.EquipmentBoosts.Any(b => !string.IsNullOrEmpty(AqwBoostGearCatalog.ResolveMeta(b)));
        var (basePat, weapPat, procId, helmPat, capePat) = PickStartingEnhancementsForClass(className, catalog, scenario.Enhancements);

        var equipped = new List<InventoryItem>();
        // Include explicit equipped items from scenario.Inventory first
        foreach (var it in scenario.Inventory.Where(i => i.Equipped))
        {
            equipped.Add(new InventoryItem
            {
                Name = it.Name ?? "Item",
                CategoryString = string.IsNullOrWhiteSpace(it.Category) ? "Item" : it.Category,
                Equipped = true,
                EnhancementPatternID = it.EnhancementPatternID ?? 0,
                EnhancementLevel = it.EnhancementLevel ?? 0,
                ProcID = it.ProcID ?? 0
            });
        }

        var enhLvl = hasEnhUnlocks ? level : (level >= 10 && equipped.Count == 0 ? level : 0);

        void EnsureSlot(string slot, string category, int patId, int proc)
        {
            var group = SimWorld.EquipGroup(category);
            var existing = equipped.FirstOrDefault(i => SimWorld.EquipGroup(i.CategoryString) == group);
            var slotBoost = scenario.Boosts.EquipmentBoosts.FirstOrDefault(b => b.Slot.Equals(slot, StringComparison.OrdinalIgnoreCase));
            var meta = slotBoost != null ? AqwBoostGearCatalog.ResolveMeta(slotBoost) : "";
            var resolvedName = slot == "Class"
                ? className
                : (slotBoost != null ? AqwBoostGearCatalog.ResolveItemName(slotBoost) : $"Simulated {slot}");
            var resolvedCat = slotBoost != null ? AqwBoostGearCatalog.ResolveCategory(slotBoost, category) : category;

            if (existing == null && (hasEnhUnlocks || !string.IsNullOrEmpty(meta) || slot == "Class"))
            {
                existing = new InventoryItem
                {
                    Name = resolvedName,
                    CategoryString = resolvedCat,
                    ItemGroup = slot == "Weapon" ? "Weapon" : "None",
                    Equipped = true,
                    EnhancementPatternID = enhLvl > 0 ? patId : 0,
                    EnhancementLevel = enhLvl,
                    ProcID = proc,
                    Meta = meta
                };
                equipped.Add(existing);
            }
            else if (existing != null && !string.IsNullOrEmpty(meta) && string.IsNullOrEmpty(existing.Meta))
            {
                existing.Meta = meta;
            }
        }

        EnsureSlot("Class", "Class", basePat, 0);
        if (hasEnhUnlocks || hasGearBoosts)
        {
            EnsureSlot("Weapon", "Sword", weapPat, procId);
            EnsureSlot("Armor", "Armor", 0, 0);
            EnsureSlot("Helm", "Helm", helmPat, 0);
            EnsureSlot("Cape", "Cape", capePat, 0);
            EnsureSlot("Pet", "Pet", 0, 0);
        }

        return ComputeProfile(level, className, rank, equipped, catalog, categoryIndex);
    }

    public static ScenarioStatsPreview PreviewScenarioStats(Scenario scenario, GameDataCatalog catalog, ClassCategoryIndex? categoryIndex = null)
    {
        var profile = PreviewScenarioProfile(scenario, catalog, categoryIndex);
        return new ScenarioStatsPreview
        {
            ComputedMaxHealth = profile.ComputedMaxHealth,
            EffectiveDps = profile.EffectiveDps,
            CriticalChance = profile.Stats.CriticalChance,
            CriticalMultiplier = profile.Stats.CriticalMultiplier,
            Haste = profile.Stats.Haste,
            EvasionChance = profile.Stats.EvasionChance,
            StatModel = profile.StatModel.ToString(),
            UsesCapturedClassData = profile.UsesCapturedClassData,
            CapturedSkillCount = profile.CapturedSkillCount,
            CapturedSamples = profile.CapturedSamples,
            GearBoosts = profile.GearBoosts
        };
    }
}
