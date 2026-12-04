# Kilo Workflow: Execution Loop, Model Selection, and Persistent State

Project-level behavior management for EconData. This file governs **how** work is done;
`AGENTS.md` governs **what** the codebase is and which commands to run. When they conflict,
`AGENTS.md` wins on repository facts (layout, commands, conventions) and this file wins on
process.

## Chat & Visibility Discipline

- Execute silently: do not narrate individual file reads, grep searches, or routine shell commands in chat.
- Surface only: (1) the Step 0 plan when approval is required, (2) blockers or open questions, and (3) the final verification ledger and Draft PR link.

## Tiered Model Orchestration

Match model capability to task complexity. Do not override the user's selected session/global model unless configured in `kilo.jsonc` or escalating to T3 reasoning.

| Tier | Task types | Model guidance | Cost discipline |
|---|---|---|---|
| T1 — Mechanical | Scaffolding, boilerplate, docs, `CHANGELOG.md` text, renaming, formatting, test fixtures, mechanical edits across many files | Active session/global model (or `small_model` if configured in `kilo.jsonc`) | Fast-path: skip `.kilo/work/` ceremony and execute directly after classifying. |
| T2 — Standard | Feature implementation to an approved plan, test writing, HTMX page/fragment wiring, `config/metrics.json` entries, small refactors, bug fixes with a known cause | Active session/global model (default) | Escalate to T3 on the second failed attempt at the same problem. |
| T3 — Deep | Hard reasoning: schema design, SQLite/`sqlite-vec` integration, data-access race conditions, job/HTMX concurrency, root-causing failures with no reproduction, cross-project architecture | `kilo/deepseek/deepseek-v4.1-flash` (`variant: high`) or active reasoning model | Use deliberately and briefly; hand results back to T2 for execution. |

Rules:

- **Classify before starting.** State the tier at the top of the plan (Step 0). If unsure,
  start T2; the first failed verification escalates one tier.
- **T3 is for decisions, T2/T1 is for typing.** Use T3 to produce a design, a diagnosis, or a
  diff sketch; execute the resulting edits on a cheaper tier. Do not leave long mechanical
  sequences on T3.
- **Never downgrade verification.** A T1 edit is still built, formatted, and tested.
- **Escalation is one-way within a task.** Do not bounce between tiers; go up on evidence
  (failed builds, failing tests, unresolved repro), not on vibes.
- **Record the tier** in the plan and in the commit/PR summary so the model split is auditable.

### Agent routing

Subagents inherit the active session model unless overridden in `kilo.jsonc` under `"agent"` (`explore`, `code`, `debug`). Do not pass hardcoded third-party model strings on `Task` calls unless escalating to T3.

| Agent | Suggested tier | Use for |
|---|---|---|
| `code` (default) | T2 | Normal implementation work. |
| `debug` | T3 | Failing tests, pipeline/idempotency bugs, job lifecycle issues. |
| `explore` | T1 | Read-only searches before planning. |

## Prompt Caching

Keep provider prompt caches warm so long sessions stay cheap and consistent.

- Put stable context first: this file, `AGENTS.md`, the plan. Do not paste large logs or file
  dumps ahead of them.
- Reference files and symbols by path instead of re-pasting their contents; re-read via tools
  only what changed.
- Keep the working documents (`PLAN.md`, `PROGRESS.md`, `ISSUES.md`, `OPTIMIZATIONS.md`, `SIMPLIFICATIONS.md`, `ABSTRACTIONS.md`) short and append
  to the bottom — never delete or rewrite prior entries, as churn at the top of the context invalidates the cache.
- Do not rewrite or reorder previously-sent sections mid-session. Amendment, not rewrite.
- Start a fresh session per phase when the loop changes tier or when the prior conversation
  is only background; the working documents carry the state instead of the transcript.

## Plan Requirements (T2 / T3 Tasks)

Every T2 or T3 plan MUST include, before it is considered approved:

- **Deliverables** — numbered list, each with a "done when" criterion.
- **Target files** — table of `path` -> change.
- **Definition of Done** — checklist of verifiable outcomes (build/test/format/UAT).
- **UAT** — executable commands and the UI states to check.
- **Tier** — T1/T2/T3 plus the escalation trigger.
- **Verification ledger** — table of `Deliverable | Command | Expected | Observed`. Rows may
  start as `TODO`; every row must hold observed output before the plan is complete.
- **Out of scope** — what is deliberately not being built.
- **Open questions** — decisions needed, with a recommended default each.

## Persistent Working Documents (Multi-Step T2 / T3 Tasks)

Six append-only files are the compact source of truth for multi-step or multi-session work. All live in
`.kilo/work/` and are committed with the repo, as are phase plans in `.kilo/plans/`. (Skip
`.kilo/work/` updates on single-shot T1 mechanical edits.)

| File | Purpose | Updated |
|---|---|---|
| `.kilo/work/PLAN.md` | Active plan: requirements, architecture, tests, UAT criteria, tier | Step 0; amended by appending when scope is approved |
| `.kilo/work/PROGRESS.md` | Execution progress: phase, checklist, current step, next action | Phase boundaries and blockers |
| `.kilo/work/ISSUES.md` | Issue tracker: blockers, discovered bugs, follow-ups, broken links | Whenever an issue appears or closes |
| `.kilo/work/OPTIMIZATIONS.md` | Performance, query/token savings, memory/latency wins & candidates | Phase 3 (Shrink) or whenever a bottleneck is spotted |
| `.kilo/work/SIMPLIFICATIONS.md` | Dead code removed, flattened flows, unnecessary helpers to cut | Phase 3 (Shrink) or during refactoring |
| `.kilo/work/ABSTRACTIONS.md` | Reusable interfaces, shared contracts, boundaries extracted or proposed | Step 0 (Plan) and Phase 3 (Shrink) |

Rules:

- **Strictly append-only.** Never delete, truncate, or overwrite existing entries in any `.kilo/work/*.md` file. When closing, resolving, or superseding an item, append a new dated bullet referencing it (e.g., `- [YYYY-MM-DD] [DONE] ...`) rather than removing prior text.
- **Enforced by the append-only plugin.** `.kilo/plugin/append-only-work.ts` auto-loads; it blocks `write` over an existing `.kilo/work/*.md` and destructive shell edits (`rm`, `mv`, `sed -i`, redirection) against that directory. Use `edit` with the existing text kept as `oldString`; record corrections as a new dated bullet.
- **Resume from the docs, not the repo.** New session: read `PROGRESS.md`, then `ISSUES.md`,
  then only the files named as the current step's targets.
- **Checkpoint before major edits.** Record the active phase and target files in `PROGRESS.md` before starting implementation so an interrupted session can resume cleanly.
- **Be terse.** Bullet points, file paths, decisions, commit SHAs. No narration, no diffs.
- **Archive on completion.** When a plan ships, append its completion summary to the bottom of `PLAN.md`
  under `## Done` and append a reset marker to `PROGRESS.md` for the next task.
- One active plan per worktree. Parallel work uses separate worktrees, each with its own
  `.kilo/work/`.

## The Six-Phase Loop

T2 and T3 changes run all six phases in order (T1 mechanical edits run Phases 1 -> 2 -> 4 -> 5).

### 0. Plan

- Classify tier (T1/T2/T3) and name the escalation trigger.
- For T1 mechanical edits, state a 3-bullet summary and proceed directly to Phase 1.
- For T2/T3 work, write requirements, architecture, test strategy, and UAT criteria into `.kilo/work/PLAN.md`.
- Keep scope minimal; state what is explicitly out of scope.
- Check the invariants in `AGENTS.md` -> Conventions that the change can violate (idempotent
  upserts, chunked writes, typed dates, declarative unit normalization, 768-dim cosine).
- **Pause for explicit approval on T2/T3 plans.** Do not write production code before the user approves the plan.

### 1. Test first

- Write unit/integration tests **and** UAT assertions before implementation. Express UAT as
  executable checks where possible (`check-db` against a scratch `--db-path`, `curl` against
  the Web API) and as a written checklist otherwise.
- Tests must exercise real implementation — hermetic temp SQLite via `t.TempDir()`,
  `testdata/fixture.sql`/goldens, in-package fakes, and real embedded `sqlite-vec` for
  vector paths. Set `OUTPUT_DIR`/`ECONDATA_LAKE_DIR`/`ECONDATA_LOG_DIR` to temp locations
  so nothing is written under repo `output/` or `logs/`.
- Confirm the new tests fail for the right reason, and record that in `PROGRESS.md` (for T2/T3).

### 2. Implement

- Write the minimum production code needed to make the tests pass.
- Add metrics as `config/metrics.json` entries before considering extractor changes.
- Follow the `AGENTS.md` Style Guide: `record` data models, plain `static` methods, readable named LINQ stages, clear names, no `else` after return, no empty `catch`, no nullable suppression, `const` and expression-bodied members, `IReadOnly*` in public signatures, `CancellationToken` through every async path.

### 3. Shrink

- Re-read the full diff and reduce complexity and footprint: delete dead code, collapse
  unnecessary helpers, drop speculative options, and remove duplicated logic while keeping identifiers and pipeline stages clear and readable.
- Append any non-trivial simplifications, performance wins, or reusable boundaries discovered during shrinking to `.kilo/work/SIMPLIFICATIONS.md`, `OPTIMIZATIONS.md`, or `ABSTRACTIONS.md`.
- Re-run tests after shrinking; behavior must not change.

### 4. Verify

- Run the smallest relevant checks from the `AGENTS.md` quality table for every touched
  project (`bash scripts/verify-go.sh`, targeted `go test`, `gofmt`, and `check-db` for
  schema/data-path changes).
- Apply the `AGENTS.md` **Verification Protocol** tiers: Tier 1 mutation-proof for new tests
  that assert an absence (dry-run, no-op), Tier 2 end-to-end for any changed CLI/API/file
  behavior, Tier 3 for any documentation claim.
- Fix the **root cause** of every failure. Do not weaken tests, suppress warnings, skip
  checks, or add exclusions to get green.
- Iterate until everything is green; record the exact commands and results in the plan's
  verification ledger and in `PROGRESS.md`. If a check cannot run here (no SDK, no Ollama),
  say so explicitly and mark it un-runnable.

### 5. Commit & Draft PR

- Conventional commit and PR title: `type(scope): summary` (types: `feat`, `fix`, `docs`, `chore`,
  `refactor`, `test`; scopes `core`, `cli`, `web`, `tests`, `config`, `sql`, `docs`).
- Update `CHANGELOG.md` for user-facing changes.
- `main` is merge-only. Work on a `type/slug` branch, push origin, and open a **Draft PR**
  via `gh pr create --draft` so diffs and verification output can be reviewed in Rider
  before merging. Never commit or push directly to `main`; the only exception is an
  explicit user instruction to push that specific change to `main`.
- The PR body must include the verification ledger rows (commands + observed output),
  the coverage result, and any un-runnable checks.
- CI runs on every PR as three required checks — `build & test (coverage)`,
  `verification ledger`, and `browser tests (playwright)` — and `main` is protected until
  all three are green. Confirm with `gh pr checks <n>` before calling the Draft PR ready
  for review; details and the branch-protection command are in `docs/CI.md`.
- Append final summary in `.kilo/work/PROGRESS.md` (and `ISSUES.md` / `OPTIMIZATIONS.md` / `SIMPLIFICATIONS.md` / `ABSTRACTIONS.md` if applicable): what changed, UAT results, tier used, commit SHA, and Draft PR URL.
- Report back
