# When the player leaves combat (PLAN §3.2 item 13)

MoonLord, 2026-12-12. Question: what sets the player's `intState` to 2 (in combat) and back to 1. Until now the simulator
held the player in combat for 2 s after every hit, with no source; the regeneration data contradicted it
([2026-12-12_regen.md](2026-12-12_regen.md) §6, side finding).

Sources: `packet_schemas.json` and `gamedata.json` (copies of 2026-12-12 15:16), `class_sample_progress.json` (sampler v3,
a real run), the decompiled client (`Game4000r10.swf`), Skua.Core and `CoreBots.cs`.

## Rule

The player is in combat **while a living monster has aggro on him**.

| Event | What happens | Evidence | Confidence |
|---|---|---|---|
| First own action on a monster | In combat in the same packet, player and monster both `intState` 2 | 4 of 4 `ct` samples with an own cast and a monster state (`ct_aura_monster` 0, 2, 4, 6) | packet, high |
| A dodged action | Counts too: in `ct_self_cast_avoided` 12 three monsters die, the player only missed the fourth (`dodge`), and he stays at 2 while an ally goes to 1 | 1 sample | packet, medium |
| The last monster dies | **Out of combat in the same packet**, no delay | 8 distinct `ct` samples in 4 maps: the dead monster lists the player in `targets` and the player's `intState` is 1 | packet, high |
| A monster dies, another still fights | No state change | 14 samples with no own state. 8 of them show another living monster in the packet; the rest are army farm rooms or show nothing else | packet, medium |
| Cancelling the target | Nothing. `World.setTarget(null)` / `cancelTarget` / `cancelAutoAttack` are local, no packet is sent | Client code. Real run, Alpha DOOMmega: 36 s in combat with no target and **0 new attacks**, still being hit (HP 2162 → 1913) | client code + real run, high |
| Moving to another cell or map | Combat ends | The sampler flees from living monsters and sees "out of combat"; 7 such flights in 2 classes (a monster may have died in some of them, the data does not say) | real run, medium-high for the fact |
| Jumping to the own cell | Combat ends | `moveToCell` always sends its packet; Skua's `Combat.Exit` and CoreBots' `JumpWait` rely on it | client code + community, medium |
| The client on any `moveToCell` | Stops the auto attack and drops the target (`exitCell` → `exitCombat`, `setTarget(null)`) | `World.as` 2887, 2340 | client code, high |

The server also sends the state alone (`uotls` with only `intState`, 10,204 times for the own player): exits and entries
that come with no cast or kill, such as a move.

## Not settled

- **The delay after a move.** In the 7 flights above the sampler's rest request, which it sends only after reading "out of
  combat", went out 0.96-2.1 s after the last own cast. That time includes stopping the skills, the jump and a 250 ms
  poll, so the delay is at most about 1 s. CoreBots waits 1.6 s by default (`ExitCombatDelay`). The simulator uses no
  delay and reports it (`combat-exit-delay`).
- **"You cannot do that too soon after combat."** (367 warnings, before `equipItem` 188, `moveToCell` 71, `restRequest` 70)
  is another server lock that outlasts the combat state. Its length is unknown; it is not simulated.
- Whether a DoT tick on a monster left behind starts the fight again: settled by the next point, the DoT is gone.
- *Settled (user, 2026-12-14):* when the player leaves the combat, alive or dead, and nobody else fights the monster, it is back at
  full HP at once and loses every aura and DoT. Simulated.
- Whether a skill on an ally who is fighting starts combat (`ct_party_buff` shows state 2, but the player may already have
  been fighting).

**What would settle the delay (Collector):** for each own `intState` change to 1, the ms since the own `moveToCell` /
`mtcid` request, and whether the packet held a monster death with the player in `targets`. A histogram per cause is
enough; no names. The same record with the time from the change to the next "too soon after combat" warning would bound
that lock.

## Simulator

`SimWorld.Aggro.cs` (Core test 49). `InCombat` is the one state that rest, regeneration, `Wait.ForCombatExit`, the
player's `State` and the report read; equipping and banking are not blocked in combat by the simulator. Every monster with
aggro now attacks in its own chain, also when it is no longer the target. Aggressive monsters (`bRed`) and Skua's
`AggroMonsters` / `AggroAllMonsters` options are still not modelled.

Effect, same seed and data, regeneration ticks (1,009 ms) with the player alive and out of combat:

| Run | Deaths | Virtual time | Ticks out of combat | HP gains |
|---|---|---|---|---|
| Lair, farmerjoe_lv1_mage | 35 → 35 | 01:01:43 → 01:02:43 | 31 → 71 | 10 → 19 |
| Lair, leveling_lv1_maxxp | 9 → 8 | 27:34 → 27:38 | 33 → 72 | 10 → 18 |
| SandseaREP, first 50 min | 0 → 0 | same | 145 → 1,892 of 2,974 | 73 → 251 |

A farm of quick kills now spends most of its time out of combat. Lair barely changes because one fight there lasts 30-60 s
and the deaths happen inside the fights.
