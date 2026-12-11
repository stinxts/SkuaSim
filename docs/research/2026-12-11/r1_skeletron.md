# Round 1 — Skeletron: sources and formulas

Read-only research, 2026-12-11. Data checks ran on a copy of the live `gamedata.json` made 2026-12-11 01:30 (`research\sk\gd.json`,
schema 6, 115 classes, 4,852 stat snapshots in `StatsByProfile`). The scripts are in `research\sk\*.ps1` (PowerShell 7,
`ConvertFrom-Json -AsHashtable`), so anyone can run them again. No player names or player IDs are quoted below. Class names and
numbers are game data.

Confidence labels follow the brief: confirmed-by-data | client-code | official | wiki | community | inference | unknown.

---

## 0. Headline

**The AQW client contains the whole primary → secondary stat model, and the server's `stu` packets follow it exactly.**
`Game.as` (Game4000r9.swf, FFDec output `ffdec_out\game\scripts\Game.as`) holds `coreValues` (lines 538-572),
`classCatMap` ratios (5104-5111), `applyCoreStatRatings` (7821-7998), `getIBudget`/`getInnateStats`/`getBaseHPByLevel`
(8000-8042), `resetTableValues` (8070-8128) and `getStatsA` (8176-8240, enhancement stats per slot). Run against our captured
snapshots, these formulas reproduce the server's `$ap/$sp/$tcr/$tha/$tdo/$thi/$scm` to 4 decimals (section 2). Three
independent sources agree on them: the client code, the 2012 community guide (Legendary Ash/Kain_), and the AQW Advanced
Mechanics site (Taryth et al.).

**So today's `StatEngine` derived-stat formulas have no source.** `StatEngine.cs:312-346` divides stats by the stat pool
(`rStr = STR / pool`), uses `AP = STR·2 + LCK·0.5 + 8 + 1.5·lvl` and `crit mult = 1.5 + rLck·1.15`, and its other coefficients
(0.14/0.06/0.04…) match nothing found. The client's model is different: it uses the class category (M1-M4, C1-C3, S1), a
level divisor built from base HP, `AP = STR·2 (+LCK·0.7 for melee)`, and `crit mult = 1.5 + LCK·5/u`. This needs a fix, and
the source to cite is now known.

---

## 1. Catalog of sources (with reliability verdicts)

| # | Source | Type | What it covers | Verdict (and why) |
|---|---|---|---|---|
| S1 | AQW client `Game4000r9.swf`, decompiled (`ffdec_out\game\scripts`: `Game.as`, `World.as`, `LPFFrameEnhText.as`, `TempInventory.as`, `liteAssets\draw\statsPanel.as`) | client-code | stat model, weapon range display, wDPS/mDPS, haste clamp, display caps, enhancement budget | **Highest for formulas.** Matched 3 data checks (stats 3,922/4,852 explained, wDPS 3,389/3,697 exact, enhancement totals at L100). Limit: the client *displays*; damage rolls, hit/dodge/crit rolls, regen and drops are server-side. `coreValues` can be overwritten by the server (`updateCoreValues`, Game.as:7608+), so they are the shipped defaults, not a guarantee (the data says they are the ones in use). |
| S2 | Collected `gamedata.json` (server `stu`, `sarsa`, `levelUp`, …) | confirmed-by-data | ground truth for everything the server sends | Ground truth, with known confounders: a snapshot is taken at one moment, so auras are included; level/class sync races. |
| S3 | AQW Advanced Mechanics (Google Sites): https://sites.google.com/view/aqwadvancedmechanics/home (pages: secondary-stats, dothot-formulae/dot-hot-equations, hitmissdodge-calculations/pvp, aura-interactions, creditsreferences) | community | caps, modifier stacking, DoT = % of weapon/spell DPS, PvP hit/miss/dodge order | **Good for stats/DPS** (its Weapon DPS formula and "0.126984127 % Mag Out per INT at L100" equal the client code exactly). **Medium for rolls and auras:** built from tests and videos, no dates, some examples do not match their own formula (PvP TDA example 90 % vs formula 91.1 %), and one claim is marked speculative by the site itself. Credits: Taryth, Retro/Nix, Legendary Ash, Molevolent, Jafeth, Frozen; references Hardcastle (mana), Abraska (skills). |
| S4 | Legendary Ash (Kain_), "A Guide on Stats", BattleOn forums: https://forums2.battleon.com/f/tm.asp?m=20894132 (posted 2012-11-26, page shows edit 2026-04-24) | community | per-point values per class model, HP and stat-pool curves, "efficiency" divisor | **Good: matches the client in every row checked** (STR/INT/DEX/WIS/LCK tables, END 5 HP, efficiency `16000/(63·BaseHP)` = client `1/(0.39375·BaseHP)`). Old names (Tank/Dodge/Power/Offensive…). Lacks INT → Mag In/Mag Out and the M1 STR → block value. Its "Testing Server Stats" section is outdated. |
| S5 | AQW Wiki (aqwwiki.wikidot.com), local cache `data\aqw_wiki_cache\pages` (892 files, class pages + `classes`), plus pages cited in code: exp-class-points-rep, forge-*-enhancements, lvl-50-*-enh, skeleton-hand | wiki | class skill text (cooldowns, mana, words for damage), XP table, enhancement totals, weapon ranges ("Base Damage: 27-33") | **High for tables** (XP table: 97/97 levels match `levelUp`; L100 enhancement totals match client budget × slot ratio). **No numbers for damage magnitudes** (tier words). Weapon "Base Damage" uses a normalised notation, not the in-game number (see 3.2). CC BY-SA 3.0. |
| S6 | Artix Game Design Notes (www.aq.com/gamedesignnotes/…, already linked in repo docs) | official | class releases, rule changes | **Official but dated.** One known contradiction: the 2018 CP note says −5 %/level, but the wiki and our data say −10 %/level (memory `aqw-mechanics-from-user`). Use for intent, check numbers against data. |
| S7 | Hardcastle, "Mana Regeneration" (BattleOn forums): https://forums2.battleon.com/f/tm.asp?m=21588538 | community | mana gains per class family | Medium, already summarised in PLAN.md (2026-12-10). First 1.8.1 data partly agrees (Rogue-like 3/5 + 9 per dodge seen on Arachnomancer), partly not (class-specific values such as Lord of Order ~26). Not re-fetched this round. |
| S8 | Taryth, in-depth stats document (Google Docs, linked from S3 credits) and S3's "Primary To Secondary Stat Conversions" spreadsheet | community | full conversion tables | **Not read** (Google Docs, may need an account). Low priority now that S1 gives the code. |
| S9 | Seraph headless-client port (`scratchpad\src_ref\seraph_swfworld.js`), Skua/VibeSkua `Skills.as` | client-code (port) | GCD 1500, haste clamp, packet rate limits | Consistent with S1 (haste `1 − clamp($tha, −1, 0.5)`). Secondary: S1 is the primary copy. |
| S10 | User statements (memory `aqw-mechanics-from-user.md`) | user | boosts additive, CP 230 + 25·rank, CP level penalty, shared drops, weapon range kinds | Ground truth unless data contradicts. CP/gold/boost rules were checked against data in earlier sessions (see memory). |

Not found / not used: no public Artix statement of the combat roll order or of the damage formula. Discord archives and
GitHub client ports other than S9 were not searched this round (they would mostly repeat S1).

---

## 2. Stats: primary → secondary (the client model)

### 2.1 Formulas (client-code, Game.as)

Shipped `coreValues` (Game.as:538-572): `PCstBase 15, PCstGoal 762, statsExponent 1, PChpBase1 360, PChpDelta 1640,
curveExponent 0.66, intHPperEND 5, intAPtoDPS 10, intSPtoDPS 10, PCDPSMod 0.85, GstBase 12, GstGoal 572, baseCrit 0.05,
baseCritValue 1.5, baseDodge 0.04, baseHit 0, baseMiss 0.1, baseParry 0.03, baseBlock 0, baseHaste 0, baseResist 0,
baseBlockValue 0.7, baseResistValue 0.7, baseEventValue 0.05, intLevelCap 100`. The class field `statsExponent` is declared
with the value 1.33, but `coreValues` sets it to 1, and the data fits 1.

- Innate stat pool `P(L) = round(15 + ((L−1)/99)^1 · 747)` (L100 = 762). `getInnateStats`, Game.as:8023.
- Base HP `H(L) = round(360 + ((L−1)/99)^0.66 · 1640)` (L100 = 2000); max HP = `H(L) + 5·END` (+ HP auras). `getBaseHPByLevel`.
- Class innate stats = `round(ratio_cat[stat] · P(L))`, ratio order STR, END, DEX, INT, WIS, LCK (Game.as:5104-5111):
  M1 Fighter .27/.30/.22/.05/.10/.06 · M2 Thief .20/.22/.33/.05/.10/.10 · M3 Hybrid .24/.20/.20/.24/.07/.05 ·
  M4 Armsman .30/.18/.30/.02/.06/.14 · C1 Wizard .06/.20/.11/.33/.15/.15 · C2 Healer .08/.27/.10/.30/.10/.15 ·
  C3 Spellbreaker .06/.23/.05/.28/.28/.10 · S1 Lucky .22/.18/.21/.08/.08/.23 (names from `catCodeToName`).
- Level divisor `u(L) = 2.25 · (H(L)/20 · 0.7) / 10 / 2 · 100 = 0.39375 · H(L)` (787.5 at L100). Each conversion is
  `stat / u · coefficient`, so the same stat is worth less at higher level (S3's "diminishing returns as level increases").
- Per stat (applyCoreStatRatings, Game.as:7855-7993), with totals = base `_X` + gear `^X`:
  - **STR:** AP += 2·STR (S1: round(1.4·STR)); crit += STR/u·0.4 for M1/M2/M3/S1, ·0.7 for M4; M1 only: `$sbm` −= STR/u·0.3.
  - **INT:** `$cmi` −= INT/u (magic damage taken, all classes); `$cmo` += INT/u for C* and M3; SP += 2·INT (S1: 1.4);
    haste += INT/u·0.3 for C1/C3/M3/S1, ·0.5 for C2.
  - **DEX:** for M*/S1: hit += DEX/u·0.2, haste += DEX/u·0.5 (M2, M4) or ·0.3, M1 block `$tbl` += DEX/u·0.5 if `_tbl > 0.01`;
    evasion += DEX/u·0.5 for M2/M3, else ·0.3 (all classes).
  - **WIS:** for C*/S1: crit += WIS/u·0.7 (C1) or ·0.4, hit += WIS/u·0.2; evasion += WIS/u·0.3 (all classes).
  - **LCK:** `$sem` += LCK/u·2. S1: AP += LCK, SP += LCK, crit ·0.3, hit ·0.1, haste ·0.3, evasion ·0.25, crit mult `$scm` += LCK/u·2.5.
    Others: AP += round(0.7·LCK) (M*), SP += round(0.7·LCK) (C*, M3), crit ·0.2, hit ·0.1, haste ·0.1, evasion ·0.1, `$scm` += LCK/u·5.
- Bases: crit 0.05, crit mult 1.5, evasion 0.04, hit `$thi` 0, haste 0. **Displayed hit = 1 − baseMiss + $thi = 90 % + $thi**
  (statsPanel.as:329), which explains S3's "Hit base 90 %".

### 2.2 DATA CHECK (`stat_check*.ps1`)
- Worked example (Blaze Binder L80, totals STR 37 INT 449 END 171 DEX 67 WIS 192 LCK 192): with C1 the formulas give SP 1032,
  AP 74, crit 0.2975, haste 0.2204, evasion 0.1788, hit 0.0825, crit mult 2.8751, `$cmi` 0.3568, `$cmo` 1.6432, HP 2628.
  **Every value equals the captured `stu`.** The innate stats C1 × P(80)=611 → STR 37, END 122, DEX 67, INT 202, WIS 92, LCK 92
  equal the captured `BaseStats`.
- All 4,852 snapshots: AP, SP, crit mult and evasion are explained by some category at the snapshot's level for 3,942
  snapshots, and at level ±1 for 45 more (level-up race). For **1,575 snapshots all 7 values match exactly**. **2,347** more
  match except that crit and/or haste are *higher* than the formula (= active auras or passives, which add). Only **20** are
  lower than every candidate (Doom Metal Necro 10, Vampire Lord 4, Chaos Slayer Berserker 2, Void Highlord 2, Oracle 1,
  Legion Revenant 1: probably negative auras, not checked). 910 snapshots are not explained on AP/SP/scm/evasion (Glacial
  Berserker 147, Dragonslayer General 132, Oracle 58, Master Ranger 57, Ninja 55, …: likely `*`-type aura multipliers on
  AP/SP or evasion passives; not checked yet).
- HP = H(L) + 5·END: within ±1 for 2,613 of the 3,987 explained snapshots. The misses look like HP passives/auras or
  MaxHealth taken at another moment (e.g. ArchPaladin −10, Dragon of Time −165).
- **Verdict: matches (client-code + confirmed-by-data).**
- Anomaly for Calamitas: some classes match *different* categories in different snapshots (e.g. ArchPaladin C1/C3/M3, Mage
  C1/C3, Shaman C1/C3/M2, Bard C1/C2/M4). The category belongs to the class (`objData.sClassCat`), so this points to snapshots
  written under the wrong class name (class-sync window) or category-identical stat sets. Worth a look before the simulator
  derives the category from data.

### 2.3 Conflicts
- `StatEngine.cs:312-346` vs S1/S4: different structure and different numbers (section 0). **Contradicted by data.**
- S3 (speculative, marked as such): "base crit 5 % and base dodge 4 % may be added twice". The data does not support this for
  the stat values: `$tcr`/`$tdo` carry the base once. Whether the *roll* uses it twice is not testable from `stu`.

---

## 3. Weapon damage, DPS and skill damage

### 3.1 wDPS / mDPS (client-code + community + data)
- `wDPS = round(H(EnhLvl)/20 · EnhDPS/100 · 0.85) + round(AP/10)`, `mDPS` the same with SP (Game.as:7996-7997; `EnhDPS` 0
  counts as 100). S3 gives the same: "Weapon DPS = ((X/2000)·0.85·100) + 0.1·AP, X = base HP at the weapon's enhancement level".
- The enhancement-panel preview (LPFFrameEnhText.as:402-410) uses `H(EnhLvl + EnhRty − 1)`, i.e. rarity raises the effective
  level there. `applyCoreStatRatings` uses `H(EnhLvl)` only.
- **DATA CHECK (`wdps.ps1`):** server `wDPS` (captured `WeaponDps`) vs `round(H(W enh level)/20·0.85) + round(AP/10)`, with EnhDPS
  assumed 100: **3,389 / 3,697 exact**. The misses (diffs ±2, ±5, ±20, ±70…) are not explained yet: EnhDPS ≠ 100, swaps,
  AP auras? **Matches (client-code + data).**

### 3.2 Weapon range `iRng`
- Client display: hit range = `floor(B − B·iRng/100)` … `ceil(B + B·iRng/100)` with `B = round(round(H(EnhLvl)/20) · 2)`
  (Game.as:6972-6984), and in the enhancement panel `B = round(round(H(lvl)/20·EnhDPS·0.85)·2) · autoAttack.damage`
  ("2" = the auto attack's 2 s). The stats panel prints "(100 − iRng) % – (100 + iRng) %" (statsPanel.as:307-308). Legacy
  `TempInventory.as:148`: `sqrt(iLvl)·20·iDPS/100 · (100 ± iRng)/100`. The wiki's "Base Damage: 27-33" (10) / "30-30" (0)
  is a normalised notation around 30, consistent with ±iRng %.
- **So iRng = ± spread in % around the mean: client-code.** The PLAN's "inferred" hypothesis is confirmed by code.
- **DATA CHECK (`combat_check.ps1`, aa hits, 149 profiles with ≥ 30 samples):** the 5-95 % half-width of auto-attack hits rises
  with iRng: 0 → 0.14, 10 → 0.26, 15 → 0.23, 25 → 0.22, 40 → 0.36, 50 → 0.46, 80 → 0.70, 99 → 0.86, 100 → 0.88. At high iRng
  it tracks iRng/100 (trimmed). At low iRng there is a floor of about 0.14-0.25 from other sources (different targets,
  auras, multi-target, boosts). **Matches in direction and at high iRng. The noise floor needs per-target buckets (Calamitas).**
- Open: the roll *distribution* inside the range (uniform?). Example: Barber with iRng 99 has median 134 in [13, 423], which
  is skewed low, and with iRng 80 the max is only 382. Not uniform around one center, or mixed targets. **Not testable yet.**

### 3.3 Auto-attack / skill damage scale
- Community (S3): refreshable DoT damage = 2 × Weapon/Spell DPS × skill %; DoTs are "% of weapon DPS" (Pumpkin Lord 130 %,
  Healer Radiance 50 % SP, LEW Blazing 40 % SP + 35 % AP). "All Out of a constant passive is squared" (odd, unexplained).
- **DATA CHECK (`aa_dmg.ps1`):** median aa hit / (2 · wDPS or mDPS · skill `Damage` · `$cao`): AP2 n=102 median 1.88 (p10 0.85,
  p90 4.29); DK2 n=25 median 2.06; SP2 n=22 median 1.21. **Contradicts the simple model "hit = 2 × DPS × Damage × All Out"**,
  or the profiles mix things the model leaves out: monster `In` modifiers and resistances, level difference, `dsrc` meanings
  (AP2/SP2/DK2 are not decoded), class passives with `*` multipliers, consumables. Extremes: ArchPaladin ×6.3, StoneCrusher
  ×6.1 (ramp/stack classes); Barber ×0.41-0.71.
- `dsrc` codes (AP1/AP2/SP1/SP2/APSP1/DK2/Pyro1/BTX/Leech1/Thief2/EX1/MPd/AoE1/Spell1): **no source found** in client or
  community. The client never reads `dsrc`, so it is server-side. **Unknown.**

---

## 4. Crit, hit, miss, dodge

- Crit damage = hit × `$scm`. **DATA CHECK:** avg crit / avg hit on aa vs captured `$scm`, 141 profiles: median ratio 0.996
  (p25 0.843, p75 1.031). **Matches at the median.** The spread comes from mixed targets and aura timing.
- Crit chance vs `$tcr`: observed crit share on 92 actRef buckets (≥ 300 hits+crits) minus `$tcr`: median +0.049, p10 −0.17,
  p90 +0.39; aa only median +0.216. **Not testable cleanly**: `$tcr` is one snapshot, but crits come from auras, `forceResult:"crit"`
  skills (e.g. Blaze Binder a1) and procs. Needs `$tcr` at the time of each hit.
- Community (S3 PvP page, Molevolent/Jafeth/Frozen): two-step roll, miss (1 − hit) first, then the defender's dodge; "true
  crit = displayed crit + enemy dodge" (crit share among landed hits rises against dodgy enemies); hit > 100 % = no miss.
  **Partly consistent in direction** (observed crit share is above `$tcr` on aa), but the magnitude (+0.2) is far above monster
  base dodge 0.04. **Not testable** without monster `$tdo` and per-hit context. PvP-measured; PvE could differ.
- Own miss+dodge share of results: median 1.1 %, p90 6.3 %, max 10.7 % (`crit_rate.ps1`). Consistent with high player hit
  (90 % + `$thi`) vs monster evasion. Level-difference effect: **no source found anywhere. Unknown.**

---

## 5. Haste, caps, resistances, modifiers

- Haste: the client clamps at use time `1 − min(max($tha, −1), 0.5)` (World.as:9461, 10148, 11772, 11937; Game.as:4395, 4412).
  **The server value is not capped:** 565 of 4,852 `stu` snapshots have `$tha` > 0.5, max 5.34. So "hard cap 50 %" (S3, S4
  thread) = a client-side clamp on cooldowns/GCD. **Matches (client-code + data).** "Only the first haste source applies"
  (S3, called a known bug): not visible in `stu` (haste residuals over the formula are sums of several values). Not tested.
- Display caps in statsPanel.as:183-208 (shown with "*"): `$cai`/`$cpi`/`$cmi` ≥ 0.2 (= 80 % resistance), `$cao` ≥ 0.1, `$tha` ≤ 0.5,
  `$cmo` (odd: shows 90 % when ≤ 0.2). These are the same numbers as S3's caps (80 % resistance, All Out floor 0.1), so **S3's
  caps are the client's display caps.** Server data goes beyond them: `cai` min −0.70 (28 snapshots < 0.2), `cmi` min −0.058
  (95 < 0.2). Whether the server's damage step applies the caps is **not testable yet** (needs damage taken vs `cai`).
- Modifier keys (resetTableValues): `$cpo/$cpi` physical out/in, `$cmo/$cmi` magic, `$cao/$cai` all, `$cdo/$cdi` DoT,
  `$cho/$chi` heal, `$cmc` mana cost, `$scm` crit mult, `$sbm` block mult, `$srm` resist mult, `$sem` "event" value (LCK·2/u + 0.05,
  meaning unknown), `$tbl/$tpa/$tre` block/parry/resist chance (base 0/0.03/0). `dsh` = 50 in all snapshots (unknown).
  Ranges seen: `cao` 0.85-2.67, `cdo` 0.75-5.3, `cpo` 0.35-1.48, `chi` 0.5-3, `cmo` 0.556-4.51.
- **`$cmc` is not always 1:** captured range −0.83 … 1.1. This contradicts PLAN.md B2 ("`$cmc` always 1 in samples", true for the
  earlier packet samples). Mana cost reducers exist and reach zero/negative. **Contradicts an earlier note → data wins.**
- Aura effect arithmetic (client `applyAuraEffect`, Game.as:8148): `+`/`-` add, `*` multiplies and rounds. Supports S3's
  "same type adds, different types multiply" only partly; the server side is not visible.

---

## 6. Enhancements

- Slot stat budget `round(getIBudget(EnhLvl, EnhRty) · slotRatio)`, with `getIBudget = round(12 + ((L + Rty − 1 − 1)/99) · 560)`
  (the level is clamped to 100 *before* adding rarity, so rarity can go past 100) and slot ratios Weapon 0.33, armor/helm 0.25,
  cape 0.20 (Game.as:522-527, 8000-8021, 8176-8240). The pattern's per-stat % comes from the server (`enhPatternTree`). Each stat is
  rounded, then units are added in END, STR, INT, DEX, WIS, LCK order until the budget is reached (never removed, so a total
  can exceed the budget by rounding).
- **DATA CHECK (`enh.ps1`):** L100 slot totals captured: Weapon 200 ×684, 198 ×89, 196 ×72, 189 ×1; armor 150 ×731, 149, 151,
  143; cape 121 ×734, 120 ×128, 114 ×7; helm 152 ×502, 150 ×345. The client formula gives 189/143/114 at rarity 1, 200 at
  weapon rarity 7, 150/120 at rarity 6, 198/196 at rarity 6/5. **The wiki's "weapon 200 / armor-helm 150 / cape 120 at L100"
  (AqwEnhancementTable) are the rarity-6/7 values: matches, but rarity matters and the wiki table hides it.**

---

## 7. Mana, HP regen

- Mana: no new source this round beyond PLAN.md (S7). The client checks cost as `round(mp · $cmc) > intMP` (PLAN B3 note).
  New data point: `$cmc` < 1 exists (section 5), so cost reduction must be modelled from `stu`.
- HP regen: no community or official formula found. Server-side. **Unknown** (MoonLord/Calamitas: rest regen timing).

## 8. XP, CP, gold, drops

- XP to next level (wiki exp-class-points-rep): **DATA CHECK (`xp.ps1`): 97/97 collected `levelUp` levels equal the table.**
- CP per kill 230 + 25·rank, −10 %/level beyond 10 levels below, floor 5 % (wiki, user, checked 2026-11-22). Conflict: 2018
  design note said −5 %/level, which is outdated (data supports −10 %).
- Reward boosts are additive (user; checked: gold 210 → 525 with +100 % server and +50 % gear, StatEngine.cs:42-46).
- Drops: one roll per kill, shared by the party (user, collector journal). No public formula for drop chance and no evidence
  that LCK or anything else affects drops (`$sem` "event value" is LCK-based. Is it a drop/proc modifier? **Unknown, flag
  only, never assume**).
- Monster XP/gold by level and level-difference effects on XP/gold: **no source found.** Collected values per monster are the
  only source.

---

## 9. Open questions (ranked)

1. Server damage formula: what `dsrc` (AP2/SP2/DK2/…) means, how wDPS, skill `Damage`, `$cXo`/target `$cXi`, level difference and
   crit combine. The simple "2 × DPS × Damage" model is off by 0.4-6×. Needs per-target buckets with the monster's level and
   `In` modifiers.
2. Roll distribution inside ±iRng (uniform or not); noise floor at low iRng.
3. Crit roll: single table vs independent; does monster dodge raise the crit share (S3 PvP claim)?
4. Do the 80 % resistance / 0.1 All Out caps apply server-side? `stu` values go past them.
5. Meaning of `$sem` ("event value", LCK-based) and `dsh` (always 50).
6. Category mismatches per class in the snapshots (data hygiene, see 2.2).
7. 910 snapshots not explained on AP/SP/evasion: which `*` auras/passives (needs aura state with each snapshot).
8. Level-difference effects on hit/damage/XP/gold: no source at all.
9. HP regen and out-of-combat mana regen: server-only, measure.

## 10. Recommendations (for the director; no code written)
- Replace `StatEngine`'s derived-stat block with the client model (S1), cited as client-code and confirmed by 3,922/4,852
  snapshots. The class category must come from data (`sClassCat` if the collector can see it in `loadInventoryBig`/`enhp`,
  otherwise fitted per class from `stu`). **Do not guess a category.** If none is known, keep it `Trace.Synthesize`d.
- Use wDPS/mDPS from the formula (3,389/3,697 exact) as the "100 % weapon damage" unit, and iRng as ± %. Leave the
  hit-damage scale *unknown* until open question 1 is measured.
- Keep the haste clamp at use (0.5) but keep `$tha` uncapped in the state, and model `$cmc` from data.
