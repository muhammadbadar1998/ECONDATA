using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Chat;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace EconData.Web.Tests;

/// <summary>
/// Regression for the "Canadian GDP" chat failure: when Ollama is down the subjective
/// path throws <see cref="EmbeddingException"/>, which must become a 503 JSON response
/// instead of an unhandled 500 plain-text body that the page cannot parse.
/// </summary>
public class ChatBackendFailureTests : IAsyncLifetime
{
    private WebApplicationFactory<Program>? _factory;
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IEmbedder>();
                services.AddSingleton<IEmbedder>(new UnreachableEmbedder());
                services.RemoveAll<IChatModel>();
                services.AddSingleton<IChatModel>(new SubjectiveIntentChat());
            }));

        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _factory?.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Chat_WhenEmbedderIsDown_Returns503Json()
    {
        var response = await _client.PostAsJsonAsync("api/chat", new { question = "What is Canada's GDP?" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadFromJsonAsync<ChatResponse>();
        Assert.NotNull(body);
        Assert.Contains("unavailable", body.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("error", body.Intent);
    }

    private sealed class UnreachableEmbedder : IEmbedder
    {
        public int BatchSize => 32;

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(false);

        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
            => throw new EmbeddingException("Ollama embedding failed: Connection refused (127.0.0.1:11434)");

        public Task<float[]> EmbedQueryAsync(string text, CancellationToken cancellationToken = default)
            => throw new EmbeddingException("Ollama embedding failed: Connection refused (127.0.0.1:11434)");
    }

    private sealed class SubjectiveIntentChat : IChatModel
    {
        public string Model => "fake";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => ChatAsync(messages, null, cancellationToken);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, JsonElement? tools, CancellationToken cancellationToken = default)
            => Task.FromResult(JsonDocument.Parse("""{"intent":"subjective"}""").RootElement.Clone());
    }
}
