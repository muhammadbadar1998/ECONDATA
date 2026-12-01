# Chat typing fix + local Ollama setup

## Goal

Make `/chat` accept typed text exactly on this machine, install a local Ollama that can
serve the chat stack, and verify both the browser input path and the live chat path with
tests.

## Tier

**T2.** Escalate to **T3 (`debug`)** only if the exact-phrase typing test fails on the
merged composer fix, or if the live tool-call path fails for a non-model reason (routing,
serialization, database, or sqlite-vec).

## Evidence (observed before planning)

- The running web app is PID 117411 (parent: Rider), built from local `main` at `b50ac25`,
  started 2026-11-30 22:32, serving `http://127.0.0.1:5000` and
  `https://127.0.0.1:7047`.
- `src/EconData.Web/Components/Pages/ChatComposer.razor` on that build still uses
  `@oninput` + `@onkeypress` + a `ShouldRender` skip. The keypress-triggered render can
  write a stale `_question` back into the input while the user is typing, dropping or
  reordering characters. The reported `mtpn nti o` is consistent with that race.
- Remote `origin/main` is `8ba7048`. PR #30 (`fix(web): reliable chat composer + golden
  answer eval suite`) is merged; commit `b78a7fd` replaces the handlers with a native
  `<form @onsubmit>` and `@bind="_question"` / `@bind:event="oninput"`. Local `main` is
  stale and does not contain it.
- Ollama is not installed: no binary, no systemd unit, no process, and nothing listening on
  `127.0.0.1:11434`. The latest web log shows
  `LLM attempt ... Connection refused (127.0.0.1:11434)`.
- `output/econdata.db` has the sqlite-vec schema and the vec table; embeddings are not
  confirmed, so idle vectorization may be needed.
- Resources: 12.9 GB RAM total, ~3.8 GB available, 4 GB swap with ~0.75 GB free, AMD
  Radeon 760M iGPU (2 GB VRAM). `qwen2.5:7b-instruct` (~4.7 GB) is not safe.
  `qwen2.5:1.5b-instruct` is 986 MB (Q4_K_M, tools-capable) and `nomic-embed-text` is
  274 MB. The user explicitly chose an even smaller tool-calling model; 1.5B is the
  practical floor because 0.5B is unreliable at structured tool calls.

## Decisions

1. **Use the already-merged composer fix; make no production code changes.** Fast-forward
   local `main` to `origin/main`, rebuild, and restart the app. Do not commit or push.
2. **Install Ollama system-wide** with the official Linux installer (requires sudo). If
   sudo is unavailable, use the rootless tarball fallback.
3. **Models:** `nomic-embed-text` for 768-dim embeddings and
   `qwen2.5:1.5b-instruct` for chat/tool calls. If the live smoke test shows the 1.5B does
   not emit structured tool calls at all, try `qwen2.5:3b-instruct` once and report the
   change.
4. **Local config only:** create gitignored `config/appsettings.json` (copy of the example)
   pointing at the 1.5B model, with a CPU-friendly timeout. Do not commit it.
5. **Verification:** deterministic Playwright composer test, the full browser suite, CLI
   and `/api/chat` live smoke tests, and one live golden-answer eval run with a fixed seed.
   Model-quality failures are reported; cases are not weakened.
6. **No commit/PR.** The production fix is already merged. Any temporary test edit used to
   reproduce the exact phrase is reverted before finishing.

## Deliverables

1. **Updated checkout and running app.**
   Local `main` fast-forwards to `origin/main`; the composer has the form/bind fix; the old
   Rider process is stopped; the app is rebuilt and serving on 5000/7047.
   *Done when:* `grep` shows `<form` and `@bind:event="oninput"` in `ChatComposer.razor`,
   the live `/chat` HTML contains `<form class="card-body...">`, and the app log shows
   both listeners.
2. **Ollama installed and running.**
   *Done when:* `systemctl is-active ollama` is `active`, `curl
   http://127.0.0.1:11434/api/tags` lists both models, and `ollama list` shows
   `nomic-embed-text` and `qwen2.5:1.5b-instruct`.
3. **Local model config.**
   `config/appsettings.json` exists and points `LLM_MODEL` at `qwen2.5:1.5b-instruct`.
   *Done when:* the CLI `chat` preflight passes and no log line says connection refused.
4. **Database and embeddings ready.**
   *Done when:* `check-db` exits 0 and `vectorize` completes with `errors=0` and either
   embeds documents or confirms the existing embeddings for `nomic-embed-text`.
5. **Verification evidence.**
   *Done when:* every row in the verification ledger has observed output; the live eval
   run is recorded with its seed and case ids; any failures are classified as model quality
   or product bug.
6. **Clean tree.**
   *Done when:* `git status --short` shows no unexpected source changes (local config is
   ignored; only an optional `.kilo/work/PROGRESS.md` append remains).

## Target files

| Path | Change |
|---|---|
| `config/appsettings.json` | Create locally from `config/appsettings.example.json`; gitignored; no secrets. |
| `.kilo/plans/1796096058560-chat-typing-ollama-setup.md` | This plan. |
| `.kilo/work/PROGRESS.md` | Append-only checkpoint and observed results (workflow requirement; no commit). |
| `tests/EconData.Web.Playwright/UiSmokeTests.cs` | Temporary exact-phrase edit for verification only; revert before finishing. |
| `src/EconData.Web/Components/Pages/ChatComposer.razor` | No change; verify the merged version. |

## Execution steps

### 0. Preflight

```bash
cd /home/muadba/Documents/Code/EconData
git status --short --branch          # expect clean main only
command -v dotnet || export PATH="$HOME/.dotnet:$PATH"
```

If the tree is dirty, stop and report before touching the running app.

### 1. Pull the merged composer fix

```bash
git fetch origin
git log --oneline -3 origin/main     # expect 8ba7048 or newer
git merge --ff-only origin/main
grep -n 'onsubmit\|bind:event' src/EconData.Web/Components/Pages/ChatComposer.razor
```

Expected: the form/bind lines. If `--ff-only` fails, stop and report; do not create a merge
commit. If the fetch is unavailable, use the local `fix/chat-composer-typing` branch
(commit `88e7272`) for verification and record that `main` is stale.

### 2. Stop the old app and rebuild

```bash
ss -ltnp | grep -E ':5000|:7047'    # expect PID 117411
kill 117411                          # or stop the Run configuration in Rider
dotnet build EconData.slnx           # expect 0 warnings, 0 errors
```

If the process respawns from Rider, stop it in Rider first.

### 3. Start the fixed app and verify typing

Start it the same way it was running (Rider Run, or):

```bash
setsid dotnet run --project src/EconData.Web >/tmp/econdata-web.out 2>&1 </dev/null &
curl -k -sS -o /dev/null -w '%{http_code}\n' https://127.0.0.1:7047/chat   # expect 200
curl -k -sS https://127.0.0.1:7047/chat | grep -o '<form class="card-body[^>]*>'
```

The form markup proves the new component is being served. The assistant still returns a
friendly "unavailable" error until Ollama is installed; typing itself is already fixed.

Temporarily change the browser test string from `"hello"` to
`"i am typing in the box"` (both the typed value and the bubble assertion), run the
targeted test below, then restore the file with `git checkout --`:

```bash
ECONDATA_UI_TESTS=1 dotnet test tests/EconData.Web.Playwright/EconData.Web.Playwright.csproj \
  --filter "FullyQualifiedName~Chat_ComposerAcceptsTypedInput"
```

Record the pass. Revert the test file and confirm `git diff` is empty before continuing.

### 4. Install Ollama

Preferred, system-wide:

```bash
curl -fsSL https://ollama.com/install.sh -o /tmp/ollama-install.sh
sudo sh /tmp/ollama-install.sh
sudo systemctl enable --now ollama
systemctl is-active ollama
curl -sS http://127.0.0.1:11434/api/tags
```

If sudo/password access is unavailable, use the rootless fallback:

```bash
mkdir -p "$HOME/.local/opt/ollama"
curl -fsSL https://ollama.com/download/ollama-linux-amd64.tgz \
  | tar -xz -C "$HOME/.local/opt/ollama"
"$HOME/.local/opt/ollama/bin/ollama" serve >/tmp/ollama.log 2>&1 &
```

The install script may warn about the unsupported AMD iGPU; CPU inference is expected and
sufficient for the 1.5B model.

### 5. Pull the models

```bash
ollama pull nomic-embed-text          # ~274 MB, required by the 768-dim vec table
ollama pull qwen2.5:1.5b-instruct     # ~986 MB, tools-capable
ollama list
```

If `ollama` is not on PATH after a system install, use `/usr/local/bin/ollama`.

### 6. Create the local config

Create `config/appsettings.json` (gitignored) from the example with:

```json
{
  "ECONDATA_SQLITE_PATH": "./output/econdata.db",
  "OUTPUT_DIR": "./output",
  "DBNOMICS_BASE_URL": "https://api.db.nomics.world/v22",
  "OLLAMA_HOST": "http://127.0.0.1:11434",
  "OLLAMA_EMBEDDING_MODEL": "nomic-embed-text",
  "OLLAMA_TIMEOUT": "120",
  "OLLAMA_EMBEDDING_BATCH_SIZE": "32",
  "LLM_BASE_URL": "http://127.0.0.1:11434/v1",
  "LLM_MODEL": "qwen2.5:1.5b-instruct",
  "LLM_TIMEOUT": "300",
  "LLM_TEMPERATURE": "0.1",
  "LLM_MAX_TOKENS": "512",
  "RAG_TOP_K": "8",
  "RAG_RECENT_POINTS": "5",
  "LOG_LEVEL": "INFO"
}
```

This file is local-only and must not be committed. The web app and the CLI both read it
from the repo root.

### 7. Validate the database and vectorize

Stop the web app first so vectorization is the only writer:

```bash
dotnet run --project src/EconData.Cli -- check-db
# If it reports a stale schema, run init-db once and re-check:
# dotnet run --project src/EconData.Cli -- init-db

dotnet run --project src/EconData.Cli -- vectorize
sqlite3 output/econdata.db \
  "select embedding_model, count(*) from dbe_embeddings group by embedding_model;" \
  2>/dev/null || true
```

Expected: `check-db` exits 0; `vectorize` reports `errors=0` and either embeds documents or
confirms the `nomic-embed-text` rows. If the table is empty and `vectorize` embedded 0,
rerun with `--reembed` and record why.

### 8. Restart the app with Ollama config

```bash
setsid dotnet run --project src/EconData.Web >/tmp/econdata-web.out 2>&1 </dev/null &
curl -k -sS -o /dev/null -w '%{http_code}\n' https://127.0.0.1:7047/chat
tail -20 output/logs/web_*.log
```

Expected: 200 and no `Connection refused (127.0.0.1:11434)` after startup.

### 9. Run the automated checks

```bash
dotnet build EconData.slnx
dotnet test EconData.slnx --filter "FullyQualifiedName~EconData.Web.Tests"
bash scripts/verify-ui.sh
dotnet format EconData.slnx --verify-no-changes
```

`verify-ui.sh` installs Chromium and runs all browser tests, including
`Chat_ComposerAcceptsTypedInput`. If the full suite has unrelated flakiness, record it and
keep the targeted composer result.

### 10. Live smoke tests

Objective, through the real orchestrator and tools:

```bash
dotnet run --project src/EconData.Cli -- chat \
  --question "What is the latest US GDP?" --show-sources
```

Web service, the same path the page uses:

```bash
curl -k -sS https://127.0.0.1:7047/api/chat \
  -H 'Content-Type: application/json' \
  -d '{"question":"What is the latest US GDP?"}'
```

Subjective, exercising embeddings and RAG:

```bash
dotnet run --project src/EconData.Cli -- chat --question "What is GDP?" --show-sources
```

Expected: the objective answer is tool-backed (`toolsUsed` non-empty), the subjective answer
is grounded with sources, and neither log shows a connection error. If the 1.5B emits no
structured tool calls at all, pull `qwen2.5:3b-instruct`, update `LLM_MODEL`, restart, and
record the fallback; otherwise treat answer-quality issues as model quality.

### 11. Live golden-answer eval

```bash
ECONDATA_CHAT_EVALS=1 ECONDATA_CHAT_EVAL_SEED=12345 \
  dotnet test EconData.slnx --filter "FullyQualifiedName~ChatEvalTests"
```

The default sample is 8 of 22, stratified across all categories. Record the seed, case ids,
models, and every failure. The suite is calibrated for the repo's default 7B model, so the
1.5B may fail reasoning, name-format, or exact-value cases. Do not weaken cases to get
green; classify each failure as model quality or product bug.

### 12. Browser UAT and report

Open `https://127.0.0.1:7047/chat` (accept the localhost dev certificate), then:

1. Type `i am typing in the box` slowly and again quickly; the input must show exactly that
   string with no dropped/reordered characters.
2. Press Enter; the user bubble must show the exact same text and the input must clear.
3. Ask `What is the latest US GDP?` and `What is GDP?`; verify a tool-backed answer and a
   grounded definition.
4. Check the page has no console errors and the latest web log has no Ollama connection
   refusals.

Append the observed commands/results to `.kilo/work/PROGRESS.md` (append-only), leave the
local config untracked, and report the exact evidence. Do not commit or open a PR unless the
user explicitly asks.

## Verification ledger

| Deliverable | Command | Expected | Observed |
|---|---|---|---|
| Merged fix present | `grep -n 'onsubmit\|bind:event' src/EconData.Web/Components/Pages/ChatComposer.razor` | form/bind lines | TODO |
| Live app serves new composer | `curl -k -sS https://127.0.0.1:7047/chat \| grep -o '<form class="card-body[^>]*>'` | `<form class="card-body...` | TODO |
| Typing regression | `ECONDATA_UI_TESTS=1 dotnet test ... --filter Chat_ComposerAcceptsTypedInput` | 1 passed | TODO |
| Full browser suite | `bash scripts/verify-ui.sh` | all tests passed | TODO |
| Ollama service | `systemctl is-active ollama; curl -sS http://127.0.0.1:11434/api/tags` | active; both models listed | TODO |
| Model pull | `ollama list` | nomic-embed-text + qwen2.5:1.5b-instruct | TODO |
| Schema | `dotnet run --project src/EconData.Cli -- check-db` | exit 0, schema_version=2 | TODO |
| Vectorize | `dotnet run --project src/EconData.Cli -- vectorize` | errors=0, embeddings present | TODO |
| Objective smoke | CLI `chat --question "What is the latest US GDP?"` | tool-backed numeric answer | TODO |
| Subjective smoke | CLI `chat --question "What is GDP?"` | grounded definition + sources | TODO |
| Web API smoke | `curl -k ... /api/chat` | JSON answer, no 503 | TODO |
| Golden eval | `ECONDATA_CHAT_EVALS=1 ... ChatEvalTests` | run completes; results recorded | TODO |
| Build/tests/format | `dotnet build`; Web tests; `dotnet format --verify-no-changes` | 0 warnings; pass; clean | TODO |
| Exact phrase UAT | Browser: type `i am typing in the box`, Enter | exact input and bubble | TODO |
| Tree state | `git status --short` | no unexpected source changes | TODO |

## Risks and fallbacks

- **1.5B tool-call quality.** Tiny models can fail JSON-only intent classification, emit
  text instead of structured tool calls, or mangle entity/metric codes. First prove the
  1.5B emits at least one tool call in the objective smoke; if it does not, fall back to
  `qwen2.5:3b-instruct` once and report the model change. Do not tune prompts or weaken
  eval cases to mask model quality.
- **Memory pressure.** 3.8 GB available is enough for 1.5B + nomic (~1.3 GB), but not a 7B
  Q4. Stop the old app and avoid running Rider-heavy tasks during vectorization/eval. If
  the machine starts swapping, stop and report rather than forcing the 7B.
- **Sudo/install.** The official installer needs sudo. If unavailable, use the rootless
  tarball fallback; both expose the same `127.0.0.1:11434` API.
- **Rider-owned process.** The old app is parented by Rider. If killing PID 117411 causes
  Rider to respawn it, stop the Run configuration in Rider first.
- **Dev certificate.** The log warns the ASP.NET developer certificate is untrusted. Accept
  it in the browser (`dotnet dev-certs https --trust` is optional); this is unrelated to the
  typing bug.
- **Playwright mutation proof.** The old race is timing-dependent; the exact-phrase test may
  not fail deterministically when the old composer is restored. If it does not, record that
  and rely on the new-code pass plus the user's reported reproduction.
- **User browser still garbles.** If Playwright passes on the same machine but the user's
  browser still garbles, test a private window/another browser, check for extensions/IME,
  and run `setxkbmap -query` to rule out a keyboard-layout change.

## Out of scope

- Installing or tuning a 7B/GPU (ROCm/Vulkan) model.
- Pointing at a remote OpenAI-compatible endpoint.
- Committing, pushing, or opening a PR (the production fix is already merged; no source
  changes are planned).
- Guaranteeing a green golden-answer eval with the 1.5B model; failures are reported as
  findings.
- Re-extracting the full dataset or rebuilding the database from scratch.
- Unrelated UI, analytics, or pipeline defects.

## Assumptions

- The user approved going smaller than 3B; `qwen2.5:1.5b-instruct` is the smallest practical
  tool-calling choice.
- Restarting the Rider-run web app is acceptable.
- The official Ollama installer can run with sudo, or the rootless fallback is acceptable.
- No commit/push/PR is wanted for this task unless the user asks afterward.
