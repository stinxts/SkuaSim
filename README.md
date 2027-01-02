# SkuaSim

**SkuaSim** is an offline, deterministic simulation and testing environment for **Skua** and **VibeSkua** C# scripts.

Instead of running AdventureQuest Worlds (AQW), Flash, or connecting to live game servers, SkuaSim compiles real Skua scripts with Roslyn and executes them against an in-memory simulation of Skua's `IScriptInterface` (`Player`, `Map`, `Monsters`, `Combat`, `Kill`, `Hunt`, `Inventory`, `Bank`, `Drops`, `Quests`, `Shops`, `Reputation`, `Boosts`, `Wait`, `Config`, `Send`, etc.) backed by anonymized game metadata passively captured during normal play.

It is built to reproduce bug reports and validate fixes: the same script, scenario and seed always produce the same result, every API call can be traced, and infinite loops are detected automatically.

> **Disclaimer:** SkuaSim does **not** redistribute AQW game assets, servers, or Skua/VibeSkua binaries. It resolves your local Skua/VibeSkua assemblies at runtime and operates entirely offline.

---

## Architecture & How It Works

SkuaSim is split into two independent halves: a **passive Collector plugin** that runs inside your live Skua/VibeSkua client, and a **standalone offline Simulator** (Core + Desktop UI + CLI) that runs without Flash or an internet connection.

```mermaid
flowchart LR
    A["Live Skua / VibeSkua"] -->|"Passive FlashCall &amp; Packet Listener"| B["SkuaSim.Collector.dll"]
    B -->|"One save file per client, merged once (Anonymized)"| C["gamedata.json + packet_schemas.json"]
    D["QuestData.json (Skua)"] --> E["SkuaSim.Core Engine"]
    C --> E
    F["Scenario .json + Script .cs"] --> E
    E -->|"Roslyn //cs_include + TimeHookRewriter"| G["Isolated Script Execution (Virtual Clock)"]
    G --> H["SkuaSim.UI (Avalonia 12 Dashboard)"]
    G --> I["SkuaSim.Cli (Headless Runner)"]
```

### Key Mechanics

1. **Real Roslyn Compilation (`//cs_include`):** Scripts (including deep dependency trees with 100+ includes such as `CoreBots.cs`, `CoreFarms.cs`, `CoreAdvanced.cs`, and `ArmyFarmerJoeDoAll.cs`) are compiled directly against your installed `Skua.Core.*` assemblies inside a collectible per-run `AssemblyLoadContext`.
2. **Virtual Clock & AST Time Rewriting (`TimeHookRewriter`):** Calls to `Thread.Sleep`, `Task.Delay`, `DateTime.Now/UtcNow`, `Stopwatch`, and `Bot.Sleep`/`Bot.Wait` are intercepted and driven by a deterministic virtual clock (`SimClock`). Multi-hour, multi-day, or multi-week farms run in seconds. Scripts that poll the API in a tight loop without sleeping get the clock nudged forward automatically.
3. **Determinism:** All randomness comes from the run's seed, and IDs derived from names use a process-independent hash (`StableHash`), so the same script + scenario + seed is identical across runs *and* across processes (verified by an automated two-process test).
4. **Three-Tier Data Fidelity:**
   - **Tier 1 — Scenario Overrides:** Explicit starting character, class, gear boosts, unlocked enhancements, active quests, script options, and custom map/monster/drop rules.
   - **Tier 2 — Real Game Data:** Captured AQW data from `SkuaSim.Collector` (`gamedata.json`) plus Skua's `QuestData.json` (10,000+ quests).
   - **Tier 3 — Synthesized Fallback:** When a script visits a map, monster, item, or shop never observed by the collector, SkuaSim infers defaults — assisted by static AST hints from the script's literal `KillMonster`/`HuntMonster`/`KillQuest`/`BuyItem` calls, and by spawning on demand a monster the script explicitly asks to fight on an uncaptured map — and **flags every invented entity in Violet** in the UI and in reports.
5. **Honest Drop Rates:** Captured drops are rolled with their observed rate. Quest-gated items only drop while one of their quests is active. A known drop without a trustworthy measured rate (official list only, or quest-gated but not yet measured with the quest active) uses an invented, Violet-flagged chance — never 0 %, which would make scripts loop forever.
6. **No-Progress (Stalled) Detector:** If the player's level, XP, gold, items, quests, story progress and reputation stay unchanged for `limits.maxNoProgressMinutes` of virtual time (default `60`, `0` disables), the run stops with outcome **Stalled** and names the API calls the script kept repeating — so infinite loops are caught automatically instead of running until someone clicks Stop. The CLI exits with code `3` (`--max-no-progress-min` overrides the scenario).
7. **Real Rewards & Timing:** XP comes from quests and kills, class points from kills, gold from quests, kills and selling items, reputation from quests. Boosts add up — the highest gear bonus of the type (gear of the same type never stacks) + consumable +100 % + server +100 % (1000 rep with a server boost = 2000). Class points per kill follow AQW's rule `230 + 25 × class rank`, reduced when the monster is more than 10 levels below the character (-10 % per level, at least 5 %). Kills give the collector's measured base XP/gold (rule `10 × level` XP and `3 × level` gold when unmeasured, flagged), monsters respawn after their measured delay (~2.4 s in AQW today; the median of measured monsters or AQW's official ~4 s as flagged fallbacks), and reputation comes from the observed quest turn-in rewards, with AQW's rank table (rank 10 = 302,500).
8. **Server Calendar:** A scenario `startDate` sets the virtual date (or `startAtCurrentTime: true` / "Use PC time" in the editor starts at the PC clock). Daily quests reset at 00:00 US Eastern (server time), weekly quests on Friday and monthly quests on the 1st. Optionally, the server-wide double XP/gold/rep/CP boosts listed in the **AE calendar** (`skuasim calendar-update`, from artix.com/calendar — the same source as VibeSkua's Calendar tool) are applied for the virtual date.
9. **AQW Stat & Combat Engine (`StatEngine`):** Computes AQW primary/secondary stats (`STR`, `INT`, `END`, `DEX`, `WIS`, `LCK`, `AP`, `SP`, `Crit`, `Crit Multiplier`, `50% Haste cap`, `Dodge/Evasion`), calibrated by captured class skills (`sAct`) and combat telemetry (`ct`), alongside Awe/Forge enhancement procs and AQW's highest-in-category gear boost stacking rules.
10. **Quest Pets & Unlock Items:** 946 QuestData quests can only be accepted while the character owns an item (`AcceptRequirements`): 317 need a quest pet (188 pets, e.g. the Paragon Pets' Legion Token quests), the rest weapons, classes, armors or house items. As in AQW, the item must be in the **inventory** to accept and to turn in (the bank does not count). Scripts branch on these items (`Core.CheckInventory("Shogun Paragon Pet")`), so the report lists **"Paths That Depend on Items the Character Does Not Own"**, the scenario editor has a **Quest Pets & Unlock Items** panel, and `skuasim whatif <script> --add "<item>"` compares a run with and without the item (e.g. Legion Token farm, 20 virtual minutes: 790 → 1,250 tokens with the Shogun Paragon Pet). A user-run Skua script, `SkuaSim_ExportMyAccount.cs` (kept on the user's Desktop, not in this repository), writes a local scenario of the logged-in character: level, class, member, gold, owned unlock items, quest-slot progress and reputation (no account name).

---

## Requirements & Dependencies

### Runtime & Build Prerequisites
- **OS:** Windows (10 / 11) — scripts such as `CoreBots.cs` reference `System.Windows.Forms`.
- **.NET SDK:** `.NET 10.0` (`TargetFramework: net10.0`)
- **Skua or VibeSkua Installation:**
  - Automatically detected at runtime via `SkuaInstallation.Detect()` (checks `%LOCALAPPDATA%\VibeSkua\current\Assemblies`, `%APPDATA%\VibeSkua`, and standard Skua directories), overridable with the `SKUASIM_SKUA_ASSEMBLIES` / `SKUASIM_SKUA_DATA` environment variables or the **Skua Dir...** button in the UI.
  - Required assemblies are taken from your local Skua/VibeSkua install at build and run time (never bundled in this repo):
    - `Skua.Core.dll`, `Skua.Core.Interfaces.dll`, `Skua.Core.Models.dll`, `Skua.Core.Utils.dll`
    - `CommunityToolkit.Mvvm.dll`, `Newtonsoft.Json.dll`
    - `Microsoft.CodeAnalysis.dll`, `Microsoft.CodeAnalysis.CSharp.dll`
  - If your Skua/VibeSkua assemblies are in a custom directory when building from source, pass `-p:VibeSkuaDir="C:\path\to\Assemblies"`.

### NuGet Dependencies (`SkuaSim.UI`)
- `Avalonia` `12.1.6`
- `Avalonia.Desktop` `12.1.6`
- `Avalonia.Themes.Fluent` `12.1.6`
- `Avalonia.Fonts.Inter` `12.1.6`
- `CommunityToolkit.Mvvm` `8.4.2`

---

## Implemented Features

### 1. `SkuaSim.Collector` — Passive Data Collector Plugin
Runs silently inside Skua or VibeSkua on a non-blocking background `Channel<Action>` without interfering with gameplay or running scripts. It never sends packets to the server; it only reads what the client already receives.

- **World & Economy Capture:** Maps, cells, pads, monsters (ID, name, race, **level** and **weapon DPS** from `moveToArea.monBranch`, HP, spawn cells), map items (`getMapItem`, granted items and the quests they require), drops (observed counts, quantities and rates), shops (`loadShop`, merge recipes, costs), and quests (`getQuests` requirements and **rewards with type and rate**, `ccqr` turn-ins).
- **Accurate Drop Attribution:** Only the monster killed in the last 5 s is credited with a drop; items arriving right after a quest turn-in that are rewards of that quest are excluded, and items with no recent kill (quests, merges, map items, shops) are never credited to a monster.
- **Quest-Gated Drop Precision:** Items that are only obtainable while a quest is active (the server's `sReqQuests`) are tracked against kills made **with that quest active**, using the client's active quest list (`Bot.Quests.Active`, kept in RAM only). Kills are counted per active quest *set*, so a kill made with several of an item's quests active counts once.
- **Real Kill Rewards:** XP, gold and reputation per monster kill from `addGoldExp`, stored as **base values** (the boost/membership bonus is subtracted). Zero rewards from max-level or gold-capped characters are counted apart, never averaged in.
- **Respawn Times:** The delay from a kill to the server's `respawnMon` for the same spawn, per map spawn and per monster (min / max / average).
- **Quest Rewards & Factions:** The base turn-in reward of each quest (`ccqr` `rewardObj`: XP, gold, reputation + faction, class points), which `QuestData.json` does not contain, and the faction ID → name catalog (`addFaction`, `Bot.Reputation.FactionList` — names only, never the player's rank or reputation).
- **Official Drop Lists, Passively:** When any tool requests a monster's official drop list (e.g. the Weekly/Merge generator scripts), the `monsterDrops` response is captured and merged (official + quest-gated flags, quest names). These lists carry no rates; rates still come from observed kills.
- **Room Occupancy:** The peak number of players seen in a room of each map (`Bot.Map.PlayerCount`, a count — never names). The client does not expose the room cap, so this is a lower bound. Since 1.6.0 the real cap per map comes from Army Farmer Joe's learned `ArmyMapCaps.txt` (a refused "room is full" join + the player count inside that room), stored as `RoomCaps`; the SmartFox system messages (where the client's library reads a room cap, `maxu`) are counted and sampled as numbers only, to find out whether AQW sends the real cap.
- **Combat, Class & Boss Telemetry:** Real class skills (`sAct`), stat snapshots (`stu`), player hits/crits/heals/dodges, monster attacks (`ct.sara[].actionResult`), HoT/DoT ticks (`typ: "d"`), auras & stack counts (`stk`), boss animations (`animStr`), event zones (`event`), and weapon/enhancement procs.
- **Any Number of Clients Save at Once (1.12.0, schema v9):** each client writes its new data to a small file of its own in `gamedata.inbox\`, so no client waits for another, and one client at a time merges the files of all of them into `gamedata.json` about once a minute. Each file is merged exactly once, also when a client is closed or killed halfway; what a closed client left is merged by the next one. Until 1.11.0 every client rewrote the whole database every 30 s and gave up after waiting 10 s for the others.
- **One Kill Counts Once, However Many Clients See It (1.5.0):** AQW rolls a group kill's drops once and every participant gets them, so an army of N clients in one room would count each kill and drop N times. The collectors of one PC share a short-lived journal (`kill_journal.json` next to `gamedata.json`): a kill is the room instance (`moveToArea` `areaName`, e.g. `lair-95962`) plus the monster's MonMapID, open until the server's `respawnMon` for it; it is counted once, with the union of the drops the clients received and of their active quests. No names are written (clients are random per-session tokens), and house rooms are never shared.
- **Every Stat the Server Sends (1.6.0, schema v5):** the `stu` packet carries only the stats that changed, so the collector keeps the merged state in memory and records a snapshot only when every primary stat, AP and SP is known (1.5.0 and older wrote the stats a partial packet lacked as 0; the v5 migration removes those snapshots). Snapshots now also keep hit chance, every other `stu` total as sent (`cai`, `cao`, `cpi`, `cpo`, `cmi`, `cmo`, `cdi`, `cdo`, `chi`, `cho`, `cmc`, `dsh`, `shb`, `smb`: the values the client's Stats Overview is built from), the base stats, the stats of each piece (`tempSta`) and the weapon DPS.
- **Multi-Client (Army) & Multi-Session Safe:** The merge into `gamedata.json` runs under a global cross-process `Mutex` with `.tmp → .bak → .json` atomic writes, with optional mirroring to extra paths (the Mirror File Path option, or one path per line in `mirror_paths.txt` next to the primary file; no mirror by default).
- **Class Stats by Level and Gear:** class combat (hits, crits, dodges, heals) and stat snapshots are kept per 10-level band, class rank and enhancement signature (`L91-100|R10|W9:100|C9:100|H9:100|K9:100`), so an endgame character's gear never inflates a low-level scenario with the same class.
- **PvP:** `PVPE` events (team, type, target; never the player name) and `PVPS` scores per map: event counts, the final score of each match and the ordered event/score sequence.
- **Sharing with Testers:** **Export for Sharing** writes `skuasim_share_<date>.zip` (dates cut to the day, a random per-install contributor ID, the collector builds that produced the data); the maintainer imports it with `skuasim import-data`. Guide for testers: [docs/COLLECTOR_TESTERS.md](docs/COLLECTOR_TESTERS.md).
- **Versioned Schema with Safe Migration:** `gamedata.json` is versioned (`SchemaVersion: 3`). An older file is copied to a dated `gamedata.v<N>-backup-<UTC>.json` and migrated in place on the next save, with each step recorded in `MigrationLog`. v1 → v2 removes impossible drop records (more drops than kills) and marks temporary quest-required drops as quest-gated with an "unverified" rate; v2 → v3 deletes nothing and recomputes quest-gated rates.
- **Protocol Verification Sampler (`packet_schemas.json`):** Accumulates anonymized samples of an allowlist of world packets (combat, boss, events, `moveToArea`, `addGoldExp`, drops, quests, `monsterDrops`, `respawnMon`), value-free key skeletons for unknown commands, and a census of command names and counts — used to confirm real packet keys before writing parsers.
- **Fight Recordings (since 1.18.0):** every fight with a boss, and the first three with any other monster, is kept as one compressed file in `fights\`: attacks, cues, auras, health and mana in order with their times. Players are numbers of that fight only; the fields come from an allowlist (`Protocol/FightPacketFilter.cs`). Local, 512 MB at most, never exported. `FightRecordingReader` lists and reads them.
- **Zero Personal Data:** Never records usernames, character names, account IDs, chat messages, IP addresses, bank state or the player's house (since collector 1.7.0 inventory items are read as game data: item IDs, names and stats, never the per-character IDs). Redacts `unm`, `uid`, `casterId`, `CharItemID`, `iQtyNow` and player names from samples; inventory, bank, friend, chat, login and house packets are never sampled.
- **Plugin Options:** Active Collection, Combat Details, Save Interval (s), Mirror File Path, Packet Schema Sampler, Raw Packet Archive, Fight Recordings.

### 2. `SkuaSim.Core` — Offline Simulation Engine
- **Script Compilation & Inspection:** Recursive `//cs_include` resolver, Roslyn compiler with full diagnostic reporting (`file(line,col) [ID]`), and standalone `InspectScript()` discovery for `Options`, `MultiOptions`, `OptionsStorage`, enums, defaults, and header rows.
- **Dynamic API Proxy (`ProxyHub`):** Implements Skua interfaces via `DispatchProxy` with `DynamicMethod` non-virtual default-interface-method invocation and automatic tracking of unimplemented members (`STUB` diagnostics).
- **Simulated World (`SimWorld`):** Maps, cells, monsters with real captured levels/HP/races, measured respawns, combat (measured damage and attack interval, or a level-calibrated estimate from the monster's `wDPS`; data measured alone in the room comes before totals that also hold group fights, and the report names the source; monsters miss as often as captured, and a class with class sampler data avoids attacks, takes damage and has max HP as measured there, scaled to the character's gear and level), real XP/gold per kill → level progression (gold capped at 100,000,000), reputation gain and ranks, drops (observed, quest-gated and synthesized), quest-gated map items, shops, quests (QuestData, else the collector's captured quest), accept requirements satisfied by inventory, bank **or house** items (e.g. Prime Fiend Shard for the Fiend Shard quests), daily/weekly/monthly resets, bank and inventory.
- **AQW StatEngine & Equipment Boosts:**
  - Level 1–100 stat scaling, enhancement stats from the AQW Wiki tables (`AqwEnhancementTable`: total by level and slot — weapon 200, armor/helm 150, cape 120 at level 100 — split by each pattern's wiki distribution: Adventurer, Fighter, Thief, Hybrid, Wizard, Healer, Spellbreaker, Lucky, Forge, Forge helms with their negative END, Forge capes; Dauntless/Acheron/Elysium weapons), Forge helm/cape passives and Awe & Forge weapon proc buffs as written on the wiki, and live `%xt%zm%enhanceItemShop%` packet support.
  - **Real AQW Boosted Gear Catalog (`AqwBoostGearCatalog`):** Curated per-slot (`Weapon`, `Armor`, `Helm`, `Cape`, `Pet`) real AQW items with multi-boost `Meta` tags (e.g., *Necrotic Sword of Doom*, *Radiant Goddess of War*, *Head of the Legion Beast*, *Awescended Omni Wings*, *Polly Roger*) following AQW's highest-in-category stacking rules.
  - **Awe & Forge Enhancement Unlocks (`EnhancementUnlockCatalog`):** Unlocks the corresponding AQW enhancement quests (`#2937` for Awe; Forge Weapon/Helm/Cape quest IDs from `CoreAdvanced.cs`, plus `Grimskull Trolling` Rank 7 for Hearty) and equips class-appropriate starting enhancements.
  - **Consumable & Server Boosts (`Bot.Boosts`):** `2x` XP, Class Points, Gold, Reputation, and Server boost multipliers, plus the AE calendar's server boosts by virtual date (`boosts.aeCalendarServerBoosts`).
- **Server Warnings & Fault Injection:**
  - Actions the AQW server refuses are refused in the simulator too, and the script receives the server's real message (texts captured by the collector) through `Bot.Events.ExtensionPacketReceived`, so listeners such as CoreBots' `MapIsMemberLocked` run: member-only / unavailable / event-locked joins, purchases without gold, AC or bag space, pickups of items in the bank or at a full stack. Scenario `world.memberOnlyMaps`, `world.unavailableMaps`, `world.eventLockedMaps`; the report lists every message sent.
  - Scenario `faults`: deterministic server faults to test a script's recovery — `buyDesync`, `questDesync`, `slowDown`, `tooSoonAfterCombat`, `disconnect`, `joinFail`, `dropDrought` — triggered by the Nth occurrence of an action (`buy`, `sell`, `turnIn`, `accept`, `join`, `pickup`, `loadShop`, `kill`, `any`), optionally on one `target` and after a virtual minute. `Map.Join` tries up to `JoinMapTries` (3) times as Skua does and every try counts as an occurrence of `join`: for a join that really fails, name 3 occurrences in a row in `nth` or set `botOptions.JoinMapTries` to 1. Example: [`scenarios/joinlegion_faults_lv100.json`](scenarios/joinlegion_faults_lv100.json).
  - Scenario `asserts`: expected results checked when the run ends, so a bug scenario becomes a regression test. Checks: `outcome`, `item` (`in`: any/inventory/bank/temp/house), `questTurnIns`, `questCompleted`, `level`, `gold`, `coins`, `classRank`, `factionRank`, `kills`, `drops`, `deaths`, `virtualMinutes`, `map`, `mapVisited`, `serverMessage`, `scriptLog`, `warning`, `injectedFaults`, `synthesized`, `synthesizedMaps`, `unimplemented`; numbers use `min` / `max` / `exactly` (`gained: true` compares the change since the start). Without bounds, problem counts (deaths, synthesized, unimplemented) mean "none" and other counts "at least one"; an invalid assert fails, so a typo never passes. Results go to the report ("Scenario Assertions"), the UI status bar and Errors & Diagnostics, and the CLI exit code. Assert behavior, not values that change with the live `gamedata.json` (virtual time, kill counts on maps still being collected). Examples: [`scenarios/sandsea_rep_lv100.json`](scenarios/sandsea_rep_lv100.json), [`scenarios/shaman_rankup_lv100.json`](scenarios/shaman_rankup_lv100.json), [`scenarios/joinlegion_faults_lv100.json`](scenarios/joinlegion_faults_lv100.json):
    ```json
    "script": "Farm/REP/SandseaREP.cs",
    "asserts": [
      { "check": "outcome", "is": ["Completed"] },
      { "check": "factionRank", "name": "Sandsea", "exactly": 10 },
      { "check": "questTurnIns", "exactly": 303 },
      { "check": "deaths" }
    ]
    ```
- **Simulation Limits & Control:**
  - Virtual time limit from minutes to weeks, or **Unlimited (`0`)**, with multi-day clock formatting (`Xd hh:mm:ss.fff`).
  - Wall-clock limit defaults to **Infinite (`0`)** and excludes cold Roslyn compile time; a real-time stall guard stops pure-CPU loops that never call the API.
  - **No-progress detector** (virtual-time based, see Key Mechanics).
  - Live `Pause` / `Resume`, `Stop`, and speed pacing (`Instant (Max)`, `1x (Real-time)`, `5x`, `20x`, `100x`).

### 3. `SkuaSim.UI` — Avalonia 12 Desktop Dashboard ("Skua without Flash")
- **Multi-Resolution & Typography Scaling:** Adaptive scaling (`Auto (Screen)`, `HD (720p)`, `Full-HD (1080p)`, `2K (1440p)`, `4K (2160p)`, `8K (4320p)`) with standardized typography resources and responsive resizable splitters across every pane.
- **Live Client Tab:** Real-time view of Map/Cell/Pad, Target, Monsters (with HP bars and `[SYNTH]` markers), Player Level/HP/Class/Rank/Gold/ACs/Stats, Inventory, Bank, Temp Inventory, Pending Drops, Quests, Factions, and Map Cells.
- **Scenario & Script Options Tab:**
  - **Databank Class Picker & Live Stats Preview:** Pick any class captured in `gamedata.json` (or a built-in archetype) and preview computed HP, DPS, Crit, Haste, Dodge, and boost multipliers.
  - **Boosts & Real AQW Equipment Selector:** Toggle `2x` consumable/server boosts or **AE Calendar Server Boosts**, and equip real AQW boosted items per slot (plus **Endgame Meta** and **Clear Gear** presets).
  - **Virtual Start (UTC):** the run's start date/time (day of week, daily resets, calendar boosts).
  - **Awe & Forge Checklists:** Individual enhancement checkboxes plus **Select All Awe**, **Select All Forge**, and per-category **All Weapon**, **All Helm**, and **All Cape** toggles.
  - **Limits:** Virtual duration, Max Real (s), Stall (s) and **No Progress (min)**.
  - **Skua-Faithful `Script Options` Panel:** `CheckBox`es for `Option<bool>`, `ComboBox`es for enums, `TextBox`es for strings/numbers, info banners for `Option<string>(" ", ...)` headers, `TabControl` grouping in exact `MultiOptions` order, **Reset Defaults**, and **Load Skua .cfg** to import saved Skua script settings.
  - Quick templates (**Lv 1 Starter**, **Lv 100 Endgame**), **Save / Save As...** JSON persistence, and instant application on **Run**.
- **Color-Coded Diagnostics & Report Export:**
  - **Script Logs**, **Errors & Diagnostics** (including a dedicated **Stalled (No Progress)** banner), and a searchable **API Call & World Trace** timeline with severity badges (`ERR`, `ALERT`, `WARN`, `OK`, `WORLD`, `API`, `STUB`) and **Violet (`SYNTH`)** highlighting for synthesized data.
  - Export full execution reports as **Markdown (`.md`)** or **JSON (`.json`)**.

### 4. `SkuaSim.Cli` — Headless Command-Line Runner
Terminal interface for scripting and automated regression runs: `db-stats`, `compile`, `run`, `test` (scenario regression suite), `calendar-update` (downloads the public AE calendar into `data\ae_calendar.json`), `calendar-show [--date <utc>]`, `servers-update` (downloads AQW's public server list into `data\servers.json`, served by `Bot.Servers`; a login that names an unknown or offline server, or a member-only or full one as a non-member, is refused; a scenario `servers` list replaces the file) and `servers-show`. Only the two `*-update` commands use the network.

| `run` option | Meaning |
|---|---|
| `--scenario, -s <file.json>` | Scenario describing the player/world state |
| `--seed <int\|random>` | Seed of the random rolls (drops, quest reward rates, crits, dodges, damage spread); same seed = same run (default `42`; `random` draws a new one, shown in the report — the UI has a **Random** button next to the Seed box) |
| `--max-virtual-min <min>` | Virtual time limit (scenario default `360`; `0` = unlimited) |
| `--max-real-sec <sec>` | Wall-clock limit (default `0` = unlimited) |
| `--max-no-progress-min <min>` | Stop as Stalled after this long without progress (default `60`; `0` = off) |
| `--ping <ms>` | Network round trip, 0-5000: for the actions in a fight and for the answers outside it (joins, turn-ins, shops, equipping, bank, drops). Not set (default): none simulated, captured classes keep the pace of the testers' connections. Any number replaces their ping, so `0` is faster in fights than not set |
| `world.joinDelayMs` (scenario) | From the join packet until the map is loaded, default 1400 (measured on 117 real joins). Skua's own waits after a join (two `ActionDelay`) come on top, so `Bot.Map.Join` takes about 3 s. With `--ping`, 310 ms of it are replaced by the ping |
| `--start-date <utc\|now>` | Virtual start, e.g. `2026-11-20T19:00:00Z`, or `now` for the PC clock (default `2026-01-01T12:00Z`); the report prints the resolved start to reproduce a `now` run |
| `--ae-calendar` | Apply the AE calendar's server boosts for the virtual date |
| `--calendar <path>` | Calendar file (default `ae_calendar.json` next to `gamedata.json`) |
| `--report, -o <file.md\|.json>` | Save the execution report |
| `--trace <file.jsonl>` | Stream the full API trace |
| `--timeline <file.jsonl>` | Write what happened in the run, one event per line (see [Where the time went](#where-the-time-went)) |
| `--export-scenario <file.json>` | Save the character at the end of the run as a new scenario, to chain scripts |
| `--gamedata <path>` | Use another `gamedata.json` |

`whatif <script.cs> --add "<item>" [--add ...]` runs the script twice with the same seed (as is, and with the items in the inventory) and prints the difference (quests, kills, gold, items gained).

`import-data <share.zip> [...]` stores other testers' shared data in `data\contrib\` (the newest export per contributor; own exports and files without a contributor ID are refused). Every simulation merges those files into `gamedata.json` in memory (`gamedata.json` is never changed); the trace and `db-stats` list them.

`run` takes the script from the scenario's `"script"` field when none is given.

`test [<scenario.json|folder> ...] [--data <snapshot>] [--gamedata <path>] [--report-dir <dir>]` is the regression suite: it runs every scenario (default folder `scenarios\`) that has both `"script"` and `"asserts"`, prints PASS/FAIL per scenario (and which data it read) and skips the others.

`snapshot create [<name>] [--note <text>]` freezes the data a run reads now — `gamedata.json` with the shared data merged and migrated, Skua's `QuestData.json` and the AE calendar — into `data\snapshots\<name>\` (default name: today's UTC date) with a `snapshot.json` manifest (sources, counts, SHA-256 of each file). A scenario with `"dataSnapshot": "<name>"`, or `run`/`test`/`whatif --data <name|folder>`, reads only those files, so its results stay the same while the collector keeps writing; the report shows `Game Data: snapshot …`, a changed snapshot file is warned about, and a missing snapshot fails the run instead of using live data. Snapshots are never overwritten. `snapshot list` shows them and checks their files.

`bug-report <diagnostic.json> [<script.cs>] [--out <file.md>] [--report <full.md>] [--data <snapshot>]` turns a bug report into a reproduction. The reporter runs `toolsskuaSkuaSim_Diagnostic.cs` in Skua on the character that hit the bug; it saves that character as a scenario (level, class/rank/CP, gold/ACs, location, inventory/bank/house/temp items with enhancements, story slots, dailies done, reputation, running boosts, Awe/Forge unlocks, client options and the reported script's saved options; never the character name, guild, password or server, and no option that may hold an account or player name). `bug-report` runs the reported script on it and writes the filled [bug report template](docs/BUG_REPORT_TEMPLATE.md) (`<diagnostic>.bugreport.md`): character, outcome, exception, script log, how much to trust the run (uncollected maps, invented data, unimplemented API members) and asserts to start the regression test from.

`class-kpm [--class "Name"] [--legacy-rooms] [--gamedata <path>] [--out <file.md>]` prints the kills per minute (KPM) of every class against the class sampler's monster packs, next to its single-target DPS, rank and overkill, straight from what the Collector filed under the sampler's own phases (Collector 1.16+, `SamplerByPhase`); no simulation runs, classes without sampler data are listed, and rooms with fewer than 10 windows are left out and counted. `--legacy-rooms` reads the class totals' rooms instead (older data, group play included; shared kills are left out). Run reports and the UI now show KPM for the whole run and while fighting, with a per-monster table (kill time, overkill, respawn ceiling).

Exit codes (`run`): `0` completed/stopped, `2` compile error or script exception, `3` stalled. When the scenario has `asserts`, they decide instead (the expected outcome is one of them): `0` all passed, `4` an assert failed; a compile error stays `2`. `test`: `0` all passed, `4` a scenario failed, `1` nothing to run.

---

## Project Structure

```text
SkuaSim/
├── SkuaSim.slnx                    # Solution file (.NET 10)
├── CLAUDE.md                       # Notes and invariants for AI-assisted development
├── PLAN.md / CONTEXT.md            # Roadmap, phase status, design history
├── src/
│   ├── SkuaSim.Collector/          # Passive Skua/VibeSkua plugin (ISkuaPlugin)
│   │   ├── Diagnostics/            # PacketSchemaSampler (packet_schemas.json, command census)
│   │   ├── Models/                 # Captured maps, monsters, drops (DropRates), items, quests, classes
│   │   ├── Parsing/                # PacketCollectorEngine (JSON/XT packet parsers)
│   │   └── Storage/                # GameDatabaseStore (Mutex-safe merge, atomic save), v1→v2 migration
│   ├── SkuaSim.Core/               # Offline compiler, virtual runtime, StatEngine & SimWorld
│   │   ├── Api/                    # Simulated IScriptInterface sub-APIs
│   │   ├── Compilation/            # //cs_include loader, Roslyn compiler, TimeHookRewriter, AST hints
│   │   ├── Data/                   # GameDataCatalog (gamedata.json + QuestData.json)
│   │   ├── Hosting/                # SkuaInstallation detector & SkuaAssemblyResolver
│   │   ├── Proxies/                # DispatchProxy hub for Skua interfaces
│   │   ├── Runtime/                # SimClock, SimContext (watchdogs), SimulationRunner, SimulationSession
│   │   ├── Scenarios/              # Scenario schema, AqwBoostGearCatalog, EnhancementUnlockCatalog
│   │   └── World/                  # SimWorld, StatEngine, StableHash
│   ├── SkuaSim.UI/                 # Avalonia 12 desktop application
│   └── SkuaSim.Cli/                # Headless CLI executable (skuasim)
├── tests/
│   ├── SkuaSim.Collector.Tests/    # Parsing (incl. real anonymized packets), privacy, merge, schema (49 numbered tests)
│   └── SkuaSim.Core.Tests/         # Compilation, determinism (incl. cross-process), stats, boosts, stall detector, drops, armies (130 numbered tests)
├── tools/skua/                     # Skua scripts to run in Skua/VibeSkua (SkuaSim_Diagnostic.cs: bug-report diagnostic file; SkuaSim_SkillRange.cs: measures each skill's real range)
├── docs/                           # BUG_REPORT_TEMPLATE.md, COLLECTOR_TESTERS.md
├── scenarios/                      # Ready-to-use JSON scenarios (starter, leveling, dailies, VHL farm, Forge unlocks, ...)
├── data/                           # Local gamedata.json mirror, packet_schemas.json & sample reports (git-ignored)
└── dist/plugins/                   # Release SkuaSim.Collector.dll for Skua/VibeSkua (git-ignored)
```

---

## Getting Started

### 1. Build the Solution
```powershell
dotnet build SkuaSim.slnx
```
*(Optional: if your Skua/VibeSkua assemblies live in a custom folder, append `-p:VibeSkuaDir="C:\path\to\Assemblies"`.)*

### 2. Install the Passive Collector Plugin (Optional, Recommended)
Build `SkuaSim.Collector` in Release mode and copy `SkuaSim.Collector.dll` into your client's `plugins/` folder **with the client closed** (the DLL is locked while it runs):
```powershell
dotnet build src\SkuaSim.Collector\SkuaSim.Collector.csproj -c Release
```
Copy `src\SkuaSim.Collector\bin\Release\net10.0\SkuaSim.Collector.dll` to:
- **VibeSkua:** `%APPDATA%\VibeSkua\plugins\` (and/or `%LOCALAPPDATA%\VibeSkua\current\plugins\`)
- **Official Skua:** `%APPDATA%\Skua\plugins\`

Launch Skua/VibeSkua and play or run bots normally. Collected anonymized data is saved to `%APPDATA%\VibeSkua\SkuaSim\gamedata.json` (plus `packet_schemas.json`). To keep a copy in this workspace, put the path of `data\gamedata.json` in `%APPDATA%\VibeSkua\SkuaSim\mirror_paths.txt` (one path per line) or in the Mirror File Path option; without it, SkuaSim falls back to the primary file. Migration backups (`gamedata.v1-backup-*.json`) are written next to the primary file.

### 3. Launch the Desktop UI
```powershell
dotnet run --project src\SkuaSim.UI\SkuaSim.UI.csproj
```
Or launch the compiled binary directly at `src\SkuaSim.UI\bin\Debug\net10.0\SkuaSim.UI.exe`.

### 4. Run from the CLI
```powershell
# Inspect detected Skua install & captured database statistics
dotnet run --project src\SkuaSim.Cli\SkuaSim.Cli.csproj -- db-stats

# Compile a script and verify all //cs_include dependencies
dotnet run --project src\SkuaSim.Cli\SkuaSim.Cli.csproj -- compile "Other/FarmJoeKits/0FarmerJoeDoAll.cs"

# Execute a headless simulation with a scenario, fixed seed, and Markdown + JSONL outputs
dotnet run --project src\SkuaSim.Cli\SkuaSim.Cli.csproj -- run "Other/FarmJoeKits/0FarmerJoeDoAll.cs" `
    --scenario scenarios\farmerjoe_lv1_mage.json `
    --seed 42 `
    --max-virtual-min 360 `
    --report data\last_run_report.md `
    --trace data\last_run_trace.jsonl

# Refresh the local AE calendar, then simulate a run during the 2026-11-20 Double Gold boost
dotnet run --project src\SkuaSim.Cli\SkuaSim.Cli.csproj -- calendar-update
dotnet run --project src\SkuaSim.Cli\SkuaSim.Cli.csproj -- run "Farm/GoldFarm.cs" --start-date 2026-11-20T20:00:00Z --ae-calendar
```
Script paths are relative to the VibeSkua `Scripts\` folder (`%APPDATA%\VibeSkua\Scripts`) or absolute.

### CoreBots settings (CBO)

By default a simulated CoreBots script finds no CBO file and runs with CoreBots' own defaults. To run it with your settings, give the run a CBO file (it is only read), or write the file's own keys in the scenario; keys in `cbo` win over the file:

```json
"cboFile": "my_cbo.txt",
"cbo": { "SoloClassSelect": "ArchPaladin", "SoloModeSelect": "Base", "FarmClassSelect": "Legion Revenant", "FarmEquipCheck": false }
```

```powershell
dotnet run --project src\SkuaSim.Cli -- run "Story/Lair.cs" --scenario scenarios\farmerjoe_lv1_mage.json --cbo "%APPDATA%\VibeSkua\options\CBO_Storage(<name>).txt"
```

In the UI, use the "CoreBots Settings (CBO)" section of the scenario editor (**Load CBO...**). The file name (it holds the account name) is never written to reports, traces or exported scenarios; an exported scenario holds the values. Review them before sharing: script-specific keys may hold player names.

- Classes and gear named by the settings must be in the scenario's inventory or bank. Missing ones are listed under "Scenario Problems" in the report and are not added.
- Every run gets its own temporary options folder (and `%APPDATA%` stand-in), deleted afterwards, so scripts do not read or write your Skua options. A script that expects a file there finds nothing.
- Skua options that have no effect in SkuaSim and were changed by the script are listed in the report.

### Where the time went

Every report splits the virtual time of the run: fighting, waiting for a respawn, dead, changing map, Skua's own waits (by API call), the
script's own sleeps and the rest. Each millisecond counts once, so the lines add up to the run. The same time is also shown by map, monster,
wanted item (the item the script keeps asking for) and active quest; quests that cannot be told apart share one line.
"What led to it" lists the last events before each death, stall, script exception or failed run; deaths with the same cause are counted together.

`--timeline <file.jsonl>` writes the events themselves (skills, hits, misses, heals, auras, deaths, respawns, drops, quests, maps, waits, failures).
The first line describes the run, the last one holds the full time tables. The file has no character name, no folder path and no PC time, does not
change the result, and is byte-identical for the same script, scenario, seed and data. It stops after 1,000,000 events and then says so, as does the report.

### Several accounts in one run

`"accounts"` in a scenario adds up to 19 accounts to the main player, who is account 1. Each runs its own copy of the script:

```json
{
  "player": { "username": "Main", "class": "Void Highlord" },
  "accounts": [
    { "name": "Second", "class": "LightCaster", "startDelaySeconds": 5 },
    { "name": "Third", "level": 60, "gear": [ { "name": "Awescended Omni Cowl", "category": "Helm" } ], "options": { "ArmySize": 3 } }
  ]
}
```

- Fields: `name`, `class`, `classRank`, `classPoints`, `level`, `xp`, `gold`, `coins`, `isMember`, `gear` (worn on top of the inventory), `inventory`, `bank`,
  `tempInventory`, `house`, `quests`, `factions`, `location`, `boosts`, `enhancements`, `options`, `botOptions`, `cbo`, `cboFile`, `startDelaySeconds`.
  What an account does not set comes from the main player; `options`, `botOptions` and `cbo` key by key.
- The script options `player1`..`player20` are filled with the names, unless the scenario sets them.
- One script works at a time, in order of virtual time, then account number, so a run repeats. The accounts have their own luck, static fields and CBO file, and share
  one private options folder. The main account gets the same result as without the others, as long as its script does not read what they write there.
- **Rooms are shared** by accounts that join the same map and room number (`hall-7`); without a number they go to the same open room while it has a place. A room
  holds as many players as Army Farmer Joe learned, never fewer than were seen in it; a full one refuses with the server's text. It is dropped when the last one leaves.
- **One monster for all:** its HP, auras, respawn and one attack chain. Each attack hits one fighter at random, an area attack all of them, and the aura `Focus` draws it to its
  caster. The collected data does not tell area attacks yet: name such monsters in the scenario's `world.areaAttackMonsters`. When the last fighter leaves, it is back at full HP.
- **One kill for all who fought:** full gold, XP, class points, reputation and quest progress for each, and one drop roll for the room; then each account's own quests and stacks decide.
- **Meeting works:** `Bot.Player.Goto` and the goto and join packets lead to the other account's room and cell, or answer with the server's refusal (a full room, a PvP map, a map in the
  scenario's `world.lockedZoneMaps`). Groups hold up to 5 and change nothing about kills or drops. The `aggroMon` packet draws the named monsters of any cell onto the account that sent it.
- **Waiting for each other works:** `WaitForParty` with Butler, `WaitForArmy`, `CheckArmyProgress` and the like. Files the accounts write have the run's virtual time, and named mutexes, events and
  semaphores belong to the run, so nothing carries over to the next one or to a Skua that is open.
- **Buffs, heals and debuffs count for the others** ([Effects between players](#effects-between-players)). Not simulated yet: heals over time and mana for allies, stuns on monsters.
- The run ends when all accounts have ended. An account that fails, stalls or stops does not end the others.
- The report starts with a table of the accounts, one of the rooms (accounts, kills, KPM, drops) and what had to be assumed about them ([docs/ROOM_RULES.md](docs/ROOM_RULES.md)), then the main account's report, then a short section for each other account.
- Exit code: `0` only when no account ended with a script exception or a stall; else that of the first account that did, and the report names all of them. Asserts decide
  instead when the scenario has some; they are about the main account, one with `"account": 2` about that one. In the timeline, `actor` is the account's number.
  `--trace t.jsonl` writes `t.account2.jsonl` and so on for the others.

### Experiments: which setup is best

`skuasim experiment <file.json>` runs one script with many variants of a scenario and says which variant did best, by how much, and why the
others failed. Example: [scenarios/experiments/sandsea_class_and_boost.json](scenarios/experiments/sandsea_class_and_boost.json).

```powershell
dotnet run --project src\SkuaSim.Cli -- experiment scenarios\experiments\sandsea_class_and_boost.json --out report.md
```

| Field | Meaning |
|---|---|
| `script`, `scenario` | The script (as for `run`) and the base scenario (relative to the file) |
| `limits` | Changes to the scenario's `limits`, for all runs |
| `seeds` | How many (from the scenario's seed on; default 5) or a list. Every combination gets the same ones |
| `vary` | The parts that change: each has a `name` and named `values`. A value is a piece of scenario JSON laid over the base, so any field can vary (class, gear, `options`, `cbo`, `world`, `maps` …) |
| `mode` | `all` = every combination (more than 100 need `--confirm-all`); `step` = one part at a time from the best so far. Default: `all` up to 24 combinations, `step` above |
| `goal` | What is better, first one first. Default `["success", "time"]`; also `kpm`, `deaths`, `item:<name>` and any number of the JSON report as `{ "number": "...", "best": "high" }` |

In a value, objects are merged, a list replaces the base's list, `"inventory+": [...]` adds to it, and `null` removes a field. A field the scenario
does not have is an error, and so are two parts that set the same field. A run succeeds when the scenario's `asserts` pass, or without any when the script completed.

- The table has one line per combination: runs, success rate, typical, best and worst virtual time, KPM, deaths. A difference that luck alone could explain (paired t-test over the seeds, 95 %) is marked **not decided**; more seeds decide smaller differences.
- Failed runs are counted by cause, with a command that repeats one of them (`--only <combination> --seed <n> --timeline <file>`).
- `step` drops clearly bad values after a few seeds and tests the best ones with more. It does not prove that its best is the best of all; the report says how many combinations were tested.
- A line marked * rests on data the simulator made up; the report lists it.
- `--jobs <n>` sets how many runs go at the same time (default: from the processors and the free memory). It changes the time, never the result. `--json <file>` saves the numbers.

### Comparing rotations

`"rotations"` in a scenario gives a class its own rotation, written as in Skua's Advanced Skills window. It takes the place of the class's entry in
Skua's rotations file, in every mode, whenever the script loads that class's rotation. Vary it in an experiment to compare two of them:

```json
{ "name": "Rotation", "values": {
    "file":   {},
    "buff 1st": { "rotations": { "Void Highlord": { "skills": "4 | 2 | 3 | 1" } } },
    "waiting":  { "rotations": { "Void Highlord": { "skills": "4 | 2 H<60% | 3 | 1", "useMode": "WaitForCooldown", "timeout": 100 } } } } }
```

- `useMode` is `UseIfAvailable` (default) or `WaitForCooldown`; `timeout` is Skua's skill timeout, the number of looks a skill is waited for (none: no limit).
- A part that does not start with a skill slot from 0 to 5 ends the run with an error; Skua would skip it and use something else than you wrote.
- A rotation that was never used, e.g. because the class name is misspelled, is a warning in the report (not in runs with several accounts).
- A rotation the script gives as text (`Bot.Skills.StartAdvanced("1 | 2", ...)`) stays the script's own.
- The comparison is only as good as the class's captured skills: without them the class deals invented damage, which the report says.

### What a result rests on, and what is missing

Every report starts with one word for how far to trust it, with its rule: **high** (at least 90 % measured in every line), **low** (more than 25 %
invented in any line) or **medium**. The section "What this result rests on" shows the shares of time, kills, drops and damage that were measured,
weakly measured (few samples) or invented, and the largest causes. An experiment shows the word for each combination.

```powershell
dotnet run --project src\SkuaSim.Cli -- coverage "Story/Lair.cs" --out coverage.md           # what one script uses and what is known about it
dotnet run --project src\SkuaSim.Cli -- coverage "Story/Lair.cs" --run --scenario scenarios\all_scripts_lv100_free.json   # and what a run really met
dotnet run --project src\SkuaSim.Cli -- coverage --all --out coverage_all.md                  # all scripts: what to capture next, most needed first
dotnet run --project src\SkuaSim.Cli -- test-scripts --out all-scripts.md                     # runs every script and says how it ended
```

`coverage` reads the names in the script text; names that are only known when the script runs are listed, not guessed. `--json <file>` writes the
same as data.

`test-scripts` runs every script with one ordinary character ([scenarios/all_scripts_lv100_free.json](scenarios/all_scripts_lv100_free.json); another one
with `--scenario`) and sorts them: finished, still working at the limit of virtual time, stuck, script error, compile error, missing data, or needs
several accounts (not run). It lists the causes by the number of scripts they stop and what to capture next. `--folder <folder>` takes a part of the
scripts, `--sample <n>` a fixed sample, `--jobs <n>` the runs at a time, `--data <snapshot>` data that stands still. After a stop, `--resume` goes on
where it was. All scripts took 35 to 40 minutes (December 2026).

### Potions, elixirs, tonics and scrolls

Put them in the scenario's `inventory` (`{ "name": "Potent Battle Elixir", "category": "Item", "quantity": 20 }`). A script equips one
(`Bot.Inventory.EquipUsableItem`) and uses it from slot 5 (`Bot.Skills.UseSkill(5)`, `CoreBots.UsePotion`): the stack goes down, the slot has the item's
own cooldown, the aura shows up in `Bot.Self.Auras` / `Bot.Target.Auras` and changes the fight until it ends. Aura names and durations come from
collected packets, sizes from the item's text. What no source tells (e.g. "restores a significant amount of health") is not simulated:
the report's `Consumables` section lists the uses and the unknown effects.

### Effects of monsters on the player

A monster puts the auras on the player that the collected data shows of it, at their measured interval, the first one interval after the fight starts, and for
their measured time: stat changes (a mana cost of 51 times its size when silenced, 25 % more damage taken per stack of Melting), crits that heal the monster, no
action while stunned or turned to stone. `Bot.Self.Auras` and `ExtensionPacketReceived` show them. An effect whose meaning was never measured is there
too, but changes nothing: the report's `Effects of Monsters on the Player` section lists the uses and what is not known.

### What monsters do for themselves

Some bosses put a shield on themselves, are invulnerable for a while, give damage back to whoever hits them, or take no damage while another monster lives (Escherion and
his staff). SkuaSim simulates what the Collector's fight recordings on this PC prove. Read them again after new boss fights:

```powershell
dotnet run --project src\SkuaSim.Cli -- monster-rules-update
```

It works offline and writes `data\monster_rules.json`: one rule per monster and map with its numbers and how many fights and hits speak for and against it, no player
names. Without that file only the built-in rule of Escherion is used. The report's `Auras Monsters Put on Themselves` section lists the casts and the damage absorbed or returned; an aura
that no recording explains is shown there too and changes nothing. A new data snapshot takes the file with it; older snapshots have none.

### Effects between players

With several accounts in one room, a skill for allies (Shielded, Depravity, Clarity...) reaches the living players in the cell, up to its captured target count, a healing skill heals them, and
one player's debuff on a monster (less defense, less damage) counts for everybody who fights it. What an aura does comes from the packets of players who got it, else from the skill's text. The
report's `Effects Between Players` section lists who got what from whom and what is not known.

### No network, no changes to your Skua files

A simulated script cannot reach the network: web requests, sockets, DNS, ping and mail fail at once, as on a PC without internet. No program or link is opened (`Process.Start` returns null or false, without an error). The report lists all of these under "Blocked network calls" (API and host only). Files it writes, moves or deletes in the Skua/VibeSkua folders go to a temporary copy of that run; the real files are still read. Not covered: reflection, `dynamic` objects, native code and third-party DLLs a script references, so this protects against ordinary scripts, not against hostile ones.

### 5. Run the Automated Test Suites
```powershell
dotnet run --project tests\SkuaSim.Collector.Tests\SkuaSim.Collector.Tests.csproj
dotnet run --project tests\SkuaSim.Core.Tests\SkuaSim.Core.Tests.csproj
```
The tests are console runners that need a local VibeSkua/Skua install; the Core suite takes a few minutes because it compiles real scripts.

Scenario regression suite (real scripts with `asserts`, pinned to the frozen data snapshot named in each scenario):
```powershell
dotnet run --project src\SkuaSim.Cli -- test scenarios --report-dir data\test_reports
```
The suite scenarios name `"dataSnapshot": "2026-11-24"`; on another machine create a snapshot first (`skuasim snapshot create 2026-11-24`, from that machine's data) or run with `--data <name>`.

---

## Known Limitations

- **Armies are half done.** A run can have [several accounts](#several-accounts-in-one-run) that share rooms and monsters, find each other, wait for each other, and count each other's buffs, heals and debuffs. Heals over time for allies and stuns on monsters are not simulated yet.
- **Fidelity follows the data.** Script logic bugs (loops, conditions, inventory/bank/quest accounting, purchase math) reproduce very well; anything not yet captured is synthesized and flagged. Exact server timing, Ultra boss choreography and Flash client quirks need later phases.
- **Still estimated:** the XP/gold of monsters never measured (rule by level), quest reputation for quests never turned in while collecting, and the gold returned when selling (25 % of the shop price, flagged; AC items return nothing yet). AE resource boosts (Legion Token, Void Aura, Blood Gems…) are listed in the calendar but not simulated. Consumables whose effect no source tells are reported, not simulated ([Potions, elixirs, tonics and scrolls](#potions-elixirs-tonics-and-scrolls)).
- **House items** are set in the scenario JSON (`"house": [...]`), like inventory and bank; the editor has no item lists yet.
- **Equipment:** with `player.completeEquipment` (default on) empty Weapon/Helm/Cape slots get basic gear enhanced at the starting level (flagged); it is not re-enhanced while a run levels up. A weapon is always equipped.
- **Legacy drop data:** data collected before schema v2 may still contain some quest rewards counted as drops (they cannot be separated reliably), and permanent quest items keep a diluted all-kills rate until re-measured.
- **Room capacity** is not available from the client; only the peak observed occupancy (a lower bound) is recorded.

---

## Roadmap

See [PLAN.md](PLAN.md) and [CONTEXT.md](CONTEXT.md) for the full design specification.

- [x] **Phase 1 — Collector Plugin (`SkuaSim.Collector`):** Passive packet capture, class/combat/boss telemetry, cross-process Mutex merge, anonymization, and cross-session packet schema sampling.
- [x] **Phase 2 — Core Simulator & Data World (`SkuaSim.Core` + `SkuaSim.Cli`):** Roslyn `//cs_include` compiler, virtual clock AST rewriter, 3-tier fidelity world, AQW `StatEngine`, real boosted gear & Awe/Forge unlocks, CLI runner.
- [x] **Phase 3 — Desktop Dashboard (`SkuaSim.UI`):** Avalonia 12 live client state, multi-resolution scaling, scenario editor, Skua-faithful Script Options, color-coded diagnostics, and report export.
- [x] **Phase 3.4 — Simulator Robustness:** `KillQuest` hints and on-demand monsters, Stalled detector, cross-process determinism.
- [ ] **Phase 3.5 — Collector Corrections & Schema v2/v3:** protocol verification ✅, monster level / drop attribution fixes ✅, schema v2 with quest-gated rates and passive official drops ✅, schema v3 with real XP/gold per kill, respawn times and room occupancy ✅; next: simulator consumption of the new data, class-stat modeling and quality items.
- [ ] **Phase 4 — Multi-Client (Army) Simulation:** Up to 20 concurrent simulated players sharing rooms, monster HP pools, party sync, Army coordination files, CoreBots CBO options, live class/enhancement swaps and potions.
- [x] **Phase 5 — Fault Injection & Scenario Assertions:** scenario faults (de-syncs, disconnects, refused joins, drop droughts), scenario `asserts` + `skuasim test`, frozen data snapshots, and the Skua diagnostic generator + `skuasim bug-report` template.
- [ ] **Phase 6 — Session Replay & Public Release Packaging:** Real session log replay, OMNISCOPE integration and standalone distribution bundles.
