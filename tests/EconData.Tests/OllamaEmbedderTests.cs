using System.Net;
using System.Text;
using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Configuration;

namespace EconData.Tests;

public class OllamaEmbedderTests
{
    private static readonly Func<TimeSpan, CancellationToken, Task> NoDelay = (_, _) => Task.CompletedTask;

    [Fact]
    public async Task EmbedSingleTextReturnsVectorOfConfiguredDimension()
    {
        var handler = new StubHttpHandler().EnqueueJson(EmbeddingsJson(1, 768));
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var result = await embedder.EmbedAsync(new[] { "hello" });

        Assert.Single(result);
        Assert.Equal(768, result[0].Length);
    }

    [Fact]
    public async Task EmbedChunksByBatchSize()
    {
        var handler = new StubHttpHandler();
        for (var i = 0; i < 3; i++)
        {
            handler.Enqueue(request => StubHttpHandler.Json(EmbeddingsJson(InputCount(request), 768)));
        }

        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(batchSize: 2), http, delayAsync: NoDelay);

        await embedder.EmbedAsync(new[] { "a", "b", "c", "d", "e" });

        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task EmbedQueryReturnsOneVector()
    {
        var handler = new StubHttpHandler().EnqueueJson(EmbeddingsJson(1, 768));
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var vector = await embedder.EmbedQueryAsync("what is GDP?");

        Assert.Equal(768, vector.Length);
    }

    [Fact]
    public async Task VerifyConnectivityTrueWhenReachable()
    {
        var handler = new StubHttpHandler().EnqueueJson("""{"models":[{"model":"nomic-embed-text"}]}""");
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        Assert.True(await embedder.VerifyConnectivityAsync());
    }

    [Fact]
    public async Task VerifyConnectivityFalseWhenUnreachable()
    {
        var handler = new StubHttpHandler().EnqueueThrow("refused");
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        Assert.False(await embedder.VerifyConnectivityAsync());
    }

    [Fact]
    public async Task RetryThenSucceeds()
    {
        var handler = new StubHttpHandler()
            .EnqueueThrow("transient")
            .EnqueueJson(EmbeddingsJson(1, 768));
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var result = await embedder.EmbedAsync(new[] { "retry me" });

        Assert.Single(result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task VerifyConnectivityFalseWhenStatusFails()
    {
        var handler = new StubHttpHandler().EnqueueRaw("oops", "text/plain", HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        Assert.False(await embedder.VerifyConnectivityAsync());
    }

    [Fact]
    public async Task VerifyConnectivityToleratesOtherModelsAndNonJson()
    {
        var other = new StubHttpHandler().EnqueueJson("""{"models":[{"model":"other:latest"}]}""");
        using (var http = new HttpClient(other))
        {
            Assert.True(await new OllamaEmbedder(Config(), http, delayAsync: NoDelay).VerifyConnectivityAsync());
        }

        var nonJson = new StubHttpHandler().EnqueueRaw("not json", "text/plain");
        using (var http = new HttpClient(nonJson))
        {
            Assert.False(await new OllamaEmbedder(Config(), http, delayAsync: NoDelay).VerifyConnectivityAsync());
        }
    }

    [Fact]
    public async Task EmbedAcceptsLegacySingleEmbeddingResponse()
    {
        var json = "{\"embedding\":[" + string.Join(",", Enumerable.Repeat("0.1", 768)) + "]}";
        var handler = new StubHttpHandler().EnqueueJson(json);
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var result = await embedder.EmbedAsync(new[] { "one" });

        Assert.Single(result);
        Assert.Equal(768, result[0].Length);
    }

    [Fact]
    public async Task EmbedRejectsMissingEmbeddingsAndCountMismatch()
    {
        var missing = new StubHttpHandler().EnqueueJson("{}").EnqueueJson("{}").EnqueueJson("{}");
        using (var http = new HttpClient(missing))
        {
            var error = await Assert.ThrowsAsync<EmbeddingException>(
                () => new OllamaEmbedder(Config(), http, delayAsync: NoDelay).EmbedAsync(new[] { "one" }));
            Assert.Contains("no embeddings", error.Message, StringComparison.Ordinal);
        }

        var mismatch = new StubHttpHandler()
            .EnqueueJson(EmbeddingsJson(1, 768))
            .EnqueueJson(EmbeddingsJson(1, 768))
            .EnqueueJson(EmbeddingsJson(1, 768));
        using (var http = new HttpClient(mismatch))
        {
            var error = await Assert.ThrowsAsync<EmbeddingException>(
                () => new OllamaEmbedder(Config(), http, delayAsync: NoDelay).EmbedAsync(new[] { "a", "b" }));
            Assert.Contains("count mismatch", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task EmbedReportsObjectKeysWhenEmbeddingsMissing()
    {
        var handler = new StubHttpHandler()
            .EnqueueJson("""{"model":"x","done":true}""")
            .EnqueueJson("""{"model":"x","done":true}""")
            .EnqueueJson("""{"model":"x","done":true}""");
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var error = await Assert.ThrowsAsync<EmbeddingException>(() => embedder.EmbedAsync(new[] { "one" }));

        Assert.Contains("model", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmbedReportsNonObjectResponse()
    {
        var handler = new StubHttpHandler()
            .EnqueueJson("[]")
            .EnqueueJson("[]")
            .EnqueueJson("[]");
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var error = await Assert.ThrowsAsync<EmbeddingException>(() => embedder.EmbedAsync(new[] { "one" }));

        Assert.Contains("no embeddings", error.Message, StringComparison.Ordinal);
        Assert.Contains("non-object", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmbedRejectsNonArrayVector()
    {
        var handler = new StubHttpHandler()
            .EnqueueJson("""{"embeddings":[42]}""")
            .EnqueueJson("""{"embeddings":[42]}""")
            .EnqueueJson("""{"embeddings":[42]}""");
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var error = await Assert.ThrowsAsync<EmbeddingException>(() => embedder.EmbedAsync(new[] { "one" }));

        Assert.Contains("non-array", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WrongDimensionFailsOnceWithActionableMessage()
    {
        var handler = new StubHttpHandler().EnqueueJson(EmbeddingsJson(1, 3));
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        var error = await Assert.ThrowsAsync<EmbeddingDimensionException>(() => embedder.EmbedAsync(new[] { "text" }));
        Assert.Contains("nomic-embed-text", error.Message, StringComparison.Ordinal);
        Assert.Contains("3-dimensional", error.Message, StringComparison.Ordinal);
        Assert.Contains("768", error.Message, StringComparison.Ordinal);
        Assert.Contains("--reembed", error.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CallerCancellation_IsNotRetried()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new CancellingHandler(cancellation);
        using var http = new HttpClient(handler);
        var embedder = new OllamaEmbedder(Config(), http, delayAsync: NoDelay);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => embedder.EmbedAsync(new[] { "text" }, cancellation.Token));

        Assert.Equal(1, handler.Requests);
    }

    private sealed class CancellingHandler : HttpMessageHandler
    {
        private readonly CancellationTokenSource _cancellation;

        public CancellingHandler(CancellationTokenSource cancellation) => _cancellation = cancellation;

        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            _cancellation.Cancel();
            return Task.FromException<HttpResponseMessage>(new TaskCanceledException());
        }
    }

    private static AppConfig Config(int batchSize = 32)
        => new()
        {
            OllamaHost = "http://ollama.test",
            OllamaEmbeddingModel = "nomic-embed-text",
            OllamaTimeout = 5,
            OllamaEmbeddingBatchSize = batchSize,
        };

    private static int InputCount(HttpRequestMessage request)
    {
        var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("input").GetArrayLength();
    }

    private static string EmbeddingsJson(int count, int dimension)
    {
        var builder = new StringBuilder("{\"embeddings\":[");
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            builder.Append('[');
            for (var j = 0; j < dimension; j++)
            {
                if (j > 0)
                {
                    builder.Append(',');
                }

                builder.Append("0.1");
            }

            builder.Append(']');
        }

        builder.Append("]}");
        return builder.ToString();
    }
}
