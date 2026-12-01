using System.Text.RegularExpressions;

namespace EconData.Tests;

/// <summary>
/// Guards the coverage-exclusion policy: whole-file entries only, no stale paths, and a
/// justification for every <see cref="System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverageAttribute"/>.
/// </summary>
public class CoveragePolicyTests
{
    private static readonly Regex LineExclusion = new(@"\.cs:\d+(?:-\d+)?$", RegexOptions.Compiled);

    private static string RepoRoot => TestPaths.RepoRoot;

    private static string ExclusionsPath => Path.Combine(RepoRoot, "scripts", "coverage-exclusions.txt");

    [Fact]
    public void ExclusionsFile_HasNoLineRanges()
    {
        var offenders = Entries().Where(entry => LineExclusion.IsMatch(entry)).ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void EveryLiteralExclusion_Exists()
    {
        var missing = Entries()
            .Where(IsLiteral)
            .Where(entry => !File.Exists(Path.Combine(RepoRoot, entry))
                && !Directory.Exists(Path.Combine(RepoRoot, entry)))
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void ExcludeFromCodeCoverage_HasAJustificationComment()
    {
        var missing = new List<string>();
        foreach (var file in SourceFiles())
        {
            var lines = File.ReadAllLines(file);
            for (var index = 0; index < lines.Length; index++)
            {
                if (!lines[index].Contains("[ExcludeFromCodeCoverage]", StringComparison.Ordinal))
                {
                    continue;
                }

                var justified = false;
                for (var cursor = index - 1; cursor >= 0; cursor--)
                {
                    var text = lines[cursor].Trim();
                    if (!text.StartsWith("//", StringComparison.Ordinal))
                    {
                        break;
                    }

                    if (text.StartsWith("// coverage-exclusion:", StringComparison.Ordinal))
                    {
                        justified = true;
                        break;
                    }
                }

                if (!justified)
                {
                    missing.Add($"{Path.GetRelativePath(RepoRoot, file)}:{index + 1}");
                }
            }
        }

        Assert.Empty(missing);
    }

    private static IEnumerable<string> Entries()
        => File.ReadAllLines(ExclusionsPath)
            .Select(line => line.Split('#', 2)[0].Trim())
            .Where(line => line.Length > 0);

    private static bool IsLiteral(string entry)
        => !entry.Any(character => character is '*' or '?' or '[');

    private static IEnumerable<string> SourceFiles()
        => Directory.EnumerateFiles(Path.Combine(RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
}
