namespace SkuaSim.Collector.Parsing;

public sealed partial class PacketCollectorEngine
{
    private DateTime? _packetTimeUtc;

    /// <summary>
    /// When the packet being handled reached this client, read on the Flash thread before it was queued, so a busy worker
    /// never shifts a time window. Outside a packet (flush, live snapshots without a time, direct calls in tests) it is
    /// the current time. Read under <c>_sync</c>.
    /// </summary>
    public DateTime PacketTimeUtc => _packetTimeUtc ?? DateTime.UtcNow;

    /// <summary>Runs <paramref name="work"/> under <c>_sync</c> with <see cref="PacketTimeUtc"/> set to its arrival time.</summary>
    public void AtPacketTime(DateTime arrivalUtc, Action work)
    {
        lock (_sync)
        {
            var previous = _packetTimeUtc;
            _packetTimeUtc = arrivalUtc;
            try
            {
                work();
            }
            finally
            {
                _packetTimeUtc = previous;
            }
        }
    }
}
