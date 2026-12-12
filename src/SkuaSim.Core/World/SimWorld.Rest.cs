namespace SkuaSim.Core.World;

/// <summary>
/// Resting (Skua <c>Player.Rest</c> → the client's <c>world.rest</c>). Client rules (Game4000r9.swf, World.as:7883-7922,
/// <c>restTimer = new Timer(2000, 1)</c> at World.as:258):
/// <list type="bullet">
/// <item><c>rest()</c> does nothing unless the player is out of combat (<c>intState == 1</c>);</item>
/// <item>it sends one <c>restRequest</c> (plus the rest emote) only when the 2 s rest timer is not running, so at most one
/// request every 2 s; the timer's handler sends nothing more (it stops the timer once the 1,900 ms "rest" lock has
/// passed), so another request needs another <c>rest()</c> call.</item>
/// </list>
/// What one request restores is server-only (MECHANICS_RESEARCH.md §5): the amount here is synthesized and reported.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The client's rest timer: one <c>restRequest</c> per 2,000 ms at most.</summary>
    public const int RestRequestIntervalMs = 2000;

    /// <summary>
    /// Share of max HP and max MP one rest request restores. No source states it (server-only); 15 % follows the +15 MP
    /// out-of-combat mana steps of 100 max MP that may be rest ticks (MECHANICS_RESEARCH.md §3.3, inference).
    /// </summary>
    public const double RestFractionPerRequest = 0.15;

    private long _lastRestRequestMs = long.MinValue / 4;

    /// <summary>Rest requests the client sent (accepted calls) and calls it ignored (in combat or timer running).</summary>
    public long RestRequests { get; private set; }
    public long RestCallsIgnored { get; private set; }

    /// <summary>Skua's <c>Player.Rest</c>: one rest request when out of combat and the 2 s rest timer is not running.</summary>
    public void Rest()
    {
        lock (Sync)
        {
            if (!Alive || !LoggedIn)
                return;
            if (InCombat)
            {
                RestCallsIgnored++;
                Trace.Info("Rest ignored: the player is in combat (the client rests only out of combat).");
                return;
            }
            if (Now - _lastRestRequestMs < RestRequestIntervalMs)
            {
                RestCallsIgnored++;
                return; // the client's rest timer is still running: no request is sent
            }

            _lastRestRequestMs = Now;
            RestRequests++;
            Trace.Synthesize("rest-amount",
                $"A rest request restores {RestFractionPerRequest * 100:0} % of max HP and max MP: the amount is decided by the server and no " +
                "source states it (15 % follows the +15 MP out-of-combat mana steps, an inference).");
            var hp = (int)Math.Ceiling(MaxHealth * RestFractionPerRequest);
            Health = Math.Min(MaxHealth, Health + hp);
            if (ManaModelled)
                SetMana(CurrentMana() + PlayerMaxMana * RestFractionPerRequest);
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
}
