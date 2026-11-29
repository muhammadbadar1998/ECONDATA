namespace EconData.Web.Tests;

public class TestEnvironmentTests
{
    [Fact]
    public void OutputAndLakeDirectories_AreOutsideTheRepository()
    {
        var output = Environment.GetEnvironmentVariable("OUTPUT_DIR");
        var lake = Environment.GetEnvironmentVariable("ECONDATA_LAKE_DIR");

        Assert.False(string.IsNullOrWhiteSpace(output));
        Assert.False(string.IsNullOrWhiteSpace(lake));
        Assert.StartsWith(Path.GetTempPath(), output, StringComparison.Ordinal);
        Assert.StartsWith(Path.GetTempPath(), lake, StringComparison.Ordinal);
    }
}
