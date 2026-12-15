# Stage prompt: class sampler v5, rewritten from scratch

Model: Opus 5.5 (or Fable 5.2), effort medium. Why: the sampler feeds the data that will later calibrate the simulator's
class damage, and v4 broke in the real game twice; this needs judgment, not only typing.

## 1. Goal (the user's words, 2026-12-15)

"Delete this horrible, broken sampler and write a decent one from zero, that respects the rules we set: the phases,
several accounts running the script without stepping on each other with the same class, fixed / medium / high damage
range weapons, 3 minutes per phase, better reading and tests according to the available rotations, NO boost of any kind:
if the account wears boosted items it takes them off and wears another item in that slot for the time being, and when the
script ends it puts back the gear it was wearing before."

PLAN.md §3.2 item 16. You replace `tools/skua/SkuaSim_ClassSample.cs` (v4, 2,289 lines) with a new, much smaller
v5. Read v4 only to learn which Skua/CoreBots calls work; do not copy its structure, its legacy /classhall flow, its
`SKUASIM_CLASSSAMPLE_LEGACY` switch or its old options.

## 2. What went wrong in v4 (real logs, read them)

- `C:\Users\lucas\AppData\Roaming\VibeSkua\Logs_2026-12-15_15-44-28_cb35e2b4552c48b5bcddab351129b22d\` and
  `...\Logs_2026-12-15_17-10-39_7e2d99fd51e94fb0b54112a3802affb8\` (`SkuaSim_ClassSample-P1..P7.txt`, 7 clients, read only).
- Clients that logged in inside their **house** could not wear any weapon ("could not wear X" for every candidate). Each
  try took ~18 s; after 300 s without activity the VibeSkua/Butler **watchdog** ran "Tier 2 rescue (Reloading Map house)"
  and later "Tier 3 recovery (Script Restart)", so those clients sat in the house forever.
- `Core.Equip` is followed by an immediate inventory check (equip is asynchronous); CoreBots' `_Equip` already retries
  5 times with 1.5 s sleeps (`%APPDATA%\VibeSkua\Scripts\CoreBots.cs` ~8793-8880).
- "Start over" with all clients started together: the first reset, the others printed "not done". v4 added a 15-min
  marker; keep that behaviour but write it simply.
- The bank scan treated "Lore Scroll" items as weapons; weapons with iRng 0 that are cosmetic (e.g. "White Calligraphy
  Pen & Scroll", "Bird of Coeurs Snowboard") were chosen and could not be worn.
- The clients that started correctly ran all three targets fine: Ultra Alteon kills weak classes in 25-80 s (expected).

## 3. Decisions already taken (do not reopen)

- **Accounts:** all free (non-member), level 100. Member-only classes are skipped with a log line.
- **No boosts, anywhere:** targets are not chosen for boosts; gear with a combat boost is not worn during the run.
  A combat boost = any `Meta` "key:number" whose key is not gold/rep/cp/exp/chance (real values look like `dmgAll:1.30`,
  `Undead:1.20`, `Chaos:1.15,gold:1.30`; v4 `HasCombatBoost` has the right parser, ~line 1147).
- **Gear swap and restore:** at start, remember everything worn (class, weapon, armor, helm, cape, pet, and any other
  equipped slot). For each slot whose worn item has a combat boost, wear an owned item of the same slot without one (not
  temp, not house, not member-only on a free account); if none exists, keep it and log the slot. The weapon slot is set by
  the weapon tests (below). At the end, on stop (`Bot.Events.ScriptStopping`) and on an exception, put every slot back
  exactly as it was, then the original class. Items taken out of the bank go back to the bank. Test this.
- **Weapon tests, in this order, results stored apart:** fixed = the owned weapon with the lowest `iRng`, at most 5;
  medium = `iRng` 20-60, nearest 35; high = the highest `iRng`, at least 80. Only real weapons (`ItemGroup == "Weapon"`,
  weapon categories, never "Lore Scroll"/cosmetic items that cannot be worn); prefer unboosted; inventory and bank.
  A test with no weapon that can be worn is skipped with one log line; the others still run.
- **Phases per class per weapon test, 3 minutes each (option, default 3):**
  1. Solo: /classhall cell r4 pad Left, Testing Dummy, solo rotation. A class with a bonus vs Dragonkin uses Chaos Lord
     Alteon instead: /swordhavenfalls cell r10 pad Left, MonMapID 1.
  2. Farm: /icestormunder cell r2 pad Top, the 15 Frost Spirits (MonMapIDs 1-15), farm rotation.
  3. Hard boss: ULTRA Alteon, /alteonbattle cell Enter pad Spawn, MonMapID 1 (Human). A class with a bonus vs Human (and
     not vs Undead) uses ULTRA Sepulchure, /sepulchurebattle cell Enter pad Spawn, MonMapID 1 (Undead). Bonus vs Undead
     or both: Ultra Alteon. Dying is expected: the phase ends at the first death and records the time.
  Plus once per class, in the fixed-weapon test only: HP and mana return (5 short steps: auto attack only, in combat
  without attacking, idle, resting, resting with Skua's RestPackets on; RestPackets restored at the end).
  About 30 min per class (10 phases). The class's race bonus comes from the class item's `Description`
  ("Deals bonus damage to Undead monsters"); if empty, no bonus.
- **Rotations ("de acordo com as rotações disponíveis"):** read the class's modes from Skua's real files
  (`%APPDATA%\VibeSkua\AdvancedSkills.json` and `UserAdvancedSkills.json`, the same ones SkuaSim reads in
  `src/SkuaSim.Core/World/SkillRotation.cs`). Solo and hard phases use the class's Base mode (or its first listed mode),
  farm uses Farm if it exists, else Base. Equip and start the rotation through CoreBots as every real script does
  (`Core.SoloClass/FarmClass = name; Core.EquipClass(ClassType.Solo/Farm)`; see v4 ~line 674). Log the mode used. Do
  not add per-mode phases (user decision 2026-12-14).
- **Private rooms:** every phase in a private room `map-<random 6 digits>`; if another player is in the room, move to a
  new one. Gear and weapon changes only happen in a private /classhall room (never in a house or in a boss cell).
- **No long idle:** no step may stand still more than ~60 s (watchdogs restart scripts at 300 s). Waiting loops are
  bounded and logged.
- **Several clients on one PC:** one shared progress file (`%APPDATA%\VibeSkua\SkuaSim\class_sample_progress.json`),
  read-merge-write under a lock, never lose another client's write. A client claims one class (class|rank|weapon test)
  at a time; two clients never run the same class at the same time; a claim whose client stops expires (~5 min without a
  heartbeat). A class finished by one account at the same rank is skipped by the others unless "Repeat classes other
  accounts already did" is on. "Start over" resets once for the group (marker < 15 min: join, don't reset again).
- **Privacy:** no account or character name in any file; accounts are told apart by a code from a random local key
  (`%LOCALAPPDATA%\SkuaSim\class_sample.key`), as in v4.
- **AutoEnhance:** keep CoreAdvanced's `SmartEnhance` per class (option, on by default), stop when gold < 300,000.
- **Options (only these):** Minutes per phase, Solo phase, Farm phase, Hard phase, HP/mana return, Use bank weapons,
  Unboosted gear (on), Enhance for each class, Repeat classes other accounts already did, Start over, Progress file.
  `OptionsStorage = "SkuaSimClassSample5"`. `Version = "5"`.
- **Collector:** no change expected. `CapturedBenchRoom.BenchMaps` already holds classhall, swordhavenfalls,
  icestormunder, alteonbattle, sepulchurebattle; rooms are keyed `map|cell|MonID|w<weaponId>`, and the Collector reads the
  worn weapon in a 2 s window, so wait 3 s after a weapon change before fighting.
- **Do not touch** the simulator's damage calculation, PLAN.md, CONTEXT.md, the Collector version, the dist zip, or
  anything in the user's Skua/VibeSkua folders (the director installs).

## 4. Facts already checked

- Target MonMapIDs come from `data\gamedata.json` (all 1 in swordhavenfalls/alteonbattle/sepulchurebattle; 1-15 in
  icestormunder r2). Not walked in game yet: the user will check the five screens.
- No class has a bonus vs both Human and Undead (catalog search).
- The Core test suite takes ~8 min alone; never run two test runs at once.

## 5. Tests (Core tests, `tests/SkuaSim.Core.Tests`)

Delete the v4 sampler tests (29, 39, 39b and the sampler parts of 48 in `ClassSampleSharingTests.cs`) and the helper
`ClassSampleScenario` flags they need; write new numbered tests for v5. Keep the shared-file test's real multi-process
part (3 processes writing at once). Each test runs the real script in the simulator; `SKUASIM_CORE_ONLY=sampler` must
run all of them. Cover at least:

1. Full run of one account with 3 classes: 3 weapon tests x (solo, farm, hard) + regen once; phase records carry tier,
   weapon ID, iRng, target, mode used, time, deaths; resume skips everything done.
2. Weapon choice: fixed/medium/high by iRng from inventory and bank; Lore Scroll and non-wearable items never chosen; a
   missing range skips only that test; bank weapons go back to the bank.
3. Starting inside a house (or any map other than /classhall): the weapon and gear are changed only after joining a
   private /classhall room. If the simulator equips instantly in a house too, (no change under src/: check the trace order only) so
   the test fails on v4's behaviour.
4. Boosted gear: an account wearing a `dmgAll` weapon, a race-boost helm and a cape with `gold:` only: the helm is
   swapped for an unboosted one, the gold cape stays; after the run (and after a stop in the middle) every slot and the
   class are back as before.
5. Race bonus targets: no bonus (Testing Dummy, Ultra Alteon), Dragonkin + Human (Chaos Lord Alteon, Ultra Sepulchure),
   Human + Undead (Ultra Alteon); unreachable target logged and skipped.
6. Rotations: a class with Base and Farm modes uses Farm on the farm phase; a class with only Base uses Base everywhere.
7. Several clients: two clients never hold the same class at the same time; an abandoned claim expires; Start over
   with all clients started together resets once.
8. Privacy: no account/character name in the progress file, its backups or the key.
9. No step idles more than 60 s of virtual time (check the trace).

Also: `dotnet build SkuaSim.slnx` 0 warnings / 0 errors; `dotnet run --project tests\SkuaSim.Collector.Tests` green;
`SKUASIM_CORE_ONLY=sampler` green. Run tests in the foreground, one run at a time, kill your own leftovers before the
report. Do not run the whole Core suite (the director does).

## 6. Docs

Rewrite the class-sampler part of `docs/COLLECTOR_TESTERS.md` (the zip's README) for v5: what it does, the 3 weapon
tests, the phases, ~30 min per class, gear swap and restore, several clients, Start over, privacy. Plain English.

## 7. Delivery

Local commit on your worktree branch; one stage report in the DEV_TEAM.md format, in Portuguese: what was done, test
results, what is still unverified in the real game. Never push, merge, install or release. Stop at the token limit
and say so.
