using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// The door every packet comes through. A script can hand the client a made-up packet (<c>Bot.Send.ClientPacket</c>; CoreBots
/// does it with a "levelUp 100"), and it reaches the plugin as the same <c>pext</c> call as a real one, so each
/// <c>pext</c> is accepted only with the raw server message it came from.
/// <para>
/// Why they pair (Game4000r9.swf, skua.swf, VibeSkua's FlashUtil): the client's <c>SmartFoxClient.handleMessage</c> first
/// raises the debug event that Skua turns into <c>packetFromServer</c> and only then parses the message and raises the
/// extension event that becomes <c>pext</c>; both calls are synchronous, on the Flash thread, in that order.
/// <c>sendClientPacket</c> starts at the parsing step, so it has no raw message. Messages are matched by kind and command
/// rather than by position, because a script may inject one while another is being handled.
/// </para>
/// <para>
/// A <c>pext</c> without its raw message waits. The next pair proves that the raw messages do arrive, so it was injected
/// and is only counted ("injected:levelUp"), unless a raw message was left unclaimed, which means that the
/// matching failed. If instead many different ones pile up and no raw message comes (<see cref="UnpairedLimit"/> in <see cref="UnpairedSeconds"/> s), the raw messages are what is missing: everything that
/// waited is processed in order with its own time and counted as "unverified:&lt;command&gt;", until a pair is seen again.
/// Nothing is dropped without a counter.
/// </para>
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private const int UnpairedLimit = 20;
    private const int UnpairedCommands = 3;
    private const double UnpairedSeconds = 5.0;
    private const int MaxWaiting = 2000;
    private const int MaxRawPending = 256;

    private sealed record RawMessage(string Text, DateTime AtUtc);
    private sealed record WaitingPacket(JObject Root, string Name, bool IsString, DateTime AtUtc);

    // Written by the Collector's single worker only.
    private readonly List<RawMessage> _rawPending = new();
    private readonly List<WaitingPacket> _waiting = new();
    private bool _rawMissing;

    // The client's own level is wrong after an injected levelUp (the game shows 100): keep the last trusted level.
    private bool _clientLevelFaked;

    public long SessionInjectedPackets { get; private set; }

    /// <summary>
    /// A message of the client's SmartFox debug log (Skua's <c>packetFromServer</c>). Despite its name it also carries what
    /// the client sends outside <c>%xt%zm%</c>: Skua cuts the prefix, but a sent message still ends with the line break
    /// added by <c>sendString</c>/<c>send</c>, while a received one ends at ", (len:".
    /// </summary>
    public void ReceiveRawMessage(string? raw, DateTime arrivalUtc)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return;
        var sent = raw.EndsWith('\n');
        if (raw.TrimStart().StartsWith('<'))
        {
            AtPacketTime(arrivalUtc, () => ProcessServerXml(raw, sent));
            return;
        }
        if (sent)
        {
            var parts = raw.Split('%');
            Count("out:" + (raw.StartsWith("%xt%", StringComparison.Ordinal) && parts.Length > 3 ? Protocol.ProtocolNames.Safe(parts[3]) : "<other>"));
            return;
        }
        if (raw[0] == '{' || raw.StartsWith("%xt%", StringComparison.Ordinal))
        {
            _rawPending.Add(new RawMessage(raw, arrivalUtc));
            if (_rawPending.Count > MaxRawPending)
            {
                _rawPending.RemoveAt(0);
                Count("dropped:no-extension-event");
            }
            return;
        }
        // "handleMessage error: ..." is the client failing on a message; nothing else is expected here.
        Count(raw.StartsWith("handleMessage error", StringComparison.Ordinal) ? "dropped:client-error" : "dropped:unknown-raw");
    }

    /// <summary>An extension packet (Skua's <c>pext</c>): processed, or kept waiting when its raw message is missing.</summary>
    public void ReceiveExtensionPacket(string? json, DateTime arrivalUtc)
    {
        JObject root;
        try
        {
            root = JObject.Parse(json ?? string.Empty);
        }
        catch (JsonException)
        {
            Count("dropped:unreadable-json");
            return;
        }

        var prms = root["params"] as JObject ?? root;
        var isString = string.Equals(prms["type"]?.ToString(), "str", StringComparison.OrdinalIgnoreCase);
        var name = (isString ? (prms["dataObj"] as JArray)?.FirstOrDefault() : (prms["dataObj"] as JObject)?["cmd"])?.ToString() ?? string.Empty;
        var packet = new WaitingPacket(root, name, isString, arrivalUtc);

        var index = _rawPending.FindIndex(raw => IsRawOf(raw.Text, packet));
        if (index >= 0)
        {
            var skipped = _rawPending.Take(index).ToList();
            var rawAt = _rawPending[index].AtUtc;
            _rawPending.RemoveRange(0, index + 1);
            _rawMissing = false;
            SettleWaiting(skipped);
            Process(packet with { AtUtc = rawAt });
            return;
        }

        if (_rawMissing)
        {
            Count("unverified:" + CensusName(packet));
            Process(packet);
            return;
        }

        if (packet is { Name: "levelUp", IsString: false })
            lock (_sync)
                _clientLevelFaked = true; // the client already shows the new level
        _waiting.Add(packet);
        var many = _waiting.Count >= UnpairedLimit && (arrivalUtc - _waiting[0].AtUtc).TotalSeconds >= UnpairedSeconds &&
                   _waiting.Select(w => w.Name).Distinct(StringComparer.Ordinal).Count() >= UnpairedCommands;
        if (!many && _waiting.Count < MaxWaiting)
            return;
        _rawMissing = true;
        var released = _waiting.ToList();
        _waiting.Clear();
        foreach (var waiting in released)
        {
            Count("unverified:" + CensusName(waiting));
            Process(waiting);
        }
    }

    /// <summary>End of the session: what still waits was never proven either way.</summary>
    public void CloseIngress()
    {
        foreach (var waiting in _waiting)
            Count("dropped:undecided:" + CensusName(waiting));
        _waiting.Clear();
        _rawPending.Clear();
    }

    /// <summary>
    /// Decides what waited, once a later pair was seen. An injected packet has no raw message at all; a real one this class
    /// failed to match leaves its message unclaimed in <paramref name="skipped"/>, so it is processed, not discarded.
    /// </summary>
    private void SettleWaiting(List<RawMessage> skipped)
    {
        var settled = _waiting.ToList();
        _waiting.Clear();
        foreach (var waiting in settled)
        {
            var unclaimed = waiting is { IsString: false, Name: "levelUp" } ? -1 : skipped.FindIndex(raw => raw.Text[0] == '{' != waiting.IsString);
            if (unclaimed >= 0)
            {
                skipped.RemoveAt(unclaimed);
                Count("unverified:" + CensusName(waiting));
                Process(waiting);
                continue;
            }
            SessionInjectedPackets++;
            Count("injected:" + CensusName(waiting));
        }
        foreach (var _ in skipped)
            Count("dropped:no-extension-event");
    }

    private void Process(WaitingPacket packet)
    {
        // Without raw messages nothing proves a packet, but CoreBots' made-up levelUp never carries the "xp" of a real one.
        if (_rawMissing && packet is { IsString: false, Name: "levelUp" } && (packet.Root["params"] ?? packet.Root)["dataObj"]?["xp"] == null)
        {
            SessionInjectedPackets++;
            Count("injected:levelUp");
            return;
        }
        // A real levelUp, or a character's login, puts the client's level right again.
        if (!packet.IsString && packet.Name is "levelUp" or "loadInventoryBig")
            lock (_sync)
                _clientLevelFaked = false;
        AtPacketTime(packet.AtUtc, () => ProcessExtensionPacketJObject(packet.Root));
    }

    private static bool IsRawOf(string raw, WaitingPacket packet) =>
        HasNameOf(raw, packet) && (packet.IsString || packet.Name != "levelUp" || SameLevelUp(raw, packet.Root));

    private static bool HasNameOf(string raw, WaitingPacket packet) => packet.IsString
        ? raw.StartsWith("%xt%" + packet.Name + "%", StringComparison.Ordinal)
        : raw[0] == '{' && (packet.Name.Length == 0 ||
                            raw.Contains("\"cmd\":" + JsonConvert.ToString(packet.Name), StringComparison.Ordinal) ||
                            raw.Contains("\"cmd\": " + JsonConvert.ToString(packet.Name), StringComparison.Ordinal));

    /// <summary>
    /// levelUp is the packet scripts make up (CoreBots, CoreArmyLite, CoreArmyFJ), so its name is not enough: one sent while
    /// a real one is being handled would take its place. Values are compared as text because the client may turn a number
    /// into another type.
    /// </summary>
    private static bool SameLevelUp(string raw, JObject root)
    {
        try
        {
            return JObject.Parse(raw).SelectToken("b.o") is JObject sent && (root["params"] ?? root)["dataObj"] is JObject received &&
                   sent.Count == received.Count && sent.Properties().All(p => p.Value.ToString() == received[p.Name]?.ToString());
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static string CensusName(WaitingPacket packet) =>
        (packet.IsString ? "str:" : string.Empty) + Protocol.ProtocolNames.Safe(packet.Name);

    private void Count(string name) => SchemaSampler.CountCommand(name);

    /// <summary>
    /// The parts of "%xt%zm%cmd%room%arg%...%": [0] "xt", [1] "zm", [2] command, [3] room, [4] first argument. An empty argument
    /// keeps its place.
    /// </summary>
    public static string[] SplitClientPacket(string packet)
    {
        var parts = packet.Split('%');
        var from = parts.Length > 0 && parts[0].Length == 0 ? 1 : 0;
        var to = parts.Length > from && parts[^1].Length == 0 ? parts.Length - 1 : parts.Length;
        return parts[from..to];
    }

    /// <summary>Counts a sent packet and registers its arguments; an account command is counted by name only.</summary>
    private JObject ObserveClientPacketLocked(string[] parts)
    {
        var command = Protocol.ProtocolNames.Safe(parts[2]);
        Count("out:" + command);
        if (command == "cmd" && parts.Length >= 5)
        {
            // The word after the slash is typed by the player, so it is written only when it is a known command.
            var word = "cmd:" + parts[4];
            Count("out:" + (Protocol.ProtocolRegistry.FindCommand(Protocol.PacketDirection.Outbound, word) != null ? word : "cmd:<other>"));
        }
        var arguments = Diagnostics.PacketSchemaSampler.ArgumentObject(command, parts.Skip(4).Select(p => long.TryParse(p, out var n) ? new JValue(n) : new JValue(p)));
        SchemaSampler.ObserveOutbound(command, arguments, _selfPlayerEntityId, _selfUsername, _currentMapName);
        return arguments;
    }
}
