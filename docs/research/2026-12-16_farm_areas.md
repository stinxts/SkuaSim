# Farm test areas by monster HP and pack size (2026-12-16, Skeletron; collection only)

Why: KPM depends on monster HP and pack size (see 2026-12-16_kpm_and_guides.md section 0). The current farm test is one room:
`/icestormunder` r2 (Top), 15 Frost Spirit, 4,300 HP, Lv 255, race None, respawn 2,479 ms (n 60,905).
Data: frozen 2026-12-16 `gamedata.json` (Maps[].Monsters + Monsters[id:].Combat), read only. Wiki checks: AQW Wiki pages fetched 2026-12-16 (only the rows marked "wiki read").
Method: all (map, cell) groups; "same" = HP within 15 %; respawn = mean of per-monster averages, N = smallest sample count in the cell; "hit" = average damage per hit on players (hits observed) from `Monsters[id].Combat`; "deaths" = PlayerDeathsInCell summed over the cell's monster IDs (all collectors, all levels: high means dangerous or crowded).
Already rejected in earlier rounds and not repeated: see SAMPLER_TEST_MAPS.md "Not usable", SAMPLER_TARGETS_SOFT.md section C.

## 0. Director's decision (2026-12-16; where it differs from the tables below, this section wins)

User rule: before a map is discarded, look in the VibeSkua scripts for a bypass. The rooms below were rejected from the wiki text alone,
but `CoreBots.cs` `Join` opens them (read in `%APPDATA%\VibeSkua\Scripts`). The sampler joins with `Core.Join` (SkuaSim_ClassSample.cs:706), so
these cases already apply to it.

| Map / cell / pad | Monsters | Race, level | Gate (wiki) | Bypass in CoreBots | Our data |
|---|---|---|---|---|---|
| `timespace` Frame1 / Left | 3 x 4,500 HP | None, 41 | quest "Starry, Starry Night" | line 10352, `SimpleQuestBypass((100, 14))` | respawn 2,479 ms, 12,185+ samples |
| `towerofdoom10` r8 / Left | 3 x 19,810 HP (Dreadroom) | None, 66 | quest "Defeat Dread Fang" | lines 10392-10402, `SimpleQuestBypass((159, 10))` | respawn 2,543 ms, 43,654 samples, average hit 118, no death; visited 2026-12-15, so it is open although the wiki tags a monster as event |
| `revenant` r2 / Left | 4 x 31,460 HP (Forgotten Soul) | None, 70 | a Dark Caster class in the inventory | line 10473, `GhostItemBypass(47465, category: Class)` | respawn 2,577 ms, 2,799 samples, average hit 228, 1 death |

Risk with `revenant`: the bypass puts a ghost **class** item in the client's inventory. The sampler lists "every class you own" from the inventory,
so it must ignore item 47465 unless it was there before the join.

**Chosen farm rooms for the next sampler, all race None, so no class has a bonus and no exceptions are needed:**
1. `icestormunder` r2: 15 x 4,300 HP (today's room; many targets).
2. `trygve` r3 / Left: 3 x 4,000 HP (a typical quest room; no gate stated, no bypass needed). Spare: `timespace` Frame1.
3. `towerofdoom10` r8 / Left: 3 x 19,810 HP (medium monster).
4. `revenant` r2 / Left: 4 x 31,460 HP (heavy monster). Spare: `hydrachallenge` h45 / h55, 3 x 47,630 / 63,980 HP, free, but Chaos.

`hydrachallenge` (3 equal heads per cell, 20,990 to 206,790 HP) stays the best single map to measure one class over many HP values.
Not checked for a bypass case in CoreBots and left out only because the rooms above are better: `fireavatar` r6 (3 x 17,000, Elemental, free).
No special case found in CoreBots `Join` for `warwickforest`, `mountmaleno`, `forgealbedo`, `fortluma`, `ruinedcrown`, `castlegaheris`, `grimgaol`; other scripts may
hold one (only the Join cases and direct `UpdateQuest` calls were read).
Still to confirm in the game: each join with a free account that did not do the quests, in a private room.

## Race bonuses of classes (from `data\aqw_classes.json`, wiki texts)
| Race | Classes | Sentence (wiki) |
|---|---|---|
| Chaos | Chaos Slayer Berserker/Cleric/Mystic/Thief, Chaos Champion Prime, Dark Chaos Berserker | "While facing Chaos monsters, Enigma applies Absolute Chaos, increasing all stats by 13%..." |
| Dragonkin | Dragonslayer, Dragonslayer General, KS Dragonslayer, ShadowFlame DragonLord | "All skills (except your Auto Attack) deal increased damage to Dragonkin"; Rank 10 Execute below 10% HP; Dragonslayer General shout x2 vs Dragonkin |
| Undead | Acolyte, Healer, Witch, Paladin, Silver Paladin, Classic Paladin, ArchPaladin (0 AC/AC), UndeadSlayer | "Deals bonus damage to Undead"; Paladin "306% Weapon Damage to Undead targets"; ArchPaladin 375% vs 150%; UndeadSlayer "Deals 150% more damage against Undead" and +10% haste |
| Human | PaladinSlayer | "Detect Living is always applied against Humans" |
| Elemental, Orc, Drakath, None | none found in the class texts | (a regex over Description/Skills/Passives/Notes; a bonus written without the race word could be missed) |
Rule: avoid Chaos, Dragonkin, Undead, Human. Safe: race None or Elemental. The game race is the packet race (gamedata), not the wiki's.
Wiki monster pages (Astral Ephemerite, Blood Eagle, Rune Boar) do **not** list a race: "None" comes from our packets only.

## Results per group (best first; "n" = monsters in the cell)
Access column: free = wiki tag freeplayer, no member tag. Skua = grep of `%APPDATA%\VibeSkua\Scripts` (read only).

### G1: 3-6 monsters, 3,000-6,000 HP
| # | Map / cell / pad | Monster, IDs | Lv | HP | n | Race | Respawn (N) | hit / deaths | Access, mechanics | Skua scripts |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `trygve` r3 / Left | Blood Eagle, 6-8 | 50 | 4,000 | 3 | None | 2,525 ms (3,453) | 97 (8,040 hits) / 0 | wiki read: freeplayer, no level req, no screen gate stated (quest images only: Eihwaz, Othala); wiki HP 4,000 hit 169-206 (data avg 97 = after dodge/resist); no mechanics. `/join trygve`, room limit not stated | yes, VindicatorBadge.cs:51 `KillMonster("trygve","r3","Left","Blood Eagle"...)` |
| 2 | `trygve` r4 / Left | Rune Boar, 9-11 | 50 | 5,000 | 3 | None | 2,560 (3,544) | 48 / 0 | same page; boar wiki hit 113-137 | trygve in 14 files |
| 3 | `timespace` Frame1 / Left | Astral Ephemerite, 3-5 | 41 | 4,500 (wiki 4,000) | 3 | None | 2,479 (12,185) | 106 / 2 | wiki read: freeplayer, but "Must have completed 'Starry, Starry Night'" (screen not named: UNVERIFIED for Frame1) | ArmyFarmVoidAuras.cs:50 |
Also noted: `icestormarena` r17 Ursice Savage Elemental Lv 70 3,300 x3 (resp 2,447, N 19,196; hit 107, deaths 132) and r16 Icy Predator x4 3,130: frostval tag, season status unverified (SAMPLER_TARGETS_DATA A5); `bloodtuskwar`/`etherwardes`/`earthstorm` are in SAMPLER_TEST_MAPS (Chaos/Dragonkin/Elemental).
Unverified in game: trygve cell reachable by jump without quests, room fills with 6 monsters visible in r3 (6 Blood Eagles on the whole map, 3 in the cell).

### G2: 4+ monsters, 10,000-15,000 HP
**No clean cell.** No cell in the data has 4 or more same-HP monsters at 10-15k with measured respawn, except `chaoswar` r13 (4 mixed Chaos Wolf/Chaotic Symbiote, Lv 35/38, 11,290-14,170 HP, resp 2,498, N 860, hit 146, deaths 0; race Chaos = Chaos Slayer bonus, mixed names). Closest with 3 monsters:
| # | Map / cell / pad | Monster | Lv | HP | n | Race | Respawn (N) | hit / deaths | Access | Skua |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `classhall` r4f / (pad not checked) | Elite Dummy 13-15 | 55 | 12,500 | 3 | Human | 2,494 (1,394) | 18 / 2 | free (SAMPLER_TEST_MAPS), no hit risk; race Human = PaladinSlayer Detect Living only | no |
| 2 | `forgealbedo` r7 / Left | Defense Droid 16-18 | 66 | 9,200 | 3 | None | 2,297 (2,214) | 216 / 21 | per-screen quest gates (SAMPLER_TARGETS_DATA A12); not wiki read here: UNVERIFIED | ScionofFlames.cs:200 (HuntMonster Defense Droid) |
| 3 | `chaoswar` r9 / (not checked) | Chaos Gorillaphant+Chaotic Horcboar | 31-33 | 13,220-13,620 | 3 | Chaos | 2,458 (508) | 207 / 0 | not read | no check |

### G3: 3+ monsters, 20,000-30,000 HP
| # | Map / cell / pad | Monster | Lv | HP | n | Race | Respawn (N) | hit / deaths | Access | Skua |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `hydrachallenge` h25 / (no pad) | Hydra Head 25, 11-13 | 25 | 20,990 | 3 | Chaos | 2,473 (1,722) | 202 / 112 | free, `/join hydrachallenge`, no gate (SAMPLER_TARGETS_DATA A1-A3); Chaos = Chaos Slayer +13% stats | CoreDailies.cs:864, DragonOfTime.cs:227 |
| 2 | `atlaskingdom` r2 / Left | Atlas Knight | 65 | 25,000 | 3 | Human | 2,554 (1,426) | 93 / 0 | freeplayer + staffbirthday tag, screens gated by quests: UNVERIFIED | KingsEcho.cs:156 |
| 3 | `warwickforest` r3 / Left | Rubedo Elemental | 67 | 23,000 | 3 | Elemental | 2,373 (548) | 357 / 1 | per-screen quest gates ("Reopened Scar", A12): not usable until a free account is tested | ScionofFlames.cs:166 |

### G4: 3+ monsters, 40,000-80,000 HP
| # | Map / cell / pad | Monster | Lv | HP | n | Race | Respawn (N) | hit / deaths | Access | Skua |
|---|---|---|---|---|---|---|---|---|---|---|
| 1 | `hydrachallenge` h45 | Hydra Head 45, 17-19 | 45 | 47,630 | 3 | Chaos | none measured (0) | none (not killed) | free, same map as G3 #1; weaker than h90 (dps 113 listed) | map in 14 files |
| 2 | `hydrachallenge` h55 | Hydra Head 55, 20-22 | 55 | 63,980 | 3 | Chaos | none measured (0) | none | same | same |
| 3 | `classhall` r4g / Right | Mini Boss Dummy 16-18 | 65 | 50,000 | 3 | Chaos | 2,514 (807) | 515 / 580 | free; hits hard (deaths 580), kept as extra in SAMPLER_TEST_MAPS | no |
Also: `grimgaol` r6 Fell Statue Lv 80 50,000 x3 race None, respawn 13,059 ms (slow), deaths 10: not wiki read; `camlan`/`lotustomb`/`hiddenduat` 40-42k Human/Chaos with N 0-2: too little data.
The Hydra heads are Chaos: the Chaos Slayer line gets +13 % stats there. No Chaos-free cell in this group.

### G5: one monster, 15,000-30,000 HP, fast respawn
| # | Map / cell / pad | Monster | Lv | HP | Race | Respawn (N) | hit / deaths | Access | Skua |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `sloth` r11c / Left | Mutated Plague, ID 23 | 20 | 20,180 | None | 2,428 (441) | 212 / 0 | wiki not read: UNVERIFIED | UnlockForgeEnhancements.cs:1285 |
| 2 | `manor` r9 / Left,Down | Bird of Paradise, ID 12 | 30 | 17,950 | None | 2,468 (626) | 77 / 0 | wiki read: freeplayer; Bird screen not named, quest chain "Paradise is Not So Nice" possibly gates it: UNVERIFIED | ArchPaladin.cs:133 |
| 3 | `battleunderb` r3 / Left,Right | Undead Champion, ID 8 | 27 | 18,430 | Undead | 2,531 (873) | 90 / 0 | free (SAMPLER_TEST_MAPS #2); Undead = bonus classes | yes |
Rejected here: `timevoid` Frame8 Unending Avatar (None, 18,000, resp 2,410, N 6,864): wiki says "Must have completed 'Clock of the Long Now' to access this screen". `shadowfortress` r13 1st Head of Orochi (Chaos, 23,690, N 52,062, deaths 106) is the highest sample count but Chaos and hits 151.
Also free-looking: `lair` End Red Dragon (Dragonkin 30,000, SAMPLER_TEST_MAPS #6; Dragonkin bonus).

### G6: exactly 2 monsters
| # | Map / cell / pad | Monster | Lv | HP | Race | Respawn (N) | hit / deaths | Access | Skua |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `timespace` Enter / Spawn | Astral Ephemerite x2 | 41 | 4,500 | None | 2,480 (10,598) | 106 / 2 | same gate question as G1 #3 | ArmyFarmVoidAuras.cs |
| 2 | `neofortress` Enter / (not checked) | Vindicator Recruit x2 | 50 | 8,000 | Human | 2,524 (29,639) | 94 / 1 | wiki page not found at /neo-fortress (404); UNVERIFIED | trygve Vindicator Recruit used by CoreDailies |
| 3 | `earthstorm` r8 | Shard Spinner x2 | 38 | 3,800 | Elemental | 2,235 (8,599) | 67 / 12 | free (SAMPLER_TEST_MAPS #5 map) | no check |

### G7: one-hit monsters under 1,500 HP, 6 or more
**No cell has 6 or more.** Most monsters in one cell: 4 (the map's other cells have 3).
| # | Map / cell / pad | Monster | Lv | HP | n | Race | Respawn (N) | hit | Access |
|---|---|---|---|---|---|---|---|---|---|
| 1 | `dreadrock` r3 / Bottom | Legion Sentinel, Shadowknight x2, Void Mercenary | 11 | 900 | 4 | Human | 2,431 (29,354) | 25 | free, verified (SAMPLER_TEST_MAPS #3); Human = PaladinSlayer only |
| 2 | `brokenwoods` r5 / Left | Extrikiti 8-10 | 18 | 1,350 | 3 | None | 2,379 (6,644) | 55 | wiki read: freeplayer, Dungeon level 0-65, gates are on map images by quest, Extrikiti screen not named (6 on map) |
| 3 | `warundead` r3 / Left | Skeleton types x4 | 2-10 | 400-840 | 4 | Undead | 2,517 (2,576) | 41 | Undead = bonus classes |
Two cells of one map could be combined only if the script walks (not a clean pack).

## What is still unverified in the game (one free-account test each)
- trygve r3/r4 reachable with a free account without a quest; room fill (3 per cell).
- timespace Frame1/Enter vs the quest "Starry, Starry Night".
- sloth r11c, forgealbedo r7, grimgaol r6, neofortress Enter: wiki gates not read.
- Hydra h45/h55 respawn (never killed in our data): the sampler would add the first samples.
- Race "None" of Blood Eagle/Rune Boar/Ephemerite: from packets, wiki gives no race.
- Whether HP shown by wiki (4,000) vs data (4,500) for Astral Ephemerite is a level-scaling difference.
