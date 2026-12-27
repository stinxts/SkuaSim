using System.Text.RegularExpressions;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Runtime;

/// <summary>What led to a death, a stall, an exception or a limit: the last events before it. Deaths with the same cause are one entry.</summary>
public sealed class RunIncident
{
    /// <summary>"death", or the outcome of the run.</summary>
    public required string Kind { get; init; }
    public required string Cause { get; init; }
    public long FirstMs { get; init; }
    public long LastMs { get; internal set; }
    public int Count { get; internal set; } = 1;
    /// <summary>The events before the first one, oldest first, each with its time.</summary>
    public IReadOnlyList<string> Before { get; init; } = [];
}

/// <summary>
/// The record of a run: every event in typed fields (a ring of the last ones, and the timeline file when one is asked for), and where the
/// virtual time went. It only observes: no roll, no scheduled event, no sleep. The events come from where the thing happens
/// (World/SimWorld.Record.cs); the time comes from <see cref="SimClock"/>, which reports every step before it makes it, so the world is
/// still what it was during the step.
/// </summary>
public sealed partial class RunRecorder
{
    public const int RingEvents = 40;
    public const long RingMs = 15_000;
    public const long DefaultMaxEvents = 1_000_000;
    private const int MaxIncidents = 200;

    private readonly SimContext _ctx;
    private readonly object _gate = new();
    private readonly RunEvent[] _ring = new RunEvent[RingEvents];
    private long _events;
    private readonly List<RunIncident> _incidents = new();
    private readonly Dictionary<string, RunIncident> _deaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeAccount _account = new();
    private readonly List<(AuraState On, AuraInstance Aura, string Owner, int OwnerId)> _auras = new();
    private long _nextAuraEndMs = long.MaxValue;
    private TimelineWriter? _file;
    private TimeOwner? _owner;
    private Basis[] _ownerRestsOn = [];
    private long _ownerSinceMs, _waitSinceMs;
    private readonly List<(string Name, string Shown)> _names = new();

    internal RunRecorder(SimContext ctx)
    {
        _ctx = ctx;
        for (var i = 0; i < ctx.AccountNames.Count; i++)
            if (ctx.AccountNames[i]?.Trim() is { Length: > 0 } name)
                _names.Add((name, i + 1 == ctx.Account || ctx.AccountNames.Count == 1 ? "<player>" : $"<account {i + 1}>"));
        _names.Sort((a, b) => b.Name.Length.CompareTo(a.Name.Length)); // one name can be the beginning of another
    }

    // ---------------------------------------------------------------- what the main thread waits in

    /// <summary>The Skua API call the main thread is in, the innermost one; null in the script's own code.</summary>
    internal string? Call { get; private set; }

    /// <summary>The simulator lets time pass for the script although it neither sleeps nor waits in Skua.</summary>
    internal string? OtherWait { get; private set; }

    /// <summary>The main thread enters an API call, or script code (an event handler, null) inside one. Give the result to <see cref="Leave"/>.</summary>
    internal (string? Call, string? OtherWait) Enter(string? call, string? otherWait = null)
    {
        var outer = (Call, OtherWait);
        (Call, OtherWait) = (call, otherWait);
        return outer;
    }

    internal void Leave((string? Call, string? OtherWait) outer) => (Call, OtherWait) = outer;

    // ---------------------------------------------------------------- the file

    internal void Open(string path, TimelineHeader header, long maxEvents) =>
        _file = new TimelineWriter(path, header with { Script = Clean(header.Script), Scenario = Clean(header.Scenario), DataSource = Clean(header.DataSource) }, maxEvents);

    /// <summary>Several accounts write one file; the run closes it, not one of them.</summary>
    internal void Open(TimelineWriter shared) => (_file, _sharedFile) = (shared, true);

    private bool _sharedFile;

    public bool HasFile => _file != null;
    public long FileEvents => _file?.Events ?? 0;
    public string? FileCut => _file?.Cut;

    // ---------------------------------------------------------------- events

    internal void Add(RunEvent e)
    {
        e.T = _ctx.Clock.NowMs;
        e.Actor = _ctx.Account;
        if (e.Reason != null)
            e.Reason = Clean(e.Reason);
        if (e.Map != null)
            e.Map = Clean(e.Map);
        lock (_gate)
        {
            _ring[_events++ % RingEvents] = e;
            _file?.Write(e);
        }
    }

    /// <summary>A wait is only for the file: the ring keeps what happened.</summary>
    private void AddWait(RunEventKind kind, in TimeOwner owner, long at, long? ms)
    {
        if (_file == null || owner.Use is TimeUse.Fighting or TimeUse.Dead)
            return;
        _file.Write(new RunEvent(kind) { T = at, Actor = _ctx.Account, Reason = TimelineWriter.Camel(owner.Use.ToString()), Source = owner.Call, Target = owner.Use == TimeUse.Respawn ? owner.Monster : null, Amount = ms });
    }

    [GeneratedRegex("""(?:[A-Za-z]:[\\/]|\\\\)(?:[^"'<>|*?\r\n]*[\\/])?[^\s"'<>|*?]*""", RegexOptions.CultureInvariant)]
    private static partial Regex PcPath();

    /// <summary>Text without the characters' names and without a folder of the PC.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(text))]
    internal string? Clean(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        if (text.Contains('\\') || text.Contains(":/", StringComparison.Ordinal))
            text = PcPath().Replace(text, "<path>");
        foreach (var (name, shown) in _names)
            text = name.Length >= 4 ? text.Replace(name, shown, StringComparison.OrdinalIgnoreCase)
                : text.Contains(name, StringComparison.OrdinalIgnoreCase)
                    ? Regex.Replace(text, $@"(?<!\w){Regex.Escape(name)}(?!\w)", shown, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) : text;
        return text;
    }

    // ---------------------------------------------------------------- auras

    /// <summary>An aura was put on: its event when it is new or has more stacks than before.</summary>
    internal void AuraOn(AuraState on, AuraInstance aura, bool isNew, int stacksBefore, string owner, int ownerId)
    {
        if (isNew || aura.Stacks != stacksBefore)
            Add(new RunEvent(RunEventKind.AuraOn) { Target = owner, TargetId = ownerId, SkillName = aura.Name, Quantity = aura.Stacks, UntilMs = aura.ExpiresMs ?? -1,
                Reason = aura.Share switch { AuraShare.FromAlly => "from " + aura.Source, AuraShare.ForOthers => "for the other players", _ => null } });
        if (isNew)
            _auras.Add((on, aura, owner, ownerId));
        NextAuraEnd();
    }

    /// <summary>Auras were taken off <paramref name="on"/>: the event of each one that is gone.</summary>
    internal void AurasRemoved(AuraState on)
    {
        if (_auras.Count == 0)
            return;
        for (var i = 0; i < _auras.Count; i++)
        {
            var a = _auras[i];
            if (!ReferenceEquals(a.On, on) || on.Holds(a.Aura))
                continue;
            _auras.RemoveAt(i--);
            Add(new RunEvent(RunEventKind.AuraOff) { Target = a.Owner, TargetId = a.OwnerId, SkillName = a.Aura.Name, Reason = "removed" });
        }
        NextAuraEnd();
    }

    private void NextAuraEnd()
    {
        _nextAuraEndMs = long.MaxValue;
        foreach (var a in _auras)
            _nextAuraEndMs = Math.Min(_nextAuraEndMs, a.Aura.ExpiresMs ?? long.MaxValue);
    }

    /// <summary>Nothing happens in the world when an aura's time is over, so its end is read off its own clock, at its own time.</summary>
    private void EndAuras(long until)
    {
        while (_nextAuraEndMs <= until)
        {
            var i = _auras.FindIndex(a => a.Aura.ExpiresMs == _nextAuraEndMs);
            if (i < 0)
            {
                NextAuraEnd();
                continue;
            }
            var a = _auras[i];
            _auras.RemoveAt(i);
            var e = new RunEvent(RunEventKind.AuraOff) { T = _nextAuraEndMs, Actor = _ctx.Account, Target = a.Owner, TargetId = a.OwnerId, SkillName = a.Aura.Name, Reason = "time is over" };
            _ring[_events++ % RingEvents] = e;
            _file?.Write(e);
            NextAuraEnd();
        }
    }

    // ---------------------------------------------------------------- time

    /// <summary>The clock is about to go from <paramref name="from"/> to <paramref name="to"/>: books the step on what the world is now.</summary>
    internal void Pass(long from, long to)
    {
        if (to <= from)
            return;
        var owner = _ctx.World.TimeOwnerNow();
        lock (_gate)
        {
            if (_owner is not { } last)
            {
                _owner = owner;
                _ownerRestsOn = _ctx.World.BasesOf(owner);
                _ownerSinceMs = _waitSinceMs = from;
                AddWait(RunEventKind.WaitBegin, owner, from, null);
            }
            else if (owner != last)
            {
                Book(last, from);
                _ownerSinceMs = from;
                if (owner.Use != last.Use || owner.Call != last.Call)
                {
                    AddWait(RunEventKind.WaitEnd, last, from, from - _waitSinceMs);
                    AddWait(RunEventKind.WaitBegin, owner, from, null);
                    _waitSinceMs = from;
                }
                _owner = owner;
                _ownerRestsOn = _ctx.World.BasesOf(owner);
            }
            EndAuras(to);
        }
    }

    private void Book(in TimeOwner owner, long until)
    {
        _account.Add(owner, until - _ownerSinceMs);
        _ctx.World.RestsOn.AddTime(_ownerRestsOn, owner.Item, until - _ownerSinceMs);
    }

    // ---------------------------------------------------------------- what led to it

    /// <summary>The events of the last <see cref="RingMs"/>, and what the script is waiting in, as lines.</summary>
    internal IReadOnlyList<string> Recent()
    {
        var now = _ctx.Clock.NowMs;
        var lines = new List<string>();
        lock (_gate)
        {
            for (var i = Math.Max(0, _events - RingEvents); i < _events; i++)
                if (_ring[i % RingEvents] is var e && e.T >= now - RingMs)
                    lines.Add($"[{_ctx.Clock.Format(e.T)}] {e.Describe()}");
            if (_owner is { Use: not (TimeUse.Fighting or TimeUse.Dead) } wait)
                lines.Add($"last wait, since [{_ctx.Clock.Format(_waitSinceMs)}]: {Describe(wait)}");
        }
        return lines;
    }

    private static string Describe(in TimeOwner wait) => TimeReport.Label(wait.Use) + (wait.Call, wait.Monster) switch
    {
        ({ } call, { } monster) => $" ({call}, {monster})",
        ({ } call, null) => $" ({call})",
        (null, { } monster) => $" ({monster})",
        _ => ""
    };

    internal void Death(string killer, string map, string cell)
    {
        var cause = $"killed by {killer} in {Clean(map)}, cell {cell}";
        var now = _ctx.Clock.NowMs;
        if (_deaths.TryGetValue(cause, out var same))
        {
            same.Count++;
            same.LastMs = now;
        }
        else if (_deaths.Count < MaxIncidents)
            _incidents.Add(_deaths[cause] = new RunIncident { Kind = "death", Cause = cause, FirstMs = now, LastMs = now, Before = Recent() });
    }

    internal IReadOnlyList<RunIncident> Incidents => _incidents;

    private const int DyingAgain = 3;

    /// <summary>
    /// What holds a run that made no progress since <paramref name="since"/>: the monster that keeps killing the character, else the item or
    /// the monster the script waits for. Null when the record names neither.
    /// </summary>
    internal string? StuckOn(long since)
    {
        lock (_gate)
        {
            if (_incidents.Where(i => i.Kind == "death" && i.LastMs > since && i.Count >= DyingAgain).MaxBy(i => i.Count) is { } killer)
                return $"the character dies again and again ({killer.Cause})";
            if (_owner is not { } at)
                return null;
            var quest = at.Quest is { } key ? $" for quest {_ctx.World.QuestLabel(key)}" : "";
            return at.Item is { } item ? $"the script waits for item [{item}]{quest} on map '{at.Map}'"
                : at.Monster is { } monster ? $"the script waits for monster [{monster}]{quest} on map '{at.Map}'"
                : null;
        }
    }

    // ---------------------------------------------------------------- the end

    /// <summary>
    /// The run is over: its last event, the incident when it failed (with the lines taken before the script's cleanup) and the time tables.
    /// </summary>
    internal TimeReport Close(SimulationOutcome outcome, string? reason, IReadOnlyList<string> before)
    {
        var now = _ctx.Clock.NowMs;
        if (outcome is not (SimulationOutcome.Completed or SimulationOutcome.StoppedByScript))
            _incidents.Add(new RunIncident { Kind = outcome.ToString(), Cause = Clean(reason) ?? "", FirstMs = now, LastMs = now, Before = before });
        lock (_gate)
        {
            if (_owner is { } last)
            {
                Book(last, now);
                AddWait(RunEventKind.WaitEnd, last, now, now - _waitSinceMs);
                _owner = null;
            }
        }
        Add(new RunEvent(RunEventKind.End) { Source = outcome.ToString(), Reason = reason });
        lock (_gate)
        {
            var time = _account.Report(_ctx.World.QuestLabel);
            _file?.WriteTimes(time, _ctx.Account);
            return time;
        }
    }

    /// <summary>Closes the file, also when the run never got to <see cref="Close"/>.</summary>
    internal void CloseFile()
    {
        if (_sharedFile)
            return;
        lock (_gate)
            _file?.Dispose();
    }
}
