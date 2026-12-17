# Class farm accuracy, 2026-12-16 (PLAN §3.2 item 18c and 18e)

Made with `skuasim class-accuracy --farm` on a frozen copy of the collected data (2026-12-16, sampler v5 still running). No factor was
fitted to it. Real KPM = kills x 60 / (stored windows x 10 s) x 170/180; overkill = own damage / HP of the killed monsters; simulated:
the same class, weapon and enhancements, the 15 captured spawns of /icestormunder r2, 180 s, mean of 5 fixed seeds.

## Before and after the auto attack fixes

| | Before | Fix 1: cooldown kept over a target change | Fix 1 + 2: measured pace when the cooldown is contradicted |
|---|---|---|---|
| Median / mean KPM error | 84.1 % / 113.6 % | 51.2 % / 67.0 % | 51.2 % / 58.9 % |
| Within 10 % / 25 % | 3 / 10 | 11 / 19 | 11 / 19 |
| Off by more than 2x | 47 | 14 | 14 |
| Simulated too fast | 102 of 108 | 98 | 98 |
| Spearman | 0.86 | 0.88 | 0.89 |
| Single target, 196 fights, snapshot 2026-12-13: median / mean error | 6 % / 8.9 % | - | 6 % / 8.9 % (identical report) |

1. **Fixed: the auto attack fired at once on every new target.** In the game only 5 % (median of 31 classes) of the auto attacks after a target change come
   sooner than 0.8 x the usual interval; their median interval is 1.46 x the usual one.
2. **Fixed: a cooldown contradicted by its own intervals.** Chrono ShadowHunter's captured slot 0 cooldown is 200 ms, its median interval on one target 1,040 ms and
   its pace in 10-second windows one per 1,281 ms. It is the only one of 108 classes above 1.02 x its cooldown. Farm 120 / 116 KPM before, 47 / 39 after, real 18 / 16.
   Against the dummy its two fights go from 1.75-1.89 x to 0.94-1.04 x the real DPS, with the real uses of every skill (its haste was read from the same wrong cooldown).

## What is still too fast

The simulator still farms about 1.5 x too fast (median): 1.23 x as many attacks and 1.35 x as much damage per attack (the game's attacks include weapon procs, so the
first number is too low and the second too high; the farm DPS is 1.67 x).

1. **Weaker hits on fresh monsters (open).** With the same weapon, hits on the spirits deal 0.87 x and DoT ticks 0.61 x those on the Testing Dummy (median), with
   0.25 x as many DoT ticks per minute. Not every class shows it (Healer 1.08), so a level defense is unlikely. The classes that lose most are the ones simulated too fast: rank
   correlation 0.52 in 103 rooms; KPM ratio 1.29, 1.58 and 1.68 in the thirds with the smallest, middle and largest loss. The smallest third loses nothing and is still
   1.29 x too fast, so this is not the only cause.
2. **The auto attack pauses after a target change (open).** Its median interval there is 700 ms longer than usual. Skills do not pause: target / same median 1.08 (slot 1, 15 classes),
   0.97 (slot 2, 12), 0.96 (slot 3, 4), 0.98 (slot 4, 9). These intervals come from every script and room, so waiting for respawns and travel are in them.

**Refuted: "area skills reach fewer targets than their maximum".** An earlier version of this page said so from an average that only measured how many monsters the rooms
had. Uses per number of targets: Eternal Inversionist skill 2 (6 targets) 1: 936, 2: 34, 3: 189, 4: 7, 5: 25, 6: 111; Chaos Slayer Cleric skill 2 (6) 3: 375, 4: 59, 5: 79, 6: 208;
Enforcer skill 2 (4) 3: 232, 4: 188; Dragonlord skill 1 (3) 2: 44, 3: 217. A skill hits its maximum when enough monsters are alive, else all that are there, as its text
says and as the simulator does.

No sign of a limit by the respawn (ceiling about 361 KPM) or by overkill. Player deaths are hidden: the scenario heals the player.

## Table (after both fixes)

108 farm rooms of 41 classes. KPM error: median 51.2 %, mean 58.9 %; within 10 %: 11, within 25 %: 19, off by more than 2x: 14; simulated too fast: 98. Rank correlation (Spearman) of real and simulated KPM: 0.89.

Left out, 7 rooms: ArchPaladin w61926 (3 windows); Blaze Binder w41453 (own damage only 0.35 of the killed HP: shared kills); Chrono ShadowHunter w64272 (0 windows); Dragon of Time w41453 (own damage only 0.42 of the killed HP: shared kills); Lord of Order w41453 (own damage only 0.25 of the killed HP: shared kills); Lord of Order w50051 (2 windows); StoneCrusher w41453 (own damage only 0.39 of the killed HP: shared kills).

"+n" after the gear: the class has n other enhancement sets with this weapon; the one with the most uses is taken. Attacks = results on monsters per minute; the game's also count each weapon proc.

| Class | Gear bucket | Mode | Real KPM | Simulated KPM | Ratio | Overkill real / sim | Farm DPS real / sim | Attacks/min real / sim | Simulated uses/min (slots 0-4) |
|---|---|---|---|---|---|---|---|---|---|
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K29:100 I61926 +8 | Farm | 25.5 | 82.9 | 3.25 | 1.20 / 1.57 | 2,320 / 9,370 | 121 / 197 | 48/26/25/4/0 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I61926 +8 | Base | 6.7 | 18.7 | 2.78 | 1.08 / 1.43 | 551 / 1,935 | 48 / 63 | 43/11/10/11/4 |
| Dragonslayer General | 100 R10 W10:100 C9:100 H28:100 K24:100 I50051 | Base | 17.7 | 47.5 | 2.69 | 1.55 / 2.01 | 1,938 / 6,844 | 43 / 97 | 49/19/6/11/12 |
| Arachnomancer | 100 R10 W6:100 C9:100 H25:100 K29:100 I61926 +9 | Base | 14.5 | 37.9 | 2.63 | 1.32 / 1.64 | 1,377 / 4,470 | 73 / 103 | 43/14/14/14/14 |
| Chrono ShadowHunter | 100 R10 W9:100 C9:100 H25:100 K30:100 I50051 +1 | Farm | 18.3 | 47.1 | 2.57 | 1.40 / 1.44 | 1,827 / 4,866 | 46 / 96 | 47/8/0/49/0 |
| Chrono ShadowHunter | 100 R10 W6:100 C9:100 H25:100 K30:100 I81823 | Farm | 16.0 | 38.9 | 2.43 | 1.43 / 1.52 | 1,613 / 4,251 | 46 / 92 | 47/11/0/45/0 |
| Dragonslayer General | 100 R10 W10:100 C9:100 H28:100 K24:100 I64272 | Base | 17.7 | 41.9 | 2.37 | 1.62 / 1.79 | 2,054 / 5,379 | 45 / 97 | 50/19/6/11/12 |
| Dragon of Time | 100 R10 W7:100 C7:100 H7:100 K7:100 I64272 +1 | Base | 24.2 | 56.3 | 2.32 | 1.41 / 2.41 | 2,591 / 9,773 | 208 / 368 | 44/9/27/9/9 |
| Dragon of Time | 100 R10 W7:100 C7:100 H7:100 K7:100 I50051 +2 | Base | 24.9 | 56.4 | 2.27 | 1.33 / 2.37 | 2,517 / 9,616 | 214 / 368 | 44/9/27/9/9 |
| Darkblood StormKing | 100 R10 W6:100 C6:100 H6:100 K6:100 I6138 +5 | Base | 16.7 | 36.8 | 2.20 | 1.26 / 1.49 | 1,508 / 3,959 | 71 / 110 | 34/17/8/9/5 |
| Arachnomancer | 100 R10 W1:91 C9:100 H25:100 K29:100 I50051 +2 | Base | 11.0 | 23.7 | 2.15 | 1.22 / 1.34 | 987 / 2,285 | 80 / 110 | 46/14/14/12/10 |
| Dragonslayer General | 100 R10 W10:100 C9:100 H28:100 K24:100 I81823 | Base | 17.3 | 37.0 | 2.13 | 1.69 / 1.83 | 2,082 / 4,853 | 44 / 97 | 50/19/6/11/11 |
| BeastMaster | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +1 | Base | 14.8 | 31.3 | 2.12 | 1.58 / 2.03 | 1,777 / 4,578 | 54 / 70 | 33/19/10/7/5 |
| Dragon of Time | 100 R10 W7:100 C7:100 H7:100 K7:100 I81823 +1 | Base | 25.2 | 52.5 | 2.08 | 1.41 / 2.49 | 2,699 / 9,402 | 224 / 368 | 44/9/27/9/9 |
| Healer | 100 R10 W9:100 C7:100 H1:100 K11:100 I50051 +2 | Base | 9.3 | 18.5 | 1.99 | 1.19 / 2.11 | 803 / 2,814 | 62 / 70 | 35/26/0/0/9 |
| DragonSoul Shinobi | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 | Base | 10.1 | 19.9 | 1.98 | 1.10 / 1.30 | 853 / 1,870 | 95 / 100 | 48/21/0/0/7 |
| BeastMaster | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 | Base | 16.1 | 31.7 | 1.97 | 1.50 / 1.55 | 1,833 / 3,519 | 49 / 68 | 33/19/10/7/5 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I338 +3 | Base | 12.5 | 24.5 | 1.96 | 2.36 / 1.95 | 2,153 / 3,437 | 67 / 69 | 34/25/6/0/4 |
| Arachnomancer | 100 R10 W1:95 C9:100 H25:100 K29:100 I33909 | Base | 10.4 | 20.3 | 1.96 | 1.27 / 1.33 | 944 / 1,945 | 83 / 116 | 46/14/14/12/9 |
| DragonSoul Shinobi | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 | Base | 9.8 | 19.1 | 1.95 | 1.11 / 1.34 | 826 / 1,843 | 93 / 107 | 48/21/0/0/7 |
| BeastMaster | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 | Base | 15.1 | 29.4 | 1.94 | 1.54 / 1.58 | 1,716 / 3,330 | 49 / 67 | 33/19/10/7/5 |
| Arachnomancer | 100 R10 W1:67 C9:100 H25:100 K29:100 I81823 | Base | 10.4 | 19.9 | 1.92 | 1.31 / 1.29 | 978 / 1,855 | 81 / 117 | 46/14/15/11/10 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I33909 +1 | Farm | 25.2 | 47.5 | 1.89 | 1.12 / 1.24 | 2,132 / 4,255 | 135 / 199 | 48/26/26/4/0 |
| Arachnomancer | 100 R10 W1:94 C9:100 H25:100 K29:100 I64272 | Base | 11.0 | 20.4 | 1.85 | 1.27 / 1.33 | 950 / 1,956 | 81 / 118 | 46/14/14/12/9 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 | Farm | 26.7 | 49.1 | 1.84 | 1.14 / 1.24 | 2,198 / 4,389 | 136 / 199 | 48/26/26/4/0 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I338 | Base | 10.0 | 18.3 | 1.83 | 1.23 / 1.41 | 891 / 1,857 | 62 / 63 | 48/12/12/12/11 |
| Dragonslayer | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 10.7 | 18.9 | 1.77 | 1.25 / 1.33 | 958 / 1,819 | 61 / 73 | 33/13/6/5/8 |
| Horc Evader | 100 R10 W10:100 C3:100 H25:100 K24:100 I50051 | Base | 13.7 | 24.1 | 1.76 | 1.22 / 1.21 | 1,177 / 2,109 | 59 / 84 | 48/22/11/10/12 |
| Chrono Assassin | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 | Base | 12.8 | 22.2 | 1.74 | 1.14 / 1.21 | 1,085 / 1,927 | 88 / 109 | 71/12/14/12/2 |
| DragonSoul Shinobi | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Base | 11.0 | 18.9 | 1.72 | 1.10 / 1.34 | 877 / 1,821 | 91 / 107 | 48/21/0/0/7 |
| Darkblood StormKing | 100 R10 W6:100 C6:100 H6:100 K6:100 I21070 | Base | 18.5 | 31.6 | 1.71 | 1.24 / 1.34 | 1,630 / 3,063 | 74 / 111 | 34/17/8/9/5 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 +1 | Farm | 27.7 | 47.0 | 1.70 | 1.16 / 1.28 | 2,314 / 4,343 | 140 / 201 | 48/27/26/3/0 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +2 | Base | 13.0 | 22.0 | 1.69 | 2.27 / 2.04 | 2,021 / 3,227 | 63 / 69 | 34/25/6/0/4 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +7 | Base | 8.0 | 13.5 | 1.69 | 1.14 / 1.33 | 649 / 1,306 | 71 / 66 | 43/11/10/11/3 |
| Doom Metal Necro | 100 R10 W10:100 C9:100 H10:100 K30:100 I50051 | Base | 14.7 | 24.7 | 1.69 | 1.35 / 2.04 | 1,415 / 3,620 | 51 / 77 | 40/12/13/12/13 |
| Chaos Slayer Thief | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +4 | Farm | 37.0 | 62.2 | 1.68 | 1.44 / 2.09 | 4,011 / 9,367 | 101 / 131 | 34/0/17/5/5 |
| Darkblood StormKing | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 18.1 | 30.3 | 1.67 | 1.23 / 1.31 | 1,610 / 2,877 | 74 / 110 | 34/17/8/9/5 |
| Chrono Assassin | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 | Base | 13.3 | 22.3 | 1.67 | 1.15 / 1.23 | 1,079 / 1,979 | 87 / 109 | 71/12/14/12/2 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +3 | Farm | 27.9 | 46.1 | 1.65 | 1.17 / 1.22 | 2,365 / 4,082 | 125 / 200 | 48/26/26/4/0 |
| Dragonslayer | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 | Base | 10.7 | 17.3 | 1.62 | 1.24 / 1.26 | 966 / 1,577 | 63 / 78 | 33/13/6/5/8 |
| Glacial Berserker | 100 R10 W9:100 C9:100 H9:100 K10:100 I50051 | Base | 10.2 | 16.1 | 1.59 | 1.43 / 1.64 | 1,064 / 1,903 | 28 / 34 | 27/4/4/4/3 |
| Chrono Assassin | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +2 | Base | 13.3 | 21.1 | 1.59 | 1.16 / 1.25 | 1,117 / 1,899 | 94 / 110 | 72/12/14/12/2 |
| Chaos Slayer Berserker | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +6 | Farm | 45.0 | 71.3 | 1.58 | 1.41 / 2.35 | 4,485 / 12,050 | 109 / 134 | 35/0/18/5/5 |
| Eternal Inversionist | 100 R10 W10:100 C9:100 H28:100 K24:100 I21070 | Farm | 46.1 | 72.9 | 1.58 | 1.37 / 1.30 | 4,614 / 6,852 | 209 / 284 | 45/12/12/12/4 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 +1 | Base | 12.0 | 18.8 | 1.57 | 2.39 / 1.92 | 2,187 / 2,588 | 68 / 69 | 34/25/6/0/4 |
| Doom Metal Necro | 100 R10 W10:100 C9:100 H10:100 K30:100 I21070 | Base | 16.0 | 25.1 | 1.57 | 1.37 / 2.12 | 1,537 / 3,820 | 48 / 77 | 40/13/13/12/13 |
| Eternal Inversionist | 100 R10 W10:100 C9:100 H28:100 K24:100 I50051 | Farm | 54.1 | 84.2 | 1.56 | 1.40 / 1.31 | 5,555 / 7,966 | 228 / 281 | 45/12/12/11/4 |
| Frost SpiritReaver | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 | Base | 7.3 | 11.3 | 1.55 | 1.24 / 1.26 | 684 / 1,035 | 54 / 71 | 56/9/3/8/2 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 +2 | Base | 13.3 | 20.5 | 1.54 | 2.25 / 1.83 | 2,225 / 2,707 | 66 / 69 | 34/25/6/0/4 |
| Doom Metal Necro | 100 R10 W10:100 C9:100 H10:100 K30:100 I6138 +1 | Base | 16.0 | 24.5 | 1.53 | 1.51 / 2.83 | 1,716 / 4,968 | 52 / 77 | 40/12/13/11/13 |
| Chaos Slayer Berserker | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 41.7 | 63.6 | 1.52 | 1.41 / 1.73 | 4,321 / 7,938 | 101 / 134 | 35/0/18/5/5 |
| Frost SpiritReaver | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 | Base | 7.8 | 11.9 | 1.52 | 1.28 / 1.30 | 727 / 1,118 | 56 / 71 | 56/9/3/8/2 |
| Chaos Slayer Cleric | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 39.8 | 60.3 | 1.51 | 1.38 / 1.73 | 4,116 / 7,492 | 98 / 130 | 34/0/19/5/5 |
| Elemental Dracomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I6138 +2 | Base | 13.7 | 20.7 | 1.51 | 1.29 / 1.45 | 1,249 / 2,160 | 70 / 92 | 45/16/16/8/8 |
| Chrono DataKnight | 100 R10 W10:100 C6:100 H27:100 K24:100 I37238 | Base | 15.2 | 22.6 | 1.49 | 1.96 / 4.74 | 2,193 / 7,677 | 48 / 57 | 35/10/7/5/1 |
| Evolved Leprechaun | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 | Base | 11.3 | 16.8 | 1.48 | 1.31 / 1.34 | 1,065 / 1,621 | 41 / 50 | 38/4/4/4/4 |
| Chaos Slayer Mystic | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 41.2 | 60.9 | 1.48 | 1.36 / 1.70 | 4,081 / 7,477 | 98 / 132 | 34/0/18/5/5 |
| Imperial Chunin | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Base | 22.0 | 32.5 | 1.48 | 1.23 / 1.27 | 2,076 / 3,004 | 105 / 138 | 33/13/9/9/5 |
| Evolved Leprechaun | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 12.8 | 18.8 | 1.46 | 1.31 / 1.27 | 1,228 / 1,715 | 40 / 50 | 38/4/4/4/4 |
| Elemental Dracomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 12.3 | 17.9 | 1.45 | 1.24 / 1.26 | 1,096 / 1,628 | 70 / 93 | 45/16/16/8/8 |
| Healer | 100 R10 W7:100 C7:100 H7:100 K7:100 I64272 +1 | Base | 9.3 | 13.5 | 1.44 | 1.17 / 1.17 | 782 / 1,146 | 60 / 79 | 41/29/0/0/9 |
| Chaos Slayer Thief | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 41.6 | 59.8 | 1.44 | 1.42 / 1.72 | 4,062 / 7,407 | 101 / 131 | 34/0/17/5/5 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 +1 | Base | 10.4 | 14.9 | 1.43 | 1.26 / 1.29 | 978 / 1,391 | 62 / 64 | 48/12/12/12/11 |
| Evolved Shaman | 100 R10 W6:100 C6:100 H6:100 K6:100 I81823 +1 | Base | 14.4 | 10.1 | 0.70 | 1.12 / 1.20 | 1,110 / 903 | 100 / 62 | 36/3/3/5/3 |
| Chaos Slayer Mystic | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +4 | Farm | 44.7 | 63.5 | 1.42 | 1.47 / 2.21 | 4,665 / 10,056 | 109 / 132 | 34/0/18/5/5 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 10.6 | 15.0 | 1.42 | 1.20 / 1.27 | 945 / 1,378 | 60 / 65 | 48/12/12/12/11 |
| Chaos Slayer Thief | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 | Farm | 43.4 | 60.9 | 1.40 | 1.40 / 1.77 | 4,271 / 7,746 | 106 / 131 | 34/0/17/5/5 |
| Chaos Slayer Mystic | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 +1 | Farm | 43.7 | 61.2 | 1.40 | 1.40 / 1.78 | 4,443 / 7,873 | 106 / 132 | 34/0/18/5/5 |
| Glacial Berserker | 100 R10 W9:100 C9:100 H9:100 K10:100 I64272 +1 | Base | 10.7 | 14.9 | 1.40 | 1.55 / 1.52 | 1,161 / 1,632 | 30 / 34 | 27/4/3/4/3 |
| Cryomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I81823 +1 | Base | 14.0 | 19.5 | 1.40 | 1.71 / 1.73 | 1,728 / 2,424 | 55 / 67 | 42/11/10/0/4 |
| Chaos Slayer Berserker | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 +1 | Farm | 46.3 | 64.3 | 1.39 | 1.40 / 1.79 | 4,718 / 8,261 | 109 / 134 | 35/0/18/5/5 |
| ArchPaladin | 100 R10 W10:100 C9:100 H10:100 K29:100 I64272 | Base | 24.0 | 33.1 | 1.38 | 1.50 / 1.70 | 2,628 / 4,098 | 93 / 103 | 45/15/0/4/4 |
| Elemental Dracomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I21070 +1 | Base | 13.7 | 18.9 | 1.38 | 1.25 / 1.27 | 1,234 / 1,717 | 68 / 93 | 45/16/16/8/8 |
| Evolved Shaman | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 12.0 | 8.7 | 0.73 | 1.08 / 1.14 | 866 / 760 | 84 / 59 | 36/3/3/5/3 |
| ArchPaladin | 100 R10 W10:100 C9:100 H10:100 K29:100 I50051 +1 | Base | 24.7 | 33.7 | 1.37 | 1.68 / 1.70 | 2,969 / 4,143 | 94 / 103 | 45/15/0/4/4 |
| Dragonslayer | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 +1 | Base | 11.7 | 15.9 | 1.37 | 1.21 / 1.24 | 1,004 / 1,428 | 63 / 76 | 33/13/6/5/8 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +6 | Base | 10.7 | 14.6 | 1.36 | 1.29 / 1.37 | 1,048 / 1,439 | 65 / 65 | 48/12/12/12/11 |
| Chaos Slayer Cleric | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +3 | Farm | 46.0 | 62.7 | 1.36 | 1.45 / 2.05 | 4,850 / 9,236 | 108 / 131 | 34/0/18/5/5 |
| Classic Pirate | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Base | 10.5 | 14.3 | 1.36 | 1.16 / 1.17 | 901 / 1,207 | 72 / 89 | 47/14/2/1/14 |
| Cryomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 | Base | 15.3 | 20.7 | 1.35 | 1.72 / 1.57 | 1,940 / 2,331 | 53 / 67 | 42/11/10/0/4 |
| Enforcer | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +2 | Base | 19.0 | 25.1 | 1.32 | 1.24 / 1.28 | 1,725 / 2,359 | 108 / 114 | 40/16/9/8/4 |
| Enforcer | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 +1 | Base | 18.3 | 24.1 | 1.32 | 1.20 / 1.25 | 1,680 / 2,187 | 108 / 114 | 40/16/9/8/4 |
| Chrono Commandant | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +2 | Base | 8.9 | 11.7 | 1.31 | 3.00 / 3.15 | 1,936 / 2,634 | 56 / 61 | 34/17/4/4/4 |
| Cryomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 14.8 | 19.4 | 1.31 | 1.76 / 1.68 | 1,871 / 2,349 | 51 / 67 | 42/11/10/0/4 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +2 | Base | 9.2 | 11.9 | 1.30 | 1.16 / 1.18 | 775 / 1,013 | 67 / 71 | 43/11/10/11/3 |
| Enforcer | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +2 | Base | 18.7 | 24.1 | 1.29 | 1.24 / 1.34 | 1,724 / 2,361 | 113 / 114 | 40/16/9/8/4 |
| Classic Pirate | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 | Base | 11.0 | 14.1 | 1.28 | 1.16 / 1.18 | 905 / 1,209 | 72 / 91 | 47/15/2/1/14 |
| ArchPaladin | 100 R10 W10:100 C9:100 H10:100 K29:100 I81823 | Base | 25.0 | 31.9 | 1.28 | 1.60 / 1.90 | 2,800 / 4,380 | 92 / 103 | 45/15/0/4/4 |
| Classic Pirate | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 | Base | 11.0 | 14.1 | 1.28 | 1.25 / 1.25 | 1,064 / 1,279 | 72 / 89 | 47/15/2/1/14 |
| Chaos Slayer Cleric | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 | Farm | 49.2 | 60.2 | 1.22 | 1.37 / 1.75 | 4,667 / 7,573 | 116 / 130 | 34/0/18/5/5 |
| Chrono Commandant | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 +1 | Base | 8.7 | 10.5 | 1.22 | 1.93 / 2.72 | 1,177 / 2,066 | 59 / 60 | 34/17/4/4/4 |
| Blaze Binder | 100 R10 W6:100 C6:100 H6:100 K6:100 I6138 +5 | Base | 29.6 | 34.3 | 1.16 | 1.26 / 1.33 | 2,833 / 3,334 | 260 / 223 | 42/18/9/5/6 |
| Chaos Shaper | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +1 | Base | 9.4 | 10.9 | 1.16 | 1.12 / 1.17 | 825 / 922 | 71 / 55 | 35/5/5/5/5 |
| Blood Sorceress | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 +1 | Base | 14.3 | 12.4 | 0.87 | 1.19 / 1.13 | 1,272 / 1,043 | 102 / 91 | 40/7/10/0/9 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 +1 | Base | 9.3 | 10.5 | 1.13 | 1.11 / 1.20 | 767 / 917 | 66 / 70 | 43/11/10/11/3 |
| Blood Sorceress | 100 R10 W6:100 C6:100 H6:100 K6:100 I81823 +1 | Base | 15.3 | 13.7 | 0.89 | 1.20 / 1.22 | 1,371 / 1,225 | 105 / 91 | 40/7/9/0/9 |
| Arcana Invoker | 100 R8 W10:100 C6:100 H27:100 K24:100 I61926 +8 | Base | 40.2 | 36.2 | 0.90 | 1.69 / 1.69 | 5,069 / 4,410 | 123 / 110 | 33/10/18/1/7 |
| Chrono Commandant | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 +1 | Base | 8.7 | 9.6 | 1.11 | 1.92 / 2.24 | 1,205 / 1,551 | 55 / 62 | 34/17/4/4/4 |
| Frostval Barbarian | 100 R10 W10:100 C2:100 H28:100 K11:100 I50051 | Farm | 21.0 | 23.0 | 1.10 | 1.07 / 1.16 | 1,670 / 1,984 | 164 / 230 | 38/19/19/0/20 |
| Chunin | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 +1 | Base | 22.4 | 24.3 | 1.09 | 1.30 / 1.29 | 2,186 / 2,299 | 95 / 109 | 32/6/6/5/5 |
| Exalted Soul Cleaver | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 6.8 | 6.3 | 0.92 | 1.20 / 1.39 | 595 / 631 | 30 / 31 | 22/0/9/5/0 |
| Blaze Binder | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +2 | Base | 29.9 | 32.1 | 1.07 | 1.16 / 1.22 | 2,634 / 2,864 | 241 / 218 | 42/18/10/5/6 |
| Blaze Binder | 100 R10 W6:100 C6:100 H6:100 K6:100 I21070 | Base | 29.9 | 32.0 | 1.07 | 1.15 / 1.23 | 2,605 / 2,888 | 245 / 221 | 42/17/9/5/6 |
| Chaos Shaper | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 | Base | 10.0 | 10.3 | 1.03 | 1.12 / 1.17 | 816 / 867 | 69 / 55 | 35/5/5/5/5 |
| Kathool Adept | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Farm | 30.2 | 29.5 | 0.98 | 1.29 / 1.33 | 2,944 / 2,873 | 140 / 171 | 35/20/0/24/0 |
| Chaos Shaper | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 | Base | 10.7 | 10.5 | 0.98 | 1.10 / 1.15 | 867 / 878 | 74 / 55 | 35/5/5/5/5 |
| Blood Sorceress | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +2 | Base | 14.1 | 13.8 | 0.98 | 1.18 / 1.17 | 1,230 / 1,192 | 98 / 92 | 40/7/10/0/9 |
| Evolved Shaman | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 +1 | Base | 10.0 | 9.9 | 0.99 | 1.16 / 1.13 | 874 / 849 | 80 / 61 | 36/4/3/5/2 |
