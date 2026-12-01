using System.Text.Json;
using EconData.Core.Chat;

namespace EconData.Tests;

public class ChatToolCallTests
{
    [Fact]
    public void FormatArgumentsUsesKeyValuePairsForObjects()
    {
        var arguments = JsonSerializer.SerializeToElement(new { entity = "USA", metric = "gdp_usd" });

        Assert.Equal("entity=\"USA\", metric=\"gdp_usd\"", ChatToolCallFormatting.FormatArguments(arguments));
    }

    [Fact]
    public void FormatArgumentsKeepsNonObjectValuesAsJson()
    {
        Assert.Equal("[\"USA\",\"DEU\"]", ChatToolCallFormatting.FormatArguments(JsonSerializer.SerializeToElement(new[] { "USA", "DEU" })));
        Assert.Equal("\"USA\"", ChatToolCallFormatting.FormatArguments(JsonSerializer.SerializeToElement("USA")));
        Assert.Equal(string.Empty, ChatToolCallFormatting.FormatArguments(default));
    }

    [Fact]
    public void FormatArgumentsRendersAnEmptyObjectAsEmptyText()
    {
        Assert.Equal(string.Empty, ChatToolCallFormatting.FormatArguments(JsonSerializer.SerializeToElement(new { })));
    }

    [Theory]
    [InlineData(ChatToolCallStatus.Ok, "ok")]
    [InlineData(ChatToolCallStatus.Invalid, "invalid")]
    [InlineData(ChatToolCallStatus.Failed, "failed")]
    public void FromRecordMapsStatusRowsAndError(ChatToolCallStatus status, string expected)
    {
        var arguments = JsonSerializer.SerializeToElement(new { metric = "gdp_usd" });
        var record = new ChatToolCallRecord("get_latest", arguments, status, 12, status == ChatToolCallStatus.Ok ? null : "bad");

        var dto = ChatToolCallMapper.FromRecord(record);

        Assert.Equal("get_latest", dto.Tool);
        Assert.Equal(expected, dto.Status);
        Assert.Equal(12, dto.Rows);
        Assert.Equal(status == ChatToolCallStatus.Ok ? null : "bad", dto.Error);
        Assert.Equal("gdp_usd", dto.Arguments.GetProperty("metric").GetString());
    }

    [Fact]
    public void FromRecordRejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => ChatToolCallMapper.FromRecord(null!));
    }
}
