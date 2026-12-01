using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EconData.Core.Ai;
using EconData.Core.Catalog;
using EconData.Core.Chat;
using EconData.Core.Rag;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace EconData.Web.Tests;

/// <summary>Exercises the Chat page's Ask button against a deterministic model.</summary>
public class ChatEndpointSuccessTests
{
    [Fact]
    public async Task Ask_SubjectiveQuestion_ReturnsTheRagAnswer()
    {
        using var factory = Factory(new StubRag());
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("api/chat", new { question = "What is GDP?", history = Array.Empty<object>() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ChatResponse>();
        Assert.NotNull(body);
        Assert.Equal("fake answer", body!.Answer);
        Assert.Equal("Subjective", body.Intent);
    }

    [Fact]
    public async Task Ask_WhenTheAssistantIsDown_Returns503WithAnAnswer()
    {
        using var factory = Factory(new StubRag(fail: true));
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("api/chat", new { question = "What is GDP?", history = Array.Empty<object>() });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ChatResponse>();
        Assert.NotNull(body);
        Assert.Contains("unavailable", body!.Answer, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("error", body.Intent);
        Assert.Empty(body.ToolCalls);
    }

    [Fact]
    public async Task Ask_ObjectiveQuestion_ReturnsTheToolCallsUsed()
    {
        using var factory = FactoryWithModel(new ToolCallingChatModel());
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("api/chat", new { question = "which metrics?", history = Array.Empty<object>() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ChatResponse>();
        Assert.NotNull(body);
        Assert.Equal("Objective", body!.Intent);
        var call = Assert.Single(body.ToolCalls);
        Assert.Equal("list_metrics", call.Tool);
        Assert.Equal("ok", call.Status);
        Assert.True(call.Rows > 0);
        Assert.Null(call.Error);
        Assert.Equal("{}", call.Arguments.GetRawText());
        Assert.Contains("list_metrics", body.ToolsUsed);
    }

    private static WebApplicationFactory<Program> Factory(IRagAnswerer rag)
        => new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IChatModel>();
                services.AddSingleton<IChatModel>(new StubChatModel());
                services.RemoveAll<IRagAnswerer>();
                services.AddSingleton(rag);
            }));

    private static WebApplicationFactory<Program> FactoryWithModel(IChatModel model)
        => new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.RemoveAll<IChatModel>();
                services.AddSingleton(model);
            }));

    private sealed class ToolCallingChatModel : IChatModel
    {
        private readonly Queue<string> _replies = new(new[]
        {
            JsonSerializer.Serialize(new { role = "assistant", content = JsonSerializer.Serialize(new { intent = "objective" }) }),
            JsonSerializer.Serialize(new
            {
                role = "assistant",
                content = string.Empty,
                tool_calls = new[]
                {
                    new { id = "c1", type = "function", function = new { name = "list_metrics", arguments = "{}" } },
                },
            }),
            JsonSerializer.Serialize(new { role = "assistant", content = "There are metrics." }),
        });

        public string Model => "tool-calling";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => ChatAsync(messages, tools: null, cancellationToken);

        public Task<JsonElement> ChatAsync(
            IReadOnlyList<ChatTurn> messages,
            JsonElement? tools,
            CancellationToken cancellationToken = default)
        {
            var reply = _replies.Count > 0 ? _replies.Dequeue() : """{"role":"assistant","content":"done"}""";
            return Task.FromResult(JsonDocument.Parse(reply).RootElement.Clone());
        }
    }

    private sealed class StubChatModel : IChatModel
    {
        public string Model => "stub";

        public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
            => ChatAsync(messages, tools: null, cancellationToken);

        public Task<JsonElement> ChatAsync(
            IReadOnlyList<ChatTurn> messages,
            JsonElement? tools,
            CancellationToken cancellationToken = default)
            => Task.FromResult(JsonSerializer.SerializeToElement(new
            {
                role = "assistant",
                content = JsonSerializer.Serialize(new { intent = "subjective" }),
            }));
    }

    private sealed class StubRag : IRagAnswerer
    {
        private readonly bool _fail;

        public StubRag(bool fail = false) => _fail = fail;

        public string Model => "stub";

        public int K => 8;

        public Task<(string Text, IReadOnlyList<SearchHit> Docs)> AnswerAsync(
            string question,
            List<ChatTurn>? history = null,
            CancellationToken cancellationToken = default)
            => _fail
                ? throw new LLMException("assistant offline")
                : Task.FromResult<(string, IReadOnlyList<SearchHit>)>(("fake answer", Array.Empty<SearchHit>()));
    }
}
