namespace SkuaSim.Core.World;

/// <summary>
/// Auto attack and skill executor state. The combat tick deals the class's full DPS when both of its damage sources
/// fire: the slot-0 attack (the "auto attack") and the other skills. AQW starts the auto attack when you attack a
/// monster ("Double click a monster to start Auto Attacking it", from the real skill text) and fires slot 0 on its own
/// only when the skill's <c>auto</c> flag is set. Some classes (e.g. Chrono ShadowHunter) have a non-automatic slot 0
/// that only fires when the rotation or the script uses skill 0. When a source does not fire, the tick deals only the
/// other source's share, estimated from the skills' damage per cooldown (one use per 1 s combat tick at most).
/// </summary>
public sealed partial class SimWorld
{
    private const int ManualSkillWindowMs = 2000;
    private readonly long[] _manualSkillUseMs = Enumerable.Repeat(long.MinValue / 2, 6).ToArray();
    private string? _damageSourceNote;
    private readonly HashSet<string> _autoAttackWarnings = new(StringComparer.Ordinal);

    /// <summary>The client's auto attack loop: started by attacking a monster, stopped by CancelAutoAttack or losing the target.</summary>
    public bool AutoAttacking { get; private set; }

    /// <summary>Skua's skill executor (Skills.Start/Stop/Pause/Resume). Starts running, as the simulator always did.</summary>
    public bool SkillExecutorRunning { get; private set; } = true;

    /// <summary>The rotation the executor runs (null: none loaded, or the class is in no rotations file).</summary>
    public SkillRotation? Rotation { get; private set; }

    public void SetSkillExecutorRunning(bool running)
    {
        lock (Sync)
        {
            if (SkillExecutorRunning == running)
                return;
            SkillExecutorRunning = running;
            Trace.Info(running ? "Skill executor started." : "Skill executor stopped.");
        }
    }

    /// <summary>
    /// A rotation was asked for and none was found while rotations files are loaded: Skua then loads no skills (there
    /// is no generic entry), so the executor fires nothing and only the auto attack hits. Without any rotations file
    /// (e.g. an older data snapshot) the rotation is just unknown and the skills keep firing as before.
    /// </summary>
    public bool RotationMissing { get; private set; }

    public void SetRotation(SkillRotation? rotation, string requested)
    {
        lock (Sync)
        {
            Rotation = rotation;
            RotationMissing = rotation == null && _ctx.AdvancedSkills.Files.Count > 0;
            if (rotation != null)
                Trace.Info($"Skill rotation loaded: {rotation.Describe()}.");
            else if (RotationMissing)
                Trace.Warn($"No skill rotation for {requested} in {RotationFilesText()}: Skua loads no skills for it, so only the auto attack hits.");
            else
                Trace.Info($"Skill rotation for {requested} unknown (no rotations file loaded): the skills are assumed to fire.");
        }
    }

    private string RotationFilesText() =>
        _ctx.AdvancedSkills.Files.Count > 0 ? string.Join(", ", _ctx.AdvancedSkills.Files) : "none loaded";

    /// <summary>Skua's Combat.CancelAutoAttack: stops the auto attack loop; the target stays selected.</summary>
    public void CancelAutoAttack()
    {
        lock (Sync)
        {
            if (AutoAttacking)
                Trace.Info("Auto attack cancelled (target kept).");
            AutoAttacking = false;
        }
    }

    public void RecordManualSkillUse(int index)
    {
        lock (Sync)
        {
            if (index is >= 0 and < 6)
                _manualSkillUseMs[index] = Now;
            if (index >= 0 && index < Skills.Length)
                Skills[index].LastUse = Now;
        }
    }

    private bool UsedManuallyRecently(int index) => Now - _manualSkillUseMs[index] <= ManualSkillWindowMs;

    /// <summary>Damage per cooldown of a damaging, unlocked skill in slots 0-4 (0 otherwise).</summary>
    private double SkillWeight(int index)
    {
        if (index >= Skills.Length || index > 4)
            return 0;
        var s = Skills[index];
        if (s.Locked || !s.IsOk || s.Damage <= 0)
            return 0;
        return s.Damage * 1000.0 / Math.Max(1000, s.Cooldown);
    }

    /// <summary>Share (0-1) of the class DPS that the active damage sources deal this tick.</summary>
    internal double DamageSourceShare()
    {
        var slot0Auto = Skills.Length == 0 || Skills[0].Auto;
        var slot0Name = Skills.Length > 0 ? Skills[0].Name : "Auto Attack";
        var executor = SkillExecutorRunning && !RotationMissing;
        var rotationFires0 = executor && Rotation?.UsesSlot0 == true;
        var aaFires = (slot0Auto && AutoAttacking) || rotationFires0 || UsedManuallyRecently(0);

        var weights = Enumerable.Range(0, 5).Select(SkillWeight).ToArray();
        var total = weights.Sum();
        var aaShare = total > 0 ? weights[0] / total : 0;
        var manualSkillsShare = total > 0 ? Enumerable.Range(1, 4).Where(UsedManuallyRecently).Sum(i => weights[i]) / total : 0;

        double share;
        string note;
        if (executor && aaFires)
        {
            share = 1.0;
            note = "skills + slot 0";
        }
        else if (executor)
        {
            share = 1.0 - aaShare;
            note = $"skills only: slot 0 '{slot0Name}' does not fire";
        }
        else
        {
            share = (aaFires ? aaShare : 0) + manualSkillsShare;
            note = (aaFires, manualSkillsShare > 0) switch
            {
                (true, true) => "slot 0 + skills used by the script",
                (true, false) => slot0Auto && AutoAttacking ? $"auto attack only ({NoSkillsReason})" : $"slot 0 '{slot0Name}' used by the script only",
                (false, true) => "skills used by the script only (no slot 0)",
                _ => $"nothing fires: {NoSkillsReason} and no auto attack"
            };
        }
        share = Math.Clamp(share, 0, 1);

        if (!slot0Auto && executor && !aaFires)
            WarnOnce($"nonauto:{CurrentClass?.Name}:{Rotation?.Source}",
                $"Class '{CurrentClass?.Name ?? "?"}': slot 0 '{slot0Name}' is not automatic (auto: false) and " +
                (Rotation != null ? $"the skill rotation ({Rotation.Source}) never uses skill 0" : "no skill rotation is loaded") +
                $": it never fires, so the simulator drops its estimated {aaShare:P0} share of the class damage. " +
                "Add skill 0 to the rotation (e.g. in UserAdvancedSkills.json) or call Skills.UseSkill(0).");

        if (note != _damageSourceNote)
        {
            if (_damageSourceNote != null || share < 1.0)
                Trace.Info($"Damage sources: {note} → {share:P0} of the class DPS.");
            _damageSourceNote = note;
        }
        if (share <= 0)
            WarnOnce("nodamage", $"The player deals no damage: {note}. In Skua the target would not take damage either.");
        return share;
    }

    private string NoSkillsReason => SkillExecutorRunning ? "no skill rotation loaded for the class" : "skill executor stopped";

    private void WarnOnce(string key, string text)
    {
        if (_autoAttackWarnings.Add(key))
            Trace.Warn(text);
    }
}
