namespace EconData.Web.Tests.ChatEvals;

public class ChatEvalCaseTests
{
    [Fact]
    public void CasePoolIsValidAndCoversEveryCategory()
    {
        var cases = ChatEvalCases.Load(ChatEvalFixture.CasesPath);

        Assert.True(cases.Count >= 20, $"expected at least 20 cases, found {cases.Count}");
        Assert.Equal(cases.Count, cases.Select(testCase => testCase.Id).Distinct(StringComparer.Ordinal).Count());

        var categories = cases.Select(testCase => testCase.Category).ToHashSet(StringComparer.Ordinal);
        Assert.True(categories.SetEquals(ChatEvalCases.Categories), $"case categories: {string.Join(", ", categories)}");
        Assert.Contains(cases, testCase => string.Equals(testCase.Intent, "Objective", StringComparison.Ordinal));
        Assert.Contains(cases, testCase => string.Equals(testCase.Intent, "Subjective", StringComparison.Ordinal));
        Assert.Contains(cases, testCase => string.Equals(testCase.Intent, "Either", StringComparison.Ordinal));
    }
}
