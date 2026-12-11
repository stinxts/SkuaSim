# Round 1 — Calamitas: what the collected data says (2026-12-11)

Data: copies taken 2026-12-11 04:30 UTC of `%APPDATA%\VibeSkua\SkuaSim\gamedata.json` (schema 6, 384,972 flushes,
collector versions up to 1.8.1+39d04b3 = 4,554 flushes), `packet_schemas.json`, `kill_journal.json`,
`class_sample_progress.json`, plus the dated backup `gamedata.v4-backup-20261129-185012.json` (for the drop test).
Working copies and scripts: `research\cal\` and `research\cal_scripts\` (PowerShell, read-only on the originals).
Derived dumps: `cal\mana_summary.txt`, `cal\mana_ctx.txt`, `cal\skills.txt`, `cal\crit.txt`, `cal\wpn.txt`.

**Context warning that applies to every number below (user caution, confirmed by the data).** The class buckets
mix several clients: the weapon-pass profiles show the same class/weapon under 3-4 different helm/cape enhancement
signatures at the same minute (`H28/K11`, `H10/K24`, `H9/K29`, `H25/K24`), i.e. 3-4 accounts ran the sampler at once,
and the kill journal shows kills seen by 3-6 clients in one room. So party buffs, other classes' auras and several
`$cmc` contexts are inside the class aggregates. I only compare values inside one class and, where possible, inside one
`$cmc` cell; I never pool across classes.

Conventions: "Hits" in all collector buckets = non-crit landed results; crit rate = C/(H+C). `p<N>` actRefs are
enhancement procs: `Procs` maps N → name (p2 Spiral Carve, p3 Awe Blast, p4 Health Vamp, p5 Mana Vamp, p10 Arcana's
Concerto, p12 Elysium, p13 Praxis).

---

## 1. Mana

### 1.1 Skill cost = round(MpCost × $cmc), and it is charged in the same `ct` that carries the cast
- Source: `cal\mana_ctx.txt` (cast buckets split by `$cmc`), skill `MpCost` from `Classes.<c>.Skills`. Confidence:
  **confirmed-by-data** (matches the client-code claim `round(mp × $cmc)` from the FFDec check).
- DATA CHECK — Barber (no gain on skills): a1 (5) → −5 ×545 at cmc 1, −3 ×198 at 0.67 (5×0.67=3.35); a2/a3 (10) → −10
  / −7 (6.7); a4 (40) → −40 ×109 / −27 ×109 (26.8). Every sample in every cell is the single predicted value. Alpha
  DOOMmega at 0.67: a1 −3, a2 −13 (20×0.67=13.4), a4 −7 (10×0.67=6.7). Blaze a2 (25) −25/−20 at 1/0.8; a3 (30) −14 at
  0.8?? → see 1.8. **Matches.**
- Settles the C1c open question "does the cost show in the `ct` with its `sarsa`": yes for hostile casts (100 % of
  Barber/ADm samples). Exception: Lord of Order's friendly-target a1/a3 — 58 of 825 a1 samples show 0 and the `uotls`
  bucket holds 49 × −20, so for some friendly casts the cost arrives in a later own `uotls`. **Attribution window
  needed only for `tgt=f` skills.**
- `$cmc` values seen in stat profiles (4,852 profiles): 1 ×3543, 0.8 ×102, 0.4 ×32, 0.67 ×28, 1.1 ×21, 0.17 ×8,
  0.5 ×6, 0.47 ×4, 0 ×3, 0.2 ×3, 0.85 ×2. (PLAN said "only 1 seen": no longer true.)

### 1.2 STRIKE / DODGE families: the gain comes from the auto attack, not from skill hits
- Wiki (local catalog `data\aqw_classes.json`): Barber / Shaman / Alpha DOOMmega "gain mana when they strike an enemy
  (more effective on crits) / are struck"; Arachnomancer "strike (more on crits) / dodge (restores HP as well)".
- DATA CHECK:
  - aa gains (cast:aa, n): Arachnomancer +3 ×1732 / +5 ×1786 / +7 ×236 (crits 1912 of 3755: +3 = hit, +5 = crit);
    Shaman +6 / +8 / +9 / +11 (n 632; +6/+9 at low/high damage ratio, see 1.8 for the +2); Barber aa values are in
    **Barber +6 ×1070 / +9 ×1568 with exactly 1568 crits** (n 2638, no other value). Community "Rogue aa 3 / crit 5"
    **matches Arachnomancer**; "Warrior 6 / 9" **matches Barber exactly** and Shaman's main pair.
  - Skill casts of these classes show **no strike gain** in the same packet: Barber/ADm are exactly −cost (1.1);
    Arachnomancer/Shaman are −cost or −cost+2 (the +2 is a separate effect, 1.8). Wiki says "strike an enemy";
    data says only the auto attack pays it (or skill-hit gains arrive later and are hidden in other buckets — no trace
    of that in quiet/aura buckets). **Contradicts a literal reading of the wiki; matches the community "aa" wording.**
  - Dodge: Arachnomancer `taken` with every attack avoided n=798 → +9 ×766, +12 ×24 (= 9+3 regen), +3 ×7, 0 ×1.
    **"+9 per dodge" (community Rogue) confirmed for Arachnomancer.** Landed hits on Arachnomancer: +3 ×20 of 20.
  - Struck: Barber `taken` n=602 → +3 ×574, +6 ×27, 0 ×1; **also +3 when every attack was dodged (35 of 36)**. So for
    Barber "are struck" = "is attacked" (dodges pay too). Shaman: 3 all-dodged samples → 0, landed → +3 (n tiny).
    Alpha DOOMmega n=4. Confidence: confirmed-by-data for Barber/Arachnomancer, **not testable yet** for Shaman/ADm (n<10).
- Mana Consumption does **not** scale gains: Arachnomancer aa at cmc 0.67 / 0.8 / 1 keeps the same +3/+5 steps;
  StoneCrusher aa and p3 histograms are the same shape at 0.8 and 1. Confirmed-by-data (for these two classes).

### 1.3 HPREL family ("relative to their own HP total"): a gain that grows with damage / own HP max, crits much more
- Wiki: StoneCrusher, Blaze Binder, ArchPaladin, ArchFiend, Cryomancer, Lord of Order (and Glacial Berserker in the
  0 AC text). Context cells from collector 1.8.1 (ownRatio = Σ damage / own HP max in ‰, Skua `Player.MaxHealth`).
- DATA CHECK (single-result casts, cmc 1 and 0.8 pooled because 1.2 shows no cmc effect):
  - ArchPaladin aa: ‰ 1-10 → 0; 20 → 0/1; 30-40 → 1; 50 → 1-2; 75 → 2; 100 → 2-4; 150 → 3-4; 200 → 4-5;
    300 → 4…21; 500 → 14-24. Monotonic. Non-crit slope ≈ 20-30 mana per 1.0 of ratio.
  - StoneCrusher aa: 50-100 ‰ → 2-5; 150 ‰ → 2-5 or 10-12; 200-300 ‰ → 10-19; 500 ‰ → 11-14 (bimodal = crit).
    StoneCrusher p3 (Awe Blast, 389 samples, 144 crits): +5/+6 non-crit vs +23…+29 crit — the +23…29 count (142)
    equals the crit count (144). **Crit multiplies the gain by ~4-5× while damage is only ~3× → "especially on
    crits" is a separate crit factor, not only the bigger damage.**
  - Blaze Binder aa: 50-75 ‰ → +3; 150 ‰ → +6; 200 ‰ → 7-16; 300 ‰ → 12-27; 500 ‰ → 23-52 (slope ≈ 40 non-crit).
  - Lord of Order aa (forced crit): 200-300 ‰ → 13-18; ≥500 ‰ → +26 ×467 of 469 (a flat 26 across a cell that
    spans 500-1000 ‰ → either a cap near 26 or the damage is nearly constant there; not decidable from cells).
  - Glacial Berserker aa: ≥1000 ‰ → +61…68 (n 5). So there is **no general cap at 26**.
  - Different classes have different slopes (AP ≈ 20-30, Blaze/SC ≈ 40 non-crit). Either the formula has a class
    term, or Skua's `Player.MaxHealth` differs from the HP total the server uses (buffs that change max HP).
- Confidence: **confirmed-by-data that the gain is monotonic in damage/own-HP and boosted on crit**; the formula is
  **not testable yet**: buckets keep cells, not (damage, HPmax, crit, delta) tuples. Needed: a capped raw-tuple sample
  list per class for `cast:aa` and single-result procs (e.g. first 256), with crit flag and `$cmc`.
- Taken on HPREL classes: +3 in 36 % (StoneCrusher, n 100), 19 % (Blaze, 59), 62 % (ArchFiend, 71), 78 % (AP, 23),
  91 % (LoO, 35), 38 % (Dragon of Time, 82). The rest is 0. The +3 does not depend on the hit landing (all-dodged
  samples get +3 too: LoO 9/9, AP 11/13, AF 20/32). The wiki gives these classes no struck rule. Two readings: (a) it is
  the passive regen step folded into the same packet, (b) a small "attacked" gain for some classes. The share varies
  too much between classes for (a) alone. **Unknown — not testable with cells; needs per-interval timing (1.5).**

### 1.4 Dragon of Time: +2 per damaged target, cost netted in the same packet
- Wiki: "You gain mana whenever an enemy takes damage from one of your skills."
- DATA CHECK: a1 (cost 0) → +2 ×3150, +4 ×534 (two targets); a3 (cost 0, `fr=hit`) → +2; a2 (15): −1/−4/−10/−13 at
  cmc 0.2/0.4/0.8/1 = round(15×cmc) − 2 in every cell; a4 (25): −3/−8/−18/−23 = round(25×cmc) − 2. **Matches**, and
  pins the order: gain and cost land in the same `ct` (net value). DoT runs with cmc 0.2/0.4 (own cost auras).

### 1.5 Passive regeneration — steps +3 (combat and idle) and +15 (idle only)
- Community: 3 mana / 10 s in combat (unmeasured).
- DATA CHECK: `quiet:combat` (own MP changed, nothing else in the packet, own intState 2) is **always +3** (all 12
  classes, 680 samples). `quiet:idle` (intState 1) is +3 or +15: Blaze 127/109, StoneCrusher 226/89, Arachnomancer
  210/45, Lord of Order 26/68, Shaman 67/19, **Barber 0/24 (only +15)**, **ArchPaladin 60/0 (only +3)**. Mean idle interval 0.8-1.9 s → idle regen ≈ 3.7-6.1
  mana/s (ΔSum/elapsed); the class sampler saw Arachnomancer 59 → 100 within its 30 s idle phase (lower bound 1.4/s).
- The combat period cannot be read from these buckets: intervals are "since the previous own value" and the server
  folds a regen step into whatever `ct` it sends next (+3 shows up in aura/tick/taken/mixed buckets too). A crude
  estimate from the `aura` bucket (P(+3 or +15 in an interval of mean length d) ≈ d/T) gives T ≈ 9-14 s per class
  (5 classes pooled: 3,200,955 ms / 257 steps ≈ 12.5 s), i.e. close to the community "3 per 10 s" — **inference**,
  biased by server batching.
- Open: what +15 is (rest state? out-of-combat timer?) and why ArchPaladin never shows it. Needed: own MP time series
  (value, ms since previous, intState) for quiet intervals — a 64-entry ring per class is enough.

### 1.6 Mana Vamp (p5) restores +10 even when its hit is dodged
- DATA CHECK: cast:p5 all-avoided — Blaze 11/11 → +10, Arachnomancer 5/6 → +10 (1 → +12), Shaman 4/4 → +10.
  Landed: +10 base (+13 on Blaze = 10 + HPREL 3; +12 on Arachnomancer/Shaman = 10 + the +2 of 1.8).
  Confidence: confirmed-by-data (n=21 for the dodged case). Relevant to "a miss costs no mana" — for a proc the
  restore does not depend on the result.

### 1.7 Own-cast misses exist but are rare (1.8.1 census)
- `mana:selfResultType`: hit 52,963, crit 17,240, none 15,939, **dodge 162, miss 12** → 0.25 % of damaging results
  avoided in the 1.8.1 sessions. `ct_self_cast_avoided` now has 12 samples (packet_schemas), but all of the ones I read
  are partial (one target of three dodged) or a p5 proc dodge; **no all-avoided paid skill cast yet**, so "a miss costs
  no mana" is still **not testable**.

### 1.8 UNKNOWN: a recurring +2 step tied to the `$cmc` 0.8 context
- Arachnomancer casts: a1 at cmc 1 → −6 ×788, −4 ×47 (6 %); at 0.8 → −5 ×189, −3 ×108 (36 %); at 0.67 → only −4.
  Shaman a1-a4: −cost+2 in 55 % (cmc 1) and 68 % (cmc 0.8) of casts. Arachnomancer aa +7 (= +5 crit + 2) is 21 % at
  cmc 0.8 vs 2.6 % at cmc 1. Mana Vamp +12 (= 10 + 2) on the same two classes.
- No wiki text of these classes gives +2. Candidates: a party member's mana aura (the user's "mana-helping classes";
  the army ran in the same rooms), or the aura/enhancement that also sets `$cmc` 0.8. **Unknown.** Needed: the own
  aura names active at the time of each sample (the aura timeline C2) or one solo session without party.
- Related anomaly: Blaze a3 (cost 30) shows −14 ×200 at cmc 0.8, where round(30×0.8) = 24 (−14 = 30×0.47, a cmc
  seen in profiles), and −20 ×79 at cmc 1 (= 30×0.67). So the `$cmc` recorded with the sample can be stale (the `stu` that changed it arrived after the
  cast). Small, but the cmc cells are not perfectly clean.

---

## 2. Crits

- **Forced results are exact.** `ForceResult='crit'` → every result is a crit: Blaze a1 1674/1674, Lord of Order aa
  4566/4566 and a4 1159/1159, ADm a4 77/77. `'hit'` → never crits: Blaze a4 0/1062, Shaman a4 0/120, DoT a3 0/6383 and
  0 dodges (wiki: "cannot be avoided, but cannot crit"). Confirmed-by-data + wiki.
- **Class rules from the wiki match:** Dragon of Time ("cannot crit"): 0 crits on aa/a1-a4 out of ~60,000 results,
  while its procs p2-p5 do crit (25-47 %). Lord of Order ("all attacks crit and never miss; enhancements and use
  items can miss and not crit"): aa/a4 100 % crit, 0 misses; its p2/p3 procs crit 55 %/33 % and get dodged (6/13).
- **Crit damage ratio = captured CriticalMultiplier.** Mean crit / mean hit of aa per stat profile vs the profile's
  `CriticalMultiplier`: Barber 3.766 vs 3.767; Blaze 3.688 vs 3.677 and 2.894 vs 2.875; StoneCrusher 2.973 vs 2.970;
  Shaman 2.692 vs 2.653 (`cal\crit.txt`, profiles with ≥ 100 aa results and no weapon change). Confirmed-by-data.
  Note the size: multipliers 2.4-5.0 (LoO 5.0), far from the old "1.5×" folk value.
- **Crit chance stat does not predict the observed crit rate.** aa crit rate vs profile `CriticalChance`: Barber
  0.55-0.70 vs 0.26-0.38; ArchFiend 0.49-0.77 vs 0.37-0.48; Shaman 0.68-0.75 vs 0.37; ArchPaladin 0.26-0.68 vs
  0.24-0.54; Cryomancer 0.94 at stat 0.90 but 0.91 at stat 1.15. The captured stat is a snapshot of `stu` (self buffs
  on or off at that moment) and party buffs (LoO Clarity, etc.) are in the fights. Not a formula problem we can solve
  from aggregates. **Contradicts any model "crit chance = captured stat"**; needed: crit counts split by own active
  crit auras (C2) or a solo, buff-free sampler phase.
- Captured stats exceed 1.0: Haste up to 1.457 (Glacial Berserker), 1.201 (LoO), 1.185 (Ninja); CritChance 1.147
  (Cryomancer). The haste cap (0.5) is supported by 2.2 below; the crit chance above 1 with a 0.91 observed rate is
  unexplained (target crit resistance? Dragon of Time's "reduces enemy crit chance" shows such auras exist).

## 3. Cooldowns, haste, auto attack timing (minimum intervals, packet arrival times)

- Most skills: min interval ≈ cd × 0.5 (haste cap) minus a little: Arachnomancer a1-a4 (6000) 2825-2992; ArchFiend a3/a4
  (26000) 12929/12986; Shadowstalker aa (1200) 668 vs 678 expected at haste 0.435; Alpha DOOMmega aa 1464 vs 1440 at
  haste 0.28; Glacial Berserker aa (3800) 2030 vs 1900 at the cap. **Matches** `cd × (1 − min(haste, 0.5))`.
- Below the cap by more than jitter: ArchPaladin a3/a4 (25000) 11996/11966 (−4 %), StoneCrusher a3 (12000) 5416 (−10 %),
  a4 (30000) 14493, LoO a2 (16000) 7538, Cryomancer a4 (24000) 11755. Auto attack far below: StoneCrusher 415, Dragon of
  Time 421, Blaze 558, LoO 661, ArchFiend 824 (cd 2000, cap → 1000). Explanations to test: (a) intervals are taken
  from packet arrival, and a late packet followed by an on-time one shortens one interval (bunching); (b) the client's
  "auto attack after a skill" (`testAction(getAutoAttack())` when the auto timer is idle) re-fires aa early;
  (c) cooldown reductions (StoneCrusher/LoO have CooldownChange texts). The minimum is the wrong statistic for (a).
  **Not testable yet**: needed an interval histogram per actRef (10 ms bins near cd×haste) instead of min/mean only.
- Dragon of Time aa: Results 28,915 > Uses 21,461 → its auto attack hits several targets.

## 4. Weapon damage range (`iRng`) — first real test, class sampler weapon pass

Profiles `…|I<ItemID>` at level 100 rank 10, same account (H10/K24), aa non-crit samples (first 64), `cal\wpn.txt`:

| Weapon | iRng | Enh | Barber aa hits (n) | max/min | ±iRng predicts |
|---|---|---|---|---|---|
| 4715 Dagger | 10 | W1:100 | 394-476 (36) | 1.21 | 1.22 |
| 15004 Mace | 15 | W1:1 | 200-270 (38) | 1.35 | 1.35 |
| 4867 Dagger | 80 | W1:1 | 77-421 (32) | 5.5 | 9.0 (tails thin at n=32) |
| 4939 Dagger | 99 | W1:1 | 26-454 (33) | 17 | ≈ 0…2× |
| 6138 Sword | 100 | W1:1 | 20-454 (36) | 23 | 0…2× |
| 61926 Sword | 0 (catalog) | W10:100 | **846 × 57 of 64** | — | fixed |

- Crits keep the same relative spread (4715: 1235-1502, ratio 1.22). The iRng-0 weapon gives one exact value (846
  hit / 3188 crit for Barber; 2121 / 7892 for ArchPaladin), the lower outliers being consistent with overkill clipping
  (not verified). **Confirmed-by-data: damage = mid × U(1 − iRng/100, 1 + iRng/100)** (uniform looks right; n too small
  to test the shape). Closes the PLAN open hypothesis "iRng = ±%".
- Mid value depends on the weapon's enhancement level, not item level: Barber iRng-15/80/99/100 weapons (enh level 1)
  all centre near 235; the enh-100 dagger centres near 435. Weapon-pass comparisons must hold the enhancement level
  constant (only 4715/8418 are enhanced to 100).

## 5. Monster attacks, player avoidance, respawn

- Monster attacks on players (`Monsters.*.Combat`, 40 monsters with ≥ 10k attacks): miss ≈ 0.10-0.11 for most
  (Frost Spirit, Vindicator Recruit, Icewing Warrior, Shadowknight, Skeletal Viking…), higher (0.20-0.38) for a few
  (Hydra Head 90, Aranx, Taro Blademaster, Ultra Vordred, Creel), 0 for Hydra Crew/Voice in the Sea. Player dodge
  0.21-0.46. **A ~10 % base monster miss is a pattern in the data** (inference; no source yet). The outliers are
  probably player debuffs on the monster or monster stats — unknown.
- Player attacks avoided by monsters: 0.25 % in 1.8.1 sessions (1.7); older class aggregates show 0-10 % per profile
  (Blaze lvl 80: 9.6 %, StoneCrusher lvl 98: 4.9 %, lvl 100 profiles mostly < 2 %). Lower-level profiles miss more,
  consistent with a level-difference effect, but the target's level is not stored with own results: **not testable
  yet** (needed: own result type by level gap).
- `AverageAttackIntervalMs` (monsters) still includes pauses (B2 note): 2.5-10 s. No minimum is stored. Not usable.
- **Respawn:** ~2.45 s average almost everywhere (20 busiest monsters: 2,157-2,564 ms; n 34k-113k each), max usually
  3-6 s. The many minima at 500-550 ms are the collector's own lower filter (`MinRespawnSampleMs = 500`,
  `PacketCollectorEngine.cs:1761`), so **faster respawns are being dropped and the average is biased upward**.
  A uniform spread of roughly 0.5-4.4 s fits a periodic server respawn sweep (inference). Needed: a respawn
  histogram without the 500 ms floor.

## 6. CP per kill (side finding for Skeletron)

- Constant per class rank, independent of player-monster level gap: Frost Spirit, Icewing Warrior, Ursice Savage, Bone
  Berserker (level 1!) all give 255/280/305/…/455 at ranks 1…9 (+25 per rank); in other maps the same scale is
  13/14/16 or 153/165/178/190. So the base CP comes from the map/context (icestormarena-type maps give 255), and rank
  adds ~10 % of base per rank. Rank-9 cells also hold rare low values (49, 75, 104) — unexplained.
  Confidence: confirmed-by-data for the rank step; the base rule is inference.

## 7. Drop rates are NOT stable between periods (data-quality finding)

- Test: rate in the Nov 29 backup vs rate of the increment since then (credited counts, basis `all_kills`, ≥ 1000 kills
  in each period): 32 pairs, **17 with |z| > 3, all decreases**. Examples: Shadowknight "Rogue Shadowknight Executed"
  0.87 → 0.47 (z −36); Hollowborn Sentinel "Valkyrie's Spear" 0.82 → 0.41; Skeletal Viking "Skeleton Lore Scroll"
  (official drop) 0.09 → 0.03; Ursice Savage "Ice Needle" 0.84 → 0.76. Stable ones: Treasure Chests (~0.01).
- Same item, two bases: Ice Needle own-client basis (frozen legacy counters) 6693/12919 = 0.52 vs credited 0.84 (old) /
  0.76 (new). If each client rolls its own drop and the journal unions drops over N clients, the union rate is
  1 − (1 − 0.52)^N = 0.77 for N = 2 — exactly the credited value. **This contradicts the CLAUDE.md premise "group drops
  are rolled once and shared" for this item**, unless quest state (items that only drop with the quest active, or
  stop at max stack) explains it. Also the legacy own counters (`KillCount`, `DropEvents`) stopped updating (Shadowknight
  KillCount 5 vs credited 13,201): they are not a usable basis any more.
- Needed (highest value of everything in this file): drop counts split by the number of clients that saw the kill
  (the journal already has `Clients`), and by quest-active state; then 1 vs N clients separates "shared" from "personal".

## 8. Census: commands nobody explains yet (`packet_schemas.json` CommandCounts, 706 keys)

- `str:warning` **5,596,166** (≈ 14 % of `ct` volume) — never sampled. Likely the server's refusals ("too soon",
  "out of range"…): the only server-side view of refused actions we have. Proposal: sample its text (server text, no
  names expected; verify before persisting).
- Unparsed or unexplained: `castWait` 1,894, `seia` 750, `event` 1,787, `str:resTimed` 9,757, `str:spcs` 3,543,
  `str:mtcid` 23,479, `str:gsupdate` 142, `str:hi` 100, `str:dungeonCompleted` 73, `Wheel`/`str:wheel`, `di`, `gi`, `ga`,
  `PVPA/PVPE/PVPS`, `gboost` 11 / `xpboost` / `cpboost` / `repboost` (boosts change reward numbers — must be context on
  reward samples), `str:uotls` 4.4M (string form beside the JSON `uotls` 4.0M). MoonLord can map these from the client.
- Monsters "Frost Spirit" level 255 and its CP 255 at rank 1 are a coincidence (other monsters give 255 at level 1-70).

---

## Source catalog (Calamitas)

| Source | Type | Verdict | Why |
|---|---|---|---|
| Collector `gamedata.json` buckets (1.7.0-1.8.1) | data | reliable for counts and exact steps; weak for timings | 1.1/1.4/2 exact in every cell; min intervals and respawn are biased by arrival jitter / the 500 ms floor; mixes clients and party contexts |
| Collector `$cmc` context per sample | data | mostly reliable | one stale case (Blaze a3 −14 under 0.8) |
| Legacy own counters (`KillCount`, `DropEvents`, `EligibleKills`) | data | not reliable now | frozen since ~1.6.0 |
| AQW Wiki class pages (local catalog) | wiki | good for rules, silent on numbers | matched 5 checks (DoT cannot crit, DoT gain per damaged enemy, LoO always crit / procs can miss, Arachnomancer dodge gain, DoT a3 unavoidable); "gain mana when they strike" is contradicted for skills of the STRIKE family (only aa pays) |
| Community "AQW Advanced Mechanics — mana" | community | partly right | matched: Rogue aa 3/5 + 9 per dodge (Arachnomancer), Warrior 6/9 pair (Shaman), +3 per hit taken (Barber, Arachnomancer); "3 per 10 s" plausible but not measured; "cost after the gain" is consistent with DoT (net in one packet) |
| Client code (FFDec, via MoonLord) | client-code | reliable | cost `round(mp × $cmc)` matched exactly; haste cap 0.5 matches most minimum intervals |
