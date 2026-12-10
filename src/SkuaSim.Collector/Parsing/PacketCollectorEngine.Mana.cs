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
    private void ResetManaSeriesLocked() => _lastSelfMp = -1;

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
        var self = FindSelfPlayerState(dataObj);
        if (self == null)
            return;
        RecordOwnManaValue(self, cls, () => ClassifyCombatTickForMana(dataObj));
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
            RecordOwnManaValue(o, GetOrCreateClassDelta(_currentClassName), () => ManaClassification.Single(ManaCauses.Uotls));
        }
    }

    private void RecordOwnManaValue(JObject self, CapturedClassProfile cls, Func<ManaClassification> classify)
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
            return;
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
        if (_selfMaxMana > 0 && mp >= _selfMaxMana)
        {
            aggregate.EndedAtMax++;
            if (profile != null)
                profile.EndedAtMax++;
            return;
        }

        var c = classify();
        var delta = mp - previous;
        aggregate.GetOrAdd(c.Cause).Record(delta, elapsedMs, c.Events, c.Avoided, c.Crits);
        profile?.GetOrAdd(c.Cause).Record(delta, elapsedMs, c.Events, c.Avoided, c.Crits);
        SessionManaIntervals++;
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

    private readonly record struct ManaClassification(string Cause, long Events, long Avoided, long Crits)
    {
        public static ManaClassification Single(string cause) => new(cause, 0, 0, 0);
    }

    private static bool IsAvoidedType(string type) => type is "miss" or "m" or "dodge" or "d";

    /// <summary>
    /// What a <c>ct</c> packet holds for the own player: own casts per actRef (<c>sarsa</c>), monster attacks on self,
    /// another player's results on self, DoT/HoT ticks from or on self, aura changes from or on self. See
    /// <see cref="ManaCauses"/> for the rules.
    /// </summary>
    private ManaClassification ClassifyCombatTickForMana(JObject dataObj)
    {
        var casts = new Dictionary<string, (long Results, long Avoided, long Crits)>(StringComparer.Ordinal);
        long takenLanded = 0, takenAvoided = 0;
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
                    takenAvoided++;
                else
                    takenLanded++;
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
                        casts.TryGetValue(actRef, out var n);
                        casts[actRef] = (n.Results + 1, n.Avoided + (IsAvoidedType(type) ? 1 : 0), n.Crits + (type == "crit" ? 1 : 0));
                        any = true;
                    }
                    if (!any)
                        casts.TryAdd("?", (0, 0, 0));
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

        var kinds = casts.Count + (takenLanded + takenAvoided > 0 ? 1 : 0) + (ally ? 1 : 0) + (tick ? 1 : 0);
        if (kinds > 1)
            return ManaClassification.Single(ManaCauses.Mixed);
        if (casts.Count == 1)
        {
            var (actRef, n) = casts.First();
            return new ManaClassification(ManaCauses.CastPrefix + actRef, n.Results, n.Avoided, n.Crits);
        }
        if (takenLanded + takenAvoided > 0)
            return new ManaClassification(ManaCauses.Taken, takenLanded, takenAvoided, 0);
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
