using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Protocol;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Aura details, the stat change each own aura makes, and full skill definitions. Aura packets: samples "ct_aura_*",
/// "proto_aura-", "skeleton_aura+p" (key names and types of <c>e[]</c>); skills: "sAct_sample", "skeleton_seia".
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>An own stat change belongs to an own aura change at most this far away, before or after it.</summary>
    public const double AuraStatWindowMs = 600;

    private static readonly Regex EffectCode = new(@"^[$_A-Za-z0-9+*/.\-]{1,16}$", RegexOptions.Compiled);

    private sealed record OwnAuraChange(DateTime At, string ClassName, string Key);
    private sealed record OwnStatChange(DateTime At, string ClassName, string Stat, string Change);

    private readonly List<OwnAuraChange> _ownAuraChanges = new();
    private readonly List<OwnStatChange> _ownStatChanges = new();
    private readonly Dictionary<string, double> _staBefore = new(StringComparer.Ordinal);
    private readonly HashSet<string> _auraNamesSeen = new(StringComparer.Ordinal);

    // Own sAct and aura+p wait until the class name that came with the same change is known.
    private readonly Dictionary<string, (JObject Data, DateTime At)> _heldClassPackets = new(StringComparer.Ordinal);
    private const double ClassPacketHoldMs = 2000;

    private ClassDetail ClassDetailFor(string className) =>
        CapturedCombatWorld.Row(_delta.CombatWorld.Classes, className.Trim(), CapturedCombatWorld.MaxClasses);

    private static IEnumerable<JObject> AurasOf(JObject act)
    {
        foreach (var aura in Objects(act["auras"]))
            yield return aura;
        if (act["aura"] is JObject single)
            yield return single;
    }

    /// <summary>One aura command: an <c>a[]</c> entry of <c>ct</c> or a top-level packet.</summary>
    private void RecordAuraCommandLocked(JObject act, JObject packet, DateTime now)
    {
        var cmd = act["cmd"]?.ToString() ?? string.Empty;
        if (!cmd.StartsWith("aura", StringComparison.Ordinal))
            return;
        var targets = SplitEntityRefs(act["tInf"]?.ToString());
        var onSelf = targets.Any(IsSelfEntityRef);
        if (cmd == "aura+p")
        {
            if (onSelf)
                _heldClassPackets["aura+p"] = (act, now);
            return;
        }
        var targetKind = onSelf ? "self" : targets.Any(t => t.StartsWith("m:", StringComparison.OrdinalIgnoreCase)) ? "monster" : "ally";
        NotePacketPlayersLocked(packet);
        foreach (var aura in AurasOf(act))
        {
            var name = aura["nam"]?.ToString().Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 80)
                continue;
            if (_auraNamesSeen.Count < 8192)
                _auraNamesSeen.Add(name);
            var kind = cmd == "aura-" ? AuraCasterKinds.Unknown : CasterKind(aura, act["cInf"]?.ToString());
            if (onSelf)
                NoteOwnAuraChangeLocked(cmd, name, aura, kind, now);
            if (cmd is "aura-" or "aura=")
                continue; // they name neither caster nor values other than the stacks, which the own timeline keeps
            if (onSelf || kind == AuraCasterKinds.Self)
                AddAura(AuraRow(name + "@" + kind), cmd, targetKind, aura);
            else
                RecordRoomFactLocked(RoomFact.Alone, () => AddAura(AuraRow(name + "@" + kind), cmd, targetKind, aura));
        }
    }

    private AuraDetail AuraRow(string key) => CapturedCombatWorld.Row(_delta.CombatWorld.Auras, key, CapturedCombatWorld.MaxAuras);

    private void AddAura(AuraDetail row, string cmd, string targetKind, JObject aura)
    {
        row.Applied.Add($"{cmd}|{(ParseBool(aura["isNew"]) ? "new" : "renew")}|{targetKind}");
        AddNumber(row.Seconds, aura["dur"]);
        AddNumber(row.Stacks, aura["stk"]);
        AddNumber(row.Values, aura["val"]);
        AddWord(row.Categories, aura["cat"], string.Empty);
        foreach (var field in new[] { "spellOn", "animOn", "catTinted", "t", "s" })
            AddWord(row.Visuals, aura[field], field + "=");
        if (aura["msgOn"]?.ToString() is { Length: > 0 } text)
            row.Texts.Add(MaskGameTextLocked(text, null));
        foreach (var effect in Objects(aura["e"]))
        {
            var (sta, typ) = (effect["sta"]?.ToString() ?? string.Empty, effect["typ"]?.ToString() ?? string.Empty);
            if (!EffectCode.IsMatch(sta) || typ.Length > 0 && !EffectCode.IsMatch(typ))
                continue;
            AddNumber(CapturedCombatWorld.Row(row.Effects, sta + "|" + typ, AuraDetail.MaxEffects), effect["val"]);
        }
    }

    private static void AddNumber(Tally tally, JToken? token)
    {
        if (token is { Type: JTokenType.Integer or JTokenType.Float })
            tally.Add(WorldBins.Number(token.Value<double>()));
        else if (token?.Type == JTokenType.String && double.TryParse(token.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            tally.Add(WorldBins.Number(v));
    }

    private static void AddWord(Tally tally, JToken? token, string prefix)
    {
        if (token is { Type: JTokenType.String or JTokenType.Boolean or JTokenType.Integer } && token.ToString() is { Length: > 0 and <= 40 } word)
            tally.Add(prefix + word);
    }

    // ---- stat changes ----

    /// <summary>A plain renewal (no <c>isNew</c>, no stacks) changes no stat, so it is not a change here.</summary>
    private void NoteOwnAuraChangeLocked(string cmd, string name, JObject aura, string kind, DateTime now)
    {
        if (IsClassSyncPending() || string.IsNullOrWhiteSpace(_currentClassName))
            return;
        var stacks = ParseInt(aura["stk"], 0);
        var op = cmd == "aura-" ? "remove" : ParseBool(aura["isNew"]) ? "apply" : stacks > 0 ? "stack" : null;
        if (op != null && _ownAuraChanges.Count < 256)
            _ownAuraChanges.Add(new(now, _currentClassName, $"{name}@{kind}|{op}|{(stacks > 0 ? stacks : 1)}"));
    }

    /// <summary>Own <c>stu</c>, after it was merged into the RAM state.</summary>
    private void NoteOwnStatChangesLocked(JObject dataObj, DateTime now)
    {
        if (dataObj["sta"] is not JObject sta)
            return;
        // A packet with every core stat, or one after a gear change, is about gear, class or level.
        var gear = _awaitingStatPacket || _awaitingGearContext || CoreStatKeys.All(k => sta[k] != null) ||
                   IsClassSyncPending() || string.IsNullOrWhiteSpace(_currentClassName);
        foreach (var p in sta.Properties())
        {
            if (p.Name.Length < 2 || p.Name[0] != '$' || p.Value.Type is not (JTokenType.Integer or JTokenType.Float))
                continue;
            var value = p.Value.Value<double>();
            if (!gear && _staBefore.TryGetValue(p.Name, out var before) && Math.Abs(before - value) > 1e-9 && _ownStatChanges.Count < 512)
                _ownStatChanges.Add(new(now, _currentClassName, p.Name, WorldBins.Number(before) + ">" + WorldBins.Number(value)));
            _staBefore[p.Name] = value;
        }
    }

    /// <summary>Attributes the changes once every other change that could compete for them has been seen.</summary>
    private void SettleStatChangesLocked(DateTime now)
    {
        if (_ownStatChanges.Count == 0 && _ownAuraChanges.Count == 0)
            return;
        bool Near(DateTime a, DateTime b) => Math.Abs((a - b).TotalMilliseconds) <= AuraStatWindowMs;
        AuraStatChange StatRow(ClassDetail cls, string key) => CapturedCombatWorld.Row(cls.StatChanges, key, ClassDetail.MaxStatChanges);

        foreach (var change in _ownStatChanges.Where(c => Math.Abs((now - c.At).TotalMilliseconds) > 2 * AuraStatWindowMs).ToList())
        {
            _ownStatChanges.Remove(change);
            var cls = ClassDetailFor(change.ClassName);
            var near = _ownAuraChanges.Where(a => Near(a.At, change.At)).ToList();
            if (near.Count == 0)
                cls.StatChangesWithoutAura++;
            else if (near.Count > 1 || near[0].ClassName != change.ClassName || _ownAuraChanges.Any(a => a != near[0] && Near(a.At, near[0].At)))
                cls.StatChangesAmbiguous++;
            else
                CapturedCombatWorld.Row(StatRow(cls, near[0].Key).Stats, change.Stat, AuraStatChange.MaxStats).Add(change.Change);
        }

        // An aura change is kept until every stat change and aura change it can be compared with was seen.
        foreach (var aura in _ownAuraChanges.Where(c => Math.Abs((now - c.At).TotalMilliseconds) > 4 * AuraStatWindowMs).ToList())
        {
            if (!_ownAuraChanges.Any(a => a != aura && Near(a.At, aura.At)) && !_settledAuraNeighbours.Any(at => Near(at, aura.At)))
                StatRow(ClassDetailFor(aura.ClassName), aura.Key).Observed++;
            _ownAuraChanges.Remove(aura);
            _settledAuraNeighbours.Add(aura.At);
        }
        _settledAuraNeighbours.RemoveAll(at => Math.Abs((now - at).TotalMilliseconds) > 8 * AuraStatWindowMs);
    }

    private readonly List<DateTime> _settledAuraNeighbours = new();

    // ---- skills, passives, consumables ----

    private void SettleHeldClassPacketsLocked(DateTime now)
    {
        if (_heldClassPackets.Count == 0)
            return;
        foreach (var (kind, (data, at)) in _heldClassPackets.ToList())
        {
            if (Math.Abs((now - at).TotalMilliseconds) < ClassPacketHoldMs || IsClassSyncPending())
                continue;
            _heldClassPackets.Remove(kind);
            if (string.IsNullOrWhiteSpace(_currentClassName))
                continue;
            var cls = ClassDetailFor(_currentClassName);
            var rank = CurrentClassRank();
            if (kind == "sAct")
            {
                foreach (var list in new[] { "active", "passive" })
                    foreach (var action in Objects((data["actions"] as JObject)?[list]))
                        RecordSkillDefinition(cls.Skills, ClassDetail.MaxSkills, $"{action["ref"]}|{ParseInt(action["id"])}", action,
                            "sAct", new[] { "actions", list, "#" }, rank);
                continue;
            }
            foreach (var aura in AurasOf(data))
            {
                var name = aura["nam"]?.ToString().Trim();
                if (string.IsNullOrEmpty(name) || name.Length > 80)
                    continue;
                var row = CapturedCombatWorld.Row(cls.Passives, name, ClassDetail.MaxPassives);
                AddAura(row, "aura+p", "self", aura);
                if (rank > 0)
                    row.MinRankSeen = SkillDetail.Min(row.MinRankSeen, rank);
            }
        }
    }

    /// <summary>The class changed: a packet from well before it belongs to the previous class and is not certain any more.</summary>
    private void DropStaleHeldClassPacketsLocked(DateTime now)
    {
        foreach (var kind in _heldClassPackets.Where(p => (now - p.Value.At).TotalMilliseconds > ClassPacketHoldMs / 2).Select(p => p.Key).ToList())
            _heldClassPackets.Remove(kind);
    }

    /// <summary>Keeps every field the registry allows; a field it does not know is reported by the unknown-field register.</summary>
    private static void RecordSkillDefinition(Dictionary<string, SkillDetail> into, int cap, string key, JObject action, string command, string[] path, int rank)
    {
        var row = CapturedCombatWorld.Row(into, key, cap);
        row.Samples++;
        foreach (var p in action.Properties())
        {
            if (p.Name is "icon" or "isOK" or "auras" || p.Value is not JValue || p.Value.Type == JTokenType.Null ||
                ProtocolRegistry.Classify(PacketDirection.Inbound, command, path.Append(p.Name).ToArray()) != DataVerdict.Game)
                continue;
            row.Fields[p.Name] = p.Value.DeepClone();
        }
        row.AuraCount = (action["auras"] as JArray)?.Count ?? 0;
        if (rank > 0 && action["isOK"] != null)
        {
            if (ParseBool(action["isOK"]))
                row.MinRankUsable = SkillDetail.Min(row.MinRankUsable, rank);
            else
                row.MaxRankLocked = SkillDetail.Max(row.MaxRankLocked, rank);
        }
    }
}
