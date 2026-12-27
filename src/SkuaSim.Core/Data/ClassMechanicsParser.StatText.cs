using System.Text.RegularExpressions;

namespace SkuaSim.Core.Data;

/// <summary>
/// The stat changes a sentence states, wherever they stand in it. For a question the parser's effects do not answer: what does the aura do that a packet
/// showed this skill to give (<see cref="GameDataCatalog.SharedAurasOf"/>)? The packet already tells who holds it, how often and how long, so only the numbers are read.
/// </summary>
public static partial class ClassMechanicsParser
{
    /// <summary>One stat change of a sentence. <paramref name="At"/>: where its verb stands. <paramref name="More"/>: the text adds an amount that is not in the number ("+ 1% per stack of Madness").</summary>
    public readonly record struct StatedChange(int At, string? Who, string Stat, double Percent, bool PerStack, bool More);

    /// <summary>"Hit Chance, outgoing damage, and Crit Chance all by 5%" is the same as without "all".</summary>
    private const string By = @"\s+(?:(?:all|each|both)\s+)?by\s+-?" + Num + "%";

    /// <summary>A class of its own: these need the vocabulary of the other file to be there first.</summary>
    private static class StatText
    {
        public static readonly Regex AnyStatVerb = new(
            @"\b(?<verb>increas(?:e|es|ing)|rais(?:e|es|ing)|boost(?:s|ing)?|improv(?:e|es|ing)|reduc(?:e|es|ing)|decreas(?:e|es|ing)|lower(?:s|ing)?)\s+" +
            Who + "?" + StatList + By + @"(?<per>\s+(?:per|for\s+each)\s+stack)?(?<more>,?\s*(?:\+|plus\b))?", Rx);

        /// <summary>"..., and Dodge and Defense by 10% per stack": the verb of the change before counts here too.</summary>
        public static readonly Regex CarriedOn = new(@"\G\s*(?:,\s*(?:and\s+)?|and\s+)" + Who + "?" + StatList + By + @"(?<per>\s+(?:per|for\s+each)\s+stack)?(?<more>,?\s*(?:\+|plus\b))?", Rx);

        /// <summary>The game sends the apostrophe of some texts in a broken encoding ("your opponent�s damage").</summary>
        public static readonly Regex BrokenApostrophe = new(@"(?<=\w)[^\w\s.,;:!?()%+'""\-\[\]/](?=s?\b)", RegexOptions.CultureInvariant);
    }

    /// <summary>The text as the readers below expect it, so positions in it and in <see cref="StatChangesIn"/> agree.</summary>
    public static string PlainText(string? text) => SharedHead.Replace(StatText.BrokenApostrophe.Replace(text ?? "", "'"), "$1 $3 and $2 $3");

    /// <summary>Every stat change with a number in <paramref name="text"/> (one sentence of <see cref="PlainText"/>), in its order.</summary>
    public static List<StatedChange> StatChangesIn(string text)
    {
        var result = new List<StatedChange>();
        foreach (Match verb in StatText.AnyStatVerb.Matches(text))
        {
            var word = verb.Groups["verb"].Value.ToLowerInvariant();
            var sign = word.StartsWith("reduc", StringComparison.Ordinal) || word.StartsWith("decreas", StringComparison.Ordinal) || word.StartsWith("lower", StringComparison.Ordinal) ? -1 : 1;
            var who = WhoToken(verb.Groups["who"].Value);
            for (var m = verb; m.Success; m = StatText.CarriedOn.Match(text, m.Index + m.Length))
            {
                if (m != verb && WhoToken(m.Groups["who"].Value) is { } other)
                    who = other;
                foreach (var (stat, value) in Stats(m.Groups["stats"].Value, sign * ParseNum(m.Groups["n"].Value)))
                    result.Add(new(verb.Index, who, stat, value, m.Groups["per"].Success, m.Groups["more"].Success));
            }
        }
        return result;
    }
}
