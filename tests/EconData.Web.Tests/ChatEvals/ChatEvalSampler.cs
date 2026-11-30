namespace EconData.Web.Tests.ChatEvals;

/// <summary>The cases selected for one live eval run.</summary>
public sealed record ChatEvalSample(int Seed, int RequestedSize, IReadOnlyList<ChatEvalCase> Cases);

/// <summary>
/// Selects a deterministic, category-stratified subset per run. Same seed reproduces the
/// same ids; a fresh run uses a new seed and prints it for reproduction.
/// </summary>
public static class ChatEvalSampler
{
    public const int DefaultSampleSize = 8;

    public static ChatEvalSample FromEnvironment(IReadOnlyList<ChatEvalCase> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);
        var all = string.Equals(Environment.GetEnvironmentVariable("ECONDATA_CHAT_EVAL_ALL"), "1", StringComparison.Ordinal);
        var seed = ParseSeed(Environment.GetEnvironmentVariable("ECONDATA_CHAT_EVAL_SEED"));
        var size = all ? cases.Count : ParseSize(Environment.GetEnvironmentVariable("ECONDATA_CHAT_EVAL_SAMPLE"), cases.Count);
        return new ChatEvalSample(seed, size, Sample(cases, size, seed));
    }

    public static IReadOnlyList<ChatEvalCase> Sample(IReadOnlyList<ChatEvalCase> cases, int size, int seed)
    {
        ArgumentNullException.ThrowIfNull(cases);
        if (size <= 0 || cases.Count == 0)
        {
            return Array.Empty<ChatEvalCase>();
        }

        if (size >= cases.Count)
        {
            return cases.ToList();
        }

        var shuffled = cases.ToList();
        var random = new Random(seed);
        for (var index = shuffled.Count - 1; index > 0; index--)
        {
            var swap = random.Next(index + 1);
            (shuffled[index], shuffled[swap]) = (shuffled[swap], shuffled[index]);
        }

        var selected = new List<ChatEvalCase>(size);
        var selectedIds = new HashSet<string>(StringComparer.Ordinal);
        var seenCategories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var testCase in shuffled)
        {
            if (seenCategories.Add(testCase.Category))
            {
                selected.Add(testCase);
                selectedIds.Add(testCase.Id);
                if (selected.Count == size)
                {
                    return selected;
                }
            }
        }

        foreach (var testCase in shuffled)
        {
            if (selectedIds.Add(testCase.Id))
            {
                selected.Add(testCase);
                if (selected.Count == size)
                {
                    break;
                }
            }
        }

        return selected;
    }

    private static int ParseSeed(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Random.Shared.Next(1, int.MaxValue);
        }

        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seed))
        {
            throw new InvalidOperationException($"ECONDATA_CHAT_EVAL_SEED must be an integer; got '{value}'.");
        }

        return seed;
    }

    private static int ParseSize(string? value, int poolSize)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Math.Min(DefaultSampleSize, poolSize);
        }

        if (!int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var size) || size <= 0)
        {
            throw new InvalidOperationException($"ECONDATA_CHAT_EVAL_SAMPLE must be a positive integer; got '{value}'.");
        }

        return Math.Min(size, poolSize);
    }
}
