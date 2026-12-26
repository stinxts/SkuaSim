# Rules of a shared room — facts for stage 4, part A2 (2026-12-25)

What the server does when several players share a room. Certainty: **proven** (recorded packets, no contrary case), **likely** (few cases or
indirect), **unknown** (needs a test in the game). Players are P1, P2...

**Sources**
- *Recordings:* 581 fight recordings of Collector 1.18.0 (2026-12-25). Several clients recorded the same fight; merged they are 254 fights,
  1-7 players. Nobody died in them, and they hold only what happened in the recorder's cell.
- *Archive:* 2.55 M raw packets, 2026-12-14 to 12-25. No combat packets; room numbers are masked, so "same room" means two clients whose kills match to
  the monster and to about 40 ms for a whole minute (105,000 such kill pairs).
- *Others:* `packet_schemas.json`, server texts in `gamedata.json`, client code (Game4000r9.swf), VibeSkua scripts, AQW Wiki.

## 1. Whom a monster hits

| Rule | Evidence | Certainty |
|---|---|---|
| A monster only hits players who fight it. The others in the room are left alone, also by area attacks | After the first 1.5 s, 1,902 of 1,914 hits went to a player already seen hitting that monster (at the start of a recording earlier hits are missing). 47 area attacks left out a player of the room who had not hit it (his cell is not known) | proven for fighters; a bystander in the same cell: likely |
| It has one attack chain. More players do not make it faster | Median interval with 1 / 2 / 3 players: Flame of Citrinitas 2.00 / 2.00 / 2.00 s, Flame of Rubedo 2.01 / 2.01 / 2.02 s; Ultra Lobthulhu with 1 / 6: 2.00 / 1.99 s | proven |
| A single-target attack picks one fighter at random, each time anew. Not first hitter, last hitter, most damage or HP | 2 fighters: first / second to hit chosen 29 / 26, same target again 22 of 47. 3 fighters: 19 / 17 / 17, same again 10 of 46. By HP: 25 / 25 and 19 / 16 / 14. 6 fighters: same again 4 of 12 | likely to proven for 2-3, likely for 4+ |
| Exception to watch: Anima Animus Aiwass with 3 fighters never took the same target twice in a row | 0 of 15 (chance 0.2 %); with 2 fighters 4 of 13 | unknown cause, one boss |
| An area attack is one packet that hits every fighter at once | 223 area attacks: no fighter in combat was left out, up to 3 fighters | proven to 3; a target limit with 4+: unknown |
| The targets of an area attack are listed from the lowest current HP to the highest | 435 of 436 pairs of targets | proven. If a skill has a target limit, the lowest HP would go first: likely, not seen |
| Taunt: while the aura `Focus` is on the monster, every attack goes to its caster alone, area attacks too | 29 of 29 attacks, 25 of them with others fighting. King's Echo casts it for 4 s; [Scroll of Enrage](http://aqwwiki.wikidot.com/scroll-of-enrage) for 6 s (wiki); the Ultra scripts wait for this aura | proven |
| A player who leaves combat (`intState` 1) is no target until he hits again | 11 area attacks left out a player who had hit the monster and had then gone out of combat | likely |
| What the monster does when its target dies | No death in the recordings | unknown; the next random choice fits |

## 2. Kill credit and rewards

| Rule | Evidence | Certainty |
|---|---|---|
| The packet of the death lists who gets the kill: `m.<id>.targets`. It holds everybody who fought the monster, whatever the damage | One-monster cells: always equal to the players who acted on it. The differences in cells with several monsters fit area skills, which show only one target of other players | proven |
| Everybody in `targets` is paid, nobody else | 274 deaths, 1-7 names: as many clients got `addGoldExp` as names. 56 deaths had more players in the room than names; no extra client was paid | proven for the room; a bystander in the same cell: likely |
| Gold is full for each and does not depend on the number of players | 15 monsters killed with different numbers: same gold (Ultra Lobthulhu 413 with 1, 5 and 6; Flame of Citrinitas 408 with 1, 2 and 3). Archive: equal in 103,760 of 105,496 pairs, the rest fits boosts | proven |
| XP, class points and rep follow the same rule | Same packet, but these accounts are level 100 (XP 0) | likely |
| A player who died, or left the cell, before the kill | No case recorded | unknown |

## 3. Drops

The user's rule (one roll per kill for the room, quest items only with the quest) holds nearly everywhere. One map is different.

| Rule | Evidence | Certainty |
|---|---|---|
| One roll per kill; every credited player who can take the item gets it | 50 maps: both clients got it 82,076 times. Only 355 times (0.4 %) one missed it although he got the item before and after within the same minute. Relic test: rooms with 20, 20, 20 and 29, 29, 29 relics | proven |
| Who misses it, misses it for long stretches: full stack, already owned, no quest | 10,478 misses, client pairs are nearly always "all" or "none"; server text "Already have a full stack of that item." 3.56 M times | proven that it is lasting, likely the reason |
| **`lightguardwar` rolls per player** | 7 clients in one room, same kills to the ms, different drops. Armor items: 0 shared, 121 not. Its temporary items: 1,184 shared, 1,849 not. The item *Treasure Chest* was still shared | proven for the map; why, and which other maps: unknown |
| Temporary quest items follow the same roll as other drops (`addItems` instead of `dropItem`) | Rubedo Flicker, Aeon Dream, Citrinitas Flicker and others: 103 of 104 recorded drops reached every fighter | proven |
| Items with `sReqQuests` go only to players with one of these quests | 21,443 of 21,558 receipts came after the client accepted such a quest in the same session; the other 115 are open | proven |

For A2: one roll per kill and room, then check each player. Report `lightguardwar` as an exception instead of modelling it.

## 4. Aggro

| Rule | Evidence | Certainty |
|---|---|---|
| Hitting a monster gives aggro on that monster only | Fight lists per monster in `targets` | proven |
| Aggro does not spread to others in the cell by itself | Section 1 | likely |
| Helping a player who fights gives the helper aggro on the same monsters | The client adds the caster to the `targets` of every monster that fights the helped player (World.as 9444-9452). No recording has a pure healer | likely |
| When the last fighter leaves combat, the monster goes back to full HP at once, `intState` 1. It does not walk back or heal slowly | 11 resets; Sulfur Prima 14,069 → 70,000 HP in one packet (`mtls`) | proven |
| The reset comes about one attack turn after its last attack | 1.57-2.40 s after the last attack, 0.14-1.9 s after the last player left | likely |
| While one fighter stays, nothing resets | The same 11 attacks: the monster kept fighting the others and did not reset | proven |
| `aggroMon` (monster map IDs as arguments): the server answers with `cb`, the monsters named go to state 2 and attack the sender | 4.85 M sent. The client sends it itself when an aggressive monster (`bRed`) respawns in its cell | likely; the packets were not paired |
| Does `aggroMon` reach monsters of other cells? | All 12 `cb` samples hold monsters of one cell. `CoreArmyLite` sends IDs of several cells every 500 ms, so its authors expect it to work | unknown |

## 5. Monster HP and the number of players

| Rule | Evidence | Certainty |
|---|---|---|
| HP does not depend on the number of players | 16,274 joins, 3,814 monster places: never two different maximum HP for one place (1,154 of them seen 20 times or more). Same HP with 1, 2, 3, 5 and 6 players in the recordings | proven for these maps |
| Scaled dungeons or events | None in the data | unknown |

## 6. Joining and the player list

| Rule | Evidence | Certainty |
|---|---|---|
| Join: out `cmd` `tfer` (name, map-room, cell, pad); in `moveToArea` and the text `You joined "<map>"` | Client code; 78,275 texts | proven |
| Full room: warning `Room join failed, destination room is full.`; the player stays where he is | 5,029 times | proven |
| Room limit | Learned by Army Farmer Joe for 170 maps: 6 in 146, 5 in 16, 4 in 4, 7 in 2, 2 in 2. Three are wrong (more players were seen): `elemental` 5, `tutor` 2, `marsh` 2. With 7 accounts a limit above 7 is never met: 147 maps had 7 in a room, `battleon` 10 | likely per map; no value: at least the peak seen |
| `map-1234` is that room; without a number the server chooses, and the area name still has a number | `areaName` is always `<map>-#` in the samples; bad input: `Use format: /join mapname OR /join mapname-#` | proven that there is a number; how it is chosen: unknown |
| Other refusals | `Cannot join a room you are already in.` 266; `"<map>" is not available.` 632; locked until event 1,525; membership only 6 | proven |
| The client itself waits 3 s between two joins | `tfer` cooldown 3,000 ms (its text says 5 s); scripts that send the packet skip it | proven |
| The list holds everybody in the room, in all cells, from `moveToArea.uoBranch`. A newcomer arrives with `uotls` (state, HP, cell, pad), a leaver goes with `exitArea` | Client code and recordings (12 `exitArea`) | proven |
| A dead player stays listed (`intState` 0, packet `playerDeath`); 10 s counter, then `resPlayerTimed` / `resTimed` moves him to the spawn point | Client code; 54,204 and 20,272 packets | proven |

## 7. Goto and party

| Rule | Evidence | Certainty |
|---|---|---|
| Goto to a player in another room: out `cmd` `goto` + name; the answer is a normal join | Client code; 12,508 sent | proven for the packet, likely for the answer |
| Same room: no goto packet, the client only moves to his cell (`moveToCell`) | World.as `goto` | proven |
| The client allows it only out of combat and alive (`intState` 1), and not where the map has `nogoto` | Same | proven for the client; a raw packet skips it, the server's own check is unknown |
| Refusals | `Cannot goto to player in a Locked zone.` 1,196; `Cannot goto player in a PvP zone.` 933; `Player '<name>' could not be found.` 849; a full room gives the text of section 6 (likely). The text for a blocked goto was not seen | proven |
| Delay | Not measured. The scripts wait and try 5 times (`tryGoto`) | unknown |
| Party out, all `gp`: `pi` invite, `pa` accept (party ID), `pd` decline, `pk` kick, `pl` leave, `ps` summon, `psa` / `psd` accept / refuse it, `pp` promote, `pc` disband | Client code, `CoreArmyLite` | proven for the format |
| Party in: `pi` {owner, pid}, `pa` {owner, pid, ul}, `pr` {unm, typ k/l, owner}, `pp` {owner}, `ps` {unm, strF, strP}, `pd` {unm}, `pc` | Client code. **Never recorded:** the accounts used no party | likely |
| Party size | The client calls it full with 4 other members, so 5 in all | likely; server limit unknown |
| A party is not needed for shared kills, drops, auras or heals | All of the above happened without a party packet | proven |

## 8. Auras and heals that reach other players

| Rule | Evidence | Certainty |
|---|---|---|
| A record in `ct.a`: `cmd` `aura+`, `cInf` = giver, `tInf` = receiver, one record per receiver; the giver is among them | 1,277 records on others; losses come as `aura-` / `aura=` without a giver | proven |
| Party auras reach everybody, here up to 7 players | Nearly all casts hit all players of the fight; who is missed (range, cell) is not visible | likely |
| Kinds seen | Lord of Order: Empowerment, Clarity (10 s), Resurgence (25 s). StoneCrusher: Shielded (8 s), Resonance, Dissonance, Magnitude Mana (10 s). Bard: Healing Reel, Healing Jig, Drums of War (10 s). Kathool Adept: Writhe (10 s) | proven, not complete |
| A direct heal: `sarsa` result on an ally with negative `hp`; can be critical. Only the healer's own client gets the number, the others see the new HP in `ct.p` | Lord of Order skill 2: 99 on allies | proven |
| Heal over time from an ally: `sara` with `typ` `d`, negative `hp`, `cInf` = the ally | StoneCrusher 53, Bard 53 ticks | proven |
| Auras on the monster are shared by all, `cInf` tells whose they are | 3,850 records | proven for the marking; stacking of two givers: stage 5 |

## Open questions that need the game

1. A player hits a monster, then dies or leaves the cell before the kill: is he in `targets`, is he paid?
2. A player stands in the cell and does nothing; another only heals: paid? attacked?
3. An area attack with 4-7 fighters: how many are hit?
4. `aggroMon` with IDs of another cell: do these monsters attack, and does the sender get the kill?
5. Join without a number when the first room is full; the real limit above 7 players; goto delay; party packets.

Points 1-3 come by themselves from normal army play with Collector 1.18 (recordings with deaths and with 4+ players on an area boss).
