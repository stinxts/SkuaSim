using Newtonsoft.Json.Linq;
using SkuaSim.Collector.Models;
using SkuaSim.Collector.Storage;

namespace SkuaSim.Collector.Parsing;

/// <summary>
/// Collector 1.16 (schema 11, PLAN §3.2 item 19): the class sampler's data apart. While the sampler's mark
/// (<see cref="SamplerMark"/>) is accepted, every class profile the engine writes comes from a sink per phase
/// (<see cref="GetOrCreateClassDelta"/> is the only place profiles are made), and each flush adds the sink twice: into the
/// class totals (their meaning is unchanged) and into <see cref="CapturedClassProfile.SamplerByPhase"/>. A mark change cuts
/// cleanly; the self-check counters of <see cref="CapturedSamplerPhaseInfo"/> never decide what is sampler data. Everything
/// held here is RAM only and names no player (the mark holds a phase, a step and a time). Called under <c>_sync</c>.
/// </summary>
public sealed partial class PacketCollectorEngine
{
    private string? _samplerPhase;                 // accepted phase; null = no sampler data now
    private string _samplerStep = string.Empty;    // regen step of the accepted mark
    private DateTime _samplerChangeUtc;            // when the accepted (phase, step) last changed
    private DateTime _samplerRunStartUtc;          // when the current phase started
    private DateTime _samplerStampUtc;             // stamp of the last accepted mark
    private DateTime _samplerLastReadUtc;          // the plugin's last accepted read
    private DateTime _samplerStoppedUtc = DateTime.MinValue; // Skua's script was seen stopped: older stamps never count again
    private bool _samplerBoundaryPassed, _samplerFirstDeathSeen;
    private string? _samplerScript;                // Skua's loaded script when the mark was first accepted (RAM only)
    private string? _samplerLastVerdict;           // the last dropped mark and why, so each one is counted once
    private string _samplerLastRaw = string.Empty;

    // phase -> class -> profile filled while that phase was routed (sorted: the flush order is fixed).
    private readonly SortedDictionary<string, SortedDictionary<string, CapturedClassProfile>> _samplerSinks = new(StringComparer.Ordinal);

    /// <summary>Mark texts that did not parse while no phase was active (not stored: there is no phase to file them under).</summary>
    public long SessionSamplerMarksRejected { get; private set; }

    /// <summary>The accepted sampler phase now (null: none).</summary>
    public string? SamplerPhase
    {
        get
        {
            lock (_sync)
                return _samplerPhase;
        }
    }

    /// <summary>
    /// One read of the sampler's mark by the plugin (about once a second, through the work queue): the variable's text,
    /// Skua's <c>Manager.ScriptRunning</c> and <c>LoadedScript</c> (compared in RAM, never stored) and <c>Map.PlayerCount</c>.
    /// Nothing is sent; any text that does not parse is ignored and counted.
    /// </summary>
    public void NoteSamplerMark(string? raw, bool scriptRunning, string? loadedScript, int playerCount)
    {
        lock (_sync)
        {
            var now = PacketTimeUtc;
            SamplerHousekeepingLocked(now);
            string? phase = null;
            var step = string.Empty;
            var stamp = default(DateTime);
            string verdict;
            string? countOn = null;
            if (!scriptRunning)
            {
                _samplerStoppedUtc = now;
                _samplerScript = null;
            }
            if (string.IsNullOrEmpty(raw))
            {
                verdict = "none";
                _samplerScript = null;
            }
            else if (!SamplerMark.TryParse(raw, out var p, out var s, out var t))
            {
                verdict = "rejected";
                countOn = _samplerPhase;
            }
            else if (!scriptRunning || t <= _samplerStoppedUtc || now - t > SamplerMark.StaleLimit || t - now > SamplerMark.StaleLimit)
            {
                verdict = "stale";
                countOn = p;
            }
            else if (_samplerScript != null && !string.IsNullOrEmpty(loadedScript) && !string.Equals(_samplerScript, loadedScript, StringComparison.Ordinal))
            {
                verdict = "mismatch";
                countOn = p;
            }
            else
            {
                verdict = "ok";
                (phase, step, stamp) = (p, s, t);
                if (!string.IsNullOrEmpty(loadedScript))
                    _samplerScript ??= loadedScript;
            }

            var key = verdict + "|" + (raw ?? string.Empty);
            if (verdict is "rejected" or "stale" or "mismatch" && key != _samplerLastVerdict)
            {
                var info = countOn == null ? null : SamplerInfoLocked(countOn);
                if (info == null)
                    SessionSamplerMarksRejected += verdict == "rejected" ? 1 : 0;
                else if (verdict == "rejected")
                    info.RejectedMarks++;
                else if (verdict == "stale")
                    info.StaleMarks++;
                else
                    info.LoadedScriptMismatch++;
            }
            _samplerLastVerdict = key;
            _samplerLastRaw = raw ?? string.Empty;

            if (!string.Equals(phase, _samplerPhase, StringComparison.Ordinal) || !string.Equals(step, _samplerStep, StringComparison.Ordinal))
            {
                var phaseChanged = !string.Equals(phase, _samplerPhase, StringComparison.Ordinal);
                ChangeSamplerMarkLocked(phase, step, now);
                if (phase != null && phaseChanged)
                {
                    _samplerRunStartUtc = now;
                    _samplerFirstDeathSeen = false;
                    if (SamplerInfoLocked(phase) is { } started)
                        started.Runs++;
                }
            }
            else if (phase != null && SamplerInfoLocked(phase) is { } same)
            {
                var ms = (long)Math.Clamp((now - _samplerLastReadUtc).TotalMilliseconds, 0, 5000);
                same.MarkedMs += ms;
                same.AddStep(step, ms);
            }

            if (phase == null)
                return;
            _samplerStampUtc = stamp;
            _samplerLastReadUtc = now;
            NoteAloneReadLocked(playerCount);
            if (SamplerInfoLocked(phase) is { } read)
            {
                read.MarkedReads++;
                if (playerCount > 1)
                    read.PlayerCountAboveOne++;
                if (!SamplerMark.IsPrivateRoom(_currentRoom))
                    read.NonPrivateRoomReads++;
            }
        }
    }

    /// <summary>A mark whose stamp or reads stopped for <see cref="SamplerMark.StaleLimit"/> ends here, even with no new read.</summary>
    private void ExpireSamplerMarkLocked(DateTime now)
    {
        if (_samplerPhase == null ||
            now - _samplerStampUtc <= SamplerMark.StaleLimit && now - _samplerLastReadUtc <= SamplerMark.StaleLimit)
            return;
        if (SamplerInfoLocked(_samplerPhase) is { } info)
            info.StaleMarks++;
        _samplerLastVerdict = "stale|" + _samplerLastRaw; // the same stale text read again is not counted twice
        ChangeSamplerMarkLocked(null, string.Empty, now);
    }

    /// <summary>The cut at a mark change (the old route still current), then the new mark; own auras move to its route.</summary>
    private void ChangeSamplerMarkLocked(string? phase, string step, DateTime now)
    {
        CutSamplerLocked();
        _samplerPhase = phase;
        _samplerStep = step;
        _samplerChangeUtc = now;
        _samplerBoundaryPassed = false;
        RerouteOwnAurasLocked(now, route: null); // a new mark starts with its boundary, which files in the totals
    }

    /// <summary>
    /// Like a map change: open fights are abandoned, the damage window chains end, the time between skill uses and the mana
    /// series restart, and the own aura timeline segment restarts. Monster states and their auras stay (the room is the same).
    /// </summary>
    private void CutSamplerLocked()
    {
        foreach (var fight in _fights.Values)
            AbandonFightLocked(fight);
        _fights.Clear();
        _windowStart = null;
        _benchWindowKey = string.Empty;
        _lastSkillUseUtc.Clear();
        _lastUseContext.Clear();
        _benchLastUse.Clear();
        ResetManaSeriesLocked();
        _auraSegPairing = null;
    }

    /// <summary>
    /// The route of a class profile written now: the accepted phase once its boundary has passed, else null (totals). The
    /// boundary's end moves the own aura segments and restarts the window chains, so no window spans it.
    /// </summary>
    private string? CurrentSamplerRouteLocked(DateTime now)
    {
        if (_samplerPhase == null)
            return null;
        var routedAt = _samplerChangeUtc + SamplerMark.Boundary;
        if (now < routedAt)
            return null;
        if (!_samplerBoundaryPassed)
        {
            _samplerBoundaryPassed = true;
            _windowStart = null;
            _benchWindowKey = string.Empty;
            RerouteOwnAurasLocked(routedAt, _samplerPhase);
        }
        return _samplerPhase;
    }

    /// <summary>Per-packet housekeeping: a boundary that passed is applied, then a mark that went stale ends.</summary>
    private void SamplerHousekeepingLocked(DateTime now)
    {
        CurrentSamplerRouteLocked(now);
        ExpireSamplerMarkLocked(now);
    }

    /// <summary>The profile of <paramref name="className"/> in a route: the delta's totals (null) or a phase's sink.</summary>
    private CapturedClassProfile ProfileForRoute(string? route, string className)
    {
        if (route == null)
            return TotalsProfileFor(className);
        if (!_samplerSinks.TryGetValue(route, out var classes))
            _samplerSinks[route] = classes = new SortedDictionary<string, CapturedClassProfile>(StringComparer.OrdinalIgnoreCase);
        if (!classes.TryGetValue(className, out var cls))
        {
            classes[className] = cls = new CapturedClassProfile
            {
                Name = className,
                FirstSeenUtc = PacketTimeUtc,
                LastSeenUtc = PacketTimeUtc,
                SamplerInfo = new CapturedSamplerPhaseInfo()
            };
        }
        return cls;
    }

    /// <summary>The counters of a phase for the class worn now (null while the class is unknown or changing).</summary>
    private CapturedSamplerPhaseInfo? SamplerInfoLocked(string phase) =>
        string.IsNullOrWhiteSpace(_currentClassName) || IsClassSyncPending() ? null : ProfileForRoute(phase, _currentClassName).SamplerInfo;

    /// <summary>
    /// Moves every own aura to <paramref name="route"/> at <paramref name="at"/>: its segment so far ends in the old route
    /// and a new one starts in the new route (so each route's active time is exact; a split counts as Ended + Applied).
    /// </summary>
    private void RerouteOwnAurasLocked(DateTime at, string? route)
    {
        PurgeExpiredAurasLocked(at);
        foreach (var e in _ownAuras)
        {
            if (string.Equals(e.Route, route, StringComparison.Ordinal))
                continue;
            var key = e.Name + "@" + e.Kind;
            if (OwnAuraTimelineFor(e.ClassName, key, e.Route) is { } old)
            {
                old.Ended++;
                old.ActiveMsSum += Math.Max(0, (long)(at - e.Start).TotalMilliseconds);
            }
            e.Route = route;
            if (at > e.Start)
                e.Start = at;
            if (OwnAuraTimelineFor(e.ClassName, key, route) is { } moved)
            {
                moved.Applied++;
                moved.MaxStacks = Math.Max(moved.MaxStacks, e.Stacks);
            }
        }
    }

    /// <summary>
    /// The double flush: each sink profile is added to the snapshot's class totals (a copy, so no object is shared) and kept
    /// as <c>SamplerByPhase[phase]</c>. Rooms off the test maps stay in the sampler profile only, so the totals keep their meaning.
    /// </summary>
    private void FlushSamplerSinksLocked(GameDatabase snapshot)
    {
        foreach (var (phase, classes) in _samplerSinks)
        {
            foreach (var (name, profile) in classes)
            {
                var forTotals = GameDatabaseStore.CloneClassProfile(profile);
                forTotals.SamplerInfo = null;
                forTotals.SamplerByPhase = null;
                if (forTotals.BenchRooms != null)
                {
                    foreach (var key in forTotals.BenchRooms.Keys.Where(k => !CapturedBenchRoom.BenchMaps.Contains(k.Split('|')[0])).ToList())
                        forTotals.BenchRooms.Remove(key);
                    if (forTotals.BenchRooms.Count == 0)
                        forTotals.BenchRooms = null;
                }
                if (!snapshot.Classes.TryGetValue(name, out var totals))
                {
                    snapshot.Classes[name] = totals = new CapturedClassProfile
                    {
                        Name = name,
                        FirstSeenUtc = profile.FirstSeenUtc,
                        LastSeenUtc = profile.LastSeenUtc
                    };
                }
                GameDatabaseStore.MergeClassProfile(totals, forTotals, nested: false);
                totals.SamplerByPhase ??= new Dictionary<string, CapturedClassProfile>(StringComparer.Ordinal);
                if (totals.SamplerByPhase.TryGetValue(phase, out var existing))
                    GameDatabaseStore.MergeClassProfile(existing, profile, nested: true);
                else
                    totals.SamplerByPhase[phase] = profile;
            }
        }
        _samplerSinks.Clear();
    }

    // ---- self-checks (counters only) ----

    /// <summary>An own death (the own HP fell to 0, called once per death) while the mark is accepted.</summary>
    private void NoteSamplerOwnDeathLocked(DateTime now)
    {
        if (_samplerPhase == null || SamplerInfoLocked(_samplerPhase) is not { } info)
            return;
        info.Deaths++;
        if (_samplerFirstDeathSeen)
            return;
        _samplerFirstDeathSeen = true;
        info.FirstDeaths++;
        info.FirstDeathMsSum += Math.Max(0, (long)(now - _samplerRunStartUtc).TotalMilliseconds);
    }

    /// <summary>Own results of a combat packet inside a mark's boundary: counted, filed in the totals only.</summary>
    private void NoteSamplerBoundaryResultsLocked(JObject dataObj)
    {
        if (_samplerPhase == null || CurrentSamplerRouteLocked(PacketTimeUtc) != null)
            return;
        long n = 0;
        foreach (var entry in (dataObj["sarsa"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
        {
            if (!IsSelfRef(entry["cInf"]?.ToString()) || entry["a"] is not JArray results)
                continue;
            n += results.OfType<JObject>().Count(r => string.IsNullOrWhiteSpace(r["cInf"]?.ToString()) || IsSelfRef(r["cInf"]?.ToString()));
        }
        foreach (var entry in (dataObj["sara"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
        {
            var act = entry["actionResult"] as JObject ?? entry;
            if (string.Equals(act["typ"]?.ToString(), "d", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(act["type"]?.ToString()) &&
                IsSelfRef(act["cInf"]?.ToString() ?? entry["cInf"]?.ToString()))
                n++;
        }
        if (n > 0 && SamplerInfoLocked(_samplerPhase) is { } info)
            info.BoundaryResults += n;
    }

    private bool IsSelfRef(string? entityRef) => !string.IsNullOrWhiteSpace(entityRef) && IsSelfEntityRef(entityRef);

    /// <summary>
    /// An own landed result on a monster: the other players' auras on it (Phase 4, every route) and, in a sampler profile,
    /// the third-party aura checks on the target and on the own player.
    /// </summary>
    private void NoteOwnLandedResultContextLocked(CapturedClassProfile cls, int monMapId, DateTime now)
    {
        var underForeign = false;
        if (_monsterForeignAuras.TryGetValue(monMapId, out var list))
        {
            foreach (var e in list)
            {
                if (e.End is { } end && now > end + AuraExpiryGrace)
                    continue;
                underForeign = true;
                if (ThirdPartyAuraFor(cls, e.Name, application: false) is { } aura)
                    aura.OwnResultsUnder++;
            }
        }
        if (cls.SamplerInfo is not { } info)
            return;
        if (underForeign)
            info.ResultsUnderThirdPartyAuraOnTarget++;
        if (_ownAuras.Any(e => e.Foreign))
            info.ResultsUnderAllyAuraOnSelf++;
    }

    // ---- other players' auras on monsters (Phase 4) ----

    private sealed class ForeignAuraEntry
    {
        public string Name = string.Empty;
        public DateTime? End;
    }

    // monMapId -> other players' auras on it (names only; the caster is never kept), bounded like the own ones.
    private readonly Dictionary<int, List<ForeignAuraEntry>> _monsterForeignAuras = new();

    /// <summary>
    /// "Foreign" is decided from the outer <c>cInf</c> first: a pet or summon of the own player carries another
    /// <c>casterId</c> under the own <c>cInf</c> (real sample "ct_aura_player", genesisgarden). Without <c>cInf</c>, the caster kind.
    /// </summary>
    private bool IsForeignCaster(string? outerCaster, string kind)
    {
        if (_selfPlayerEntityId <= 0)
            return false; // the own entity is not known yet: the own caster cannot be told apart
        if (!string.IsNullOrWhiteSpace(outerCaster))
            return outerCaster.StartsWith("p:", StringComparison.OrdinalIgnoreCase) && !IsSelfEntityRef(outerCaster);
        return kind == AuraCasterKinds.Ally;
    }

    private void ApplyForeignMonsterAuraLocked(int monMapId, string name, DateTime? end, DateTime now)
    {
        if (!_monsterForeignAuras.TryGetValue(monMapId, out var list))
        {
            if (_monsterForeignAuras.Count >= 256)
                return;
            _monsterForeignAuras[monMapId] = list = new List<ForeignAuraEntry>();
        }
        var entry = list.FirstOrDefault(e => e.Name == name);
        if (entry == null)
        {
            if (list.Count >= 16)
                return;
            list.Add(entry = new ForeignAuraEntry { Name = name });
        }
        entry.End = end;
        if (OpenOwnFightLocked(monMapId, now) is not { } fight)
            return;
        if (ThirdPartyAuraFor(GetOrCreateClassDelta(fight.ClassName), name, application: true) is { } aura)
            aura.Applications++;
        NoteForeignActionLocked(fight);
    }

    /// <summary>The open own fight on a monster, of the class worn now.</summary>
    private FightState? OpenOwnFightLocked(int monMapId, DateTime now) =>
        !IsClassSyncPending() && _fights.TryGetValue(monMapId, out var fight) &&
        string.Equals(fight.ClassName, _currentClassName, StringComparison.OrdinalIgnoreCase) && now - fight.Last <= FightIdleLimit
            ? fight
            : null;

    private void NoteForeignActionLocked(FightState fight)
    {
        if (fight.ForeignActed)
            return;
        fight.ForeignActed = true;
        if (GetOrCreateClassDelta(fight.ClassName).SamplerInfo is { } info)
            info.FightsWithForeignAction++;
    }

    /// <summary>
    /// Another player's animation or result on a monster the own class is fighting (real sample "ct_aura_monster",
    /// bloodtuskwar: <c>anims[{cInf "p:&lt;ally&gt;", tInf "m:1,m:3,m:2"}]</c>). Entity refs are compared, never kept.
    /// </summary>
    private void NoteForeignActsOnTargetsLocked(JObject dataObj)
    {
        if (_fights.Count == 0)
            return;
        var now = CombatClockUtc();
        void Targets(string? caster, string? targets)
        {
            if (string.IsNullOrWhiteSpace(caster) || !caster.StartsWith("p:", StringComparison.OrdinalIgnoreCase) || IsSelfEntityRef(caster))
                return;
            foreach (var t in SplitEntityRefs(targets))
                if (t.StartsWith("m:", StringComparison.OrdinalIgnoreCase) && int.TryParse(t.AsSpan(2), out var mon) && OpenOwnFightLocked(mon, now) is { } fight)
                    NoteForeignActionLocked(fight);
        }
        foreach (var anim in (dataObj["anims"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            Targets(anim["cInf"]?.ToString(), anim["tInf"]?.ToString());
        foreach (var entry in (dataObj["sarsa"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            foreach (var result in (entry["a"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                Targets(result["cInf"]?.ToString() ?? entry["cInf"]?.ToString(), result["tInf"]?.ToString());
    }

    /// <summary>The class's record of a third-party aura; null past the key bound (an application is then counted as overflow).</summary>
    private static CapturedThirdPartyAura? ThirdPartyAuraFor(CapturedClassProfile cls, string name, bool application)
    {
        cls.ThirdPartyMonsterAuras ??= new Dictionary<string, CapturedThirdPartyAura>(StringComparer.Ordinal);
        if (cls.ThirdPartyMonsterAuras.TryGetValue(name, out var aura))
            return aura;
        if (cls.ThirdPartyMonsterAuras.Count >= CapturedClassProfile.MaxThirdPartyAuraKeys)
        {
            if (application)
                cls.ThirdPartyMonsterAurasOverflow++;
            return null;
        }
        return cls.ThirdPartyMonsterAuras[name] = new CapturedThirdPartyAura();
    }
}
