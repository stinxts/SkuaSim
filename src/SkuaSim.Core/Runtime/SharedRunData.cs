using System.Collections.Concurrent;
using SkuaSim.Core.Data;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>
/// Data files read once for many runs (<see cref="SimulationRunOptions.Shared"/>), also for runs in parallel: nothing writes to them after they
/// are loaded. All runs then see the same data, although a Collector may be writing gamedata.json meanwhile. Without it each run reads its own.
/// </summary>
public sealed class SharedRunData
{
    private readonly ConcurrentDictionary<string, Lazy<object?>> _loaded = new(StringComparer.OrdinalIgnoreCase);

    private T Once<T>(string key, Func<T> load) => (T)_loaded.GetOrAdd(key, _ => new Lazy<object?>(() => load())).Value!;

    internal GameDataCatalog Catalog(string? gameDataPath, string? questDataPath, bool includeContributions) =>
        Once($"catalog|{gameDataPath}|{questDataPath}|{includeContributions}", () => GameDataCatalog.Load(gameDataPath, questDataPath, includeContributions));

    internal CapturePing Ping(GameDataCatalog catalog) => Once($"ping|{catalog.CapturedPath}|{catalog.Contributions.Count}", () => new CapturePing(catalog.Captured));

    internal ClassSpecsFile? ClassSpecs(string path) => Once("specs|" + path, () => ClassSpecsFile.TryLoad(path));

    internal (AqwClassCatalog? Catalog, ClassCategoryIndex? Categories) ClassCatalog(string path) =>
        Once("classes|" + path, () => LoadClasses(path));

    internal static (AqwClassCatalog? Catalog, ClassCategoryIndex? Categories) LoadClasses(string path) =>
        AqwClassCatalog.TryLoad(path) is { } catalog ? (catalog, ClassCategoryIndex.FromCatalog(catalog)) : (null, null);

    internal AdvancedSkillSets AdvancedSkills(IReadOnlyList<string> paths, Action<string> warn)
    {
        var (sets, warnings) = Once("skills|" + string.Join("|", paths), () =>
        {
            var said = new List<string>();
            return (AdvancedSkillSets.Load(paths, said.Add), said);
        });
        warnings.ForEach(warn);
        return sets;
    }

    /// <summary>The catalogs loaded so far, for the check that nothing changed them.</summary>
    public IEnumerable<GameDataCatalog> Catalogs => _loaded.Values.Where(v => v.IsValueCreated).Select(v => v.Value).OfType<GameDataCatalog>();
}
