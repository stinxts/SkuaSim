using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Collector 1.9 (schema 7): the class bench data of PLAN §3.2 item 2 (tracks C2 and C3). Everything held here is RAM only
/// and names no player: class category per class name, the gear-change gate of stat snapshots, the own aura timeline
/// (own auras by caster kind, own auras on monsters), fights per target and 10-s damage windows, and the per-actRef
/// interval context. Called under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    /// <summary>Sample category: the player's own "equipItem" of the weapon slot (no real weapon sample existed before 1.9).</summary>
    public const string OwnWeaponEquipCategory = "equipItem_weapon_self";

    /// <summary>Sample category: the first "stu" after an own equip (to confirm that a full stu with wDPS follows a swap).</summary>
    public const string StuAfterEquipCategory = "stu_after_equip";

    // ---- class category (updateClass.sClassCat) ----
    private readonly Dictionary<string, string> _classCategoryByName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Own updateClass only (uid = own entity ID; the server also sends other players' updateClass).</summary>
    private void RecordClassCategoryLocked(JObject dataObj, string? className)
    {
        var uid = ParseInt(dataObj["uid"]);
        var cat = dataObj["sClassCat"]?.ToString()?.Trim();
        if (uid <= 0 || _selfPlayerEntityId <= 0 || uid != _selfPlayerEntityId || !ClassCategories.IsKnown(cat))
            return;
        var name = !string.IsNullOrWhiteSpace(className) ? className.Trim() : _currentClassName;
        if (string.IsNullOrWhiteSpace(name))
            return;
        _classCategoryByName[name] = cat!;
        GetOrCreateClassDelta(name).ClassCategory = cat!;
    }

    private string CategoryOfClass(CapturedClassProfile cls) =>
        _classCategoryByName.TryGetValue(cls.Name, out var cat) ? cat : cls.ClassCategory ?? string.Empty;

    // ---- gear-change gate: stats / AP / gear signature only from a stat packet that follows the change ----
    // Open at login: the merged stu state starts empty (cleared with the character), so nothing stale can be snapshotted.
    // After an own equip two things must refresh: a stu with every core stat (the server's answer) and Skua's gear
    // context (signature / weapon, read ~350 ms after the equip). A stu that comes first is held until the context.
    private bool _awaitingStatPacket;
    private bool _awaitingGearContext;
    private bool _statSnapshotHeld;
    private bool _stuAfterEquipSamplePending;
    private long _hasteUpdates;

    /// <summary>How many stat snapshots were skipped this session by the gate or the class-sync guard.</summary>
    public long SessionStatSnapshotsGated { get; private set; }

    private static bool IsStatGearSlot(string slot) =>
        slot.Equals("Weapon", StringComparison.OrdinalIgnoreCase) || slot.Equals("ar", StringComparison.OrdinalIgnoreCase) ||
        slot.Equals("he", StringComparison.OrdinalIgnoreCase) || slot.Equals("ba", StringComparison.OrdinalIgnoreCase);

    /// <summary>An own equip of a stat slot: the stats in RAM and the gear signature are the old ones until both refresh.</summary>
    private void NoteOwnGearEquipLocked(string slot, JObject dataObj)
    {
        if (!IsStatGearSlot(slot))
            return;
        _awaitingStatPacket = true;
        _awaitingGearContext = true;
        _wDps = null;
        _selfMaxHp = 0; // the HP max may change with the gear: unknown until it is sent or read again
        _stuAfterEquipSamplePending = true;
        if (slot.Equals("Weapon", StringComparison.OrdinalIgnoreCase))
            SchemaSampler.TryCapture(OwnWeaponEquipCategory, "equipItem", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);
    }

    /// <summary>
    /// The gear signature / weapon from Skua changed. After an own equip that is the expected refresh; without one (an
    /// enhancement, a missed packet) the stats in RAM may predate it, so the gate waits for the next stat packet. A stu
    /// held while the context was awaited is recorded now, with the refreshed gear.
    /// </summary>
    private void NoteGearContextLocked(bool changed)
    {
        // Nothing in RAM yet (login): nothing can be stale.
        if (changed && !_awaitingGearContext && _sta.Count > 0)
            _awaitingStatPacket = true;
        _awaitingGearContext = false;
        if (_statSnapshotHeld)
        {
            _statSnapshotHeld = false;
            if (!_awaitingStatPacket)
                TryRecordStatSnapshotLocked();
        }
    }

    /// <summary>True when a snapshot may be recorded; counts the skip on the class otherwise.</summary>
    private bool StatSnapshotAllowed(CapturedClassProfile cls, int level, StatExtras? extras)
    {
        if (_awaitingStatPacket)
        {
            cls.StatSnapshotsGatedAfterGearChange++;
            SessionStatSnapshotsGated++;
            return false;
        }
        if (_awaitingGearContext)
        {
            // Only the stu path can be held (its values stay in RAM); Skua's live stats are read again with the context.
            if (extras != null)
                _statSnapshotHeld = true;
            return false;
        }
        if (ClassCategories.Contradicts(CategoryOfClass(cls), extras?.BaseStats, level))
        {
            cls.StatSnapshotsRejectedClassSync++;
            SessionStatSnapshotsGated++;
            return false;
        }
        return true;
    }

    // ---- own aura timeline (C2) ----
    private sealed class OwnAuraEntry
    {
        public string Name = string.Empty;
        public string Kind = string.Empty;
        public int Stacks = 1;
        public DateTime Start;
        public DateTime? End;
        public string ClassName = string.Empty;

        /// <summary>Schema 11: the sampler phase its current segment is filed under (null: the totals).</summary>
        public string? Route;

        /// <summary>Schema 11: cast by another player, decided from the outer cInf first (<see cref="IsForeignCaster"/>).</summary>
        public bool Foreign;
    }

    private sealed class MonsterAuraEntry
    {
        public string Name = string.Empty;
        public DateTime? End;
        public long Ticks; // own DoT ticks while it was the only own aura there
    }

    private readonly List<OwnAuraEntry> _ownAuras = new();
    private readonly Dictionary<int, List<MonsterAuraEntry>> _monsterOwnAuras = new();
    private const int MaxTrackedAuras = 64;
    private static readonly TimeSpan AuraExpiryGrace = TimeSpan.FromSeconds(1);

    private string CasterKind(JObject aura, string? outerCaster)
    {
        var casterId = aura["casterId"];
        if (casterId != null && _selfPlayerEntityId > 0 && ParseInt(casterId, -1) == _selfPlayerEntityId)
            return AuraCasterKinds.Self;
        var type = aura["casterType"]?.Type == JTokenType.String ? aura["casterType"]!.ToString() : string.Empty;
        if (type == "m")
            return AuraCasterKinds.Monster;
        if (type == "p" && casterId != null)
            return AuraCasterKinds.Ally;
        if (!string.IsNullOrWhiteSpace(outerCaster))
        {
            if (IsSelfEntityRef(outerCaster))
                return AuraCasterKinds.Self;
            if (outerCaster.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
                return AuraCasterKinds.Monster;
            if (outerCaster.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
                return AuraCasterKinds.Ally;
        }
        return AuraCasterKinds.Unknown;
    }

    /// <summary>
    /// One aura command (a <c>ct.a[]</c> entry or a top-level packet): <c>aura+</c>/<c>aura++</c>/<c>aura+p</c> apply,
    /// <c>aura=</c> sets stacks, <c>aura-</c> removes (shapes <c>aura{nam}</c> and <c>auras[{nam}]</c>). Real samples:
    /// "ct_aura_player", "ct_aura_monster", "proto_aura-", "skeleton_aura+p".
    /// </summary>
    private void TrackAuraCommandLocked(JObject act, DateTime now, bool settling = false)
    {
        var cmd = act["cmd"]?.ToString() ?? string.Empty;
        if (!cmd.StartsWith("aura", StringComparison.OrdinalIgnoreCase))
            return;
        // v10 (G5): an own passive set (aura+p) arrives around a class change, 2-6 ms from updateClass but not always after
        // it (real samples: the passives of one class were filed under the previous one 3 times). Like the combat-world path,
        // wait until the class is confirmed and file it under the class worn then.
        if (!settling && cmd == "aura+p" && SplitEntityRefs(act["tInf"]?.ToString()).Any(IsSelfEntityRef))
        {
            if (_heldOwnPassives.Count < 4)
                _heldOwnPassives.Add((act, now));
            return;
        }
        var auras = new List<JObject>();
        if (act["auras"] is JArray arr)
            auras.AddRange(arr.OfType<JObject>());
        if (act["aura"] is JObject single)
            auras.Add(single);
        if (auras.Count == 0)
            return;
        var outerCaster = act["cInf"]?.ToString();
        foreach (var target in SplitEntityRefs(act["tInf"]?.ToString()))
        {
            var onSelf = IsSelfEntityRef(target);
            int monMapId = 0;
            var onMonster = target.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && int.TryParse(target.AsSpan(2), out monMapId);
            if (!onSelf && !onMonster)
                continue;
            foreach (var aura in auras)
            {
                var name = aura["nam"]?.ToString()?.Trim();
                if (string.IsNullOrEmpty(name) || name.Length > 80)
                    continue;
                if (cmd == "aura-")
                {
                    if (onSelf) NoteOwnAuraEventLocked('-', name, null, now);
                    if (onSelf) RemoveOwnAuraLocked(name, now);
                    else RemoveMonsterAuraLocked(monMapId, name);
                    continue;
                }
                int? stk = aura["stk"] is { Type: JTokenType.Integer or JTokenType.Float } s ? (int)Math.Round(s.Value<double>()) : null;
                if (cmd == "aura=")
                {
                    if (onSelf && stk is > 0)
                        NoteOwnAuraEventLocked('=', name, stk, now);
                    if (onSelf && stk is > 0)
                        foreach (var e in _ownAuras.Where(e => e.Name == name))
                            SetStacksLocked(e, stk.Value);
                    continue;
                }
                var dur = ParseDoubleSafe(aura["dur"], 0);
                var passive = ParseBool(aura["passive"]);
                DateTime? end = dur > 0 && !passive ? now.AddMilliseconds(dur * 1000) : null;
                var kind = CasterKind(aura, outerCaster);
                if (onSelf)
                {
                    NoteOwnAuraEventLocked('+', name, stk, now);
                    ApplyOwnAuraLocked(name, kind, stk, end, dur, now, IsForeignCaster(outerCaster, kind));
                }
                else if (kind == AuraCasterKinds.Self)
                    ApplyMonsterAuraLocked(monMapId, name, end);
                else if (IsForeignCaster(outerCaster, kind))
                    ApplyForeignMonsterAuraLocked(monMapId, name, end, now);
            }
        }
    }

    private readonly List<(JObject Act, DateTime At)> _heldOwnPassives = new();

    /// <summary>Files the held own passive auras once the class is settled (<see cref="ClassPacketHoldMs"/> after they came).</summary>
    private void SettleHeldOwnPassivesLocked(DateTime now)
    {
        if (_heldOwnPassives.Count == 0 || IsClassSyncPending())
            return;
        foreach (var held in _heldOwnPassives.ToList())
        {
            if (Math.Abs((now - held.At).TotalMilliseconds) < ClassPacketHoldMs)
                continue;
            _heldOwnPassives.Remove(held);
            if (!string.IsNullOrWhiteSpace(_currentClassName))
                TrackAuraCommandLocked(held.Act, held.At, settling: true);
        }
    }

    /// <summary>The own aura's record in the profile of <paramref name="route"/> (schema 11: a sampler phase, or null for the totals).</summary>
    private CapturedOwnAuraStat? OwnAuraTimelineFor(string className, string key, string? route)
    {
        if (string.IsNullOrWhiteSpace(className))
            return null;
        var cls = ProfileForRoute(route, className);
        cls.OwnAuras ??= new Dictionary<string, CapturedOwnAuraStat>(StringComparer.Ordinal);
        if (!cls.OwnAuras.TryGetValue(key, out var stat))
        {
            if (cls.OwnAuras.Count >= CapturedClassProfile.MaxOwnAuraKeys)
                return null;
            cls.OwnAuras[key] = stat = new CapturedOwnAuraStat();
        }
        return stat;
    }

    private void ApplyOwnAuraLocked(string name, string kind, int? stk, DateTime? end, double dur, DateTime now, bool foreign)
    {
        PurgeExpiredAurasLocked(now);
        var entry = _ownAuras.FirstOrDefault(e => e.Name == name && e.Kind == kind);
        var className = IsClassSyncPending() ? string.Empty : _currentClassName;
        if (entry == null)
        {
            if (_ownAuras.Count >= MaxTrackedAuras)
                return;
            entry = new OwnAuraEntry { Name = name, Kind = kind, Start = now, ClassName = className, Route = CurrentSamplerRouteLocked(PacketTimeUtc) };
            _ownAuras.Add(entry);
            if (OwnAuraTimelineFor(className, name + "@" + kind, entry.Route) is { } stat)
                stat.Applied++;
        }
        entry.End = end;
        entry.Foreign = foreign;
        if (stk is > 0)
            entry.Stacks = stk.Value;
        if (OwnAuraTimelineFor(entry.ClassName, name + "@" + kind, entry.Route) is { } t)
        {
            t.MaxDurationSent = Math.Max(t.MaxDurationSent, dur);
            t.MaxStacks = Math.Max(t.MaxStacks, entry.Stacks);
        }
    }

    private void SetStacksLocked(OwnAuraEntry e, int stacks)
    {
        e.Stacks = stacks;
        if (OwnAuraTimelineFor(e.ClassName, e.Name + "@" + e.Kind, e.Route) is { } t)
            t.MaxStacks = Math.Max(t.MaxStacks, stacks);
    }

    private void EndOwnAuraLocked(OwnAuraEntry e, DateTime at)
    {
        _ownAuras.Remove(e);
        if (OwnAuraTimelineFor(e.ClassName, e.Name + "@" + e.Kind, e.Route) is { } t)
        {
            t.Ended++;
            t.ActiveMsSum += Math.Max(0, (long)(at - e.Start).TotalMilliseconds);
        }
    }

    /// <summary>
    /// <c>aura-</c> names no caster: with the same aura from several casters the one due to end first is removed (the
    /// server removes an aura when its time is up, so that is the likeliest).
    /// </summary>
    private void RemoveOwnAuraLocked(string name, DateTime now)
    {
        var entry = _ownAuras.Where(e => e.Name == name).OrderBy(e => e.End ?? DateTime.MaxValue).FirstOrDefault();
        if (entry != null)
            EndOwnAuraLocked(entry, now);
    }

    private void ClearOwnAurasLocked(DateTime now)
    {
        foreach (var e in _ownAuras.ToList())
            EndOwnAuraLocked(e, now);
    }

    private void PurgeExpiredAurasLocked(DateTime now)
    {
        foreach (var e in _ownAuras.Where(e => e.End.HasValue && now > e.End.Value + AuraExpiryGrace).ToList())
            EndOwnAuraLocked(e, e.End!.Value);
        foreach (var list in _monsterOwnAuras.Values)
            list.RemoveAll(e => e.End.HasValue && now > e.End.Value + AuraExpiryGrace);
        foreach (var list in _monsterForeignAuras.Values)
            list.RemoveAll(e => e.End.HasValue && now > e.End.Value + AuraExpiryGrace);
    }

    private void ApplyMonsterAuraLocked(int monMapId, string name, DateTime? end)
    {
        if (!_monsterOwnAuras.TryGetValue(monMapId, out var list))
        {
            if (_monsterOwnAuras.Count >= 256)
                return;
            _monsterOwnAuras[monMapId] = list = new List<MonsterAuraEntry>();
        }
        var entry = list.FirstOrDefault(e => e.Name == name);
        if (entry == null)
        {
            if (list.Count >= 16)
                return;
            list.Add(entry = new MonsterAuraEntry { Name = name });
        }
        entry.End = end;
    }

    /// <summary>
    /// <c>aura-</c> names no caster. Schema 11: with the name both among the own and another player's auras on the monster,
    /// the one due to end first goes (the server removes an aura when its time is up); else the one there is.
    /// </summary>
    private void RemoveMonsterAuraLocked(int monMapId, string name)
    {
        var own = _monsterOwnAuras.TryGetValue(monMapId, out var list) ? list.FirstOrDefault(e => e.Name == name) : null;
        var foreign = _monsterForeignAuras.TryGetValue(monMapId, out var others) ? others.FirstOrDefault(e => e.Name == name) : null;
        if (own != null && foreign != null && (foreign.End ?? DateTime.MaxValue) < (own.End ?? DateTime.MaxValue))
            own = null;
        if (own != null)
            list!.RemoveAll(e => e.Name == name);
        else if (foreign != null)
            others!.RemoveAll(e => e.Name == name);
    }

    /// <summary>The own aura signature now (see <see cref="OwnAuraSignatures"/>).</summary>
    private string OwnAuraSignatureLocked(DateTime now)
    {
        PurgeExpiredAurasLocked(now);
        if (_ownAuras.Count == 0)
            return OwnAuraSignatures.None;
        var parts = _ownAuras
            .Select(e => e.Name + "@" + e.Kind + (e.Stacks > 1 ? "×" + e.Stacks.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();
        var shown = parts.Take(OwnAuraSignatures.MaxAurasPerSignature).ToList();
        if (parts.Count > shown.Count)
            shown.Add("+" + (parts.Count - shown.Count).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return string.Join(" + ", shown);
    }

    /// <summary>The own DoT tick key for a monster: the single own aura on it, else ambiguous / none.</summary>
    private string DotAttributionLocked(int monMapId, DateTime now)
    {
        PurgeExpiredAurasLocked(now);
        if (!_monsterOwnAuras.TryGetValue(monMapId, out var list) || list.Count == 0)
            return DotAttribution.NoAura;
        return list.Count == 1 ? list[0].Name : DotAttribution.Ambiguous;
    }

    /// <summary>Aura commands of a ct packet, after the packet's results were filed with the auras active before it.</summary>
    private void TrackAurasFromCombatTickLocked(JObject dataObj)
    {
        if (dataObj["a"] is not JArray a)
            return;
        var now = CombatClockUtc();
        foreach (var act in a.OfType<JObject>())
            TrackAuraCommandLocked(act, now);
    }

    // ---- fights per target and 10-s damage windows (C3) ----
    private sealed class FightState
    {
        public DateTime First;
        public DateTime Last;
        public long Damage;
        public string ClassName = string.Empty;

        /// <summary>Schema 11: another player acted on the target during this fight (counted once).</summary>
        public bool ForeignActed;
    }

    private readonly Dictionary<int, FightState> _fights = new();
    private readonly List<(int MonMapId, DateTime At)> _endedFights = new();
    private static readonly TimeSpan FightIdleLimit = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DamageWindow = TimeSpan.FromSeconds(10);
    private DateTime? _windowStart;
    private long _windowDamage, _windowResults;
    private string _windowClass = string.Empty;

    /// <summary>An own result (landed or avoided) or own DoT tick on a monster.</summary>
    private void NoteOwnResultOnMonsterLocked(CapturedClassProfile cls, int monMapId, long damage, DateTime now)
    {
        if (!_fights.TryGetValue(monMapId, out var fight) ||
            !string.Equals(fight.ClassName, cls.Name, StringComparison.OrdinalIgnoreCase) ||
            now - fight.Last > FightIdleLimit)
        {
            if (fight != null)
                AbandonFightLocked(fight);
            if (!_fights.ContainsKey(monMapId) && _fights.Count >= 256)
                return;
            _fights[monMapId] = fight = new FightState { First = now, ClassName = cls.Name };
        }
        fight.Last = now;
        fight.Damage += Math.Max(0, damage);

        // Damage windows chain while results keep coming; a whole empty window ends the chain (idle is never a window).
        if (_windowStart == null || !string.Equals(_windowClass, cls.Name, StringComparison.OrdinalIgnoreCase) || now < _windowStart)
        {
            StartWindow(cls.Name, now);
        }
        else if (now >= _windowStart.Value + DamageWindow)
        {
            if (now < _windowStart.Value + DamageWindow + DamageWindow)
            {
                FightsFor(cls)?.RecordWindow(_windowDamage, _windowResults);
                FightsForProfile(cls)?.RecordWindow(_windowDamage, _windowResults);
                StartWindow(cls.Name, _windowStart.Value + DamageWindow);
            }
            else
            {
                StartWindow(cls.Name, now);
            }
        }
        _windowDamage += Math.Max(0, damage);
        _windowResults++;
    }

    private void StartWindow(string className, DateTime start)
    {
        _windowStart = start;
        _windowClass = className;
        _windowDamage = 0;
        _windowResults = 0;
    }

    private static CapturedFightStats FightsFor(CapturedClassProfile cls) => cls.SkillCombat.Fights ??= new CapturedFightStats();

    private CapturedFightStats? FightsForProfile(CapturedClassProfile cls) =>
        SkillProfileFor(cls) is { } profile ? profile.Fights ??= new CapturedFightStats() : null;

    /// <summary>The bucket of the level, rank, gear and weapon worn now; null while the level is unknown.</summary>
    private CapturedSkillCombat? SkillProfileFor(CapturedClassProfile cls)
    {
        if (_currentLevel <= 0)
            return null;
        var key = ClassProfileKeys.SkillKey(_currentLevel, CurrentClassRank(), CurrentEnhancementSignature(), _weaponItemId);
        if (!cls.SkillCombatByProfile.TryGetValue(key, out var profile))
            cls.SkillCombatByProfile[key] = profile = new CapturedSkillCombat();
        return profile;
    }

    private void AbandonFightLocked(FightState fight)
    {
        if (!string.IsNullOrWhiteSpace(fight.ClassName))
            FightsFor(GetOrCreateClassDelta(fight.ClassName)).Abandoned++;
    }

    /// <summary>A monster died: its fight is closed after the packet's own results are in (see <see cref="CloseEndedFightsLocked"/>).</summary>
    private void NoteMonsterDeathForFightLocked(int monMapId, DateTime at)
    {
        _endedFights.Add((monMapId, at));
        _monsterOwnAuras.Remove(monMapId);
        _monsterForeignAuras.Remove(monMapId);
    }

    private void CloseEndedFightsLocked()
    {
        foreach (var (monMapId, at) in _endedFights)
        {
            NoteBenchDeathLocked(monMapId, at);
            if (!_fights.Remove(monMapId, out var fight))
                continue;
            if (IsClassSyncPending() || !string.Equals(fight.ClassName, _currentClassName, StringComparison.OrdinalIgnoreCase) ||
                at - fight.Last > FightIdleLimit)
            {
                AbandonFightLocked(fight);
                continue;
            }
            var cls = GetOrCreateClassDelta(fight.ClassName);
            var ms = Math.Max(0, (long)(at - fight.First).TotalMilliseconds);
            var hpMax = _mapMonsters.TryGetValue(monMapId, out var st) ? st.MaxHP : 0;
            FightsFor(cls).RecordFight(ms, fight.Damage, hpMax);
            FightsForProfile(cls)?.RecordFight(ms, fight.Damage, hpMax);
            BenchRoomFor(cls, monMapId, out _)?.Fights.RecordFight(ms, fight.Damage, hpMax);
        }
        _endedFights.Clear();
    }

    /// <summary>Map change: monsters and their auras are gone; open fights are abandoned, the window chain ends.</summary>
    private void ResetBenchRoomStateLocked()
    {
        _pingPending.Clear();
        foreach (var fight in _fights.Values)
            AbandonFightLocked(fight);
        _fights.Clear();
        _endedFights.Clear();
        _monsterOwnAuras.Clear();
        _monsterForeignAuras.Clear();
        _benchLives.Clear();
        _benchLastUse.Clear();
        _windowStart = null;
    }

    // ---- per-actRef interval context ----
    private readonly Dictionary<string, (string Target, long HasteUpdates)> _lastUseContext = new(StringComparer.Ordinal);

    private void RecordIntervalSplitLocked(CapturedSkillUseStats aggregate, string actRef, string target, long ms, bool hadPrevious)
    {
        if (actRef.StartsWith('p'))
            return;
        if (hadPrevious && _lastUseContext.TryGetValue(actRef, out var prev))
        {
            var targetChanged = !string.Equals(prev.Target, target, StringComparison.OrdinalIgnoreCase);
            var hasteChanged = prev.HasteUpdates != _hasteUpdates;
            aggregate.RecordIntervalSplit(CapturedSkillUseStats.IntervalSplits.For(targetChanged, hasteChanged), ms);
        }
        _lastUseContext[actRef] = (target, _hasteUpdates);
    }

    private double? CurrentCritChance() => _sta.TryGetValue("$tcr", out var v) && double.IsFinite(v) ? v : null;

    /// <summary>Login / account change: every bench state of the previous character goes.</summary>
    private void ResetBenchCharacterStateLocked()
    {
        _awaitingStatPacket = false;
        _statSnapshotHeld = false;
        _awaitingGearContext = false;
        _ownAuras.Clear();
        _lastUseContext.Clear();
        ResetBenchRoomStateLocked();
    }
}
