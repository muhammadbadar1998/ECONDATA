using EconData.Cli;

namespace EconData.Tests;

public class CliCommandsTests
{
    [Fact]
    public void DescriptionsCoverEveryCommandInOrder()
    {
        Assert.Equal(CliCommands.Descriptions.Select(entry => entry.Command), CliCommands.All);
    }

    [Fact]
    public void EveryDescriptionIsNonEmptyAndTheCommandListIsUnique()
    {
        Assert.All(CliCommands.Descriptions, entry => Assert.False(string.IsNullOrWhiteSpace(entry.Description)));
        Assert.Equal(CliCommands.Descriptions.Count, CliCommands.All.Distinct(StringComparer.Ordinal).Count());
    }
}
