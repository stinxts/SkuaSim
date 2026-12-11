# Round 2 — Skeletron: review of r1_moonlord.md and r1_calamitas.md

Read-only, 2026-12-11. Data: my copy `research\sk\gd.json` (live gamedata.json, 01:30), scripts in `research\sk\`
(new this round: `barber.ps1`, `items.ps1`, `recon.ps1`). Web this round: 2 searches, 1 fetch
(https://forums2.battleon.com/f/tm.asp?m=21588538, Hardcastle McCormick, "A Guide to Mana Regeneration", posted 2014-01-28,
edited 2016-11-02). No player names or player IDs are quoted.

---

## Part A — The four questions from the director

### (1) The crit gap (observed aa crit share far above the snapshot `$tcr`)

**Verdict: mostly a measurement artefact of how the snapshot is taken, plus real self and party auras. Not a formula gap.
"True crit = crit + enemy dodge" is not needed to explain it and is not supported for PvE.**

Evidence:
1. **The snapshot is not the crit at the moment of the hits (collector code).** `PacketCollectorEngine.StatsAndClasses.cs:466-520`
   (`HandleStatUpdatePacket`) merges every `stu` delta into RAM. It writes a `StatsByProfile` snapshot **only when the packet
   carries a core key** (`$STR…$LCK`, `$ap`, `$sp`: `if (!carriesCore …) return;`). An aura that changes only `$tcr`/`$tha` (the
   census has `{$tcr,$tha}` stu 311,970 times, per MoonLord) never produces a snapshot. So snapshots are biased toward the moments
   when gear/level/class change, which are usually out of combat and unbuffed. Confidence: client-side collector code
   (our own), certain.
2. **Barber, the case with the biggest gap, buffs its own crit.** Wiki (local catalog, https://aqwwiki.wikidot.com/barber,
   CC BY-SA 3.0): "Good looks" (rank 2, 5 s cooldown) "Applies Looking Sharp and Encouraged to you and up to 2 allies, which
   increases Crit Chance by 5%, stacking to 5, and Haste by 10%. Both effects last 10 seconds". The duration is twice the
   cooldown, so at full rotation it stays at +25 % crit. Snapshot `$tcr` 0.26-0.38 + 0.25 = 0.51-0.63, against Calamitas' observed
   0.55-0.70. DATA CHECK (`barber.ps1`): Barber's 14 snapshots have `$tcr` from 0.261 up to **0.798**, and the high ones (0.491,
   0.501, 0.513, 0.798) are buffed states caught by chance. **Matches in size.** The rest (≈ +0.05) fits a second caster of the same
   aura: 3-4 sampler accounts ran together, and the client keeps one aura entry *per caster* (MoonLord C10). Two Barbers would
   give up to +50 %. This last step is inference: it needs the aura timeline per sample.
3. **Other classes:** ArchFiend "Eyes of the Abyss: hit and crit +12 %" is a passive, so it is already in `stu`. Its 0.49-0.77
   vs 0.37-0.48 then needs timed buffs or party buffs. Shaman: "Primal Fury +8 %" is a passive; the remaining gap fits party
   auras (LoO "Clarity" etc. in the same rooms). Forced crits are exact (Calamitas §2: Blaze a1, LoO aa/a4, ADm a4 = 100 %). I
   agree, and they must be removed from any crit-rate comparison (my r1 +0.22 aa median included LoO's forced aa, so that
   number is inflated: **I withdraw it as evidence**).
4. **"True crit = displayed crit + enemy dodge"** (AQW Advanced Mechanics, PvP page; Molevolent/Jafeth/Frozen, PvP videos):
   for PvE this would add at most the monster's dodge. Our own avoided share is 0.25 % of results (Calamitas §1.7, MoonLord
   Q2), so monsters dodge almost never and the term adds ≈ 0. **Not supported for PvE (community, PvP-only evidence).** It may
   still hold in PvP, where it was measured.
5. Crit chance above 1.0 with a 0.91 observed rate (Cryomancer): needs the timeline too. Possible readings: target crit
   reduction (the wiki shows such auras exist, e.g. Dragon of Time), or snapshot staleness. **Unknown.**

**To settle it:** one solo, party-free sampler phase per class, plus the crit share split by own active crit auras (the C2
aura timeline). Until then the simulator should take crit from the client stat model **plus modelled auras from the class
specs**, never from observed aggregates.

### (2) Drop rates drifting down, and Ice Needle ≈ 1 − (1 − p)²

**Verdict: the data does not contradict "one roll per kill, shared". The drift is better explained by per-client eligibility
filters (max stack, quest state) and by a mismatched comparison basis. The user's rule stays. Calamitas' proposed test
(split by number of clients and by quest state) is the right one.**

Sources looked for: two web searches on per-player vs shared AQW drop rolls found **no AQW-specific public source**, only
other games (Dofus, RuneScape, Guild Wars). The BattleOn FAQ only says "check the wiki, you may be unlucky". Client code:
`dropItem` (Game.as:3401-3440) carries only `items{ItemID: {...,iQty}}` (and `Wheel`). It has no monster or kill reference, so
the client cannot tell a shared roll from a personal one. Quest items go to `addItems` (Game.as:3589). **There is no source
either way except the user's observation (user, 2026-11-25/27, memory).**

Why the 1 − (1 − p)² fit is not proof of per-client rolls:
- **The two rates do not share a basis.** The 0.52 own-client rate uses legacy `KillCount`/`DropEvents`, which Calamitas
  shows stopped updating around 1.6.0 (Shadowknight KillCount 5 vs credited 13,201). So 0.52 covers an older period than the
  credited 0.84 / 0.76. Matching 1 − 0.48² = 0.77 is a numerical coincidence between different periods.
- **The items have per-client eligibility (data, `items.ps1`):** Ice Needle is `Category Resource, MaxStack 600`,
  `RequiredByQuestIds` → the quest "Cold Hearted". Rogue Shadowknight Executed is `Category Quest Item, MaxStack 20`. Skeleton
  Lore Scroll has `MaxStack 1`. With one shared roll, a client receives the item only if it can take it (below max stack, and
  the quest active if the drop is quest-gated). Then each client's rate is p × P(eligible), and the union over clients is
  p × P(any client eligible). That gives exactly the observed pattern: own rate (0.52) < union (0.76-0.84) ≤ p.
- **Every drift is downward**, which fits eligibility being lost over time: items reach max stack, the scroll (MaxStack 1) is
  already owned, quest items reach 20 before turn-in. Skeleton Lore Scroll 0.09 → 0.03 is the clearest case, since a
  MaxStack-1 item stops for each client that owns it. Per-client rolls would not explain a *downward* drift at all.
- "An item at max stack (or without its quest active) does not drop" is a widely known AQW behaviour, but **I found no written
  source this round**: inference / community knowledge, to be checked. The test: a MaxStack-1 item's rate per client before vs
  after that client owns it (the collector sees inventory, which the 2026-12-10 user decision allows).

Recommendation: keep the shared-roll rule. Add eligibility (stack, quest-active) to the drop sample context, and compute
rates only over eligible kills. That also fits the CLAUDE.md invariant that quest-gated denominators come from
`CreditedKillsByActiveQuestSet`.

### (3) Stat-model counts: mine 1,575 / 4,852 "all exact" vs MoonLord 544 / 544 AP/SP

**Verdict: both are right; they measure different things on different sets. Reconciled numbers (`recon.ps1`):**

| set | snapshots | AP & SP exact (tolerance 0) | AP, SP, crit, haste, evasion, crit mult all exact |
|---|---|---|---|
| `StatsByLevel` with BaseStats+ItemStats (MoonLord's set) | 544 | 511 | 167 |
| `StatsByLevel` all | 719 | 680 | 202 |
| `StatsByProfile` with BaseStats+ItemStats | 3,754 | 3,582 | 1,244 |
| `StatsByProfile` all (my r1 set) | 4,852 | 4,622 | 1,497 (1,575 with hit ignored and ±1 AP/SP, my r1 rule) |

- The differences come from (a) the set (`StatsByLevel` vs `StatsByProfile`), (b) AP/SP tolerance ±1 vs 0, and (c) which stats
  must match: MoonLord counts each stat separately (crit 205/544 within 0.0002, close to my 167-202 "all exact").
- My 511 vs MoonLord's 544 on the same set: **my script's rounding is the fault.** PowerShell `[math]::Round` defaults to
  banker's rounding, but AS3 `Math.round` rounds .5 up, so `round(1.4·STR)` and `round(0.7·LCK)` miss by 1 on halves. MoonLord's
  544/544 stands. The full-match counts are low because snapshots include auras (point (1) above), not because the formula is
  wrong. **Agreed conclusion: the formula is confirmed; residuals are additive auras.**
- wDPS: MoonLord 462/544 (85 %), mine 3,389/3,697 (92 %): same formula, different sets. Both see a group of misses (his: 75
  `W10:100` 20-40 low). I agree with his "stale `wDPS` vs later `$ap` delta" reading, since a `stu` can carry `$ap` without
  `wDPS`. Still open.
- Category ambiguity: MoonLord checked the fit against real `updateClass.sClassCat` samples (Kathool Adept C2, King's Echo C3
  fitted as C1 when auras are on). That explains my "one class, several categories" anomaly better than misattribution:
  **I refine my r1 claim**. Ambiguity under auras is the main cause. Recommendation: the collector should keep `sClassCat`
  from `updateClass` (MoonLord) instead of fitting it.

### (4) HPREL mana vs any source formula

**Verdict: no source gives a formula. The data (Calamitas §1.3) is the only quantitative evidence.**
- Wiki: "the amount depends on damage relative to their own HP total" (HPREL family, local catalog), with no numbers.
- Hardcastle (2014, community): the Mage model "gains varying mana from attacks of any kind, including skill damage"; "skill
  damage offsets the skill's mana cost"; "a hard-hitting skill can produce a net mana gain". **No formula, no ratio, no cap.**
  A comment (Shadowhunt, 2014-12-18): a miss or dodge gives no Mage-model mana from that skill, because no damage was dealt.
  Another comment (Dracojan, 2014-12-17): the gain comes first, then the cost, then the Mage-model regen.
- Against the data: Calamitas' "monotonic in damage / own HP max, crit boosted beyond the damage ratio" **agrees with**
  "varying mana from attacks". "Including skill damage" cannot be checked for HPREL skills from cells (§1.3 uses aa and procs).
  "Cost and gain in the same packet" (DoT §1.4) **agrees with** the net-value reading but cannot tell the order. The class
  slopes (AP ≈ 20-30, Blaze/StoneCrusher ≈ 40 per 1.0 ratio) have no source. So the formula has a class term, or Skua's
  `MaxHealth` is not the server's HP total. Calamitas' proposed raw-tuple sample is the only way forward.
- **Passive regen, a conflict to record:** Hardcastle gives in combat 3 / 10 s (data: steps of +3 always, period ≈ 12.5 s by
  inference, **matches**), out of combat **8 / 6 s**, resting 10 / 2 s. The data shows idle steps of **+3 and +15**, never +8
  (Calamitas §1.5). **Contradicts the 2014 out-of-combat number.** It was changed since, or +15 is a different state (rest?
  out-of-combat timer?). ArchPaladin never showing +15 and Barber only +15 is unexplained.
- Hardcastle also lists DeathKnight "2 mana whenever they damage an enemy". That is the same +2-per-damage size as Dragon of
  Time's wiki rule (Calamitas §1.4, confirmed). It may hint at the unknown recurring +2 on Arachnomancer/Shaman (§1.8): a shared
  "+2 on damage" effect from an aura or enhancement. **Inference only.**
- Hardcastle's Warrior 6/9 + 3 per hit taken and Rogue 3/5 + 9 per dodge **match the data exactly** (Barber, Arachnomancer;
  Calamitas §1.2). It is a good source for model numbers, weak for timings, and 2014-dated.

---

## Part B — Claim-by-claim review

### MoonLord (r1_moonlord.md)

| claim | verdict | evidence |
|---|---|---|
| H1 client stat formula = server | **agree** | same code read independently (my r1 §2); reconciliation in (3) |
| H1 "`applyCoreStatRatings` never called by the client" | **agree, refine** | so the client never shows its own computation, and the match with `stu` means the server runs the same formula: client-code that *documents* server logic |
| H2 INT → `$cmi`/`$cmo` | **agree** | AQW Advanced Mechanics "0.126984127 % Mag Out per INT at L100" = 1/787.5, exactly |
| `$`-stat dictionary; `$cmc` values | **agree** | my `mods.ps1`: `cmc` −0.83 … 1.1. The negative minimum looks like aura deltas applied to a merged state: check |
| `$dsh` = Dash spirit cost | **agree** (I had it as unknown) | 50 in every snapshot |
| C1 block/parry/resist dead | **agree** | no `$tbl/$tpa/$tre` in my snapshots either |
| C2 haste clamp client-side | **agree** | mine: 565 / 4,852 profile snapshots > 0.5 |
| C3 display caps ≠ mechanic caps | **agree** | mine: `cai` min −0.70, `cmi` min −0.058 |
| C4 weapon DPS/range | **agree**; Calamitas §4 then confirmed the ± uniform range with the weapon pass |
| C5-C9, C14, C16 client pipeline, rest, locks | **agree (client-code)**; outside my domain. C16's action locks are a script-relevant behaviour, and I support modelling them |
| C11 10 s respawn is client-driven | **agree, add**: the community gives no other number; not tested |
| C15 no client regen code | **agree**; Hardcastle's numbers are the only external source (Part A.4) |
| Q2 own avoid 0.25 % vs hit < 1 for 188 snapshots | **refine**: Calamitas §5 shows monsters miss ≈ 10 % = client `baseMiss` 0.1 with `$thi` 0, so the 0.9 + `$thi` model **fits monsters**. For players the near-zero avoid rate points to level difference or monster `$tdo` ≈ 0; no source either way |
| Source verdict "tooltip texts low" | **agree** | INT tooltip contradicts code and data |

### Calamitas (r1_calamitas.md)

| claim | verdict | evidence |
|---|---|---|
| 1.1 cost = round(MpCost × `$cmc`) in the same `ct` | **agree** | client-code (MoonLord C5) + exact cells |
| 1.2 STRIKE/DODGE gains from aa only; 6/9, 3/5, +9 dodge, +3 struck | **agree; source upgrade**: Hardcastle 2014 states these exact numbers as "auto attack" values (Warrior/Rogue models) | matches |
| 1.2 "struck" pays on dodged attacks too (Barber) | **agree, refine**: Hardcastle says "taking a hit… 3 mana", so the data **contradicts** the "hit" wording; the data wins |
| 1.3 HPREL monotonic, crit boost | **agree** | see A.4; no formula source |
| 1.4 DoT +2 per damaged target | **agree** | wiki + data; same size as Hardcastle's DeathKnight rule |
| 1.5 regen +3 combat, +3/+15 idle | **agree on data; conflict with source** | Hardcastle 8/6 s out of combat (A.4) |
| 1.6 Mana Vamp +10 even when dodged | **agree** | wiki forge/awe text says "+10 mana" with no hit condition (StatEngine.cs:259 cites it) |
| 1.8 unknown +2 | **agree unknown** | DeathKnight-style "+2 on damage" is a candidate (inference) |
| 2 forced crits exact; crit mult = `$scm` | **agree** | my r1: median ratio 0.996 over 141 profiles |
| 2 "crit chance stat does not predict crit rate" | **refine** | explained by snapshot bias + Barber's own +25 % (A.1) |
| 3 min interval ≈ cd × 0.5 | **agree**; below-cap cases: (b) the client's aa-after-skill and MoonLord's C8 (a haste `stu` restarts the aa timer) both move aa timing. Add C8 to the list |
| 4 iRng = uniform ± % | **agree**; matches my r1 spread-by-iRng table and the client display code |
| 4 "mid depends on enhancement level, not item level" | **agree (client-code)**: wDPS uses `H(EnhLvl)` (Game.as:7996) |
| 5 monster miss ≈ 10 % | **agree, source found**: client `coreValues.baseMiss` 0.1 (Game.as:549) and the community "Hit base 90 %" |
| 5 respawn biased by the 500 ms floor | **agree**; no external source on respawn |
| 6 CP "constant per rank, independent of the level gap; base from map context" | **dispute** | the user/wiki rule explains the other scales exactly: 230 + 25·rank × level-gap factor, rounded up. 5 % floor: 255·0.05 = 12.75 → **13**, 280·0.05 = **14**, 305·0.05 = 15.25 → **16** (Calamitas' 13/14/16). 50 % factor (15 levels below): ranks 3-6 → 305·0.5 = 152.5 → **153**, 330·0.5 = **165**, 355·0.5 = 177.5 → **178**, 380·0.5 = **190** (her 153/165/178/190). So these are level-gap penalties, not map bases. **But** her "Bone Berserker level 1 gives 255" contradicts the penalty if the character was ≥ 12 levels above. To check: the character's level at that kill and the monster's real level. Rank-9 values 49/75/104 do not fit a clean factor: unknown |
| 7 drift down, per-client rolls | **refine** | Part A.2: eligibility + basis mismatch; the shared rule stands until the split test |
| 8 census (`str:warning`, boosts, `spcs`…) | **agree**; boosts (`gboost`/`xpboost`/`cpboost`/`repboost`) must be context on reward samples, because boosts add (StatEngine.cs:42-46, user rule) |

---

## Part C — Mechanics nobody covered

1. **Drop eligibility:** max stack and quest-gated drops (A.2), and what happens to temp quest items at their quest maximum.
   No written source yet.
2. **Class rank effects:** passives unlock at rank 4 and rank 10 (Barber wiki: "Pristine"/"Precision" rank 4, "Smooth Triminal"
   rank 10), so stats and avoidance change with rank. Profiles are keyed by rank (`R10`), but no review compared R<4 vs R≥4.
3. **Per-caster aura stacking in parties** (MoonLord C10 + Barber "up to 2 allies"): the stacking of the same buff from several
   casters is server-only and untested. It matters for every army script.
4. **Monster stat model:** monsters send `iLvl`, `intHP`, `wDPS` (MoonLord C12). No one tested monster damage vs `wDPS` (a
   2 × wDPS per hit like the player's?) nor monster crit.
5. **Level difference** on hit/dodge/damage/XP/gold: no source in any file. Only the CP penalty is sourced.
6. **`$sem` "event value" (LCK)**: never sent by the server; whether LCK affects drops/gold is unknown. Never assume it.
7. **Consumables and boosts** (potions, elixirs, `xpboost`…): in the census, not in any r1.
8. **Enhancement proc chances** (Awe/Forge procs p2-p13): the wiki gives the chances (StatEngine comments); the data has
   per-proc `Uses`. Proc rate vs aa count could be checked next round (not done).

---

## Part D — Source reliability (after rounds 1-2)

| Source | Type | Matched | Contradicted | Verdict |
|---|---|---|---|---|
| AQW client Game4000r9.swf: stat model, wDPS, iRng display, haste clamp, baseMiss, cost check | client-code | stat model (544/544 AP/SP; 3,922/4,852 with aura residuals), wDPS (85-92 %), iRng ± (weapon pass), haste clamp (min intervals), monster miss 0.1, mana cost (exact cells), enhancement budget (L100 totals) — **7** | 0 (display caps are display only, not wrong) | **highest** for formulas |
| Client in-game tooltip texts | official (text) | 0 | INT text — **1** | low |
| Skua.Core / skua.swf | client-code | infiniteRange (20000), canUseSkill — 2 | 0 | high for script semantics |
| Collector data (`stu`, buckets, census) | data | ground truth | caveats: stat snapshots only on core-stat packets (crit bias), legacy counters frozen, 500 ms respawn floor, `$cmc` sometimes stale, party mixing | high for counts/steps, medium for rates and timings |
| AQW Wiki (local cache, CC BY-SA 3.0) | wiki | XP table 97/97, enhancement totals, DoT can't crit, LoO always crit, Dragon of Time +2, Arachnomancer dodge gain, Barber crit buff size, item MaxStack/quest links — **8+** | "gain mana when they strike" read literally (skills don't pay) — 1 | high for rules and tables, no magnitudes |
| AQW Advanced Mechanics (Google Sites; Taryth, Molevolent et al.) | community | wDPS formula, Mag Out per INT, hit base 90 %, caps = client display caps, 80 % resistance number — **5** | PvP "true crit = crit + dodge" not supported in PvE (1); its own TDA example off by 1 point | good for stats, medium for rolls (PvP-measured) |
| Legendary Ash / Kain_, "A Guide on Stats" (2012) | community | every per-point table row vs client (**~30 values**), efficiency divisor | 0 (incomplete: no INT shield) | good, dated |
| Hardcastle McCormick, "A Guide to Mana Regeneration" (2014/2016) | community | Warrior 6/9 + 3, Rogue 3/5 + 9 dodge, combat regen 3 / ~10 s — **3** | out-of-combat 8 / 6 s vs data +3/+15 steps; "taking a hit" vs data "attacked, dodged too" — **2** | good for model numbers, outdated for regen |
| Artix Design Notes | official | class intent | CP −5 %/level (2018) vs −10 % (wiki+data) — 1 | official but dated; check numbers |
| User statements | user | CP rule (and now 13/14/16 and 153-190 explained), boosts additive, shared drops (not contradicted once eligibility is considered) | 0 | ground truth unless data says otherwise |
| Web search for AQW drop mechanics | — | nothing AQW-specific found | — | gap |

## Open items carried to the director
1. Crit: a solo, party-free sampler phase per class; crit split by own crit auras (aura timeline).
2. Drops: rates split by clients-that-saw-the-kill and by eligibility (stack < max, quest active); per-client before/after
   for MaxStack-1 items.
3. Collector: keep `sClassCat` from `updateClass`; take a stat snapshot on any `$tcr/$tha` change too (or keep a time-weighted
   crit), otherwise snapshot-based crit stays biased low.
4. CP: the character's level with each CP sample, to check the Bone Berserker 255 case.
5. My scripts: use AwayFromZero rounding to mirror AS3 `Math.round` (own fix, round 3 if needed).
