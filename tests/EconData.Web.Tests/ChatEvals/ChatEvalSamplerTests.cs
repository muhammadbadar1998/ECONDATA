namespace EconData.Web.Tests.ChatEvals;

public class ChatEvalSamplerTests
{
    [Fact]
    public void SameSeedSelectsTheSameIds()
    {
        var cases = BuildCases(categories: 5, perCategory: 4);

        var first = ChatEvalSampler.Sample(cases, 8, seed: 12345);
        var second = ChatEvalSampler.Sample(cases, 8, seed: 12345);

        Assert.Equal(first.Select(testCase => testCase.Id), second.Select(testCase => testCase.Id));
    }

    [Fact]
    public void SampleHasNoDuplicatesAndRespectsSize()
    {
        var cases = BuildCases(categories: 5, perCategory: 4);

        var sample = ChatEvalSampler.Sample(cases, 8, seed: 7);

        Assert.Equal(8, sample.Count);
        Assert.Equal(8, sample.Select(testCase => testCase.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void SampleIsStratifiedAcrossCategories()
    {
        var cases = BuildCases(categories: 5, perCategory: 4);

        var sample = ChatEvalSampler.Sample(cases, 5, seed: 99);

        Assert.Equal(5, sample.Select(testCase => testCase.Category).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void SizeAtOrAbovePoolReturnsEveryCase()
    {
        var cases = BuildCases(categories: 4, perCategory: 3);

        var sample = ChatEvalSampler.Sample(cases, cases.Count, seed: 1);

        Assert.Equal(cases.Count, sample.Count);
        Assert.Equal(
            cases.Select(testCase => testCase.Id).OrderBy(id => id, StringComparer.Ordinal),
            sample.Select(testCase => testCase.Id).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void NonPositiveSizeReturnsNothing()
    {
        var cases = BuildCases(categories: 2, perCategory: 2);

        Assert.Empty(ChatEvalSampler.Sample(cases, 0, seed: 1));
        Assert.Empty(ChatEvalSampler.Sample(cases, -1, seed: 1));
    }

    private static IReadOnlyList<ChatEvalCase> BuildCases(int categories, int perCategory)
    {
        var names = ChatEvalCases.Categories.OrderBy(name => name, StringComparer.Ordinal).Take(categories).ToList();
        var cases = new List<ChatEvalCase>(categories * perCategory);
        foreach (var category in names)
        {
            for (var index = 0; index < perCategory; index++)
            {
                cases.Add(new ChatEvalCase(
                    $"{category}-{index}",
                    category,
                    "question",
                    "Either",
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    new[] { "1" },
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    Array.Empty<IReadOnlyList<string>>()));
            }
        }

        return cases;
    }
}
