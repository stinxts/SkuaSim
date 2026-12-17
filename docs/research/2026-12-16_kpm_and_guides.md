# KPM (kills per minute) and AQW guides - facts and numbers, 2026-12-16

Sections 1-6: facts collected by Skeletron (Sonnet). Section 0: the director's check, analysis and proposal (Opus); where they
differ, section 0 wins. Nothing here has changed the simulator.
Scripts (read-only on data/gamedata.json): `C:\Users\lucas\AppData\Local\Temp\claude\s\966635983542\scratchpad\kpm.py`
and `...\scratchpad\k2.py` (run with `python -I`, from the repo root; k2 reads the json that kpm.py writes).

## 0. Director's analysis (2026-12-16)

**Conclusion: the user is right, DPS alone misleads.** Single-target DPS ranks classes very differently from kills per minute (KPM)
on packs, and the KPM of a class depends on the monster's HP and on how many monsters share the cell. KPM must be reported per
(HP, pack size), next to DPS, never as one number per class.

### 0.1 Corrections to the collected numbers
- **Shared kills.** The four w41453 entries (Blaze Binder 70.7, Dragon of Time, Lord of Order, StoneCrusher) have own damage / HP of
  0.25-0.42: other characters did most of the damage. They are not a weapon effect. Rule: an entry under about 1.0 is a shared kill
  and is left out (107 clean entries of 40 classes remain).
- **Time.** The last unfinished window of a phase is never stored (17 of 18), so kills / (windows x 10 s) is about 6 % too high:
  multiply by 170/180. A pause of 10 s or more is not in the windows either, so a class that stalls looks better than it is.
- **Overkill** (own damage / HP of dead monsters) is exact, not an upper bound: only fights that ended in a death are in it.
- **KPM repeats well:** for the 27 classes with 3 or more weapons highest and lowest differ by 10 % or less in 20 (Blaze Binder 29.9 / 29.9 / 29.6), most in Barber, Arachnomancer and Evolved Shaman (31-36 %).

### 0.2 KPM by monster HP, about 100 classes (the old sampler's /classhall rooms, v3)
KPM = 60 x DPS / (HP x overkill). Windows as denominator, not corrected by 170/180; 10 windows or more; no shared entry.
Respawn is about 2.5 s, so the ceiling is about 73 KPM with 3 monsters and 146 with 6.

| Class | Single-target DPS (rank) | 6 x 4,000 HP (rank) | 3 x 12,500 HP | 3 x 50,000 HP (rank) |
|---|---|---|---|---|
| Void Highlord | 15,855 (3) | 19.1 (44) | 17.0 | 7.4 (15) |
| LightCaster | 9,348 (8) | 17.5 (56) | 13.2 | 4.9 (31) |
| Legion Revenant | 9,694 (7) | 51.9 (8) | 33.7 | 15.3 (5) |
| Dark Lord | 5,720 (26) | 66.5 (2) | 35.6 | 13.4 (6) |
| Chaos Slayer Cleric | 6,537 (19) | 67.3 (1) | 30.9 | 20.5 (1) |
| Eternal Inversionist | 3,538 (44) | 56.2 (7) | 22.2 | 4.1 (45) |
| Shaman | 6,631 (16) | 44.9 (14) | 34.9 | 4.6 (35) |
| Blaze Binder | 1,858 (74) | 39.6 (15) | 20.9 | 6.5 (19) |
| ShadowScythe General | 1,716 (76) | 51.8 (9) | 15.2 | 3.6 (51) |
| Median of all classes | - | 17.6 | 12.0 | 3.5 |

Rank correlation of KPM with single-target DPS: 0.43 (6 x 4,000), 0.45 (3 x 4,000), 0.59 (3 x 12,500), 0.77 (3 x 50,000).

Caveats: the 4,000 and 50,000 HP dummies are **Chaos**, the 12,500 HP ones **Human**, the Testing Dummy **Dragonkin**, so the Chaos
Slayer classes (first two) and the Dragonslayers (single target) may be inflated. On the raceless Frost Spirits the Chaos Slayers are still 2nd to 5th.
These rooms mix weapons, boosts included (v3 did not remove them). Sampler v5 (icestormunder, no boosts) is the clean reference, but has
only one HP value.

### 0.3 What decides KPM
1. **Targets per skill**: the classes that rise most from DPS rank to KPM rank hit 3-7 targets.
2. **Overkill**: a 4,000 HP monster costs 1.3 to 3.2 times its HP. More DPS beyond the one-hit point adds no kills.
3. **Monster HP**: it changes the ranking (Eternal Inversionist 7th at 4,000 HP, 45th at 50,000).
4. **Respawn x monsters in the cell**: best classes reach about 70 % of the ceiling with 3 monsters, so there the room is the limit, not the class.
   With 15 Frost Spirits the ceiling is about 361 and nothing comes close.
5. **Time without attacking** (travel, waiting, quest turn-ins): a script's real KPM also contains it; a class comparison must not.

### 0.4 Verdicts on the collected facts
- **DoTs cannot crit** (official): adopt. The simulator lets DoT ticks crit for classes without captured data (`SimWorld.Auras.cs:392`).
  Not proven with our own data yet.
- **Class points per level gap:** our measured rule (-10 % per level beyond 10, floor 5 %) stays; the 2017 guide's 5 % is outdated.
- **Reward boosts multiply** (nandixer): refuted by our data (210 gold x 2.5 = 525, `StatEngine.cs` `RewardBoosts`). They add up.
- **Enhancement traits:** already in `StatEngine` with the official values, except Elysium (simulator 500-2250 %, official page as read 250-1125 %): read the page again before changing it.
  Procs are averaged into DPS factors there, so a trait that hits 2 targets or every slot use does not show its effect on packs.
- **Same-type damage boost: open, the user decides.** Official 2018 note and a 2020 forum answer: the last equipped item wins. User rule and two community
  pages: the highest wins. One-minute test: same dummy and `iRng` 0 weapon, wear a high and a low boost of the same type, equip the low one last, compare the hit.
- **Player buffs add, enemy debuffs multiply** (community, 2017): agrees with the AQW Advanced Mechanics site.

### 0.5 Proposal (waits for the user's approval)
1. **KPM in the run report and the UI (S).** `SimulationReport` has kills and virtual time already: add total KPM, KPM while fighting (without travel and
   waiting), KPM and average kill time per monster, overkill, and "limited by respawn" when the room is the ceiling.
2. **Farm check in `class-accuracy` (M).** Simulate 15 Frost Spirits of 4,300 HP with the class's farm rotation and compare KPM and overkill with the sampler v5
   farm phases. Today only single-target DPS is validated, so nobody knows whether simulated farm speed is right.
3. **Fix what step 2 shows (size unknown).** Suspects: trait procs on packs, target choice, overkill, DoT crits.
4. **Class table: DPS plus KPM by HP and pack size (M)**, from captured data, with sample size and source; shared kills left out.
5. **One more farm target in a later sampler round (M, user runs it):** a raceless or race-neutral pack of 20,000-50,000 HP, no boosts. Not now: the v5.1 run goes on.

## 1. KPM definition and method

KPM = Fights.Fights / (Fights.Windows x 10 s) x 60, from `Classes[name].BenchRooms["icestormunder|r2|4019|w<weapon>"]`.
- A "fight" is one own-damaged monster that died (BenchModels.cs:181). A "window" is a 10 s slice that starts at an own result;
  an empty whole window ends the chain, so idle gaps are not counted.
- Farm DPS = WindowDamageSum / (Windows x 10 s). Overkill = OwnDamageSum / HpMaxSum of the fights (1.0 = no waste;
  corrected in section 0.1: it is exact).
- Monster: Frost Spirit, level 255, 4,300 HP, cell r2 (all 113 entries show the same monster).
- Caveats: (a) Windows x 10 s is longer than one 180 s phase for most entries (e.g. 38 windows = 380 s), so each entry merges
  about 2-3 repeated phases (up to 69 windows for Blaze Binder w41453); (b) fights killed by someone else, abandoned fights
  (Abandoned = 0 in all rows) are not counted; the room is private so shared kills should be rare, but this is not proven by the
  data; (c) a window needs a later own result to close, so the last window of a phase is lost (slightly lowers the denominator
  and the kills of that tail: small bias, not measured); (d) KPM by weapon (corrected in section 0.1: the 70.7 is a shared kill,
  not a weapon effect): Blaze Binder 31.7 with w50051 vs 70.7 with w41453 (Eternal Inversionist 57.3 w50051 vs 48.9 w21070).

## 2. Real KPM table, weapon 50051 (35 classes; Windows = sample size; under 10 = weak)

| # | Class | Windows | Kills | KPM | Farm DPS | Overkill |
|---|---|---|---|---|---|---|
| 1 | Eternal Inversionist | 38 | 363 | 57.3 | 5555 | 1.40 |
| 2 | Chaos Slayer Berserker | 36 | 265 | 44.2 | 4321 | 1.41 |
| 3 | Chaos Slayer Thief | 33 | 242 | 44.0 | 4062 | 1.42 |
| 4 | Chaos Slayer Mystic | 34 | 247 | 43.6 | 4081 | 1.36 |
| 5 | Chaos Slayer Cleric | 38 | 267 | 42.2 | 4116 | 1.38 |
| 6 | Kathool Adept | 18 | 96 | 32.0 | 2944 | 1.29 |
| 7 | Blaze Binder | 54 | 285 | 31.7 | 2634 | 1.16 |
| 8 | ArchFiend | 51 | 251 | 29.5 | 2365 | 1.17 |
| 9 | Dragon of Time | 36 | 158 | 26.3 | 2517 | 1.33 |
| 10 | ArchPaladin | 51 | 222 | 26.1 | 2969 | 1.68 |
| 11 | Imperial Chunin | 18 | 70 | 23.3 | 2076 | 1.23 |
| 12 | Frostval Barbarian | 20 | 74 | 22.2 | 1670 | 1.07 |
| 13 | Enforcer | 34 | 114 | 20.1 | 1725 | 1.24 |
| 14 | Chrono ShadowHunter | 17 | 55 | 19.4 | 1827 | 1.40 |
| 15 | Darkblood StormKing | 37 | 118 | 19.1 | 1610 | 1.23 |
| 16 | Dragonslayer General | 34 | 106 | 18.7 | 1938 | 1.55 |
| 17 | Cryomancer | 51 | 133 | 15.6 | 1871 | 1.76 |
| 18 | Doom Metal Necro | 34 | 88 | 15.5 | 1415 | 1.35 |
| 19 | Lord of Order | 2 (weak) | 5 | 15.0 | 1071 | 1.29 |
| 20 | Blood Sorceress | 52 | 129 | 14.9 | 1230 | 1.18 |

Bottom 5: Barber 9.7 (52 windows), Chrono Commandant 9.4 (44, overkill 3.0), Healer 9.9 (34), Frost SpiritReaver 8.3 (34),
Exalted Soul Cleaver 7.2 (35). Only one weak entry (Lord of Order, 2 windows). Chrono ShadowHunter w64272 not used (known bad).
Chrono ShadowHunter w50051 has 17 windows and looks sane (19.4).
Per-weapon spread of the 113 entries: 11 weapons; classes with several weapons: Blaze Binder 70.7 / 31.7 / 31.7 / 31.3,
Cryomancer 15.6 / 16.2 / 14.8, Eternal Inversionist 57.3 / 48.9.

### Rank correlation (Spearman, classes with at least 10 windows in both rooms)
- KPM vs single-target DPS, classhall|r4|4494|w50051 (Testing Dummy lv 75): n = 35, rho = 0.54.
- KPM vs single-target DPS, alteonbattle|Enter|1717|w50051: n = 31, rho = 0.64.
- Farm DPS vs the same single-target DPS: 0.62 and 0.73. KPM vs farm DPS: 0.91.
- Largest rank gaps (KPM rank / single-target rank in the classhall room): Eternal Inversionist 1/15 (2,706 DPS single),
  Blaze Binder 7/26 (1,384), Imperial Chunin 11/25 (1,404), Frostval Barbarian 12/36 (209); the other way round
  Dragon of Time 9/3 (4,677) and Kathool Adept 6/4.
- Captured MaxTargets (Skills[].MaxTargets, max over skills): Eternal Inversionist 6, Chaos Slayer Cleric 6, ArchPaladin 7,
  Legion Revenant 7, Blaze Binder 3, Shaman 3, Cryomancer 1. Not in our data: Void HighLord, Lightcaster, Daimon,
  Shadowscythe General, Swordmaster.

### KPM ceiling from respawn
Map icestormunder, cell r2: 15 spawn slots (MapID entries with Cell r2, all Frost Spirit 4,300 HP), average respawn per slot
2,336-2,509 ms (about 2,490 ms; 60k samples for slot 1). If every slot is killed the instant it respawns:
15 / 2.49 s x 60 = about 361 kills per minute. Best measured: 57.3 (16 % of that). The ceiling ignores attack time and
travel, so it is not reachable.

## 3. Facts from guides (rating: official / wiki / community / opinion)

1. **Forge/Awe trait numbers** - official, aq.com/lore/guides/enhancementtraits (undated; page says Ravenous and Praxis "may change"):
   Awe: Spiral Carve 15 % on auto, 200 % hybrid, +25 % crit 10 s; Awe Blast 30 % on auto, 100 %, target -15 % crit and defense 10 s;
   Mana Vamp 80 % on auto, 50 % true damage + 10 mana; Health Vamp 50 %, 80 % true damage, heal 125 % base; Powerword Die 0.3 %, 999,999 true.
   Forge (weapons, trigger on skill slot): Lacerate slot 2, 2 s cd, 80 % phys, always hit+crit, -10 % dodge/hit/haste 15 s; Smite slot 5, 15 s cd,
   500 % hybrid; Praxis slot 2, 4 s cd, 70 %, +10 % damage per successive hit (8 s); Acheron slot 3, 80 % magic to up to 2 targets, always hits and crits, DoT stacks to 30, +30 % damage 6 s;
   Valiance on auto, 15 s cd, +30 % STR/DEX/INT/WIS/END, +15 % LUK for 20 s; Elysium slot 3, 250-1125 % magic to up to 2 targets (more at low mana), no crit,
   +4 mana/s, +10 % damage 8 s, stacks 3; Arcana's Concerto 50 % on auto, 50 %, +2 % damage taken per stack, 11 stacks, 22 s;
   Dauntless slot 2, 3 s cd, 190-570 % phys, always hits and crits, lifesteal, +15 % crit, +25 % haste, -50 % mana cost 12 s, but Decay + Cannot Heal 6 s;
   Ravenous slot 3, 75-338 % hybrid, +10 % damage, +25 % crit 10 s. Capes: Absolution +50 % heal, -20 % phys damage; Vainglory +15 % damage, -50 % healing taken;
   Avarice +10 % haste, -35 % resistance; Penitence +25 % resistance, -25 % DoT; Lament +20 % crit, -5 % haste. Helms: Ether -33 % mana cost; Clairvoyance +10 % hit. Confidence high (official).
   Forge introduction (official, artix.com/posts/aqw-7jul22-blacksmithingupdate, 2022-07-07): Forge is offense-focused (Luck, Strength, Intellect); weapon needs rank 3, level 30, Mobius quests; cape needs Yokai quests. No numbers there.
2. **Forge farming vs solo use** - community, nandixer.github.io/forge (undated, ratings are the author's opinion): Elysium (Royal BattleMage, ArchMage) called "top-tier" for farming;
   Avarice "mainly for farming classes that can't otherwise max Haste" (Haste 40 % to 50 %); Valiance and Dauntless 5/5 generally; Vainglory "equip and forget"; Penitence for ultras;
   Smite for classes with a 15 s cooldown on skill 5 (Void Highlord, LightCaster). Confidence low-medium.
3. **Farming guide** - community, forums2.battleon.com thread 22275010 "A Guide to AQWorlds Farming" by fxmybrute13, 2017-07-11 (edited after 2018-01-22): mob farming classes Abyssal Angel, Blaze Binder,
   Shaman, Scarlet Sorceress; boss farming Void HighLord, LightCaster, Glacial Berserker, Necromancer. No KPM numbers. Room-hopping avoids respawn waiting (/join battleon-1221).
   Kill stealing in public rooms lowers farm rate. Class Points: monsters more than 19 levels below you give none; "100 % - 5 % x level difference" (contradicts nothing in our files, but our docs have "no level-gap effect on XP/gold": CP only).
   "Player buff skills stack ADDITIVELY", buffs and enemy debuffs multiplicatively. Confidence medium (old).
4. **Racial and all-damage gear** - community, same thread: undead gear up to +75 % damage; non-weapon AFDL pieces +15 % universal that stacks with the weapon's race boost; reward item boosts up to +25 %
   (Cape of Awe, Awethur's Accoutrements +25 % CP/EXP/Gold/Rep). Consumable and server boosts double one reward type; one per type. nandixer.github.io/boost-items (undated): Damage-to-All also raises healing and self-damage;
   reward boosts from consumables and servers multiply with item boosts (example reaches 600 %). Confidence medium.
5. **Elixirs** - community, same thread (2017): Potent Malevolence Elixir (magic) and Potent Battle Elixir (physical) 25 % for 15 min; Potent Destruction Elixir +50 % crit damage 15 min (hybrid); Senna's Buns 75 % damage, short. Alchemy fan guide (sites.google.com/view/aqwg-net, undated):
   potions ~15-45 s on secondary stats, tonics up to 15 min on primary stats (Body Tonic +20 % END 15 min), elixirs in between; tiers Basic/Normal/Potent/Unstable (Unstable has a drawback). Another community note says the wiki's combos are mostly wrong. Confidence low-medium.
   aqwtoguide (2010-12, from the coordinator): consumables share a 60 s cooldown (outdated).
6. **Max targets (fan opinion)** - aqwworld.com 2017 (from the coordinator): Blaze Binder 3, Eternal Inversionist 6, Shadowscythe General 6, Legion Revenant 3, Shaman 3, Swordmaster 4, Daimon 2-3, Void Highlord 1.
   Our captured data agree for Blaze Binder 3, Eternal Inversionist 6, Shaman 3; Legion Revenant differs (data: one skill with 7, the rest 3; guide: 3). Splits classes at 25,000 HP monsters (minion vs boss).
7. **Combat changes 2025-2026** - not found for AQWorlds (see section 5). Only Infinity news: Infinity Kickstarter live 2026-03-03 (artix.com); Infinity Hero class posts (artix.com/posts/infinity-hero-class-guide, 2026-08; skill "Holy Oath" Max Targets 7, 8 s cooldown, support); backward compatibility work (aq2d.com post 2026-07-27, fan/repost site).
8. **DoT crits** - official aq.com/lore/guides/stats (from the coordinator, undated): "DoTs cannot crit". A community boost page (aqwg-net boosts) says damage boosts do not affect DoTs, which conflicts with the official stats guide (Damage Boost affects DoTs); not checked against our data (DoT tick and crit flags): not done.

## 4. Disputes (both sides, no verdict)

**A. Same-type boost gear: highest wins or last equipped wins**
- Last equipped: official design note patch-notes-extras-7184, 2018-11-26 ("the last equipped item decides, even if lower", from the coordinator);
  forum answer by Metakirby, 2020-07-01, forums2.battleon.com thread 22381607 ("the last piece equipped for each type of boost is what takes effect"; relog "should automatically apply the highest ones"; staff status unknown). A second forum answer, also 2020, says the same (search snippet, not opened).
- Highest wins: nandixer.github.io/boost-items (undated): "you get the highest value you have equipped" (Apotheosis +51 % over AFDL +35 %); aqwg-net boosts page (fan guide) the same; the user's standing rule.
- Not found: any later official note (2019-2026) that changes the 2018 rule, or a test showing which one is current. Partial overwrite also reported: an item granting only XP overwrites only the XP part of an Awe piece.

**B. DoTs and damage boosts** - official stats guide: Damage Boost applies to DoTs at application and actively; aqwg-net boosts: damage boosts do not affect DoTs. Official wins by source type but it is undated.

**C. Level difference** - the 2017 forum guide gives a CP loss of 5 % per level of difference (beyond 19 levels below none); earlier research says no level-gap effect on XP/gold. These are different rewards (CP versus XP/gold), so they may not conflict; not tested.

## 5. Not found

- Any published kills-per-minute figure, respawn time table or KPM-based ranking for AQW classes (searched; fan lists only name classes and max targets).
- Farming class ranking with numbers; "one-shot threshold" or damage split among targets (how damage divides across 2-7 targets): not found in guides.
- AQWorlds (not AQ3D/EpicDuel) balance patch or design notes 2025-2026: none found. Design notes index aq.com/gamedesignnotes was not fetched (search returned only 2024-04 item: Arcana Invoker "endgame two-target farming and solo DPS class").
- Official wiki page for potions/tonics/scrolls with exact effects and durations; AQW Wiki (aqwwiki.wikidot.com) pages were not fetched this time (data/aqw_wiki_cache holds 930 pages, no enhancement/potion page matched).
- Boss mechanics, taunt, damage caps, level-scaling rooms, private vs public kill speed: not found.
- r/AQW all-classes Forge/Awe spreadsheet (2023): link seen, not opened. Google Sites aqwadvancedmechanics pages (Mana Regeneration, DoT Modifier-Stat Interactions): not fetched. aqworld.com best XP/gold farming point pages: not fetched.
- 70,000 chars of aqwtoguide and 8,290 chars of the 2017 farming thread unread.

## 6. Sources

- https://aq.com/lore/guides/enhancementtraits - official, undated
- https://www.artix.com/posts/aqw-7jul22-blacksmithingupdate/ - official, 2022-07-07
- https://nandixer.github.io/forge - community, undated
- https://nandixer.github.io/boost-items - community, undated
- https://forums2.battleon.com/f/printable.asp?m=22275010 - community, 2017-07-11
- https://forums2.battleon.com/f/printable.asp?m=22381607 - community, 2020-07-01
- https://sites.google.com/view/aqwg-net/boosts and /reputation/alchemy-rep - community, undated (search snippets only)
- https://www.artix.com/posts/infinity-hero-class-guide - official, 2026
- https://aq2d.com/quick-posts/infinity-weekly-wrap-up-battleon-briefing-2/ - fan/repost, 2026-07-27
- https://aq.com/gamedesignnotes/date/2024/04 - official (snippet only)
- From the coordinator (not re-fetched): aq.com/lore/guides/stats, aq.com/gamedesignnotes/patch-notes-extras-7184, aqwworld.com/2017/01/best-farming-class-on-aqw.html, aqworldsgame.com tier list, aqwtoguide.wordpress.com.
- Searches used: 6 (standard). Fetches used: 7.

## 7. Second round (2026-12-16, Skeletron; collection only, nothing here changed the simulator)

Confidence: official = aq.com; wiki = aqwwiki.wikidot.com (community, undated pages); community = guides/forums. Limits: 3 searches, 36 page fetches.

### 7a. Elysium and the other Forge/Awe weapon traits
- **Elysium, official** (https://www.aq.com/lore/guides/enhancementtraits, read 2026-12-16, undated page): "Deals 250 - 1125% Magic Damage to up to 2 targets,
  increasing the lower your mana is, always hits but cannot crit." Plus "a small but rapid HoT that stacks to 3, and rapidly regenerating 4 mana per second
  and increasing outgoing damage by 10%, lasting 8 seconds."
- **Elysium, wiki** (https://aqwwiki.wikidot.com/forge-weapon-enhancements, undated): "Deals 500 - 2250% Magic Damage to up to 2 targets", same cannot-crit, 3 stacks, 8 s, 4 mana/s, +10% Damage Boost.
  The two pages differ by exactly a factor of 2; the simulator (StatEngine.cs:285) uses the wiki value. Which one is current is **not decidable from the pages** (no dates). The official page is the newer-looking source (the first reading was right).
  Balance notes of 9/26/25 give Alpha Omega "Bunker Buster" 500%-2250% (a different trait, same numbers as the wiki Elysium): possible copy mix-up on the wiki, unproven.
- **Differences, official page vs `StatEngine.cs:232-335`** (code only has averaged `procDpsFactor`, so these are missing effects, not wrong numbers):
  - Elysium: damage range 2x (above); "up to 2 targets" and "cannot crit" not modeled; the +10% damage: official text is one value "+10%", code comment says "up to 3 stacks of +10%" (unclear which is right).
  - Acheron: official also gives you "+30% damage and hit chance for 6 s" and Stygian blocks Arcane Shield/Safeguard; code has only factor 1.24.
  - Dauntless: official applies "Decay and Cannot Heal to you for 6 s" and -50% mana cost; code gives +16% lifesteal and no Cannot Heal (contradiction), no mana cost cut.
  - Ravenous: official +10% outgoing damage and +25% crit for 10 s, target gets Consumed (-10% outgoing damage and crit, +1% per stack to 30%); code only +25% crit.
  - Praxis: official "may change"; applies Spinning Dragon (target's next hit = 0, 2 s) and -5% your dodge for 8 s; +10% damage per successive hit on the same target; code factor only.
  - Lacerate: official "always hits and crits", target -10% dodge, hit and haste 15 s; matches code intent (code uses 1.10 and a dodge bonus).
  - Awe Blast: official target "-15% crit chance and defense"; code models only -15% resistance.
  - Valiance (15 s cooldown, 20 s, x1.30 five stats, x1.15 Luck): matches code. Spiral Carve, Health Vamp, Mana Vamp, Smite, Arcana's Concerto (22 s, 2% x 11): match.
  - Capes: Absolution, Vainglory, Avarice, Lament match. Penitence official "-25% damage over time" (code: not modeled). Helmets: official page names **Ether** (-33% mana cost) and **Clairvoyance** (+10% hit chance); code names Vim/Examen/Anima/Pneuma: names not on the official page, possible renames, check before editing.

### 7b. Consumables (AQW Wiki item pages, fetched one by one; the wiki has no single table; list index https://aqwwiki.wikidot.com/list-of-alchemy-rewards)
| Item | Effect | Duration | Cooldown | URL |
|---|---|---|---|---|
| Striking Elixir | +5% hit chance | 7 min | not listed | /striking-elixir |
| Keen Elixir | +10% critical strike chance | 15 min | not listed | /keen-elixir |
| Destruction Elixir | +30% critical strike damage | 15 min | not listed | /destruction-elixir |
| Swiftness Elixir | +7% haste | 10 min | 1 s ("per the page's notes") | /swiftness-elixir |
| Essence Potion | restores mana, amount not stated | instant | 0.045 s ("Cooldown lasts .045 seconds") | /essence-potion |
| Scroll of Enrage | target gets Focus (must attack you, 6 s) and Reckless (-15% its outgoing damage, 10 s) | 6 / 10 s | 20 s | /scroll-of-enrage |
- Level 18-45 items, wiki confidence. Not read: other Potent/Unstable potions, tonics (guide: tonics up to 15 min raise primary stats, potions 15-45 s, elixirs long secondary boosts; community, https://sites.google.com/view/aqwg-net/reputation/alchemy-rep, not a table).
- Official 7/10/26: Scroll of Torment cooldown 120 s > 30 s, Crit Chance -200% for 3 s (items only).

### 7c. AQW Advanced Mechanics site (community)
- Mana Regeneration (https://sites.google.com/view/aqwadvancedmechanics/home/primarysecondary-stat-conversions/mana-regeneration): passive **in combat 3 mana every 10 s; out of combat 8 mana every 6 s, resting +10 mana every 2 s** (38 per 6 s total); out-of-combat health tick 8 % of base health. Net mana = gained minus skill cost. Mage formula "exact formula unknown". No INT/WIS link stated.
- DoT Modifier-Stat Interactions (.../home/dothot-formulae/dot-modifier-stat-interactions): order Scaling > Classification > modifiers > output. "All Out" boosts **square** on a DoT applied after them (example 141 x 1.7^2 = 406); Phys Out/Mag Out do not square; same skill applying both = no squaring; squared and plain boosts add within a group, multiply between groups. A DoT's class can differ from its skill's. **Crit, haste and resistance are not covered on the page.**

### 7d. Official balance notes 2025-2026 (https://www.aq.com/gamedesignnotes/aqw-balance-patchnotes-9515, AQWorlds, official; the design-notes index itself had only event posts for Dec 2026)
- 1/31/25: **class point formula 230 + (Rank x 25); level-gap reduction -5% > -10% per level, starting at 11 levels** (confirms our measured -10% rule).
- 7/23/26: player HP capped at 1,000,000. 7/17/26: Void Highlord all skills infinite range.
- 8/7/26: Lord of Order Ordinance CD 12 > 16 s, Clarity Haste 30% > 10%; Archivist of Time durations 12 > 24 s; Arcana Invocation damage 100% > 60% (magic); Master of Moglins Magical Strike 55% > 35%.
- 8/14/26: Lord of Order Clarity Haste 10% > 30% (reverted a week later).
- 5/1/26: Berserker reworked (Breaker mana 30 > 0, CD 3 s, 50-150%; Broadside 200%; Blood For Blood 55-495%; Furious +10% physical OD and hit); Dark Lord (Forbidden Form 100% > 66%, Dark Power 20-70%, Blinding Pain 8-28%, stun 25%).
- 3/27/26: Legion Revenant Atramentous Shade tick 2 > 1 s, Exhortation HoT tick 5 > 1 s, Haste 10 > 20%; Yami no Ronin per-stack 4 > 8%, max stacks 20 > 10.
- 3/20/26 and 3/13/26 and 3/6/26: Arcane Dark Caster, Legion BladeMaster, BladeMaster, Evolved Dark Caster, Dark Caster, Legion Paladin retuned (many targets 1 > 3/6/7; Dark Caster Forbidden Rite targets 1 > 7).
- 9/26/25: Alpha Omega, Chaos Slayer (Chaos Blight OD 3% x30 > 6% x15), DeathKnight Lord, Dragon Knight (Dance of Blades haste 10 > 15%, crit 10 > 20%), Hollowborn Vindicator, Naval Commander, Phantom Chronomancer; Valiance CD 20 > 15 s, Luck 10 > 15%.
- 7/11/25 Guardian, 6/27/25 Guardian, 6/6/25 Bard, Troll Spellsmith, Horc Evader, Thief of Hours (many mana costs set to 0, shorter cooldowns). Only the first 100,000 of 150,000 characters of the page were read (2025 and 2026 fully; older entries unread). These dated changes are newer than the wiki class pages in `data\aqw_classes.json` (fetched 2026-12-10): a class whose captured data predates its patch needs a new sample.

### 7e. Boss mechanics (only one search; weak)
- Soft damage cap on a boss: 10 % of base HP per hit, "Clawback 0.5"; some bosses 7.2 % (AQW Wiki test page via search; not opened; community/wiki, low confidence). Taunt: classes without taunt use Scroll of Enrage (6 s) in Ultra boss guides (https://sites.google.com/view/aqwg-net/ultra-bosses, community). Imbue bosses heal if you attack with the wrong element (forum threads, opinion). Anti-heal "Cannot Heal" and safe zones: not found.

### 7f. Still not found
- The date of the Elysium change; the 2025-12 to 2026-12 notes before 3/6/26 other than those listed; alchemy Potent/Unstable tables; the exact Mana Vamp +10 mana source count; potion cooldown for elixirs other than Swiftness (1 s).
