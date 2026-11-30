# SQLite-only serving store + honest correlation

## Goal

Make SQLite the single structured serving database, delete the DuckDB gold tier and its
dual-read/dual-write machinery, keep bronze/silver Parquet staging, and fix the
cross-sectional Pearson correlation so it never reports a coefficient that is
mathematically undefined. Do not add an ORM.

## Tier

**T3** — cross-project data-access/architecture change. Escalation trigger: if the
SQLite-only removal exposes a hidden gold-only read path, or the suite cannot reach green
after two attempts, stop and re-plan. Do not start EF/Dapper or new features inside this
plan.

## Decisions (approved)

| Decision | Choice | Consequence |
| :--- | :--- | :--- |
| Database | SQLite only | DuckDB gold tier, serving modes, and gold commands removed; `sqlite-vec` stays |
| Lake | Keep bronze/silver Parquet | `--bronze`, `--silver`, `lake status` remain; `--gold` removed; lake status drops gold |
| ORM | None | Keep raw ADO.NET; delete the `AnalyticsConnection` shim; no EF Core, no Dapper |
| Correlation | Cross-sectional at one period | Across entities; `N` = deduped, non-aggregate, active entities; `N < 3` or zero variance → `Correlation = null` |
| Minimum N | 3 | `N = 2` always produces ±1, so it is not reported |
| Lake status shape | Bronze/silver only | `LakeStatus.GoldPath`, `LakeStatus.Gold`, and `LakeStatus.Tables` removed; SQLite counts stay on `/api/overview` |

## Deliverables

1. **Correlation is honest.** `Correlation` is `double?`; `N >= 3`; one row per
   `(metric, entity, start_date)`; aggregates, inactive entities, and placeholder
   entities excluded; stable two-pass Pearson. Done when the test matrix passes and a
   mutated N guard or zero-variance guard makes it fail.
2. **DuckDB is gone.** No `DuckDB.NET` package, no `sql/duckdb/schema.sql`, no
   `GoldTier`/`GoldRebuilder`/`GoldConnectionPool`/`AnalyticsConnection`, no
   `ServingStore`/`ECONDATA_SERVING_STORE`. Done when `rg` finds none in `src/`, `sql/`,
   or `tests/` and the solution builds with zero warnings.
3. **SQLite is the only structured store.** CLI extract, Web API, vectorizer, and
   diagnostics read/write the same `output/econdata.db`. Done when the scratch UAT
   pipeline, `check-db`, `doctor`, and the Web API all run against it.
4. **Lake surface is bronze/silver.** `lake status` reports the two Parquet tiers;
   removed gold commands exit non-zero with usage. Done when `lake status` exits 0 and
   `lake build-gold` exits 1.
5. **Docs and config match.** No documented command or config variable is removed from
   the code. Done when every documented command has been run or is covered by a test.
6. **Verification ledger filled** with observed output.

## Correlation specification

### Result shape

`CorrelationResult` keeps its list/JSON contract but makes the coefficient nullable:

```csharp
public sealed record CorrelationResult(
    [property: JsonPropertyName("metric_code_1")] string MetricCode1,
    [property: JsonPropertyName("metric_code_2")] string MetricCode2,
    [property: JsonPropertyName("period")] string Period,
    [property: JsonPropertyName("n")] int N,
    [property: JsonPropertyName("correlation")] double? Correlation);
```

No `status` field: `N < 3` means insufficient data; `N >= 3` with `null` means zero
variance. `JsonSerializable(typeof(CorrelationResult))` continues to work.

### SQL

One row per `(metric, entity, start_date)`, latest `end_date`/`id` wins. Raw observations
only: derived rows belong to aggregate entities, which are excluded.

```sql
WITH candidate AS (
    SELECT o.metric_id, o.entity_id, o.start_date, o.end_date, o.val,
           ROW_NUMBER() OVER (
               PARTITION BY o.metric_id, o.entity_id, o.start_date
               ORDER BY o.end_date DESC, o.id DESC) AS rn
    FROM dbe_observations o
    WHERE o.start_date = @period
),
picked AS (
    SELECT c.metric_id, c.entity_id, c.val
    FROM candidate c
    WHERE c.rn = 1
)
SELECT p1.val, p2.val
FROM picked p1
JOIN picked p2 ON p2.entity_id = p1.entity_id
JOIN dbe_metrics m1 ON m1.metric_id = p1.metric_id
JOIN dbe_metrics m2 ON m2.metric_id = p2.metric_id
JOIN dbe_entities e ON e.entity_id = p1.entity_id
WHERE m1.metric_code = @metric1
  AND m2.metric_code = @metric2
  AND e.is_active = 1
  AND e.is_aggregate = 0
  AND e.entity_name <> e.entity_code;
```

`@period` is an exact ISO-8601 `start_date` (`yyyy-MM-dd`); document that in the XML
comment. A metric code that does not exist yields an empty result.

### Algorithm

Two-pass Pearson in C# (more stable than the one-pass `n*sumXY - sumX*sumY` form for
large values):

```csharp
private const int MinimumN = 3;

if (pairs.Count < MinimumN)
    return [Result(null, pairs.Count)];

var meanX = pairs.Average(p => p.X);
var meanY = pairs.Average(p => p.Y);
double sxx = 0, syy = 0, sxy = 0;
foreach (var (x, y) in pairs)
{
    var dx = x - meanX;
    var dy = y - meanY;
    sxx += dx * dx;
    syy += dy * dy;
    sxy += dx * dy;
}

if (sxx <= 0 || syy <= 0)
    return [Result(null, pairs.Count)];

var r = sxy / Math.Sqrt(sxx * syy);
return double.IsFinite(r) ? [Result(Math.Clamp(r, -1, 1), pairs.Count)] : [Result(null, pairs.Count)];
```

Remove the `pairs.Count == 1` special case entirely.

### Behavior table

| Case | Result |
| :--- | :--- |
| No overlapping entity/period | Empty list (unchanged) |
| `N` is 1 or 2 | One row, `N`, `Correlation = null` |
| `N >= 3`, `Sxx = 0` or `Syy = 0` or non-finite | One row, `N`, `Correlation = null` |
| `N >= 3`, valid | One row, `N`, `r` in `[-1, 1]` |
| Same metric vs itself, `N >= 3`, variance > 0 | `r = 1` |
| Same metric vs itself, all values equal | `Correlation = null` |

### Test matrix

Add to `tests/EconData.Tests/AnalyticsServiceTests.cs`:

1. Empty pairs → `Assert.Empty`.
2. Same metric, one entity → `N = 1`, `Correlation` null (replaces the old `1.0`).
3. Two different metrics sharing one entity → `N = 1`, null.
4. Two shared entities → `N = 2`, null.
5. Three proportional points → `N = 3`, `r = 1.0` (keeps the existing case, but the
   result is now meaningful because N reaches the threshold).
6. Three descending collinear points → `r = -1.0`.
7. Five points with a known non-trivial coefficient: `x = [1,2,3,4,5]`,
   `y = [2,1,4,3,5]` → `r ≈ 0.8` (breaks an "always 1 for N > 1" implementation).
8. Zero variance (`y` constant, `N = 3`) → `N = 3`, null.
9. Duplicate `(metric, entity, start_date)` rows with different `end_date` → `N` and `r`
   unchanged (proves dedupe).
10. Aggregate entity pair → `N` and `r` unchanged (proves exclusion).
11. Inactive/placeholder entity pair → `N` and `r` unchanged.
12. Self-correlation with three entities and variance → `r = 1.0`, `N = 3`.

Update `tests/EconData.Web.Tests/ApiEndpointsTests.cs::GetCorrelation_ReturnsCorrelationWithItself`
to expect `N = 1` and a missing/`null` `correlation` in JSON.

Mutation check (Tier 1): temporarily set `MinimumN = 2`, run the filter, expect failures
on cases 2–4; restore. Temporarily replace `if (sxx <= 0 || syy <= 0)` with no guard,
expect case 8 to fail; restore.

## Ordered tasks

### PR 1 — `fix(analytics): define cross-sectional correlation`

1. `CorrelationResult.cs`: make `Correlation` `double?`.
2. `AnalyticsService.GetCorrelation`: replace the query and math with the specification
   above; remove the single-point special case.
3. Add the test matrix; update the Web endpoint test.
4. `Builder.razor`: add a `BarOption` overload taking `IReadOnlyList<double?>`; render
   correlation with label `$"{period} (N={n})"` and value `Correlation`, or label
   `"no data"` when the list is empty. Do not render `0` for undefined.
5. Add a `CHANGELOG.md` line: correlation is `null` when undefined.
6. Verify: targeted tests, build, format.

### PR 2 — `refactor(core): make SQLite the single serving store`

1. **Remove the engine.** Drop `DuckDB.NET.Data.Full` from
   `src/EconData.Core/EconData.Core.csproj`. Delete the files in the Delete list below.
2. **AnalyticsService.** Constructor becomes `AnalyticsService(SqliteConnectionFactory factory)`.
   `Open()` returns `_factory.OpenReadOnly()`. Remove the gold pool/stamp, `UsesGold`,
   `ServingStore`, `IDisposable`, and the gold commentary. Replace every
   `command.Bind(name, value)` with `command.Parameters.AddWithValue(name, value)`.
   `GetOverview` always counts `dbe_embeddings`. Keep all SQL and result records.
3. **Pipeline.** `PipelineTiers` becomes `(bool Bronze, bool Silver)`; `All` is B/S;
   `Label` is `B/S`. `PipelineRunner` drops `_gold`, `writeGold`, `goldUpserted`, the
   gold setup/upsert/audit branches, `GoldUpserted`, and `DuckDbSchemaPath`. Keep the
   two `RunAsync` overloads so callers that pass no tiers still write SQLite only.
   `DatabaseLoader` remains the sole structured writer and audit logger.
4. **CLI.** `ResolveTiers` drops `--gold`. `LakeAsync` keeps only `status`; remove
   `init`, `build-gold`, `rebuild`, `import-from-sqlite`, `GoldRebuilder`,
   `LakeImportCommand`, and their usage lines. `Vectorize` and `Chat` stop constructing
   `GoldTier`.
5. **Lake paths/status.** `LakePaths` drops `GoldDir`, `GoldPath`, `GoldExists`; it
   creates only bronze/silver. `LakeStatusService` takes only `LakePaths`; remove
   `GoldTables` and `Gold()`. `LakeStatus` becomes
   `(Directory, Bronze, Silver, Partitions)`.
6. **Web.** `Program.cs` removes `goldSchemaPath`, the `GoldTier` singleton, the
   `ServingStore` argument, and the gold constructor arguments to `PipelineJobExecutor`
   and `Vectorizer`. `StoreAvailable` becomes `File.Exists(db.DatabasePath)`.
   `PipelineJobExecutor` drops `_gold`, `_goldSchemaPath`, `RebuildAsync`, and the
   `JobKind.Rebuild` branch. `JobDtos` removes `JobKind.Rebuild` and `JobRequest.Gold`.
   `Runner.razor` removes the Gold checkbox and `_gold`. `Lake.razor` and `Overview.razor`
   render bronze/silver and drop the gold card/table; add a static note that analytics and
   chat serve from SQLite (`output/econdata.db`). Remove `ECONDATA_SERVING_STORE` from
   `WebAppServer.cs`.
7. **Vectorizer/diagnostics.** `Vectorizer` drops the `GoldTier? gold` parameter and
   `ReadGoldCoverage`; `FetchCoverage` reads SQLite only and the "gold exists but not
   ready" branch disappears. `DiagnosticsService.AddLakeCheck` reports bronze/silver
   presence only and points at `extract --db --bronze --silver`.
8. **Config.** `AppConfig` removes `DefaultServingStore` and `ServingStore`; remove any
   `ECONDATA_SERVING_STORE` key from `config/appsettings.json` if present.
9. **Tests.** Apply the test changes in the list below.
10. **Docs.** Update `README.md`, `EXPLAINER.md`, `docs/DEV_GUIDE.md`, `docs/DEPLOY.md`,
    `AGENTS.md`, and `CHANGELOG.md`. Remove DuckDB/serving-mode sections; add a migration
    note for gold-only installs.
11. **Verify** with the ledger.

### PR 3 — optional cleanup (only if the diff is noisy)

- Remove now-unused `using` directives and records (`ImportSummary`), and update
  `.kilo/work/PROGRESS.md` / `.kilo/work/ISSUES.md` with the result.
- Do **not** introduce an ORM.

## Target files

| Path | Change |
| :--- | :--- |
| `src/EconData.Core/Analytics/CorrelationResult.cs` | Nullable coefficient |
| `src/EconData.Core/Analytics/AnalyticsService.cs` | New correlation; SQLite-only; drop shim/gold |
| `src/EconData.Web/Components/Pages/Builder.razor` | Nullable bar values; N-aware label |
| `src/EconData.Core/EconData.Core.csproj` | Remove `DuckDB.NET.Data.Full` |
| `src/EconData.Core/Cli/PipelineRunner.cs` | Remove gold branches and `GoldUpserted` |
| `src/EconData.Core/Cli/PipelineTiers.cs` | Bronze/silver only |
| `src/EconData.Core/Lake/LakePaths.cs` | Remove gold paths |
| `src/EconData.Core/Cli/LakeCommands.cs` | `status` only |
| `src/EconData.Cli/Program.cs` | Remove gold flags/commands/vector gold |
| `src/EconData.Core/Catalog/Vectorizer.cs` | SQLite coverage only |
| `src/EconData.Core/Analytics/LakeStatusService.cs` | Bronze/silver only |
| `src/EconData.Core/Analytics/LakeStatus.cs` | Drop gold fields |
| `src/EconData.Core/Diagnostics/DiagnosticsService.cs` | Lake check bronze/silver |
| `src/EconData.Core/Configuration/AppConfig.cs` | Remove `ServingStore` |
| `src/EconData.Web/Program.cs` | Remove gold DI and serving mode |
| `src/EconData.Web/Services/PipelineJobExecutor.cs` | Remove gold/rebuild |
| `src/EconData.Web/Services/JobDtos.cs` | Remove `Gold` and `Rebuild` |
| `src/EconData.Web/Components/Pages/Runner.razor` | Remove gold checkbox, `_gold`, and the `JobRequest` gold argument |
| `src/EconData.Web/Components/Pages/Lake.razor` | Bronze/silver only; remove the gold table and copy |
| `src/EconData.Web/Components/Pages/Overview.razor` | Bronze/silver badges; newest from Silver/Bronze |
| `tests/EconData.Web.Playwright/WebAppServer.cs` | Remove serving env var |
| `scripts/perf/measure.sh` | Remove `ECONDATA_SERVING_STORE` |

## Delete

- `src/EconData.Core/Lake/GoldTier.cs`
- `src/EconData.Core/Lake/GoldTier.Import.cs`
- `src/EconData.Core/Lake/GoldRebuilder.cs`
- `src/EconData.Core/Lake/DuckDbSchema.cs`
- `src/EconData.Core/Analytics/GoldConnectionPool.cs`
- `src/EconData.Core/Analytics/AnalyticsConnection.cs`
- `src/EconData.Core/Analytics/ImportSummary.cs`
- `src/EconData.Core/Configuration/ServingStore.cs`
- `src/EconData.Core/Cli/LakeImportCommand.cs`
- `sql/duckdb/schema.sql` (and the now-empty `sql/duckdb/`)

## Tests to update or delete

Delete:

- `tests/EconData.Tests/GoldAnalyticsFeatureTests.cs`
- `tests/EconData.Tests/GoldAnalyticsTests.cs`
- `tests/EconData.Tests/GoldReadinessTests.cs`
- `tests/EconData.Tests/GoldConnectionPoolTests.cs`
- `tests/EconData.Tests/AnalyticsConnectionTests.cs`
- `tests/EconData.Tests/ServingStoreTests.cs`
- `tests/EconData.Tests/ServingModeTests.cs`
- `tests/EconData.Tests/VectorizerGoldSourceTests.cs`
- `tests/EconData.Tests/LakeImportCommandTests.cs`
- `tests/EconData.Tests/ImportFromSqliteTests.cs`
- `tests/EconData.Web.Tests/OverviewLakeOnlyTests.cs`
- `tests/EconData.Web.Tests/StartupValidationTests.cs`

Update:

- `tests/EconData.Tests/AnalyticsServiceTests.cs` — correlation matrix.
- `tests/EconData.Tests/LakeTierTests.cs` — keep bronze/silver cases; remove gold
  build/rebuild/import cases and the `DuckDB.NET` using.
- `tests/EconData.Tests/LakeStatusServiceTests.cs`, `LakeStatusTests.cs` — three tiers
  become two.
- `tests/EconData.Web.Tests/ApiEndpointsTests.cs` — correlation null for N=1.
- `tests/EconData.Web.Tests/LakeEndpointsTests.cs` — two tiers, no gold path.
- `tests/EconData.Web.Tests/LakeStatusParityTests.cs` — parity on the two-tier record.
- `tests/EconData.Web.Tests/MissingDatabasePagesTests.cs`,
  `OverviewMissingDbTests.cs`, `WebAppFixture.cs` — remove `GoldTier` overrides.
- `tests/EconData.Web.Tests/PipelineJobExecutorTests.cs` — remove the Rebuild test and
  the `GoldTier` helper; keep extract/vectorize tests.
- `tests/EconData.Web.Tests/JobRequestTierFlagsTests.cs` — remove `Gold`.
- `tests/EconData.Web.Tests/JobServiceTests.cs` — use `JobKind.Extract` instead of
  `JobKind.Rebuild` in the failure-path case.
- `tests/EconData.Tests/CliProgramTests.cs` — remove `LakeBuildGold_*` cases; keep the
  remaining CLI cases.
- `tests/EconData.Web.Tests/WebReadModelTests.cs` — construct `LakeStatusService` without
  `GoldTier`.
- `tests/EconData.Tests/ChatOrchestratorTests.cs` — `new AnalyticsService(_sqlite)`.

## Docs

- `README.md` — intro, features, lake table, serving model, config table, project layout,
  analytics API row, test counts, all gold commands.
- `EXPLAINER.md` — layout, idempotent-upsert notes, serving-model section, lake commands.
- `docs/DEV_GUIDE.md` — posture, medallion table, DuckDB-constraints section, analytics
  read path, config table, tests.
- `docs/DEPLOY.md` — lake/gold runbook and serving-mode switch.
- `AGENTS.md` — architecture table, build/lake commands, quality checks, test description.
- `CHANGELOG.md` — add a Removed/Changed/Migration block.
- `config/appsettings.json` — remove `ECONDATA_SERVING_STORE` if present.

## Migration / rollout

- **Existing SQLite installs:** no action; the schema is unchanged.
- **Gold-only installs:** `lake import-from-sqlite` no longer exists. Re-run
  `extract --metrics all --db` (the source data is re-fetchable from DBnomics), or copy
  the data out before upgrading. Document this prominently in `CHANGELOG.md` and
  `docs/DEPLOY.md`.
- **Environment:** delete `ECONDATA_SERVING_STORE`; it is no longer read.
- **API:** `POST /api/jobs` no longer accepts `kind: "Rebuild"` or `gold: true`.
- **Disk:** `output/lake/gold/` is ignored; users may delete it manually.
- **Historical audit rows:** `dbe_pipeline_runs.tiers_written` may contain `G` from old
  runs; the UI displays the string as-is.

## Definition of Done

- [ ] `dotnet build EconData.slnx` — 0 warnings, 0 errors.
- [ ] `dotnet test EconData.slnx` — all remaining tests pass.
- [ ] `dotnet format EconData.slnx --verify-no-changes` — exit 0.
- [ ] `rg -n "DuckDB|GoldTier|GoldRebuilder|GoldConnectionPool|AnalyticsConnection|ServingStore|build-gold|import-from-sqlite|ECONDATA_SERVING_STORE" src sql tests config` — no hits (CHANGELOG history excepted).
- [ ] Correlation matrix passes; mutation check recorded.
- [ ] Scratch UAT below passes; removed CLI commands exit 1.
- [ ] Docs updated; every documented command exists.
- [ ] `git status --short` shows only the expected files.
- [ ] Draft PRs opened: PR 1 correlation, PR 2 consolidation.

## Verification ledger

| Deliverable | Command | Expected | Observed |
| :--- | :--- | :--- | :--- |
| Correlation tests | `dotnet test EconData.slnx --filter "FullyQualifiedName~AnalyticsServiceTests"` | All pass | TODO |
| Correlation mutation | Set `MinimumN = 2`, run the filter; restore | Fails on N=1/2 cases, then passes | TODO |
| Zero-variance mutation | Remove the `sxx <= 0 \|\| syy <= 0` guard, run the filter; restore | Case 8 fails, then passes | TODO |
| Build | `dotnet build EconData.slnx` | 0 warnings | TODO |
| Full suite | `dotnet test EconData.slnx` | All pass | TODO |
| Format | `dotnet format EconData.slnx --verify-no-changes` | Exit 0 | TODO |
| DuckDB removal | `rg -n "DuckDB\|GoldTier\|ServingStore\|build-gold\|import-from-sqlite" src sql tests config` | No hits | TODO |
| Scratch pipeline | `init-db` → `extract --metrics gdp_usd,population --db --bronze --silver` | Exit 0, rows written | TODO |
| Schema/lake/doctor | `check-db`, `lake status`, `doctor` | Exit 0, two tiers | TODO |
| Removed command | `lake build-gold` | Exit 1, usage lists only `status` | TODO |
| Web correlation | `curl '.../api/analytics/correlation?metricA=gdp_usd&metricB=population&period=2024-01-01'` with N=1 | `n: 1`, `correlation: null` | TODO |
| Docs drift | `rg -n "lake (init\|build-gold\|rebuild\|import-from-sqlite)\|ECONDATA_SERVING_STORE" README.md EXPLAINER.md docs AGENTS.md` | No hits | TODO |
| Working tree | `git status --short` | Only expected files | TODO |

## UAT

```bash
export ECONDATA_SQLITE_PATH=/tmp/econdata-uat/econdata.db
export ECONDATA_LAKE_DIR=/tmp/econdata-uat/lake
rm -rf /tmp/econdata-uat

dotnet run --project src/EconData.Cli -- init-db
dotnet run --project src/EconData.Cli -- extract --metrics gdp_usd,population --db --bronze --silver
dotnet run --project src/EconData.Cli -- check-db
dotnet run --project src/EconData.Cli -- lake status
dotnet run --project src/EconData.Cli -- doctor

# Removed surface: expect a non-zero exit and usage without the removed commands.
dotnet run --project src/EconData.Cli -- lake build-gold
```

Web (same scratch DB):

```bash
dotnet run --project src/EconData.Web
curl -s http://127.0.0.1:5000/api/overview
curl -s http://127.0.0.1:5000/api/lake/status
curl -s 'http://127.0.0.1:5000/api/analytics/correlation?metricA=gdp_usd&metricB=population&period=2024-01-01'
```

Check by hand: `/` shows bronze/silver and no gold badge; `/lake` shows two tiers and no
gold table; `/runner` has no Gold checkbox; `/builder` renders the correlation widget with
`N` and an empty bar for undefined values. `bash scripts/verify-ui.sh` is the optional
browser check.

## Risks

- **Large mechanical edit.** `AnalyticsService` touches every query; build and test after
  each file group, not once at the end.
- **JSON contract changes.** `LakeStatus` and `JobRequest` lose fields; the app is
  localhost-only, so update every consumer in the same PR.
- **Gold-only data loss.** Re-extraction is the migration; call it out in the CHANGELOG.
- **`BarOption` overload ambiguity.** If `List<double>` binds to the nullable overload,
  rename one overload (`BarOptionNullable`) or cast explicitly.
- **`AnalyticsService` disposal.** It no longer owns a pool; remove `IDisposable` and any
  `using` in tests.
- **Stale directories.** `output/lake/gold/` may remain; the app ignores it. Do not delete
  user data automatically.
- **Historical `tiers_written`.** Old `G` rows remain readable; do not rewrite history.

## Out of scope

- EF Core, Dapper, migrations, or any ORM.
- Schema/index changes or query tuning for SQLite.
- Time-series or panel correlation; significance tests or p-values.
- Deleting users' old gold files or rewriting historical audit rows.
- New analytics features or dashboard layout changes beyond the correlation widget.
- Making bronze/silver mandatory or removing Parquet staging.

## Open questions

None. The chosen defaults are: SQLite single store, bronze/silver Parquet retained,
no ORM, cross-sectional correlation, minimum N = 3, raw observations only, and
lake status reduced to bronze/silver.
