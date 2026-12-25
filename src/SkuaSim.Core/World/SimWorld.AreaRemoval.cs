namespace SkuaSim.Core.World;

/// <summary>
/// Skills that take the area of effect away from every skill for a while (<see cref="MeasuredClassDamage.OneTarget"/>, from the skill texts).
/// Only the number of targets changes: the damage and mana that come with the state are in the captured averages already.
/// </summary>
public sealed partial class SimWorld
{
    private long _oneTargetUntilMs;
    private long _oneTargetPreparedUntilMs;
    private int _oneTargetUses;

    /// <summary>Whether every skill hits only its main target now.</summary>
    private bool AreaRemoved => Now < _oneTargetUntilMs && MeasuredDamage?.OneTarget != null;

    /// <summary>Called after every accepted use, once its hits are dealt.</summary>
    private void FollowAreaRemoval(int slot)
    {
        if (MeasuredDamage?.OneTarget is not { } removal)
            return;
        if (removal.EndSlots.Contains(slot))
        {
            ResetAreaRemoval();
            return;
        }
        if (slot != removal.Slot)
            return;
        _oneTargetUses = Now < _oneTargetPreparedUntilMs ? _oneTargetUses + 1 : 1;
        _oneTargetPreparedUntilMs = Now + removal.DurationMs;
        if (_oneTargetUses < removal.UsesNeeded)
            return;
        _oneTargetUntilMs = Now + removal.DurationMs;
        Trace.Synthesize("area-removal", $"Skill {slot}'s text removes the area of effect of every skill. The simulator starts it after the hits of " +
            $"{(removal.UsesNeeded > 1 ? $"use {removal.UsesNeeded} of the skill" : "the skill")}, renews it with every further use and ends it after {removal.DurationMs / 1000} s" +
            $"{(removal.EndSlots.Count > 0 ? $" or after the hits of skill {string.Join(" or ", removal.EndSlots)}" : "")}; no captured packet shows the exact moment.");
    }

    /// <summary>Death, a class change or the skill that ends it.</summary>
    private void ResetAreaRemoval()
    {
        _oneTargetUntilMs = _oneTargetPreparedUntilMs = 0;
        _oneTargetUses = 0;
    }
}
