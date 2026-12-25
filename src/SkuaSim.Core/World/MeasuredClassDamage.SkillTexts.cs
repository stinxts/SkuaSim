using System.Globalization;
using System.Text.RegularExpressions;
using SkuaSim.Collector.Models;

namespace SkuaSim.Core.World;

/// <summary>What only the captured skill texts of the game tell: the HP a skill costs and how long a heal over time lasts.</summary>
public sealed partial class MeasuredClassDamage
{
    /// <summary>
    /// The HP one use costs, as a share of the own maximum; <paramref name="PerTarget"/>: for every target it hits.
    /// <paramref name="Chance"/>: how often a use costs it (some do only in a state the simulator does not follow).
    /// </summary>
    public sealed record HpCost(double Share, bool PerTarget, double Chance = 1);

    /// <summary>
    /// "Costs 20% of your maximum health", "sacrificing 10% of your health per target hit", "burning you for 10% of your health per
    /// target hit". The 2026-12-14 data confirms the size: all 2,055 HP losses on own casts of Void Highlord are 20 % of the
    /// maximum, those of Dragon of Time 10, 20 and 30 % (one to three targets).
    /// </summary>
    [GeneratedRegex(@"(?:\bcost(?:s|ing)?|\bsacrificing|\bburning you for)\s+(\d+)% of (?:your )?(?:max(?:imum)? )?(?:hp|health)\b( per target)?", RegexOptions.IgnoreCase)]
    private static partial Regex HpCostText();

    /// <summary>"While using Blood Arts, costs 10% of your max HP": depends on a state the simulator does not follow.</summary>
    [GeneratedRegex(@"\b(?:while|if|when)\b[^.]*$", RegexOptions.IgnoreCase)]
    private static partial Regex ConditionBefore();

    [GeneratedRegex(@"\bsacrifice your health\b|\bat the cost of your health\b|\blowers your blood count\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnsizedHpCostText();

    /// <summary>A heal over time that is put on, not one whose power changes.</summary>
    [GeneratedRegex(@"\bHoT\b(?! (?:and DoT )?power)|\bheal(?:s|ing)?\b[^.]{0,30}\bover time\b", RegexOptions.IgnoreCase)]
    private static partial Regex HotText();

    [GeneratedRegex(@"(\d+)[ -]seconds?\b", RegexOptions.IgnoreCase)]
    private static partial Regex SecondsText();

    /// <summary>An aura of the skill in <paramref name="Slot"/> that lets every damaging skill reach <paramref name="Targets"/> monsters.</summary>
    public sealed record TargetAura(int Slot, int Targets, int DurationMs);

    /// <summary>"Applies Transcending Flames for 20 seconds, causing your damaging skills to target up to 3 foes".</summary>
    [GeneratedRegex(@"\bfor (\d+) seconds?,[^.]*?\byour damaging skills to target up to (\d+) (?:foes|targets|enemies|monsters)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TargetAuraText();

    /// <summary>
    /// The aura of a class whose skills reach more monsters than their sAct <c>tgtMax</c> says. In the 2026-12-23 data only one of the 108
    /// classes hits more than that, and it has this text: Scion of Flames, tgtMax 1, 2.8 monsters per use in a farm room, stated 3.
    /// </summary>
    public static TargetAura? TargetAuraOf(CapturedClassProfile captured) =>
        captured.Skills.Where(s => s.Slot is > 0 and < Slots).OrderBy(s => s.Slot)
            .Select(s => (s.Slot, Match: TargetAuraText().Match(s.Description ?? ""))).Where(s => s.Match.Success)
            .Select(s => new TargetAura(s.Slot, int.Parse(s.Match.Groups[2].ValueSpan, CultureInfo.InvariantCulture), 1000 * int.Parse(s.Match.Groups[1].ValueSpan, CultureInfo.InvariantCulture)))
            .FirstOrDefault();

    /// <summary>The cost a skill text states; <paramref name="unknown"/>: it names a cost without its size, or only in some state.</summary>
    public static HpCost? HpCostOf(string? text, out bool unknown)
    {
        unknown = false;
        if (string.IsNullOrEmpty(text))
            return null;
        var match = HpCostText().Match(text);
        unknown = match.Success ? ConditionBefore().IsMatch(text[..match.Index]) : UnsizedHpCostText().IsMatch(text);
        return match.Success && !unknown
            ? new HpCost(int.Parse(match.Groups[1].ValueSpan, CultureInfo.InvariantCulture) / 100.0, match.Groups[2].Success)
            : null;
    }

    /// <summary>
    /// The longest heal over time in the class's skill and passive texts, in ms: the seconds nearest to it in its sentence, else the
    /// captured duration of an aura the sentence names; 0 = no text tells.
    /// </summary>
    public static int HotDurationMs(CapturedClassProfile captured)
    {
        var longest = 0;
        var texts = captured.Skills.Where(s => s.Slot is >= 0 and < Slots).Select(s => s.Description).Concat(captured.Passives.Select(p => p.Description));
        foreach (var sentence in texts.SelectMany(t => (t ?? "").Split('.')))
        {
            if (HotText().Match(sentence) is not { Success: true } hot)
                continue;
            var seconds = SecondsText().Matches(sentence).OrderBy(m => Math.Abs(m.Index - hot.Index))
                .Select(m => int.Parse(m.Groups[1].ValueSpan, CultureInfo.InvariantCulture)).FirstOrDefault();
            if (seconds == 0)
                seconds = captured.Auras.Values.Where(a => a.TargetScope == "self" && a.Name.Length > 3 && sentence.Contains(a.Name, StringComparison.OrdinalIgnoreCase))
                    .Select(a => a.DurationSeconds).DefaultIfEmpty(0).Max();
            longest = Math.Max(longest, seconds * 1000);
        }
        return longest;
    }
}
