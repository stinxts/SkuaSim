using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SkuaSim.Core.Runtime;

/// <summary>What the first line of a timeline says about its run. Names and paths of the PC never get here.</summary>
public sealed record TimelineHeader(string Script, string? Scenario, int Seed, DateTime? StartUtc, string DataSource)
{
    /// <summary>How many accounts write into the file; <see cref="RunEvent.Actor"/> tells them apart.</summary>
    public int Accounts { get; init; } = 1;
}

/// <summary>
/// The timeline file (<c>skuasim run --timeline</c>): JSON Lines, first a header, then the events in order, at the end the time tables (with
/// several accounts: one line of them where each account ends).
/// Written as a stream. It holds nothing of the PC or the wall clock, so two equal runs give the same bytes.
/// </summary>
internal sealed class TimelineWriter : IDisposable
{
    public const int FormatVersion = 1;

    private static readonly JsonEncodedText[] KindNames = [.. Enum.GetValues<RunEventKind>().Select(k => JsonEncodedText.Encode(Camel(k.ToString())))];

    private readonly ArrayBufferWriter<byte> _line = new(512);
    private readonly Utf8JsonWriter _json;
    private readonly long _maxEvents;
    private readonly bool _severalAccounts;
    // Several accounts write in turn; only a background task that lost its turn can come at the same moment as another account.
    private readonly object _gate = new();
    private Stream? _file;

    public TimelineWriter(string path, TimelineHeader header, long maxEvents)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        _file = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        _maxEvents = maxEvents;
        _severalAccounts = header.Accounts > 1;
        _json = new Utf8JsonWriter(_line, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        Line(json =>
        {
            json.WriteString("kind", "header");
            json.WriteNumber("format", FormatVersion);
            json.WriteString("script", header.Script);
            if (header.Scenario != null)
                json.WriteString("scenario", header.Scenario);
            json.WriteNumber("seed", header.Seed);
            if (header.StartUtc is { } start)
                json.WriteString("startUtc", start.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
            json.WriteString("data", header.DataSource);
            if (_severalAccounts)
                json.WriteNumber("accounts", header.Accounts);
        });
    }

    public long Events { get; private set; }

    /// <summary>Why events are missing in the file; null when it holds them all.</summary>
    public string? Cut { get; private set; }

    public void Write(in RunEvent e)
    {
        lock (_gate)
            WriteLocked(e);
    }

    private void WriteLocked(in RunEvent e)
    {
        if (_file == null || Cut != null)
            return;
        if (Events >= _maxEvents)
        {
            var at = e.T;
            Cut = $"the limit of {_maxEvents.ToString(System.Globalization.CultureInfo.InvariantCulture)} events was reached";
            Line(json =>
            {
                json.WriteNumber("t", at);
                json.WriteString("kind", "cut");
                json.WriteString("reason", Cut);
            });
            return;
        }
        Events++;
        _json.WriteStartObject();
        _json.WriteNumber("t", e.T);
        _json.WriteString("kind", KindNames[(int)e.Kind]);
        _json.WriteNumber("actor", e.Actor);
        Text("source", e.Source);
        Number("sourceId", e.SourceId, 0);
        Text("target", e.Target);
        Number("targetId", e.TargetId, 0);
        Number("skill", e.Skill, -1);
        Text("skillName", e.SkillName);
        if (e.Amount is { } amount)
            _json.WriteNumber("amount", amount);
        if (e.Crit)
            _json.WriteBoolean("crit", true);
        Number("hpLeft", e.HpLeft, -1);
        Text("item", e.Item);
        Number("itemId", e.ItemId, 0);
        Number("quantity", e.Quantity, 0);
        Number("questId", e.QuestId, 0);
        Text("quest", e.Quest);
        Text("map", e.Map);
        Text("cell", e.Cell);
        Text("reason", e.Reason);
        Number("until", e.UntilMs, -1);
        _json.WriteEndObject();
        EndLine();
    }

    /// <summary>The last line of an account, also in a file that was cut: the full time tables.</summary>
    public void WriteTimes(TimeReport time, int account)
    {
        lock (_gate)
            Line(json => Times(json, time, account));
    }

    private void Times(Utf8JsonWriter json, TimeReport time, int account)
    {
        json.WriteNumber("t", time.TotalMs);
        json.WriteString("kind", "time");
        if (_severalAccounts)
            json.WriteNumber("actor", account);
        Uses(json, "uses", time.Uses);
        foreach (var (name, rows) in new[] { ("skuaWaits", time.SkuaWaits), ("maps", time.Maps), ("monsters", time.Monsters), ("items", time.Items), ("quests", time.Quests) })
        {
            json.WriteStartArray(name);
            foreach (var row in rows)
            {
                json.WriteStartObject();
                json.WriteString("name", row.Name);
                json.WriteNumber("ms", row.Ms);
                Uses(json, "uses", row.ByUse);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
    }

    private static void Uses(Utf8JsonWriter json, string name, IReadOnlyDictionary<TimeUse, long> uses)
    {
        json.WriteStartObject(name);
        foreach (var (use, ms) in uses.OrderBy(u => u.Key))
            json.WriteNumber(Camel(use.ToString()), ms);
        json.WriteEndObject();
    }

    public static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    private void Text(string name, string? value)
    {
        if (value != null)
            _json.WriteString(name, value);
    }

    private void Number(string name, long value, long nothing)
    {
        if (value != nothing)
            _json.WriteNumber(name, value);
    }

    private void Line(Action<Utf8JsonWriter> body)
    {
        _json.WriteStartObject();
        body(_json);
        _json.WriteEndObject();
        EndLine();
    }

    private void EndLine()
    {
        _json.Flush();
        _line.GetSpan(1)[0] = (byte)'\n';
        _line.Advance(1);
        try
        {
            _file?.Write(_line.WrittenSpan);
        }
        catch (IOException ex) // a full disk ends the file, not the run
        {
            Fail(ex);
        }
        _line.ResetWrittenCount();
        _json.Reset();
    }

    private void Fail(IOException ex)
    {
        Cut = $"the file could not be written ({ex.GetType().Name})";
        var file = _file;
        _file = null;
        try { file?.Dispose(); } catch (IOException) { }
    }

    public void Dispose()
    {
        try
        {
            _file?.Dispose();
        }
        catch (IOException ex)
        {
            Fail(ex);
        }
        _file = null;
    }
}
