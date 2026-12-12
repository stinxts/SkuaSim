# Round 1 — MoonLord: what the client (Game4000r9.swf), skua.swf and Skua.Core actually compute

Paths: `G/` = scratchpad `ffdec_out/game/scripts/`, `S/` = `ffdec_out/skua/scripts/skua/`, Skua.Core types decompiled
by ilspycmd into `research/ml/skua/`. Data: a copy of the live `gamedata.json` (`research/ml/gd.json`, 2026-12-11 01:31)
and `packet_schemas.json` (`research/ml/ps.json`). Checker script: `research/ml/statcheck.ps1` (output `statcheck_out.txt`).
Confidence words as in the brief. All numbers below were computed by me from those copies; nothing was invented.

## Headline

**H1. The client holds the server's stat formula, and it reproduces the captured stats exactly.**
`Game.applyCoreStatRatings` (G/Game.as:7821-7998, never called by the client itself: grep finds no caller; the Stats panel
shows the server's `stu` values) turns the primary stats into `$ap`, `$sp`, `$tcr`, `$thi`, `$tha`, `$tdo`, `$scm`, `$cmi`,
`$cmo`, `$sem`, `$sbm` by the class category `sClassCat` (M1 Fighter, M2 Thief, M3 Hybrid, M4 Armsman, C1 Wizard,
C2 Healer, C3 spellbreaker / "Power Caster", S1 Lucky; G/Game.as:8049-8071, statsPanel.as:126-147). Constants are in
`coreValues` (G/Game.as:538-572). The formula, with `div = 2.25 × (baseHP(level)/20 × 0.7) / (100/intAPtoDPS) / 2`
(= baseHP × 0.0039375; 7.875 at level 100) and `f(x, k) = x / div / 100 × k`:

| stat | effect (category) |
|---|---|
| STR | `$ap += 2·STR` (S1: round(1.4·STR)); `$tcr += f(STR,0.4)` for M1/M2/M3/S1, `f(STR,0.7)` for M4; M1: `$sbm −= f(STR,0.3)` |
| INT | `$cmi −= f(INT,1)` (all classes); `$cmo += f(INT,1)` for C*/M3; `$sp += 2·INT` (S1: 1.4·INT); `$tha += f(INT,0.3)` for C1/C3/M3/S1, `f(INT,0.5)` for C2 |
| DEX | M*/S1: `$thi += f(DEX,0.2)`, `$tha += f(DEX,0.5)` (M2/M4) else `f(DEX,0.3)`; M1: `$tbl += f(DEX,0.5)` if `_tbl > 0.01`; all: `$tdo += f(DEX,0.3)` (M2/M3: 0.5) |
| WIS | C1/C2/C3/S1: `$tcr += f(WIS,0.7)` (C1) or `f(WIS,0.4)`, `$thi += f(WIS,0.2)`; all: `$tdo += f(WIS,0.3)` |
| LCK | all: `$sem += f(LCK,2)`; S1: `$ap,$sp += LCK`, `$tcr 0.3, $thi 0.1, $tha 0.3, $tdo 0.25, $scm 2.5`; others: M*: `$ap += round(0.7·LCK)`, C*/M3: `$sp += round(0.7·LCK)`, `$tcr 0.2, $thi 0.1, $tha 0.1, $tdo 0.1, $scm 5` |
| bases | `$tcr 0.05`, `$tdo 0.04`, `$thi 0`, `$tha 0`, `$scm 1.5`, `$tpa 0.03`, `$tbl 0`, `$tre 0`, `$sem 0.05`, `$sbm/$srm 0.7`, all `$c**` 1 |
| END | not in this function; HP = baseHP(level) + 5·END (`intHPperEND` 5) — wiki formula, client constant agrees |

`baseHP(L) = round(360 + ((L−1)/99)^0.66 × 1640)` (G/Game.as:8034-8046; `PChpBase1` 360, `PChpDelta` 1640, `curveExponent` 0.66).
Level stat pool `getInnateStats(L) = round(15 + ((L−1)/99)^statsExponent × 747)`, `statsExponent` = 1 in coreValues (the
field default 1.33 is overwritten by `updateCoreValues(coreValues)` at G/Game.as:9507).

- Source: G/Game.as:7821-7998, 538-572, 8004-8128; client-code. Confidence: **confirmed-by-data**.
- DATA CHECK: `statcheck.ps1` over every `Classes[*].StatsByLevel[*]` snapshot that has `BaseStats` + `ItemStats` (544 snapshots,
  110 classes). The category is not stored in gamedata, so the script picks the category with the smallest error, then
  compares. **AP and SP: 544/544 exact.** Within ±0.0002: dodge 478, crit multiplier 455, hit 258, haste 258, crit 205.
  The residuals are mostly round numbers (haste +0.05/0.10/0.15…, hit +0.10 in 173, crit +0.10/0.15, dodge +0.15, crit
  multiplier +0.1…+0.5): additive aura/passive/enhancement bonuses on top of the stat part, as expected for a snapshot taken
  in combat. Worked example (real `stu` in tests/SkuaSim.Collector.Tests/Program.cs:1491, level 77-ish caster, INT 428, WIS 181,
  LCK 181, DEX 65, STR 35): C1 gives `$sp` 983, `$ap` 70, `$cmi` 0.3742, `$cmo` 1.6258, `$tha` 0.2142, `$tdo` 0.1744,
  `$thi` 0.0794, `$tcr` 0.2882, `$scm` 2.8232 — every value equal to the packet. **Matches.**
  Check of the category fit against the real `updateClass.sClassCat` samples in packet_schemas (Rogue M2, Void Highlord M1,
  Blaze Binder C1, Imperial Chunin M1, ArchPaladin M3, Arachnomancer M2, Mage C1): the fit agrees; for Kathool Adept (real C2)
  and King's Echo (real C3) the fit chose C1, and forcing the real category leaves only round residuals (+0.25 crit, +0.2
  hit, −0.25 `$cmi`) — so the fit is only ambiguous between C1/C2/C3 when auras are active; the formula still holds.
  Unexplained: StoneCrusher's haste/crit residuals are not round (e.g. +0.3199 haste, −0.0667 crit in 20 of 26 snapshots):
  a stat-conversion passive? (open question Q3).
- **Contradicts our simulator:** `src/SkuaSim.Core/World/StatEngine.cs:313-345` uses different, unsourced ratios
  (`rInt*0.14 + rDex*0.06…` normalized by the level pool, `ap = STR*2 + LCK*0.5 + 8 + 1.5·lvl`, crit multiplier
  `1.5 + rLck*1.15`, dodge `0.04 + rDex*0.14 + rWis*0.08…`). Every one of those differs from the client formula that the data
  confirms. (Report only; no code change in this round.)
- Also contradicts the client's own tooltip text: "Intellect … also improves Critical Strike chance for caster classes"
  (G/LPFFrameEnhText.as:863) — the code gives INT no crit, it gives haste (C1/C2/C3/M3/S1) and `$cmi/$cmo`. The text is stale;
  the code matches the data.

**H2. INT is a double multiplier for casters, and it lowers magic damage taken for everyone.** From H1: `$cmo` (magic
damage out) = 1 + INT/div/100 for C*/M3, on top of `$sp = 2·INT`; `$cmi` (magic damage taken) = 1 − INT/div/100 for all
categories. Real snapshot: Blaze Binder L78 `$cmi` 0.5774 / `$cmo` 1.4226 (+42 % magic damage out from INT alone).
Confidence: client-code + confirmed-by-data (518/544 `$cmi` within 0.0002; the rest are round aura offsets −0.15…−0.40).
What `$cmo` multiplies on the server (all magic hits? only skill damage?) is **server-only**.

## `$`-stat dictionary (client evidence + what the server really sends)

Naming, from the code and the passives: `$c` + {a all, p physical, m magical, h healing, d DoT} + {o out/dealt, i in/taken}
= multiplier; `$cmc` mana consumption. Evidence that `d` = DoT: Blaze Binder passives "20% Damage to DoTs" and "10% Outgoing
Damage" ↔ its snapshot `cdo` 1.2 and `cao` 1.1 (gd.json Classes["Blaze Binder"]). Display rules: G/liteAssets/draw/statsPanel.as:185-207.

| key | meaning | client evidence | server sends it? (545 `keys:stu:*` key sets in CommandCounts) | captured values (544 snapshots) |
|---|---|---|---|---|
| `$ap` / `$sp` | attack / spell power | statsPanel "tCombat1"; wDPS = … + round($ap/10) | yes (93 / 116 sets) | exact per H1 |
| `$tha` | haste | cd × (1 − clamp($tha, −1, 0.5)) everywhere (World.as:9461, 10148, 11772, 11937; Game.as:4395) | yes (301 sets) | 109 snapshots > 0.5, max 5.34: **server sends uncapped haste; the 0.5 cap is applied at use** |
| `$tcr` | crit chance | label "Critcal Hit" Game.as:8317 | yes (283) | 8 snapshots > 1.0 (max 5.25) |
| `$scm` | crit damage multiplier | base 1.5, LCK×5 | yes (225) | 1.57 … 9.09 |
| `$tdo` | evasion (dodge) | "Evasion" Game.as:8325 | yes (163) | — |
| `$thi` | hit bonus; shown hit chance = 1 − baseMiss (0.1) + `$thi` | statsPanel.as:329 | yes (187) | median 0.135, max 10.5 (auras of +10 = sure hit) |
| `$cai`/`$cao` | all damage taken / dealt | statsPanel caps display: `$cai` ≤ 0.2 shown as "80%*" | yes (256 / 125) | `cai` 1.5 … −0.7 (values 0, −0.1, −0.2, −0.7 exist) |
| `$cpi`/`$cpo` | physical taken / dealt | — | yes (19 / 14) | cpo 0.8 in 82 |
| `$cmi`/`$cmo` | magical taken / dealt | INT formula | yes (147 / 152) | — |
| `$chi`/`$cho` | healing received / done | `$chi` shown as a raw % | yes (57 / 15) | cho 1.5 in 86 |
| `$cdi`/`$cdo` | DoT taken / dealt | Blaze Binder passive | yes (6 / 45) | cdo up to 5.3 |
| `$cmc` | mana cost multiplier: refuse when round(mp × `$cmc`) > intMP | World.as:8922, 11678 | yes (112 sets; `{$cmc}` alone 290,207 times) | 0.2, 0.4, 0.47, 0.5, 0.67, 0.8 (41), 1 (484), 1.1 — **PLAN.md "only `$cmc` 1 seen" is outdated: 8 other values in gamedata** |
| `$dsh` | Spirit-Power cost of a Dash (`intSP ≥ $dsh`, default 100 if missing) | Game.as:6327, World.as:3593-3612 | in full stu only | 50 in all 543 |
| `$shb`, `$smb` | unknown ("shield/mana bonus"?), reset to 0 | Game.as:8126-8127 | full stu only | 0 in all 543 |
| `$STR`…`$LCK`, `_STR`… | totals / innate (class+level) part; `tempSta` = per-slot item stats (`^` in the panel) | statsPanel.buildStu | yes | totals = base + items: matches |
| `$tbl`, `$tpa`, `$tre`, `$sbm`, `$srm`, `$sem` | block, parry, resist, block value, resist value, "event value" (LCK ×2: "may have effects outside of combat") | resetTableValues, applyCoreStatRatings | **never** (0 of 545 key sets) | — |

Claims from the table:
- **C1. Block, parry and resistance are dead mechanics.** The client keeps `$tbl/$tpa/$tre` and the result types "block"/"parry"
  (World.as:10275 showActionImpact), but the server never sends those keys (0/545 stu key sets) and no `block`/`parry` result exists
  in the samples (`type` counts: hit 158, crit 112, dodge 94, miss 55, none 55, cast 1) nor in the own-result census
  (`mana:selfResultType`: hit 53,590, crit 17,338, none 16,139, dodge 164, miss 12). Confidence: confirmed-by-data (absence).
  `$sem` ("event value", LCK) is likewise never sent: whether LCK affects drops/gold is **unknown**, not supported by any packet.
- **C2. The haste cap is client-side clamping of an uncapped server value.** Confidence: client-code + data (109 snapshots > 0.5).
  Negative haste is allowed down to −1 (cooldown × 2). Matches PLAN B2's per-skill minimum intervals at `cd × 0.5`.
- **C3. The display caps are not proof of mechanic caps.** The panel shows `$cai ≤ 0.2` as "80%*", `$cpi/$cmi ≤ 0.2` the same,
  `$cao ≤ 0.1`; but the server sends `cai` 0, −0.1, −0.2, −0.7 (11 snapshots ≤ 0.2). Whether the server clamps damage taken
  at 20 % is **server-only / not testable yet** (needs damage taken by the player in a `cai ≤ 0.2` window: Calamitas' `taken`
  buckets with `$cai` context). PLAN's "80 % resistance cap waits for captured values" stays open, now with a concrete test.

## Weapon damage (client side)

**C4. Weapon "DPS" and range shown by the client** (Enhancement panel, G/LPFFrameEnhText.as:356-410):
`DPS = round(baseHP(EnhLvl + EnhRty − 1) / 20 × iDPS/100 × PCDPSMod 0.85)`; per hit = `round(DPS × 2) × autoAttack.damage`;
range `floor(x·(1 − iRng/100)) … ceil(x·(1 + iRng/100))`; "speed" = aa cd / 1000. Item tooltip (G/Game.as:6975-6985) uses the
same without the 0.85 and the rarity; an older tooltip (G/TempInventory.as:149) uses `sqrt(iLvl)·20·iDPS/100`. Stats panel
shows the range as `100 − iRng % … 100 + iRng %` (statsPanel.as:307-308). `applyCoreStatRatings` gives
`wDPS = round(baseHP(weapon EnhLvl)/20 × EnhDPS/100 × 0.85) + round($ap/10)` and `mDPS` with `$sp`.
- Confidence: client-code (display). Whether the server rolls uniformly in that range is **server-only** (the official
  stats guide quoted in PLAN says the range does not change the average — consistent with a symmetric range).
- DATA CHECK (wDPS): with EnhDPS = 100 and the weapon level from `EnhancementSignature` (`W<pattern>:<level>`), the formula gives
  the captured `WeaponDps` in **462/544** snapshots. Misses: 75 are `W10:100` with an implied base 45-65 instead of 85, varying
  inside one class — likely a snapshot mixing a `wDPS` from one full `stu` with an `$ap` changed later by deltas (inference),
  or an EnhDPS < 100 for pattern 10 (unknown). Mostly matches; misses not explained yet.
- Auto attack `cd` is per class in `sAct` (2000 or 2300 seen) and `dsrc` is "AP2"/"SP2" (sAct sample). Confidence: data.

## Action pipeline (what the client checks before sending `gar`)

**C5. `testAction` refusal order** (G/World.as:8837-9240), all client-side, no packet sent on refusal:
potion lockdown (5 s after a potion equip) → `actionTimeCheck` ("Ability 'X' is not ready yet.") → mana
(`round(mp × $cmc) > intMP` → "Not enough mana!") → Spirit Power aura (`sp` cost vs aura "Spirit Power".val) → empty potion
slot → race filter ("Target is not a X!") → stun / stone / paralyze / disable aura category ("Cannot act while …") → battle
pet → target rules (tgt "h": auto-select the first valid monster in the cell if none, else "No target selected!"; friendly
or wrong team "Can't attack that target!"; "Your target is dead!") → range ("You are out of range!"; for the auto attack the
timer retries in 500 ms). Then targets are collected, **sorted by current HP ascending, the selected target first, cut to
`tgtMax`** (an aura named in `toggleAoe` switches `tgtMax` to `toggleAoeLimit`, World.as:8759-8780). Errors for non-auto
actions are printed as chat "warning" (range errors at most every 3 s). Confidence: client-code. Data: SkuaSim already models
time/mana/target (PLAN B2/FFDec entry); the HP-ascending target order and the 500 ms out-of-range retry are not modelled
(not testable from packets: target choice is in the client).

**C6. Range** (World.as:9493-9530): `range ≤ 301` is a box: |dx| ≤ range × SCALE and |dy| ≤ 30 × SCALE (PvP ×1.15);
larger ranges are a circle. `tgtMin == 0` skips the check. Raw `sAct` ranges seen: 301 (44), 808 (36), 3000 (23), 401 (2), 505 (1).
- **Data-quality finding:** gamedata `Classes[*].Skills[*].Range` is 20000 in 634 records. The collector takes skills from
  Skua's `bot.Player.Skills` (src/SkuaSim.Collector/SkuaSimCollectorPlugin.cs:867), and Skua's `infiniteRange()`
  (S/api/Combat.as) overwrites every slot's `range` with 20000. So captured Range 20000 is a Skua option artefact, not game
  data. Confidence: client-code + data. Not used by the sim today as far as I know (to verify in round 2).

**C7. Send and acknowledge** (World.as:10001-10230): `gar` carries `[actionID, "ref>m:MonMapID,…", "wvz"]`; the action is
`lock`ed until the server answers; the GCD starts for the other non-auto slots on send (`coolDownAct(other, GCD + 300)` for the
icons, `GCDTS = now`); then `if (!autoActionTimer.running && tgt == "h") testAction(autoAttack)`. On the answer (`sar`/`sarsa`
with `iRes`): `iRes 0` (server refused) → `ts = lastTS` (**the cooldown is given back**); success → `ts = max(reply − latency/2,
origin + 20)`; for the auto attack the timer is re-armed to `cd·haste − RTT`, clamped to `[cd − 100, cd]`. Damage numbers,
crits, misses and HP come only from the server (`ct.p`/`ct.m` `intHP`, `sarsa[].a[].hp/type`, `typ "d"` = DoT tick).
Confidence: client-code. Data: `sar` 284,671 / `sars` 409,863 / `ct` 40.4 M in CommandCounts.

**C8. A haste change restarts the auto attack timer** (G/Game.as:4390-4423): on any `stu` with `$tha`, if the auto timer runs,
`delay = cd·(1−haste) + 100` and the timer is reset (counted from now); the GCD becomes `round((1−haste) × 1500)` and running
skill icons are re-timed. With `{$tcr,$tha}` stu packets seen 311,970 times, classes whose auras toggle haste often should
show auto-attack gaps longer than `cd·(1−haste)`. Confidence: client-code. DATA CHECK: not testable yet — needs the auto-attack
interval measured right after a `$tha` stu (Calamitas: aa interval buckets split by "haste changed since last aa").
Not modelled in SkuaSim (B2 re-arms only on use).

**C9. Skua's own checks** (S/api/Skills.as): `canUseSkill` = target alive (intHP > 0) ∧ time check (GCD applied to every slot,
slot 0 too) ∧ `isOK` ∧ `!skillLock` ∧ `!lock`; no mana check. `useSkill` calls `world.testAction`, so mana/stun/range
refusals happen silently inside the game while Skua returns "true". `skillLock` is set by an aura named "Skill Locked" whose
`val` is the skill name (World.as:10593-10605). SkuaSim models the first part (PLAN B2); "Skill Locked" and the `lock`
(waiting for the server reply) are not modelled. Confidence: client-code.

## Auras (client view)

**C10.** `aura+`/`aura++` (World.as:10923-11063): `isNew` → appended; otherwise the existing entry with the same `nam` **and the
same caster** gets the new `dur` and `val` (so the same aura from two casters is two entries); `aura+p` = passive list;
`aura-`/`aura--` remove the first entry with that name (caster not checked). `aura.t` present → a timestamp is stored (timed
aura). Category `cat` (stun/stone/paralyze/disable) blocks actions; stone/paralyze tint only once. Special names: "Safeguard"
(`val` = shield HP shown next to HP, `intSG`), "Skill Locked", "Spirit Power" (`val` = stacks). `aura.s == "s"` plays the
"Fall" animation. The client applies **no stat effect** of an aura: every stat change arrives as a separate `stu` delta (census
`{$cai}` alone 802,362 times). So aura stat effects, stacking and durations are **server-only**; the client only mirrors them.
Confidence: client-code + census. SkuaSim's `AuraState` (refresh restarts duration, caster-agnostic) differs in the per-caster
rule — matters only with several casters (party, Phase 4).

## Death, respawn, rest, regen

**C11. Player death** (G/Game.as:5750-5775, World.as:7820-7862): `intState` 0 = dead, 1 = alive out of combat, 2 = in combat
(Skua: `Alive = State > 0`, `InCombat = State == 2`). On death: auto attack cancelled, a 10 s counter (`resC = 10`, 1 s timer),
then the client sends `resPlayerTimed`; the server answers `resTimed` with a cell/pad (else the map spawn point). So the
respawn delay of 10 s is client-driven; whether the server enforces it is unknown. `str:resTimed` 9,757 in CommandCounts.
Confidence: client-code. DATA CHECK: not testable from packets alone (needs death → resTimed time gaps; Calamitas).

**C12. Monster respawn** (G/Game.as:1430-1465): `respawnMon` (3,176,825 seen) resets the monster's targets and position;
**if `bRed == 1` and the player is alive the client itself sends `aggroMon`** — red (aggressive) monsters attack on respawn.
The respawn delay and the monster attack timing are **server-only** (no interval field in `mondef`/`monBranch`: keys are MonID,
MonMapID, bRed, iLvl, intHP(Max), intMP(Max), intState, wDPS, sRace, strBehave…). Monster `wDPS` is sent.

**C13. Monster swap `spcs`** (G/Game.as:1530-1583): a MonMapID slot can switch to another MonID of its cluster; the new monster
starts dead (intHP 0, intState 0) with the new HP max and level. Seen 3,543 times (`str:spcs`), **no sample captured** and
SkuaSim has no handling. Unknown which maps; needs the allowlist sample (Calamitas). Confidence: client-code + census.

**C14. Rest** (World.as:7883-7920, lock table ~line 300): only when `intState == 1` (out of combat); the client sends
`restRequest` + emote, then repeats `restRequest` every 2 s while HP, MP or SP (dash stamina, max 100) is below max and the
"Rest" animation is on (client lock `rest` 1900 ms). The amount restored per request is **server-only**. Skua `Rest(full)`
waits up to 20 s for full HP and MP (ScriptPlayer.cs:791-797). **SkuaSim `SimWorld.Rest()` (SimWorld.cs:1588) fills HP at once,
in combat too, and ignores mana** — differs from the client. DATA CHECK: not testable yet (needs `intHP/intMP` steps after
`restRequest`; the mana series of collector 1.8.1 may hold "rest" causes).

*Correction (2026-12-12, [2026-12-12_regen.md](../2026-12-12_regen.md) §1): the client does **not** repeat `restRequest`; the 2 s
timer handler sends nothing. Skua's `RestPackets` option sends one every 1.2 s.*

**C15. Regeneration** — the client has **no** HP/MP regen code (no `intMP +=`/`intHP +=`, no "regen" anywhere in G/); `aMRM` from
`updateClass` is only a description text ("Rogues gain mana when they: strike… dodge…", packet sample). Mana/HP regen are
**server-only**, measured only through `ct` HP/MP updates. Confidence: client-code.

**C16. Client-side action locks** (World.as lock table ~300-470; `coolDown()` World.as:13762 prints "Action taken too quickly"):
equipItem/unequipItem/wearItem 1500 ms, buyItem/sellItem/getMapItem/acceptQuest/doIA 1000 ms, tryQuestComplete 1250 ms,
loadShop/who/tfer/wearLoadout 3000 ms, rest 1900 ms, dungeonQueue 5000 ms. Skua's `Shop.buyItem` goes through
`world.sendBuyItemRequest` → the lock applies to scripts too. Not modelled in SkuaSim (grep finds no such delays). Confidence:
client-code. A script that buys or completes quests faster than these is refused in game — a real script-behaviour
difference worth simulating (proposal for later, not this round).

## What is server-only (cannot be seen in the client)

Damage roll and its distribution in the weapon range, how `$ap/$sp`, `$c*o`/`$c*i`, `$scm` combine into a hit; crit / dodge /
miss rolls and the level-difference effect on them; monster attack interval and damage; monster respawn delay; mana and HP
regen and every class mana rule; rest amounts; aura stat effects, stacking and durations; whether `$cai` / haste caps exist on
the server; DoT tick timing; drop rolls; `$sem`.

## Open questions

- Q1. The extra `$thi` +0.10 in 173 snapshots (Bard, Mage, ArchPaladin, Master Ranger, Imperial Chunin…), absent in other
  snapshots of the same class: an enhancement (weapon/helm pattern) or a rank passive? Compare by `EnhancementSignature`.
- Q2. Own avoid rate 176 / 71,104 own results (0.25 %) vs the displayed hit chance `0.9 + $thi` (below 1 for 188 of 544
  snapshots): the server's hit formula must include something else (level difference, monster evasion near 0, or a different
  base miss). Needs own results split by the caster's `$thi` (collector context).
- Q3. StoneCrusher's non-round haste/crit offsets — a stat-to-stat conversion passive?
- Q4. Pattern 10 at level 100 gives `WeaponDps` 20-40 below the formula in 75 snapshots: stale `wDPS` or a lower EnhDPS?
- Q5. Does the server clamp `$cai` at 0.2 (80 % damage reduction)? Values down to −0.7 are sent.
- Q6. `$shb`/`$smb` meaning (always 0 so far).
- Q7. Which maps send `spcs`, and does the replaced monster count as a kill / give drops?

## Source catalog (MoonLord)

| source | type | verdict | why |
|---|---|---|---|
| Game4000r9.swf (FFDec, G/) | client-code | **high** for client behaviour, high for the stat formula | applyCoreStatRatings matched AP/SP in 544/544 snapshots and all stats of a real stu exactly; action/aura/rest code is the real path packets go through |
| Same SWF, tooltip/help texts (LPFFrameEnhText) | official (in-game text) | **low** | INT text contradicts the code and the data; texts are stale |
| Same SWF, display caps (statsPanel fixValues) | client-code | medium | say how the UI shows caps, not what the server does (server sends `cai` < 0.2, haste > 0.5) |
| skua.swf (S/) | client-code | high for Skua behaviour | small, direct; infiniteRange explains the 20000 ranges in our data |
| Skua.Core (ilspy: ScriptCombat/Kill/Player) | client-code | high | direct source of the script API semantics |
| packet_schemas.json CommandCounts + samples | confirmed-by-data | high | census counts are exact; samples are few (no spcs sample) |
| gamedata.json StatsByLevel | confirmed-by-data | high for AP/SP, medium for derived stats | snapshots mix in active auras; WeaponDps may be stale (Q4); category not stored (`sClassCat` is in `updateClass`, collector does not keep it) |
