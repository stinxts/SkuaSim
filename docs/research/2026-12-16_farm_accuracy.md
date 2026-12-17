# Class farm accuracy, 2026-12-16 (PLAN §3.2 item 18c)

Made with `skuasim class-accuracy --farm` on a frozen copy of the collected data (2026-12-16, sampler v5 still running). Nothing in the
combat was tuned for it. Real KPM = kills x 60 / (stored windows x 10 s) x 170/180; overkill = own damage / HP of the killed monsters; simulated:
the same class, weapon and enhancements, the 15 captured spawns of /icestormunder r2, 180 s, mean of 5 fixed seeds.

**The simulator farms too fast: 1.84 x the real KPM (median), although the ranking of the classes is right (Spearman 0.86).** Causes by evidence:
1. The auto attack fires at once on every new target. In the game only 5 % (median of 31 classes) of the auto attacks after a target change come sooner than
   0.8 x the usual interval; their median interval is 1.46 x the usual one. An experiment that keeps the cooldown over a target change (not in the code) gives
   a median KPM error of 51.2 % instead of 84.1 %, and 14 rooms off by more than 2x instead of 47.
2. Weaker hits on fresh monsters: with the same weapon, hits on the spirits deal 0.87 x and DoT ticks 0.61 x those on the Testing Dummy (median), and there are
   0.25 x as many DoT ticks per minute. Not every class shows it (Healer 1.08), so a level defense is unlikely; stacks and debuffs left on a dead monster fit better.
3. Area skills always reach their maximum number of targets in the simulator; in the game, uses that hit 2 or more reach 0.83 x the maximum (median of 39 skills,
   rooms with fewer monsters included), the 6-target skills about 0.55-0.65 x.
4. Chrono ShadowHunter: its captured slot 0 cooldown of 200 ms makes the simulator fire 291 autos a minute where the game has 47, against the dummy too.

Not a cause: the respawn (ceiling about 361 KPM, highest simulated 158), overkill (1.06 x the real one), player deaths (none simulated).

## Table

108 farm rooms of 41 classes. KPM error: median 84.1 %, mean 113.6 %; within 10 %: 3, within 25 %: 10, off by more than 2x: 47; simulated too fast: 102. Rank correlation (Spearman) of real and simulated KPM: 0.86.

Left out, 7 rooms: ArchPaladin w61926 (3 windows); Blaze Binder w41453 (own damage only 0.35 of the killed HP: shared kills); Chrono ShadowHunter w64272 (0 windows); Dragon of Time w41453 (own damage only 0.42 of the killed HP: shared kills); Lord of Order w41453 (own damage only 0.25 of the killed HP: shared kills); Lord of Order w50051 (2 windows); StoneCrusher w41453 (own damage only 0.39 of the killed HP: shared kills).

"+n" after the gear: the class has n other enhancement sets with this weapon; the one with the most uses is taken. Attacks = results on monsters per minute; the game's also count each weapon proc.

| Class | Gear bucket | Mode | Real KPM | Simulated KPM | Ratio | Overkill real / sim | Farm DPS real / sim | Attacks/min real / sim | Simulated uses/min (slots 0-4) |
|---|---|---|---|---|---|---|---|---|---|
| Chrono ShadowHunter | 100 R10 W6:100 C9:100 H25:100 K30:100 I81823 | Farm | 16.0 | 137.1 | 8.57 | 1.43 / 1.44 | 1,613 / 14,144 | 46 / 381 | 352/6/0/30/0 |
| Chrono ShadowHunter | 100 R10 W9:100 C9:100 H25:100 K30:100 I50051 +1 | Farm | 18.3 | 145.1 | 7.92 | 1.40 / 1.42 | 1,827 / 14,766 | 46 / 385 | 356/7/0/29/0 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K29:100 I61926 +8 | Farm | 25.5 | 141.3 | 5.54 | 1.20 / 1.59 | 2,320 / 16,189 | 121 / 322 | 111/25/25/4/0 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I61926 +8 | Base | 6.7 | 26.3 | 3.90 | 1.08 / 1.49 | 551 / 2,819 | 48 / 80 | 59/11/11/11/7 |
| Chaos Slayer Berserker | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +6 | Farm | 45.0 | 158.1 | 3.51 | 1.41 / 2.22 | 4,485 / 25,227 | 109 / 311 | 97/0/17/5/5 |
| Chaos Slayer Berserker | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 41.7 | 141.0 | 3.38 | 1.41 / 1.69 | 4,321 / 17,095 | 101 / 306 | 95/0/17/5/5 |
| Chaos Slayer Cleric | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 39.8 | 134.1 | 3.37 | 1.38 / 1.66 | 4,116 / 15,959 | 98 / 295 | 91/0/17/5/5 |
| Chaos Slayer Thief | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +4 | Farm | 37.0 | 124.3 | 3.36 | 1.44 / 2.02 | 4,011 / 18,058 | 101 / 272 | 82/0/17/5/5 |
| Chaos Slayer Berserker | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 +1 | Farm | 46.3 | 155.1 | 3.35 | 1.40 / 1.73 | 4,718 / 19,333 | 109 / 328 | 103/0/17/5/5 |
| Chaos Slayer Mystic | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 41.2 | 137.7 | 3.35 | 1.36 / 1.62 | 4,081 / 16,039 | 98 / 298 | 93/0/17/5/5 |
| Chaos Slayer Thief | 100 R10 W6:100 C9:100 H28:100 K12:100 I50051 | Farm | 41.6 | 137.7 | 3.31 | 1.42 / 1.63 | 4,062 / 16,087 | 101 / 304 | 94/0/16/5/5 |
| Dragonslayer General | 100 R10 W10:100 C9:100 H28:100 K24:100 I50051 | Base | 17.7 | 58.1 | 3.29 | 1.55 / 2.05 | 1,938 / 8,537 | 43 / 126 | 76/18/6/11/16 |
| Chaos Slayer Thief | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 | Farm | 43.4 | 141.7 | 3.26 | 1.40 / 1.69 | 4,271 / 17,242 | 106 / 310 | 96/0/17/5/5 |
| Arachnomancer | 100 R10 W6:100 C9:100 H25:100 K29:100 I61926 +9 | Base | 14.5 | 46.5 | 3.22 | 1.32 / 1.60 | 1,377 / 5,350 | 73 / 128 | 70/14/14/14/14 |
| Chaos Slayer Mystic | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 +1 | Farm | 43.7 | 139.9 | 3.20 | 1.40 / 1.67 | 4,443 / 16,741 | 106 / 297 | 92/0/17/5/5 |
| BeastMaster | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +1 | Base | 14.8 | 45.5 | 3.07 | 1.58 / 1.97 | 1,777 / 6,410 | 54 / 100 | 65/19/10/7/5 |
| Dragonslayer General | 100 R10 W10:100 C9:100 H28:100 K24:100 I64272 | Base | 17.7 | 52.9 | 2.99 | 1.62 / 1.81 | 2,054 / 6,853 | 45 / 127 | 76/18/6/11/16 |
| Chaos Slayer Cleric | 100 R10 W6:100 C9:100 H28:100 K12:100 I21070 | Farm | 49.2 | 146.3 | 2.97 | 1.37 / 1.72 | 4,667 / 18,074 | 116 / 316 | 99/0/17/5/5 |
| Chaos Slayer Mystic | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +4 | Farm | 44.7 | 126.2 | 2.83 | 1.47 / 2.05 | 4,665 / 18,558 | 109 / 270 | 81/0/18/5/5 |
| Chaos Slayer Cleric | 100 R10 W6:100 C9:100 H28:100 K12:100 I6138 +3 | Farm | 46.0 | 129.5 | 2.81 | 1.45 / 2.04 | 4,850 / 18,979 | 108 / 277 | 85/0/18/5/5 |
| Dragonslayer General | 100 R10 W10:100 C9:100 H28:100 K24:100 I81823 | Base | 17.3 | 44.9 | 2.59 | 1.69 / 1.86 | 2,082 / 5,989 | 44 / 124 | 74/18/6/11/15 |
| BeastMaster | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 | Base | 16.1 | 41.5 | 2.58 | 1.50 / 1.62 | 1,833 / 4,820 | 49 / 94 | 61/19/10/7/5 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 | Farm | 26.7 | 67.1 | 2.52 | 1.14 / 1.23 | 2,198 / 5,956 | 136 / 266 | 81/26/26/4/0 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I33909 +1 | Farm | 25.2 | 62.4 | 2.48 | 1.12 / 1.23 | 2,132 / 5,550 | 135 / 258 | 77/26/26/4/0 |
| Arachnomancer | 100 R10 W1:91 C9:100 H25:100 K29:100 I50051 +2 | Base | 11.0 | 27.1 | 2.46 | 1.22 / 1.35 | 987 / 2,633 | 80 / 127 | 62/15/15/14/13 |
| Glacial Berserker | 100 R10 W9:100 C9:100 H9:100 K10:100 I50051 | Base | 10.2 | 24.9 | 2.45 | 1.43 / 1.68 | 1,064 / 3,007 | 28 / 54 | 47/4/4/4/3 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I338 | Base | 10.0 | 24.3 | 2.43 | 1.23 / 1.38 | 891 / 2,415 | 62 / 80 | 66/11/11/11/11 |
| BeastMaster | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 | Base | 15.1 | 36.1 | 2.39 | 1.54 / 1.61 | 1,716 / 4,189 | 49 / 88 | 56/19/10/7/5 |
| Darkblood StormKing | 100 R10 W6:100 C6:100 H6:100 K6:100 I6138 +5 | Base | 16.7 | 39.6 | 2.37 | 1.26 / 1.48 | 1,508 / 4,221 | 71 / 126 | 51/17/8/9/5 |
| Dragon of Time | 100 R10 W7:100 C7:100 H7:100 K7:100 I64272 +1 | Base | 24.2 | 56.7 | 2.34 | 1.41 / 2.46 | 2,591 / 10,021 | 208 / 414 | 55/9/27/9/9 |
| Glacial Berserker | 100 R10 W9:100 C9:100 H9:100 K10:100 I64272 +1 | Base | 10.7 | 24.7 | 2.32 | 1.55 / 1.50 | 1,161 / 2,671 | 30 / 54 | 47/4/4/4/3 |
| Dragon of Time | 100 R10 W7:100 C7:100 H7:100 K7:100 I50051 +2 | Base | 24.9 | 56.7 | 2.28 | 1.33 / 2.43 | 2,517 / 9,931 | 214 / 413 | 55/9/27/9/9 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 +1 | Farm | 27.7 | 61.7 | 2.23 | 1.16 / 1.29 | 2,314 / 5,737 | 140 / 260 | 78/26/26/3/0 |
| ArchFiend | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +3 | Farm | 27.9 | 61.7 | 2.21 | 1.17 / 1.22 | 2,365 / 5,461 | 125 / 260 | 78/26/26/4/0 |
| DragonSoul Shinobi | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 | Base | 10.1 | 22.3 | 2.21 | 1.10 / 1.27 | 853 / 2,038 | 95 / 107 | 63/21/0/0/7 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I338 +3 | Base | 12.5 | 27.4 | 2.19 | 2.36 / 1.89 | 2,153 / 3,713 | 67 / 85 | 50/25/6/0/4 |
| Arachnomancer | 100 R10 W1:95 C9:100 H25:100 K29:100 I33909 | Base | 10.4 | 22.6 | 2.18 | 1.27 / 1.29 | 944 / 2,090 | 83 / 131 | 60/15/15/13/12 |
| Evolved Leprechaun | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 12.8 | 27.8 | 2.17 | 1.31 / 1.27 | 1,228 / 2,532 | 40 / 74 | 62/4/4/4/4 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +7 | Base | 8.0 | 17.3 | 2.16 | 1.14 / 1.39 | 649 / 1,731 | 71 / 80 | 55/11/10/11/6 |
| Arachnomancer | 100 R10 W1:67 C9:100 H25:100 K29:100 I81823 | Base | 10.4 | 21.9 | 2.11 | 1.31 / 1.32 | 978 / 2,088 | 81 / 135 | 60/15/15/14/12 |
| Dragon of Time | 100 R10 W7:100 C7:100 H7:100 K7:100 I81823 +1 | Base | 25.2 | 52.8 | 2.10 | 1.41 / 2.58 | 2,699 / 9,828 | 224 / 417 | 56/9/27/9/9 |
| Healer | 100 R10 W9:100 C7:100 H1:100 K11:100 I50051 +2 | Base | 9.3 | 19.2 | 2.06 | 1.19 / 2.06 | 803 / 2,848 | 62 / 80 | 45/26/0/0/9 |
| Arachnomancer | 100 R10 W1:94 C9:100 H25:100 K29:100 I64272 | Base | 11.0 | 22.5 | 2.05 | 1.27 / 1.30 | 950 / 2,100 | 81 / 132 | 60/15/15/14/12 |
| Chrono Assassin | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 | Base | 12.8 | 26.2 | 2.05 | 1.14 / 1.19 | 1,085 / 2,244 | 88 / 126 | 88/12/14/12/2 |
| DragonSoul Shinobi | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 | Base | 9.8 | 19.8 | 2.03 | 1.11 / 1.37 | 826 / 1,954 | 93 / 116 | 61/21/0/0/7 |
| Evolved Leprechaun | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 | Base | 11.3 | 22.8 | 2.01 | 1.31 / 1.35 | 1,065 / 2,221 | 41 / 69 | 57/4/4/4/4 |
| Dragonslayer | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 10.7 | 21.4 | 2.01 | 1.25 / 1.38 | 958 / 2,121 | 61 / 85 | 44/13/6/5/9 |
| Chrono DataKnight | 100 R10 W10:100 C6:100 H27:100 K24:100 I37238 | Base | 15.2 | 29.6 | 1.95 | 1.96 / 7.03 | 2,193 / 14,919 | 48 / 77 | 57/10/7/7/2 |
| Horc Evader | 100 R10 W10:100 C3:100 H25:100 K24:100 I50051 | Base | 13.7 | 26.5 | 1.94 | 1.22 / 1.23 | 1,177 / 2,348 | 59 / 97 | 63/20/10/9/12 |
| Darkblood StormKing | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 18.1 | 34.7 | 1.92 | 1.23 / 1.32 | 1,610 / 3,307 | 74 / 125 | 50/17/9/9/6 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 +1 | Base | 10.4 | 19.8 | 1.91 | 1.26 / 1.24 | 978 / 1,763 | 62 / 77 | 63/12/11/11/11 |
| Chrono Assassin | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +2 | Base | 13.3 | 24.9 | 1.87 | 1.16 / 1.28 | 1,117 / 2,297 | 94 / 126 | 88/12/14/12/2 |
| Chrono Assassin | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 | Base | 13.3 | 24.7 | 1.85 | 1.15 / 1.22 | 1,079 / 2,176 | 87 / 126 | 88/12/14/12/2 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +2 | Base | 13.0 | 23.9 | 1.84 | 2.27 / 1.89 | 2,021 / 3,244 | 63 / 83 | 48/25/6/0/4 |
| Darkblood StormKing | 100 R10 W6:100 C6:100 H6:100 K6:100 I21070 | Base | 18.5 | 33.9 | 1.84 | 1.24 / 1.34 | 1,630 / 3,300 | 74 / 127 | 51/17/9/9/6 |
| DragonSoul Shinobi | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Base | 11.0 | 19.5 | 1.77 | 1.10 / 1.36 | 877 / 1,913 | 91 / 115 | 61/21/0/0/7 |
| Eternal Inversionist | 100 R10 W10:100 C9:100 H28:100 K24:100 I21070 | Farm | 46.1 | 81.6 | 1.77 | 1.37 / 1.28 | 4,614 / 7,538 | 209 / 308 | 75/12/11/11/4 |
| Doom Metal Necro | 100 R10 W10:100 C9:100 H10:100 K30:100 I50051 | Base | 14.7 | 25.9 | 1.76 | 1.35 / 2.04 | 1,415 / 3,800 | 51 / 91 | 53/13/12/13/12 |
| Dragonslayer | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 | Base | 10.7 | 18.8 | 1.76 | 1.24 / 1.28 | 966 / 1,739 | 63 / 89 | 44/13/6/5/9 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 10.6 | 18.5 | 1.75 | 1.20 / 1.28 | 945 / 1,726 | 60 / 75 | 61/12/11/11/11 |
| Doom Metal Necro | 100 R10 W10:100 C9:100 H10:100 K30:100 I6138 +1 | Base | 16.0 | 27.9 | 1.75 | 1.51 / 2.65 | 1,716 / 5,308 | 52 / 93 | 55/13/12/13/12 |
| Doom Metal Necro | 100 R10 W10:100 C9:100 H10:100 K30:100 I21070 | Base | 16.0 | 27.9 | 1.75 | 1.37 / 2.11 | 1,537 / 4,237 | 48 / 92 | 54/13/12/13/12 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 +1 | Base | 12.0 | 20.7 | 1.73 | 2.39 / 1.85 | 2,187 / 2,754 | 68 / 81 | 45/25/6/0/4 |
| Eternal Inversionist | 100 R10 W10:100 C9:100 H28:100 K24:100 I50051 | Farm | 54.1 | 91.3 | 1.69 | 1.40 / 1.31 | 5,555 / 8,640 | 228 / 313 | 80/12/12/11/4 |
| Frost SpiritReaver | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 | Base | 7.3 | 12.3 | 1.68 | 1.24 / 1.29 | 684 / 1,147 | 54 / 79 | 64/9/3/8/2 |
| Imperial Chunin | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Base | 22.0 | 36.9 | 1.68 | 1.23 / 1.26 | 2,076 / 3,379 | 105 / 171 | 49/13/9/9/5 |
| ArchPaladin | 100 R10 W10:100 C9:100 H10:100 K29:100 I64272 | Base | 24.0 | 40.1 | 1.67 | 1.50 / 1.69 | 2,628 / 4,900 | 93 / 127 | 69/15/0/4/4 |
| Dragonslayer | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 +1 | Base | 11.7 | 19.5 | 1.67 | 1.21 / 1.23 | 1,004 / 1,727 | 63 / 88 | 45/13/6/5/10 |
| ArchPaladin | 100 R10 W10:100 C9:100 H10:100 K29:100 I50051 +1 | Base | 24.7 | 40.3 | 1.64 | 1.68 / 1.64 | 2,969 / 4,779 | 94 / 127 | 68/15/0/4/4 |
| Alpha DOOMmega | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 +2 | Base | 13.3 | 21.7 | 1.63 | 2.25 / 1.84 | 2,225 / 2,878 | 66 / 81 | 46/25/6/0/4 |
| Bard | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +6 | Base | 10.7 | 17.4 | 1.63 | 1.29 / 1.32 | 1,048 / 1,660 | 65 / 77 | 61/12/11/11/11 |
| Elemental Dracomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I6138 +2 | Base | 13.7 | 22.1 | 1.62 | 1.29 / 1.41 | 1,249 / 2,251 | 70 / 102 | 56/16/16/8/8 |
| Cryomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I81823 +1 | Base | 14.0 | 22.5 | 1.60 | 1.71 / 1.74 | 1,728 / 2,814 | 55 / 80 | 56/11/10/0/4 |
| Classic Pirate | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 | Base | 11.0 | 17.5 | 1.59 | 1.16 / 1.20 | 905 / 1,506 | 72 / 100 | 59/15/4/3/14 |
| Classic Pirate | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Base | 10.5 | 16.6 | 1.58 | 1.16 / 1.17 | 901 / 1,397 | 72 / 101 | 59/15/3/3/14 |
| Frost SpiritReaver | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 | Base | 7.8 | 12.4 | 1.58 | 1.28 / 1.32 | 727 / 1,185 | 56 / 79 | 64/9/3/8/2 |
| Cryomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 | Base | 15.3 | 24.0 | 1.57 | 1.72 / 1.57 | 1,940 / 2,709 | 53 / 82 | 57/11/10/0/4 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +2 | Base | 9.2 | 14.3 | 1.56 | 1.16 / 1.21 | 775 / 1,248 | 67 / 81 | 52/11/11/11/5 |
| ArchPaladin | 100 R10 W10:100 C9:100 H10:100 K29:100 I81823 | Base | 25.0 | 38.4 | 1.54 | 1.60 / 1.88 | 2,800 / 5,199 | 92 / 127 | 68/15/0/4/4 |
| Evolved Shaman | 100 R10 W6:100 C6:100 H6:100 K6:100 I81823 +1 | Base | 14.4 | 9.4 | 0.65 | 1.12 / 1.18 | 1,110 / 832 | 100 / 66 | 42/3/3/5/4 |
| Cryomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 14.8 | 22.7 | 1.53 | 1.76 / 1.67 | 1,871 / 2,730 | 51 / 81 | 56/11/10/0/4 |
| Elemental Dracomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 12.3 | 18.7 | 1.52 | 1.24 / 1.27 | 1,096 / 1,709 | 70 / 102 | 55/15/16/8/8 |
| Elemental Dracomancer | 100 R10 W6:100 C6:100 H6:100 K6:100 I21070 +1 | Base | 13.7 | 20.7 | 1.52 | 1.25 / 1.26 | 1,234 / 1,875 | 68 / 103 | 56/16/16/8/8 |
| Enforcer | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +2 | Base | 19.0 | 28.2 | 1.48 | 1.24 / 1.26 | 1,725 / 2,586 | 108 / 130 | 56/16/9/8/4 |
| Enforcer | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 +1 | Base | 18.3 | 26.8 | 1.47 | 1.20 / 1.26 | 1,680 / 2,465 | 108 / 129 | 55/16/9/8/4 |
| Healer | 100 R10 W7:100 C7:100 H7:100 K7:100 I64272 +1 | Base | 9.3 | 13.5 | 1.45 | 1.17 / 1.19 | 782 / 1,160 | 60 / 85 | 47/29/0/0/9 |
| Classic Pirate | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 | Base | 11.0 | 15.7 | 1.43 | 1.25 / 1.24 | 1,064 / 1,402 | 72 / 102 | 58/15/3/2/14 |
| Barber | 100 R10 W9:100 C9:100 H9:100 K9:100 I21070 +1 | Base | 9.3 | 12.8 | 1.37 | 1.11 / 1.22 | 767 / 1,130 | 66 / 78 | 51/11/10/11/4 |
| Chrono Commandant | 100 R10 W9:100 C9:100 H9:100 K9:100 I64272 +1 | Base | 8.7 | 11.8 | 1.36 | 1.93 / 2.59 | 1,177 / 2,202 | 59 / 67 | 41/17/4/4/4 |
| Chrono Commandant | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +2 | Base | 8.9 | 12.0 | 1.35 | 3.00 / 2.98 | 1,936 / 2,570 | 56 / 67 | 41/17/4/4/4 |
| Enforcer | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +2 | Base | 18.7 | 25.1 | 1.35 | 1.24 / 1.34 | 1,724 / 2,440 | 113 / 127 | 55/15/9/8/4 |
| Evolved Shaman | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +1 | Base | 12.0 | 8.9 | 0.75 | 1.08 / 1.15 | 866 / 773 | 84 / 63 | 42/3/3/5/4 |
| Chunin | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 +1 | Base | 22.4 | 29.8 | 1.33 | 1.30 / 1.29 | 2,186 / 2,806 | 95 / 140 | 48/6/6/5/5 |
| Frostval Barbarian | 100 R10 W10:100 C2:100 H28:100 K11:100 I50051 | Farm | 21.0 | 27.7 | 1.32 | 1.07 / 1.03 | 1,670 / 2,128 | 164 / 268 | 50/20/19/0/20 |
| Arcana Invoker | 100 R8 W10:100 C6:100 H27:100 K24:100 I61926 +8 | Base | 40.2 | 50.7 | 1.26 | 1.69 / 1.67 | 5,069 / 6,104 | 123 / 165 | 60/10/19/1/6 |
| Blaze Binder | 100 R10 W6:100 C6:100 H6:100 K6:100 I6138 +5 | Base | 29.6 | 37.3 | 1.26 | 1.26 / 1.32 | 2,833 / 3,587 | 260 / 260 | 56/18/9/5/6 |
| Chaos Shaper | 100 R10 W9:100 C9:100 H9:100 K9:100 I6138 +1 | Base | 9.4 | 11.9 | 1.26 | 1.12 / 1.19 | 825 / 1,031 | 71 / 64 | 44/5/5/5/5 |
| Exalted Soul Cleaver | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 | Base | 6.8 | 8.5 | 1.25 | 1.20 / 1.33 | 595 / 817 | 30 / 38 | 30/0/9/5/0 |
| Chrono Commandant | 100 R10 W9:100 C9:100 H9:100 K9:100 I81823 +1 | Base | 8.7 | 10.8 | 1.25 | 1.92 / 1.98 | 1,205 / 1,533 | 55 / 68 | 40/17/4/4/4 |
| Chaos Shaper | 100 R10 W9:100 C9:100 H9:100 K9:100 I37238 | Base | 10.0 | 12.2 | 1.22 | 1.12 / 1.14 | 816 / 1,011 | 69 / 64 | 45/5/5/5/5 |
| Blaze Binder | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +2 | Base | 29.9 | 36.1 | 1.21 | 1.16 / 1.21 | 2,634 / 3,180 | 241 / 260 | 56/18/9/5/6 |
| Chaos Shaper | 100 R10 W9:100 C9:100 H9:100 K9:100 I19129 | Base | 10.7 | 12.7 | 1.19 | 1.10 / 1.15 | 867 / 1,057 | 74 / 65 | 45/5/5/5/5 |
| Blaze Binder | 100 R10 W6:100 C6:100 H6:100 K6:100 I21070 | Base | 29.9 | 34.9 | 1.17 | 1.15 / 1.23 | 2,605 / 3,133 | 245 / 257 | 55/18/10/5/6 |
| Blood Sorceress | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 +1 | Base | 14.3 | 12.5 | 0.87 | 1.19 / 1.16 | 1,272 / 1,088 | 102 / 98 | 47/7/10/0/9 |
| Kathool Adept | 100 R10 W9:100 C9:100 H9:100 K9:100 I50051 +1 | Farm | 30.2 | 33.3 | 1.10 | 1.29 / 1.36 | 2,944 / 3,303 | 140 / 215 | 50/20/0/24/0 |
| Blood Sorceress | 100 R10 W6:100 C6:100 H6:100 K6:100 I81823 +1 | Base | 15.3 | 14.3 | 0.93 | 1.20 / 1.21 | 1,371 / 1,281 | 105 / 98 | 48/7/10/0/9 |
| Evolved Shaman | 100 R10 W6:100 C6:100 H6:100 K6:100 I64272 +1 | Base | 10.0 | 9.7 | 0.97 | 1.16 / 1.13 | 874 / 820 | 80 / 66 | 43/3/3/5/4 |
| Blood Sorceress | 100 R10 W6:100 C6:100 H6:100 K6:100 I50051 +2 | Base | 14.1 | 13.7 | 0.98 | 1.18 / 1.16 | 1,230 / 1,187 | 98 / 97 | 47/7/9/0/9 |
