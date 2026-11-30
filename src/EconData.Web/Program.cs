using System.Text.Json.Serialization.Metadata;
using EconData.Core.Ai;
using EconData.Core.Analytics;
using EconData.Core.Catalog;
using EconData.Core.Chat;
using EconData.Core.Cli;
using EconData.Core.Configuration;
using EconData.Core.Data;
using EconData.Core.Entities;
using EconData.Core.Extraction;
using EconData.Core.Lake;
using EconData.Core.Logging;
using EconData.Core.Rag;
using EconData.Web.Components;
using EconData.Web.Endpoints;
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
var paths = AppPaths.Resolve(root, config);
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

var schemaPath = paths.SchemaPath;
var goldSchemaPath = paths.GoldSchemaPath;
var vecPath = paths.SqliteVectorPath;
static HttpClient CreateHttpClient() => new(new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
});

builder.Services.AddSingleton(config);
builder.Services.AddSingleton(logSink);
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton(_ => new SqliteConnectionFactory(paths.SqlitePath));
builder.Services.AddSingleton(_ => MetricsCatalog.Load(paths.MetricsConfigPath));
builder.Services.AddSingleton(_ => EntitySeed.Load(paths.EntitiesConfigPath));
builder.Services.AddSingleton(_ =>
{
    paths.Lake.EnsureDirectories();
    return paths.Lake;
});
builder.Services.AddSingleton(sp => new GoldTier(
    sp.GetRequiredService<LakePaths>().GoldPath,
    paths.GoldSchemaPath,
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
    sp.GetRequiredService<LakeStatusService>()));
builder.Services.AddSingleton<ISeriesSource>(_ =>
{
    var client = CreateHttpClient();
    return new CompositeSeriesSource(
        new DBnomicsExtractor(client, config.DbNomicsBaseUrl, logger: logger),
        new FredExtractor(client, config.FredApiKey, logger: logger),
        new EiaExtractor(client, config.EiaApiKey, logger: logger));
});
builder.Services.AddSingleton<IEmbedder>(_ => new OllamaEmbedder(config, CreateHttpClient(), logger));
builder.Services.AddSingleton(sp => new VectorStore(sp.GetRequiredService<SqliteConnectionFactory>(), vecPath, logger));
builder.Services.AddSingleton(sp => new SchemaInitializer(sp.GetRequiredService<SqliteConnectionFactory>(), logger));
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
    goldSchemaPath,
    sp.GetRequiredService<AppConfig>()));
builder.Services.AddSingleton(sp => new JobService(
    sp.GetRequiredService<IJobExecutor>(),
    sp.GetRequiredService<InMemoryLogSink>(),
    () => sp.GetRequiredService<WebReadModel>().Invalidate()));
builder.Services.AddSingleton(_ => new DashboardLayoutStore(paths.DashboardPath));

builder.Services.AddSingleton<IDocumentSearcher>(sp => new Vectorizer(
    sp.GetRequiredService<MetricsCatalog>(),
    sp.GetRequiredService<EntitySeed>(),
    sp.GetRequiredService<SqliteConnectionFactory>(),
    sp.GetRequiredService<VectorStore>(),
    sp.GetRequiredService<IEmbedder>(),
    logger: logger,
    gold: sp.GetRequiredService<GoldTier>()));
builder.Services.AddSingleton<IChatModel>(_ => new LLMClient(config, CreateHttpClient(), logger));
builder.Services.AddSingleton<IRagAnswerer>(sp => new RagAnswerer(
    sp.GetRequiredService<IDocumentSearcher>(),
    sp.GetRequiredService<IChatModel>(),
    k: config.RagTopK,
    minSimilarity: config.RagMinSimilarity,
    maxContextChars: config.RagContextMaxChars));
builder.Services.AddSingleton<WebDataClient>();
builder.Services.AddSingleton<ChatAnswerService>();
builder.Services.AddSingleton<ChatOrchestrator>(sp => new ChatOrchestrator(
    sp.GetRequiredService<IChatModel>(),
    sp.GetRequiredService<IRagAnswerer>(),
    sp.GetRequiredService<AnalyticsService>(),
    sp.GetRequiredService<MetricsCatalog>(),
    sp.GetRequiredService<EntitySeed>(),
    logger));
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
app.Lifetime.ApplicationStopping.Register(() =>
    app.Services.GetRequiredService<JobService>().StopAsync().GetAwaiter().GetResult());

_ = app.Services.GetRequiredService<AnalyticsService>();
_ = app.Services.GetRequiredService<MetricsCatalog>();
_ = app.Services.GetRequiredService<EntitySeed>();

app.UseResponseCompression();

app.Use(async (context, next) =>
{
    var started = System.Diagnostics.Stopwatch.GetTimestamp();
    await next(context).ConfigureAwait(false);
    var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    if (HttpLogFilter.ShouldLog(context.Request.Path, context.Response.StatusCode))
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
app.MapGet("/api/overview", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, HttpContext http) =>
{
    if (!StoreAvailable(analytics, db))
    {
        return EndpointResults.DatabaseUnavailable();
    }

    return Results.Ok(await read.GetOverviewAsync(http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request)));
});
app.MapGet("/api/coverage", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, HttpContext http) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetCoverageAsync(http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request)))
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/series", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, HttpContext http, string entity, string metric) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetSeriesAsync(entity, metric, http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request)))
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/series/export", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, string entity, string metric, HttpContext http) =>
{
    if (!StoreAvailable(analytics, db))
    {
        return EndpointResults.DatabaseUnavailable();
    }

    var points = await read.GetSeriesAsync(entity, metric, http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request));
    return Results.Stream(
        async stream =>
        {
            var writer = new StreamWriter(
                stream,
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 1024,
                leaveOpen: true);
            await CsvExport.WriteAsync(writer, points, http.RequestAborted);
            await writer.FlushAsync();
        },
        contentType: "text/csv",
        fileDownloadName: $"{entity}-{metric}.csv");
});
app.MapGet("/api/snapshot", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, HttpContext http, string? entity, string? metric, string? category, int limit = 200) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetSnapshotAsync(entity, metric, category, limit, http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request)))
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/entities", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, HttpContext http, string? q, string? type, int limit = 500) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetEntitiesAsync(q, type, limit, http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request)))
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/runs", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, HttpContext http, int limit = 50) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetRunsAsync(limit, http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request)))
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/analytics/growth", (AnalyticsService analytics, SqliteConnectionFactory db, string metric, string entity, string kind = "yoy", int periods = 10) =>
{
    if (!StoreAvailable(analytics, db))
    {
        return EndpointResults.DatabaseUnavailable();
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
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/analytics/correlation", (AnalyticsService analytics, SqliteConnectionFactory db, string metricA, string metricB, string period) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(analytics.GetCorrelation(metricA, metricB, period))
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/analytics/freshness", async (AnalyticsService analytics, WebReadModel read, SqliteConnectionFactory db, HttpContext http) =>
    StoreAvailable(analytics, db)
        ? Results.Ok(await read.GetFreshnessAsync(http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request)))
        : EndpointResults.DatabaseUnavailable());
app.MapGet("/api/lake/status", async (WebReadModel read, HttpContext http) => Results.Ok(await read.GetLakeStatusAsync(http.RequestAborted, HttpCachePolicy.IsNoCache(http.Request))));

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

    return Results.Accepted("/api/jobs/current", new { job_id = jobId });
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

app.MapPost("/api/chat", async (ChatRequest request, ChatAnswerService chat, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Question))
    {
        return Results.BadRequest(new { error = "question is required" });
    }

    var history = request.History?.Select(h => new ChatTurn(h.Role, h.Content)).ToList();
    var result = await chat.AnswerAsync(request.Question, history, cancellationToken).ConfigureAwait(false);
    var response = new ChatResponse(result.Text, result.Intent, result.Sources, result.ToolsUsed);
    return result.Intent == "error"
        ? Results.Json(response, statusCode: StatusCodes.Status503ServiceUnavailable)
        : Results.Ok(response);
});

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

static bool StoreAvailable(AnalyticsService analytics, SqliteConnectionFactory db)
    => analytics.UsesGold || File.Exists(db.DatabasePath);

app.Run();

public partial class Program;
