namespace SkuaSim.Collector.Storage;

/// <summary>
/// One collector of this PC seen in a room cell (random session token, no name). Rows are never removed on leaving, only
/// when <see cref="UntilUtc"/> passes: a client that came and went between two renewals of another one is still seen.
/// </summary>
public sealed class RoomPresence
{
    public string Room { get; set; } = string.Empty;
    public string Cell { get; set; } = string.Empty;
    public string Client { get; set; } = string.Empty;
    public DateTime UntilUtc { get; set; }
}

/// <summary>What a client may record about others in the room it was in since its last renewal.</summary>
/// <param name="Alone">No other collector was in the room.</param>
/// <param name="RoomElected">It has the lowest token of the room.</param>
/// <param name="CellElected">It has the lowest token of the room cell.</param>
public readonly record struct ObserverRole(bool Alone, bool RoomElected, bool CellElected);

/// <summary>Room presence rules (pure): see <see cref="RoomPresence"/>.</summary>
public static class RoomPresenceRules
{
    /// <summary>Time between two renewals of a client that stays where it is.</summary>
    public static readonly TimeSpan Renewal = TimeSpan.FromSeconds(10);

    /// <summary>A row outlives the longest batch that is still accepted, so no overlap with another client is missed.</summary>
    public static readonly TimeSpan Ttl = TimeSpan.FromSeconds(30);

    /// <summary>A batch older than this could have overlapped a row that already expired: it is dropped.</summary>
    public static readonly TimeSpan MaxBatchAge = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The client's role where it was (<paramref name="oldRoom"/>/<paramref name="oldCell"/>) over the time since its last
    /// renewal; then announces it where it is now.
    /// </summary>
    public static ObserverRole Renew(List<RoomPresence> rows, string client, string oldRoom, string oldCell, string newRoom, string newCell, DateTime now)
    {
        rows.RemoveAll(r => r == null || r.UntilUtc <= now || r.UntilUtc > now + Ttl + Ttl);
        var role = default(ObserverRole);
        // Without its own row (the announcement failed, or it expired) the others could not see it and may have counted the same.
        if (rows.Any(r => r.Client == client && Same(r.Room, oldRoom) && Same(r.Cell, oldCell)) && oldRoom.Length > 0)
        {
            var others = rows.Where(r => r.Client != client && Same(r.Room, oldRoom)).ToList();
            role = new ObserverRole(
                others.Count == 0,
                others.All(r => string.CompareOrdinal(client, r.Client) < 0),
                others.Where(r => Same(r.Cell, oldCell)).All(r => string.CompareOrdinal(client, r.Client) < 0));
        }
        if (newRoom.Length > 0)
        {
            var own = rows.FirstOrDefault(r => r.Client == client && Same(r.Room, newRoom) && Same(r.Cell, newCell));
            if (own == null)
                rows.Add(own = new RoomPresence { Room = newRoom, Cell = newCell, Client = client });
            own.UntilUtc = now + Ttl;
        }
        return role;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
