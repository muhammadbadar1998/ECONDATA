using System.Text.Json.Serialization.Metadata;
using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Calendar;
using EconData.Core.Catalog;
using EconData.Core.Chat;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using EconData.Core.Logging;
using EconData.Core.Net;
using EconData.Core.Rag;
using EconData.Web.Components;
using EconData.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NLog;
using NLog.Extensions.Logging;

var builder = WebApplication.CreateBuilder(args);

var root = CliPaths.Root();
var configuration = new ConfigurationBuilder()
    .SetBasePath(root)
    .AddJsonFile(Path.Combine("config", "appsettings.json"), optional: true, reloadOnChange: false)
    .AddEnvironmentVariables()
    .AddConfiguration(builder.Configuration)
    .Build();

var config = AppConfig.FromConfiguration(configuration);
var logSink = new InMemoryLogSink();
var logging = LoggingSetup.Build(
    CliPaths.Resolve(root, config.OutputDir),
    LoggingSetup.ParseLevel(config.LogLevel),
    basename: "web",
    console: true,
    extraTarget: logSink);
var logger = logging.Logger;

builder.Logging.ClearProviders();
builder.Logging.AddNLog(_ => logging.Factory);
builder.Services.AddSingleton(logger);
var configuredUrls = builder.Configuration["urls"] ?? builder.Configuration["ASPNETCORE_URLS"] ?? "http://127.0.0.1:5000";
builder.WebHost.UseUrls(configuredUrls);

var schemaPath = CliPaths.Resolve(root, "sql/sqlite/schema.sql");
var goldSchemaPath = CliPaths.Resolve(root, "sql/duckdb/schema.sql");
var vecPath = CliPaths.Resolve(root, config.SqliteVecExtensionPath);

builder.Services.AddSingleton(config);
builder.Services.AddSingleton(logSink);
builder.Services.AddSingleton(_ => new SqliteConnectionFactory(CliPaths.Resolve(root, config.SqlitePath)));
builder.Services.AddSingleton(_ => MetricsCatalog.Load(CliPaths.Resolve(root, config.MetricsConfigPath)));
builder.Services.AddSingleton(_ => EntitySeed.Load(CliPaths.Resolve(root, config.EntitiesConfigPath)));
builder.Services.AddSingleton(sp =>
{
    var paths = LakePaths.Resolve(root, config.LakeDir);
    paths.EnsureDirectories();
    return paths;
});
builder.Services.AddSingleton(sp => new GoldTier(
    sp.GetRequiredService<LakePaths>().GoldPath,
    CliPaths.Resolve(root, "sql/duckdb/schema.sql"),
    logger));
builder.Services.AddSingleton<AnalyticsService>(sp => new AnalyticsService(
    sp.GetRequiredService<SqliteConnectionFactory>(),
    sp.GetRequiredService<GoldTier>(),
    sp.GetRequiredService<AppConfig>().ServingStore));
builder.Services.AddSingleton(sp => new LakeStatusService(
    sp.GetRequiredService<LakePaths>(),
    sp.GetRequiredService<GoldTier>(),
    logger));
builder.Services.AddSingleton(sp => new WebReadModel(
    sp.GetRequiredService<AnalyticsService>(),
    sp.GetRequiredService<LakeStatusService>(),
    calendar: sp.GetRequiredService<IEconomicCalendarReader>()));
builder.Services.AddSingleton<ISeriesSource>(_ =>
{
    var client = new HttpClient();
    return new CompositeSeriesSource(
        new DBnomicsExtractor(client, config.DbNomicsBaseUrl, logger: logger),
        new FredExtractor(client, config.FredApiKey, logger: logger),
        new EiaExtractor(client, config.EiaApiKey, logger: logger));
});
builder.Services.AddSingleton<IEmbedder>(_ => new OllamaEmbedder(config, new HttpClient(), logger));
builder.Services.AddSingleton(sp => new VectorStore(sp.GetRequiredService<SqliteConnectionFactory>(), vecPath, logger));
builder.Services.AddSingleton(sp => new SchemaInitializer(sp.GetRequiredService<SqliteConnectionFactory>(), logger));
builder.Services.AddSingleton<IEconomicCalendarReader>(sp =>
    new EconomicEventStore(sp.GetRequiredService<SqliteConnectionFactory>(), logger));
builder.Services.AddSingleton<IJobExecutor>(sp => new PipelineJobExecutor(
    sp.GetRequiredService<SqliteConnectionFactory>(),
    sp.GetRequiredService<SchemaInitializer>(),
    sp.GetRequiredService<MetricsCatalog>(),
    sp.GetRequiredService<EntitySeed>(),
    sp.GetRequiredService<ISeriesSource>(),
    sp.GetRequiredService<IEmbedder>(),
    sp.GetRequiredService<VectorStore>(),
    schemaPath,
    logger,
    sp.GetRequiredService<LakePaths>(),
    sp.GetRequiredService<GoldTier>(),
    goldSchemaPath));
builder.Services.AddSingleton(sp => new JobService(
    sp.GetRequiredService<IJobExecutor>(),
    sp.GetRequiredService<InMemoryLogSink>(),
    () => sp.GetRequiredService<WebReadModel>().Invalidate()));
builder.Services.AddSingleton(_ => new DashboardLayoutStore(
    Path.Combine(CliPaths.Resolve(root, config.OutputDir), "dashboards.json")));

builder.Services.AddSingleton<IDocumentSearcher>(sp => new Vectorizer(
    sp.GetRequiredService<MetricsCatalog>(),
    sp.GetRequiredService<EntitySeed>(),
    sp.GetRequiredService<SqliteConnectionFactory>(),
    sp.GetRequiredService<VectorStore>(),
    sp.GetRequiredService<IEmbedder>(),
    logger: logger,
    gold: new GoldTier(sp.GetRequiredService<LakePaths>().GoldPath, CliPaths.Resolve(root, "sql/duckdb/schema.sql"), logger)));
builder.Services.AddSingleton<IChatModel>(_ => new LLMClient(config, new HttpClient(), logger));
builder.Services.AddSingleton<IRagAnswerer>(sp => new RagAnswerer(
    sp.GetRequiredService<IDocumentSearcher>(),
    sp.GetRequiredService<IChatModel>(),
    k: config.RagTopK));
builder.Services.AddSingleton<ChatOrchestrator>(sp => new ChatOrchestrator(
    sp.GetRequiredService<IChatModel>(),
    sp.GetRequiredService<IRagAnswerer>(),
    sp.GetRequiredService<AnalyticsService>(),
    sp.GetRequiredService<MetricsCatalog>(),
    sp.GetRequiredService<EntitySeed>(),
    logger,
    sp.GetRequiredService<IEconomicCalendarReader>()));
builder.Services.AddScoped(sp =>
{
    var baseUri = new Uri(sp.GetRequiredService<NavigationManager>().BaseUri);
    var handler = new HttpClientHandler
    {
        UseProxy = !LoopbackPolicy.BypassProxy(baseUri),
    };
    if (baseUri.Scheme == Uri.UriSchemeHttps)
    {
        handler.ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
            LoopbackPolicy.AcceptCertificate(request.RequestUri ?? baseUri, errors);
    }

    return new HttpClient(handler) { BaseAddress = baseUri };
});

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.TypeInfoResolver = JsonTypeInfoResolver.Combine(
        ApiJsonContext.Default,
        new DefaultJsonTypeInfoResolver());
});
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
        new[] { "text/csv", "image/svg+xml" });
});

var app = builder.Build();
app.Lifetime.ApplicationStopped.Register(logging.Dispose);

_ = app.Services.GetRequiredService<AnalyticsService>();

app.UseResponseCompression();

app.Use(async (context, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    await next(context).ConfigureAwait(false);
    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    if (HttpLogFilter.ShouldLog(context.Request.Path))
    {
        logger.Info(
            "HTTP {Method} {Path} -> {Status} in {Elapsed:0.0} ms",
            context.Request.Method,
            context.Request.Path,
            context.Response.StatusCode,
            elapsed);
    }
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapGet("/api/overview", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db) =>
{
    if (!StoreAvailable(analytics, db))
    {
        return Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    return Results.Ok(await read.GetOverviewAsync());
});
app.MapGet("/api/coverage", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetCoverageAsync())
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/series", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, string entity, string metric) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetSeriesAsync(entity, metric))
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/series/export", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, string entity, string metric, HttpContext http) =>
{
    if (!StoreAvailable(analytics, db))
    {
        return Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    var points = await read.GetSeriesAsync(entity, metric, http.RequestAborted);
    return Results.Stream(
        async stream =>
        {
            var writer = new StreamWriter(
                stream,
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 1024,
                leaveOpen: true);
            await CsvExport.WriteAsync(writer, points);
            await writer.FlushAsync();
        },
        contentType: "text/csv",
        fileDownloadName: $"{entity}-{metric}.csv");
});
app.MapGet("/api/snapshot", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, string? entity, string? metric, string? category, int limit = 200) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetSnapshotAsync(entity, metric, category, limit))
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/entities", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, string? q, string? type, int limit = 500) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetEntitiesAsync(q, type, limit))
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/runs", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, int limit = 50) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetRunsAsync(limit))
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/analytics/growth", (AnalyticsService analytics, SqliteConnectionFactory db, string metric, string entity, string kind = "yoy", int periods = 10) =>
{
    if (!StoreAvailable(analytics, db))
    {
        return Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    try
    {
        return Results.Ok(analytics.GetGrowth(metric, entity, kind, periods));
    }
    catch (ArgumentException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});
app.MapGet("/api/analytics/ranking", (AnalyticsService analytics, SqliteConnectionFactory db, string metric, string period, string direction = "desc", int limit = 10) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(analytics.GetRanking(metric, period, direction, limit))
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/analytics/correlation", (AnalyticsService analytics, SqliteConnectionFactory db, string metricA, string metricB, string period) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(analytics.GetCorrelation(metricA, metricB, period))
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/analytics/freshness", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetFreshnessAsync())
        : Results.Json(new { error = "database not initialized" }, statusCode: StatusCodes.Status503ServiceUnavailable));
app.MapGet("/api/lake/status", async (WebReadModel read) => Results.Ok(await read.GetLakeStatusAsync()));
app.MapGet("/api/calendar", async (WebReadModel read, DateOnly? from, DateOnly? to, string? entity, string? category, int? importance, int limit = 200) =>
{
    var today = DateOnly.FromDateTime(DateTime.UtcNow);
    var start = from ?? today.AddDays(-7);
    var end = to ?? today.AddDays(30);
    if (end < start)
    {
        return Results.BadRequest("'to' must not precede 'from'.");
    }

    return Results.Ok(await read.GetCalendarAsync(start, end, entity, category, importance, Math.Clamp(limit, 1, 500)));
});

app.MapGet("/api/catalog/metrics", (MetricsCatalog catalog) => Results.Ok(catalog.ByCode
    .Select(pair => new MetricItem(pair.Key, pair.Value.MetricName, pair.Value.Category, pair.Value.Frequency))
    .ToList()));

app.MapPost("/api/jobs", (JobRequest request, JobService jobs) =>
{
    if (!Enum.IsDefined(request.Kind))
    {
        return Results.BadRequest(new { error = "unknown job kind" });
    }

    var (started, jobId) = jobs.TryStart(request);
    if (!started)
    {
        return Results.Conflict(new { busy = true, job = jobs.Snapshot() });
    }

    return Results.Accepted($"/api/jobs/{jobId}", new { job_id = jobId });
});

app.MapGet("/api/jobs/current", (JobService jobs) => Results.Ok(jobs.Snapshot()));

app.MapPost("/api/jobs/{id}/cancel", (string id, JobService jobs) =>
    jobs.Cancel(id) ? Results.Accepted() : Results.NotFound());

app.MapGet("/api/jobs/{id}/log", (string id, long since, JobService jobs, InMemoryLogSink sink) =>
{
    var exists = string.Equals(jobs.Snapshot().JobId, id, StringComparison.Ordinal);
    return Results.Ok(exists ? sink.Snapshot(id, since) : Array.Empty<LogEntry>());
});

app.MapGet("/api/dashboard/layout", (DashboardLayoutStore store) => Results.Ok(store.Load()));

app.MapPut("/api/dashboard/layout", async (DashboardLayout? layout, DashboardLayoutStore store) =>
{
    var error = DashboardLayoutStore.Validate(layout);
    if (error is not null)
    {
        return Results.BadRequest(new { error });
    }

    await store.SaveAsync(layout!);
    return Results.NoContent();
});

app.MapPost("/api/chat", async (ChatRequest request, ChatOrchestrator orchestrator, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Question))
    {
        return Results.BadRequest(new { error = "question is required" });
    }

    var history = request.History?.Select(h => new ChatTurn(h.Role, h.Content)).ToList();
    try
    {
        var result = await orchestrator.AnswerAsync(request.Question, history, cancellationToken).ConfigureAwait(false);
        return Results.Ok(new ChatResponse(result.Text, result.Intent.ToString(), result.Sources, result.ToolsUsed));
    }
    catch (Exception ex) when (ex is LLMException or EmbeddingException)
    {
        // The assistant backend (Ollama/OpenAI-compatible endpoint) is unreachable or
        // misconfigured; report it instead of surfacing a 500 to the chat page.
        return Results.Json(
            new ChatResponse($"The assistant is unavailable right now. {ex.Message}", "error", Array.Empty<string>(), Array.Empty<string>()),
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

static bool StoreAvailable(AnalyticsService analytics, SqliteConnectionFactory db)
    => analytics.UsesGold || File.Exists(db.DatabasePath);

app.Run();

public partial class Program;
