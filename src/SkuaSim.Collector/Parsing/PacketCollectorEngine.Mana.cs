using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// 1.8.0: the own player's mana per class (<see cref="CapturedManaStats"/>). Every own <c>intMP</c> value closes an
/// interval since the previous one, filed under the cause found in the packet that carried it. RAM only: the last value,
/// its time, the own <c>intState</c> and the pool maximum; nothing here names the player.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private int _lastSelfMp = -1;
    private DateTime _lastSelfMpUtc = DateTime.MinValue;
    private string _lastSelfMpClass = string.Empty;
    private int _selfIntState = -1;
    private int _selfMaxMana;

    /// <summary>1.8.1: sample category of a <c>ct</c> with an own cast result that missed or was avoided.</summary>
    public const string OwnCastAvoidedCategory = "ct_self_cast_avoided";

    /// <summary>How many own mana values were filed in a bucket this session.</summary>
    public int SessionManaIntervals { get; private set; }

    /// <summary>The pool maximum read by the plugin from Skua (<c>Player.MaxMana</c>); 0 or less is ignored.</summary>
    public void SetSelfMaxMana(int maxMana)
    {
        if (maxMana <= 0)
            return;
        lock (_sync)
            _selfMaxMana = maxMana;
    }

    /// <summary>Forgets the last own mana value (class change, death, map change, login). Under <c>_sync</c>.</summary>
    private void ResetManaSeriesLocked()
    {
        _lastSelfMp = -1;
        ResetVitalsSeriesLocked();
    }

    /// <summary>The own entry of a <c>ct.p</c> object (keys are player names; compared with the own name held in RAM).</summary>
    private JObject? FindSelfPlayerState(JObject dataObj)
    {
        if (string.IsNullOrWhiteSpace(_selfUsername) || dataObj["p"] is not JObject pObj)
            return null;
        foreach (var prop in pObj.Properties())
        {
            if (string.Equals(prop.Name, _selfUsername, StringComparison.OrdinalIgnoreCase) && prop.Value is JObject obj)
                return obj;
        }
        return null;
    }

    /// <summary>Own mana from a <c>ct</c> packet. Called under <c>_sync</c> with the current class.</summary>
    private void RecordManaFromCombatTick(JObject dataObj, CapturedClassProfile cls)
    {
        // v10 (G2): the server sends only the changed fields, so an own cast that changed nothing has no own entry, or one
        // without intMP; RecordOwnManaValue then files a zero delta for a lone own cast.
        var self = FindSelfPlayerState(dataObj) ?? new JObject();
        RecordOwnManaValue(self, cls, () => ClassifyCombatTickForMana(dataObj), implicitUnchanged: true);
    }

    /// <summary>
    /// <c>uotls</c> for the own player (<c>unm</c> = own name): <c>o</c> may carry intHP/intHPMax/intMP/intMPMax
    /// (skeleton sample). Other players' updates are ignored.
    /// </summary>
    internal void HandleUserUpdatePacket(JObject dataObj)
    {
        if (!CollectCombatDetails)
            return;
        lock (_sync)
        {
            var unm = dataObj["unm"]?.ToString();
            if (string.IsNullOrWhiteSpace(_selfUsername) || !string.Equals(unm, _selfUsername, StringComparison.OrdinalIgnoreCase))
                return;
            if (dataObj["o"] is not JObject o)
                return;
            if (IsClassSyncPending() || string.IsNullOrWhiteSpace(_currentClassName))
            {
                ResetManaSeriesLocked();
                return;
            }
            var cls = GetOrCreateClassDelta(_currentClassName);
            RecordOwnManaValue(o, cls, () => ManaClassification.Single(ManaCauses.Uotls));
            RecordOwnVitals(o, cls, HpCauses.Uotls, quiet: false);
        }
    }

    private void RecordOwnManaValue(JObject self, CapturedClassProfile cls, Func<ManaClassification> classify, bool implicitUnchanged = false)
    {
        int? state = self["intState"] != null ? ParseInt(self["intState"], -1) : null;
        if (state.HasValue)
            _selfIntState = state.Value;
        var maxMp = ParseInt(self["intMPMax"], 0);
        if (maxMp > 0)
            _selfMaxMana = maxMp;
        // Judged on this packet only: a later packet without intState must not stay "dead".
        if (state == 0 || (self["intHP"] != null && ParseInt(self["intHP"], -1) == 0))
        {
            // Dead: the series restarts after the respawn.
            ResetManaSeriesLocked();
            return;
        }
        if (self["intMP"] == null)
        {
            if (implicitUnchanged)
                RecordImplicitUnchangedMana(self, cls, classify);
            return;
        }
        var mp = ParseInt(self["intMP"], -1);
        if (mp < 0)
            return;

        var now = CombatClockUtc();
        ManaStatsFor(cls, out var aggregate, out var profile);
        aggregate.Observations++;
        if (profile != null)
            profile.Observations++;
        if (_selfMaxMana > 0)
        {
            aggregate.MaxManaSeen = Math.Max(aggregate.MaxManaSeen, _selfMaxMana);
            if (profile != null)
                profile.MaxManaSeen = Math.Max(profile.MaxManaSeen, _selfMaxMana);
        }

        var previous = _lastSelfMp;
        var elapsedMs = (long)(now - _lastSelfMpUtc).TotalMilliseconds;
        var paired = previous >= 0 &&
                     string.Equals(_lastSelfMpClass, cls.Name, StringComparison.OrdinalIgnoreCase) &&
                     elapsedMs >= 0 && elapsedMs <= CapturedManaStats.MaxIntervalMs;
        _lastSelfMp = mp;
        _lastSelfMpUtc = now;
        _lastSelfMpClass = cls.Name;

        if (!paired)
        {
            aggregate.Unpaired++;
            if (profile != null)
                profile.Unpaired++;
            return;
        }
        var c = classify();
        var delta = mp - previous;
        if (_selfMaxMana > 0 && mp >= _selfMaxMana)
        {
            // v10 (G1): the pool is full, so the gain may have been cut by the cap. Kept in the cause bucket as censored
            // (delta = a lower bound), apart from the exact intervals; the class total stays.
            aggregate.EndedAtMax++;
            aggregate.GetOrAdd(c.Cause).RecordCensored(delta, elapsedMs, c.Events, c.Avoided, c.Crits);
            if (profile != null)
            {
                profile.EndedAtMax++;
                profile.GetOrAdd(c.Cause).RecordCensored(delta, elapsedMs, c.Events, c.Avoided, c.Crits);
            }
            return;
        }
        var bucket = aggregate.GetOrAdd(c.Cause);
        bucket.Record(delta, elapsedMs, c.Events, c.Avoided, c.Crits);
        profile?.GetOrAdd(c.Cause).Record(delta, elapsedMs, c.Events, c.Avoided, c.Crits);
        // 1.8.1: the context grids go to the class aggregate only (they are normalized by the own HP max already; per
        // profile they would multiply the file size for little gain).
        if (c.HasContext)
            RecordManaContext(bucket.GetOrAddContext(), self, delta, c);
        // v7 (aggregate only): the own auras of the interval, and raw HP-relative tuples of single-result casts.
        bucket.RecordOwnAuras(OwnAuraSignatureLocked(now), delta);
        if (c.Cause.StartsWith(ManaCauses.CastPrefix, StringComparison.Ordinal) && c.Events == 1)
        {
            var hpMax = ParseInt(self["intHPMax"], 0);
            if (hpMax <= 0)
                hpMax = _currentMaxHealth;
            var cmc = _sta.TryGetValue("$cmc", out var cmcValue) && double.IsFinite(cmcValue) ? (int)Math.Round(cmcValue * 1000) : -1;
            bucket.RecordHpRelTuple(new[]
            {
                (int)Math.Min(c.Damage, int.MaxValue), Math.Max(0, hpMax), c.Crits > 0 ? 1 : 0, delta, cmc, (int)Math.Max(0, c.TargetHpMax)
            });
        }
        SessionManaIntervals++;
    }

    /// <summary>
    /// v10 (G2): a packet with no own <c>intMP</c> whose only cause is one own cast: mana did not change (the client only
    /// shows server values). Filed as a zero delta without moving the series' time, so the next real value still closes
    /// the whole interval. Only inside a paired series; anything mixed or not a cast stays unfiled as before.
    /// </summary>
    private void RecordImplicitUnchangedMana(JObject self, CapturedClassProfile cls, Func<ManaClassification> classify)
    {
        if (_lastSelfMp < 0 || !string.Equals(_lastSelfMpClass, cls.Name, StringComparison.OrdinalIgnoreCase))
            return;
        var now = CombatClockUtc();
        var elapsedMs = (long)(now - _lastSelfMpUtc).TotalMilliseconds;
        if (elapsedMs < 0 || elapsedMs > CapturedManaStats.MaxIntervalMs)
            return;
        var c = classify();
        if (!c.Cause.StartsWith(ManaCauses.CastPrefix, StringComparison.Ordinal) || c.Cause == ManaCauses.CastPrefix + "?")
            return;
        ManaStatsFor(cls, out var aggregate, out var profile);
        var bucket = aggregate.GetOrAdd(c.Cause);
        bucket.RecordImplicitUnchanged(c.Events, c.Avoided, c.Crits);
        profile?.GetOrAdd(c.Cause).RecordImplicitUnchanged(c.Events, c.Avoided, c.Crits);
        bucket.RecordOwnAuras(OwnAuraSignatureLocked(now), 0);
        SessionManaIntervals++;
    }

    /// <summary>
    /// 1.8.1: own damage, own HP / HP max and Mana Consumption of a <c>cast:*</c> / <c>taken</c> interval. Own HP: the
    /// packet's <c>intHP</c>, else the last one the player-HP parser kept (it runs after this, so it is the previous
    /// packet's). HP max: the packet's <c>intHPMax</c> (own <c>uotls</c>), else Skua's <c>Player.MaxHealth</c>.
    /// </summary>
    private void RecordManaContext(CapturedManaContext context, JObject self, int delta, ManaClassification c)
    {
        var hpMax = ParseInt(self["intHPMax"], 0);
        if (hpMax <= 0)
            hpMax = _currentMaxHealth;
        var hp = self["intHP"] != null ? ParseInt(self["intHP"], -1) : _lastSelfHp;
        long? ownRatio = hpMax > 0 ? c.Damage * 1000L / hpMax : null;
        int? hpCell = hpMax > 0 && hp > 0 ? CapturedManaContext.HpPercentCell(hp, hpMax) : null;
        var cmc = _sta.TryGetValue("$cmc", out var v) && double.IsFinite(v)
            ? Math.Round(v, 3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)
            : CapturedManaContext.UnknownManaConsumption;
        context.Record(delta, c.Damage, c.AllAvoided, ownRatio, hpCell, c.TargetRatioPermille, cmc);
    }

    /// <summary>Σ damage / target HP max in ‰ for one landed own result; null when the target's HP max is unknown.</summary>
    private long? TargetRatioPermille(string target, long damage)
    {
        if (!target.StartsWith("m:", StringComparison.OrdinalIgnoreCase) || !int.TryParse(target.AsSpan(2), out var monMapId))
            return null;
        return _mapMonsters.TryGetValue(monMapId, out var st) && st.MaxHP > 0 ? damage * 1000L / st.MaxHP : null;
    }

    /// <summary>Server result types seen on own casts are counted (census), so the miss vocabulary of own casts is confirmed.</summary>
    private void CountOwnResultType(string type)
    {
        var safe = type.Length is > 0 and <= 12 && type.All(char.IsAsciiLetterLower) ? type : "<other>";
        SchemaSampler.CountCommand("mana:selfResultType:" + safe);
    }

    private void ManaStatsFor(CapturedClassProfile cls, out CapturedManaStats aggregate, out CapturedManaStats? profile)
    {
        aggregate = cls.Mana ??= new CapturedManaStats();
        profile = null;
        // Only with a known level: a profile keyed with a guessed level would mix gear tiers.
        if (_currentLevel <= 0)
            return;
        cls.ManaByProfile ??= new Dictionary<string, CapturedManaStats>(StringComparer.Ordinal);
        var key = ClassProfileKeys.CombatKey(_currentLevel, CurrentClassRank(), CurrentEnhancementSignature());
        if (!cls.ManaByProfile.TryGetValue(key, out profile))
            cls.ManaByProfile[key] = profile = new CapturedManaStats();
    }

    /// <summary>
    /// The cause of an interval. 1.8.1: <see cref="HasContext"/> (casts and taken) with the damage dealt / landed on self,
    /// whether every result was avoided, and Σ damage / target HP max in ‰ (casts; null when a damaged target's max is unknown).
    /// </summary>
    private readonly record struct ManaClassification(string Cause, long Events, long Avoided, long Crits,
        bool HasContext = false, long Damage = 0, bool AllAvoided = false, long? TargetRatioPermille = null, long TargetHpMax = 0)
    {
        public static ManaClassification Single(string cause) => new(cause, 0, 0, 0);
    }

    private struct CastTally
    {
        public long Results, Avoided, Crits, Damage, TargetRatio, TargetHpMax;
        public bool TargetRatioUnknown;
    }

    private static bool IsAvoidedType(string type) => type is "miss" or "m" or "dodge" or "d";

    /// <summary>
    /// What a <c>ct</c> packet holds for the own player: own casts per actRef (<c>sarsa</c>), monster attacks on self,
    /// another player's results on self, DoT/HoT ticks from or on self, aura changes from or on self. See
    /// <see cref="ManaCauses"/> for the rules.
    /// </summary>
    private ManaClassification ClassifyCombatTickForMana(JObject dataObj)
    {
        var casts = new Dictionary<string, CastTally>(StringComparer.Ordinal);
        long takenLanded = 0, takenAvoided = 0, takenDamage = 0;
        var castAvoided = false;
        var ally = false;
        var tick = false;
        var aura = false;

        void Result(JObject act, string? fallbackCaster)
        {
            var cmd = act["cmd"]?.ToString() ?? string.Empty;
            var caster = act["cInf"]?.ToString() ?? fallbackCaster ?? string.Empty;
            var targets = SplitEntityRefs(act["tInf"]?.ToString());
            var onSelf = targets.Any(IsSelfEntityRef);
            var bySelf = IsSelfEntityRef(caster);
            if (cmd.StartsWith("aura", StringComparison.OrdinalIgnoreCase) || IsAuraOnlyAction(act))
            {
                aura |= onSelf || bySelf;
                return;
            }
            var type = (act["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
            if (type.Length == 0 && string.Equals(act["typ"]?.ToString(), "d", StringComparison.OrdinalIgnoreCase))
            {
                tick |= onSelf || bySelf;
                return;
            }
            if (!onSelf || bySelf)
                return;
            if (caster.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
            {
                if (IsAvoidedType(type))
                {
                    takenAvoided++;
                }
                else
                {
                    takenLanded++;
                    takenDamage += Math.Max(0, ParseInt(act["hp"], 0));
                }
            }
            else if (caster.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
            {
                ally = true;
            }
        }

        if (dataObj["sarsa"] is JArray sarsa)
        {
            foreach (var entry in sarsa.OfType<JObject>())
            {
                var caster = entry["cInf"]?.ToString() ?? string.Empty;
                var results = entry["a"] as JArray;
                if (IsSelfEntityRef(caster))
                {
                    var any = false;
                    foreach (var r in results?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                    {
                        var resultCaster = r["cInf"]?.ToString();
                        if (!string.IsNullOrWhiteSpace(resultCaster) && !IsSelfEntityRef(resultCaster))
                        {
                            Result(r, caster);
                            continue;
                        }
                        var actRef = r["actRef"]?.ToString();
                        if (string.IsNullOrWhiteSpace(actRef))
                            actRef = "?";
                        var type = (r["type"]?.ToString() ?? string.Empty).ToLowerInvariant();
                        CountOwnResultType(type);
                        var avoided = IsAvoidedType(type);
                        castAvoided |= avoided;
                        casts.TryGetValue(actRef, out var n);
                        n.Results++;
                        if (avoided)
                            n.Avoided++;
                        if (type == "crit")
                            n.Crits++;
                        // Damage: a landed result with positive hp on another entity (heals are negative, self-damage
                        // such as a self-hurting skill is on self).
                        var target = r["tInf"]?.ToString() ?? string.Empty;
                        var hp = ParseInt(r["hp"], 0);
                        if (!avoided && hp > 0 && target.Length > 0 && !IsSelfEntityRef(target))
                        {
                            n.Damage += hp;
                            if (target.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && int.TryParse(target.AsSpan(2), out var tm) &&
                                _mapMonsters.TryGetValue(tm, out var tst))
                                n.TargetHpMax = tst.MaxHP;
                            if (TargetRatioPermille(target, hp) is { } ratio)
                                n.TargetRatio += ratio;
                            else
                                n.TargetRatioUnknown = true;
                        }
                        casts[actRef] = n;
                        any = true;
                    }
                    if (!any)
                        casts.TryAdd("?", default);
                }
                else
                {
                    foreach (var r in results?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                        Result(r, caster);
                }
            }
        }
        if (dataObj["sara"] is JArray sara)
        {
            foreach (var entry in sara.OfType<JObject>())
                Result(entry["actionResult"] as JObject ?? entry, entry["cInf"]?.ToString());
        }
        if (dataObj["a"] is JArray a)
        {
            foreach (var entry in a.OfType<JObject>())
                Result(entry, null);
        }

        // A real sample of an own cast with a missed/avoided result (none in packet_schemas.json up to 1.8.0).
        if (castAvoided)
            SchemaSampler.TryCapture(OwnCastAvoidedCategory, "ct", dataObj, _selfPlayerEntityId, _selfUsername, _currentMapName);

        var kinds = casts.Count + (takenLanded + takenAvoided > 0 ? 1 : 0) + (ally ? 1 : 0) + (tick ? 1 : 0);
        if (kinds > 1)
            return ManaClassification.Single(ManaCauses.Mixed);
        if (casts.Count == 1)
        {
            var (actRef, n) = casts.First();
            return new ManaClassification(ManaCauses.CastPrefix + actRef, n.Results, n.Avoided, n.Crits,
                HasContext: true, Damage: n.Damage, AllAvoided: n.Results > 0 && n.Avoided == n.Results,
                TargetRatioPermille: n.TargetRatioUnknown ? null : n.TargetRatio, TargetHpMax: n.TargetHpMax);
        }
        if (takenLanded + takenAvoided > 0)
            return new ManaClassification(ManaCauses.Taken, takenLanded, takenAvoided, 0,
                HasContext: true, Damage: takenDamage, AllAvoided: takenLanded == 0);
        if (ally)
            return ManaClassification.Single(ManaCauses.Ally);
        if (tick)
            return ManaClassification.Single(ManaCauses.Tick);
        if (aura)
            return ManaClassification.Single(ManaCauses.Aura);
        return ManaClassification.Single(_selfIntState switch
        {
            2 => ManaCauses.QuietCombat,
            1 => ManaCauses.QuietIdle,
            _ => ManaCauses.QuietUnknown
        });
    }
}
