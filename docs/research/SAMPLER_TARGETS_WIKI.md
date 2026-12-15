# Sampler v4 boss targets, wiki-first (PLAN item 16, round 2)

Research only, 2026-12-15. No code changed. Bosses share only (single big-HP and hard-hitting Lv 80+); farm packs and odd mechanics are other developers' parts.
Rules applied: no race/boost reasoning, level-100 free account, year-round maps only.

## Method and sources

- Candidates came from the wiki's own tag indexes, not from `gamedata.json`: `https://aqwwiki.wikidot.com/system:page-tags/tag/_lv80`, `_lv85`, `_lv90`, `_lv95`, `_lv100`, `boss` (all Lv 80+ pages),
  plus the AQWG community leads (Icestorm Arena, Lost Ruins War, Celestial Arena, Scarletta...) given by the director. WebSearch found no boss list for free
  players (only the AQWG Ultra guide, which says Ultra bosses are 3-4 player content: excluded).
- Every row was read on the wiki: the monster page (tags, level, HP, attack damage ranges) and, for maps, the location page (tags, level text, screens, access text).
  ~80 requests, robots.txt read first (only `/*/p/*/p/` style paths disallowed), 3 s spacing, UA generic.
- Verdict words. **MAP-OK** = location page tagged `freeplayer`, no `member`/`seasonal`/event tag, no quest or level gate for entering with `/join`.
  **SCREEN** answers "is the boss's screen reachable by /join + jump without quest": the wiki almost never says which screen a monster is on
  or how a screen is reached (it only shows before/after images per quest). So SCREEN is **UNKNOWN** unless stated; quoted text is given where it exists.
  **GATED** = the wiki states a gate (quote). **EVENT** = an event/seasonal tag on the monster or map (excluded as not year-round).
- Tag `freeplayer` only means the page is open to free players. Tags `seasonal`, `frostval`, `staffbirthday`, `aqwbirthday`, `blackfriday`, `harvestday`, `friday13th`,
  `cybermonday`, `carnaval`, `summerbreak`, `indonesianday`, `brazilianday` on the monster page mark event versions: I treated them as not year-round (the wiki does not
  say whether the map stays open after the event, so this is a conservative reading).
- Important for "can a lv100 fight it 3 min": a Lv100 free character has about 5-8k HP (not measured here, no data used). Single hits above that kill in one hit. Damage ranges below are the wiki's.

## A. Recommended bosses (best first)

"Hit" = wiki attack damage range per hit. All are Lv 80+ unless marked. Race ignored.

| # | Map (`/join`) | Boss, Lv, HP | Hit | Map free/year-round | Screen reach | Verdict |
|---|---------------|--------------|-----|---------------------|--------------|---------|
| 1 | `hydrachallenge` | Hydra Head 90 (x3 heads at each of Lv 25,35,...,85,90; Chaos, 206,790 HP each) | 2,440-2,660 | freeplayer, no member/seasonal tag, "Quests: N/A" | Page lists one "Screen 1" with all head levels; access `/join hydrachallenge`; conditional pictures only for the Escherion quest and the Mobius/Dwarfhold/Arcangrove sagas (cosmetic states, not stated as gates) | MAP-OK; cell/screen of the Lv 90 heads UNKNOWN; best multi-target + hard-hitting + big-HP row. https://aqwwiki.wikidot.com/hydra-challenge , https://aqwwiki.wikidot.com/hydra-head-90 |
| 2 | `underlair` | Void Draconian Lv 75 / 80 / 85 (x1 each: 76,390 / 100,940 / 124,790 HP) | 331-431 | freeplayer, no gate text | Wiki lists screens 1-7 but not where each Draconian is; "Vasalkar's Lair leads in through a 'Tunnel in Screen 5'" | MAP-OK, screens UNKNOWN. Mid-HP, safe-ish ladder for lv100. https://aqwwiki.wikidot.com/void-draconian , https://aqwwiki.wikidot.com/underlair |
| 3 | `underlair` | ArchFiend DragonLord Lv 90, 668,280 HP (5 star, "Cannot be stunned") | 8,350-10,206 (Eye of Astaroth, Dragon's Charge) | freeplayer | Page gives no screen, "no text about doors, gates or Challenges" | UNKNOWN reach. One-shots a low-HP char (hit above 8k). Good for the "hard-hitting" measurement, not for 3 min survival. https://aqwwiki.wikidot.com/archfiend-dragonlord-monster |
| 4 | `deadlines` | Eternal Dragon Lv 90, 750,000 HP ("Cannot be stunned") | 2,277-2,783 (Pound, Blast) | freeplayer, tag `chaos`, level text "Town-Level 0 to 85", not seasonal | Map listed with 10 screens; access `/join deadlines`; before/after pictures tied to quests "Nigh Invincible", "Baby Steps", "Eternal Flame"... The wiki does not say which screen holds the dragon or whether a quest opens it | MAP-OK, screen UNKNOWN (quest-state pictures suggest possible quest gates). Best "big HP, survivable hit" single boss. https://aqwwiki.wikidot.com/deadlines , https://aqwwiki.wikidot.com/eternal-dragon |
| 5 | `manacradle` | The Mainyu Lv 95, 2,000,000 HP (tag `challenge`) | Auto 2,515-2,895; Finality "Current HP - 1" every 25 s (3 s charge, AoE 7; survivors get 0 damage 4 s) | freeplayer, "Town-Level 0 to 85", `/join manacradle` | Page: 10 screens, no per-screen access text; pictures change by quest ("Doggy Paddle", "Amethyst Memories", "In The Eye", "Cognitive Dissonance") | MAP-OK, screen UNKNOWN. HP 2M is the largest regular single target found; Finality does not kill (HP-1). https://aqwwiki.wikidot.com/the-mainyu , https://aqwwiki.wikidot.com/mana-cradle |
| 6 | `manacradle` | Malgor (Monster)(2) Lv ~80 on the map (the (1) page, Lv 99, 406,700 HP, is the quest-fight version "cannot be killed") | not listed for (2) | same as row 5 | same as row 5 | UNKNOWN (page tagged `_lv80` in the Lv 80 index; HP/damage of version (2) not read). https://aqwwiki.wikidot.com/malgor-monster-1 |
| 7 | `thevoid` | Reaper Lv 85, 507,750 HP (undead, aggressive on movement, "Cannot be stunned") | 1,102-1,348 | freeplayer, `Quests: N/A`, no gate text, no seasonal text | Entrance screen via `/join thevoid`; other screens "Walk west"; "Travel East: Doesn't work. It shows 'Choose a fight from The Reaper!'" - so the Reaper fight is started from The Reaper NPC (an interaction, not a plain jump) | Map OK; Reaper screen = UNKNOWN (NPC "Choose a fight"). https://aqwwiki.wikidot.com/the-void , https://aqwwiki.wikidot.com/reaper |
| 8 | `thevoid` | Nightbane Lv 100 ("Void Nightbane" screen), 500,000 HP, tags `challenge`, `bossshield` (single hit capped at 10,000) | Dire Wound 800-930 true AoE every 2 s; Bloodstained Claw 49 % target HP; Dracopyre Dive: Current HP - 1 every 12 s | freeplayer | "Void Nightbane: Walk west" from the entrance, no quest text | Screen reach looks quest-free (walk west), but the fight is lethal by design: the character will die often. Use only to read boss damage and boss shield, not 3 min DPS. https://aqwwiki.wikidot.com/nightbane , https://aqwwiki.wikidot.com/the-void |
| 9 | `frozenlair` | Legion Lich Lord Lv 85, 848,160 HP (undead) | 14,713-17,983 (Chain Tornado, Summon Gust) | freeplayer, no seasonal tag | Wiki: `"Click on the 'Challenge' and then 'Go to Challenge' button from Legion Lich King on Screen 1 to access this screen."` (it does not say which screen the Lich Lord stands on, nor that the screen is the challenge one) | GATED by the Challenge button of Legion Lich King (NPC), probably; one hit kills. https://aqwwiki.wikidot.com/frozen-lair , https://aqwwiki.wikidot.com/legion-lich-lord-monster |
| 10 | `icewing` | Warlord Icewing Lv 100, 978,350 HP (5 star) | 16,072-19,644 (Icy Slash, Screech) | freeplayer + `locked`; monster page tagged `frostval` (seasonal-themed drops and quests) | Wiki: `"Only accessible to players level 75 and above."` (lv100 passes); access `/join icewing`, or the Warlord Icewing button of the NPC, or "East of Screen 22" of Icestorm Arena | Level gate is met by lv100; frostval tag means year-round status is UNKNOWN; community guide: group content, hit is above a lv100 free HP pool (not solo feasible). https://aqwwiki.wikidot.com/icewing , https://aqwwiki.wikidot.com/warlord-icewing-monster |
| 11 | `streamwar` (Timestream War) | Second Speaker Lv 90, 1,000,000 HP (elemental, "Cannot be stunned") | 1,823-2,228 | freeplayer, tag `war`, "War-Level 0 to 85", seasonal not stated | Screens 1-6; access `/join streamwar`; text: `"Must have completed the 'Proportional Retaliation' quest"` and `"Must have completed the 'Growing Pains' quest"` to access a screen (screen not labelled) | GATED/UNKNOWN: two quest-gated screens, the boss screen may be one. Lock war map level cap 85 may also apply. https://aqwwiki.wikidot.com/timestream-war , https://aqwwiki.wikidot.com/second-speaker |
| 12 | `shadowgrove` | Titan Shadow Dragonlord Lv 80, 170,050 HP | 345-390 | freeplayer, tag `war`, "Town-Level 0 to 80" | Screens 3-5 / 7-10 / 11 unlock by war meter 25 / 75 / 100 %; quest gates for Screen 6 ("Mega Dragonlord Medals") and Screen 10 ("Mutant Dragon Oil") are inferred, boss screen not stated | GATED/UNKNOWN (war meter, a shared server counter). https://aqwwiki.wikidot.com/shadowgrove , https://aqwwiki.wikidot.com/titan-shadow-dragonlord |

## B. Checked and rejected (reason from the wiki)

| Map / boss | Lv, HP, hit | Why | URL |
|------------|-------------|-----|-----|
| `flameusurper` Kolr, Usurper of Flames | 90, 3,000,000, mostly 77-187 | Level gate ok ("Only accessible to players level 80 and above") but GATED: `"'Challenge Boss' button from Aleister"` at Rubedo Peak and `"Must complete 'Wave Goodbye' to progress"`. Best HP/safe-damage ratio if the gate is ever passed | https://aqwwiki.wikidot.com/flame-usurper , https://aqwwiki.wikidot.com/kolr-usurper-of-flames |
| `celestialarena` Aranx | 90, 626,330, 330-385 | GATED: Celestial Arena D is reached through the portal on Screen 2 only with an Aranx quest accepted ("Going through the portal without a quest accepted will result in nothing."); also tagged `staffbirthday` and an Event Hub (September) button | https://aqwwiki.wikidot.com/celestial-arena , https://aqwwiki.wikidot.com/aranx-monster |
| `legionarena` Legion Fiend Rider | 90, 206,790, 1,062-1,298 | EVENT: `staffbirthday` tag; "Event Hub" button with a seasonal icon; screen not stated | https://aqwwiki.wikidot.com/legion-arena |
| Four Harbingers (map name not read) Mors | 90, 600,000 | `staffbirthday`; "Aura of Death applies Execute: attacks instantly kill players below 100% HP" (cannot be fought) | https://aqwwiki.wikidot.com/mors |
| Ultra/challenge: Champion Drakath (20M), Dage the Dark Lord (6.5M), Kezeroth (26M), Queen Iona, Batara Kala, God of the Depths (40M), Devastator Deimos, Kasuko (5M, seasonal) | 80-100 | `challenge` + `bossshield` + instant-kill/HP-1 mechanics, event tags (`seasonal`, `staffbirthday`, `frostval`, `aqwbirthday`), or party content (AQWG Ultra guide) | tag index pages above |
| `lostruinswar` Diabolical Warlord | 25, 82,100, 81-98 | A level-25 boss on a war map "Dungeon-Level 0 to 65" (screen unlocked by war meter 100 %); too low for lv100 | https://aqwwiki.wikidot.com/lost-ruins-war |
| `chaoswar` High Chaos Knight | 39, 34,040 | Level 39 | https://aqwwiki.wikidot.com/high-chaos-knight |
| Hollowborn Challenge: Nameless Dragonlord (85, 600k, 1.5-1.8k), The Darkdweller (90, 750k, 2.3-2.8k) | | Both tagged `blackfriday` (event); map name not read | https://aqwwiki.wikidot.com/nameless-dragonlord , https://aqwwiki.wikidot.com/the-darkdweller |
| Devourer of Souls (85, 848,160, 8,829-10,791), Evil ArchMage Brentan (80), Dark Boitata (85), Meatmongous (70), Technocaster Rogue (90), Boto (90), Frozen Pyromancer (85) | | Event tags (`seasonal`, `staffbirthday`, `aqwbirthday`, `carnaval`, `harvestday`, `cybermonday`, `brazilianday`) | monster pages |
| `icestormarena` Icewing Terror 95 (4,150 HP), Ice Giant 90 (3,980 HP) | | Tiny HP (a single swing) and `frostval` tag; the arena also lists gates: "Must be Level 35 to access this screen" (9-12), 55 (13-16), 75 (17-20), "Level 75+ recommended"; below the level gate the game sends you to an "Insufficient Level" screen | https://aqwwiki.wikidot.com/icestorm-arena |
| Kathool (41/45/50), Escherion (15), Ledgermayne (34), Vordred (66, "cannot be killed"), Xiang (65), Onyx Lava Dragon (45, 116,830) | | Too low a level for lv100 or not killable; Onyx Lava Dragon is the Vasalkar's Lair mini-boss, kept only as a low-level fallback | monster pages |
| Dage the Evil (Monster)(1) Lv 66, 666,666 HP | 711-867 | `staffbirthday` tag, Siege Fortress location not read | https://aqwwiki.wikidot.com/dage-the-evil-monster-1 |

## C. Answers on the round 1 UNVERIFIED rows

| Row | Result |
|-----|--------|
| `underlair` r7 ArchFiend DragonLord | Page and monster page: no screen, no gate text. Still UNKNOWN. The hit is 8,350-10,206: instant kill for a normal lv100, so use it to read the boss's damage, not to survive. |
| `frozenlair` r3 Legion Lich Lord | The only access text is the Challenge button note (quoted above): GATED by an NPC button (Legion Lich King), not a plain jump. Hit 14.7k-18k. |
| `deadlines` r10 Eternal Dragon | Map free, 10 screens, no per-screen text; quest-state pictures only. UNKNOWN. Hit 2.3-2.8k, 750k HP: the best-sized boss. |
| `manacradle` r9 Malgor / r10 The Mainyu | Same: UNKNOWN per screen. Level range text "Town-Level 0 to 85" does not stop a lv100. Mainyu: 2M HP, hit 2.5-2.9k. |
| `icewing` Warlord Icewing | Level 75+ is a gate the lv100 passes. 978,350 HP, hits 16-20k: not solo feasible for a free lv100 (community guide says group; wiki gives no solo advice). Keep as optional damage-read only. |

## D. Gaps and what a human must check once

- No wiki page names the cell of any of the bosses above. The only way to settle SCREEN is one walk-through with a free level-100 account: `/join` the map, jump to each cell, see whether the boss is there and whether a quest message ("Must complete ...") appears. The Collector already reports the real cell/pad per MonMapID once the monster is seen.
- Order of value from this round: (1) `hydrachallenge` Hydra Head 90 (3 targets, 2.5k hits, no quest text anywhere), (2) `deadlines` Eternal Dragon, (3) `manacradle` The Mainyu, (4) `underlair` Void Draconian 75/80/85 + ArchFiend DragonLord, (5) `thevoid` Reaper and Nightbane.
- Not fetched (requests left ~15): Nulgath, Sepulchure, Kimberly and other "story" bosses (usually gated by sagas), `towerofmirrors` Scarletta, `mountdoomskull`, `darkthronehub`, `battleoff`, `darkally`, `tachyon`, `archmage`.
- Credit: all data are AQW Wiki (aqwwiki.wikidot.com) pages and tag indexes; the AQWG community site (sites.google.com/view/aqwg-net) gave the Ultra-boss warning and the Icewing "group" note.
