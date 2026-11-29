using System.Text.RegularExpressions;
using EconData.Cli;
using EconData.Core.Cli;

namespace EconData.Tests;

/// <summary>
/// Documentation drift guard: every <c>lake</c> subcommand and every top-level command or
/// flag written in a real <c>EconData.Cli</c> invocation in the shipped docs must exist.
/// Only invocation forms are matched, so prose and other tools' flags are ignored.
/// </summary>
public class DocCommandTests
{
    private static readonly string[] Docs =
    [
        "README.md",
        "CHANGELOG.md",
        "EXPLAINER.md",
        "AGENTS.md",
        Path.Combine("docs", "DEPLOY.md"),
        Path.Combine("docs", "DEV_GUIDE.md"),
    ];

    private static readonly Regex CliForm = new(@"--[ \t]+lake[ \t]+([a-z][a-z0-9-]*)", RegexOptions.Compiled);
    private static readonly Regex SpanForm = new(@"`lake[ \t]+([a-z][a-z0-9-]*)", RegexOptions.Compiled);
    private static readonly Regex Invocation = new(
        @"EconData\.Cli\b[^\n]*?\s--\s+(.+)$",
        RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex CommandToken = new(@"^([a-z][a-z0-9-]*)", RegexOptions.Compiled);
    private static readonly Regex FlagToken = new(@"--([a-z][a-z0-9-]*)", RegexOptions.Compiled);

    [Fact]
    public void DocumentedLakeSubcommands_AllExist()
    {
        var unknown = new List<string>();

        foreach (var doc in Docs)
        {
            var path = Path.Combine(TestPaths.RepoRoot, doc);
            if (!File.Exists(path))
            {
                continue;
            }

            var text = File.ReadAllText(path);
            foreach (Match match in CliForm.Matches(text).Concat(SpanForm.Matches(text)))
            {
                var command = match.Groups[1].Value;
                if (!LakeCommands.All.Contains(command))
                {
                    unknown.Add($"{doc}: lake {command}");
                }
            }
        }

        Assert.Empty(unknown);
    }

    [Fact]
    public void DocumentedCliCommandsAndFlags_AllExist()
    {
        var unknown = new List<string>();

        foreach (var doc in Docs)
        {
            var path = Path.Combine(TestPaths.RepoRoot, doc);
            if (File.Exists(path))
            {
                unknown.AddRange(FindUnknown(File.ReadAllText(path)).Select(item => $"{doc}: {item}"));
            }
        }

        Assert.Empty(unknown);
    }

    [Fact]
    public void GuardRejectsUnknownCommandAndFlag()
    {
        var unknown = FindUnknown("dotnet run --project src/EconData.Cli -- frobnicate --nope");

        Assert.Contains("command frobnicate", unknown);
        Assert.Contains("flag --nope", unknown);
    }

    [Fact]
    public void GuardAcceptsDocumentedInvocations()
    {
        Assert.Empty(FindUnknown("dotnet run --project src/EconData.Cli -c Release -- extract --metrics all --db"));
        Assert.Empty(FindUnknown("dotnet run --project src/EconData.Cli -- lake import-from-sqlite --write-silver"));
        Assert.Empty(FindUnknown("dotnet run --project src/EconData.Cli -- backup --to out.db"));
    }

    private static List<string> FindUnknown(string text)
    {
        var unknown = new List<string>();
        foreach (Match invocation in Invocation.Matches(text))
        {
            var rest = invocation.Groups[1].Value;

            var command = CommandToken.Match(rest);
            if (command.Success && !CliCommands.All.Contains(command.Groups[1].Value))
            {
                unknown.Add($"command {command.Groups[1].Value}");
            }

            foreach (Match flag in FlagToken.Matches(rest))
            {
                if (!CliFlags.All.Contains(flag.Groups[1].Value))
                {
                    unknown.Add($"flag --{flag.Groups[1].Value}");
                }
            }
        }

        return unknown;
    }

    [Fact]
    public void LakeCommandsExposeOrderAndUsage()
    {
        Assert.Equal(LakeCommands.Order, LakeCommands.All.ToList());
        Assert.Equal("init|status|build-gold|rebuild|import-from-sqlite", LakeCommands.Usage);
    }

    [Fact]
    public void LakeCommands_ContainsImplementedSubcommands()
    {
        Assert.Contains("init", LakeCommands.All);
        Assert.Contains("status", LakeCommands.All);
        Assert.Contains("build-gold", LakeCommands.All);
        Assert.Contains("rebuild", LakeCommands.All);
        Assert.Contains("import-from-sqlite", LakeCommands.All);
    }
}
