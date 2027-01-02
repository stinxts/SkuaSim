using Newtonsoft.Json.Linq;

namespace SkuaSim.Core.World;

public enum SkillRuleKind { None, Health, Mana, Aura, MultiAura, PartyHealth, Wait }

/// <summary>One aura check of an Aura / MultiAura rule (Skua's <c>AuraCheck</c>).</summary>
public sealed record SkillAuraCheck(string AuraName, string AuraTarget, bool Greater, float StackCount);

/// <summary>
/// One use rule of a rotation entry, as Skua.Core 2.1.6 parses it (<c>AdvancedSkillProvider.ParseUseRule</c>, decompiled
/// from the installed VibeSkua Skua.Core.dll on 2026-12-10). Comparisons are inclusive (<c>&lt;=</c> / <c>&gt;=</c>).
/// </summary>
public sealed record SkillUseRule
{
    public SkillRuleKind Kind { get; init; }
    public bool Greater { get; init; }
    public float Value { get; init; }
    public bool IsPercentage { get; init; } = true;
    public bool ShouldSkip { get; init; }
    public IReadOnlyList<SkillAuraCheck> AuraChecks { get; init; } = [];
    /// <summary>MultiAura: true = OR (':' in the text), false = AND ('&amp;').</summary>
    public bool AnyOf { get; init; }

    public static readonly SkillUseRule None = new() { Kind = SkillRuleKind.None };
}

/// <summary>
/// Skua's rotation text and rules, ported line by line from Skua.Core 2.1.6 so the simulator reads a rotation exactly as
/// Skua does: <c>AdvancedSkillContainer.ConvertSkillsToString</c> turns a UserAdvancedSkills.json set into the text form
/// (<c>"1 A&lt;\"incinerate\" 0 TARGET | 4 H&gt;70% M&lt;70% | 2 M&lt;30%"</c>), and <c>AdvancedSkillProvider.Load</c> /
/// <c>ParseUseRule</c> parse that text (lower-cased first). The quirks are kept on purpose: an "Aura" rule in a set
/// marked <c>isMultiAura</c> is dropped, "MultiAura" rules in a set not so marked are dropped, a part ending in 's' is a
/// skip rule, and only the first character is the skill id.
/// </summary>
public static class SkuaRuleText
{
    /// <summary><c>AdvancedSkillProvider.Load</c>: each '|' part → (skill id, rules). Parts whose first character is not a digit are skipped.</summary>
    public static List<(int SkillId, SkillUseRule[] Rules)> ParseSkills(string skills)
    {
        var result = new List<(int, SkillUseRule[])>();
        foreach (var raw in skills.ToLowerInvariant().Split('|'))
        {
            var text = raw.Trim();
            if (text.Length > 0 && char.IsAsciiDigit(text[0]))
                result.Add((text[0] - '0', text.Length <= 1 ? [SkillUseRule.None] : ParseUseRule(text[1..])));
        }
        return result;
    }

    /// <summary>An aura check as a person writes it: A or MA, a comparison, the name in quotes, the stacks; then the word right after it, with what belongs to it.</summary>
    private static readonly System.Text.RegularExpressions.Regex WrittenCheck = new(
        "m?a\\s*[<>]?\\s*\"(?<name>(?:\\\\\"|[^\"])*)\" *[\\d.]* *(?<next>(?<word>[a-z]+)(?:[<>]?\"[^\"]*\"|\\S*))?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Rules that read differently than they look. Skua's comparisons include the value, so "more than 0 stacks" is always true; and the word right
    /// after an aura check is taken for TARGET/SELF, which swallows the start of another rule (<c>A&gt;"x" 1 A&lt;"y" 0</c>, <c>A&gt;"x" 1 H&lt;60%</c>).
    /// </summary>
    public static List<string> Doubts(string skills)
    {
        var doubts = new List<string>();
        var number = 0;
        foreach (var raw in skills.Split('|'))
        {
            var text = raw.Trim();
            if (text.Length == 0 || !char.IsAsciiDigit(text[0]))
                continue;
            number++;
            var read = text.Length <= 1 ? [] : ParseUseRule(text[1..].ToLowerInvariant()).SelectMany(r => r.AuraChecks).ToList();
            foreach (System.Text.RegularExpressions.Match written in WrittenCheck.Matches(text))
            {
                var name = written.Groups["name"].Value.Replace("\\\"", "\"").Trim();
                if (name.Length > 0 && !read.Any(c => c.AuraName.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    doubts.Add($"entry {number} ({text}): Skua does not read the check of '{name}'. The name in quotes follows right after < or >, without a space.");
                var word = written.Groups["word"].Value.ToLowerInvariant();
                if (word is not ("" or "s" or "self" or "selfs") && !word.Contains("target")) // a last S marks a skip rule
                    doubts.Add($"entry {number} ({text}): Skua does not read '{written.Groups["next"].Value}', because it takes the word right after an aura check for TARGET or SELF. " +
                        "Two aura checks are written as a list, e.g. MA>\"X\" 1& MA<\"Y\" 0; other rules go before the aura check.");
            }
            foreach (var check in read.Where(c => c is { Greater: true, StackCount: <= 0 }))
                doubts.Add($"entry {number} ({text}): 'more than 0 stacks' of '{check.AuraName}' is always true, because Skua's comparisons include the number. Write 1 for \"the aura is up\".");
        }
        return doubts;
    }

    /// <summary><see cref="FromJson(JArray)"/> for the JSON text of a <c>skills</c> array.</summary>
    public static string FromJsonText(string skillsJson) => FromJson(JArray.Parse(skillsJson));

    /// <summary><c>AdvancedSkillContainer.ConvertSkillsToString</c> for one JSON skill set's <c>skills</c> array.</summary>
    public static string FromJson(JArray skills)
    {
        var parts = new List<string>();
        foreach (var skill in skills.OfType<JObject>())
        {
            var text = (skill["skillId"]?.Type == JTokenType.Integer ? skill["skillId"]!.Value<int>() : 0).ToString();
            if (skill["rules"] is JArray { Count: > 0 } rules)
                text += " " + RulesToString(rules.OfType<JObject>().ToList(), skill["isMultiAura"]?.Value<bool?>() == true,
                    (string?)skill["multiAuraOperator"]);
            if (skill["skipOnMatch"]?.Value<bool?>() == true)
                text += "S";
            parts.Add(text);
        }
        return string.Join(" | ", parts);
    }

    private static bool Is(JObject rule, string type) => string.Equals((string?)rule["type"], type, StringComparison.OrdinalIgnoreCase);

    private static string Cmp(JObject rule) => string.Equals((string?)rule["comparison"], "greater", StringComparison.OrdinalIgnoreCase) ? ">" : "<";

    private static string Num(JToken? token) => token == null || token.Type == JTokenType.Null ? "" :
        token.Type == JTokenType.Float ? token.Value<double>().ToString(System.Globalization.CultureInfo.InvariantCulture) : token.ToString();

    private static string RulesToString(List<JObject> rules, bool isMultiAura, string? op)
    {
        var list = new List<string>();
        var multi = new List<JObject>();
        var auras = new List<JObject>();
        var others = new List<JObject>();
        foreach (var rule in rules)
        {
            if (isMultiAura && Is(rule, "MultiAura")) { multi.Add(rule); continue; }
            if (!isMultiAura && Is(rule, "Aura")) { auras.Add(rule); continue; }
            if (!Is(rule, "MultiAura") && !Is(rule, "Aura") && !Is(rule, "Skip"))
                others.Add(rule);
        }
        foreach (var rule in others)
        {
            var unit = rule["isPercentage"]?.Value<bool?>() ?? true ? "%" : "#";
            if (Is(rule, "Health")) list.Add($"H{Cmp(rule)}{Num(rule["value"])}{unit}");
            else if (Is(rule, "Mana")) list.Add($"M{Cmp(rule)}{Num(rule["value"])}{unit}");
            else if (Is(rule, "PartyHealth")) list.Add($"PH{Cmp(rule)}{Num(rule["value"])}{unit}");
            else if (Is(rule, "Wait")) list.Add($"WW{Num(rule["timeout"])}");
        }
        string AuraText(string prefix, JObject r, string sep) =>
            $"{prefix}{Cmp(r)}\"{(string?)r["auraName"]}\" {Num(r["value"])}" +
            (string.Equals((string?)r["auraTarget"], "target", StringComparison.OrdinalIgnoreCase) ? " TARGET" : "") + sep;
        if (isMultiAura && multi.Count > 0)
        {
            var sep = string.IsNullOrEmpty(op) || !string.Equals(op, "OR", StringComparison.OrdinalIgnoreCase) ? "&" : ":";
            for (var i = 0; i < multi.Count; i++)
                list.Add(AuraText("MA", multi[i], i < multi.Count - 1 ? sep : ""));
        }
        else if (auras.Count > 1)
        {
            for (var i = 0; i < auras.Count; i++)
                list.Add(AuraText("MA", auras[i], i < auras.Count - 1 ? "&" : ""));
        }
        else if (auras.Count == 1)
            list.Add(AuraText("A", auras[0], ""));
        return string.Join(" ", list);
    }

    /// <summary><c>AdvancedSkillProvider.ParseUseRule</c> on the lower-cased rule text after the skill id.</summary>
    public static SkillUseRule[] ParseUseRule(string useRule)
    {
        if (string.IsNullOrWhiteSpace(useRule))
            return [SkillUseRule.None];
        var list = new List<SkillUseRule>();
        var checks = new List<SkillAuraCheck>();
        var orOp = false;
        var skip = useRule[^1] == 's';
        var i = 0;
        var n = useRule.Length;

        void SkipSpaces() { while (i < n && useRule[i] == ' ') i++; }
        string Quoted()
        {
            i++;
            var start = i;
            while (i < n && useRule[i] != '"')
                i = useRule[i] == '\\' && i + 1 < n && useRule[i + 1] == '"' ? i + 2 : i + 1;
            var text = useRule[start..i].Replace("\\\"", "\"").Trim();
            if (i < n && useRule[i] == '"') i++;
            return text;
        }
        float Stacks()
        {
            var start = i;
            while (i < n && (char.IsDigit(useRule[i]) || useRule[i] == '.')) i++;
            return i > start && float.TryParse(useRule[start..i], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0f;
        }
        string AuraTarget()
        {
            var target = "self";
            if (i < n && char.IsLetter(useRule[i]))
            {
                var start = i;
                while (i < n && char.IsLetter(useRule[i])) i++;
                if (useRule[start..i].Contains("TARGET", StringComparison.OrdinalIgnoreCase))
                    target = "target";
            }
            return target;
        }
        // H / M / PH: comparison, digits, then '#' (absolute) or '%'.
        SkillUseRule? Threshold(SkillRuleKind kind)
        {
            var greater = i < n && useRule[i] == '>';
            if (greater || (i < n && useRule[i] == '<')) i++;
            var start = i;
            while (i < n && char.IsDigit(useRule[i])) i++;
            if (i <= start)
                return null;
            var value = int.Parse(useRule[start..i], System.Globalization.CultureInfo.InvariantCulture);
            var pct = true;
            if (i < n && useRule[i] == '#') { pct = false; i++; }
            else if (i < n && useRule[i] == '%') i++;
            return new SkillUseRule { Kind = kind, Greater = greater, Value = value, ShouldSkip = skip, IsPercentage = pct };
        }

        while (i < n)
        {
            var c = useRule[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (i + 1 < n && c == 'm' && useRule[i + 1] == 'a')
            {
                i += 2;
                var greater = false;
                if (i < n && useRule[i] == '>') { greater = true; i++; }
                else if (i < n && useRule[i] == '<') i++;
                var name = i < n && useRule[i] == '"' ? Quoted() : "";
                SkipSpaces();
                var stacks = Stacks();
                SkipSpaces();
                var target = AuraTarget();
                SkipSpaces();
                if (i < n && (useRule[i] == '&' || useRule[i] == ':'))
                {
                    orOp = useRule[i] == ':';
                    i++;
                }
                if (name.Length > 0)
                    checks.Add(new SkillAuraCheck(name, target, greater, stacks));
                continue;
            }
            if (i + 1 < n && (c is 'p' or 'P') && (useRule[i + 1] is 'h' or 'H'))
            {
                i += 2;
                if (Threshold(SkillRuleKind.PartyHealth) is { } ph) list.Add(ph);
                continue;
            }
            if (c is 'h' or 'H')
            {
                i++;
                if (Threshold(SkillRuleKind.Health) is { } h) list.Add(h);
                continue;
            }
            if (c is 'm' or 'M')
            {
                i++;
                if (Threshold(SkillRuleKind.Mana) is { } m) list.Add(m);
                continue;
            }
            if (c is 'a' or 'A')
            {
                i++;
                var greater = false;
                if (i < n && useRule[i] == '>') { greater = true; i++; }
                else if (i < n && useRule[i] == '<') i++;
                string name;
                if (i < n && useRule[i] == '"')
                    name = Quoted();
                else
                {
                    var start = i;
                    while (i < n && useRule[i] != ' ' && !char.IsDigit(useRule[i]) && useRule[i] != '.') i++;
                    name = useRule[start..i];
                }
                SkipSpaces();
                var stacks = Stacks();
                SkipSpaces();
                var target = AuraTarget();
                if (name.Length > 0)
                    list.Add(new SkillUseRule
                    {
                        Kind = SkillRuleKind.Aura, ShouldSkip = skip, AuraChecks = [new SkillAuraCheck(name, target, greater, stacks)]
                    });
                continue;
            }
            if (c is 'w' or 'W')
            {
                i++;
                if (i < n && useRule[i] == 'w') i++;
                var start = i;
                while (i < n && char.IsDigit(useRule[i])) i++;
                if (i > start)
                    list.Add(new SkillUseRule
                    {
                        Kind = SkillRuleKind.Wait, Greater = true, ShouldSkip = skip,
                        Value = int.Parse(useRule[start..i], System.Globalization.CultureInfo.InvariantCulture)
                    });
                continue;
            }
            i++;
        }
        if (checks.Count > 0)
            list.Add(new SkillUseRule { Kind = SkillRuleKind.MultiAura, ShouldSkip = skip, AuraChecks = checks, AnyOf = orOp });
        return list.Count != 0 ? list.ToArray() : [SkillUseRule.None];
    }
}
