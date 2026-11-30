namespace EconData.Web.Tests.ChatEvals;

/// <summary>
/// Marks a live golden-answer eval. Skipped by default so CI never needs Ollama; opt in
/// with <c>ECONDATA_CHAT_EVALS=1</c>.
/// </summary>
public sealed class ChatEvalFactAttribute : FactAttribute
{
    public ChatEvalFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("ECONDATA_CHAT_EVALS"), "1", StringComparison.Ordinal))
        {
            Skip = "Live chat evals are opt-in: start Ollama, pull the embedding/chat models, then run with ECONDATA_CHAT_EVALS=1.";
        }
    }
}
