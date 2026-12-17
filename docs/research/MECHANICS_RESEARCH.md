# AQW mechanics — joint research, 2026-12-11

Joint research exercise by the three developer agents (Skeletron: sources and formulas; MoonLord: client and Skua
code; Calamitas: collected data), two rounds plus cross-review, consolidated by the director. Raw reports, check
methods and per-claim evidence: [2026-12-11/](2026-12-11/) (`BRIEF.md`, `r1_*.md`, `r2_*.md`). Nothing here has
changed the simulator yet; proposed stage tasks are at the end.

**Confidence scale:** `confirmed` (client code and data agree, or data alone with a large clean sample) ·
`client-code` · `strong` (two independent sources + data consistent) · `source` (one written source, data
consistent or not testable) · `inference` · `open`.

**Data caveat (user, 2026-12-11; confirmed by Calamitas):** 3-4 accounts ran the class sampler at the same time and
the army shared rooms (3-6 clients per kill), so party auras and several `$cmc` contexts are mixed into every class
aggregate. Values below are compared within one class (and one `$cmc` cell where possible); nothing is pooled across
classes. Mana and buffs in particular need a solo session to be final.

## 1. Settled (confirmed)

| # | Mechanic | Result | Evidence |
|---|---|---|---|
| 1 | Stat model | The client's `Game.applyCoreStatRatings` (Game4000r9.swf, Game.as:7821-7998) turns STR/INT/DEX/WIS/END/LCK into AP, SP, crit, crit multiplier, haste, evasion, hit, `$cmo`/`$cmi` and HP, with ratios per class category `sClassCat` (M1-M4, C1-C3, S1) and a level divisor 0.39375 × baseHP(L). The server follows it. | Category read from innate `BaseStats`: AP/SP exact in 3,644 / 3,658 snapshots; residuals are round class passives and auras (14 negative of 2,557). Same formulas in the 2012 Legendary Ash guide and the AQW Advanced Mechanics site. |
| 2 | Our `StatEngine` | **Wrong.** `StatEngine.cs:312-346` matches no source. | Fed the captured stats: median abs error AP 114, SP 98, crit 0.11, haste 0.24, evasion 0.10, crit multiplier 1.21 (sim 1.5-2.6, data 2.4-5.0). |
| 3 | Weapon DPS | wDPS = round(baseHP(EnhLvl)/20 × EnhDPS/100 × 0.85) + round(AP/10). | Client code + community site; 3,389 / 3,697 exact; misses sit on weapon-swap profiles. |
| 4 | Weapon range `iRng` | A symmetric ± % spread around a middle value, roughly uniform; `iRng` 0 = one exact value. The middle follows the weapon's **enhancement level**, not item level. | Client display (100−iRng)%-(100+iRng)%; Barber iRng 0: 565 in 64/64; iRng 10: half-width/mean 0.094-0.097; iRng 15: max/min 1.35 vs 1.35. |
| 5 | Crit damage | crit hit = hit × `$scm` (crit multiplier). | Median ratio 0.996 over 141 profiles; Barber 3.766 vs 3.767. |
| 6 | Caps | The 50 % haste cap and the 80 % damage-reduction / 0.1 All Out floors are applied by the **client** (cooldown math, stats panel). The server sends raw values. **Corrected 2026-12-14:** the server also applies the 80 % one: a hit deals max(0.2, `$cai`) of its base, over about 75,000 captured hits. | `$tha` up to 5.34 (565 snapshots > 0.5); `$cai` down to −0.70. |
| 7 | Mana cost | cost = round(MpCost × `$cmc`), charged in the same `ct` as the cast. `$cmc` is not always 1 (0.17-1.1 seen). The client refuses a skill without enough mana before sending it ("Not enough mana!" never appears among server messages). | Barber, Alpha DOOMmega 100 % of samples; client `testAction`. Exception: some Lord of Order friendly-target casts are charged in a later own `uotls`. |
| 8 | Mana, STRIKE families | Gain on the **auto attack only**, not on skills; `$cmc` does not scale gains. "Warrior" model: +6 hit / +9 crit, +3 per attack received (dodged too). "Rogue" model: +3 / +5, +9 per dodge, +3 per hit taken. | Barber: 1,568 crits = 1,568 steps of +9; Arachnomancer +9 in 766/798 dodges. Matches Hardcastle 2014 and the community site; contradicts a literal reading of the wiki ("strike an enemy"). |
| 9 | Class traits | Dragon of Time cannot crit (0 of ~60k on aa/a1-a4; its procs can) and gains +2 per damaged target; Lord of Order always crits; forced results (`fr`) replace the outcome. | Data + wiki. |
| 10 | Hit and dodge | Monsters miss players ~10 % (client `baseMiss` 0.1). Own attacks: miss ≈ 0.1 − `$thi` (few tenths of a percent at level 100), dodges 13× misses: a two-step roll (miss, then dodge). | 12 own misses, 162 own dodged in ~71k results. |
| 11 | Dead stats | Block, parry, resistance (`$tbl`, `$tpa`, `$tre`) and `$sbm`/`$srm`/`$sem` are never sent; no block/parry result exists. | 0 of 545 `stu` key sets. Caveat: a server parry reported as "dodge" cannot be ruled out. |
| 12 | XP table | The wiki XP table matches all 97 collected `levelUp` levels. | Data. |
| 13 | Enhancement budget | The wiki's level-100 totals (200/150/120) are the rarity 6-7 case of `getIBudget(EnhLvl, EnhRty)` × slot ratio (weapon 0.33, armor/helm 0.25, cape 0.20); rarity 1 gives 189/143/114. | Client code + data. |
| 14 | Server rate limit | "Please slow down. Last action was too soon!" (~66.8k) is server-side; the client also has its own lockouts (buy 1 s, quest complete 1.25 s, equip 1.5 s…). | `ServerMessages` + client code. |
| 15 | Class passives | Round additive passives explain stat residuals: StoneCrusher +0.20 haste and Resonance +0.30; ArchPaladin's rank passive +10 % hit (absent at levels 75-76). | Data under the correct category. |

## 2. Corrected beliefs (what we had wrong)

- `StatEngine` derived stats (§1.2) — replace with the client model.
- PLAN's "`$cmc` always 1" — false (§1.7).
- "Wiki enhancement totals are fixed" — they depend on rarity (§1.13).
- "Minimum interval between uses = cooldown at the haste cap" — the minimum is the wrong statistic (§3.2).
- **Collector bug:** 634 of 645 captured skill ranges are 20000: Skua's `infiniteRange()` overwrites the range before
  the collector reads `bot.Player.Skills`; raw `sAct` packets carry 301/808/3000/401/505. It reaches the simulator
  (`StatEngine.cs:575`).
- **Collector data quality:** 124 stat rows (0.7 %) in 27 classes were written under the wrong class during class
  changes (innate stats of another category); weapon-pass stat snapshots straddle weapon swaps (wDPS and AP of the
  previous weapon). The crit stat snapshot is biased toward unbuffed moments (only `stu` packets with a core stat
  are snapshotted, but crit/haste updates arrive ~312k times).
- `SimWorld.Auras.cs:413-422` CooldownChange reset/reduce has no client counterpart (the client only zeroes cooldowns
  on a class change): keep it reported as synthesized until a packet shows it.

## 3. Explained with good confidence (strong / inference)

1. **Crit gap** (observed crit share far above the stat snapshot, e.g. Barber 0.55-0.70 vs 0.26-0.38): self-buffs
   plus snapshot bias, no missing formula. Barber "Good looks" +5 % × 5 stacks permanently up = +0.25; buffed Barber
   snapshots reach 0.798; Cryomancer snapshot 1.15 vs observed 0.91 shows a fixed snapshot is the wrong reference.
   "True crit = crit + enemy dodge" is a PvP claim and adds ~nothing in PvE. *Strong.*
2. **Auto attacks under 1,000 ms** (415-824 ms): the client resets the auto attack chain to "fire now" on target
   loss/death, `cancelTarget`, cell change and Skua's `CancelAutoAttack`; within one target the interval never drops
   below cd × haste. **Skills 4-10 % under the cap:** no client path; likely arrival jitter (the collector timestamps
   arrivals). *Client-code + inference; testable.*
   **Corrected 2026-12-16:** the "fire now" reset after a target change is not what the packets show, and packets win over the client
   code. In 31 classes the median interval after a target change is 1.46 x the usual one and only 5 % (median) come before 0.8 x of it
   ([2026-12-16_farm_accuracy.md](2026-12-16_farm_accuracy.md)). The simulator keeps the auto attack's cooldown over a target change.
3. **Mana +3 / +15 quiet steps:** +3 in combat (period ~12.5 s, inference); +15 out of combat may be rest ticks
   (rest only works out of combat; the client sends one request per rest call and does not repeat it, Skua's
   `RestPackets` sends one every 1.2 s; corrected by [2026-12-12_regen.md](2026-12-12_regen.md)). The 2014 "8 per 6 s" out of combat is contradicted.
   **Settled 2026-12-12** (511 steps, 4 classes, solo rooms, [2026-12-12_regen.md](2026-12-12_regen.md) §6): a passive
   regeneration on a ~1,009 ms server tick. Out of combat +15 % max HP (rounded up) and +15 mana every 6 ticks, every
   tick after one rest request until full; in combat +3 mana every 9 ticks and no HP.
4. **The +2 mana step** (Arachnomancer, Shaman, Mana Vamp +12): most frequent with `$cmc` 0.8, which appears in 20+
   classes and not tied to gear → a party aura (cost 0.8 + restore). Candidates: Bard/StoneCrusher "Dissonance"
   (mana to allies hitting the target). *Inference; needs a solo session.*
5. **HPREL mana** (gain rises with damage / own max HP, crits add a factor; StoneCrusher +5/+6 hit vs +23..+29
   crit; slopes ~20-30 ArchPaladin, ~40 Blaze Binder/StoneCrusher; Glacial Berserker up to +68): the model is
   confirmed, the formula is not — no source gives one; fitting needs raw (damage, max HP, crit, delta) tuples. HPREL
   classes also get +3 when attacked at class-specific rates (19-91 %), which the wiki does not state.
6. **CP per kill:** the wiki/user rule (230 + 25 × rank, −10 %/level beyond 10 levels below, 5 % floor, rounded up)
   reproduces the collected scales (13/14/16 = floor; 153-190 = 50 %). Unexplained: rank-9 values 49/75/104. The
   2018 design note's −5 %/level is outdated.
7. **Respawn** ~2.45 s almost everywhere, but biased upward: the collector drops samples under 500 ms.

## 4. Open disputes

- **Drop rolls in a group** (user rule: one roll per kill, shared by every participant). Calamitas saw 17 of 32 items
  drift down and an Ice Needle all-clients rate ≈ 1 − (1 − 0.52)². Skeletron and the director read it as consistent
  with the user's rule: the 0.52 came from legacy own-client counters that stopped updating around collector 1.6.0
  (different periods), and every drifting item has a per-client limit (Ice Needle MaxStack 600 + quest "Cold
  Hearted", a MaxStack 1 scroll, a 20-stack quest item) — one shared roll delivered only to clients that can still
  take the item explains own rate < union rate and the downward drift; "Already have a full stack" arrives 2.59M
  times. MoonLord leans to per-client rolls. **No change to the user's rule;** the test that settles it: drop counts
  split by how many clients saw the kill and by eligibility (stack, quest active, item in bank).
- **Skill hit vs weapon DPS:** a simple "hit = 2 × DPS × skill damage × All Out" does not fit (median
  observed/expected 1.88 AP2, 2.06 DK2, 1.21 SP2); Barber's two hit centres differ by 1.85 where wDPS predicts 1.65, so
  the server may scale the weapon part and the AP part separately. `dsrc` codes are server-only and undecoded.
- **INT for casters:** `$cmo` = 1 + INT/div/100 on top of SP (client code, e.g. Blaze Binder +42 % magic damage);
  the in-game tooltip says INT adds crit. Not yet tested against damage.

## 5. Server-only (the client cannot show it)

The damage roll and how multipliers combine (`dsrc`), crit/dodge/miss rolls and level-difference effects, monster
attack interval and damage, respawn delay, all HP and mana regen including class mana rules, rest amounts, aura stat
effects / stacking / duration, whether the server caps haste or damage taken, DoT tick timing, drops.
(2026-12-12: passive HP/mana regen and rest amounts are now measured, §3.3; class mana rules are still open. When the player leaves combat: [2026-12-12_combat_exit.md](2026-12-12_combat_exit.md).)

## 6. Unknown commands, now identified (client code)

`castWait` fishing minigame · `seia` consumable to the potion slot (5 s lockdown) · `event`, `clockTick`,
`dungeonCompleted` map-scripted events · `resTimed` respawn after death (client counts 10 s, then `resPlayerTimed`) ·
`spcs` swaps the monster in a map slot for another that starts dead (3,543 seen, no sample, not simulated) · `mtcid`
server-forced cell move · `gsupdate` map kill counter · `hi` ping answer that also unlocks pending actions ·
`xpboost`/`gboost`/`repboost`/`cpboost` timed personal reward boosts (context for reward samples) · `di`/`gi`/`ga`/`gd`
carry other players' names: never sample.

## 7. Mechanics nobody has covered yet

Drop eligibility (stack, quest, bank); class rank passives (ranks 4 and 10); party buff stacking per caster (the
client keeps one aura entry per caster); monster damage vs monster wDPS; level-difference effects (no source at all);
HP regen (no source); consumables and boosts; enhancement proc rates; multi-target order (lowest HP first, selected
target first; range ≤ 301 uses a box); a refused action gives the cooldown back; class change resets every cooldown;
hostile skill with no target auto-selects one; out-of-range auto attack retries every 500 ms; "Skill Locked" and
"Safeguard" auras; aggressive (`bRed`) monsters re-aggro on respawn; `SimWorld.Rest()` healed at once even in combat and
ignored mana (the client: out of combat only, one request per call; fixed 2026-12-12). HP regen: measured 2026-12-12, §3.3.

## 8. Source reliability

| Source | Matched | Contradicted | Verdict |
|---|---|---|---|
| Game client code (Game4000r9.swf, skua.swf, Skua.Core) | 7+ | 0 | Highest for formulas and client rules; says nothing about server-only rules. Game4000r9 may not be the exact build Skua loads today. |
| AQW Wiki | 8+ | 1 (literal "strike" wording for mana) | High for facts and class text; no numbers for damage or mana amounts. |
| Legendary Ash "A Guide on Stats" (2012, forums2.battleon.com/f/tm.asp?m=20894132) | ~30 values | 0 | High (old but exact). |
| AQW Advanced Mechanics site (sites.google.com/view/aqwadvancedmechanics) | 5 | 1 (PvP crit + dodge claim) | Good for PvE stats and mana models. |
| Hardcastle "A Guide to Mana Regeneration" (2014, forums2…m=21588538) | 3 | 2 (out-of-combat 8/6 s; "taking a hit") | Medium: right on per-class aa models, wrong on regen. |
| 2018 design note (CP penalty −5 %/level) | — | 1 | Outdated. |
| In-game tooltips | — | 1 (INT text vs code) | Low. |

## 9. Stage tasks (approved by the user 2026-12-11, not started; tracked in PLAN.md)

1. **Simulator (MoonLord):** replace `StatEngine`'s derived stats with the client model (category from the class
   catalog or `sClassCat`), crit multiplier included; weapon damage from wDPS + `iRng` uniform ± spread (B4); keep
   CooldownChange synthesized; Rest out of combat only.
2. **Collector (Calamitas):** store `sClassCat` from `updateClass`; drop stat rows whose innate stats contradict the
   class (class-sync guard); keep the `sAct` skill range instead of Skua's 20000; take wDPS/AP only from a stat packet
   after an equip; time-weighted crit (or crit chance with each result); aa interval histograms split by target
   change and `$tha` updates; respawn samples without the 500 ms floor; drop counts split by clients that saw the kill
   and eligibility; raw HPREL tuples (bounded); own auras by caster with each mana/crit sample; allowlist an `spcs`
   sample.
3. **Class sampler:** a solo run (one account, no party) for mana; weapon pass with the same enhancement level on
   every weapon, plus one caster class.
4. **Sources (Skeletron):** drop eligibility and level-difference effects; the Game.swf build Skua loads today.
