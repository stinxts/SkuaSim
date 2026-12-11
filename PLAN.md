# Plan — Offline Test Environment for Skua Scripts ("SkuaSim")

## Objective
An **offline, reproducible, standalone, and detailed** test environment where **any Skua/VibeSkua script** (Army, Core*, Farm, Story, Daily, Ultra, etc.) can be compiled and executed against a **simulated game state**. When a bug report arrives, developers can reproduce the user's exact scenario independently (with zero AI dependency), inspect every API call step-by-step, and verify the fix.

> [!IMPORTANT]
> This does **not** recreate AQW or use Artix Entertainment's assets or servers. Scripts only interact with the game through the Skua API (`IScriptInterface` and related interfaces), so we only need to simulate **that API** and a lightweight in-memory world behind it.

## Architecture

```mermaid
flowchart LR
    A["Any .cs Script (+ //cs_include)"] --> B["Compiler (Roslyn, matching Skua)"]
    B --> C["Compiled Script"]
    C -->|calls| D["FakeScriptInterface (real Skua interfaces)"]
    D --> E["Simulated World & AQW StatEngine"]
    F["Bug Scenario (JSON)"] --> E
    G["Game Data (QuestData.json + Collector DB)"] --> E
    H["Fault Injection (Phase 5)"] --> E
    D --> I["Trace + Report + Avalonia 12 UI"]
```

### Components
| # | Component | Status | Description |
|---|---|---|---|
| 1 | **Collector (`SkuaSim.Collector`)** | ✅ Done (v1) · 🔄 Phase 3.5 corrections | Passive plugin for VibeSkua/Skua that captures maps, cells, monsters, combat damage (`ct.sara[].actionResult`), HoT/DoT (`typ: "d"`), auras & stack counts (`stk`), skill animations (`animStr`), zone events, drop counts, map items, shops, quests, classes/skills/stats (`sAct`/`stu`), enhancements, Awe/Forge proc rates, and cross-session anonymized `packet_schemas.json` into `gamedata.json` (multi-client safe via global `Mutex`). **Phase 3.5 (revised 2026-11-20):** protocol verification, data-quality bug fixes (monster level never captured, quest rewards misattributed as monster drops), schema v2 with passive official drops, real XP/gold per kill and respawn times — see *Collector Correction & Schema v2 Plan*. |
| 2 | **Loader / Compiler** | ✅ Done | Recursively resolves `//cs_include` directives and compiles scripts with Roslyn against the **real Skua assemblies** (`Skua.Core.*`) in collectible per-run `AssemblyLoadContext`s, rewriting time APIs to the virtual clock (`TimeHookRewriter`). |
| 3 | **FakeScriptInterface** | ✅ Core Done | Implements the Skua interfaces (`Player`, `Map`, `Monsters`, `Combat`, `Kill`, `Hunt`, `Inventory`, `TempInv`, `Bank`, `House`, `Quests`, `Drops`, `Shops`, `Skills`, `Boosts`, `Options`, `Config`, `Wait`, `Send`, `Events`, `Flash`, `Stats`, `Lite`, `Accounts`, `Handlers`, `Servers`, etc.) via `ProxyHub`. |
| 4 | **Simulated World & AQW StatEngine** | ✅ Core Done | 3-tier in-memory game state (Scenario → Collector DB + `QuestData.json` → AST-assisted synthesized fallbacks flagged in reports), authentic AQW `StatEngine` (STR/INT/END/DEX/WIS/LCK, Crit, 50% Haste cap, Dodge, class-skill calibration), real AQW boosted gear catalog (`AqwBoostGearCatalog`), Awe/Forge quest unlocks (`EnhancementUnlockCatalog`), and `2x` consumable/server boosts. |
| 5 | **Virtual Clock** | ✅ Done | `bot.Sleep`, `Wait.For*`, `Thread.Sleep`, `Task.Delay`, `DateTime`, and `Stopwatch` advance simulated time deterministically (`same seed = identical outcome`). Supports minutes, hours, days, weeks, and Unlimited (`0`) virtual & real execution limits with multi-day clock formatting (`Xd hh:mm:ss.fff`). |
| 6 | **CLI (`skuasim.exe`)** | ✅ MVP Done | Standalone offline executable: `skuasim db-stats`, `skuasim compile <script.cs>`, `skuasim run <script.cs> --scenario <file.json> --seed 42`. |
| 7 | **Visual UI (`SkuaSim.UI`)** | ✅ Done | Standalone Avalonia 12 desktop dashboard ("Skua without Flash") with adaptive multi-resolution scaling (`Auto`, HD–8K), standardized typography, responsive splitters, live client/AQW combat state, databank class & live stats preview, real AQW boosted equipment picker, Awe/Forge enhancement checklists (with master + per-category `All Weapon`/`All Helm`/`All Cape`), Skua-faithful `Script Options` (`CheckBox` booleans, `MultiOptions` tabs, headers, `Reset Defaults`, `Load Skua .cfg`), color-coded Logs/Errors/Trace (Violet for Synthesized data), and `.md`/`.json` export. |
| 8 | **Multi-Client (Army)** | 🔜 Next (Phase 4) | Up to **20 concurrent simulated players** (`1–20` accounts) sharing rooms, monster HP pools, party buffs/auras, `Goto`/cell tracking, and Army sync files (`*.sync`, `character_locations`, `army-control-jump.json`) on synchronized virtual-clock threads. |
| 9 | **CoreBots CBO, Skua Runtime Options, Live Swaps & Potions** | 🔜 Next (Phase 4) | Scenario-driven `CoreBots.cs` (`CBO_Storage`) + functional `Bot.Options`/`Bot.Lite` overrides (`Solo`/`Farm`/`Dodge`/`Boss` classes & gear, `DisableBestGear`, `DisableAutoEnhance`, `RestCheck`, `PrivateRooms`/`PublicDifficult`, `BankMiscAC`, `ActionDelay`/`HuntDelay`, `AcceptACDrops`, `AggroMonsters`, `SafeTimings`, `HuntPriority`, `ReacceptQuest`), real-time live class & enhancement swaps (`Core.EquipClass`, `Adv.EnhanceItem`), and full Potion/Elixir/Tonic/Scroll simulation (for `UltrasLW` and endgame scripts). |
| 10 | **Fault Injection & Asserts** | ✅ Phase 5 done (2026-11-25) · no-progress detector, scenario faults, scenario asserts + `skuasim test`, data snapshots, diagnostic generator + `skuasim bug-report` | Disconnects, lag spikes, full rooms, failed `Join`, quest failure, dry drop streaks, infinite-loop/regression detection, declarative scenario `asserts`, diagnostic file generator, and bug report templates. |
| 11 | **Replay & Public Release** | 🔜 Planned (Phase 6) | Real session log replay, official Skua parity pass, CLI `--skua-*` flags + `init-scenario`/`merge-data`, baseline starter DB, open-source license, and packaged releases. |

## Game Data Sources (Fidelity)
- **`QuestData.json`** (already available in VibeSkua/Skua): quest definitions, requirements, and rewards.
- **Passive Collector Plugin (`SkuaSim.Collector`)**: runs passively inside VibeSkua/Skua during normal use and saves anonymized maps, cells, monsters, combat telemetry, class skills, observed drop rates, map items, shops, and quests into `gamedata.json` (plus anonymized structural packet samples in `packet_schemas.json`).
- **Automatic Fallbacks**: when data is missing, the simulated world generates plausible defaults (synthesized monsters, AST-inferred targets/shop items, 50% default drop rate, etc.) and explicitly flags every synthesized entity in **Violet** in the UI diagnostics and execution reports.

> [!WARNING]
> **Honest Limitations:**
> - **Windows-only:** scripts such as `CoreBots.cs` reference `System.Windows.Forms`, requiring Windows and `Microsoft.WindowsDesktop.App`.
> - **Data fidelity:** simulation excels at catching **script logic bugs** (control flow, conditions, loops, inventory/bank/quest accounting, purchase math — already validated by catching a real infinite-loop bug in `CoreFarms.SwagTokenA`!). Bugs that depend on **exact server timing, Ultra boss aura/zone choreography, or Flash client quirks** require either Phase 4 (Army/Aura combat simulation) or Phase 6 (real session log replay).

## Phases
| Phase | Deliverable | Status | Outcome |
|---|---|---|---|
| **1 — MVP** | Loader + compiler + core `FakeScriptInterface` + virtual clock + trace | ✅ Done | Scripts compile unchanged (tested up to 171 `//cs_include` files) and run deterministically with detailed reports |
| **2 — Data-Driven World** | Import `QuestData.json` + Collector `gamedata.json` + JSON scenario format + AQW `StatEngine` | ✅ Done | Reproduce specific user states (level, class, real AQW boosted gear, Awe/Forge unlocks, boosts, quests) |
| **3 — Visual Interface (`SkuaSim.UI`)** | Avalonia 12 desktop dashboard ("Skua without Flash") + UX & Collector protocol polish | ✅ Done | Multi-resolution UI (HD–8K), live client/stats state, real AQW gear & enhancement editor, Skua-faithful `Script Options` + `.cfg` import, unlimited virtual & real execution limits, color-coded Logs/Diagnostics/Trace, and `.md`/`.json` export |
| **3.4 — Simulator Robustness** | `KillQuest` AST hints + on-demand monsters on synthesized maps, no-progress (`Stalled`) detector, process-stable hashing + cross-process determinism test, `CLAUDE.md` | ✅ Done (2026-11-20) | Infinite loops on uncaptured maps (e.g. `/lair`, 38 virtual hours) now finish or stop as `Stalled` within the configured virtual time |
| **3.5 — Collector Corrections, Schema v2/v3 & Real Rewards (`SkuaSim.Collector`)** | Protocol verification sampling, monster level/race fix, drop attribution fix, schema v2 with backup, quest-gated `EligibleKills`, passive `monsterDrops`, quest-gated map items, quest reward types, schema v3: real XP/gold/rep per kill, respawn times, quest-set kill counting, room occupancy | ✅ Done (Steps 1–5; item 19 2026-11-25) | Simulator stops inventing monster levels, XP/gold and respawn timers, and stops rolling drops that are actually quest rewards |
| **4 — Multi-Client (Army), Live Loadouts, Potions & Boss/Aura Combat** | Up to 20 concurrent clients, `Solo`/`Farm`/`Dodge`/`Boss` role classes + live class/enhancement swaps, Potions/Elixirs/Tonics/Scrolls (`UltrasLW`), and active aura/zone/Ultra boss combat | 🔜 Next | Test Army scripts (`ArmyFarmerJoeDoAll.cs`), `UltrasLW` potion/taunt teams, and dynamic CBO class/enhancement switching end-to-end |
| **5 — Faults, Asserts & Bug Templates** | Fault injection (lag/disconnect/drop droughts), scenario `asserts`, diagnostic generator & bug report template | ✅ Done (2026-11-25: faults, asserts + `skuasim test`, data snapshots, diagnostic generator + bug report template) | End-to-end workflow: "bug → scenario → reproduce → fix → automated regression test passes" |
| **6 — Replay, OMNISCOPE Unification & Public Packaging** | Real session log replay, official Skua parity, OMNISCOPE SWF/Cross-Ref integration (`wtffidy/VibeSkua`), CLI flags (`merge-data`, `init-scenario`), and release bundle | 🔜 Planned | Reproduce server-dependent edge cases, unify offline map/drop/combat intelligence with OMNISCOPE, and distribute cleanly to external developers |

## Collector Correction & Schema v2 Plan (Phase 3.5 — revised 2026-11-20)
Revised after a data-quality audit of the live `gamedata.json` (13.7k flushes, 821 monsters, ~99k kills) and a review of the OMNISCOPE prompt against the read-only `auqw/Scripts` generator helpers (`DropPacketCollector`, `QuestPacketCollector`, `LocationSwfQuestReader`).

**Audit findings that drive this plan:**
- **Monster level is never captured:** `Level = 0` on all 821 monsters and all 2,666 map spawns. Spawns only come from the live `Bot.Monsters` snapshot (which has no level); the `moveToArea` parser looks for `monbranch`/`intLevel`/`strRace` and has never matched a real packet (likely `monBranch`/`iLvl`/`sRace`, to be confirmed). The unit test passes because it uses an invented packet with the same wrong keys. Consequence: the simulator invents monster levels and computes XP per kill from the *player's* level.
- **Quest rewards are attributed as monster drops:** a `dropItem` within 5 s of a kill (or with no kill at all, via a "first monster in cell" fallback) is credited to a monster. 49 drops on 37 monsters have more drop events than kills (e.g. *Fighter Helm* ×2,953 on *Skeletal Warrior* with 2,329 kills).
- **Quest-gated drop rates are diluted:** 82 drops are below 1 % (e.g. 0.04 %) because every kill counts, quest active or not.
- **Not captured at all:** real XP/gold/class points/reputation per kill (`addGoldExp`, confirmed handled by Skua), per-monster respawn time (simulator uses a fixed 12 s), room `MaxPlayers`.
- **`monsterDrops` has no drop rates:** the official list (`ItemID`, name, `bTemp`, `questGated`, `questObjective`) complements observed rates, it does not replace them. Requests are cell-scoped and `items` arrives either as an array or as an object keyed by ItemID.
- **Modeling:** class combat stats mix all levels and gear (VHL 62 % crit from endgame gear is blended into any VHL scenario); the enhancement profile captured only 1 pattern and is unused by the simulator.

**Step 1 — Protocol verification (sampling only; nothing written to `gamedata.json` changes):** ✅ Done (2026-11-20)
1. ✅ Allowlisted protocol packets sampled into `packet_schemas.json`; personal packets (inventory, bank, friends, chat, login, the player's house) are never sampled; `CharItemID`/`iQtyNow`/`bBank` are redacted.
2. ✅ Command census (names and counts only) + value-free skeletons for unknown commands.
3. ✅ Session played (incl. WeeklyReleaseGeneratorV3 and MergeTemplateHelperV3). **Verified protocol facts:**
   - `moveToArea`: `mondef` { `MonID`, `strMonName`, `intLevel`, `sRace`, `strMonFileName` }, `monmap` { `MonMapID`, `MonID`, `strFrame`, `intRSS` (always `-1`, not a respawn time) }, **`monBranch`** (capital B) { `MonMapID`, `MonID`, **`iLvl`**, `intHP`, `intHPMax`, **`wDPS`** }. No room player cap in this packet.
   - `addGoldExp`: { `typ` (`"m"` monster / `"q"` quest), `id` (MonMapID, monster only), `intExp`, `bonusExp`, `intGold`, `bonusGold`, `iRep`, `bonusRep`, `FactionID` } — the totals **include** the bonus (e.g. `intGold` 2500 with `bonusGold` 1500 = base 1000; `intExp` 625 with `bonusExp` 125 = base 500); `intExp` is `0` at level cap. No class-point key has been observed.
   - Monster respawn arrives as the **string** packet `["respawnMon", "-1", "<MonMapID>"]` (~1 per kill; second element is the room ID); `mtls` { `id`, `o` { `intHP`, `intState`, `intMP` } } carries monster state updates.
   - The client does **not** expose the room player cap: `world.areaData.intMaxPlayers` was missing in all 58 probes. Skua's `Bot.Map.PlayerCount` gives the current occupancy.
   - Items in `dropItem`/`addItems`/`monsterDrops` carry **`sReqQuests`** (IDs of the quests that use the item) — a passive quest-gated signal.
   - `getQuests` rewards: `reward[]` { `ItemID`, `iQty`, `iType`, `iRate` } + `oRewards` item definitions (e.g. `itemsS`).
   - `monsterDrops` { `MonMapID`, `items` keyed by ItemID with `questGated[]`/`questObjective[]` (quest **names**), `sReqQuests`, `bTemp` } — no drop rates.
   - `ccqr` { `QuestID`, `bSuccess`, `rewardObj` { `intExp`, `intGold`, `iCP`, `iRep`, `FactionID`, `intCoins` } }.

**Step 2 — Data bug fixes (using the confirmed keys):** ✅ Done and deployed (2026-11-20)
4. ✅ `moveToArea` parsed with the real keys (case-insensitive, old guesses kept as fallbacks): monster/spawn level from `monBranch.iLvl` (fallback `mondef.intLevel`), race from `sRace`, plus new `WeaponDps` from `wDPS`.
5. ✅ Drop attribution: only the monster killed in the last 5 s is credited (no "first monster in cell" fallback); items arriving within 3 s of a quest turn-in (`tryQuestComplete` / `ccqr`) that are rewards of that quest — or whose quest rewards are unknown — are excluded. `getQuests` rewards are now parsed with `RewardType`/`RatePercent` (also fixes item 12's data source).
6. ✅ Collector test 8 uses real anonymized packets (chaoscrypt `moveToArea`, Elders' Blood `getQuests`, real `dropItem`/`ccqr`/`addItems`).

**Step 3 — Schema v2 (`SchemaVersion: 1 → 2`):** ✅ Done, deployed and live data migrated (2026-11-20)
7. ✅ `GameDatabaseStore` copies a v1 file to `gamedata.v1-backup-<UTC>.json` and migrates it on the next flush (`GameDatabaseMigrations.MigrateToV2`, logged in `MigrationLog`). **Cleanup rules, revised after a dry run on the live data:** only provably wrong records are deleted (52 drops with more drop events than kills). Removing "quest-reward-only" items was dropped — the dry run showed it would delete real drops that are also quest rewards (e.g. Shurpu Blaze Token from Xan, ~78 %). Live data: 1,080 drops kept, 369 temporary quest-required drops marked quest-gated (`unverified`); backup `gamedata.v1-backup-20261120-203127.json` + a manual copy in `SkuaSim\backups\`.
8. ✅ Quest-gated precision: drops carry `QuestGated`, `RequiredQuestIds`, `QuestGatedNames`, `QuestObjectives`, `TrackedDropEvents` and `RateBasis` (`all_kills` / `quest_active_kills` / `unverified`); monsters carry `TrackedKills` and `KillsWhileQuestActive`. Rates are derived in one place (`DropRates.Recompute`) and `EstimatedDropChance` is **null** when there is no trustworthy measurement. The active quest list comes from `Bot.Quests.Active` (RAM only) and nothing is tracked until it is known. Gating follows the server: `sReqQuests` is set for **temporary** quest-required items only (verified on live samples), so the migration marks only temporary items.
9. ✅ Official drops captured passively from `monsterDrops` (items keyed by ItemID or as an array): `IsOfficialDrop`, quest-gated flags and names; observed counts and rates untouched. No active request mode was added.
10. ✅ ~~Room `MaxPlayers` from `world.areaData.intMaxPlayers`~~ — probe always missing; replaced in v3 by peak occupancy (item 15).
11. ✅ Quest-gated map items: `RequiredQuestIds` (from the granted items' `sReqQuests`), `GrantObservations` and `ActiveQuestCounts`.
12. ✅ Quest reward types: `RewardType` (`iType`) and `RatePercent` (`iRate`) on quest rewards (done in Step 2).
- ✅ Simulator side (needed so v2 data is safe to consume): quest-gated drops only drop while one of their quests is active; a known drop without a trustworthy rate uses `World.GenericDropChance` with a Violet `droprate:` warning instead of 0 %. Collector tests 9/9, Core tests 14/14.

**Step 4 — Missing data, schema v3 (`SchemaVersion: 2 → 3`):** ✅ Done and deployed (2026-11-21); live migration happens on the first flush
13. ✅ Per-kill rewards from `addGoldExp` `typ: "m"` → `CapturedMonster.KillRewards`: base XP/gold/rep (total − bonus), min/max/average, `FactionIds`; `0` values (max level / gold cap) are counted in `ZeroExpSamples`/`ZeroGoldSamples` and never averaged. Quest (`typ: "q"`) rewards are not recorded here. Class points: no key observed, not parsed.
14. ✅ Respawn time = kill → `respawnMon` for the same MonMapID (samples outside 0.5 s–10 min discarded; one sample per death) → `CapturedRespawnStats` on the map spawn and on the monster (`Samples`, `MinMs`, `MaxMs`, `AverageMs`).
15. ✅ Room cap: the client path does not exist, so the probe was removed. Maps now store `PeakPlayersObserved` (from `Bot.Map.PlayerCount` on join and every flush; a count, never names), a **lower bound** of the cap, plus `PlayerCountSamples`.
- ✅ Fix: quest-gated denominators double-counted kills made with several required quests active (the per-quest counts were summed). Kills are now keyed by the exact active quest set (`KillsByActiveQuestSet`, e.g. `"8814,8815,9172"`) and a drop's eligible kills are the sum over sets that contain any of its quests. Legacy v2 per-quest counts are frozen and contribute their **maximum** (a lower bound).
- ✅ Migration v2 → v3 (`GameDatabaseMigrations.MigrateToCurrent` runs v1→v2→v3): dated `gamedata.v2-backup-<UTC>.json`, nothing deleted, quest-gated rates recomputed. Dry run on the live data: 24 monsters recomputed, file 7.6 → 8.4 MB (new empty fields). Collector tests 10/10 (test 10 uses real `addGoldExp`/`respawnMon` shapes).

**Step 5 — Quality & infrastructure (collector 1.1.0, 2026-11-22: items 16–18 done, tester release prepared):**
16. ✅ Class combat and stat snapshots split by 10-level band, class rank and enhancement signature (`CapturedClassProfile.CombatByProfile` / `StatsByProfile`, key `L91-100|R10|W9:100|C9:100|H9:100|K9:100`; additive v3 fields). The simulator blends observed crit/dodge/damage/heal only from a compatible profile (`World/ClassCombatProfileMatch.cs`: exact key, else same band + same patterns + rank group 1–3 / 4–9 / 10); the legacy all-gear aggregate `Combat` is kept but no longer blended. Old data has no profiles, so blending restarts from new sessions.
17. ✅ The per-pattern "pure set" enhancement profile is no longer recorded (old data kept); `StatsByProfile` holds the real stats with every slot's pattern and level, which the stats review (Next item 4) can use.
18. ✅ No built-in mirror: the OneDrive/Desktop default is gone; mirrors come from the Mirror File Path option or `mirror_paths.txt` next to the primary file (a local, per-PC file).
19. ✅ (2026-11-25) `monsterDrops` quest **names** (`questGated`) are resolved to quest IDs when `sReqQuests` is empty — in memory at load time (`GameDataCatalog.ResolveQuestGateNames`, before `DropRates.Recompute`), to every quest with that exact name in QuestData.json or the captured quests (names are not unique: "Void Knight Sword Quest" = 5659 and 5662, and `sReqQuests` lists both too); unknown names are listed in `GameDataCatalog.QuestGateNames`, never guessed; gamedata.json is not changed. Checked on the live data: all 23 named drops already carry IDs and every name matches its QuestData quest 1:1, so nothing changes today (it covers future and shared data). Core test 25.
- ✅ **Tester data flow:** `GameDatabase.CollectorVersions` (flushes per collector build, e.g. `1.1.0+19e923d`); plugin **Export for Sharing** (`GameDatabaseStore.ExportForSharing`: dates cut to the day, migration log dropped, random per-install contributor ID in `contributor_id.txt`, `packet_schemas.json` included); `skuasim import-data <zip>` (`Data/GameDataContributions.cs`: rejects own exports, ID-less files, newer schemas and older exports of a stored contributor; stores `data\contrib\<id>.json`); every catalog load merges `data\contrib\*.json` into `gamedata.json` in memory in file-name order (`GameDataCatalog.Contributions`, listed in the trace and `db-stats`). Guide: [docs/COLLECTOR_TESTERS.md](docs/COLLECTOR_TESTERS.md). Core test 18, Collector tests 3/4/10 extended.
- ✅ **PvP:** `GameDatabase.Pvp[map]` from `PVPE` (event counts `team0:kill:Restorer`, player name never read) and `PVPS` (score updates, the final score of each match — scores dropping back or leaving the map ends it — and the ordered event/score sequence, capped at 2,000), to work out the k/m/r/v score keys and the trophy rule.

**Phase 3.6 — The simulator consumes the real data, AE calendar & server resets:** ✅ Done (2026-11-21)

*Findings from the v3 live session that shaped it:* base gold per kill = **3 × monster level** and base XP = **10 × level** on every measured monster of level 1–90 (level-255 event monsters do not follow it); respawn is **~2.4 s** (1.6–3.0 s, 269 samples) vs. the fixed 12 s the simulator used (Artix's [combat update](https://www.artix.com/posts/aqw-combat-improvements/) says "about 3 to 5 seconds"); `wDPS` is **not** a direct damage value (observed hit / wDPS ranges 0.55–3.7, level-dependent); the simulator never granted reputation at all and its rank table was wrong (rank 10 = 100,900 instead of AQW's 302,500); quest reputation/class points are not in `QuestData.json`, only in `ccqr.rewardObj` (base values); accept requirements ignored the house inventory (45 quests need a house item, e.g. Prime Fiend Shard → 9555); dailies never reset; the +100 % gold bonus seen on 2026-11-20 was the AE calendar's "Double Gold Boost 11.20.26", not membership.

*Collector (additive v3 fields, no migration):* `CapturedQuest.ObservedReward` from `ccqr.rewardObj` (`intExp`, `intGold`, `iRep`, `FactionID`, `iCP`, `intCoins` — base values, verified against `addGoldExp`), and `GameDatabase.Factions` (ID → name from `addFaction` and `Bot.Reputation.FactionList`; the player's rank/rep and `CharFactionID` are never stored). Collector test 10 extended.

*Simulator:*
1. ✅ **Respawn:** scenario `world.monsterRespawnSeconds` (now optional; removed from the sample scenarios) > spawn average > monster average > median of measured monsters (Violet) > official ~4 s (Violet).
2. ✅ **Kill rewards:** measured base XP/gold > rule 10×/3× level (Violet), boosts applied on top, gold capped at 100,000,000; reputation per kill when measured for a single faction; class points per kill stay an estimate (Violet, no packet carries them).
3. ✅ **Reputation:** new `GainReputation` (scenario faction > collected name > `Faction #id` Violet), correct rank table `(5·r·(r+1))²` (900 … 302,500), quest rep/CP from `ObservedReward` (Violet note for quests never turned in while collecting).
4. ✅ **House items:** accept requirements count inventory + bank + **house**; the failure message names house items.
5. ✅ **`GetMapItem`:** a captured map item with `RequiredQuestIds` gives nothing unless one of those quests is active (logged).
6. ✅ **Monster damage without combat data:** `wDPS` × the median hit/wDPS ratio of measured monsters within ±10 levels (Violet), then the old level formula.
7. ✅ **Captured quests missing from QuestData:** built from the collector's requirements/rewards (`RatePercent`) and observed base reward instead of an empty quest.
8. ✅ **Start date & server resets:** scenario `startDate` (UTC; default 2026-01-01 12:00 UTC), daily reset 00:00 US Eastern, weekly on Friday, monthly on the 1st (from VibeSkua.Manager: "Daily Reset (00:00 EST)", "Weekly Reset (Fri 00:00 EST)"); quest `Field` `id*`/`iw*`/`im*` decides the period. Report shows the start (UTC + server time) and resets crossed.
9. ✅ **AE calendar:** `skuasim calendar-update` downloads the public https://www.artix.com/calendar/ (the same source as VibeSkua's Calendar tool) into `data\ae_calendar.json`: events with start (`?d=` value, Eastern) and duration read from each boost's page ("72 hour DOUBLE Gold…"; cached on later updates); `calendar-show [--date]`. Scenario `boosts.aeCalendarServerBoosts` (UI checkbox, CLI `--ae-calendar`) applies the double XP/gold/rep/CP active at the virtual time; outside the file's coverage nothing is applied and a warning is shown. The simulator only reads the local file (offline, deterministic; the report shows the file's fingerprint). Resource boosts (Legion Token, Void Aura, Blood Gems…) are recorded but not simulated yet.
10. ✅ UI: "Virtual Start (UTC)" field and "AE Calendar Server Boosts" checkbox. CLI: `--start-date`, `--ae-calendar`, `--calendar`. Core test 15 (fixture data + a real calendar excerpt).

11. ✅ **Reward sources & boost stacking (user rules, 2026-11-21):** XP from quests and kills; class points from kills; gold from quests, kills and **selling** items; reputation from quests. Boosts **add up**: highest gear bonus of the type (same-type gear never stacks) + consumable +100 % + server +100 % — e.g. 1000 rep + server boost = 2000; 1000 XP + XP boost + Awe-scended armor (+50 %) = 2500 (`RewardBoosts.Combine`, also in the editor preview). Matches the live sample 210 gold → 525 (server +100 %, gear +50 %). Selling a gold item now returns 25 % of its shop price (flagged rule until the `sellItem` response is verified; AC items return nothing yet). Kill reputation and quest class points are applied only if the collector ever measures them (never seen so far).
12. ✅ Collector: key-name census per command (`keys:<cmd>:<keys>` in `CommandCounts`, names only) and a full sample category still accepts a never-seen key set, so a new field (e.g. a class-points key) cannot be hidden by per-map samples; `sellItem` sampled for the sell-back value (`intAmount`, `bCoins` verified from its skeleton); `levelUp` { `intLevel`, `intExpToLevel` } recorded as AQW's real XP table (`GameDatabase.XpToNextLevel`), used by the simulator when known (estimate flagged otherwise). **CP found (2026-11-21):** kills of a class below rank 10 carry `iCP` + `bonusCP` in `addGoldExp` (Arctic Wolf lv 15: 150 XP, 45 base gold, 305 CP); recorded per monster in `KillRewards` (`CpSamples`, `AverageBaseCp`) and used by the simulator (estimate flagged otherwise; one sample is not enough for a level rule yet). Sales: the client `sellItem` request (item ID) is paired with the server response (`intAmount`) into `GameDatabase.SellPrices`; the simulator uses the measured amount, else the median sell/price ratio of measured items, else 25 % (flagged). **Verified:** gold items sell for **25 %** of the shop price, rounded up (20 items, e.g. 200,000 → 50,000; Peasant Rags 2 → 1); AC items: public AQW rule (confirmed by the user, 2026-11-22) — **90 % within 24 h of purchase, 25 % afterwards**, rounded up; the simulator tracks the virtual purchase time (items owned at start count as old) and ignores measured AC amounts (they depend on the purchase time the collector cannot see). CP per kill varies for the same monster (Arctic Wolf lv 15: 330–355, avg 346 over 182 kills; Frost Spirit lv 255: 255–405) while XP/gold do not, so CP likely depends on the character (level/rank) — the per-monster average is used. Overnight data (2026-11-22, ~9.5k CP kills): average ~410 and the same 104–455 range on monsters of level 15–255 while an account leveled 11 → 40, i.e. CP does not grow with monster level; **Resolved (2026-11-22):** AQW Wiki rule *CP = 230 + 25 × class rank* (all observed values 255–455 are ranks 1–9; rank 10 earns none), monster level only matters as a penalty when it is below the character — official 2018 note: -5 %/level, none at 20+ ([aq.com](https://aq.com/gamedesignnotes/aqw-patch-notes-7079)); the wiki says -10 %/level from 11 levels. **Penalty verified 2026-11-22** (Shaman rank 1 → 10, monsters lv 5–255): 100 % up to 10 levels below, -10 %/level from 11 levels, 5 % floor, rounded up (`SimWorld.ClassPointsGapRatio`, no longer synthesized). Collector keeps `CpByRankAndLevelGap` / `CpByPlayerLevel` for validation. XP table so far: 11 → 4,600, 12 → 5,450, 13 → 6,450 (the old estimate gave 4,125 / 4,800 / 5,525).

*Not done / limits:* house items are edited in the scenario JSON (`"house": [...]`), like inventory and bank (the editor has no item lists yet). The class rank is one value for the character, not per class (a CoreBots Solo/Farm/Dodge/Boss swap keeps the rank — Phase 4 live class swaps).

**Known data limitations after v2:** v1-era quest-reward contamination that is not provably impossible is kept (not separable); permanent quest items (e.g. Mystic Quills 0.04 %) keep a diluted all-kills rate because the server does not flag them in `sReqQuests`.

**Explicitly deferred:** consumables (Phase 4); map SWF extraction, NPCs, quest IDs from SWF and the explorer UI (Phase 6 / OMNISCOPE).

## Next Implementations (in order) & Open Decisions
**Next, in order:**
1. ~~**Confirm the CP level-gap penalty**~~ — done 2026-11-22 (Shaman rank 1 → 10 in icestormarena): 100 % up to 10 levels below, -10 %/level from 11, 5 % floor (gap 15 = 50 %, 20+ = 5 %), rounded up — the AQW Wiki rule; the 2018 note (-5 %/level) does not match. Keep collecting (XP table, quest `ObservedReward`).
- ✅ **First real-scenario validation (2026-11-22):** `scenarios/shaman_rankup_lv100.json` + `Tools/RankUpEquippedClass.cs` (level 100, Shaman rank 1 → 10, `icestormunder` Frost Spirit): 740 kills, 31.5 virtual minutes, kills per rank 4/10/21/38/61/90/126/170/220 = exactly the AQW rule. It exposed a simulator bug: the class-rank CP table was wrong (rank 4 = 9,000 … rank 9 = 108,000; real 10,000 … 202,500) — fixed to the same `(5·r·(r+1))²` table as reputation. ~~Compare the virtual time with a real timed run~~ — dropped (user, 2026-11-25): real timing depends on ping (120 ms+), stutter, disconnects and server resets, which the simulator does not model; SkuaSim tests script behavior and errors, and the reward math only makes runs realistic.
- ✅ **Leveling validation (2026-11-22):** `scenarios/leveling_lv1_maxxp.json` + `Farm/Leveling.cs` (level 1, XP boost + server boost + Empowered Higure = 3.35×): every kill gives exactly 10 × monster level × 3.35 (Frost Spirit: measured 600 × 3.35 = 2,010) and the script follows the character level room by room (oaklore 1–9 → portalundead 10 → swordhavenundead 11–19 → icestormarena r7/r10/r11/r16 20–60 → battlegrounde 61–74 → icestormunder 75+). The full AQW XP table (AQW Wiki, `World/AqwXpTable.cs`) replaced the old estimate — it matches all 33 levels captured from `levelUp`. **Gap found:** `battlegrounde` and `portalundead` are uncaptured; the synthesized monster in battlegrounde caused 2,385 of 2,944 deaths — collect those maps.
- ✅ **Complete equipment (2026-11-22):** scenario `player.completeEquipment` (default `true`, editor checkbox "Complete Equipment"): empty Weapon / Helm / Cape slots (and an unenhanced class) get basic gear enhanced at the character's starting level with the class pattern (Wizard for casters, Lucky for melee, or the best unlocked Awe/Forge), flagged `gear:complete`; scenario items are never changed; pets are only created for a boost; a weapon is always ensured, even when disabled. Gear is not re-enhanced as the character levels up during a run.
- ✅ **Manual-test candidate (2026-11-22):** `scenarios/sandsea_rep_lv100.json` + `Farm/REP/SandseaREP.cs` (one map, sandsea/Enter, quests 916/917/919/921/922, everything already collected): Sandsea rank 1 → 10 in 303 turn-ins (303 × 1,000 rep), ~596 kills, ~17.5 virtual minutes, no deaths. Fixed on the way: `Bot.Reputation.GetRank` answered rank 10 for a faction the character has no reputation with (made rep farms exit at once) — now rank 1, flagged `factionrank:`; Complete Equipment no longer creates a cosmetic armor (the class is the stat armor slot).
- ✅ **Bug fixed by a user test (2026-11-22, `Story/LordsofChaos/02Escherion(ChiralValley).cs`):** the quest watcher auto-completed every *active* quest instead of only those registered with `Bot.Quests.RegisterQuests`, stealing the turn-ins of scripts that call `EnsureComplete` themselves (map items and single quest drops vanished → infinite Chainsaw Sneevil loop). Now only registered quests auto-complete (as in Skua); the story completes 26/26 quests in ~8 virtual minutes. Also: no cosmetic armor/pet is created for Awe/Forge unlocks, and the `questrep:` note explains the quest itself works normally.
- ✅ **Boss + quest-item fixes from the same user test (2026-11-22):** monsters being fought now report AQW state 2 (`SimMonster.State`; `CoreBots.KillEscherion` switches to the staff on it); new `World/BossMechanics.cs` (Escherion takes no damage while the Staff of Inversion lives); a temporary item that QuestData quests require only drops while one of them is active even if the collector recorded it as a normal drop (its all-kills rate is diluted — "Defeated Escherion" 5/1,040 — so a flagged chance is used instead). The Escherion story now kills the staff, then Escherion, and ends (26/26 quests, ~5 virtual minutes).
2. ~~**Random seed by default**~~ — implemented, then **dropped by the user (2026-11-22)**: AQW answers within the same patterns (monster damage around its average, changed only by effects such as "-X % damage"); randomness that matters for validating a script is mostly drops (low % items, "Supplies to Spin the Wheel"-style reward rates). The default stays fixed (`SimulationRunner.DefaultSeed` = 42); typing another seed tries a different drop luck, and a seed can be drawn on request (UI **Random** button next to the Seed box, CLI `--seed random`) — it stays in the box and is shown in the report, so that run can be repeated. The seed is written in the trace header; the redundant `"seed": 42` was removed from the sample scenarios (same as the default).
- ✅ **Other small items (2026-11-22):** AC items sell back 90 % within 24 h of purchase, 25 % after (public rule, user-confirmed); start at the PC's current time (`startAtCurrentTime`, CLI `--start-date now`, editor "Use PC time"; the report prints the resolved start); **Export Scenario** (`SimWorld.ExportScenario`, report `EndScenario`, CLI `--export-scenario`, Diagnostics "Export Scenario"): the character at the end of a run (level, XP, gold, ACs, class/rank/CP, inventory/bank/house/temp items with enhancements and equipped state, reputation, quest progress, location) becomes a new scenario starting at the end's virtual time, so scripts can be chained; gear is exported exactly as it is (no hidden re-enhance); new scenario fields `player.xp`, `player.classPoints`. Collector: a login (`loadInventoryBig`, content never read) or a username change on the same client resets the RAM-only level/class/rank, so kills right after an account switch are not keyed with the previous account's level (each Skua client runs its own collector; class swaps were already tracked through `updateClass`). Checked: `Farm/Leveling.cs` never re-enhances (the `OnEquipClass` auto-enhance hook is commented out in CoreAdvanced), so keeping the starting enhancement is the script's real behavior.
3. ✅ **Background-thread determinism (found and fixed 2026-11-22):** the same seed does not always repeat a run of a script with background threads — `Farm/Leveling.cs` with a frozen `gamedata.json` and seed 172973672 gave 1,120,206 vs 1,118,136 gold after 60 virtual minutes. CoreBots handlers run on other threads, and their API calls at the same virtual instant interleave in a different order each run (visible in the trace from 2.2 s), so `ctx.Rng` draws can change order. Core test 13 passes because its script has no background threads. ✅ **Fixed 2026-11-22 — managed flows** (`Runtime/SimClock.Flows.cs`): the compiler rewrites the script's `Task.Run` → `SimHooks.Run`, `Task.WaitAll/WaitAny` → virtual-time waits that keep the clock moving, and `new Random()` / `Random r = new()` → a Random seeded from the run seed (CoreBots' quest watchdog uses one). Only one script thread runs at a time: a flow runs when the main thread advances past its wake-up time (time, then creation/yield order), `await Task.Delay` inside a flow waits in place and hands the turn back (a cancelled token wakes it at once), await continuations come back as new flows (`SynchronizationContext`), a flow polling without sleeping yields 250 ms every 500 API calls, and when the script ends the pending flows are cancelled. Fallback, reported as a warning: a flow blocked 2 s of real time on something outside the simulator, or waiting while the main thread is blocked (e.g. `task.Wait()`), runs free. Verified with a frozen `gamedata.json`, each run twice: Leveling (60 virtual min), Escherion story (26/26), SandseaREP (303 turn-ins), RankUpEquippedClass (740 kills) — identical traces, no flow detached; Core test 16 checks the interleaving. Core test 1's safety cap was raised (it relied on the old race to turn the quest in after one kill). Still free-running (rare in scripts): `new Thread(...)`, `Task.Factory.StartNew`, timers, and `.Wait()`/`.Result` on a task from the main thread (falls back after 2 s).
- ✅ **Quest pets & unlock items (2026-11-22, user request):** 946 of 10,345 QuestData quests have accept requirements (317 a quest pet, 188 pets; also weapons, classes, armors, house items); CoreLegion/CoreNation choose whole paths with `Core.CheckInventory("<pet>")` (Paragon Pets → Legion Token quests, Bounty Hunter's Drone Pet, Drudgen the Assistant…). Done: `Data/QuestUnlockCatalog.cs` (item → quests → rewards; stackable requirements such as Legion Token excluded); report section "Paths That Depend on Items the Character Does Not Own" (`SimWorld.Unlocks.cs`, fed by inventory/bank/house queries and failed accepts); **AQW rule (user-confirmed): accept requirements and turn-in items must be in the inventory** — the bank no longer counts, house items count from the house; `Bot.Quests.IsAvailable` now follows Skua's own checks (auqw/Skua `ScriptQuest.IsAvailable`: daily, unlocked, member, level, class points, faction rep, accept requirements in the inventory); **`world.getQuestValue` implemented** (it returned 0, so every `Core.isCompletedBefore` answered "no" — e.g. a Legion member was sent to redo the Legion entry PvP); editor panel "Quest Pets & Unlock Items" (search by item or by what it unlocks, saved to the scenario inventory); `skuasim whatif <script> --add "<item>"` (same seed, with/without; Legion Token farm 20 min: 790 → 1,250 tokens with the Shogun Paragon Pet); user-run `SkuaSim_ExportMyAccount.cs` on the user's Desktop (level, class, member, gold, owned unlock items, quest-slot progress, reputation; no account name) — its output reproduces the pet path in the simulator. Core test 17. Not covered: scripts that read `Bot.Inventory.Items` directly (e.g. CoreLegion's pet-ID table) are not listed in the report section, but the simulation itself still follows their path.
4. **Phase 3.5 Step 5** — ✅ class combat stats by level/gear, enhancement profile, mirror path and the tester data flow (collector 1.1.0); ✅ enhancement stats from the AQW Wiki tables (`World/AqwEnhancementTable.cs`, 2026-11-22: slot totals by level — weapon 200 / armor and helm 150 / cape 120 at level 100 — and each pattern's distribution; the old pool × 33/25/25/17 % estimate gave 23 % too many points; Forge helm/cape passives and proc buffs as on the wiki, e.g. Valiance ×1.3, Spiral Carve +25 % crit for 10 s, Avarice -35 % resistance; mana and hit chance are not modeled); left: quest-name → ID resolution and the class base stat model (validate with `StatsByProfile`) (class base model + enhancement slot weights: observed ~30/25/25/20 vs 33/25/25/17 used).
- **Legion entry & PvP (next, 2026-11-22):** Legion entry per the AQW Wiki ([Undead Warrior](http://aqwwiki.wikidot.com/undead-warrior-armor): 1,200 AC, sells back 1,080 AC in 24 h / 300 AC after; [Dage the Evil's Quests](http://aqwwiki.wikidot.com/dage-the-evil-s-quests#1): 5 quests, all need it in the inventory, 4th = 200 Combat Trophies from [Bludrut Brawl](http://aqwwiki.wikidot.com/bludrut-brawl), 1–10 per match). Collected 2026-11-22: shops 215/216 (prices match the wiki), maps bludrutbrawl (2 Captains, 6 Brawlers, 8 Restorers, lv 255), battleunderb. `Legion/JoinLegion.cs` currently stalls in the PvP: CoreBots.PvPMove walks with the client packet `mtcid <n>` (move to cell by number), which the simulator ignores, and the collector stores cell names only. Steps: (1) ✅ Collector learns cell number → cell name passively (client `mtcid` paired with the cell the character is in 1.5 s later; `CapturedMap.CellNumbers` votes; `mtcid` reply and `PVPE`/`PVPS` sampled; first sessions 2026-11-22/23: 14 bludrutbrawl cells learned, every event so far is `team0` — the script picks a random room, so the character joins alone and always lands on team 0, and the team-0 own-side cells (`Captain0`, `Resource0*`) are never walked); (1b) collector 1.2.0: one record per match (`CapturedPvpStats.Matches`: final score, events, items received from `dropItem`/`addItems` kept apart, with a 20 s grace window after leaving the map) to work out the Combat Trophy rule from matches with and without the adds killed; (2) ✅ simulator (2026-11-23): `mtcid` moves by the collected cell numbers (unknown number: warning, no move); `World/PvpMatchRules.cs` + `SimWorld.Pvp.cs`: Bludrut Brawl match per join, the Team B Captain's death wins and adds min(10, 1 + Restorers + 2 × Brawlers) Combat Trophies straight to the inventory (AQW Wiki PvP page; verified on 26 collected matches: 7 without the Restorers, 10 with them; the PVPS `k` score equals these points), the legacy captured captain "drop" is not rolled, killed NPCs do not respawn (0 respawns in 377 collected kills); a loss (1 trophy, wiki) is not simulated (solo runs cannot lose). Also fixed on the way: `Flash.GetGameObject("world.myAvatar.objData.intCoins"/intGold/intLevel)` returned 0, so every CoreBots AC purchase failed; the `sellItem` packet (CoreBots.SellItem) was ignored. `Legion/JoinLegion.cs` now completes (level 100, 2,000 AC, `messageBoxAnswer: yes`): 29 matches / 203 trophies, Undead Warrior bought and sold back for 1,080 AC, 5/5 quests, ~1 h 10 virtual. Core test 19. Not done: `dagepvp` (Legion Combat Trophy, different rule, being collected), Frost/Chaos Brawl; (3) ✅ (2026-11-24) a purchase from a shop the collector never captured (free there) is flagged: `accost:<item>` "AC cost unknown" for a known AC item (a real account needs the ACs; CoreBots' "costs X AC" prompt never shows at cost 0) and `currency:<item>` when the item itself was never collected; Core test 20 extended. Note: Core test 8 uses a 20 s real-time limit and can fail right after a build on a loaded machine (seen once 2026-11-24; passes on rerun).
- **AQW Wiki as a data source (approved 2026-11-22, options A + B):** (A) game rules are researched on the wiki during development and coded with the page cited (e.g. AC sell-back 90 % / 25 %). (B) ~~`skuasim wiki-update --from <report>` fetches, one page at a time and only on request, the wiki pages of the items/shops a run had to invent (price, currency, sell-back, shops, purchase requirements) into `data\wiki_cache.json` (cached; `--refresh` to re-fetch); simulations read the local file only (offline, deterministic) as a tier below collected data — **scenario > collected > wiki > synthesized** — and the report marks wiki values. Never the whole wiki; a parse failure skips the item. A prebuilt cache of items used by public scripts can ship with the release.~~ **(B) dropped by the user (2026-11-28):** fetching and caching wiki pages around test runs is online work and breaks the offline-suite goal; only (A) stays (rules researched during development, page cited in the code).
- **Server warnings (suggested by another Skua dev, 2026-11-24):** the simulator never raises `ExtensionPacketReceived`, so every CoreBots listener for server warnings is dead code in a run (`MapIsMemberLocked` "is an Membership-Only Map", `MapIsNotAvailableListener` "is not available." / "map is locked until event begins", CoreArmyLite `LockedZoneListener` "a Locked zone.", BuyItem `RelogRequieredListener` strMessage "Item is not buyable. Item Inventory full…" / "Quest Complete Failed: Missing Required Item"), and actions the server refuses succeed (e.g. joining a member map as a non-member). The collector had counted ~652k `warning` and ~7.9k `server` packets without their text. Steps: (A) ✅ collector 1.3.0 (deployed EB505D2CFC44): `GameDatabase.ServerMessages` — anonymized templates of `warning`/`server`/`multiLoginWarning` string packets and JSON `strMessage`/`msg` fields (own name `<SELF>`, names of players seen in rooms `<PLAYER>` from RAM only, quoted text `<Q>`, digits `#`), with the client command sent within 3 s before (`cmd:tfer`, `buyItem`…) and the map; messages after whisper/friend/party/slash commands are never stored; Collector test 10 extended. (A2) collector 1.3.1 (deployed 218A9E827D21): `CapturedServerMessage.TargetMaps` — the map requested by a `cmd:tfer` join, so refused joins name the member-only / locked map. First real data (2026-11-24, 19 templates): `Item already in your Bank.` (20k, after getDrop), `Already have a full stack of that item.` (9k), `Please slow down. Last action was too soon!`, `You cannot do that too soon after combat.`, `"<Q>" is an Membership-Only Map.`, `"<Q>" is not available.`, `"<Q>" map is locked until event begins. Get '<Q>' house item from /BaseCamp to unlock.`, JSON `buyItem` strMessage `Item is not buyable. Not enough Gold` / `Not enough Adventure Coins` / `Bag Item Inventory full`, `acceptQuest` msg `success`, server `The battle has been decided! Team A is victorious!`. (B) ✅ simulator (2026-11-24, `World/ServerMessageTexts.cs` + `SimWorld.ServerMessages.cs`): refused joins (member-only: scenario `world.memberOnlyMaps` + collected TargetMaps; scenario `world.unavailableMaps` / `world.eventLockedMaps` for seasonal maps, which change over time) leave the character in place; purchases refused for gold / AC / a full bag (the bag check now happens before paying); pickups refused when the item is in the bank or at a full stack; success packets for buyItem/acceptQuest; the PvP win message. All reach the script through `ExtensionPacketReceived` as `{"params":{"type":"str"|"json","dataObj":…}}`; report section "Server Warnings & Messages"; `Bot.StopAsync` from an event handler only requests the stop (as in Skua). Verified with CoreBots: `Core.Join("lowe")` as a non-member → MapIsMemberLocked stops the bot in battleon. Core test 20. Not simulated yet (no verified rule): the rate limit "Please slow down", "too soon after combat", "Quest Complete Failed: Missing Required Item" (never observed), accept failures. (C) ✅ scenario fault injection (2026-11-24, `Scenario.Faults` + `World/SimWorld.Faults.cs`, Phase 5 started early): `buyDesync` (AE inventory de-sync text, from CoreBots), `questDesync` ("Quest Complete Failed: Missing Required Item", from CoreBots; ccqr shape unverified), `slowDown`, `tooSoonAfterCombat` (collected texts), `disconnect` (logout + AutoRelogin), `joinFail` (silent), `dropDrought` (next N kills drop nothing), triggered by the Nth / every Nth occurrence of `buy`/`sell`/`turnIn`/`accept`/`join`/`pickup`/`loadShop`/`kill`/`any`, optional `target` and `afterMinutes`; never uses `ctx.Rng` (the rest of the run keeps its luck); start-position and relogin joins are not script actions (no faults, no refusals); report section "Injected Faults". Verified with CoreBots: `JoinLegion.cs` + buyDesync on the Undead Warrior → "Inventory de-sync (AE Issue) detected, relogging", bought on retry, 5/5 quests (`scenarios/joinlegion_faults_lv100.json`). Core test 21.
- ✅ **Scenario asserts & regression suite (2026-11-24, Phase 5, done before Phase 4 so the Army work has a safety net):** scenario `asserts` (`Scenario.Asserts`, `Runtime/ScenarioAssertions.cs`) checked from the finished report only — `outcome`, `item` (`in`, `gained`), `questTurnIns`, `questCompleted`, `level`, `gold`, `coins`, `classRank`, `factionRank`, `kills`, `drops`, `deaths`, `virtualMinutes`, `map`, `mapVisited`, `serverMessage`, `scriptLog`, `warning`, `injectedFaults`, `synthesized`, `synthesizedMaps`, `unimplemented`, with `min`/`max`/`exactly`; an invalid assert fails (never passes silently); on a compile error only `outcome` is evaluated. Report section "Scenario Assertions", UI status bar + Errors & Diagnostics, CLI exit code 4 (with asserts the exit code follows them, so an expected `Stalled` can pass). Scenario `script` field (`skuasim run --scenario x.json` without a script) and `skuasim test [files|folders]` (default `scenarios\`, `--report-dir`). Real scenarios turned into tests: `joinlegion_faults_lv100` (11 asserts: faults, relog, retry buy, quests 789–793, sell-back), `sandsea_rep_lv100` (rank 10, 303 turn-ins), `shaman_rankup_lv100` (rank 10, 740 Frost Spirit kills) — 3/3 pass. Core test 22. **Drift seen while baselining (live `gamedata.json`):** Sandsea now takes ~52 virtual min / 1,772 kills (was ~17.5 min / ~596), Shaman 21.7 min (was 31.5) — the asserted behavior is unchanged; **explained 2026-11-24** (next item: drop attribution). Next: ~~a frozen data snapshot for the suite~~ (done, below), ~~then the diagnostic generator / bug template~~ (done 2026-11-25, below).
- ✅ **Drop attribution from credited kills (2026-11-24, collector 1.4.0, schema v4 — explains the Sandsea drift):** collectors up to 1.3.1 counted every monster death in the room as a kill (also other players' kills: Frost Spirit 10,984 counted vs 7,667 with this client's `addGoldExp`) and credited a drop to the last monster that died, so the quest items of a two-monster cell were split between both monsters (Sandsea, Nov 21 → Nov 24: Bupers Camel Document 22 % from the Camel **and** 26 % from the Creeper, Cactus Creeper Head 28 % / 25 %), halving each real rate → 1,772 kills instead of 682 (the "~596" above was a typo; the Nov 21 report says 682). Fix: a kill counts only when this client receives its `addGoldExp` (typ `m`, MonMapID; sent to every player with a share — damage, aura, debuff — even with 0 XP/gold, so each army client counts its own share and receives its own drops); a drop goes to the last credited kill (5 s); credited kills of different monsters within 500 ms (`DropRates.SimultaneousKillWindowMs`, AoE) are left out with their drops. New counters `CreditedKills`, `AmbiguousCreditedKills`, `CreditedKillsByActiveQuestSet`, `CreditedDropEvents`, `CreditedTrackedDropEvents`; per-drop `RateSource` = `credited` (≥ 50 eligible credited kills, or no legacy rate) / `legacy` (flagged `legacyrate:` in the report) / `credited_absent` (never dropped in ≥ 300 eligible credited kills: not dropped, flagged `absent:`) / `none`. Legacy v1–v3 counters are kept frozen (nothing deleted, user decision). `GameDatabase.DropAttribution` counts ambiguous kills/drops and the kill → drop delay to tune the windows (`order:drop_before_credit` should stay 0). A collector now refuses to write a file with a newer schema (a 1.3.x client still rewrites a v4 file and drops the v4 fields: update every client at once). The simulator loads older files migrated in memory. Collector test 11. Deployed 2026-11-24 (370731882C90). Not bugs (user, 2026-11-24): the Shaman run got faster (31.5 → 21.7 virtual min, same 740 kills) because the collected kill-time data comes from several army accounts sharing kills; "quest completable … nudging quest log" is a message from Skua itself (seen in earlier reports too).
- ✅ **Frozen data snapshots for the suite (2026-11-24, Phase 5):** `skuasim snapshot create [<name>] [--note]` writes `data\snapshots\<name>\` = `gamedata.json` exactly as a run builds it in memory (shared `contrib` data merged, migrated to the current schema, drop rates recomputed), copies of `QuestData.json` and `ae_calendar.json`, and `snapshot.json` (sources with size/SHA-256, contributions, counts, SHA-256 per file); never overwritten. Scenario `dataSnapshot` (name under `data\snapshots\` or folder path) or `--data` on `run`/`test`/`whatif` reads only those files (no live fallback: a missing snapshot fails the run); the report shows `Game Data: snapshot <name> (created …, gamedata <sha>)`, `test` prints it per scenario, and a file changed after creation is warned about. `snapshot list` checks every snapshot. First snapshot `2026-11-24` (1,389 monsters, 274 maps, 504 credited / 550,072 legacy kills); the three suite scenarios are pinned to it — reports identical to the live run of the same moment and between runs. Core test 23.
- ✅ **Real AQW server list (2026-11-24, suggested by another Skua dev — the auqw `FetchandDownloadGameFiles.py` tool):** `Bot.Servers` served three invented servers (wrong IPs/ports, not reported). `skuasim servers-update` downloads the public `https://game.aq.com/game/api/data/servers` (the list the client and Skua read: `sName`, `sIP`, `iPort`, `bOnline`, `iCount`, `iMax`, `bUpg`, `iChat`, `sLang`, `iLevel`, `accessLevel`) into `data\servers.json` (`Data/AqwServerList.cs`, `servers-show`); simulations read only the local file. Scenario `servers` replaces the list (full / offline / member-only cases). Logins that name a server (`Relogin(name/Server)`, `ReloginIP`, `Connect`, `ConnectIP`, `Reconnect`, `EnsureRelogin(name)`) are refused — player left logged out, return false, world trace line — when the server is unknown, offline, member-only for a non-member, or full for a non-member (the live list shows Artix at 1501/1500, so members pass the cap); logins without a server (auto-relogin, `Relogin()`) go back to the current one. Without a list a stand-in is used and reported as synthesized (`servers`) only when the script reads the list or names a server; report line `Server List`. Data snapshots copy `servers.json` (snapshots made before have none: they get the stand-in, never the live file). `iLevel`/`accessLevel` are served but not enforced (meaning unconfirmed). The same tool's client SWF is the `Game4000r9.swf` already traced (still current per `/api/data/gameversion`); its Assets SWF is art only. Core test 24.
- ✅ **Diagnostic generator & bug report template (2026-11-25, closes Phase 5):** `tools/skua/SkuaSim_Diagnostic.cs` is a Skua script the reporter runs on the character that hit the bug (options: reported script, include the script's options, include the bank, output folder; default `DocumentsSkuaSim Diagnosticsdiagnostic_<UTC>_<script>.json`). It writes a scenario: level, XP, gold, ACs, member, class + rank + total CP (`objData.iCP`, the `updateClass` packet's value; kept only when it matches the rank), slots, location, inventory/bank/house/temp items with enhancements and what is equipped (`completeEquipment: false`), story progress (`world.getQuestValue` for every QuestData slot), dailies/weeklies/monthlies done (`world.getAchievement(field, index)`, as CoreBots and Skua's IsDailyComplete read it; quests sharing one flag all read as done, as in AQW), reputation, running boosts (`Boosts.IsBoostActive`), Awe/Forge unlocks (from the unlock quests' slots), 27 client options (never CustomName/CustomGuild) and the reported script's `.cfg` options (`Options:Name` → `Name`, other categories kept). **Privacy:** the character name becomes `Reporter`; guild, password and server are never read; option keys that may hold an account or player name (`player*`, `account`, `username`, `login`, `leader`, `alt`…) and values equal to the character's name are left out (counted in the description). `skuasim bug-report <diagnostic.json> [<script>]` runs it and writes `<diagnostic>.bugreport.md` from `docs/BUG_REPORT_TEMPLATE.md` (`Runtime/BugReportWriter.cs`): reporter sections (✏️), the character, the reproduction (outcome, exception, last 30 script log lines, warnings, server messages), "how much to trust this reproduction" (uncollected maps, invented data, unimplemented API members, items checked but not owned) and asserts to start the regression test from. Simulator additions for it: `world.getAchievement` for quest period fields (other achievement fields keep the old default), `objData.iCP` / `intExp`, `Boosts.IsBoostActive`. Core test 26 runs the diagnostic inside the simulator: every field captured, no private value written, the diagnostic of its own output is the same character, and the bug report is filled. Not captured: CoreBots CBO (`CBO_Storage`, Phase 4), account achievements. **First real diagnostic (2026-11-25, level 100 Shaman, `GrimGaol`):** all fields captured, no account name in the file, total CP read correctly (302,500 at rank 10). It exposed three problems, all fixed: (1) AC items took bank slots in the simulator (the account had 4,074 AC + 187 non-AC items for 210 slots, so every `ToBank` failed); AC items no longer use bank space (`SimWorld.BankUsedSlots`, `Bank.UsedSlots`), as CoreBots assumes; (2) a script typed as a bare name (`GrimGaol`) was not found, so its options were left out; the diagnostic and the CLI now look it up by file name under `Scripts` (one match); (3) 2,749 diagnostic items unknown to the collector were reported as invented; an item the scenario gives in full (ID, name, category, max stack) is now scenario data. The diagnostic also keeps each item's `meta` (scenario `ItemSetup.Meta`, exported too), so equipped boost gear applies its real boosts. **Second real diagnostic (`Prototypes/Grimgaol.cs`, 2026-11-25):** the script was resolved and its 9 saved options copied (no name-like keys in that `.cfg`), 690 items carry their meta. The run reaches the Boulder quests (9374–9376 in `infernalarena` done) and then stalls: `Scythe of Azalith` comes from merge shop 2334, never collected (loaded empty), so 9464/9465 cannot be accepted and the script relogs forever. Fixed on the way: the `%xt%zm%house%` packet (CoreBots sends the character home after a relogin) now joins the house, and the bug report lists uncollected shops next to uncollected maps. To reproduce past that point, shop 2334 must be collected. **Third real diagnostic (2026-11-25, shop 2334 collected):** the merge now starts, then farmed Na'al for 6 virtual hours with no Champion's Seal. Two farm-target bugs, both fixed (Core test 27): the character's 3 real-game active quests (needing Dark Gem, Icewing Warrior Defeated) made `CurrentlyFarmedItems` skip the hunted, pickup-registered items, so no drop was synthesized for the merge ingredient; and an uncaptured map item (gaolcell 12328) was assumed to give an old quest's item instead of `Boulder Struck`. Active quests are now ordered by the run's acceptance (last accepted first, scenario quests after, by ID) and hunted items are always added. The run now farms the ingredients, buys the Scythe, completes 9464/9465, buys J6's Hammer and reaches the Grimskull Trolling rep farm, where it stops on data: gaolcell cells `r3`–`r12a` and their monsters were never collected (and `hyperspace` is synthesized).
5. **AE resource boosts** (Legion Token, Void Aura, Blood Gems, Spirit Orbs…): map each boost to the items/quests it doubles, then simulate them with the calendar.
6. **Phase 4** — after the design discussion below. **Order (user decision, 2026-12-10):** the one-client mode comes
   first: the class remodeling (catalog → mechanics spec → collector verification, below) runs until one client plays
   like AQW itself; only then the multi-client (Army) phases start.

**Open decisions (to discuss before implementing):**
- **Phase 4 architecture:** a clock coordinator for up to 20 clients (today one script thread drives `SimClock`) and per-account RNG streams (per-system streams exist since 2026-12-10: `SimContext` `CombatRng`/`DropRng`/…), so multi-client runs stay deterministic. Start with 2 clients.
- ~~**Background-thread determinism**~~ — done (managed flows, Next item 3); the 2 s wall-clock fallback remains only for threads outside the turn order.
- ~~**Start date**~~ — done in Phase 3.6 (scenario `startDate`, server resets, AE calendar).
- ~~**Boost stacking**~~ — additive (user rule, consistent with the live data); implemented.
- ~~**Active `getMonsterDrops` mode:**~~ — decided 2026-11-25 (user): the Collector stays passive; the requests come from a separate, opt-in Skua script, `tools/skua/SkuaSim_Harvester.cs` (below), throttled like the generators.

**Data harvester (2026-11-25, user request):** an army of 4–7 accounts gathers data for the Collector on purpose. **Removed 2026-12-09 (user decision):** the Harvester, the Class bench and their plan commands were deleted (in git history before that date); a new test format will replace them.
- ✅ **Layer A: visits (2026-11-25).** `skuasim harvest-plan` (`Data/HarvestPlan.cs`) parses every script under `Scripts\` (syntax only, ~20 s for ~2,000 files; `Cached-Scripts` skipped) for literal maps (`Join`/`KillMonster`/`HuntMonster`/`HuntMonsterMapID`/`BuyItem`, CoreStory `KillQuest`/`MapItemQuest`/`BuyQuest`), shops (`BuyItem`, `Shops.Load`) and quests (`EnsureAccept`/`EnsureComplete`/`RegisterQuests`/`KillQuest`/…), and keeps what the data (with shared data) still lacks: maps never captured, monsters without an official drop list, uncaptured shops (on the map they are bought on), uncaptured quests (20 per stop). Priority = scripts using it (×3 when the map was never captured) + monsters without a drop list + 2 × missing shops. Writes `%LOCALAPPDATA%\SkuaSim Harvest\harvest_plan.json` (first Documents; moved 2026-11-25 because OneDrive sync locked the shared progress file and stopped 7 of 8 clients; busy-file writes are now also retried). First real plan: 1,036 maps used (719 never captured, 295 with drop-list gaps), 195/286 shops and 6,051/7,225 quests missing → 1,333 stops. `tools/skua/SkuaSim_Harvester.cs` works through it: join (public room, private on retry or by option), jump through the cells (cutscene/blank cells skipped), send `getMonsterDrops` once per monster type from its cell, load the shops and quests, 1 s between requests. Every client claims stops from one shared `harvest_progress.json` under a mutex (stale claims after 20 min, own claims released on stop), so any number of clients split the plan and a restart resumes. It never fights on purpose, accepts/completes quests or buys; the progress file holds no character name. Core test 28. **Fix (2026-11-25):** the claim owner was `client-<process id>`, but VibeSkua 2 (one window, one tab per account, "Load Script to All" + "Start All") apparently runs every client's script in one process, so all 7 clients shared one ID, claimed the same stop and visited maps together one at a time; the owner is now process + thread + a random number per script start.
- ✅ **Layer B: drop-rate sampling (2026-11-25).** Drops are shared per kill (user: one roll, every participant gets it), and each client's Collector records its own kills and drops, so clients in one room record one kill N times: the rate stays right but `MinCreditedKillsForRate`/`MinCreditedKillsForAbsence` would be reached after 1/N of the real kills (a rare item could be marked absent). So sampling is **one client per monster, alone in a private room** (N independent kills per hour), not the army together. `harvest-plan` adds sample stops from the (map, monster, item) the scripts farm (`KillMonster(..., item)`, `HuntMonster(map, monster, item)`), only for monsters whose map spawn **and official drop list** are captured (the list flags quest-gated items; an unflagged quest item sampled without its quest would end up "absent"), only official, non-quest items (not temp, not `sReqQuests`, not a QuestData temp requirement), until 10 credited drops or 300 eligible credited kills. Key `sample:<map>:<monsterId>:<measured kills>`, so the next plan asks again where the rate is still open. First real plan: 32 sample stops (369 farmed items quest-gated, 2,492 farmed monsters waiting for layer A). Harvester option `SampleDrops`: private room, the equipped class's skills, `KillsPerStop` (100), drops rejected unless `PickUpDrops` (the Collector still counts them; items never reach max stack); an item already at max stack in the inventory is skipped; gives up as "too strong" after 5 deaths or a 2-minute kill. Visits now stop a map after 3 refused jumps in a row (doomvault: "No skipping ahead") and turn `SkipCutscenes` on. Next: a group pass for "too strong" monsters (army in one room, counted once), and quest-gated sampling with quests the account can accept.
- ✅ **Blocked maps, cleared rooms, starting over (2026-11-25, user request).** Visits clear the current room with the equipped class when a jump ahead is refused, then try again (option `ClearLockedRooms`, on; gives up as too strong like sampling). `harvest-plan` writes `harvest_blocked.txt` from the progress: refused joins classified by the server message the Collector stored for that map (`TargetMaps`: member-only, event-locked, "not available", room full; no message = locked by story/quest progress or another requirement), monsters too strong, other failures, and for the locked maps the story scripts that reach them (`Story/` first), ordered so each pick opens the most maps — to run with the VibeSkua Army Scheduler. The harvester never tries to force a locked quest (user decision). `--retry-failed` clears failed stops (dated copy), `--reset` archives the progress, `--all` plans everything the scripts use, also what is captured (the Collector only adds up); reset/retry refuse while a claim is younger than 20 min (`--force`). `HarvestPlanFromScratch.bat` (`--all --reset`, asks first) and `HarvestRetryFailed.bat`. `Data/HarvestProgress.cs`; Core test 28. **Skills fix (2026-11-26):** Skua loads skills only for classes listed in AdvancedSkills.json / UserAdvancedSkills.json (`ClientFileSources.SkuaAdvancedSkillsFile`; there is no "generic" entry), so a client whose class was missing or unknown only auto-attacked and marked monsters "too strong" (level 75 account: 5 deaths on Taro Blademaster, Nulgath, Onyx Lava Dragon). A generic `1 | 2 | 3 | 4` fallback was tried and dropped the same day (user: run something real, not a stopgap; the problem also persisted): the harvester now includes CoreBots, calls `Core.SetOptions()` at start / `SetOptions(false)` at the end, and fights with `Core.EquipClass(ClassType.Solo)` — the account's CBO Solo class with its AdvancedSkills.json set and use mode, like every other script — and logs the class it uses. The simulator gained `Skills.StartAdvanced` (= LoadAdvanced + Start). **Death fix (2026-11-26):** in the real runs the skills stopped after a death and came back only at the next stop (user: they resumed after changing room), and `Wait.ForTrue(Alive, 40)` (tries, not seconds) gave up before the respawn, so the loop went on dead and one death counted as several. After a death the harvester now waits up to 60 s for the respawn, counts one death, restarts the skills through `EquipClass` and jumps back; before each kill it restarts them if the skill timer is off. **Story playlist (2026-11-26):** `harvest-plan` also writes `harvest_story_playlist.json`, the story scripts of `harvest_blocked.txt` in the same order as a Skua script-queue playlist (the client's Save Playlist format `[{ Path, Id, Name }]`, Id derived from the script path so the file is stable) to load in the VibeSkua Scheduler; a join refused on a drop-sampling stop (`sample:<map>:…`) now counts as a blocked map too, once per map.
- ✅ **One kill counts once across the clients of a PC (2026-11-27, collector 1.5.0, user design):** drops are rolled once per group kill and every participant gets them (user: all monster drops, quest items included; only quest rewards are per player), so N clients in a room recorded each kill and drop N times — the rate stayed right but the harvester's/`DropRates` thresholds were reached after 1/N of the real kills. Each collector now puts its credited kills into a journal shared by the PC's collectors (`Storage/SharedKillJournal.cs`, `kill_journal.json` next to `gamedata.json`, named mutex; a VibeSkua army is always one PC, user): a kill = room instance (`moveToArea` `areaName`, new, e.g. `chaoscrypt-95964`) + MonMapID, open to the other clients until the server's `respawnMon` for that MonMapID (the monster cannot die again before) or 2 s, closed early when the same client is credited again (it missed the respawn); counted once 6 s after it opened (past every client's 5 s drop window) by whichever client commits it, with the union of the drops (one per item: a client at full stack is covered by another) and of the active quests (unknown when any client's list is unknown), ambiguous when any client saw an AoE ambiguity. Credits, ambiguity and drops go to the journal when their packet arrives, so an idle client loses nothing. Per-player data stays per client (XP/gold/CP rewards, damage taken, class stats, server messages; respawn samples are averages). No schema change (user chose option A: the v4 counters keep their meaning and the old army-inflated counts dilute over time); `DropAttribution` gains `kills:shared_clients:<n>`, `drops:shared_late`, `journal:unavailable`. No room (`areaName` missing) or an unreachable journal = counted locally as before; house rooms are never shared; the journal holds no names (random per-session client tokens). Collector test 12 (real packet shapes: 12 credits → 6 kills, shared drop once, late drop joins, quest union, other room apart, respawn, file journal across two instances). Not deduplicated yet: PvP matches (a sample list, each client's trophies are its own).
- ✅ **Harvester v2: the Collector decides when a monster is done, private rooms only (2026-11-28, user report: stops did only some of their kills and new plans sent the army back to the same rooms for hours).** Cause, from `harvest_progress.json` and `gamedata.json`: the harvester counted its own kills, one per `Bot.Kill.Monster` return, but that call also returns when the target is merely lost (it waits for `!HasTarget`) — "100/100" stops gave the Collector 6–30 credited kills (Tibicenas: 5 × 100 "kills", 86 `addGoldExp` samples, 0 ambiguous), so every new plan asked again, and the last few kills of a stop (Red Dragon 5 → 3 → 2 → 1) took a whole round each. User decision: the harvester only drives the character, the Collector is the only judge, and the Collector is not changed. The harvester counts nothing: every `CheckMinutes` (2) it stream-reads the one monster from the Collector's `gamedata.json` (option `CollectorData`, default `<Skua folder>\SkuaSim\gamedata.json`; ~0.4 s on the 31 MB file) and leaves once each item is measured there — the plan's `dropGoal` (10) credited drops or `killGoal` (300) eligible kills, or since the stop began the drops the plan said were missing (`itemDrops`) or the kills it asked for; already measured = done without a join; two checks with no new credited kill = failed (too strong, or the Collector off/paused); sampling does not start without the file. `KillsPerStop` and `PrivateRooms` are gone (user: a public room asks for a ban): every join is `map-<random>`. A client claims stops on the map it is already in first. Core test 28 covers the static-data give-up, already-measured and missing-data paths.
- ✅ **Every stu key, merged (2026-11-29, collector 1.6.0, schema v5, user request):** the census shows `stu` is a delta (289 key sets, mostly one or two keys such as `$cai` when an aura changes), and 1.5.0 recorded a snapshot from any packet carrying AP or SP, writing the stats it lacked as 0 (2 such snapshots in the live data, e.g. ArchPaladin L100 with only LCK). The collector now merges stu in RAM (cleared on an account switch) and records a snapshot only when a packet changes a primary stat, AP or SP and all eight are known; snapshots gain `HitChance` (`$thi`), `Modifiers` (every other `$` total, without the `$`), `BaseStats` (`_STR`…), `ItemStats` (`tempSta`) and `WeaponDps` (`wDPS`), whose meanings are read from the key names only. The v4→v5 migration removes snapshots with 3+ primary stats at 0. The class bench merges stu the same way and saves the state at each round start plus the range of every key that changed during the round. Collector test 13 uses real stu payloads (full and partial).
- ✅ **Room player cap (2026-11-29, collector 1.6.0, user request):** Army Farmer Joe already learns it (`Scripts/Prototypes/ArmyFarmerJoe/CoreArmyFJ.cs`, whose comment confirms `world.areaData.intMaxPlayers` reads 0 on every map): when a join is refused "destination room is full", an account inside that room records its player count in `ArmyMapCaps.txt` (Skua options folder, `map=cap` lines appended, the last one per map counts — the user's file had 57 lines, mostly 6). The collector reads that local file whenever it changes and stores `RoomCaps` (map → cap, source, write time, measurements; newest write wins on merge; no map entry created; Collector test 15). Omniscope (installed plugin) has no cap reader. Also: the client has no cap in the map data (`areaData` / `intMaxPlayers` are not even strings in Game4000r9.swf; `moveToArea` has no cap key), so `PeakPlayersObserved` stays a lower bound. The only cap the client knows is SmartFox's room `maxUsers`, read from the `maxu` attribute of the `rmList` / `roomAdd` system messages (XML, not extension packets). Skua forwards raw server messages as the `packetFromServer` flash call, which the collector now hears: every SmartFox system action is counted (`sysxml:<t>:<action>` in the census) and room/join actions are sampled per room map as numbers only (`id`, `maxu`, `ucnt`, `maxs`, `priv`, `temp`, `game`, the room name as `map-#`, user and variable counts; never names, variables or text; Collector test 14). **Step 2, after a live session:** read the samples; if AQW sends `maxu` for map rooms, store it per map (and the simulator can refuse joins above it). Full rooms already leave their refusal text per map (`Room join failed, destination room is full.`).
- ✅ **Auto attack and skill rotations (2026-12-09, collector 1.6.1, user request; to be tested live by another tester):** some classes have a non-automatic slot 0 that is part of the rotation (Chrono ShadowHunter/ShadowSlayer "Fire!": "a non-automatic auto attack… fire manually, or using your other skills", official class post). The packet's skill `auto` key is real (every captured slot 0 so far is `auto: true`), but the Collector and `StatEngine` forced slot 0 to automatic; both now keep it as sent (missing key on slot 0 = automatic). `World/SimWorld.AutoAttack.cs`: the combat tick deals the full DPS when the skills and slot 0 both fire, else only the share of the source that fires (damage per cooldown of the class's skills, at most one use per 1 s tick; the RNG roll is unchanged). `Combat.Attack`/Kill/Hunt start the auto attack loop, `Combat.CancelAutoAttack` stops it and keeps the target (it used to drop the target), `Skills.UseSkill` engages without starting it, `Skills.Start/Stop/Pause/Resume` drive the executor. `Skills.StartAdvanced`/`LoadAdvanced` load the rotation (`World/SkillRotation.cs`): Skua's skill string, or the class+mode from UserAdvancedSkills.json, then AdvancedSkills.json (data folder, else `Scripts\Skills\`; missing mode → Base). A class in no rotations file gets no skills (Skua has no generic entry), only the auto attack. Warnings: a non-automatic slot 0 that the rotation never uses (with the share lost), a missing rotation, and nothing firing. Snapshots copy the rotations files (older snapshots have none: rotation unknown, skills fire as before). Rules (auras, HP, mana), ammo/reload and mana costs are not simulated. Core test 28. **Open:** a live capture of Chrono ShadowHunter with collector 1.6.1 must confirm that its slot 0 arrives with `auto: false`; which of UserAdvancedSkills.json / AdvancedSkills.json Skua reads first is assumed (the report names the file used).
- **Every AQW class and what it does: per-skill damage, auras and stat caps (review 2026-12-09, user request; next, not
  started).** *Scope (user):* every class that exists in AQW, obtainable or not — not only the 269 of AdvancedSkills.json
  and not one mechanic (DoT) or one example: each class's skills, passives and effects must be specified and simulated.
  *Why:* a class's damage depends on what its skills do (stacks, conditions, consumed resources, recorded damage,
  buffs/debuffs, cooldown resets…) and on whether the rotation uses them right (e.g. Shadow Stalker of Time's DoT grows
  with the damage dealt inside one skill's window, ~50k up to no known ceiling); an average misses it both ways.
  *Today:* `StatEngine.EffectiveDps` is a stat formula ((AP|SP)·0.75+10 × archetype × rank × crit × haste × procs ×
  enhancements) blended 70/30 with the captured `AverageDamagePerHit`·0.8, clamped to 0.4-1.8× the formula. Skill
  coefficients and cooldowns do not enter it (only the slot-0 share, `SimWorld.AutoAttack.cs`). The captured average
  mixes auto attack, skills, crits, procs, DoT ticks and AoE targets, and is a per-hit value read as per-second: the
  Collector measures no fight time, so no real DPS exists. Auras, stacks, DoT/HoT durations and ramp-up are not modelled;
  the DPS is flat over a fight. The Chrono classes captured so far have no combat samples (formula only); Shadow Stalker
  of Time is not captured.
  *Verified in `packet_schemas.json`:* every `sarsa` hit has `actRef` (`aa`, `a1`-`a4`, `p<procId>`), `type`
  (`hit`/`crit`/miss) and `hp`; DoT/HoT ticks are `typ: "d"` with no `actRef`; auras arrive as `aura+` / `aura++`
  (stacks) with `nam`, `dur`, `val`, target; packets have arrival times.
  *Sources:* the AQW Wiki lists every class (`/classes`, 21 list pages, A-Z, with sort pages for rare / legend / AC /
  free / seasonal / special-offer / reputation / tier-two classes and `/classes-with-no-rank-10-passive`); each class page
  (slug, variants `-ac`, `-merge`, `-legend`, `-class`…) has Locations, Price, Sellback, Weapon Damage, Description,
  Stat Model, Special Effects, Skills, Notes. Every skill has bold-label fields (Rank Needed, Mana Cost, Cooldown, Type,
  Range, Description) plus per-skill Notes bullets that carry the mechanics ("Applies Bang to the caster, stacks to 6"),
  and passives (Rank Needed, Type, Description). No revision date on the page; content CC BY-SA 3.0. The packets
  (`sAct` skills: coefficient, `auto`, cooldown, mana, targets; `sarsa` hits by `actRef`; auras) give the real numbers for
  classes someone plays; the wiki gives the spec for all, including unobtainable ones. AdvancedSkills.json gives rotations
  and the aura names its rules test.
  *Phase 0 — class catalog (all classes)* ✅ code done 2026-12-10 (Core test 32, fixtures from real saved wiki pages;
  first real download done 2026-12-10 for the 114 captured classes: 112 complete, 2 partial from wiki markup errors left
  for hand review (PaladinSlayer SHADOW GRASP: description in Range; Thief of Hours EXTERMINATE: one bold over two labels);
  parser now also takes "Location", "Special Effect", "Cool Down", "Rank 10" and the underline span around the bold title;
  then the wiki list `--list classes` (373 pages, 279 classes known, 277 with a page: 272 complete, 5 partial, 0 failed;
  list boxes are read all, not only the first; older pages with skill blocks right after a bold "Skills:" label; "Special
  Skills", "Alpha Starting Weapon", "Tank Melee", "Stat Mode"). Partial, by hand: the markup errors above, ClawSuit
  (Jacknife Frost "Mana Cost" without a colon), Glacial Berserker (AC) ("Old" item text inside the skills div). Release
  tabs (Dark BattleMage (Non-Legend), Evolved ClawSuit, Prismatic ClawSuit) hold only shop fields over one shared skill
  list: kept as `Releases` on the one record, the first tab fills the header (274 complete, 3 partial). Core test 32 now
  also covers /classes, Royal BattleMage, Classic Legion DoomKnight, Troll Spellsmith and Dark BattleMage): `skuasim classes-update` downloads the wiki class lists and every class page
  (rate-limited, cached, resumable; simulations stay offline like `calendar-update`) into `data\aqw_classes.json`: per
  class the parsed fields, the raw Description / Special Effects / Notes text, variants and "same skills as" siblings
  (one spec per skill set), and links to the AdvancedSkills.json name, the captured class and the AE calendar class
  posts. Coverage report: every class with wiki / rotation / captured skills / captured combat.
  *Phase 1 — mechanics spec per class:* a typed effect model, filled from the wiki text by parsers per pattern and
  checked by hand where a parser cannot be sure (never guessed): direct damage (% and type, targets, AoE), DoT / HoT
  (% per tick, interval, duration, snapshot or not), auras on self / target / party with stat changes (haste, crit,
  dodge, hit, damage out/in, resistances, mana cost, heal out…), stacks (max, gained per hit/skill/target, consumed,
  decay), conditions (target/self aura or stacks, HP %, mana, range, combo order), resources (ammo/charges, reload,
  stances), cooldown changes/resets, mana gain/drain, recorded or deferred damage windows, lifesteal, summons,
  transforms, cleanses/immunities, procs, passives and rank unlocks. Each class gets a status (complete / partial /
  unparsed text listed) so nothing is silently dropped.
  *Phase 2 — Collector verification (passive, schema v6 + migration, collector 1.7.0, tests from real samples):* per
  class profile and per `actRef`: uses, crits, misses, damage total/max, targets hit, interval between uses; DoT/HoT
  ticks in their own buckets, attributed to the aura the player applied on that target (track active auras per target);
  player and target auras over a fight (stacks from `aura++`, `val`, duration, max stacks); fight time per target and
  damage per 10 s window since the fight started. Wiki names of auras matched with captured ones to confirm the spec;
  a mismatch is reported, the packet value wins.
  *Phase 3 — simulator (the Phase 4 aura engine):* a skill-by-skill executor runs each class's spec: rotation order
  (AdvancedSkills.json, rules evaluated on simulated auras/HP/mana), cooldown, mana, effects and stacks as specified,
  damage scaled by the captured numbers where they exist (else the wiki spec, reported); ramp classes follow their
  mechanic, no invented ceiling; `HasActiveAura` and boss/aura scripts answered from the simulated state. A per-class
  benchmark against captured fights shows where the model and reality differ.
  *Stat caps (fan guide "AQW Advanced Mechanics", not official; confirm live from captured stats):* Haste hard cap 50 %
  and only the first haste source applies (listed there as a known bug); damage resistance (phys/mag/all) hard cap 80 %
  (total mitigation can go higher through other stats); enemy All Out floor 0.1 (the page contradicts itself); no cap on
  Hit, Crit, Evasion, Mana Cost, Heal Out, DoT Out (above 100 % has no effect); crit 50 % cap from items only (BattleOn
  forum, maybe not AQW); no damage-per-hit or server damage cap found. Stacking: additive inside a stat, multiplicative
  between stats; stack limits are per aura (ArchPaladin Commandment: 51 by a bug); a multi-stack skill applies one stack
  and breaks the chain; AoE stacks one per enemy hit; conditional and blocking auras; an aura works from the next attack
  and an enemy debuff is not applied on a miss/dodge (lifesteal excepted); uptime = duration / (cooldown × (1 − haste)).
  Bases: Hit 90 %, Crit 5 %, Crit multiplier 150 %, Evasion 4 % (`StatEngine` matches). To fix in `StatEngine` with the
  source cited: damage reduction cap 0.75 → 0.80; Crit and Evasion clamps 0.95 / 0.90 → 1.0; drop the invented 4.5× crit
  multiplier cap; haste from the first source only.
  *Revised 2026-12-09 after the dev team's review (docs/DEV_TEAM.md) and the user's decisions:*
  - **Order: vertical slice (user).** First the engine: an event-driven combat (skill ready / aura tick / aura expire /
    monster attack / auto attack on the scheduler, no 1 s tick), an `AuraState` per entity that also answers
    `HasActiveAura`/`GetAuraStacks` and the AdvancedSkills rules, and the typed effect model. Validate it on 4-5 captured
    classes, then add the rest of the classes as data. Before the parallel stages, the effect model, schema v6 and
    the catalog schema are agreed between the developers and frozen.
  - ✅ **Split the RNG per domain (user: accepted, one rebaseline; done 2026-12-10):** `SimContext` streams
    `CombatRng` / `MonsterRng` / `DropRng` / `QuestRng` / `RoomRng` plus the script's `Bot.Random` and `new Random()`,
    each seeded with `StableHash.Of(seed, RngDomains.X)` (the domain names are data), so a combat change no longer
    shifts drops. Core test 31; scenarios 3/3 after the rebaseline.
  - **The wiki has no damage numbers.** It gives cooldown, mana, targets, durations and stack limits; damage is words
    ("light/heavy DoT"), as in the official Design Notes. An unknown magnitude stays unknown (like
    `EstimatedDropChance == null`): never 0 and never a made-up "heavy = X %". That skill uses today's model, reported
    with `Trace.Synthesize`, until a capture gives the number. "All classes" in practice means every documented class.
  - **Source confidence per number:** packet > official Design Notes > wiki > community guide > user statement, each
    field with `source` + URL.
  - **Wiki downloads (user):** few at a time, starting with the classes already captured; no mass download.
    Credit and link the wiki on every record (CC BY-SA 3.0); the project licence is decided only if a catalog is ever
    distributed.
  - **Phase 2 facts found in the samples:**
    - Every skill in `sAct` carries `dsrc` (damage formula: AP1/AP2/SP1/SP2/APSP1/APSP2/Pyro1/BTX/Leech1/Thief2/EX1/MPd/
      AoE1/Spell1), `tgt`, `fx` and `desc`. The Collector drops them today, and 1.7.0 keeps them.
    - Player stacks arrive as `aura+` with `stk`; `aura++` was only seen on monsters.
    - Aura removal comes as `aura-` (in `ct` and top-level), `aura*` and `clearAuras`.
    - DoT ticks carry the caster (`cInf`) but no aura name, so they need an `ambiguous` bucket.
    - `casterId` is not a reliable "self".
    - The Collector measures no fight time, so `EngagedMs` per profile is needed.
    - Packet samples are frozen since 2026-11-21, so per-class directed sampling is needed.
    - Live captures (Chrono ShadowHunter, Shadow Stalker of Time) come from the user when available, with the updated
      collector.
  - **Caps:** change now only the logic clamps (Crit/Evasion 0.95/0.90 → 1.0, drop the 4.5× crit multiplier cap);
    haste "first source only" and the 80 % resistance wait for a captured `stu` showing them.
  - **Pre-0 fixes:**
    - **Confirmed in Skua.Core 2.1.6 (decompiled, 2026-12-09):**
      - A class missing from UserAdvancedSkills.json, or the name "generic", gets the generic rotation
        `0 | 1 | 2 | 3 | 4` (UseIfAvailable). `Skills.Start()` with nothing loaded runs that rotation too.
      - A missing mode falls back to the class's first mode in file order, not to Base (22 classes have no Base).
      - Only UserAdvancedSkills.json is read; AdvancedSkills.json is only the seed copy when the User file is missing.
      - A parse error or an invalid mode empties the whole list, so every class goes generic.
      - The skill timer runs only after `Start`/`StartAdvanced`; `Skills.Stop()` also cancels the auto attack and
        the target.
      - The rotation waits for each skill in strict order; rules are inclusive comparisons, and `Aura v0 less` means
        "aura absent".
      - Only the first digit of a skill id is parsed.
      - The 2026-11-26 "only auto attack" was most likely a skill timer never started, not a missing class.
      - ✅ Fixes A-F done in the simulator (2026-12-10, Core test 28 rewritten): generic rotation replaces
        `RotationMissing`, first-mode fallback, User file only (a parse error empties the list → generic), executor
        off until Start, `Skills.Stop()` cancels the auto attack and target, LoadAdvanced sets SkillTimeout/SkillUseMode,
        first-digit parse. **Open:** what Skua counts as an "invalid mode" (only the JSON parse error is modeled);
        scripts that never call Start now deal auto-attack damage only. Cooldown/GCD in `CanUseSkill` and rule
        evaluation belong to the vertical slice.
    - ✅ (2026-12-10, Core test 30) `UsesSlot0` follows rules; `SkillWeight` treats a skill without `damage` as unknown;
      the `StatEngine.ResolveArchetype` table is reported with `Trace.Synthesize`; Crit/Evasion clamps 1.0 and no 4.5×
      crit cap; rank/CP per class.
    - Slot-0 `Auto` from a pre-1.6.1 collector or contrib file can win the merge.
    - The player never misses.
    - ~~Monsters only attack on the player's 1 s tick.~~ Fixed by B1 (2026-12-10): each monster has its own attack chain.
  - **Phase 1 split, agreed 2026-12-10 (team consultation + user decisions):**
    - **Why the wiki has no skill damage (user):** a hit's damage comes from the equipped weapon's damage range, scaled
      by the skill. Weapon ranges are fixed (27-27), stable (small spread, 27-33) or wide (0-60). Researching how AQW
      builds and rolls the range (item fields, formula, interaction with skill coefficients `dsrc`, stats, crits) is the
      first step; then the simulator models the weapon range. Wiki census (Skeletron): 816 actives in 153 skill sets,
      only 89 state "X% damage", 105 only tier words, 90 no number; auras 438, conditions 313, stacks 250, DoT 139.
    - **Three parallel tracks after a shared stage 0** (freeze the effect model C# records + `class_specs` JSON; the
      catalog and specs join the data snapshot so a wiki re-download never changes a frozen scenario):
      - *Wiki data (Skeletron):* A1 sentence census (every Description/Note sentence: mapped / hand / unparsed, none
        dropped); A2 parsers round 1 (apply aura, passive stat lists, stacks, DoT/HoT, mana, stun); A3 round 2
        (conditions, stack consumption, stances/resources, procs, summons, lifesteal); A4 hand-checked specs, captured
        classes first, each value with source, URL, quoted sentence, date and page hash (stale when the page changes),
        in a versioned folder with the CC BY-SA 3.0 attribution (user: accepted). "Legendary ArchFiend" is a cited alias
        of ArchFiend ("Previously called"); "Cryomancer Mini Pet Coming Soon" is junk in AdvancedSkills.json: ignored (user).
      - *Simulator (MoonLord):* B1 event engine (per-skill events instead of the 1 s tick, no class behaviour change);
        B2 real mana and cooldowns; B3 `AuraState`, stacks, DoT/HoT ticks, AdvancedSkills rules evaluated; B4 weapon
        damage range; B5 vertical slice of 4-5 captured classes compared with captured fights.
      - *Collector and tests (Calamitas):* C1 collector 1.7.0, schema v6: per-`actRef` buckets (uses, hits, crits,
        misses, damage sum/max, time between uses), DoT/HoT ticks in their own bucket, `dsrc`/`tgt`/`fx` kept, more
        samples of `aura-`/`auSnap`/`clearAuras` (user: deploy to testers before Phase 1 ends, deploy still asked
        first); C2 aura timeline and DoT attribution only after real samples (unattributable ticks → `ambiguous`);
        C3 fight time and damage per 10 s; C4 golden spec + ratchet tests (no Roslyn, under 2 s).
    - ✅ **Stage 0 + A1 (2026-12-10, Skeletron, Core test 33):** effect model records and `data\aqw_class_specs.json`
      (`Data/ClassMechanicsSpec.cs`, schema 1; every value carries source, URL, quote, date and page hash);
      `skuasim class-specs census` (`Data/ClassMechanicsCensus.cs`, offline) lists every Description / Notes /
      passive / Special Effects sentence once per skill set with a stable id, status `unparsed` until A2. Real catalog:
      373 pages → 185 skill sets (25 "same skills as" groups split on a real signature mismatch), 909 actives, 513
      passives, 13278 sentences in = 13278 out, 7146 entries, 0 rejoin failures. `snapshot create` now also freezes
      `aqw_classes.json` and `aqw_class_specs.json` (Core test 23).
    - ✅ **A2 parsers round 1 (2026-12-10, Skeletron, Core test 38):** `Data/ClassMechanicsParser.cs`, run by
      `skuasim class-specs census` (`--no-parse` gives the A1 census only); offline, reads the local catalog. Each sentence
      is split into clauses at ", " / " and " / " while " / " but " (the split that reads the most text wins) and read
      into `ApplyAura` (stat lists, named auras, targets from the text), passive stat lists (permanent self aura), max
      stacks, `OverTime` (DoT/HoT, tier word kept, tick, duration), `ManaChange` (restores, full restores, per hit, class
      "gain mana when they:" lists, "Use X (restores N mana, affected by Mana Consumption)"), stuns (aura flag `stun`)
      and a plain "N% chance" (`Conditional` + `ProcChance`). New status `partial`: the unread clauses stay verbatim in
      an `Unmodelled` effect. Conditions, alternatives, consumption, triggers ("if", "when", "or", "consumes", "based
      on"…) are left `unparsed` for A3, and so is a sentence whose unread text gates what was read ("with a 20% chance
      to make your target Flinch, stunning them"). Targets are never guessed (an aura whose target the sentence does
      not state is dropped back to unread text); "their/them" resolves only to the aura or enemy named before it. The
      same mana gain stated twice (class list + skill text, or two page variants) is one effect citing both sentences.
      Real catalog, entries before → after: mapped 0 → 1033, partial 0 → 250, unparsed 7146 → 5863; per kind
      mapped/partial: passive 385/33, mana 437/19, aura 207/188, overTime 30/39, stacks 19/31, stun 17/7. Mana: 155 of
      185 skill sets have a class-level mana rule (hit 154, crit 152, damaged 62, dodge 27, autoAttack 3; 65 sets scale it by "damage relative to their own HP total"), all with
      unknown amounts (never 0); 26 skill-level mana gains with numbers. Coverage file lists every mana sentence per set.
    - ✅ **B1 event engine (2026-12-10, MoonLord, Core test 34):** `SimWorld.CombatEvents.cs`; `SimScheduler` orders by
      (time, stable key, creation order); per round an upkeep event, the monster's own attack chain at its real interval,
      and one event per damage source (slot 0-4) with its own damage and crit roll; `DamageSourceSplit` gives each source
      its part of the unchanged class share (by known weight; unknown skills reported per skill with
      `Trace.Synthesize("skillshare:…")`); when no firing skill has a known damage the share is one class-level block
      (`skillshare-class:…`, user: never averaged over skills). No class behaviour change (every source still once per
      1 s round; B2 brings real cooldowns). Suite rebaselined, 3/3 pass: shaman 21:54 → 23:46 (per-source crits lower the
      variance that used to one-round the 4,300 HP Frost Spirit), legion −23 s (RNG order, monster interval exact).
      `PlayerAttacks`/`PlayerCrits` now count hits. Discovery: captured `AverageAttackIntervalMs` includes pauses (any
      gap 250 ms-30 s: no target, dead, cell change), median 5.8 s, so the minimum is the reliable value (fix in C3).
    - ✅ **B2 real cooldowns and mana (2026-12-10, MoonLord, Core test 36):** `SimWorld.Cooldowns.cs`. Haste multiplier
      `1 − clamp(haste, −1, 0.5)`; skill ready when `cd × haste` and the global cooldown `1500 ms × haste` have ended
      (VibeSkua/Skua `Skills.as` `actionTimeCheck`; GCD base from a community port of `World.as`); a non-auto skill starts
      the GCD; the auto attack is its own timer (`cd × haste`, never held by the GCD, first hit on engage). Skua's executor
      is emulated from the decompiled `ScriptSkill._Poll`/`AdvancedSkillCommand.GetNextSkill`: every `SkillInterval` it
      waits on the current entry while its unlocked skill is not usable (strict order), else advances and uses it; rules
      still not evaluated (B3). `CanUseSkill` needs a living target (VibeSkua `canUseSkill`, no mana check); `UseSkill`
      returns true when the time check passes and the game may still refuse it. Mana: pool 100 (captured `intMPMax`),
      cost = captured `MpCost` (`$cmc` always 1 in samples); **no source for mana regen**, so mana is enforced only with
      the new scenario `player.manaRegenPerSecond`, else reported (`Trace.Synthesize("mana-regen")`) and not limiting.
      One use deals its DPS share × time between uses (class DPS = every source at its own cadence). Captured per-`actRef`
      minimum intervals (StoneCrusher, ArchPaladin, Lord of Order, SSoT, DoT) match `cd × 0.5` at the haste cap.
      `FinalState.SkillUses` and a report row. Suite 3/3: legion 1:08:54 → 1:09:44, sandsea 50:40 → 42:10 (first hit on
      engage instead of +1 s, ~1,730 two-hit kills), shaman 23:46 → 28:43 (generic rotation waits on the 16 s skills).
      **User decisions on B2 (2026-12-10):** merged (test 34 bound tightened to 85-200 s); FFDec may be used to confirm
      the GCD, `testAction` and the mana check in the game client SWF; the game turns the auto attack on after any
      offensive skill ("that is how it works") — model it; mana regen is class-specific, so it must be measured in game
      (collector: own `intMP` series with what caused each change; class sampler: an idle / auto-only / skills phase per
      class) rather than given one default value; contrib files keep accepting any collected data (classes, shops…).
      **User decisions on A2/B3/C1c (2026-12-10):** collector 1.8.0 deployed; DoT/HoT ticks from specs are subtracted
      from the class's measured DPS share (the measured hits already include them), never added on top; "the amount
      depends on damage relative to their own HP total" applies only to the classes whose text says so — research how
      it works (wiki/community) but set no numbers until the 1.8.0 mana data arrives. Testers' older export zips: no
      action needed (none received).
      **Mana research (2026-12-10, Skeletron, read-only):** three wiki families — HPREL ("gain mana from all hits…
      relative to their own HP total", 128 pages; Harbinger/Soul Cleaver add "the lower your health the more"), STRUCK
      (strike / are struck, 113) and DODGE (strike / dodge, restores HP, 55); the HP rule applies to HPREL only (user).
      Community page "AQW Advanced Mechanics — mana regeneration" (credits Hardcastle; medium confidence, unmeasured):
      passive 3 mana / 10 s in combat; Warrior aa 6 / crit 9, +3 per hit taken; Rogue aa 3 / crit 5, +9 per dodge;
      Mage = ratio skill damage / own max HP, formula unknown; cost deducted after the gain; a missed attack costs no
      mana. "Mana Consumption" = client `$cmc` (cost check `round(mp × $cmc)`); how it scales gains is unknown. None of
      these numbers enter the simulator until the 1.8.0 buckets confirm them. Gap: mana buckets keep no own damage,
      HP/HPMax or active cost aura, so the HPREL formula cannot be fitted yet — closed by collector 1.8.1 (C1d; deployed). The "a miss costs no mana" claim waits for a real `ct_self_cast_avoided` sample.
      **First 1.8.1 data (2026-12-11):** mana for 12 classes; aa gains differ per class (Arachnomancer 3/5 + 9 per dodge
      as the community Rogue model, Lord of Order ~26, Shaman 6-11, StoneCrusher continuous); +3 struck steps; quiet
      steps +3 and +15; own misses exist (147 dodge, 12 miss of ~72k results). `iRng` confirmed on 1,326 owned items
      (1,298 = 10). **User caution:** mana samples are affected by other instances/party, mana-helping classes and
      enhancements that change consumption; each class recovers its own way — keep observing, attach that context to the
      samples, no default numbers. The sampler's idle phase starts at full mana (no regen visible): drain first.
      **Joint mechanics research (2026-12-11):** [docs/research/MECHANICS_RESEARCH.md](docs/research/MECHANICS_RESEARCH.md) — client stat model confirmed, `StatEngine` derived stats wrong, wDPS/iRng/crit formulas, mana families, collector data bugs (skill range 20000, class-sync rows, swap-straddling snapshots), proposed stage tasks (to agree with the user).
    - **Stage tasks from the joint research (approved by the user 2026-12-11, not started):**
      1. **Simulator (MoonLord):** replace `StatEngine`'s derived stats (`StatEngine.cs:312-346`) with the client model
         (`Game.applyCoreStatRatings`: category from the class catalog or `sClassCat`, level divisor 0.39375 × baseHP(L)),
         crit multiplier included; weapon damage from wDPS = round(baseHP(EnhLvl)/20 × EnhDPS/100 × 0.85) + round(AP/10)
         with a uniform ± `iRng` spread around the enhancement-level middle; crit hit = hit × `$scm`; keep CooldownChange
         reset/reduce (`SimWorld.Auras.cs:413-422`) reported as synthesized; `SimWorld.Rest()` out of combat only, a
         request every 2 s (now heals at once even in combat). Skill damage vs wDPS stays open (§4 of the research).
      2. **Collector (Calamitas):** store `sClassCat` from `updateClass`; class-sync guard (drop stat rows whose innate
         stats contradict the class); keep the `sAct` skill range instead of Skua's `infiniteRange()` 20000; take wDPS/AP
         only from a stat packet after an equip; time-weighted crit (or crit chance attached to each result); aa interval
         histograms split by target change and `$tha` updates; respawn samples without the 500 ms floor; drop counts split
         by how many clients saw the kill and by eligibility (stack full, quest active, item in bank) — the test for the
         group-drop dispute, the user's one-roll rule stays until then; raw HPREL (damage, max HP, crit, delta) tuples,
         bounded; own auras by caster with each mana/crit sample; allowlist an `spcs` sample. Schema change ⇒ migration.
      3. **Class sampler:** a solo run (one account, no party) for mana and buffs; weapon pass with the same enhancement
         level on every weapon, plus one caster class (tests INT → `$cmo`).
      4. **Sources (Skeletron):** drop eligibility rules and level-difference effects; identify the Game.swf build Skua
         loads today (the research used `Game4000r9.swf`).
    - ✅ **FFDec check + auto attack after a skill + B3 (2026-12-10, MoonLord, Core test 37):** FFDec (user-approved)
      decompiled the newest local AQW client `Downloads\Game4000r9.swf` and VibeSkua's `skua.swf` into a scratch folder
      (read-only). Confirmed in `World.as`: `GCDO = 1500`, `GCD = round(haste × GCDO)` on each `$tha` change (`Game.as`);
      `actionTimeCheck`: an auto action only checks `autoActionTimer.running`, other actions the GCD (unless asked to
      skip it) and `round(cd × haste)` (or `OldCD`); `testAction` refuses client-side with "Not enough mana!" when
      `round(mp × $cmc) > intMP` (no packet sent), also on Spirit Power, stun/stone/paralyze/disable auras, race filter;
      skua.swf's own `actionTimeCheck` applies the GCD to every slot, slot 0 included. **Auto attack:** after a non-auto
      action is sent, `if (!autoActionTimer.running && tgt == "h") testAction(getAutoAttack())`; the auto timer is then
      re-armed from the server's answer (`cd × haste` minus the round trip, clamped to [cd − 100, cd]) and runs until the
      target or the player dies. `tgt` is "h" hostile / "f" friendly / "s" self. Modelled in `TryFireSkill` (a skill with
      captured `tgt` "h", else with a known damage, reported per skill as `skilltarget:`). **B3:** `World/AuraState.cs`
      (auras in application order, stacks capped at the spec's max, 1 when unknown, duration restarts on re-application);
      `SimWorld.Auras.cs` runs a fired skill's spec effects (ApplyAura, OverTime DoT/HoT ticks, ConsumeStacks,
      RemoveAura, ManaChange per cast, CooldownChange reset/reduce, DelayedEffect, Conditional with HasAura/HpPercent/
      ManaAmount/ProcChance/All/Any/Not; anything else or any unknown number is `Trace.Synthesize`d); passives are
      permanent self auras; stats applied: haste, crit, damage dealt (all/physical/magical), damage taken (self, and on the
      target for the player's hits), mana cost. A DoT tick = its % of one "100 % weapon damage" hit, which until B4 is the
      class DPS divided by the firing skills' damage per second (`weapon-unit`). `Bot.Self`/`Bot.Target` read these auras.
      Specs come from the snapshot's `aqw_class_specs.json`, else `data\` (`SimulationRunOptions.ClassSpecsPath`); new RNG
      domain `procs`. **Rules:** `World/SkillUseRules.cs` ports Skua.Core 2.1.6's JSON → text conversion
      (`AdvancedSkillContainer.ConvertSkillsToString`) and `ParseUseRule`; `SimWorld.Rules.cs` ports `_Poll` +
      `ShouldUse` (inclusive comparisons, truncated percent, skip entries, Wait pauses the poll, a skip answer uses the
      next entry unchecked); rules on auras no spec gives, on unmodelled mana or on party health are reported. Test 28's
      parse check changed: "12" is skill 1 with rule text "2", which Skua parses to no rule. Suite 3/3 unchanged
      (legion 1:09:44, sandsea 42:10, shaman 28:43): its scripts attack first and run rule-free rotations, and no class
      spec has effects yet (all 7,331 sentences are still `unparsed`). **Open:** do DoTs crit (C1 buckets), how stacks
      scale a tick, whether the calibrated class DPS already contains DoT damage (risk of counting it twice once A2 fills
      specs), WaitForCooldown mode and `ResetComboOnTargetChange` not modelled.
    - ✅ **C1 collector 1.7.0 / schema v6 (2026-12-10, Calamitas, Collector test 17):** per class and per exact
      level/rank/enhancements/**weapon ItemID** profile (`ClassProfileKeys.SkillKey`, `StatKeyOfSkillKey` joins
      `StatsByProfile`), one bucket per `actRef`: uses, results, hits, crits, misses, dodges, no-effect, damage sum/max,
      damage to players, heal sums/max, time between uses (gaps > 120 s ignored) and per-hit `HitSamples`/`CritSamples`/
      `HealSamples` (first 64 each; the class aggregate keeps no samples); DoT/HoT ticks in their own buckets; sAct
      `ref`/`dsrc`/`tgt`/`fx`/`forceResult` kept; the profile's `Weapon` context (ItemID, sType, iRng, iDPS, iLvl, iRty)
      and item `iRng`/`iDPS`/`iLvl`/`iRty` in the item catalog; `equipItem` accepted only for the own player.
      `aura-`/`auSnap`/`clearAuras` sampled in full with private masking (aura fields and `p:/m:<n>` refs kept, other
      strings `<str>`), 48 samples for the aura timeline categories. v5 → v6 migration adds only. Findings: since v5
      `Combat.Hits` counts the player's DoT ticks (crit rate slightly low, not separable in old data); `iRng` seen 0, 1, 5,
      10, 20, 101, 103 and on non-weapons, `iDPS` only 0/100, so the `iRng` = ±% hypothesis is open; sAct also carries
      `auras`, `DmgFct`, `xDmg`, `addCrit`, `pRule`; no real sample yet of a player miss/dodge or a weapon `equipItem`.
    - **User decisions (2026-12-10, after the stage reports):** version 1.7.0 and the limits (64 samples, 48 aura samples,
      120 s gap) confirmed. **Inventory may be read** (what is in it is game data, not tracking): the stats of owned
      weapons come from the inventory, not only from item packets (C1b). Contrib files with class data only must be
      accepted. **Data merger (to plan):** add other testers' `gamedata.json` files as they arrive, see the item below.
    - **C1b collector 1.7.1 (2026-12-10, Calamitas, Collector test 18, Core test 35, no schema change):** 1.7.0 data
      showed every profile `Weapon` with ItemID/Type but null stats (owned weapons never appear in item packets) and no
      `loadInventoryBig` during the session (sample never fired). 1.7.1 reads the owned items read-only from the client
      object `world.myAvatar.items` (Flash GetGameObject, the object Skua's `Inventory.Items` is bound to; no packet is
      sent) once per character context (plugin load while logged in, login, character change) and again only for an
      equipped weapon not in the last read (≥ 10 s apart). Only item-level keys reach the catalog (whitelist
      `OwnedItemCatalogKeys`: never `EnhPatternID`, `CharItemID`, `iQty`, `bEquip`, `EnhLvl`…), house items skipped,
      missing/malformed stats stay null; the stats feed the weapon context of skill buckets. Sample
      `client_myAvatarItems` in `packet_schemas.json` (first 3 items + the equipped weapon, `CharItemID`/`*Qty*`
      redacted; the 1.7.0 `loadInventoryBig` sample now redacts `iQty` too). Shared files with class data only
      (`Classes`/`Enhancements`/`Procs`/`Shops`) are accepted. Keys confirmed by Skua's own InventoryItem names: ItemID,
      sName, sDesc, sType, iStk, bTemp, bCoins, bUpg, sES, sFile, sLink, sMeta, iLvl, EnhPatternID, CharItemID, iQty;
      assumed until the first `client_myAvatarItems` sample: `iRng`, `iDPS`, `iRty` on that object.
    - **C1c collector 1.8.0 + class sampler v2 (2026-12-10, Calamitas, Collector test 19, Core tests 29 and 39, no
      schema change; not deployed):** user decision "mana regen is class-specific, measure it in game".
      *Collector:* `Models/ManaModels.cs`, `Parsing/PacketCollectorEngine.Mana.cs`. Source: the own entry of `ct.p`
      (`p.<own name>.intMP`, many real samples; shape `ct|<map>|cmd,p` = a tick with player values only), and the own
      `uotls` (`{cmd, unm, o:{intHP, intHPMax, intMP, intMPMax}}`, skeleton only so far). Each own value closes an
      interval since the previous one (≤ 15 s, same class, no death in between), filed per class (`Mana`) and per
      `CombatKey` profile (`ManaByProfile`) under the cause found in the packet that carried it: `cast:<actRef>` (own
      casts of one actRef only; results, misses/dodges and crits counted), `taken` (monster attacks on self only; landed /
      avoided), `ally`, `tick` (own or received DoT/HoT), `aura`, `quiet:idle` / `quiet:combat` / `quiet:unknown` (by the
      own `intState` last sent, 1 / 2 in the samples), `uotls`, `mixed` (counted, not attributed). Per bucket: intervals,
      delta sum, gains/losses/unchanged, elapsed ms (intervals chain, so rates per second add up), delta histogram (≤ 64
      values). Intervals that end at the pool maximum (the plugin reads Skua's `Player.MaxMana`, or `intMPMax`) are only
      counted (`EndedAtMax`): a full pool hides regeneration and cuts gains. Additive keys, schema stays 6 (older files
      load them empty). The sampler keeps the own `uotls` in full (`proto_uotls_self`, `unm` redacted) and counts
      `keys:uotls:self|other:<keys>`, so the next session shows whether the server sends own mana there.
      **Open until real data:** whether a skill's cost shows in the `ct` that carries its `sarsa` (one sample shows an `a2`
      cast with `intMP` 100, another `a1` at 77): the `cast:<ref>` histograms will show it; if costs arrive one packet
      later, attribution needs a pending-cast window (C1d).
      **Privacy fix:** a monster's `ct.m.<id>.targets` lists player names and the sampler kept other players' names there
      (38 distinct raw names, plus one with the own name masked inside it, in the local `packet_schemas.json`, which goes into Export for Sharing zips); they are now
      `<SELF>`/`<ALLY_n>` and legacy samples are cleaned on the next flush (every flush re-sanitizes the file).
      *Class sampler v2 (`tools/skua/SkuaSim_ClassSample.cs`):* after the main sample, per class: a mana phase (30 s auto
      attack only with the skills stopped, the rotation via CoreBots `EquipClass` until the mana is below 60 % or 20 s,
      then 30 s idle in the map's `Enter` cell; CoreBots `JumpWait` was not used because in the simulated /classhall it
      found no cell and stayed in r4), recorded in the class entry (`mana`: seconds per step, mana after each step); and
      the weapon pass: one inventory weapon per distinct `iRng` of `world.myAvatar.items` (lowest ItemID per value, the
      worn weapon's value skipped as the baseline, at most 5), or the weapons named in `WeaponPassWeapons`, 2 min each,
      entries `class|rank|w<ItemID>` with `weaponId`/`weaponName`/`weaponRange`; the worn weapon is put back. Version 1
      progress resumes with only the missing steps. Options: `ManaPhase`, `ManaPhaseSeconds`, `WeaponPass`,
      `WeaponPassMinutes`, `WeaponPassMaxWeapons`, `WeaponPassWeapons`.
    - **C1d collector 1.8.1: mana context (2026-12-10, Calamitas, Collector test 20, no schema change; not deployed):**
      closes the gap named in the mana research (no own damage / HP / cost state in the buckets). `cast:*` and `taken`
      buckets of the class aggregate (not the profiles: size) carry `Context` (`CapturedManaContext`,
      `Models/ManaModels.cs`): `DamageSum`, and cells (`Samples`, `DeltaSum`, `RatioSamples`/`RatioPermilleSum`, delta
      histogram ≤ 16) by damage / own HP max (‰, 15 edges 0…1000), Σ damage / target HP max (casts; "their own HP total"
      is ambiguous, so both), own HP % (floor 10; 100 = full) and Mana Consumption (`$cmc`, ≤ 16 values + `other`, `?`
      before any), plus `AllAvoided` (every result missed/dodged). Sources: `sarsa[].a[].hp`/`type`/`tInf`,
      `sara[].actionResult` on self, `ct.p.<own>.intHP` (else the last one), HP max from Skua `Player.MaxHealth` (no
      `ct` sample has `intHPMax`), target max from `moveToArea.monBranch.intHPMax`, `stu.sta.$cmc` (re-sent alone when an
      aura changes it: census `keys:stu:cmd,sta{$cmc}` 285k, so it is the resolved value of every active cost aura;
      only `$cmc` 1 seen in samples). **No real own-cast miss exists in packet_schemas.json** (51 `miss` / 78 `dodge` are
      all monster attacks), so 1.8.1 counts own result types (`mana:selfResultType:<type>` in CommandCounts) and samples
      `ct_self_cast_avoided`; the cast all-avoided path is tested only after such a sample arrives (taken all-avoided is
      tested with a real packet).
    - **Data merger (proposal, to agree with the user):** today `import-data` keeps one export per contributor in
      `data\contrib\` and every load merges them in memory. To add: accept raw `gamedata.json` files (not only
      Export-for-Sharing zips; an ID-less file gets a contributor ID from its content hash) and class-only files; a
      `skuasim data merge` report per file (what is new, what conflicts, what is refused and why); newer exports of the
      same contributor replace the older; the merged view frozen by `snapshot create` as today. Open: the same kill seen
      by two testers on different PCs is counted twice (the shared kill journal works per PC only).
    - **User decisions:** one more scenario rebaseline when B1 changes the roll order (yes); a skill with unknown damage
      keeps its share of today's model, reported per skill with `Trace.Synthesize`, never averaged (yes); Description
      vs Notes conflicts (37) without a Design Notes post: Notes win, each conflict listed (yes); party auras and stat
      caps (haste first source, 80 % resistance) wait for captured values; tier words are never turned into numbers —
      damage comes from the weapon range model and captured numbers.
    - **Weapon damage range — research 2026-12-10 (Skeletron):**
      - *Official* ([aq.com stats guide](https://www.aq.com/lore/guides/stats)): "Weapon Damage Range: Displays the
        variance of the damage range that your weapon grants to non-static skills, including auto attack. Note, this
        does not change your average damage output." So the range only spreads hits around today's average.
      - *Wiki* ([Weapon Damage Thread, 2014](http://aqwwiki.wikidot.com/forum/t-819161/weapon-damage-thread)): ranges
        at level 1 / 15 DPS on a 100 % weapon-damage class: default 27-33, fixed 30-30, other 21-39…29-31, medium
        11-49…20-40, high -15-75…10-50 (a negative low end may heal the monster). The range is an item property (tag
        `fixed-dmg`, e.g. Alden's Mace), not an enhancement one; NSoD and BLoD are default 27-33.
      - *Captured keys* (`packet_schemas.json` item samples): `iRng` (10 on nearly every weapon, 0 on "Skeleton Hand"),
        `iDPS`, `iLvl`, `iRty`, `sType`, `sES`, shop `EnhDPS`/`EnhRng`/`EnhLvl`/`EnhRty`. No packet carries min/max.
      - *Inferred, to confirm before treating as fact:* `iRng` = ± spread in % (10 → 27-33 around 30, 0 → fixed). A hit
        would be average × (1 + u × iRng/100), u in [-1, 1] from `CombatRng`, then crit, then boosts — reported with
        `Trace.Synthesize` until the distribution is confirmed. Unknown: roll distribution, which skills are "static",
        the AP/SP formula and the order of crit/boosts.
      - *Wiki range tables with weapon examples (found 2026-12-10, Skeletron):* in the same thread, rickyb20
        (2014-03-16) lists the tags (`fixed-dmg` 30-30, `defaultdmg` 27-33, `otherdmg` 21-39…29-31, `mediumdmg`
        11-49…20-40, `highdmg` -15-75…10-50) and shares Dee Wiz's conversion chart, base ranges at level 1 / 15 DPS:
        Genesis Sword 30-30; Axe Dagger, Elemental Rock Hammer 29-31; Battle Baton 28-32; Default Sword 27-33; Tyrant
        Blade 26-34; Battleaxe 24-36; Kuro's Wrath 23-37; Sword of Creation 21-39; Iron Spear 20-40; Ectoplasmic
        Daggers 19-41; Chaotic Star Sword 18-42; Sinister Staff of Mana Leech 17-43; Wizard's Staff 16-44; 1st Lord of
        Chaos Staff 15-45; Dread Face Mace 14-46; Mace of the Grand Inquisitor 11-49; Staff of Inversion 9-51; Death
        Scythe of Nulgath 6-54; Piston-Driven Polearm 4-56; Voidfangs of Nulgath 3-57. MaiNeym (2018-04-28): a level 80
        Awe weapon at 78 DPS shows 140-172, i.e. base 27-33 scaled. The chart's own wiki page ("Weapon Damage Chart") is
        staff-only. **Every weapon page carries the range:** a "Base Damage" field plus the tag, e.g.
        [1st Lord of Chaos Staff](http://aqwwiki.wikidot.com/1st-lord-of-chaos-staff) "Base Damage: 15-45", tag
        `mediumdmg`. A wiki weapon importer was **rejected by the user (2026-12-10): far too many weapons**; ranges come
        from collector 1.7.0 on the weapons the accounts own (next item). Note: all
        listed ranges are symmetric around 30, so `iRng` = half-width / 30 × 100 fits default (10) and fixed (0).
        One match already: the only captured weapon with `iRng` 0, "Skeleton Hand" (Mace), is
        [`fixed-dmg`, "Base Damage: 30-30"](http://aqwwiki.wikidot.com/skeleton-hand) on the wiki. Captured `iRng`
        values other than 10/0 (1, 5, 20, 101, 103) are all on non-weapons (quest items, pets, a cape). A captured
        `iRng` on a medium/high weapon (e.g. 50 for 15-45) would confirm the formula.
      - *User decisions (2026-12-10, after the A1 report):* weapon ranges are measured, not imported: wait for collector
        1.7.0 and read the weapons available on the accounts. The class sample script (`SkuaSim_ClassSample.cs`) gets a
        weapon pass: the same classes fought again with owned weapons of different range tags (fixed / default /
        other / medium / high) to measure the roll distribution and `iRng` (done: class sampler v2, C1c; bank weapons too since 2026-12-10, user request: taken out one at a time to read `iRng`, options `WeaponPassFromBank` / `WeaponPassBankScan`, banked again at the end; the bank path is untested in the simulator because its items carry no `iRng`). "Same skills as" groups that differ on the
        page keep one skill set per variant; only captured classes are hand-reviewed in A4.
      - *Future (user, 2026-12-10): group class sampler.* A second sampler that fights with several clients in one
        room in different party compositions, to measure how class effects combine during a fight (party auras,
        buff/debuff stacking, sums vs multiplications) and weapon ranges in different situations. Needs the
        multi-client work (Phase 4) and collector 1.7.0; design with the user before starting.
      - *User (2026-12-10):* the wiki has range tables with weapon examples (found, above); there are no truly
        "static" skills — practically everything rolls inside the weapon range: direct damage, heals, DoT and HoT. The
        roll distribution and its order against crits are unknown to players: research more, else measure them with
        collector 1.7.0 (per-hit damage samples per `actRef`).
      - *ShadowStalker of Time (user):* the Stigma stack defers the damage dealt in the last 10 s. Solo it stays around
        the same DPS because it cannot stack its own damage inside the window; in a group at max haste the rotation
        fits in ~9 s, so every cast re-captures the effective damage of the last 10 s (the previous echo DoT included)
        and the DoT keeps growing, to absurd numbers over time. Other classes ramp in other ways: read each class's
        own mechanics carefully, never one generic model.
    - **Mechanic families (research 2026-12-10, one wiki/official example each):** auto attack driving the class
      (Dragon Knight: Spell Blade ignites Flammable foes into a 3-stack DoT and may stun after Dragon's Might;
      Guardian +6 mana per auto attack); recorded damage released later (ShadowStalker of Time, Umbral Stigma); delayed
      damage (DeathKnight); HP-cost skills (Evolved Pumpkin Lord 20 % HP; SSoT Silhouette 380 % AP to self, official);
      damage from missing HP + lifesteal (Berserker Breaker); ammo/reload and stances (Chrono ShadowHunter);
      summons in order (Arcana Invoker); cooldown reset (BladeMaster Uke Negashi); mana from hits scaled by own HP
      (Legion Revenant, Lord of Order, Dragon Knight); auto attack cooldown 1.5 s (Legion Revenant, Dark Casters,
      [official 2020](https://www.aq.com/gamedesignnotes/combatchangeslivestreamdns-7888)). No reflection found.
    - **Vertical slice (proposal):** Chrono ShadowHunter (slot 0 not automatic, ammo, stance), Dragon Knight (auto
      attack drives DoT stacks and stuns), ShadowStalker of Time (recorded damage echo; [official design
      notes](https://www.aq.com/gamedesignnotes/heromartcalclass17-6180) + wiki; the echo % is unknown), plus one plain
      and one mana-heavy captured class.
    - **Determinism:** same-time events ordered by time, then a stable key, then creation order; effect procs on their
      own RNG domain; aura collections in ordinal order; stacks in integers.
- ✅ **Class sample script (2026-12-09, user request, designed in a team debate):** `tools/skua/SkuaSim_ClassSample.cs`
  (installed in `%APPDATA%\VibeSkua\Scripts\SkuaSim\`, which that repo's `.gitignore` now ignores) fights the Testing
  Dummy (`/classhall` r4: `/classhalla`, "Class Hall A", has no monsters) with every owned class for 5 min of active time.
  - **Setup per class:** each class gets its own new private room and is equipped through CoreBots `EquipClass` (mode
    Base); no gear or consumables are changed.
  - **Timing:** dead, alone-in-room and room-change time do not count; the wall cap is 10 min per class.
  - **Progress:** a JSON file keyed by "class|rank", resumable, with no character name.
  - **Caveat:** classes taken out of the bank stay in the inventory, because CoreBots refuses to bank classes on
    Game4000.
  - **Test:** scenario `scenarios/class_sample.json` (classhall from the gamedata v4 backup).
- ✅ **Collector: an unreadable gamedata.json is never replaced (2026-12-09).**
  - **The incident:** a PC crash on 2026-12-05 06:47 left gamedata.json and its .bak unreadable. The store swallowed
    the error and saved an empty database over them, losing 444 → 346 maps and 111 → 73 classes. The fullest copy
    left, from 2026-12-03, is kept in `%APPDATA%\VibeSkua\SkuaSim\recovered\`.
  - **Now:**
    - A file that does not load is kept as a dated copy and the .bak is tried.
    - When nothing loads the store throws, writes `gamedata.load-error.txt` and saves nothing.
    - The .bak rotates only from a primary that just loaded.
    - Temp files are flushed to disk before the swap.
    - No write without the mutex.
    - A failed flush keeps its delta in memory for the next one.
  - Collector test 16. Deployed as collector 1.6.2 (2026-12-09).
  - **Recovered (2026-12-09, user approval):**
    - The 2026-12-03 database (213979 flushes) was merged with the one restarted on 2026-12-05 (137050) through
      `MergeInto`, giving 517 maps, 115 classes, 2647 monsters and 13390 items.
    - The data between 2026-12-03 and 2026-12-05 is lost.
    - Backups: `gamedata.pre-recovery-20261209.json` and the folder `%APPDATA%\VibeSkua\SkuaSim-backup-20261209-pre-recovery`.
- **Quest prerequisites (user decision, 2026-11-25):** the harvester never forces a quest it cannot accept. Quest-gated sampling only uses quests the account can accept (`IsUnlocked`, requirements met); when a questline is needed it runs autonomously in order (the existing story script) rather than trying to accept a locked quest.
**Class benchmark (2026-11-28, user request; ✅ phase 1 written, not yet run in game):** `tools/skua/SkuaSim_ClassBench.cs` measures every class of an endgame
account on the classhall **Testing Dummy** (cell `r4`, level 75, 100M HP; only this target — AoE is a separate test), in a
private room, so SkuaSim can later calibrate each class and search enhancement/consumable/team combinations offline.
User decisions:
- **Rounds:** 10 rounds × 2 min per test, fixed. Every class of the account is tested, in no particular order; the run resumes
  from its results file.
- **Enhancements:** one item per enhancement to test: weapons, helms and capes from inventory or bank (any item may be
  re-enhanced), each enhanced once with its own enhancement, so a test only swaps items; the class is re-enhanced per test
  (one copy). Never Hearty (helm) or Acheron (weapon). Endgame accounts with the enhancements unlocked; a missing one is
  skipped and reported. Gold runs out → `Farm/GoldFarm.cs` (`DoFarmGold`).
- **What to test per class:** the builds of the user's *Simplified classes guide* (xlsx, read by `skuasim bench-plan`), the
  `UltrasLW/CoreLoneWolf.cs` presets, every `AdvancedSkills.json` mode of the class, plus the guide's explicit combos.
- **Duplicates:** classes with identical skills (names, descriptions, damage, cooldown, mana, compared in game) are tested once
  and recorded as duplicates; CoreLoneWolf `AlternateClassNames` too. Classes with no rotation anywhere are listed, not tested.
- **Consumables:** the UltrasLW scheme (one tonic + one elixir + one combat potion) and the guide's sets; crafted up to the
  item's max stack through the existing `PotionBuyer` (`Other/Various/Potions.cs`). Situational items (scrolls, Bananach's
  Last Will…) are not tested.
- **Measured:** DPS from the dummy's HP drop (all sources, also DoTs), own hits/crits/misses/DoT and damage per skill from the
  `ct` packet keys confirmed in `packet_schemas.json` (`sarsa[].a[]` `type`/`hp`/`actRef`, `sara[].actionResult` `typ: "d"`),
  self and target auras (`Bot.Self.Auras` / `Bot.Target.Auras`), stats (`Bot.Player.Stats`), deaths, consumables used.
  Nothing with the character name is written.
- **Done (2026-11-28):** `skuasim bench-plan` reads the guide (two fixed sheet layouts + "Chrono Index"; the user's guide:
  91 classes, 358 builds, 146 consumable sets, 9 combos, every enhancement text understood); the Skua script runs builds →
  rotations (on the best build) → consumables (on the best build and rotation), resumable from `class_bench_results.json`;
  the simulator answers `IPluginManager` (no plugins) so CoreLoneWolf's skill engine starts; Core test 29. In the simulator
  the dummy does not reset, and there are no `ct` packets or consumable auras, so own damage/auras stay empty there.
- **Open:** the guide's short consumable names ("Battle Elixir", "Keen Elixir", "Divine Elixir"…) map to the Potent/Unstable
  items PotionBuyer crafts (`consumableAliases` in the plan, unverified); items it cannot craft (Hole-y Cheese, Blessed
  Coffee, Velocity Elixir…) are used only when owned. SkuaSim does not import `class_bench_results.json` yet.
- **Phase 2 — groups (later):** private room (up to 10 players), 11 accounts on one PC. Teams of 4 (2 DPS + 2 support,
  1 DPS + 3 support) and 7 (4+3, 5+2, 3+4), plus the teams of the Ultra scripts and the guide's group builds; team DPS, each
  player's share, auras/buffs/debuffs. Simulating teams in SkuaSim needs Phase 4 (multi-client clock, per-account RNG).

- **Tests outside this machine:** tests need a local Skua install. The scenario suite now reads a frozen data snapshot (done 2026-11-24), kept local in the git-ignored `data\snapshots\` (≈ 32 MB with QuestData); committing or publishing one (e.g. as the Phase 6 starter DB) is still open.

## OMNISCOPE Unification (Phase 6)
1. **Downstream OMNISCOPE Unification (`wtffidy/VibeSkua` — Phases 3–5):**
   - **Static Map SWF Extractor (`MapSwfExtractor`):** expand `Skua.Plugin.Omniscope` (`AqwMapSwfDownloader.cs`, `SwfSourceIndexer.cs`, `LocationSwfShopIndexer.cs`) to extract map cells/labels, quest/mapItem references (`getMapItem`, `isQuestInProgress`), shop/merge references, and static NPC/monster names into `map_swf_index.json` (SHA-256 cached, comment-stripped ActionScript parser). *Note: Monster SWFs are excluded because they only contain art/animations; monster damage, intervals, and auras come from `SkuaSim.Collector`'s `ct` packets.*
   - **Cross-Reference Engine & Explorer UI:** unify `map_swf_index.json` + `gamedata.json` into a relational graph (`Map ↔ Monster ↔ Quest ↔ Shop/Merge`) with explicit provenance (`static:swf`, `server:packet`, `runtime:observed`, never fabricating missing fields) and expose it in `OmniscopeWindow` and generators (`WeeklyReleaseGeneratorV3` / `MergeTemplateHelperV3`).

## Phase 4 — Next Milestone Scope (Multi-Client Army, Live Loadouts, Potions & Aura/Boss Simulation)
1. **Shared World Room & Multi-Client Coordinator (`ArmySimulationRunner` — up to 20 players):**
   - Spawn `1` to `20` simulated clients concurrently in one shared `SimWorld` room system with a single synchronized `SimClock` (lockstep/event-driven virtual time across client threads so no account races ahead in virtual time).
   - Shared room monster instances (HP pool, aggro/taunt, simultaneous DPS contributions, shared kill credit, and per-player drop rolls).
   - Multi-account `Bot.Map.PlayerNames` / `Bot.Map.Players`, `Bot.Player.Goto(playerName)`, party invites/membership, and isolated per-account `Inventory`/`Bank`/`Quests`/`Options` while sharing `Army*.sync` / `character_locations/` / `army-control-jump.json` coordination cleanly.
2. **CoreBots (`CBO_Storage`), Functional Skua Options & Live Class/Enhancement Swapping:**
   - **Scenario CBO (`CoreBotsOptions`) Integration:** materialize an isolated per-run `CBO_Storage(<Username>).txt` from the scenario (with 1-click **Load CBO...** import from existing VibeSkua/Skua `options/` files in `SkuaSim.UI`) so `CoreBots.SetOptions()` / `ReadCBO()` deterministically receives scenario settings without leaking real disk profiles:
     - **Combat Role Classes & Gear:** `SoloClass`, `FarmClass`, `DodgeClass`, `BossClass` (+ `ClassUseMode`, per-role `EquipCheck`/gear lists), pre-seeded into inventory/bank and backed by the Collector databank.
     - **CoreBots Decision Flags:** `DisableBestGear`, `DisableAutoEnhance`, `RestCheck`, `PrivateRooms` + `PrivateRoomNr`, `PublicDifficult`, `BankMiscAC`, `BankUnenhancedACGear`, `MessageBoxCheck`, `StopLocationSelect`, `ActionDelay`, `ExitCombatNr`, `HuntDelayNr`, `QuestTriesNr`, `QuestMaxNr` (plus syncing CBO boost flags with scenario Boosts).
   - **Functional `Bot.Options` & `Bot.Lite` Overrides (UI + Scenario):** expose only simulation-impacting Skua runtime options (`AcceptACDrops`, `AcceptAllDrops`, `RejectAllDrops`, `AggroMonsters`, `AggroAllMonsters`, `HuntPriority`, `RestPackets`, `SafeTimings`, `JoinMapTries`, `QuestAcceptAndCompleteTries`, `Bot.Lite.ReacceptQuest`), explicitly excluding cosmetic/FPS/UI-only flags (`HidePlayers`, `DisableFX`, `LagKiller`, `IncognitoMode`, `SetFPS`, `CustomName`, etc.).
   - **Live Class & Enhancement Swaps:** fully simulate mid-run class switches (`Core.EquipClass(ClassType.Solo/Farm/Dodge/Boss)`, `Bot.Inventory.Equip`) and live enhancement changes (`Adv.EnhanceItem`, `%xt%zm%enhanceItemShop%`, Awe/Forge swaps), immediately recalculating `StatEngine` (HP, DPS, Crit, Haste, Dodge, skills, and procs) and updating Live Client telemetry.
3. **Potions, Elixirs, Tonics & Scrolls Simulation (`UltrasLW` Support):**
   - Model real AQW consumables (Potions, Elixirs, Tonics, and Scrolls — e.g., *Fate Tonic*, *Sage Tonic*, *Body Tonic*, *Potent Battle/Malevolence/Destruction/Revitalize Elixir*, *Potent Honor/Malice Potion*, *Felicitous Philtre*, *Scroll of Enrage*, etc.) with inventory stack consumption, equip-to-potion-slot (`skill 5`), cooldowns, virtual-clock buff durations, stat/DPS/heal/taunt effects in `StatEngine`, and aura visibility.
4. **Active Aura, Buff & Ultra Boss Mechanics Engine (using Collector's captured `ct`/aura/zone data):**
   - Simulate timed player & monster auras (`Bot.Self.HasActiveAura`, `Bot.Target.HasActiveAura`, stacks `stk`, party buffs like LoO/AP/SC/LR) and boss cues (`animStr`, event zones, nuke intervals) captured in `gamedata.json`.
5. **Army Scenario & UI Support:**
   - Multi-account scenario definitions (`accounts[]`, supporting up to 20 players with per-account username, level, role classes, boosts, enhancements, potions, and script options) and an **Army Overview** tab in `SkuaSim.UI` showing all accounts' live map/cell/HP/class/status, per-account logs, and synchronized pause/stop.

## Public Distribution & Developer Release Checklist
`SkuaSim` is **100% standalone** (zero AI dependency, runs completely offline on any developer's machine). Before publishing a public release for external developers:

### End-User Requirements
1. **OS:** Windows (required by `System.Windows.Forms` references in `CoreBots.cs` and Skua scripts).
2. **.NET Runtime:** .NET 10 Desktop Runtime (`Microsoft.WindowsDesktop.App`), or publish `SkuaSim` as a self-contained binary.
3. **Installed Client:** **VibeSkua** or **official Skua** installed locally (plus `Scripts\` and `QuestData.json`). `SkuaSim` uses `<Private>false</Private>` and resolves `Skua.Core.*` assemblies from the user's machine at runtime without redistributing third-party client binaries.

### Pre-Release Tasks
1. **CLI & Config Ergonomics:** expose `--skua-assemblies`, `--skua-data`, and `--scripts-dir` flags in `SkuaSim.Cli` (complementing `SKUASIM_SKUA_ASSEMBLIES` / `SKUASIM_SKUA_DATA` env vars) (✅ `--max-real-sec` help now says `0 = unlimited`; ✅ `--max-no-progress-min` and exit code `3` added), ✅ the hardcoded OneDrive mirror default is removed, ✅ `skuasim import-data` merges testers' Collector exports into the simulation (the contrib folder), and `skuasim init-scenario` is still to do.
2. **Official Skua Compatibility Pass:** verify assembly resolution, .NET version compatibility, and interface signatures against an official Skua installation (currently verified on VibeSkua / .NET 10).
3. **Baseline Game Database:** curate a clean, anonymized starter `data/gamedata.json` in the release so developers can test common maps/monsters immediately without waiting to collect data first.
4. **Repository Hygiene & Packaging:** ✅ `.gitignore` and ✅ English `README.md` done; remaining: open-source license (`LICENSE`) and automated packaged release archive (`skuasim.exe`, `SkuaSim.UI`, `SkuaSim.Collector.dll`).
5. **Security & Privacy Notice:** document clearly (already covered in `README.md`) that `SkuaSim.Collector` never records personal/account data, and that `SkuaSim` compiles and executes real C# script code locally.

## Project Structure
Everything resides directly in this workspace (`SkuaSim\`), organized into .NET 10 projects (`SkuaSim.Collector`, `SkuaSim.Core`, `SkuaSim.Cli`, `SkuaSim.UI`, `SkuaSim.Collector.Tests`, `SkuaSim.Core.Tests`). Existing scripts are **never** modified, and the ArmyFarmerJoeDoAll repository remains completely separate.

## Confirmed Decisions
1. **Target:** compatible with both **VibeSkua and official Skua** (resolving `Skua.Core.*` assemblies dynamically at runtime).
2. **Language:** all source code, UI, CLI, logs, tests, and documentation in **English**.
3. **Execution Order:**
   - **Stage 1 — Collector (`SkuaSim.Collector`):** ✅ Done & verified on live AQW data (6/6 tests).
   - **Stage 2 — Simulator MVP & Data World (`SkuaSim.Core` + `SkuaSim.Cli`):** ✅ Done & verified (11/11 tests).
   - **Stage 3 — Visual Interface (`SkuaSim.UI`) & Realistic AQW Setup Polish:** ✅ Done & verified.
   - **Stage 3.4 — Simulator Robustness (KillQuest hints, Stalled detector, stable hashing):** ✅ Done & verified (13/13 Core tests).
   - **Stage 3.5 — Collector Corrections & Schema v2:** ✅ Done (2026-11-25) — Army simulation runs on real monster levels, rewards and respawns.
   - **Stage 4 — Multi-Client (Army) & Aura/Boss Combat Engine:** 🔜 Next priority after 3.5 (clock coordinator + per-account RNG design to be discussed first).
   - **Stage 5 — Fault Injection, Scenario Assertions & Bug Report Templates:** ✅ Done (2026-11-25) — faults, asserts, data snapshots, diagnostic generator and bug report template; done before Stage 4 so Army work has a regression suite.
   - **Stage 6 — Session Replay & Public Release Packaging:** 🔜 Planned.
