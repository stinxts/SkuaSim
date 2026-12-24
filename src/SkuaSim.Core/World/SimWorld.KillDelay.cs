namespace SkuaSim.Core.World;

/// <summary>
/// The kill delay (<c>world.killDelayMs</c>): a calibrated value, not a captured mechanic. When the player's target dies, his attack clocks
/// (the auto attack timer, the skill cooldowns, the global cooldown) stand still for this long and nothing new is used, so every change of
/// target costs exactly this time. A pause that leaves the cooldowns running costs almost nothing: they are mostly longer than the pause.
/// <para>
/// One hit that kills the target and others costs one delay; the death of another monster costs none. The delay starts at the death, so a
/// wait for a respawn runs at the same time. The fight against one living monster, respawns, monster attacks, DoT ticks, auras and actions
/// already on their way (SimWorld.Latency.cs) are not touched.
/// </para>
/// Calibrated with <c>class-accuracy --farm --ping capture</c> on the data of 2026-12-23 (PLAN.md 3.2 item 19).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>The kill delay when the scenario sets none: one value for every class and room, fitted to the class sampler's farm rooms.</summary>
    public const int DefaultKillDelayMs = 200;

    public const int MaxKillDelayMs = 5000;

    private long _attacksHeldUntilMs = NeverUsedMs;

    /// <summary>The kill delay in use; 0 = off.</summary>
    public int KillDelayMs => Math.Clamp(Rules.KillDelayMs ?? DefaultKillDelayMs, 0, MaxKillDelayMs);

    private void HoldAttacksAfterKill()
    {
        var delay = KillDelayMs;
        if (delay == 0)
            return;
        _attacksHeldUntilMs = Math.Max(_attacksHeldUntilMs, Now) + delay;
        _gcdStartMs += delay;
        _autoAttackDueMs += delay;
        for (var slot = 0; slot < _skillUsedAtMs.Length; slot++)
            _skillUsedAtMs[slot] += delay;
        Trace.Synthesize("kill-delay",
            $"After the player's target dies, his attacks and cooldowns stand still for {delay} ms: a calibrated value that brings the simulator's kills per minute close to the game's, " +
            "not a captured mechanic. Set world.killDelayMs (or --kill-delay) to change it; 0 = off.");
    }
}
