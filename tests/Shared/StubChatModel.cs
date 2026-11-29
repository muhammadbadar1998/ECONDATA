using System.Text.Json;
using EconData.Core.Ai;

namespace EconData.TestSupport;

/// <summary>
/// Records chat calls and replays queued JSON replies. With no replies it returns a
/// minimal assistant message so callers that only need a valid element keep working.
/// </summary>
public sealed class StubChatModel : IChatModel
{
    private const string DefaultReply = """{"role":"assistant","content":"answer"}""";

    private readonly Queue<string> _replies;

    public StubChatModel(params string[] replies)
        : this("stub", replies)
    {
    }

    public StubChatModel(string model, params string[] replies)
    {
        Model = model;
        _replies = new Queue<string>(replies);
    }

    public string Model { get; }

    public List<IReadOnlyList<ChatTurn>> Calls { get; } = new();

    public Task<bool> VerifyConnectivityAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public Task<JsonElement> ChatAsync(IReadOnlyList<ChatTurn> messages, CancellationToken cancellationToken = default)
        => ChatAsync(messages, tools: null, cancellationToken);

    public Task<JsonElement> ChatAsync(
        IReadOnlyList<ChatTurn> messages,
        JsonElement? tools,
        CancellationToken cancellationToken = default)
    {
        Calls.Add(messages);
        var reply = _replies.Count > 0 ? _replies.Dequeue() : DefaultReply;
        return Task.FromResult(JsonDocument.Parse(reply).RootElement.Clone());
    }
}
