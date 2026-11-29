namespace EconData.Tests;

public sealed class TempNegativeGateTest
{
    [Xunit.Fact]
    public void DeliberateFailureForBranchProtectionCheck() => Xunit.Assert.Fail("negative gate probe");
}
