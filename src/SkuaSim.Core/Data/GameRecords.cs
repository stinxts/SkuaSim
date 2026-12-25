using System.Globalization;
using SkuaSim.Collector.Models;
using SkuaSim.Core.Scenarios;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Data;

/// <summary>
/// What is known about one map, monster, class, item or shop. <see cref="Seen"/> counts <see cref="SeenAs"/> (visits, kills, results...).
/// Worked out from the loaded data every time; it is never written anywhere.
/// </summary>
public sealed record GameRecord(string Kind, string Name, string Id, string Source, long Seen, string SeenAs, IReadOnlyList<Evidence> Facts)
{
    /// <summary>The state of the least known fact.</summary>
    public Knowledge State => Facts.Count == 0 ? Knowledge.Missing : Facts.Max(f => f.State);
    public IEnumerable<Evidence> Gaps => Facts.Where(f => f.State != Knowledge.Known);
}

/// <summary>
/// The records of the game: of everything in the loaded data (<see cref="Maps"/>, <see cref="Monsters"/>, <see cref="Classes"/>,
/// <see cref="Items"/>) or of one thing by name, also when nothing is known about it. A scenario's own maps and items count as known. Read-only.
/// </summary>
public sealed class GameRecords(GameDataCatalog data, AqwClassCatalog? wikiClasses = null, Scenario? scenario = null)
{
    private const string Cells = "cells and monsters", Origin = "where it comes from", What = "what it is", Damage = "damage, mana and healing";

    internal const string Hp = "HP", Drops = "drops";

    private readonly Lazy<ILookup<int, int>> _shopsOf = new(() => data.Captured.Shops.Values.SelectMany(s => s.Items.Select(i => (i.ID, Shop: s.ID))).Distinct().ToLookup(x => x.ID, x => x.Shop));
    private readonly Lazy<ILookup<int, int>> _questsGiving = new(() => data.Quests.Values.SelectMany(q => (q.Rewards ?? []).Where(r => r != null).Select(r => (r.ID, Quest: q.ID))).Distinct().ToLookup(x => x.ID, x => x.Quest));
    private readonly Lazy<ILookup<int, string>> _mapsGiving = new(() => data.Captured.Maps.Values.SelectMany(m => m.MapItems.Values.SelectMany(i => i.GrantedItemIDs.Select(id => (id, m.Name)))).Distinct().ToLookup(x => x.id, x => x.Name));

    public GameDataCatalog Data => data;

    public IEnumerable<GameRecord> Maps => data.Captured.Maps.Keys.Order(StringComparer.Ordinal).Select(Map);
    public IEnumerable<GameRecord> Monsters => data.Captured.Monsters.Values.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => Of(m, null));
    public IEnumerable<GameRecord> Classes => data.Captured.Classes.Keys.Concat(wikiClasses?.Classes.Select(c => c.BaseName) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Select(Class);
    public IEnumerable<GameRecord> Items => data.AllItems.OrderBy(i => i.ID).Select(i => Of(i, i.Name));

    private string SourceOf(string key) => data.IsOnlyShared(key) ? DataEvidence.Contribution : DataEvidence.Collector;

    // ---------------------------------------------------------------- maps

    public GameRecord Map(string name)
    {
        (name, _) = SimWorld.ParseMapRequest(name);
        var map = data.FindMap(name);
        if (scenario?.Maps.TryGetValue(name, out var setup) == true)
            return new("map", name, "", DataEvidence.Scenario, map?.Visits ?? 0, "visits",
                [new(Cells, Knowledge.Known, DataEvidence.Scenario, 1, $"{setup.Monsters.Count} monsters in the scenario" + (map == null ? "" : $" beside the {map.Monsters.Count} captured ones"))]);
        if (map == null)
            return new("map", name, "", DataEvidence.Invented, 0, "visits", [new(Cells, Knowledge.Missing, DataEvidence.Invented, 0, "the map was never captured")]);
        var source = SourceOf("map:" + name);
        return new("map", name, "", source, map.Visits, "visits", [new(Cells, Knowledge.Known, source, map.Visits, $"{map.Cells.Count} cells, {map.Monsters.Count} monsters")]);
    }

    // ---------------------------------------------------------------- monsters

    /// <summary>A monster by name, as it stands on <paramref name="map"/>; without a map the best known one of the name.</summary>
    public GameRecord Monster(string name, string? map = null)
    {
        var (mapName, _) = SimWorld.ParseMapRequest(map ?? "");
        if (scenario?.Maps.GetValueOrDefault(mapName)?.Monsters.FirstOrDefault(m => SimWorld.Eq(m.Name, name)) is { } setup)
        {
            var known = data.FindMonster(setup.Id ?? 0, setup.Name);
            var record = known == null ? null : Of(known, null);
            return new("monster", setup.Name, setup.Id?.ToString(CultureInfo.InvariantCulture) ?? "", DataEvidence.Scenario, known?.AllKillsObserved ?? 0, "kills",
                [new(Hp, Knowledge.Known, DataEvidence.Scenario, 1, setup.MaxHP?.ToString(CultureInfo.InvariantCulture) ?? "from its level"),
                    .. record?.Facts.Where(f => f.What != Hp) ?? [DataEvidence.Attacks(data, null), RespawnFact(null, null)]]);
        }
        if (mapName.Length > 0 && data.FindMap(mapName) is { } captured)
        {
            var spawn = captured.Monsters.Values.Where(m => SimWorld.Eq(m.Name.Trim(), name.Trim())).OrderByDescending(m => m.SoloRespawn?.Samples ?? 0).ThenByDescending(m => m.Respawn?.Samples ?? 0).ThenBy(m => m.MapID).FirstOrDefault();
            if (spawn == null)
                return new("monster", name, "", DataEvidence.Invented, 0, "kills", [new(NotThere, Knowledge.Missing, DataEvidence.Collector, captured.Visits, $"the captured map {mapName} has no monster of this name")]);
            return Of(data.FindMonster(spawn.MonsterID, spawn.Name), spawn);
        }
        return data.FindMonster(0, name) is { } anywhere ? Of(anywhere, null)
            : new("monster", name, "", DataEvidence.Invented, 0, "kills", [new(Hp, Knowledge.Missing, DataEvidence.Invented, 0, "the monster was never seen")]);
    }

    /// <summary>The gap of a monster that a captured map does not hold: another capture does not help when the script has the wrong name.</summary>
    public const string NotThere = "on this map";

    /// <summary>A monster by its place on a captured map (MonMapID).</summary>
    public GameRecord? Monster(string map, int mapId) =>
        data.FindMap(SimWorld.ParseMapRequest(map).Name)?.Monsters.GetValueOrDefault(mapId) is { } spawn ? Of(data.FindMonster(spawn.MonsterID, spawn.Name), spawn) : null;

    private Evidence RespawnFact(CapturedMapMonsterSpawn? spawn, CapturedMonster? monster) =>
        scenario?.World.MonsterRespawnSeconds is { } forced ? new("respawn", Knowledge.Known, DataEvidence.Scenario, 1, $"{forced.ToString(CultureInfo.InvariantCulture)} s") : DataEvidence.Respawn(spawn, monster);

    private GameRecord Of(CapturedMonster? monster, CapturedMapMonsterSpawn? spawn)
    {
        var hp = spawn is { MaxHP: > 0 } ? spawn.MaxHP : monster?.MaxHP ?? 0;
        var source = monster == null ? DataEvidence.Collector : SourceOf("monster:" + monster.Key);
        Evidence Sourced(Evidence e) => e.Source == DataEvidence.Collector ? e with { Source = source } : e;
        var facts = new List<Evidence>
        {
            hp > 0 ? new(Hp, Knowledge.Known, source, 1, hp.ToString("N0", CultureInfo.InvariantCulture)) : new(Hp, Knowledge.Missing, DataEvidence.Invented, 0, "its HP was never seen"),
            Sourced(DataEvidence.Attacks(data, monster)),
            Sourced(RespawnFact(spawn, monster))
        };
        if (monster is { Drops.Count: > 0 })
        {
            var rates = monster.Drops.Values.Select(d => DataEvidence.DropRate(data, d).State).ToList();
            var worst = rates.Max();
            facts.Add(new(Drops, worst, source, monster.CreditedKills,
                $"{rates.Count} known, {rates.Count(r => r == Knowledge.Known)} with a measured rate, {rates.Count(r => r == Knowledge.Weak)} with a weak one, {rates.Count(r => r == Knowledge.Missing)} without one"));
        }
        return new("monster", spawn?.Name ?? monster?.Name ?? "", (spawn?.MonsterID ?? monster?.ID ?? 0).ToString(CultureInfo.InvariantCulture), source, monster?.AllKillsObserved ?? 0, "kills", facts);
    }

    // ---------------------------------------------------------------- classes

    /// <summary>A class, with the data in the order the simulator takes it: its own sampler fights, those of a clone, group fights.</summary>
    public GameRecord Class(string name)
    {
        name = name.Trim();
        var own = data.FindClassProfile(name);
        var source = SourceOf("class:" + name);
        var others = ClassClones.OthersOf(wikiClasses, name);
        Evidence damage;
        long seen = 0;
        if (data.SamplerFights(own) is { } sampler)
            damage = new(Damage, Knowledge.Known, source, seen = SamplerView.Results(sampler.Profile), "from its class sampler fights");
        else if (others.Select(n => (Name: n, Fights: data.SamplerFights(data.FindClassProfile(n)))).FirstOrDefault(c => c.Fights != null) is { Fights: { } clone } from)
            damage = new(Damage, Knowledge.Known, source, seen = SamplerView.Results(clone.Profile), $"from the class sampler fights of {from.Name}, which has the same skills");
        else if (ClassClones.CapturedSkillSource(wikiClasses, data, name, own) is { Source.SkillCombatByProfile.Count: > 0 } group)
            damage = new(Damage, Knowledge.Weak, source, seen = SamplerView.Results(group.Source!), "only seen in group fights" + (group.CloneName is { } n ? $" of {n}" : "") + ", never by the class sampler");
        else
            damage = new(Damage, Knowledge.Missing, DataEvidence.Invented, 0, "nobody captured a fight of this class");
        var page = wikiClasses?.CanonicalPageOf(name) ?? wikiClasses?.PagesNamed(name).FirstOrDefault();
        var texts = page != null ? new Evidence("skill texts", Knowledge.Known, DataEvidence.Wiki, page.Skills.Count, $"{page.Skills.Count} skills")
            : new("skill texts", Knowledge.Weak, DataEvidence.Invented, 0, "no wiki page of this class was read");
        return new("class", name, "", damage.State != Knowledge.Missing ? source : page != null ? DataEvidence.Wiki : DataEvidence.Invented, seen, "results", [damage, texts]);
    }

    // ---------------------------------------------------------------- items and shops

    public GameRecord Item(string name) =>
        data.FindItem(name) is { } known ? Of(known, name)
        : scenario != null && scenario.Inventory.Concat(scenario.Bank).Concat(scenario.House).Any(i => SimWorld.Eq(i.Name ?? "", name))
            ? new("item", name, "", DataEvidence.Scenario, 1, "times", [new(What, Knowledge.Known, DataEvidence.Scenario, 1, "in the scenario")])
            : new("item", name, "", DataEvidence.Invented, 0, "times", [new(What, Knowledge.Missing, DataEvidence.Invented, 0, "no collector and no quest names this item")]);

    private GameRecord Of(ItemInfo item, string name)
    {
        var key = "item:" + item.ID.ToString(CultureInfo.InvariantCulture);
        var source = item.Source == DataSource.QuestData ? DataEvidence.QuestFile : SourceOf(key);
        var facts = new List<Evidence> { new(What, Knowledge.Known, source, 1, $"{item.Category}{(item.Temp ? ", temporary" : "")}") };

        var drops = data.DropSources(item.ID);
        var shops = _shopsOf.Value[item.ID].Order().ToList();
        var quests = _questsGiving.Value[item.ID].Order().ToList();
        var maps = _mapsGiving.Value[item.ID].Order(StringComparer.Ordinal).ToList();
        var ways = new List<string>();
        if (shops.Count > 0)
            ways.Add($"shop {Few(shops.Select(s => s.ToString(CultureInfo.InvariantCulture)))}");
        if (quests.Count > 0)
            ways.Add($"reward of quest {Few(quests.Select(q => q.ToString(CultureInfo.InvariantCulture)))}");
        if (maps.Count > 0)
            ways.Add($"lies on {Few(maps)}");
        var rates = drops.Select(m => (Monster: m.Name, Rate: DataEvidence.DropRate(data, m.Drops[item.ID]))).OrderBy(r => r.Rate.State).ThenByDescending(r => r.Rate.Seen).ThenBy(r => r.Monster, StringComparer.Ordinal).ToList();
        if (rates.Count > 0)
            ways.Add($"drops from {Few(rates.Select(r => r.Monster).Distinct())}: {rates[0].Rate.Note}");
        var state = shops.Count + quests.Count + maps.Count > 0 ? Knowledge.Known : rates.Count > 0 ? rates[0].Rate.State : Knowledge.Missing;
        facts.Add(new(Origin, state, ways.Count == 0 ? DataEvidence.Invented : shops.Count + maps.Count + rates.Count == 0 ? DataEvidence.QuestFile : source, ways.Count,
            ways.Count == 0 ? "nobody saw where it comes from" : string.Join("; ", ways)));

        if (data.Usables.Find(item.ID, item.Name, item.Category) is { } usable)
            facts.Add(new("effect", !usable.HasKnownEffect ? Knowledge.Missing : usable.Unknown.Count > 0 ? Knowledge.Weak : Knowledge.Known,
                usable.WikiNote != null ? DataEvidence.Wiki : usable.HasKnownEffect ? source : DataEvidence.Invented, 1,
                usable.Unknown.Count > 0 ? string.Join("; ", usable.Unknown) : usable.Text));
        return new("item", name, item.ID.ToString(CultureInfo.InvariantCulture), source, rates.Sum(r => r.Rate.Seen), "kills of what drops it", facts);
    }

    private static string Few(IEnumerable<string> names)
    {
        var all = names.ToList();
        return string.Join(", ", all.Take(3)) + (all.Count > 3 ? $" and {all.Count - 3} more" : "");
    }

    /// <summary>The chance that <paramref name="monster"/> drops <paramref name="item"/>.</summary>
    public Evidence Drop(string item, string monster, string? map)
    {
        const string what = "drop rate";
        if (scenario?.Maps.GetValueOrDefault(SimWorld.ParseMapRequest(map ?? "").Name)?.Monsters.Any(m => SimWorld.Eq(m.Name, monster) && m.Drops.ContainsKey(item)) == true)
            return new(what, Knowledge.Known, DataEvidence.Scenario, 1, "given by the scenario");
        if (data.FindItem(item) is not { } info)
            return new(what, Knowledge.Missing, DataEvidence.Invented, 0, "nobody saw this item");
        var sources = data.DropSources(info.ID);
        var here = sources.Where(m => SimWorld.Eq(m.Name.Trim(), monster.Trim())).Select(m => m.Drops[info.ID]).Select(d => DataEvidence.DropRate(data, d)).OrderBy(e => e.State).ThenByDescending(e => e.Seen).FirstOrDefault();
        if (here != null)
            return here;
        return sources.Count > 0 ? new(what, Knowledge.Missing, DataEvidence.Collector, sources.Count, $"seen dropping from {Few(sources.Select(s => s.Name).Distinct().Order(StringComparer.Ordinal))}, never from {monster}")
            : new(what, Knowledge.Missing, DataEvidence.Invented, 0, "nobody saw it drop");
    }

    public GameRecord Shop(int id)
    {
        var name = id.ToString(CultureInfo.InvariantCulture);
        if (data.Captured.Shops.GetValueOrDefault(id) is not { } shop)
            return new("shop", name, name, DataEvidence.Invented, 0, "times", [new("items and prices", Knowledge.Missing, DataEvidence.Invented, 0, "the shop was never opened by a collector")]);
        var source = SourceOf("shop:" + name);
        var facts = new List<Evidence> { new("items and prices", Knowledge.Known, source, 1, $"{shop.Items.Count} items") };
        // Collected before the amount was read (schema 8): inks and other stacks come several at a time, and one is assumed.
        if (shop.Items.Count(i => i.Quantity == null && i.MaxStack > 1) is > 0 and var stacks)
            facts.Add(new("amount per purchase", Knowledge.Weak, source, 0, $"not recorded for {stacks} items that stack, so one per purchase is assumed"));
        return new("shop", shop.Name, name, source, 1, "times", facts);
    }
}
