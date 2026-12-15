# Collector gaps audit (2026-12-14)

Calamitas, investigation only (no Collector change). Data: a copy of the live `data\gamedata.json` (schema 9, 478,249
flushes, collector versions up to 1.12.0) and `data\packet_schemas.json` (real anonymized samples + command census),
`data\aqw_classes.json` and the wiki page cache. Read-only tool: `tools/analysis/collector_gaps.py <copy> mana|vitals|auras`.

Classes: **gap** = real Collector gap; **shortage** = the sampler will fill it; **sim** = simulator-only; **none** = no impact.
Ordered by impact on simulation accuracy.

## G1. Mana intervals that end at the pool maximum are dropped without a cause (gap, high)

- Code: `Parsing/PacketCollectorEngine.Mana.cs:138-144`. A paired interval whose value is `>= _selfMaxMana` only
  increments the class-wide `EndedAtMax` and returns before `classify()`. No cause, no delta, no auras.
- Size: **995,797 of 2,558,411 own mana observations (38.9 %)**; 36 of the 106 classes with >= 300 observations lose
  half or more. ShadowScythe General 98 %, Bard 98 %, Void Highlord 92 %, Hollowborn Vindicator 89 %, Cryomancer 83 %,
  Vampire Lord / Legion Revenant 80 %, Sentinel 78 %.
- Packet evidence (`packet_schemas.json`): own casts whose `ct.p.<SELF>.intMP` is exactly 100 (the pool max), e.g.
  `ct_aura_player` manacradle a3 (Void Highlord Unshackle, `{"intHP":3504,"intMP":100,...}`), a2 "Insolent Fools!"
  (`intMP 100`), genesisgarden a1 Kathool Tentacle Slam (cost 7, `intMP 100`, aura "Feeding").
- What it explains (director findings 1-3):
  - **CSH Reload (a1)**: "refill your mana" always ends at 100, so every normal Reload lands in `EndedAtMax`
    (CSH: 523). 297 uses, 18 filed samples, and those 18 are not refills (see G7).
  - Classes with no mana data at all: **Bard, ShadowScythe General, Hollowborn Vindicator** (all skills cost 0, the
    pool sits at 100, each gain is clamped and the server still sends `intMP 100`): capture bug, not sample shortage.
  - Costed skills with no bucket: Vampire Lord a3 (25), Eternal Inversionist a4 (32), Immortal Chronomancer a3 (35),
    Sentinel a1 (8) belong to classes with 73-80 % ended-at-max: the cost is paid and refilled by the same packet's
    gains, so the interval ends at max. (Per skill this cannot be proven from the aggregate, because the dropped
    intervals have no cause; G1's fix records exactly that.)
- Bias, not only loss: the simulator measures a skill's net mana (`Core/World/MeasuredClassMana.cs` `Measure`,
  `OwnCostFactor`) from the kept intervals only. Intervals whose gains reached the cap are removed, so the recorded
  means are biased towards losses for every class with a high ended-at-max share.
- Fix (small): still classify the interval and record it in its cause bucket with a censored flag (new counters
  `EndedAtMax` per bucket, and the delta as a lower bound: `max − previous`), keep the class total. Schema: new
  optional bucket field, a v10 bump with an empty migration (no record is wrong, nothing to delete). The simulator
  then reads censored samples separately (MoonLord).

## G2. Packets without `intMP` are ignored, so zero-change casts are never filed (gap, high)

- Code: `Mana.cs:104-105` (`if (self["intMP"] == null) return;`).
- Protocol: `ct.p.<name>` is delta-encoded; the server sends only the fields it changed. Real samples:
  `ct_aura_player` manacradle Void Highlord a1 Shackle (cost 0): `"p":{"<SELF>":{"intHP":3384,"dLeaf":100}}`;
  `ct_aura_monster` Kathool aa: `"p":{"<SELF>":{"intState":2}}`; p3/p10 procs: `"p":{"<SELF>":{}}`. In 446 ct samples,
  own-cast packets without `intMP`: aa 7, a1 1, p3 4, p9 1, p10 1. The client only shows server values (regen research
  §0, client-code), so a missing `intMP` means "mana unchanged".
- What it explains (finding 2): zero-cost hostile skills (Dragonslayer a2/a3, Dragonslayer General a2/a3, Master Ranger a1,
  SwordMaster a1, Lycan a2, Chaos Shaper a4, Void Highlord a1 4,975 uses / 18 samples), self-target zero-cost skills
  (Mage a4, Ninja a4, Shadow Dragon Shinobi a3, ShadowStalker of Time a3, Pirate a2, Elemental Dracomancer a3, Legion
  SMA a3), **potions `i1`** (all `NoEffect`, cost 0: ArchPaladin 89, Lord of Order 81, StoneCrusher 79, LR 43, VDK 12,
  Kathool 11), and the **auto attacks with no mana** (King's Echo 835, Dark Lord 1,765, Darkside 1,864, Psionic
  MindBreaker 628 uses, no `cast:aa`). The simulator returns no measured mana when `cast:aa` is missing
  (`MeasuredClassMana.Find`, `slots[0] is null`), so these classes lose their measured mana model entirely.
- CSH Silver Bullet (a4) does have 123 zero samples because the server re-sent `intMP` with the same value; that is the
  exception, not the rule.
- Fix (small): when an own cast's `ct` names the own player in `p` (or has none) and carries no `intMP`, file a
  zero-delta sample in `cast:<ref>` without moving `_lastSelfMp`'s time (counter `ImplicitUnchanged` so the simulator
  can tell them apart). Only when the cause is a single own cast; anything mixed stays as today.

## G3. HP: `Unexplained` is not a broken count (none for the counter; open for the party-heal source)

- `Models/VitalModels.cs:288-293`: `Unexplained` is a **signed sum of HP points** (`delta − explained`), not an event
  count. ArchPaladin 3,355,452 = quiet:idle 1,204,396 + quiet:combat 1,178,322 + taken 938,149 − uotls 390,251 + small
  ones. Quiet buckets are unexplained by definition. In `taken`, `Unexplained > GainSum` is possible: an interval with
  a net loss smaller than the explained damage adds a positive rest but no `GainSum`. No arithmetic bug.
- Real sources, by bucket:
  - `cast` gains with no result (Scarlet Sorceress 298,170, The Collector 193,119, LightMage 156,932, Neo Metal Necro
    138,702): lifesteal/self-heal that the server shows only as `intHP`. This is the intended measurement
    (`MeasuredClassDamage.Sustain.cs` reads it), but **the HP cause has no actRef** (`HpCauses.Cast`), so it cannot be
    tied to the skill that heals. Gap (small): `cast:<ref>` HP buckets when a single own cast is the cause.
  - `heal:own` almost absent for ArchPaladin although Hymn of Light heals self (`ct_sarsa_sample`: own a2 result on
    self `hp -2806`, `intHP 3823`): the heal tops up to max and the interval lands in `HpEndedAtMax` (`Vitals.cs:222-225`),
    same censoring as G1 (43,612 of 83,866 AP observations). Same fix as G1.
  - `taken` with unexplained gains concentrates in the army classes (AP 938,149; Classic Pirate 105,418; LoO 97,243;
    StoneCrusher 72,312) while solo-tested classes balance to exactly 0 (LightMage 3,058 taken intervals, The
    Collector 1,026, CSH 193: `Unexplained 0`). So something in the party heals the player without a result in this
    client's packets. Not proven which. Proposal (small): a sampler category for an own `ct` whose HP rose by more than
    X with nothing explaining it (`ct_self_hp_unexplained`), to see the real packet.
  - `uotls` unexplained losses (AP −390,251 over 1,297 losses): `uotls` with `intHPMax` (gear/class change) clamps HP.
    None for combat; split `uotls` when `intHPMax` changed (tiny).

## G4. Own DoT ticks and monster DoTs on self delivered by `sar` are dropped (gap, medium)

- Code: `PacketCollectorEngine.CombatWorld.cs:90-92`: `sar` only adds a shape to `LooseResults`. No damage, no HP cause.
- Evidence: census `sar` 310,929. `CombatWorld.Character.LooseResults` (since 1.11): `sar|self>monster|-|d|+` 3,179,
  `…|d|0` 56, `sar|monster>self|-|d|…` 182, `sar|player>monster` 7,574. Real samples `proto_sar` classhall
  `{"actionResult":{"typ":"d","tInf":"m:1","hp":16,"cInf":"p:<SELF>"},"iRes":1}`, pines `hp 35`.
- Effect: own DoT damage undercounted (DoT classes: Dragon of Time 606,088 ct ticks, Blaze Binder 43,228, StoneCrusher
  27,039 …) by the share sent as `sar`; monster DoT on self missing from the HP explanation (unexplained losses).
- Fix (small): route `sar.actionResult` through the same per-result code as a `ct.sara` entry (DoT ticks, HP cause).
  Test from the real `proto_sar` samples.

## G5. Passives (`aura+p`) filed under the wrong class (gap, low; mostly name mismatches)

- Code: own auras are filed with `_currentClassName` at arrival (`PacketCollectorEngine.cs:289-292` →
  `Bench.cs:234`), while the CombatWorld path holds `aura+p` until the class is confirmed (`AuraEffects.cs:51-55`).
  `@unknown` = `aura+p` entries (`casterType` null, no `cInf`; `Bench.cs` `CasterKind`).
- Real order on a class change (`proto_updateClass` → `proto_aura+p` 2-6 ms later → `proto_sAct` → `equipItem ar`):
  ArchPaladin, The Collector, Psionic MindBreaker samples of 2026-12-14.
- The 40 entries not in the class's captured `Passives`:
  - **9 true misfiles = 3 events, each `Applied 1`:** AP's Restitution / Overwhelming Light / Righteous Judgement under
    Bard; Blaze Binder's Sear Flesh / Sear Bone / Burn At Both Ends under ArchPaladin; Kathool Adept's Bottom Feeder /
    Lord of the Depths / Symbiogenesis under Void Highlord. One whole passive set filed under the previous class, the
    signature of the class-name revert that 1.13 fixed for live reads (commit 22f89e0, `IsStaleLiveReadLocked`). A
    second path is possible and not covered by 1.13: `HandleUpdateClassPacket` (`StatsAndClasses.cs:251`) ignores an
    own `updateClass` whose `uid` differs from a stale `_selfPlayerEntityId` (set only by the live read, `:67`), e.g.
    after a relog. Not proven.
  - **31 own passives under another name** (no misfile): the aura name differs from the `sAct` passive name. Wiki
    confirms some: "Overwhelming Light" is the old name of AP's "Blessed by Light" (archpaladin-ac page note; AP 121),
    "Infinita Nox Passive" = LR's rank-10 "Infinita Nox" (8), "Bottom Feeder" is Kathool's own (162),
    "Divine Recovery" is granted by Oracle's "Twist of Fate" (14). Typos/renames in game data: Smooth Triminal/Criminal,
    Stength/Strength or the Legion, Empower/Chaos Empower, Regenerative Rebirth/Regen Rebirth, Dragon’s (U+2019)/Dragon's,
    Power of the Light/Power of Light, Quantum Mending/Mend, Sacred Blessing(s), Living Dead/Undead Fortitude,
    Shadows of Time/Temporal Cataclysm, EXTERMINATE/Way Of The Clock, Undying Highlord/The Warlord, Master
    Tracker/BIg Game Hunter, Lean Muscle/Scent Tracking, Swift Strikes/Fast as Lightning, Vigorous/Virtuous, Classic
    Defender's Veterancy+Founder's Mark/Aggression+Permanance, Sentinel's three (Ironclad Vow, Lasting Conviction, War
    Veteran) vs its captured "The Western Covenant" texts; "For The Legion" is listed by the wiki for both Exalted classes.
    Sim-only: join by position in the `aura+p` list, not by name.
  - None are armor/weapon/cape passives in this set.
- Fix (small): file own `aura+p` through the same hold as the CombatWorld path (release when `sAct`/`equipItem ar`
  confirm the class; drop after `ClassPacketHoldMs`), and accept an own `updateClass` when `_selfPlayerEntityId` is not
  confirmed for this login. Test from the real `proto_updateClass` + `proto_aura+p` samples.

## G6. Potions: which consumable was used is not linked to the uses (gap, low-medium)

- The class's `i1` skill keeps the placeholder ("Potions", `SkillID 0`, icon `icu1`) for 5 of 6 classes; only Kathool
  has `SkillID 517` (from `sAct`). `seia` (882 in the census) goes to the global `CombatWorld.Consumables`
  (`CombatWorld.cs:73`) with no class or use count. `SkillCombat.i1` is all `NoEffect`. The effect is an aura
  (AP: Felicitous Philtre 11, Potent Battle Elixir 5, Fate 5; LoO/SC: Potent Honor Malice 11 …).
- Fix (small): on an own `seia`, set the current class's `i1` skill id/name, and count `i1` uses per consumable id.
  With G2, `cast:i1` also gets its (zero) mana samples.

## G7. CSH Reload with >= 4 Temporal Rift loses mana (open, needs a raw sample)

- All 18 filed `cast:a1` samples are losses of 41-87 MP (about 1 s), and all 18 have `Temporal Rift@self×4` in the
  interval's auras (wiki: with 4+ stacks Reload consumes them and enters Gunslinger Stance, "free shots"). No sample in
  `packet_schemas.json` (0 matches for "Guno"). Proposal: sampler category for an own self-target cast whose `intMP`
  falls, to see the packet.

## G8. Smaller items

- `mixed` mana bucket (`Mana.cs:361-363`) drops attribution when a cast shares a packet with a tick or a hit
  (Legion Revenant 1,256, Dark Lord 548, Darkside 525). Gap, low; could subtract a known tick value later.
- Monster result type `cast` (boss wind-up, `ct_boss_msg` `{"type":"cast","hp":0,"ct":4000}`) counts as a landed hit in
  the mana `taken` tally (`Mana.cs:270-279`) and sets `Taken` in vitals (`Vitals.cs:126-131`). The simulator ignores
  ratio 0, so no impact; `MonsterAttacks.cs:82` already handles it.
- `sars` (579,099): every captured one is own, `iRes 0`, empty (refused casts, 28,432 since 1.11). Not counted per
  skill; none for the sim today.
