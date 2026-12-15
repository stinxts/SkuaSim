# Sampler v4 targets, round 3: soft-hitting, high-HP, survivable (PLAN item 16)

Research only, 2026-12-15. No code changed. Goal (director's rule): the class must SURVIVE a 3-minute phase; the target does not have to die.
Rules applied: free account lv100, no boosts, year-round maps only, no race reasoning, soft hits (< ~600 per hit), no one-shots, no instant-kill / HP-1 / percent-of-current-HP chains, no mandatory kill phases.

## Method and sources

- Candidates: the director's list (from `data\gamedata.json`) plus a scan of the same file (Lv 60-100, HP >= 90k, 204 monsters; low `WeaponDps`; `Respawn.Samples` = how often players really killed it).
  Numbers (level, HP, cell) in the tables are cross-checked with gamedata; hits are the wiki's.
- Every row read on `aqwwiki.wikidot.com`: the monster page (tags, level, HP, attack ranges, mechanics) and the location page (tags, level text, screens, gate text). ~95 requests, robots.txt read first
  (only `/*/p/*/p/` style paths disallowed), 3 s spacing, generic UA. WebSearch found nothing useful (no AQW boss list for free players).
- Verdicts: **SAFE-FREE** = map `freeplayer`, no seasonal/event tag, no quest/level/NPC-button gate text for the boss, hits soft. **SAFE-FREE (caveat)** = same, but the page has a gate sentence that is not mapped to a screen, so one walk-through must confirm the boss cell.
  **GATED(by what)** = a quoted gate. **EVENT** = `staffbirthday`, `aqwbirthday`, `frostval`, `seasonal`, `aprilfools`, `tlapd` tag on the monster or map (treated as not year-round, as in round 2). **TOO-HARD** = hits/mechanics fail the soft rule.
  The wiki rarely says which screen a monster stands on, so "SCREEN" stays a caveat: the Collector's cell per MonMapID (gamedata cell column) is the better evidence that players do stand there.
- Raw hit/cooldown is not enough to say a class lives 3 min (armor, dodge and healing are not modeled here); the point of the ranking is the lowest hit size with the biggest HP.

## A. Ranked SAFE targets (bosses / mini-bosses)

| # | `/join` (cell) | Boss, Lv, HP (gamedata) | Wiki hit | Free / year-round | Screen / gate | Respawn samples | Verdict |
|---|----------------|-------------------------|----------|-------------------|---------------|-----------------|---------|
| 1 | `magnumopus` (r2) | Flame of the Beyond Lv 69, 1,500,000 | Opus Flames 99-121 true AoE per 3 s (+DoT growing 25 s); Cremation 25 % of current HP per 9 s (never kills alone); "Flames of the Beyond" 1,183-1,446 only on players in the glowing zone, 4 s charge every 20 s | location tags `freeplayer`, no event; level text "Town-Level 65 to 100"; monster tags `worldboss`, `5star`, no event | "No gate or lock text"; `/join magnumopus`; only 2 screens, the boss is the only listed monster | 427 | SAFE-FREE. Biggest HP, soft base hit. Risks: the glow-zone hit (1.2-1.4k, avoidable only if the bot moves), Burning Ward reflects 100 dmg per hit back to the attacker for 6 s after a Flames hit, Safeguard blocks 20k. https://aqwwiki.wikidot.com/flame-of-the-beyond , https://aqwwiki.wikidot.com/magnum-opus |
| 2 | `hydrachallenge` (h85) | Hydra Head 85 Lv 85, 188,620 (x3 heads) | Bite 320-500, Water Blast 320-500 | `freeplayer`, "Quests: N/A", no event tag | One screen lists all heads (25-90); no gate text, no "locked"/"must complete" (toggle headings are only Escherion / Chaos Sagas cosmetic states) | 78 | SAFE-FREE. Do NOT use h90 (2.4k hits, round 2). https://aqwwiki.wikidot.com/hydra-head-85 , https://aqwwiki.wikidot.com/hydra-challenge |
| 3 | `hydrachallenge` (h75) | Hydra Head 75 Lv 75, 172,940 (x3) | Bite 340-390, Water Blast 335-390 | as row 2 | as row 2 | 0 | SAFE-FREE. https://aqwwiki.wikidot.com/hydra-head-75 |
| 4 | `hydrachallenge` (h65) | Hydra Head 65 Lv 65, 133,880 (wiki says 113,880: typo, gamedata wins) (x3) | Bite 310-360, Water Blast 307-375 | as row 2 | as row 2 | 0 | SAFE-FREE. https://aqwwiki.wikidot.com/hydra-head-65 |
| 5 | `noxustower` (r15) | General Goldhammer Lv 65, 179,260 | Holy Blast 307-373, Holy Smash 307-373 | location `freeplayer`, "Town-Level 0 to 85", no event | No locked/challenge text. "Defeat all enemies to continue." under 4 screenshots and Hammer Time / Spellbound quest-state images, not mapped to screens | 742 | SAFE-FREE (caveat: screen 15 behind the clear-the-room rule? unmapped). https://aqwwiki.wikidot.com/general-goldhammer , https://aqwwiki.wikidot.com/noxus-tower |
| 6 | `sloth` (r13a) | Phlegnn Lv 75, 221,220 | Toxic Spit 290-350, Toxic Splash 290-350 | location `freeplayer`, "Dungeon-Level 0 to 65", no event | No must-complete/locked text; only notes that other bosses are fought by clicking goo/Castellum | 808 | SAFE-FREE. https://aqwwiki.wikidot.com/phlegnn , https://aqwwiki.wikidot.com/sloth |
| 7 | `greed` (r16) | Goregold Lv 75, 221,220 | Ice Breath 332-405, Ice Dive 332-405 | location `freeplayer`, no event | "Must have completed the 'Die Angry' quest to access this screen." (screen not named; the map has 17 screens) | 207 | SAFE-FREE (caveat: which screen needs "Die Angry"). https://aqwwiki.wikidot.com/goregold , https://aqwwiki.wikidot.com/greed |
| 8 | `lust` (r14) | Lascivia Lv 75, 151,000 | Dimensional Explosion 334-404, Vortex Flame 334-404 | location `freeplayer`, no event | "Must defeat every monster to go to the next room." (several screens); quest-state images only | 679 | SAFE-FREE (caveat: clear-the-room rule). https://aqwwiki.wikidot.com/lascivia , https://aqwwiki.wikidot.com/lust |
| 9 | `dreadrock` (r8) | Azal the Infernal Lv 80, 170,050 | Dark Blast 342-413, Dark Stab 342-413 | location `freeplayer`, no event tag (an Event Hub icon only) | No lock/level text; images "Before/After completing the 'Battle Azal' quest" and a "Battle Again" button on the NPC: the fight may be started from the NPC | 0 | SAFE-FREE (caveat: fought via quest/NPC button?). https://aqwwiki.wikidot.com/azal-the-infernal-monster , https://aqwwiki.wikidot.com/dreadrock-citadel |

Rows 1-6 are the strongest. Rows 7-9 each carry one unmapped gate sentence. Per-screen reach for all nine: one human walk-through (join, jump to the cell, read the server message).
A level-100 free character should be far above every level text here (all max 85-100).

## B. Soft packs (>= 3 monsters in a cell, Lv 60-100)

| # | `/join` (cells) | Pack, Lv, HP | Wiki hit | Gate / free | Verdict |
|---|-----------------|--------------|----------|-------------|---------|
| P1 | `hydrachallenge` (h65 / h75 / h85) | the 3 heads of one level are the pack (x3 each, 114-189k HP each) | 307-500 per head | same as A rows 2-4 | SAFE-FREE. Three heads hit at once, so incoming per second is about 3x a single boss; use h65 first. |
| P2 | `timekeep` (r2, r3, others) | Decaying Locust x5 (Lv 65, 5,000 HP), Distorted Imp x4 (Lv 65, 6,000 HP), Mumbler x4 (Lv 65, 8,000 HP, gamedata dps 57), Mana-Burdened Mage x4 (Lv 65, 3,000 HP) | Locust 257-314; Imp 223-272; Mumbler and Mage pages not read | location `freeplayer`, "Town-Level 0 to 85", no event; only quest-state images (Guilt Complex, Distractions, Dog Bites Back, Advanced Age, Canaries on Edge) and no must-complete text | SAFE-FREE (caveat: screen reach). Same map holds Mal-formed Gar (r9, 999-1,221 per hit): stay out of r9. https://aqwwiki.wikidot.com/time-keep , https://aqwwiki.wikidot.com/decaying-locust , https://aqwwiki.wikidot.com/distorted-imp |
| P3 | `fireavatar` (r2, r3, r4, Enter) | Shadefire Major x4 (Lv 65, 12,500 HP), Shadefire Colonel x3 (Lv 65, 12,500), Shadefire Cavalry x4 (Lv 65, 7,500), Shadefire Elemental x3 and Living Shadowflame x3 (Lv 65, 17,000) | Major 288-352; others not read (gamedata dps 99-199 = same band) | location `freeplayer`, "Town-Level 0 to 85", no locked/war/challenge text; only quest-state images (Elemental Backup, Avatar of Fire, Path of Flame, Thermal Energy) | SAFE-FREE (caveat: Colonel/Cavalry hits unread). Same map has hard bosses: Avatar Tyndarius (1,424-1,741, cell r9), Fire Orb (797-974), Elius Lv 75 (896-1,095): never send the bot to r5/r9. https://aqwwiki.wikidot.com/fire-avatar , https://aqwwiki.wikidot.com/shadefire-major |
| P4 | `sloth` | Snotgoblin x8, Plague Zombie x8, Wandering Plague x8 (levels and hits not read) | UNKNOWN | as row 6 | UNKNOWN until monster pages are read (3 requests). Lead only. |

## C. Checked and rejected

| Map / boss | Lv, HP | Why (wiki) | URL |
|------------|--------|-----------|-----|
| `cryowar` Super-Charged Karok | 65, 125,000, 358-438 | EVENT: location and monster tagged `frostval`. Level text "Dungeon-Level 0 to 65", no gate text, but not year-round | https://aqwwiki.wikidot.com/cryostorm-war-location , https://aqwwiki.wikidot.com/super-charged-karok |
| `abyssalzone` The Ashray (ocean series) | 63, 260,000 | TOO-HARD: Auto Attack 800-900 per 2.25 s and Flesh Eater 800-900 AoE per 5 s. Map screens change by quests "Suckered Blockade", "The Hidden Corpse", "In the Grip of Justice", "Together as One" (images; no gate sentence), so GATED/UNKNOWN. Other ocean bosses (`midnightzone`, `twilightzone`, `sunlightzone`, `trenchobserve`, `ashray`) NOT read: same chain, likely the same 800+ hits | https://aqwwiki.wikidot.com/the-ashray , https://aqwwiki.wikidot.com/abyssal-zone |
| `darkally` Underfiend | 80, 135,500, 427-523 | EVENT: monster and map tagged `staffbirthday`; also "Must have completed the 'Cleanse the Shadows' quest to access this screen." | https://aqwwiki.wikidot.com/underfiend , https://aqwwiki.wikidot.com/dark-ally |
| `lightguardwar` Extreme Noxus (2) | 90, 290,690, 364-446 | GATED: "Click on the 'Challenge' and then 'To Battle' buttons from Noxus (NPC) to access this screen." (gamedata cell is `Noxus`); also "Screen 6/11 unlocked when the War Meter reached 50 % / 100 %" (Sigrid Sunshield r10, Lightguard Engine "Siege" cell are war-screen candidates). Softest hit of the Lv 90 bosses, but only via NPC | https://aqwwiki.wikidot.com/extreme-noxus-2 , https://aqwwiki.wikidot.com/lightguard-war-location |
| `infernalspire` Malxas | 65, 133,880, 128-158 | EVENT + GATED: map tagged `staffbirthday`, "(must have completed /lostruinswar to access)" | https://aqwwiki.wikidot.com/malxas , https://aqwwiki.wikidot.com/infernal-spire |
| `ivoliss` Ivoliss | 65, 133,880, 191-235 | EVENT: monster tagged `staffbirthday` (location page not read) | https://aqwwiki.wikidot.com/ivoliss-monster |
| `aqw3d` Nightlocke Axe | 65, 133,880, 306-368 | EVENT tag on the map: `aprilfools` (`freeplayer`, no gate text, 25 screens, bosses Axe/Blade/Staff). Soft and plain-joinable; exclude only if the director reads `aprilfools` as seasonal | https://aqwwiki.wikidot.com/nightlocke-axe , https://aqwwiki.wikidot.com/3d-battleon |
| `sevencircles` Luxuria / Gluttony / Avarice | 70-80, 109-176k, Luxuria 531-649 | EVENT + GATED: map `staffbirthday`; "Must have completed the 'Lest Ye Be Destroyed' quest to access this screen." and "Glutton for Punishment" | https://aqwwiki.wikidot.com/seven-circles |
| `shadowvoid` Fragment of Doom | 80, 326,430, 342-418 | EVENT: monster tagged `aqwbirthday` (location page not read) | https://aqwwiki.wikidot.com/fragment-of-doom |
| `wrath` / `dragonbone` Gorgorath | 70, 104,540, 320-391 | GATED: wrath "Must have completed the 'Find the Jewel' quest" and "'Defeat Droghor the Screecher!'"; dragonbone "Must have completed the 'Open the Door' / 'Unlock the Door' quest" and "Must defeat all enemies to advance" | https://aqwwiki.wikidot.com/gorgorath , https://aqwwiki.wikidot.com/wrath-location , https://aqwwiki.wikidot.com/dragon-bone |
| `icedungeon` Shade of Kyanos / Abel | 65 / 60, 120k / 110k, 333-407 | EVENT + GATED: map and monster tagged `frostval`; "Complete 'Freeze Frame' / 'Glace's Trial' / 'Abel's Trial' to pass", "You must complete 'The Final Trial' to pass" | https://aqwwiki.wikidot.com/ice-dungeon |
| `guardiantree` Terrane | 65, 133,880, 310-370 | GATED: "This screen can only be accessed after completing the 'Take Down Terrane' quest." (NPC "Battle Again" teleport) | https://aqwwiki.wikidot.com/guardian-tree |
| `yasaris` Serepthys | 65, 996,660, 125-160 | GATED: "Must have completed the 'Battle Serepthys' quest to unlock this screen." plus Offering quests. Best HP/hit ratio on the whole list if the gate were ever passed | https://aqwwiki.wikidot.com/serepthys-monster , https://aqwwiki.wikidot.com/yasaris |
| `towerofdoom10` Slugbutter | 70, 600,000, 32-64 | EVENT + GATED: monster `staffbirthday`; "Must have completed the 'Defeat Dread Fang' quest to access this map." (Poison Cleave 32-48 would be the softest boss of the list) | https://aqwwiki.wikidot.com/slugbutter , https://aqwwiki.wikidot.com/tower-of-doom-10 |
| `doompirate` Commander Gallaeon | 70, 1,000,000, 110-200 | EVENT + mandatory kill: `tlapd` (Talk Like a Pirate Day) tag; "Damage afflicted to Commander Gallaeon is reduced to 0 unless all 8 Hydra Crews are defeated." | https://aqwwiki.wikidot.com/commander-gallaeon , https://aqwwiki.wikidot.com/doom-pirate |
| `dragonroad` Super Dragon Twig | 65, 315,520, 128-149 | GATED + member: "Must have an Upholder badge to access this map."; no `freeplayer` tag | https://aqwwiki.wikidot.com/dragon-road |
| `innershadows` Krahen | 80, 256,450, 428-523 | GATED: "Must have completed the 'Follow the Trail' quest to access this screen." for the last screen (Krahen r9) | https://aqwwiki.wikidot.com/inner-shadows |
| `seavoice` Voice in the Sea | 65, 1,200,000 | TOO-HARD: Tentacle Shock 50 % of current HP per 2 s, Tidal Wave 70 %, Voice of the Sea 95 % of current HP | https://aqwwiki.wikidot.com/voice-in-the-sea |
| `mountmaleno` Idalion | 67, 630,000 | TOO-HARD: Putrescent Bite 974-1,192; Breath 75 % of current HP | https://aqwwiki.wikidot.com/idalion |
| `timekeep` Mal-formed Gar | 75, 600,000 | TOO-HARD: 999-1,221 per hit | https://aqwwiki.wikidot.com/mal-formed-gar |
| `castleeblana` Leanan Sidhe | 65, 750,000 | TOO-HARD: Auto 720-880, Essence Drain 1,080-1,320 | https://aqwwiki.wikidot.com/leanan-sidhe-monster |
| `balemorale` Queen Victoria | 63, 300,000 | TOO-HARD: Armor Piercer 998-1,213 AoE | https://aqwwiki.wikidot.com/queen-victoria-monster |
| `frozensoul` Frozensoul Queen | 100, 283,060 | EVENT + TOO-HARD: `frostval`, `seasonal`; 1,125-1,365 | https://aqwwiki.wikidot.com/frozensoul-queen-monster |
| `fireavatar` Avatar Tyndarius 1.5M, Fire Orb 300k, Elius 500k | 70-80 | TOO-HARD: 1,424-1,741 / 797-974 / 896-1,095 (map itself is fine, see P3) | https://aqwwiki.wikidot.com/avatar-tyndarius |
| `flameusurper`, `coldthunder`, `atlaskingdom`, `streamwar`, ultra/challenge bosses | | Round 2: quest/NPC-button/war-meter gates, event tags or lethal mechanics | SAMPLER_TARGETS_WIKI.md |

## D. Not read (requests ran out): leads for a later round

- Monster pages not read: Jon S'NOOOOOOO (`snowmore` r7; the slug `jon-s-noooooooo` is 404, find it from the location page), Lady Noelle, Sparagmos, Leviathan, Marine Snow, Seafoam Elemental (ocean series, see the Ashray row), Queen of Monsters (`transformation` r9, slugs `queen-of-monsters-monster-1` / `-2`), Idea of a Champion, Luma Dragon Twins, Rigaud & Cassie, Taro Blademaster, Calamitous Warlic, Ezrajal / The Engineer / The Warden (`timeinn`), Desoloth the Final (`dragonchallenge`), Mad Morsel, Dethrix, Jaaku, Maloth, Nagami, Jalnar, Killek Deadchewer, Argo.
- Pack leads from gamedata, not read: `thelimacity` Drow Soldier / Maleno Match, `fortluma` Lightguard Elite, `mountmaleno` Maleno Elemental (Lv 66, 22,000 HP) + Draconian Bandit, `castlegaheris` Elemental Hybrid (21,000 HP), `loughshine`, `liatarahill`, `ruinedcrown` Frenzied Mana. All are Lv 60-70 and low `WeaponDps`.
- `streamwar` r3a (Mumbler / Decaying Locust / Distorted Imp, same monsters as Time Keep): not used, round 2 found war-meter and quest gates there; Time Keep is the same trio without them.

## E. What a human must check once

1. Walk `hydrachallenge`, `magnumopus`, `noxustower`, `sloth` with a free lv100: `/join`, jump to the cell (h65/h75/h85, r2, r15, r13a), confirm the boss is there and no "Must complete" message appears; same for `timekeep` r2/r3 and `fireavatar` r2-r4 packs.
2. Rows 7-9 (greed r16, lust r14, dreadrock r8) also need the one-time check of their gate sentence.
3. The wiki gives no cooldowns for several bosses, so a damage-per-second estimate is not possible from it; the first sampler run's survival is the real test.

Credit: all data are AQW Wiki pages (aqwwiki.wikidot.com) and their authors; gamedata cross-check from the testers' Collector data.
