using Newtonsoft.Json;
using SkuaSim.Collector.Models;

namespace SkuaSim.Collector.Storage;

public sealed partial class GameDatabaseStore
{
    private static void NormalizeLoadedDatabase(GameDatabase db)
    {
        (db.Economy ??= new CapturedEconomy()).Normalize();
        foreach (var quest in db.Quests.Values)
            quest?.RewardStats?.Normalize();
        (db.CombatWorld ??= new()).Normalize();
        db.Classes = new Dictionary<string, CapturedClassProfile>(
            db.Classes ?? new Dictionary<string, CapturedClassProfile>(),
            StringComparer.OrdinalIgnoreCase);
        foreach (var key in db.Classes.Where(p => p.Value == null).Select(p => p.Key).ToList())
            db.Classes.Remove(key);
        foreach (var cls in db.Classes.Values)
            NormalizeClassProfile(cls, nested: false);
        db.Enhancements ??= new Dictionary<int, CapturedEnhancementProfile>();
        foreach (var (patternId, enh) in db.Enhancements)
        {
            if (string.IsNullOrWhiteSpace(enh.Name) || enh.Name.StartsWith("Pattern_", StringComparison.OrdinalIgnoreCase))
                enh.Name = EnhancementPatternCatalog.GetPatternName(patternId);
        }
        db.Procs ??= new Dictionary<int, CapturedProcStat>();

        foreach (var map in db.Maps.Values)
        {
            map.ZoneEvents = new Dictionary<string, CapturedZoneEvent>(
                map.ZoneEvents ?? new Dictionary<string, CapturedZoneEvent>(),
                StringComparer.OrdinalIgnoreCase);
        }
        NormalizeMonsters(db);
    }

    /// <summary>
    /// One class profile as loaded. Schema 11: a top-level profile holds <see cref="CapturedClassProfile.SamplerByPhase"/>
    /// (valid phase names only, each normalized as nested) and no <see cref="CapturedClassProfile.SamplerInfo"/>; a nested one
    /// the reverse. Third-party monster auras keep their bound.
    /// </summary>
    private static void NormalizeClassProfile(CapturedClassProfile cls, bool nested)
    {
        {
            cls.Auras = new Dictionary<string, CapturedClassAuraStat>(
                cls.Auras ?? new Dictionary<string, CapturedClassAuraStat>(),
                StringComparer.OrdinalIgnoreCase);
            cls.StatsByProfile ??= new Dictionary<string, CapturedLevelStatSnapshot>(StringComparer.Ordinal);
            cls.CombatByProfile ??= new Dictionary<string, CapturedPlayerCombatStats>(StringComparer.Ordinal);
            cls.SkillCombat ??= new CapturedSkillCombat();
            cls.SkillCombat.Normalize();
            cls.SkillCombatByProfile = new Dictionary<string, CapturedSkillCombat>(
                cls.SkillCombatByProfile ?? new Dictionary<string, CapturedSkillCombat>(), StringComparer.Ordinal);
            foreach (var key in cls.SkillCombatByProfile.Where(p => p.Value == null).Select(p => p.Key).ToList())
                cls.SkillCombatByProfile.Remove(key);
            foreach (var bucket in cls.SkillCombatByProfile.Values)
                bucket.Normalize();
            cls.Mana ??= new CapturedManaStats();
            cls.Mana.Normalize();
            cls.ManaByProfile = new Dictionary<string, CapturedManaStats>(
                cls.ManaByProfile ?? new Dictionary<string, CapturedManaStats>(), StringComparer.Ordinal);
            foreach (var key in cls.ManaByProfile.Where(p => p.Value == null).Select(p => p.Key).ToList())
                cls.ManaByProfile.Remove(key);
            foreach (var mana in cls.ManaByProfile.Values)
                mana.Normalize();
            cls.Vitals = cls.Vitals?.Normalized();
            cls.Pairing = cls.Pairing?.Normalized();
            if (cls.BenchRooms != null)
                cls.BenchRooms = CapturedBenchRoom.Merge(null, cls.BenchRooms);
            cls.ClassCategory ??= string.Empty;
            cls.OwnAuras = new Dictionary<string, CapturedOwnAuraStat>(
                (cls.OwnAuras ?? new()).Where(p => p.Value != null).Take(CapturedClassProfile.MaxOwnAuraKeys),
                StringComparer.Ordinal);

            var procAuraKeys = cls.Auras.Keys
                .Where(k => WeaponProcCatalog.ResolveProcIdFromAura(k, 0) > 0)
                .ToList();
            foreach (var pk in procAuraKeys)
                cls.Auras.Remove(pk);
        }

        if (cls.ThirdPartyMonsterAuras != null)
        {
            var kept = new Dictionary<string, CapturedThirdPartyAura>(StringComparer.Ordinal);
            foreach (var (name, aura) in cls.ThirdPartyMonsterAuras.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (aura == null || !IsThirdPartyAuraName(name))
                    continue;
                if (kept.Count < CapturedClassProfile.MaxThirdPartyAuraKeys)
                    kept[name] = aura;
                else
                    cls.ThirdPartyMonsterAurasOverflow += aura.Applications;
            }
            cls.ThirdPartyMonsterAuras = kept.Count > 0 ? kept : null;
        }

        if (nested)
        {
            cls.SamplerByPhase = null;
            cls.SamplerInfo ??= new CapturedSamplerPhaseInfo();
            return;
        }
        cls.SamplerInfo = null;
        if (cls.SamplerByPhase != null)
        {
            var phases = new Dictionary<string, CapturedClassProfile>(StringComparer.Ordinal);
            foreach (var (phase, profile) in cls.SamplerByPhase)
            {
                if (profile == null || !SamplerMark.IsPhase(phase))
                    continue;
                profile.Name = cls.Name;
                NormalizeClassProfile(profile, nested: true);
                phases[phase] = profile;
            }
            cls.SamplerByPhase = phases.Count > 0 ? phases : null;
        }
    }

    /// <summary>An aura name as the parser keeps it (non-empty, at most 80 characters).</summary>
    internal static bool IsThirdPartyAuraName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 80;

    private static void NormalizeMonsters(GameDatabase db)
    {
        foreach (var mon in db.Monsters.Values)
        {
            mon.SkillEvents = new Dictionary<string, CapturedMonsterSkillEvent>(
                mon.SkillEvents ?? new Dictionary<string, CapturedMonsterSkillEvent>(),
                StringComparer.OrdinalIgnoreCase);

            // Auto-prune legacy generic auto-attack noise ("Attack1,Attack2") without boss message, aura, or AoE
            var noiseKeys = mon.SkillEvents
                .Where(kv =>
                    string.IsNullOrWhiteSpace(kv.Value.Message) &&
                    kv.Value.MaxTargetsHit <= 1 &&
                    (kv.Value.AurasInSameTick == null || kv.Value.AurasInSameTick.Count == 0) &&
                    (kv.Value.AnimStr.Equals("Attack1,Attack2", StringComparison.OrdinalIgnoreCase) ||
                     kv.Value.AnimStr.Equals("Attack2,Attack1", StringComparison.OrdinalIgnoreCase)))
                .Select(kv => kv.Key)
                .ToList();
            foreach (var nk in noiseKeys)
                mon.SkillEvents.Remove(nk);

            mon.ZoneEvents = new Dictionary<string, CapturedZoneEvent>(
                mon.ZoneEvents ?? new Dictionary<string, CapturedZoneEvent>(),
                StringComparer.OrdinalIgnoreCase);
        }
    }

    private static void MergeClassesAndEnhancements(GameDatabase target, GameDatabase source)
    {
        target.Classes ??= new Dictionary<string, CapturedClassProfile>(StringComparer.OrdinalIgnoreCase);
        target.Enhancements ??= new Dictionary<int, CapturedEnhancementProfile>();

        if (source.Classes != null)
        {
            foreach (var (className, srcCls) in source.Classes)
            {
                if (srcCls == null)
                    continue;
                var key = string.IsNullOrWhiteSpace(srcCls.Name) ? className : srcCls.Name.Trim();
                if (string.IsNullOrEmpty(key))
                    continue;

                if (!target.Classes.TryGetValue(key, out var dstCls))
                {
                    dstCls = new CapturedClassProfile
                    {
                        Name = key,
                        FirstSeenUtc = srcCls.FirstSeenUtc
                    };
                    target.Classes[key] = dstCls;
                }

                MergeClassProfile(dstCls, srcCls, nested: false);
            }
        }

        if (source.Enhancements != null)
        {
            foreach (var (patternId, srcEnh) in source.Enhancements)
            {
                if (patternId <= 0)
                    continue;

                if (!target.Enhancements.TryGetValue(patternId, out var dstEnh))
                {
                    dstEnh = new CapturedEnhancementProfile
                    {
                        PatternID = patternId,
                        Name = !string.IsNullOrWhiteSpace(srcEnh.Name)
                            ? srcEnh.Name
                            : EnhancementPatternCatalog.GetPatternName(patternId),
                        FirstSeenUtc = srcEnh.FirstSeenUtc
                    };
                    target.Enhancements[patternId] = dstEnh;
                }

                if (!string.IsNullOrWhiteSpace(srcEnh.Name) && !srcEnh.Name.StartsWith("Pattern_", StringComparison.OrdinalIgnoreCase))
                    dstEnh.Name = srcEnh.Name;
                else if (string.IsNullOrWhiteSpace(dstEnh.Name) || dstEnh.Name.StartsWith("Pattern_", StringComparison.OrdinalIgnoreCase))
                    dstEnh.Name = EnhancementPatternCatalog.GetPatternName(patternId);
                dstEnh.Observations += srcEnh.Observations;
                if (srcEnh.FirstSeenUtc < dstEnh.FirstSeenUtc)
                    dstEnh.FirstSeenUtc = srcEnh.FirstSeenUtc;
                if (srcEnh.LastSeenUtc > dstEnh.LastSeenUtc)
                    dstEnh.LastSeenUtc = srcEnh.LastSeenUtc;

                dstEnh.PureSetStatsByLevel ??= new Dictionary<int, CapturedEnhancementLevelObservation>();
                if (srcEnh.PureSetStatsByLevel != null)
                {
                    foreach (var (lvl, srcObs) in srcEnh.PureSetStatsByLevel)
                    {
                        if (!dstEnh.PureSetStatsByLevel.TryGetValue(lvl, out var dstObs))
                        {
                            dstEnh.PureSetStatsByLevel[lvl] = srcObs;
                        }
                        else
                        {
                            dstObs.Samples += Math.Max(1, srcObs.Samples);
                            if (!string.IsNullOrWhiteSpace(srcObs.ReferenceClass))
                                dstObs.ReferenceClass = srcObs.ReferenceClass;
                            dstObs.Strength = srcObs.Strength;
                            dstObs.Intellect = srcObs.Intellect;
                            dstObs.Endurance = srcObs.Endurance;
                            dstObs.Dexterity = srcObs.Dexterity;
                            dstObs.Wisdom = srcObs.Wisdom;
                            dstObs.Luck = srcObs.Luck;
                        }
                    }
                }
            }
        }

        target.Procs ??= new Dictionary<int, CapturedProcStat>();
        if (source.Procs != null)
        {
            foreach (var (procId, srcProc) in source.Procs)
            {
                if (procId <= 0)
                    continue;
                if (!target.Procs.TryGetValue(procId, out var dstProc))
                {
                    dstProc = new CapturedProcStat
                    {
                        ProcID = procId,
                        Name = !string.IsNullOrWhiteSpace(srcProc.Name) ? srcProc.Name : WeaponProcCatalog.GetProcName(procId),
                        FirstSeenUtc = srcProc.FirstSeenUtc
                    };
                    target.Procs[procId] = dstProc;
                }

                if (!string.IsNullOrWhiteSpace(srcProc.Name)) dstProc.Name = srcProc.Name;
                dstProc.PlayerHitsWhileEquipped += srcProc.PlayerHitsWhileEquipped;
                dstProc.ProcTriggersObserved += srcProc.ProcTriggersObserved;
                if (srcProc.DurationSeconds > 0) dstProc.DurationSeconds = srcProc.DurationSeconds;
                dstProc.IntervalSamples += srcProc.IntervalSamples;
                dstProc.TotalIntervalMs += srcProc.TotalIntervalMs;
                if (srcProc.FirstSeenUtc < dstProc.FirstSeenUtc) dstProc.FirstSeenUtc = srcProc.FirstSeenUtc;
                if (srcProc.LastSeenUtc > dstProc.LastSeenUtc) dstProc.LastSeenUtc = srcProc.LastSeenUtc;
                if (srcProc.ObservedAuraNames != null)
                {
                    foreach (var an in srcProc.ObservedAuraNames)
                        if (!string.IsNullOrWhiteSpace(an))
                            dstProc.ObservedAuraNames.Add(an);
                }
            }
        }
    }

    /// <summary>
    /// Adds one class profile into another (store, inbox and contributor merges, and the engine's sampler flush). Schema 11:
    /// <see cref="CapturedClassProfile.SamplerByPhase"/> merges per phase one level deep (a nested profile's own phases are
    /// ignored), <see cref="CapturedClassProfile.SamplerInfo"/> adds up on nested profiles only, third-party monster auras
    /// add up within their bound. A source without these members adds to the totals only (unknown, never sampler data).
    /// The source's objects may be moved into the target: never merge one source object into two targets.
    /// </summary>
    internal static void MergeClassProfile(CapturedClassProfile dstCls, CapturedClassProfile srcCls, bool nested)
    {
        dstCls.SamplesObserved += srcCls.SamplesObserved;
        if (!string.IsNullOrWhiteSpace(srcCls.InferredStatModel))
            dstCls.InferredStatModel = srcCls.InferredStatModel;
        if (srcCls.FirstSeenUtc < dstCls.FirstSeenUtc)
            dstCls.FirstSeenUtc = srcCls.FirstSeenUtc;
        if (srcCls.LastSeenUtc > dstCls.LastSeenUtc)
            dstCls.LastSeenUtc = srcCls.LastSeenUtc;

        if (srcCls.Skills is { Count: > 0 })
        {
            CapturedClassSkill.CarryPacketFields(srcCls.Skills, dstCls.Skills);
            dstCls.Skills = srcCls.Skills;
        }
        if (srcCls.Passives is { Count: > 0 })
            dstCls.Passives = srcCls.Passives;

        dstCls.StatsByLevel ??= new Dictionary<int, CapturedLevelStatSnapshot>();
        if (srcCls.StatsByLevel != null)
        {
            foreach (var (lvl, srcSnap) in srcCls.StatsByLevel)
            {
                if (!dstCls.StatsByLevel.TryGetValue(lvl, out var dstSnap))
                {
                    dstCls.StatsByLevel[lvl] = srcSnap;
                }
                else
                {
                    dstSnap.Samples += Math.Max(1, srcSnap.Samples);
                    if (srcSnap.MaxHealth > 0) dstSnap.MaxHealth = srcSnap.MaxHealth;
                    dstSnap.Strength = srcSnap.Strength;
                    dstSnap.Intellect = srcSnap.Intellect;
                    dstSnap.Endurance = srcSnap.Endurance;
                    dstSnap.Dexterity = srcSnap.Dexterity;
                    dstSnap.Wisdom = srcSnap.Wisdom;
                    dstSnap.Luck = srcSnap.Luck;
                    dstSnap.AttackPower = srcSnap.AttackPower;
                    dstSnap.SpellPower = srcSnap.SpellPower;
                    dstSnap.Haste = srcSnap.Haste;
                    dstSnap.CriticalChance = srcSnap.CriticalChance;
                    dstSnap.CriticalMultiplier = srcSnap.CriticalMultiplier;
                    dstSnap.EvasionChance = srcSnap.EvasionChance;
                    if (!string.IsNullOrWhiteSpace(srcSnap.EnhancementSignature))
                        dstSnap.EnhancementSignature = srcSnap.EnhancementSignature;
                    // v5 stu fields: the newest known values (a snapshot without them keeps the older ones).
                    dstSnap.HitChance = srcSnap.HitChance ?? dstSnap.HitChance;
                    dstSnap.Modifiers = srcSnap.Modifiers ?? dstSnap.Modifiers;
                    dstSnap.BaseStats = srcSnap.BaseStats ?? dstSnap.BaseStats;
                    dstSnap.ItemStats = srcSnap.ItemStats ?? dstSnap.ItemStats;
                    dstSnap.WeaponDps = srcSnap.WeaponDps ?? dstSnap.WeaponDps;
                }
            }
        }

        dstCls.StatsByProfile ??= new Dictionary<string, CapturedLevelStatSnapshot>(StringComparer.Ordinal);
        if (srcCls.StatsByProfile != null)
        {
            foreach (var (statKey, srcSnap) in srcCls.StatsByProfile)
            {
                // The same level, rank and gear give the same stats: keep the newest values, add the samples.
                var samples = Math.Max(1, srcSnap.Samples)
                    + (dstCls.StatsByProfile.TryGetValue(statKey, out var old) ? old.Samples : 0);
                dstCls.StatsByProfile[statKey] = srcSnap;
                srcSnap.Samples = samples;
                if (old != null)
                {
                    srcSnap.HitChance ??= old.HitChance;
                    srcSnap.Modifiers ??= old.Modifiers;
                    srcSnap.BaseStats ??= old.BaseStats;
                    srcSnap.ItemStats ??= old.ItemStats;
                    srcSnap.WeaponDps ??= old.WeaponDps;
                }
            }
        }

        dstCls.Combat ??= new CapturedPlayerCombatStats();
        if (srcCls.Combat != null)
            dstCls.Combat.Add(srcCls.Combat);

        dstCls.CombatByProfile ??= new Dictionary<string, CapturedPlayerCombatStats>(StringComparer.Ordinal);
        if (srcCls.CombatByProfile != null)
        {
            foreach (var (combatKey, srcCombat) in srcCls.CombatByProfile)
            {
                if (!dstCls.CombatByProfile.TryGetValue(combatKey, out var dstCombat))
                    dstCls.CombatByProfile[combatKey] = dstCombat = new CapturedPlayerCombatStats();
                dstCombat.Add(srcCombat);
            }
        }

        // v6 per-actRef buckets: the class aggregate never holds per-hit samples, a profile bucket keeps up to the cap.
        dstCls.SkillCombat ??= new CapturedSkillCombat();
        if (srcCls.SkillCombat != null)
            dstCls.SkillCombat.Add(srcCls.SkillCombat, keepSamples: false);
        dstCls.SkillCombatByProfile ??= new Dictionary<string, CapturedSkillCombat>(StringComparer.Ordinal);
        if (srcCls.SkillCombatByProfile != null)
        {
            foreach (var (profileKey, srcSkills) in srcCls.SkillCombatByProfile)
            {
                if (srcSkills == null)
                    continue;
                if (!dstCls.SkillCombatByProfile.TryGetValue(profileKey, out var dstSkills))
                    dstCls.SkillCombatByProfile[profileKey] = dstSkills = new CapturedSkillCombat();
                dstSkills.Add(srcSkills, keepSamples: true);
            }
        }

        // 1.8.0 mana buckets: counters and histograms add up.
        dstCls.Mana ??= new CapturedManaStats();
        if (srcCls.Mana != null)
            dstCls.Mana.Add(srcCls.Mana);
        dstCls.ManaByProfile ??= new Dictionary<string, CapturedManaStats>(StringComparer.Ordinal);
        if (srcCls.ManaByProfile != null)
        {
            foreach (var (manaKey, srcMana) in srcCls.ManaByProfile)
            {
                if (srcMana == null)
                    continue;
                if (!dstCls.ManaByProfile.TryGetValue(manaKey, out var dstMana))
                    dstCls.ManaByProfile[manaKey] = dstMana = new CapturedManaStats();
                dstMana.Add(srcMana);
            }
        }

        // Own HP by cause, quiet timeline (the incoming rows are the newer ones) and test-map rooms: add up, bounded.
        if (srcCls.Vitals != null)
            (dstCls.Vitals ??= new CapturedVitals()).Add(srcCls.Vitals);
        if (srcCls.BenchRooms != null)
            dstCls.BenchRooms = CapturedBenchRoom.Merge(dstCls.BenchRooms, srcCls.BenchRooms);
        if (srcCls.Pairing != null)
            (dstCls.Pairing ??= new CapturedPairing()).Add(srcCls.Pairing);

        // v7: newest category wins; guard counters add up; own-aura timeline adds up (bounded).
        if (ClassCategories.IsKnown(srcCls.ClassCategory))
            dstCls.ClassCategory = srcCls.ClassCategory;
        dstCls.ClassCategory ??= string.Empty;
        dstCls.StatSnapshotsRejectedClassSync += srcCls.StatSnapshotsRejectedClassSync;
        dstCls.StatSnapshotsGatedAfterGearChange += srcCls.StatSnapshotsGatedAfterGearChange;
        dstCls.OwnAuras ??= new Dictionary<string, CapturedOwnAuraStat>(StringComparer.Ordinal);
        if (srcCls.OwnAuras != null)
        {
            foreach (var (auraKey, srcAura) in srcCls.OwnAuras)
            {
                if (srcAura == null || string.IsNullOrEmpty(auraKey))
                    continue;
                if (!dstCls.OwnAuras.TryGetValue(auraKey, out var dstAura))
                {
                    if (dstCls.OwnAuras.Count >= CapturedClassProfile.MaxOwnAuraKeys)
                        continue;
                    dstCls.OwnAuras[auraKey] = dstAura = new CapturedOwnAuraStat();
                }
                dstAura.Add(srcAura);
            }
        }

        dstCls.Auras ??= new Dictionary<string, CapturedClassAuraStat>(StringComparer.OrdinalIgnoreCase);
        if (srcCls.Auras != null)
        {
            foreach (var (auraName, srcAura) in srcCls.Auras)
            {
                if (!dstCls.Auras.TryGetValue(auraName, out var dstAura))
                {
                    dstAura = new CapturedClassAuraStat { Name = string.IsNullOrWhiteSpace(srcAura.Name) ? auraName : srcAura.Name };
                    dstCls.Auras[auraName] = dstAura;
                }
                if (!string.IsNullOrWhiteSpace(srcAura.TargetScope)) dstAura.TargetScope = srcAura.TargetScope;
                if (!string.IsNullOrWhiteSpace(srcAura.Category)) dstAura.Category = srcAura.Category;
                if (srcAura.DurationSeconds > 0) dstAura.DurationSeconds = srcAura.DurationSeconds;
                dstAura.IsPartyBuff |= srcAura.IsPartyBuff;
                dstAura.IsStacking |= srcAura.IsStacking;
                dstAura.MaxStacksObserved = Math.Max(dstAura.MaxStacksObserved, srcAura.MaxStacksObserved);
                if (srcAura.MinValue.HasValue)
                    dstAura.MinValue = dstAura.MinValue.HasValue ? Math.Min(dstAura.MinValue.Value, srcAura.MinValue.Value) : srcAura.MinValue.Value;
                if (srcAura.MaxValue.HasValue)
                    dstAura.MaxValue = dstAura.MaxValue.HasValue ? Math.Max(dstAura.MaxValue.Value, srcAura.MaxValue.Value) : srcAura.MaxValue.Value;
                dstAura.TimesSeen += srcAura.TimesSeen;
            }
        }
        MergeThirdPartyAuras(dstCls, srcCls);
        if (nested)
        {
            if (srcCls.SamplerInfo != null)
                (dstCls.SamplerInfo ??= new CapturedSamplerPhaseInfo()).Add(srcCls.SamplerInfo);
            return;
        }
        if (srcCls.SamplerByPhase == null)
            return;
        foreach (var (phase, srcPhase) in srcCls.SamplerByPhase.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (srcPhase == null || !SamplerMark.IsPhase(phase))
                continue;
            dstCls.SamplerByPhase ??= new Dictionary<string, CapturedClassProfile>(StringComparer.Ordinal);
            if (!dstCls.SamplerByPhase.TryGetValue(phase, out var dstPhase))
                dstCls.SamplerByPhase[phase] = dstPhase = new CapturedClassProfile
                {
                    Name = dstCls.Name,
                    FirstSeenUtc = srcPhase.FirstSeenUtc,
                    LastSeenUtc = srcPhase.LastSeenUtc,
                    SamplerInfo = new CapturedSamplerPhaseInfo()
                };
            MergeClassProfile(dstPhase, srcPhase, nested: true);
        }
    }

    /// <summary>A deep copy through the file format (the engine's double flush must not share one object between two profiles).</summary>
    internal static CapturedClassProfile CloneClassProfile(CapturedClassProfile profile) =>
        JsonConvert.DeserializeObject<CapturedClassProfile>(JsonConvert.SerializeObject(profile, JsonSettings), JsonSettings)
        ?? throw new InvalidOperationException("A class profile did not survive its copy.");

    private static void MergeThirdPartyAuras(CapturedClassProfile dstCls, CapturedClassProfile srcCls)
    {
        dstCls.ThirdPartyMonsterAurasOverflow += srcCls.ThirdPartyMonsterAurasOverflow;
        if (srcCls.ThirdPartyMonsterAuras == null)
            return;
        foreach (var (name, srcAura) in srcCls.ThirdPartyMonsterAuras.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (srcAura == null || !IsThirdPartyAuraName(name))
                continue;
            dstCls.ThirdPartyMonsterAuras ??= new Dictionary<string, CapturedThirdPartyAura>(StringComparer.Ordinal);
            if (!dstCls.ThirdPartyMonsterAuras.TryGetValue(name, out var dstAura))
            {
                if (dstCls.ThirdPartyMonsterAuras.Count >= CapturedClassProfile.MaxThirdPartyAuraKeys)
                {
                    dstCls.ThirdPartyMonsterAurasOverflow += srcAura.Applications;
                    continue;
                }
                dstCls.ThirdPartyMonsterAuras[name] = dstAura = new CapturedThirdPartyAura();
            }
            dstAura.Add(srcAura);
        }
    }

    private static void MergeZoneEvents(Dictionary<string, CapturedZoneEvent> dst, Dictionary<string, CapturedZoneEvent> src)
    {
        foreach (var (key, s) in src)
        {
            if (!dst.TryGetValue(key, out var d))
            {
                d = new CapturedZoneEvent { ZoneSet = s.ZoneSet, Cell = s.Cell };
                dst[key] = d;
            }
            if (!string.IsNullOrWhiteSpace(s.Cell)) d.Cell = s.Cell;
            d.TimesObserved += s.TimesObserved;
            d.IntervalSamples += s.IntervalSamples;
            d.TotalIntervalMs += s.TotalIntervalMs;
            if (s.MinBossHpPercent.HasValue)
                d.MinBossHpPercent = d.MinBossHpPercent.HasValue ? Math.Min(d.MinBossHpPercent.Value, s.MinBossHpPercent.Value) : s.MinBossHpPercent.Value;
            if (s.MaxBossHpPercent.HasValue)
                d.MaxBossHpPercent = d.MaxBossHpPercent.HasValue ? Math.Max(d.MaxBossHpPercent.Value, s.MaxBossHpPercent.Value) : s.MaxBossHpPercent.Value;
        }
    }

    private static void MergeMonsterSkillEvents(Dictionary<string, CapturedMonsterSkillEvent> dst, Dictionary<string, CapturedMonsterSkillEvent> src)
    {
        foreach (var (key, s) in src)
        {
            if (!dst.TryGetValue(key, out var d))
            {
                d = new CapturedMonsterSkillEvent
                {
                    Key = string.IsNullOrWhiteSpace(s.Key) ? key : s.Key,
                    AnimStr = s.AnimStr,
                    Message = s.Message,
                    CasterMapID = s.CasterMapID
                };
                dst[key] = d;
            }
            if (!string.IsNullOrWhiteSpace(s.AnimStr)) d.AnimStr = s.AnimStr;
            if (!string.IsNullOrWhiteSpace(s.Message)) d.Message = s.Message;
            if (s.CasterMapID > 0) d.CasterMapID = s.CasterMapID;
            d.TimesObserved += s.TimesObserved;
            d.IntervalSamples += s.IntervalSamples;
            d.TotalIntervalMs += s.TotalIntervalMs;
            d.MaxTargetsHit = Math.Max(d.MaxTargetsHit, s.MaxTargetsHit);
            if (s.MinHpPercent.HasValue)
                d.MinHpPercent = d.MinHpPercent.HasValue ? Math.Min(d.MinHpPercent.Value, s.MinHpPercent.Value) : s.MinHpPercent.Value;
            if (s.MaxHpPercent.HasValue)
                d.MaxHpPercent = d.MaxHpPercent.HasValue ? Math.Max(d.MaxHpPercent.Value, s.MaxHpPercent.Value) : s.MaxHpPercent.Value;
            if (s.AurasInSameTick != null)
            {
                foreach (var a in s.AurasInSameTick)
                    if (!string.IsNullOrWhiteSpace(a))
                        d.AurasInSameTick.Add(a);
            }
        }
    }
}
