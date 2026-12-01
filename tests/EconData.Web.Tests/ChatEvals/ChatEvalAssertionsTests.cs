using System.Text.Json;
using EconData.Core.Chat;
using EconData.Web.Services;

namespace EconData.Web.Tests.ChatEvals;

public class ChatEvalAssertionsTests
{
    [Fact]
    public void NumericMatchingToleratesFormatting()
    {
        var testCase = Case(expectValues: new[] { "14000", "3.5", "12000" });

        var failures = ChatEvalAssertions.Evaluate(testCase, Answer("14,000 people, inflation 3.5%, and 12 thousand units."));

        Assert.Empty(failures);
    }

    [Fact]
    public void NumericMatchingRejectsAWrongValue()
    {
        var testCase = Case(expectValues: new[] { "14000" });

        var failures = ChatEvalAssertions.Evaluate(testCase, Answer("The value is 14,001."));

        Assert.Contains(failures, failure => failure.Contains("expected value 14000", StringComparison.Ordinal));
    }

    [Fact]
    public void ForbiddenValuesAreDetectedDespiteFormatting()
    {
        var testCase = Case(forbidValues: new[] { "8000" });

        var failures = ChatEvalAssertions.Evaluate(testCase, Answer("Germany was 8,000."));

        Assert.Contains(failures, failure => failure.Contains("forbidden value 8000", StringComparison.Ordinal));
    }

    [Fact]
    public void PhraseRulesSupportAnyAllAndForbidden()
    {
        var testCase = Case(
            expectPhrasesAny: new[] { "United States", "USA" },
            expectPhrasesAll: new[] { "Germany", "Japan" },
            forbidPhrases: new[] { "not covered" });

        Assert.Empty(ChatEvalAssertions.Evaluate(testCase, Answer("USA, Germany, and Japan all have data.")));
        Assert.Contains(
            ChatEvalAssertions.Evaluate(testCase, Answer("France and Germany have data.")),
            failure => failure.Contains("does not contain any of", StringComparison.Ordinal));
        Assert.Contains(
            ChatEvalAssertions.Evaluate(testCase, Answer("USA, Germany, and Japan, but not covered.")),
            failure => failure.Contains("forbidden phrase", StringComparison.Ordinal));
    }

    [Fact]
    public void OrderGroupsMustAppearInOrder()
    {
        var testCase = Case(expectOrder: new IReadOnlyList<string>[]
        {
            new[] { "United States", "USA" },
            new[] { "Germany", "DEU" },
            new[] { "France", "FRA" },
        });

        Assert.Empty(ChatEvalAssertions.Evaluate(testCase, Answer("USA, then Germany, then France.")));
        Assert.Contains(
            ChatEvalAssertions.Evaluate(testCase, Answer("Germany, then USA, then France.")),
            failure => failure.Contains("ordered item", StringComparison.Ordinal));
    }

    [Fact]
    public void SourceAssertionsRequireAnAllowedDocument()
    {
        var testCase = Case(sourcesAny: new[] { "USA|gdp_usd" });

        Assert.Empty(ChatEvalAssertions.Evaluate(
            testCase,
            Answer("GDP data.", sources: new[] { "gdp_usd", "USA|gdp_usd" })));
        Assert.Contains(
            ChatEvalAssertions.Evaluate(testCase, Answer("GDP data.", sources: new[] { "gdp_usd" })),
            failure => failure.Contains("sources", StringComparison.Ordinal));
    }

    [Fact]
    public void ObjectiveAnswersMustUseATool()
    {
        var testCase = new ChatEvalCase(
            "objective", "latest", "question", "Objective",
            new[] { "get_latest" },
            Array.Empty<string>(),
            new[] { "1" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<IReadOnlyList<string>>());

        Assert.Contains(
            ChatEvalAssertions.Evaluate(testCase, Answer("1", intent: "Objective")),
            failure => failure.Contains("used no tools", StringComparison.Ordinal));
    }

    [Fact]
    public void ObjectiveAnswersMustUseASuccessfulTool()
    {
        var testCase = new ChatEvalCase(
            "objective", "latest", "question", "Objective",
            new[] { "get_latest" },
            Array.Empty<string>(),
            new[] { "1" },
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<string>(),
            Array.Empty<IReadOnlyList<string>>());

        var invalid = new[]
        {
            new ChatToolCallDto("get_latest", JsonSerializer.SerializeToElement(new { }), "invalid", null, "bad arguments"),
        };
        var successful = new[]
        {
            new ChatToolCallDto("get_latest", JsonSerializer.SerializeToElement(new { }), "ok", 1, null),
        };

        Assert.Empty(ChatEvalAssertions.Evaluate(
            testCase,
            Answer("1", intent: "Objective", tools: new[] { "get_latest" }, toolCalls: successful)));
        Assert.Contains(
            ChatEvalAssertions.Evaluate(
                testCase,
                Answer("1", intent: "Objective", tools: new[] { "get_latest" }, toolCalls: invalid)),
            failure => failure.Contains("no successful tool", StringComparison.Ordinal));
    }

    [Fact]
    public void TryParseNumericRequiresAWholeNumericToken()
    {
        Assert.True(ChatEvalAssertions.TryParseNumeric("14,000", out var comma));
        Assert.Equal(14000, comma);
        Assert.True(ChatEvalAssertions.TryParseNumeric("12 thousand", out var thousand));
        Assert.Equal(12000, thousand);
        Assert.False(ChatEvalAssertions.TryParseNumeric("about 14000", out _));
        Assert.False(ChatEvalAssertions.TryParseNumeric("GDP", out _));
    }

    private static ChatAnswer Answer(
        string text,
        string intent = "Subjective",
        IReadOnlyList<string>? tools = null,
        IReadOnlyList<string>? sources = null,
        IReadOnlyList<ChatToolCallDto>? toolCalls = null)
        => new(
            text,
            intent,
            sources ?? Array.Empty<string>(),
            tools ?? Array.Empty<string>(),
            toolCalls ?? Array.Empty<ChatToolCallDto>());

    private static ChatEvalCase Case(
        IReadOnlyList<string>? expectValues = null,
        IReadOnlyList<string>? forbidValues = null,
        IReadOnlyList<string>? expectPhrasesAny = null,
        IReadOnlyList<string>? expectPhrasesAll = null,
        IReadOnlyList<string>? forbidPhrases = null,
        IReadOnlyList<string>? sourcesAny = null,
        IReadOnlyList<IReadOnlyList<string>>? expectOrder = null)
        => new(
            "case",
            "latest",
            "question",
            "Subjective",
            Array.Empty<string>(),
            sourcesAny ?? Array.Empty<string>(),
            expectValues ?? Array.Empty<string>(),
            forbidValues ?? Array.Empty<string>(),
            expectPhrasesAny ?? Array.Empty<string>(),
            expectPhrasesAll ?? Array.Empty<string>(),
            forbidPhrases ?? Array.Empty<string>(),
            expectOrder ?? Array.Empty<IReadOnlyList<string>>());
}
