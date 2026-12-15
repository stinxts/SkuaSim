using Newtonsoft.Json;

namespace SkuaSim.Collector.Models;

/// <summary>
/// Schema v10 (2026-12-14): pairings of fields the Collector already parses, per class aggregate (never per profile),
/// all bounded, all merged by addition. Sources are real <c>ct</c> samples of packet_schemas.json: the own
/// <c>sarsa</c> with <c>actRef</c> and the <c>a[]</c> aura commands of the same packet (<c>ct_aura_player</c>,
/// <c>ct_aura_monster</c>), the monster results on self in <c>sara</c> (<c>ct_monster_attack</c>), <c>sAct</c>
/// (<c>cd</c>) and the census of caster kinds. Names stored are game data only (aura and skill names); no player data.
/// </summary>
public sealed class CapturedPairing
{
    public const int MaxSkillAuraKeys = 96;
    public const int MaxTargetAuraKeys = 64;
    public const int MaxStunKeys = 24;
    public const int MaxTimelineSegments = 6;
    public const int MaxTimelineEvents = 60;
    public const int MaxWindowRefs = 6;
    public const int MaxWindowTuples = 24;
    public const int MaxCooldownKeys = 32;
    public const int MaxCasterKinds = 8;

    /// <summary>Gap bin width of <see cref="StunGaps"/> and its longest gap (ms).</summary>
    public const int GapBinMs = 250;
    public const long MaxGapMs = 30_000;

    /// <summary>Window of <see cref="WindowDamage"/> (ms).</summary>
    public const int WindowMs = 10_000;

    /// <summary>
    /// Requirement 1: own aura applications that arrive in the same <c>ct</c> as one own cast. Key
    /// "&lt;actRef&gt;&gt;&lt;aura&gt;@&lt;target&gt;" (target: self, monster, ally); "?" as actRef when the packet held more
    /// than one own actRef. Divide by the skill's <c>Uses</c> for how often the skill applies the aura.
    /// </summary>
    public SortedDictionary<string, CapturedSkillAura> SkillAuras { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Requirement 3: own results on monsters by the own auras active on the target. Key "&lt;actRef&gt;|&lt;aura names, ordinal
    /// order, joined by +&gt;" ("-" = none). Only auras the player applied are tracked on monsters.
    /// </summary>
    public SortedDictionary<string, CapturedAuraResultCell> ResultsByTargetAuras { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Requirement 4: monster attacks on self by the own aura signature (<see cref="OwnAuraSignatures"/>): reductions and shields
    /// show as lower damage or landed hits with no damage.
    /// </summary>
    public SortedDictionary<string, CapturedTakenCell> TakenByOwnAuras { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Requirement 5: time between two attack swings of the same monster, 250 ms bins up to 30 s, by the own auras on that
    /// monster ("-" none): a stun shows as a longer gap under its aura.
    /// </summary>
    public SortedDictionary<string, SortedDictionary<int, long>> StunGaps { get; set; } = new(StringComparer.Ordinal);

    public long StunGapOverflow { get; set; }

    /// <summary>
    /// Requirement 6: ordered own aura events of the newest fights, one string per fight segment, events joined by ";" as
    /// "&lt;ms since the segment began&gt;&lt;+ apply | = stacks | - remove&gt;&lt;name&gt;[*stacks]". A new segment starts after 20 s without an event.
    /// </summary>
    public List<string> AuraTimeline { get; set; } = new();

    /// <summary>Requirement 7: caster kinds seen in <c>cInf</c>/<c>tInf</c> besides "p" and "m" (a summon or pet would show here).</summary>
    public SortedDictionary<string, long> OtherCasterKinds { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Requirement 8: per own actRef (a1..a4 only), tuples <c>[own damage on monsters in the previous 10 s, hit damage, crit 0/1,
    /// most stacks of any own aura, own aura count]</c> of its landed hits; the first <see cref="MaxWindowTuples"/> per ref.
    /// </summary>
    [JsonConverter(typeof(CompactTupleMapConverter))]
    public SortedDictionary<string, List<int[]>> WindowDamage { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Requirement 9: changes of a skill's <c>cd</c> between two <c>sAct</c> packets of the same class, "ref|old&gt;new" (ms). The
    /// client receives a cooldown only through <c>sAct</c>; no other packet carries one.
    /// </summary>
    public SortedDictionary<string, long> CooldownChanges { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// G6: uses of the potion slot (<c>i1</c>) per consumable, key = the item action id named by the last <c>seia</c> ("?" when
    /// none was seen); at most <see cref="MaxConsumables"/> keys. The id is the one of <c>CombatWorld.Consumables</c>.
    /// </summary>
    public SortedDictionary<string, long> ConsumableUses { get; set; } = new(StringComparer.Ordinal);

    public const int MaxConsumables = 16;

    public void RecordConsumableUse(string id, long count = 1)
    {
        if (ConsumableUses.ContainsKey(id) || ConsumableUses.Count < MaxConsumables)
            ConsumableUses[id] = ConsumableUses.GetValueOrDefault(id) + count;
    }

    [JsonIgnore]
    public bool IsEmpty => ConsumableUses.Count == 0 && SkillAuras.Count == 0 && ResultsByTargetAuras.Count == 0 && TakenByOwnAuras.Count == 0 &&
                           StunGaps.Count == 0 && AuraTimeline.Count == 0 && OtherCasterKinds.Count == 0 &&
                           WindowDamage.Count == 0 && CooldownChanges.Count == 0;

    public CapturedSkillAura? SkillAura(string key)
    {
        if (SkillAuras.TryGetValue(key, out var v))
            return v;
        return SkillAuras.Count >= MaxSkillAuraKeys ? null : SkillAuras[key] = new CapturedSkillAura();
    }

    public CapturedAuraResultCell TargetAuraCell(string key)
    {
        if (!ResultsByTargetAuras.ContainsKey(key) && ResultsByTargetAuras.Count >= MaxTargetAuraKeys)
            key = OwnAuraSignatures.Other;
        if (!ResultsByTargetAuras.TryGetValue(key, out var v))
            ResultsByTargetAuras[key] = v = new CapturedAuraResultCell();
        return v;
    }

    public CapturedTakenCell TakenCell(string signature)
    {
        var key = OwnAuraSignatures.KeyFor(TakenByOwnAuras, signature);
        if (!TakenByOwnAuras.TryGetValue(key, out var v))
            TakenByOwnAuras[key] = v = new CapturedTakenCell();
        return v;
    }

    public void RecordStunGap(string auraKey, long ms, long count = 1)
    {
        if (ms < 0 || ms > MaxGapMs)
            return;
        if (!StunGaps.TryGetValue(auraKey, out var bins))
        {
            if (StunGaps.Count >= MaxStunKeys)
            {
                StunGapOverflow += count;
                return;
            }
            StunGaps[auraKey] = bins = new SortedDictionary<int, long>();
        }
        var bin = (int)(ms / GapBinMs * GapBinMs);
        bins[bin] = bins.GetValueOrDefault(bin) + count;
    }

    public void AddTimelineSegment(string segment)
    {
        if (string.IsNullOrEmpty(segment))
            return;
        AuraTimeline.Add(segment);
        if (AuraTimeline.Count > MaxTimelineSegments)
            AuraTimeline.RemoveRange(0, AuraTimeline.Count - MaxTimelineSegments);
    }

    public void RecordOtherKind(string kind, long count = 1)
    {
        if (OtherCasterKinds.ContainsKey(kind) || OtherCasterKinds.Count < MaxCasterKinds)
            OtherCasterKinds[kind] = OtherCasterKinds.GetValueOrDefault(kind) + count;
    }

    public void RecordWindow(string actRef, int[] tuple)
    {
        if (!WindowDamage.TryGetValue(actRef, out var list))
        {
            if (WindowDamage.Count >= MaxWindowRefs)
                return;
            WindowDamage[actRef] = list = new List<int[]>();
        }
        if (list.Count < MaxWindowTuples)
            list.Add(tuple);
    }

    public void RecordCooldownChange(string key, long count = 1)
    {
        if (CooldownChanges.ContainsKey(key) || CooldownChanges.Count < MaxCooldownKeys)
            CooldownChanges[key] = CooldownChanges.GetValueOrDefault(key) + count;
    }

    public void Add(CapturedPairing o)
    {
        foreach (var (k, v) in o.SkillAuras ?? new())
            if (v != null) SkillAura(k)?.Add(v);
        foreach (var (k, v) in o.ResultsByTargetAuras ?? new())
            if (v != null) TargetAuraCell(k).Add(v);
        foreach (var (k, v) in o.TakenByOwnAuras ?? new())
            if (v != null) TakenCell(k).Add(v);
        StunGapOverflow += o.StunGapOverflow;
        foreach (var (k, bins) in o.StunGaps ?? new())
            foreach (var (bin, n) in bins ?? new())
                RecordStunGap(k, bin, n);
        foreach (var seg in o.AuraTimeline ?? new())
            AddTimelineSegment(seg);
        foreach (var (k, n) in o.OtherCasterKinds ?? new())
            RecordOtherKind(k, n);
        foreach (var (k, list) in o.WindowDamage ?? new())
            foreach (var t in list ?? new())
                if (t != null) RecordWindow(k, t);
        foreach (var (k, n) in o.CooldownChanges ?? new())
            RecordCooldownChange(k, n);
        foreach (var (k, n) in o.ConsumableUses ?? new())
            RecordConsumableUse(k, n);
    }

    public CapturedPairing Normalized()
    {
        var copy = new CapturedPairing();
        copy.Add(this);
        return copy;
    }
}

/// <summary>One own aura applied together with one own cast.</summary>
public sealed class CapturedSkillAura
{
    public long Applied { get; set; }
    public long NewApplications { get; set; }
    public int MaxStacks { get; set; }

    public void Add(CapturedSkillAura o)
    {
        Applied += o.Applied;
        NewApplications += o.NewApplications;
        MaxStacks = Math.Max(MaxStacks, o.MaxStacks);
    }
}

/// <summary>Own results of one actRef while the target carried one set of own auras.</summary>
public sealed class CapturedAuraResultCell
{
    public long Hits { get; set; }
    public long HitDamageSum { get; set; }
    public long Crits { get; set; }
    public long CritDamageSum { get; set; }
    public long Avoided { get; set; }

    public void Add(CapturedAuraResultCell o)
    {
        Hits += o.Hits;
        HitDamageSum += o.HitDamageSum;
        Crits += o.Crits;
        CritDamageSum += o.CritDamageSum;
        Avoided += o.Avoided;
    }
}

/// <summary>Monster attacks on self under one own aura signature.</summary>
public sealed class CapturedTakenCell
{
    /// <summary>Landed hits with damage above 0.</summary>
    public long Hits { get; set; }

    public long DamageSum { get; set; }

    /// <summary>Landed attacks that did 0 damage (absorbed or fully reduced).</summary>
    public long ZeroDamage { get; set; }

    public long Avoided { get; set; }

    public void Add(CapturedTakenCell o)
    {
        Hits += o.Hits;
        DamageSum += o.DamageSum;
        ZeroDamage += o.ZeroDamage;
        Avoided += o.Avoided;
    }
}

/// <summary>A map of int tuple lists, one JSON line per list.</summary>
public sealed class CompactTupleMapConverter : JsonConverter<SortedDictionary<string, List<int[]>>>
{
    private static readonly CompactTupleListConverter Inner = new();

    public override void WriteJson(JsonWriter writer, SortedDictionary<string, List<int[]>>? value, JsonSerializer serializer)
    {
        writer.WriteStartObject();
        foreach (var (k, list) in value ?? new())
        {
            writer.WritePropertyName(k);
            Inner.WriteJson(writer, list, serializer);
        }
        writer.WriteEndObject();
    }

    public override SortedDictionary<string, List<int[]>> ReadJson(JsonReader reader, Type objectType, SortedDictionary<string, List<int[]>>? existingValue,
        bool hasExistingValue, JsonSerializer serializer)
    {
        var map = new SortedDictionary<string, List<int[]>>(StringComparer.Ordinal);
        if (reader.TokenType == JsonToken.Null)
            return map;
        var obj = Newtonsoft.Json.Linq.JObject.Load(reader);
        foreach (var p in obj.Properties())
            map[p.Name] = p.Value.ToObject<List<int[]>>() ?? new List<int[]>();
        return map;
    }
}
