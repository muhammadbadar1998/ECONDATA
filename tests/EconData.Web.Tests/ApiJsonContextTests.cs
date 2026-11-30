using System.Text.Json;
using EconData.Core.Analytics;
using EconData.Web.Services;

namespace EconData.Web.Tests;

public class ApiJsonContextTests
{
    [Fact]
    public void SourceGenCoversCorrelationListAndLogArray()
    {
        var correlation = new List<CorrelationResult>
        {
            new("gdp_usd", "population", "2024-01-01", 3, 0.5),
        };

        var correlationJson = JsonSerializer.Serialize(correlation, ApiJsonContext.Default.ListCorrelationResult);
        var logJson = JsonSerializer.Serialize(Array.Empty<LogEntry>(), ApiJsonContext.Default.LogEntryArray);

        Assert.Contains("\"metric_code_1\"", correlationJson, StringComparison.Ordinal);
        Assert.Equal("[]", logJson);
    }
}
