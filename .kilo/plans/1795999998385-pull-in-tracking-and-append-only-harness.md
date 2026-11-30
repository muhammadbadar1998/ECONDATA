# Plan — Pull in tracking docs and the append-only harness

**Status:** implementation-ready.
**Tier:** T1 (mechanical tooling/docs). Escalate to T2 only if the `.kilo/WORKFLOW.md` union or the plugin policy needs a behavioral redesign.
**Baseline:** local `main` @ `72b5e52` (4 merges behind); `origin/main` @ `1f9ff6a` (PRs #6, #7, #9, #10 merged). No open PRs or GitHub issues.

## Goal

Land the user's local additions on a branch based on `origin/main`, preserving upstream changes:

- `.kilo/plugin/append-only-work.ts` — auto-discovered append-only enforcement plugin.
- `.kilo/work/ABSTRACTIONS.md`, `SIMPLIFICATIONS.md`, `OPTIMIZATIONS.md` — new tracking files.
- `.kilo/WORKFLOW.md` — six-document/append-only rules, merged with upstream's test-hermeticity and CI-check additions.
- `kilo.jsonc` — plan-agent permissions and `.kilo/plugin/**` edit approval.
- Populate the three tracking files with the open items already recorded on `origin/main` and the still-relevant accepted gaps, using the exact content below.
- Keep the stale untracked draft plan out of the repo; `origin/main` already has the completed version.

## Decisions

1. One `chore/...` branch and one Draft PR; never commit or push to `main`.
2. Branch from local `main` with the local files committed, then rebase onto `origin/main`. Do **not** use `git stash` or a worktree.
3. Work documents stay append-only: use `edit` with the existing text preserved; never `write` over an existing `.kilo/work/*.md`.
4. The plugin needs no `kilo.jsonc` registration. Kilo auto-loads `.kilo/plugin/*.{ts,js}`; the `{ id, server }` + `tool.execute.before` shape is documented and valid.
5. Populate the trackers only with items already recorded on `origin/main` or in the pre-sync accepted gaps; invent nothing. Use the exact blocks in "Tracker content to append".
6. No source, test, or `scripts/` changes.

## Current-state evidence

| Fact | Evidence |
|---|---|
| Local changes are exactly the harness/tracking files | `git status --short -uall` → `M .kilo/WORKFLOW.md`, `M kilo.jsonc`, `?? .kilo/plugin/`, `?? .kilo/work/{ABSTRACTIONS,OPTIMIZATIONS,SIMPLIFICATIONS}.md`, `?? .kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md` |
| Upstream did not change `kilo.jsonc` | `git diff HEAD origin/main -- kilo.jsonc` → empty |
| `WORKFLOW.md` needs a union | Upstream adds `tests/Shared`/`TempStore` hermeticity and three required CI checks; local adds the six-doc table and append-only rules |
| The untracked simplify plan is stale | Local copy is the earlier `Draft — awaiting approval` version with TODO ledger rows; `origin/main` has the completed ledger with observed output |
| Open items to record | `origin/main:.kilo/work/ISSUES.md` Open: aggregation perf miss (1.16x vs >=10x) and vector perf not captured; Notes: two bounded `Task.Delay` tests |
| Remaining simplification | `origin/main:.kilo/work/PROGRESS.md` says Phase 6 done "except Web endpoint split"; `src/EconData.Web/Program.cs` still maps every `/api/*` endpoint inline |
| Plugin is valid | Docs: `.kilo/plugin/` auto-registration, default export `{ id, server }`, `tool.execute.before` may mutate args or throw to block |
| Verification tools exist | `bun` → `~/.local/bin/bun`; `kilo` → `/usr/local/bin/kilo` |

## Deliverables

| # | Deliverable | Done when |
|---|---|---|
| 1 | Branch reconciled with upstream | `chore/kilo-tracking-harness` is based on `origin/main`; `git log origin/main..HEAD` contains only the intended commits; no conflict markers |
| 2 | Harness landed | Plugin, `kilo.jsonc`, and the union `WORKFLOW.md` are committed; `.kilo/.gitignore` still ignores only generated package files |
| 3 | Trackers populated | The exact content in "Tracker content to append" is appended to all three files; headers unchanged; every item cites its evidence and next action |
| 4 | Work log updated | `PROGRESS.md` has a new section with what changed, verification, tier, and PR URL; `PLAN.md` gets a short archive entry |
| 5 | Plugin verified | Bun harness exercises the block/allow matrix and prints `plugin policy: ok` |
| 6 | Draft PR green | `gh pr checks <n>` shows the three required checks green; PR body holds the verification ledger |
| 7 | Tree clean | `git status --short` is empty; the stale draft is absent from the repo |

## Target files

| Path | Change |
|---|---|
| `.kilo/plugin/append-only-work.ts` | Add as-is; auto-loaded |
| `.kilo/work/ABSTRACTIONS.md` | Append extracted shared boundaries + proposed Web endpoint split |
| `.kilo/work/OPTIMIZATIONS.md` | Append aggregation perf, vector perf, test polling, and deferred P2-14/15 |
| `.kilo/work/SIMPLIFICATIONS.md` | Append the landed simplification summary + remaining Web endpoint split |
| `.kilo/WORKFLOW.md` | Merge local append-only rules with upstream hermeticity/CI guidance; document plugin enforcement |
| `kilo.jsonc` | Add the plan-agent permissions and `.kilo/plugin/**` edit approval (already in working tree) |
| `.kilo/work/PROGRESS.md` | Append the task summary after `origin/main`'s version is in place |
| `.kilo/work/PLAN.md` | Append a short `Done` entry |
| `.kilo/plans/1795999998385-pull-in-tracking-and-append-only-harness.md` | Add this plan |
| `.kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md` | Do **not** add; move the local stale copy to `/tmp/kilo/superseded/` |

## Ordered tasks

1. **Sync and preserve**
   - `git fetch origin`; confirm `origin/main` is still `1f9ff6a`. If it advanced, re-run the state check and re-baseline.
   - `git switch -c chore/kilo-tracking-harness` (from local `main`, carrying the working changes).
   - Diff the untracked simplify plan against `git show origin/main:.kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md`; confirm only the status/ledger differ.
   - `mkdir -p /tmp/kilo/superseded` and `mv .kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md /tmp/kilo/superseded/` so the rebase can check out the tracked upstream file.

2. **Populate the trackers, then commit the harness baseline**
   - Before the rebase, append the exact blocks from "Tracker content to append" to `OPTIMIZATIONS.md`, `SIMPLIFICATIONS.md`, and `ABSTRACTIONS.md`, using `edit` with the existing header as `oldString`.
   - Add one `WORKFLOW.md` bullet documenting the plugin: `write` over an existing work file and destructive shell edits are blocked; use `edit`; corrections are appended with a dated note.
   - `git add kilo.jsonc .kilo/WORKFLOW.md .kilo/plugin/append-only-work.ts .kilo/work/ABSTRACTIONS.md .kilo/work/SIMPLIFICATIONS.md .kilo/work/OPTIMIZATIONS.md .kilo/plans/1795999998385-pull-in-tracking-and-append-only-harness.md`
   - Commit: `chore(kilo): add append-only tracker harness and seed open items`.

3. **Rebase onto upstream**
   - `git rebase origin/main`.
   - Resolve only `.kilo/WORKFLOW.md`: keep the union of upstream's `tests/Shared`/`TempStore` paragraph and three-CI-checks bullet **and** the local six-doc table, append-only rules, Phase 3 tracking step, and final-summary wording.
   - The tracker files have no upstream counterparts, so they replay unchanged.
   - `git add .kilo/WORKFLOW.md && git rebase --continue`; confirm no other conflicts.

4. **Update the work log after the rebase**
   - Append the `PROGRESS.md` section and the `PLAN.md` archive bullet using the templates in "Tracker content to append"; both are appended to the upstream versions, never rewritten.
   - Optionally append a dated cross-reference to `ISSUES.md` Open items pointing at `OPTIMIZATIONS.md` so the two do not drift.
   - Commit: `docs(kilo): record tracking harness and open items`.
   - Do not re-seed the trackers here; they are already populated and replayed by the rebase.

5. **Verify the plugin and the tree**
   - Run the Bun policy harness below; require `plugin policy: ok`.
   - `git diff --check`; expect no output.
   - Confirm `kilo.jsonc` parses (this session already loaded `.kilo/WORKFLOW.md` through the `instructions` field, proving the file parsed; a fresh `kilo` startup with `--print-logs --log-level DEBUG` is optional).
   - No production code changed, so a local `dotnet` run is optional. CI runs the full suite; do not report green before `gh pr checks` passes. If `bash scripts/verify.sh --enforce-coverage` is run, record its output.

6. **Push and open the Draft PR**
   - `git push -u origin chore/kilo-tracking-harness`.
   - `gh pr create --draft --title "chore(kilo): pull in tracking docs and append-only harness"` with the ledger rows, tier, and any un-runnable checks.
   - Poll `gh pr checks`; append the CI result and PR URL to `PROGRESS.md` and push that final docs commit.
   - Leave the PR in Draft for user review; do not merge or mark ready.

## Tracker content to append

Append these blocks verbatim with `edit`; keep each file's existing heading as `oldString`.
Do not replace existing text.

### `.kilo/work/OPTIMIZATIONS.md`

```markdown

## Open (from the simplify program, 2026-11-30)

- **Aggregation query still under target.** The shared `AggregationSql` CTE measured
  22.1 ms -> 19.0 ms median (1.16x) on a 200-member/24k-row SQLite fixture; the target
  was >=10x, and 400 members/48k rows was parity/slower. Correctness and SQLite/DuckDB
  parity are covered. Next: test a composite `(metric_id, entity_id)` index and/or tune
  the CTE before claiming a speed win. Evidence: `.kilo/work/ISSUES.md`; simplify-plan
  ledger Phase 1.
- **Vector coverage perf unmeasured.** Phase 5 deleted the full-materialisation path
  before capturing a before/after, so no 5x claim is made. `CoverageReader` now streams
  one series at a time. Next: measure the 1M-observation document build before/after and
  record memory.
- **Test polling windows.** `JobApiTests.WaitForTerminalAsync` and
  `GoldConnectionPoolTests.BoundsConcurrency` still use bounded `Task.Delay` polling
  because no in-process completion signal exists. Next: introduce a gate/seam and remove
  the delays.

## Deferred candidates

- **P2-15 tree-shaken ECharts.** The vendored full bundle is lazy-loaded on Builder only;
  a tree-shaken build needs a JS toolchain, which the UI-performance envelope excludes.
- **P2-14 chat token streaming.** Chat remains request/response; SSE needs an LLM contract
  plus a running Ollama in CI. Deferred as optional.
```

### `.kilo/work/SIMPLIFICATIONS.md`

```markdown

## Landed (simplify program, 2026-11-29/30)

- One persistence kernel: `BulkUpsert` + dialects replaced three upsert copies;
  `RegistryRows` + `CodeMap` replaced duplicated registry seeding and per-metric id maps.
- One derived aggregation: `AggregationSql` replaced the SQLite N+1 path; SQLite and gold
  share the CTE.
- One analytics query layer: `AnalyticsQueries.LatestSeries` replaced the duplicated
  latest CTE; `GetSeriesForEntities` is one query.
- One coverage reader: `CoverageReader` replaced the SQLite/gold copies and full-table
  materialisation.
- SQLite schema views are defined once; the v2 migration replaced vocabulary CHECK
  rebuilds.
- Page self-HTTP and `LoopbackPolicy` are deleted; Runner/Builder/Chat call services
  directly.
- CLI handlers live under `src/EconData.Cli/Commands/`; `Program.cs` is dispatch-only.

## Remaining

- **Web endpoint split (Phase 6.4 remainder).** Every `/api/*` map remains inline in
  `src/EconData.Web/Program.cs`. Next: move endpoint groups to
  `src/EconData.Web/Endpoints/*` behind one registration call; keep JSON shapes and tests
  unchanged.
```

### `.kilo/work/ABSTRACTIONS.md`

```markdown

## Extracted (keep these boundaries)

- `Data/BulkUpsert` + dialect (SQLite named parameters, DuckDB positional).
- `Data/RegistryRows` + `Data/CodeMap` (shared seed-row builders and code->id cache).
- `Aggregation/AggregationSql` (one derived-aggregation CTE for both stores).
- `Analytics/AnalyticsQueries.LatestSeries` (one latest-per-series CTE).
- `Catalog/CoverageReader` (one typed coverage query for both stores).
- `Configuration/AppPaths` + Web composition (one path/DI root; one `GoldTier`).
- `Cli/PipelineSelection` + `Cli/PipelineStatus` (shared selection/status semantics).
- `WebDataClient` + `ChatAnswerService` (direct page services; stable API endpoints).

## Proposed

- `src/EconData.Web/Endpoints/*`: group `/api/*` mappings into registration modules used
  by `Program.cs`; share the `StoreAvailable` predicate and
  `EndpointResults.DatabaseUnavailable` instead of repeating the guard per endpoint.
```

### `.kilo/work/PROGRESS.md`

```markdown

## Kilo tracking + append-only harness (2026-11-30)

Plan: `.kilo/plans/1795999998385-pull-in-tracking-and-append-only-harness.md`. Tier: T1.

Done:
- Landed `.kilo/plugin/append-only-work.ts` (auto-discovered), `kilo.jsonc` plan-mode
  permissions, the six-document `.kilo/WORKFLOW.md` union, and the three tracker files.
- Populated `OPTIMIZATIONS.md` (aggregation/vector perf, test polling, deferred P2-14/15),
  `SIMPLIFICATIONS.md` (landed kernel/analytics/coverage/schema/page-loopback work;
  remaining Web endpoint split), and `ABSTRACTIONS.md` (extracted boundaries; proposed
  endpoint modules).

Observed:
- Bun policy harness -> `plugin policy: ok`.
- `git diff --check` -> clean; `git status --short` -> clean.
- CI: build & test, verification ledger, and browser tests green (`<CI-run-URLs>`).
- PR: `<PR-URL>`.

Next: review/merge the Draft PR; then pick up the recorded open items in priority order
(aggregation index/CTE, vector timing, Web endpoint split).
```

### `.kilo/work/PLAN.md`

```markdown

## Done (2026-11-30)

- Kilo tracking docs + append-only harness landed (T1). Open perf and simplification
  items recorded in
  `.kilo/work/{OPTIMIZATIONS,SIMPLIFICATIONS,ABSTRACTIONS}.md`.
```

## UAT — plugin policy harness

```bash
PLUGIN="$PWD/.kilo/plugin/append-only-work.ts" \
ROOT=/tmp/kilo/plugin-test \
bun -e '
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";

const root = process.env.ROOT;
fs.rmSync(root, { recursive: true, force: true });
fs.mkdirSync(path.join(root, ".kilo", "work"), { recursive: true });
fs.writeFileSync(path.join(root, ".kilo", "work", "PLAN.md"), "# PLAN\n");

const mod = await import(process.env.PLUGIN);
const hooks = await mod.default.server({ worktree: root });
const before = hooks["tool.execute.before"];
const run = (tool, args) => before({ tool }, { args });
const plan = path.join(root, ".kilo", "work", "PLAN.md");

await assert.rejects(() => run("write", { filePath: plan, content: "x" }), /APPEND-ONLY/);
await assert.doesNotReject(() => run("write", { filePath: path.join(root, ".kilo", "work", "NEW.md"), content: "x" }));
await assert.rejects(() => run("edit", { filePath: plan, oldString: "# PLAN\n", newString: "" }), /APPEND-ONLY/);
await assert.doesNotReject(() => run("edit", { filePath: plan, oldString: "# PLAN\n", newString: "# PLAN\n- new\n" }));
await assert.rejects(() => run("bash", { command: "rm .kilo/work/PLAN.md" }), /APPEND-ONLY/);
await assert.doesNotReject(() => run("bash", { command: "cat .kilo/work/PLAN.md" }));
await assert.doesNotReject(() => run("edit", { filePath: path.join(root, "README.md"), oldString: "a", newString: "b" }));
console.log("plugin policy: ok");
'
```

Expected: `plugin policy: ok`; no exceptions escape other than the expected `APPEND-ONLY` rejections.

## Verification ledger

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| Upstream base | `git log -1 --oneline origin/main` | `1f9ff6a` (or re-baselined and recorded) | TODO |
| Branch commits | `git log --oneline origin/main..HEAD` | only the harness + tracker commits | TODO |
| Stale draft removed | `test ! -e .kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md && git show origin/main:.kilo/plans/1795989532983-simplify-clean-speed-testing-plan.md >/dev/null` | upstream version present; no untracked duplicate | TODO |
| OPTIMIZATIONS populated | `grep -c "Aggregation query still under target" .kilo/work/OPTIMIZATIONS.md` | `1` | TODO |
| SIMPLIFICATIONS populated | `grep -c "Web endpoint split" .kilo/work/SIMPLIFICATIONS.md` | `1` | TODO |
| ABSTRACTIONS populated | `grep -c "src/EconData.Web/Endpoints" .kilo/work/ABSTRACTIONS.md` | `1` | TODO |
| Work log appended | `grep -c "Kilo tracking + append-only harness" .kilo/work/PROGRESS.md` | `1` | TODO |
| WORKFLOW union | `git diff origin/main -- .kilo/WORKFLOW.md` + `grep -E "tests/Shared\|six required checks\|append-only" .kilo/WORKFLOW.md` | only additive local lines; both upstream and local guidance present | TODO |
| Plugin behavior | Bun UAT above | `plugin policy: ok` | TODO |
| Diff hygiene | `git diff --check` | no output | TODO |
| Config parse | current session loaded `.kilo/WORKFLOW.md` via `kilo.jsonc`; optional `kilo --print-logs --log-level DEBUG` | no config/plugin load error | TODO |
| CI required checks | `gh pr checks <n>` | build & test, verification ledger, browser tests green | TODO |
| Tree clean | `git status --short` | empty | TODO |

## Risks and mitigations

- **Untracked stale plan blocks checkout/rebase.** Diff it against `origin/main` first, move it to `/tmp/kilo/superseded/`, and do not add it back.
- **WORKFLOW conflict.** Resolve as a union; explicitly verify both upstream (hermetic tests, three CI checks) and local (six docs, append-only) text survive.
- **Pre-sync accepted gaps disappear on rebase.** The rebase replaces the local `ISSUES.md` with the upstream version, which drops the "Accepted gaps" section. Capture P2-14/15 and the landed-simplification summary in the tracker blocks **before** the rebase.
- **Plugin blocks its own doc updates.** Use `edit` with `oldString` preserved; to correct an earlier entry, append a dated correction instead of rewriting.
- **`write` on an existing tracker is blocked.** Populate the files with `edit` using their header (`# Optimizations`, etc.) as `oldString`; do not delete and recreate them.
- **No CI coverage for the plugin.** The Bun harness is the gate; if Bun is unavailable, name it un-runnable rather than claiming green (Bun is present here).
- **Plan-mode `bash: deny` may constrain later planning.** Keep the user-authored policy; adjust only if a read-only checks step is actually blocked, and record the decision.
- **Local full suite not run for a `.kilo`-only diff.** CI's three required checks are the full gate; do not claim green before they pass.

## Out of scope

- Fixing the aggregation/vector perf items or the remaining Web endpoint split.
- Copying Sprint 4 document ingestion, the bootstrap-ordering decision, or PCPS unit metadata into the trackers; they do not fit the three categories and stay in their existing docs.
- Any `src/`, `tests/`, `config/`, `sql/`, or `scripts/` edit.
- Rewriting merged plans or existing work-document history.
- Marking the PR ready, merging it, or pushing to `main`.
- `CHANGELOG.md` (developer tooling only).

## Open questions (recommended defaults)

1. **Include deferred P2-14/15 and the landed-simplification summary in the trackers?** Default: yes — they preserve context that upstream's `ISSUES.md` omits.
2. **One PR or two (harness vs docs)?** Default: one `chore(kilo)` Draft PR; both are T1.
3. **Keep `plan.bash = deny`?** Default: keep (user-authored); revisit only if it blocks verification.
4. **Stale draft:** move to `/tmp/kilo/superseded/` and leave out of the repo. Default: yes.

## Definition of Done

- [ ] Branch is based on `origin/main`; no conflict markers; only intended files changed.
- [ ] Plugin + `kilo.jsonc` + union `WORKFLOW.md` committed.
- [ ] All three trackers populated from "Tracker content to append"; headers unchanged; each item cites evidence and a next action.
- [ ] `PROGRESS.md` and `PLAN.md` entries appended, not rewritten.
- [ ] Bun harness prints `plugin policy: ok`.
- [ ] `git diff --check` clean; `git status --short` empty.
- [ ] Draft PR opened with the ledger; three CI checks green; PR URL recorded in `PROGRESS.md`.
