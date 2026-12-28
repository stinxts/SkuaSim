# Army (multi-client) design — stage 4 of PLAN.md, approved with the plan on 2026-12-25

Goal: run one army script on 2 to 20 simulated accounts at once, with the same result for the same script, scenario and seed.
A run with one account must stay exactly as it is today.

## What real army scripts need (read in VibeSkua's `Scripts\Army` and `Scripts\Ultras`)
- The players' names come from script options (`player1`..`player20`, `CoreArmyLite.Players`).
- Meeting: `WaitForParty` joins a map and looks at `Bot.Map.PlayerNames` once a second; after 30 s it starts `Butler` for a missing player.
- Messages between clients are files: logs in the Skua options folder (`ArmyLogging`), and `*.sync` files (`WaitForArmy`, `ResolveSyncPath`).
- Goto, party and aggro go out as raw packets (`gp`, `aggroMon`, `cmd ... goto`).

## Design

### 1. One clock, one script at a time
All accounts share one `SimClock`. Each account's script thread takes its turn like today's background flows (`SimClock.Flows.cs`):
it runs until it sleeps, then the earliest wake-up goes next, ties in account order. No two scripts ever run at the same moment, so
results repeat. The cost: 20 accounts take about 20 times the real time of one.

### 2. One world per account, shared rooms
`SimWorld` (about 12,000 lines) keeps one player. What accounts share moves into a room object: map name, room number, monsters, their
HP, aggro, auras, respawn, and who is there. Two accounts in the same map and room number get the same object.
Rejected: one `SimWorld` with many players. It would touch nearly every line and put the single-account results at risk.

### 3. Rules of a shared room
Facts with their evidence: [ROOM_RULES.md](ROOM_RULES.md).
- Every account that fought the monster gets the kill and the full gold, XP and rep; the drop is rolled once per kill for the whole room, then each
  account is checked (quest active, already owned, full stack). `lightguardwar` rolls per player: reported, not modelled.
- One attack chain per monster, at the same pace for any number of players. A single-target attack picks one fighter at random each time;
  an area attack hits all fighters, the lowest HP first. While `Focus` (taunt) is on the monster, everything goes to its caster.
- When the last fighter leaves combat, the monster is back at full HP. Monster HP does not depend on the number of players.
- Rooms have the captured player limit; a full room refuses the join with the server's text, the player stays.
- Assumed and said in the report until a recording shows it: a player who died or left the cell before the kill gets nothing; a player who only
  stands in the cell is neither paid nor attacked; an area attack has no target limit; `aggroMon` works for the monsters it names in any cell.
- Effects between players (stage 5, `Data/GameDataCatalog.SharedAuras.cs`, `World/SimWorld.PlayerEffects.cs`, Core test 128), one rule for every class:
  - A buff for allies reaches the living players in the caster's cell, up to the skill's captured target count. Which aura and how often come from the packets of the casts, what it does from the
    packets of those who got it, else from the skill's text. It counts for them like a consumable; the same aura from two players counts once (proven for auras on players).
  - A debuff on a monster counts for everybody who fights it, never twice for its caster. Packets carry no stats of a monster, so its size is read from texts:
    "Defense -10 %" per stack = 10 % more damage taken per stack. Supported by packets, not proven: with the same sampler weapon ArchPaladin's average auto attack is 473 and 479 without an aura on the
    monster (icestormunder, trygve), 508 and 513 with `Commandment` in short fights, 725 in the long solo fight with `Broken Seal`; StoneCrusher's 202 without, 211 with `Bruised`, 299 in the long fight.
    Rooms and monsters differ and the data does not tell the stacks. Its hits stay "weak" in the confidence.
  - The game adds damage bonuses (`$cao` 1.2 > 1.4), so one from an ally, a potion or a monster is added to the class's captured own `$cao`: x (own + bonus) / own. A captured stat snapshot is simply the last
    packet with that gear, so some hold timed auras; the most common value without the gear's part is taken, which matches the passives in the class texts. Timed damage buffs of the class are therefore not in
    it (an ally's bonus is a little too strong while one runs). `$cmo` also holds the attributes' part, so the class's own magical bonus is not known apart: magical and physical bonuses keep the old rule.
    Without a captured `$cao` the bonus counts in full (the report says so for allies).
  - A captured heal of a friendly skill heals each player it reaches. Heals over time for allies, stuns and less crit chance of a monster have no usable source: reported, not simulated.

### 4. Random numbers
Each account has its own streams, seeded from seed + account number + domain. Account 1 uses today's seeds. A room has its own drop
and monster streams, so what one account does outside the room does not change the luck inside it.

### 5. Files and script state
- The accounts of a run share one private options folder and one overlay (as clients on one PC do); each has its own CBO file.
- Each account loads its own copy of the script, so static fields are not shared. `IScriptInterface.Instance` is switched with the turn.

### 6. Scenario, CLI and UI
- `accounts[]`: name, class, gear, inventory, quests, options, CBO, optional start delay. Missing fields come from the main player.
- `player1`..`player20` are filled in from the accounts unless the scenario sets them.
- Report: one summary for the army (kills per minute of the room, items in total) and one short section per account.
- UI: an Army Overview tab, last.

## Stages
| Stage | Content | Done when |
|---|---|---|
| A1 | Shared clock, turns, per-account streams, files and script copies; 2 accounts in separate rooms | one account byte-identical to today; two runs with 2 accounts identical |
| A2 | Shared rooms: monsters, aggro, kill credit, one drop roll, room limit, player lists | 2 to 7 accounts in one room; compared with the Relic test |
| A3 | Goto, party, aggro packets, sync files, Butler | real scripts run to the end: `ArmyLeveling`, `ArmySpiritOrbs`, `ArmyFarmVoidAuras` |
| A4 | Scenario editor, Army Overview, up to 20 accounts | a 20-account run finishes, its real time is written down |

Check against reality: the Relic of Chaos army test (7 clients, rooms of 3, 4 and 6, three rounds). It is the only real army data. It is
used to check the result, not to calibrate it, and solo data stays free of it.

### A2 against the Relic test (2026-12-26, not calibrated)

Kills in 10 minutes. The first comparison was wrong: its script attacked every 200 ms, the staff first, while the real test looks every 500 ms and chooses
as `CoreBots.KillEscherion` does. "Same loop" uses the real choice, the same `EquipClass` with skills in Base mode, and `AggroMonsters` only at Escherion.

| Room | Real | First script | Same loop |
|---|---|---|---|
| Hydra, 6 accounts | 118-124 | 94-97 | 97-99 (three seeds) |
| Escherion, 4 accounts | 190-191 (rounds 1 and 2) | 273-275 | 207-211 (two seeds) |
| Escherion, 1 account (Dragon of Time) | 88-107 | 203-205 | 135-136 |

- Hydra was about 19 % slow with the real loop because effects between players were missing. With them (2026-12-27, not calibrated) it is about 30 % fast: 158-160 kills
  against 98 before (seeds 42, 1, 2) and 118-124 in the game. Seed 42 without one of them: 124 without StoneCrusher's `Resonance` (haste and crit +30 points, seen in packets), 139 without ArchPaladin's
  debuffs (`Commandment`, `Eminent`, `Divine`, the seals), 152 without `Shielded`, `Hymn of Light` and `Magnitude Mana`; only buffs 133, only debuffs 123. What makes the real group slower is open. The
  Dragon of Time alone is too fast at Escherion as well (table), and four of the six are of that class.
- Part of both was the DoT: where monsters die, the class's average DoT damage came with every hit at once. Since 2026-12-27 every hit leaves ticks that end with the monster
  (`MeasuredClassDamage.HitDot`, Core test 129), sized by the solo sampler data only. Hydra 131 / 130 / 130 (seeds 42, 1, 2; 158 / 157 / 158 without it), Escherion alone 103 / 101 / 101 (seeds 1, 2, 3; 136 / 135 / 133),
  against 118-124 and 88-107 in the game. Escherion with 4 accounts is unchanged (210 / 208 / 213, seeds 1, 2, 3; 190-191 in the game): 85 % of its time is the respawn.
- Escherion casts `Inverted` on the player (4 s, about every 22 s, seen 1,027 times): crit chance +0.25, crit multiplier -3.0, so for most classes a crit
  heals him. Wiki and captured `StatChanges` agree. Simulated since 2026-12-26 (Core test 127).
- It does not explain the difference: fights of 4-9 s end before the first cast, in the game too (18,741 deaths, 26 casts on the collectors' characters). Kills are the same with
  it (solo 136 / 135, four accounts 207 / 211). The cause is open.
- Credit in the room of 4 is still uneven (207 / 187 / 167 / 115; in the game practically all get every kill).

### A3 with real scripts (2026-12-26)

Small goals, ArchPaladin and Blaze Binder; virtual time to the end, and real time with about 20 s of compiling.

| Script | 2 accounts | 4 accounts |
|---|---|---|
| `ArmyLeveling` (level 99 to 100) | completed, 26:02 (81 s) | completed, 15:42 (82 s) |
| `ArmySpiritOrbs` (100 orbs, `/necroproject` planted) | completed, 1:58 (37 s) | completed, 1:20 (36 s) |
| `ArmyFarmVoidAuras` (90 of 100 essences each, Evil rank 10) | completed, 15:02 (34 s) | three completed, the fourth stalled (41 s) |

- `ArmySpiritOrbs` stands still without a planted map because `/necroproject` was never captured: its monsters are invented and drop nothing.
- The stall is a race in the script. Who turns in first asks for the others before they have reported their Void Auras, goes back to the first
  essence, and the others end within 2 s. From then on it waits for an army that is gone.
- Files, mutexes and `Butler` belong to the run; what the client's list `Bot.Map.PlayerNames` holds is lower case (World.as `manageAreaUser`), and Butler relies on it.

## Risks
- The room split (A2) touches combat. `class-accuracy` single and farm must stay byte-identical after every stage.
- A script that blocks outside the simulator falls back to the reported 2 s detach, as today; that run is then not repeatable.
- Army kills will be off where a class strongly buffs others, until the boss script stage.
