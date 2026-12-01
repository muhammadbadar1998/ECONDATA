# Plan: Harden coverage exclusions and remove duplicated defaults

## Goal

Replace line-number coverage exclusions with stable, test-backed guards, purge stale
exclusion entries, and centralize duplicated numeric defaults so the 100% coverage gate and
configuration defaults cannot silently drift.

## Tier

**T2** — cross-cutting cleanup touching scripts, Core, CLI, Web, and tests.

Escalation trigger: if removing line exclusions reveals many genuinely unreachable branches
that need broad new seams, stop and split those sites into a follow-up. Do **not** re-add
line numbers or lower the coverage contract.

## Findings (evidence)

- `scripts/coverage-exclusions.txt` has **9 `path:line-line` entries**. Several are already
  misaligned:
  - `PipelineRunner.cs:237-241` now points at normal aggregate code, not a defensive catch;
  - `PipelineRunner.cs:382-384` is past EOF (the file has 349 lines);
  - `JobService.cs:107-108` and `196-198` no longer point at the defensive paths they were
    meant to exclude.
  The gate can therefore hide ordinary uncovered code, not just unreachable fallbacks.
- Three whole-file exclusions are stale:
  `src/EconData.Core/Analytics/AnalyticsDtos.cs`,
  `src/EconData.Core/Analytics/ChatResponse.cs`, and
  `src/EconData.Web/Services/ChatDtos.cs` do not exist.
- `src/EconData.Core/Chat/ChatDto.cs` is excluded as "logic-free", but now contains
  `ChatToolCallDto.FromRecord` logic. That mapping is outside the coverage gate today.
- Duplicated defaults:
  - `AppConfig` repeats each numeric/string default in the property initializer and again
    in `FromConfiguration` (`60`, `32`, `120`, `0.2`, `8`, `5`, `12000`, `1024`, `INFO`).
  - `RagAnswerer` and `Vectorizer` repeat `8`, `12000`, and `5`.
  - `AnalyticsService` repeats `1000` four times, plus `100` and `50`.
  - `ChatOrchestrator` uses bare `10`, `20`, `10`, `100` for tool/history/rank limits.

## Decisions

| Decision | Choice |
| :--- | :--- |
| Exclusion syntax | `scripts/coverage-exclusions.txt` supports only whole-file globs or literal paths. No `path:line`. |
| Defensive branches | Prefer tests or a constructor seam. `[ExcludeFromCodeCoverage]` is allowed only when a process-level behavior cannot be raised in-process. |
| Attribute policy | Every attribute must have `// coverage-exclusion: <reason>` on the preceding line. |
| Fast guard | `CoveragePolicyTests` enforces no line ranges, existing literal paths, and justified attributes. `coverage.py` hard-rejects line syntax. |
| Intentional counts | Catalog snapshot counts (`46`, `218`, `261`, `95`) and doc claims stay as intentional drift detectors. |
| Behavior | No user-facing behavior change; only error paths become testable and limits/defaults gain names. |

## Deliverables

1. **Coverage policy guard.**
   Add `tests/EconData.Tests/CoveragePolicyTests.cs`; remove line-range support from
   `scripts/coverage.py` and make it fail with a clear message if one appears.
   *Done when:* the test fails on the current file (red), passes after cleanup, and a seeded
   `path:line` makes `coverage.py` exit 2.

2. **Remove every line-number exclusion.**
   | Site | Approach | Test |
   | :--- | :--- | :--- |
   | `DiagnosticsService` schema catch | Add optional `verifySchema` seam; the corrupt-DB test covers `Verify=false`, and a throwing verifier covers the catch | `DiagnosticsServiceTests.CorruptDatabase_IsSchemaBlocker`, `SchemaVerifierFailure_IsBlocker` |
   | `DiagnosticsService` vector catch | Already reachable via `BlocksWhenVectorExtensionCannotLoad` (invalid `.so`); delete the exclusion | existing test |
   | `PipelineRunner` metric catch | Delete the stale range; `FailingSource` already exercises the real catch | existing `PipelineRunnerTests` |
   | `PipelineRunner` aggregate catch | Delete the past-EOF range; `ThrowingAggregator` already exercises the real catch | existing `PipelineRunnerTests` |
   | `SupportCommands` usage default arm | Move command descriptions into `CliCommands.Descriptions` and iterate that list; no unreachable `_ =>` arm | new `CliCommandsTests` + existing usage test |
   | `JobService` locked cancellation branch | Delete the stale range; `ExecutorThatIgnoresCancellation...` covers it | existing `JobServiceTests` |
   | `JobService.StopAsync` | Delete the stale range; `StopAsync_CancelsAndAwaitsBlockingJob` covers it | existing test |
   | `PipelineJobExecutor` schema catch | Add optional `Func<(bool Ok, string Message)>? verifySchema`; test a verifier that throws | new `PipelineJobExecutorTests` case |
   | `DashboardLayoutStore` backup catch | Add optional `Action<string, string>? moveFile`; test a throwing move | new `DashboardLayoutStoreTests` case |
   | `Program` SIGINT body | Extract `AttachCancelHandler(CancellationTokenSource)` and mark it `[ExcludeFromCodeCoverage]` with a justification comment; keep the tested cancellation path | attribute + existing `CliProgramTests` |

   *Done when:* the exclusion file has no `:` line entries and `verify.sh --enforce-coverage`
   is green with 100% lines/branches.

3. **Purge stale whole-file entries and close the logic hole.**
   - Remove the nonexistent `ChatResponse.cs` and `ChatDtos.cs` entries.
   - Move `ChatToolCallDto.FromRecord` to `ChatToolCallMapper.FromRecord` in a new
     `src/EconData.Core/Chat/ChatToolCallMapper.cs`; update `ChatAnswerService`.
   - Keep `ChatDto.cs` excluded only while it is truly logic-free.
   *Done when:* every literal exclusion path exists and `ChatDto.cs` has no methods.

4. **Centralize duplicated defaults and limits.**
   - `AppConfig`: add constants (`DefaultOllamaTimeoutSeconds`, `DefaultOllamaEmbeddingBatchSize`,
     `DefaultLlmTimeoutSeconds`, `DefaultLlmTemperature`, `DefaultRagTopK`,
     `DefaultRagRecentPoints`, `DefaultRagContextMaxChars`, `DefaultLlmMaxTokens`,
     `DefaultLogLevel`) and use them in both the properties and `FromConfiguration`.
   - `RagAnswerer` / `Vectorizer`: reference the `AppConfig` constants instead of `8`,
     `12000`, and `5`.
   - New `AnalyticsLimits` (`MaxRows = 1000`, `MaxRankingRows = 100`, `MaxPeriods = 50`) used
     by `AnalyticsService` and `DashboardWidgetFactory`.
   - New `ChatLimits` (`MaxToolIterations = 3`, `ObjectiveHistoryMessages = 10`,
     `LatestSnapshotRows = 20`, `DefaultRankLimit = 10`, `MaxRankLimit = 100`) used by
     `ChatOrchestrator`.
   - `SqliteConnectionFactory`: one `BusyTimeoutMs = 5000` constant used by both pragma lists.
   - `AppConfigTests`: add a property-vs-`FromConfiguration` parity test covering every
     numeric/string default.
   *Done when:* the parity test passes, and changing one duplicated default in isolation
   fails a test.

5. **Docs, trackers, and PR.**
   Update `docs/DEV_GUIDE.md` (coverage policy), `docs/CI.md` (no line exclusions),
   `CHANGELOG.md`, and append `.kilo/work/PROGRESS.md` / `ISSUES.md`.
   Commit on the session branch and open a Draft PR.

## Target files

| Path | Change |
| :--- | :--- |
| `scripts/coverage.py` | Reject line syntax; remove line-exclusion application |
| `scripts/coverage-exclusions.txt` | Remove 9 line ranges and 2 stale paths; document whole-file-only policy |
| `tests/EconData.Tests/CoveragePolicyTests.cs` | **New.** No line ranges, literal paths exist, attributes justified |
| `src/EconData.Core/Diagnostics/DiagnosticsService.cs` | `verifySchema` seam; named probe-timeout default |
| `tests/EconData.Tests/DiagnosticsServiceTests.cs` | Corrupt-DB schema blocker |
| `src/EconData.Cli/CliCommands.cs` | `Descriptions` list; derive `All` |
| `src/EconData.Cli/Commands/SupportCommands.cs` | Iterate `Descriptions`; remove unreachable default |
| `tests/EconData.Tests/CliCommandsTests.cs` | **New.** Descriptions/all consistency |
| `src/EconData.Web/Services/PipelineJobExecutor.cs` | Optional `verifySchema` seam |
| `tests/EconData.Web.Tests/PipelineJobExecutorTests.cs` | Throwing-verifier case |
| `src/EconData.Web/Services/DashboardLayoutStore.cs` | Optional `moveFile` seam |
| `tests/EconData.Web.Tests/DashboardLayoutStoreTests.cs` | Backup-move failure case |
| `src/EconData.Cli/Program.cs` | Extract justified `[ExcludeFromCodeCoverage]` SIGINT handler |
| `src/EconData.Core/Chat/ChatToolCallMapper.cs` | **New.** DTO mapping moved out of the excluded DTO file |
| `src/EconData.Core/Chat/ChatDto.cs` | Remove mapping logic; stays logic-free |
| `src/EconData.Web/Services/ChatAnswerService.cs` | Call `ChatToolCallMapper` |
| `tests/EconData.Tests/ChatToolCallTests.cs` | Mapper/status/null coverage |
| `src/EconData.Core/Configuration/AppConfig.cs` | Default constants used twice |
| `src/EconData.Core/Rag/RagAnswerer.cs` | Reference AppConfig defaults |
| `src/EconData.Core/Catalog/Vectorizer.cs` | Reference `DefaultRagRecentPoints` |
| `src/EconData.Core/Analytics/AnalyticsLimits.cs` | **New.** Limit constants |
| `src/EconData.Core/Analytics/AnalyticsService.cs` | Use `AnalyticsLimits` |
| `src/EconData.Web/Services/DashboardWidgetFactory.cs` | Use `AnalyticsLimits.MaxPeriods` |
| `src/EconData.Core/Chat/ChatLimits.cs` | **New.** Chat limit constants |
| `src/EconData.Core/Chat/ChatOrchestrator.cs` | Use `ChatLimits` |
| `src/EconData.Core/Data/SqliteConnectionFactory.cs` | Single busy-timeout constant |
| `tests/EconData.Tests/AppConfigTests.cs` | Defaults parity test |
| `docs/DEV_GUIDE.md`, `docs/CI.md`, `CHANGELOG.md`, `.kilo/work/*` | Policy and verification record |

## Test-first sequence

1. Add `CoveragePolicyTests`; confirm it fails on the current exclusion file (line ranges and
   stale paths).
2. Add the seam tests (`PipelineJobExecutor`, `DashboardLayoutStore`, corrupt-DB
   `DiagnosticsService`) before the seams exist; confirm compile/assert red.
3. Add `AppConfig` parity, `CliCommands` descriptions, and mapper tests.
4. Implement the seams/refactors, delete the line exclusions, then run coverage. For any
   newly exposed uncovered line, add a test or a justified attribute. Do not restore a line
   range.
5. Mutation proofs:
   - seed `src/EconData.Core/Chat/ChatOrchestrator.cs:1` into a temp exclusions file →
     `coverage.py` exits 2; restore;
   - remove the `// coverage-exclusion:` comment → `CoveragePolicyTests` fails; restore;
   - ignore the injected `verifySchema`/`moveFile` seam → its test fails; restore;
   - change one `FromConfiguration` default → parity test fails; restore.

## UAT

```bash
dotnet build EconData.slnx
dotnet test EconData.slnx --filter "FullyQualifiedName~CoveragePolicy|FullyQualifiedName~DiagnosticsService|FullyQualifiedName~PipelineJobExecutor|FullyQualifiedName~DashboardLayoutStore|FullyQualifiedName~AppConfig|FullyQualifiedName~ChatToolCall|FullyQualifiedName~CliProgramTests|FullyQualifiedName~CliCommands"
bash scripts/verify.sh --enforce-coverage
dotnet format EconData.slnx --verify-no-changes
```

No browser test is needed: no page markup, endpoint contract, or user-visible behavior
changes. No schema/data-path change, so `check-db` is not required.

## Verification ledger

| Deliverable | Command | Expected | Observed |
| :--- | :--- | :--- | :--- |
| 1 Policy guard red | `dotnet test --filter FullyQualifiedName~CoveragePolicy` before cleanup | fails on current line ranges/stale paths | failed: 9 line ranges + 3 stale paths |
| 1 Policy guard green | same after cleanup | passes | 3 passed |
| 1 Line syntax rejected | temp exclusions file with `path:1`; `python3 scripts/coverage.py --exclusions <tmp> --reports <dir>` | exit 2 with a clear message | exit 2, actionable message |
| 2 Seams | targeted `PipelineJobExecutor` / `DashboardLayoutStore` / `DiagnosticsService` tests | new failure-path tests pass | 87 Core + 38 Web targeted tests passed |
| 2 No line ranges | `grep -nE '\.cs:[0-9]' scripts/coverage-exclusions.txt` | no matches | no matches |
| 3 Literal paths | `CoveragePolicyTests` | all literal exclusions exist | pass |
| 3 ChatDto logic | `grep -n 'FromRecord' src/EconData.Core/Chat/ChatDto.cs` | no matches; mapper test passes | no match; mapper tests pass |
| 4 Defaults parity | `dotnet test --filter FullyQualifiedName~AppConfig` | parity test passes | pass |
| 4 Limits | `grep -R "Math.Clamp(.*1000\|ChatLimits\|AnalyticsLimits" src` | constants used; no bare duplicates | constants applied |
| Mutation: attribute | remove justification comment, run `CoveragePolicyTests` | fails; restore green | failed `Program.cs:29`; restored |
| Mutation: default | change one `FromConfiguration` default | parity test fails; restore | `Expected 60 / Actual 61`; restored |
| Mutation: seams | bypass `_verifySchema` / `_moveFile` | their tests fail; restore | both failed; restored |
| Build | `dotnet build EconData.slnx` | 0 warnings / 0 errors | 0 warnings, 0 errors |
| Full gate | `bash scripts/verify.sh --enforce-coverage` | 100% lines/branches, `verify: ok` | 476 Core + 209 Web; Core 5451/5451, Cli 390/390, Web 1200/1200; `verify: ok` |
| Format | `dotnet format EconData.slnx --verify-no-changes` | exit 0 | clean (in `verify.sh`) |
| Tree | `git status --short` | clean after commit | clean after `28c8da3` |

## Definition of Done

- [x] No `path:line` entries remain in `scripts/coverage-exclusions.txt`.
- [x] Every literal exclusion path exists; `ChatDto.cs` is logic-free again.
- [x] Every formerly excluded branch is covered by a test, or is the single justified SIGINT
      handler with a `[ExcludeFromCodeCoverage]` reason.
- [x] `CoveragePolicyTests` fails on a seeded line range, stale path, and unjustified
      attribute; passes on the repo.
- [x] `coverage.py` rejects line syntax with a clear error.
- [x] `AppConfig` defaults are defined once; property and `FromConfiguration` parity is tested.
- [x] `AnalyticsLimits` / `ChatLimits` replace repeated literals; behavior is unchanged.
- [x] Build, full test suite, coverage, and format are green.
- [x] Docs/CHANGELOG/trackers updated; Draft PR opened.

Completed 2026-12-01. Commit `28c8da3`; Draft PR
https://github.com/muhammadbadar1998/ECONDATA/pull/32. CI on `28c8da3`: build & test
(coverage), verification ledger, browser tests, perf report, GitGuardian all pass.

## Out of scope

- Intentional catalog/test snapshot counts (`46` metrics, `218` entities, `261` aliases,
  `95` memberships) and documentation count claims.
- A full numeric audit of every UI/page literal or every retry/backoff/batch/chunk constant
  that is already named.
- Changing the coverage contract (100% line; ≥90% branch) or adding per-method thresholds.
- Replacing `SqliteConnectionFactory` with an interface or refactoring retry policies.
- User-facing chat/analytics behavior changes.

## Open questions

None blocking. Defaults:

- Keep generated/vendor/DTO whole-file exclusions; validate literal paths instead of
  banning them.
- Allow exactly one `[ExcludeFromCodeCoverage]` (the SIGINT hook). If coverlet still reports
  it, fall back to a small injected cancellation-handler seam rather than reintroducing a
  line exclusion.
- Keep the policy guard in both places with different jobs: `CoveragePolicyTests` is the
  fast, portable check; `coverage.py` hard-fails unsupported line syntax.
