# Joint mechanics research — brief (director, 2026-12-11)

User request: while the class sampler runs, the three developers research together the AQW mechanics and game
data we know and the ones we do not, look for explanations of each kind of mechanic (and of unknown ones, if they
exist), and discuss among themselves which sources are really reliable and whether their information matches what
the collector has gathered these days. A research exercise on what we have not concluded yet.

## Rules
- READ-ONLY on the repo, the Skua/VibeSkua installs, `%APPDATA%\VibeSkua\SkuaSim\*` (gamedata.json is being written
  live by the collector: copy it to your own scratch file before heavy parsing) and the user's scripts. No code
  changes, no commits. Write only in this folder.
- Web: public pages only, robots.txt respected, few spaced requests, never any personal info of the user. The AQW
  Wiki: use the local cache `data\aqw_wiki_cache\` first. Already decompiled client: scratchpad `ffdec_out\game`
  (Game4000r9.swf) and `ffdec_out\skua` (skua.swf); Skua.Core via ilspycmd. Privacy rules of CLAUDE.md apply to
  everything you quote from data (no player names, no IDs of players).
- Every claim gets: statement, source (URL / file:line / data query), source type, confidence
  (confirmed-by-data | client-code | official | wiki | community | inference | unknown), and a DATA CHECK: what our
  collected data says (numbers + how you computed them), "matches / contradicts / not testable yet (what is needed)".
- Never invent numbers. A conflict between sources is a finding, not something to smooth over.
- Stop at the 80% token limit (hook); write what you have before that.

## Files
- Round 1: `r1_<agent>.md` (your domain, below).
- Round 2: `r2_<agent>.md` — review the other two r1 files: for each claim agree / dispute / refine, with your own
  evidence (re-run their data checks where you can). Also list mechanics nobody covered.
- Source catalog: every agent appends sources to its own file with a reliability verdict and why
  (e.g. matched N data checks, contradicted M).

## Domains (round 1)
- Skeletron — sources and formulas: catalog and rate the sources (AQW Wiki, AQW Advanced Mechanics community site,
  official design notes / Artix posts, class posts, forums, Discord archives that are public, GitHub ports of the
  client). Formulas: damage (weapon range iRng/iDPS/iLvl/iRty, skill coefficients, stats → damage), crit chance and
  crit damage, haste, hit/dodge/evasion, resistances and damage taken, stat conversions (STR/INT/DEX/WIS/END/LCK),
  enhancement patterns, level difference effects, mana (all families), HP regen, CP/XP/gold rules, drop mechanics.
- MoonLord — the client and Skua code: what Game4000r9.swf and skua.swf actually compute (damage display vs server,
  `$tha` haste, `$cmc`, `$tdo`/`$thi`/... every `$`-stat the client knows, aura handling, auto attack timer,
  monster attack timing, GCD, testAction refusals, range/targeting, death/respawn, rest regen), and what is
  server-only (cannot be seen in the client). Map each `$` stat key to its meaning with client evidence.
- Calamitas — the data: test claims against gamedata.json / packet_schemas.json / kill_journal: crit rates vs
  stats, minimum skill intervals vs haste, damage spread per weapon iRng (weapon pass data), auto attack and monster
  attack intervals, mana steps per class and cause, passive regen timing, dodge/miss rates vs level, respawn
  timing, drop-rate stability. Also hunt for UNKNOWN mechanics: anomalies in the data, unexplained packet keys or
  commands in the census, values that no known rule explains.
