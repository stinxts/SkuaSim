# Sampler v4 test maps (PLAN item 16, maps part)

Research only, 2026-12-15. No code changed. Replaces/extends the single-dummy `classhall` measurement with real maps.

## Method and sources

- Game numbers (cell, pad, MonMapID, race, level, HP, WeaponDps, respawn): `data\gamedata.json` (`Maps[map].Monsters[MonMapID]`,
  `Cells[cell]` = pads), read by a throw-away script in the scratchpad (not in the repo). "Resp" = `Respawn.AverageMs` and the
  number of respawn samples (n); `n = 0` means the monster was never seen to die and respawn in our data.
- Access: AQW Wiki location/monster pages (`https://aqwwiki.wikidot.com/<slug>`), robots.txt read first (only `/*/p/*/p/` style paths and the
  bot "voltron" are disallowed), 3 s spacing, 37 requests.
- Verdict words: **VERIFIED-free** = wiki page is tagged `freeplayer`, no `member`/seasonal tag, and no quest/item/class requirement is
  listed for entering the map; **UNVERIFIED** = something the wiki does not settle (stated per row). The wiki tag `freeplayer` means the
  page is open to free players; it is not proof that every screen of the map can be walked into: some pages list per-screen quest gates and
  the wiki rarely says which screen. Whether the game lets a script jump into a gated cell was not verifiable offline.
- Race is the game's per-monster race from the packets, not the wiki's (see Discoveries).

## Recommended targets (ordered by value)

M = mandatory for race coverage. All joins are `/join <map>-<room>` (private room number).

| # | Pri | Purpose | Map / cell / pad | MonMapID: monster (race, Lv, HP, WeaponDps) | Resp (ms, n) | Verdict + wiki URL |
|---|-----|---------|------------------|---------------------------------------------|--------------|--------------------|
| 1 | M | Chaos farm pack (3 same-level, mixed names), many samples | `bloodtuskwar` / `r3` / Left (also r2, r4, r9 the same shape) | 4 Chaos Tigriff, 5 Chaotic Koalion, 6 Chaotic Horcboar (Chaos, 35, 3600/3700/3300, 36/33/36) | 2469-2450 (4443/4126/5571) | VERIFIED-free, tags freeplayer + war, level range 17-40, no quest. https://aqwwiki.wikidot.com/bloodtusk-war-location |
| 2 | M | Undead farm pack, plus undead mini boss in the same map | `battleunderb` / `Enter` / Spawn: IDs 1,2,3; `r3` / Left,Right: ID 8 | 1-3 Skeleton Warrior (Undead, 25, 2660, 23); 8 Undead Champion (Undead, 27, 18430, 37); also 4 Skeleton Warrior r1 and 5 Skeleton Fighter (35, 3600, 36) r1 | Enter 2552-2570 (~10.9k); r3 2531 (873) | VERIFIED-free, tags freeplayer, no quest/level listed. https://aqwwiki.wikidot.com/battle-under-b |
| 3 | M | Human pack, very low level (also a "low level / tiny HP" probe) | `dreadrock` / `r3` / Bottom | 1 Legion Sentinel, 2 Shadowknight, 15 Shadowknight, 14 Void Mercenary (Human, 11, 900, 14/14/14/10) | 2417-2441 (~30k each) | VERIFIED-free, tags freeplayer, no quest/level listed; join `/join dreadrock`. https://aqwwiki.wikidot.com/dreadrock-citadel |
| 4 | M | Dragonkin farm pack (mid level, 3 per cell, huge sample count) | `etherwardes` / `Enter` / Spawn,Left (r2: Left,Up) | Enter 1 Earth, 2 Water, 3 Fire Dragon Warrior; r2 4 Air, 5 Earth, 6 Water Dragon Warrior (Dragonkin, 38, 3900, 37) | 2529-2621 (1.4k-3.5k) | VERIFIED-free, tags freeplayer + war, war level 12-35 (monsters are 38), `/join etherwardes`. https://aqwwiki.wikidot.com/etherstorm-war-desoloth |
| 5 | M | Elemental pack (3-4 per cell; the only free Elemental pack that is wiki-verified) | `earthstorm` / `Enter` / Spawn: IDs 33-36; `r3` / Spawn,Left: IDs 1-4; `r4` / Spawn,Right: IDs 5-8 | Enter 33 Earth, 34 Water, 35 Wind, 36 Fire Elemental (Elemental, 30, 3000, 29); r3/r4 Ruby Golem + 2x Crystallized Living Fire + Ruby Golem (Elemental, 38, 3900-4000, 35-37) | 0 (n = 0): never seen to respawn | VERIFIED-free (freeplayer, field level 15-30 "not required"), `/join earthstorm`. UNVERIFIED respawn time. https://aqwwiki.wikidot.com/earth-storm |
| 6 | high | Dragonkin boss, low-mid level (HP survives a 3-min phase only for strong chars; dies for others) plus Lv 8-15 Dragonkin packs | `lair` / `End` / Left,Right,Spawn: ID 14; `Mom` / Spawn,Right,Left: ID 17; packs `Hole` 5,6,7 and `Bridge` 8,9,10 | 14 Red Dragon (Dragonkin, 25, 30000, 13); 17 Onyx Lava Dragon (Dragonkin, 45, 116830, 113); Hole: Purple/Venom/Bronze Draconian (15, 1410, 13) | 14: 2580 (502); 17: 2437 (296); packs 2223-2641 (29-156) | VERIFIED-free (Vasalkar's Lair, freeplayer, level range 8-45, `/join lair`). https://aqwwiki.wikidot.com/vasalkar-s-lair |
| 7 | high | Chaos hard-hitting boss | `underlair` / `r7` / Left: ID 17 | ArchFiend DragonLord (Chaos, 90, 668280, **3711**) | 4883 (297) | freeplayer tag, no requirement listed, `/join underlair`; page does NOT say how r7 is reached (UNVERIFIED reach; level 90 boss, a low-level character cannot damage or survive it). https://aqwwiki.wikidot.com/underlair |
| 8 | high | Undead hard-hitting boss | `frozenlair` / `r3` / Left: ID 4 | Legion Lich Lord (Undead, 85, 848160, **6539**) | 2591 (1151) | freeplayer tag, `/join frozenlair`; the wiki says the screen is reached with the "Challenge / Go to Challenge" button of Legion Lich King: UNVERIFIED (button gating not documented). https://aqwwiki.wikidot.com/frozen-lair |
| 9 | high | Human hard-hitting boss | `icewing` / `Enter` / Spawn: ID 1 | Warlord Icewing (Human, 100, 978350, **7143**) | 2464 (210) | freeplayer tag, but the page says "locked zone, only players level 75 and above". Not usable by a low-level free account (level gate, not a quest). https://aqwwiki.wikidot.com/icewing |
| 10 | medium | Dragonkin boss, very high level | `deadlines` / `r10` / Left: ID 16 | Eternal Dragon (Dragonkin, 90, 750000, 675) | 5140 (66) | freeplayer tag (map and monster), no requirement listed, map belongs to Shadows of War II (access via World's Core); UNVERIFIED that r10 is reachable without a quest. https://aqwwiki.wikidot.com/deadlines and https://aqwwiki.wikidot.com/eternal-dragon |
| 11 | medium | Elemental boss, very high level | `manacradle` / `r9` / Left: ID 15 | Malgor (Elemental, 80, 1700000, 633). Same map `r10`: ID 16 The Mainyu (Dragonkin, 95, 2000000, 1111) | 5047 (120); 5112 (128) | freeplayer tag, level range 0-85 listed, no requirement listed, `/join manacradle`; UNVERIFIED screen access. https://aqwwiki.wikidot.com/mana-cradle |
| 12 | medium | Orc (only free source: a level-1 single target, 560 HP) | `newbie` / `r4` / (no pad): ID 9 | Dogear (Orc, 1, 560, 1) | 0 (n = 0) | VERIFIED-free for the map (freeplayer, `/join newbie`, Dogear Lv 1 x1); the monster only works for a level-1 account. https://aqwwiki.wikidot.com/newbie |

Stage layout of the existing `classhall` (wiki: freeplayer, no restrictions, `/join classhall`, https://aqwwiki.wikidot.com/class-hall) is
a useful, safe fallback and already carries several races as dummies (IDs from gamedata): `r4c` Boss Dummy ID 3 (Undead 50, 1M HP, 5);
`r4d`/`r4e` Mob Dummy IDs 4-12 (Chaos 30, 4000 HP); `r4f` Elite Dummy IDs 13-15 (Human 55, 12500); `r4g` Mini Boss Dummy IDs 16-18
(Chaos 65, 50000, WeaponDps 170, the only "boss that hits" in a safe place); `r4h` Ultra Dummy ID 19 (Elemental 100, 10M HP, WeaponDps 857,
never seen to die). The Testing Dummy (ID 1, `r4`, Dragonkin 75, 100M HP, WeaponDps 6) is the single-target source of the bias.
Keep `classhall` r4g/r4h as an extra, not as the main data.

## Not usable (checked, rejected)

| Candidate | Why | URL |
|-----------|-----|-----|
| `mummies` r2/Enter (Undead 13 x4) | Needs the quest "Apephryx Rises" and is tagged Mogloween (event) | https://aqwwiki.wikidot.com/mummies |
| `shadowrealm` r9 Hollowborn Sentinel (Human 55) | Free players must finish "Key to the ShadowLord" first | https://aqwwiki.wikidot.com/shadow-realm |
| `guardiantree` r7 Pollen Cloud (Elemental 25 x4) | Screens only after the quest "Take Down Terrane" | https://aqwwiki.wikidot.com/guardian-tree |
| `eternalchaos` Eternal Drakath (Drakath 80, 500000, 348) and Bandit/Dragon Drakath | Tagged newyear (seasonal event), tag "immune"; never seen to die in our data (n = 0) | https://aqwwiki.wikidot.com/eternal-drakath , https://aqwwiki.wikidot.com/bandit-drakath |
| `dreadhaven` Bandit Drakath (race "Drakath" in data, Lv 50, 57000) | newyear event version | https://aqwwiki.wikidot.com/bandit-drakath |
| `icestormarena` (Elemental packs from Lv 10 to 95, respawn data present) | Tagged frostval (seasonal); wiki lists screen level gates 35/50/55/75: seasonal status UNVERIFIED, treat as event. Excellent level ladder if ever open | https://aqwwiki.wikidot.com/icestorm-arena |
| `aqlesson` Frame9 Carnax (Chaos 40, 35000, resp 2494 n 7476) and Frame1 Ninja x3 (Human 39) | Map is free, but the page lists quest-gated screens; which screen is not stated: UNVERIFIED | https://aqwwiki.wikidot.com/aq-lesson , https://aqwwiki.wikidot.com/carnax |
| `towerofmirrors` r16 Scarletta (Elemental 50, 94570) | Free map, some screens need quests (which not stated): UNVERIFIED | https://aqwwiki.wikidot.com/tower-of-mirrors |
| `dage` Dage the Evil (Undead 80, 2M HP, WeaponDps 1583) | Wiki page is a disambiguation; "Dage 1v1/PvP" variants exist, so special/PvP is likely: UNVERIFIED, not recommended | https://aqwwiki.wikidot.com/dage-the-evil |
| `streamwar` Second Speaker (Elemental 90, 1M HP) | Wiki "Stream" is a rare-tagged page and the match to `streamwar` is uncertain; 0 respawn samples: UNVERIFIED | https://aqwwiki.wikidot.com/stream (not fetched) |
| `mountdoomskull` Boss/b1 | Map tagged freeplayer, but screens are gated by storylines; Drakath (race Drakath, 50, 125000, WeaponDps 25) in cell `Boss` ID 79 never seen to die (n = 0); b1 pack ID 1-4 Chaos 48, 6100-6500 HP, resp ~2.5 s (n 247-412) is the Lv 48 Chaos option if the gate is open. UNVERIFIED | https://aqwwiki.wikidot.com/mount-doomskull-location |

## Findings against the brief

- **Farm packs exist** once the filter is relaxed: group by (map, cell, race), >= 3 monsters, level spread <= 3, any respawn. 894 groups
  (Elemental 203, Undead 157, Human 119, Chaos 108, Dragonkin 42). The strict "respawn present and WeaponDps small" filter leaves 45.
- **Orc and Drakath are nearly absent**: gamedata holds 3 Orc monsters (Dogear, Killek Deadchewer in `lust` Lv 66 133420 HP, "Eternal Flames") and 11
  Drakath monsters (all bosses or event versions). There is no year-round free pack of either. Proposal: cover Orc with Dogear for a Lv-1 account
  only and mark Drakath as "no free target"; do not claim race coverage the data cannot give.
- **Boss respawn is not the problem**: bosses in gamedata respawn in 2.4-5.1 s when they die (Legion Lich Lord 2591, ArchFiend DragonLord
  4883, Eternal Dragon 5140, Malgor 5047), so a 10 s window always has a living target. The real limit is that a low-level character cannot kill
  or survive them (HP 668k-1.7M, hits of 3711-7143 DPS). For "hard-hitting boss" the sampler should measure the character's damage and the boss's
  damage taken, with the risk that the character dies; Lair (Red Dragon 30k, Onyx Lava Dragon 117k, WeaponDps 13/113) is the realistic boss for
  low/mid level; the 600k-2M bosses need a high-level tester and are optional rows.
- **Keys for the Collector's per-room bench**: today it is `cell|MonID`. For these maps cell + MonMapID is unique inside a room. Use the
  MonMapIDs in the table. Several cells have the same monster name twice (Skeleton Warrior in `Enter`), so the name is not a key.
- **Other measurements worth adding (suggested)**: (1) tiny-HP/low-level probe: `dreadrock` r3 (HP 900) shows overkill and one-shot behavior;
  (2) AoE/multi-target check: `bloodtuskwar` r3 has three different monsters, so AoE hits 3 distinct targets; (3) level 38 vs 15 within the
  same race (Dragonkin: `lair` Hole Lv 15 vs `etherwardes` Lv 38) to check how level scaling is read; (4) mini boss that hits but
  is safe: `classhall` r4g (WeaponDps 170).
- Wiki levels and our levels agree where both exist (Eternal Dragon 90 / 750000, Earth Storm Elemental 30 / Ruby Golem 38, Onyx data).

## Discoveries and open points

- **Race disagreement**: the wiki says Bandit Drakath is "Human"; gamedata has race "Chaos" in `eternalchaos` and "Drakath" in `dreadhaven`. Race
  boosts must use the game's packet race (gamedata), not the wiki.
- `data\gamedata.json` has no kill samples at all for `earthstorm`, so the Elemental pack row has an unknown respawn; the sampler should
  record it itself on the first run.
- None of this was walked in-game; per-screen quest gates (aqlesson, towerofmirrors, mountdoomskull, deadlines/manacradle through Shadows of War)
  need one test with a free account (jump to the cell by name) before the maps are finalized.
- No data was invented; every number above is a gamedata field or a wiki statement.
