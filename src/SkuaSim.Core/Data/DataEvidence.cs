using System.Globalization;
using SkuaSim.Collector.Models;

namespace SkuaSim.Core.Data;

/// <summary>How well one thing is known. In a run's report: measured, weakly measured, invented.</summary>
public enum Knowledge { Known, Weak, Missing }

/// <summary>
/// One thing the simulator needs to know, and what it has. <see cref="Source"/>: collector, contribution, quest file, wiki, scenario, or
/// invented. <see cref="Seen"/>: how often it was seen or measured. <see cref="Note"/>: the value when it is known, else why it is not.
/// </summary>
public sealed record Evidence(string What, Knowledge State, string Source, long Seen, string Note);

/// <summary>
/// The judgement of captured data, for the records before a run (<see cref="GameRecords"/>) and for what a finished run rests on
/// (World/SimWorld.Confidence.cs). A limit below which something is weak is the one the simulator itself uses to trust a number; where it
/// comes from is written there (GameDataCatalog.MonsterData.cs, DropRates).
/// </summary>
public static class DataEvidence
{
    public const string Collector = "collector", Contribution = "contribution", QuestFile = "quest file", Wiki = "wiki", Scenario = "scenario", Invented = "invented";

    /// <summary>The limits in words, for the reports.</summary>
    public static readonly string Limits =
        $"weak = fewer than {GameDataCatalog.MinSoloRespawns} respawns, {GameDataCatalog.MinHits} hits or {GameDataCatalog.MinSoloIntervals} attack intervals of a monster (or none: then that of monsters near its level) " +
        $"(20 respawns are right to about 4 %, 20 intervals miss the full measurement by 2 % at the median), a drop rate from fewer than {DropRates.MinCreditedKillsForRate} credited kills or from " +
        "collectors before 1.4.0 (they counted other players' kills), a class only seen in group fights";

    public static Evidence Respawn(CapturedMapMonsterSpawn? spawn, CapturedMonster? monster)
    {
        const string what = "respawn";
        if (GameDataCatalog.RespawnOf(spawn, monster) is not { } respawn)
            return new(what, Knowledge.Missing, Invented, 0, "no respawn was ever measured");
        var solo = respawn.Source == GameDataCatalog.SoloSource;
        var stats = solo ? new[] { spawn?.SoloRespawn, monster?.SoloRespawn }.First(s => s is { Samples: >= GameDataCatalog.MinSoloRespawns })!
            : new[] { spawn?.Respawn, monster?.Respawn }.First(s => s is { Samples: > 0, AverageMs: > 0 })!;
        // The totals of a spawn are few when the monster has many places: all of them together say as much.
        var seen = solo ? stats.Samples : Math.Max(stats.Samples, monster?.Respawn?.Samples ?? 0);
        return seen >= GameDataCatalog.MinSoloRespawns
            ? new(what, Knowledge.Known, Collector, seen, $"{Seconds(respawn.Ms)} ({respawn.Source})")
            : new(what, Knowledge.Weak, Collector, seen, $"measured only {seen} times ({Seconds(respawn.Ms)})");
    }

    /// <summary>How hard and how often it hits; the worse of the two.</summary>
    public static Evidence Attacks(GameDataCatalog catalog, CapturedMonster? monster)
    {
        const string what = "attacks";
        var attacks = monster == null ? null : catalog.AttacksOf(monster);
        if (attacks?.AverageHit is not { } hit)
            return new(what, Knowledge.Missing, Invented, 0, "it was never seen hitting");
        var solo = attacks.HitSource == GameDataCatalog.SoloSource;
        var hits = solo ? monster!.SoloCombat!.Hits + monster.SoloCombat.Crits : monster!.Combat.Hits + monster.Combat.Crits;
        if (attacks.IntervalMs is not { } interval)
            return new(what, Knowledge.Weak, Collector, hits, "the time between its attacks was never measured, so it is that of monsters near its level");
        var detail = catalog.Captured.CombatWorld?.Monsters.GetValueOrDefault(monster.Key ?? "");
        var intervals = (attacks.IntervalSource == GameDataCatalog.SoloSource ? detail?.SoloIntervals : detail?.Intervals)?.Counts.Values.Sum() ?? 0;
        var value = $"{hit.ToString("0", CultureInfo.InvariantCulture)} damage every {Seconds(interval)}";
        return hits >= GameDataCatalog.MinHits && intervals >= GameDataCatalog.MinSoloIntervals
            ? new(what, Knowledge.Known, Collector, hits, value)
            : new(what, Knowledge.Weak, Collector, hits, $"only {hits} hits and {intervals} attack intervals measured ({value})");
    }

    /// <summary>The chance of a drop as the simulator uses it (SimWorld.RollDrops).</summary>
    public static Evidence DropRate(GameDataCatalog catalog, CapturedDropStat drop)
    {
        const string what = "drop rate";
        if (OnlyForQuests(catalog, drop) is { Count: > 0 })
            return new(what, Knowledge.Missing, Invented, 0, "a quest item that was only recorded without its quest");
        if (drop.RateSource == DropRates.SourceCreditedAbsent)
            return new(what, Knowledge.Known, Collector, drop.CreditedEligibleKills, $"never dropped in {drop.CreditedEligibleKills} credited kills");
        if (drop.EstimatedDropChance is not { } chance)
            return new(what, Knowledge.Missing, Invented, 0, drop.QuestGated ? "its rate was never measured with its quest active" : "its rate was never measured");
        var percent = (100 * chance).ToString("0.##", CultureInfo.InvariantCulture) + " %";
        if (drop.RateSource == DropRates.SourceLegacy)
            return new(what, Knowledge.Weak, Collector, drop.EligibleKills, $"{percent}, measured only by collectors before 1.4.0");
        return drop.CreditedEligibleKills >= DropRates.MinCreditedKillsForRate
            ? new(what, Knowledge.Known, Collector, drop.CreditedEligibleKills, percent)
            : new(what, Knowledge.Weak, Collector, drop.CreditedEligibleKills, $"{percent}, measured in only {drop.CreditedEligibleKills} kills");
    }

    /// <summary>
    /// The quests that need this temporary item although the drop was recorded as an ordinary one: it only drops while one of them is active,
    /// and its recorded rate is diluted by the kills without them. Null or empty for every other drop.
    /// </summary>
    public static IReadOnlySet<int>? OnlyForQuests(GameDataCatalog catalog, CapturedDropStat drop) =>
        !drop.QuestGated && (drop.Temp || catalog.FindItem(drop.ItemID)?.Temp == true) ? catalog.QuestsRequiringTempItem(drop.ItemID) : null;

    private static string Seconds(double ms) => (ms / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s";
}
