namespace SkuaSim.Core.World;

/// <summary>
/// Auto attack and skill executor state. The combat events (one per damage source, SimWorld.CombatEvents.cs) deal the
/// class's full DPS when both of its damage sources fire: the slot-0 attack (the "auto attack") and the other skills. AQW starts the auto attack when you attack a
/// monster ("Double click a monster to start Auto Attacking it", from the real skill text) and fires slot 0 on its own
/// only when the skill's <c>auto</c> flag is set. Some classes (e.g. Chrono ShadowHunter) have a non-automatic slot 0
/// that only fires when the rotation or the script uses skill 0. When a source does not fire, only the other sources'
/// share is dealt, estimated from the skills' damage per second at their real cadence (cooldown × haste, the global
/// cooldown; SimWorld.Cooldowns.cs, Phase 1 stage B2). Skills
/// without a damage value and rotation rules are unknowns: they never lower the damage and are warned about
/// (see <see cref="DamageSourceShare"/>).
/// </summary>
public sealed partial class SimWorld
{
    private const int ManualSkillWindowMs = 2000;
    private readonly long[] _manualSkillUseMs = Enumerable.Repeat(long.MinValue / 2, 6).ToArray();
    private string? _damageSourceNote;
    private readonly HashSet<string> _autoAttackWarnings = new(StringComparer.Ordinal);

    /// <summary>The client's auto attack loop: started by attacking a monster, stopped by CancelAutoAttack or losing the target.</summary>
    public bool AutoAttacking { get; private set; }

    /// <summary>
    /// Skua's skill executor (Skills.Start/Stop/Pause/Resume). Off until the script starts it: in Skua.Core 2.1.6 the
    /// skill timer runs only after <c>Start</c>/<c>StartAdvanced</c> (PLAN.md), so a script that never starts it
    /// fights with the auto attack alone.
    /// </summary>
    public bool SkillExecutorRunning { get; private set; }

    /// <summary>The rotation the executor runs (null: nothing loaded yet; starting the executor then loads the generic one).</summary>
    public SkillRotation? Rotation { get; private set; }

    public void SetSkillExecutorRunning(bool running)
    {
        lock (Sync)
        {
            if (running && Rotation == null)
                SetRotation(null, "Skills.Start() with no rotation loaded");
            if (SkillExecutorRunning == running)
                return;
            SkillExecutorRunning = running;
            Trace.Info(running ? "Skill executor started." : "Skill executor stopped.");
            if (running)
            {
                _executorStartedMs = Now;
                EnsureExecutorChain();
            }
            else
            {
                _executorChain++;
                _executorChainActive = false;
                _cooldownWait = null;
            }
        }
    }

    /// <summary>Skua's Skills.Stop(): stops the skill timer and, like Skua.Core 2.1.6, cancels the auto attack and the target.</summary>
    public void StopSkills()
    {
        lock (Sync)
        {
            SetSkillExecutorRunning(false);
            ResetRotation(); // AdvancedSkillProvider.Stop resets the rotation
            if (Target != null || AutoAttacking)
                Trace.Info("Skills.Stop(): auto attack and target cancelled.");
            ClearTarget();
        }
    }

    /// <summary>
    /// Loads the rotation the executor runs. Null (a class missing from the rotations file, no file, or a skill string
    /// with no skill) loads Skua's generic rotation <c>0 | 1 | 2 | 3 | 4</c>, as Skua.Core 2.1.6 does.
    /// </summary>
    public void SetRotation(SkillRotation? rotation, string requested)
    {
        lock (Sync)
        {
            if (rotation == null)
            {
                var reason = _ctx.AdvancedSkills.Files.Count > 0
                    ? $"{requested} is not in {string.Join(", ", _ctx.AdvancedSkills.Files)}"
                    : $"{requested}; no rotations file loaded";
                rotation = SkillRotation.Generic(reason);
            }
            Rotation = rotation;
            ResetRotation(); // a new provider starts at the first entry
            Trace.Info($"Skill rotation loaded: {rotation.Describe()}.");
            foreach (var doubt in rotation.Doubts)
                if (_doubtsTold.Add(rotation.Source + doubt)) // a script may load the same rotation again and again
                    Trace.Warn($"Skill rotation {rotation.Source}, {doubt}");
        }
    }

    private readonly HashSet<string> _doubtsTold = new();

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

    /// <summary>
    /// Damage per cooldown of an unlocked skill in slots 0-4, used to split the class DPS between its sources.
    /// 0 for a locked slot, a slot past 4 or a heal (negative <c>damage</c>). Null = unknown: the captured <c>sAct</c>
    /// says <c>damage: 0</c>, which real data shows on DoT, buff and effect skills (e.g. Blaze Binder "Choking Shadow
    /// Smoke", Rogue "Footwork", Lord of Order "Harmony" in gamedata.json) whose damage comes from auras, so 0 would be
    /// a guess. Like an unknown drop rate, an unknown weight is never treated as 0 (PLAN.md, revised 2026-12-09).
    /// </summary>
    private double? SkillWeight(int index)
    {
        if (index >= Skills.Length || index > 4)
            return 0;
        var s = Skills[index];
        if (s.Locked || !s.IsOk || s.Damage < 0)
            return 0;
        if (s.Damage == 0)
            return null;
        // Damage per second when the source fires at its real cadence (cooldown × haste, at least the global cooldown
        // for a non-auto skill; B2), no longer once per 1 s round.
        return s.Damage * 1000.0 / SourceIntervalMs(index);
    }

    /// <summary>
    /// Share (0-1) of the class DPS that the active damage sources deal per 1 s combat round. Rule for what the simulator cannot
    /// know yet (no aura simulation, no damage number): an unknown never lowers the damage, it is reported instead.
    /// A slot 0 that the rotation uses only under rules counts as firing, and when a firing source has an unknown
    /// weight the share is not reduced (the known weights give only an upper bound for the others' share).
    /// </summary>
    /// <remarks>
    /// <see cref="DamageSplit.Fractions"/> gives each firing slot (0-4) its part of that share, so the per-skill combat
    /// events (SimWorld.CombatEvents.cs) deal the same total as the old 1 s tick. A firing slot gets the share in
    /// proportion to its known weight (damage per cooldown). A firing slot whose weight is unknown gets no part of its
    /// own: the known sources carry the class damage, as the old model did. Only when every firing slot is unknown is
    /// the share dealt as one class-level block (<see cref="ClassBlockSource"/>), never averaged over the skills. Both cases are reported per skill with <c>Trace.Synthesize</c> (user
    /// decision 2026-12-10).
    /// </remarks>
    internal DamageSplit DamageSourceSplit()
    {
        var slot0Auto = Skills.Length == 0 || Skills[0].Auto;
        var slot0Name = Skills.Length > 0 ? Skills[0].Name : "Auto Attack";
        var executor = SkillExecutorRunning;
        var rotationFires0 = executor && Rotation?.UsesSlot0 == true;
        var aaFiresUnconditionally = (slot0Auto && AutoAttacking) || UsedManuallyRecently(0) ||
                                     (rotationFires0 && Rotation!.UsesSlot0Always);
        var aaFires = aaFiresUnconditionally || rotationFires0;
        var slot0Conditional = aaFires && !aaFiresUnconditionally;

        var weights = Enumerable.Range(0, 5).Select(SkillWeight).ToArray();
        var known = weights.Select(w => w ?? 0).ToArray();
        var total = known.Sum();
        var aaShare = total > 0 ? known[0] / total : 0;
        var manualSkills = Enumerable.Range(1, 4).Where(UsedManuallyRecently).ToList();
        var manualSkillsShare = total > 0 ? manualSkills.Sum(i => known[i]) / total : 0;

        // Firing sources whose weight is unknown: then the split is unknown and the damage is not reduced.
        var firing = new List<int>();
        if (aaFires)
            firing.Add(0);
        firing.AddRange(executor ? Enumerable.Range(1, 4) : manualSkills);
        var unknownFiring = firing.Where(i => weights[i] == null).ToList();
        var splitUnknown = !(executor && aaFires) && firing.Count > 0 && unknownFiring.Count > 0;

        double share;
        string note;
        if (executor && aaFires)
        {
            share = 1.0;
            note = slot0Conditional ? "skills + slot 0 (used under rules, counted as firing)" : "skills + slot 0";
        }
        else if (executor)
        {
            share = splitUnknown ? 1.0 : 1.0 - aaShare;
            note = $"skills only: slot 0 '{slot0Name}' does not fire";
        }
        else
        {
            share = splitUnknown ? 1.0 : (aaFires ? aaShare : 0) + manualSkillsShare;
            note = (aaFires, manualSkills.Any(i => weights[i] != 0)) switch
            {
                (true, true) => "slot 0 + skills used by the script",
                (true, false) => slot0Auto && AutoAttacking ? $"auto attack only ({NoSkillsReason})" : $"slot 0 '{slot0Name}' used by the script only",
                (false, true) => "skills used by the script only (no slot 0)",
                _ => $"nothing fires: {NoSkillsReason} and no auto attack"
            };
        }
        if (splitUnknown)
            note += " (split unknown, not reduced)";
        share = Math.Clamp(share, 0, 1);

        if (splitUnknown)
            WarnOnce($"unknownweight:{CurrentClass?.Name}",
                $"Class '{CurrentClass?.Name ?? "?"}': {string.Join(", ", unknownFiring.Select(i => $"skill {i} '{Skills[i].Name}'"))} " +
                (unknownFiring.Count == 1 ? "has" : "have") + " no damage value in the captured skill data (damage 0: a DoT, buff or effect skill whose damage comes from " +
                "auras), so the share of the class damage that each source deals is unknown. The simulator does not reduce " +
                $"the damage for the sources that do not fire ({note}); the real damage may be lower.");

        if (slot0Conditional)
            WarnOnce($"slot0rules:{CurrentClass?.Name}:{Rotation?.Source}",
                $"Class '{CurrentClass?.Name ?? "?"}': the skill rotation ({Rotation?.Source}) uses skill 0 '{slot0Name}' only " +
                "under rules (aura/health/mana conditions): its share of the class damage is counted as if it fired at its own " +
                "cadence, and it deals damage only on the uses the rules allow.");

        if (!slot0Auto && executor && !aaFires)
            WarnOnce($"nonauto:{CurrentClass?.Name}:{Rotation?.Source}",
                $"Class '{CurrentClass?.Name ?? "?"}': slot 0 '{slot0Name}' is not automatic (auto: false) and " +
                (Rotation != null ? $"the skill rotation ({Rotation.Source}) never uses skill 0" : "no skill rotation is loaded") +
                (splitUnknown
                    ? ": it never fires. Its share of the class damage is unknown (other skills have no damage value), so the simulator does not reduce the damage. "
                    : $": it never fires, so the simulator drops its estimated {aaShare:P0} share of the class damage. ") +
                "Add skill 0 to the rotation (e.g. in UserAdvancedSkills.json) or call Skills.UseSkill(0).");

        if (note != _damageSourceNote)
        {
            if (_damageSourceNote != null || share < 1.0)
                Trace.Info($"Damage sources: {note} → {share:P0} of the class DPS.");
            _damageSourceNote = note;
        }
        if (share <= 0)
            WarnOnce("nodamage", $"The player deals no damage: {note}. In Skua the target would not take damage either.");

        var fractions = new double[DamageSourceSlots + 1];
        if (share > 0 && firing.Count > 0)
        {
            var knownFiring = firing.Sum(i => known[i]);
            var className = CurrentClass?.Name ?? "?";
            if (knownFiring > 0)
            {
                foreach (var i in firing)
                    fractions[i] = share * known[i] / knownFiring;
                foreach (var i in unknownFiring)
                    Trace.Synthesize($"skillshare:{className.ToLowerInvariant()}:{i}",
                        $"Class '{className}': skill {i} '{Skills[i].Name}' has no damage value in the captured skill data (damage 0), " +
                        "so it deals no damage of its own; the skills with a known damage carry the class damage (today's model, kept until " +
                        "auras and DoTs are simulated).");
            }
            else
            {
                // No firing skill has a known damage: the class DPS is dealt as one class-level block, never averaged
                // over the skills (user decision 2026-12-10).
                fractions[ClassBlockSource] = share;
                Trace.Synthesize($"skillshare-class:{className.ToLowerInvariant()}",
                    $"Class '{className}': no firing skill has a damage value in the captured skill data " +
                    $"({string.Join(", ", firing.Select(i => i < Skills.Length ? $"skill {i} '{Skills[i].Name}'" : $"slot {i}"))}), " +
                    "so the class damage is dealt as one class-level block, not attributed to any skill.");
            }
        }
        return new DamageSplit(share, fractions);
    }

    /// <summary>Number of damage sources: slot 0 (the auto attack) and skills 1-4.</summary>
    internal const int DamageSourceSlots = 5;

    /// <summary>Index in <see cref="DamageSplit.Fractions"/> of the class-level block, used only when no firing skill has a known damage.</summary>
    internal const int ClassBlockSource = DamageSourceSlots;

    /// <summary>Total share of the class DPS and each slot's part of it (the parts add up to the share).</summary>
    internal readonly record struct DamageSplit(double Share, double[] Fractions);

    private const string NoSkillsReason = "skill executor not running (Skills.Start/StartAdvanced not called, or Stop/Pause)";

    private void WarnOnce(string key, string text)
    {
        if (_autoAttackWarnings.Add(key))
            Trace.Warn(text);
    }
}
