using System.Collections;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace SkuaSim.Collector.Models;

/// <summary>
/// A bounded counter per key, written as one small JSON object. Keys past <see cref="Cap"/> are only counted
/// (<see cref="Overflow"/>, JSON key "…"), so a tally never grows without limit and never hides that it was full.
/// </summary>
[JsonConverter(typeof(TallyConverter))]
public sealed class Tally
{
    public const string OverflowKey = "…";
    public const int MaxKeyLength = 160;

    public Tally() : this(64) { }
    public Tally(int cap) => Cap = cap;

    public int Cap { get; }
    public SortedDictionary<string, long> Counts { get; } = new(StringComparer.Ordinal);
    public long Overflow { get; private set; }
    public bool IsEmpty => Counts.Count == 0 && Overflow == 0;
    public long this[string key] => Counts.GetValueOrDefault(key);
    public long Total => Counts.Values.Sum() + Overflow;

    public void Add(string key, long count = 1)
    {
        if (count == 0)
            return;
        if (key.Length > MaxKeyLength)
            key = key[..MaxKeyLength];
        if (key == OverflowKey)
            Overflow += count;
        else if (Counts.TryGetValue(key, out var n))
            Counts[key] = n + count;
        else if (Counts.Count < Cap)
            Counts[key] = count;
        else
            Overflow += count;
    }

    public void Add(long key, long count = 1) => Add(key.ToString(CultureInfo.InvariantCulture), count);

    public void Merge(Tally? other)
    {
        if (other == null)
            return;
        foreach (var (key, count) in other.Counts)
            Add(key, count);
        Overflow += other.Overflow;
    }
}

public sealed class TallyConverter : JsonConverter<Tally>
{
    public override void WriteJson(JsonWriter writer, Tally? value, JsonSerializer serializer)
    {
        if (value == null)
        {
            writer.WriteNull();
            return;
        }
        var parts = value.Counts.Select(p => JsonConvert.ToString(p.Key) + ":" + p.Value.ToString(CultureInfo.InvariantCulture)).ToList();
        if (value.Overflow != 0)
            parts.Add(JsonConvert.ToString(Tally.OverflowKey) + ":" + value.Overflow.ToString(CultureInfo.InvariantCulture));
        writer.WriteRawValue("{" + string.Join(",", parts) + "}");
    }

    public override Tally? ReadJson(JsonReader reader, Type objectType, Tally? existing, bool hasExisting, JsonSerializer serializer)
    {
        if (reader.TokenType == JsonToken.Null)
            return existing;
        var tally = existing ?? new Tally();
        foreach (var p in JObject.Load(reader).Properties())
            if (p.Value.Type is JTokenType.Integer)
                tally.Add(p.Name, p.Value.Value<long>());
        return tally;
    }
}

/// <summary>Writes a row on one line and leaves out zeros, nulls and empty collections (gamedata.json is indented).</summary>
public sealed class CompactRowConverter : JsonConverter
{
    private sealed class RowResolver : DefaultContractResolver
    {
        protected override JsonObjectContract CreateObjectContract(Type objectType)
        {
            var contract = base.CreateObjectContract(objectType);
            if (contract.Converter is CompactRowConverter)
                contract.Converter = null; // this converter writes the whole row: nested rows are plain objects
            foreach (var p in contract.Properties)
            {
                if (p.ValueProvider is not { } values || p.PropertyType == null || p.PropertyType == typeof(string))
                    continue;
                if (p.PropertyType == typeof(Tally))
                    p.ShouldSerialize = row => values.GetValue(row) is Tally { IsEmpty: false };
                else if (typeof(ICollection).IsAssignableFrom(p.PropertyType))
                    p.ShouldSerialize = row => values.GetValue(row) is ICollection { Count: > 0 };
            }
            return contract;
        }
    }

    private static readonly JsonSerializerSettings RowSettings = new()
    {
        Formatting = Formatting.None,
        NullValueHandling = NullValueHandling.Ignore,
        DefaultValueHandling = DefaultValueHandling.Ignore,
        DateTimeZoneHandling = DateTimeZoneHandling.Utc,
        ContractResolver = new RowResolver()
    };

    public override bool CanConvert(Type objectType) => true;

    public override void WriteJson(JsonWriter writer, object? value, JsonSerializer serializer) =>
        writer.WriteRawValue(JsonConvert.SerializeObject(value, RowSettings));

    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer) =>
        JsonSerializer.Create(RowSettings).Deserialize(reader, objectType);
}

/// <summary>Histogram bins shared by the combat and world data.</summary>
public static class WorldBins
{
    /// <summary>Lower edge of a damage bin: exact under 16, then four bins per doubling (at most 19 % wide).</summary>
    public static long Damage(long value)
    {
        if (value < 16)
            return Math.Max(0, value);
        var octave = 16L;
        while (octave * 2 <= value && octave < 1L << 40)
            octave *= 2;
        return octave + (value - octave) * 4 / octave * (octave / 4);
    }

    /// <summary>The bins of <see cref="CapturedRespawnStats"/>: 100 ms under 10 s, 1 s under 60 s, 10 s above.</summary>
    public static long Delay(double ms) => CapturedRespawnStats.HistogramBin((long)Math.Max(0, Math.Min(ms, 3_600_000)));

    public static string Number(double value) => value.ToString("G6", CultureInfo.InvariantCulture);
}

/// <summary>
/// Combat, character and world facts beyond the older per-class and per-monster sections (additive). Holds no player:
/// targets are "own" or "other", casters a kind, names in game texts are masked. Every map is bounded.
/// <para>
/// Counting with several collectors in a room: what happens to the own character is recorded by its own client; what
/// happens to others only by a client that is alone in the room; room facts (attack intervals, resets) by one elected
/// client (PacketCollectorEngine.Observer.cs).
/// </para>
/// </summary>
public sealed class CapturedCombatWorld
{
    public const int MaxMonsters = 6000, MaxClasses = 600, MaxAuras = 4096, MaxMaps = 3000, MaxItems = 20_000, MaxConsumables = 1000;

    /// <summary>Per <see cref="GameDatabase.GetMonsterKey"/>.</summary>
    public Dictionary<string, MonsterCombatDetail> Monsters { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ClassDetail> Classes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per "name@caster kind" (<see cref="AuraCasterKinds"/>; "snapshot" for <c>auSnap</c>).</summary>
    public Dictionary<string, AuraDetail> Auras { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, MapDetail> Maps { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary><c>seia.o</c> per action ID: the skill a potion or scroll gives.</summary>
    public Dictionary<string, SkillDetail> Consumables { get; set; } = new(StringComparer.Ordinal);

    /// <summary><c>equipItem.sMeta</c> per ItemID, own equips only (meaning unknown).</summary>
    public Dictionary<string, string> ItemMeta { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Per boost command (<c>xpboost</c>…).</summary>
    public Dictionary<string, BoostDetail> Boosts { get; set; } = new(StringComparer.Ordinal);
    public CharacterStateDetail Character { get; set; } = new();

    [JsonIgnore]
    public bool IsEmpty => Monsters.Count == 0 && Classes.Count == 0 && Auras.Count == 0 && Maps.Count == 0 &&
                           Consumables.Count == 0 && ItemMeta.Count == 0 && Boosts.Count == 0 && Character.IsEmpty;

    /// <summary>The row of a key; a full map returns a detached row, so the caller records nothing instead of growing it.</summary>
    internal static T Row<T>(Dictionary<string, T> map, string key, int cap) where T : new()
    {
        if (map.TryGetValue(key, out var row) && row != null)
            return row;
        row = new T();
        if (map.Count < cap || map.ContainsKey(key))
            map[key] = row;
        return row;
    }

    internal static void MergeRows<T>(Dictionary<string, T> into, Dictionary<string, T>? from, int cap, Action<T, T> merge) where T : new()
    {
        foreach (var (key, row) in from ?? new())
            if (row != null)
                merge(Row(into, key, cap), row);
    }

    public void Merge(CapturedCombatWorld? o)
    {
        if (o == null)
            return;
        MergeRows(Monsters, o.Monsters, MaxMonsters, (a, b) => a.Merge(b));
        MergeRows(Classes, o.Classes, MaxClasses, (a, b) => a.Merge(b));
        MergeRows(Auras, o.Auras, MaxAuras, (a, b) => a.Merge(b));
        MergeRows(Maps, o.Maps, MaxMaps, (a, b) => a.Merge(b));
        MergeRows(Consumables, o.Consumables, MaxConsumables, (a, b) => a.Merge(b));
        MergeRows(Boosts, o.Boosts, 16, (a, b) => a.Merge(b));
        foreach (var (id, meta) in o.ItemMeta ?? new())
            if (ItemMeta.Count < MaxItems || ItemMeta.ContainsKey(id))
                ItemMeta[id] = meta;
        (Character ??= new()).Merge(o.Character);
    }

    /// <summary>Restores what a file with nulls or another key comparer may have changed.</summary>
    public void Normalize()
    {
        Monsters ??= new(StringComparer.Ordinal);
        Classes = new(Classes ?? new(), StringComparer.OrdinalIgnoreCase);
        Auras ??= new(StringComparer.Ordinal);
        Maps = new(Maps ?? new(), StringComparer.OrdinalIgnoreCase);
        Consumables ??= new(StringComparer.Ordinal);
        ItemMeta ??= new(StringComparer.Ordinal);
        Boosts ??= new(StringComparer.Ordinal);
        Character ??= new();
    }
}

/// <summary>What a monster does: its swings, its hits per target band and animation, its aggro and resets.</summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class MonsterCombatDetail
{
    public const int MaxHitBuckets = 96;
    public const string OtherTarget = "other";

    /// <summary><c>mondef.strLinkage</c> / <c>strBehave</c>.</summary>
    public string? Linkage { get; set; }
    public string? Behave { get; set; }

    /// <summary>
    /// Time between two swings of one spawn (<see cref="WorldBins.Delay"/>). A swing is one packet, however many players
    /// it hits. The series restarts at death, respawn, cell change, a cast, a control aura and an HP reset.
    /// </summary>
    public Tally Intervals { get; set; } = new(128);
    public long IntervalMsSum { get; set; }

    /// <summary>v12: the part of <see cref="Intervals"/> with nobody else in the room from one swing to the next.</summary>
    public Tally SoloIntervals { get; set; } = new(128);
    public long SoloIntervalMsSum { get; set; }
    public Tally Swings { get; set; } = new(12);          // per animation
    public Tally TargetsPerSwing { get; set; } = new(24);

    /// <summary>Announced cast times in ms (<c>type</c> "cast" with <c>ct</c>); a cast is not a hit.</summary>
    public Tally CastMs { get; set; } = new(24);

    /// <summary>Key "target|animation"; target = own level band ("L91-100"), "L?" or <see cref="OtherTarget"/>.</summary>
    public Dictionary<string, MonsterHitBucket> Hits { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// v12: <see cref="MonsterHitBucket.HitsByCai"/> over all own buckets, hits taken while alone in the room only: the defense
    /// that the average hit of <see cref="CapturedMonster.SoloCombat"/> met (allies' buffs change <c>$cai</c>).
    /// </summary>
    public Tally SoloHitsByCai { get; set; } = new(32);
    public Tally OwnDotTicks { get; set; } = new(96);
    public Tally OtherDotTicks { get; set; } = new(96);

    /// <summary>Own deaths in a packet where only this monster hit the own character.</summary>
    public long OwnKills { get; set; }

    /// <summary>Number of players in <c>ct.m.targets</c>, in the packet of its death and in any other.</summary>
    public Tally AggroAtDeath { get; set; } = new(24);
    public Tally AggroAlive { get; set; } = new(24);

    /// <summary>Back to full HP without dying (<c>mtls</c>).</summary>
    public long HpResets { get; set; }

    /// <summary><c>intState</c> changes, e.g. "cb:1>2".</summary>
    public Tally States { get; set; } = new(24);

    /// <summary><c>mtls.intSG</c> (shield, by the client code) and <c>intAct</c> (unknown) as sent.</summary>
    public Tally Shield { get; set; } = new(24);
    public Tally Act { get; set; } = new(16);

    public void Merge(MonsterCombatDetail o)
    {
        Linkage = o.Linkage ?? Linkage;
        Behave = o.Behave ?? Behave;
        Intervals.Merge(o.Intervals);
        IntervalMsSum += o.IntervalMsSum;
        SoloIntervals.Merge(o.SoloIntervals);
        SoloIntervalMsSum += o.SoloIntervalMsSum;
        Swings.Merge(o.Swings);
        TargetsPerSwing.Merge(o.TargetsPerSwing);
        CastMs.Merge(o.CastMs);
        CapturedCombatWorld.MergeRows(Hits, o.Hits, MaxHitBuckets, (a, b) => a.Merge(b));
        SoloHitsByCai.Merge(o.SoloHitsByCai);
        OwnDotTicks.Merge(o.OwnDotTicks);
        OtherDotTicks.Merge(o.OtherDotTicks);
        OwnKills += o.OwnKills;
        AggroAtDeath.Merge(o.AggroAtDeath);
        AggroAlive.Merge(o.AggroAlive);
        HpResets += o.HpResets;
        States.Merge(o.States);
        Shield.Merge(o.Shield);
        Act.Merge(o.Act);
    }
}

[JsonConverter(typeof(CompactRowConverter))]
public sealed class MonsterHitBucket
{
    public long Hits { get; set; }
    public long Crits { get; set; }
    public long Misses { get; set; }
    public long Dodges { get; set; }
    public long Casts { get; set; }

    /// <summary>Result types other than the five above, as sent.</summary>
    public Tally OtherTypes { get; set; } = new(8);
    public long HitDamage { get; set; }
    public long CritDamage { get; set; }

    /// <summary>Damage per <see cref="WorldBins.Damage"/> bin (0 = landed without damage).</summary>
    public Tally HitBins { get; set; } = new(96);
    public Tally CritBins { get; set; } = new(96);

    /// <summary>Own target only: normal hits and their damage sum per own <c>$cai</c> (damage taken) at the moment.</summary>
    public Tally HitsByCai { get; set; } = new(32);
    public Tally HitDamageByCai { get; set; } = new(32);

    /// <summary>Own target only: sum of the own <c>$tdo</c> (dodge chance) over the attacks, with their number.</summary>
    public double DodgeChanceSum { get; set; }
    public long DodgeChanceSamples { get; set; }

    public void Merge(MonsterHitBucket o)
    {
        Hits += o.Hits;
        Crits += o.Crits;
        Misses += o.Misses;
        Dodges += o.Dodges;
        Casts += o.Casts;
        OtherTypes.Merge(o.OtherTypes);
        HitDamage += o.HitDamage;
        CritDamage += o.CritDamage;
        HitBins.Merge(o.HitBins);
        CritBins.Merge(o.CritBins);
        HitsByCai.Merge(o.HitsByCai);
        HitDamageByCai.Merge(o.HitDamageByCai);
        DodgeChanceSum += o.DodgeChanceSum;
        DodgeChanceSamples += o.DodgeChanceSamples;
    }
}

/// <summary>Full skill definitions, texts, passives and measured aura effects of a class.</summary>
public sealed class ClassDetail
{
    public const int MaxSkills = 48, MaxPassives = 48, MaxStatChanges = 160;

    /// <summary><c>updateClass.sDesc</c> and <c>aMRM</c> (the class's mana rules, one line each).</summary>
    public string? Description { get; set; }
    public List<string>? ManaRules { get; set; }

    /// <summary>Key "ref|id" ("a1|1842"; passives "p1|1845"): classes that replace skills keep every variant.</summary>
    public Dictionary<string, SkillDetail> Skills { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Passive auras of the own character with this class (<c>aura+p</c>), by name. Gear can add some.</summary>
    public Dictionary<string, AuraDetail> Passives { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Own stat changes that came within <c>AuraStatWindowMs</c> of exactly one own aura change. Key
    /// "aura@caster kind|apply, stack or remove|stacks".
    /// </summary>
    public Dictionary<string, AuraStatChange> StatChanges { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Stat changes with several aura changes around, or with none: not attributed.</summary>
    public long StatChangesAmbiguous { get; set; }
    public long StatChangesWithoutAura { get; set; }

    public void Merge(ClassDetail o)
    {
        Description = o.Description ?? Description;
        ManaRules = o.ManaRules ?? ManaRules;
        CapturedCombatWorld.MergeRows(Skills, o.Skills, MaxSkills, (a, b) => a.Merge(b));
        CapturedCombatWorld.MergeRows(Passives, o.Passives, MaxPassives, (a, b) => a.Merge(b));
        CapturedCombatWorld.MergeRows(StatChanges, o.StatChanges, MaxStatChanges, (a, b) => a.Merge(b));
        StatChangesAmbiguous += o.StatChangesAmbiguous;
        StatChangesWithoutAura += o.StatChangesWithoutAura;
    }
}

/// <summary>One action as sent (<c>sAct</c>, <c>seia</c>): every registered field, the newest values.</summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class SkillDetail
{
    public Dictionary<string, JToken> Fields { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Entries of <c>auras</c> (every sample had empty objects).</summary>
    public int AuraCount { get; set; }
    public long Samples { get; set; }

    /// <summary>Lowest class rank with <c>isOK</c> true and highest with false: between them lies the unlock rank.</summary>
    public int? MinRankUsable { get; set; }
    public int? MaxRankLocked { get; set; }

    public void Merge(SkillDetail o)
    {
        if (o.Fields.Count > 0)
        {
            // A locked skill comes without its text: keep what an older packet had.
            foreach (var (key, value) in o.Fields)
                Fields[key] = value;
            AuraCount = o.AuraCount;
        }
        Samples += o.Samples;
        MinRankUsable = Min(MinRankUsable, o.MinRankUsable);
        MaxRankLocked = Max(MaxRankLocked, o.MaxRankLocked);
    }

    internal static int? Min(int? a, int? b) => a is { } x && b is { } y ? Math.Min(x, y) : a ?? b;
    internal static int? Max(int? a, int? b) => a is { } x && b is { } y ? Math.Max(x, y) : a ?? b;
}

/// <summary>Everything the server sent about an aura, by caster kind.</summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class AuraDetail
{
    public const int MaxEffects = 32;

    /// <summary>"command|new" (with <c>isNew</c>) or "command|renew" and the target kind: "aura+|new|self".</summary>
    public Tally Applied { get; set; } = new(32);
    public Tally Seconds { get; set; } = new(24);
    public Tally Stacks { get; set; } = new(40);
    public Tally Values { get; set; } = new(32);
    public Tally Categories { get; set; } = new(8);

    /// <summary><c>msgOn</c> with player names masked.</summary>
    public Tally Texts { get; set; } = new(8);

    /// <summary><c>spellOn</c>, <c>animOn</c>, <c>catTinted</c>, <c>t</c>, <c>s</c> as "field=value".</summary>
    public Tally Visuals { get; set; } = new(12);

    /// <summary>Numeric effects <c>e[]</c>: "sta|typ" → value → count.</summary>
    public Dictionary<string, Tally> Effects { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Passives only: lowest class rank it was sent at (an upper bound of its unlock rank).</summary>
    public int? MinRankSeen { get; set; }

    public void Merge(AuraDetail o)
    {
        Applied.Merge(o.Applied);
        Seconds.Merge(o.Seconds);
        Stacks.Merge(o.Stacks);
        Values.Merge(o.Values);
        Categories.Merge(o.Categories);
        Texts.Merge(o.Texts);
        Visuals.Merge(o.Visuals);
        CapturedCombatWorld.MergeRows(Effects, o.Effects, MaxEffects, (a, b) => a.Merge(b));
        MinRankSeen = SkillDetail.Min(MinRankSeen, o.MinRankSeen);
    }
}

[JsonConverter(typeof(CompactRowConverter))]
public sealed class AuraStatChange
{
    public const int MaxStats = 24;

    /// <summary>Times the aura changed like this with no other own aura change around it, with or without a stat change.</summary>
    public long Observed { get; set; }

    /// <summary>Stat → "before>after" → count. Both values are kept: whether an effect adds or multiplies is not known.</summary>
    public Dictionary<string, Tally> Stats { get; set; } = new(StringComparer.Ordinal);

    public void Merge(AuraStatChange o)
    {
        Observed += o.Observed;
        CapturedCombatWorld.MergeRows(Stats, o.Stats, MaxStats, (a, b) => a.Merge(b));
    }
}

[JsonConverter(typeof(CompactRowConverter))]
public sealed class BoostDetail
{
    public Tally Ops { get; set; } = new(8);

    /// <summary>Bonus part of a kill reward divided by the rest (2 decimals) while this boost was on.</summary>
    public Tally BonusRatioWhileOn { get; set; } = new(32);

    public void Merge(BoostDetail o)
    {
        Ops.Merge(o.Ops);
        BonusRatioWhileOn.Merge(o.BonusRatioWhileOn);
    }
}

/// <summary>State of the own character, and counts that tell what the less known packets carry.</summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class CharacterStateDetail
{
    /// <summary><c>intState</c> changes per packet, e.g. "ct:2>1" (0 dead, 1 idle, 2 in combat).</summary>
    public Tally States { get; set; } = new(48);

    /// <summary>
    /// Delay until combat ended (2 → 1): "kill" (a monster died in the same packet), "move" since the last cell or room
    /// change, "quiet" since the last own cast or hit taken.
    /// </summary>
    public Dictionary<string, Tally> CombatExitMs { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Own death → <c>resTimed</c>.</summary>
    public Tally DeathToReturnMs { get; set; } = new(96);

    /// <summary><c>playerDeath</c>: entity type and what each ID is ("self", "monster_cell", "monster_map", "other", "none").</summary>
    public Tally Deaths { get; set; } = new(64);

    /// <summary>
    /// Own <c>dLeaf</c> against mana: "with_mp_equal", "with_mp_different", and, alone, "alone_equal" / "alone_different"
    /// to the last known mana.
    /// </summary>
    public Tally Leaf { get; set; } = new(8);
    public Tally Stamina { get; set; } = new(101);

    /// <summary>Mana restored by an own HoT tick (<c>actionResult.mp</c>).</summary>
    public Tally TickMana { get; set; } = new(48);

    /// <summary>Own action results: "sarsa|iRes|empty or results", "sara|iRes".</summary>
    public Tally Results { get; set; } = new(48);

    /// <summary><c>sar</c> / <c>sars</c> by shape (caster kind, target kind, type, sign); their results are not used yet.</summary>
    public Tally LooseResults { get; set; } = new(96);

    [JsonIgnore]
    public bool IsEmpty => States.IsEmpty && CombatExitMs.Count == 0 && DeathToReturnMs.IsEmpty && Deaths.IsEmpty && Leaf.IsEmpty &&
                           Stamina.IsEmpty && TickMana.IsEmpty && Results.IsEmpty && LooseResults.IsEmpty;

    public void Merge(CharacterStateDetail? o)
    {
        if (o == null)
            return;
        States.Merge(o.States);
        CapturedCombatWorld.MergeRows(CombatExitMs, o.CombatExitMs, 8, (a, b) => a.Merge(b));
        DeathToReturnMs.Merge(o.DeathToReturnMs);
        Deaths.Merge(o.Deaths);
        Leaf.Merge(o.Leaf);
        Stamina.Merge(o.Stamina);
        TickMana.Merge(o.TickMana);
        Results.Merge(o.Results);
        LooseResults.Merge(o.LooseResults);
    }
}

/// <summary>Map facts of <c>moveToArea</c> and of the packets a map sends.</summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class MapDetail
{
    public const int MaxSpawns = 400;

    /// <summary><c>sExtra</c> split at commas: requirements and flags ("Level:80", "NoAFK", "unlockItem:93873", "bPvP").</summary>
    public Tally Extra { get; set; } = new(32);
    public Tally IntType { get; set; } = new(8);
    public Tally PvpTeams { get; set; } = new(8);

    /// <summary><c>PVPFactions</c>: id → name.</summary>
    public Dictionary<string, string> PvpFactions { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Per MonMapID.</summary>
    public Dictionary<string, SpawnDetail> Spawns { get; set; } = new(StringComparer.Ordinal);

    /// <summary><c>loadWarVars</c> per counter.</summary>
    public Dictionary<string, WarCounter> War { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Argument names of <c>event</c> (values other than zoneSet are not kept).</summary>
    public Tally EventArgs { get; set; } = new(32);
    public long DungeonsCompleted { get; set; }
    public long PvpA { get; set; }
    public Tally CastWait { get; set; } = new(64);
    public Tally CastWaitDerp { get; set; } = new(4);

    /// <summary><c>str:mtcid</c>: cell numbers the server moved the character to.</summary>
    public Tally CellMoves { get; set; } = new(64);

    /// <summary><c>setAchievement</c> "field|index" that changed on this map, without the value.</summary>
    public Tally Achievements { get; set; } = new(64);

    public void Merge(MapDetail o)
    {
        Extra.Merge(o.Extra);
        IntType.Merge(o.IntType);
        PvpTeams.Merge(o.PvpTeams);
        foreach (var (id, name) in o.PvpFactions)
            if (PvpFactions.Count < 16 || PvpFactions.ContainsKey(id))
                PvpFactions[id] = name;
        CapturedCombatWorld.MergeRows(Spawns, o.Spawns, MaxSpawns, (a, b) => a.Merge(b));
        CapturedCombatWorld.MergeRows(War, o.War, 16, (a, b) => a.Merge(b));
        EventArgs.Merge(o.EventArgs);
        DungeonsCompleted += o.DungeonsCompleted;
        PvpA += o.PvpA;
        CastWait.Merge(o.CastWait);
        CastWaitDerp.Merge(o.CastWaitDerp);
        CellMoves.Merge(o.CellMoves);
        Achievements.Merge(o.Achievements);
    }
}

/// <summary>Spawn fields besides the ones of <see cref="CapturedMapMonsterSpawn"/>; null = not sent.</summary>
[JsonConverter(typeof(CompactRowConverter))]
public sealed class SpawnDetail
{
    /// <summary><c>bRed</c>: the client makes it attack on respawn (Game.as:1430-1465).</summary>
    public bool? Red { get; set; }

    /// <summary><c>intRSS</c> (−1, or 0 in PvP maps; meaning unknown, not a respawn time).</summary>
    public int? Rss { get; set; }

    /// <summary><c>react</c>, only seen in PvP maps ("1,0").</summary>
    public string? React { get; set; }
    public int? MaxMana { get; set; }

    public void Merge(SpawnDetail o)
    {
        Red = o.Red ?? Red;
        Rss = o.Rss ?? Rss;
        React = o.React ?? React;
        MaxMana = o.MaxMana ?? MaxMana;
    }
}

[JsonConverter(typeof(CompactRowConverter))]
public sealed class WarCounter
{
    public long? Min { get; set; }
    public long? Max { get; set; }
    public long? Last { get; set; }

    /// <summary>Day of <see cref="Last"/>: shared files never hold a time of day.</summary>
    public DateTime LastUtc { get; set; }

    public void Add(long value, DateTime at)
    {
        at = at.Date;
        Min = Min is { } min ? Math.Min(min, value) : value;
        Max = Max is { } max ? Math.Max(max, value) : value;
        if (Last == null || at >= LastUtc)
            (Last, LastUtc) = (value, at);
    }

    public void Merge(WarCounter o)
    {
        if (o.Min is { } min) Min = Math.Min(Min ?? min, min);
        if (o.Max is { } max) Max = Math.Max(Max ?? max, max);
        if (o.Last is { } last && (Last == null || o.LastUtc >= LastUtc))
            (Last, LastUtc) = (last, o.LastUtc);
    }
}
