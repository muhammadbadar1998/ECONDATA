# Plan: Chat reports the tool/query used for each answer

## Goal

Make every objective chat answer carry an auditable record of the fixed tool call that
produced it — tool name, validated arguments, status, and row count — and surface that
record on `/chat`, `POST /api/chat`, and the CLI. The CLI `chat` command must move from the
RAG-only `RagAnswerer` path onto `ChatOrchestrator` so it actually uses the documented
tool-first path.

## Tier

**T2** — feature implementation to an approved plan, touching Core, CLI, Web, tests, and
docs.

Escalation trigger: if moving the CLI to `ChatOrchestrator` requires changing orchestration
history/error semantics beyond the thin `IChatAssistant` adapter described below, stop and
escalate that slice to T3.

## Locked decisions

| Decision | Choice |
| :--- | :--- |
| Call record | `{ tool, arguments (JSON object), status ("ok"/"invalid"/"failed"), rows, error }` |
| Recorded calls | Every attempt, including validator rejections and dispatch exceptions; a successful empty result is `ok` with `rows = 0` |
| API compatibility | Additive `ToolCalls` on `ChatResult` / `ChatAnswer` / `ChatResponse`; keep `ToolsUsed` as a derived list of attempted tool names |
| Surfaces | Web `/chat`, `POST /api/chat`, and CLI `chat` |
| Web display | Native `<details>` per assistant turn titled `Query used (N)`, collapsed by default; replaces the current inline `Tools:` line |
| CLI display | Opt-in `--show-tools` plus a REPL `tools` command, parallel to `--show-sources` |
| Row semantics | Number of formatted result rows: series/comparison points, snapshot rows, or listed catalog entries; `null` when the call was invalid or failed |
| SQL | No SQL text is exposed; the tool + arguments are the audit unit |
| Malformed argument JSON | Existing fail-soft behavior stays: parsed as `{}`, then rejected by the validator and recorded as `invalid` |

## Deliverables

1. **Core call record, formatter, and assistant seam.**
   Add `ChatToolCallStatus`, `ChatToolCallRecord`, `ChatToolCallFormatting.FormatArguments`,
   and `IChatAssistant`. `ChatOrchestrator` implements `IChatAssistant`.
   *Done when:* a table-driven test covers object/empty-object/non-object/undefined argument
   formatting, and a fake `IChatAssistant` can drive the REPL.

2. **Orchestrator records every attempt with row counts.**
   Refactor `DispatchAsync` to return a `ToolDispatchResult(Text, Rows, Ok, Error)`; the loop
   converts each attempt into a `ChatToolCallRecord` and retains all records through the
   final `ChatResult`. `ToolsUsed` is derived from `ToolCalls`.
   *Done when:* tests assert `ok`, `invalid`, and `failed` records; exact row counts for
   `get_series`, `get_latest`, `compare_entities`, `rank_entities`, `list_metrics`, and
   `list_entities`; and `rows = 0` for a valid no-data series.

3. **Wire shape.**
   Add `ChatToolCallDto` and `ChatResponse.ToolCalls`; map enum status to lower-case strings
   via the existing intent-string pattern. Extend `ApiJsonContext` for the new nested type.
   *Done when:* a Web test posts an objective question and receives `toolCalls` with
   `tool`, `arguments`, `status`, `rows`, and `error`; a subjective/error response returns an
   empty array.

4. **Web chat page.**
   Add `ToolCalls` to `ChatAnswer` and `TranscriptTurn`; render the collapsible
   `Query used (N)` block below each assistant answer. Remove the inline `Tools:` line.
   *Done when:* the page builds and the existing chat endpoints/tests remain green; the
   rendered block is keyboard-accessible through native `<details>`/`<summary>`.

5. **CLI migration and tool output.**
   Move `chat` to `ChatOrchestrator` through `IChatAssistant`; keep `--k`, `--system`, and
   `--show-sources` behavior. Add `--show-tools`, a `tools` REPL command, and
   `ChatRepl.FormatToolCalls`. Preserve source similarity by carrying `SourceDocuments` on
   `ChatResult`.
   *Done when:* one-shot and REPL tests show `Tools:` with arguments/status/rows; the
   `tools` command reprints the last turn; `--show-sources` still prints similarity; and an
   injected-model CLI test exercises the real dispatch path with `list_metrics`.

6. **Eval rigor.**
   `ChatEvalAssertions` requires an objective answer to contain at least one `ok` tool call;
   eval failure output includes the calls.
   *Done when:* a unit test proves an invalid-only objective answer fails while an `ok` call
   passes.

7. **Docs and trackers.**
   Update `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `CHANGELOG.md`, and the
   `.kilo/work/` progress/issues entries (including closing the CLI RAG-vs-tool-first drift).
   *Done when:* `DocCommandTests` passes with `--show-tools` documented and `CliFlags.All`
   updated.

## Target files

| Path | Change |
| :--- | :--- |
| `src/EconData.Core/Chat/ChatToolCall.cs` | **New.** Status enum, record, `FormatArguments` |
| `src/EconData.Core/Chat/IChatAssistant.cs` | **New.** `Model` + `AnswerAsync` seam |
| `src/EconData.Core/Chat/ChatOrchestrator.cs` | Record attempts, `ToolDispatchResult`, row counts, `ChatResult` fields, `IChatAssistant` |
| `src/EconData.Core/Chat/ChatDto.cs` | `ChatToolCallDto`, `ChatResponse.ToolCalls` |
| `src/EconData.Core/Cli/Chat/ChatCommand.cs` | `ShowTools`; assistant factory + token-only preflight |
| `src/EconData.Core/Cli/Chat/ChatRepl.cs` | `IChatAssistant`, `tools` command, `--show-tools`, tool/source formatting |
| `src/EconData.Cli/Commands/ChatCommands.cs` | Build `AnalyticsService` + `ChatOrchestrator`, pass `ShowTools` |
| `src/EconData.Cli/Commands/SupportCommands.cs` | Allow + mark `show-tools` boolean for `chat` |
| `src/EconData.Cli/CliCommands.cs` | Add `show-tools` to `CliFlags.All` |
| `src/EconData.Web/Services/ChatAnswerService.cs` | Map `ToolCalls`, keep error path empty |
| `src/EconData.Web/Services/ApiJsonContext.cs` | Serialize `ChatToolCallDto` and its list |
| `src/EconData.Web/Program.cs` | Include `ToolCalls` in `ChatResponse` |
| `src/EconData.Web/Services/ChatToolCallPresentation.cs` | **New.** Badge class and row label |
| `src/EconData.Web/Components/Pages/Chat.razor` | `Query used` details block, `ToolCalls` state |
| `tests/EconData.Tests/ChatOrchestratorTests.cs` | Status/row/error assertions; failed-dispatch fixture |
| `tests/EconData.Tests/ChatToolCallTests.cs` | **New.** Record formatting + DTO mapping |
| `tests/EconData.Tests/ChatReplTests.cs` | `IChatAssistant` fakes, `--show-tools`, `tools`, source similarity |
| `tests/EconData.Tests/ChatCommandTests.cs` | New factory/preflight signatures, `ShowTools` |
| `tests/EconData.Tests/CliProgramTests.cs` | Injected-model `chat --show-tools` end-to-end |
| `tests/EconData.Web.Tests/ChatAnswerServiceTests.cs` | Mapping + error-path tool-call assertions |
| `tests/EconData.Web.Tests/ChatEndpointSuccessTests.cs` | Objective tool-call JSON test |
| `tests/EconData.Web.Tests/ChatToolCallPresentationTests.cs` | **New.** Badge/row-label branches |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalAssertions.cs` | Require a successful objective call |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalAssertionsTests.cs` | Update helper + invalid-call test |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalTests.cs` | Include calls in failure output |
| `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `CHANGELOG.md` | User-facing behavior and flags |
| `.kilo/work/PROGRESS.md`, `.kilo/work/ISSUES.md` | Append phase result and CLI drift closure |

## Implementation notes

### Core record

```csharp
public enum ChatToolCallStatus { Ok, Invalid, Failed }

public sealed record ChatToolCallRecord(
    string Tool,
    JsonElement Arguments,
    ChatToolCallStatus Status,
    int? Rows,
    string? Error);

public static string FormatArguments(JsonElement arguments)
{
    if (arguments.ValueKind == JsonValueKind.Undefined) return string.Empty;
    if (arguments.ValueKind != JsonValueKind.Object) return JsonSerializer.Serialize(arguments);
    return string.Join(", ", arguments.EnumerateObject()
        .Select(property => $"{property.Name}={JsonSerializer.Serialize(property.Value)}"));
}
```

`ChatResult` becomes:

```csharp
public sealed record ChatResult(
    string Text,
    ChatIntent Intent,
    IReadOnlyList<string> Sources,
    IReadOnlyList<ChatToolCallRecord> ToolCalls,
    IReadOnlyList<SearchHit>? SourceDocuments = null)
{
    public IReadOnlyList<string> ToolsUsed { get; } =
        ToolCalls.Select(call => call.Tool).ToList();
}
```

`SourceDocuments` preserves CLI source similarity; the subjective path passes the retrieved
`docs`, and `Sources` remains the doc-key list for the Web/API.

### Orchestrator loop

- Change `DispatchAsync` to `internal Task<ToolDispatchResult> DispatchAsync(...)` where
  `ToolDispatchResult(string Text, int Rows, bool Ok, string? Error)`.
- Validation failure → `Status = Invalid`, `Rows = null`, `Error = validation.Error`.
- Dispatch success (even zero rows) → `Status = Ok`, `Rows = result.Rows`, `Error = null`.
- Dispatch exception → `Status = Failed`, `Rows = null`, `Error = ex.Message`.
- Clone `call.Arguments` into the record so the JSON element outlives the message document.
- Keep cancellation rethrown; keep the model-facing tool text unchanged.
- Row source: `points.Count`, snapshot `rows.Count`, or listed item count. `FormatSeries`
  still returns `"No data found..."` for zero rows.

### CLI

```csharp
public sealed record ChatOptions(
    int K, bool ShowSources, bool ShowTools, string SystemPromptPath, string Question);

public static Task<int> RunAsync(
    ChatOptions options,
    Func<string, IChatAssistant> assistantFactory,
    Func<CancellationToken, Task<string?>> preflight, ...)
```

`ChatRepl` takes `IChatAssistant`, `k`, `showSources`, `showTools`; `HandleTurnAsync`
returns `ChatResult?` and prints `Tools:` before `Sources:`. A `tools` REPL command prints
`FormatToolCalls(lastResult)` or `(no tool calls)`. The banner/help mention `tools`.

CLI wiring builds one `AnalyticsService` and, per system prompt, a `RagAnswerer` wrapped in
`ChatOrchestrator`. The custom `--system` prompt continues to apply only to the subjective
RAG path.

### Web/API

- `ChatToolCallDto.FromRecord` maps `Status.ToString().ToLowerInvariant()` (same pattern as
  `ChatIntent` string mapping) and copies arguments/rows/error.
- `ChatResponse` appends `ToolCalls`; `POST /api/chat` passes `result.ToolCalls`.
- On `error` intent, `ToolCalls` is an empty array.
- The page renders only when `ToolCalls.Count > 0`; each row shows
  `tool(args)`, a status badge, `rows` for `ok`, and the error for `invalid`/`failed`.
- Keep Bootstrap’s existing visual language; no JS or extra component state.

## Test-first sequence

1. **Core:** `ChatToolCallTests` (formatting, DTO mapping), then extend
   `ChatOrchestratorTests` (success/invalid/failed/no-data/multi-call/loop-cap).
2. **CLI:** update `ChatReplTests`/`ChatCommandTests` for the interface and add
   `--show-tools`/`tools`/`(no tool calls)`/source-similarity cases; add the injected-model
   `CliProgramTests` case.
3. **Web:** extend `ChatAnswerServiceTests` and `ChatEndpointSuccessTests`; add
   `ChatToolCallPresentationTests`; update eval assertions.
4. **Mutation proofs (required because the feature asserts an absence):**
   - Break `Rows` (e.g. `points.Count + 1`) → row-count test fails; restore.
   - Skip recording invalid calls → invalid-status test fails; restore.
   - Remove the `showTools` print block → CLI test fails; restore.
   - Return an empty `ToolCalls` from `ChatAnswerService` → endpoint test fails; restore.
5. **Coverage:** every new `.cs` branch must be covered; Razor output is excluded by
   `scripts/coverage.py`. Do not add line exclusions unless a branch is truly defensive and
   documented.

## UAT

```bash
dotnet build EconData.slnx
dotnet test EconData.slnx --filter "FullyQualifiedName~Chat"
dotnet test EconData.slnx --filter "FullyQualifiedName~CliProgramTests"
dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEval"
bash scripts/verify.sh --enforce-coverage
dotnet format EconData.slnx --verify-no-changes
bash scripts/verify-ui.sh
```

A live `/chat` or `chat --question` run needs Ollama and a vectorized catalog; if unavailable,
record it as un-runnable. The in-process `CliProgramTests` and Web endpoint tests cover the
behavior without external services.

## Verification ledger

| Deliverable | Command | Expected | Observed |
| :--- | :--- | :--- | :--- |
| 1–2 Core record/orchestrator | `dotnet test EconData.slnx --no-build -m:1` | all pass; statuses/rows asserted | 469 Core passed; Chat status/row tests pass |
| 3 API shape | same full-suite run | objective response has `toolCalls`; error/subjective empty | 207 Web passed; `Ask_ObjectiveQuestion_ReturnsTheToolCallsUsed` passes |
| 4 Web presentation | same full-suite run | badge/row branches + mapping pass | `ChatToolCallPresentation`/`ChatAnswerService` tests pass |
| 5 CLI | same full-suite run | `--show-tools`, `tools`, sources, injected-model chat pass | all Chat/CLI tests pass |
| 6 Evals | same full-suite run | assertion/unit tests pass; live test skipped without `ECONDATA_CHAT_EVALS` | 1 live eval skipped; assertion tests pass |
| Mutation: rows | break row count, run Core filter | expected failure; restore green | failed `Expected 2 / Actual 3`; restored |
| Mutation: invalid record | skip invalid records, run Core filter | expected failure; restore green | failed `Assert.Single` empty; restored |
| Mutation: CLI flag | gate tool print, run CLI filter | expected failure; restore green | failed `Sub-string not found`; restored |
| Mutation: Web mapping | return empty `ToolCalls`, run endpoint filter | expected failure; restore green | failed `Assert.Single` empty; restored |
| Build | `dotnet build EconData.slnx -m:1` | 0 warnings / 0 errors | 0 warnings, 0 errors |
| Coverage | `dotnet test ... --collect:"XPlat Code Coverage"` + `python3 scripts/coverage.py --reports ... --enforce` | 100% lines/branches, `verify: ok` | Core 5417/5417, Cli 401/401, Web 1180/1180; `coverage: ok` |
| Format | `dotnet format EconData.slnx --verify-no-changes` | exit 0 | exit 0 |
| Browser | `bash scripts/verify-ui.sh` | existing UI tests pass | 6/6 passed |
| Docs guard | covered by full-suite run | no unknown flags | `DocCommandTests` passed |
| Tree | `git status --short` | clean after commit | clean after `af70947` |

Completed 2026-12-01. Feature commit `93196e5`; tracker commit `af70947`.
Draft PR: https://github.com/muhammadbadar1998/ECONDATA/pull/31. CI on `af70947`:
build & test (coverage), verification ledger, browser tests, perf report, GitGuardian
all pass. Live chat evals remain un-runnable without Ollama.

## Definition of Done

- [x] All six tools record `Tool`, `Arguments`, `Status`, `Rows`, and `Error` correctly.
- [x] `ToolsUsed` remains populated for existing callers/eval assertions.
- [x] `POST /api/chat` returns `toolCalls`; subjective/error responses return `[]`.
- [x] `/chat` renders a collapsible `Query used` block; no inline `Tools:` duplication.
- [x] CLI `chat` uses `ChatOrchestrator`; `--show-tools` and `tools` work; `--show-sources`
      still shows similarity.
- [x] Objective eval assertions require a successful tool call.
- [x] Mutation checks recorded; full coverage and format green.
- [x] Docs/CHANGELOG updated; `.kilo/work` appended.
- [x] Commit on the session work branch and open a **Draft PR**; never push `main`.

## Out of scope

- Exposing generated SQL, query plans, timings, or token counts per call.
- Persisting chat transcripts or tool-call records to SQLite.
- Adding tools or changing existing tool schemas/prompts.
- Structured RAG source metadata in the API (only `SourceDocuments` for CLI display).
- A Playwright test for the `Query used` block; the browser fixture has no deterministic
  chat backend, so this is covered by Web tests and manual UAT.
- Replacing or deprecating `ToolsUsed`; it stays as a compatibility projection.

## Open questions

None blocking. The defaults are the locked decisions above:

- Keep `ToolsUsed` as a derived compatibility list rather than removing it now.
- Keep malformed arguments as `{}` plus an `invalid` record rather than threading raw text.
- Show `rows` only for `ok` calls; `invalid`/`failed` show the error text.

If the CLI adapter cannot preserve history append/rollback semantics with a thin
`IChatAssistant`, treat that as the T3 escalation trigger instead of redesigning
`ChatOrchestrator` inside this slice.

## Accepted limitations

- Malformed argument JSON is recorded as `{}` plus an `invalid` status, because the current
  parser fails soft before validation.
- `rows` for `list_metrics` / `list_entities` counts listed catalog entries, not database
  rows.
- `ToolsUsed` includes rejected/failed attempts, matching current behavior; `ToolCalls`
  carries the status that disambiguates them.
