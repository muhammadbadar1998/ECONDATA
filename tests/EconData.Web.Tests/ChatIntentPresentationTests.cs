using EconData.Web.Services;

namespace EconData.Web.Tests;

public class ChatIntentPresentationTests
{
    [Theory]
    [InlineData("objective", true)]
    [InlineData("Objective", true)]
    [InlineData("OBJECTIVE", true)]
    [InlineData("subjective", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsObjective_IsCaseInsensitive(string? intent, bool expected)
    {
        Assert.Equal(expected, ChatIntentPresentation.IsObjective(intent));
    }

    [Theory]
    [InlineData("objective", "bg-info")]
    [InlineData("Objective", "bg-info")]
    [InlineData("subjective", "bg-success")]
    [InlineData(null, "bg-success")]
    public void BadgeClass_UsesInfoOnlyForObjective(string? intent, string expected)
    {
        Assert.Equal(expected, ChatIntentPresentation.BadgeClass(intent));
    }
}
