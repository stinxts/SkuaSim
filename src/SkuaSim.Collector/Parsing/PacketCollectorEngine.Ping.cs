using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// The passive ping meter: the client numbers each skill use it sends (<c>%xt%zm%gar%room%actID%...</c>, 0-250, then 0 again)
/// and the server's answer repeats the number, in <c>ct.sarsa[].actID</c> or, for a use with no result, in <c>sars.actID</c>
/// (real samples "out_gar", "ct_sarsa_sample", "proto_sars"). Procs and unasked results carry -1, and <c>sar</c> (DoT/HoT
/// ticks) has no number. Nothing is sent. Both times are packet arrival times on the Flash thread. RAM only, under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>A use with no answer after this long is counted as unanswered; far below the time the numbers need to repeat.</summary>
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(5);

    private const int RecentPings = 50;

    private readonly Dictionary<int, DateTime> _pingPending = new();
    private readonly Queue<long> _recentPings = new();

    /// <summary>Median of the last <see cref="RecentPings"/> round trips of this session; null before the first.</summary>
    public long? CurrentPingMs
    {
        get
        {
            lock (_sync)
                return _recentPings.Count == 0 ? null : _recentPings.Order().ElementAt(_recentPings.Count / 2);
        }
    }

    private CapturedPing PingTotals => _delta.General.Ping ??= new CapturedPing();

    private void NotePingSentLocked(string[] parts)
    {
        if (parts.Length < 5 || !int.TryParse(parts[4], out var actId) || actId < 0)
            return;
        var now = CombatClockUtc();
        foreach (var id in _pingPending.Where(p => p.Key == actId || now - p.Value > PingTimeout).Select(p => p.Key).ToList())
        {
            _pingPending.Remove(id);
            PingTotals.Unanswered++;
        }
        _pingPending[actId] = now;
    }

    /// <summary>The own answers of a <c>ct</c> or <c>sars</c> packet. A refused use (<c>iRes</c> 0) made the trip too.</summary>
    private void NotePingAnswersLocked(string cmd, JObject dataObj)
    {
        if (_pingPending.Count == 0)
            return;
        foreach (var entry in cmd == "sars" ? [dataObj] : Objects(dataObj["sarsa"]))
        {
            // Other players' results carry their own numbers.
            if (!IsSelfEntityRef(entry["cInf"]?.ToString() ?? string.Empty) || !_pingPending.Remove(ParseInt(entry["actID"], -1), out var sent))
                continue;
            var trip = CombatClockUtc() - sent;
            if (trip < TimeSpan.Zero)
                continue; // the PC clock was set back
            if (trip > PingTimeout)
                PingTotals.Unanswered++;
            else
                RecordPingLocked((long)trip.TotalMilliseconds, entry);
        }
    }

    /// <summary>Filed next to the skill intervals it explains: class, level/rank/gear profile and, with a monster hit, its bench room.</summary>
    private void RecordPingLocked(long ms, JObject answer)
    {
        PingTotals.Record(ms);
        _recentPings.Enqueue(ms);
        if (_recentPings.Count > RecentPings)
            _recentPings.Dequeue();

        if (!CollectCombatDetails || IsClassSyncPending() || string.IsNullOrWhiteSpace(_currentClassName))
            return;
        var cls = GetOrCreateClassDelta(_currentClassName);
        (cls.SkillCombat.Ping ??= new CapturedPing()).Record(ms);
        if (SkillProfileFor(cls) is { } profile)
            (profile.Ping ??= new CapturedPing()).Record(ms);
        var target = Objects(answer["a"]).SelectMany(r => SplitEntityRefs(r["tInf"]?.ToString())).FirstOrDefault(t => t.StartsWith("m:", StringComparison.OrdinalIgnoreCase));
        if (target != null && int.TryParse(target.AsSpan(2), out var monMapId) && BenchRoomFor(cls, monMapId, out _) is { } room)
            (room.Ping ??= new CapturedPing()).Record(ms);
    }
}
