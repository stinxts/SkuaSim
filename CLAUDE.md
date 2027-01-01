# SkuaSim — notes for Claude

Offline, deterministic test environment for Skua/VibeSkua bot scripts. It simulates the Skua API
(`IScriptInterface`), not AQW. Product docs: [README.md](README.md); roadmap and phase status: [PLAN.md](PLAN.md);
history and environment: [CONTEXT.md](CONTEXT.md). Keep PLAN/CONTEXT in sync when a phase item lands.
Development runs as a team (main session = director, developer agents in `.claude/agents/`): see [docs/DEV_TEAM.md](docs/DEV_TEAM.md).

## Commands (run from the repo root; .NET 10 SDK, Windows only)

```powershell
dotnet build SkuaSim.slnx                                   # must stay at 0 warnings / 0 errors
dotnet run --project tests\SkuaSim.Collector.Tests          # ~10 s
dotnet run --project tests\SkuaSim.Core.Tests               # ~8 min alone (test 48 ~1.5 min); never two runs at once. SKUASIM_CORE_ONLY=sampler|samplerview|skills|specs|kpm|farm|range|ping|relic|killdelay|defense|healing|area|cbo|consumables|isolation|waits|wikiitems|record|experiment|hunt|coverage|livefile|army|rooms|meeting|monstereffects|playereffects|samplerclients|hitdot|monsterrules|rotations runs a subset
dotnet run --project src\SkuaSim.Cli -- run "Story/Lair.cs" --scenario scenarios\farmerjoe_lv1_mage.json --max-virtual-min 600 --report out.md
dotnet run --project src\SkuaSim.UI
```

- Tests are plain console runners (`Program.cs` with an `Assert` helper), not xUnit. Add a new numbered
  `TestXxx` method and call it from `RunAll`. They need a local VibeSkua/Skua install (`Skua.Core.*` DLLs,
  `Scripts\CoreBots.cs`, `QuestData.json`), so they cannot run in CI.
- The runner loads the **live** `data\gamedata.json` that the Collector plugin may be writing right now, so
  absolute numbers in test output (DPS, etc.) can drift between runs. Assert on behavior, not on such values.
  The Core suite copies the live data once at the start (`FreezeLiveData`), so all runs inside one suite read the same data.
  The scenario suite instead pins a frozen data snapshot (`"dataSnapshot"`, `data\snapshots\<name>\`, made by
  `skuasim snapshot create`; `Data/DataSnapshot.cs`, Core test 23): never edit or overwrite a snapshot, make a new one
  and repoint the scenarios when the suite should take in newer data. A missing snapshot fails the run (no live fallback).
- Script paths given to the CLI are relative to the VibeSkua `Scripts\` folder
  (`%APPDATA%\VibeSkua\Scripts`) or absolute. Env overrides: `SKUASIM_SKUA_ASSEMBLIES`, `SKUASIM_SKUA_DATA`.
- CLI `run` exit codes: 0 completed/stopped, 2 compile error or script exception, 3 stalled; with scenario `asserts`
  they decide (0 all passed, 4 one failed; compile error stays 2). `skuasim test scenarios` runs every scenario with
  `script` + `asserts` as a regression suite (`Runtime/ScenarioAssertions.cs`, Core test 22).
- `skuasim class-accuracy [--class X] [--holdout] [--out file.md]` compares each class's simulated DPS and skill uses with its
  real fights from the class sampler (`Runtime/ClassAccuracy.cs`, `World/SamplerView.cs`; `--legacy-rooms` = the old rooms). Run it after any
  combat change, always on frozen data (`--gamedata`) with `--ping capture`: baseline 2026-12-24 (`data\reports\frozen-2026-12-23\gamedata.json`) is 4 % median and
  6.5 % mean DPS error (each fight is the average of 5 fixed seeds, about 5-10 min per run).
- **Kills per minute (KPM) is the main metric, DPS the second** (user decision 2026-12-16; `World/KpmTracker.cs`, `Runtime/SimulationReport.cs`).
  `skuasim class-kpm` prints the captured KPM and DPS per class (`Runtime/ClassKpmTable.cs`; shared kills left out). `skuasim class-accuracy --farm`
  compares the sampler's farm rooms with the simulator in KPM (`Runtime/ClassAccuracy.Farm.cs`), `--farm --hard` the hard boss. **Judge by `--own-healing`** (the class heals itself and can die,
  as in the real KPM; without it the room heals 100 % HP per second): farm 6.6 % median and 9.7 % mean error, 193 of 454 rooms too fast, 252 simulated deaths against about 235; hard 14.3 / 22.3 %.
  `--out-of-sample` hides the compared room: farm 7.8 / 11.5 %, hard 15.5 / 27.0 %. Without `--own-healing` (before the healing stage, not measured again): 7.0 / 16.7 % and 14.3 / 23.2 % (data `data\reports\frozen-2026-12-24-solo`; deaths per 180 s,
  the real ones counted from the sampler's progress file because Collector 1.16.0 counted none).
  The kill delay (`World/SimWorld.KillDelay.cs`, 200 ms, on by default; `world.killDelayMs`, `--kill-delay`) is calibrated on these farm rooms with the solo respawn of 2.15 s: attacks and cooldowns stand still after the target dies. Recheck it after any change to pace or respawn.
  The solo part of SkuaSim is based on solo data, monsters included (user decision 2026-12-24): never calibrate it on totals that hold army fights.
  Monsters use solo data first (`Data/GameDataCatalog.MonsterData.cs`: respawn, attack interval, hit, misses). A sampler class takes damage as measured in its own phases (`World/MeasuredClassDefense.cs`: dodge, damage per landed hit, max HP).
  Judge a change by this one too. User decision 2026-12-24: no more chase for exact causes; the simulator is slowed down to come close to the real pace (PLAN item 19).
- Run record (`Runtime/RunRecorder.cs`, `RunEvent.cs`, `TimeAccount.cs`, `World/SimWorld.Record.cs`): typed events, `run --timeline <file>` (JSON Lines), and the report sections
  "Where the time went" (every virtual ms booked once, sums to the total) and "What led to it". It only observes: never a roll, a scheduled event or a sleep. New mechanics
  add their events with `Record.Add(new RunEvent(...))` inside `World.Sync`, auras through `PutAura`.
- `skuasim experiment <file.json>` (`src/SkuaSim.Core/Experiments/`, example `scenarios/experiments/`) compares variations of a scenario over several seeds; `whatif` uses it. Runs go in
  parallel in one process and share the loaded data (`Runtime/SharedRunData.cs`): never write to the catalog, give scripts copies. State a script reaches through statics belongs in
  `SimHooks.RunSlot`, never in a process-wide static. A limit in real time that can change a result must set `CutByRealTime` (the run is then made again alone).
- `skuasim coverage <script>` / `coverage --all` tells which data a script needs and what is missing (`Coverage/`, `Data/GameRecords.cs`, `Data/DataEvidence.cs`); `skuasim test-scripts [--jobs N] [--resume]`
  runs every solo script and sorts them by how they end (about 40 min for all; `--sample <n>` for a fixed sample). Reports say what a result rests on (`Runtime/Confidence.cs`, high/medium/low): it only counts.
  New invented data must also be booked there (`RestsOn.Add`), or the confidence is too high. Core tests 122, 123.
- `skuasim bug-report <diagnostic.json>` runs a diagnostic made in Skua by `tools\skua\SkuaSim_Diagnostic.cs` and writes the
  filled `docs\BUG_REPORT_TEMPLATE.md` (`Runtime/BugReportWriter.cs`). Core test 26 runs that Skua script inside the
  simulator, so a change to it must keep compiling against the real Skua DLLs and must never write the character name
  or name-like script options.

- `"rotations"` in a scenario (`Scenarios/Scenario.cs` `RotationSetup`, `World/SkillRotation.cs` `ScenarioRotations`) wins over Skua's rotations file for that class; a mistake ends the run. Core test 131.

## Layout

- `src/SkuaSim.Collector` — Skua plugin. Parses game packets into anonymized `gamedata.json` (+ `packet_schemas.json`).
  Each client writes its deltas to its own files in `gamedata.inbox\` (no lock); one client at a time (global Mutex, about once a
  minute) merges them all into `gamedata.json`, each file exactly once (`Storage/GameDatabaseStore.Inbox.cs`, `MergedDeltas`). Never make a save wait for the lock. The PC's collectors share `kill_journal.json`
  (`Storage/SharedKillJournal.cs`) so a kill several clients saw (room `areaName` + MonMapID, until `respawnMon`) counts once
  with the union of its drops and active quests: group drops are rolled once and shared. Installed copies live in the VibeSkua/Skua `plugins\` folders
  listed in CONTEXT.md; rebuilding does not update them.
- `src/SkuaSim.Core`
  - `Compilation/` — `//cs_include` resolution, Roslyn compile, `TimeHookRewriter` (time APIs → virtual clock),
    `ExtractAstHints` (literal map/monster/shop names from `KillMonster`/`HuntMonster`/`KillQuest`/`BuyItem`).
  - `Runtime/` — `SimClock` (virtual time + scheduler), `SimContext` (per-run state, stop control, no-progress
    watchdog), `SimulationRunner` (compile → load → run thread → report), `SimulationTrace`.
  - `Proxies/ProxyHub.cs` — `DispatchProxy` that routes every Skua interface member to handlers in `Api/`.
  - `Api/` — the fake Skua APIs. Unimplemented members return defaults and are counted in the report.
  - `World/` — `SimWorld` (all game state and mechanics), `StatEngine` (AQW stat formulas). Combat is event-driven
    (`SimWorld.CombatEvents.cs`: one event per damage source with its own roll, the monster's own attack chain, same-ms
    events in a stable key order). A captured class deals its measured damage per skill (`MeasuredClassDamage.cs`, scaled to the
    gear; its averages already include the class's own auras; weapon procs, DoT ticks and the weaker first hits run on their own: `MeasuredClassDamage.Variation.cs`, `SimWorld.MeasuredExtras.cs`; in sampler phases with kills every landed hit leaves ticks, sized by the phase's own fight lengths, `HitDot`, Core test 129) pays its mana costs with its captured mana gains (`MeasuredClassMana.cs`) and heals and pays HP costs as captured (`MeasuredClassDamage.Sustain.cs`, `MeasuredClassDamage.SoloHealing.cs` (sampler classes: all phases together), `MeasuredClassDamage.SkillTexts.cs`, `SimWorld.MeasuredSustain.cs`); any other class deals the invented class DPS split over the sources that fire (`SimWorld.AutoAttack.cs`:
    auto attack loop, a non-automatic slot 0, the skill executor and the rotation loaded from Skua's
    (User)AdvancedSkills.json by `SkillRotation.cs`; a class with no known skill damage gets one class-level block).
  - Script files: a run has its own private AppData (`Runtime/ScriptFolders.cs`; `SkuaOptionsDIR` and `GetFolderPath(ApplicationData)` are rewritten to it), where the scenario's `cbo`/`cboFile` (`Scenarios/CboSettings.cs`)
    becomes `CBO_Storage(<user>).txt`. Never let a run read or write the user's options folder. Which Skua options have an effect: `Api/OptionEffects.cs`.
    Scripts are also cut off from the network, from starting programs and from writing into the Skua folders (`Compilation/SandboxRewriter.cs`, `Runtime/RunSandbox.cs`: private overlay per run, refused calls listed in the report).
  - Consumables: `Data/UsableItems.cs` (what an item does, by rules, never a list of names) and `World/SimWorld.Consumables.cs` (slot 5). An unknown effect is reported, never guessed.
  - Effects of monsters on players: `Data/GameDataCatalog.MonsterEffects.cs` (one rule over captured auras and stat changes, never a name) and `World/SimWorld.MonsterEffects.cs` (own event chain, first cast one interval
    after the fight starts; unknown effects are shown and reported). Core test 127. No monster of the sampler rooms has one, so `class-accuracy` must stay identical.
  - What monsters do for themselves (shield, invulnerable, damage returned to attackers, protected while another monster lives, fixed damage per hit): `Data/MonsterRules.cs` (+ the embedded `monster_rules.default.json`:
    Escherion), read from the fight recordings by `Data/MonsterRulesReader.cs` (evidence limits as constants, never a name) and simulated in `World/SimWorld.MonsterRules.cs` (events of the room, every damage path goes
    through `ThroughRules`). An unknown aura is shown and reported, one whose time is unknown is never cast. A monster without a rule must not change by a byte. Core test 130.
  - Effects between players (several accounts only): `Data/GameDataCatalog.SharedAuras.cs` (which aura a skill gives allies or a monster, from captured pairings, stat changes and texts, never a name) and
    `World/SimWorld.PlayerEffects.cs` (buffs and heals through `Post`, debuffs as `AuraShare.ForOthers` copies, rolls on `AllyRng`). Own averages already hold own auras: never count one twice. Core test 128.
  - `Scenarios/` — scenario JSON model + real AQW boost-gear and enhancement-unlock catalogs.
- `src/SkuaSim.Cli`, `src/SkuaSim.UI` (Avalonia 12 + CommunityToolkit.Mvvm) — thin front-ends over Core.
- `tools/skua/` — Skua scripts the user runs in Skua/VibeSkua (`SkuaSim_Diagnostic.cs`, `SkuaSim_SkillRange.cs` measures each skill's real range); `docs/` — bug report template, tester guide.
- `scenarios/` — sample scenarios. `data/` — local collected DB and reports (git-ignored, not backed up by git).

## Invariants — do not break these

- **Determinism: same script + scenario + seed ⇒ identical result, also across processes.**
  - All randomness goes through the seeded per-domain streams of `SimContext` (`CombatRng`, `MonsterRng`, `DropRng`,
    `QuestRng`, `RoomRng`; seeds `StableHash.Of(seed, RngDomains.X)`). Use the stream of the right domain, or add a
    domain; renaming one changes that domain's luck. Never `new Random()`, `Random.Shared`, `Guid` in sim logic.
  - The default seed is fixed (`SimulationRunner.DefaultSeed` = 42, user decision): a seed only chooses the luck of the random rolls. Scripts with background threads repeat too (managed flows, see Threading; Core test 16).
  - Never use `string.GetHashCode()` / `HashCode.Combine` for anything that becomes data (IDs, ordering, rolls):
    it is randomized per process. Use `World/StableHash.Of`. Core test 13 checks this in two processes.
  - Never read wall-clock time in sim logic; use `Clock.NowMs`. Limits/watchdogs that affect the outcome must be
    measured in virtual time (wall-clock is only for the real-time limit and the UI).
- **Threading:** the script's main thread drives virtual time (`SimClock.Advance`). Script background work is
  rewritten to managed flows (`Task.Run` → `SimHooks.Run`, plus `Task.WaitAll/WaitAny`, `new Random()`;
  `Runtime/SimClock.Flows.cs`): only one script thread runs at a time, a flow runs when the main thread advances past
  its wake-up time (order: time, then creation/yield order) and hands the turn back at Sleep/Delay/end. Never let a
  flow run outside that turn order except through the reported 2 s detach fallback. Every `SimWorld` mutation
  happens under `World.Sync`. A run can have 1-20 accounts (`accounts[]`, `Scenarios/AccountSetup.cs`,
  Core test 124): each has its own `SimClock`, thread, script copy, `SimContext`/`SimWorld` and luck over one `SimTimeline`, which lets only the account with the earliest next step
  run. Never touch another account's world directly: its script handler may sleep while holding `World.Sync`, so queue an event for it (`SimWorld.Post`).
  Accounts meet through `World/SimWorld.Players.cs` (goto, group, `aggroMon`; Core test 126). Named mutexes, events and semaphores belong to the run and wait in virtual time (`Runtime/SimSync.cs`; `SimulationRunOptions.SharesNamedObjectsWithPc` only for runs that share real files on purpose); file times are
  virtual (`Runtime/RunSandbox.Times.cs`): a file dated after the run's start counts as one day old. One account must stay byte-identical.
  Accounts in one map and room number share a `SimRoom` (`World/SimRoom.cs`, `World/SimWorld.Rooms.cs`, Core test 125): monsters, fighters, attack chain, respawn, one drop roll per kill.
  Schedule what belongs to the room with `Room.Schedule`, never in an account's own queue.
- **Many runs share one process:** what a script changes process-wide (default culture, environment variables, options folder) must stay in its own run (`Runtime/SimHooks.ProcessState.cs`,
  Core test 116). Runs and reports use the invariant culture on every PC.
- **Time & calendar:** the virtual start is `scenario.startDate` (default 2026-01-01 12:00 UTC), or the PC clock when `startAtCurrentTime` (CLI `--start-date now`) is set — the only wall-clock read allowed to shape a run, done once in `Scenario.ResolveStartUtc` and printed in the report so the run can be reproduced. AQW server time is US
  Eastern (`AeCalendar.ToEastern`): dailies reset at 00:00, weeklies Friday 00:00, monthlies on the 1st. The AE calendar
  (`data\ae_calendar.json`) is only downloaded by `skuasim calendar-update`, and the AQW server list (`data\servers.json`,
  `Data/AqwServerList.cs`) only by `skuasim servers-update`, and the AQW Wiki class catalog (`data\aqw_classes.json`,
  `Data/AqwClassCatalog*.cs`, cache `data\aqw_wiki_cache\`) only by `skuasim classes-update`, and the wiki item facts (`data\aqw_items.json`, `Data/UsableItemWiki.cs`) only by `skuasim items-update` (robots.txt, 3 s spacing,
  ≤ 50 requests per run); simulations read the local files and never touch the network. The monsters' own rules (`data\monster_rules.json`) are only written by `skuasim monster-rules-update`, offline from the
  Collector's fight recordings; a run never reads the recordings, and a snapshot run reads the snapshot's rules or, without any, the embedded ones.
- **Data tiers:** scenario > collected data (`gamedata.json` + other testers' exports in `data\contrib\`, merged in
  memory in file-name order by `GameDataContributions`; `gamedata.json` is never rewritten by SkuaSim, + `QuestData.json`) > synthesized fallback.
  Anything invented must be reported with `Trace.Synthesize(key, description)` (shown in Violet in the UI).
  Never invent data for captured or scenario-defined maps.
- **Privacy:** the Collector must never persist account/player names, chat or IPs (`unm`/`uid`/
  `casterId`/`CharItemID`/`iQtyNow` are redacted; the username and the active quest list may be held in RAM only).
  Bank, friend, chat, login and house packets are never sampled. **Inventory (user decision 2026-12-10):** reading the
  inventory is allowed — which items are present is game data, not personal tracking — so item stats (ID, type,
  `iRng`/`iDPS`/`iLvl`/`iRty`…) of owned items may enter the item catalog; `CharItemID` and names stay redacted.
- **The Collector is passive:** it never sends packets to the server. Its only network access is the updater (`Updating/`, `SkuaSimCollectorPlugin.Updates.cs`): plain downloads from this project's GitHub releases, nothing sent. It installs only zips signed with the maintainer's key (`%USERPROFILE%\.skuasim\collector-release-key.pem`, never in the repo; losing or replacing it cuts installed Collectors off). A `collector-v<ver>` release needs the zip **and** its `.sig` (Collector test runner: `--sign-release <zip>`, afterwards `--check-release`). New data comes from packets the client
  already receives (e.g. `monsterDrops` only when another tool requests it).
- **Verify before parsing:** confirm real packet keys from `packet_schemas.json` samples (allowlist in
  `PacketSchemaSampler.ProtocolCommands`, plus the command census) before writing a parser, and build tests from
  those real anonymized samples, never from invented packets.
- **`gamedata.json` is versioned** (`GameDatabase.CurrentSchemaVersion`, now 12). A schema change needs a migration step in
  `Storage/GameDatabaseMigrations.cs` (chained by `MigrateToCurrent`); the store writes a dated backup first, and a
  migration only deletes provably wrong records. Quest-gated denominators come from `CreditedKillsByActiveQuestSet` (v4; legacy `KillsByActiveQuestSet`) (never sum
  per-quest counts: a kill made with several required quests active must count once).
  Drop rates are derived only in `DropRates.Recompute`; `EstimatedDropChance == null` means "unknown" and the
  simulator must never treat it as 0 %.
- Never modify the user's Skua scripts; SkuaSim only reads them.
- Everything (code, UI strings, logs, docs, tests) is in English. Working-tree files are LF (git `core.autocrlf` handles
  conversion); keep each file's existing line endings.

## Prior history

The project was built in Antigravity sessions; transcripts are under
`%USERPROFILE%\.gemini\antigravity\brain\<id>\.system_generated\logs\transcript.jsonl`
(the origin design, the main development and the OMNISCOPE planning conversations; IDs are kept locally, not in this repository).
