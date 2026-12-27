using SkuaSim.Core.Runtime;
using Skua.Core.Models.Items;
using Skua.Core.Models.Players;
using Skua.Core.Models.Shops;
using Skua.Core.Models.Skills;

namespace SkuaSim.Core.World;

public sealed partial class SimWorld
{
    public ComputedCombatProfile CombatProfile { get; private set; } = null!;
    public PlayerStats Stats => CombatProfile.Stats;
    /// <summary>The equipped class's skills; a <c>Range</c> of 0 means unknown (scripts read <see cref="SkillsForScripts"/>).</summary>
    public SkillInfo[] Skills { get; private set; } = Array.Empty<SkillInfo>();

    /// <summary>
    /// The skills as <c>Bot.Player.Skills</c> shows them (fresh copies, like Skua's). Skua's InfiniteRange option writes
    /// 20000 into every slot; with it off each skill has its captured range, and an unknown one gets an invented range that
    /// the run reports.
    /// </summary>
    public SkillInfo[] SkillsForScripts()
    {
        lock (Sync)
        {
            var infinite = _ctx.GetBotOption("InfiniteRange", true);
            var shown = Skills.Select(s => new SkillInfo
            {
                ID = s.ID, ActID = s.ActID, Damage = s.Damage, Icon = s.Icon, Auto = s.Auto, Name = s.Name,
                Description = s.Description, MP = s.MP, IsOk = s.IsOk, _Anim = s._Anim, Type = s.Type,
                MinTargets = s.MinTargets, MaxTargets = s.MaxTargets, Cooldown = s.Cooldown, Locked = s.Locked, LastUse = s.LastUse,
                Range = infinite ? StatEngine.SkuaInfiniteRange : s.Range
            }).ToArray();
            if (infinite)
                return shown;

            var unknown = shown.Where(s => !StatEngine.IsKnownSkillRange(s.Range)).ToList();
            if (unknown.Count > 0)
            {
                var invented = StatEngine.InventedSkillRange(CombatProfile.Archetype);
                foreach (var skill in unknown)
                    skill.Range = invented;
                var className = CurrentClass?.Name ?? _ctx.Scenario.Player.Class ?? "Warrior";
                Trace.Synthesize($"skill-range:{className.ToLowerInvariant()}",
                    $"The script reads the skills of '{className}' with InfiniteRange off, but the range of {string.Join(", ", unknown.Select(s => $"'{s.Name}'"))} " +
                    $"was never captured: {invented} is SkuaSim's own value.");
            }
            return shown;
        }
    }

    public long PlayerAttacks { get; private set; }
    public long PlayerCrits { get; private set; }
    public long PlayerAttacksTaken { get; private set; }
    public long PlayerDamageTaken { get; private set; }
    /// <summary>Avoided monster attacks: dodges of the character and misses of the monster, counted together as the Collector does.</summary>
    public long PlayerDodges { get; private set; }
    public long TotalDamageDealt { get; private set; }
    public long TotalHealingDone { get; private set; }

    public bool XpBoostActive { get; set; }
    public bool ClassBoostActive { get; set; }
    public bool GoldBoostActive { get; set; }
    public bool RepBoostActive { get; set; }
    public bool ServerBoostActive { get; set; }
    public int ClassPoints { get; private set; }

    /// <summary>Total class points of the equipped class as AQW shows them (<c>objData.iCP</c>): at least the rank's threshold.</summary>
    public int TotalClassPoints
    {
        get { lock (Sync) return Math.Max(ClassPoints, ClassRankThresholds[Math.Clamp(ClassRank, 1, 10)]); }
    }

    // Boosts add up (see RewardBoosts): highest gear bonus of the type + consumable +100 % + server +100 %.
    public double EffectiveXpMultiplier =>
        RewardBoosts.Combine(CombatProfile?.GearBoosts.XpMultiplier ?? 1.0, XpBoostActive, ServerBoostActive || CalendarBoosts.Xp);
    public double EffectiveClassPointsMultiplier =>
        RewardBoosts.Combine(CombatProfile?.GearBoosts.ClassPointsMultiplier ?? 1.0, ClassBoostActive, ServerBoostActive || CalendarBoosts.ClassPoints);
    public double EffectiveGoldMultiplier =>
        RewardBoosts.Combine(CombatProfile?.GearBoosts.GoldMultiplier ?? 1.0, GoldBoostActive, ServerBoostActive || CalendarBoosts.Gold);
    public double EffectiveRepMultiplier =>
        RewardBoosts.Combine(CombatProfile?.GearBoosts.RepMultiplier ?? 1.0, RepBoostActive, ServerBoostActive || CalendarBoosts.Rep);

    // ---------------------------------------------------------------- AE calendar server boosts

    private Data.ServerBoostState _calendarBoosts;
    private long _calendarValidUntilMs = long.MinValue;
    private bool _calendarCoverageWarned;

    /// <summary>Server-wide boosts the AE calendar lists for the current virtual time (none when not enabled).</summary>
    public Data.ServerBoostState CalendarBoosts
    {
        get
        {
            var cal = _ctx.Calendar;
            if (cal == null)
                return default;
            if (Now < _calendarValidUntilMs)
                return _calendarBoosts;

            var nowUtc = _ctx.Clock.Now;
            var previous = _calendarBoosts;
            _calendarBoosts = cal.ServerBoostsAt(nowUtc);
            var next = cal.NextChangeAfter(nowUtc);
            _calendarValidUntilMs = next is { } n ? (long)Math.Ceiling((n - _ctx.Clock.Epoch).TotalMilliseconds) : long.MaxValue;

            if (!cal.Covers(nowUtc) && !_calendarCoverageWarned)
            {
                _calendarCoverageWarned = true;
                Trace.Warn($"AE calendar has no data for {Data.AeCalendar.ToEastern(nowUtc):yyyy-MM-dd} (server time): no calendar boosts are applied outside its coverage. Update it with 'skuasim calendar-update'.");
            }
            if (_calendarBoosts != previous || !_calendarLogged)
            {
                _calendarLogged = true;
                var titles = string.Join(", ", cal.ActiveAt(nowUtc).Where(e => e.Kind == Data.AeCalendarKinds.ServerBoost).Select(e => e.Title));
                Trace.World($"AE calendar server boosts at {Data.AeCalendar.ToEastern(nowUtc):yyyy-MM-dd HH:mm} server time: {_calendarBoosts}{(titles.Length > 0 ? $" ({titles})" : "")}.");
                CalendarBoostLog.Add($"{Data.AeCalendar.ToEastern(nowUtc):yyyy-MM-dd HH:mm} ET: {_calendarBoosts}{(titles.Length > 0 ? $" ({titles})" : "")}");
            }
            return _calendarBoosts;
        }
    }

    private bool _calendarLogged;

    /// <summary>Calendar boost changes seen during the run (for the report).</summary>
    public List<string> CalendarBoostLog { get; } = new();

    internal static string InferDefaultItemGroup(string? category) =>
        EquipGroup(category) == "weapon" ? "Weapon" : "None";

    public void RecalculateStats(bool healToFullOnIncrease = false)
    {
        var equipped = Inventory.Where(i => i.Equipped).ToList();
        var className = CurrentClass?.Name ?? _ctx.Scenario.Player.Class ?? "Warrior";
        CombatProfile = StatEngine.ComputeProfile(Level, className, Math.Max(1, ClassRank), equipped, _ctx.Catalog, _ctx.ClassCategories, _ctx.ClassCatalog, _attributePercent);
        Skills = CombatProfile.Skills.ToArray();
        ShowItemSlot();
        RefreshClassPassives();
        NoteHeldDebuffs();
        ReportInventedArchetype(className, CombatProfile);
        NoteClassBasis(className);
        if (CombatProfile.CapturedDataFromClone is { } cloneName)
            Trace.Synthesize($"class-clone-data:{className.Trim().ToLowerInvariant()}",
                $"Class '{className.Trim()}' has {(CombatProfile.ClassData is { FromSampler: true } ? "no usable class sampler data" : "no captured skill damage")} of its own: it uses the captured damage, mana and sustain of its wiki clone '{cloneName}' (same skills per the AQW Wiki), scaled to this character's gear.");
        if (_scenarioInitialized)
        {
            ReportStatModel(className, CombatProfile);
            ReportClassData(className, CombatProfile);
        }

        if (!_ctx.Scenario.Player.MaxHealth.HasValue)
        {
            var oldMax = MaxHealth;
            MaxHealth = Math.Max(100, CombatProfile.ComputedMaxHealth);
            if (Alive)
            {
                if (healToFullOnIncrease && MaxHealth > oldMax)
                    Health = MaxHealth;
                else
                    Health = Math.Min(MaxHealth, Math.Max(1, Health));
            }
        }
    }

    /// <summary>One line per class and source: whether its damage comes from the class sampler or from group data (for the report). Real data both, so never <c>Trace.Synthesize</c>.</summary>
    public List<(string Class, ClassDataSource Source)> ClassDataLog { get; } = new();

    private void ReportClassData(string className, ComputedCombatProfile profile)
    {
        if (MeasuredDamage == null || profile.ClassData is not { } source)
            return;
        var name = profile.CapturedDataFromClone is { } clone ? $"{className.Trim()} (clone data of {clone})" : className.Trim();
        if (ClassDataLog.Any(l => l.Class == name && l.Source.Description == source.Description))
            return;
        ClassDataLog.Add((name, source));
        Trace.World($"Class {name}: {source.Description}.");
    }

    /// <summary>
    /// The class archetype (DPS multiplier, self-heal, passive bonuses, damage reduction) is SkuaSim's own table, not
    /// captured data: report it once per class. Captured skill damage (<see cref="MeasuredClassDamage"/>) replaces the DPS; without
    /// it a matching collected combat profile only blends 30 % of the DPS, and a scenario damagePerSecond only replaces the DPS, so the report says which applies.
    /// </summary>
    private void ReportInventedArchetype(string className, ComputedCombatProfile profile)
    {
        if (profile.Archetype is not { } a)
            return;
        var name = className.Trim();
        if (MeasuredDamage is { } measured)
        {
            var gaps = Enumerable.Range(0, Math.Min(5, profile.Skills.Count))
                .Where(i => !profile.Skills[i].Locked && measured.BySlot[i] is not { Measured: true }).ToList();
            Trace.Synthesize($"class-archetype:{name.ToLowerInvariant()}",
                $"Class '{name}' deals its captured skill damage ({measured.Basis}) and heals as captured" +
                (measured.Sustain.Heals ? "" : " (it was never seen healing itself)") + ". " +
                (measured.Sustain.UnknownCosts.Count == 0 ? "" :
                    $"The text of skill(s) {string.Join(", ", measured.Sustain.UnknownCosts)} names an HP cost that has no size, applies only in some state or was never seen in the captured HP: not simulated. ") +
                (profile.ReductionIncludesPassives
                    ? "Its damage reduction was captured."
                    : "Its damage reduction was not captured: only its passives in the class catalog count.") + (gaps.Count == 0 ? "" :
                    $" Skill(s) {string.Join(", ", gaps)} were not captured: their damage is estimated from their coefficient."));
            return;
        }
        var dps = _ctx.Scenario.Player.DamagePerSecond.HasValue
            ? "the scenario's damagePerSecond replaces the DPS, the other values still apply"
            : profile.ObservedCombatMatch.Length > 0
                ? $"the DPS is blended 30 % with collected damage ({profile.ObservedCombatMatch})"
                : "no collected damage replaces it";
        Trace.Synthesize($"class-archetype:{name.ToLowerInvariant()}",
            $"Class '{name}' uses SkuaSim's invented archetype ({profile.ArchetypeBasis}): {a.DamageKind} damage, DPS multiplier " +
            $"{a.BaseDpsMultiplier.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}x, self-heal and damage " +
            $"reduction have no source; {dps}. The skill hit is not derived from wDPS yet (open: skill hit vs wDPS, dsrc codes).");
    }

    /// <summary>Set when the scenario has been applied; the stat model is reported from then on (not for the constructor's placeholder profile).</summary>
    private bool _scenarioInitialized;

    private readonly HashSet<string> _statModelReported = new(StringComparer.Ordinal);
    private readonly HashSet<string> _weaponRangeReported = new(StringComparer.Ordinal);

    /// <summary>
    /// Reports once per class where its category came from (a synthesized category when only the archetype table gave
    /// one) and the client stat model's result; and once per weapon an unknown damage range.
    /// </summary>
    private void ReportStatModel(string className, ComputedCombatProfile profile)
    {
        var name = className.Trim();
        if (profile.Category is { } c && _statModelReported.Add(name.ToLowerInvariant()))
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var d = profile.Derived;
            var stats = d == null ? "" :
                string.Create(ci, $" Level {Level}: AP {d.AttackPower}, SP {d.SpellPower}, crit {d.Crit:0.###}, crit multiplier {d.CritMultiplier:0.###}, " +
                    $"haste {d.Haste:0.###} (raw), dodge {d.Dodge:0.###}, hit {d.Hit:0.###}, magic out {d.MagicOut:0.###}, wDPS {profile.WeaponDps}, mDPS {profile.MagicDps}.");
            if (profile.ObservedCritRate is not null || profile.ObservedDodgeRate is not null)
                stats += string.Create(ci, $" Collected ({profile.ObservedCombatMatch}), not blended: crit rate {profile.ObservedCritRate?.ToString("0.###", ci) ?? "n/a"} " +
                    $"vs model {profile.Stats.CriticalChance:0.###}, dodge rate {profile.ObservedDodgeRate?.ToString("0.###", ci) ?? "n/a"} " +
                    $"vs model {profile.Derived?.Dodge:0.###} (collected rates include auras).");
            var text = $"Class '{name}' uses the client stat model (applyCoreStatRatings) with category {c.Category} " +
                       $"\"{CoreStatRatings.StatModelName(c.Category)}\" from {c.Basis}.{stats}";
            if (c.IsSynthesized)
                Trace.Synthesize($"class-category:{name.ToLowerInvariant()}",
                    text + " No sClassCat, captured innate stats or AQW Wiki Stat Model was found for this class.");
            else
                Trace.World(text);
        }

        var weapon = profile.WeaponName ?? "(no weapon)";
        if (profile.WeaponRangePercent == null && _weaponRangeReported.Add(weapon.ToLowerInvariant()))
            Trace.Synthesize($"weapon-range:{weapon.ToLowerInvariant()}",
                $"Weapon '{weapon}' has no captured iRng (damage range): hits roll uniformly within ±{FallbackWeaponRangePercent} % of their middle, SkuaSim's old spread.");
    }

    private readonly HashSet<string> _displayCapReported = new(StringComparer.Ordinal);

    /// <summary>
    /// The client caps all-out damage (<c>$cao ≤ 0.1</c>) only in its stats panel (statsPanel.fixValues); whether the server clamps
    /// it is unknown (MECHANICS_RESEARCH.md §1.6, Q5). The same cap of the damage taken is real
    /// (<see cref="CoreStatRatings.DamageTakenFloor"/>). The simulator does not clamp: it reports once when a multiplier goes past
    /// the displayed cap.
    /// </summary>
    internal void ReportBelowDisplayCap(string key, double multiplier, double displayFloor, string what, string capName)
    {
        if (multiplier > displayFloor || !_displayCapReported.Add(key))
            return;
        Trace.Synthesize($"display-cap:{key}",
            $"The {what} multiplier reached {multiplier.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}, past the " +
            $"client's displayed {capName} cap ({displayFloor.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}). The client applies that cap " +
            "only in its stats panel and whether the server clamps it is unknown: the simulator does not clamp it.");
    }

    /// <summary>Spread used when the weapon's iRng is unknown (the simulator's former ±15 % roll, no source).</summary>
    internal const int FallbackWeaponRangePercent = 15;

    public bool EnhanceItem(int targetItemId, int shopEnhItemId, int shopId)
    {
        lock (Sync)
        {
            var target = Inventory.FirstOrDefault(i => i.ID == targetItemId);
            if (target == null)
            {
                Trace.World($"Enhance failed: item #{targetItemId} is not in inventory.");
                return false;
            }

            // Look up enhancement in CurrentShop, ShopCache, or captured Shops from Catalog
            ShopItem? enhShopItem = null;
            if (CurrentShop?.ID == shopId)
                enhShopItem = CurrentShop.Items.FirstOrDefault(i => i.ID == shopEnhItemId || i.ShopItemID == shopEnhItemId);
            enhShopItem ??= ShopCache.FirstOrDefault(s => s.ID == shopId)?.Items
                .FirstOrDefault(i => i.ID == shopEnhItemId || i.ShopItemID == shopEnhItemId);

            var knownEnhancement = enhShopItem != null;
            int patternId = enhShopItem?.EnhancementPatternID ?? 0;
            int procId = enhShopItem?.ProcID ?? 0;
            int enhLvl = enhShopItem?.Level ?? 0;
            int cost = enhShopItem?.Cost ?? 0;
            bool upgrade = enhShopItem?.Upgrade ?? false;
            string enhName = enhShopItem?.Name ?? $"Enhancement #{shopEnhItemId}";

            if (enhShopItem == null && _ctx.Catalog.Captured.Shops.TryGetValue(shopId, out var capShop))
            {
                var csi = capShop.Items.FirstOrDefault(i => i.ID == shopEnhItemId || i.ShopItemID == shopEnhItemId);
                if (csi != null)
                {
                    knownEnhancement = true;
                    patternId = csi.EnhancementPatternID;
                    procId = csi.ProcID;
                    enhLvl = csi.Level;
                    cost = csi.Cost;
                    upgrade = csi.Upgrade;
                    enhName = csi.Name;
                }
            }

            if (enhShopItem == null && patternId == 0)
            {
                // Fallback inference by standard AQW enhancement shop IDs when shop wasn't captured
                patternId = InferEnhPatternFromShopId(shopId);
                if (patternId <= 0 && !Rules.LenientShops)
                {
                    Trace.World($"Enhance failed: shop #{shopId} enhancement #{shopEnhItemId} not found.");
                    return false;
                }
                enhLvl = Math.Clamp(Level, 1, 100);
                Trace.Synthesize($"enhance:{shopId}", $"Enhancement #{shopEnhItemId} in shop {shopId} was synthesized at Lv {enhLvl} (Pattern {patternId}).");
            }

            if (patternId <= 0)
                patternId = InferPatternFromEnhancementName(enhName, shopId);

            if (upgrade && !IsMember)
            {
                Trace.World($"Enhance '{target.Name}' failed: member-only enhancement.");
                return false;
            }
            if (enhLvl > Level)
            {
                Trace.World($"Enhance '{target.Name}' failed: requires Lv {enhLvl} (player is Lv {Level}).");
                return false;
            }
            if (cost > 0 && Gold < cost)
            {
                Trace.World($"Enhance '{target.Name}' failed: not enough gold ({cost} needed).");
                return false;
            }

            Gold = Math.Max(0, Gold - cost);
            target.EnhancementPatternID = Math.Max(1, patternId);
            target.EnhancementLevel = Math.Clamp(enhLvl > 0 ? enhLvl : Level, 1, Level);
            // The new enhancement replaces the old one, its proc included (CoreAdvanced expects ProcID 0 after a plain or
            // base Forge enhancement, else it would enhance again forever). An inferred enhancement keeps the old proc.
            if (procId > 0 || knownEnhancement)
                target.ProcID = procId;

            RecalculateStats();
            Trace.World($"Enhanced {target.Name} with {enhName} (Pattern {target.EnhancementPatternID}, Lv {target.EnhancementLevel}, MaxHP {MaxHealth}, DPS {(int)CombatProfile.EffectiveDps}).");
            return true;
        }
    }

    /// <summary>
    /// The weapon's damage range in ± % (its captured <c>iRng</c>; the fallback spread when unknown, reported in
    /// <see cref="ReportStatModel"/>).
    /// </summary>
    internal int WeaponRangePercent => CombatProfile?.WeaponRangePercent ?? FallbackWeaponRangePercent;

    /// <summary>
    /// One damage roll: a crit roll, then a uniform roll inside the weapon's ± <c>iRng</c> range around the middle
    /// (MECHANICS_RESEARCH.md §1.4: symmetric, roughly uniform, the middle set by the weapon's enhancement level, not its
    /// item level); a crit is the hit × the crit multiplier <c>$scm</c> (§1.5). The middle itself is still the class DPS
    /// model (invented archetype, reported): the skill hit vs wDPS relation is open (§4), so wDPS does not set it.
    /// Two <c>CombatRng</c> draws per roll, in the same order as before (crit, then spread).
    /// </summary>
    private int RollCombatDamageTick(SimMonster? target, out bool isCrit, bool canCrit = true)
    {
        var profile = CombatProfile;
        var raceMult = profile.GearBoosts.GetRaceMultiplier(target?.Race);
        var range = WeaponRangePercent;

        if (_ctx.Scenario.Player.DamagePerSecond.HasValue)
        {
            var overrideDps = Math.Max(1, _ctx.Scenario.Player.DamagePerSecond.Value);
            isCrit = _ctx.CombatRng.NextDouble() < profile.Stats.CriticalChance + AuraStatPercent(Data.SpecStat.Crit) / 100.0 && canCrit;
            var dmgAllMult = profile.GearBoosts.DamageAllMultiplier;
            return Math.Max(1, (int)Math.Round(overrideDps * dmgAllMult * raceMult * CoreStatRatings.RangeFactor(range, _ctx.CombatRng.NextDouble())));
        }

        var critChance = Math.Clamp(profile.Stats.CriticalChance + AuraStatPercent(Data.SpecStat.Crit) / 100.0, 0, 1);
        var critMult = Math.Max(1.0, profile.Stats.CriticalMultiplier);
        // The class DPS already holds the crits it has by itself: what consumables and monsters change comes on top.
        var plainCrit = Math.Clamp(profile.Stats.CriticalChance + (AuraStatPercent(Data.SpecStat.Crit) - OutsidePercent(Data.SpecStat.Crit)) / 100.0, 0, 1);
        var shift = MonsterEffectPercent(Data.SpecStat.CritDamage); // only a monster's effect can turn a crit into a heal
        var hitCritMult = Math.Max(1.0, critMult + (OutsidePercent(Data.SpecStat.CritDamage) - shift) / 100.0) + shift / 100.0;
        isCrit = _ctx.CombatRng.NextDouble() < critChance && canCrit; // the number is drawn either way, so the other rolls stay the same

        var expectedCritScale = 1.0 + plainCrit * (critMult - 1.0);
        var baseTick = (profile.EffectiveDps * raceMult) / Math.Max(1.0, expectedCritScale);
        var hit = baseTick * CoreStatRatings.RangeFactor(range, _ctx.CombatRng.NextDouble());
        var rolled = (int)Math.Round(isCrit ? hit * hitCritMult : hit);
        return isCrit && hitCritMult < 0 ? rolled : Math.Max(1, rolled);
    }

    // AQW class rank table = the faction rank table: (5·r·(r+1))² → 900, 3,600, 10,000, 22,500, 44,100, 78,400, 129,600,
    // 202,500, 302,500 (AQW Wiki; the old table here had 9,000 … 108,000 and made rank 9 → 10 take twice as long).
    private static readonly int[] ClassRankThresholds = Enumerable.Range(0, 11).Select(r => RepForRank(r)).ToArray();

    internal void GainClassPoints(int baseCp)
    {
        if (baseCp <= 0 || ClassRank >= 10)
            return;

        var gained = (int)Math.Round(baseCp * EffectiveClassPointsMultiplier);
        if (gained <= 0)
            return;

        if (ClassPoints < ClassRankThresholds[Math.Clamp(ClassRank, 1, 10)])
            ClassPoints = ClassRankThresholds[Math.Clamp(ClassRank, 1, 10)];

        ClassPoints = Math.Min(302500, ClassPoints + gained);
        while (ClassRank < 10 && ClassPoints >= ClassRankThresholds[ClassRank + 1])
        {
            ClassRank++;
            if (CurrentClass != null)
                CurrentClass.Quantity = ClassPoints;
            RecalculateStats();
            Trace.World($"Class rank up! {CurrentClass?.Name ?? "Class"} reached Rank {ClassRank}.");
        }
        if (CurrentClass != null && CurrentClass.Quantity < ClassPoints)
            CurrentClass.Quantity = ClassPoints;
    }

    internal void ApplyScenarioBoostsAndEnhancements()
    {
        var s = _ctx.Scenario;
        XpBoostActive = s.Boosts.XpBoost;
        ClassBoostActive = s.Boosts.ClassPointsBoost;
        GoldBoostActive = s.Boosts.GoldBoost;
        RepBoostActive = s.Boosts.RepBoost;
        ServerBoostActive = s.Boosts.ServerBoost;

        var hasAwe = s.Enhancements.UnlockedAwe.Count > 0;
        var hasForge = s.Enhancements.UnlockedForge.Count > 0;

        void MarkQuestUnlocked(int questId)
        {
            if (questId <= 0)
                return;
            CompletedQuests.Add(questId);
            var q = _ctx.Catalog.FindQuest(questId);
            if (q != null && q.Slot >= 0)
                SlotProgress[q.Slot] = Math.Max(SlotProgress.GetValueOrDefault(q.Slot), q.Value);
        }

        if (hasAwe)
            MarkQuestUnlocked(Scenarios.EnhancementUnlockCatalog.AweUnlockQuestId);

        foreach (var name in s.Enhancements.UnlockedAwe.Concat(s.Enhancements.UnlockedForge))
        {
            var info = Scenarios.EnhancementUnlockCatalog.Find(name);
            if (info == null)
                continue;
            MarkQuestUnlocked(info.QuestId);

            if (!string.IsNullOrWhiteSpace(info.RequiredFaction) && info.RequiredFactionRank > 0)
            {
                var fac = Factions.FirstOrDefault(f => Eq(f.Name, info.RequiredFaction));
                if (fac == null)
                {
                    fac = new Skua.Core.Models.Factions.Faction
                    {
                        ID = StableHash.Of(info.RequiredFaction) % 1000 + 100,
                        Name = info.RequiredFaction
                    };
                    SetFactionRep(fac, RepForRank(info.RequiredFactionRank));
                    Factions.Add(fac);
                }
                else if (fac.Rank < info.RequiredFactionRank)
                {
                    SetFactionRep(fac, Math.Max(fac.TotalRep, RepForRank(info.RequiredFactionRank)));
                }
            }
        }

        // Apply real AQW boosted items & unlocked Awe/Forge starting loadouts to equipped slots
        var hasEnhUnlocks = hasAwe || hasForge;
        // Complete equipment: empty slots get basic gear enhanced at the character's level (scenario items untouched).
        var fill = s.Player.CompleteEquipment;
        var enhanceNew = hasEnhUnlocks || fill;

        var className = CurrentClass?.Name ?? s.Player.Class ?? "Warrior";
        var (basePat, weapPat, procId, helmPat, capePat) = StatEngine.PickStartingEnhancementsForClass(className, _ctx.Catalog, s.Enhancements);
        var enhLvl = Math.Clamp(Level, 1, 100);
        var filled = new List<string>();

        if (CurrentClass != null && enhanceNew && CurrentClass.EnhancementLevel <= 0)
        {
            CurrentClass.EnhancementPatternID = basePat;
            CurrentClass.EnhancementLevel = enhLvl;
            filled.Add($"class '{CurrentClass.Name}' enhanced");
        }

        void EnsureVirtualGearSlot(string slot, string category, int patId, int proc)
        {
            var group = EquipGroup(category);
            var equippedItem = Inventory.FirstOrDefault(i => i.Equipped && EquipGroup(i.CategoryString) == group);
            var slotBoost = s.Boosts.EquipmentBoosts.FirstOrDefault(b => b.Slot.Equals(slot, StringComparison.OrdinalIgnoreCase));
            var boostMeta = slotBoost != null ? Scenarios.AqwBoostGearCatalog.ResolveMeta(slotBoost) : string.Empty;
            // Pets and cosmetic armors carry no enhancement (the class is the stat "armor" slot), so they are only
            // created for a boost; a weapon always exists in AQW.
            var create = !string.IsNullOrEmpty(boostMeta) || ((hasEnhUnlocks || fill) && slot is not ("Pet" or "Armor")) || slot == "Weapon";

            if (equippedItem == null && create)
            {
                if (slotBoost == null)
                    filled.Add(enhanceNew && patId > 0 && slot != "Pet" ? $"{slot} (Lv {enhLvl} enhanced)" : $"{slot} (unenhanced)");
                var itemName = slotBoost != null
                    ? Scenarios.AqwBoostGearCatalog.ResolveItemName(slotBoost)
                    : $"Simulated {slot}";
                var itemCat = slotBoost != null
                    ? Scenarios.AqwBoostGearCatalog.ResolveCategory(slotBoost, category)
                    : category;
                var catalogMatch = _ctx.Catalog.FindItem(itemName);
                var info = new Data.ItemInfo
                {
                    ID = catalogMatch?.ID ?? SynthesizedItemId("simgear:" + itemName),
                    Name = itemName,
                    MaxStack = 1,
                    Category = itemCat,
                    ItemGroup = slot == "Weapon" ? "Weapon" : "None",
                    Meta = boostMeta,
                    EnhancementPatternID = enhanceNew ? patId : 0,
                    ProcID = hasEnhUnlocks ? proc : 0,
                    Source = catalogMatch != null ? Data.DataSource.Captured : Data.DataSource.Scenario
                };
                equippedItem = NewInventoryItem(info, 1);
                equippedItem.EnhancementPatternID = enhanceNew ? patId : 0;
                equippedItem.EnhancementLevel = enhanceNew && patId > 0 ? enhLvl : 0;
                equippedItem.ProcID = hasEnhUnlocks ? proc : 0;
                equippedItem.Meta = boostMeta;
                Inventory.Add(equippedItem);
                EquipInternal(equippedItem, log: false);
            }
            else if (equippedItem != null)
            {
                if (!string.IsNullOrEmpty(boostMeta))
                    equippedItem.Meta = string.IsNullOrWhiteSpace(equippedItem.Meta) ? boostMeta : $"{equippedItem.Meta},{boostMeta}";
                if (hasEnhUnlocks && equippedItem.EnhancementLevel <= 0 && patId > 0)
                {
                    equippedItem.EnhancementPatternID = patId;
                    equippedItem.EnhancementLevel = enhLvl;
                    if (proc > 0 && equippedItem.ProcID <= 0)
                        equippedItem.ProcID = proc;
                }
            }
        }

        EnsureVirtualGearSlot("Weapon", "Sword", weapPat, procId);
        EnsureVirtualGearSlot("Armor", "Armor", 0, 0);
        EnsureVirtualGearSlot("Helm", "Helm", helmPat, 0);
        EnsureVirtualGearSlot("Cape", "Cape", capePat, 0);
        EnsureVirtualGearSlot("Pet", "Pet", 0, 0);

        if (filled.Count > 0)
            Trace.Synthesize("gear:complete", $"Equipment completed for an ordinary equipped player: {string.Join(", ", filled)} " +
                                              $"(class pattern {basePat}; set player.completeEquipment=false to keep only the scenario's items).");
    }

    /// <summary>
    /// Combat healing: lifesteal on each hit (<paramref name="damageDealt"/>) and, once per 1 s combat round
    /// (<paramref name="perSecondHeal"/>), the class's heal per second: invented, or for a captured class only its HP gains without
    /// a visible cause (the rest of its healing is in SimWorld.MeasuredSustain.cs).
    /// </summary>
    private void ApplyCombatSustain(int damageDealt, bool perSecondHeal)
    {
        if (!Alive || _ctx.Scenario.Player.RegenPercentPerSecond.HasValue)
            return;

        double healTotal = damageDealt * CombatProfile.LifestealRatio;
        if (MeasuredSustain is { } sustain)
        {
            if (perSecondHeal)
                healTotal += MaxHealth * sustain.SharePerSecond * (1 + OutsidePercent(Data.SpecStat.HealOut) / 100.0);
        }
        else if (perSecondHeal && CombatProfile.CombatHealPerSecond > 0)
        {
            var healRoll = CombatProfile.CombatHealPerSecond * (0.90 + _ctx.CombatRng.NextDouble() * 0.20);
            if (_ctx.CombatRng.NextDouble() < CombatProfile.Stats.CriticalChance)
                healRoll *= Math.Min(2.0, Math.Max(1.2, CombatProfile.Stats.CriticalMultiplier * 0.7));
            healTotal += healRoll * (1 + OutsidePercent(Data.SpecStat.HealOut) / 100.0);
        }

        HealPlayer(healTotal);
    }

    /// <summary>One attack of a monster. <paramref name="missChance"/>: how often it misses by itself, before the character's dodge.</summary>
    private void ApplyMonsterRetaliationDamage(SimMonster monster, int avgDamage, double missChance)
    {
        var rng = Room?.MonsterRng(_ctx) ?? _ctx.MonsterRng;
        PlayerAttacksTaken++;
        GainMana(MeasuredMana?.PerMonsterAttack ?? 0);

        // Evasion roll applies in realistic combat mode
        if (!_ctx.Scenario.Player.DamagePerSecond.HasValue || !_ctx.Scenario.Player.MaxHealth.HasValue)
        {
            if (rng.NextDouble() < 1 - (1 - missChance) * (1 - Math.Clamp(CombatProfile.Stats.EvasionChance + OutsidePercent(Data.SpecStat.Dodge) / 100.0, 0, 1)))
            {
                PlayerDodges++;
                Record.Add(new RunEvent(RunEventKind.Miss) { Source = monster.Name, SourceId = monster.MapID, Target = RunEvent.Player });
                ApplyHpGain(MeasuredSustain?.AvoidGain);
                return;
            }
        }

        var rawDealt = (int)(avgDamage * (0.8 + rng.NextDouble() * 0.4));
        int dealt;
        if (!_ctx.Scenario.Player.DamagePerSecond.HasValue || !_ctx.Scenario.Player.MaxHealth.HasValue)
        {
            // The server adds every part of $cai (class, cape, auras) and stops at 80 % reduction (CoreStatRatings.DamageTakenFloor).
            // The class's measured average holds all of it already, the class's auras too; only consumables and monsters come on top.
            var taken = CombatProfile.Defense?.DamageTaken != null
                ? OutsidePercent(Data.SpecStat.DamageIn) is not 0 and var item
                    ? Math.Max(Math.Min(1 - CombatProfile.DamageReduction, CoreStatRatings.DamageTakenFloor), 1 - CombatProfile.DamageReduction + item / 100.0)
                    : 1 - CombatProfile.DamageReduction
                : Math.Max(CoreStatRatings.DamageTakenFloor, 1 - CombatProfile.DamageReduction +
                    StatPercentOf(SelfAuras, Data.SpecStat.DamageIn, passives: !CombatProfile.ReductionIncludesPassives) / 100.0);
            dealt = Math.Max(1, (int)Math.Round(rawDealt * taken * CombatProfile.IncomingDamageMultiplier));
        }
        else
        {
            dealt = (int)Math.Round(rawDealt * Math.Max(CoreStatRatings.DamageTakenFloor, 1 + AuraStatPercent(Data.SpecStat.DamageIn) / 100.0));
        }
        PlayerDamageTaken += dealt;
        RestsOn.Add(ConfidencePart.DamageTaken, BasisOf(monster).Attacks, dealt);
        Health -= dealt;
        Record.Add(new RunEvent(RunEventKind.Hit) { Source = monster.Name, SourceId = monster.MapID, Target = RunEvent.Player, Amount = dealt, HpLeft = Math.Max(0, Health) });
    }

    private static int InferEnhPatternFromShopId(int shopId) => shopId switch
    {
        141 or 768 => 6, // Wizard / Lucky Lv 1-50+ Shops (default to Lucky/Wizard)
        147 or 763 => 9,
        45 => 2, // Fighter
        46 => 3, // Thief
        47 => 7, // Healer
        2142 or 2143 or 2164 => 10, // Forge shops
        _ => 9
    };

    private static int InferPatternFromEnhancementName(string name, int shopId)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("fighter")) return 2;
        if (n.Contains("thief")) return 3;
        if (n.Contains("hybrid")) return 5;
        if (n.Contains("wizard")) return 6;
        if (n.Contains("healer")) return 7;
        if (n.Contains("spellbreaker")) return 8;
        if (n.Contains("lucky") || n.Contains("luck")) return 9;
        if (n.Contains("absolution")) return 11;
        if (n.Contains("avarice")) return 12;
        if (n.Contains("vainglory")) return 24;
        if (n.Contains("vim")) return 25;
        if (n.Contains("examen")) return 26;
        if (n.Contains("pneuma")) return 27;
        if (n.Contains("anima")) return 28;
        if (n.Contains("penitence")) return 29;
        if (n.Contains("lament")) return 30;
        if (n.Contains("hearty")) return 32;
        if (n.Contains("forge")) return 10;
        return InferEnhPatternFromShopId(shopId);
    }
}
