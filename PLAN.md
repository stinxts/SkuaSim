# Plan — Offline Test Environment for Skua Scripts ("SkuaSim")

Reorganized 2026-12-11. This file is the live roadmap: status, the current stage, what comes next and the open
decisions. The full record of finished work (verified packet facts, every user decision with its reason, design
notes) is in [docs/PLAN_HISTORY.md](docs/PLAN_HISTORY.md); mechanics findings are in
[docs/research/MECHANICS_RESEARCH.md](docs/research/MECHANICS_RESEARCH.md).

## 1. Objective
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

## 2. Status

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

## 3. Current stage — one-client combat fidelity (class remodeling)

**Goal (user):** one client plays like AQW itself, for every class that exists in AQW, with each class's real skill
mechanics — never one example or an average DPS. Only then does Phase 4 start.

**Method:** wiki catalog → mechanics spec per class → collector verification → simulator. Source confidence per number:
packet > official Design Notes > wiki > community guide > user statement. An unknown magnitude stays unknown (reported
with `Trace.Synthesize`, never 0 and never a number made from a tier word like "heavy").

### 3.1 Done so far (details in PLAN_HISTORY.md)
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

### 3.2 Next stage tasks (approved by the user 2026-12-11; research tasks merged with the pending tracks)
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

### 3.3 Open questions of this stage
- Mana: HPREL formula; the +2 step (party aura?); whether a missed cast costs mana (waits for a `ct_self_cast_avoided` sample). Needs the solo session.
- DoTs: do they crit, how stacks scale a tick, and avoiding counting DoT damage twice (spec ticks are subtracted from the measured share, user decision).
- Skua rotation: what counts as an "invalid mode"; WaitForCooldown mode and `ResetComboOnTargetChange` not modeled.
- Haste "first source only" and other party-aura stacking wait for captured values.

### 3.4 Code-health fixes from the graphify graph (2026-12-11; item 1 done)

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

## 4. Data and collection backlog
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

## 5. Phase 4 — Multi-client (Army), live loadouts, consumables, boss/aura scripts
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

## 6. Phase 6 — Replay, OMNISCOPE, public release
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

## 7. Standing decisions
1. Compatible with both VibeSkua and official Skua (`Skua.Core.*` resolved at runtime). Existing scripts are never modified.
2. Everything in English.
3. Determinism: default seed 42; a seed only chooses the luck of the rolls (user, 2026-11-22).
4. The Collector stays passive; active requests only come from separate, opt-in Skua scripts.
5. Mechanics are measured or cited, never invented: AQW Wiki for rules (no online wiki fetch around runs, user
   2026-11-28; no wiki weapon importer, user 2026-12-10), packets and the client code for numbers.
6. Drops: one roll per kill, shared by every participant (user rule; under test, §3.2 item 2).
7. Boosts add up: best gear bonus of the type + consumable + server boost (user, 2026-11-21).
8. Order: the one-client combat fidelity stage comes before Phase 4 (user, 2026-12-10).
