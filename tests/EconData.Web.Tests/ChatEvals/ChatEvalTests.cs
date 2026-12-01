using Xunit.Abstractions;
using Xunit.Sdk;

namespace EconData.Web.Tests.ChatEvals;

/// <summary>
/// Live golden-answer eval: a random, category-stratified subset of the case pool is sent
/// through the real chat stack, and every answer is checked deterministically.
/// </summary>
public class ChatEvalTests : IClassFixture<ChatEvalFixture>
{
    private readonly ChatEvalFixture _fixture;
    private readonly ITestOutputHelper _output;

    public ChatEvalTests(ChatEvalFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    [ChatEvalFact]
    public async Task GoldenAnswersSurviveTheRealStack()
    {
        var cases = ChatEvalCases.Load(ChatEvalFixture.CasesPath);
        var sample = ChatEvalSampler.FromEnvironment(cases);
        var runtime = await _fixture.GetRuntimeAsync();

        _output.WriteLine(
            $"seed={sample.Seed} sample={sample.Cases.Count}/{cases.Count} " +
            $"embedding_model={runtime.EmbeddingModel} chat_model={runtime.ChatModel}");
        _output.WriteLine($"case_ids={string.Join(",", sample.Cases.Select(testCase => testCase.Id))}");
        _output.WriteLine(
            $"repro: ECONDATA_CHAT_EVALS=1 ECONDATA_CHAT_EVAL_SEED={sample.Seed} " +
            "dotnet test EconData.slnx --filter \"FullyQualifiedName~ChatEvalTests\"");

        var failures = new List<string>();
        foreach (var testCase in sample.Cases)
        {
            var answer = await runtime.Service.AnswerAsync(testCase.Question, history: null);
            var caseFailures = ChatEvalAssertions.Evaluate(testCase, answer);
            if (caseFailures.Count == 0)
            {
                continue;
            }

            failures.Add(
                $"CASE {testCase.Id} ({testCase.Category})\n" +
                $"  question: {testCase.Question}\n" +
                $"  intent:   {answer.Intent}\n" +
                $"  tools:    {string.Join(",", answer.ToolsUsed)}\n" +
                $"  calls:    {string.Join(",", answer.ToolCalls.Select(call => $"{call.Tool}({call.Status},{call.Rows})"))}\n" +
                $"  sources:  {string.Join(",", answer.Sources)}\n" +
                $"  answer:   {answer.Text}\n" +
                string.Join("\n", caseFailures.Select(failure => $"  - {failure}")));
        }

        if (failures.Count > 0)
        {
            throw new XunitException(
                $"seed={sample.Seed} sample={sample.Cases.Count}/{cases.Count} " +
                $"embedding_model={runtime.EmbeddingModel} chat_model={runtime.ChatModel}\n\n" +
                string.Join("\n\n", failures));
        }
    }
}
