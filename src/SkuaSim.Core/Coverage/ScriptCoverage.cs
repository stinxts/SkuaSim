using System.Globalization;
using SkuaSim.Core.Compilation;
using SkuaSim.Core.Data;
using SkuaSim.Core.Runtime;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Coverage;

/// <summary>One thing a script uses, and what is known about it. <see cref="Detail"/>: the gaps, or what is known.</summary>
public sealed record CoverageLine(string Kind, string Name, string? Map, Knowledge State, string Detail);

/// <summary>
/// Something a player with the Collector can do in the game to close a gap: <see cref="Subject"/> on <see cref="Map"/>, and why.
/// Reasons of one subject are kept apart, so that several scripts can be put together.
/// </summary>
public sealed record CaptureNeed(string Map, string Subject, Knowledge State, string Reason);

/// <summary>What a script uses against what is known, before a run (its text) and, if given, after one (what the run met).</summary>
public sealed record ScriptCoverage
{
    public required string ScriptPath { get; init; }
    public IReadOnlyList<CoverageLine> Lines { get; init; } = [];
    public IReadOnlyList<CaptureNeed> Needs { get; init; } = [];
    /// <summary>Monsters the script names on a captured map that has no such monster: a wrong name, or one that is not always there.</summary>
    public IReadOnlyList<MonsterPlace> NotOnMap { get; init; } = [];
    /// <summary>Calls whose map, monster or shop is only known when the script runs.</summary>
    public IReadOnlyList<UnresolvedUse> Unresolved { get; init; } = [];
    public IReadOnlyList<string> MissingIncludes { get; init; } = [];

    public int Count(Knowledge state) => Lines.Count(l => l.State == state);

    /// <summary>The least known thing; known when the script names nothing.</summary>
    public Knowledge State => Lines.Count == 0 ? Knowledge.Known : Lines.Max(l => l.State);

    /// <param name="className">The class that fights; null: it is not judged.</param>
    /// <param name="ran">A finished run of the script; what it met is added.</param>
    public static ScriptCoverage Of(ScriptUses uses, GameRecords records, string? className = null, SimulationReport? ran = null)
    {
        var lines = new List<CoverageLine>();
        var needs = new HashSet<CaptureNeed>();
        var notOnMap = new HashSet<MonsterPlace>();

        var fights = uses.Monsters.Concat(ran?.Fought.Select(f => new MonsterUse(f.Map, f.Monster, null, null)) ?? [])
            .Concat(ran?.RestsOn.Farmed.Select(f => new MonsterUse(f.From.Map, f.From.Monster, null, f.Item)) ?? [])
            .Concat(ran?.MapsVisited.Select(m => new MonsterUse(m, null, null, null)) ?? []).ToList();
        foreach (var onMap in fights.GroupBy(f => SimWorld.ParseMapRequest(f.Map).Name, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var map = records.Map(onMap.Key);
            lines.Add(LineOf(map, null));
            if (map.State == Knowledge.Missing)
            {
                // One visit shows the whole map, so its monsters are not asked for one by one.
                needs.Add(new(map.Name, "the whole map", Knowledge.Missing, "never captured: walk through its cells and fight there"));
                lines.AddRange(onMap.Where(f => f.Monster != null).Select(f => f.Monster!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)
                    .Select(m => new CoverageLine("monster", m, map.Name, Knowledge.Missing, "the map was never captured")));
                continue;
            }

            foreach (var fight in onMap.Where(f => f.Monster != null || f.MapId != null).GroupBy(f => f.Monster?.ToUpperInvariant() ?? $"#{f.MapId}").OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var first = fight.First();
                var monster = first.Monster != null ? records.Monster(first.Monster, map.Name) : records.Monster(map.Name, first.MapId!.Value);
                if (monster == null || monster.Facts.Any(f => f.What == GameRecords.NotThere))
                {
                    var name = first.Monster ?? $"monster number {first.MapId}";
                    lines.Add(new("monster", name, map.Name, Knowledge.Missing, "the captured map has no such monster"));
                    notOnMap.Add(new(map.Name, name));
                    continue;
                }
                var facts = monster.Facts.Where(f => f.What != GameRecords.Drops).ToList(); // the rates the script does not need stay out
                foreach (var gap in facts.Where(f => f.State != Knowledge.Known))
                    needs.Add(new(map.Name, monster.Name, gap.State, WhatToDo(gap)));
                foreach (var item in fight.Where(f => f.Item != null).Select(f => f.Item!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
                {
                    var rate = records.Drop(item, monster.Name, map.Name);
                    facts.Add(rate with { What = $"drop rate of {item}" });
                    if (rate.State != Knowledge.Known)
                        needs.Add(new(map.Name, monster.Name, rate.State, $"kill it {Collector.Models.DropRates.MinCreditedKillsForRate} times for {item}, with its quest active if it needs one ({rate.Note})"));
                }
                lines.Add(LineOf(monster with { Facts = facts }, map.Name));
            }
        }

        foreach (var shop in uses.Shops.Concat(ran?.ShopsOpened.Select(s => new ShopUse(s, null, null)) ?? []).GroupBy(s => s.ShopId).OrderBy(g => g.Key))
        {
            var record = records.Shop(shop.Key);
            var map = shop.Select(s => s.Map).Where(m => m != null).Order(StringComparer.Ordinal).FirstOrDefault();
            lines.Add(LineOf(record, map));
            if (record.State != Knowledge.Known)
                needs.Add(new(map ?? "", $"shop {shop.Key.ToString(CultureInfo.InvariantCulture)}", record.State, "open it once"));
        }

        if (className != null)
            lines.Add(LineOf(records.Class(className), null));

        return new ScriptCoverage
        {
            ScriptPath = uses.ScriptPath, Lines = lines, Unresolved = uses.Unresolved, MissingIncludes = uses.MissingIncludes,
            Needs = [.. needs.OrderByDescending(n => n.State).ThenBy(n => n.Map, StringComparer.Ordinal).ThenBy(n => n.Subject, StringComparer.Ordinal).ThenBy(n => n.Reason, StringComparer.Ordinal)],
            NotOnMap = [.. notOnMap.OrderBy(n => n.Map, StringComparer.Ordinal).ThenBy(n => n.Monster, StringComparer.Ordinal)]
        };
    }

    private static CoverageLine LineOf(GameRecord record, string? map) =>
        new(record.Kind, record.Name, map, record.State, string.Join("; ", (record.State == Knowledge.Known ? record.Facts : record.Gaps).Select(f => $"{f.What}: {f.Note}")));

    private static string WhatToDo(Evidence gap) => gap.What switch
    {
        GameRecords.Hp => "look at it once: " + gap.Note,
        "respawn" => $"kill it alone and wait for it {GameDataCatalog.MinSoloRespawns} times ({gap.Note})",
        "attacks" => $"let it hit you {GameDataCatalog.MinHits} times ({gap.Note})",
        _ => $"{gap.What}: {gap.Note}"
    };
}
