using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

/// <summary>What one AQW Wiki item page says about an item's effect: the description and the effect lines of the page's notes.</summary>
public sealed record UsableItemWikiEntry(string Name, string Page, DateTime FetchedUtc, string Description, IReadOnlyList<string> Notes);

/// <summary>
/// The wiki's effect texts of usable items (<c>data\aqw_items.json</c>, next to <c>gamedata.json</c>), written by
/// <c>skuasim items-update</c>. The last source of <see cref="UsableItemCatalog"/>, after packets and the item's own text.
/// A run only reads this file; without it nothing changes.
/// </summary>
public sealed partial class UsableItemWiki
{
    public const string DefaultFileName = "aqw_items.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public WikiSourceInfo Source { get; set; } = new();
    public List<UsableItemWikiEntry> Items { get; set; } = [];

    public static UsableItemWiki? TryLoad(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try { return JsonSerializer.Deserialize<UsableItemWiki>(File.ReadAllText(path), Json); }
        catch (JsonException) { return null; }
    }

    public void Save(string path)
    {
        Items = Items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json).Replace("\r\n", "\n") + "\n");
    }

    public UsableItemWikiEntry? Find(string name) => Items.FirstOrDefault(i => string.Equals(i.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- one page

    [GeneratedRegex(@"<(br|/p|/li|/div|/tr|/ul|ul)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnds();

    [GeneratedRegex(@"<(script|style)\b.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Scripts();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    /// <summary>The starts of the note lines that describe an effect; every other line (shops, quests, thanks) is left out.</summary>
    [GeneratedRegex(@"^(?:Applies|Effect lasts|Cooldown|Reduces|Removes|Deals|Stun lasts|Damage Over Time lasts|Has a chance)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EffectLine();

    /// <summary>The description and effect notes of an item page; null when the page is not one item (no description).</summary>
    public static (string Description, List<string> Notes)? ReadPage(string html)
    {
        var start = html.IndexOf("id=\"page-content\"", StringComparison.Ordinal);
        if (start < 0)
            return null;
        start = html.IndexOf('>', start) + 1;
        var end = html.IndexOf("page-info-break", start, StringComparison.Ordinal);
        var body = html[start..(end < 0 ? html.Length : end)];
        var lines = WebUtility.HtmlDecode(Tags().Replace(BlockEnds().Replace(Scripts().Replace(body, " "), "\n"), ""))
            .Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var at = lines.FindIndex(l => l.StartsWith("Description:", StringComparison.OrdinalIgnoreCase));
        if (at < 0)
            return null;
        var notes = lines.Skip(at + 1)
            .Select(l => l.StartsWith("Note:", StringComparison.OrdinalIgnoreCase) || l.StartsWith("Notes:", StringComparison.OrdinalIgnoreCase) ? l[(l.IndexOf(':') + 1)..].Trim() : l)
            .Where(l => EffectLine().IsMatch(l)).ToList();
        return (lines[at]["Description:".Length..].Trim(), notes);
    }

    [GeneratedRegex("href=\"/(?<slug>[a-z0-9-]+)\"")]
    private static partial Regex Links();

    /// <summary>The variant pages a disambiguation page points to ("-1", "-ac", "-non-ac"); empty for any other page.</summary>
    public static List<string> Variants(string slug, string html) =>
        !html.Contains("usually refers to", StringComparison.OrdinalIgnoreCase)
            ? []
            : Links().Matches(html).Select(m => m.Groups["slug"].Value)
                .Where(s => s.StartsWith(slug + "-", StringComparison.Ordinal) && Regex.IsMatch(s[(slug.Length + 1)..], @"^(\d+|ac|non-ac)$"))
                .Distinct().ToList();

    // ---------------------------------------------------------------- update

    public sealed record UpdateResult(int Wanted, int Written, IReadOnlyList<string> Skipped);

    /// <summary>
    /// Looks up one page per action of the usable items the data does not fully tell, through the fetcher's rules (cache first,
    /// request budget, stop on a refusal). Entries found earlier are kept.
    /// </summary>
    public async Task<UpdateResult> UpdateAsync(UsableItemCatalog catalog, AqwWikiFetcher fetcher, CancellationToken token = default)
    {
        var wanted = catalog.All.Where(i => i.Unknown.Count > 0 || i.CooldownMs == null)
            .GroupBy(i => i.ActionId).OrderBy(g => g.Key).ToList();
        var written = 0;
        var skipped = new List<string>();
        foreach (var action in wanted)
        {
            // Items of one action share their effect, so one page is enough: the ones already on disk are tried first, then at
            // most one that has to be downloaded.
            var order = action.OrderBy(i => i.ItemId).ToList();
            var onDisk = order.Where(i => fetcher.FromCache(AqwClassNames.Slugify(i.Name)) != null).ToList();
            UsableItemWikiEntry? entry = null;
            var reasons = new List<string>();
            foreach (var item in onDisk.Concat(order.Except(onDisk).Take(1)))
            {
                var (found, why) = await ReadItemAsync(item, fetcher, token).ConfigureAwait(false);
                if ((entry = found) != null)
                    break;
                reasons.Add($"{item.Name}: {why}");
            }
            if (entry == null)
            {
                skipped.Add(string.Join("; ", reasons));
                continue;
            }
            Items.RemoveAll(i => string.Equals(i.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
            Items.Add(entry);
            written++;
        }
        return new(wanted.Count, written, skipped);
    }

    private static string Letters(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static async Task<(UsableItemWikiEntry? Entry, string Why)> ReadItemAsync(UsableItem item, AqwWikiFetcher fetcher, CancellationToken token)
    {
        var slug = AqwClassNames.Slugify(item.Name);
        var page = await fetcher.GetPageAsync(slug, token: token).ConfigureAwait(false);
        if (page.Html == null)
            return (null, $"/{slug}: {page.Outcome}");
        var slugs = Variants(slug, page.Html);
        var read = new List<(string Slug, DateTime At, string Description, List<string> Notes)>();
        foreach (var candidate in slugs.Count == 0 ? [slug] : slugs)
        {
            var result = candidate == slug ? page : await fetcher.GetPageAsync(candidate, token: token).ConfigureAwait(false);
            if (result.Html != null && ReadPage(result.Html) is { } text)
                read.Add((candidate, result.FetchedUtc ?? default, text.Description, text.Notes));
        }
        // Variants: the one with the item's own text; without a text, every variant has to say the same.
        var matching = item.Text.Length == 0 ? [] : read.Where(r => Letters(r.Description) == Letters(item.Text)).ToList();
        if (matching.Count == 0)
        {
            if (read.Count < Math.Max(1, slugs.Count(s => s.EndsWith("ac", StringComparison.Ordinal))) ||
                read.Select(r => Letters(r.Description + string.Concat(r.Notes))).Distinct().Count() != 1 ||
                (slugs.Count > 0 && item.Text.Length > 0))
                return (null, $"/{slug}: {(read.Count == 0 ? "not an item page" : "it is not clear which of the wiki's variants this item is")}");
            matching = read;
        }
        var chosen = matching[0];
        return (new(item.Name, chosen.Slug, chosen.At, chosen.Description, chosen.Notes), "");
    }
}
