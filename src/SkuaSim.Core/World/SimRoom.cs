using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>
/// One room of a map: what the accounts in it share (docs/ARMY_DESIGN.md §2-3, docs/ROOM_RULES.md). The monsters with their HP, auras, fighters,
/// attack chains and respawns, and who is there. What belongs to a character stays in his <see cref="SimWorld"/>.
/// <para>
/// Only the account that has the turn works (SimTimeline.cs), so that turn is what guards a room, not the lock of any world. An account never
/// touches another's world: it posts an event "now" into the other's own queue (<see cref="SimWorld.Post"/>).
/// </para>
/// <para>
/// Respawns and monster attacks are events of the room. They wait in the queue of one of its players, the host, and move to the next one when
/// he leaves. With one account that is simply his own queue, in the order it always had.
/// </para>
/// </summary>
public sealed class SimRoom
{
    private sealed record RoomEvent(long DueMs, string Name, Action<SimWorld> Run, long Key);

    private readonly List<RoomEvent> _waiting = [];
    private readonly List<SimWorld> _players = [];
    private readonly Func<string, Random> _stream;
    private Random? _monsterRng, _dropRng;

    internal SimRoom(SimMap map, int number, bool open, Func<string, Random> stream)
    {
        Map = map;
        Number = number;
        Open = open;
        _stream = stream;
    }

    public SimMap Map { get; }
    public int Number { get; }

    /// <summary>Joined without a number: the server chose it. The label of an open room has none, because every visit gets another.</summary>
    public bool Open { get; }
    public string Label => Open ? Map.Name : $"{Map.Name}-{Number}";

    /// <summary>More than one account has been here. From then on the room rolls with streams of its own; before, with those of its only player.</summary>
    public bool Shared { get; private set; }

    /// <summary>The account in whose queue the room's events wait.</summary>
    internal SimWorld? Host { get; private set; }

    /// <summary>The characters the client lists, by account number; a script that has ended leaves its character standing here.</summary>
    internal IEnumerable<SimWorld> Listed => _players.Where(p => p.Listed);

    internal IEnumerable<SimWorld> Others(SimWorld me) => _players.Where(p => p != me);

    internal bool Empty => _players.Count == 0;

    internal Random MonsterRng(SimContext only) => Shared ? _monsterRng ??= _stream(RngDomains.Monsters) : only.MonsterRng;
    internal Random DropRng(SimContext only) => Shared ? _dropRng ??= _stream(RngDomains.Drops) : only.DropRng;

    internal void Enter(SimWorld who)
    {
        Insert(_players, who);
        Shared |= _players.Count > 1;
        if (Host == null)
            SetHost(who);
    }

    internal void Leave(SimWorld who)
    {
        _players.Remove(who);
        HandOver(who);
    }

    /// <summary>The room's events no longer wait for this account.</summary>
    internal void HandOver(SimWorld from)
    {
        if (Host == from)
            SetHost(_players.Find(p => p != from && !p.Ended));
    }

    private void SetHost(SimWorld? host)
    {
        Host = host;
        foreach (var waiting in _waiting)
            Arm(waiting);
    }

    /// <summary>Runs <paramref name="run"/> at its time on the room's host; never once the room is empty.</summary>
    internal void Schedule(long dueMs, string name, Action<SimWorld> run, long key = 0)
    {
        var e = new RoomEvent(dueMs, name, run, key);
        _waiting.Add(e);
        Arm(e);
    }

    private void Arm(RoomEvent e)
    {
        if (Host is not { } host)
            return;
        host.ScheduleOwn(e.DueMs, e.Name, () =>
        {
            // An event that moved on to another player and back waits here twice: the first of them runs.
            if (Host == host && _waiting.Remove(e))
                e.Run(host);
        }, e.Key);
    }

    internal static void Insert(List<SimWorld> players, SimWorld who)
    {
        if (players.Contains(who))
            return;
        var at = players.FindIndex(p => p.Account > who.Account);
        players.Insert(at < 0 ? players.Count : at, who);
    }
}

/// <summary>
/// The rolls of one kill. One roll per item for the whole room: the first account that asks makes it, the others get the same one, and each
/// then looks at its own quests, stacks and pickups. With one account it is a plain roll of its stream.
/// </summary>
internal sealed class KillLuck(Random rng, bool shared, RoomStats? stats)
{
    private readonly Dictionary<(string Source, string Item), double>? _rolls = shared ? [] : null;
    private readonly HashSet<string>? _given = stats != null ? [] : null;

    public double Roll(string source, string item)
    {
        if (_rolls == null)
            return rng.NextDouble();
        if (!_rolls.TryGetValue((source, item), out var roll))
            _rolls[(source, item)] = roll = rng.NextDouble();
        return roll;
    }

    /// <summary>An account got the item: once per kill in the room's own count.</summary>
    public void Given(string item, int quantity)
    {
        if (_given?.Add(item) == true)
            stats!.Items[item] = stats.Items.GetValueOrDefault(item) + quantity;
    }
}

/// <summary>What happened in the rooms of one label, for the report.</summary>
internal sealed class RoomStats
{
    public SortedSet<int> Accounts { get; } = [];
    public int MostPlayers { get; set; }
    public long Kills { get; set; }
    public Dictionary<string, int> Items { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Virtual time with at least one running account in it.</summary>
    public long OccupiedMs { get; set; }
}

/// <summary>One line of the report's room table.</summary>
public sealed record RoomReport(string Room, IReadOnlyList<int> Accounts, int MostPlayers, double Minutes, long Kills, double? Kpm, IReadOnlyDictionary<string, int> Items);

/// <summary>The rooms of a run, and what the simulator had to assume about shared ones.</summary>
public sealed class SimRooms(int seed, bool several = false)
{
    private readonly List<SimRoom> _rooms = [];
    private readonly Dictionary<string, int> _made = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<string, RoomStats> _stats = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> _assumed = new(StringComparer.Ordinal);
    private long _bookedMs;

    /// <summary>The run has several accounts; with one there is nothing to count or to assume here.</summary>
    internal bool Several => several;

    internal RoomStats? StatsOf(SimRoom room)
    {
        if (!several)
            return null;
        if (!_stats.TryGetValue(room.Label, out var stats))
            _stats[room.Label] = stats = new();
        return stats;
    }

    /// <summary>Something no source tells for sure decided a result; the report lists each key once.</summary>
    internal void Assume(string key, string text)
    {
        if (several)
            _assumed.TryAdd(key, text);
    }

    public IReadOnlyList<string> Assumptions => [.. _assumed.Values];

    /// <summary>The numbered room has no place left. An open room is never full: the server picks one with a place.</summary>
    internal bool Full(SimWorld who, string map, int? number) =>
        number is { } asked && Find(map, asked) is { } room && room != who.Room && room.Listed.Count() >= who.RoomLimit(map);

    private SimRoom? Find(string map, int number) => _rooms.Find(r => r.Number == number && SimWorld.Eq(r.Map.Name, map));

    /// <summary>Takes the character out of his room and into another: the one with this number, or for a map without one the first open room with a place.</summary>
    internal SimRoom Move(SimWorld who, string map, int? asked, int drawn, Func<SimMap> build)
    {
        Leave(who);
        var room = asked is { } number ? Find(map, number) : _rooms.Find(r => r.Open && SimWorld.Eq(r.Map.Name, map) && r.Listed.Count() < who.RoomLimit(map));
        if (room == null)
        {
            var free = asked ?? drawn;
            while (Find(map, free) != null)
                free = free % 29_999 + 1; // the number the server chose is a room of its own
            // A room that is made again has other luck than the last one with its number.
            var made = _made[$"{map}-{free}"] = _made.GetValueOrDefault($"{map}-{free}") + 1;
            room = new SimRoom(build(), free, asked == null, domain => new Random(StableHash.Of(seed, $"room/{map}-{free}/{made}/{domain}")));
            _rooms.Add(room);
        }
        else if (asked == null)
            Assume("open-room", "A join without a room number leads all accounts to the same open room while it has a place: how the server chooses one is unknown.");
        Book(who.NowMs);
        room.Enter(who);
        return room;
    }

    /// <summary>The character of this name that is online, in whatever room.</summary>
    internal SimWorld? FindPlayer(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : _rooms.SelectMany(r => r.Listed).FirstOrDefault(p => SimWorld.Eq(p.Username, name.Trim()));

    // ---------------------------------------------------------------- groups (SimWorld.Players.cs)

    private readonly List<SimParty> _parties = [];
    private readonly List<(SimParty Party, SimWorld From, SimWorld To)> _invitations = [];
    private int _partyIds;

    /// <summary>The character's group; one that only has its founder waits for the first answer and is none yet.</summary>
    internal SimParty? PartyOf(SimWorld who) => _parties.Find(p => p.Members.Count > 1 && p.Members.Contains(who));

    internal SimParty Invite(SimWorld from, SimWorld to)
    {
        var party = PartyOf(from) ?? _parties.Find(p => p.Owner == from);
        if (party == null)
            _parties.Add(party = new SimParty(++_partyIds, from));
        _invitations.RemoveAll(i => i.Party == party && i.To == to);
        _invitations.Add((party, from, to));
        return party;
    }

    /// <summary>The invitation the character answers, which is then used up; nulls when there is none.</summary>
    internal (SimParty? Party, SimWorld? From) TakeInvitation(SimWorld who, string? partyId)
    {
        var at = _invitations.FindIndex(i => i.To == who && i.Party.Owner.Listed && int.TryParse(partyId, out var id) && i.Party.Id == id);
        if (at < 0)
            return default;
        var (party, from, _) = _invitations[at];
        _invitations.RemoveAt(at);
        return (party, from);
    }

    /// <summary>He joins another group: nobody can accept his own invitations any more.</summary>
    internal void DropOwnEmpty(SimWorld who)
    {
        foreach (var party in _parties.Where(p => p.Owner == who && p.Members.Count == 1).ToList())
            Drop(party);
    }

    internal void Drop(SimParty party)
    {
        _parties.Remove(party);
        _invitations.RemoveAll(i => i.Party == party);
    }

    /// <summary>Called on every change of who is where.</summary>
    internal void Count(SimRoom room)
    {
        if (StatsOf(room) is not { } stats)
            return;
        stats.Accounts.UnionWith(room.Listed.Select(p => p.Account));
        stats.MostPlayers = Math.Max(stats.MostPlayers, room.Listed.Count());
    }

    internal void Leave(SimWorld who)
    {
        if (who.Room is not { } old)
            return;
        Book(who.NowMs);
        old.Leave(who);
        if (old.Empty)
            _rooms.Remove(old);
    }

    /// <summary>Time that went by since the last change belongs to every room with a running account in it.</summary>
    internal void Book(long nowMs)
    {
        if (!several)
            return;
        foreach (var label in _rooms.Where(r => r.Listed.Any(p => !p.Ended)).Select(r => r.Label).Distinct())
            if (_stats.TryGetValue(label, out var stats))
                stats.OccupiedMs += nowMs - _bookedMs;
        _bookedMs = nowMs;
    }

    internal List<RoomReport> Report() => [.. _stats.Where(s => s.Value.Kills > 0 || s.Value.MostPlayers > 1).Select(s =>
        new RoomReport(s.Key, [.. s.Value.Accounts], s.Value.MostPlayers, s.Value.OccupiedMs / 60_000.0, s.Value.Kills,
            s.Value.OccupiedMs > 0 ? s.Value.Kills * 60_000.0 / s.Value.OccupiedMs : null, s.Value.Items))];
}
