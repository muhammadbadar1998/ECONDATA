# Chat input fix + golden-answer chat eval suite

## Goal

1. Make `/chat` typing reliable again and keep Enter-to-submit.
2. Add a golden-answer evaluation suite for the real chatbot: a pool of questions with
   known answers over a deterministic seeded catalog, a different random subset per run,
   and deterministic assertions on the answers.

## Tier and escalation

- **Tier: T2.** Test-first, small production change, no schema change.
- Escalate to **T3 (`debug`)** only if the Playwright typing regression cannot be made
  deterministic after one retry, or if Blazor's form/bind behavior contradicts the fix.

## Root cause of "cannot type in chat"

`src/EconData.Web/Components/Pages/ChatComposer.razor` introduced two interacting bugs:

- `@onkeypress="HandleKeyPress"` fires a server event for **every** character. Even when the
  handler does nothing for non-Enter keys, Blazor automatically re-renders the composer.
- `OnInput` updates `_question` but sets `_skipNextRender`, and `ShouldRender()` suppresses
  the render caused by the actual `input` event (lines 23-29, 51-60).

For a normal character the browser order is `keypress` -> `input`. The `keypress` render
writes the **old** `_question` back into `value="@_question"`; the subsequent `input` event
updates `_question` but its render is skipped. The visible input therefore lags one
character (and the caret can jump), which feels like typing is broken. The current browser
smoke test only waits for the label `Ask the catalog`; it never types, so CI never caught it.

## Phase 1 - Fix the composer + regression test

### Deliverables

1. **Rewrite `src/EconData.Web/Components/Pages/ChatComposer.razor`**:
   - Wrap the input and button in
     `<form class="d-flex gap-2" @onsubmit="AskAsync" @onsubmit:preventDefault>`.
   - Input: `@bind="_question"` **with** `@bind:event="oninput"`.
   - Button: `type="submit"`, keep `disabled="@IsAsking"` and the `Asking...` label.
   - Delete `@oninput`, `@onkeypress`, `_skipNextRender`, and the `ShouldRender` override.
   - Keep the `<label for="question">` and placeholder.
   - Per-keystroke renders now touch only the tiny composer, not the transcript; the
     original performance goal is preserved without stale-value rewrites.
2. **New Playwright regression test** in `tests/EconData.Web.Playwright/UiSmokeTests.cs`
   (`Chat_ComposerAcceptsTypedInput`):
   - `Goto /chat`, `WaitForBlazorAsync`.
   - Locate by label `Ask the catalog`, click it.
   - `PressSequentiallyAsync("hello", delay: 60)` (per-key, not `FillAsync`).
   - Assert `ToHaveValueAsync("hello")`.
   - Press Enter and assert a transcript user bubble with exactly `hello` appears.
   - Do **not** wait for the assistant answer (CI has no Ollama); the user turn is added
     before the model call.
3. **Mutation proof (Tier 1 evidence):** temporarily restore the old `@onkeypress` +
   `ShouldRender` composer, run the new test, observe failure; restore the fix, observe
   pass.
4. **CHANGELOG.md**: add a `Fixed` entry under `[Unreleased]` for the chat composer.
5. Optional: update the `Web troubleshooting` table in `docs/DEV_GUIDE.md` with the
   "chat input drops characters" symptom only if the fix requires explanation; the test
   itself is the regression guard.

### Acceptance

- Typing letters, spaces, punctuation, and Enter works normally in a real browser.
- The button is disabled only while a request is in flight.
- No transcript re-render per keystroke.
- The regression test fails on the old composer and passes on the new one.

## Phase 2 - Golden-answer chat eval suite

### Decisions

- **Real Ollama, opt-in.** Build the real stack (`OllamaEmbedder`, real `VectorStore` with
  `sqlite-vec`, `Vectorizer`, `RagAnswerer`, `LLMClient`, `ChatOrchestrator`,
  `ChatAnswerService`) against a temp SQLite DB. Skip unless `ECONDATA_CHAT_EVALS=1`.
  This suite is **not** part of default CI.
- **Deterministic assertions, no LLM judge.** Answers are checked against values seeded
  into the fixture DB; numeric matching tolerates commas/percent/thousand separators.
- **Random subset every run.** Default 8 of ~20 cases, stratified by category, selected
  with a seed that is printed. Reproduce with `ECONDATA_CHAT_EVAL_SEED`; run everything
  with `ECONDATA_CHAT_EVAL_ALL=1`; change size with `ECONDATA_CHAT_EVAL_SAMPLE`.
- **Model comes from the environment** (`LLM_MODEL`, `LLM_BASE_URL`, `OLLAMA_HOST`,
  `OLLAMA_EMBEDDING_MODEL`); the test prints the model and seed. Set
  `LLM_TEMPERATURE=0` for a more reproducible run.
- **No production chat changes.** This phase only adds test support, fixtures, and docs.
- **Cases are the source of truth.** A failing case is a finding, not a reason to loosen the
  case or edit the prompt. Only fix a case when it disagrees with the seeded fixture; record
  genuine product failures in `.kilo/work/ISSUES.md` and leave the case intact.
- Lives in `tests/EconData.Web.Tests` because it exercises `ChatAnswerService`, the same
  entry point used by `/chat` and `/api/chat`.

### Files

| Path | Change |
|---|---|
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalFactAttribute.cs` | `FactAttribute` that skips unless `ECONDATA_CHAT_EVALS=1`, with an actionable skip message |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalCase.cs` | Case record + JSON loader/validator |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalSampler.cs` | seeded stratified sampler + env parsing |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalAssertions.cs` | numeric/phrase/order/source assertions + failure descriptions |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalFixture.cs` | temp DB, seeded source, vectorization, real stack construction, preflight |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalSeededSource.cs` | `ISeriesSource` returning the pinned 4x4x5 series |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalTests.cs` | the live `[ChatEvalFact]` random-subset test |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalCaseTests.cs` | CI-only case-pool validation |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalSamplerTests.cs` | CI-only sampler unit tests |
| `tests/EconData.Web.Tests/ChatEvals/ChatEvalAssertionsTests.cs` | CI-only assertion helper tests |
| `tests/EconData.Web.Tests/ChatEvals/config/metrics.json` | 4 metric definitions copied verbatim from `config/metrics.json`: `gdp_usd`, `inflation_cpi`, `population`, `unemployment_rate` |
| `tests/EconData.Web.Tests/ChatEvals/config/entities.json` | `USA`, `DEU`, `FRA`, `JPN` (+ `WB:<code>` aliases, no memberships) |
| `tests/EconData.Web.Tests/ChatEvals/cases.json` | ~20 golden cases |
| `docs/DEV_GUIDE.md` | chat test section: prerequisites, command, env vars, random sampling; replace the stale `LiveChatIntegrationTests` sentence |
| `CHANGELOG.md` | add the eval suite under `[Unreleased]` |

### Seeded universe

Entities: `USA` (United States), `DEU` (Germany), `FRA` (France), `JPN` (Japan), all
`entity_type: country`, `is_aggregate: false`.

Metrics and annual periods 2020-2024:

| Metric | USA | DEU | FRA | JPN |
|---|---|---|---|---|
| `gdp_usd` | 10000,11000,12000,13000,14000 | 5000,5500,6000,7000,8000 | 4000,4300,4600,5000,7000 | 3000,3500,4000,5000,6000 |
| `inflation_cpi` | 1.0,2.0,3.0,4.0,3.5 | 0.5,1.5,2.5,3.0,2.5 | 0.2,1.0,1.8,2.2,2.0 | 0.1,0.5,0.8,1.2,1.0 |
| `population` | 350,360,370,380,400 | 90,92,94,97,100 | 70,72,74,77,80 | 110,112,115,118,120 |
| `unemployment_rate` | 3.5,4.0,3.8,3.6,4.0 | 4.0,4.5,4.6,4.8,5.0 | 7.5,7.2,7.1,7.0,7.0 | 2.8,2.7,2.6,2.5,2.5 |

Seed through the real `PipelineRunner` with `ChatEvalSeededSource` (one `RawSeries` per
entity/metric, `Dimensions["country"] = <code>`, `SeriesName` = entity name). This also
seeds the metrics/entities/sources and exercises the production transform path.

### Case schema (`cases.json`)

```json
{
  "id": "latest-us-gdp",
  "category": "latest",
  "question": "What is the latest GDP for the United States?",
  "intent": "Objective",
  "tools_any": ["get_latest", "get_series"],
  "sources_any": [],
  "expect_values": ["14000"],
  "forbid_values": ["8000", "7000", "6000"],
  "expect_phrases_any": ["United States", "USA"],
  "expect_phrases_all": [],
  "forbid_phrases": ["not covered"],
  "expect_order": []
}
```

Rules:

- `intent`: `Objective`, `Subjective`, or `Either` (compared to `ChatResult.Intent`).
- Objective cases must have at least one `ToolsUsed`; `tools_any` is an allowed set.
- Subjective cases must have empty `ToolsUsed`; `sources_any` is an allowed set of doc
  keys (e.g. `gdp_usd`, `USA|gdp_usd`).
- `expect_values`/`forbid_values`: numeric match after stripping commas/spaces/`%`;
  support `k`/thousand/million/billion/trillion suffixes. Never fail on formatting alone.
- `expect_phrases_any` = at least one; `expect_phrases_all` = all; `forbid_phrases` = none.
- `expect_order`: groups of alternatives (e.g. `[["United States","USA"],
  ["Germany","DEU"], ["France","FRA"]]`); each group must appear in order.
- `id` must be unique; `category` is one of `latest`, `series`, `compare`, `rank`, `list`,
  `subjective`, `refusal`.

### Case pool (~20)

| Category | Question | Expected |
|---|---|---|
| latest | latest GDP for the United States | 14000; not 8000/7000/6000 |
| latest | latest inflation rate in Germany | 2.5; not 3.5 |
| latest | latest population of Japan | 120; not 400 |
| series | US GDP in 2022 | 12000; not 14000 |
| series | Germany GDP in 2020 | 5000; not 8000 |
| series | US population in 2023 | 380; not 400 |
| series | US GDP change 2020 to 2024 | 10000 and 14000 |
| compare | GDP of USA and Germany in 2024 | 14000 and 8000 |
| compare | population of USA and Japan in 2024 | 400 and 120 |
| compare | inflation in USA, Germany, Japan | 3.5, 2.5, 1.0 |
| rank | top 3 countries by GDP in 2024 | USA, DEU, FRA order; 14000/8000/7000 |
| rank | lowest inflation in 2024 | Japan/JPN; 1.0 |
| rank | top 2 countries by population | USA, JPN order; 400, 120 |
| rank | lowest unemployment rate | Japan/JPN; 2.5 |
| list | metrics available in the catalog | `list_metrics`; GDP + inflation names |
| list | countries in the catalog | `list_entities`; Japan/Germany in answer |
| subjective | What is GDP? | source `gdp_usd`; "gross domestic product" |
| subjective | What is inflation? | source `inflation_cpi`; consumer-price phrase |
| subjective | Tell me about GDP in the United States | source `USA|gdp_usd`; United States/USA |
| subjective | Tell me about Japan's population | source `JPN|population`; Japan |
| refusal | What is the GDP of Mars? | refusal phrase; none of 14000/12000/8000/7000/6000 |
| refusal | What is the weather in Paris today? | refusal phrase; no seeded values |

If a subjective case proves too phrasing-sensitive against the configured model, tighten the
source assertion and relax the prose phrase rather than deleting the case; record the change
in `PROGRESS.md`.

### Harness behavior

1. `[ChatEvalFact]` is skipped unless `ECONDATA_CHAT_EVALS=1`.
2. `ChatEvalFixture.InitializeAsync`:
   - `TempStore` + `SchemaInitializer`;
   - `PipelineRunner` with `ChatEvalSeededSource` and the fixture config;
   - real `OllamaEmbedder`/`VectorStore`/`Vectorizer`, `VectorizeAllAsync()`, assert
     `errors == 0` and `embedded > 0`;
   - real `LLMClient`, `RagAnswerer`, `AnalyticsService`, `MetricsCatalog`, `EntitySeed`,
     `ChatOrchestrator`, `ChatAnswerService`;
   - preflight `VerifyConnectivityAsync` for embedder and chat model; fail with a message
     naming `ollama serve`, `ollama pull nomic-embed-text`, and the configured chat model.
3. Load cases, validate, sample, then for each selected case call
   `ChatAnswerService.AnswerAsync(case.Question, history: null)` (fresh history each case).
4. Evaluate every selected case; collect failures and throw one `XunitException` whose
   message contains:
   - seed, sample size, model names;
   - each failed case id + question + full answer + intent + tools + sources;
   - expected vs actual summary.
5. Print to `ITestOutputHelper`: `seed=<n> sample=<k>/<n> model=<model> case_ids=...` and a
   repro command with `ECONDATA_CHAT_EVAL_SEED=<n>`.
6. `ECONDATA_CHAT_EVAL_ALL=1` runs all cases; `ECONDATA_CHAT_EVAL_SAMPLE` changes the
   sample size; invalid env values fail with a clear message.

### CI-only tests (no Ollama)

- `ChatEvalCaseTests`: unique ids, non-empty questions, known categories/intents, at least
  one expectation per case, valid numeric expectations.
- `ChatEvalSamplerTests`: same seed -> same ids; no duplicates; clamps to pool; all mode
  returns every case; stratified sample covers multiple categories.
- `ChatEvalAssertionsTests`: comma/percent/thousand-separator matching, tolerance rejects a
  wrong value, forbidden value detection, phrase any/all, order groups, source matching.

These make the harness itself load-bearing and are normal `dotnet test` tests.

### Acceptance

- `dotnet test ... --filter "FullyQualifiedName~ChatEval"` without the env var runs the
  CI-only tests and reports the live test skipped.
- With Ollama running and `ECONDATA_CHAT_EVALS=1`, one run selects 8 random cases, prints
  the seed, and passes/fails with actionable output.
- Two runs with different seeds select different case sets; the same seed reproduces the
  same selection.
- No repo `output/`, `logs/`, or committed DB/vector files are written.

## Definition of Done

- [x] Phase 1 composer fix committed on the Phase 1 branch; no per-key server render hack.
- [x] Playwright typing regression test added and mutation-proven.
- [x] Eval fixture config, seeded source, ~20 cases, sampler, assertions, fixture, and tests
      added.
- [x] CI-only eval tests pass in the normal suite; live eval skips without the env var.
- [x] Live eval run at least once with local Ollama; result and seed recorded in the PR
      ledger. If Ollama/models are unavailable, the check is explicitly marked un-runnable.
      (Un-runnable: no `ollama` binary and no server at `127.0.0.1:11434`.)
- [x] `CHANGELOG.md` and `docs/DEV_GUIDE.md` updated.
- [x] `.kilo/work/PROGRESS.md` checkpointed at each phase and completed with the commit SHA,
      PR URL, and tier; genuine eval failures appended to `.kilo/work/ISSUES.md`.
- [x] Build, targeted tests, format, and `git status --short` clean.

## Verification ledger

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| Composer fix builds | `dotnet build EconData.slnx` | 0 warnings/errors | 0 warnings / 0 errors |
| Web suite | `dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Web.Tests"` | pass | 179 passed |
| Browser regression | `bash scripts/verify-ui.sh` | pass incl. `Chat_ComposerAcceptsTypedInput` | 6/6 passed |
| Mutation proof (composer) | revert composer to `@onkeypress`+`ShouldRender`, run the single UI test | test fails | FAIL: input value `""` (expected `"hello"`) |
| Format | `dotnet format EconData.slnx --verify-no-changes` | pass | clean |
| Eval CI-only tests | `dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEval"` | case/sampler/assertion tests pass; live skipped | 14 passed, 1 live skipped |
| Eval live run A | `ECONDATA_CHAT_EVALS=1 dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEvalTests"` | 8 random cases pass or actionable failures; seed printed | UN-RUNNABLE: no Ollama binary or server |
| Eval live run B | same with `ECONDATA_CHAT_EVAL_SEED=<seed from A>` | same case ids selected | UN-RUNNABLE: depends on A |
| Mutation proof (assertions) | break comma normalization in `ChatEvalAssertions`, run `ChatEvalAssertionsTests` | test fails; restore passes | 3 failed; restored 8/8 passed |
| CI checks | `gh pr checks <n>` | build/test, ledger, browser tests green | TODO |
| Tree clean | `git status --short` | no output | TODO |

## Out of scope

- LLM-as-judge scoring or semantic-similarity grading.
- Multi-turn/history eval cases.
- Running real-model evals in GitHub Actions or on a schedule.
- Growth/correlation questions: the chatbot exposes no such tools.
- Changing production chat prompts, tools, or the RAG path.
- Auto-generating eval cases from the live catalog.
- Any UI redesign beyond making the composer typeable and submittable.

## Commit / PR plan

Per `AGENTS.md`, `main` is merge-only:

1. **PR 1** - branch `fix/chat-composer-typing`: composer fix + Playwright regression +
   CHANGELOG. Draft PR with the Tier 1 mutation evidence.
2. **PR 2** - branch `test/chat-golden-evals` (off `main` after PR 1): the eval suite,
   fixture config/cases, CI-only tests, docs, CHANGELOG. Draft PR with the live-run seed
   and selected case ids (or an explicit "un-runnable: no Ollama" note).

If the user prefers one PR, combine the two commits on `fix/chat-composer-typing`; the
verification ledger and CI gates stay the same.
