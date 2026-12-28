# Plan — SkuaSim

Rewritten 2026-12-25 around five capabilities and approved by the user the same day. The former plan, with every finding, decision and
number of the combat stage, is kept whole in [docs/PLAN_HISTORY.md](docs/PLAN_HISTORY.md) (references such as "PLAN §3.2 item 19" mean
that text). Mechanics findings: [docs/research/MECHANICS_RESEARCH.md](docs/research/MECHANICS_RESEARCH.md).

## 1. Objective
A **general simulator: what would happen in the game, in virtual time, for any script, character, class, gear, map or boss.** The questions
come later, also ones nobody has thought of yet; nothing is built for one question only. (User, 2026-12-25: script tests, run times, class
and composition choices were named as examples, not as a feature list.)

**How far to simulate:** everything that changes the outcome of a run. What changes nothing stays out. What is not known is shown as unknown.

**Fixed rule:** no code for one boss, map, class or item. There are general rules, and the game comes in as data.

It does not recreate AQW and uses none of its assets or servers: scripts reach the game only through the Skua API, so that API and a
lightweight world behind it are simulated.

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

**Data sources, in order:** scenario > collected data (`gamedata.json` + `data\contrib\` + `QuestData.json`) > synthesized fallback (always reported).

## 2. Where we are (2026-12-25)

| Capability | There | Missing |
|---|---|---|
| **Faithful** | Solo fights, quests, shops, bank, consumables, Skua's own waits | Several accounts together; effects between players; special attacks of monsters; measured effect of enhancements |
| **Broad** | 542 maps, 2,755 monsters, 113 classes with fight data | 1,040 of 2,751 monsters have attack data; 2,079 of 8,243 drops have no known chance; about half of the maps named in the scripts' fight calls (458 of 902) |
| **Free** | The scenario changes everything; `whatif` compares with and without an item | Vary anything, many times, in parallel |
| **Transparent** | Report of totals, warnings, deaths, quests | A timeline of the run, and where its time went |
| **Honest** | Every invented value is reported | How much it weighs in the result; comparison with real runs |

Accuracy to keep: `class-accuracy` single target 4 % median DPS error; farm with `--own-healing` 6.6 / 10.1 % KPM error (median / mean).

## 3. Stages

### Stage 1: full record of a run (transparent)
- A run can write a timeline file: hits, skills, auras, deaths, drops, map changes, quests, waits.
- The report says where the time went (fight, waiting for a respawn, map changes, Skua's waits, idle), per map, monster, item and quest.
- Every death and failure comes with the events that led to it.
- **Done when:** the times add up to the total, and recording never changes a result.

### Stage 2: experiments (free)
- An experiment file names the scenario, what varies (any field: class, gear, enhancement, level, script option, composition) and how many seeds.
- `skuasim experiment` runs it in parallel processes: success rate, typical, best and worst time, causes of failure.
- Too many combinations: change one part at a time, drop bad ones early, repeat good ones more. The table says how many were tested.
- Memory: a run loads the whole database today, about 1.4 GB. A format that loads only what is needed comes first.
- `whatif` uses it inside.
- **Done when:** the same experiment gives the same table with 1 and with 10 processes.

### Stage 3: records of the game and coverage (broad, honest)
- Every map, monster, class and item gets a record: what is known, from where, how often seen, what is missing.
- `skuasim coverage <script>` tells before a run what the script uses and which data is missing. A list ranks what to capture next by the
  number of scripts that need it.
- The raw packet archives already on disk are read again to fill the records of quests, drops, maps and shops (they hold no fights).
- Confidence in the report: how much of the time and result came from invented or rarely seen data.
- A run of all solo scripts, repeated after each stage: finished, stuck, error or missing data. What stops most scripts is fixed first.
- **Done when:** every result shows what it rests on, and the run of all scripts gives a number to follow.

### Stage 4: several accounts in one world (faithful)
- Design: [docs/ARMY_DESIGN.md](docs/ARMY_DESIGN.md) (shared clock, rooms apart from players, own luck per account, goto, party, sync files).
- **Done when:** one account gives exactly today's result, two army runs are identical, army scripts run to the end. Compared with the
  Relic of Chaos test.

### Stage 5: general effects and attacks (faithful)
- Any effect (damage, heal, aura, shield, stun, taunt, less healing) from anyone to anyone: player, ally, monster.
- A monster has a list of attacks as data: when (time, order, health, phase, message), at whom, with which effect, how it is avoided.
- The cues scripts listen to (messages, animations, zones) come at the right moment. The Escherion rule is data since 2026-12-28.
- Collector: keeps whole fights as redacted packet recordings (attack, cue, target, aura, health in order), read by the simulator's own reader.
  Recording first, meaning later: a rule found later can be read from old fights. No change to the `gamedata.json` schema is needed for it.
  **This part starts early**, so that data comes in while the user plays.
- Known limit: the Ultra bosses were captured in very few fights (Ultra Nulgath: 3 attacks). They have to be fought again with the new Collector.
- **Done when:** the UltrasLW scripts run without code for any boss, and the compositions proven in the game also win here.

### Stage 6: measured gear and enhancements (faithful)
- Classes were measured with one fixed weapon; the rest is computed, and the extra damage of several enhancements is a wiki estimate.
- A short measurement in the game, a few classes with changed enhancements, corrects the general formulas. A part of it stays hidden as a check.
- **Done when:** the order between enhancements is right in the hidden part.

### Stage 7: comparison with the real game (honest)
- A reader compares a real run (Skua and Collector logs) with the simulated one: time, kills, deaths, drops, order of steps.
- Differences are listed by cause; the measured errors feed the confidence.
- **Done when:** there is a measured error for whole scripts, not only for farm rooms.

### Stage 8: use and release
Screens for experiments, timeline and army; package for other people (release checklist: history, old §6); official Skua compatibility.

## 4. Order
1 → 2 → 3 give results with today's data. 4 → 5 open army and bosses. 6 and 7 need the user in the game and run beside the others.

Out of the plan: perfecting each class's DPS (only if stage 7 shows that it changes results), and code for single bosses.

## 5. Status

| Stage | State |
|---|---|
| Before 1: consumables, run isolation | Done 2026-12-25 (Core tests 115, 116) |
| Before 1: Skua's waits, wiki item data | Done 2026-12-25 (Core tests 117, 118) |
| 1 | Done 2026-12-25 (Core test 119) |
| 5, Collector part | Built 2026-12-25 (Collector 1.18.0, Collector test 47): fight recordings; 581 fights recorded live on 2026-12-25, all readable, no names. 1.18.1 (installed 2026-12-25, test 48) follows a slot whose monster changes kind (`spcs`) and keeps the quests of a drop that Skua's event told first (test 49) |
| 2 | Done 2026-12-25 (Core tests 120, 121) |
| 3 | Done 2026-12-25 (Core tests 122, 123); results below |
| 4 | A1 done 2026-12-26 (Core test 124: 1-20 accounts on one clock, separate rooms); A2 done 2026-12-26 (Core test 125: shared rooms, rules from packets in docs/ROOM_RULES.md; one account byte-identical); A3 done 2026-12-26 (Core test 126: goto, party, `aggroMon` packets, virtual file times, mutexes of the run, Butler). `ArmyLeveling` and `ArmySpiritOrbs` (planted map) end with 2 and 4 accounts, `ArmyFarmVoidAuras` with 2; with 4 one account is left behind by a race in the script. Hydra and Escherion against the game: docs/ARMY_DESIGN.md |
| 5, monsters on players | Done 2026-12-26 (Core test 127): stat changes, stuns and crits that heal, read from the collected data by one rule (178 pairs of monster and aura). Open: what the unknown effects do (wiki: Skill Locked, Noxious Decay, Curse of Blades, Kathool's Gaze first), monsters that take turns with several effects on one clock (Chaos Lord You casts too rarely here), changes seen in only a part of the sightings (applied in full now), what monsters do for themselves: next line |
| 5, effects between players | Done 2026-12-27 (Core test 128): buffs, heals and debuffs of one account count for the others, one rule for every class. Open: heals over time and mana for allies, stuns and less crit chance on monsters, Escherion with 4 accounts (208-213 kills against 190-191; 85 % of the time is the respawn, so the DoT change did not move it) |
| DoT over time | Done 2026-12-27 (Core test 129): in sampler phases with kills every landed hit leaves ticks that end with the monster. Farm 6.6 / 9.7 %, hard 14.3 / 22.3 %; Escherion alone 101-103 (game 88-107), Hydra with 6 accounts 130-131 (game 118-124). Looked at 2026-12-28 and left: 193 instead of 185 of 454 farm rooms are too fast, but only rooms that crossed the real pace by 1-6 % (one 17 %); more than 10 % too fast are 51 before and after. Scion of Flames (7.7 to 9.4 %) is one room: in trygve its skill 4 hits 1.61 monsters in the game (28 uses) and 2.20 here; the room is right for the other classes |
| 5, what monsters do for themselves | Done 2026-12-28 (Core test 130): `skuasim monster-rules-update` reads shields, invulnerability, returned damage and protection by another monster from the fight recordings (1,850 fights) into `data/monster_rules.json`. 10 rules with an effect; 6 of them (Gramiel, Grace Crystal, King Drago) rest on one fight. Open: 51 auras without a proven effect, Regeneration of Flame of Rubedo (heals about 1,611 every 2 s, its start was not seen), whether Bowmaster Algie and Attack Drone protect alone, the messages of the casts for scripts |
| Rest of 5, 6, 7, 8 | Planned |

First run of all scripts (2026-12-25, one level 100 free character, 120 virtual minutes at most): 1,871 of 2,013 files run, the rest are libraries without a start or need
several accounts. 67 % finish, 22 % still work at the limit, 5 % lack data, 5 % get stuck, 1 % do not compile or fail. 617 of the 1,258 that finish have confidence
"low" (more than a quarter of some part of the result is invented), and finishing does not mean the script did all it should: some stop themselves (missing item, season, member only).
The old packet archives add practically nothing to the database, so there is no command to read them again.
Capture first: how Second Speaker (`streamwar`) hits; 78 scripts stop there because its invented damage kills the character again and again.
General mechanics still missing: items and quests given on entering a cell, fishing, map items without an active quest.

Repair of `gamedata.json` still to do, in one migration, once every client runs Collector 1.18.1:
- `chaoswar`: MonIDs 1193/1194 and 1195/1196 hold mixed counts.
- 500 drops of quest items lack the quest mark. Mark only the 357 whose quest came from a packet, that no map item gives, that the monster's
  official list does not contradict, and whose drops do not exceed the kills with the quest active. For 270 of the 414 records with a packet origin,
  that origin is known only by comparison with the backup from before the v2 migration (`gamedata.pre-v2-manual-20261120-173107.json`): build a fixed list from it.
  Leave the other 143 alone: being in a quest's requirements is no proof ("Evolution of Awe" drops without its quest).

Open points kept from before: a second elixir or tonic adds up today, and no wiki page tells whether it replaces the first; Skua's join fails
in 92 of 209 logged joins on this PC, about 10 s each, and the simulator does not imitate that on its own; the relogin default differs from Skua
(`AutoRelogin` on); what death, relog and map change do to consumable auras is not confirmed.

## 6. Risks
- Rare attacks nobody recorded are not simulated; the record shows the gap.
- Separating room and player touches about 12,000 lines; done in parts, each compared with today's results.
- A search can miss a good composition.

## 7. Standing decisions
1. Compatible with both VibeSkua and official Skua (`Skua.Core.*` resolved at runtime). Existing scripts are never modified.
2. Everything in English.
3. Determinism: default seed 42; a seed only chooses the luck of the rolls (user, 2026-11-22).
4. The Collector stays passive; active requests only come from separate, opt-in Skua scripts.
5. Mechanics are measured or cited, never invented: AQW Wiki for rules (no online wiki fetch around runs, user
   2026-11-28; no wiki weapon importer, user 2026-12-10), packets and the client code for numbers.
6. Drops: one roll per kill, shared by every participant (user rule; under test, §3.2 item 2).
7. Boosts add up: best gear bonus of the type + consumable + server boost (user, 2026-11-21).
8. The order of work is §4 (user, 2026-12-25); it replaces the order of 2026-12-10.
