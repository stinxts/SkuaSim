using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using SkuaSim.Collector.Models;

namespace SkuaSim.Core.Data;

/// <summary>One aura a consumable puts on the player or on the target.</summary>
/// <param name="NameKnown">False when neither a packet nor another item of the kind shows how the aura is called.</param>
/// <param name="DurationMs">Null = no source tells it; the aura is then not applied.</param>
public sealed record UsableItemAura(string Name, bool NameKnown, bool OnTarget, long? DurationMs, IReadOnlyList<StatMod> StatMods);

/// <summary>
/// An item used from action slot 5 (potion, elixir, tonic, scroll): what the server's action for it looks like and what it does. Everything
/// a source does not tell is null or listed in <see cref="Unknown"/>.
/// </summary>
public sealed record UsableItem
{
    public required int ItemId { get; init; }
    public required string Name { get; init; }
    /// <summary>potion, elixir, tonic or scroll.</summary>
    public required string Kind { get; init; }
    /// <summary>The action ID (the item's <c>sMeta</c>, the <c>id</c> of its captured <c>seia</c> action); 0 when not known.</summary>
    public int ActionId { get; init; }
    public int? CooldownMs { get; init; }
    public int ManaCost { get; init; }
    /// <summary>Where <see cref="CooldownMs"/> and <see cref="NeedsTarget"/> come from; null when captured for this item.</summary>
    public string? CooldownNote { get; init; }
    /// <summary>The action's <c>tgt</c> is "h": it needs a hostile target.</summary>
    public bool NeedsTarget { get; init; }
    public IReadOnlyList<UsableItemAura> Auras { get; init; } = [];
    public bool RestoresAllMana { get; init; }
    public bool RestoresAllHealth { get; init; }
    /// <summary>What it does according to its text, but no source tells enough of it to simulate it.</summary>
    public IReadOnlyList<string> Unknown { get; init; } = [];
    public string Text { get; init; } = "";
    /// <summary>What was taken from the AQW Wiki (the last source), with the page; null when nothing was.</summary>
    public string? WikiNote { get; init; }

    /// <summary>
    /// Tonics and elixirs carry <c>persist</c> in every captured aura snapshot (900 s ones), and the client's <c>clearAuras</c> keeps those;
    /// potions do not.
    /// </summary>
    public bool Persists => Kind is "tonic" or "elixir";

    public bool HasKnownEffect => RestoresAllMana || RestoresAllHealth || Auras.Any(a => a.DurationMs != null && a.StatMods.Count > 0);
}

/// <summary>
/// The usable items of the collected data. An item is usable when its category is "Item", its <c>sMeta</c> is a number and its file
/// fields name a kind (that is how the client picks the action: <c>geia [sLink, sMeta, ItemID]</c>, World.as <c>equipUseableItem</c>).
/// <para>Auras come from packets first: the uses of an action and the auras applied from slot 5 (<c>i1</c>) are counted per class, so an
/// aura with exactly the same counts in the same classes belongs to it. Then the item's text gives sizes and durations; items with the same
/// action ID share it. What neither tells comes from the AQW Wiki file (<see cref="UsableItemWiki"/>). No list of item names: only these rules.</para>
/// </summary>
public sealed partial class UsableItemCatalog
{
    private static readonly string[] Kinds = ["potion", "elixir", "tonic", "scroll"];

    /// <summary>Fewest uses before equal counts alone link an aura to an action; below it the item's name has to agree.</summary>
    private const long MinLinkedUses = 20;

    private readonly GameDatabase _data;
    private readonly UsableItemWiki? _wiki;
    private readonly ConcurrentDictionary<int, UsableItem?> _known = new(); // shared by every run on the same data
    private readonly Dictionary<int, List<CapturedItem>> _byAction = new();
    private readonly Dictionary<int, List<(string Name, bool OnTarget, long? DurationMs)>> _links = new();
    private readonly Dictionary<string, bool> _auraDropsKindWord = new(StringComparer.Ordinal);

    public UsableItemCatalog(GameDatabase data, UsableItemWiki? wiki = null)
    {
        _data = data;
        _wiki = wiki;
        foreach (var item in data.Items.Values.OrderBy(i => i.ID))
            if (KindOf(item) != null)
                (_byAction.TryGetValue(ActionOf(item), out var list) ? list : _byAction[ActionOf(item)] = []).Add(item);
        LinkAuras();
        foreach (var kind in Kinds)
        {
            // "Might Tonic" gives "Might", "Potent Battle Elixir" gives "Potent Battle Elixir": one habit per kind, when all captured ones agree.
            var habits = new HashSet<bool>();
            foreach (var (action, links) in _links)
                foreach (var item in _byAction.GetValueOrDefault(action) ?? [])
                    if (KindOf(item) == kind)
                        foreach (var link in links)
                            if (Same(link.Name, item.Name))
                                habits.Add(false);
                            else if (Same(link.Name, WithoutKind(item.Name)))
                                habits.Add(true);
            if (habits.Count == 1)
                _auraDropsKindWord[kind] = habits.First();
        }
    }

    /// <summary>All usable items of the data, by ID.</summary>
    public IEnumerable<UsableItem> All => _byAction.Values.SelectMany(v => v).OrderBy(i => i.ID).Select(i => Find(i.ID, i.Name, i.Category)!);

    /// <summary>
    /// The usable item with this ID; null when it is not one. An item the data does not know at all (a scenario item) is usable when its name
    /// holds a kind: what it does is then unknown.
    /// </summary>
    public UsableItem? Find(int id, string? name, string? category)
    {
        if (!string.Equals(category, "Item", StringComparison.OrdinalIgnoreCase))
            return null;
        if (_known.TryGetValue(id, out var known))
            return known;
        UsableItem? found = null;
        if (_data.Items.TryGetValue(id, out var item))
            found = KindOf(item) is { } kind ? Build(item, kind) : null;
        else if (Kinds.FirstOrDefault(k => Regex.IsMatch(name ?? "", $@"\b{k}s?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) is { } byName)
        {
            var (cooldown, note) = CooldownFor(byName, 0, "");
            found = new UsableItem
            {
                ItemId = id, Name = name!, Kind = byName, CooldownMs = cooldown, CooldownNote = note, NeedsTarget = TargetOf(byName, 0),
                Unknown = ["the item is not in the collected data"]
            };
        }
        return _known[id] = found;
    }

    private static string? KindOf(CapturedItem item) =>
        !string.Equals(item.Category, "Item", StringComparison.OrdinalIgnoreCase) || ActionOf(item) <= 0 ? null
        : Kinds.FirstOrDefault(k => string.Equals(item.FileLink, k, StringComparison.OrdinalIgnoreCase) || string.Equals(item.FileName, k, StringComparison.OrdinalIgnoreCase));

    private static int ActionOf(CapturedItem item) => int.TryParse(item.Meta, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string WithoutKind(string name) => KindWords().Replace(name, "").Trim();

    [GeneratedRegex(@"^(?:scroll|potion) of (?:the )?|\s+(?:tonic|elixir|potion)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex KindWords();

    // ---------------------------------------------------------------- packets

    private void LinkAuras()
    {
        var uses = new SortedDictionary<int, SortedDictionary<string, long>>();
        var applied = new SortedDictionary<string, SortedDictionary<string, long>>(StringComparer.Ordinal);
        foreach (var (name, profile) in _data.Classes)
        {
            if (profile.Pairing is not { } pairing)
                continue;
            foreach (var (id, count) in pairing.ConsumableUses)
                if (count > 0 && int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var action))
                    (uses.TryGetValue(action, out var row) ? row : uses[action] = new(StringComparer.OrdinalIgnoreCase))[name] = count;
            foreach (var (key, aura) in pairing.SkillAuras)
                if (key.StartsWith("i1>", StringComparison.Ordinal) && aura.Applied > 0)
                    (applied.TryGetValue(key, out var row) ? row : applied[key] = new(StringComparer.OrdinalIgnoreCase))[name] = aura.Applied;
        }
        foreach (var (key, counts) in applied)
        {
            var actions = uses.Where(u => u.Value.SequenceEqual(counts)).Select(u => u.Key).ToList();
            var at = key.LastIndexOf('@');
            if (actions.Count != 1 || at <= 3)
                continue;
            var (aura, action) = (key[3..at], actions[0]);
            if (counts.Values.Sum() < MinLinkedUses &&
                !(_byAction.GetValueOrDefault(action)?.Any(i => Same(i.Name, aura) || Same(WithoutKind(i.Name), aura)) ?? false))
                continue;
            // The seconds seen in the classes that used the item: other skills may use the same aura name with another duration.
            var seconds = counts.Keys.Select(c => _data.Classes[c].Auras.GetValueOrDefault(aura)?.DurationSeconds ?? 0).Where(s => s > 0)
                .GroupBy(s => s).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault()?.Key;
            (_links.TryGetValue(action, out var list) ? list : _links[action] = []).Add((aura, key[(at + 1)..] == "monster", seconds * 1000L));
        }
    }

    /// <summary>The seconds an own aura of this name was sent with, most seen first; empty when it was never seen on that target.</summary>
    private List<long> SecondsSeen(string aura, bool onTarget)
    {
        var seen = _data.CombatWorld.Auras.Where(a => string.Equals(a.Key, aura.Trim() + "@self", StringComparison.OrdinalIgnoreCase) &&
                a.Value.Applied.Counts.Keys.Any(k => k.EndsWith(onTarget ? "|monster" : "|self", StringComparison.Ordinal)))
            .SelectMany(a => a.Value.Seconds.Counts).OrderByDescending(s => s.Value).ThenBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => long.TryParse(s.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0).Where(v => v > 0).ToList();
        if (seen.Count == 0) // older data holds it only in the class profiles
            seen = _data.Classes.Values.Select(c => c.Auras.GetValueOrDefault(aura.Trim())).OfType<CapturedClassAuraStat>()
                .Where(a => a.DurationSeconds > 0 && (a.TargetScope == "monster") == onTarget).GroupBy(a => (long)a.DurationSeconds)
                .OrderByDescending(g => g.Sum(a => a.TimesSeen)).ThenBy(g => g.Key).Select(g => g.Key).ToList();
        return seen;
    }

    private int? Field(int action, string key) =>
        _data.CombatWorld.Consumables.GetValueOrDefault(action.ToString(CultureInfo.InvariantCulture))?.Fields.GetValueOrDefault(key) is { } token &&
        double.TryParse(token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? (int)Math.Round(value) : null;

    private string? TargetField(int action) =>
        _data.CombatWorld.Consumables.GetValueOrDefault(action.ToString(CultureInfo.InvariantCulture))?.Fields.GetValueOrDefault("tgt")?.ToString();

    /// <summary>The captured actions of one kind.</summary>
    private IEnumerable<int> CapturedOf(string kind) => _byAction.Where(a => a.Value.Any(i => KindOf(i) == kind)).Select(a => a.Key).Order();

    private bool TargetOf(string kind, int action)
    {
        if (TargetField(action) is { } own)
            return own == "h";
        var kinds = CapturedOf(kind).Select(TargetField).OfType<string>().ToList();
        return kinds.Count > 0 && kinds.All(t => t == "h");
    }

    private (int? Ms, string? Note) CooldownFor(string kind, int action, string text, int? wikiMs = null)
    {
        if (Field(action, "cd") is { } own)
            return (own, null);
        if (CooldownText().Match(text) is { Success: true } stated)
            return (int.Parse(stated.Groups[1].Value, CultureInfo.InvariantCulture) * 1000, "from the item's text");
        if (wikiMs != null)
            return (wikiMs, "from the AQW Wiki");
        var others = CapturedOf(kind).Select(a => Field(a, "cd")).OfType<int>().ToList();
        return others.Count >= 2 && others.Distinct().Count() == 1
            ? (others[0], $"that of all {others.Count} captured {kind}s")
            : (null, "not known: that of the empty slot is used");
    }

    [GeneratedRegex(@"\((\d{1,4})[ -]seconds? cooldown\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CooldownText();

    // ---------------------------------------------------------------- one item

    private UsableItem Build(CapturedItem item, string kind)
    {
        var action = ActionOf(item);
        var parsed = ConsumableText.Read(item.Description);
        // Copies of an item (same action) often have no text, or miss a part of it.
        foreach (var other in _byAction[action].Where(i => i.ID != item.ID).Select(i => ConsumableText.Read(i.Description)))
        {
            if (!parsed.HasEffect && other.HasEffect)
                parsed = other with { DurationMs = parsed.DurationMs ?? other.DurationMs };
            else if (parsed.Text.Length == 0 && other.Text.Length > 0)
                parsed = other;
            else
                parsed = parsed with { DurationMs = parsed.DurationMs ?? other.DurationMs };
        }

        var needsTarget = TargetOf(kind, action);
        // The wiki page of this item, else of another item of the same action.
        var page = _wiki?.Find(item.Name) ?? _byAction[action].Select(i => _wiki?.Find(i.Name)).FirstOrDefault(e => e != null);
        var fromWiki = new List<string>();
        int? wikiCooldown = null;
        if (page != null)
        {
            var wiki = ConsumableText.ReadWiki(parsed.Text.Length == 0 ? page.Description : "", page.Notes, needsTarget);
            wikiCooldown = wiki.CooldownMs;
            var added = wiki.StatMods.Where(m => parsed.StatMods.All(own => own.Stat != m.Stat)).ToList();
            var addedTarget = wiki.TargetMods.Where(m => parsed.TargetMods.All(own => own.Stat != m.Stat)).ToList();
            if (added.Count + addedTarget.Count > 0 || wiki.RestoresAllMana && !parsed.RestoresAllMana || wiki.RestoresAllHealth && !parsed.RestoresAllHealth)
                fromWiki.Add("sizes of the effect");
            if (parsed.DurationMs == null && wiki.DurationMs != null)
                fromWiki.Add("duration");
            if (parsed.AuraName == null && wiki.AuraName != null)
                fromWiki.Add("aura name");
            var mods = parsed.StatMods.Concat(added).ToList();
            parsed = parsed with
            {
                Text = parsed.Text.Length > 0 ? parsed.Text : page.Description,
                DurationMs = parsed.DurationMs ?? wiki.DurationMs,
                AuraName = parsed.AuraName ?? wiki.AuraName,
                StatMods = mods,
                TargetMods = parsed.TargetMods.Concat(addedTarget).ToList(),
                RestoresAllMana = parsed.RestoresAllMana || wiki.RestoresAllMana,
                RestoresAllHealth = parsed.RestoresAllHealth || wiki.RestoresAllHealth,
                // A word of the item's text is answered when the wiki gives a number for it; what the wiki leaves open stays open.
                Words = parsed.Words.Where(w => !ConsumableText.Covers(w, added.Concat(addedTarget))).Concat(wiki.Words).Distinct().ToList()
            };
        }
        var auras = new List<UsableItemAura>();
        var links = _links.GetValueOrDefault(action) ?? [];
        var unknown = new List<string>(parsed.Unknown);
        var stated = parsed.StatMods.Concat(parsed.TargetMods).ToList();
        for (var i = 0; i < links.Count; i++)
            auras.Add(new(links[i].Name, true, links[i].OnTarget, links[i].DurationMs ?? parsed.DurationMs, i > 0 ? [] : links[i].OnTarget ? parsed.TargetMods : parsed.StatMods));
        if (links.Count == 0 && (stated.Count > 0 || parsed.DurationMs != null || KnownName(item, kind, parsed, needsTarget) != null))
        {
            var onTarget = parsed.TargetMods.Count > 0 || parsed.StatMods.Count == 0 && needsTarget;
            var name = KnownName(item, kind, parsed, onTarget);
            var duration = parsed.DurationMs ?? (name is { } seen ? SecondsSeen(seen, onTarget) is [var s, ..] ? s * 1000 : null : null);
            if (name == null && _auraDropsKindWord.TryGetValue(kind, out var drops) && parsed.AuraName == null)
                name = drops ? WithoutKind(item.Name) : item.Name.Trim();
            auras.Add(new(name ?? parsed.AuraName ?? item.Name.Trim(), name != null || parsed.AuraName != null, onTarget, duration, onTarget ? parsed.TargetMods : parsed.StatMods));
        }
        foreach (var aura in auras.Where(a => a.DurationMs == null && a.StatMods.Count > 0))
            unknown.Add("how long it lasts");
        if (stated.Count == 0 && !parsed.RestoresAllMana && !parsed.RestoresAllHealth && unknown.Count == 0)
            unknown.Add(parsed.Text.Length == 0 ? "the item has no text" : "its text gives no size");

        var (cooldown, note) = CooldownFor(kind, action, parsed.Text, wikiCooldown);
        if (note == "from the AQW Wiki")
            fromWiki.Add("cooldown");
        return new UsableItem
        {
            ItemId = item.ID, Name = item.Name.Trim(), Kind = kind, ActionId = action, CooldownMs = cooldown, CooldownNote = note, ManaCost = Math.Max(0, Field(action, "mp") ?? 0),
            NeedsTarget = needsTarget, Auras = auras, RestoresAllMana = parsed.RestoresAllMana, RestoresAllHealth = parsed.RestoresAllHealth,
            Unknown = unknown.Distinct().ToList(), Text = parsed.Text,
            WikiNote = fromWiki.Count == 0 ? null : string.Create(CultureInfo.InvariantCulture,
                $"{string.Join(", ", fromWiki)} from the AQW Wiki page /{page!.Page} (fetched {page.FetchedUtc:yyyy-MM-dd})")
        };
    }

    /// <summary>An aura seen in packets with a name of this item (or the one its text gives), on the same target and for the stated time.</summary>
    private string? KnownName(CapturedItem item, string kind, ConsumableText parsed, bool onTarget)
    {
        foreach (var name in new[] { parsed.AuraName, item.Name.Trim(), WithoutKind(item.Name) })
            if (name is { Length: > 0 } && SecondsSeen(name, onTarget) is { Count: > 0 } seconds &&
                (parsed.DurationMs is { } stated ? seconds.Contains(stated / 1000) : Same(name, item.Name)))
                return name;
        return null;
    }
}

/// <summary>What an item's text says in numbers. A part without a number ("slightly", "a significant amount") lands in <see cref="Unknown"/>.</summary>
public sealed partial record ConsumableText
{
    public string Text { get; init; } = "";
    public long? DurationMs { get; init; }
    public IReadOnlyList<StatMod> StatMods { get; init; } = [];
    /// <summary>Changes on the hostile target.</summary>
    public IReadOnlyList<StatMod> TargetMods { get; init; } = [];
    public bool RestoresAllMana { get; init; }
    public bool RestoresAllHealth { get; init; }
    /// <summary>The aura the text names ("applies Righteous").</summary>
    public string? AuraName { get; init; }
    /// <summary>The effect words left without a number.</summary>
    public IReadOnlyList<string> Words { get; init; } = [];
    /// <summary>Only the wiki states it apart from the other words ("Cooldown lasts 60 seconds").</summary>
    public int? CooldownMs { get; init; }
    public IReadOnlyList<string> Unknown => Words.Count == 0 ? [] : [$"a part of its text without a size ({string.Join(", ", Words)})"];

    public bool HasEffect => StatMods.Count > 0 || TargetMods.Count > 0 || RestoresAllMana || RestoresAllHealth;

    private const string Up = "increase|increases|increasing|boost|boosts|boosting|raise|raises";
    private const string Down = "reduce|reduces|reducing|lower|lowers|lowering|decrease|decreases";

    [GeneratedRegex(@"\b(?<verb>" + Up + "|" + Down + @")\s+(?<what>[a-z ]+?)\s+by\s+(?<n>\d+(?:,\d{3})*)%(?:(?:\s*,(?:\s+and)?|\s+and)\s+(?<what2>(?!(?:and|but|" + Up + "|" + Down + @")\b)[a-z ]+?)\s+by\s+(?<n2>\d+)%)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ByPercent();

    [GeneratedRegex(@"\b(?<n>\d+)%\s+(?:additional\s+)?(?<what>haste|evasion|dodge|critical strike chance|critical strike damage|hit chance)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GrantsPercent();

    [GeneratedRegex(@"\btakes\s+(?<n>\d+)%\s+less\s+damage\b[^.]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TakesLess();

    [GeneratedRegex(@"\b(?:for\s+(?:the\s+next\s+)?|effect\s+lasts\s+)(?<n>\d+(?:\.\d+)?)\s+(?<unit>second|minute)s?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Duration();

    [GeneratedRegex(@"\brestores\s+all\s+mana\b|\bfull\s+mana\s+bar\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AllMana();

    [GeneratedRegex(@"\btotally\s+restores\s+your\s+health\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AllHealth();

    [GeneratedRegex(@"\b(?:applies|applying)\s+(?:the\s+)?(?<name>[A-Z][A-Za-z]+)")]
    private static partial Regex Applies();

    /// <summary>Words that name an effect; one of them left over after the numbers were read is an effect without a size.</summary>
    [GeneratedRegex(@"\b(?:regenerate|restores?|health|mana costs?|heal\w*|damage\w*|stun\w*|drains?|slightly|" + Up + "|" + Down + @"|haste|hit|crit|evasion|str|miss|prevents?|attack recklessly|focus|chaotic|protect|energized|(?-i:HoT)|damage over time boost)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EffectWords();

    [GeneratedRegex(@"\([^)]*\b(?:equipped|cooldown|limit)\b[^)]*\)|you must equip[^.]*\.?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Remarks();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static ConsumableText Read(string? description)
    {
        var text = Spaces().Replace(description ?? "", " ").Trim();
        if (text.Length == 0)
            return new();
        var rest = Remarks().Replace(text, " ");
        var self = new List<StatMod>();
        var target = new List<StatMod>();
        var notRead = new List<string>();

        void Add(List<StatMod> to, string what, string number, int sign, string quote)
        {
            foreach (var part in what.Split(" and ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                if (StatOf(part) is { } stat)
                    to.Add(new StatMod
                    {
                        Stat = stat,
                        Amount = new Magnitude { Value = sign * double.Parse(number, CultureInfo.InvariantCulture), Unit = "%", Source = SpecSource.Packet, Quote = quote }
                    });
                else
                    notRead.Add(part.ToLowerInvariant());
        }

        void Run(Regex regex, Action<Match> read) => rest = regex.Replace(rest, m =>
        {
            read(m);
            return " ";
        });

        long? duration = null;
        if (Duration().Match(rest) is { Success: true } lasts)
            duration = (long)Math.Round(double.Parse(lasts.Groups["n"].Value, CultureInfo.InvariantCulture) * (lasts.Groups["unit"].Value.StartsWith("m", StringComparison.OrdinalIgnoreCase) ? 60_000 : 1000));
        var aura = Applies().Match(rest) is { Success: true } applies ? applies.Groups["name"].Value : null;

        Run(ByPercent(), m =>
        {
            var sign = Down.Split('|').Contains(m.Groups["verb"].Value.ToLowerInvariant()) ? -1 : 1;
            Add(self, m.Groups["what"].Value, m.Groups["n"].Value, sign, m.Value);
            for (var i = 0; i < m.Groups["n2"].Captures.Count; i++)
                Add(self, m.Groups["what2"].Captures[i].Value, m.Groups["n2"].Captures[i].Value, sign, m.Value);
        });
        Run(GrantsPercent(), m => Add(self, m.Groups["what"].Value, m.Groups["n"].Value, 1, m.Value));
        Run(TakesLess(), m => Add(target, "incoming damage", m.Groups["n"].Value, -1, m.Value));
        var mana = AllMana().IsMatch(rest);
        var health = AllHealth().IsMatch(rest);
        rest = AllHealth().Replace(AllMana().Replace(rest, " "), " ");

        var words = EffectWords().Matches(rest).Select(m => m.Value.ToLowerInvariant()).Concat(notRead).Distinct().ToList();
        return new()
        {
            Text = text, DurationMs = duration, StatMods = self, TargetMods = target, RestoresAllMana = mana, RestoresAllHealth = health, AuraName = aura,
            Words = words
        };
    }

    [GeneratedRegex(@"^Cooldown\s+(?:lasts|is)\s+(?:for\s+)?(?<n>\d+)\s+seconds?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WikiCooldown();

    /// <summary>"Applies Sparrow's Flight for 15 seconds", "Applies Pangs to the target".</summary>
    [GeneratedRegex(@"^Applies\s+(?<name>[A-Z][^,.]*?)(?=,|\s+for\s+\d|\s+to\s+(?:the\s+)?(?:target|user|player)\b)")]
    private static partial Regex WikiApplies();

    [GeneratedRegex(@"\bchance\s+to\b|\bone\s+of\s+the\s+following\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ByChance();

    /// <summary>
    /// The effect lines of an item's AQW Wiki page, each through the same rules as an item text. A line about a chance or a random
    /// pick gives no number. An item that needs a hostile target changes its target; there SkuaSim only applies the damage taken,
    /// so any other change stays open.
    /// </summary>
    /// <param name="description">The page's description, for an item whose own text is not in the data; else empty.</param>
    public static ConsumableText ReadWiki(string description, IReadOnlyList<string> notes, bool needsTarget)
    {
        var self = new List<StatMod>();
        var target = new List<StatMod>();
        var words = new List<string>();
        var mana = false;
        var health = false;
        long? duration = null, durationOfMods = null;
        string? aura = null, auraOfMods = null;
        int? cooldown = null;
        foreach (var line in notes.Prepend(description).Where(l => l.Length > 0))
        {
            if (WikiCooldown().Match(line) is { Success: true } cd)
            {
                cooldown ??= int.Parse(cd.Groups["n"].Value, CultureInfo.InvariantCulture) * 1000;
                continue;
            }
            var read = Read(line);
            if (ByChance().IsMatch(line))
            {
                words.AddRange(read.Words.Append("an effect by chance"));
                continue;
            }
            var name = WikiApplies().Match(line) is { Success: true } applies ? applies.Groups["name"].Value : read.AuraName;
            var mods = read.StatMods.Concat(read.TargetMods).ToList();
            // "your" names the player even on a hostile item.
            if (needsTarget && !line.Contains(" your ", StringComparison.OrdinalIgnoreCase))
            {
                target.AddRange(mods.Where(m => m.Stat == SpecStat.DamageIn));
                words.AddRange(mods.Where(m => m.Stat != SpecStat.DamageIn).Select(m => string.Create(CultureInfo.InvariantCulture,
                    $"{m.Stat} {m.Amount.Value:+0.##;-0.##} % on the target, which SkuaSim does not apply")));
            }
            else
            {
                self.AddRange(read.StatMods);
                target.AddRange(read.TargetMods);
            }
            words.AddRange(read.Words);
            mana |= read.RestoresAllMana;
            health |= read.RestoresAllHealth;
            duration ??= read.DurationMs;
            aura ??= name;
            if (mods.Count > 0)
            {
                durationOfMods ??= read.DurationMs;
                auraOfMods ??= name;
            }
        }
        return new()
        {
            DurationMs = durationOfMods ?? duration, AuraName = auraOfMods ?? aura, CooldownMs = cooldown, StatMods = self, TargetMods = target,
            RestoresAllMana = mana, RestoresAllHealth = health, Words = words.Distinct().ToList()
        };
    }

    /// <summary>True when one of the numbers answers this word of an item's text.</summary>
    public static bool Covers(string word, IEnumerable<StatMod> mods)
    {
        var stats = mods.Select(m => m.Stat).ToHashSet(StringComparer.Ordinal);
        if (stats.Count == 0)
            return false;
        if (word.StartsWith("damage", StringComparison.Ordinal))
            return stats.Overlaps([SpecStat.DamageOut, SpecStat.DamageIn, SpecStat.PhysicalDamageOut, SpecStat.MagicalDamageOut]);
        return word switch
        {
            "haste" => stats.Contains(SpecStat.Haste),
            "hit" or "miss" => stats.Contains(SpecStat.Hit),
            "crit" => stats.Contains(SpecStat.Crit) || stats.Contains(SpecStat.CritDamage),
            "evasion" => stats.Contains(SpecStat.Dodge),
            "str" => stats.Contains(SpecStat.Strength),
            _ => Up.Split('|').Contains(word) || Down.Split('|').Contains(word)
        };
    }

    private static string? StatOf(string words)
    {
        var w = words.Trim().ToLowerInvariant();
        foreach (var lead in new[] { "all ", "your ", "their " })
            if (w.StartsWith(lead, StringComparison.Ordinal))
                w = w[lead.Length..];
        return w switch
        {
            "haste" => SpecStat.Haste,
            "hit" or "hit chance" => SpecStat.Hit,
            "critical strike chance" or "critical chance" or "crit chance" => SpecStat.Crit,
            "critical strike damage" => SpecStat.CritDamage,
            "evasion" or "evasion chance" or "dodge" => SpecStat.Dodge,
            "physical damage" => SpecStat.PhysicalDamageOut,
            "magic damage" or "magical damage" => SpecStat.MagicalDamageOut,
            "damage" => SpecStat.DamageOut,
            "incoming damage" => SpecStat.DamageIn,
            "mana costs" => SpecStat.ManaCost,
            "healing received" => SpecStat.HealIn,
            "healing potential" or "heal power" => SpecStat.HealOut,
            "strength" => SpecStat.Strength,
            "intelligence" or "intellect" => SpecStat.Intellect,
            "endurance" => SpecStat.Endurance,
            "dexterity" => SpecStat.Dexterity,
            "wisdom" => SpecStat.Wisdom,
            "luck" => SpecStat.Luck,
            _ => null
        };
    }
}
