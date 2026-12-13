using SkuaSim.Collector.Storage;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Several collectors of this PC can stand in the same room and receive the same packets. So that a fact counts once:
/// <list type="bullet">
/// <item>what happens to the own character is recorded at once by its own client, the only one that calls it its own;</item>
/// <item>what happens to other players (<see cref="RoomFact.Alone"/>) only while no other collector is in the room;</item>
/// <item>facts of the room or cell (<see cref="RoomFact.Room"/>, <see cref="RoomFact.Cell"/>) only by the client with the
/// lowest session token there.</item>
/// </list>
/// The last two wait in RAM until the next presence renewal (every 10 s, and on a room or cell change) says that the role
/// held since the previous one; otherwise they are dropped. Losing some is fine, counting twice is not.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private enum RoomFact { Alone, Room, Cell }

    private const int MaxPendingRoomFacts = 4000;
    private List<(RoomFact Fact, Action Record)> _pendingRoomFacts = new();
    private DateTime _pendingRoomFactsSince;
    private DateTime _nextPresenceRenewalUtc = DateTime.MinValue;
    private string _announcedRoom = string.Empty, _announcedCell = string.Empty;
    private ObserverRole? _observerRole; // of the last renewal here; null = not known yet
    private bool _presenceRenewalRunning;

    /// <summary>Facts about others dropped this session (another client counts them, or the role was not certain).</summary>
    public long SessionRoomFactsDropped { get; private set; }

    /// <summary>Clock of the presence rows and of the journal's commit delay (shared by the clients of the PC, so never a packet time); replaceable by tests.</summary>
    public Func<DateTime> PresenceClockUtc { get; set; } = () => DateTime.UtcNow;

    /// <summary>Runs a renewal outside the packet lock, because the journal file can be busy; replaceable by tests.</summary>
    public Action<Action> PresenceRunner { get; set; } = action => Task.Run(action);

    private void RecordRoomFactLocked(RoomFact fact, Action record)
    {
        if (KillJournal == null)
        {
            record(); // a collector without journal is the only one
            return;
        }
        // Also dropped: no room name (the client may not be alone), and a move not announced yet.
        if (_currentRoom.Length == 0 || !IsAnnouncedHereLocked() || _observerRole is { } role && !Allows(role, fact) ||
            _pendingRoomFacts.Count >= MaxPendingRoomFacts)
        {
            SessionRoomFactsDropped++;
            return;
        }
        _pendingRoomFacts.Add((fact, record));
    }

    private bool IsAnnouncedHereLocked() =>
        string.Equals(_announcedRoom, _currentRoom, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(_announcedCell, _currentCell, StringComparison.OrdinalIgnoreCase);

    private static bool Allows(ObserverRole role, RoomFact fact) => fact switch
    {
        RoomFact.Alone => role.Alone,
        RoomFact.Room => role.RoomElected,
        _ => role.CellElected
    };

    /// <summary>Called before a packet is read and when the character changes room or cell.</summary>
    private void RenewPresenceLocked()
    {
        if (KillJournal is not { } journal || _presenceRenewalRunning)
            return;
        var now = PresenceClockUtc();
        var (oldRoom, oldCell, newRoom, newCell) = (_announcedRoom, _announcedCell, _currentRoom, _currentCell);
        var moved = !IsAnnouncedHereLocked();
        if (!moved && (now < _nextPresenceRenewalUtc || newRoom.Length == 0))
            return;

        var batch = _pendingRoomFacts;
        var tooOld = now - _pendingRoomFactsSince > RoomPresenceRules.MaxBatchAge;
        _pendingRoomFacts = new();
        _pendingRoomFactsSince = now;
        _nextPresenceRenewalUtc = now + RoomPresenceRules.Renewal;
        (_announcedRoom, _announcedCell) = (newRoom, newCell);
        if (moved)
            _observerRole = null;
        _presenceRenewalRunning = true;
        PresenceRunner(() =>
        {
            ObserverRole? role = null;
            try { role = journal.Update(s => RoomPresenceRules.Renew(s.Presence ??= new(), ClientToken, oldRoom, oldCell, newRoom, newCell, now)); }
            catch { /* busy or damaged journal: the role is unknown, the batch is dropped */ }
            lock (_sync)
            {
                _presenceRenewalRunning = false;
                foreach (var (fact, record) in batch)
                {
                    if (!tooOld && role is { } held && Allows(held, fact))
                        record();
                    else
                        SessionRoomFactsDropped++;
                }
                if (moved)
                {
                    // Noted while the announcement was on its way: the others could not see this client yet.
                    SessionRoomFactsDropped += _pendingRoomFacts.Count;
                    _pendingRoomFacts.Clear();
                }
                // Only a role measured where the client still is says anything about what comes next.
                if (!moved && oldRoom.Length > 0)
                {
                    if (role is { CellElected: true } && _observerRole is { CellElected: false })
                        RestartSwingSeriesLocked();
                    _observerRole = role;
                }
            }
        });
    }
}
