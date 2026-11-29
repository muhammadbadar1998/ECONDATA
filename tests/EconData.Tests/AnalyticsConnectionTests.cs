using EconData.Core.Analytics;

namespace EconData.Tests;

public class AnalyticsConnectionTests
{
    [Fact]
    public void RewritesWholeNamedPlaceholders()
    {
        var matched = new List<string>();

        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT * FROM t WHERE metric = @metric AND entity = @entity",
            new[] { "@metric", "@entity" },
            matched);

        Assert.Equal("SELECT * FROM t WHERE metric = ? AND entity = ?", sql);
        Assert.Equal(new[] { "@metric", "@entity" }, matched);
    }

    [Fact]
    public void DoesNotRewritePrefixOfLongerParameter()
    {
        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT @metric1, @metric",
            new[] { "@metric", "@metric1" });

        Assert.Equal("SELECT ?, ?", sql);
    }

    [Fact]
    public void LeavesStringLiteralsUntouched()
    {
        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT '@metric' AS literal, @metric AS value",
            new[] { "@metric" });

        Assert.Equal("SELECT '@metric' AS literal, ? AS value", sql);
    }

    [Fact]
    public void LeavesEscapedQuotesAndQuotedIdentifiersUntouched()
    {
        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT 'it''s @metric', \"@metric\" FROM t WHERE x = @metric",
            new[] { "@metric" });

        Assert.Equal("SELECT 'it''s @metric', \"@metric\" FROM t WHERE x = ?", sql);
    }

    [Fact]
    public void LeavesLineCommentsUntouched()
    {
        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT 1 -- @metric is documentation\nWHERE x = @metric",
            new[] { "@metric" });

        Assert.Equal("SELECT 1 -- @metric is documentation\nWHERE x = ?", sql);
    }

    [Fact]
    public void RepeatedParameterBecomesOneMarkerPerOccurrence()
    {
        var matched = new List<string>();

        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT @metric, @metric",
            new[] { "@metric" },
            matched);

        Assert.Equal("SELECT ?, ?", sql);
        Assert.Equal(new[] { "@metric", "@metric" }, matched);
    }

    [Fact]
    public void LeavesDoubleColonCastUntouched()
    {
        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT val::DOUBLE FROM t WHERE metric = @metric",
            new[] { "@metric" });

        Assert.Equal("SELECT val::DOUBLE FROM t WHERE metric = ?", sql);
    }

    [Fact]
    public void SupportsDollarAndColonParameterSigils()
    {
        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT $metric, :entity, @limit",
            new[] { "$metric", ":entity", "@limit" });

        Assert.Equal("SELECT ?, ?, ?", sql);
    }

    [Fact]
    public void UnknownTokensArePreserved()
    {
        var sql = AnalyticsConnection.Command.ToPositional(
            "SELECT @known, @unknown",
            new[] { "@known" });

        Assert.Equal("SELECT ?, @unknown", sql);
    }
}
