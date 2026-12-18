# Relic of Chaos army test

`tools/skua/SkuaSim_RelicOfChaos.cs` measures in practice which Nation farm gives the most **Relic of Chaos**, the item of quest 2857
"Supplies to Spin The Wheel of Chance". It is a standalone Skua script (it only calls CoreBots) meant for 1 to 7 clients on one PC.
It is not installed by the repository: install it in `%APPDATA%\VibeSkua\Scripts\SkuaSim\`, next to `SkuaSim_ClassSample.cs` (done by the maintainer, not by the repository).

## What it does

Four phases, each `MinutesPerPhase` long (default 10), all clients starting each phase at the same moment:

1. **Hydra**: `/hydrachallenge`, cell h90, the Hydra Head 90. Class composition: **Farm**.
2. **Ultra Alteon**: `/ultraalteon`, cell r10. Composition: **Boss**.
3. **Escherion**: `/escherion`, cell Boss (the Staff of Inversion first, as CoreBots does). Composition: **Boss**.
4. **Tainted Elemental** (option): `/evilmarsh`, cell End. Every player is **alone in a private room of its own**. Composition: **Boss** (seat 0 of a room of 1).

The boss farms use rooms of at most 6 players (option `RoomCap`): 7 players = **4 + 3** (P1-P4 in room A, P5-P7 in room B), the same balanced split as
Army Farmer Joe. Rooms are private (`map-<number>`, numbers from `RoomBase`). With `RoomBase` 0 the base is P1's CoreBots private room number (`PrivateRoomNr`); when that is still CoreBots' default 100000, which many other players use, a random base is used instead (logged), so strangers do not share your room and spoil the kill counts.

**Classes** follow Army Farmer Joe exactly (pools copied from `ArmyFarmerJoeDoAll.cs`): the role depends on the **seat inside the room**
(seat 0 DPS, 1 StoneCrusher, 2 ArchPaladin, 3 Lord of Order, 4 Verus, 5 Bard, 6 Shaman), the first pool class that is owned at rank 10, else the first owned.
Classes are never ranked up here; a class below rank 10 is logged as a warning. The table shows seat, composition and class of every player.

Quest 2857 is turned in the whole run, so the relics never stay at their limit of 13.

## Starting it

Start all clients (same options) within a few minutes. The first client that registers is **P1** and decides the plan (army size, minutes, rounds, phases);
the others follow it. P1 waits up to `WaitMinutes` for `ArmySize` clients, then goes on with the ones that registered. A run that is underway is not joined by a
late client. Player numbers are the order of registration (P1..Pn); no account or character name is ever written. Allow about 45 minutes for the defaults
(4 phases x 10 min + 45 s of lead and joining per phase).

Options: `ArmySize` (1-7, default 7), `RoomCap` (6), `MinutesPerPhase` (10), `Rounds` (1; more rounds average out luck and server time), one switch per phase,
`RoomBase` (0 = random), `LeadSeconds` (45), `WaitMinutes` (10), `SharedPath` (empty = `VibeSkua\SkuaSim\relic_test.json`).

## Reading the result

Every phase end logs `[RelicTest]` lines: the client's own numbers, then (P1) the table of the phase: per room (relics, kills, per player, per kill, per minute),
per player, the total, and room A minus room B. The final summary lists the farms best first: relics per 10 minutes for the whole army, per player, per kill.
P1 also writes `relic_test_result_<start>.json` and `.md` next to the shared file.

What is counted, only inside the phase window: `ItemDropped` "Relic of Chaos" (quantity of the drop and number of drop events), `MonsterKilled` of the phase's target
(a room's kills = the most any of its players saw, they share the kills) and `QuestTurnedIn` 2857.
