using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

public enum WikiFetchOutcome
{
    /// <summary>Served from the local cache, no request made.</summary>
    Cached,
    Downloaded,
    /// <summary>Revalidated with If-None-Match / If-Modified-Since and unchanged (HTTP 304).</summary>
    NotModified,
    /// <summary>The wiki has no such page (HTTP 404, also cached so it is not asked again).</summary>
    NotFound,
    /// <summary>This run's request budget (--max) is used up; nothing was sent.</summary>
    BudgetExhausted,
    /// <summary>The wiki asked us to stop (429/503/5xx) or the network failed: no more requests this run.</summary>
    Stopped,
    /// <summary>robots.txt disallows the path.</summary>
    Disallowed
}

public sealed record WikiFetchResult(string Slug, WikiFetchOutcome Outcome, string? Html, DateTime? FetchedUtc);

/// <summary>
/// Downloads AQW Wiki pages politely, as the user asked (2026-12-09): one request at a time with at least
/// <see cref="MinInterval"/> between requests (also across runs, through a timestamp file), a generic User-Agent,
/// a disk cache that is never downloaded again unless a refresh is asked (then with ETag / Last-Modified), robots.txt
/// honoured, a hard per-run request budget, and a full stop on 429 / 503 / other server errors.
/// </summary>
public sealed class AqwWikiFetcher : IDisposable
{
    /// <summary>Generic: names the tool, nothing about the user or the machine.</summary>
    public const string UserAgent = "Mozilla/5.0 (compatible; SkuaSim-ClassCatalog)";
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan RobotsMaxAge = TimeSpan.FromDays(7);

    private readonly HttpClient _http;
    private readonly string _cacheDir;
    private readonly TimeSpan _interval;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly Func<DateTime> _utcNow;
    private DateTime? _lastRequestUtc;
    private RobotsRules? _robots;

    public int Budget { get; }
    public int RequestsMade { get; private set; }
    public bool Stopped { get; private set; }
    public string? StopReason { get; private set; }
    /// <summary>Every URL actually requested this run, in order (for the report).</summary>
    public List<string> RequestLog { get; } = new();

    /// <param name="cacheDir">Folder for pages/, robots.txt and the last-request timestamp.</param>
    /// <param name="budget">Most HTTP requests this run (robots.txt included).</param>
    /// <param name="interval">Pause between requests; never below <see cref="MinInterval"/>.</param>
    /// <param name="handler">Test seam: a fake handler instead of the network.</param>
    /// <param name="delay">Test seam: how to wait (default Task.Delay).</param>
    /// <param name="utcNow">Test seam: the clock (default DateTime.UtcNow; this is a download tool, not a simulation).</param>
    public AqwWikiFetcher(string cacheDir, int budget, TimeSpan? interval = null, HttpMessageHandler? handler = null,
        Func<TimeSpan, Task>? delay = null, Func<DateTime>? utcNow = null)
    {
        _cacheDir = cacheDir;
        Budget = Math.Max(0, budget);
        _interval = interval is { } i && i > MinInterval ? i : MinInterval;
        _delay = delay ?? (t => Task.Delay(t));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _http = handler != null ? new HttpClient(handler, disposeHandler: false) : new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        Directory.CreateDirectory(PagesDir);
    }

    public void Dispose() => _http.Dispose();

    private string PagesDir => Path.Combine(_cacheDir, "pages");
    private string HtmlPath(string slug) => Path.Combine(PagesDir, AqwClassNames.CacheFileStem(slug) + ".html");
    private string MetaPath(string slug) => Path.Combine(PagesDir, AqwClassNames.CacheFileStem(slug) + ".meta.json");
    private string LastRequestPath => Path.Combine(_cacheDir, "last_request_utc.txt");

    /// <summary>The cached copy of a page, if any (no network).</summary>
    public WikiFetchResult? FromCache(string slug)
    {
        if (!AqwClassNames.IsFetchablePath(slug) || ReadMeta(slug) is not { } meta)
            return null;
        if (meta.StatusCode == 404)
            return new WikiFetchResult(slug, WikiFetchOutcome.NotFound, null, meta.FetchedUtc);
        return File.Exists(HtmlPath(slug))
            ? new WikiFetchResult(slug, WikiFetchOutcome.Cached, File.ReadAllText(HtmlPath(slug)), meta.FetchedUtc)
            : null;
    }

    /// <summary>
    /// A page by slug: from the cache when present (and <paramref name="refresh"/> is false), else one polite request.
    /// </summary>
    public async Task<WikiFetchResult> GetPageAsync(string slug, bool refresh = false, CancellationToken token = default)
    {
        if (!AqwClassNames.IsFetchablePath(slug))
            throw new ArgumentException($"Not a plain wiki page name: '{slug}'.", nameof(slug));
        var cached = FromCache(slug);
        if (cached != null && !refresh)
            return cached;
        if (Stopped)
            return new WikiFetchResult(slug, WikiFetchOutcome.Stopped, cached?.Html, cached?.FetchedUtc);

        if (!await EnsureRobotsAsync(token).ConfigureAwait(false))
            return new WikiFetchResult(slug, Stopped ? WikiFetchOutcome.Stopped : WikiFetchOutcome.BudgetExhausted, cached?.Html, cached?.FetchedUtc);
        if (_robots != null && !_robots.Allows("/" + slug))
            return new WikiFetchResult(slug, WikiFetchOutcome.Disallowed, cached?.Html, cached?.FetchedUtc);
        if (RequestsMade >= Budget)
            return new WikiFetchResult(slug, WikiFetchOutcome.BudgetExhausted, cached?.Html, cached?.FetchedUtc);

        var meta = ReadMeta(slug);
        using var request = new HttpRequestMessage(HttpMethod.Get, WikiSourceInfo.BaseUrl + "/" + slug);
        if (cached?.Html != null && meta != null)
        {
            if (!string.IsNullOrEmpty(meta.ETag))
                request.Headers.TryAddWithoutValidation("If-None-Match", meta.ETag);
            if (!string.IsNullOrEmpty(meta.LastModified))
                request.Headers.TryAddWithoutValidation("If-Modified-Since", meta.LastModified);
        }
        var response = await SendAsync(request, token).ConfigureAwait(false);
        if (response == null)
            return new WikiFetchResult(slug, WikiFetchOutcome.Stopped, cached?.Html, cached?.FetchedUtc);
        using (response)
        {
            var now = _utcNow();
            switch (response.StatusCode)
            {
                case HttpStatusCode.NotModified when cached?.Html != null:
                    WriteMeta(slug, meta! with { FetchedUtc = now });
                    return new WikiFetchResult(slug, WikiFetchOutcome.NotModified, cached.Html, now);
                case HttpStatusCode.NotFound:
                    WriteMeta(slug, new PageMeta(WikiSourceInfo.BaseUrl + "/" + slug, now, 404, null, null));
                    return new WikiFetchResult(slug, WikiFetchOutcome.NotFound, null, now);
                case HttpStatusCode.OK:
                    var html = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    File.WriteAllText(HtmlPath(slug), html);
                    WriteMeta(slug, new PageMeta(WikiSourceInfo.BaseUrl + "/" + slug, now, 200,
                        response.Headers.ETag?.ToString(), response.Content.Headers.LastModified?.ToString("R", CultureInfo.InvariantCulture)));
                    return new WikiFetchResult(slug, WikiFetchOutcome.Downloaded, html, now);
                default:
                    Stop($"HTTP {(int)response.StatusCode} for /{slug}");
                    return new WikiFetchResult(slug, WikiFetchOutcome.Stopped, cached?.Html, cached?.FetchedUtc);
            }
        }
    }

    /// <summary>One request, after the polite pause. 429/503/5xx stop the run; a network error stops it too.</summary>
    private async Task<HttpResponseMessage?> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var last = _lastRequestUtc ?? ReadLastRequest();
        if (last is { } l)
        {
            var wait = l + _interval - _utcNow();
            if (wait > TimeSpan.Zero)
                await _delay(wait).ConfigureAwait(false);
        }
        RequestsMade++;
        RequestLog.Add(request.RequestUri!.ToString());
        try
        {
            var response = await _http.SendAsync(request, token).ConfigureAwait(false);
            MarkRequest();
            var code = (int)response.StatusCode;
            if (code is 429 or 503 || code >= 500)
            {
                var retry = response.Headers.RetryAfter is { } ra ? $" (Retry-After: {ra})" : "";
                Stop($"the wiki answered HTTP {code}{retry} for {request.RequestUri}; stopping politely");
                response.Dispose();
                return null;
            }
            return response;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            MarkRequest();
            Stop($"network error for {request.RequestUri}: {ex.Message}");
            return null;
        }
    }

    private void MarkRequest()
    {
        _lastRequestUtc = _utcNow();
        try { File.WriteAllText(LastRequestPath, _lastRequestUtc.Value.ToString("O", CultureInfo.InvariantCulture)); }
        catch (IOException) { }
    }

    private DateTime? ReadLastRequest()
    {
        try
        {
            return File.Exists(LastRequestPath) && DateTime.TryParse(File.ReadAllText(LastRequestPath).Trim(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var t) ? t.ToUniversalTime() : null;
        }
        catch (IOException) { return null; }
    }

    private void Stop(string reason)
    {
        Stopped = true;
        StopReason ??= reason;
    }

    /// <summary>Loads robots.txt from the cache (fresh for 7 days) or downloads it. False when no request may be made.</summary>
    private async Task<bool> EnsureRobotsAsync(CancellationToken token)
    {
        if (_robots != null)
            return true;
        var path = Path.Combine(_cacheDir, "robots.txt");
        var stamp = Path.Combine(_cacheDir, "robots.fetched_utc.txt");
        if (File.Exists(path) && File.Exists(stamp) &&
            DateTime.TryParse(File.ReadAllText(stamp).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) &&
            _utcNow() - at.ToUniversalTime() < RobotsMaxAge)
        {
            _robots = RobotsRules.Parse(File.ReadAllText(path), UserAgent);
            return true;
        }
        if (RequestsMade >= Budget)
            return false;
        using var request = new HttpRequestMessage(HttpMethod.Get, WikiSourceInfo.BaseUrl + "/robots.txt");
        var response = await SendAsync(request, token).ConfigureAwait(false);
        if (response == null)
            return false;
        using (response)
        {
            string text;
            if (response.StatusCode == HttpStatusCode.OK)
                text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            else if (response.StatusCode == HttpStatusCode.NotFound)
                text = "";
            else
            {
                Stop($"robots.txt answered HTTP {(int)response.StatusCode}; not crawling without it");
                return false;
            }
            File.WriteAllText(path, text);
            File.WriteAllText(stamp, _utcNow().ToString("O", CultureInfo.InvariantCulture));
            _robots = RobotsRules.Parse(text, UserAgent);
            return true;
        }
    }

    // ------------------------------------------------------------------ Cache metadata

    private sealed record PageMeta(string Url, DateTime FetchedUtc, int StatusCode, string? ETag, string? LastModified);

    private PageMeta? ReadMeta(string slug)
    {
        var path = MetaPath(slug);
        if (!File.Exists(path))
            return null;
        try { return JsonSerializer.Deserialize<PageMeta>(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    private void WriteMeta(string slug, PageMeta meta) =>
        File.WriteAllText(MetaPath(slug), JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
}

/// <summary>
/// The subset of robots.txt the importer needs: the group for our agent (else "*"), Allow/Disallow with '*' and '$',
/// longest match wins, Allow wins a tie.
/// </summary>
public sealed class RobotsRules
{
    private readonly List<(bool Allow, Regex Pattern, int Length)> _rules = new();

    public static RobotsRules Parse(string text, string userAgent)
    {
        var groups = new List<(List<string> Agents, List<(bool, string)> Rules)>();
        (List<string> Agents, List<(bool, string)> Rules)? current = null;
        var lastWasAgent = false;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0)
                continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (key == "user-agent")
            {
                if (current == null || !lastWasAgent)
                {
                    current = (new List<string>(), new List<(bool, string)>());
                    groups.Add(current.Value);
                }
                current.Value.Agents.Add(value.ToLowerInvariant());
                lastWasAgent = true;
                continue;
            }
            lastWasAgent = false;
            if (current != null && key is "allow" or "disallow")
                current.Value.Rules.Add((key == "allow", value));
        }
        var token = userAgent.ToLowerInvariant();
        var chosen = groups.FirstOrDefault(g => g.Agents.Any(a => a != "*" && token.Contains(a, StringComparison.Ordinal)));
        if (chosen.Agents == null)
            chosen = groups.FirstOrDefault(g => g.Agents.Contains("*"));
        var rules = new RobotsRules();
        if (chosen.Rules != null)
            foreach (var (allow, path) in chosen.Rules.Where(r => r.Item2.Length > 0))
            {
                var pattern = "^" + Regex.Escape(path).Replace(@"\*", ".*");
                if (pattern.EndsWith(@"\$", StringComparison.Ordinal))
                    pattern = pattern[..^2] + "$";
                rules._rules.Add((allow, new Regex(pattern, RegexOptions.CultureInvariant), path.Length));
            }
        return rules;
    }

    public bool Allows(string path)
    {
        var best = _rules.Where(r => r.Pattern.IsMatch(path))
            .OrderByDescending(r => r.Length).ThenByDescending(r => r.Allow)
            .FirstOrDefault();
        return best.Pattern == null || best.Allow;
    }
}
