using Newtonsoft.Json.Linq;
using Skua.Core.Models.Players;
using Skua.Core.Models.Skills;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

public sealed partial class PacketCollectorEngine
{
    // Strictly ephemeral in-memory player state (NEVER persisted to GameDatabase / disk).
    private int _selfPlayerEntityId;
    private string _selfUsername = string.Empty;
    private string _currentClassName = string.Empty;
    private int _currentLevel;
    private int _currentMaxHealth;
    private int _weaponEnhPattern;
    private int _weaponEnhLevel;
    private int _weaponProcId;
    private int _classEnhPattern;
    private int _classEnhLevel;
    private int _helmEnhPattern;
    private int _helmEnhLevel;
    private int _capeEnhPattern;
    private int _capeEnhLevel;
    private bool _classSyncPending;
    private DateTime _classSyncPendingSinceUtc = DateTime.MinValue;

    private bool IsClassSyncPending()
    {
        if (!_classSyncPending)
            return false;
        // Safety auto-clear after 2s so a missed updateClass packet never stalls collection
        if ((PacketTimeUtc - _classSyncPendingSinceUtc).TotalSeconds > 2.0)
        {
            _classSyncPending = false;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Updates ephemeral combat context so outgoing/incoming combat events, stat updates,
    /// and skill definitions can be attributed anonymously to the active class and enhancement setup.
    /// Player IDs and names are NEVER written to the database.
    /// </summary>
    public void SetPlayerCombatContext(
        int? selfEntityId,
        string? className,
        int level,
        int maxHealth = 0,
        int weaponEnhPattern = 0,
        int weaponEnhLevel = 0,
        int classEnhPattern = 0,
        int classEnhLevel = 0,
        int helmEnhPattern = 0,
        int helmEnhLevel = 0,
        int capeEnhPattern = 0,
        int capeEnhLevel = 0,
        string? selfUsername = null,
        int weaponProcId = 0,
        int? weaponItemId = null,
        string? weaponType = null)
    {
        lock (_sync)
        {
            if (selfEntityId is > 0)
                _selfPlayerEntityId = selfEntityId.Value;
            if (!string.IsNullOrWhiteSpace(selfUsername))
            {
                var user = selfUsername.Trim();
                // Another account logged in on this client: the level/class/CP still held belong to the previous one.
                if (!string.IsNullOrEmpty(_selfUsername) && !string.Equals(_selfUsername, user, StringComparison.OrdinalIgnoreCase))
                    ResetCharacterContextLocked();
                _selfUsername = user;
            }
            if (!string.IsNullOrWhiteSpace(className))
            {
                var trimmed = className.Trim();
                if (!string.Equals(_currentClassName, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    _lastSelfHp = -1;
                    ResetManaSeriesLocked();
                }
                _currentClassName = trimmed;
                _classSyncPending = false;
            }
            if (level > 0 && !_clientLevelFaked) // see ReceiveExtensionPacket: a script can make the client show level 100
                _currentLevel = Math.Clamp(level, 1, 100);
            if (maxHealth > 0)
                _currentMaxHealth = _selfMaxHp = maxHealth;

            var signatureBefore = CurrentEnhancementSignature();
            var weaponBefore = _weaponItemId;
            _weaponEnhPattern = Math.Max(0, weaponEnhPattern);
            _weaponEnhLevel = Math.Max(0, weaponEnhLevel);
            _weaponProcId = Math.Max(0, weaponProcId);
            _classEnhPattern = Math.Max(0, classEnhPattern);
            _classEnhLevel = Math.Max(0, classEnhLevel);
            _helmEnhPattern = Math.Max(0, helmEnhPattern);
            _helmEnhLevel = Math.Max(0, helmEnhLevel);
            _capeEnhPattern = Math.Max(0, capeEnhPattern);
            _capeEnhLevel = Math.Max(0, capeEnhLevel);
            // v6: null leaves the weapon as is; a value (0 = none) replaces it.
            if (weaponItemId.HasValue)
            {
                _weaponItemId = Math.Max(0, weaponItemId.Value);
                _weaponType = weaponType?.Trim() ?? string.Empty;
            }
            NoteGearContextLocked(!string.Equals(signatureBefore, CurrentEnhancementSignature(), StringComparison.Ordinal) ||
                                  weaponBefore != _weaponItemId);
        }
    }

    /// <summary>
    /// Records live anonymized class skills, primary/secondary stats, and pure-set enhancement
    /// observations directly from Skua's in-game state without saving any personal identifiers.
    /// Returns false, and records nothing, when the class changed around the read (see <see cref="IsStaleLiveReadLocked"/>):
    /// the caller reads again.
    /// </summary>
    public bool RecordLivePlayerState(
        int? selfEntityId,
        string? className,
        int level,
        int maxHealth,
        PlayerStats? stats,
        IEnumerable<SkillInfo>? skills,
        int weaponEnhPattern = 0,
        int weaponEnhLevel = 0,
        int classEnhPattern = 0,
        int classEnhLevel = 0,
        int helmEnhPattern = 0,
        int helmEnhLevel = 0,
        int capeEnhPattern = 0,
        int capeEnhLevel = 0,
        string? selfUsername = null,
        int weaponProcId = 0,
        int? weaponItemId = null,
        string? weaponType = null,
        DateTime? readStartedUtc = null)
    {
        lock (_sync)
        {
            if (readStartedUtc is { } started && IsStaleLiveReadLocked(className, started))
                return false;
        }

        SetPlayerCombatContext(
            selfEntityId, className, level, maxHealth,
            weaponEnhPattern, weaponEnhLevel,
            classEnhPattern, classEnhLevel,
            helmEnhPattern, helmEnhLevel,
            capeEnhPattern, capeEnhLevel,
            selfUsername, weaponProcId, weaponItemId, weaponType);

        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(_currentClassName))
                return true;

            var cls = GetOrCreateClassDelta(_currentClassName);
            var now = PacketTimeUtc;
            cls.LastSeenUtc = now;

            if (skills != null)
            {
                var capturedSkills = new List<CapturedClassSkill>();
                var slot = 0;
                foreach (var s in skills)
                {
                    if (s == null)
                    {
                        slot++;
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(s.Name))
                    {
                        capturedSkills.Add(BuildSkillModel(
                            slot,
                            s.ActID,
                            s.ID,
                            s.Name,
                            s.Description,
                            s.Icon,
                            s.Type,
                            s.Damage,
                            s.Cooldown,
                            s.MP,
                            s.Range,
                            s.MinTargets,
                            s.MaxTargets,
                            s.Auto));
                    }
                    slot++;
                }

                if (capturedSkills.Count > 0)
                {
                    // Skua's SkillInfo has no ref/dsrc/tgt/fx/forceResult: keep those from the last sAct packet.
                    // v7: Skua reports every range as 20000 (infiniteRange); the sAct range is kept (RAM copy after a flush).
                    CapturedClassSkill.CarryPacketFields(capturedSkills,
                        cls.Skills is { Count: > 0 } ? cls.Skills : _lastSActSkills.GetValueOrDefault(cls.Name));
                    cls.Skills = capturedSkills;
                }
            }

            if (stats != null && _currentLevel > 0)
            {
                RecordStatSnapshotDelta(
                    cls,
                    _currentLevel,
                    _currentMaxHealth,
                    stats.Strength,
                    stats.Intellect,
                    stats.Endurance,
                    stats.Dexterity,
                    stats.Wisdom,
                    stats.Luck,
                    stats.AttackPower,
                    stats.SpellPower,
                    stats.Haste,
                    stats.CriticalChance,
                    stats.CriticalMultiplier,
                    stats.EvasionChance);
            }
            return true;
        }
    }

    // When the last own class packet (updateClass, equipItem "ar", sAct) arrived.
    private DateTime _lastClassPacketUtc = DateTime.MinValue;
    private const double ClassChangeSettleMs = 2000;

    /// <summary>
    /// A live read takes many calls into the client and then waits in the queue, so a class change can overtake it: it would
    /// put the previous class's name back, and the new class's skills and fights would be filed under that name. The client
    /// also shows the old class until equipItem, which comes after updateClass (real samples: 127 ms later). So a read is stale
    /// when a class packet came after it started, or when it names another class than the packets just did.
    /// </summary>
    private bool IsStaleLiveReadLocked(string? className, DateTime readStartedUtc)
    {
        if (_lastClassPacketUtc >= readStartedUtc)
            return true;
        return !string.IsNullOrWhiteSpace(className) && !string.IsNullOrEmpty(_currentClassName) &&
               !string.Equals(className.Trim(), _currentClassName, StringComparison.OrdinalIgnoreCase) &&
               (readStartedUtc - _lastClassPacketUtc).TotalMilliseconds < ClassChangeSettleMs;
    }

    internal void HandleUpdateClassPacket(JObject dataObj)
    {
        var uid = ParseInt(dataObj["uid"]);
        if (uid > 0 && _selfPlayerEntityId > 0 && uid != _selfPlayerEntityId)
            return;

        _lastClassPacketUtc = PacketTimeUtc;
        var className = dataObj["sClassName"]?.ToString()
                     ?? dataObj["strClassName"]?.ToString()
                     ?? dataObj["sClass"]?.ToString()
                     ?? dataObj["sName"]?.ToString();

        if (!string.IsNullOrWhiteSpace(className))
        {
            var trimmed = className.Trim();
            if (!string.Equals(_currentClassName, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                _currentClassName = trimmed;
                _lastSelfHp = -1;
                _currentClassCp = -1; // another class: its CP total comes with this packet
            }
            _classSyncPending = false;
        }

        // "iCP" is the class's total class points (verified samples: Rogue 195,441; Void Highlord 302,500 = rank 10).
        var classCp = ParseInt(dataObj["iCP"], -1);
        if (classCp >= 0)
            _currentClassCp = classCp;
        RecordClassCategoryLocked(dataObj, className);

        SchemaSampler.TryCapture("updateClass_sample", "updateClass", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);
    }

    // Total CP of the equipped class (RAM only; -1 = unknown) and a rank hint from the client (Skua CurrentClassRank).
    private int _currentClassCp = -1;
    private int _classRankHint;

    /// <summary>Class rank from the client (used only until a class CP total is known from "updateClass").</summary>
    public void SetClassRankHint(int rank)
    {
        lock (_sync)
            _classRankHint = rank is >= 1 and <= 10 ? rank : 0;
    }

    /// <summary>AQW class rank for a CP total: rank r needs (5·r·(r+1))² CP (900, 3,600 … 302,500 at rank 10).</summary>
    public static int ClassRankForCp(int classCp)
    {
        var rank = 1;
        while (rank < 10)
        {
            var root = 5 * (rank + 1) * (rank + 2);
            if (classCp < root * root)
                break;
            rank++;
        }
        return rank;
    }

    /// <summary>
    /// A (re)login on this client: forget the character level, class, class CP and rank hint (RAM only) so kills made
    /// before the new account's values arrive are not recorded with the previous account's level or rank. Each Skua
    /// client runs its own collector, so several accounts logged in at once never share this state; only an account
    /// switch on the same client can leave it stale. Called under <c>_sync</c>.
    /// </summary>
    private void ResetCharacterContextLocked()
    {
        _currentLevel = 0;
        _currentClassName = string.Empty;
        _currentClassCp = -1;
        _classRankHint = 0;
        _lastSelfHp = -1;
        ResetManaSeriesLocked();
        _selfIntState = -1;
        _selfMaxMana = 0;
        _selfMaxHp = 0;
        _lastRestRequestUtc = null;
        _sta.Clear();
        _tempSta = null;
        _wDps = null;
        ResetWorldCharacterLocked();
        _lastSkillUseUtc.Clear();
        _weaponItemId = 0;
        _weaponType = string.Empty;
        ResetBenchCharacterStateLocked();
        // Drops after a login never belong to the previous character's kills.
        FinalizeDueCreditedKillsLocked(PacketTimeUtc, all: true);
        _lastCreditedKill = null;
        CharacterContextResets++;
    }

    /// <summary>How many times this session the character context was reset by a (re)login.</summary>
    public int CharacterContextResets { get; private set; }

    private int CurrentClassRank() =>_currentClassCp >= 0 ? ClassRankForCp(_currentClassCp) : _classRankHint;

    internal void HandleEquipItemPacket(JObject dataObj)
    {
        var uid = ParseInt(dataObj["uid"]);
        if (uid > 0 && _selfPlayerEntityId > 0 && uid != _selfPlayerEntityId)
            return;

        var slot = dataObj["strES"]?.ToString() ?? dataObj["sES"]?.ToString() ?? string.Empty;
        var enhPat = ParseInt(dataObj["EnhPatternID"], -1);
        var enhLvl = ParseInt(dataObj["iLvl"], -1);
        var procId = ParseInt(dataObj["ProcID"], -1);
        // v7: only the player's own equip (real samples carry uid = own ID) closes the stat gate.
        if (uid > 0 && uid == _selfPlayerEntityId)
            NoteOwnGearEquipLocked(slot, dataObj);

        if (slot.Equals("ar", StringComparison.OrdinalIgnoreCase))
        {
            _lastClassPacketUtc = PacketTimeUtc;
            var name = dataObj["sName"]?.ToString() ?? dataObj["strName"]?.ToString();
            if (!string.IsNullOrWhiteSpace(name))
            {
                _currentClassName = name.Trim();
                _classSyncPending = false;
            }
            else
            {
                // Class swap started; pause class attribution briefly until updateClass / live snapshot provides the new class name
                _classSyncPending = true;
                _classSyncPendingSinceUtc = PacketTimeUtc;
            }
            _lastSelfHp = -1;
            if (enhPat >= 0) _classEnhPattern = enhPat;
            if (enhLvl > 0) _classEnhLevel = enhLvl;
        }
        else if (slot.Equals("Weapon", StringComparison.OrdinalIgnoreCase))
        {
            if (enhPat >= 0) _weaponEnhPattern = enhPat;
            if (enhLvl > 0) _weaponEnhLevel = enhLvl;
            if (procId >= 0) _weaponProcId = procId;
            // v6: the weapon's ItemID/sType only from this player's own packet (the server sends every room player's).
            var itemId = ParseInt(dataObj["ItemID"]);
            if (itemId > 0 && uid > 0 && uid == _selfPlayerEntityId)
            {
                _weaponItemId = itemId;
                _weaponType = dataObj["sType"]?.ToString() ?? string.Empty;
            }
        }
        else if (slot.Equals("he", StringComparison.OrdinalIgnoreCase))
        {
            if (enhPat >= 0) _helmEnhPattern = enhPat;
            if (enhLvl > 0) _helmEnhLevel = enhLvl;
        }
        else if (slot.Equals("ba", StringComparison.OrdinalIgnoreCase))
        {
            if (enhPat >= 0) _capeEnhPattern = enhPat;
            if (enhLvl > 0) _capeEnhLevel = enhLvl;
        }

        SchemaSampler.TryCapture("equipItem_sample", "equipItem", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);
    }

    // v7: the last sAct skill list per class (RAM only), so Skua's skill list keeps the real ranges after a flush.
    private readonly Dictionary<string, List<CapturedClassSkill>> _lastSActSkills = new(StringComparer.OrdinalIgnoreCase);

    internal void HandleSkillActionsPacket(JObject dataObj)
    {
        var actions = dataObj["actions"] as JObject;
        if (actions == null)
            return;

        lock (_sync)
        {
            _lastClassPacketUtc = PacketTimeUtc;
            var explicitClass = dataObj["sClass"]?.ToString();
            if (!string.IsNullOrWhiteSpace(explicitClass))
            {
                _currentClassName = explicitClass.Trim();
                _classSyncPending = false;
            }
            else if (IsClassSyncPending())
            {
                return;
            }

            var className = !string.IsNullOrWhiteSpace(explicitClass) ? explicitClass : _currentClassName;
            if (string.IsNullOrWhiteSpace(className))
                return;

            var cls = GetOrCreateClassDelta(className.Trim());
            cls.LastSeenUtc = PacketTimeUtc;

            if (actions["active"] is JArray activeArr && activeArr.Count > 0)
            {
                var skills = new List<CapturedClassSkill>(activeArr.Count);
                for (var i = 0; i < activeArr.Count; i++)
                {
                    if (activeArr[i] is not JObject so)
                        continue;

                    var nam = so["nam"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(nam))
                        continue;

                    skills.Add(BuildSkillModel(
                        slot: i,
                        actId: ParseInt(so["actID"]),
                        skillId: ParseInt(so["id"]),
                        name: nam,
                        description: so["desc"]?.ToString() ?? string.Empty,
                        icon: so["icon"]?.ToString() ?? string.Empty,
                        type: so["typ"]?.ToString() ?? string.Empty,
                        damage: ParseDoubleSafe(so["damage"], 1.0),
                        cooldownMs: ParseInt(so["cd"]),
                        mpCost: ParseInt(so["mp"]),
                        range: ParseInt(so["range"], 300),
                        minTargets: Math.Max(1, ParseInt(so["tgtMin"], 1)),
                        maxTargets: Math.Max(1, ParseInt(so["tgtMax"], 1)),
                        // Slot 0 without the key keeps the old assumption (automatic); real samples always carry it.
                        auto: ParseBool(so["auto"], fallback: i == 0)));
                    var skill = skills[^1];
                    skill.Ref = so["ref"]?.ToString() ?? string.Empty;
                    skill.DamageSource = so["dsrc"]?.ToString() ?? string.Empty;
                    skill.TargetType = so["tgt"]?.ToString() ?? string.Empty;
                    skill.Fx = so["fx"]?.ToString() ?? string.Empty;
                    skill.ForceResult = so["forceResult"]?.ToString() ?? string.Empty;
                }

                if (skills.Count > 0)
                {
                    if (_lastSActSkills.TryGetValue(cls.Name, out var previousSkills))
                        NoteCooldownChangesLocked(cls, previousSkills, skills);
                    cls.Skills = skills;
                    if (_lastSActSkills.Count < 512 || _lastSActSkills.ContainsKey(cls.Name))
                        _lastSActSkills[cls.Name] = skills.ToList();
                }
            }

            if (actions["passive"] is JArray passiveArr && passiveArr.Count > 0)
            {
                var passives = new List<CapturedClassPassive>(passiveArr.Count);
                for (var i = 0; i < passiveArr.Count; i++)
                {
                    if (passiveArr[i] is not JObject po)
                        continue;

                    var nam = po["nam"]?.ToString() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(nam))
                        continue;

                    passives.Add(new CapturedClassPassive
                    {
                        Name = nam,
                        Description = po["desc"]?.ToString() ?? string.Empty,
                        UnlockRank = i == 0 ? 4 : 10
                    });
                }

                if (passives.Count > 0)
                    cls.Passives = passives;
            }

            SchemaSampler.TryCapture("sAct_sample", "sAct", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);
        }
    }

    // Merged character stats from "stu" (RAM only). The server sends only the keys that changed (census: 289 key sets,
    // most of one or two keys such as "$cai" when an aura changes), so a snapshot reads this merged state, never one
    // packet alone: a partial packet once recorded every stat it did not carry as 0.
    private readonly Dictionary<string, double> _sta = new(StringComparer.Ordinal);
    private Dictionary<string, Dictionary<string, double>>? _tempSta;
    private int? _wDps;

    /// <summary>The totals a snapshot needs: the six primary stats, attack power and spell power.</summary>
    private static readonly string[] CoreStatKeys = { "$STR", "$INT", "$END", "$DEX", "$WIS", "$LCK", "$ap", "$sp" };

    /// <summary>Totals kept in their own snapshot fields; every other "$" key goes to <see cref="CapturedLevelStatSnapshot.Modifiers"/>.</summary>
    private static readonly HashSet<string> NamedStatKeys = new(StringComparer.Ordinal)
        { "$STR", "$INT", "$END", "$DEX", "$WIS", "$LCK", "$ap", "$sp", "$tha", "$tcr", "$scm", "$tdo", "$thi" };

    internal void HandleStatUpdatePacket(JObject dataObj)
    {
        if (dataObj["sta"] is not JObject sta)
            return;

        lock (_sync)
        {
            var uid = ParseInt(dataObj["uid"]);
            if (uid > 0 && _selfPlayerEntityId > 0 && uid != _selfPlayerEntityId)
                return;

            var carriesCore = false;
            foreach (var p in sta.Properties())
            {
                if (p.Name.Length < 2 || (p.Name[0] != '$' && p.Name[0] != '_') ||
                    p.Value.Type is not (JTokenType.Integer or JTokenType.Float))
                    continue;
                _sta[p.Name] = p.Value.Value<double>();
                if (Array.IndexOf(CoreStatKeys, p.Name) >= 0)
                    carriesCore = true;
            }
            if (dataObj["tempSta"] is JObject temp)
                _tempSta = temp.Properties().Where(s => s.Value is JObject).ToDictionary(
                    s => s.Name,
                    s => ((JObject)s.Value).Properties().Where(v => v.Value.Type is JTokenType.Integer or JTokenType.Float)
                        .ToDictionary(v => v.Name, v => v.Value.Value<double>(), StringComparer.Ordinal),
                    StringComparer.Ordinal);
            if (dataObj["wDPS"] is { Type: JTokenType.Integer or JTokenType.Float } wdps)
                _wDps = (int)Math.Round(wdps.Value<double>());
            // v7: a stat packet after a gear change that carries every core stat (the full stu, or the partial one with all
            // primaries + AP/SP): the stats in RAM are current again. wDPS stays unknown until a packet sends it.
            if (CoreStatKeys.All(k => sta[k] is { Type: JTokenType.Integer or JTokenType.Float }))
                _awaitingStatPacket = false;
            if (sta["$tha"] != null)
                _hasteUpdates++;
            if (_stuAfterEquipSamplePending)
            {
                _stuAfterEquipSamplePending = false;
                SchemaSampler.TryCapture(StuAfterEquipCategory, "stu", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);
            }

            // A snapshot when the primary stats / AP / SP changed (gear, level, class) and every one of them is known.
            if (!carriesCore)
                return;
            if (TryRecordStatSnapshotLocked())
                SchemaSampler.TryCapture("stu_sample", "stu", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);
        }
    }

    /// <summary>
    /// A stat snapshot from the merged stu state; false when a core stat, the class or the level is unknown (a snapshot
    /// held back by the gear-change gate counts as attempted: true).
    /// </summary>
    private bool TryRecordStatSnapshotLocked()
    {
        lock (_sync)
        {
            if (CoreStatKeys.Any(k => !_sta.ContainsKey(k)))
                return false;
            if (IsClassSyncPending() || string.IsNullOrWhiteSpace(_currentClassName) || _currentLevel <= 0)
                return false;

            int Stat(string key) => (int)Math.Round(_sta.GetValueOrDefault(key));
            double Total(string key, double fallback) => _sta.TryGetValue(key, out var v) ? v : fallback;
            var cls = GetOrCreateClassDelta(_currentClassName);
            RecordStatSnapshotDelta(
                cls,
                _currentLevel,
                _currentMaxHealth,
                str: Stat("$STR"),
                intl: Stat("$INT"),
                end: Stat("$END"),
                dex: Stat("$DEX"),
                wis: Stat("$WIS"),
                lck: Stat("$LCK"),
                ap: Stat("$ap"),
                sp: Stat("$sp"),
                haste: Total("$tha", 0),
                critChance: Total("$tcr", 0),
                critMult: Total("$scm", 1.5),
                evasionChance: Total("$tdo", 0),
                extras: CurrentStatExtras());
            return true;
        }
    }

    /// <summary>The v5 snapshot fields from the merged stu state (fresh copies: the snapshot must not share the RAM state).</summary>
    private StatExtras CurrentStatExtras()
    {
        var modifiers = _sta.Where(p => p.Key[0] == '$' && !NamedStatKeys.Contains(p.Key))
            .ToDictionary(p => p.Key[1..], p => p.Value, StringComparer.Ordinal);
        var bases = _sta.Where(p => p.Key[0] == '_')
            .ToDictionary(p => p.Key[1..], p => (int)Math.Round(p.Value), StringComparer.Ordinal);
        return new StatExtras(
            _sta.TryGetValue("$thi", out var hit) ? hit : null,
            modifiers.Count > 0 ? modifiers : null,
            bases.Count > 0 ? bases : null,
            _tempSta?.ToDictionary(s => s.Key, s => new Dictionary<string, double>(s.Value, StringComparer.Ordinal), StringComparer.Ordinal),
            _wDps);
    }

    private sealed record StatExtras(
        double? HitChance,
        Dictionary<string, double>? Modifiers,
        Dictionary<string, int>? BaseStats,
        Dictionary<string, Dictionary<string, double>>? ItemStats,
        int? WeaponDps);

    internal void HandlePlayerCombatTick(JObject dataObj, HashSet<int> procsRecordedThisTick)
    {
        if (!CollectCombatDetails)
            return;

        lock (_sync)
        {
            if (IsClassSyncPending() ||
                (_selfPlayerEntityId <= 0 && string.IsNullOrWhiteSpace(_selfUsername)) ||
                string.IsNullOrWhiteSpace(_currentClassName))
            {
                ResetManaSeriesLocked();
                return;
            }

            var cls = GetOrCreateClassDelta(_currentClassName);
            NoteSamplerBoundaryResultsLocked(dataObj);
            var level = Math.Max(1, _currentLevel);
            var now = PacketTimeUtc;
            // The tick updates the class aggregate; what changed is also added to the level/rank/gear profile below.
            var combatBefore = cls.Combat.Clone();
            var sawExplicitHeal = false;
            var sawExplicitMonsterDmgToSelf = false;
            var sawSelfInflictedDmg = false;
            var hasSelfSarsaCast = false;
            var hasSaraInTick = dataObj["sara"] is JArray sArr && sArr.Count > 0;

            if (dataObj["a"] is JArray aArr)
            {
                foreach (var act in aArr.OfType<JObject>())
                    ProcessPlayerCombatEntry(act, null, 0, cls, level, now, procsRecordedThisTick, ref sawExplicitHeal, ref sawExplicitMonsterDmgToSelf, ref sawSelfInflictedDmg);
            }

            // Player skill action results under "sarsa"
            if (dataObj["sarsa"] is JArray sarsaArr)
            {
                foreach (var entry in sarsaArr.OfType<JObject>())
                {
                    var caster = entry["cInf"]?.ToString();
                    var outerActId = ParseInt(entry["actID"], 0);
                    if (!string.IsNullOrWhiteSpace(caster) && IsSelfEntityRef(caster))
                        hasSelfSarsaCast = true;
                    if (entry["a"] is JArray nested)
                    {
                        foreach (var act in nested.OfType<JObject>())
                            ProcessPlayerCombatEntry(act, caster, outerActId, cls, level, now, procsRecordedThisTick, ref sawExplicitHeal, ref sawExplicitMonsterDmgToSelf, ref sawSelfInflictedDmg);
                    }
                }
            }

            // Monster attacks, dodges, misses & DoT/HoT ticks under "sara" (actionResult entries)
            if (dataObj["sara"] is JArray saraArr)
            {
                foreach (var entry in saraArr.OfType<JObject>())
                {
                    var act = entry["actionResult"] as JObject ?? entry;
                    var outerCaster = entry["cInf"]?.ToString();
                    ProcessPlayerCombatEntry(act, outerCaster, 0, cls, level, now, procsRecordedThisTick, ref sawExplicitHeal, ref sawExplicitMonsterDmgToSelf, ref sawSelfInflictedDmg);
                }
            }

            RecordSkillCombat(dataObj, cls);
            RecordPairingFromCombatTick(dataObj, cls);
            RecordManaFromCombatTick(dataObj, cls);
            RecordVitalsFromCombatTick(dataObj, cls);

            // Fallback / complement using ct.p player HP deltas ONLY when explicit actions did not already cover the tick
            ProcessPlayerHpDeltasFromP(dataObj, cls, level, now, sawExplicitHeal, sawExplicitMonsterDmgToSelf, sawSelfInflictedDmg, hasSelfSarsaCast, hasSaraInTick);

            // Only with a known level: a profile keyed with a guessed level would mix gear tiers again.
            if (_currentLevel > 0)
            {
                var change = new CapturedPlayerCombatStats();
                change.AddChange(combatBefore, cls.Combat);
                if (!change.IsEmpty)
                {
                    var key = ClassProfileKeys.CombatKey(_currentLevel, CurrentClassRank(), CurrentEnhancementSignature());
                    if (!cls.CombatByProfile.TryGetValue(key, out var profile))
                        cls.CombatByProfile[key] = profile = new CapturedPlayerCombatStats();
                    profile.Add(change);
                }
            }
        }
    }

    /// <summary>Clock for the time between two uses of a skill; replaceable by tests.</summary>
    public Func<DateTime> CombatClockUtc
    {
        get => _combatClockUtc ?? (() => PacketTimeUtc);
        set => _combatClockUtc = value;
    }

    private Func<DateTime>? _combatClockUtc;

    // v6: the equipped weapon (RAM only) and the stats of items seen in item packets this session (game data, bounded).
    private int _weaponItemId;
    private string _weaponType = string.Empty;
    private readonly Dictionary<int, CapturedItem> _itemStatsSeen = new();
    private const int MaxItemStatsSeen = 50_000;

    /// <summary>Keeps an item packet's iRng/iDPS/iLvl/iRty/sType for the weapon context of skill buckets. Under <c>_sync</c>.</summary>
    private void RememberItemStats(CapturedItem item)
    {
        if (item.ItemRange == null && item.ItemDps == null && item.ItemLevel == null && item.ItemRarity == null)
            return;
        if (!_itemStatsSeen.ContainsKey(item.ID) && _itemStatsSeen.Count >= MaxItemStatsSeen)
            return;
        _itemStatsSeen[item.ID] = new CapturedItem
        {
            ID = item.ID,
            Category = item.Category,
            ItemRange = item.ItemRange,
            ItemDps = item.ItemDps,
            ItemLevel = item.ItemLevel,
            ItemRarity = item.ItemRarity
        };
    }

    // Last use of each actRef by the current class (RAM only), for the time between uses.
    private readonly Dictionary<string, DateTime> _lastSkillUseUtc = new(StringComparer.Ordinal);
    private string _lastSkillUseClass = string.Empty;

    /// <summary>
    /// v6 per-actRef buckets of the player's own results: every self-cast <c>sarsa</c> entry is one use of each actRef
    /// it carries and each of its <c>a[]</c> results is one result; self DoT/HoT ticks (<c>sara</c>, <c>typ</c> "d")
    /// go to their own buckets. The class aggregate gets counters only; the exact level/rank/gear bucket also keeps
    /// per-hit samples. Called under <c>_sync</c>.
    /// </summary>
    private void RecordSkillCombat(JObject dataObj, CapturedClassProfile cls)
    {
        CapturedSkillCombat? profile = null;
        var profileKey = string.Empty;
        if (_currentLevel > 0)
        {
            profileKey = ClassProfileKeys.SkillKey(_currentLevel, CurrentClassRank(), CurrentEnhancementSignature(), _weaponItemId);
            if (!cls.SkillCombatByProfile.TryGetValue(profileKey, out profile))
                cls.SkillCombatByProfile[profileKey] = profile = new CapturedSkillCombat();
            if (_weaponItemId > 0)
            {
                profile.Weapon ??= new CapturedWeaponContext { ItemID = _weaponItemId };
                _itemStatsSeen.TryGetValue(_weaponItemId, out var seen);
                profile.Weapon.MergeFrom(new CapturedWeaponContext
                {
                    ItemID = _weaponItemId,
                    Type = _weaponType.Length > 0 ? _weaponType : seen?.Category ?? string.Empty,
                    Range = seen?.ItemRange,
                    Dps = seen?.ItemDps,
                    Level = seen?.ItemLevel,
                    Rarity = seen?.ItemRarity
                });
            }
        }

        if (!string.Equals(_lastSkillUseClass, cls.Name, StringComparison.OrdinalIgnoreCase))
        {
            _lastSkillUseUtc.Clear();
            _lastUseContext.Clear();
            _lastSkillUseClass = cls.Name;
        }

        // v7: the context of this packet's results: own auras and crit chance before the packet's own aura changes.
        var benchNow = CombatClockUtc();
        var auraSignature = OwnAuraSignatureLocked(benchNow);
        var critChance = CurrentCritChance();

        if (dataObj["sarsa"] is JArray sarsaArr)
        {
            var now = benchNow;
            foreach (var entry in sarsaArr.OfType<JObject>())
            {
                var caster = entry["cInf"]?.ToString();
                if (string.IsNullOrWhiteSpace(caster) || !IsSelfEntityRef(caster) || entry["a"] is not JArray results)
                    continue;

                var usedRefs = new HashSet<string>(StringComparer.Ordinal);
                var monsterResults = new Dictionary<string, List<(int MonMapId, string Type, int Hp)>>(StringComparer.Ordinal);
                foreach (var result in results.OfType<JObject>())
                {
                    var actRef = result["actRef"]?.ToString();
                    if (string.IsNullOrWhiteSpace(actRef))
                        continue;
                    // A result naming another caster is not this player's.
                    var resultCaster = result["cInf"]?.ToString();
                    if (!string.IsNullOrWhiteSpace(resultCaster) && !IsSelfEntityRef(resultCaster))
                        continue;

                    var aggregate = cls.SkillCombat.GetOrAdd(actRef);
                    var perProfile = profile?.GetOrAdd(actRef);
                    var resultTarget = result["tInf"]?.ToString() ?? string.Empty;
                    if (usedRefs.Add(actRef))
                    {
                        aggregate.Uses++;
                        if (perProfile != null)
                            perProfile.Uses++;
                        long ms = -1;
                        var hadPrevious = _lastSkillUseUtc.TryGetValue(actRef, out var previous);
                        if (hadPrevious)
                        {
                            ms = (long)(now - previous).TotalMilliseconds;
                            aggregate.RecordInterval(ms);
                            perProfile?.RecordInterval(ms);
                        }
                        _lastSkillUseUtc[actRef] = now;
                        RecordIntervalSplitLocked(aggregate, actRef, resultTarget, ms, hadPrevious);
                    }

                    RecordSkillResult(aggregate, result, keepSamples: false);
                    if (perProfile != null)
                        RecordSkillResult(perProfile, result, keepSamples: true);

                    // v7: crit context of landed damage on monsters, and the fight / 10-s window of the target.
                    var resultType = (result["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
                    var resultHp = ParseInt(result["hp"]);
                    if (resultTarget.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && int.TryParse(resultTarget.AsSpan(2), out var resultMon))
                    {
                        var landed = resultType is "hit" or "crit" && resultHp > 0;
                        if (landed)
                        {
                            aggregate.RecordCrit(resultType == "crit", critChance, auraSignature);
                            NoteOwnLandedResultContextLocked(cls, resultMon, now);
                        }
                        if (landed || IsAvoidedType(resultType))
                        {
                            NoteOwnResultOnMonsterLocked(cls, resultMon, landed ? resultHp : 0, now);
                            NoteBenchResultLocked(cls, resultMon, actRef, resultType, landed ? resultHp : 0, now);
                        }
                        if (!monsterResults.TryGetValue(actRef, out var onMonsters))
                            monsterResults[actRef] = onMonsters = new();
                        onMonsters.Add((resultMon, resultType, resultHp));
                    }
                }
                foreach (var (actRef, onMonsters) in monsterResults)
                {
                    RecordTargetCount(cls.SkillCombat.GetOrAdd(actRef).TargetCountCell, onMonsters);
                    NoteBenchUseLocked(cls, actRef, onMonsters, now);
                }
            }
        }

        if (dataObj["sara"] is JArray saraArr)
        {
            foreach (var entry in saraArr.OfType<JObject>())
            {
                var act = entry["actionResult"] as JObject ?? entry;
                // DoT/HoT ticks: "typ": "d" and no "type" (real ct samples with sara=d:p).
                if (!string.IsNullOrEmpty(act["type"]?.ToString()) ||
                    !string.Equals(act["typ"]?.ToString(), "d", StringComparison.OrdinalIgnoreCase))
                    continue;
                var caster = act["cInf"]?.ToString() ?? entry["cInf"]?.ToString();
                if (string.IsNullOrWhiteSpace(caster) || !IsSelfEntityRef(caster))
                    continue;
                var targets = SplitEntityRefs(act["tInf"]?.ToString() ?? string.Empty);
                if (targets.Length == 0)
                    continue;
                var hp = ParseInt(act["hp"]);
                if (hp > 0 && targets.All(t => t.StartsWith("m:", StringComparison.OrdinalIgnoreCase)))
                {
                    cls.SkillCombat.DotTicks.Record(hp, keepSample: false);
                    profile?.DotTicks.Record(hp, keepSample: true);
                    // v7: attributed to the single own aura on the ticked monster, else ambiguous / none.
                    foreach (var t in targets)
                    {
                        if (!int.TryParse(t.AsSpan(2), out var tickMon))
                            continue;
                        var dotKey = DotAttributionLocked(tickMon, benchNow);
                        cls.SkillCombat.DotTicksFor(dotKey).Record(hp / targets.Length, keepSample: false);
                        NoteOwnResultOnMonsterLocked(cls, tickMon, hp / targets.Length, benchNow);
                        NoteBenchResultLocked(cls, tickMon, dotKey, type: null, hp / targets.Length, benchNow);
                    }
                }
                else if (hp < 0 && targets.All(t => t.StartsWith("p:", StringComparison.OrdinalIgnoreCase)))
                {
                    cls.SkillCombat.HotTicks.Record(-hp, keepSample: false);
                    profile?.HotTicks.Record(-hp, keepSample: true);
                }
            }
        }

        FileBenchTickLocked(dataObj);

        if (profile is { IsEmpty: true })
            cls.SkillCombatByProfile.Remove(profileKey);
    }

    private static void RecordSkillResult(CapturedSkillUseStats bucket, JObject result, bool keepSamples)
    {
        bucket.Results++;
        var type = (result["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
        var hp = ParseInt(result["hp"]);
        var crit = type == "crit";
        var toMonster = (result["tInf"]?.ToString() ?? string.Empty).StartsWith("m:", StringComparison.OrdinalIgnoreCase);

        // The short forms "m"/"d" are read as miss/dodge like the aggregate combat parser does.
        if (type is "miss" or "m")
        {
            bucket.Misses++;
        }
        else if (type is "dodge" or "d")
        {
            bucket.Dodges++;
        }
        else if (hp > 0 && toMonster)
        {
            if (crit)
            {
                bucket.Crits++;
                bucket.CritDamageSum += hp;
                if (keepSamples)
                    bucket.CritSamples = SampleList.Add(bucket.CritSamples, hp, CapturedSkillUseStats.MaxSamplesPerKind);
            }
            else
            {
                bucket.Hits++;
                bucket.HitDamageSum += hp;
                if (keepSamples)
                    bucket.HitSamples = SampleList.Add(bucket.HitSamples, hp, CapturedSkillUseStats.MaxSamplesPerKind);
            }
            bucket.MaxDamage = Math.Max(bucket.MaxDamage, hp);
        }
        else if (hp > 0)
        {
            // Damage to a player (a skill that costs the caster HP, or PvP).
            bucket.DamageToPlayers++;
            bucket.DamageToPlayersSum += hp;
        }
        else if (hp < 0)
        {
            var healed = -hp;
            if (crit)
                bucket.HealCrits++;
            else
                bucket.HealHits++;
            bucket.HealSum += healed;
            bucket.MaxHeal = Math.Max(bucket.MaxHeal, healed);
            if (keepSamples)
                bucket.HealSamples = SampleList.Add(bucket.HealSamples, healed, CapturedSkillUseStats.MaxSamplesPerKind);
        }
        else
        {
            bucket.NoEffect++;
        }
    }

    private string CurrentEnhancementSignature() => ClassProfileKeys.EnhancementSignature(
        _weaponEnhPattern, _weaponEnhLevel, _classEnhPattern, _classEnhLevel,
        _helmEnhPattern, _helmEnhLevel, _capeEnhPattern, _capeEnhLevel);

    private void ProcessPlayerCombatEntry(
        JObject act,
        string? fallbackCaster,
        int outerActId,
        CapturedClassProfile cls,
        int level,
        DateTime now,
        HashSet<int> procsRecordedThisTick,
        ref bool sawExplicitHeal,
        ref bool sawExplicitMonsterDmgToSelf,
        ref bool sawSelfInflictedDmg)
    {
        if (IsAuraOnlyAction(act))
            return;

        var cInf = act["cInf"]?.ToString() ?? fallbackCaster ?? string.Empty;
        var tInf = act["tInf"]?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(cInf) || string.IsNullOrWhiteSpace(tInf))
            return;

        var targets = SplitEntityRefs(tInf);
        if (targets.Length == 0)
            return;

        var hp = ParseInt(act["hp"] ?? act["d"]);
        var rawType = act["type"]?.ToString();
        var typ = act["typ"]?.ToString();
        // AQW sends HoT/DoT ticks in sara[].actionResult with "typ": "d" (no "type" field)
        var isDotHotTick = string.IsNullOrEmpty(rawType) && string.Equals(typ, "d", StringComparison.OrdinalIgnoreCase);
        var hitType = isDotHotTick
            ? (hp < 0 ? "hot" : "dot")
            : (rawType ?? "hit").ToLowerInvariant();

        if (hitType == "none" && hp == 0)
            return;

        // 1. Outgoing attacks from self player to one or more monsters
        var monsterTargetsCount = targets.Count(t => t.StartsWith("m:", StringComparison.OrdinalIgnoreCase));
        if (IsSelfEntityRef(cInf) && monsterTargetsCount > 0)
        {
            cls.LastSeenUtc = now;
            if (hitType is "d" or "dodge" or "m" or "miss")
            {
                cls.Combat.Misses++;
            }
            else if (hp > 0)
            {
                if (hitType == "crit")
                    cls.Combat.Crits++;
                else
                    cls.Combat.Hits++;

                cls.Combat.TotalDamageDealt += hp;
                cls.Combat.LevelSumForDamage += level;
                if (hp > cls.Combat.MaxSingleHit)
                    cls.Combat.MaxSingleHit = hp;

                // Weapon procs arrive with actRef="p<procId>" and actID=-1 (do not inflate denominator hits;
                // also catch aura-less procs like Health Vamp/Mana Vamp/Powerword Die when not already logged by aura)
                var procFromActRef = TryParseProcIdFromActRef(act["actRef"]?.ToString());
                var isWeaponProcAction = procFromActRef > 0 || outerActId == -1;
                if (!isWeaponProcAction && !isDotHotTick)
                {
                    RecordProcHitEquipped();
                }
                else if (procFromActRef > 0 && procsRecordedThisTick.Add(procFromActRef))
                {
                    RecordProcTriggerDelta(procFromActRef, WeaponProcCatalog.GetProcName(procFromActRef), 0, now);
                }
            }
            return;
        }

        // 2. Healing received/cast targeting self player (AQW sends negative hp, type="heal"/"hot", or typ="d" with hp < 0)
        var targetsSelf = targets.Any(IsSelfEntityRef);
        if (targetsSelf &&
            cInf.StartsWith("p:", StringComparison.OrdinalIgnoreCase) &&
            (hitType is "heal" or "hot" || hp < 0))
        {
            var healed = Math.Abs(hp);
            if (healed > 0)
            {
                cls.LastSeenUtc = now;
                cls.Combat.HealEvents++;
                cls.Combat.TotalHealingDone += healed;
                cls.Combat.LevelSumForHeal += level;
                sawExplicitHeal = true;
            }
            return;
        }

        // 2b. Self-inflicted damage / self-DoT (e.g. VHL Shackle/Unshackle HP sacrifice) — never attribute to monsters!
        if (targetsSelf && IsSelfEntityRef(cInf) && hp > 0)
        {
            sawSelfInflictedDmg = true;
            return;
        }

        // 3. Incoming monster attacks against self player (supports multi-target comma-separated tInf and sara[].actionResult)
        if (cInf.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && targetsSelf)
        {
            cls.LastSeenUtc = now;
            if (isDotHotTick)
            {
                if (hp > 0)
                {
                    cls.Combat.TotalDamageTaken += hp;
                    sawExplicitMonsterDmgToSelf = true;
                }
                return;
            }

            cls.Combat.AttacksTaken++;
            if (hitType is "d" or "dodge" or "m" or "miss")
            {
                cls.Combat.DodgesTaken++;
            }
            else if (hp > 0)
            {
                cls.Combat.TotalDamageTaken += hp;
                sawExplicitMonsterDmgToSelf = true;
            }
        }
    }

    private static int TryParseProcIdFromActRef(string? actRef)
    {
        if (string.IsNullOrWhiteSpace(actRef) || actRef.Length < 2)
            return 0;
        if ((actRef[0] == 'p' || actRef[0] == 'P') &&
            int.TryParse(actRef.AsSpan(1), out var procId) &&
            procId >= 2 && procId <= 20)
        {
            return procId;
        }
        return 0;
    }

    /// <summary>
    /// The one place class profiles are made. Schema 11: while the class sampler's mark is accepted (and its boundary has
    /// passed) the profile comes from that phase's sink (<see cref="ProfileForRoute"/>), so every field the engine records
    /// gets its sampler copy; otherwise the delta's totals, as before.
    /// </summary>
    private CapturedClassProfile GetOrCreateClassDelta(string className) =>
        ProfileForRoute(CurrentSamplerRouteLocked(PacketTimeUtc), className);

    private CapturedClassProfile TotalsProfileFor(string className)
    {
        if (!_delta.Classes.TryGetValue(className, out var cls))
        {
            cls = new CapturedClassProfile
            {
                Name = className,
                FirstSeenUtc = PacketTimeUtc,
                LastSeenUtc = PacketTimeUtc
            };
            _delta.Classes[className] = cls;
        }
        return cls;
    }

    private void RecordStatSnapshotDelta(
        CapturedClassProfile cls,
        int level,
        int maxHealth,
        int str,
        int intl,
        int end,
        int dex,
        int wis,
        int lck,
        int ap,
        int sp,
        double haste,
        double critChance,
        double critMult,
        double evasionChance,
        StatExtras? extras = null)
    {
        if (str <= 0 && intl <= 0 && end <= 0 && dex <= 0 && wis <= 0 && lck <= 0 && ap <= 0 && sp <= 0)
            return;
        // Skua's PlayerStats path carries no stu extras: take them from the merged stu state, so it never replaces a
        // snapshot with one that lost them.
        if (extras == null && CoreStatKeys.All(_sta.ContainsKey))
            extras = CurrentStatExtras();
        // v7: no snapshot between a gear change and the full stu after it, and none whose innate stats fit another class.
        if (!StatSnapshotAllowed(cls, level, extras))
            return;

        cls.SamplesObserved++;
        cls.LastSeenUtc = PacketTimeUtc;

        cls.InferredStatModel = InferStatModel(intl, str, dex, wis, lck, end);

        var sig = CurrentEnhancementSignature();
        CapturedLevelStatSnapshot Snapshot(int samples) => new()
        {
            Level = level,
            MaxHealth = maxHealth,
            Samples = samples,
            Strength = str,
            Intellect = intl,
            Endurance = end,
            Dexterity = dex,
            Wisdom = wis,
            Luck = lck,
            AttackPower = ap,
            SpellPower = sp,
            Haste = haste,
            CriticalChance = critChance,
            CriticalMultiplier = critMult > 0 ? critMult : 1.5,
            EvasionChance = evasionChance,
            EnhancementSignature = sig,
            HitChance = extras?.HitChance,
            Modifiers = extras?.Modifiers == null ? null : new Dictionary<string, double>(extras.Modifiers, StringComparer.Ordinal),
            BaseStats = extras?.BaseStats == null ? null : new Dictionary<string, int>(extras.BaseStats, StringComparer.Ordinal),
            ItemStats = extras?.ItemStats?.ToDictionary(s => s.Key, s => new Dictionary<string, double>(s.Value, StringComparer.Ordinal), StringComparer.Ordinal),
            WeaponDps = extras?.WeaponDps
        };

        cls.StatsByLevel[level] = Snapshot(cls.StatsByLevel.TryGetValue(level, out var prev) ? prev.Samples + 1 : 1);
        var statKey = ClassProfileKeys.StatKey(level, CurrentClassRank(), sig);
        cls.StatsByProfile[statKey] = Snapshot(cls.StatsByProfile.TryGetValue(statKey, out var prevProfile) ? prevProfile.Samples + 1 : 1);

        // The old per-pattern "pure set" enhancement profile (GameDatabase.Enhancements) is no longer recorded: it caught
        // 1 pattern in 13.7k flushes and was never used. StatsByProfile keeps the real stats with every slot's pattern
        // and level, which is what an enhancement model needs.
    }

    private static string InferStatModel(int intl, int str, int dex, int wis, int lck, int end)
    {
        if (intl > str * 1.4 && intl >= dex)
            return wis >= end ? "Offensive Caster" : "Power Caster";
        if (dex > str * 1.25 && dex > intl)
            return "Dodge Melee";
        if (str > intl * 1.4)
            return end > dex * 1.2 ? "Tank Melee" : "Power Melee";
        if (lck >= str && lck >= intl)
            return "Luck Hybrid";
        return "Full Hybrid";
    }

    private static CapturedClassSkill BuildSkillModel(
        int slot,
        int actId,
        int skillId,
        string name,
        string? description,
        string? icon,
        string? type,
        double damage,
        int cooldownMs,
        int mpCost,
        int range,
        int minTargets,
        int maxTargets,
        bool auto)
    {
        var desc = description ?? string.Empty;
        var typ = type ?? string.Empty;
        var isHeal = damage < 0 ||
                     typ.Contains('h', StringComparison.OrdinalIgnoreCase) ||
                     desc.Contains("heal", StringComparison.OrdinalIgnoreCase) ||
                     desc.Contains("restore", StringComparison.OrdinalIgnoreCase) ||
                     desc.Contains("HoT", StringComparison.Ordinal);
        var isDotHot = desc.Contains("DoT", StringComparison.OrdinalIgnoreCase) ||
                       desc.Contains("over time", StringComparison.OrdinalIgnoreCase) ||
                       desc.Contains("HoT", StringComparison.Ordinal);
        var isSelfBuff = typ.Equals("i", StringComparison.OrdinalIgnoreCase) ||
                         (damage == 0 && !isHeal &&
                          (desc.Contains("increase", StringComparison.OrdinalIgnoreCase) ||
                           desc.Contains("haste", StringComparison.OrdinalIgnoreCase) ||
                           desc.Contains("dodge", StringComparison.OrdinalIgnoreCase) ||
                           desc.Contains("crit", StringComparison.OrdinalIgnoreCase)));

        return new CapturedClassSkill
        {
            Slot = slot,
            ActID = actId,
            SkillID = skillId,
            Name = name,
            Description = desc,
            Icon = icon ?? string.Empty,
            Type = typ,
            Damage = damage,
            CooldownMs = Math.Max(0, cooldownMs),
            MpCost = Math.Max(0, mpCost),
            Range = range > 0 ? range : 300,
            MinTargets = Math.Max(1, minTargets),
            MaxTargets = Math.Max(1, maxTargets),
            // Kept as sent: some classes have a non-automatic slot 0 (e.g. Chrono ShadowHunter's "Fire!").
            Auto = auto,
            IsHealHint = isHeal,
            IsDotOrHotHint = isDotHot,
            IsSelfBuffHint = isSelfBuff
        };
    }

    private static double ParseDoubleSafe(JToken? token, double fallback = 0)
    {
        if (token == null || token.Type == JTokenType.Null)
            return fallback;
        if (token.Type == JTokenType.Float || token.Type == JTokenType.Integer)
            return token.Value<double>();
        return double.TryParse(token.ToString(), System.Globalization.NumberStyles.Any,
            System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : fallback;
    }
}
