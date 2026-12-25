# SkuaSim — plan history and detailed records

Moved verbatim from [PLAN.md](../PLAN.md) on 2026-12-11, when the plan was reorganized. This file keeps the full
record of every finished stage, the user decisions with their reasons, the verified packet facts and the detailed
design notes of the class-remodeling work. The live roadmap, current stage and open decisions are in PLAN.md; new
entries go there and finished ones are summarized there with a pointer here.

Section references inside this file ("Next item 3", "below", "above") refer to the old PLAN.md layout kept here.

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

---

# PLAN.md as it was until 2026-12-25

Kept whole. References in code and docs to "PLAN §3.2 item N" and the like mean this text.

## Plan — Offline Test Environment for Skua Scripts ("SkuaSim")

Reorganized 2026-12-11. This file is the live roadmap: status, the current stage, what comes next and the open
decisions. The full record of finished work (verified packet facts, every user decision with its reason, design
notes) is in [docs/PLAN_HISTORY.md](docs/PLAN_HISTORY.md); mechanics findings are in
[docs/research/MECHANICS_RESEARCH.md](docs/research/MECHANICS_RESEARCH.md).

### 1. Objective
An **offline, reproducible, standalone, and detailed** test environment where **any Skua/VibeSkua script** (Army, Core*, Farm, Story, Daily, Ultra, etc.) can be compiled and executed against a **simulated game state**. When a bug report arrives, developers can reproduce the user's exact scenario independently (with zero AI dependency), inspect every API call step-by-step, and verify the fix. What matters is the script's behavior and errors; the reward and combat math only has to make runs realistic, not match real timing (ping, stutter and server resets are not modeled).

> [!IMPORTANT]
> This does **not** recreate AQW or use Artix Entertainment's assets or servers. Scripts only interact with the game through the Skua API (`IScriptInterface` and related interfaces), so we only need to simulate **that API** and a lightweight in-memory world behind it.

```mermaid
flowchart LR
    A["Any .cs Script (+ //cs_include)"] --> B["Compiler (Roslyn, matching Skua)"]
    B --> C["Compiled Script"]
    C -->|calls| D["FakeScriptInterface (real Skua interfaces)"]
    D --> E["Simulated World & StatEngine"]
    F["Scenario (JSON) + faults + asserts"] --> E
    G["Game Data (QuestData.json + Collector DB + snapshots + wiki class catalog)"] --> E
    D --> I["Trace + Report + Avalonia 12 UI"]
```

**Data sources, in order:** scenario > collected data (`gamedata.json` + testers' `data\contrib\`, + `QuestData.json`)
> synthesized fallback (always reported, Violet in the UI). Game rules researched on the AQW Wiki are coded with the
page cited; the simulator never reads the network. **Limits:** Windows-only (CoreBots uses `System.Windows.Forms`);
bugs that depend on exact server timing or Flash quirks need the combat engine and Phase 6 replay.

### 2. Status

| Phase | Scope | Status |
|---|---|---|
| 1 — MVP | Loader, Roslyn compile with `//cs_include`, `FakeScriptInterface` via `ProxyHub`, virtual clock, trace | ✅ Done |
| 2 — Data-driven world | `QuestData.json` + collected data + scenario JSON + boosts, boost gear, Awe/Forge unlocks | ✅ Done |
| 3 — UI | Avalonia 12 dashboard, scenario editor, Script Options, export | ✅ Done |
| 3.4 — Robustness | AST hints, `Stalled` detector, stable hashing, cross-process determinism | ✅ Done 2026-11-20 |
| 3.5 / 3.6 — Real data | Collector schema v2-v4, real XP/gold/CP/rep, respawn, drop attribution, AE calendar, server resets | ✅ Done 2026-11-25 |
| 5 — Faults & asserts | Fault injection, scenario `asserts` + `skuasim test`, data snapshots, diagnostic + `bug-report` | ✅ Done 2026-11-25 |
| **Current — one-client combat fidelity** | Every AQW class modeled with its real mechanics; stat model, weapon damage, mana, auras (§3) | 🔄 In progress |
| 4 — Multi-client (Army) | Up to 20 clients, CBO roles, live swaps, consumables, boss/aura scripts (§5) | 🔜 After the current stage (user, 2026-12-10) |
| 6 — Replay & release | Session replay, OMNISCOPE unification, packaging (§6) | 🔜 Planned |

**Collector:** 1.12.0 (2026-12-14, schema 9) fixes saving with many clients open: one save file per client, merged by one client at a time
(the logs of 2026-12-13 had 1,218 saves that gave up waiting for the lock, about 10 % of the attempts with 14 clients). Tested with 20 client
processes, 6 killed halfway, every save counted once; installed 2026-12-14 and checked live the same day
(schema 9 written, inbox files merged, orphan temp files deleted).
1.11.0 deployed 2026-12-14 (schema 8: turn-ins counted once with
reward statistics, protocol registry, raw packet archive up to 256 MB, monster attacks, aura effects; from `collector-complete`). First live session checked
2026-12-14 (21 clients): turn-ins match the reward samples 1:1, raw archive written without dropped packets, monster attacks and aura
effects plausible; 190 new protocol fields still need a game/account verdict. **Scenario suite:** 3 scenarios with asserts
(`joinlegion_faults_lv100`, `sandsea_rep_lv100`, `shaman_rankup_lv100`), 3/3 at the last baseline (B3).

### 3. Current stage — one-client combat fidelity (class remodeling)

**Goal (user):** one client plays like AQW itself, for every class that exists in AQW, with each class's real skill
mechanics — never one example or an average DPS. Only then does Phase 4 start.

**Method:** wiki catalog → mechanics spec per class → collector verification → simulator. Source confidence per number:
packet > official Design Notes > wiki > community guide > user statement. An unknown magnitude stays unknown (reported
with `Trace.Synthesize`, never 0 and never a number made from a tier word like "heavy").

#### 3.1 Done so far (details in PLAN_HISTORY.md)
- **Wiki class catalog** (`skuasim classes-update`, `data\aqw_classes.json`): 373 pages, 277 classes, 274 complete, 3 partial.
- **Stage 0 + A1:** effect model records and `data\aqw_class_specs.json`, sentence census (13,278 sentences, none dropped).
- **A2 parsers round 1:** auras, passive stats, stacks, DoT/HoT, mana, stuns, proc chances (1,033 mapped, 250 partial).
- **RNG split per domain** (`CombatRng`/`MonsterRng`/`DropRng`/`QuestRng`/`RoomRng`, `procs`).
- **Skua rotation fixes A-F** (generic rotation, first-mode fallback, User file only, executor off until Start…).
- **B1 event engine:** one event per damage source, monster attack chains.
- **B2 cooldowns and mana:** haste, GCD 1,500 ms, Skua executor emulation, mana pool and costs.
- **B3 auras and rules:** `AuraState`, spec effects, AdvancedSkills rules ported from Skua.Core 2.1.6, auto attack after an offensive skill (client code).
- **Collector C1 / C1b / C1c / C1d (1.7.0-1.8.1):** per-`actRef` buckets, owned-weapon stats, mana buckets with cause and context.
- **Class sample script** `tools/skua/SkuaSim_ClassSample.cs` v2 (Testing Dummy, mana phase, weapon pass incl. bank).
- **Joint mechanics research (2026-12-11):** client stat model, wDPS, `iRng`, crit, mana families confirmed; `StatEngine` derived stats shown wrong; collector data bugs found.

#### 3.2 Next stage tasks (approved by the user 2026-12-11; research tasks merged with the pending tracks)
Each item names its owner (docs/DEV_TEAM.md). Order inside the stage: 1 and 2 can run in parallel; 3 needs 2 deployed.

**Done:** items 1, 2, 4, 8, 9 (2026-12-12) and 3, 10-13 (2026-12-13). Open: 5, 6, 7.

1. **Simulator — stat model and weapon damage (MoonLord; replaces track B4).**
   - Replace `StatEngine`'s derived stats (`StatEngine.cs:312-346`) with the client model `Game.applyCoreStatRatings`:
     category from the class catalog or `sClassCat`, level divisor 0.39375 × baseHP(L), crit multiplier included.
   - Weapon damage: wDPS = round(baseHP(EnhLvl)/20 × EnhDPS/100 × 0.85) + round(AP/10); uniform ± `iRng` spread around
     the enhancement-level middle; crit hit = hit × `$scm`.
   - Caps are client-side (50 % haste, 80 % damage reduction, 0.1 All Out floor): apply them where the client does
     (cooldown math), not to the raw stats. Supersedes the 2026-12-09 cap list.
   - Keep CooldownChange reset/reduce (`SimWorld.Auras.cs:413-422`) reported as synthesized (no client counterpart).
   - `SimWorld.Rest()`: out of combat only, one request every 2 s (today it heals at once, even in combat).
   - Open: skill hit vs wDPS (simple 2 × DPS × skill damage does not fit; `dsrc` codes undecoded) and INT → `$cmo`.
     Partly settled 2026-12-14: `dsrc` names the power a skill scales with (item 6).
2. **Collector 1.9 (Calamitas; takes in tracks C2 and C3).** Schema change ⇒ migration and Collector tests from real samples.
   - Store `sClassCat` from `updateClass`; class-sync guard (drop stat rows whose innate stats contradict the class).
   - Keep the `sAct` skill range instead of Skua's `infiniteRange()` 20000.
   - wDPS/AP only from a stat packet after an equip; time-weighted crit (or crit chance attached to each result).
   - Auto attack interval histograms split by target change and `$tha` updates; fight time per target and damage per
     10 s (C3); respawn samples without the 500 ms floor.
   - Own auras by caster with each mana/crit sample (C2 aura timeline; unattributable DoT ticks → `ambiguous`).
   - Raw HPREL (damage, max HP, crit, delta) tuples, bounded, to fit the HPREL mana formula.
   - Drop counts split by how many clients saw the kill and by eligibility (stack full, quest active, item in bank):
     the test for the group-drop dispute. The user's one-roll rule stays until then.
   - Allowlist an `spcs` sample.
3. **Class sampler session (user runs it, with collector 1.9).** A solo run (one account, no party) for mana and buffs,
   draining mana before the idle phase; weapon pass with the same enhancement level on every weapon; plus one caster
   class (INT → `$cmo`).
   *Done 2026-12-13:* 96 classes, each with all 7 class-hall rooms; 3 passes were interrupted (Mythic Elemental Warrior mini boss, Doom
   Metal Necro and Warrior one weapon each). *Data review:* frozen as snapshot `2026-12-13`. Findings:
   - 15 weapon-pass buckets also hold uses recorded before Collector 1.9, which had no 10-second windows. Checked by subtracting the v6
     backup: the rest is consistent. For Barber, ArchPaladin and Cryomancer with the level-1 weapon the new part is auto attacks only.
     `MeasuredClassDamage.WindowsCoverBucket` keeps these buckets out of the haste measurement and out of `class-accuracy`.
   - The ultra phase is shorter than 170 s in 54 of 103 runs (death cap).
   - **Collector bug, fixed 2026-12-14 in 1.11.0:** a turn-in that paid no reputation erased the known value: quests
     491, 795, 796, 922, 2082, 2083 and 2677 lost theirs. `CapturedQuestReward.KeepReputationOf` keeps it, and the 7 values were
     restored from the v3-v5 backups with the Collector test runner (`--restore-rep`, clients closed). Until a newer snapshot has them, the scenarios stay on `2026-11-24` (on `2026-12-13` quest 922 gives 0).
4. **Sources (Skeletron).** Drop eligibility rules, level-difference effects, and the Game.swf build Skua loads today
   (the research used `Game4000r9.swf`).
5. **Wiki specs (Skeletron), tracks A3 and A4.** A3 parsers round 2 (conditions, stack consumption, stances/resources,
   procs, summons, lifesteal); A4 hand-checked specs, captured classes first, plus the 3 partial catalog pages.
   *A3 done (Skeletron, merged 2026-12-23; Core test 100, `SKUASIM_CORE_ONLY=specs`):* 1,587 of 7,183 sentence entries read, 396 partial (before 1,042 and 251);
   captured classes 889 and 240 (before 551 and 142). The new readings are in `PendingEffects`, which the simulator does not read yet. No lifesteal,
   stance change or event trigger could be read whole: they go to A4. The director read 70 random new readings against the text: no new error.
   - After P6-P7: regenerate `data\aqw_class_specs.json` (`skuasim class-specs census`); two Abyssal Angel buffs move from the monster to the player.
   - Then MoonLord simulates `PendingEffects`, conditions and procs first, with `class-accuracy` before and after (measured damage already holds much of it).
   - A4 order: largest KPM error first, input `docs/research/2026-12-23_class_specs_a4_queue.md`.
   - Known limit (since A2): `StatMod.PerStack` = false also when the text does not say whether a stacking aura's bonus is per stack
     (27 auras in `Effects`, 14 in `PendingEffects`, e.g. Kathool Adept's Feeding). Make "not stated" its own value before simulating them.
6. **Class fidelity against captured fights (MoonLord), after 1-3.** Every class with sampler data (item 3: 95 classes) is simulated
   and compared with its own captured fights: damage per skill, mana, auras, single target and groups. The largest gaps are
   fixed first. Classes without captured data are not test targets.
   *Progress (2026-12-13):* `skuasim class-accuracy` fights the class-hall dummy with each captured gear bucket and compares it with the
   game (209 single-target fights of 94 classes; `--holdout` hides the tested weapon's data). Median DPS error 47 % → 9 % (16 % with
   the weapon hidden); fights off by more than 2x: 95 → 7. What changed:
   - skill damage comes from the captured hits and crits per skill, scaled by weapon DPS and damage boost
     (`World/MeasuredClassDamage.cs`), instead of the invented class DPS; classes without data keep the old estimate, reported;
   - UseIfAvailable rotations move on from a skill on cooldown (holding gave 48 % of the real skill uses, moving on 97 %);
     only WaitForCooldown waits;
   - the measured haste of the class's own fights (its buffs included) sets the cadence;
   - area skills hit up to `MaxTargets` monsters of the cell; the captured `sClassCat` decides the stat model.
   *After the data review (snapshot `2026-12-13`, 196 fights of 95 classes):* median 8 %, 16 % with the weapon hidden; off by more than
   2x: 1 (7 hidden). Worst: Chrono DataKnight (one rare, very large slot 4 hit decides the fight), Kathool Adept, MindBreaker, Oracle.
   *Weapon scaling (2026-12-14):* median 8 %, 11 % with the weapon hidden (was 16 %); within 25 %: 158 of 196 hidden (was 134); off by more
   than 2x: 1 (4 hidden, was 7). What changed:
   - each skill scales with the power its own `dsrc` names, not its class's: AP… (also BTX, BT1) weapon + AP/10, SP… weapon + SP/10,
     APSP…/SPAP… weapon + AP/10 + SP/10. Found from level 1 against level 92-100 weapons; the other codes and the digit are still undecoded;
   - other weapons are predicted from buckets without kills (5 % off per use; buckets with farm rooms 17 %), and buckets where only the
     auto attack ran are left out;
   - skill slots unlock at class rank 2, 3 and 5 (slots 2-4; the simulator used ranks 1, 2 and 3 and tied the potion
     slot to rank 5); `class-accuracy` fought every low-rank bucket at rank 10.
   *Mana (2026-12-14):* a captured class now pays its mana costs with its captured gains (`World/MeasuredClassMana.cs`, Core test 54).
   Measured with 5 seeds per fight, before → after: median error 7 % → 5 %, mean 11.5 % → 8.9 %; weapon hidden 10 % → 9 %, mean 15.4 % → 12.9 %;
   off by more than 2x: 1 → 0 (hidden 2 → 0); mean difference in skill uses 18 % → 15 %. What was found:
   - two families: fixed gains (auto attack 6, crit 9; agile classes 3 and 5; nothing on skills; 3 per hit taken or 9 per dodge), or
     every hit gives mana in proportion to damage / own max HP, crits about 1.5 times as much. A line per skill covers both;
   - weapon procs (about 10 each) and over-time effects give mana too; some gear changes costs (Arachnomancer skill 4: 14 instead of 21),
     so costs, over-time mana and dodges come from the character's own gear when captured;
   - Martial Artist is charged on its next auto attack: not modelled, its mana never limits it (reported, like any uncaptured class);
   - proc and DoT damage was divided by all uses but dealt only on landed damaging ones (a little too low); corrected;
   - `class-accuracy` fought every class with the same single seed, so all shared one luck: now 5 own seeds, and the dummy attacks back.
     Older numbers (8 %, 11 %) are not comparable with these.
   Worst now: Kathool Adept (the rotation uses skill 3 four times too often), Chrono DataKnight (rare hit), King's Echo and Chunin (too many
   skill uses), Evolved Shaman, LightCaster, Oracle (too little damage). Dragonlord got worse (1.0 → 0.77) although its uses now match: its
   overused skills hid damage that is too low. Classic Defender's rotation fires half as often as the game.
   *Stacks, DoT and procs over time (2026-12-14):* the captured damage now lands when it does in the game (`World/MeasuredClassDamage.Variation.cs`,
   `World/SimWorld.MeasuredExtras.cs`, Core test 55), instead of as one average per use:
   - weapon procs roll on their own (damage, crit and mana); DoTs tick on the monster every 2 s at the captured rate and go on after the
     attack stops, for the captured duration (8 s, reported, when the data does not tell it);
   - the first hits of a fight are weaker while stacks build up (1/3 of the captured slots do it), and skills that alternate between weak
     and strong hits do so. Stacks are lost on death or after 10 s without a hit (own value, reported).
   The average was already right, so the DPS error hardly moves: median 5 % → 6 %, mean 8.9 % both; weapon hidden median 9 % → 10 %, mean
   12.9 % both; within 25 %: 182 → 181 (hidden 165 → 168); none off by more than 2x. The gain is in short fights, farm kills and target changes,
   which `class-accuracy` does not measure. Still open: all DoTs of a class run as one, because a tick does not name its skill.
   *Leaving combat (user, 2026-12-14):* by dying, jumping (the own cell too), changing maps or logging out, it resets the fight: with no other player
   in it, every monster that fought him is back at full HP without auras or DoTs (`SimWorld.Aggro.cs`, Core tests 37, 49, 55). Before, it kept its lost HP and an uncaptured class's DoT went on.
   *Healing, damage reduction, area skills (2026-12-14):* a captured class no longer uses the invented archetype for them
   (`World/MeasuredClassDamage.Sustain.cs`, `World/SimWorld.MeasuredSustain.cs`, Core tests 52 and 56). What was found:
   - direct heals scale like damage, damage boost included (Pyromancer 2,748 with a +51 % weapon, 1,820 without); heal ticks do not
     (Frostval Barbarian 886 and 886) and come every 2 s per effect. Party heals count once per use for the player;
   - drain skills (`dsrc` Leech…, HPSteal…) send no heal result: the HP rises by a fixed share of the maximum (Necromancer 27 %);
   - one Health Vamp proc heals 2 × (weapon part + AP/10 + SP/10), no boost, no crit: predicted 446, 464, 488, captured 446, 463, 488;
   - **the server applies the 80 % cap on damage reduction** (was open): damage = base hit × max(0.2, `$cai`), and
     class, cape and auras add up in `$cai`. The resting value per class was captured; the monsters' average hits are corrected for the
     defense of the characters they landed on when the data tells it (Collector 1.11.0 and later);
   - most area skills hit every target alike; Mage 3 and ArchPaladin 4 deal half to the others, Enforcer 2 and Rustbucket 3 1.8 times.
   - HP costs come from the captured skill texts ("Costs 20% of your maximum health", "10% … per target hit") and are paid only when
     the class's own captured HP losses show them (Void Highlord: 2,055 of 2,055 losses on casts are 20 %); a cost without a size,
     only in some state, or never seen is reported. What happens below the cost is unknown: 1 HP is left (reported);
   - the duration of a heal over time comes from the same texts, else from the aura they name; 8 s (reported) for the rest.
   Still open: no comparison of survival with captured fights (`class-accuracy` keeps the HP full; the captured HP changes are split by
   cause, not by gear or monster). **Collector bug found 2026-12-14:** a class can be stored with another class's skill list
   (ArchPaladin held Dragon of Time's on `2026-12-13`; in the live data Blaze Binder holds StoneCrusher's, Glacial Berserker and Lord of
   Order share one, Bard holds FireLord Summoner's). *Fixed in 1.13.0:* a live read of the client that a class change overtook put
   the previous class's name back, so the new class's `sAct` list (and what it did until the next read) went to the old class.
   Such a read is now dropped and repeated (`IsStaleLiveReadLocked`, Collector test 26). Lists already stored wrong are replaced
   the next time that class is equipped; fights filed under the wrong class before 1.13.0 cannot be told apart.
7. **Golden spec + ratchet tests C4 (Calamitas):** no Roslyn, under 2 s.
8. **Skua wait timing (MoonLord; added by the user 2026-12-11).** `Wait.ForTrue` timeouts count iterations ×
   WAIT_SLEEP like Skua.Core (not seconds), and WAIT_SLEEP = 100 ms as in Skua.Core (the simulator used 250).
9. **HP and MP regen research (Skeletron; added by the user 2026-12-11).** How (or whether) health and mana
   regenerate in AQW, in and out of combat. The user's understanding: neither exists as a passive regen. Today the
   simulator heals ~6 %/s out of combat (no source, reported) and rest is synthesized at 15 %.
   *Result ([docs/research/2026-12-12_regen.md](docs/research/2026-12-12_regen.md)):* no source for passive HP regen, so the
   6 %/s heal was removed (user, 2026-12-12); rest stays synthesized. Collected mana shows generic +3 steps in combat
   (21 of 23 classes; party effects not excluded) and +15 out of combat (probably the rest answer). To settle: a solo
   session (in combat without attacks, idle with RestPackets off, manual rest, RestPackets on), which first needs an
   own-HP series, a quiet-interval timeline and a `restRequest` flag in the Collector (Calamitas; proposed, not approved yet).
10. **Class sampler v3 + own HP in the Collector (Calamitas; asked by the user 2026-12-12).** Item 3 waits for this, so the
   user installs and runs once.
   *Deployed 2026-12-12 as 1.10.0 (schema stays 7); next: the user samples one class, then the long session (item 3).* About 24 min per class with the overhead.
   - Collector 1.10: own-HP series by cause, quiet-interval timeline (HP and MP), `restRequest` flag (item 9's open questions).
   - Sampler: every phase lasts 3 min (user, 2026-12-12: shorter phases give too little data); at most 2 weapons per class
     (lowest and highest `iRng`). About 21 min active per class with everything on (v2: ~17 min with 4 weapons).
   - Sampler: new modes in `/classhall`: AoE farm on groups (r4d 3 and r4e 6 Mob Dummy, r4f 3 Elite, r4g 3 Mini Boss) with the
     class's Farm rotation, single targets of other levels (r4c Boss, r4h Ultra), and the regen steps (in combat without
     attacks, idle with RestPackets off, manual rest, RestPackets on).
11. **Passive regen in the simulator (MoonLord; approved by the user 2026-12-12). Merged 2026-12-12.** Measured with Collector 1.10.0 in solo
   rooms (`Classes[*].Vitals`): out of combat +15 % max HP and +15 mana every ~6 s with no `restRequest`; after a
   `restRequest` the same step every ~1 s until full; in combat +3 mana every ~9 s and no HP. Replaces the synthesized rest.
12. **Class sampler: several clients at once (Calamitas; approved by the user 2026-12-12). Merged and installed 2026-12-12; used in the real game with 4 clients on 2026-12-12/13 (23 class/rank entries complete).** Clients share one progress file and
   overwrite each other (also the list of weapons out of the bank). Merge on write under a lock, keep each account's weapons
   apart without storing a name, and let clients split the classes instead of repeating them.
13. **Leaving combat (MoonLord; approved by the user 2026-12-12). Merged 2026-12-12: in combat while a living monster has aggro
   ([docs/research/2026-12-12_combat_exit.md](docs/research/2026-12-12_combat_exit.md)); the delay after a move is still unmeasured.** The simulator keeps the player in combat for a fixed 2 s after
   every hit (no source); in the collected data half of the out-of-combat gains came sooner. Find the real rule and replace it.
14. **Whole AQW class catalog + clone classes (Skeletron; asked by the user 2026-12-14). Merged 2026-12-14 (376 pages, 103 clone groups; 22 wiki "same skills" pages with different numbers stay out of the data until a packet settles them, user decision). Simulator wired 2026-12-14 (MoonLord, `World/ClassClones.cs`, Core test 58): a class without its own rotation, captured skill data or spec uses its clone's, reported; own data always wins; class-accuracy unchanged.** The catalog holds 279 classes (the
   ones with a rotation or captured). Download, with `skuasim classes-update` (robots.txt, 3 s spacing, ≤ 50 requests per run,
   several runs), the wiki pages of every other AQW class, parse and analyze them (`class-specs census`), and record clone
   classes (same skills under another name or item) in the class metadata, with the wiki as the source, so a clone works
   exactly like its original: same specs, rotation fallback and captured data. Never invented: a clone needs the wiki's word or
   identical parsed skills, and is reported.
   Then (user, 2026-12-14) a mechanics review of every class, owned or not: a taxonomy of all mechanic kinds (ammo auras,
   stacks, stances, mana refills, HP costs, conditional triggers, potions…) with, per kind, what the Collector must capture
   and whether it does today (`docs/research/2026-12-14_class_mechanics_requirements.md`).
15. **Collector capture gaps audit (Calamitas, read-only; asked by the user 2026-12-14). Done 2026-12-14: [docs/research/2026-12-14_collector_gaps.md](docs/research/2026-12-14_collector_gaps.md). User decisions: schema v10 for censored mana intervals; one Collector batch (G1, G2, G4, G5, G6 + item 14's requirement list) with two new sampler categories (group heals, Reload with 4 Temporal Rifts) and one install. Built as Collector 1.14.0 (9192ff6). Left out: group heals (needs a second client healing in the room), the stale-uid class path (no proof), bank items in the unboosted-gear option (item Meta of bank items unverified).** Casts with no mana record (CSH
   Reload, zero-cost and self-target skills, potions `i1`), classes with no mana data, HP gains with an unknown cause
   (ArchPaladin counts more unexplained than total), 35 passives filed under another class. Cause, packet evidence and fix
   size per gap; with item 14's requirement list, one batched Collector update and one install.

16. **Class sampler v4: 3 weapon-variance tests + new test maps (Skeletron maps, Calamitas Collector + sampler; asked by the user 2026-12-15).** Three separate tests in sequence, results stored apart in the same file: fixed (min iRng, <=5, no boost; account has All That Glitters... ID 338), medium (iRng 20-60, nearest 35: Chickenwing ArmBlade, Empowered Dark Caster, Doom Zealith Reavers, Nightlocke Blade), high (iRng >=80: Overfiend Blade of Nulgath, DragonBlade of Nulgath); prefer weapons without a combat boost; a missing weapon is looked up on the wiki (easy shop/drop). New maps replace the /classhall Testing Dummy (Dragonkin, single target, biased): one monster of each race (natural-boost classes), a boss fight, a farm pack, a hard-hitting boss, other suggestions. Sampler: static `_tier` in Key/Unit.Key (v3 data keeps no suffix), Join generalized from classhall, the old 2-extra-weapons pass off. Collector: BenchRooms key `map|cell|MonID|w<weaponId>`, higher MaxRooms, new BenchMaps, tests updated. **Do not touch the simulator damage calc until the data exists.** Goes into the existing 1.14.0 zip, no new release; replacing the published GitHub asset needs the user's OK first. *Built 2026-12-15 (final targets chosen by the user: Testing Dummy or Chaos Lord Alteon, icestormunder farm, Ultra Alteon/Sepulchure; 3 weapon tiers, ~30 min per class). Merged on main, tests green; local dist zip rebuilt and signed, NOT yet uploaded or installed; the five screens (classhall r4, swordhavenfalls r10, icestormunder r2, alteonbattle Enter, sepulchurebattle Enter) and the class Description text are unverified in game. First real runs 2026-12-15 (7 clients): fixed in the same 1.14.0 zip: equip race (wait, next candidate, at most 3 tries), group Start over (15-min marker), old options removed, weapon changed only in a private /classhall room (clients that logged in inside a house could not wear any weapon, stood still and the VibeSkua watchdog sent them back to the house). Runs that started reached all three targets; Ultra Alteon kills weak classes within 25-80 s as intended. Next: the user reruns all clients and sends the logs.* **v5 rewrite (user decision 2026-12-15):** v4 is deleted and the sampler is rewritten from zero, much smaller (same phases and targets, 3 weapon tests, 3 min per phase, rotations from AdvancedSkills, no boosts: boosted gear swapped for unboosted and every slot + class restored at the end/stop/exception, several clients with claims and a group Start over, private rooms, no step idle > 60 s). Stage prompt: `docs/prompts/SAMPLER_V5_REWRITE.md` (Calamitas, Opus). **v5.1 (user, 2026-12-16)** after the first real v5 run (7 clients, clean per-hit data): a class does all its weapon tests before the next class, claims are per class (the account that started a class continues it), classes with a Dragonkin or Human bonus are known by name (the class item description never shows the bonus, so v5 sent both Dragonslayers to the Dragonkin Testing Dummy and doubled their damage; that phase is done again). Open: the two Dragonslayers' fixed-weapon solo samples of v5 are still in `gamedata.json` (`SkillCombatByProfile` does not separate monsters).

17. **Class sampler v5.2: notice a fight that stopped (to check soon; asked by the user 2026-12-16). Built in sampler 6.0 (item 19d); to confirm in the game.**
   20 s without damage = stopped (only 0.12 % of 1.2 million captured intervals are longer): the time is taken back, the attack starts anew, and the log names
   target, HP, mana and skill state. After 3 in a row the phase is "failed" and the next run does it again.
   Found in the v5.1 run of 2026-12-16 (7 clients, 264 phases done, none skipped): Chrono ShadowHunter, medium weapon, farm
   (/icestormunder r2, weapon 64272) is saved as done, but the Collector recorded 1 hit in 180 s. Cause not proven: `Fight` attacks again
   only when no target is selected and never checks that damage still happens.
   - Check first why the attack stopped (stale target, rotation or mana); the class's other 8 fight phases were normal.
   - Sampler: when damage stops for a while, drop the target, attack again and say so in the log; time without damage must not count as a
     finished phase. A class may pause on its own (reload, mana), so choose the limit from the captured fights. Add a sampler test.
   - Redo that phase: with all clients stopped, remove it from `entries` and from the account's `done` in `class_sample_progress.json`.
   - After the full run, look for other stalls: `BenchRooms` `Fights.Windows` should be about seconds / 10 (17-18 for a 180 s phase).

18. **Kills per minute (KPM) next to DPS (approved by the user 2026-12-16).** What matters in AQW is kills per minute; DPS stays as the second
   metric. Analysis and numbers: [docs/research/2026-12-16_kpm_and_guides.md](docs/research/2026-12-16_kpm_and_guides.md) section 0.
   - a. KPM in the run report, the run comparison and the UI: total and while fighting, per monster, average kill time, overkill, respawn ceiling (Calamitas, Sonnet).
   - b. Class table with DPS and KPM by monster HP and pack size, from captured data only, shared kills left out (Calamitas, Sonnet).
   - c. `class-accuracy --farm`: the captured farm rooms simulated and compared in KPM and overkill (MoonLord, Opus).
   - d. DoT ticks never crit (official stats guide, aq.com/lore/guides/stats), where the simulator still lets them (MoonLord, Opus).
   - e. Fix what (c) showed (MoonLord, Opus): the auto attack keeps its cooldown over a target change; a measured auto pace replaces a cooldown
     that the captured intervals contradict (only Chrono ShadowHunter today). Farm KPM error, 108 rooms: median 84.1 % -> 51.2 %, more than 2x off
     47 -> 14; single target unchanged (6 % / 8.9 %). Still 1.5x too fast: weaker hits on fresh monsters and the pause after a kill, both need
     per-room data (item 19). The target count per skill is right as the skill text states it.
   - f. Research left over: potions, unread pages, 2025-2026 balance notes, Elysium's numbers, and farm areas for better class tests (Skeletron, Sonnet).
   - g. Plan for the next class sampler (director): item 19. The running v5.1 session is not touched.
   - h. Skill range script (asked by the user 2026-12-16, Calamitas): `tools/skua/SkuaSim_SkillRange.cs`, apart from the class sampler. Room
     `/mqlesson` p1 (Asteroid, 6,000 HP, 0 damage, room scale 0.6, about 600 px = 1,000 range units to its left); VibeSkua's infinite range is
     off only there, and Disable collisions is on because a wall ends at x 178. Client rule (Game4000r9.swf, `actionRangeCheck`): up to 301 a box
     of range x scale by 30 x scale, above it a circle; every target of an area skill passes the same check from the player. 113 of 118
     captured classes already have their real ranges, so the script confirms them in the game and fills the rest. 3000 is wider than any room.
     *First real run 2026-12-17 (v2, 35 classes, 175 skills): 112 agree with the captured range, none differs, 33 are self skills, 30 were not tested.*
     Many marks were wrongly called unreachable (another set for each class, in the same room): the client ends a walk when two frames give the same
     rounded position (`AvatarMC.onEnterFrameWalk`), and v2 gave the mark up at the first stop. v3 walks on from there, stores the reason per mark, and
     measures the v2 classes with such marks (all 35) again. Installed 2026-12-17; to confirm in the game.

19. **Class sampler v6 and Collector 1.15 (approved by the user 2026-12-16; Calamitas, Opus).** Used after the v5.1 run ends; nothing is installed before.
   - a. Farm rooms by monster HP, 3 min each: `icestormunder` r2 (15 x 4,300), `trygve` r3 (3 x 4,000), `towerofdoom10` r8
     (3 x 19,810), `revenant` r2 (4 x 31,460; the sampler must never wear or sell the ghost class item 47465). All race None. Why: the KPM order of
     classes changes with HP and pack size. [Farm areas](docs/research/2026-12-16_farm_areas.md). Confirm each room once with a free account.
   - b. **One weapon only: fixed damage (user decision 2026-12-16).** The medium and high weapon tests are removed. An owned unboosted weapon of iRng 0-1
     is used; without one the script buys the easiest: Genesis Sword (item 578, iRng 0, 5,000 gold, level 1, no membership, /yulgar shop 16). The simulator
     rolls any other weapon's captured iRng around the same middle. Evidence, same class and room (icestormunder): DPS against the fixed weapon
     median 1.01x with both the medium (34 classes) and the high weapon (27). Chrono Commandant's 0.6x is luck of few a3 uses, its per-skill
     averages agree. About 23 min per class instead of 32 (estimate).
   - The HP/mana return moves out of the Testing Dummy room (r4): its auto-attack-only steps lowered that room's DPS with the fixed weapon only.
   - c. Collector, optional fields per test room, no schema change: per skill uses, hits, crits and damage by hit order on that monster (1, 2, 3,
     4-5, 6-8, 9+) and by target count; DoT ticks per aura by tick order; intervals on the same and on a new target; time from a kill to the next use.
   - d. Item 17 (a stopped fight is noticed and does not count).
   - e. Redo chosen classes: an option with class names, for a class changed by the official balance notes.
   - f. Skill ranges stay out of the sampler (item 18h).
   - *Built, reviewed and merged on `kpm-stage` 2026-12-16 (Collector tests 28-29, Core tests 59-66 and 74-77). Full Core suite and scenarios passed; installed on the user's PC 2026-12-16 (user's OK). Not zipped, signed or released.*
     Finished v5 solo, hard and regen phases with the fixed weapon stay; only the farm rooms are new for them (about 14 min per class).
   - Install on all clients at the same time: a 1.14.0 client that merges drops the new fields without a word (same schema number).
   - To confirm in the game: joining `/towerofdoom10` and `/revenant` with a free account, buying Genesis Sword, the regen phase at the Boss Dummy
     with strong classes, and the ping shown by the Collector.
   - *First real run 2026-12-17 (7 clients): 96 of 106 classes complete by 09:35, no failed phase, every farm room has the per-hit detail. Both new rooms
     can be joined with free accounts; the measured ping is 296 ms on average (123,316 casts). Genesis Sword was not needed, so buying it is untested.*
   - *What the detail shows (96 classes, 4 rooms): hits on a fresh monster are not weaker (early hits 0.96-1.05x of the 9th and later ones, same crit rate), so that
     part of item 20's explanation is wrong. The auto attack's interval is about 1.9 s longer when the target died (median 3.4 s against 1.5 s), nearly the same in all
     four rooms.*
   - ***Cause found 2026-12-17: the sampler waited for the respawn.*** Skua's `CurrentAvailableMonsters` also returns dead monsters (installed skua.swf,
     `Monster.availableMonstersInCell` has no HP check), and the sampler attacked the one with the lowest map ID: after its death it kept choosing the corpse until
     the respawn (2.5 s on average), beside living monsters. The simulator returned only living ones. With the simulator like Skua and nothing tuned, the farm KPM
     error fell from 41.2 % to 11.2 % (median; mean 54.6 -> 14.2 %; more than 2x off 23 -> 1; missing time per kill 1.3 -> 0.17 s);
     at the capture ping it is 7.1 % (mean 11.2 %, none more than 2x off), so the ping setting now helps.
     Excluded on the way: client slowdown, walking to the next monster (range 3000 waits as long), weaker first hits, the corpse's despawn timer.
     Consequence: every captured farm KPM so far is too low, most of all for classes that hit one target; DPS on one monster, hits and cooldowns are not affected.
     Sampler 6.1 attacks living monsters only and fights the farm rooms of 6.0 and older again, nothing else (redo approved by the user 2026-12-17).
     *Done 2026-12-17 at 99 of 106 classes: snapshot `2026-12-17` holds everything; the four farm rooms were taken out of `gamedata.json` (old and new data share the
     room key); 6.1 installed. The user runs it later (farm rooms of 99 classes, all phases of the other 7).* `ClassAccuracy.CompareFarm` then needs `waitsForRespawn: false` (CLI `class-accuracy --farm --living-only`), and the three new rooms can join the comparison.
     *First 6.1 data (2026-12-18, 7 classes; 6 in the night of 12-17 on the old VibeSkua build, Arcana Invoker after the user's new build of 12-18 17:29):
     the pause after a kill fell as expected (auto attack interval after a target change 3.0-3.8 s -> 1.8-2.9 s), but on the old build the same-target interval
     grew (BeastMaster 1.71 -> 2.77 s, Chaos Shaper 1.59 -> 2.41 s) and the measured ping was 450-700 ms on average (296 in the 6.0 run), so real KPM did not rise
     and the farm KPM error is 47 % (43 % at the capture ping), all too fast. Arcana Invoker on the new build: KPM 24.3 -> 32.7, error 23 %; its ping is not lower.
     The new skua.swf still returns dead monsters. More classes on the new build are needed before any conclusion.*
   - *Farm KPM error on this data (164 icestormunder rooms, 96 classes): median 41.2 % without ping, 45.5 % at the capture ping; 145 rooms too fast. Missing time: 1.3 s
     per kill (median). As a check only, not a factor to use: 1.5 s more per kill would leave 17 %. The capture ping is still the 310 ms estimate in 160 rooms.*
   - *Client slowdown as the cause (user's hypothesis, 2026-12-17), checked over 9 h of running: the pause is there in full in the first hour (2.86 s from the kill to
     the next auto attack) and grows to 3.00 s; ping 280 -> about 345 ms; the missing time per kill has no trend (1.31 s in the first hour). Running alone instead of
     with 7 clients does not shorten it (main account 2.96 and 2.99 s). So a slowdown adds about 0.1 s, not the 1.9 s. Not recorded: FPS and RAM, so a client that is slow from the start is not excluded.*
   - *Farm KPM on the full 6.1 data (2026-12-19, `--living-only --ping capture`, frozen copy of gamedata.json, `data\reports\farm_accuracy_20261219_capture.md`):
     114 rooms of 112 classes, median error 16.2 %, mean 34.3 %, 38 within 10 %, 13 more than 2x off, 88 too fast, Spearman 0.85. Ping is still estimated
     in 106 rooms (1 measured). By weapon: I50051 47 rooms 17 %, I4712 26 rooms 20 %, I37238 39 rooms 60 %, I61926 2 rooms 125 % (+6/+11 enhancement sets).
     Every room holds its own measured ping (1.15.0 `CapturedBenchRoom.Ping`, about 200 samples), but `CapturePing` reads the profile buckets (mostly
     older data) and falls back to the 310 ms estimate. Measured room pings: I50051 median 296 ms, I4712 263, I37238 415 (255-1,161; the slow rooms),
     so the farm comparison must take each room's own ping.*
     *Done 2026-12-19 (MoonLord, merged 052da6e, Core test 91): with `--ping capture` a room with >= 100 round trips runs at its own ping
     (`CapturePing.Of`, column "Simulated ping"); the ping inside the pace is unchanged. Effect is small: median 16.2 -> 16.3 %, mean 34.3 -> 33.5 %,
     too fast 88 -> 83, >2x 13 -> 12; w37238 60 -> 56 %, so ping is not the main cause there. Paces still show "estimated" because `PaceSources`
     only takes kill-free buckets (`MeasuredClassDamage.cs:324/373`), and the 1.15 pings sit in buckets with kills (solo and farm mixed);
     the sampler separation below fixes that at the source.*
   - *Group data mixed in (user, 2026-12-19):* most collected fights were made in groups, and nothing marks them. Bench rooms take any fight in the test
     cells (no check for other players) and the per-skill damage the simulator uses (`SkillCombatByProfile`, key level|rank|enhancements|weapon) mixes solo
     and group fights, other players' party buffs and monster debuffs included (28.8 % of own results since schema 7 had an ally aura active).
     **User decision: solo data = the class sampler's data, nothing else** (the army helps each other; no other solo runs). Plan (Calamitas,
     `docs/research/2026-12-19_sampler_data_separation.md` on branch `worktree-agent-a01d984b01a141508`, 45de6b7): the sampler sets a process
     environment marker `SKUASIM_CLASS_SAMPLER` (phase, regen step, time; ~10 lines in the sampler); the Collector (same Skua process, one client per
     process) files everything recorded under the marker also into `Classes[name].SamplerByPhase[phase]` (a full class profile: skills, mana, rooms,
     vitals, auras) plus `SamplerInfo` (deaths, anomaly counters: other player, ally aura, public room); schema 11, old data unknown, never sampler.
     Same batch (user): third-party auras on monsters for Phase 4, and sampler mana. Core: a `SamplerView` feeds `MeasuredClassDamage`,
     `class-accuracy`, `class-kpm`; a class without sampler data falls back to the mixed data with a report line of its own.
     *Approved by the user 2026-12-19; P1-P5 (Collector 1.16.0, schema 11, sampler 6.2) handed to Calamitas (Opus); P6-P7 (Core) to MoonLord after
     the data exists. After the install the user reruns ALL classes with the sampler's "Start over" option.*
     *P1-P5 built by Calamitas, reviewed and merged 2026-12-19 (f8a274d): Collector 1.16.0 (schema 11, `SamplerByPhase`, `SamplerInfo`,
     `ThirdPartyMonsterAuras`, key-only roster census; Collector tests 30-39), sampler 6.2 (Core test 92: marks at most 10 s apart). Phases are
     solo, hard, regen and `farm-<map>`; rooms outside the bench maps go only to the sampler profile. Installed 2026-12-19 (all clients closed); next: the user reruns all classes with "Start over".*
     *Rerun checked 2026-12-23: 108 of 119 classes have all 7 phases, ShadowStalker of Time only about 2 min of solo, 10 classes none; no other
     player or ally aura in any phase. P6-P7 handed to MoonLord (Opus) the same day. The death and private-room counters of 1.16.0 are wrong
     (always 0 and always 100 %), fixed in 1.16.1; for the deaths of this run use `class_sample_progress.json` (20 classes died in `hard`).*
     *P6-P7 built by MoonLord, reviewed and merged 2026-12-23 (`World/SamplerView.cs`, Core tests 93-95, `SKUASIM_CORE_ONLY=samplerview`): the phases stay apart.
     Each monster takes the hits of the phase with the closest fight length (monster HP, scaled by the character's damage); attack pace, haste and hit
     variation come from the kill-free `solo` phase, mana from all phases together. Order of sources: own sampler data, a wiki clone's sampler data, own group
     data (each with its report line). `class-accuracy`/`class-kpm` read the sampler's rooms (`--legacy-rooms` = the old ones; new `--farm --hard`, `--out-of-sample`).
     Frozen data of 2026-12-23: single target 5 % median, 9.9 % mean DPS error (108 fights; 7 / 11.4 % without ping); farm 9.7 / 18.2 % KPM error (413 rooms,
     14 more than 2x off, 279 too fast). Out of sample: farm 11.9 / 20.3 % KPM, hard 11.0 / 16.3 % DPS (89 classes).*
   - **Sampler fix before the rerun (6.3 merged 2026-12-24, not installed; Core tests 101-103):** in 18 phases the rotation stopped after one skill at most and only the auto attack went on; the progress file
     says "done" because the stall check looks at damage only. Cause found 2026-12-24 in Skua's source (`ScriptSkill.cs`; not reproduced live): `Skills.Stop()` waits only 2 cycles, but a `WaitForCooldown`
     rotation can be blocked in its cooldown wait for about 10 s; the next `Start()` sees the old timer still "running" and does nothing, then the old one uses one skill and ends.
     All 19 phases listed at first use `WaitForCooldown`, none of 396 `UseIfAvailable` phases failed; deaths are not the cause. Sampler 6.3 waits for the old timer's end, restarts dead skills in a fight and repeats these 22 phases.
     The night run of 2026-12-24 added 3: `farm-revenant` ShadowStalker of Time, `farm-towerofdoom10` TimeKeeper, `farm-icestormunder` Vindicator Of They.
     Before the rerun the bad phases must leave the live `gamedata.json` (a rerun merges into them). To sample again after the fix:
     `farm-trygve` Chaos Shaper, Chrono Assassin, Exalted Harbinger, Flame Dragon Warrior, Immortal Chronomancer, Yami no Ronin, and Bard (no skills for about half of the time; Arachnomancer was fine);
     `farm-towerofdoom10` Chrono DataKnight, Dark Legendary Hero, Exalted Soul Cleaver, Hollowborn Vindicator, Legion SwordMaster Assassin, Lycan,
     Master Ranger, Mythic Elemental Warrior, Naval Commander; `farm-revenant` Phantasm Chronomancer, The Collector; `hard` Doom Metal Necro;
     and the 3 phases of the night run above. Rerun with 6.3 since 2026-12-24 10:31.
   - **Skill use fixed 2026-12-24 (MoonLord, Opus; merged; Core tests 104-107, `SKUASIM_CORE_ONLY=skills`):** the rotation always advances (Skua's code that would keep
     an entry on cooldown never runs), WaitForCooldown gives up after `SkillTimeout` looks, captured mana gains and costs, haste proven by the skill uses, Scion of
     Flames' target aura. Frozen data of 2026-12-23, `--ping capture`: DPS 4 / 6.5 % (108 fights); farm KPM 8.4 / 16.7 % (413 rooms, 11 more than 2x off, 311 too fast);
     out of sample farm 10.1 / 18.9 %, hard 14.7 / 27.7 %. Reports: `data/reports/skills-2026-12-24`. Known rest: The Collector 1.27 of its real DPS, Martial Artist's mana,
     LightCaster and ArchFiend (about 0.78), rooms with deaths. The computed max HP is far below the real one for some classes (Doom Metal Necro 3,220 of 6,880).
   - **User decision 2026-12-24: approximate AQW by slowing the simulator down.** 100 % precision is not possible, so the remaining gap (the simulator is too fast) is
     closed with a delay taken from the captured data, no longer by looking for every cause. This replaces the "no tuning factor" rule.
   - **Respawn is measured on mixed data (found by the user 2026-12-24):** `Spawns[].Respawn` adds army and solo kills. In the four farm rooms the totals say 2.33-2.54 s, the data
     since 2026-12-19 (mostly the solo sampler) 2.14-2.17 s. The delay is calibrated with the solo value. The Collector split came with schema 12 (1.17.0): `SoloRespawn`, `SoloCombat`, `SoloIntervals`, `SoloHitsByCai`.
   - **Kill delay, done 2026-12-24 (MoonLord):** when the player's target dies, his attacks and all cooldowns stand still for 200 ms (a plain pause changes nothing: the cooldowns
     hide it). Farm KPM error 8.6 / 17.0 % -> 6.8 / 15.4 % (median / mean, 413 rooms), too fast 315 -> 244; single target unchanged. Check on the 21 farm phases sampled again on 2026-12-24, which the
     fit never saw: median ratio 1.05 -> 1.00, error 5.7 / 13.2 % -> 4.6 / 11.0 %. Rejected: a delay per killed monster, 250-300 ms (flat, worse in the fast rooms), slower cooldowns for 3-6 s
     (slightly better, two numbers). Not explained by it: Legion SwordMaster Assassin 1.78, Master Ranger 1.49 (towerofdoom10), ShadowStalker of Time 1.25 (revenant).
   - **Damage taken, done 2026-12-24 (MoonLord, two stages merged together):** respawn, attack interval, hit and misses of a monster come from solo data first; intervals from the swing histograms (the old averages held
     the time dead, about 2.3 times too long); a sampler class dodges, takes damage and has max HP as measured in its own phases. Damage taken is now 1.05 x the real one. Farm with own healing: KPM error 7.2 / 14.4 % ->
     7.3 / 11.4 %, deaths per 180 s 475 -> 288 (real about 235, counted from the sampler's progress file: Collector 1.16.0 counted none). Hard: 21.8 / 41.0 % -> 15.2 / 24.6 %, deaths 77 -> 10 (real 4). Real KPM now uses each
     phase's marked time instead of a fixed 170/180. The main comparison is `--own-healing` from now on. The 200 ms delay was checked again and stays.
   - **Healing of the classes, done 2026-12-24 (MoonLord; Core test 112, `SKUASIM_CORE_ONLY=healing`):** a sampler class reads its HP gains from all its phases together: per skill, for an avoided attack (2 % of the max HP in 17
     classes), at an aura's end, and gains cut at full HP as a lower bound (Legion DoomKnight, reported). The HP a skill costs is measured when its text gives no size. Farm with own healing: KPM error 7.3 / 11.4 % -> 6.8 / 10.8 %, deaths 288 -> 253
     (real about 235); out of sample 8.7 / 13.9 % -> 8.7 / 12.8 %; hard 15.2 / 24.6 % -> 14.3 / 22.4 %; too fast 175 -> 188 rooms; single target identical. Worse in KPM: Dragon of Time 19 -> 45 % and Legion SwordMaster Assassin 36 -> 51 % (too fast, their
     deaths hid it), Hollowborn Vindicator (its Safeguard shield is not simulated) and Flame Dragon Warrior (takes too much damage in revenant), both 12 -> 24 % (die too often). Blood Sorceress and Troll Spellsmith also die too often.
   - **Skills that remove the area of effect, done 2026-12-25 (MoonLord; Core test 113, `SKUASIM_CORE_ONLY=area`). Last calibration stage (§5).** The skill texts tell which skill starts the state, ends it and how long it lasts. Mean KPM error of Dragon of
     Time 45 -> 8 %, Legion SwordMaster Assassin 51 -> 6 %; farm 6.6 / 10.1 %, out of sample 8.6 / 12.2 %, hard and single target unchanged. The kill delay stays at 200 ms.
   - **Known limits, left as they are:** Hollowborn Vindicator, Flame Dragon Warrior, Blood Sorceress and Troll Spellsmith die too often; Chaos Slayers too fast in revenant (up to 1.68x, Berserker also in towerofdoom10); Dragon of Time's skill 1 reaches 3.0 monsters in towerofdoom10 (real 2.0).
     Collector stress test: failed once in 4 runs with "unable to remove the file to be replaced" (`File.Replace` of `gamedata.json`), cause not looked into.
   - **Collector (open, low priority):** 49 of 113 classes have no `StatsByProfile` in any sampler phase (all 49 have class-level stats). Likely cause (read in the code,
     not tested): when the gear signature changes after the server's stat packet, `NoteGearContextLocked` waits for another full stat packet, which only the next equip brings.
     *1.16.1 checked with the night run of 2026-12-24:* deaths are counted and private rooms recognized; 113 classes now have all 7 phases.
   - To look at with the first data: in icestormunder Blaze Binder, StoneCrusher, Lord of Order and Dragon of Time explain only 25-42 % of the HP lost.

20. **Ping simulation (asked by the user 2026-12-16; MoonLord, Opus).** The simulator has no network delay; the user plays with about 300 ms.
   - Evidence: at the haste cap the client's auto attack interval is `cd x 0.5 - 100 + ping` (World.as `showActionResult`); 34 captured classes give a
     median ping of 310 ms. Farm rooms: real seconds per kill = 0.94 x simulated + 1.44 s, so the error is mostly a fixed time per kill, not a damage
     factor. Adding 0.5 s per kill to the simulated time takes the median KPM error from 50 % to 26 % (rooms more than 2x off: 14 -> 1). Not proven
     to be ping alone: weaker first hits also cost a fixed amount per kill, and Skua's own retargeting time is in it.
   - **Result: ping explains little.** 300 ms is about 0.15 s of the 1.44 s missing per kill, because the captured auto attack pace already holds most
     of the testers' ping. Farm KPM error: 51.2 % not set, 47.5 % at 300 ms, 48.8 % at the capture ping; single target 5.8 % -> 7.6 % at 300 ms.
     About half of the gap is damage (simulated damage per attack 1.34x the real one: weaker hits on fresh monsters), 0.6-0.7 s per kill is pace
     around a kill with no known cause; the per-room data of item 19c should show it. [Numbers](docs/research/2026-12-16_ping.md).
   - Built and merged on `kpm-stage` 2026-12-16 (`world.pingMs`, `--ping`, UI, report; Core tests 80-84). Default proposed: not set (user to confirm).
     Stage 20b merged too: the capture ping comes from the measured round trips of the same buckets as the pace (test 85); data without pings keeps the
     310 ms estimate. Compare both when the first 1.15.0 data exists.
   - Not simulated yet, proposed as one later stage: Skua's own waits and the ping outside the fight (cell jumps, quests, shops, equipping, bank).
   - Build: a fixed ping setting (scenario, CLI, UI, report), deterministic; client-side cooldown rules with ping; the captured haste and paces already
     hold the tester's ping and must not count it twice. Default value decided with the user after the numbers.
   - Ping meter in Collector 1.15 (user, 2026-12-16; 300 ms was only an example): passive, the time between the own skill packet (`gar`, action ID)
     and the answer with the same ID. Stored in ms only, per class, profile and test room, so each contributor's data is compared at its own ping.
     Files without it use the estimate from the haste-capped auto attacks.
   - The skill range script goes into the Collector zip after the user has tested it (user, 2026-12-16).

#### 3.3 Open questions of this stage
- Mana: HPREL formula; the +2 step (party aura?); whether a missed cast costs mana (waits for a `ct_self_cast_avoided` sample). Needs the solo session.
- DoTs: do they crit, how stacks scale a tick, and avoiding counting DoT damage twice (spec ticks are subtracted from the measured share, user decision).
- Skua rotation: what counts as an "invalid mode"; WaitForCooldown mode and `ResetComboOnTargetChange` not modeled.
- Haste "first source only" and other party-aura stacking wait for captured values.

#### 3.4 Code-health fixes from the graphify graph (2026-12-11; item 1 done)

Found with `/graphify .` (graph in `graphify-out/`, git-ignored) and checked in the code. Start only after the §3.2 branches are merged.

1. **World.Sync invariant.** *Done 2026-12-14:* every write from `Api/` to `SimWorld` is inside `lock (World.Sync)`; the duplicated
   `ForItems` bodies of Hunt and Kill share `RequiredItems`; Core test 53 (`WorldLockTests`) scans `Api/` with Roslyn and fails on a
   world write outside the lock.
2. **Split `World/SimWorld.cs` (2,675 lines; organization, medium).** Pure move into partials by its existing sections: Maps+Progress+Monsters,
   Quests, Shops, Drops+Map items, Items+Equipment+Bank, Server resets/reputation; fields, init, Combat, Session, Snapshots stay.
   Verify: 0 warnings, both test runners, `skuasim test scenarios` unchanged, Core test 13. MoonLord, after item 1.
3. **Split `Collector/Parsing/PacketCollectorEngine.cs` (2,224 lines, medium)** by packet family (drops/monsters, PvP, server messages,
   redaction). Verify: Collector tests and byte-identical `gamedata.json` from the same samples. Calamitas.
4. **Optional (low):** move the boosts/Forge selection out of `ScenarioEditorViewModel` (1,238 lines) into a sub-ViewModel, only when that screen is touched again.

Not fixes (graphify artifacts): the 2,191 weakly connected nodes (DTO properties, csproj items), the low cohesion scores of data-model
communities, and the 243 dangling / 25 self-loop edges from extraction.

### 4. Data and collection backlog
- **Collector 1.16.1 (Calamitas, merged and installed 2026-12-23; not released):** own deaths counted by the fall of the own HP to 0
  (`playerDeath.userID` is never the own entity ID), the server's 5-digit private rooms (90000-99999) recognized, update check every
  4 hours instead of once a day. Collector tests 40-41. To confirm in the game: a sampler phase with a death.
- **Next Collector batch:** `CharacterState.Deaths` files own deaths as `other`; find what `playerDeath.userID` is by recording only its
  relation to the own character ID, never the ID.
- **Data merger (proposal, to agree with the user):** accept raw `gamedata.json` and class-only files in `import-data`
  (ID-less file → content-hash contributor ID), a `skuasim data merge` report per file, newer exports of a contributor
  replace older ones. Open: the same kill seen by two testers on different PCs counts twice (the kill journal is per PC).
- **AE resource boosts** (Legion Token, Void Aura, Blood Gems, Spirit Orbs…): map each boost to what it doubles, then
  simulate them with the calendar.
- **Room cap step 2:** read the SmartFox `maxu` samples; if AQW sends it for map rooms, store it per map and refuse joins above it.
- **Server refusals not simulated yet (no verified rule):** "Please slow down", "too soon after combat", "Quest Complete
  Failed: Missing Required Item", accept failures.
- **PvP:** `dagepvp` (Legion Combat Trophy rule), Frost/Chaos Brawl, match loss; PvP matches not deduplicated across clients.
- **Quest-name → ID resolution** where only names are known (beyond the `monsterDrops` names done in Core test 25).
- **Data-gathering tool:** the Harvester and Class bench were removed (user, 2026-12-09); a new test format will replace
  them (to design with the user). Quest prerequisites stay: a tool never forces a quest it cannot accept.
- **Group class sampler (future, user):** several clients in one room in different party compositions, to measure how
  class effects combine. Needs Phase 4; design with the user first.
- **Relic of Chaos army test (user 2026-12-18; Calamitas, Sonnet):** a Skua tool script `tools/skua/SkuaSim_RelicOfChaos.cs` that measures in the
  game which Nation farm gives the most Relic of Chaos (item of quest 2857 "Supplies to Spin The Wheel of Chance", 1 per turn-in, stack 13).
  Phases of 10 min: Hydra Head 90 (`hydrachallenge` h90), Ultra Chaos Alteon (`ultraalteon` r10), Escherion (`escherion`, Staff of Inversion first),
  with 7 accounts in two private rooms of 4 and 3 (room cap 6, the balanced split of ArmyFarmerJoe's `GetSubgroupIndex`), and Tainted Elemental
  (`evilmarsh` End), each account alone in its own room. Quest 2857 is turned in normally the whole time. The log shows the relics per room,
  per phase and in total, and the differences between rooms and farms. User choices: standalone (the clients coordinate through their own shared
  file like the class sampler, no account names; not CoreArmyFJ), Tainted Elemental solo, rounds as an option (default 1).
  Installed next to the class sampler in `%APPDATA%\VibeSkua\Scripts\SkuaSim\` (user, 2026-12-18).
  Classes: exactly Army Farmer Joe's composition (user: the result decides how AFJ farms the relics): roles by seat inside the room, AFJ's class
  pools, Farm composition at Hydra h90 (ArchPaladin on seat 3), Boss composition at Ultra Alteon, Escherion and Tainted Elemental.
  *Built by Calamitas, reviewed and merged 2026-12-18 (2749843; Core tests 86-90, `SKUASIM_CORE_ONLY=relic`; full Core suite passed; doc `docs/RELIC_TEST.md`);
  installed in `%APPDATA%\VibeSkua\Scripts\SkuaSim\`. To confirm in the game: several clients in sync, `ItemDropped` quantity (the drop events are stored too),
  the class swap after leaving combat. Players are numbered by start order, so the seat (and class) follows the order the clients are started.*
  *First result 2026-12-18 (7 clients, 4 + 3, 10 min, 1 round): Escherion 160 relics per 10 min for the army, Hydra 125, Ultra Alteon 100, Tainted 0
  (not a source). The relic is rolled once per kill for the whole room. Escherion is respawn-bound (about the same per player in rooms of 4 and 3),
  Hydra and Alteon are damage-bound (the room of 4 gives more per player).*
- **Relic test: split option (user 2026-12-18; Calamitas, Sonnet):** option `SplitTest` replaces the phases with two compared ones:
  "Hydra 6 + solo Escherion" (the last player alone on Escherion in a private room of its own, the others in Hydra rooms of cap 6: 7 = 6 + 1)
  and "Escherion" (all on Escherion, 4 + 3 as before); the order alternates per round. The solo player uses the best owned solo class: AFJ's
  seat-0 DPS pool (first owned at rank 10), Boss/Solo composition (not AFJ's ArchPaladin-first pool for room-limit-1 maps: Escherion is
  level 15, damage decides). Break-even from the first result: the Hydra room of 6 needs about 99 kills per 10 min (the room of 4 made 88).
  *Built by Calamitas (branch worktree-agent-a5dcb46b78c8367bb, Core tests 91-93), installed 2026-12-18 22:30, merge waits for the user.
  Result 2026-12-18 night (7 clients, 3 rounds of 10 min, `relic_test_result_20261219-013126.md`): Hydra 6 + solo Escherion 214 relics per 10 min
  for the army (Hydra room of 6: 118-124 kills, 29-39 per player), all 7 on Escherion 151 (+42 % for the split). The solo (Dragon of Time) made only
  8.7 per 10 min against 21.5 per player in the Escherion rooms (88-107 kills alone against 150-190 per room); Escherion room of 4 beat the room of 3
  in every round (72.5 against 54 per player over 3 rounds), so Escherion is not fully respawn-bound.*
- **Small limits:** house items are edited only in scenario JSON; the class rank is one value per character, not per class.

### 5. Phase 4 — Multi-client (Army), live loadouts, consumables, boss/aura scripts
**User decision 2026-12-24: features before calibration.** The stage "skills that remove the area of effect" (§3.2 item 19) is the last calibration stage; class errors left after it are known limits.
Order: CBO and Skua options (item 2) with live swaps (item 3), consumables (item 4), Skua's waits and ping outside the fight (§3.2 item 20), Army (items 1 and 6), boss scripts (item 5), then §6.
**Done 2026-12-25 (Calamitas; Core test 114, `SKUASIM_CORE_ONLY=cbo`): CBO settings (scenario `cbo`/`cboFile`, `run --cbo`, UI section), Skua options that change results, live class and enhancement swaps.** `Map.Join` now tries `JoinMapTries` times and waits `ActionDelay` (800 ms) as Skua does.
Open from it: (a) scripts can still use the real network in a run (CoreBots' `CollectData` posts to a Google form when the user consented, file downloads) and write into the real `SkuaDIR` (`OneTimeMessages.txt`, `QuestData.json` repair): block both, next small stage;
(b) the 800 ms come on top of the simulator's own `JoinDelayMs` (1,500 ms, origin unknown): settle it in the stage on Skua's waits; (c) the Collector's `ArmyMapCaps.txt` is not visible to army scripts in a run: Army stage; (d) `AggroAllMonsters` only reaches the own cell.
**Done 2026-12-25 (MoonLord; Core test 115, `SKUASIM_CORE_ONLY=consumables`): consumables (item 4).** Slot 5 with stack, cooldown, auras and effects (`Data/UsableItems.cs`, `World/SimWorld.Consumables.cs`); auras and durations from packets, sizes from item texts.
Of 176 usable items 121 are fully known, 5 in part, 50 unknown (used up, no effect, reported; list in `data\reports\consumables-2026-12-25\`). Without a consumable every result is unchanged.
Open from it: (a) missing sizes and durations: look them up in the AQW Wiki (Skeletron); (b) two elixirs or two tonics at once add up today, whether one replaces the other is unknown (asked the user); (c) scroll effects on bosses (Enrage's weaker attacks, stuns, Decay damage): boss script stage; (d) no real fight with a potion was measured, and what death, relog and map change do to the auras is not confirmed.
**Done 2026-12-25 (Calamitas; Core test 116, `SKUASIM_CORE_ONLY=isolation`): a run has no network, starts no program and writes nothing into the Skua folders** (`Compilation/SandboxRewriter.cs`, `Runtime/RunSandbox.cs`: writes go to a private overlay; refused calls are listed in the report). Closes open point (a) of the CBO stage. Not covered: reflection, `dynamic`, native code, third-party DLLs.
Next: Skua's waits (§3.2 item 20), then the Army design for the user's approval.
Checked 2026-12-25 after the CBO merge: `class-accuracy` single target and `--farm --own-healing` are byte-identical to the results before it (4 % and 6.6 / 10.1 %).
**After the features: a validation round of the whole simulator** (user, same day): new fights and script runs in the game against SkuaSim, on a new `gamedata.json` / snapshot if needed.
**Open decision before the Army:** a clock coordinator for up to 20 clients (today one script thread drives
`SimClock`) and per-account RNG streams so multi-client runs stay deterministic; start with 2 clients.
**Real multi-client data to use here:** the Relic of Chaos army test (§4, complete 2026-12-19): one drop roll per kill for the whole room,
room caps, respawn-bound vs damage-bound rooms, rooms of 3/4/6 and a solo player (script version 2 with `SplitTest` on branch `worktree-agent-a5dcb46b78c8367bb`).

1. **Shared room and coordinator (`ArmySimulationRunner`):** 1-20 clients in one `SimWorld` with one synchronized
   `SimClock`; shared monster HP, aggro, kill credit and one drop roll per kill shared by participants (user rule);
   `Bot.Map.PlayerNames`/`Players`, `Goto(player)`, parties; per-account inventory/bank/quests/options; Army sync files
   (`Army*.sync`, `character_locations/`, `army-control-jump.json`).
2. **CoreBots CBO and Skua options:** a per-run `CBO_Storage(<Username>).txt` from the scenario (UI **Load CBO...**):
   `SoloClass`/`FarmClass`/`DodgeClass`/`BossClass` + use modes and gear, decision flags (`DisableBestGear`,
   `DisableAutoEnhance`, `RestCheck`, `PrivateRooms`, `PublicDifficult`, `BankMiscAC`, `ActionDelay`, …); functional
   `Bot.Options`/`Bot.Lite` (`AcceptACDrops`, `AggroMonsters`, `HuntPriority`, `RestPackets`, `SafeTimings`,
   `JoinMapTries`, `ReacceptQuest`…), cosmetic flags excluded.
3. **Live class and enhancement swaps:** `Core.EquipClass`, `Bot.Inventory.Equip`, `Adv.EnhanceItem`, Awe/Forge swaps,
   recalculating stats at once.
4. **Consumables:** potions, elixirs, tonics, scrolls (`UltrasLW`) with stacks, potion slot, cooldowns, durations and effects.
5. **Boss and aura scripts:** party buffs (LoO/AP/SC/LR), boss cues (`animStr`, zones, nuke intervals) on the §3 aura engine.
6. **Army scenarios and UI:** `accounts[]` (up to 20) and an Army Overview tab.

### 6. Phase 6 — Replay, OMNISCOPE, public release
- **Session replay** of real logs and an official Skua parity pass.
- **OMNISCOPE (`wtffidy/VibeSkua`):** a map SWF extractor (`map_swf_index.json`: cells, map items, quest/shop
  references, NPC/monster names; monster SWFs excluded) and a cross-reference graph Map ↔ Monster ↔ Quest ↔ Shop with
  provenance (`static:swf`, `server:packet`, `runtime:observed`) in `OmniscopeWindow` and the generators.
- **Release checklist:** end users need Windows, .NET 10 Desktop Runtime (or a self-contained build) and a local
  VibeSkua/Skua install (`Skua.Core.*` resolved at runtime, never redistributed).
  1. CLI: `--skua-assemblies`, `--skua-data`, `--scripts-dir` flags and `skuasim init-scenario` (done: `import-data`,
     `--max-no-progress-min`, exit code 3, no hardcoded mirror).
  2. Official Skua compatibility pass (verified on VibeSkua / .NET 10 only).
  3. Baseline starter database; publishing a data snapshot is still open (snapshots are local, ≈ 32 MB with QuestData).
  4. `LICENSE` and a packaged release archive (`.gitignore` and README done).
  5. Privacy and security notice (in README).
- **Tests outside this machine:** tests need a local Skua install, so they cannot run in CI.

### 7. Standing decisions
1. Compatible with both VibeSkua and official Skua (`Skua.Core.*` resolved at runtime). Existing scripts are never modified.
2. Everything in English.
3. Determinism: default seed 42; a seed only chooses the luck of the rolls (user, 2026-11-22).
4. The Collector stays passive; active requests only come from separate, opt-in Skua scripts.
5. Mechanics are measured or cited, never invented: AQW Wiki for rules (no online wiki fetch around runs, user
   2026-11-28; no wiki weapon importer, user 2026-12-10), packets and the client code for numbers.
6. Drops: one roll per kill, shared by every participant (user rule; under test, §3.2 item 2).
7. Boosts add up: best gear bonus of the type + consumable + server boost (user, 2026-11-21).
8. Order: the one-client combat fidelity stage comes before Phase 4 (user, 2026-12-10).
