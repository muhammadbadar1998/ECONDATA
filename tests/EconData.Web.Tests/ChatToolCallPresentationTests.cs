using EconData.Web.Services;

namespace EconData.Web.Tests;

public class ChatToolCallPresentationTests
{
    [Theory]
    [InlineData("ok", "bg-success")]
    [InlineData("invalid", "bg-warning text-dark")]
    [InlineData("failed", "bg-danger")]
    [InlineData("other", "bg-secondary")]
    [InlineData(null, "bg-secondary")]
    public void BadgeClassMapsEveryStatus(string? status, string expected)
    {
        Assert.Equal(expected, ChatToolCallPresentation.BadgeClass(status));
    }

    [Theory]
    [InlineData(1, "1 row")]
    [InlineData(2, "2 rows")]
    [InlineData(453, "453 rows")]
    [InlineData(0, "no rows")]
    [InlineData(null, "no rows")]
    public void RowsLabelHandlesSingularPluralAndEmpty(int? rows, string expected)
    {
        Assert.Equal(expected, ChatToolCallPresentation.RowsLabel(rows));
    }
}
