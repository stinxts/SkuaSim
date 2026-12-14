namespace SkuaSim.Core.World;

/// <summary>
/// AQW class category (<c>sClassCat</c> of <c>updateClass</c>). Names and stat-model labels from the game client
/// (Game4000r9.swf: <c>Game.catCodeToName</c>, Game.as:8049-8071; <c>statsPanel.getCatDefinition</c>, statsPanel.as:126-147).
/// </summary>
public enum ClassCategory
{
    /// <summary>Fighter, "Tank Melee".</summary>
    M1,
    /// <summary>Thief, "Dodge Melee".</summary>
    M2,
    /// <summary>Hybrid, "Full Hybrid".</summary>
    M3,
    /// <summary>Armsman, "Power Melee".</summary>
    M4,
    /// <summary>Wizard, "Offensive Caster".</summary>
    C1,
    /// <summary>Healer, "Defensive Caster".</summary>
    C2,
    /// <summary>spellbreaker, "Power Caster".</summary>
    C3,
    /// <summary>Lucky, "Luck Hybrid".</summary>
    S1
}

/// <summary>The six primary stats in the client's order (<c>Game.stats</c> = STR, END, DEX, INT, WIS, LCK).</summary>
public readonly record struct PrimaryStats(double Str, double End, double Dex, double Int, double Wis, double Lck);

/// <summary>
/// The stats <c>Game.applyCoreStatRatings</c> derives from the primary stats (the <c>$</c> keys of a <c>stu</c>
/// packet). Raw values, as the server sends them: no cap is applied here (the client caps haste only in its cooldown
/// math and caps damage-taken / all-out only in the stats panel display, see <see cref="CoreStatRatings"/>).
/// </summary>
public sealed record DerivedStats(
    int AttackPower,        // $ap
    int SpellPower,         // $sp
    double Crit,            // $tcr
    double Hit,             // $thi (hit bonus; shown hit chance = 1 - baseMiss + $thi)
    double Haste,           // $tha (raw, may exceed 0.5)
    double Dodge,           // $tdo
    double CritMultiplier,  // $scm
    double MagicOut,        // $cmo (magic damage out; what the server multiplies is unknown)
    double MagicIn,         // $cmi (magic damage taken)
    double EventValue,      // $sem (never sent by the server)
    double BlockValue);     // $sbm (never sent by the server)

/// <summary>
/// Port of the game client's stat model (Game4000r9.swf, decompiled with FFDec; docs/research/MECHANICS_RESEARCH.md
/// §1.1, §1.3, research/2026-12-11/r1_moonlord.md H1/C4):
/// <list type="bullet">
/// <item><c>Game.applyCoreStatRatings</c> (Game.as:7821-7998): primary stats → AP, SP, crit, hit, haste, dodge, crit
/// multiplier, magic in/out, by class category, with the level divisor <c>2.25 × (baseHP(L)/20 × 0.7) / (100/intAPtoDPS) / 2</c>
/// (= 0.39375 % of baseHP(L)). Matched AP/SP in 544/544 captured snapshots and every stat of a real <c>stu</c>.</item>
/// <item><c>getBaseHPByLevel</c>, <c>getInnateStats</c>, <c>getCategoryStats</c> (Game.as:8023-8046, 8130-8143) with the
/// <c>coreValues</c> constants (Game.as:538-572) and the category ratios (<c>classCatMap</c>, Game.as:5104-5111).</item>
/// <item>wDPS / mDPS (Game.as:7996-7997): <c>round(baseHP(weapon EnhLvl)/20 × EnhDPS/100 × PCDPSMod) + round(AP/intAPtoDPS)</c>.</item>
/// <item>Caps: the client clamps haste to [−1, 0.5] where it computes cooldowns (World.as:9461, 10148, 11772, 11937;
/// Game.as:4395, 4412) and shows damage taken ≤ 0.2 / all-out ≤ 0.1 as capped only in the stats panel
/// (statsPanel.as <c>fixValues</c>). The server sends raw values (565 captured snapshots with haste &gt; 0.5).</item>
/// </list>
/// AS3 <c>Math.round</c> is round-half-up (<c>floor(x + 0.5)</c>), reproduced by <see cref="AsRound"/>.
/// </summary>
public static class CoreStatRatings
{
    // coreValues (Game.as:538-572).
    public const int LevelCap = 100;
    public const double PlayerHpBase = 360;      // PChpBase1
    public const double PlayerHpDelta = 1640;    // PChpDelta
    public const double CurveExponent = 0.66;    // curveExponent
    public const double StatsBase = 15;          // PCstBase
    public const double StatsGoal = 762;         // PCstGoal
    public const double StatsExponent = 1;       // statsExponent (coreValues overrides the field default 1.33)
    public const int ApToDps = 10;               // intAPtoDPS
    public const int SpToDps = 10;               // intSPtoDPS
    public const double PlayerDpsMod = 0.85;     // PCDPSMod
    public const int HpPerEndurance = 5;         // intHPperEND
    public const double BaseCrit = 0.05;         // baseCrit
    public const double BaseDodge = 0.04;        // baseDodge
    public const double BaseHit = 0;             // baseHit
    public const double BaseHaste = 0;           // baseHaste
    public const double BaseCritValue = 1.5;     // baseCritValue ($scm)
    public const double BaseEventValue = 0.05;   // baseEventValue
    public const double BaseBlockValue = 0.7;    // baseBlockValue
    /// <summary>Monsters' and players' base miss chance (coreValues <c>baseMiss</c>).</summary>
    public const double BaseMiss = 0.1;
    /// <summary>The weapon's EnhDPS when the item has none or 0 (Game.as:7824-7840).</summary>
    public const double DefaultEnhancementDps = 100;

    /// <summary>Haste bounds of the client's cooldown math: <c>1 − min(max($tha, −1), 0.5)</c>.</summary>
    public const double HasteCap = 0.5, HasteFloor = -1.0;
    /// <summary>Stats panel display floors (<c>statsPanel.fixValues</c>): all-out <c>$cao ≤ 0.1</c> shows the 0.1 floor. Display only.</summary>
    public const double DisplayAllOutFloor = 0.1;

    /// <summary>
    /// The least share of a monster's hit a player takes (80 % damage reduction). The server applies it: about 75,000 captured hits
    /// of 2026-12-14 deal <c>max(0.2, $cai)</c> times the monster's base hit, also at <c>$cai</c> 0.1, 0 and −0.2.
    /// </summary>
    public const double DamageTakenFloor = 0.2;

    /// <summary>AS3 <c>Math.round</c>: halves round up (toward +∞).</summary>
    public static double AsRound(double x) => Math.Floor(x + 0.5);

    private static int ClampLevel(int level) => Math.Clamp(level, 1, LevelCap);

    /// <summary><c>getBaseHPByLevel</c>: round(360 + ((L−1)/99)^0.66 × 1640): 360 at level 1, 2,000 at level 100.</summary>
    public static int BaseHp(int level) =>
        (int)AsRound(PlayerHpBase + Math.Pow((ClampLevel(level) - 1) / (double)(LevelCap - 1), CurveExponent) * PlayerHpDelta);

    /// <summary><c>getInnateStats</c>: round(15 + ((L−1)/99)^1 × 747): the level's primary stat pool (15 → 762).</summary>
    public static int InnateStats(int level) =>
        (int)AsRound(StatsBase + Math.Pow((ClampLevel(level) - 1) / (double)(LevelCap - 1), StatsExponent) * (StatsGoal - StatsBase));

    /// <summary>The <c>classCatMap</c> ratios in <c>Game.stats</c> order STR, END, DEX, INT, WIS, LCK (Game.as:5104-5111).</summary>
    public static IReadOnlyList<double> CategoryRatios(ClassCategory category) => category switch
    {
        ClassCategory.M1 => [0.27, 0.3, 0.22, 0.05, 0.1, 0.06],
        ClassCategory.M2 => [0.2, 0.22, 0.33, 0.05, 0.1, 0.1],
        ClassCategory.M3 => [0.24, 0.2, 0.2, 0.24, 0.07, 0.05],
        ClassCategory.M4 => [0.3, 0.18, 0.3, 0.02, 0.06, 0.14],
        ClassCategory.C1 => [0.06, 0.2, 0.11, 0.33, 0.15, 0.15],
        ClassCategory.C2 => [0.08, 0.27, 0.1, 0.3, 0.1, 0.15],
        ClassCategory.C3 => [0.06, 0.23, 0.05, 0.28, 0.28, 0.1],
        _ => [0.22, 0.18, 0.21, 0.08, 0.08, 0.23] // S1
    };

    /// <summary><c>getCategoryStats</c>: the class's innate primary stats at a level, round(ratio × innate pool).</summary>
    public static PrimaryStats CategoryInnateStats(ClassCategory category, int level)
    {
        var pool = InnateStats(level);
        var r = CategoryRatios(category);
        return new(AsRound(r[0] * pool), AsRound(r[1] * pool), AsRound(r[2] * pool), AsRound(r[3] * pool), AsRound(r[4] * pool), AsRound(r[5] * pool));
    }

    /// <summary>The level divisor of applyCoreStatRatings: 2.25 × (baseHP/20 × 0.7) / (100/10) / 2 (7.875 at level 100).</summary>
    public static double LevelDivisor(int level) => 2.25 * (BaseHp(level) / 20.0 * 0.7) / (100.0 / ApToDps) / 2.0;

    /// <summary>
    /// <c>applyCoreStatRatings</c> for <paramref name="total"/> = innate (<c>_X</c>) + gear (<c>^X</c>) stats.
    /// A line-by-line port (Game.as:7855-7993); END is not used here (HP = baseHP + 5 × END).
    /// </summary>
    public static DerivedStats Apply(ClassCategory cat, int level, PrimaryStats total)
    {
        var div = LevelDivisor(level);
        double F(double stat, double k) => stat / div / 100.0 * k;

        double ap = 0, sp = 0, tcr = BaseCrit, thi = BaseHit, tha = BaseHaste, tdo = BaseDodge;
        double scm = BaseCritValue, cmo = 1, cmi = 1, sem = BaseEventValue, sbm = BaseBlockValue;
        var melee = cat is ClassCategory.M1 or ClassCategory.M2 or ClassCategory.M3 or ClassCategory.M4;
        var caster = cat is ClassCategory.C1 or ClassCategory.C2 or ClassCategory.C3;

        // STR
        var s = total.Str;
        if (cat == ClassCategory.M1)
            sbm -= F(s, 0.3);
        ap += cat == ClassCategory.S1 ? AsRound(s * 1.4) : s * 2;
        if (melee || cat == ClassCategory.S1)
            tcr += F(s, cat == ClassCategory.M4 ? 0.7 : 0.4);

        // INT
        s = total.Int;
        cmi -= F(s, 1);
        if (caster || cat == ClassCategory.M3)
            cmo += F(s, 1);
        sp += cat == ClassCategory.S1 ? AsRound(s * 1.4) : s * 2;
        if (caster || cat is ClassCategory.M3 or ClassCategory.S1)
            tha += F(s, cat == ClassCategory.C2 ? 0.5 : 0.3);

        // DEX
        s = total.Dex;
        if (melee || cat == ClassCategory.S1)
        {
            thi += F(s, 0.2);
            tha += F(s, cat is ClassCategory.M2 or ClassCategory.M4 ? 0.5 : 0.3);
            // M1 block: only when _tbl > 0.01, and resetTableValues sets _tbl = 0 (block is never sent: dead stat).
        }
        tdo += F(s, cat is ClassCategory.M2 or ClassCategory.M3 ? 0.5 : 0.3);

        // WIS
        s = total.Wis;
        if (caster || cat == ClassCategory.S1)
        {
            tcr += F(s, cat == ClassCategory.C1 ? 0.7 : 0.4);
            thi += F(s, 0.2);
        }
        tdo += F(s, 0.3);

        // LCK
        s = total.Lck;
        sem += F(s, 2);
        if (cat == ClassCategory.S1)
        {
            ap += AsRound(s);
            sp += AsRound(s);
            tcr += F(s, 0.3);
            thi += F(s, 0.1);
            tha += F(s, 0.3);
            tdo += F(s, 0.25);
            scm += F(s, 2.5);
        }
        else
        {
            if (melee)
                ap += AsRound(s * 0.7);
            if (caster || cat == ClassCategory.M3)
                sp += AsRound(s * 0.7);
            tcr += F(s, 0.2);
            thi += F(s, 0.1);
            tha += F(s, 0.1);
            tdo += F(s, 0.1);
            scm += F(s, 5);
        }

        return new DerivedStats((int)AsRound(ap), (int)AsRound(sp), tcr, thi, tha, tdo, scm, cmo, cmi, sem, sbm);
    }

    /// <summary>Max HP: baseHP(level) + 5 × END (intHPperEND; the wiki gives the same formula).</summary>
    public static int MaxHp(int level, double endurance) => BaseHp(level) + (int)AsRound(HpPerEndurance * endurance);

    /// <summary>The weapon part of wDPS/mDPS: round(baseHP(EnhLvl)/20 × EnhDPS/100 × 0.85). EnhLvl 0/none counts as 1.</summary>
    public static int WeaponBaseDps(int enhancementLevel, double enhancementDps = DefaultEnhancementDps)
    {
        var dps = enhancementDps <= 0 ? DefaultEnhancementDps : enhancementDps;
        return (int)AsRound(BaseHp(Math.Max(1, enhancementLevel)) / 20.0 * (dps / 100.0) * PlayerDpsMod);
    }

    /// <summary><c>wDPS</c> = weapon part + round(AP / 10) (Game.as:7996).</summary>
    public static int WeaponDps(int enhancementLevel, int attackPower, double enhancementDps = DefaultEnhancementDps) =>
        WeaponBaseDps(enhancementLevel, enhancementDps) + (int)AsRound(attackPower / (double)ApToDps);

    /// <summary><c>mDPS</c> = weapon part + round(SP / 10) (Game.as:7997).</summary>
    public static int MagicDps(int enhancementLevel, int spellPower, double enhancementDps = DefaultEnhancementDps) =>
        WeaponBaseDps(enhancementLevel, enhancementDps) + (int)AsRound(spellPower / (double)SpToDps);

    /// <summary>
    /// The client's cooldown coefficient <c>1 − min(max(haste, −1), 0.5)</c> (World.as:9461 and the other cooldown
    /// sites): the only place the 50 % haste cap applies. Negative haste lengthens cooldowns up to ×2.
    /// </summary>
    public static double HasteCooldownCoefficient(double haste) => 1.0 - Math.Clamp(haste, HasteFloor, HasteCap);

    /// <summary>
    /// One roll inside the weapon's damage range: a uniform value in <c>middle × [1 − iRng/100, 1 + iRng/100]</c>
    /// (client display <c>(100 − iRng)% … (100 + iRng)%</c>, statsPanel.as:307-308; data: symmetric, roughly uniform,
    /// iRng 0 = one exact value; MECHANICS_RESEARCH.md §1.4). <paramref name="unit"/> is one <c>NextDouble()</c> draw.
    /// </summary>
    public static double RangeFactor(double rangePercent, double unit) => 1.0 + Math.Max(0, rangePercent) / 100.0 * (2.0 * unit - 1.0);

    // ------------------------------------------------------------------ category names

    /// <summary>The stat-model label the client shows for a category (statsPanel.getCatDefinition), also the AQW Wiki's "Stat Model".</summary>
    public static string StatModelName(ClassCategory category) => category switch
    {
        ClassCategory.M1 => "Tank Melee",
        ClassCategory.M2 => "Dodge Melee",
        ClassCategory.M3 => "Full Hybrid",
        ClassCategory.M4 => "Power Melee",
        ClassCategory.C1 => "Offensive Caster",
        ClassCategory.C2 => "Defensive Caster",
        ClassCategory.C3 => "Power Caster",
        _ => "Luck Hybrid"
    };

    /// <summary>The category of a stat-model label or code ("Tank Melee", "M1"…), case and spacing ignored; null when not one of the eight.</summary>
    public static ClassCategory? ParseCategory(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var t = string.Join(' ', text.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (Enum.TryParse<ClassCategory>(t, ignoreCase: true, out var code) && t.Length == 2)
            return code;
        foreach (var c in Enum.GetValues<ClassCategory>())
            if (string.Equals(StatModelName(c), t, StringComparison.OrdinalIgnoreCase))
                return c;
        return null;
    }

    public static AqwStatModel ToStatModel(ClassCategory category) => category switch
    {
        ClassCategory.M1 => AqwStatModel.TankMelee,
        ClassCategory.M2 => AqwStatModel.DodgeMelee,
        ClassCategory.M3 => AqwStatModel.FullHybrid,
        ClassCategory.M4 => AqwStatModel.PowerMelee,
        ClassCategory.C1 => AqwStatModel.OffensiveCaster,
        ClassCategory.C2 => AqwStatModel.DefensiveCaster,
        ClassCategory.C3 => AqwStatModel.PowerCaster,
        _ => AqwStatModel.LuckHybrid
    };

    public static ClassCategory FromStatModel(AqwStatModel model) => model switch
    {
        AqwStatModel.TankMelee => ClassCategory.M1,
        AqwStatModel.DodgeMelee => ClassCategory.M2,
        AqwStatModel.FullHybrid => ClassCategory.M3,
        AqwStatModel.PowerMelee => ClassCategory.M4,
        AqwStatModel.OffensiveCaster => ClassCategory.C1,
        AqwStatModel.DefensiveCaster => ClassCategory.C2,
        AqwStatModel.PowerCaster => ClassCategory.C3,
        _ => ClassCategory.S1
    };

    /// <summary>
    /// The categories whose innate stats at <paramref name="level"/> (<see cref="CategoryInnateStats"/>) equal the
    /// captured base stats (<c>_STR</c>, <c>_END</c>… of a full <c>stu</c>, without the "_"). Empty when none matches.
    /// </summary>
    public static IReadOnlyList<ClassCategory> MatchInnateStats(int level, IReadOnlyDictionary<string, int> baseStats)
    {
        int? Get(string k) => baseStats.TryGetValue(k, out var v) ? v : null;
        var got = new[] { Get("STR"), Get("END"), Get("DEX"), Get("INT"), Get("WIS"), Get("LCK") };
        if (got.Any(v => v == null) || level < 1 || level > LevelCap)
            return [];
        var list = new List<ClassCategory>();
        foreach (var c in Enum.GetValues<ClassCategory>())
        {
            var e = CategoryInnateStats(c, level);
            if (new[] { e.Str, e.End, e.Dex, e.Int, e.Wis, e.Lck }.Select((x, i) => (int)x == got[i]).All(b => b))
                list.Add(c);
        }
        return list;
    }
}
