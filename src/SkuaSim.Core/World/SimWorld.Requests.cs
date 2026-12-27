using SkuaSim.Core.Runtime;

namespace SkuaSim.Core.World;

/// <summary>Answers of the server that Skua's <c>ScriptWait</c> keeps as an auto-reset event: one answer lets one wait through.</summary>
public enum ClientSignal { ItemBought, ItemSold, BankLoaded }

/// <summary>
/// Requests outside the fight. With a simulated ping (<c>world.pingMs</c>) the server's answer, and everything it changes, comes one round
/// trip after the request, as for the actions in a fight (SimWorld.Latency.cs); without one it comes at once. How long the script waits for
/// it is Skua's business and lives in the fake APIs (Api/ApiBase.Waits.cs).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>
    /// The ping inside the measured <see cref="Scenarios.WorldSetup.JoinDelayMs"/>: the capture ping of the PC it was measured on
    /// (docs/research/2026-12-16_ping.md). A simulated ping replaces it.
    /// </summary>
    public const int JoinDelayPingMs = 310;

    /// <summary>Grows with every logout: a request of the old session gets no answer.</summary>
    private int _session;
    private int _mapLoads;
    private readonly bool[] _signals = new bool[Enum.GetValues<ClientSignal>().Length];

    /// <summary>
    /// The client's own action locks, in ms: <c>World.lock</c> of Game4000r9.swf (World.as 320-374). Only the client functions that call
    /// <c>coolDown</c> start one: Skua sends joins, sales and turn-ins as plain packets, and the client's accept has no lock either.
    /// </summary>
    private static readonly Dictionary<string, int> ClientLockMs = new(StringComparer.Ordinal)
    {
        ["loadShop"] = 3000, ["loadEnhShop"] = 3000, ["loadHairShop"] = 3000, ["equipItem"] = 1500, ["unequipItem"] = 1500, ["buyItem"] = 1000,
        ["sellItem"] = 1000, ["getMapItem"] = 1000, ["tryQuestComplete"] = 1250, ["acceptQuest"] = 1000, ["doIA"] = 1000, ["rest"] = 1900,
        ["who"] = 3000, ["tfer"] = 3000, ["wearItem"] = 1500, ["unwearItem"] = 1500, ["addLoadout"] = 1500, ["removeLoadout"] = 1500,
        ["wearLoadout"] = 3000, ["equipLoadout"] = 3000
    };

    private readonly Dictionary<string, long> _clientLockedAtMs = new(StringComparer.Ordinal);

    /// <summary>Runs <paramref name="answer"/> one round trip from now; at once without a simulated ping. A logout in between drops it.</summary>
    public void AnswerLater(string request, Action answer)
    {
        if (PingMs is not (> 0 and var ping))
        {
            answer();
            return;
        }
        var session = _session;
        _ctx.Clock.Scheduler.Schedule(Now + ping, "answer:" + request, () =>
        {
            if (session == _session && LoggedIn)
                answer();
        });
    }

    /// <summary>Skua's <c>Wait.IsActionAvailable</c>: false for an unknown action and while the player is not playing.</summary>
    public bool ClientActionFree(string action)
    {
        lock (Sync)
            return Alive && LoggedIn && ClientLockMs.TryGetValue(action, out var cooldown) &&
                   (!_clientLockedAtMs.TryGetValue(action, out var since) || Now - since >= cooldown);
    }

    /// <summary>The client's <c>coolDown</c>: starts the lock, or returns false while it still runs (the client then sends nothing).</summary>
    public bool TakeClientLock(string action)
    {
        lock (Sync)
        {
            if (_clientLockedAtMs.TryGetValue(action, out var since) && Now - since < ClientLockMs[action])
                return false;
            _clientLockedAtMs[action] = Now;
            return true;
        }
    }

    public void Signal(ClientSignal signal)
    {
        lock (Sync)
            _signals[(int)signal] = true;
    }

    /// <summary>Takes the signal: true once per answer.</summary>
    public bool TakeSignal(ClientSignal signal)
    {
        lock (Sync)
        {
            var set = _signals[(int)signal];
            _signals[(int)signal] = false;
            return set;
        }
    }

    // ---------------------------------------------------------------- bank

    /// <summary>The bank window: the answer to a load opens it (Game.as "loadBank"), and moving or loading a shop closes it (menuClose).</summary>
    public bool BankWindowOpen { get; private set; }

    /// <summary>The client's bank request. Skua sends none while the bank window is open.</summary>
    public void RequestBank() => AnswerLater("loadBank", () =>
    {
        lock (Sync)
            BankLoaded = BankWindowOpen = true;
        Signal(ClientSignal.BankLoaded);
    });

    // ---------------------------------------------------------------- joins

    /// <summary>
    /// Map loading after the server's answer. <see cref="Scenarios.WorldSetup.JoinDelayMs"/> holds both, so a simulated ping takes the
    /// measured one out of it.
    /// </summary>
    private int MapLoadMs => Math.Max(0, PingMs == null ? Rules.JoinDelayMs : Rules.JoinDelayMs - JoinDelayPingMs);

    /// <summary>
    /// A script's join packet: it returns at once. The answer moves the character into the map (or refuses), and the map is
    /// <see cref="MapLoaded"/> when its files are loaded.
    /// </summary>
    public void RequestJoin(string mapRequest, string? cell, string? pad)
    {
        var (name, room) = ParseMapRequest(mapRequest);
        if (string.IsNullOrEmpty(name))
            return;
        AnswerLater("join", () => Enter(name, room, cell, pad, JoinRefusal(name)));
    }

    /// <summary>The server's answer to a join or a goto. Faults and refusals apply to these, not to the start position or the relogin join.</summary>
    private void Enter(string name, int? room, string? cell, string? pad, string? refused)
    {
        if (FaultRefuses("join", name))
        {
            Record.Add(new RunEvent(RunEventKind.JoinRefused) { Map = name, Reason = "scenario fault" });
            return;
        }
        if ((refused ?? RoomRefusal(name, room)) is { } refusal)
        {
            // The server refuses the join: the character stays where it is and the client gets the warning.
            SendServerString("warning", refusal);
            Record.Add(new RunEvent(RunEventKind.JoinRefused) { Map = name, Reason = refusal });
            return;
        }
        EnterMap(name, room, cell, pad, MapLoadMs, raiseEvents: true);
    }

    /// <summary>The client's <c>reloadCurrentMap</c>: only the map files are loaded again, without the server.</summary>
    public void ReloadMap() => EnterMap(MapName, RoomNumber, Cell, Pad, MapLoadMs, raiseEvents: true);
}
