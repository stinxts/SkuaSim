# Class sampler data apart from group data (PLAN §3.2 item 19)

Research and plan only, 2026-12-19 (Calamitas), revised the same day after the user's decision. No production code was
changed. Packet keys are quoted from `%APPDATA%\VibeSkua\SkuaSim\packet_schemas.json` (LastUpdatedUtc 2026-12-19T22:50Z);
data figures come from `data\gamedata.json` (schema 10, 119 classes), read only.

## 0. Decision and summary

**User decision 2026-12-19 (firm):** the solo data is the class sampler's data (`tools/skua/SkuaSim_ClassSample.cs`) and
nothing else. The user never runs solo scripts outside the sampler (the army helps each other), so every other fight in
the data is group data. The Collector must recognise exactly the sampler's fights and keep everything the sampler
reproduces per class apart (performance, KPM, survival and deaths, effects, auras, mana). The simulator's solo calibration
uses only that data.

Recommended design:

- **Signal:** the sampler sets a process environment variable (`SKUASIM_CLASS_SAMPLER`) holding the running phase, its
  regen step and a fresh time stamp, and clears it when the class ends. The Collector plugin is in the same Skua process
  (one game client per process), reads the variable once a second together with Skua's `Manager.ScriptRunning`, and hands
  the phase to the engine. Nothing is sent and no file or port is involved. Several sampler clients and other clients next
  to each other do not see each other's marks. The sampler change is about 10 lines (section 6).
- **Where the data goes:** while the mark is active, the engine's single class accessor (`GetOrCreateClassDelta`,
  `PacketCollectorEngine.StatsAndClasses.cs` line 1110, the only place class profiles are created) writes into a
  sampler sink per phase. At each flush the sink is merged twice: into `Classes[name]` (the totals keep today's meaning,
  sampler data included) and into the new `Classes[name].SamplerByPhase[phase]`, a full `CapturedClassProfile`. So every
  field the Collector records per class (skill buckets, mana by profile, bench rooms, vitals, own auras, pairing, stats)
  gets its sampler counterpart without touching the dozens of write sites.
- **Self-checks** stay counters, never the definition: a sampler fight that saw another player in the room, a third-party
  aura on the own player or on the target, another player acting on the target, a room that is not `map-<6 digits>`, or a
  stale mark is counted per phase.
- **Phase 4 (approved for this batch):** third-party auras on monsters, by aura name with bounded counts, per class.
- **Mana** is part of the sampler profile (approved).
- **Schema 11** with a no-op migration. Existing data is "unknown", never sampler data.
- **Core** takes the sampler view for `MeasuredClassDamage`, `class-accuracy` (single target and `--farm`) and
  `class-kpm`. When a class has none, Core falls back to the mixed data with its own report line, not
  `Trace.Synthesize` (director decision).

Earlier version of this document (same branch, commit `e32cfbf`): a heuristic solo classifier (players in the cell,
third-party aura rules). It is dropped as the definition of solo; its packet evidence now backs the self-check counters
and the Phase 4 auras (section 2).

## 1. How the Collector knows a fight belongs to the class sampler

### 1.1 What already exists between the sampler and the plugin

| Piece | Where | Usable as the signal? |
|---|---|---|
| Same process | The plugin takes `IScriptInterface` from Skua's provider (`SkuaSimCollectorPlugin.cs` line 79, fallback `IScriptInterface.Instance`, a per-process singleton). Skua compiles and runs scripts in its own process, so the sampler and the Collector share one process per game client. | Yes: a process-scoped value is private to one client. |
| Sampler phases | `PhaseKeys()`: `solo`, `farm-icestormunder`, `farm-trygve`, `farm-towerofdoom10`, `farm-revenant`, `hard`, `regen`; `_phase` is set at line 461 and cleared at line 470 (`SampleClass`). Regen steps run through `Step(total, steps, "<name>", …)` (`autoOnly`, `combatNoAttack`, `idle`, `manualRest`, … lines 847-870). | Holds exactly what the Collector needs; today it is only shared through the progress file. |
| Private rooms | `EnsureRoom` joins `map-<random 100000-999999>` and keeps it only while `Bot.Map.PlayerCount <= 1` (lines 757-790). | A cross-check only: the user's army scripts use private rooms too, and solo and regen both run in `/classhall`. |
| Progress file | `class_sample_progress.json`, `clients[<random id>] = {account: <HMAC code>, utc, unit, phase}`, written by `Update()` at most every `HeartbeatSeconds` = 60 (line 40). | Rejected as the signal (1.2 B). |
| Collector's own map data | `PeakPlayersObserved` from Skua `Map.PlayerCount` every flush (`SamplePlayerCount`); `CapturedBenchRoom.BenchMaps` lists the sampler maps (kept in step by Core test 29). | Self-checks only. |
| Local bridge (PLAN item 21) | File-only bridge between Claude and VibeSkua, git-ignored, switch set only by the user, off by default. | No: it serves another purpose and is off by default. Data labelling must work without it. |
| Skua `Manager.ScriptRunning` / `Manager.LoadedScript` | Skua's `IScriptManager` (SkuaSim mirrors both in `Api/SystemSupportApis.cs` lines 183-184). | `ScriptRunning` guards against a stale mark; `LoadedScript` is a self-check. |

### 1.2 Options

**A. A process environment variable set by the sampler (recommended).**
`Environment.SetEnvironmentVariable("SKUASIM_CLASS_SAMPLER", "1|<phase>|<step>|<unix ms>")` (process scope, the default)
at every phase and step start, refreshed in the sampler's `Heartbeat()` (called inside its fight and wait loops), and set to
null when the class ends. The plugin reads it once a second together with `bot.Manager.ScriptRunning`.
- Exact phase and regen step, at about one second's precision.
- Several clients: each process has its own variable, so 18 clients with any mix of sampler and other scripts cannot mix
  up. It relies on one game client per Skua process, which is how the Collector already works (one account, one delta
  file per client).
- Passive: no packet, no file, no port. Nothing personal (no account, no class name: the Collector knows the class itself).
- Robust to a stopped script: the mark counts only while `ScriptRunning` is true and its stamp is at most 30 s old. A
  sampler killed without its `finally` stops counting within 30 s. A new script started inside those 30 s is caught only
  if the 1 s poll sees `ScriptRunning` false in between (Skua stops one script before starting another, but the gap may
  be shorter than a second). The plugin closes that gap by also dropping the mark when `Manager.LoadedScript` changes
  (`LoadedScriptMismatch` counter).
- Cost: about 10 lines in the sampler (section 6) and one read a second in the plugin.

**B. The Collector reads the sampler's progress file.** No sampler change. Rejected for four reasons:
- To find its own entry the Collector must compute the sampler's account code, which needs the HMAC key file
  (`%LOCALAPPDATA%\SkuaSim\class_sample.key`) and the username. That couples the Collector to the sampler's privacy scheme.
- `phase` reaches the file only at the next `Update()`, up to 60 s late, so phase edges would be misfiled.
- 18 clients polling a shared file.
- The file is the sampler's private coordination format and may change with it.

**C. Inference with no sampler change** (`Manager.LoadedScript` ends with `SkuaSim_ClassSample.cs`, plus a private room
`map-<6 digits>`, plus a map-to-phase table). Rejected as the signal:
- Solo and regen share `/classhall`, and the regen steps cannot be told apart.
- It depends on a file name the user can rename.
- It duplicates the sampler's target table (one more thing to keep in step).

It stays as a self-check (`LoadedScriptMismatch` counter).

Also rejected: Skua messenger or IPC objects, named pipes, local ports (ports are forbidden by the bridge decision; pipes
are more machinery for the same result).

### 1.3 How the engine uses the mark

- `NoteSamplerMark(phase, step, stampUtc, scriptRunning)` is called from the plugin through the existing work queue. The
  engine parses the value against `^1\|[a-z0-9-]{1,32}\|[a-zA-Z0-9]{0,24}\|\d{1,15}$` and accepts only known phase names.
  Any other text is ignored and counted, so no free text can enter the data file.
- When the mark changes (on, off, phase or step), the engine cuts cleanly, the same way it does at a map change: open fights
  are abandoned, the damage window chain ends, and own-aura timelines are ended. Results within 2 s after a change are
  counted as boundary results and left out of the sampler profile (`BoundaryResults`).
- The sampler changes rooms between phases, so a map change already separates most phases. The mark adds solo and regen
  (both in `/classhall`) and the regen steps.

## 2. Packet evidence behind the self-checks and the Phase 4 auras

All verified from real samples.

- **Third-party aura on the own player:** `ct_sarsa_sample` icestormunder,
  `{"tInf":"p:<SELF>","cmd":"aura+","auras":[{"nam":"Refreshing Rain",…,"dur":10,…,"casterType":"p"}],"cInf":"p:<ALLY_4>"}`.
  The Collector already files these as `@ally` (`CasterKind`, `PacketCollectorEngine.Bench.cs` lines 138-158). In today's
  data 28.8 % of all own landed results since v7 came under at least one `@ally` aura (class-level `CritByOwnAuras`):
  ArchPaladin 65 %, Blaze Binder 62 %, Dragon of Time 45 %, Lord of Order 19 %, StoneCrusher 16 %. `Resonance` is `@self`
  only for StoneCrusher (19 299) and `@ally` for Dragon of Time (26 296), ArchPaladin (8 512) and Lord of Order (6 065): the
  user's army buffing itself, as the user said.
- **Third-party aura on a monster:** `ct_aura_monster` icestormarena,
  `{"tInf":"m:9","auras":[{"nam":"Viper's Kiss","icon":"isp1","t":"s","dur":7}],"cInf":"p:<ALLY_1>","cmd":"aura+"}`; 22 such
  entries in the samples. Not kept today (`ApplyMonsterAuraLocked` only takes own auras).
- **Another player acting on a monster:** `ct_aura_monster` bloodtuskwar,
  `anims:[{"cInf":"p:<ALLY_2>",…,"tInf":"m:1,m:3,m:2","animStr":"Castgood"}]` with `m.#.intHP` updates and no `sarsa`.
  Their damage numbers never reach us (no sample holds a foreign `sarsa` on a monster); the animation, the debuff and the
  monster HP do.
- **Other players in the room:** Skua `Map.PlayerCount` (includes the own player: 78 maps have a peak of 1). The sampler maps
  have seen up to 7 (icestormunder, alteonbattle, sepulchurebattle), 6 (towerofdoom10, swordhavenfalls), 5 (trygve),
  4 (classhall) and 3 (revenant).
- **Party:** `pa`/`pi`/`pr`/`pc`/`pd`/`pp`/`ps` = 0 in the command census. Own buffs still land on others in the cell
  (`ct_party_buff`: `tInf "p:<SELF>,p:<ALLY_1>,p:<ALLY_2>,p:<ALLY_3>"`). Party is not recorded.
- **`casterId` is not always the entity ID:** `ct_aura_player` genesisgarden, own Kathool Adept pet buff with
  `cInf "p:<SELF>"` and `"casterId":"<ALLY_1_ID>"`. The new third-party checks decide "foreign" from the outer `cInf` first.
- **Roster packets** (`moveToArea.uoBranch` entries, `str:uotls arg1`, `str:exitArea`): never sampled, so not parsed. Part
  P4 adds a key-only census for later.

## 3. Data layout

### 3.1 Sampler profiles

`CapturedClassProfile` gets two nullable members:

- `SamplerByPhase: Dictionary<string, CapturedClassProfile>?`, with the key = sampler phase (`solo`, `farm-<map>`, `hard`,
  `regen`). Each value is an ordinary class profile filled only while the mark was active: `SkillCombat`,
  `SkillCombatByProfile`, `Mana`, `ManaByProfile`, `CombatByProfile`, `StatsByProfile`, `OwnAuras`, `Vitals`, `Pairing`,
  `Auras`, and `BenchRooms` with the existing key `map|cell|MonID|w<weapon>`. Inside a sampler profile rooms are recorded on
  any map, not only `BenchMaps`, so a new sampler target needs no Collector change. A nested profile never has its own
  `SamplerByPhase`.
- `SamplerInfo: CapturedSamplerPhaseInfo?`, set only on the profiles inside `SamplerByPhase`. Counters per phase:
  - marked seconds, own deaths (`playerDeath` on self), first-death delay after the phase start;
  - regen step seconds per step name;
  - `BoundaryResults`, `StaleMarks`, `RejectedMarks`;
  - anomalies: results under a third-party aura on self, results under a third-party aura on the target, fights where
    another player acted on the target, `PlayerCount` reads above 1, a room that is not `map-<6 digits>`,
    `LoadedScriptMismatch`.

Static definitions (`Skills`, `Passives`) arrive when the class is worn in `/classhall`, which happens before the first
phase mark. Core borrows them from the parent profile (section 5), so the sampler needs no "prep" phase.

Size: the sampler fights 3 min per phase, so a phase profile is small next to the totals (`SkillCombatByProfile` is 9.8 MB of
86 MB compact JSON for all of the user's play).

### 3.2 Third-party auras on monsters (Phase 4)

`CapturedClassProfile.ThirdPartyMonsterAuras: Dictionary<string, CapturedThirdPartyAura>?`, with the key = aura name
(≤ 80 chars, at most 64 keys, then an overflow counter). Values: `Applications` (seen on a monster the own class was
fighting) and `OwnResultsUnder` (own landed results on a monster while that aura was on it). It is filled everywhere (army
data is exactly what Phase 4 needs), so the sampler phases get their copy automatically. RAM tracking:
`_monsterForeignAuras[monMapId]`, bounded like `_monsterOwnAuras` (256 monsters × 16). `aura-` removes; an aura with no
`dur` lasts until `aura-`, `clearAuras` or a map change.

### 3.3 Rejected layouts

| Alternative | Why not |
|---|---|
| Per-field sampler twins (`SamplerSkillCombatByProfile`, `SamplerManaByProfile`, …) | Each write site would need a second path, and every new field later a new twin; easy to forget one ("everything the sampler reproduces"). The sink behind the single class accessor covers all fields at once. |
| A phase suffix on existing keys | Breaks the key parsers in Core and old SkuaSim builds; legacy keys would mean "unknown" only by the absence of a suffix. |
| Sampler data only in the sampler profiles (out of the totals) | Changes the meaning of the totals for every existing consumer; nothing gains from it. |
| One sampler profile for all phases | Single-target dummy, AoE farm rooms, boss and regen steps would mix again; Core can merge phases when it wants. |

## 4. Schema, merge, privacy

- **Schema 11** (`GameDatabase.CurrentSchemaVersion` 10 → 11) and `MigrateToV11` in `Storage/GameDatabaseMigrations.cs`:
  no record changed, nothing deleted, nothing inferred, log line in the v10 style; the store writes its dated backup first.
- **Why a bump for additive members:** all clients share one `gamedata.json`. An older Collector would load it, drop the
  unknown members and save it back. `GameDatabaseStore.Inbox.cs` (line 146) refuses to merge only when the file is newer than
  the Collector, so the bump protects the sampler profiles while the installed copies are updated (all of them at once:
  one install when ready).
- **Old data:** no `SamplerByPhase` means unknown. Never sampler, not even today's bench rooms of the sampler maps
  (normal play in the same cells with the same weapon shares their keys). New sampler data needs a sampler run on the
  new Collector (section 8).
- **Merge** (store, inbox, `data\contrib\` through `GameDatabaseStore.MergeInto` used by `GameDataContributions`):
  - `SamplerByPhase` merges per phase with the existing class merge (`MergeClassesAndEnhancements` path), one level deep;
  - `SamplerInfo` counters add up;
  - `ThirdPartyMonsterAuras` adds up, bounded;
  - a contributor file without these members adds to the totals only (unknown).
- **Core invariant:** a sampler profile is a subset of its parent's totals. Never add the two.
- **Privacy:**
  - The mark holds a phase name, a step name and a time stamp. It never holds an account, a character or a class name.
    The engine accepts it only through the regex of 1.3.
  - Persisted: counters, aura names (game data), and the own results the Collector already records.
  - RAM only: foreign entity refs (compared with the own entity ID, never stored), foreign aura end times.
  - The Collector stays passive: reading an environment variable and Skua's manager state sends nothing.
  - Party packets stay CountOnly; `uoBranch` stays redacted; the P4 census keeps key names only.

## 5. Use in SkuaSim.Core (MoonLord, after sampler data exists)

- **Sampler view:** `SamplerView(cls, phases)` merges the chosen `SamplerByPhase` profiles into one temporary
  `CapturedClassProfile` with the store's class merge. It borrows `Skills`, `Passives` and missing `StatsByProfile` entries
  (same key) from the parent, and returns null when the class has no sampler data for those phases.
- `MeasuredClassDamage.Find` (and `MeasuredClassMana`, the sustain and clone lookups) take the view of the fight phases
  (`solo` + `farm-*` + `hard`). Without one they use the totals as today, and the run report prints its own line:
  "class X: no class sampler data, damage from group data (n results)". It is not a `Trace.Synthesize`: the data is real.
- `class-accuracy` (single target) compares with the `solo` phase; `class-accuracy --farm` and `class-kpm` use the
  `farm-*` rooms inside the sampler profiles. A class without sampler data is listed as "no sampler data" and left out of
  the median, never compared with group data. Legacy bench rooms stay available behind an explicit option with today's
  overkill rule, labelled as legacy.
- `hard` gives survival (first-death delay, deaths); `regen` gives HP and mana return per step.
- **Phase 4 keeps:** the totals (army data), `@ally` signatures, `ThirdPartyMonsterAuras`, `CapturedClassAuraStat` party
  buffs.
- **Hypothesis to test, not a conclusion:** the simulated damage per attack in the farm rooms is 1.34x the real one (PLAN
  item 20). Comparing each class's sampler view with its totals will show how much of that gap the army buffs explain.

## 6. What the sampler needs (minimal change)

In `tools/skua/SkuaSim_ClassSample.cs`:

```csharp
private const string SamplerMark = "SKUASIM_CLASS_SAMPLER";
private string? _step;

/// <summary>Tells the SkuaSim Collector in this process which phase runs (phase, regen step, time); null when none.</summary>
private void Mark() => Environment.SetEnvironmentVariable(SamplerMark,
    _phase == null ? null : $"1|{_phase}|{_step}|{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}");
```

- `SampleClass`: `Mark()` right after `_phase = phase;` (line 461) and after `_phase = null;` in the `finally` (line 470).
- `Heartbeat()`: call `Mark()` first, on every call (it is cheap; `Update()` keeps its 60 s rule).
- `Step(…)`: `_step = <name>; Mark();` at its start, `_step = null; Mark();` at its end.
- Check during implementation that every long loop calls `Heartbeat()` at least every 10 s (the fight loop at line 647 and
  the regen wait at line 937 do); otherwise add `Mark()` there.
- No change to targets, phases, the progress file or options. Version bump only for the log (`Outdated()` looks at
  `scriptVersion` 6.0 and older farm rooms only, so nothing is redone).
- Inside SkuaSim the variable is set in the test process; harmless, and a Core sampler test can read it.

## 7. Tests

Collector (`tests/SkuaSim.Collector.Tests`, next free numbers, real anonymized samples):

1. **Routing:** with `NoteSamplerMark("solo")` an own `sarsa` from `ct_sarsa_sample` lands in `Classes[c]` and in
   `SamplerByPhase["solo"]`; without a mark only in the totals.
2. **Stale or stopped:** stamp older than 30 s, or `scriptRunning` false, means no sampler filing, and `StaleMarks` rises.
3. **Phase change:** a change mid-fight abandons the open fight; results in the next 2 s count as `BoundaryResults`; later
   results go to the new phase; `regen` steps are counted per step.
4. **Mana:** own mana samples (`proto_uotls_self`, `proto_stu`) under the mark reach `ManaByProfile` of the phase profile.
5. **Self-checks:**
   - `Refreshing Rain` on self (icestormunder) under the mark: anomaly counter up, the result still filed (the mark is the
     definition);
   - `Viper's Kiss` on `m:9` (icestormarena): `ThirdPartyMonsterAuras["Viper's Kiss"]` and the target anomaly;
   - bloodtuskwar `anims` from `p:<ALLY_2>`: foreign-action anomaly;
   - a `PlayerCount` of 2: anomaly.
6. **Phase 4 outside the sampler:** the same monster-aura sample with no mark fills `ThirdPartyMonsterAuras` of the class
   totals only.
7. **Pet aura:** `ct_aura_player` genesisgarden (`Bottom Feeder`, `cInf p:<SELF>`, `casterId <ALLY_1_ID>`) is not counted
   as third-party.
8. **Mark parsing:** values that break the regex or name an unknown phase are rejected and counted; nothing from them is
   stored.
9. **Merge and migration:**
   - `SamplerByPhase` merges per phase across two deltas and a contrib file;
   - a nested `SamplerByPhase` is ignored;
   - v10 → v11 changes no record and is idempotent;
   - the newer-schema refusal still fires.
10. **Privacy:** the serialized delta of tests 1-8 holds no player name, entity ID or `casterId` value.
11. **Determinism:** the same sample sequence and marks in two engines give identical JSON.
12. **P4 census filter** with the real json `uotls` full-object keys (`ID,afk,entID,…,strFrame,strPad,strUsername,tx,ty,uoName`;
    director decision): only key names that pass the filter are kept, no value.

Sampler (Core suite, `SKUASIM_CORE_ONLY=sampler`): the mark is set at each phase and step start, refreshed, cleared at the
class end; its value matches the regex and holds no account or class name; existing sampler tests and Core test 29 still
pass.

Core (MoonLord):
- `SamplerView` merges phases and borrows the static definitions.
- `MeasuredClassDamage` uses the view when it exists, else the totals with the report line; it never sums both and walks
  keys in ordinal order.
- `class-accuracy` and `class-kpm` list classes without sampler data as such.
- Legacy data is never taken as sampler data.

## 8. Parts, order, size, risks

Next Collector batch (one install when ready; release = signed zip + `.sig`, dist zip; the director asks the user):

| Part | What | Owner | Size |
|---|---|---|---|
| P1 | Plugin reads the mark and `ScriptRunning` every second; engine mark state, clean cuts, sampler sink behind `GetOrCreateClassDelta`, double merge at flush, `SamplerInfo` | Calamitas | ~1.5 days |
| P2 | Third-party auras on monsters (RAM tracking, `ThirdPartyMonsterAuras`), anomaly counters, `cInf`-first rule | Calamitas | ~0.5 day |
| P3 | Schema 11, `MigrateToV11`, merge of the new members, Collector tests | Calamitas | ~0.5 day |
| P4 | Key-only census of `uoBranch` entries, `str:uotls arg1` keys, `str:exitArea` shape | Calamitas | ~0.3 day |
| P5 | Sampler mark (section 6) and its sampler test | Calamitas | ~0.3 day |

After the install: a sampler run on the new Collector (the user), then Core:

| Part | What | Owner | Size |
|---|---|---|---|
| P6 | `SamplerView`, use in damage, mana, sustain and clones, report line | MoonLord | ~1 day |
| P7 | `class-accuracy` (single target, `--farm`) and `class-kpm` on sampler data | MoonLord | ~0.5-1 day |
| P8 | New baselines on a new snapshot | director | runs |

Risks:
- **No sampler data until the sampler runs again on the new Collector.** About 23 min per class with all phases, on
  119 classes, spread over the clients. Until then Core falls back to group data with its report line.
- **Assumption of one game client per Skua process.** It holds for the Collector today (one account, one delta file per
  client). If a host ever ran several clients in one process, the mark would leak between them; the `LoadedScriptMismatch`
  and `PlayerCount` counters would show it.
- Something that holds a class reference across a mark change (aura timelines, open fights): handled by the clean cut of
  1.3; to check in review.
- All installed Collectors must be updated together: the old ones stop merging, by design.
- The `Heartbeat()` frequency in every sampler loop (section 6 check).

## 9. Open points for the director

1. Should the user rerun the class sampler on the new Collector for all classes, or only for the classes the director
   picks first? Without a run there is no sampler data.
2. The 30 s staleness limit and the 2 s boundary: fine as defaults?
3. Keep legacy bench rooms available in `class-kpm` behind an option (labelled legacy), or drop them from the reports once
   sampler data exists?
