# Round 2 — MoonLord: review of r1_skeletron.md and r1_calamitas.md

Paths as in r1 (`G/` = `ffdec_out/game/scripts/`, `S/` = `ffdec_out/skua/scripts/skua/`). Data: my copies `research/ml/gd.json`
(2026-12-11 01:31) and `research/ml/ps.json`. All numbers below are my own runs on those copies unless marked as quoted.

## A. The five questions the director asked to settle

### (1) Minimum intervals below the haste cap

**What the client allows (client-code):**
- A skill can be resent only when `now − ts ≥ round(cd × (1 − min(max($tha, −1), 0.5)))` (World.as:9455-9490). After the server
  answers, `ts = max(reply − RTT/2, send + 20)` (World.as:10172). So the time between two *sends* of a skill is at least
  `cd·h + RTT/2`. The client cannot send it earlier.
- The auto attack chain: when the answer to an aa arrives, the timer is re-armed to `clamp(cd·h − RTT, cd·h − 100, cd·h)`
  (World.as:10140-10156). The time between two aa *sends* in an unbroken chain is therefore `RTT + max(cd·h − RTT, cd·h − 100) ≥ cd·h`.
- A `$tha` change restarts a running aa timer at `cd·h + 100` from now (Game.as:4390-4405). That only makes the next aa
  **later**, never earlier. Rising haste in the middle of a skill cooldown makes the skill ready sooner, but never before `cd·0.5`.
- **The aa chain is reset to "fire at once" by several client paths.** After any of these, the next aa goes out on the next
  `testAction` (Skua `Attack`/`approachTarget`, or any hostile skill through `if (!autoActionTimer.running && tgt=="h") testAction(aa)`),
  with no regard to when the last aa was sent:
  - `setTarget(null)` → `exitCombat` → `cancelAutoAttack` (World.as:8582-8587);
  - `cancelTarget` (8593-8597);
  - `testAction` finding the current target dead calls `setTarget(null)` (8880-8893), then auto-selects the first live
    monster for a tgt "h" skill (9019-9036);
  - `autoActionHandler` when the target is dead → `exitCombat` (9243-9257);
  - `exitCell` on every cell jump (World.as:2331-2339);
  - Skua `Combat.CancelAutoAttack` / `Exit`, and the CounterAttack handler (ScriptCombat).
- On top of this, a cooldown is **never shortened** by the client except on a class change. `sAct` after `updateClass` sets
  `ts = 0` for every slot (Game.as:4199-4229), and `seia` handles the potion slot. I found no handler that applies a server
  "reset/reduce cooldown". `applyAuraEffect` is never called, and aura packets carry only `nam,t,icon,dur,isNew,cInf,tInf`
  (scratch `ct_aura_*.json`, no `sta/val/typ`).

**Verdict:**
- **Auto attack 415-824 ms (StoneCrusher, DoT, Blaze, LoO, ArchFiend): explained by client-code as target-switch resets.**
  These are fast multi-target farm classes that kill monsters every few seconds. Each kill, or jump to another cell, re-arms
  "fire at once", and the next skill or `Attack` call sends an aa straight away.
  - Prediction (testable now from `sarsa` tInf): aa intervals between two aa on the **same** target never go below about
    `cd·h`; the short ones all sit across a target change or a cell jump.
  - Packet bunching cannot produce 585 ms below the floor on its own unless one-way delays vary that much (see the next point).
  - Dragon of Time's Results > Uses (Calamitas) is separate: its aa has `tgtMax > 1`.
- **Skills 4-10 % under `cd·0.5` (AP a3/a4 ~500 ms, SC a3 ~584 ms, LoO a2, Cryo a4): not explained by any client path.**
  The client sends no earlier than `cd·h + RTT/2`. The measured interval is between *arrivals*:
  `(send₂ + down₂ + proc₂) − (send₁ + down₁ + proc₁)`. A slow first answer (server tick or lag spike of about 1-1.2 s with
  asymmetric legs) shortens one interval by about half that spike. The minimum over thousands of uses picks the worst spike.
  So this is **measurement (arrival jitter)**: inference, consistent with ~500 ms being a plausible lag spike.
  - Test: per-actRef histogram in 50 ms bins. Jitter gives a thin left tail under a sharp mode at `cd·h + RTT/2`. A real
    reduction would give a second mode.
- **Refines Calamitas §3 (c) "cooldown reductions":** they cannot speed up a client or Skua (`Skills.as` runs the same time
  check), unless the server re-sends `sAct`. **Disputes a part of our sim:** `SimWorld.Auras.cs:413-422` lets a CooldownChange
  "reset"/"reduce" make a skill usable earlier. I found no client path for that, so until a packet shows one it should stay
  `Trace.Synthesize`d or be gated. Confidence: client-code. Risk: a handler I did not find.

### (2) Hit/crit rolls: own avoid 0.25 % and the crit gap

**Client hints:**
- The client has **no roll code**. One result per target arrives in `sarsa[].a[].type` (World.as:10275 cases:
  hit/crit/miss/dodge/parry/block/none). The `fr` (forceResult) field of a skill replaces the whole outcome: Calamitas found
  `crit` always crits, and `hit` never crits and is never dodged. So the server produces **one category per target per
  action**, and a forced category bypasses both the avoid roll and the crit roll.
- The legacy table in `resetTableValues` (miss 0.1, dodge 0.04, parry 0.03, block 0, crit 0.05) is a WoW-style *attack
  table* layout. Parry and block are dead (r1 C1), so what is left is miss → dodge → crit.

**Data I re-ran:**
- **Monster → player miss ≈ 0.10-0.11 for most monsters (Calamitas §5) equals the client's `baseMiss` 0.1 with monster
  `$thi` = 0.** Monster levels vary a lot (level 1 to 255 entries), yet the miss stays at 0.10. So on monster attacks either
  the level-difference term is small or absent, or it only acts on dodge. Inference + data.
- **My Q2 is mostly resolved.** The level-100 sampler profiles have `$thi` median 0.097 (Barber, 8/14 below 0.1),
  0.090 (Blaze 6/8), 0.154 (StoneCrusher 15/31 below 0.1, min 0.042), ≥ 0.12 for Arachnomancer, Shaman and ArchPaladin,
  about 10.08 for Lord of Order (sure hit), and 0.19-0.49 for DoT, ArchFiend, ADm and Cryomancer.
  - The model `miss = max(0, 0.1 − $thi)` gives only a few tenths of a percent overall, so the 12 own misses in about 71k
    results are of the right size. My r1 "hit < 100 % in 188/544 snapshots" overstated the gap: most of those are short by
    less than 1-2 %.
  - Still open: StoneCrusher snapshots at 0.042 should miss about 5.8 % if `$thi` were steady. It is not (auras).
- **Dodges are 13× the misses (162 vs 12).** A surplus of hit does not remove the target's dodge. That fits a two-step roll
  (miss from attacker hit, then dodge from the defender's evasion), as the S3 PvP page says. A single shared table, where
  hit above the cap eats into dodge, would not fit. Inference.
  - Test: for monster attacks on the sampler classes, the dodge share should be `0.9 × player $tdo` (two-step) and not
    `$tdo` (one table). This needs the player's `$tdo` at the time of each attack. Collector: put `$tdo` into the `taken`
    context, the same way 1.8.1 does for `$cmc`.
- **Crit gap (Skeletron +0.216 on aa, Calamitas Barber 0.55-0.70 vs 0.26-0.38): the snapshot is the wrong denominator, not
  the formula.**
  - Barber L100 profiles alone show `CriticalChance` 0.26, 0.29, 0.30, 0.31, 0.38, 0.49, 0.50, 0.51, 0.55, 0.58, **0.80**.
    That is a 3× swing from auras, party buffs (3-4 accounts in one room) and procs.
  - Census: `{$tcr,$tha}` stu deltas 311,970 times, so crit changes several times a minute.
  - Cryomancer observed 0.91 with a snapshot of 1.15: in a two-step model with `min($tcr, 1)` on landed hits this would be
    100 %, so `$tcr` was not 1.15 all the time.
  - "True crit = displayed crit + enemy dodge" (S3) cannot give +0.2, because own dodges are 0.23 %.
  - Needed: a time-weighted `$tcr` per bucket. The collector already merges stu in RAM, so it could add `$tcr × Δt` between
    own results, or keep the `$tcr` at each own result in a context cell, as for `$cmc`.
  - Verdict: **agree with both: not testable from snapshots**. I add that the client gives no sign of a crit term beyond `$tcr`.

### (3) The +2 mana step (`$cmc` 0.8, Mana Vamp +12)

- Client: no regen code and no mana field in aura packets. Own `intMP` arrives only as a **resolved value** in `ct.p.<self>`
  or `uotls` (`userTreeWrite` just overwrites it). Every collector "step" is therefore the difference of two server
  snapshots: anything the server did to your mana between them is folded into one number. That includes a regen tick, a
  party member's mana effect, or a gain from another player's hit that the server applies to you. One `ct` also bundles
  `sarsa` and `a` entries from **several casters** (Game.as:4005-4065).
- `$cmc` 0.8 is not tied to gear. Grouped by enhancement-pattern signature, the 0.8 snapshots are spread thin (W6|C6|H6|K6
  52/616, W9|C9|H9|K9 27/977, others a few each) and appear in 20+ different classes (StoneCrusher 43, LoO 19, ArchPaladin 15,
  King's Echo 11, Dragonslayer General 10, Glacial Berserker 6, Shaman 2, Arachnomancer 0 in snapshots…). A value that is
  transient and the same across classes is what a **party aura** looks like, not an enhancement or a passive. Inference + data.
- **Reading:** while one party member's buff is up, others in the room get `$cmc` 0.8 **and** a +2 restore folded into their
  next packet. That would explain why +2 is 6× more frequent in the 0.8 cell for Arachnomancer. Mana Vamp 10 + 2 = 12 fits
  the same fold. Confidence: inference; no client evidence for a +2 in particular.
- Test the collector can already support, because the samples keep anonymized `<ALLY_n>`:
  - mark a mana sample when the same `ct` holds an `a[]` or `sarsa` entry whose `cInf` is another player (`p:<ALLY_n>`)
    and whose `tInf` includes self;
  - and/or record the `nam` of the own auras with `casterType == "p"` and `casterId ≠ self`. The client stores caster
    type and id per aura (auraDataOnly, World.as:10950-10960), so the data exists in the packet.
  - One solo session settles it.

### (4) wDPS and the ± iRng spread vs my Q4

- **Agree with Skeletron §3.1** (3,389/3,697 exact in `StatsByProfile`; my 462/544 in `StatsByLevel`).
- **Q4 resolved (inference, strong): the misses are a race between the weapon swap and the `wDPS` value, not a different
  formula.** Barber L100 profiles from the weapon pass:
  - `W1:100` with AP 761 → wDPS 91 = 15 + 76, so the weapon part is `round(H(1)/20·0.85)` = 15: a level-**1** weapon.
  - `W1:1` with AP 929 → wDPS 178 = 85 + 93: a level-**100** weapon.
  - The signature and `wDPS` are swapped between neighbouring profiles. The weapon-pass entries were written with the new
    signature but the old `wDPS` (or the reverse). The `W10:100` misses with an implied base of 45-65 are the same race
    against weapons of other enhancement levels.
  - For Calamitas: take `WeaponDps` only from a stu that comes *after* the equip confirmation.
- **Agree with §3.2 / Calamitas §4** that iRng is a symmetric ± % around the mid (client display code plus the weapon pass:
  10 → 1.21 vs 1.22, 15 → 1.35 vs 1.35).
- **Refine:** the hit is **not proportional to wDPS**.
  - Calamitas' Barber centres are about 235 (enhancement 1) and about 435 (enhancement 100), ratio 1.85.
  - wDPS on the same account (AP 929): 15 + 93 = 108 and 85 + 93 = 178, ratio 1.65.
  - Solving two equations gives a weapon part ×2.86 and an AP part ×2.07, with aa Damage 0.8, `$cao` 1.15.
  - The centres were read by eye, so this is only an indication, but it matches Skeletron's finding that
    "2 × DPS × Damage" is off.
  - The server may scale the weapon part and the AP part separately (`dsrc` "AP2" may mean "AP, 2 s").
  - Not testable precisely yet: needs aa hit means per weapon enhancement level at a fixed AP.
- **Skew at iRng 99 (Skeletron: median 134 in [13, 423]):** the client shows `hp` as sent by the server. If the server clips
  the last hit to the monster's remaining HP, killing blows skew low. Test: drop results whose target reaches `intHP` 0 in
  the same `ct`.

### (5) What the client does with the unexplained commands

| command | client handler | meaning / sim relevance |
|---|---|---|
| `castWait` | Game.as:4952 → `map.fishGame.castingWait(wait, derp)` | fishing minigame wait; ignore for combat |
| `seia` | Game.as:4309-4361 | answer to equipping a consumable into the potion slot `i1`: copies the item's action fields, keeps the old cooldown as `OldCD` if not ready (else `ts = 0`), clears the 5 s potion lockdown; with `equipPotionOnSeia` it uses the potion at once |
| `event` / `clockTick` / `dungeonCompleted` | Game.as:4460, 4950, 1235 → `world.mapEventTrigger` (queued, flushed after 450 ms, World.as:2431) | map-scripted events (boss phases, dungeon end); content-specific, per map |
| `resTimed` (`str:`) | Game.as:1466 | answer to `resPlayerTimed` after the 10 s death counter: move to the given cell/pad or the spawn point (r1 C11) |
| `spcs` | Game.as:1539-1583 | the monster in slot MonMapID becomes another MonID of its cluster, dead (HP 0) until respawn (r1 C13) |
| `mtcid` | Game.as:1718 → `moveToCellByIDb(id)` | server moves the player to a cell by id (scripted teleports, dungeons). Skua scripts can be moved without asking |
| `gsupdate` | Game.as:1399 → `map.killCount(n)` | map's kill counter (event maps); `frostupdate` similar |
| `hi` (str) | Game.as:1729 | ping answer: **unlocks every action still waiting for a server reply** (`unlockActions`) and cancels the connection/logout timer. So a lost `gar` answer is recovered here, not by a timeout |
| `xpboost`/`gboost`/`repboost`/`cpboost` | Game.as:4920-4931 → `manageXPBoost`… (Game.as:12534) | `op "+"/"-"`, `iSecsLeft`, `bShowShop`; text "All Experience rewards are doubled". These are timed personal boosts: reward samples need this state as context (agree with Calamitas) |
| `warning` (str) | Game.as:1419 → chat "warning" | **already collected**: `gamedata.ServerMessages` holds 57 texts with counts (dispute Calamitas §8 "never sampled") |
| `di` / `gi` / `ga` / `gd` | duel invite / guild invite / guild join / decline (Game.as:4556-4590, 4809) | carry other players' names (`owner`, `unm`, `gName`): **must never be sampled** (privacy) |

The `ServerMessages` warnings worth simulating (counts from gd.json):
- "Please slow down. Last action was too soon!" ×66,835: a **server-side** action rate limit, on top of the client locks
  in r1 C16;
- "You cannot do that too soon after combat." ×196: a server combat lockout for some action;
- "Try later, after you respawn." ×20;
- "Already have a full stack of that item." ×2.59 M; "Item already in your Bank." ×1.57 M.

No "Not enough mana" and no "not ready" text appears in the server messages, which fits these refusals being client-only
(r1 C5).

## B. Claim-by-claim on the rest

**Skeletron**
- §0/§2.1-2.2 stat model: **agree**. Independent check: AP/SP 544/544. I verified the `classCatMap` ratios on Blaze L78:
  P(78) = 596, C1 → STR 36, END 119, DEX 66, INT 197, WIS 89, LCK 89 = the captured `BaseStats`.
- §2.2 category anomaly: **refine**. Forcing the real `updateClass.sClassCat` (Kathool Adept C2, King's Echo C3) leaves only
  round residuals. C1/C2/C3 differ only in the WIS-crit and INT-haste coefficients, which are the stats auras move, so the
  fit flips. ArchPaladin's real category is M3 (packet sample). The cure is to store `sClassCat` from `updateClass`, which
  is in every class change; it is better than guessing whether there was a class-sync race.
- §3.1 wDPS: **agree**; misses explained in A(4).
- §3.2 range: **agree**; the skew note is refined in A(4).
- §3.3 `dsrc` unknown: **agree**. grep finds no `dsrc` read anywhere in G/ or S/.
- §4 crit: **agree**; see A(2).
- §5 haste uncapped (565/4,852 > 0.5): **agree** (mine: 109/544).
- §5 "client `applyAuraEffect` (Game.as:8148): + adds, * multiplies and rounds": **refine/dispute as evidence**. The function
  and `removeAuraEffect` have **no caller**, and live aura packets carry no `sta/typ/val`. It is legacy code and says nothing
  about how the server stacks auras.
- §5 display caps = S3's caps: **agree**. That is a strong point: S3 most likely read its caps off the client UI.
- §6 enhancement budget, §8 XP 97/97: not re-checked; no conflict with client code (`getIBudget` as quoted).
- §8 "Drops: one roll per kill, shared by the party": **conflicts with Calamitas §7**. See below.

**Calamitas**
- §1.1 cost = round(MpCost × `$cmc`), charged in the same `ct`: **agree**. It matches the client check exactly. The
  friendly-target exception arriving in a later `uotls` fits the client: `uotls` is a separate own-state update path
  (Game.as:1511).
- §1.2-1.4, 1.6 mana families: **no client evidence either way** (server-only). Agree they are confirmed-by-data as reported.
  §1.2 "only the aa pays the strike gain": plausible, and the client's aa and skills go through the same `gar`, so the
  server tells them apart by `ref`.
- §1.5 regen +3/+15: client side, `rest()` only runs at `intState == 1` and repeats `restRequest` every 2 s while HP, MP or
  SP is below max (World.as:7883-7920). The idle +15 steps may be **rest ticks** if the sampler's idle phase triggers resting.
  - Check whether the sampler or CoreBots calls `Player.Rest` (Skua `Rest` waits up to 20 s for full HP/MP).
  - ArchPaladin never showing +15 would then mean it never rested.
  - Inference; testable by marking samples after an own `restRequest`. The collector cannot see outgoing packets, but the
    `emotea rest` echo or the "Rest" state may be visible. Unknown.
- §1.8 +2: see A(3). The stale-`$cmc` example (Blaze a3 −14) fits stu arriving after the `ct`: the client applies stu in
  arrival order, and nothing ties a stu to a cast.
- §2 forced results exact, crit damage ratio = `$scm`: **agree** (matches `$scm` = crit damage multiplier). The crit-rate
  part is in A(2).
- §3: A(1).
- §4 weapon pass: **agree**; refined in A(4). Note: "mid depends on the weapon's enhancement level, not item level" is
  exactly `H(EnhLvl)` in `wDPS` (client-code), so this is now confirmed from two sides.
- §5 monster miss 0.10: **agree, and the client explains it** (`baseMiss` 0.1, monster `$thi` 0); see A(2).
- §5 respawn 2.45 s and the 500 ms filter bias: client-wise, respawn is only the server's `respawnMon`. Red monsters
  re-aggro on respawn (r1 C12), and that affects "time to next fight" in the sim. Agree the floor biases the mean.
- §6 CP: no client evidence (server-only).
- §7 drops not stable, union of per-client rolls: no client code is involved in drop rolls (`getDrop` and the drop UI only).
  Calamitas' 1 − (1 − 0.52)² = 0.77 match is striking, and it **contradicts the CLAUDE.md premise** for that item. Agree
  it is the highest-value check. Note: some items are quest-gated. The client hides drops of quests you don't have (the
  `monsterDrops`/`getDrop` UI), but the server decides per player. Per-client rolls for quest-gated items would be the
  natural design (inference).
- §8 census list: answered in A(5); `str:warning` is already collected.

## C. Mechanics nobody covered

1. **Action lock until the server answers** (`lock` set on send, cleared on `sar`/`sarsa` or by the `hi` ping). While an
   answer is pending, the same skill cannot be resent even if it is off cooldown. `iRes 0` gives the cooldown back. Not
   modelled in the sim (it assumes the server accepts instantly).
2. **Class change resets every cooldown** (`sAct` after `updateClass`: `ts = 0`, Game.as:4199-4229). A script that swaps
   classes mid-fight gets all skills ready. SkuaSim's `_skillUsedAtMs` is never reset on a class equip (grep). Worth
   modelling.
3. **Potion slot:** 5 s lockdown after equipping a consumable ("The potion is not quite ready yet."), a 3 s timeout on the
   server answer ("Your potion could not be used. Please try again.") and `OldCD` kept across re-equips (World.as:8905-8915,
   10202-10228).
4. **Auto-select of a target:** a tgt "h" skill with no target picks the first live, attackable monster in the cell. Scripts
   that call `UseSkill` without `Attack` still fight.
5. **Multi-target order = lowest current HP first** (after the selected target), cut to `tgtMax`; an aura can switch
   `tgtMax` (`toggleAoe`/`toggleAoeLimit`).
6. **Melee box range** (`range ≤ 301`: |dx| ≤ range, |dy| ≤ 30, scaled), circle beyond. Skua `infiniteRange` sets 20000,
   and the collector records that value (r1 C6).
7. **Out-of-range auto attack retries every 500 ms** instead of `cd` (World.as:9089-9097).
8. **"Skill Locked" aura** (val = skill name) blocks one skill; **"Safeguard"** (val = shield HP, `intSG`) absorbs damage.
   Both are server-driven, and the client only marks them.
9. **Server action rate limit** "Please slow down. Last action was too soon!" (66,835): a script that spams actions gets
   refused by the server, beyond the client locks. Worth a simulated refusal.
10. **Aggressive monsters (`bRed`) aggro on respawn** when the player is alive and in the cell (Game.as:1458): the next fight
    starts without `Attack`.
11. **Death:** auto attack cancelled, 10 s counter, then `resPlayerTimed` → `resTimed` with the destination cell. The
    client's "Feign" state is `intState 0`.

## D. Source catalog update (MoonLord, after round 2)

| source | verdict change | why |
|---|---|---|
| Game4000r9.swf client code | high (unchanged) | explained the aa below-floor (target resets), monster miss 0.10 (`baseMiss`), Q4 (weapon-pass race) and every listed command |
| Client dead code (`applyCoreStatRatings` caller-less but matches; `applyAuraEffect` caller-less and not matched by packets) | mixed | dead code can still mirror the server (stats: yes) or be legacy (aura effects: packets show no such fields). Each piece needs its own data check |
| gamedata `StatsByProfile/ByLevel` snapshots | medium for anything aura-driven | crit varies 0.26-0.80 within one Barber setup; `WeaponDps` can belong to the previous weapon |
| `ServerMessages` | high | real server texts with counts; they show the server-side rate limit and the combat lockout |
| S3 AQW Advanced Mechanics | medium (Skeletron) — I agree | its caps match the client display caps; its two-step roll fits the 162 dodge / 12 miss split |
