using System.Text.Json;
using System.Text.Json.Serialization;

namespace EconData.Web.Tests.ChatEvals;

/// <summary>
/// One golden-answer chat case. Cases are the source of truth: a failing assertion is a
/// product finding, not a reason to weaken the case.
/// </summary>
public sealed record ChatEvalCase(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("question")] string Question,
    [property: JsonPropertyName("intent")] string Intent,
    [property: JsonPropertyName("tools_any")] IReadOnlyList<string> ToolsAny,
    [property: JsonPropertyName("sources_any")] IReadOnlyList<string> SourcesAny,
    [property: JsonPropertyName("expect_values")] IReadOnlyList<string> ExpectValues,
    [property: JsonPropertyName("forbid_values")] IReadOnlyList<string> ForbidValues,
    [property: JsonPropertyName("expect_phrases_any")] IReadOnlyList<string> ExpectPhrasesAny,
    [property: JsonPropertyName("expect_phrases_all")] IReadOnlyList<string> ExpectPhrasesAll,
    [property: JsonPropertyName("forbid_phrases")] IReadOnlyList<string> ForbidPhrases,
    [property: JsonPropertyName("expect_order")] IReadOnlyList<IReadOnlyList<string>> ExpectOrder);

/// <summary>Loads and validates the golden case pool.</summary>
public static class ChatEvalCases
{
    public static readonly IReadOnlySet<string> Categories = new HashSet<string>(StringComparer.Ordinal)
    {
        "latest", "series", "compare", "rank", "list", "subjective", "refusal",
    };

    public static readonly IReadOnlySet<string> Intents = new HashSet<string>(StringComparer.Ordinal)
    {
        "Objective", "Subjective", "Either",
    };

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<ChatEvalCase> Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        var cases = JsonSerializer.Deserialize<List<ChatEvalCase>>(stream, Options)
            ?? throw new InvalidDataException($"Chat eval cases file is empty or invalid: {path}");
        Validate(cases, path);
        return cases;
    }

    public static void Validate(IReadOnlyList<ChatEvalCase> cases, string source = "cases")
    {
        ArgumentNullException.ThrowIfNull(cases);
        if (cases.Count == 0)
        {
            throw new InvalidDataException($"{source}: at least one case is required.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var testCase in cases)
        {
            if (string.IsNullOrWhiteSpace(testCase.Id) || !ids.Add(testCase.Id))
            {
                throw new InvalidDataException($"{source}: case id '{testCase.Id}' is empty or duplicated.");
            }

            if (string.IsNullOrWhiteSpace(testCase.Question))
            {
                throw new InvalidDataException($"{source}/{testCase.Id}: question is required.");
            }

            if (!Categories.Contains(testCase.Category))
            {
                throw new InvalidDataException($"{source}/{testCase.Id}: unknown category '{testCase.Category}'.");
            }

            if (!Intents.Contains(testCase.Intent))
            {
                throw new InvalidDataException($"{source}/{testCase.Id}: unknown intent '{testCase.Intent}'.");
            }

            ValidateNumberList(testCase.ExpectValues, source, testCase.Id, "expect_values");
            ValidateNumberList(testCase.ForbidValues, source, testCase.Id, "forbid_values");
            ValidateOrder(testCase.ExpectOrder, source, testCase.Id);

            var hasExpectation = testCase.ToolsAny.Count > 0
                || testCase.SourcesAny.Count > 0
                || testCase.ExpectValues.Count > 0
                || testCase.ExpectPhrasesAny.Count > 0
                || testCase.ExpectPhrasesAll.Count > 0
                || testCase.ExpectOrder.Count > 0;
            if (!hasExpectation)
            {
                throw new InvalidDataException($"{source}/{testCase.Id}: at least one expectation is required.");
            }

            if (string.Equals(testCase.Intent, "Objective", StringComparison.Ordinal) && testCase.ToolsAny.Count == 0)
            {
                throw new InvalidDataException($"{source}/{testCase.Id}: objective cases need at least one allowed tool.");
            }

            if (string.Equals(testCase.Intent, "Subjective", StringComparison.Ordinal) && testCase.ToolsAny.Count > 0)
            {
                throw new InvalidDataException($"{source}/{testCase.Id}: subjective cases cannot list tools.");
            }
        }
    }

    private static void ValidateNumberList(IReadOnlyList<string> values, string source, string id, string field)
    {
        foreach (var value in values)
        {
            if (!ChatEvalAssertions.TryParseNumeric(value, out _))
            {
                throw new InvalidDataException($"{source}/{id}: {field} value '{value}' is not numeric.");
            }
        }
    }

    private static void ValidateOrder(IReadOnlyList<IReadOnlyList<string>> groups, string source, string id)
    {
        foreach (var group in groups)
        {
            if (group.Count == 0 || group.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidDataException($"{source}/{id}: expect_order groups must contain non-empty alternatives.");
            }
        }
    }
}
