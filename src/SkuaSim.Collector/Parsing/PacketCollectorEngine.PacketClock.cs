namespace SkuaSim.Collector.Parsing;

public sealed partial class PacketCollectorEngine
{
    private DateTime? _packetTimeUtc;
    private DateTime _lastPacketTimeUtc = DateTime.MinValue;

    /// <summary>True while work is still queued (set by the plugin); null = nothing is ever queued.</summary>
    public Func<bool>? WorkQueued { get; set; }

    /// <summary>
    /// The one clock of every window between packets: when the packet or event being handled reached this client, read before
    /// it was queued, so a busy worker never shifts a window. The save timer runs outside a packet: it gets the current
    /// time, or, while work is still queued, the arrival time the worker has reached, because what is queued may still belong
    /// to an open window. Only what the clients of the PC share uses <see cref="PresenceClockUtc"/>. Read under <c>_sync</c>.
    /// </summary>
    public DateTime PacketTimeUtc => _packetTimeUtc ??
        (_lastPacketTimeUtc != DateTime.MinValue && WorkQueued?.Invoke() == true ? _lastPacketTimeUtc : DateTime.UtcNow);

    /// <summary>Runs <paramref name="work"/> under <c>_sync</c> with <see cref="PacketTimeUtc"/> set to its arrival time.</summary>
    public void AtPacketTime(DateTime arrivalUtc, Action work)
    {
        lock (_sync)
        {
            var previous = _packetTimeUtc;
            _packetTimeUtc = arrivalUtc;
            if (arrivalUtc > _lastPacketTimeUtc)
                _lastPacketTimeUtc = arrivalUtc;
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
