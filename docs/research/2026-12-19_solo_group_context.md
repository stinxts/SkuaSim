# Solo / group context in the Collector (PLAN §3.2 item 19)

Research and plan only, 2026-12-19 (Calamitas). No production code was changed. Every packet key below is quoted from
`%APPDATA%\VibeSkua\SkuaSim\packet_schemas.json` (LastUpdatedUtc 2026-12-19T22:50Z, 336 461 flushes merged); data figures
come from `data\gamedata.json` (schema 10, 119 classes), read only.

## 0. Summary

- The game already tells us, passively, everything needed to label each own result and each fight as **solo** or
  **assisted**: third-party auras on the own player, third-party auras on the target monster, and other players' actions on
  the target all arrive in `ct`. How many other players stand in the own cell is not readable from sampled packet keys
  today, but Skua's own `Map.CellPlayers` / `Map.PlayerCount` (already used by the Collector for `PeakPlayersObserved`)
  give the count without parsing anything new.
- Recommendation: keep `SkillCombatByProfile` as it is (everything, as today) and add a **parallel solo copy with the same
  keys** (`SoloSkillCombatByProfile`), a **solo copy of the fight stats per bench room**, and a small **context census**
  per class and profile. Schema 11 with a no-op migration; old data is "context unknown", never assumed solo.
- Party membership is not needed: no party packet was ever received (`pa`/`pi`/`pr`/`pc`/`pd`/`pp`/`ps` = 0 in the census)
  while own buffs still landed on other players in the same cell.
- Size of the problem in data we already hold: 28.8 % of all own landed results since v7 arrived under at least one
  third-party aura on the own player (ArchPaladin 65 %, Blaze Binder 62 %, Dragon of Time 45 %, Lord of Order 19 %,
  StoneCrusher 16 %; 77 of 108 classes with ≥ 2000 results 0 %). 82.7 % of the fights stored in profile buckets sit in buckets
  whose own damage is under 80 % of the killed HP.

## 1. Packet evidence

### 1.1 What is sampled and counted

Command census (`CommandCounts`), relevant lines:

| Command | Count | What it is | Sampled keys |
|---|---|---|---|
| `ct` | 65 205 268 | combat tick | `a.#.cInf`, `a.#.tInf`, `a.#.cmd`, `a.#.auras.#.{nam,dur,casterType,casterId,passive,stk,t,ts,isNew,icon,cat,val}`, `anims.#.{cInf,tInf,animStr,strFrame,fx,strl}`, `sarsa.#.{cInf,actID,iRes,a.#.{actRef,tInf,type,hp}}`, `m.#.{intHP,intMP,intState,targets}`, `p.<key>.{intHP,intMP,intSP,intState,dLeaf}` |
| `uotls` (json) | 6 320 515 | player state | `unm`, `o{…}`; key census `keys:uotls:other:cmd,o{intState},unm` 1 023 785 and `keys:uotls:other:cmd,o{ID,afk,entID,entType,intHP,intHPMax,intLevel,intMP,intMPMax,intSP,intSPMax,intState,showCloak,showHelm,strFrame,strPad,strUsername,tx,ty,uoName},unm` 23 393 |
| `str:uotls` | 6 020 224 | another player's move/state line | `arg0` (name, redacted), `arg1` (`<str:81>`: content never sampled) |
| `str:exitArea` | 135 583 | a player left the room | none (CountOnly in `ProtocolRegistry.General.cs`); the engine reads its non-numeric parts as names (`PacketCollectorEngine.General.cs` `NotePlayersOfStringPacketLocked`) |
| `moveToArea` | 89 599 | room join | `uoBranch` is an `arr` in `Fields`, its entries are stripped before sampling (`PacketSchemaSampler.RoomPlayerKeys`) and redacted in the raw archive (`"uoBranch":"<REDACTED>"`) |
| `sysxml:in:sys:uER` | 100 150 | SmartFox user entered room | skeleton `action,elements,r,users` with `users: 1`, `elements: "u"` (12 samples) |
| `sysxml:in:sys:userGone` | 97 814 | SmartFox user left room | skeleton `action,elements,r`, `elements: "user"` (12 samples) |
| `sysxml:in:sys:joinOK` | 61 012 | SmartFox room joined | `users` 1 in 10 of 12 samples, 3 (lostruinswar) and 7 (whitemap) |
| `out:moveToCell` | 273 474 | own cell change | — |
| `pa`, `pc`, `pd`, `pi`, `pp`, `pr`, `ps` | **0** | party (client dispatcher names) | CountOnly; never received |

`joinOK` says `users: 1` in battleon, which is never empty: the SmartFox user list is not the AQW room roster. It is not
used below.

### 1.2 (c) Third-party auras on the own player: verified

`ct_sarsa_sample`, icestormunder (another player's heal-and-buff hits the own player):

```
"sarsa":[{"iRes":1,"cInf":"p:<ALLY_4>","actID":87,"a":[{"actRef":"a3","tInf":"p:<ALLY_4>","hp":-606,"type":"hit"},
  {"actRef":"a3","tInf":"p:<SELF>","hp":-878,"type":"crit"}, …]}],
"a":[{"tInf":"p:<SELF>","cmd":"aura+","auras":[{"nam":"Refreshing Rain","casterId":"<REDACTED_ID>","isNew":true,"dur":10,
  "ts":1795266521088,"icon":"iew1","passive":false,"casterType":"p","t":"s"}],"cInf":"p:<ALLY_4>"}, …]
```

`ct_sarsa_sample`, ultraezrajal (Lord of Order "Clarity" from another player on the own player):
`"a":[{"cInf":"p:<ALLY_1>","cmd":"aura+","auras":[{"nam":"Clarity","casterType":"p","dur":10,…,"icon":"i,i,i,i,i,LoO3",…}],"tInf":…}]`,
with `anims[0].tInf = "p:<ALLY_1>,p:<SELF>,p:<ALLY_2>,p:<ALLY_3>"`.

The Collector already classifies these: `TrackAuraCommandLocked` → `CasterKind` files an aura on the own player as
`self` / `ally` / `monster` (`PacketCollectorEngine.Bench.cs` lines 138-158), and `OwnAuraSignatureLocked` writes
`Name@ally` into the v7 signature cells. In today's data: 33 of 119 classes have `OwnAuras` keys ending in `@ally`; the
largest are `Magnitude Mana` (100 107 applications), `Resonance`/`Dissonance` (55 038 each), `Shielded` (48 946),
`Clarity` (16 627), `Hymn of Light` (8 302). `Resonance` is filed `@self` only for StoneCrusher (19 299) and `@ally` for
Dragon of Time (26 296), ArchPaladin (8 512), Lord of Order (6 065), Blaze Binder (4 524): the user's StoneCrusher client
buffing the others. Class-level `SkillCombat.ByActRef[*].CritByOwnAuras` gives the 28.8 % figure of section 0.

### 1.3 (c) Third-party auras on the target monster: verified, not tracked today

`ct_aura_monster`, icestormarena: `{"tInf":"m:9","auras":[{"nam":"Viper's Kiss","icon":"isp1","t":"s","dur":7}],"cInf":"p:<ALLY_1>","cmd":"aura+"}`
and bloodtuskwar: `{"cInf":"p:<ALLY_2>","cmd":"aura+","auras":[{"isNew":true,"nam":"Shadow Smoke","icon":"imp1,ied2","t":"s","dur":8}],"tInf":"m:1"}`
(22 such entries in the samples). `TrackAuraCommandLocked` only keeps monster auras whose caster kind is `self`
(`ApplyMonsterAuraLocked`), so a foreign debuff on the target is invisible to the stored data today.

### 1.4 Other players acting on the target: verified (animations, not damage)

`ct_aura_monster`, bloodtuskwar: `anims:[{"cInf":"p:<ALLY_2>","strl":"sp_ed1","fx":"m","strFrame":"r2","tInf":"m:1,m:3,m:2","animStr":"Castgood"}]`,
`m:{"1":{"intHP":2987},"2":{"intHP":2270},"3":{"intHP":1956}}`, and no `sarsa`. 14 such animations in the samples, and no
sample holds a `sarsa` whose caster is another player and whose target is a monster (every foreign `sarsa` sampled targets
players). So another player's attack on a monster reaches us as an animation (`anims.#.cInf = p:<other>`, `tInf` lists the
monsters), their debuff (`a.#` above) and the monster HP update (`m.#.intHP`), but not as damage numbers.

### 1.5 (a) Other players in the room / cell

- **Not verified from packet keys.** The roster packets exist (`moveToArea.uoBranch`, json `uotls` with a full `o` object
  whose sample has `"strFrame":"Enter","strPad":"Spawn"`, `str:uotls` with `arg1`, `str:exitArea`), but the keys of a
  `uoBranch` entry, the content of `str:uotls arg1` and the shape of `str:exitArea` were never sampled (redacted or
  CountOnly on purpose). A parser on them now would break the "verify before parsing" rule.
- **Verified mechanism without packets:** the plugin already reads `bot.Map.PlayerCount` (Skua API, count only;
  `SkuaSimCollectorPlugin.SamplePlayerCount`, every flush) into `Maps[*].PeakPlayersObserved`. In today's data 78 maps have a
  peak of 1, so the count includes the own player; the bench maps reach 7 (icestormunder, alteonbattle, sepulchurebattle),
  6 (towerofdoom10, swordhavenfalls), 5 (trygve), 4 (classhall), 3 (revenant): groups did stand in the sampler's maps at
  least once. Skua's `IScriptMap` also has `CellPlayers` (SkuaSim mirrors it in `Api/PlayerMapApis.cs` line 115), which
  gives the same count for the own cell.
- **How to verify the packets passively later:** a key-only census in the next batch (section 7, part P3): for each
  `moveToArea`, count entries of `uoBranch` and record their sorted key set (`keys:moveToArea:uoBranch.#:<keys>`); for
  `str:uotls`, record the key names of `arg1` (`k` of each `k:v`, kept only when it matches `^[A-Za-z]{1,16}$`); for
  `str:exitArea`, the part count and part types. No value is kept, so nothing personal enters the file.

### 1.6 (b) Party

No party packet in the census (section 1.1), and no outbound party command (`out:gp…` absent). Yet the own skill in
`ct_party_buff` (bloodtusk, 2026-11-19) lands on others: `anims[0] = {"cInf":"p:<SELF>",…,"tInf":"p:<SELF>,p:<ALLY_1>,p:<ALLY_2>,p:<ALLY_3>"}`
with `aura+` `Shielded` on `p:<ALLY_1>`. So friendly multi-target skills hit players in the cell without a party, and the
party is not the right context. It is not recorded.

### 1.7 A detail to keep in mind (`casterId` is not the entity ID)

`ct_aura_player`, genesisgarden: the own Kathool Adept pet buff has `cInf: "p:<SELF>"` but
`"casterId":"<ALLY_1_ID>"` (the redactor aliases a `casterId` that differs from the own entity ID). `CasterKind` checks
`casterId` before the outer `cInf`, so such an aura can be filed as `ally`. Today's data shows no harm (`Bottom Feeder` and
`Feeding` are filed `@self` only), but the new context must decide "foreign" from the outer `cInf` first and use
`casterId` only when `cInf` is missing.

## 2. Context to record

### 2.1 Signals (per own result, at the packet's arrival time, before the packet's own aura changes, as today)

| # | Signal | Source | State held (RAM only) |
|---|---|---|---|
| S1 | other players in the own cell (and in the room) | Skua `Map.CellPlayers.Count - 1`, `Map.PlayerCount - 1`, read after a join, after an own cell change, and when a roster packet arrives (`uER`, `userGone`, `str:uotls`, `str:exitArea`, json `uotls` with `strFrame`), debounced to one read per 2 s, plus every 5 s while a fight is open | `int? _othersInCell`, `int? _othersInRoom`, `DateTime _rosterReadAt`, `bool _rosterPending` |
| S2 | a third-party aura on the own player | existing `_ownAuras` entries with kind `ally` (outer `cInf` first, section 1.7) | existing |
| S3 | a third-party aura on the result's target | new `_monsterForeignAuras[monMapId]` (name, end) from `a.#` with `cInf = p:<not self>` and `tInf` containing `m:<id>`; `aura-` removes; a missing or 0 `dur` lasts until `aura-`, `clearAuras` or a map change | new, bounded like `_monsterOwnAuras` (256 monsters × 16) |
| S4 | another player acted on the target | `anims.#` with `cInf = p:<not self>` and the monster in `tInf`, or S3, during the open fight | a flag on `FightState` |
| S5 | the own action reached another player | an own `sarsa`/`anims` whose `tInf` lists a `p:` that is not self (presence evidence even if S1 says 0) | per packet |

### 2.2 Labels

- **Result** solo ⇔ S1 known and not pending and 0 others in the cell, no S2, no S3 on its target, no S5 in the packet.
  A packet with several targets is solo only when every target is solo. Unknown when S1 was never read since the join
  (the Collector started in the room) or a roster packet arrived and the new read has not come back. Otherwise assisted.
- **Fight** solo ⇔ every own result of the fight was solo and S4 never fired for its monster.
- **10-s window** solo ⇔ every result in it was solo.
- Errors only push toward "assisted"/"unknown", never toward "solo" (a foreign aura with no end, a pending read, a pet
  aura misfiled as `ally`).

The strict rule counts a stranger idling in the cell as group. That is deliberate: the simulator's assumption is "the
averages hold only the class's own auras", and a passive party-wide effect from a bystander cannot be proved absent. The
census (2.4) shows how much data the strict rule costs per class.

### 2.3 Granularity: recommendation

1. **Per result → `SoloSkillCombatByProfile`** (same key `ClassProfileKeys.SkillKey`, same type `CapturedSkillCombat`).
   The existing bucket keeps receiving everything, exactly as today; a solo result is filed into both. Same type means
   the Core code that reads buckets works unchanged on the solo dictionary, and the merge is the existing `MergeFrom`.
   Implementation note: `RecordSkillCombat` has side effects (`_lastSkillUseUtc`, `_lastUseContext`, interval
   histograms); it must compute once and apply to both buckets, never be called twice.
2. **Per fight and window → the `Fights` of the solo bucket** (comes with the type) **and `CapturedBenchRoom.SoloFights`**
   (a `CapturedFightStats` beside `Fights`), so `class-accuracy --farm` and `class-kpm` can use solo rooms only.
3. **Census → `CapturedClassProfile.Context` and `CapturedSkillCombat.Context`** (one small object, counters only):
   results solo / assisted / unknown; assisted split by cause (S1, S2, S3, S5); fights solo / assisted / unknown / with S4;
   a histogram of the most other players in the cell per fight (keys 0-20, overflow); self-check counters: reads where the
   cell count did not include the own player, results with S2 or S5 while S1 said 0 (contradictions). Presence of the
   census object = "context recorded" (an empty solo dictionary alone could mean either).

Size: `SkillCombatByProfile` is 9.8 MB of 86 MB (compact JSON); the solo copy holds at most as much, less where data is
group. Bench rooms are 4.4 MB; a second `CapturedFightStats` per room is small.

### 2.4 Rejected alternatives

| Alternative | Why not |
|---|---|
| A context suffix on the `SkillCombatByProfile` key (`…\|I61926\|solo`) | Core parses the key (`StatKeyOfSkillKey`, `EndsWith("\|I"+weapon)` in `ClassAccuracy.cs`/`ClassAccuracy.Farm.cs`, `ClassClones`); an older SkuaSim would mis-read or drop the buckets; legacy keys would mean "unknown" by absence of a suffix, an easy mistake. |
| Disjoint dictionaries (solo / group / legacy unknown) | Every consumer of `SkillCombatByProfile` (damage, sustain, clones, accuracy) would need a union accessor; a large Core refactor for no gain now. |
| A counter only (solo share per bucket) | Says how mixed a bucket is but cannot remove the bias from its averages. |
| Hit damage per aura signature (like `CritByOwnAuras` with damage sums) | Signature explosion (bounded keys, "+N" overflow); right tool for Phase 4 buff modelling, not for a solo baseline. |
| Party size | Never observed (section 1.6); buffs do not need a party. |
| Packet roster (`uoBranch` + `str:uotls` + `exitArea`) now | Keys never sampled; parsing them now breaks "verify before parsing". The key census of P3 prepares it; Skua's count is enough meanwhile. |
| SmartFox `joinOK.users` / `uER` counts | `joinOK` says 1 in battleon: not the AQW roster. Kept only as read triggers. |
| Own damage vs killed HP as the classifier | Overkill hides helpers (bench rooms median 1.24x); kept as a diagnostic and as the fallback filter for legacy rooms. |
| Shared kill journal | Covers only the user's own clients, per kill, no strangers. |
| A solo split of `ManaByProfile` | Mana already has cause `ally` and `@ally` signatures at class level (`Mana.ByCause[*].ByOwnAuras`: 3 859 `@ally` keys). Add `SoloManaByProfile` only if MoonLord shows `MeasuredClassMana` reads a cause that third-party auras inflate (director decision, section 8). |

## 3. Privacy check (CLAUDE.md)

- Persisted: counters, histograms of counts, the solo copies of own results. No names, no `uid`/entity IDs, no
  `casterId`, no chat, no timestamps per fight. Map/cell appear only in the existing bench room keys.
- RAM only: the Skua `CellPlayers` list (read for `.Count`, dropped at once, never kept); foreign entity refs from
  `cInf`/`tInf` (compared with the own entity ID, never stored); foreign aura names on monsters with their end time (game data,
  cleared on map change). Other players' names stay in the existing RAM mask set only.
- The new census of P3 keeps key names only, filtered by pattern; `uoBranch` stays redacted in samples and archive; party
  packets stay CountOnly.
- Passive: reading Skua's map API sends nothing (same path as `PeakPlayersObserved`). No packet is sent.

## 4. Schema and merge

- **Schema 11** (`GameDatabase.CurrentSchemaVersion` 10 → 11) with `MigrateToV11` in `Storage/GameDatabaseMigrations.cs`:
  no record changed, nothing deleted, nothing inferred; the new members start empty; log line in the style of v10. The store
  writes its dated backup first, as for every migration.
- Why a bump even though the fields are additive: all clients share one `gamedata.json`. An older Collector would load it,
  drop the unknown members and save it back. `GameDatabaseStore.Inbox.cs` refuses to merge only when the file is newer than
  the Collector (line 146), so the bump is what protects the new data while the user's installed copies are updated.
- Existing data: no `Context` object ⇒ "context unknown". Never treated as solo, not even sampler bench rooms (normal
  botting in the same cells with the same weapon shares their keys).
- Merge (store, inbox, `data\contrib\` via `GameDataContributions`): solo dictionaries merge per key with the existing
  `CapturedSkillCombat.MergeFrom`; `SoloFights` with `CapturedFightStats` merging; census counters and histograms add up,
  bounded keys. A contributor file without the members adds to the total buckets only, which is right (unknown).
- Invariant for Core: the solo copy is a subset of the total bucket. Never add the two.

## 5. Use in SkuaSim.Core (MoonLord, after the data exists)

- `MeasuredClassDamage.Find`: take candidates from `SoloSkillCombatByProfile` when the solo candidates reach `MinUses`;
  else use `SkillCombatByProfile` as today and say so in the report ("damage from group-mixed data: n % solo"). Every run is
  one player today, so solo is the default; Phase 4 picks the total buckets plus explicit buffs.
- `class-accuracy` (single target): compare with the solo fights only; a class with no solo fights is listed as
  "no solo data" and left out of the median, not compared against mixed data.
- `class-accuracy --farm` and `class-kpm`: use `BenchRooms[*].SoloFights`; legacy rooms keep today's overkill rule
  ("shared kills"); the table counts both.
- A class with only group or unknown data is reported, never invented. Whether that fallback is a `Trace.Synthesize` (Violet)
  or a separate "data context" line is for the director (section 8): the data is real, only its context is wrong.
- Phase 4 keeps: the total buckets, `@ally` signatures, `CapturedClassAuraStat` party buffs, the census histograms, and the
  foreign aura names on monsters if the director wants them stored (bounded counts).
- Hypothesis to test once solo data exists, not a conclusion: the simulated damage per attack in the farm rooms is 1.34x the
  real one (PLAN item 20); comparing solo and total averages per bucket will show how much of that gap comes from
  third-party buffs.

## 6. Tests

Collector (`tests/SkuaSim.Collector.Tests`, next free numbers, each from the real anonymized samples named here):

1. Third-party aura on self: `ct_sarsa_sample` icestormunder (`Refreshing Rain`, `cInf p:<ALLY_4>` → `p:<SELF>`), then an own
   `sarsa` on a monster from `ct_sarsa_sample`: the result is in the total bucket, not in the solo one; census cause S2.
2. Foreign debuff on the target: `ct_aura_monster` icestormarena (`Viper's Kiss` on `m:9`, `dur` 7): an own result on `m:9`
   is assisted, on another monster solo (cell count injected 0); after 7 s + grace `m:9` is solo again; `aura-` removes it.
3. Foreign action: `ct_aura_monster` bloodtuskwar (`anims cInf p:<ALLY_2>`, `tInf m:1,m:3,m:2`): fights on m:1-3 close as
   assisted (S4), a fight on another monster stays solo.
4. Own buff on others: `ct_party_buff` bloodtusk (`Shielded` from `p:<SELF>` on `p:<ALLY_1>`…): the aura stays an own aura,
   the packet's results are assisted (S5) even with a cell count of 0, and the contradiction counter rises.
5. Pet aura with a foreign `casterId`: `ct_aura_player` genesisgarden (`Bottom Feeder`, `cInf p:<SELF>`, `casterId <ALLY_1_ID>`):
   filed as own, results stay solo.
6. Unknown and pending: results after the join and before the first cell read are unknown; after `NoteRosterChanged` and
   before the read they are unknown (engine API calls, no packet invented for the trigger).
7. Privacy: the serialized delta of tests 1-6 holds no player name, entity ID or `casterId` value.
8. Merge and migration: two deltas and a contrib file add up; a v10 file loads with no `Context` and migrates to v11 with no
   record changed (idempotent); the existing newer-schema refusal still fires.
9. Determinism: the same sample sequence in two engines gives identical JSON.
10. P3 census: key names only. Open point (section 8): no real `uoBranch` entry exists to feed it; the honest options are
    to test only the filter on the real `uotls` full-object keys, or to wait for the first census.

Core (`tests/SkuaSim.Core.Tests`, `SKUASIM_CORE_ONLY` subset to be named by MoonLord):

1. `MeasuredClassDamage` takes the solo buckets when they reach `MinUses`, else the total ones with the report line; never
   sums both; ordinal key order (determinism).
2. `class-accuracy` single target: a class with only unknown data is listed as "no solo data" and left out of the median.
3. `--farm` / `class-kpm`: `SoloFights` used when present; legacy rooms follow the overkill rule; counts printed.
4. A v11 file with a census but an empty solo dictionary is "context recorded, no solo data", not "unknown".

## 7. Parts, order and size

Next Collector batch (one install when ready; release = signed zip + `.sig`, dist zip; the director asks the user):

| Part | What | Owner | Size | Risk |
|---|---|---|---|---|
| P1 | S2-S5 tracking, result/fight/window labels, `SoloSkillCombatByProfile`, `SoloFights`, census | Calamitas | ~1.5 days | the single-pass refactor of `RecordSkillCombat`; aura bookkeeping bounds |
| P2 | Skua `CellPlayers`/`PlayerCount` reads on triggers, debounce, pending/unknown state, self-check counters | Calamitas | ~0.5-1 day | Flash call cost on 18 clients (debounced, only near fights); `CellPlayers` semantics (self-check) |
| P3 | Key-only census of `uoBranch` entries, `str:uotls arg1` keys, `str:exitArea` shape | Calamitas | ~0.3 day | none beyond the census filter |
| P4 | Schema 11, `MigrateToV11`, merge rules, tests | Calamitas | ~0.5 day | every installed Collector must be updated together (the old ones stop merging, by design) |

After the install and some solo data (the class sampler is solo by design, so a sampler run feeds it quickly):

| Part | What | Owner | Size |
|---|---|---|---|
| P5 | `MeasuredClassDamage` solo selection and report line | MoonLord | ~0.5 day |
| P6 | `class-accuracy` single/farm and `class-kpm` filters, report columns | MoonLord | ~0.5-1 day |
| P7 | New baselines (`class-accuracy`, `--holdout`, `--farm`) on a new snapshot | director | runs |
| Later | Packet roster from the P3 census, if Skua's count proves short; Phase 4 buff modelling | — | — |

Risks overall: classes used mostly in groups (Dragon of Time, ArchPaladin, Blaze Binder) may get little solo data outside
the sampler; the strict rule costs data in public cells; AQW friendly skills reaching other cells is unknown (the
contradiction counter will show it); a foreign aura without `dur` can mark results assisted longer than real (safe side).

## 8. Open decisions for the director

1. Strict solo (no other player in the cell) as recommended, or aura-only solo (bystanders allowed)?
2. Fallback to group-mixed data in Core: Violet `Trace.Synthesize` or a separate report line?
3. Store foreign aura names on monsters (bounded counts) now for Phase 4, or counters only?
4. `SoloManaByProfile` in this batch, or only after MoonLord checks `MeasuredClassMana`?
5. P3 test input (section 6, item 10).
