# Class mechanics: taxonomy and what the Collector must capture (2026-12-14)

Author: Skeletron (stage "whole AQW class catalog + clone classes", phase 5). Class-side requirement list for the
Collector audit (Calamitas) and the simulator (MoonLord).

## Sources and method

- **Wiki text:** `data\aqw_classes.json` built from the [AQW Wiki](https://aqwwiki.wikidot.com) (AQW Wiki contributors,
  CC BY-SA 3.0), 376 class pages (the whole `/classes` list, both of its pages, plus the 11 `sort-by-*` class lists as a
  cross-check: no class outside `/classes`). Confidence: wiki (below packets and Design Notes).
- **One count per class:** clones count once, through the canonical page of their clone group
  (`AqwClassClones`, 103 groups); AC / 0 AC pages of one class count once by base name. That leaves **170 classes**.
- **Kinds:** a keyword census (case-insensitive regular expressions) over each class's description, special effects,
  notes, and every skill and passive (name, description, notes). It is a *screening* count, not a parse: a class is
  counted when its text uses the words of a kind, so counts can be somewhat high (flavour text: "dark energy") or low
  (unusual wording). The structured parser (`class-specs census`, `data\aqw_class_specs_coverage.md`) maps only 1 042
  of 7 183 sentence entries today (aura 210, mana 442, overTime 30, passive 386, stacks 19, stun 18), so it cannot yet
  give these counts on its own.
- **"Captured"** = the class has a `Classes.<name>.Skills` entry in the live `gamedata.json` (copy read on 2026-12-14,
  117 classes known, 111 with skills): samples of that class already exist.
- **Collector side:** read from `src\SkuaSim.Collector` (models in `Models\CombatWorldModels.cs`,
  `ClassAndStatModels.cs`, `SkillCombatModels.cs`, `ManaModels.cs`, `VitalModels.cs`; parsing in `Parsing\`), checked
  against real samples in `data\packet_schemas.json` (`ct_aura_monster`, `ct_sarsa_sample`, `proto_aura-`,
  `sAct_sample`) and `gamedata.json` (`CombatWorld.Auras["Bang@self"]`, `Classes["Chrono ShadowHunter"].OwnAuras`,
  `.Mana.ByCause`, `.Vitals.HpByCause`). Copies only; nothing written.
- **Simulator side:** `src\SkuaSim.Core\World` (`SimWorld.Auras.cs`, `AuraState.cs`, `MeasuredClass*`,
  `SimWorld.MeasuredSustain.cs`, `SimWorld.MeasuredExtras.cs`), briefly.

## What the Collector has today (shared building blocks)

| Building block | Where | State |
|---|---|---|
| Aura add / renew / remove with stacks, value (`val`), seconds, category, `e[]` stat effects, caster/target kind | `CombatWorld.Auras["<name>@<target>"]` (Applied, Seconds, Stacks, Values, Effects); class view `Classes.<c>.Auras` (IsStacking, MaxStacksObserved, Min/MaxValue); `OwnAuras` (Applied, Ended, ActiveMsSum, MaxStacks) | captured. Real: `Bang@self` stacks 2..5, values 1..5, 72000 s; `Rounds Empty@self`; `Reload@self` 60 s |
| Own stat change next to exactly one own aura change | `ClassDetail.StatChanges` ("aura@caster kind\|apply/stack/remove\|stacks" → stat before>after) | captured (ambiguous ones only counted) |
| Skill definitions (`sAct`): name, desc, mp, cd, range, tgtMin/Max, damage, ref, auto | `Classes.<c>.Skills`, `ClassDetail.Skills` (with unlock rank window) | captured |
| Damage results per skill (`ct.sarsa` by `actRef`): hits, crits, misses, dodges, heals, samples, target count, crit by own auras | `SkillCombat.ByActRef` | captured |
| DoT / HoT ticks | `SkillCombat.DotTicks`, `HotTicks`, `DotTicksByAura` | captured; DoT ticks are not attributed to a skill |
| Mana deltas by cause (`cast:aa`..`cast:a4`, `aura`, `tick`, `taken`, `quiet:*`, `mixed`, `uotls`), with own-aura and HP-ratio contexts | `Classes.<c>.Mana.ByCause`, `CapturedManaContext` | captured; pairing gaps under audit by Calamitas |
| HP deltas by cause (`cast`, `aura`, `dot`, `hot`, `taken`, `quiet:*`, `mixed`, `uotls`) | `Classes.<c>.Vitals.HpByCause` | captured; unexplained gains under audit by Calamitas |
| Which own aura a skill applied | the same `ct` holds the own `sarsa` (with `actRef`) and the `a[]` aura+ list | **not kept** for own skills (only monster skills keep `AurasInSameTick`) |
| Cooldown changes after a cast (reset / reduction) | the client gets new `cd` only through a new `sAct` | not captured as an event |
| Summons / pets as separate casters | `cInf`/`tInf` other than `p:`/`m:` | unknown: no sample checked |

## Taxonomy (170 classes, keyword census)

Columns: kind; classes; examples; captured classes (samples exist); what must be captured; Collector today; simulator today.

### 1. Mana gain on hit / crit / kill / dodge — 159 classes
Examples: Abyssal Angel, Acolyte, Alpha DOOMmega, Antique Hunter. Captured: 96 (ArchFiend, ArchMage, Arachnomancer…).
- Needs: mana delta paired to the result that caused it (hit vs crit vs kill vs dodge), per class; `aMRM` mana rules text.
- Collector: **captured** (`Mana.ByCause`, per-result buckets, `ClassDetail.ManaRules`); zero-cost / self-target
  pairing gaps are Calamitas's audit.
- Simulator: modelled for captured classes (`MeasuredClassMana`).

### 2. Self stat buffs (haste, crit, dodge, hit, damage, AP/SP) — 142 classes
Examples: Abyssal Angel, Arachnomancer, ArchMage, ArchPaladin. Captured: 85.
- Needs: aura add/remove with `e[]` effects and stacks; the stat before/after next to the aura change; which skill applied it.
- Collector: **captured** (auras, `StatChanges`); skill → aura link **not kept** (see building blocks).
- Simulator: modelled from the specs (`SimWorld.Auras.cs`: haste, crit, damage dealt/taken, mana cost; other stats reported).

### 3. Conditional on crit — 139 classes
Examples: Acolyte, ArchFiend, ArchPaladin. Captured: 86.
- Needs: crit results tied to the effect they trigger (mana gain on crit, aura on crit).
- Collector: **captured** for mana (crit buckets) and crit-by-own-auras; aura-on-crit is not paired (no skill/result → aura link).
- Simulator: partly (mana on crit from measured data; spec procs where parsed).

### 4. Crit chance / crit damage modifiers — 121 classes
Examples: Arachnomancer, ArchFiend, ArchMage. Captured: 72.
- Needs: crit chance and crit multiplier per own-aura state (`CritByOwnAuras`, `CritByChance`), stat snapshots.
- Collector: **captured**.
- Simulator: crit chance modelled; crit damage multiplier changes by aura only where the spec maps them.

### 5. Damage reduction / damage-taken modifiers — 119 classes
Examples: Alpha DOOMmega, ArchPaladin, Barber, Bard. Captured: 70.
- Needs: monster hits taken bucketed by own auras active; aura `e[]` with the damage-taken stat.
- Collector: aura effects **captured**; monster hits by own aura state: unknown (not checked).
- Simulator: modelled (damage taken stat; `MeasuredClassDamage.Sustain` reduction).

### 6. Stacks that build, consume or expire — 112 classes
Examples: Abyssal Angel, Antique Hunter, ArchFiend, ArchPaladin. Captured: 69.
- Needs: every aura+ / aura- with stack count and value, in order, with the cast that changed it; expiry time.
- Collector: **captured** (Stacks/Values tallies, MaxStacks, ActiveMsSum); the order per cast is **not kept**
  (tallies only), so "skill X consumes all stacks" can be seen only indirectly.
- Simulator: modelled (stacks add, capped, re-application refreshes duration).

### 7. Direct heals — 108 classes / 8. Heal over time — 67 / 9. Lifesteal — 28
Examples: Acolyte, ArchPaladin, Bard (heal); Abyssal Angel, Alpha DOOMmega (HoT); Arachnomancer, ArchFiend (lifesteal). Captured: 62 / 39 / 14.
- Needs: heal results per `actRef` (sarsa `hp` < 0), HoT ticks, HP deltas paired to the cast.
- Collector: **captured** (HealSum/HealSamples per actRef, `HotTicks`, `HpByCause`); lifesteal that is not a sarsa
  heal falls in `HpByCause.cast` / `mixed` (paired loosely).
- Simulator: modelled for captured classes (`SimWorld.MeasuredSustain.cs`).

### 10. Dodge / evasion modifiers — 105 classes
Examples: Arachnomancer, ArchFiend, ArchMage. Captured: 66. Collector: **captured** (aura effects; dodges taken). Simulator: modelled (dodge stat).

### 11. Damage over time — 99 classes
Examples: Alpha DOOMmega, Arachnomancer, ArchFiend. Captured: 55.
- Needs: DoT ticks by aura name (`DotTicksByAura`) and the skill that applied the aura.
- Collector: ticks **captured by aura**; aura → skill **not paired**.
- Simulator: modelled (spec DoTs; measured DoT extras in `SimWorld.MeasuredExtras.cs`).

### 12. Debuffs / marks on monsters — 81 classes
Examples: Alpha DOOMmega, ArchFiend, ArchMage, ArchPaladin. Captured: 51.
- Needs: aura+ on `m:` targets from the player (`ct.a[]` with `cInf p:<SELF>`), stacks, `e[]`, and the damage change while it is on.
- Collector: **captured** as auras (`<name>@monster` rows, sample `ct_aura_monster`); damage bucketed by monster auras: unknown.
- Simulator: modelled where the spec maps "damage taken" on a monster.

### 13. Stun / root / slow — 66 classes
Examples: Abyssal Angel, Alpha DOOMmega, Antique Hunter. Captured: 35.
- Needs: stun aura on the monster and the monster's attack gap while stunned.
- Collector: aura **captured**; monster attack gaps by stun state: **not captured** as such.
- Simulator: spec parses stuns (18 mapped); applying them to the monster's attack chain is thin.

### 14. Random / chance effects — 60 classes
Examples: ArchFiend, Barber, Bard, BeastMaster. Captured: 36.
- Needs: how often the effect fires per eligible cast/hit (aura applications vs casts). Collector: counts **captured**
  separately (aura Applied, skill Uses), not paired per cast. Simulator: spec procs roll `ProcRng`.

### 15. Passive stat bonuses (rank 4 / rank 10) — 53 classes
Examples: ArchPaladin, BattleMage of Love, Blaze Binder. Captured: 34.
- Needs: `aura+p` passives and the rank they come at. Collector: **captured** (`ClassDetail.Passives`, MinRankSeen).
  Known issue: some passives filed under another class (Calamitas's audit). Simulator: modelled (permanent self auras).

### 16. Party / ally auras — 40 classes
Examples: Alpha DOOMmega, ArchFiend, ArchPaladin, Barber. Captured: 25.
- Needs: aura+ with `tInf p:<ALLY_n>` from the player. Collector: **captured** (`@ally` rows, e.g. `Depravity@ally`).
  Simulator: one player per run; party effects not modelled.

### 17. Shields / damage absorb — 38 classes
Examples: BattleMage of Love, BeastMaster, Blaze Binder. Captured: 27.
- Needs: the absorbed amount (hit `hp` 0 or reduced while the shield aura is on), shield value. Collector:
  `CharacterStateDetail.Shield` tally exists; per-class pairing unknown. Simulator: not modelled.

### 18. AoE / multi-target — 33 classes
Captured: 21. Collector: **captured** (`ByTargetCount`, tgtMin/tgtMax). Simulator: modelled from tgtMax.

### 19. Summons / pets / minions — 31 classes
Examples: Arcana Invoker, BeastMaster, Blaze Binder, Dark Lord. Captured: 17.
- Needs: damage of the summon (its own `cInf`, or the player's sarsa with a special `actRef`), its lifetime aura.
- Collector: **unknown** — no sample checked; BeastMaster or Blaze Binder (captured) could produce one.
- Simulator: specs list `Summon` effects; damage only through the measured class averages.

### 20. Revive / cheat death — 29 classes
Captured: 14 (ArchFiend, Dark Metal Necro…). Needs: the aura that prevents death and the HP restore. Collector:
aura captured; the HP restore lands in `HpByCause.aura` / unexplained. Simulator: not modelled.

### 21. Stances / modes / forms — 21 classes
Examples: Arcane Dark Caster, Chaos Shaper, Chrono ShadowHunter, Dark Chaos Berserker. Captured: 13.
- Needs: the mode aura (apply/remove), and the skill list per mode (classes that replace skills send a new `sAct`).
- Collector: mode auras **captured**; skill variants **captured** (`ClassDetail.Skills` keeps every "ref|id").
- Simulator: not modelled as modes (one skill list).

### 22. HP costs — 21 classes / 23. Self damage — 19
Examples: Arachnomancer, ArchMage, Berserker, Blood Sorceress (cost); Continuum Chronomancer, Dark Metal Necro (recoil). Captured: 12 / 9.
- Needs: own HP loss paired to the cast (sarsa on `p:<SELF>` or `HpByCause.cast`). Collector: **captured**
  (`HpByCause.cast`). Simulator: modelled for captured classes (`MeasuredClassDamage.Sustain`).

### 24. Conditional on HP threshold — 18 / 25. On self state (stance/aura active) — 17 / 26. On target state — 4
Examples: ArchMage, Alpha DOOMmega (HP); Dark Chaos Berserker, Dark Cryomancer (self state); Dragonslayer, StarLord (target).
- Needs: results bucketed by own HP ratio, target HP ratio, own auras, target auras.
- Collector: own/target HP ratio and own auras **captured** for mana (`CapturedManaContext`) and crits; damage by
  target auras: **not captured**. Simulator: not modelled (no conditions).

### 27. Multi-part / charge / channel skills — 16
Examples: Dark Lord, Darkblood StormKing, Dragonlord. Captured: 7. Needs: several sarsa per cast, cast time
(`CastMs`). Collector: CastMs **captured**; per-cast part count unknown. Simulator: not modelled.

### 28. Ammo / charges — 12 classes
Examples: Chrono ShadowHunter (Bang to 5, Rounds Empty, Reload), Dark Caster, Dark Legendary Hero, Dragonlord. Captured: 9.
- Needs: the charge aura's stacks after each cast, the "empty" aura, the reload aura and the mana refill paired to it.
- Collector: auras **captured** (`Bang@self` 2..5, `Rounds Empty@self`, `Reload@self`); the Reload mana refill pairing is
  Calamitas's audit item.
- Simulator: not modelled as a resource (stacks only).

### 29. Damage based on past damage / stored damage — 8
Examples: ArchMage, BladeMaster, Chrono ShadowHunter (Silver Bullet), Continuum Chronomancer. Captured: 6.
- Needs: the hit values of the consuming skill with the damage dealt/taken over its window. Collector: hit samples
  **captured** per actRef; the window's damage is not stored with them: **not captured**. Simulator: not modelled
  (measured average only).

### 30. Potion / scroll slot behaviour — 5
Examples: Bard, Hollowborn Vindicator, Vindicator Of They. Captured: 3. Needs: `i1` casts with their mana/HP effect.
Collector: consumables **captured** (`CombatWorld.Consumables`); mana pairing for `i1` is Calamitas's audit. Simulator: partly.

### 31. Rare kinds (1–4 classes each)
Transform (Drakkar Knight, PALADINSLAYER, Umbra, Undead Goat; none captured), other resource bars (Antique Hunter,
Dark Caster, Dark Lord, Frost SpiritReaver), auto attack replaced (Beast Warrior, Oracle, Warrior), on hit taken
(Legion Revenant), cooldown reset (BladeMaster: "Also resets the cooldown of Technique"), execute (ShadowFlame
DragonLord), duration extend (Archivist of Temporis), taunt (Star Captain). Cooldown resets need a cast-time `cd`
event the Collector does not record (only `sAct` definitions); the rest reuse the aura and sarsa blocks above.

## Requirements for the Collector, by classes affected

1. **Skill → own aura pairing** (the `a[]` aura+ entries in the same `ct` as the player's `sarsa` with `actRef`):
   needed by kinds 2, 3, 6, 11, 12, 13, 14, 28 (up to 142 classes). Today kept only for monster skills.
2. **Mana / HP deltas paired to the cast and to aura changes** (zero-cost and self-target skills, `i1`, Reload refill):
   kinds 1, 7–9, 22–23, 28, 30 (159 classes) — Calamitas's audit.
3. **Result tallies by target aura state** (damage and crit while a debuff/mark is on the monster): kinds 12, 26 (81).
4. **Monster hits taken by own aura state** (to measure reductions and shields): kinds 5, 17 (119).
5. **Stun effect on the monster's attack chain** (attack gaps while the stun aura is on): kind 13 (66).
6. **Ordered aura timeline per fight** (aura+/aura- with stacks in order, short window), to see consume/reset:
   kinds 6, 28, 21 (112).
7. **Summon / pet casters** (`cInf` kinds beyond `p:`/`m:`): kind 19 (31). First check a BeastMaster or Blaze Binder sample.
8. **Window damage for stored-damage skills**: kind 29 (8).
9. **Cooldown change events** (cd reset/reduction): kind 31 (1).

Nothing here needs a packet the client does not already receive; all of it is pairing of fields the Collector
already parses.
