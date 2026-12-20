using Newtonsoft.Json;

namespace SkuaSim.Collector.Models;

/// <summary>
/// Anonymized class profile captured from AQW skill packets (`sAct`), stat snapshots (`stu`/stats),
/// and combat tick (`ct`) events. Contains zero player or account identifiers.
/// </summary>
public sealed class CapturedClassProfile
{
    public string Name { get; set; } = "";
    public int SamplesObserved { get; set; }
    public string InferredStatModel { get; set; } = "";
    public List<CapturedClassSkill> Skills { get; set; } = new();
    public List<CapturedClassPassive> Passives { get; set; } = new();
    /// <summary>Latest snapshot per level, any gear (legacy; one account's gear overwrites another's).</summary>
    public Dictionary<int, CapturedLevelStatSnapshot> StatsByLevel { get; set; } = new();

    /// <summary>
    /// Latest snapshot per exact level, class rank and enhancement signature (additive in v3), key
    /// <see cref="ClassProfileKeys.StatKey"/>, e.g. <c>100|R10|W6:100|C6:100|H6:100|K6:100</c>.
    /// </summary>
    public Dictionary<string, CapturedLevelStatSnapshot> StatsByProfile { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, CapturedClassAuraStat> Auras { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>All combat of the class, every level and gear mixed (legacy aggregate; the simulator no longer blends it).</summary>
    public CapturedPlayerCombatStats Combat { get; set; } = new();

    /// <summary>
    /// Combat split by level band (10 levels), class rank and enhancement signature (additive in v3), key
    /// <see cref="ClassProfileKeys.CombatKey"/>, e.g. <c>L91-100|R10|W6:100|C6:100|H6:100|K6:100</c>, so an endgame
    /// character's crit/dodge is never blended into a low-level scenario with the same class.
    /// </summary>
    public Dictionary<string, CapturedPlayerCombatStats> CombatByProfile { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// v6: the class's own skill results per <c>actRef</c> plus its DoT/HoT ticks, every level and gear mixed, without
    /// per-hit samples (see <see cref="SkillCombatByProfile"/> for those).
    /// </summary>
    public CapturedSkillCombat SkillCombat { get; set; } = new();

    /// <summary>
    /// v6: the same per-<c>actRef</c> buckets split by exact level, class rank, enhancement signature and equipped
    /// weapon ItemID, key <see cref="ClassProfileKeys.SkillKey"/> (its <see cref="ClassProfileKeys.StatKeyOfSkillKey"/>
    /// part is the key of <see cref="StatsByProfile"/>, so a bucket joins the stats it was dealt with), each with the
    /// weapon context and bounded per-hit damage samples for the weapon damage range study.
    /// </summary>
    public Dictionary<string, CapturedSkillCombat> SkillCombatByProfile { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 1.8.0 (additive, schema 6): the own mana series of the class split by cause, every level and gear mixed
    /// (<see cref="CapturedManaStats"/>). Empty in files written before 1.8.0.
    /// </summary>
    public CapturedManaStats Mana { get; set; } = new();

    /// <summary>1.8.0: the same mana buckets per <see cref="ClassProfileKeys.CombatKey"/> (level band, rank, enhancements).</summary>
    public Dictionary<string, CapturedManaStats> ManaByProfile { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// v7: the class category the server sent for the own player (<c>updateClass.sClassCat</c>: M1-M4, C1-C3, S1), the
    /// newest value; "" until seen. It picks the client's stat ratios (<c>Game.applyCoreStatRatings</c>) and is the
    /// reference of the class-sync guard (<see cref="ClassCategories"/>).
    /// </summary>
    public string ClassCategory { get; set; } = "";

    /// <summary>v7: stat snapshots not recorded because their innate stats ("_STR"…) fit another category than the class's.</summary>
    public long StatSnapshotsRejectedClassSync { get; set; }

    /// <summary>
    /// v7: stat snapshots not recorded because gear changed (own equipItem or a new enhancement signature) and no "stu"
    /// carrying every core stat ($STR..$LCK, $ap, $sp) had arrived since: the stats in RAM could belong to the old items.
    /// A stu that arrives before Skua's gear refresh is held and recorded with the refreshed gear instead (not counted).
    /// </summary>
    public long StatSnapshotsGatedAfterGearChange { get; set; }

    /// <summary>v7 (C2 aura timeline): own auras per "name@casterKind" (<see cref="AuraCasterKinds"/>), bounded.</summary>
    public Dictionary<string, CapturedOwnAuraStat> OwnAuras { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Own HP by cause and the timeline of HP/MP values with no own cause (additive, schema 7). Null in older files and
    /// for a class with none.
    /// </summary>
    public CapturedVitals? Vitals { get; set; }

    /// <summary>Own results per room of the class test map, key "cell|MonID" (additive, schema 7; null when never there).</summary>
    public Dictionary<string, CapturedBenchRoom>? BenchRooms { get; set; }

    /// <summary>
    /// Schema v10: skill to aura pairing, results by target aura, hits taken by own aura, stun gaps, aura timeline, caster
    /// kinds, window damage and cooldown changes (<see cref="CapturedPairing"/>). Null in older files and for a class with none.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public CapturedPairing? Pairing { get; set; }

    /// <summary>
    /// Schema 11 (Phase 4): other players' auras on monsters the class was fighting, by aura name, bounded to
    /// <see cref="MaxThirdPartyAuraKeys"/> (applications past the cap in <see cref="ThirdPartyMonsterAurasOverflow"/>). Null
    /// in older files and for a class with none.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, CapturedThirdPartyAura>? ThirdPartyMonsterAuras { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public long ThirdPartyMonsterAurasOverflow { get; set; }

    public const int MaxThirdPartyAuraKeys = 64;

    /// <summary>
    /// Schema 11: what the class sampler recorded, per phase (<see cref="SamplerMark.IsPhase"/>: <c>solo</c>,
    /// <c>farm-&lt;map&gt;</c>, <c>hard</c>, <c>regen</c>). Each value is an ordinary profile filled only while the sampler's mark
    /// was accepted, with its <see cref="SamplerInfo"/>; it is also counted in this profile's totals (a subset: never add
    /// the two). Null means no sampler data (every file before schema 11). A nested profile never has its own.
    /// </summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public Dictionary<string, CapturedClassProfile>? SamplerByPhase { get; set; }

    /// <summary>Schema 11: the phase's counters; set only on the profiles inside <see cref="SamplerByPhase"/>.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public CapturedSamplerPhaseInfo? SamplerInfo { get; set; }

    /// <summary>Distinct own-aura keys kept per class.</summary>
    public const int MaxOwnAuraKeys = 96;

    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public sealed class CapturedClassSkill
{
    public int Slot { get; set; }
    public int ActID { get; set; }
    public int SkillID { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Type { get; set; } = "";
    public double Damage { get; set; } = 1.0;
    public int CooldownMs { get; set; }
    public int MpCost { get; set; }
    public int Range { get; set; } = 300;
    public int MinTargets { get; set; } = 1;
    public int MaxTargets { get; set; } = 1;
    public bool Auto { get; set; }

    // v6: sAct keys kept as sent (empty when the packet lacks them; real samples: packet_schemas.json "sAct_sample").
    /// <summary><c>ref</c>: the <c>actRef</c> the skill's results carry in <c>ct.sarsa</c> ("aa", "a1"…"a4").</summary>
    public string Ref { get; set; } = "";
    /// <summary><c>dsrc</c>: damage source, e.g. "AP2", "SP1", "APSP1", "Leech1", "BTX".</summary>
    public string DamageSource { get; set; } = "";
    /// <summary><c>tgt</c>: target kind as sent ("h", "f", "s" seen; meaning not yet confirmed).</summary>
    public string TargetType { get; set; } = "";
    /// <summary><c>fx</c>: as sent ("m", "w", "p", "" seen; meaning not yet confirmed).</summary>
    public string Fx { get; set; } = "";
    /// <summary><c>forceResult</c>: "crit", "hit", "noMiss" or "" when the skill rolls normally.</summary>
    public string ForceResult { get; set; } = "";

    [JsonIgnore]
    private bool HasPacketFields =>
        Ref.Length > 0 || DamageSource.Length > 0 || TargetType.Length > 0 || Fx.Length > 0 || ForceResult.Length > 0;

    /// <summary>
    /// A skill list without the v6 sAct fields (Skua's live SkillInfo, or a pre-1.7.0 record) keeps them from the older
    /// list for the same slot and name, so it never erases what an sAct packet recorded.
    /// </summary>
    /// <summary>
    /// The range Skua writes into every skill slot (skua.swf <c>api/Combat.as</c> <c>infiniteRange()</c>): never a real
    /// range (no sAct sample carries it; they carry 301, 401, 505, 808, 3000).
    /// </summary>
    public const int SkuaInfiniteRange = 20000;

    /// <summary>v7: <see cref="Range"/> 0 = unknown (the only value seen was Skua's <see cref="SkuaInfiniteRange"/>).</summary>
    public static bool IsRealRange(int range) => range > 0 && range != SkuaInfiniteRange;

    public static void CarryPacketFields(List<CapturedClassSkill> newer, List<CapturedClassSkill>? older)
    {
        older ??= new List<CapturedClassSkill>();
        foreach (var skill in newer)
        {
            if (skill == null)
                continue;
            // v7: a list without a real range (Skua's SkillInfo says 20000) keeps the sAct range of the same slot and name.
            if (!IsRealRange(skill.Range))
            {
                var ranged = older.FirstOrDefault(o => o != null && o.Slot == skill.Slot && IsRealRange(o.Range) &&
                                                       string.Equals(o.Name, skill.Name, StringComparison.OrdinalIgnoreCase));
                skill.Range = ranged?.Range ?? 0;
            }
            if (skill.HasPacketFields)
                continue;
            var match = older.FirstOrDefault(o => o != null && o.Slot == skill.Slot && o.HasPacketFields &&
                                                  string.Equals(o.Name, skill.Name, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                continue;
            skill.Ref = match.Ref;
            skill.DamageSource = match.DamageSource;
            skill.TargetType = match.TargetType;
            skill.Fx = match.Fx;
            skill.ForceResult = match.ForceResult;
        }
    }

    public bool IsHealHint { get; set; }
    public bool IsSelfBuffHint { get; set; }
    public bool IsDotOrHotHint { get; set; }
}

public sealed class CapturedClassPassive
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public int UnlockRank { get; set; }
}

/// <summary>
/// Anonymized stat snapshot observed for a class at a specific player level
/// and anonymous enhancement signature (e.g. "W9:100|C9:100|H9:100|K9:100").
/// </summary>
public sealed class CapturedLevelStatSnapshot
{
    /// <summary>v8: holds data from before v8 recorded at level 100 (band 91-100), a level an injected "levelUp" could fake.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool LevelUnverified { get; set; }

    public int Level { get; set; }
    public int MaxHealth { get; set; }
    public int Samples { get; set; }
    public int Strength { get; set; }
    public int Intellect { get; set; }
    public int Endurance { get; set; }
    public int Dexterity { get; set; }
    public int Wisdom { get; set; }
    public int Luck { get; set; }
    public int AttackPower { get; set; }
    public int SpellPower { get; set; }
    public double Haste { get; set; }
    public double CriticalChance { get; set; }
    public double CriticalMultiplier { get; set; }
    public double EvasionChance { get; set; }
    public string EnhancementSignature { get; set; } = "";

    // ---- v5: the rest of the "stu" packet (what the client's Stats Overview is built from). Key meanings are read
    // from the names only (e.g. "cai"/"cao" look like all-damage in/out), not verified; the raw keys are kept. ----

    /// <summary>"$thi" (hit chance, by its name). Null in v4 snapshots.</summary>
    public double? HitChance { get; set; }

    /// <summary>
    /// Every other "$" total of the merged stu state, without the "$": cai, cao, cpi, cpo, cmi, cmo, cdi, cdo, chi, cho,
    /// cmc, dsh, shb, smb, and any key the server adds later. Null in v4 snapshots.
    /// </summary>
    public Dictionary<string, double>? Modifiers { get; set; }

    /// <summary>"_STR", "_INT"…: the base primary stats (without "_"). Null until a full stu packet was seen.</summary>
    public Dictionary<string, int>? BaseStats { get; set; }

    /// <summary>
    /// "tempSta": stats given by each piece ("Weapon", "ar", "he", "ba" as sent) → stat → value. Collectors up to 1.10 rounded
    /// them to whole numbers, so an old "$thi" 0.1 or "$cai" -0.25 reads 0.
    /// </summary>
    public Dictionary<string, Dictionary<string, double>>? ItemStats { get; set; }

    /// <summary>"wDPS" of the character's weapon as sent with stu. Null when not seen.</summary>
    public int? WeaponDps { get; set; }
}

/// <summary>
/// Cumulative anonymized combat performance observed for a class across real battles.
/// Stores level sums alongside event counts so the simulator can normalize DPS/heal metrics across levels.
/// </summary>
public sealed class CapturedPlayerCombatStats
{
    /// <summary>v8: holds data from before v8 recorded at level 100 (band 91-100), a level an injected "levelUp" could fake.</summary>
    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
    public bool LevelUnverified { get; set; }

    public long Hits { get; set; }
    public long Crits { get; set; }
    public long Misses { get; set; }
    public long TotalDamageDealt { get; set; }
    public long MaxSingleHit { get; set; }
    public long LevelSumForDamage { get; set; }
    public long HealEvents { get; set; }
    public long TotalHealingDone { get; set; }
    public long LevelSumForHeal { get; set; }
    public long AttacksTaken { get; set; }
    public long DodgesTaken { get; set; }
    public long TotalDamageTaken { get; set; }

    [JsonIgnore]
    public double ObservedCritRate => Hits + Crits > 0 ? (double)Crits / (Hits + Crits) : 0;

    [JsonIgnore]
    public double ObservedDodgeRate => AttacksTaken > 0 ? (double)DodgesTaken / AttacksTaken : 0;

    [JsonIgnore]
    public double AverageDamagePerHit => Hits + Crits > 0 ? (double)TotalDamageDealt / (Hits + Crits) : 0;

    [JsonIgnore]
    public double AverageDamageSampleLevel => Hits + Crits > 0 ? (double)LevelSumForDamage / (Hits + Crits) : 0;

    [JsonIgnore]
    public double AverageHealPerEvent => HealEvents > 0 ? (double)TotalHealingDone / HealEvents : 0;

    [JsonIgnore]
    public double AverageHealSampleLevel => HealEvents > 0 ? (double)LevelSumForHeal / HealEvents : 0;

    public CapturedPlayerCombatStats Clone() => (CapturedPlayerCombatStats)MemberwiseClone();

    /// <summary>Adds another set of counters (MaxSingleHit takes the maximum).</summary>
    public void Add(CapturedPlayerCombatStats o)
    {
        LevelUnverified |= o.LevelUnverified;
        Hits += o.Hits;
        Crits += o.Crits;
        Misses += o.Misses;
        TotalDamageDealt += o.TotalDamageDealt;
        MaxSingleHit = Math.Max(MaxSingleHit, o.MaxSingleHit);
        LevelSumForDamage += o.LevelSumForDamage;
        HealEvents += o.HealEvents;
        TotalHealingDone += o.TotalHealingDone;
        LevelSumForHeal += o.LevelSumForHeal;
        AttacksTaken += o.AttacksTaken;
        DodgesTaken += o.DodgesTaken;
        TotalDamageTaken += o.TotalDamageTaken;
    }

    /// <summary>Adds what changed between two snapshots of a counter set (<paramref name="before"/> → <paramref name="after"/>).</summary>
    public void AddChange(CapturedPlayerCombatStats before, CapturedPlayerCombatStats after)
    {
        Hits += after.Hits - before.Hits;
        Crits += after.Crits - before.Crits;
        Misses += after.Misses - before.Misses;
        TotalDamageDealt += after.TotalDamageDealt - before.TotalDamageDealt;
        if (after.MaxSingleHit > before.MaxSingleHit)
            MaxSingleHit = Math.Max(MaxSingleHit, after.MaxSingleHit);
        LevelSumForDamage += after.LevelSumForDamage - before.LevelSumForDamage;
        HealEvents += after.HealEvents - before.HealEvents;
        TotalHealingDone += after.TotalHealingDone - before.TotalHealingDone;
        LevelSumForHeal += after.LevelSumForHeal - before.LevelSumForHeal;
        AttacksTaken += after.AttacksTaken - before.AttacksTaken;
        DodgesTaken += after.DodgesTaken - before.DodgesTaken;
        TotalDamageTaken += after.TotalDamageTaken - before.TotalDamageTaken;
    }

    [JsonIgnore]
    public bool IsEmpty => Hits + Crits + Misses + HealEvents + AttacksTaken == 0 && TotalDamageTaken == 0;
}

/// <summary>
/// Keys for class stats and combat split by character level, class rank and gear. The enhancement signature is
/// <c>W{pattern}:{level}|C…|H…|K…</c> (weapon, class, helm, cape; 0:0 = not enhanced), the same string the
/// simulator builds for a scenario. Rank 0 = unknown.
/// </summary>
public static class ClassProfileKeys
{
    public static string EnhancementSignature(int wPat, int wLvl, int cPat, int cLvl, int hPat, int hLvl, int kPat, int kLvl) =>
        $"W{wPat}:{wLvl}|C{cPat}:{cLvl}|H{hPat}:{hLvl}|K{kPat}:{kLvl}";

    /// <summary>First level of the 10-level band (1, 11, 21 … 91).</summary>
    public static int BandStart(int level) => (Math.Clamp(level, 1, 100) - 1) / 10 * 10 + 1;

    public static string Band(int level) => $"L{BandStart(level)}-{BandStart(level) + 9}";

    public static string CombatKey(int level, int rank, string signature) => $"{Band(level)}|R{rank}|{signature}";

    public static string StatKey(int level, int rank, string signature) => $"{level}|R{rank}|{signature}";

    /// <summary>
    /// v6 skill bucket key: <see cref="StatKey"/> plus the equipped weapon's ItemID (<c>|I0</c> = unknown), e.g.
    /// <c>100|R10|W6:100|C6:100|H6:100|K6:100|I1066</c>, so the same class and gear with two weapons keep apart.
    /// </summary>
    public static string SkillKey(int level, int rank, string signature, int weaponItemId) =>
        $"{StatKey(level, rank, signature)}|I{Math.Max(0, weaponItemId)}";

    /// <summary>The <see cref="StatKey"/> part of a <see cref="SkillKey"/> (joins <c>StatsByProfile</c>).</summary>
    public static string StatKeyOfSkillKey(string skillKey)
    {
        var cut = skillKey.LastIndexOf("|I", StringComparison.Ordinal);
        return cut > 0 ? skillKey[..cut] : skillKey;
    }

    /// <summary>The signature's patterns only, without enhancement levels: <c>W6|C6|H6|K6</c>.</summary>
    public static string PatternsOnly(string signature) =>
        string.Join('|', signature.Split('|').Select(part => part.Split(':')[0]));

    /// <summary>Splits a combat key into band, rank and signature; false for a malformed key.</summary>
    public static bool TryParseCombatKey(string key, out string band, out int rank, out string signature)
    {
        band = signature = string.Empty;
        rank = 0;
        var parts = key.Split('|', 3);
        if (parts.Length != 3 || !parts[0].StartsWith('L') || !parts[1].StartsWith('R') || !int.TryParse(parts[1].AsSpan(1), out rank))
            return false;
        band = parts[0];
        signature = parts[2];
        return true;
    }
}

/// <summary>
/// Anonymized enhancement pattern profile keyed by AQW `EnhPatternID`
/// (e.g. 2=Fighter, 3=Thief, 6=Wizard, 9=Lucky, 25=Vim, 26=Examen, 27=Pneuma, 28=Anima).
/// Legacy (2026-11-22): no longer recorded — it needed a "pure set" of gear and caught 1 pattern in 13.7k flushes.
/// Old data is kept and merged; <see cref="CapturedClassProfile.StatsByProfile"/> replaces it.
/// </summary>
public sealed class CapturedEnhancementProfile
{
    public int PatternID { get; set; }
    public string Name { get; set; } = "";
    public Dictionary<int, CapturedEnhancementLevelObservation> PureSetStatsByLevel { get; set; } = new();
    public long Observations { get; set; }
    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public sealed class CapturedEnhancementLevelObservation
{
    public int EnhancementLevel { get; set; }
    public string ReferenceClass { get; set; } = "";
    public int Samples { get; set; }
    public int Strength { get; set; }
    public int Intellect { get; set; }
    public int Endurance { get; set; }
    public int Dexterity { get; set; }
    public int Wisdom { get; set; }
    public int Luck { get; set; }
}

public static class EnhancementPatternCatalog
{
    public static string GetPatternName(int patternId) => patternId switch
    {
        1 => "Adventurer",
        2 => "Fighter",
        3 => "Thief",
        5 => "Hybrid",
        6 => "Wizard",
        7 => "Healer",
        8 => "SpellBreaker",
        9 => "Lucky",
        10 => "Forge",
        11 => "Absolution",
        12 => "Avarice",
        24 => "Vainglory",
        25 => "Vim",
        26 => "Examen",
        27 => "Pneuma",
        28 => "Anima",
        29 => "Penitence",
        30 => "Lament",
        32 => "Hearty",
        _ => patternId > 0 ? $"Pattern_{patternId}" : "None"
    };
}

/// <summary>
/// Anonymized aura cast by a player class (self buff, party buff, or target debuff).
/// Essential for Phase 4 multi-client Army simulation (LoO, SC, AP, LR party buffs).
/// </summary>
public sealed class CapturedClassAuraStat
{
    public string Name { get; set; } = string.Empty;
    public string TargetScope { get; set; } = string.Empty; // "self", "party", "ally", "monster"
    public string Category { get; set; } = string.Empty;
    public int DurationSeconds { get; set; }
    public bool IsPartyBuff { get; set; }
    public bool IsStacking { get; set; }
    public int MaxStacksObserved { get; set; }
    public float? MinValue { get; set; }
    public float? MaxValue { get; set; }
    public long TimesSeen { get; set; }
}

/// <summary>
/// Captures boss/monster skill animation & message triggers from `ct.anims` (animStr, msg, HP% window, cadence).
/// Used to replay Ultra Boss cues (`Attack2`, `Charge`, `ChargeAttack2`, etc.) in multi-client simulations.
/// </summary>
public sealed class CapturedMonsterSkillEvent
{
    public string Key { get; set; } = string.Empty;
    public string AnimStr { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public int CasterMapID { get; set; }
    public long TimesObserved { get; set; }
    public long IntervalSamples { get; set; }
    public long TotalIntervalMs { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
    public double AverageIntervalMs => IntervalSamples > 0
        ? Math.Round((double)TotalIntervalMs / IntervalSamples, 0)
        : 0.0;

    public double? MinHpPercent { get; set; }
    public double? MaxHpPercent { get; set; }
    public int MaxTargetsHit { get; set; }
    public HashSet<string> AurasInSameTick { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Captures map/boss safe-zone or hazard-zone packets (`cmd == "event"`, `args.zoneSet`: "A", "B", "").
/// </summary>
public sealed class CapturedZoneEvent
{
    public string ZoneSet { get; set; } = string.Empty;
    public string Cell { get; set; } = string.Empty;
    public long TimesObserved { get; set; }
    public long IntervalSamples { get; set; }
    public long TotalIntervalMs { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
    public double AverageIntervalMs => IntervalSamples > 0
        ? Math.Round((double)TotalIntervalMs / IntervalSamples, 0)
        : 0.0;

    public double? MinBossHpPercent { get; set; }
    public double? MaxBossHpPercent { get; set; }
}

/// <summary>
/// Empirical RNG & cadence metrics for Awe and Forge weapon procs (Spiral Carve, Awe Blast, Valiance, Dauntless, etc.).
/// </summary>
public sealed class CapturedProcStat
{
    public int ProcID { get; set; }
    public string Name { get; set; } = string.Empty;
    public HashSet<string> ObservedAuraNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public long PlayerHitsWhileEquipped { get; set; }
    public long ProcTriggersObserved { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
    public double EstimatedTriggerRate => PlayerHitsWhileEquipped > 0
        ? Math.Min(1.0, Math.Round((double)ProcTriggersObserved / PlayerHitsWhileEquipped, 4))
        : 0.0;

    public int DurationSeconds { get; set; }
    public long IntervalSamples { get; set; }
    public long TotalIntervalMs { get; set; }

    [JsonProperty(DefaultValueHandling = DefaultValueHandling.Include)]
    public double AverageCooldownMs => IntervalSamples > 0
        ? Math.Round((double)TotalIntervalMs / IntervalSamples, 0)
        : 0.0;

    public DateTime FirstSeenUtc { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenUtc { get; set; } = DateTime.UtcNow;
}

public static class WeaponProcCatalog
{
    public static string GetProcName(int procId) => procId switch
    {
        1 => "Forge",
        2 => "Spiral Carve",
        3 => "Awe Blast",
        4 => "Health Vamp",
        5 => "Mana Vamp",
        6 => "Powerword Die",
        7 => "Lacerate",
        8 => "Smite",
        9 => "Valiance",
        10 => "Arcana's Concerto",
        11 => "Acheron",
        12 => "Elysium",
        13 => "Praxis",
        14 => "Dauntless",
        15 => "Ravenous",
        _ => procId > 0 ? $"Proc_{procId}" : "None"
    };

    /// <summary>
    /// Resolves a WeaponSpecial ProcID from an observed aura name (or verifies match with equipped ProcID).
    /// </summary>
    public static int ResolveProcIdFromAura(string? auraName, int equippedProcId = 0)
    {
        if (string.IsNullOrWhiteSpace(auraName))
            return 0;

        var n = auraName.Trim();
        if (n.Contains("Spiral Carve", StringComparison.OrdinalIgnoreCase)) return 2;
        if (n.Contains("Awe Blast", StringComparison.OrdinalIgnoreCase)) return 3;
        if (n.Contains("Health Vamp", StringComparison.OrdinalIgnoreCase)) return 4;
        if (n.Contains("Mana Vamp", StringComparison.OrdinalIgnoreCase)) return 5;
        if (n.Contains("Powerword", StringComparison.OrdinalIgnoreCase)) return 6;
        if (n.Equals("Lacerate", StringComparison.OrdinalIgnoreCase)) return 7;
        if (n.Equals("Smite", StringComparison.OrdinalIgnoreCase)) return 8;
        if (n.Equals("Valiance", StringComparison.OrdinalIgnoreCase) || n.Equals("Hero's Valiance", StringComparison.OrdinalIgnoreCase)) return 9;
        if (n.Contains("Arcana", StringComparison.OrdinalIgnoreCase) && n.Contains("Concerto", StringComparison.OrdinalIgnoreCase)) return 10;
        if (n.Equals("Acheron", StringComparison.OrdinalIgnoreCase) || n.Equals("Stygian", StringComparison.OrdinalIgnoreCase)) return 11;
        if (n.Equals("Elysium", StringComparison.OrdinalIgnoreCase)) return 12;
        if (n.Equals("Praxis", StringComparison.OrdinalIgnoreCase)) return 13;
        if (n.Equals("Dauntless", StringComparison.OrdinalIgnoreCase) || n.Equals("Malice", StringComparison.OrdinalIgnoreCase)) return 14;
        if (n.Equals("Ravenous", StringComparison.OrdinalIgnoreCase) || n.Equals("Famine", StringComparison.OrdinalIgnoreCase)) return 15;

        if (equippedProcId > 0)
        {
            var expected = GetProcName(equippedProcId);
            if (!string.IsNullOrEmpty(expected) && n.Contains(expected, StringComparison.OrdinalIgnoreCase))
                return equippedProcId;
        }
        return 0;
    }
}
