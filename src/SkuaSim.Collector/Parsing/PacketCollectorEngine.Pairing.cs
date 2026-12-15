using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Schema v10: the pairings of <see cref="CapturedPairing"/> (docs/research/2026-12-14_class_mechanics_requirements.md,
/// requirements 1 and 3-9). Everything reads fields the engine already parses; nothing new is requested from the server.
/// RAM only: the recent own damage and the open aura-timeline segment. Called under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>Sample category of a <c>ct</c> naming a caster or target that is neither a player ("p") nor a monster ("m").</summary>
    public const string OtherCasterCategory = "ct_other_caster";

    private static CapturedPairing PairingFor(CapturedClassProfile cls) => cls.Pairing ??= new CapturedPairing();

    private readonly Queue<(DateTime At, int Damage)> _recentOwnDamage = new();

    // G6: the consumable in the potion slot ("seia" names the item action, the same id as the sAct skill id of a class that
    // lists it, e.g. Kathool 517). RAM only; an own "i1" result is counted against it.
    private int _currentConsumableId;

    private void NoteConsumableLocked(int itemActionId)
    {
        _currentConsumableId = itemActionId;
        if (!CollectCombatDetails || string.IsNullOrWhiteSpace(_currentClassName) || IsClassSyncPending())
            return;
        // The class's potion skill keeps the placeholder "Potions" with SkillID 0 until the item is known.
        var cls = GetOrCreateClassDelta(_currentClassName);
        foreach (var skill in cls.Skills.Where(sk => sk.Ref == "i1" && sk.SkillID == 0))
            skill.SkillID = itemActionId;
    }

    private static string AuraTargetKind(string target, bool isSelf) =>
        isSelf ? "self" : target.StartsWith("m:", StringComparison.OrdinalIgnoreCase) ? "monster" : "ally";

    /// <summary>The own auras the player applied on a monster, as a sorted "a+b" key ("-" none, at most three named).</summary>
    private string MonsterAuraKeyLocked(int monMapId, DateTime now)
    {
        PurgeExpiredAurasLocked(now);
        if (!_monsterOwnAuras.TryGetValue(monMapId, out var list) || list.Count == 0)
            return OwnAuraSignatures.None;
        var names = list.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        var shown = string.Join("+", names.Take(3));
        return names.Count > 3 ? shown + "+" + (names.Count - 3).ToString(System.Globalization.CultureInfo.InvariantCulture) : shown;
    }

    /// <summary>Requirements 1, 3, 4, 7, 8 of one own <c>ct</c>. Runs before the packet's own aura commands are tracked.</summary>
    private void RecordPairingFromCombatTick(JObject dataObj, CapturedClassProfile cls)
    {
        var now = CombatClockUtc();
        var pairing = PairingFor(cls);
        NoteOtherCasterKinds(dataObj, pairing);

        // Own casts of the packet: actRef -> its results.
        var ownResults = new List<(string ActRef, JObject Result)>();
        foreach (var entry in Objects(dataObj["sarsa"]))
        {
            if (!IsSelfEntityRef(entry["cInf"]?.ToString() ?? string.Empty))
                continue;
            foreach (var r in Objects(entry["a"]))
            {
                var rc = r["cInf"]?.ToString();
                if (!string.IsNullOrWhiteSpace(rc) && !IsSelfEntityRef(rc))
                    continue;
                if (r["actRef"]?.ToString() is { Length: > 0 and <= 8 } actRef)
                    ownResults.Add((actRef, r));
            }
        }

        // G6: potion uses per consumable (the item action named by the last "seia").
        if (HasPotionUse(ownResults))
            pairing.RecordConsumableUse(_currentConsumableId > 0 ? _currentConsumableId.ToString(System.Globalization.CultureInfo.InvariantCulture) : "?");

        // 1. Skill -> own aura: the a[] aura+ whose caster is the player, in the same packet as exactly one own actRef.
        var refs = ownResults.Select(x => x.ActRef).Distinct(StringComparer.Ordinal).ToList();
        if (refs.Count > 0)
        {
            var actRef = refs.Count == 1 ? refs[0] : "?";
            foreach (var act in Objects(dataObj["a"]))
            {
                var cmd = act["cmd"]?.ToString() ?? string.Empty;
                if (cmd is not ("aura+" or "aura++"))
                    continue;
                var outer = act["cInf"]?.ToString();
                foreach (var target in SplitEntityRefs(act["tInf"]?.ToString()))
                {
                    var kindOfTarget = AuraTargetKind(target, IsSelfEntityRef(target));
                    foreach (var aura in AurasOf(act))
                    {
                        if (CasterKind(aura, outer) != AuraCasterKinds.Self)
                            continue;
                        var name = aura["nam"]?.ToString()?.Trim();
                        if (string.IsNullOrEmpty(name) || name.Length > 80)
                            continue;
                        if (pairing.SkillAura(actRef + ">" + name + "@" + kindOfTarget) is { } link)
                        {
                            link.Applied++;
                            if (ParseBool(aura["isNew"]))
                                link.NewApplications++;
                            if (aura["stk"] is { Type: JTokenType.Integer or JTokenType.Float } stk)
                                link.MaxStacks = Math.Max(link.MaxStacks, (int)Math.Round(stk.Value<double>()));
                        }
                    }
                }
            }
        }

        // 3 + 8. Results on monsters by the target's own auras, and the damage window for a1..a4.
        PurgeExpiredAurasLocked(now);
        while (_recentOwnDamage.Count > 0 && (now - _recentOwnDamage.Peek().At).TotalMilliseconds > CapturedPairing.WindowMs)
            _recentOwnDamage.Dequeue();
        var windowDamage = _recentOwnDamage.Sum(d => (long)d.Damage);
        var maxStacks = _ownAuras.Count == 0 ? 0 : _ownAuras.Max(a => a.Stacks);
        var packetDamage = 0L;
        foreach (var (actRef, r) in ownResults)
        {
            var target = r["tInf"]?.ToString() ?? string.Empty;
            if (!target.StartsWith("m:", StringComparison.OrdinalIgnoreCase) || !int.TryParse(target.AsSpan(2), out var monMapId))
                continue;
            var type = (r["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
            var hp = ParseInt(r["hp"]);
            var landed = type is "hit" or "crit" && hp > 0;
            if (!landed && !IsAvoidedType(type))
                continue;
            var cell = pairing.TargetAuraCell(actRef + "|" + MonsterAuraKeyLocked(monMapId, now));
            if (!landed)
            {
                cell.Avoided++;
                continue;
            }
            if (type == "crit")
            {
                cell.Crits++;
                cell.CritDamageSum += hp;
            }
            else
            {
                cell.Hits++;
                cell.HitDamageSum += hp;
            }
            packetDamage += hp;
            if (actRef.Length == 2 && actRef[0] == 'a' && char.IsDigit(actRef[1]))
                pairing.RecordWindow(actRef, new[] { (int)Math.Min(windowDamage, int.MaxValue), hp, type == "crit" ? 1 : 0, maxStacks, _ownAuras.Count });
        }
        if (packetDamage > 0)
            _recentOwnDamage.Enqueue((now, (int)Math.Min(packetDamage, int.MaxValue)));
        // Own DoT ticks on monsters count for the window too.
        foreach (var entry in Objects(dataObj["sara"]))
        {
            var act = entry["actionResult"] as JObject ?? entry;
            if (!string.IsNullOrEmpty(act["type"]?.ToString()) || !string.Equals(act["typ"]?.ToString(), "d", StringComparison.OrdinalIgnoreCase))
                continue;
            if (IsSelfEntityRef(act["cInf"]?.ToString() ?? entry["cInf"]?.ToString() ?? string.Empty) &&
                (act["tInf"]?.ToString() ?? string.Empty).StartsWith("m:", StringComparison.OrdinalIgnoreCase) && ParseInt(act["hp"]) > 0)
                _recentOwnDamage.Enqueue((now, ParseInt(act["hp"])));
        }

        // 4. Monster attacks on self by the own aura signature (the signature before this packet's aura changes).
        string? signature = null;
        foreach (var entry in Objects(dataObj["sara"]))
        {
            var act = entry["actionResult"] as JObject ?? entry;
            var caster = act["cInf"]?.ToString() ?? entry["cInf"]?.ToString() ?? string.Empty;
            if (!caster.StartsWith("m:", StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(act["typ"]?.ToString()) && string.IsNullOrEmpty(act["type"]?.ToString()))
                continue;
            if (!SplitEntityRefs(act["tInf"]?.ToString()).Any(IsSelfEntityRef))
                continue;
            var type = (act["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
            if (type == "cast")
                continue;
            var cell = pairing.TakenCell(signature ??= OwnAuraSignatureLocked(now));
            var hp = ParseInt(act["hp"]);
            if (IsAvoidedType(type))
                cell.Avoided++;
            else if (hp > 0)
            {
                cell.Hits++;
                cell.DamageSum += hp;
            }
            else
                cell.ZeroDamage++;
        }
    }

    private static bool HasPotionUse(List<(string ActRef, JObject Result)> own) => own.Any(x => x.ActRef == "i1");

    /// <summary>Requirement 7: caster/target kinds other than "p:" and "m:" are counted, and one packet is sampled.</summary>
    private void NoteOtherCasterKinds(JObject dataObj, CapturedPairing pairing)
    {
        void Check(string? entity)
        {
            if (string.IsNullOrWhiteSpace(entity))
                return;
            foreach (var part in SplitEntityRefs(entity))
            {
                var colon = part.IndexOf(':');
                if (colon <= 0 || colon > 3)
                    continue;
                var kind = part[..colon].ToLowerInvariant();
                if (kind is "p" or "m" || !kind.All(char.IsAsciiLetterLower))
                    continue;
                pairing.RecordOtherKind(kind);
                SchemaSampler.TryCapture(OtherCasterCategory, "ct", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);
            }
        }
        foreach (var entry in Objects(dataObj["sarsa"]))
        {
            Check(entry["cInf"]?.ToString());
            foreach (var r in Objects(entry["a"]))
            {
                Check(r["cInf"]?.ToString());
                Check(r["tInf"]?.ToString());
            }
        }
        foreach (var entry in Objects(dataObj["sara"]))
        {
            Check(entry["cInf"]?.ToString());
            var act = entry["actionResult"] as JObject ?? entry;
            Check(act["cInf"]?.ToString());
            Check(act["tInf"]?.ToString());
        }
        foreach (var act in Objects(dataObj["a"]))
        {
            Check(act["cInf"]?.ToString());
            Check(act["tInf"]?.ToString());
        }
    }

    // ---- requirement 5: monster attack gaps by the own auras on the monster ----

    private void NoteMonsterGapLocked(int monMapId, double gapMs, DateTime now)
    {
        if (!CollectCombatDetails || IsClassSyncPending() || string.IsNullOrWhiteSpace(_currentClassName))
            return;
        PairingFor(GetOrCreateClassDelta(_currentClassName)).RecordStunGap(MonsterAuraKeyLocked(monMapId, now), (long)gapMs);
    }

    // ---- requirement 6: ordered own aura events ----

    private const double AuraSegmentIdleMs = 20_000;
    private DateTime _auraSegStart, _auraSegLast;
    private CapturedPairing? _auraSegPairing;
    private readonly List<string> _auraSegEvents = new();

    private void NoteOwnAuraEventLocked(char kind, string name, int? stacks, DateTime now)
    {
        if (!CollectCombatDetails || IsClassSyncPending() || string.IsNullOrWhiteSpace(_currentClassName))
            return;
        var pairing = PairingFor(GetOrCreateClassDelta(_currentClassName));
        if (!ReferenceEquals(pairing, _auraSegPairing) || _auraSegEvents.Count == 0 || (now - _auraSegLast).TotalMilliseconds > AuraSegmentIdleMs ||
            _auraSegEvents.Count >= CapturedPairing.MaxTimelineEvents)
        {
            _auraSegEvents.Clear();
            _auraSegStart = now;
            _auraSegPairing = pairing;
            pairing.AddTimelineSegment("-");
        }
        var safeName = name.Replace(';', ',');
        var ms = (long)Math.Max(0, (now - _auraSegStart).TotalMilliseconds);
        _auraSegEvents.Add(ms.ToString(System.Globalization.CultureInfo.InvariantCulture) + kind + safeName +
                           (stacks is > 1 ? "*" + stacks.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty));
        _auraSegLast = now;
        if (pairing.AuraTimeline.Count > 0)
            pairing.AuraTimeline[^1] = string.Join(";", _auraSegEvents);
    }

    // ---- requirement 9: cooldown changes between two sAct packets of one class ----

    private void NoteCooldownChangesLocked(CapturedClassProfile cls, List<CapturedClassSkill> before, List<CapturedClassSkill> after)
    {
        foreach (var skill in after)
        {
            if (string.IsNullOrEmpty(skill.Ref))
                continue;
            var old = before.FirstOrDefault(b => b.Ref == skill.Ref && b.Name == skill.Name);
            if (old != null && old.CooldownMs != skill.CooldownMs)
                PairingFor(cls).RecordCooldownChange($"{skill.Ref}|{old.CooldownMs}>{skill.CooldownMs}");
        }
    }
}
