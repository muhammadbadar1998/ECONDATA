using System.Globalization;
using System.Text.RegularExpressions;
using EconData.Web.Services;

namespace EconData.Web.Tests.ChatEvals;

/// <summary>
/// Deterministic checks on a real chat answer. Formatting never fails a case: values are
/// compared numerically after commas, percent signs, and k/thousand/million suffixes.
/// </summary>
public static partial class ChatEvalAssertions
{
    [GeneratedRegex(@"(?<!\d)(-?\d[\d,]*(?:\.\d+)?)\s*(k|thousand|million|billion|trillion)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    public static IReadOnlyList<string> Evaluate(ChatEvalCase testCase, ChatAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(testCase);
        ArgumentNullException.ThrowIfNull(answer);

        var failures = new List<string>();
        EvaluateIntent(testCase, answer, failures);
        EvaluateTools(testCase, answer, failures);
        EvaluateSources(testCase, answer, failures);
        EvaluatePhrases(testCase, answer, failures);
        EvaluateValues(testCase, answer, failures);
        EvaluateOrder(testCase, answer, failures);
        return failures;
    }

    public static bool TryParseNumeric(string text, out double value)
    {
        value = 0;
        var match = NumberPattern().Match(text);
        if (!match.Success || match.Index != 0 || match.Length != text.Length)
        {
            return false;
        }

        return TryConvert(match, out value);
    }

    private static void EvaluateIntent(ChatEvalCase testCase, ChatAnswer answer, List<string> failures)
    {
        if (string.Equals(testCase.Intent, "Either", StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(testCase.Intent, answer.Intent, StringComparison.OrdinalIgnoreCase))
        {
            failures.Add($"intent expected {testCase.Intent} but got {answer.Intent}");
        }
    }

    private static void EvaluateTools(ChatEvalCase testCase, ChatAnswer answer, List<string> failures)
    {
        if (string.Equals(testCase.Intent, "Objective", StringComparison.Ordinal) && answer.ToolsUsed.Count == 0)
        {
            failures.Add("objective answer used no tools");
        }

        if (string.Equals(testCase.Intent, "Objective", StringComparison.Ordinal)
            && answer.ToolCalls.Count > 0
            && !answer.ToolCalls.Any(call => string.Equals(call.Status, "ok", StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("objective answer used no successful tool");
        }

        if (testCase.ToolsAny.Count > 0 && !answer.ToolsUsed.Any(tool => testCase.ToolsAny.Contains(tool, StringComparer.Ordinal)))
        {
            failures.Add($"tools [{Join(answer.ToolsUsed)}] do not include any of [{Join(testCase.ToolsAny)}]");
        }
    }

    private static void EvaluateSources(ChatEvalCase testCase, ChatAnswer answer, List<string> failures)
    {
        if (testCase.SourcesAny.Count == 0)
        {
            return;
        }

        if (!answer.Sources.Any(source => testCase.SourcesAny.Contains(source, StringComparer.Ordinal)))
        {
            failures.Add($"sources [{Join(answer.Sources)}] do not include any of [{Join(testCase.SourcesAny)}]");
        }
    }

    private static void EvaluatePhrases(ChatEvalCase testCase, ChatAnswer answer, List<string> failures)
    {
        if (testCase.ExpectPhrasesAny.Count > 0
            && !testCase.ExpectPhrasesAny.Any(phrase => Contains(answer.Text, phrase)))
        {
            failures.Add($"answer does not contain any of [{Join(testCase.ExpectPhrasesAny)}]");
        }

        failures.AddRange(testCase.ExpectPhrasesAll
            .Where(phrase => !Contains(answer.Text, phrase))
            .Select(phrase => $"answer does not contain required phrase '{phrase}'"));

        failures.AddRange(testCase.ForbidPhrases
            .Where(phrase => Contains(answer.Text, phrase))
            .Select(phrase => $"answer contains forbidden phrase '{phrase}'"));
    }

    private static void EvaluateValues(ChatEvalCase testCase, ChatAnswer answer, List<string> failures)
    {
        var actual = NumericValues(answer.Text);
        foreach (var expectedText in testCase.ExpectValues)
        {
            if (!TryParseNumeric(expectedText, out var expected))
            {
                failures.Add($"invalid expected value '{expectedText}'");
                continue;
            }

            if (!actual.Any(value => ApproximatelyEqual(value, expected)))
            {
                failures.Add($"answer does not contain expected value {expected.ToString("G", CultureInfo.InvariantCulture)} (found [{Join(actual.Select(value => value.ToString("G", CultureInfo.InvariantCulture)))}])");
            }
        }

        foreach (var forbiddenText in testCase.ForbidValues)
        {
            if (!TryParseNumeric(forbiddenText, out var forbidden))
            {
                failures.Add($"invalid forbidden value '{forbiddenText}'");
                continue;
            }

            if (actual.Any(value => ApproximatelyEqual(value, forbidden)))
            {
                failures.Add($"answer contains forbidden value {forbidden.ToString("G", CultureInfo.InvariantCulture)}");
            }
        }
    }

    private static void EvaluateOrder(ChatEvalCase testCase, ChatAnswer answer, List<string> failures)
    {
        var position = 0;
        foreach (var group in testCase.ExpectOrder)
        {
            var match = group
                .Select(alternative => answer.Text.IndexOf(alternative, position, StringComparison.OrdinalIgnoreCase))
                .Where(index => index >= 0)
                .DefaultIfEmpty(-1)
                .Min();
            if (match < 0)
            {
                failures.Add($"answer does not contain the next ordered item from [{Join(group)}]");
                return;
            }

            position = match + 1;
        }
    }

    private static bool Contains(string text, string phrase)
        => text.Contains(phrase, StringComparison.OrdinalIgnoreCase);

    private static bool ApproximatelyEqual(double left, double right)
        => Math.Abs(left - right) <= Math.Max(1e-9, Math.Abs(right) * 1e-9);

    private static IReadOnlyList<double> NumericValues(string text)
        => NumberPattern().Matches(text)
            .Select(match => TryConvert(match, out var value) ? value : double.NaN)
            .Where(value => double.IsFinite(value))
            .ToList();

    private static bool TryConvert(Match match, out double value)
    {
        value = 0;
        var numeric = match.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal);
        if (!double.TryParse(numeric, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        var multiplier = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "k" or "thousand" => 1_000d,
            "million" => 1_000_000d,
            "billion" => 1_000_000_000d,
            "trillion" => 1_000_000_000_000d,
            _ => 1d,
        };
        value = parsed * multiplier;
        return true;
    }

    private static string Join(IEnumerable<string> values) => string.Join(", ", values);
}
