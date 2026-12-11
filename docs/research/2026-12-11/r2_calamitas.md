# Round 2 — Calamitas: review of r1_skeletron.md and r1_moonlord.md

I re-ran every check on my own copy (`research\cal\gd.json`, 2026-12-11 04:30, newer than both reviewers' 01:30 copies),
with scripts in `research\cal_scripts\` (`statmodel.ps1` → `cal\statmodel.tsv`, `statsum.ps1`, `wpn2.ps1` → `cal\wpn2.txt`).
Read-only; no code, no commits. Context rule kept: 3-4 accounts ran the sampler at the same time in party rooms and the army
farmed elsewhere, so every class aggregate mixes party buffs. Below "agree / dispute / refine" is per claim.

---

## 1. Client stat model (`Game.applyCoreStatRatings`) — settled

**My method (stricter than both r1 checks).** I do not fit the category. I read it from the snapshot's innate stats:
`BaseStats` must equal `round(ratio_cat × P(L))` for all six stats (P(L) = round(15 + (L−1)/99 × 747)). That depends only on
class and level, never on gear or auras, so it is an independent check of the category. Then I apply the formulas (as both
r1 files state them, u = 0.39375·H(L)) to the captured totals and compare with the captured derived stats. 3,754 snapshots
in `StatsByProfile` have level + `BaseStats`; 3,658 of them match exactly one category's innate stats.

| value | exact (±0.0005, AP/SP integer) of 3,658 |
|---|---|
| AP and SP | **3,644 (99.6 %)** |
| `$cmi` | 3,575 |
| evasion | 3,378 |
| crit multiplier | 3,179 |
| crit | 2,283 |
| hit | 2,168 |
| haste | 1,988 |
| all 7 at once | 1,087 |

- **Agree with both: the formula is right** (client-code + confirmed-by-data). The two r1 numbers are not in conflict, they
  count different things: MoonLord's 544/544 is AP/SP only on `StatsByLevel` (fitted category); Skeletron's 1,575/4,852 is
  "all 7 exact under some fitted category, ±1 level". With the category fixed by innate stats, AP/SP is 99.6 % and the
  14 misses are all rows whose innate stats belong to another category (next point).
- **Residuals are additive passives and auras, not formula errors.** Of 2,557 non-exact rows with exact AP/SP, only 14 have
  any negative crit/haste residual. The positive residuals are round: crit +0.10 ×529, +0.08 ×167, +0.15 ×148, +0.30 ×137;
  haste +0.15 ×433, +0.10 ×425, +0.20 ×379; hit +0.10 ×920; evasion +0.15 ×134; crit mult +0.10 ×202; `$cmi` −0.35 ×28.
  Class checks: StoneCrusher (innate C2) haste +0.20 in 154/201 = wiki passive "Increases haste by 20 %", +0.30 crit/+0.50
  haste = Resonance "+30 % haste and crit"; Lord of Order (C2) haste +0.20 in 90/120 = passive "Increases Haste by 20 %";
  Dragon of Time (M3) haste +0.15 in 111/159 = "increasing your Haste by 15 %".
- **Dispute MoonLord Q3** ("StoneCrusher non-round offsets, +0.3199 haste / −0.0667 crit"): that is a wrong fitted category.
  StoneCrusher's innate stats are C2 in 201 of 206 rows, and under C2 its residuals are the round 0/+0.2/+0.3/+0.5 above.
- **Skeletron's class-sync suspicion: confirmed.** 124 rows (4,969 of 754,881 samples, 0.7 %) in 27 classes carry innate
  stats of a *different* category than the class's majority — impossible for a correctly labelled snapshot, since innate
  stats depend only on class and level. Examples: ArchPaladin M3 ×245 rows but C2 ×2 rows holding 981 samples; Lord of Order
  C2 ×120 but C1 (901 samples) and M4 (758 samples); Bard C2 ×195 plus C1/C3/M3/M4; Oracle C3 ×189 plus C1 ×16 (153 samples).
  These are stats written under the previous/next class name during a class change (the sampler changes class every few
  minutes on 4 accounts). Majority categories agree with every real `updateClass.sClassCat` MoonLord quoted (ArchPaladin M3,
  Arachnomancer M2, Blaze Binder C1, Mage C1, Void Highlord M1, Imperial Chunin M1). Also: Shaman's real data category is
  **C3** (187 rows), Bard **C2**, StoneCrusher **C2**, Lord of Order **C2**, Dragon of Time **M3**, Glacial Berserker **M4**,
  Oracle **C3**, Kathool Adept **C2** (MoonLord's C2 from `sClassCat` agrees).
  - Consequence for the simulator and for every stat-based check: **derive the category from `BaseStats` (exact test), take
    the majority per class, and drop the minority rows**. Fitting on derived stats is ambiguous between C1/C2/C3 when auras
    are active (MoonLord saw this for Kathool Adept / King's Echo).
  - Consequence for the collector (my area): class-tagged stats need the same class-sync guard the mana series already has
    (`IsClassSyncPending`). I will propose it as a stage task, not done here.
- **MoonLord Q1 (+0.10 hit in some snapshots): answered — class passives.** Not an enhancement: the +0.10 rows spread over all
  weapon/helm/cape patterns in proportion to their use (W9 350/1620, W6 239/975, W10 176/500…). By class: ArchPaladin 199
  of 254 rows (wiki passive "Your credence grants you an extra 100 % Endurance and 10 % hit chance"; the 25 rows without it
  are all at levels 75-76, i.e. before that rank passive was unlocked), Bard 136/207 (passive "Haste, Hit Chance, and Crit
  Chance increased by 10 %"), Cryomancer 16/28 (passive "Hit Chance and Crit Chance increased by 10 %"). The `$thi` +10 rows
  (94) are Lord of Order's "can never miss".

## 2. MoonLord's testable claims

- **C8 a `$tha` change restarts the auto attack timer — agree as client-code; not testable yet.** The collector keeps per
  actRef only Uses, IntervalSum, Min and Max. My r1 found aa minimum intervals *below* `cd × 0.5` (415-824 ms), which a
  restart (that only lengthens gaps) cannot explain; both effects need the same new data: aa interval histogram split by
  "a `$tha` stu arrived since the last aa". Proposed for the collector.
- **Q1 (+0.10 hit)**: answered above.
- **H2 `$cmo`/`$cmi` from INT — agree for the stat** (`$cmi` exact in 3,575 rows). "INT multiplies caster damage" is **not
  testable** with our data: no caster ran the weapon pass, and damage buckets do not keep `$cmo` per hit. Needed: a caster in
  the weapon pass plus `$cmo`/`$sp` with each profile.
- **C5 multi-target order (lowest current HP first) — not testable from packets.** The sarsa result order follows the `gar`
  list, but monster HP *before* the hit is not in the packet (only after). The only all-kill sample (Dragon of Time a4: two
  targets killed, the middle one dodged) is consistent with any order.
- **C6 Range 20000 = Skua `infiniteRange` — confirmed, and it is a collector data-quality bug.** `Classes[*].Skills[*].Range`:
  20000 ×634, 808 ×7, 3000 ×2, 301 ×2. skua.swf `api/Combat.as:23` sets every slot's `range = 20000`. The collector writes
  skills from two sources (`sAct` packet `so["range"]`, `PacketCollectorEngine.StatsAndClasses.cs:407`, and Skua
  `bot.Player.Skills`, `SkuaSimCollectorPlugin.cs:867`); the raw `sAct` samples never contain 20000, so the Skua path
  overwrote the real values. It reaches the simulator: `StatEngine.cs:575` copies `Range = c.Range` into the scripts' skill
  info. Fix belongs to the collector (keep the `sAct` range, ignore Skua's when it is 20000) — proposal only.
- **C13 `spcs` — agree.** Census `str:spcs` 3,543, no sample category exists (not in the sampler allowlist, no parser).
- **C11/C14/C15** (death 10 s, rest, no client regen) — agree; my r1 regen data (combat +3 only, idle +3/+15) is consistent
  with server-only regen. New hint for the +15: Skua/CoreBots rest calls send `restRequest` every 2 s (C14), and +15 appears
  only in the out-of-combat state; Barber idle is +15 in 24/24, ArchPaladin +3 in 60/60. Still unknown which state each was in.
- **C16 client action locks — refine: the server enforces a rate limit too.** `ServerMessages` holds
  "Please slow down. Last action was too soon!" ×66,822. So "too fast" scripts are refused in game by the server, not only by
  the client lock table. Worth simulating (it is script behaviour).

## 3. Weapon damage, `iRng`, enhancement level

- **iRng = ± % around the mean — agree with both, and the noise floor is not a roll floor.** Clean case: Barber (no
  aa-changing self buff), aa non-crit samples per account (`cal\wpn2.txt`): iRng 10 → half-width/mean 0.094, 0.094, 0.097
  (3 accounts); iRng 0 → **565 in 64 of 64 samples** (H9/K29), 846 in 57/64, 680 in 58/64 (the rest lower = overkill or
  another target); quartiles of iRng 10 at 0.23-0.26 / 0.71-0.80 of the range = uniform. So at iRng 0 the spread is 0.
- **Dispute the meaning of Skeletron's floor (0.14-0.25 at low iRng).** It comes from pooling and from class damage modes:
  Arachnomancer's iRng-0 aa has two exact values in a 1:2 ratio per account (488/976, 602/1204, 404/808; likely Spider Bite
  on a target with/without Venom Fangs — inference, the target's auras are not stored with the hit), ArchPaladin and ArchFiend show plateaus with a lower ramp (stacking buffs), plus the
  same class fighting under different accounts/`$cpo` (0.8 vs 1) and targets. Per class + account + weapon the floor is 0.
- **Skeletron's skew example (Barber iRng 99, median 134 in [13, 423]) — reproduced, refined.** It is one account
  (H28/K11, n 31) whose stat profile has `$cpo` 0.8; the other two accounts with the same weapon are symmetric (26-454,
  median 236, mean 241; 6-378, median 196). A mixture of two damage levels in one bucket, not evidence of a non-uniform roll.
  Distribution: **uniform is consistent with every clean bucket; not proven** (n ≤ 64 per bucket).
- **wDPS formula — reproduced:** captured `WeaponDps` = `round(H(wEnh)/20·0.85) + round(AP/10)` in **3,389/3,697** stat
  profiles, as Skeletron found. Misses concentrate on pattern W1 (51/119 exact): the weapon-pass profiles, i.e. weapon-swap
  moments; W10 420/504 (MoonLord's Q4 group).
- **Enhancement-level control: the weapon pass cannot test the AP term.** Barber's mean aa vs the formula's wDPS:
  2.70 at the enh-100 dagger, 2.19-2.37 at enh-1 weapons — not a constant factor. Worse, the stat profiles of the enh-1 weapons
  show *higher* AP than the enh-100 one for the same account (929 vs 761; 822 vs 714), which cannot be true for the same gear
  (an enh-100 weapon adds stats). So the stats of weapon-pass profiles were captured around swaps and are not trustworthy for a
  damage fit. What the weapon pass does prove: damage scales with the weapon's **enhancement level** (Barber mean ≈ 435 at
  enh 100 vs ≈ 240 at enh 1, same account) and not with item `iLvl` (4715 is item level 1). The next weapon pass should
  hold the enhancement level constant (all weapons enhanced to 100, or all unenhanced) and record the stats after the swap.

## 4. `StatEngine` vs the data — quantified

Fed with the captured totals (so only the derived-stat formulas are compared; DamageKind taken as magic for C*, physical for
M*, which is my approximation of its archetypes), over the 3,658 category-verified snapshots, sim minus captured:

| stat | median abs error | p90 abs error | mean signed |
|---|---|---|---|
| AP | 114 | 208 | +117 |
| SP | 98 | 226 | +51 |
| crit | 0.106 | 0.324 | −0.142 |
| haste | 0.239 | 0.484 | −0.288 (also capped at 0.5 in the state; server sends up to 5.3) |
| evasion | 0.099 | 0.179 | −0.122 |
| crit multiplier | 1.215 | 1.873 | −1.226 |

The client model gives 0 error on AP/SP in 99.6 % of the same rows. The crit-multiplier gap matters most for damage: the sim
uses ≈ 1.5-2.6 where the data shows 2.4-5.0, and my r1 showed avg crit / avg hit = captured `$scm`. StatEngine also blends
observed crit/dodge rates (35 % / 40 %) from profiles that, per section 1, include party buffs and mislabelled snapshots.
**Agree with Skeletron: contradicted by data; replace with the client model.**

## 5. "Block, parry, resistance are dead" — agree, with one caveat

- 0 of 545 `keys:stu:*` key sets carry `$tbl`, `$tpa`, `$tre`, `$sbm`, `$srm` or `$sem`; result `type` values in all samples are
  hit/crit/dodge/miss/none/cast; own-result census (1.8.1) has no block/parry; monster combat counters never saw one.
- Caveat: the client default `$tpa` = 0.03 is never overwritten, so we cannot exclude a server parry roll reported as "dodge".
  Not testable; nothing in the data needs it. Confidence: confirmed-by-data (absence), as MoonLord wrote.

## 6. Other claims

- Skeletron 2.1 HP = H(L) + 5·END: not re-run (MaxHealth is captured at a different moment than `stu`; class-sync rows would
  add noise — rerun after dropping the 124 mislabelled rows).
- Skeletron 4 crit damage = hit × `$scm`: agree (my r1: Barber 3.766 vs 3.767, Blaze, StoneCrusher, Shaman within 1.5 %).
- Skeletron 4 "observed crit above `$tcr`": agree; my r1 adds forced results and class passives (+0.10 crit rows above) as part
  of the gap.
- Skeletron 5 "`$cmc` −0.83 … 1.1": my copy's profiles show 0 … 1.1 (11 values); I did not see negatives — please give the row.
- Skeletron 8 "drops: one roll per kill, shared by the party": **disputed by my r1 section 7** (Ice Needle credited rate
  0.76-0.84 = 1 − (1 − 0.52)^2). New context for it: `ServerMessages` "Already have a full stack of that item." ×2,587,526
  and "Item already in your Bank." ×1,567,240 — max-stack and bank state are everywhere in these farms and must be part of any
  drop-rate test.
- Skeletron 8 CP rule "230 + 25·rank": my r1 data gives 255 at rank 1 … 455 at rank 9 in arena maps, i.e. 230 + 25·rank — agree.

## 7. Mechanics nobody covered

1. **Class-specific aa damage modes** (Arachnomancer exact ×2 on debuffed targets; AP/AF stack ramps). A damage model per class
   must split by the target's auras, not only by `iRng`.
2. **Server rate limit** ("Please slow down…", 66,822) on top of the client locks.
3. **Bard and StoneCrusher "Dissonance" give extra mana to allies striking the target** (wiki). A candidate for my r1 "+2"
   mana step on Arachnomancer/Shaman (party rooms). Still unknown; testable with a solo session.
4. **Correction of my own r1:** `str:warning` is not unsampled — the collector parses warnings into `ServerMessages`
   (`PacketCollectorEngine.ServerMessages.cs`, 57 entries). The 5.6 M count is dominated by the two inventory messages above.
5. "Room join failed, destination room is full" ×3,902: room caps, relevant to multi-account runs (Phase 4).

## Source catalog updates (Calamitas)

| Source | Verdict change | Why |
|---|---|---|
| Client `applyCoreStatRatings` | high → **confirmed** | AP/SP 3,644/3,658 with an independent category test |
| `StatsByProfile` snapshots | high → **medium** | 124 mislabelled rows (class-sync); weapon-pass AP inconsistent after swaps |
| Captured skill `Range` | **unreliable** | 634/645 are Skua's infiniteRange 20000 |
| AQW Wiki passives | good | explained the +0.10 hit (AP, Bard, Cryomancer) and the +0.15/+0.20 haste (DoT, LoO, StoneCrusher) residuals |
| `StatEngine.cs` derived stats | **contradicted** | errors in section 4 |
