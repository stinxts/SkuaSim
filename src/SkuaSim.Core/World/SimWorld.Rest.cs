namespace SkuaSim.Core.World;

/// <summary>
/// Passive HP/mana regeneration and resting, from Collector 1.10.0's own-value timelines (one player alone in the room;
/// 511 gain steps in 4 classes, docs/research/2026-12-12_regen.md §6). Measured:
/// <list type="bullet">
/// <item>the server's gains fall on a running ~1,009 ms tick (<see cref="RegenTickMs"/>);</item>
/// <item>out of combat: +15 % of max HP (rounded up) and +15 mana together, at least <see cref="IdleRegenTicks"/> ticks
/// after the previous such gain. Time spent in combat counts: the gain is usually due already when a fight ends and then
/// comes on one of the next ticks, not a fixed time after the fight;</item>
/// <item>resting: the same gain on every tick, from the first tick after one <c>restRequest</c> until full;</item>
/// <item>in combat: +3 mana at least <see cref="CombatManaTicks"/> ticks after the previous +3 (a timer of its own), no HP;</item>
/// <item>a gain is cut at the maximum.</item>
/// </list>
/// Choices the data does not settle: the tick's phase (here: multiples of the period from the start of the run), a gain
/// is only used up when something is missing (the data fits, few cases), and being full or in combat ends the resting
/// while moving does not (reported as synthesized when it matters).
/// <para>
/// Client rules of <c>Player.Rest</c> → <c>world.rest</c> (Game4000r9.swf, World.as:7883-7922): nothing unless the player
/// is out of combat (<c>intState == 1</c>); one <c>restRequest</c> per call, and none while the 2 s rest timer runs. A
/// <c>restRequest</c> packet sent by the script or by Skua's <c>RestPackets</c> option skips that timer.
/// </para>
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The client's rest timer: one <c>restRequest</c> per 2,000 ms at most.</summary>
    public const int RestRequestIntervalMs = 2000;

    /// <summary>The server's regeneration tick: 27 idle steps of 6 ticks and 65 combat steps of 9 ticks average 1,008.9 ms per tick.</summary>
    public const int RegenTickMs = 1009;

    /// <summary>Ticks between two out-of-combat gains without resting (~6.05 s).</summary>
    public const int IdleRegenTicks = 6;

    /// <summary>Ticks between two in-combat mana gains (~9.08 s).</summary>
    public const int CombatManaTicks = 9;

    /// <summary>One out-of-combat or rest gain: 15 % of max HP, rounded up (3,235 → 486), and 15 mana.</summary>
    public const int RegenHealthPercent = 15;

    /// <summary>Flat or 15 % of the pool: every class seen has 100 max mana, so the two are the same.</summary>
    public const int RegenMana = 15;

    public const int CombatRegenMana = 3;

    /// <summary>The out-of-combat HP gain for a maximum, before the cut at the maximum.</summary>
    public static int RegenHealthStep(int maxHealth) => (int)((maxHealth * (long)RegenHealthPercent + 99) / 100);

    private long _lastRestRequestMs = long.MinValue / 4;
    private bool _resting;
    private (string Map, string Cell, int X, int Y) _restPlace;

    private long _regenTick;
    private long _lastIdleRegenTick = long.MinValue / 4;
    private long _lastCombatManaTick = long.MinValue / 4;

    /// <summary>
    /// Rest requests of the script that reached the server (<c>Player.Rest</c> calls and <c>restRequest</c> packets) and
    /// those that did nothing (in combat, or the client's timer running). Requests of the <c>RestPackets</c> option are
    /// not counted: Skua sends one every 1.2 s out of combat.
    /// </summary>
    public long RestRequests { get; private set; }
    public long RestCallsIgnored { get; private set; }

    /// <summary>Skua's <c>Player.Rest</c>: one rest request when out of combat and the 2 s rest timer is not running.</summary>
    public void Rest()
    {
        lock (Sync)
        {
            if (!Alive || !LoggedIn)
                return;
            if (!InCombat && Now - _lastRestRequestMs < RestRequestIntervalMs)
            {
                RestCallsIgnored++;
                return; // the client's rest timer is still running: no request is sent
            }
            if (ReceiveRestRequest())
                _lastRestRequestMs = Now;
        }
    }

    /// <summary>A <c>restRequest</c> packet: no client timer, but nothing happens in combat. True when the player rests.</summary>
    public bool ReceiveRestRequest()
    {
        lock (Sync)
        {
            if (!Alive || !LoggedIn)
                return false;
            if (InCombat)
            {
                RestCallsIgnored++;
                Trace.Info("Rest ignored: the player is in combat (resting works only out of combat).");
                return false;
            }
            RestRequests++;
            _resting = true;
            _restPlace = (MapName, Cell, PositionX, PositionY);
            return true;
        }
    }

    /// <summary>Full HP and full MP (Skua's <c>Wait.ForFullyRested</c> / <c>Rest(full: true)</c> condition).</summary>
    public bool FullyRested
    {
        get
        {
            lock (Sync)
                return Health >= MaxHealth && Mana >= MaxMana;
        }
    }

    private void StartPassiveRegen() =>
        _ctx.Clock.Scheduler.ScheduleRecurring(Now + RegenTickMs, RegenTickMs, "regen:tick", () =>
        {
            lock (Sync)
                PassiveRegenTick();
            return true;
        }, CombatEventOrder.PassiveRegen);

    /// <summary>
    /// One server regeneration tick. Changes only HP and mana, which are not part of the no-progress fingerprint, so an
    /// idle player still stalls. The scenario's rates replace the measured rule for their own value, resting included.
    /// </summary>
    private void PassiveRegenTick()
    {
        _regenTick++;
        if (!Alive || !LoggedIn)
        {
            _resting = false;
            return;
        }

        // The scenario's fixed HP rate; while the player attacks, the combat upkeep applies it (SimWorld.CombatEvents.cs).
        var fixedRate = _ctx.Scenario.Player.RegenPercentPerSecond;
        if (!_combatTickerActive && fixedRate is > 0 and var percent)
        {
            var before = Health;
            Health = Math.Min(MaxHealth, Health + (int)(MaxHealth * percent / 100.0 * RegenTickMs / 1000));
            RecordHeal(before, "scenario regeneration");
        }

        var measuredMana = ManaModelled && _ctx.Scenario.Player.ManaRegenPerSecond is null;
        if (InCombat)
        {
            _resting = false;
            if (measuredMana && Mana < MaxMana && _regenTick - _lastCombatManaTick >= CombatManaTicks)
            {
                _lastCombatManaTick = _regenTick;
                SetMana(CurrentMana() + CombatRegenMana);
            }
            return;
        }

        var heal = fixedRate is null && Health < MaxHealth;
        var mana = measuredMana && Mana < MaxMana;
        if (!heal && !mana)
        {
            _resting = false;
            return;
        }
        // Skua sends a restRequest every 1.2 s out of combat while the option is on, the first one at once.
        var restPackets = _ctx.GetBotOption("RestPackets", false);
        if (!_resting && !restPackets && _regenTick - _lastIdleRegenTick < IdleRegenTicks)
            return;
        if (_resting && !restPackets && _restPlace != (MapName, Cell, PositionX, PositionY))
            Trace.Synthesize("rest-after-moving",
                "The player kept resting after moving or changing cell: no source says whether the server ends the rest then " +
                "(only a full or fighting player is known to stop).");

        _lastIdleRegenTick = _regenTick;
        if (heal)
        {
            var before = Health;
            Health = Math.Min(MaxHealth, Health + RegenHealthStep(MaxHealth));
            RecordHeal(before, _resting || restPackets ? "resting" : "regeneration");
        }
        if (mana)
            SetMana(CurrentMana() + RegenMana);
    }
}
