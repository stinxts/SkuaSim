using System.Globalization;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Data;

namespace SkuaSim.Core.World;

/// <summary>
/// How a class takes the monsters' attacks in its own class sampler phases, a character alone in the room: the attacks it avoids, the damage
/// of one that lands, and its max HP. Every value is null when the phases hold too little for it; then the formula stays.
/// <para>
/// The numbers belong to the class, not to the monster: over the six fight phases of 105 classes the damage per hit stays within about 10 %
/// of the class's own share of the monster's hit, and the avoided share within 0.05 (2026-12-24). They are averages that already hold the
/// class's shields, passives and debuffs, so none of these may count again.
/// </para>
/// </summary>
/// <param name="Dodge">Chance to avoid an attack that did not miss by itself (<see cref="GameDataCatalog.MissOf"/>).</param>
/// <param name="DamageTaken">Damage per landed attack as a share of the monster's hit (<see cref="GameDataCatalog.AttacksOf"/>), the cape's part included, a Lacerate weapon's not.</param>
/// <param name="EnduranceHealth">HP per Endurance point as a multiple of the usual 5 (Doom Metal Necro 4: "Increases Endurance by 300%").</param>
/// <param name="CapeDamageTaken">The cape's part in <paramref name="DamageTaken"/>.</param>
/// <param name="ModelDodge">The formula's dodge for the sampler's gear, to carry <paramref name="Dodge"/> over to other gear.</param>
public sealed record MeasuredClassDefense(double? Dodge, double? DamageTaken, double? EnduranceHealth, double CapeDamageTaken, double ModelDodge)
{
    /// <summary>Fewest attacks, and fewest landed ones, before a share is taken from them: a share of 0.4 is then right to 0.07.</summary>
    public const int MinAttacks = 50;

    /// <summary>A max HP this close to the formula is the formula: the captured one is a whole number at another rounding.</summary>
    private const double SameHealth = 0.02;

    /// <summary>
    /// From the class's fight phases. Null without a gear bucket. <paramref name="category"/>: the class category, for the stats the sampler's
    /// gear gives without the class's own bonuses.
    /// </summary>
    public static MeasuredClassDefense? Of(SamplerView? sampler, GameDataCatalog catalog, ClassCategory category)
    {
        if (sampler == null || GearOf(sampler.Profile) is not { } gear)
            return null;

        double reaching = 0, landed = 0, attacks = 0;
        var solo = new Share();
        var all = new Share();
        foreach (var (_, phase, _) in sampler.Fights)
        {
            if (phase.Combat is not { AttacksTaken: > 0 } combat || MonsterOf(phase, catalog) is not { } monster)
                continue;
            var hits = combat.AttacksTaken - combat.DodgesTaken; // the Collector counts misses as dodges too
            attacks += combat.AttacksTaken;
            reaching += combat.AttacksTaken * (1 - (catalog.MissOf(monster)?.Chance ?? 0));
            landed += hits;
            var attack = catalog.AttacksOf(monster);
            if (attack.AverageHit is not { } hit)
                continue;
            all.Add(hits, hit, combat.TotalDamageTaken);
            if (attack.HitSource == GameDataCatalog.SoloSource)
                solo.Add(hits, hit, combat.TotalDamageTaken);
        }

        // The usual one of the phases: a buff in some of them (the two Shinobi classes: 4,035 instead of 3,355) is not the class's HP.
        var hps = sampler.Fights.Select(f => f.Profile.Vitals?.MaxHpSeen ?? 0).Where(hp => hp > 0).Order().ToList();
        var seen = hps.Count == 0 ? 0 : hps[(hps.Count - 1) / 2];
        var fromEndurance = CoreStatRatings.MaxHp(gear.Level, gear.Stats.End) - CoreStatRatings.BaseHp(gear.Level);
        double? health = seen > CoreStatRatings.BaseHp(gear.Level) && fromEndurance > 0
            ? (seen - CoreStatRatings.BaseHp(gear.Level)) / (double)fromEndurance : null;
        if (health is { } h && Math.Abs(seen / (CoreStatRatings.BaseHp(gear.Level) + (double)fromEndurance) - 1) <= SameHealth)
            health = 1;

        return new(attacks >= MinAttacks && reaching > 0 ? Math.Clamp(1 - landed / reaching, 0, 1) : null,
            // A monster's hit measured alone is the better yardstick: the totals' hits landed on groups with other defenses.
            (solo.Value ?? all.Value) / (gear.Proc == 7 ? StatEngine.LacerateDamageTaken : 1), health, StatEngine.CapeDamageTaken(gear.Cape),
            CoreStatRatings.Apply(category, gear.Level, gear.Stats).Dodge + (gear.Proc == 7 ? StatEngine.LacerateDodge : 0));

        (int Level, PrimaryStats Stats, int Cape, int Proc)? GearOf(CapturedClassProfile profile)
        {
            // Key: level|R<rank>|W<pattern>:<level>|C..|H..|K..|I<weapon>
            foreach (var (key, bucket) in (profile.SkillCombatByProfile ?? []).OrderByDescending(b => MeasuredClassDamage.DirectUses(b.Value)).ThenBy(b => b.Key, StringComparer.Ordinal))
            {
                var parts = key.Split('|');
                if (parts.Length != 7 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var level))
                    continue;
                var stats = CoreStatRatings.CategoryInnateStats(category, level);
                var (cape, proc) = (0, ProcOf(bucket));
                var known = true;
                foreach (var (part, slot) in new[] { (parts[2], EnhancementSlot.Weapon), (parts[3], EnhancementSlot.Armor), (parts[4], EnhancementSlot.Helm), (parts[5], EnhancementSlot.Cape) })
                {
                    if (part[1..].Split(':') is not [var p, var l] || !int.TryParse(p, out var pattern) || !int.TryParse(l, out var enhancement))
                    {
                        known = false;
                        break;
                    }
                    if (slot == EnhancementSlot.Cape)
                        cape = pattern;
                    var add = AqwEnhancementTable.StatsFor(pattern, Math.Min(enhancement, level), slot, slot == EnhancementSlot.Weapon ? proc : 0);
                    stats = new(stats.Str + add.Str, stats.End + add.End, stats.Dex + add.Dex, stats.Int + add.Int, stats.Wis + add.Wis, stats.Lck + add.Lck);
                }
                if (known)
                    return (level, proc == 9 ? StatEngine.Valiance(stats) : stats, cape, proc);
            }
            return null;
        }
    }

    /// <summary>The special enhancement (ProcID) of the weapon a bucket was fought with, from its results <c>p2</c>-<c>p20</c>; 0 without any.</summary>
    internal static int ProcOf(CapturedSkillCombat bucket) => bucket.ByActRef.Where(r => r.Value.Results > 0 && r.Key.Length > 1 && r.Key[0] == 'p')
        .OrderByDescending(r => r.Value.Results).ThenBy(r => r.Key, StringComparer.Ordinal)
        .Select(r => int.TryParse(r.Key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0).FirstOrDefault(id => id is >= 2 and <= 20);

    /// <summary>The dodge with other gear: the difference the formula sees between both.</summary>
    public double? DodgeWith(double modelDodge) => Dodge is { } dodge ? Math.Clamp(dodge + modelDodge - ModelDodge, 0, 1) : null;

    /// <summary>
    /// The damage taken with another cape. The server adds the cape's part and stops at 80 % reduction; a class that is lower already gets
    /// there by other means (a shield), which the cape does not take away.
    /// </summary>
    public double? DamageTakenWith(double capeDamageTaken) => DamageTaken is not { } taken ? null : capeDamageTaken == CapeDamageTaken ? taken
        : Math.Max(Math.Min(taken, CoreStatRatings.DamageTakenFloor), taken + capeDamageTaken - CapeDamageTaken);

    /// <summary>For the report, with the sampler's gear.</summary>
    public string Describe()
    {
        string Text(double? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture) ?? "not measured";
        return $"defense there: dodge {Text(Dodge, "0.00")}, damage taken x {Text(DamageTaken, "0.00")}, HP from Endurance x {Text(EnduranceHealth, "0.00")}";
    }

    /// <summary>The monster a phase fought: the one with the most own hits.</summary>
    private static CapturedMonster? MonsterOf(CapturedClassProfile phase, GameDataCatalog catalog) => (phase.BenchRooms ?? [])
        .Where(r => r.Value.Hits > 0).OrderByDescending(r => r.Value.Hits).ThenBy(r => r.Key, StringComparer.Ordinal)
        .Select(r => r.Key.Split('|') is { Length: 4 } key ? catalog.Captured.Monsters.GetValueOrDefault("id:" + key[2]) : null).FirstOrDefault(m => m != null);

    /// <summary>Damage of the landed attacks against what the monsters' hits would have done.</summary>
    private struct Share
    {
        private double _landed, _full, _taken;

        public void Add(double landed, double hit, double taken) => (_landed, _full, _taken) = (_landed + landed, _full + landed * hit, _taken + taken);

        public readonly double? Value => _landed >= MinAttacks && _full > 0 ? _taken / _full : null;
    }
}
