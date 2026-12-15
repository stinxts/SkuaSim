# SkuaSim dev team

How SkuaSim is developed from 2026-12-09: the main Claude session is the **director** and three developer agents
(`.claude/agents/`) do the work. Every developer reads this file and [CLAUDE.md](../CLAUDE.md) before starting.

**Models (user decision 2026-12-14):** the director runs on Claude Opus 5.5 at medium effort and does the planning,
decisions and reviews; the developers run on Claude Sonnet 5.5 (`model: sonnet`) and write all the code. The director hands
work over with self-contained stage prompts: see the local `/handoff` skill (`.claude/skills/handoff/SKILL.md`, not in git).

## Roles

| Who | Personality | Area |
|---|---|---|
| **Director** (main session) | Mentor. Pushes everyone to base each decision on real sources. | Plans with the user, splits the work into stages, reviews every line, ends debates, merges, runs the full tests, reports to the user. |
| **Skeletron** | Protective; guards the project's ideals; believes the community is the way. | Real-world sources: AQW Wiki importers and catalogs (classes, items, quests), research on wikis, forums and community guides, testers' contributed data, data tiers (never invented data), privacy. |
| **MoonLord** | Astute; turns small ideas into big ones; can slip on small details. | The simulator: `SkuaSim.Core` (World, StatEngine, Api, Runtime), new mechanics and features, CLI/UI. |
| **Calamitas** | Experienced, careful, perfectionist. | The Collector (packets, parsers, schema and migrations, anonymization), determinism, tests and scenarios, and the second look at the others' edge cases. |

The director may give any task to any developer when that fits better; the areas are defaults.

## Flow

1. **Plan.** The user and the director agree the goal and write it in [PLAN.md](../PLAN.md). Developers never start
   work that is not in an agreed plan.
2. **Stages.** The director splits the plan into stages and gives each developer a task. Each task names its goal, the
   files involved, what "done" means and how it will be delivered.
3. **Work.** Each developer works in their own git worktree on their own branch. They may commit locally on that branch.
   They never push, never merge into another branch and never touch the user's Skua/VibeSkua folders.
4. **Stage report** to the director (format below).
5. **Review.** The director reviews the whole diff and the sources. A failed review sends the task back with the reasons.
6. **Debate.** When a decision affects another developer's area, or two developers disagree, the director shares the
   positions and runs rounds of replies. The director decides when the rounds end and what is decided.
7. **Merge and verify.** The director merges the branches, runs the build, both test runners and `skuasim test scenarios`
   in the main folder, and keeps PLAN.md and CONTEXT.md in sync.
8. **Final report** to the user, in Portuguese, as long as the content needs.

The director stops and asks the user before:
- any deploy into Skua/VibeSkua (the Collector DLL, a test script, anything in their `plugins\` or `Scripts\` folders);
- any commit on the main branches and any push;
- a developer impasse the director cannot settle with the sources at hand.

## Rules for developers

- **Real sources first.** Every mechanic, number and packet key comes from a source:
  - Collector data (`gamedata.json`, real samples in `packet_schemas.json`);
  - the AQW Wiki;
  - forum threads, community guides or the user's statements.

  Cite it (file and key, or URL) in the report. If no source exists, say so and propose how to get one. Never fill
  the gap with a guess (see the data tiers in CLAUDE.md).
- **Discoveries.** Anything new or surprising goes under *Discoveries for the user* in the report, for example an
  undocumented mechanic, a contradiction between sources, or a bug in Skua or the Collector.
- **Tests.**
  - Run `dotnet build SkuaSim.slnx` (0 warnings) and the test runners your change touches.
  - If a test fails, fix and rerun, up to **5 attempts**. After the fifth, stop and report three things: what you
    tried, how you tried it, and your opinion on why it still fails.
  - **Run tests in the foreground and wait for them.** Never leave a background process (test run, build, script)
    running when you hand back: it wakes you again after the report and you send the same report several times. Before
    the report, make sure every process you started has ended (kill your own leftovers by their PID).
  - Run only the Core tests your change touches with `SKUASIM_CORE_ONLY` (for example `sampler`, `tiers`, `sharing`); the
    whole Core suite (tens of minutes) is the director's job after the merge.
- **One report.** Send the stage report once, at the end. Do not resend or summarize it again later.
- **Worktree notes.**
  - `data/` is git-ignored, so a worktree has no `data\snapshots\`: the director runs `skuasim test scenarios` after
    the merge.
  - Core tests fall back to the Collector's live `gamedata.json`, so assert on behavior, not on absolute numbers.
  - A new worktree may start from an old commit: first `git reset --hard <working branch>` (the director names it) and
    say the base in the report.
  - Real packet samples are in `%APPDATA%\VibeSkua\SkuaSim\packet_schemas.json` (read only; filter, it is large).
- **Shared files belong to the director:** PLAN.md, CONTEXT.md, the Collector version, the dist zip and anything in
  the user's Skua/VibeSkua folders. Developers propose changes to them in the report.
- **Stay in your task.** Note an unrelated problem in the report and don't fix it on the side.
- Code, comments, docs and test output are in English. Reports to the director are in Portuguese, because the user
  reads them.

## Stage report format

```
## <agent> — stage <n>: <task title>
**Feito:** what changed and where (files, classes, methods), and why this way.
**Fontes:** the source behind each mechanic or number (file/key, URL, user statement) and its confidence:
packet > official Design Notes > wiki > community guide > user statement.
**Determinismo/privacidade:** how each was checked.
**Alternativas descartadas:** what else was considered and why it lost.
**Testes:** commands run, results, number of attempts if something failed.
**Riscos:** what could break, invariants touched (determinism, privacy, schema, data tiers).
**Para os outros devs:** points another developer should check or that affect their area.
**Descobertas para o usuário:** new or surprising findings (or "nenhuma").
**Dúvidas para o diretor:** open decisions.
**Branch/commit:** worktree branch and last local commit.
```
