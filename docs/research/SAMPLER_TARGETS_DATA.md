# Sampler v4 targets, round 2 (wiki first, gamedata as cross-check)

Research only, 2026-12-15. No code changed. Round 1 (`SAMPLER_TEST_MAPS.md`, MoonLord) was judged poor; this round is wiki-first
for Lv 70-100 farm packs, then `data\gamedata.json` (+ no `data\contrib\`, it does not exist here) for the numbers.
User rules applied: no race boosts, Lv 100 FREE account, Lv 80+ hard hitters included, year-round maps only.

## Method and sources

- Wiki (`https://aqwwiki.wikidot.com/<slug>`): robots.txt read (only `/*/p/*/p/` style paths and bot "voltron" are disallowed), 3 s spacing,
  about 55 requests (`curl`, page text and tags parsed in the scratchpad). Candidate discovery: wiki `sort-by-level` (Lv 70-100 names) crossed with
  gamedata names, then location, monster and war pages; tags (`freeplayer`, `locked`, `seasonal`, `frostval`, `war`...) and every
  quest/level note were read. WebSearch confirmed the community lead (AQWG New Player guide: "Lv 75-100 solo: Frost Spirits at /icestormarena"; Solaris
  guide `https://solarisaqw.lol/guides/lets-start-fresh`: Frostspawn Horror Lv 55-75 and Frost Spirit Lv 75-100, "No quest needed"; `/join icestormunder` Lv 75+ listed as a mob-dense map).
  A 2017 post (aqwworld.com) says Frost Spirit XP is on screen 23 of icestormarena: ancient, not relied on.
- gamedata fields: `Maps[map].Monsters[MonMapID]` (Cell, Level, MaxHP, WeaponDps, Race, Respawn{AverageMs, Samples}), `Maps[map].Cells[cell]` (pads),
  `Monsters[id].Combat.AverageDamage` (average hit on players, in data), `KillRewards.CpByPlayerLevel` (levels of the killers).
  "n" = number of respawn samples (a kill-to-respawn pair); n = 0 means never seen to respawn. "cap" = not captured yet.
- Free-account evidence: **gamedata has no account-type field at all**, so it cannot prove "visited by a free account" for any cell. The only evidence is
  the wiki `freeplayer` tag and notes. What the data can say: killers' levels (CpByPlayerLevel) and visit counts (`Visits`), listed per row.
  "Players alone": the data has only per-map `PeakPlayersObserved` (room cap is 6-8), not per cell. The sampler joins a private room (`/join map-NNNN`), so it is alone by construction.
- Class DPS reference (for time-to-kill, TTK): `Classes[*].BenchRooms` on the Testing Dummy (107 class/level benches): damage per 10-s window,
  DPS p10 / median / p90 = **1257 / 2864 / 7184** (max 19448). Lv 100 class MaxHealth in `StatsByLevel[100]`: min 2105 / median 3150 / max 6880 (111 classes).
  TTK single target = HP / DPS. This is an estimate with dummy-bench gear, not a measured fight.

## Scoring (0-5 each, sum 0-20, shown as Q)

| Axis | 5 | 0 |
|------|---|---|
| **Pack/depth** | 3+ same-level mobs in one cell (several simultaneous targets, AoE visible) | single target |
| **HP fit** | HP 20k-300k: dies in 3-60 s for the median class, several hits per mob so no overkill clipping | HP < 5k (every hit overkills: damage numbers clip to the mob's HP) or > 1.5M (never dies, ok only as "no-kill dummy") |
| **Respawn gap** | respawn about 2.5 s with n >= 100 (the window is never empty) | respawn > 10 s or n = 0 |
| **Survivable** | average hit on a Lv 100 (3150 HP median) below 500 | average hit over 3000 (one-shot) |

Level 70-100 is a hard filter for packs (a Lv 100 account) and "Lv 80+" for bosses. Q is only a ranking aid; the director decides.
A target that never dies in 3 min (HP > 1M) is not bad for DPS measurement (no gaps, no overkill): it is the Testing Dummy's property
without the dummy's bias, but it only gives one number per phase.

## A. Farm packs, Lv 70-100 (primary candidates)

| # | Map / cell / pad | MonMapIDs: monster (Lv, HP, WeaponDps) | Resp ms (n) | Wiki access verdict | Data evidence | Q (P/H/R/S) and notes |
|---|------------------|------------------------------------------|-------------|---------------------|---------------|-----------------------|
| A1 | `hydrachallenge` / `h90` / Left | 32,33,34: Hydra Head 90 (Chaos, 90, 206790, 1079) | 2594/2603/2593 (42968 / 35770 / 32312) | **freeplayer**, `/join hydrachallenge`, 8 cells, no quest in access points (page lists only "Before/After Escherion and Chaos Sagas" image variants, no gate) https://aqwwiki.wikidot.com/hydra-challenge . Year-round: no seasonal tag | 1687 visits, 3 identical heads, 32k-43k respawn samples (the most-sampled Lv 90 pack in the data), avg hit on players 1065 | **Q 15 (5/5/5/0..2)**. TTK all 3 heads at median DPS: about 72 s each single target, 29 s p90, 165 s p10: 1-6 kills per 3-min phase, no overkill. Heavy hits: avg 1065 hurts a 3150 HP char (3 hits), survival depends on gear. **Best pack for a Lv 100.** |
| A2 | `hydrachallenge` / `h85` / (no pad) | 29,30,31: Hydra Head 85 (Chaos, 85, 188620, 157) | 2464-2677 (24-27) | same page, same access | 1687 visits | Q 13. Hits only 157 WeaponDps: a **safe twin of A1** (same HP class, 7x less damage). Respawn n small (24-27): the players rarely kill here, the sampler will add its own. |
| A3 | `hydrachallenge` / `h75`, `h65`, `h55`... | 26-28 Hydra 75 (172940, 147); 23-25 Hydra 65 (133880, 136); 20-22 Hydra 55 (63980, 125); 17-19 Hydra 45 (47630, 113); 14-16 Hydra 35 (29740, 100); 11-13 Hydra 25 (20990, 86; n 1.7k-7k) | n = 0 for 35..75 | same | none for respawn | **A level ladder of one identical monster type in one map**: HP 21k to 207k, level 25 to 90, 3 per cell. Perfect to test level/HP scaling cleanly. Not Lv 70-100 only, so secondary. |
| A4 | `icestormunder` / `r2` / Top | 1-15: Frost Spirit (255, **4300**, 43) x15 | 2336-2511 (406 - 54245 per mob; 15 mobs, 3.1k-54k) | **freeplayer**, "locked zone, level 75+" (not a quest), `/join icestormunder`, 2 screens https://aqwwiki.wikidot.com/icestorm-under . Tag `frostval` is on the **Icestorm Arena** page, not on this page, and Arena sits in the permanent "Ring of Fire Islands" map list; the community guides (AQWG, Solaris) farm it without a quest, all year | 605 visits; Frost Spirit: 190866 exp samples, killers' CP levels 78-80 and 99 (a Lv 99+ player killed them), 10984 kills. Avg hit 121 | **Q 12 (5/0/5/5)**. 15 simultaneous targets, respawn 2.5 s: the **best AoE / target-cap probe** (MaxTargets 3..15). HP 4300 is the flaw: any Lv 100 hit over 4300 overkills, so per-hit damage is clipped (only skill DoT/aura totals and mob-kill rate are clean). Use it for AoE, not for damage calibration. Monster "Level 255" is the wiki's value as well (https://aqwwiki.wikidot.com/frost-spirit). |
| A5 | `icestormarena` / `r17` / Left | 45,46,47: Ursice Savage (Elem, 70, 3300, 35) | 2441-2452 (19k-23k) | **freeplayer**, `frostval` tag, level gate 55/75 screens, no quest https://aqwwiki.wikidot.com/icestorm-arena . **Year-round status UNVERIFIED**: wiki marks the page `frostval`; no wiki statement says it is permanent (it is linked from the permanent Ring of Fire Islands list, and our data holds 1418 visits to 2026-12-11, but December is Frostval). Solaris/AQWG guides present it as a normal farm. | 22k respawn samples, killers Lv 68-74 | Q 10 (4/0/5/5). HP 3300 overkills. Same trouble as A4. |
| A6 | `icestormarena` / `r18` Frostspawn Horror 75 x4 (48-51, 3480, 26); `r20` Ice Symbiote 85 x4 (53-56, 3820, 39); `r21` Ice Giant 90 x4 (57-60, 3980, 40); `r22` Icewing Terror 95 x5 (61-64,66; 4150, 42) | respawn 2400-2900 (n 5-10) | same page; gates: Lv 75 screens | data: Icewing Terror / Ice Giant killed by Lv 100 (CP level 100: 41 and 34 samples) | Q 10 each; **a Lv 75-95 ladder of 4-mob packs, all with 3.5k-4.2k HP**. |
| A7 | `ruinedcrown` / `r6` / Left (also `r9`) | 9,10,11 (r9: 14,15,16): Frenzied Mana (Elem, 70, 17500, 148) | 2548-2649 (156-165; r9: 26-28) | **freeplayer**, "Town-Level 0 to 85", 10 screens, **no quest or level note on any screen**, `/join ruinedcrown` https://aqwwiki.wikidot.com/ruined-crown . Year-round (Shadows of War II area, no seasonal tag) | 52 visits, 1092 kills, avg hit 105 | **Q 17 (5/4/5/5)** safe farm pack (3 mobs, 17.5k HP: dies in 6 s at median DPS, no overkill for most hits). Only 52 visits: the count of samples is low but identical across 6 mobs. Excellent "clean" pack. |
| A8 | `ruinedcrown` / `r10` / Left | 17: Calamitous Warlic (Human, 75, 250000, 734) | 2420 (286) | same page; monster page: attacks 1,652-2,019 https://aqwwiki.wikidot.com/calamitous-warlic-monster | avg hit on players 922 | Q 13 (single boss, HP fits: 87 s median TTK). A moderate hitter in the same map as A7 (same trip, cell change only). |
| A9 | `callofkathool` / `Enter` / Spawn | 1,2: Kathool Kultist (Elem, 75, 30000, 153) | 2511/2506 (29619/29428) | **freeplayer**, tags `aqwbirthday` (event tag), screen 1 has no gate, `/join callofkathool` is reachable only from "God of the Depths Bonus Zone" (a Lv 80 locked zone, wiki search result) https://aqwwiki.wikidot.com/call-of-kathool . **Year-round UNVERIFIED** (birthday tag) | 51 visits; 59055 exp samples; avg hit 281 | Q 12 (2 mobs not 3). Strong respawn data. Seasonal risk: treat as optional. |
| A10 | `sevencircles` / `r7` / Left | 9,10,11: Avarice Guard (Undead, 70, 24280, 142) | 2450-2578 (10-17) | **freeplayer**, `staffbirthday` tag, screens gated by quests "Lest Ye Be Destroyed" / "Glutton for Punishment" https://aqwwiki.wikidot.com/seven-circles . Likely quest-gated | 28 visits | **Reject** (quest gate). Same for `sevencircleswar` guards (Wrath Guard x6, `war` tag, "Complete Wrath Against the Machine to pass", war meter screens) https://aqwwiki.wikidot.com/seven-circles-war . |
| A11 | `revenant` / `r2` / Left | 1-4: Forgotten Soul (70, 31460, 142) | 2577-2630 (681-716) | freeplayer tag **absent**: needs "any of the Dark Caster classes in your inventory" https://aqwwiki.wikidot.com/revenant-location | 41 visits | **Reject** for a free account (class requirement). Technically the best data (4 mobs, 31k HP, 700 samples each). |
| A12 | `warwickforest` r4/r3/r5 (Rubedo Elemental 67, 23000, 133 x3), `mountmaleno` r6, `forgealbedo` r3/r7/r8, `fortluma`, `sanctuaryaiwass` | n 313-3994 | freeplayer, "Town-Level 65 to 100" but **per-screen quest gates** ("Must have completed 'Reopened Scar'...") https://aqwwiki.wikidot.com/warwick-forest , https://aqwwiki.wikidot.com/forge-albedo | 99-750 visits | Reject as primary: quest-gated screens, Lv 65-67. Fallback only if a free account is known to have the quests. |
| A13 | `towerofdoom10` r8 Dreadroom 66 (19810 HP, 3 mobs, n 13926) | | needs the quest "Defeat Dread Fang", `staff`/September event hub | | Reject (quest + event hub). |
| A14 | `battlegroundf` (Eagle's Reach) | cap: Frozen Ogre 82 (22970 HP), Gelid Elemental 86 (31070), Twisted Corpsicle 92 (47070), Frostspawn Horror 80, Twisted Undine 90 (6600?), Frozen Jellyfish 84, Soricomorpha 88: **one of each** | cap | **freeplayer**, "locked zone, level 70+", one screen needs the "Vlykeb Key" https://aqwwiki.wikidot.com/battleground-f . Year-round unmarked. Monster pages carry attacks 300-435 | **not captured** (no `battlegroundf` in gamedata, only `battlegrounde`) | Q ? Unknown cells/respawn: eight single targets at Lv 80-92, 23k-47k HP, light hitters. A good "not captured yet" candidate for one probe run; the sampler would log cell/MonMapIDs. |

## B. Single-target bosses (HP fit, Lv 80+)

HP row: TTK at p10 / median / p90 class DPS (1257 / 2864 / 7184).

| # | Map / cell / pad | MonMapID: monster (Lv, HP, WeaponDps, avg hit on player) | Resp ms (n) | TTK s (p10/med/p90) | Wiki access verdict | Notes |
|---|------------------|---------------------------------------------------------|-------------|---------------------|---------------------|-------|
| B1 | `legionarena` / `Boss` / Left | 10: Legion Fiend Rider (Undead, 90, 206790, 472 / 437) | 2500 (1824) | 164 / 72 / 29 | **freeplayer**, `staffbirthday`, `/join legionarena`; **six screens opened by killing each guard** ("You must defeat the Dark Legion Guard before you can leave the arena") https://aqwwiki.wikidot.com/legion-arena . Jumping straight to cell `Boss` is UNVERIFIED | 70 visits. A **Lv 90 single with HP 207k, medium hitter, fast respawn**: the cleanest boss row. Risk: arena gating. |
| B2 | `frozensoul` r5 Frozensoul Queen (Elem, 100, 283060, 500) | 4866 (80) | 225 / 99 / 39 | `frostval` + `seasonal` tag | **Reject** (seasonal). |
| B3 | `lightguardwar` / `Noxus` / Left | 29: Extreme Noxus (Undead, 90, 290690, 162 / 293) | 2536 (1691) | 231 / 101 / 40 | wiki page `light-guard-war` does not exist (searched slug); "Extreme Noxus" page is a disambiguation: **access UNVERIFIED**, war map | 407 visits, 1670 exp samples. Good data, access unknown: do not use before in-game check. |
| B4 | `thevoid` / `r16` / Left | 15: Reaper (Undead, 85, 507750, 490 / 435) | 5043 (1326) | 404 / 177 / 71 | **freeplayer**, no gates listed https://aqwwiki.wikidot.com/the-void ; the east door says "Choose a fight from The Reaper!" (a button on the Reaper's screen: UNVERIFIED how a script reaches r16) | 78 visits. Survives 3 min only for median+ classes, then 5 s gap. Medium hitter. |
| B5 | `darkally` / `r10` / Left,Bottom | 23: Underfiend (Undead, 80, 135500, 190 / 290) | 4872 (3335) | 108 / 47 / 19 | freeplayer, `Town-Level 0 to 85`; screens "After completing 'Cleanse the Shadows' / 'Gear Up' / 'Souls for the Forge'" https://aqwwiki.wikidot.com/dark-ally ; r10 may be a quest screen | 115 visits; **UNVERIFIED gate**. |
| B6 | `ruinedcrown` r10 Calamitous Warlic | see A8 | | | | |
| B7 | `deadlines` r10 Eternal Dragon (Dragonkin, 90, 750000, 675 / 434) | 5140 (66) | 597 / 262 / 104 | round 1 row: freeplayer tag but UNVERIFIED reach | **Re-check: HP too big for p10-median** (never dies in 3 min for half the classes), gap 5.1 s, n only 66. Use as "no-kill, medium hitter" only. |
| B8 | `manacradle` r9 Malgor (Elem, 80, 1.7M, 633 / 427) and r10 The Mainyu (Dragonkin, 95, 2M, 1111) | 5047 (120), 5112 (128) | > 400 | tag `challenge`, `immune` on the Mainyu page | No kills at median DPS: "no-kill" targets only. |
| B9 | `charredplains` r4 Akriloth (Dragonkin, 75, 875130, 61 / 63) | 2241 (718) | 696 / 305 / 122 | needs the quest "The Fires of War" https://aqwwiki.wikidot.com/charred-plains | Reject (quest). Interesting only for weaker hitter: avg hit 63. |
| B10 | `underworld` r17 Frozen Pyromancer (Undead, 85, 209890, 157 / 167) | 2436 (144) | 167 / 73 / 29 | Underworld wiki "Level 15 to 65" and that screen is not documented; **UNVERIFIED** | 125 visits, 1844 attacks seen. If reachable, a good medium boss. |

## C. Hard hitters, Lv 80+ (user rule: always included)

| # | Map / cell / pad | MonMapID: monster (Lv, HP, WeaponDps / avg hit on player in data / wiki attack) | Resp ms (n) | TTK s (p10/med/p90) | Wiki access verdict | Notes |
|---|------------------|-----------------------------------------------------------------------------------|-------------|---------------------|---------------------|-------|
| C1 | `icewing` / `Enter` / Spawn | 1: Warlord Icewing (Human, 100, 978350, 7143 / 7536 / "Icy Slash 16,072-19,644") | 2464 (210) | 778 / 342 / 136 | **freeplayer**, "locked zone: only level 75 and above" (a level gate, **passes a Lv 100**, round 1 wrongly rejected it for a low-level char). `/join icewing`; the quest "Warlord Icewing!" is only for the drop/XP https://aqwwiki.wikidot.com/icewing , https://aqwwiki.wikidot.com/warlord-icewing-monster . `frostval` tag on the monster page: **year-round UNVERIFIED** | 14 visits only, 4 kills credited, 123 attacks. **Lethal**: avg hit 7.5k and wiki hit 16-19k against a median 3150 HP char: one or two hits kill. Gives a very clean "hard-hitting boss" DPS number only if the character survives (shield/heal class). |
| C2 | `frozenlair` / `r3` / Left | 4: Legion Lich Lord (Undead, 85, 848160, 6539 / 7929 / "Chain Tornado 14,713-17,983") | 2591 (1151) | 675 / 296 / 118 | freeplayer; screen reached by "Challenge > Go to Challenge" button of Legion Lich King https://aqwwiki.wikidot.com/frozen-lair , https://aqwwiki.wikidot.com/legion-lich-lord-monster ; gate on direct jump UNVERIFIED | 78 visits. Lethal as C1; 1151 respawn samples show many fights exist. |
| C3 | `underlair` / `r7` / Left | 17: ArchFiend DragonLord (Chaos, 90, 668280, 3711 / 7200) | 4883 (297) | 532 / 233 / 93 | freeplayer, map has Void Draconian ladder + the two Archfiend bosses https://aqwwiki.wikidot.com/underlair ; access to r7 not documented, UNVERIFIED | 24 visits, 575 attacks. Lethal (7.2k average). |
| C4 | `hydrachallenge` / `h90` | A1 above: avg hit 1065 | | | | Not lethal in one hit, tough in a pack: the **middle-ground hard hitter** (3 heads together up to 3 x 1.1k per swing). |
| C5 | `grimgaol` (Grim Bomb Lv 80 x3, 100000 HP, WeaponDps 633214; Reinforced Shell, Fell Statue, Mechro Lich x3, Rampaging Cyborg, Emperor/Empress Angler, all Lv 80, hits 633) | n 0-2 | | | wiki page `grim-gaol` does not exist: **access UNVERIFIED**, 80 visits, peak players 1 | Looks like a boss rush, cell packs of 3 at Lv 80 with 50k-300k HP. Interesting but unverified; WeaponDps 633214 is a bomb mechanic, not a swing. |

## D. Other measurement ideas the data supports

1. **AoE / target cap**: `icestormunder` r2 (15 identical Frost Spirits, 4300 HP) is the only cell with more than 6 same-level targets; `ruinedcrown` r6 (3), `hydrachallenge` h90 (3). Cell sizes 4-5: `icestormarena` r18, r20-r22.
2. **Overkill / level scaling**: `hydrachallenge` has the same monster at Lv 25-90 and HP 21k-207k; `underlair` r6 has Void Draconian at Lv 75/80/85 (76390 / 100940 / 124790 HP, 147-157 WeaponDps, one per level in the same cell, n = 0 respawn). Note `underlair` r1-r5 hold Void Draconians at Lv 25-65 (wiki list), they are ladders, not packs.
3. **Mobs that debuff / DoT / stun**: the data does not flag them structurally (`SkillEvents`, `Auras` exist per monster but are not summarized here). Candidates to check in a later pass: Frost Spirit and Icewing Terror (ice => slow), Hydra heads (chaos).
4. **Defense / dodge**: the Collector keeps `DodgeChanceSum` per monster level bucket in `CombatWorld.Monsters` (Ezrajal has a sample). Not analysed here: a dodge-heavy target would need its own pass.
5. **Dummies still useful as controls**: `classhall` r4g Mini Boss Dummy (Chaos 65, 50000 HP, 170) x3, n 807, `r4f` Elite Dummy (Human 55, 12500) x3, n 1394, for "same class, safe place" control runs (round 1 note, confirmed in data).

## E. Round 1 re-check with this lens

| Round-1 pick | Verdict now |
|--------------|-------------|
| `bloodtuskwar` r3 (Chaos 35, 3600-3700 HP) | **Drop for Lv 100**: Lv 35, HP 3.6k means every hit overkills; a Lv 100 account is "Level 17-40" content. Keep only if a low-level control is wanted. |
| `deadlines` r10 Eternal Dragon | **Weak**: 750k HP does not die in 3 min for 50 % of classes, respawn n 66, 5.1 s gap, access UNVERIFIED. Replace by B1 (Legion Fiend Rider) or A1. |
| `underlair` r7 ArchFiend | **Lethal** (7.2k avg hit on 3.1k HP), reach UNVERIFIED, only 24 visits. Keep as a hard-hitter row C3 but not a primary. |
| `frozenlair` r3 Legion Lich Lord | **Lethal** (7.9k avg hit); the cleanest data of the three (1151 samples) but gated by a challenge button. Keep as C2. |
| `icewing` Enter | **Reverse the verdict**: the 75+ "locked zone" is a level gate and a Lv 100 passes it. Lethal (avg 7.5k). C1. |
| (round 1) `classhall` r4g/r4h extras | Confirmed useful as controls (D5). |

## F. Recommended sampler set (data view, to be judged against Skeletron's and Calamitas' results)

1. **Pack, safe, clean numbers**: A7 `ruinedcrown` r6 (3 x Frenzied Mana Lv 70) + A8 `ruinedcrown` r10 (Calamitous Warlic boss) in one map.
2. **Pack with real HP and a medium hit**: A1 `hydrachallenge` h90 (3 x Lv 90, 207k) and its safe twin A2 h85 (3 x Lv 85, 189k).
3. **AoE / target-cap probe**: A4 `icestormunder` r2 (15 mobs); run it knowing the overkill bias.
4. **Medium-HP single boss**: B1 `legionarena` Boss (Lv 90, 207k, 2.5 s respawn) if the arena gate can be skipped.
5. **Hard hitters**: C1 `icewing`, C2 `frozenlair`, C3 `underlair` (survival depends on the class; the run must handle deaths).
6. **Not captured yet**: A14 `battlegroundf` (Lv 80-92 singles) for one probing run.

## Discoveries and open points

- **A Lv 100 passes every Lv 75+ "locked zone"**: round 1 rejected Icewing for a low-level char, it is valid now.
- **Overkill bias**: the two community farms (Frost Spirit 4300 HP, Ursice 3300, Icewing Terror 4150) have HP below one hit of a Lv 100: per-hit damage is clipped. They are good for kill-rate and AoE, poor for damage calibration. The sampler already stores `Combat.Hits` clipped or not? (unknown: verify before using these in damage calibration).
- **Lv 100 characters are fragile**: median max HP 3150 in the data vs Warlord Icewing 16-19k attacks.
- gamedata has no account type, no cell-level player count and no free-vs-member flag: "free" rests only on the wiki tag.
- `data\contrib\` does not exist in this worktree or the main folder; only `gamedata.json` (schema 10, 521 maps) was read.
- Wiki pages missing or empty: `light-guard-war`, `grim-gaol`, `ebon-dungeon`, `the-lima-city`, `legion-fiend-rider-monster`.
- Unverified year-round status: Icestorm Arena / Icewing (`frostval` tags), Call of Kathool (`aqwbirthday`), Legion Arena and Seven Circles (`staffbirthday`: a release tag, probably not seasonal).
- Nothing was walked in-game; every `UNVERIFIED` needs one test with a free Lv 100 account (join map, jump to cell).
