using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using SkuaSim.Collector.Models;
using SkuaSim.Core.World;

namespace SkuaSim.Core.Data;

/// <summary>
/// One aura that a skill of a captured class gives to somebody other players profit from: to its allies, or to the monster everybody fights.
/// Read by <see cref="GameDataCatalog.SharedAurasOf"/>.
/// </summary>
public sealed record SharedAura
{
    public required string Name { get; init; }
    public required int Slot { get; init; }

    /// <summary>On other players; else on the monsters the skill hits.</summary>
    public required bool OnAllies { get; init; }

    /// <summary>How many uses (on allies) or landed hits (on monsters) bring it.</summary>
    public double Chance { get; init; } = 1;
    public int DurationMs { get; init; }
    public int MaxStacks { get; init; } = 1;

    /// <summary>The most players one use reaches, the caster included; null = not known.</summary>
    public int? MaxPlayers { get; init; }

    /// <summary>The measured changes, whole, by the number of stacks; empty when <see cref="Stated"/> tells them.</summary>
    public IReadOnlyList<IReadOnlyList<StatMod>> Measured { get; init; } = [];

    /// <summary>The changes a text states, each for one stack (percentages of an aura that stacks count per stack: measured for Feeding and Looking Sharp), except one the text raises by a
    /// further amount per stack ("by 10% + 0.8% per stack"): only its first part is known.</summary>
    public IReadOnlyList<StatMod> Stated { get; init; } = [];

    /// <summary>"packets", "the skill's text" or "AQW Wiki"; "" without any change.</summary>
    public string Source { get; init; } = "";
    public IReadOnlyList<string> Unknown { get; init; } = [];

    public bool Given => DurationMs > 0 && Chance > 0 && MaxPlayers is not <= 1;

    public IReadOnlyList<StatMod> StatsAt(int stacks) => Measured.Count > 0 ? Measured[Math.Clamp(stacks - 1, 0, Measured.Count - 1)] : Stated;
}

/// <summary>
/// The auras the skills of a class give to allies and monsters, for every class by one rule and without a name in it:
/// <list type="bullet">
/// <item><b>Which:</b> the auras that came in the packets of the own casts (<see cref="CapturedPairing.SkillAuras"/>, "ref&gt;aura@ally" and "...@monster"). A class change leaves
/// a few of the class before in them, so an aura counts with a share of the skill's most frequent one, and one on allies also needs its name in the class's own texts.</item>
/// <item><b>How often:</b> on allies like on the caster, by the skill's uses; on a monster by its landed hits. Not every use shows its auras in the packets, so the best covered friendly
/// skill of the class tells how many do. An aura that comes more than once per use (Embraced) is always there.</item>
/// <item><b>What:</b> the stat changes in the packets that brought it to a player (the rule of the monsters' effects); without a measurement, and always on a monster, whose stats no
/// packet carries, the sentence that names it in the game's skill texts, else on the wiki. An aura measured often that changed nothing does nothing, whatever its text says.</item>
/// </list>
/// </summary>
public sealed partial class GameDataCatalog
{
    /// <summary>Share of the skill's most frequent aura (on the same kind of target) below which an aura is a leftover of another class.</summary>
    private const double LeastAuraShare = 0.02;

    /// <summary>Fewest measurements before "it changed nothing" counts.</summary>
    private const int EnoughMeasured = 30;

    private readonly ConcurrentDictionary<(CapturedClassProfile, ClassSpec?), IReadOnlyList<SharedAura>> _sharedAuras = new();

    /// <summary>The auras of the class's skills on allies and monsters, by slot and name; also those that are not given, with the reason.</summary>
    public IReadOnlyList<SharedAura> SharedAurasOf(CapturedClassProfile captured, ClassSpec? wiki) =>
        _sharedAuras.GetOrAdd((captured, wiki), key => ReadSharedAuras(key.Item1, key.Item2));

    /// <summary>The auras the class gives to itself (<paramref name="on"/> "self") or puts on monsters ("monster") with its own skills, so its captured averages hold them.</summary>
    public static IReadOnlySet<string> OwnAuras(CapturedClassProfile captured, string on) => Applications(captured)
        .Where(a => a.On == on && a.Share >= LeastAuraShare).Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<(string Ref, string Name, string On, long Count, int MaxStacks, double Share)> Applications(CapturedClassProfile captured)
    {
        var rows = new List<(string Ref, string Name, string On, long Count, int MaxStacks)>();
        foreach (var (key, aura) in captured.Pairing?.SkillAuras ?? [])
            if (key.IndexOf('>') is > 0 and var arrow && key.LastIndexOf('@') is var at && at > arrow + 1)
                rows.Add((key[..arrow], key[(arrow + 1)..at].Trim(), key[(at + 1)..], aura.Applied, aura.MaxStacks));
        return rows.Select(r => (r.Ref, r.Name, r.On, r.Count, r.MaxStacks, r.Count / (double)Math.Max(1, rows.Where(o => o.Ref == r.Ref && o.On == r.On).Max(o => o.Count))));
    }

    private IReadOnlyList<SharedAura> ReadSharedAuras(CapturedClassProfile captured, ClassSpec? wiki)
    {
        var rows = Applications(captured).Where(a => a.Share >= LeastAuraShare).ToList();
        var names = rows.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var texts = new AuraTexts(captured, wiki, names);
        var result = new List<SharedAura>();
        foreach (var skill in captured.Skills.Where(s => s.Slot is >= 0 and <= 4).OrderBy(s => s.Slot).DistinctBy(s => s.Slot))
        {
            var actRef = skill.Slot == 0 ? "aa" : "a" + skill.Slot;
            var mine = rows.Where(r => r.Ref == actRef).ToList();
            var onMonsters = mine.Where(r => r.On == "monster").Select(r => r.Name).ToList();
            foreach (var row in mine.Where(r => r.On is "ally" or "monster").OrderBy(r => r.On, StringComparer.Ordinal).ThenBy(r => r.Name, StringComparer.Ordinal))
            {
                if (row.On == "monster")
                    result.Add(OnMonster(captured, skill, row.Name, row.Count, row.MaxStacks, texts, onMonsters));
                else if (texts.Names(row.Name) && string.Equals(skill.TargetType, "f", StringComparison.OrdinalIgnoreCase))
                    result.Add(OnAlly(skill, row.Name, row.Count, row.MaxStacks, mine.Where(r => r.On == "self").Select(r => (r.Name, r.Count)).ToList(), UsesShown(captured, actRef), texts));
            }
        }
        return result;
    }

    /// <summary>Uses of a skill whose auras came in the packets: its uses, by the share of the class's friendly skill that shows the most (an attack's auras come once per target, so they tell nothing about uses).</summary>
    private static double UsesShown(CapturedClassProfile captured, string actRef)
    {
        long Uses(string r) => captured.SkillCombat?.ByActRef.GetValueOrDefault(r)?.Uses ?? 0;
        var friendly = captured.Skills.Where(s => string.Equals(s.TargetType, "f", StringComparison.OrdinalIgnoreCase)).Select(s => s.Slot == 0 ? "aa" : "a" + s.Slot).ToHashSet(StringComparer.Ordinal);
        var shown = Applications(captured).Where(a => a.On == "self" && friendly.Contains(a.Ref) && Uses(a.Ref) is var u && u >= EnoughMeasured && a.Count <= u).Select(a => a.Count / (double)Uses(a.Ref)).DefaultIfEmpty(1).Max();
        return Uses(actRef) * shown;
    }

    private SharedAura OnAlly(CapturedClassSkill skill, string name, long count, int stacks, List<(string Name, long Count)> self, double uses, AuraTexts texts)
    {
        var own = self.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).Sum(s => s.Count);
        // With a target count of 1 the skill still reached others when they got it more often than the caster.
        int? limit = skill.MaxTargets > 1 ? skill.MaxTargets : count > own && own > 0 ? null : 1;
        var unknown = new List<string>();
        if (own == 0)
            unknown.Add("how often it comes: it was never seen on the caster himself");
        if (limit == 1)
            unknown.Add("whom it reaches: the skill has one target, but allies were seen with it");
        var measured = StepsOf(name, "ally");
        if (measured.Observed < EnoughMeasured && measured.Changes.Count == 0)
            measured = StepsOf(name, "self"); // the same aura
        var (stated, source) = texts.ChangesOf(name, skill.Slot, onMonster: false, []);
        IReadOnlyList<IReadOnlyList<StatMod>> stats = [];
        if (measured.Changes.Count > 0)
        {
            (stats, source, stated) = (measured.ByStacks(1, Math.Max(1, stacks)), "packets", []);
            unknown.AddRange(measured.Unknown);
        }
        else if (measured.Observed >= EnoughMeasured && stated.Count > 0)
        {
            unknown.Add($"its text states {string.Join(", ", stated.Select(m => $"{m.Stat} {m.Amount.Value:+0.##;-0.##} %"))}, but no stat of the player changed in {measured.Observed:N0} measurements");
            (stated, source) = ([], "");
        }
        else if (measured.Observed == 0 && stated.Count == 0 && !texts.ToldWithAnother(name))
            unknown.Add("what it does was never measured, and no text tells");
        if (texts.HealsOverTime(name))
            unknown.Add("how much it heals over time");
        return new SharedAura
        {
            Name = name, Slot = skill.Slot, OnAllies = true, Chance = own == 0 ? 0 : Always(own / (uses > 0 ? uses : self.Max(s => s.Count))), DurationMs = SharedDurationMs(name + "@ally", name),
            MaxStacks = Math.Max(1, stacks), MaxPlayers = limit, Measured = stats, Stated = stated, Source = source, Unknown = unknown
        };
    }

    private SharedAura OnMonster(CapturedClassProfile captured, CapturedClassSkill skill, string name, long count, int stacks, AuraTexts texts, List<string> siblings)
    {
        var actRef = skill.Slot == 0 ? "aa" : "a" + skill.Slot;
        var landed = captured.Pairing!.ResultsByTargetAuras.Where(r => r.Key.StartsWith(actRef + "|", StringComparison.Ordinal)).Sum(r => r.Value.Hits + r.Value.Crits);
        var most = Applications(captured).Where(a => a.Ref == actRef && a.On == "monster").Max(a => a.Count);
        var (stated, source) = texts.ChangesOf(name, skill.Slot, onMonster: true, siblings);
        var unknown = new List<string>();
        if (!texts.Names(name))
            unknown.Add("what it is: no text of the class names it (a weapon's effect, or a leftover of another class)");
        else if (stated.Count == 0)
            unknown.Add("what it does to others who fight the monster: no text states a stat change");
        return new SharedAura
        {
            Name = name, Slot = skill.Slot, OnAllies = false, Chance = Always(count / (double)Math.Max(landed, most)), DurationMs = SharedDurationMs(name + "@self", name),
            MaxStacks = texts.MaxStacksOf(name, skill.Slot) ?? Math.Max(1, stacks), Stated = stated, Source = source, Unknown = unknown
        };
    }

    /// <summary>Close to every time is every time: the counts of uses and auras never agree to the last one.</summary>
    private static double Always(double share) => share >= 0.9 ? 1 : share;

    /// <summary>The most frequent captured duration.</summary>
    private int SharedDurationMs(string key, string name)
    {
        foreach (var k in new[] { key, name + "@self", name + "@ally" })
            if (Captured.CombatWorld?.Auras.GetValueOrDefault(k)?.Seconds.Counts is { Count: > 0 } seen)
                return (int)Math.Round(1000 * seen.Where(s => double.TryParse(s.Key, System.Globalization.CultureInfo.InvariantCulture, out _))
                    .OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal).Select(s => double.Parse(s.Key, System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault());
        return 0;
    }

    /// <summary>What the texts of a class say about its auras: first the game's own, then the wiki's.</summary>
    private sealed partial class AuraTexts
    {
        private sealed record Sentence(int? Slot, string Skill, string Text, bool Wiki, bool Passive);

        private readonly List<Sentence> _sentences = [];
        private readonly Dictionary<string, Regex> _names;
        private readonly string _all;

        [GeneratedRegex(@"(?<=[.!?])\s+|[\r\n]+")]
        private static partial Regex SentenceEnd();

        [GeneratedRegex(@"\bstack(?:s|ing)?\s+(?:up\s+)?to\s+(\d+)|\bup\s+to\s+(\d+)\s+(?:times|stacks)|\bstacks\s+(\d+)\s+times", RegexOptions.IgnoreCase)]
        private static partial Regex StacksText();

        [GeneratedRegex(@"\bHoT\b|\bheal(?:s|ing)?\b[^.]{0,30}\bover time\b", RegexOptions.IgnoreCase)]
        private static partial Regex HealText();

        [GeneratedRegex(@"^\s*(?:,|&|and|,\s*and)\s*(?:the\s+)?$", RegexOptions.IgnoreCase)]
        private static partial Regex Joined();

        public AuraTexts(CapturedClassProfile captured, ClassSpec? wiki, List<string> names)
        {
            void Add(int? slot, string? skill, string? text, bool fromWiki, bool passive)
            {
                foreach (var s in SentenceEnd().Split(text ?? ""))
                    if (s.Trim() is { Length: > 0 } sentence)
                        _sentences.Add(new(slot, (skill ?? "").Trim(), ClassMechanicsParser.PlainText(sentence), fromWiki, passive));
            }
            foreach (var skill in captured.Skills.OrderBy(s => s.Slot))
                Add(skill.Slot, skill.Name, skill.Description, false, false);
            foreach (var passive in captured.Passives.OrderBy(p => p.Name, StringComparer.Ordinal))
                Add(null, passive.Name, passive.Description, false, true);
            foreach (var skill in wiki?.Skills ?? [])
                foreach (var sentence in skill.Sentences)
                    Add(captured.Skills.Find(s => Letters(s.Name) == Letters(skill.Name))?.Slot ?? skill.Slot, skill.Name, sentence.Text, true, skill.Kind == "passive");
            // "After Shock" is "Aftershock" in its text.
            _names = names.ToDictionary(n => n, n => new Regex(@"\b" + string.Join(@"\W{0,3}", n.Split([' ', '\'', '-', '’'], StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape)) + @"\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), StringComparer.OrdinalIgnoreCase);
            _all = string.Join("\n", _sentences.Select(s => s.Skill + "\n" + s.Text));
        }

        private static string Letters(string? text) => new((text ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        public bool Names(string aura) => _names[aura].IsMatch(_all);

        public bool HealsOverTime(string aura) => _sentences.Any(s => _names[aura].IsMatch(s.Text) && HealText().IsMatch(s.Text));

        /// <summary>
        /// The stat changes of an aura: those that follow its name, up to the next aura named, in the first text that has any. An aura no sentence names, but that has a skill's or a passive's
        /// name, has the changes of that skill's sentences which name no aura either (a passive's: all of them), without those its named <paramref name="siblings"/> already explain.
        /// </summary>
        public (IReadOnlyList<StatMod> Mods, string Source) ChangesOf(string aura, int slot, bool onMonster, List<string> siblings)
        {
            var stacks = MaxStacksOf(aura, slot) != null;
            foreach (var sentence in Ordered(slot))
                if (After(aura, sentence, onMonster, stacks) is { Count: > 0 } mods)
                    return (mods, SourceOf(sentence));

            var known = siblings.Where(s => !string.Equals(s, aura, StringComparison.OrdinalIgnoreCase))
                .SelectMany(s => Ordered(slot).Select(x => After(s, x, onMonster)).FirstOrDefault(m => m.Count > 0) ?? []).Select(m => m.Stat).ToHashSet(StringComparer.Ordinal);
            foreach (var sentence in Ordered(slot).Where(s => string.Equals(Letters(s.Skill), Letters(aura), StringComparison.Ordinal) && (s.Passive || !_names.Values.Any(n => n.IsMatch(s.Text)))))
                if (Mods(ClassMechanicsParser.StatChangesIn(sentence.Text), onMonster, sentence, stacks).Where(m => !known.Contains(m.Stat)).ToList() is { Count: > 0 } mods)
                    return (mods, SourceOf(sentence));
            return ([], "");
        }

        /// <summary>The game's texts before the wiki's, the skill that brings the aura before the others.</summary>
        private IEnumerable<Sentence> Ordered(int slot) => _sentences.OrderBy(s => s.Wiki).ThenBy(s => s.Slot == slot ? 0 : 1);

        private static string SourceOf(Sentence sentence) => sentence.Wiki ? "AQW Wiki" : "the skill's text";

        private List<StatMod> After(string aura, Sentence sentence, bool onMonster, bool stacks = false)
        {
            if (_names[aura].Match(sentence.Text) is not { Success: true } name)
                return [];
            if (OfAnother(aura, sentence))
                return [];
            var changes = ClassMechanicsParser.StatChangesIn(sentence.Text);
            // "Resonance and Dissonance, increasing ...": both have the changes, so the first one has them. "If Magnitude is applied, ... a Sinkhole, reducing ...": only the second.
            var others = _names.Where(n => !string.Equals(n.Key, aura, StringComparison.OrdinalIgnoreCase)).Select(n => n.Value.Match(sentence.Text)).Where(m => m.Success && !Overlap(m, name)).ToList();
            bool Together(Match a, Match b) => Joined().IsMatch(sentence.Text[(a.Index + a.Length)..b.Index]);
            if (others.Any(o => o.Index < name.Index && Together(o, name)))
                return [];
            var end = others.Where(o => o.Index > name.Index && !Together(name, o)).Select(o => o.Index).DefaultIfEmpty(int.MaxValue).Min();
            return Mods(changes.Where(c => c.At > name.Index && c.At < end), onMonster, sentence, stacks);
        }

        /// <summary>"Resonance and Dissonance, increasing ...": the text gives the change to both, and the one named first has it.</summary>
        public bool ToldWithAnother(string aura) => _sentences.Any(s => _names[aura].Match(s.Text) is { Success: true } name && ClassMechanicsParser.StatChangesIn(s.Text).Any(c => c.At > name.Index) &&
            _names.Where(n => !string.Equals(n.Key, aura, StringComparison.OrdinalIgnoreCase)).Select(n => n.Value.Match(s.Text))
                .Any(o => o.Success && !Overlap(o, name) && o.Index < name.Index && Joined().IsMatch(s.Text[(o.Index + o.Length)..name.Index])));

        /// <summary>A passive that is an aura itself speaks of its own effect; the skills it names have the names of auras too ("Atramentous Shade ... have a 50% chance to").</summary>
        private bool OfAnother(string aura, Sentence sentence) =>
            sentence.Passive && _names.Keys.Any(n => Letters(n) == Letters(sentence.Skill) && !string.Equals(n, aura, StringComparison.OrdinalIgnoreCase));

        private static bool Overlap(Match a, Match b) => a.Index < b.Index + b.Length && b.Index < a.Index + a.Length;

        /// <summary>"your" in a sentence about an aura on a monster is the caster: not a change of the monster. The amounts count per stack when the text says that the aura stacks: packets also show stacks of
        /// auras whose text names one amount for the whole (Righteous Seal).</summary>
        private static List<StatMod> Mods(IEnumerable<ClassMechanicsParser.StatedChange> changes, bool onMonster, Sentence sentence, bool stacks) => changes
            .Where(c => !onMonster || c.Who != SpecTarget.Self).DistinctBy(c => c.Stat)
            .Select(c => new StatMod { Stat = c.Stat, PerStack = c.PerStack || stacks && !c.More, Amount = new() { Value = c.Percent, Unit = "%", Quote = sentence.Text, Source = sentence.Wiki ? SpecSource.Wiki : SpecSource.Packet } }).ToList();

        /// <summary>The stack limit in the sentences that name the aura, else in the skill that has its name or gives it.</summary>
        public int? MaxStacksOf(string aura, int slot)
        {
            foreach (var sentence in Ordered(slot).Where(s => _names[aura].IsMatch(s.Text) && !OfAnother(aura, s)).Concat(Ordered(slot).Where(s => string.Equals(Letters(s.Skill), Letters(aura), StringComparison.Ordinal))))
                if (StacksText().Match(sentence.Text) is { Success: true } m)
                    return int.Parse(m.Groups.Cast<Group>().Skip(1).First(g => g.Success).ValueSpan, System.Globalization.CultureInfo.InvariantCulture);
            return null;
        }
    }
}
