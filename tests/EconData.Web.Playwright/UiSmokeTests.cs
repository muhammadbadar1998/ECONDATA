using Microsoft.Playwright;
using Xunit;

namespace EconData.Web.Playwright;

/// <summary>
/// Browser-level checks for the behaviours that unit tests cannot see: virtualization,
/// push-driven job updates, and lazy/incremental Builder charts.
/// </summary>
public class UiSmokeTests : IClassFixture<WebAppServer>
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    private readonly WebAppServer _server;

    public UiSmokeTests(WebAppServer server)
    {
        _server = server;
    }

    [UiFact]
    public async Task Entities_VirtualizesLongList()
    {
        await using var context = await _server.Browser.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{_server.BaseUrl}/entities", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        var rows = page.Locator("table tbody tr:not([aria-hidden])");
        await rows.First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });

        Assert.InRange(await rows.CountAsync(), 1, 60);
        await page.GetByText("Showing 200 entities").First.WaitForAsync(
            new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });
    }

    [UiFact]
    public async Task Runner_PushesJobStatusWithoutReload()
    {
        await using var context = await _server.Browser.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{_server.BaseUrl}/runner", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        var badge = page.Locator("div.card-header:has-text('Status') span.badge");
        for (var attempt = 0; ; attempt++)
        {
            var start = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Check DB" });
            await start.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });
            await start.ClickAsync();
            try
            {
                await WaitForTerminalBadgeAsync(badge, TimeSpan.FromSeconds(20));
                return;
            }
            catch (TimeoutException) when (attempt < 1)
            {
                // The click may have landed before the circuit was interactive.
                await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
                await WaitForBlazorAsync(page);
            }
        }
    }

    [UiFact]
    public async Task Builder_LazyLoadsChartsAndReusesThemOnRefresh()
    {
        await using var context = await _server.Browser.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{_server.BaseUrl}/builder", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        var canvases = page.Locator("#dashboard-grid canvas");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await canvases.First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = 20_000 });
                break;
            }
            catch (TimeoutException) when (attempt < 1)
            {
                // Retry once: a dropped/reconnecting circuit would never run OnAfterRender.
                await page.ReloadAsync(new PageReloadOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
                await WaitForBlazorAsync(page);
            }
        }

        var before = await canvases.CountAsync();
        Assert.True(before > 0);

        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Refresh data" }).ClickAsync();
        await Task.Delay(2000);

        Assert.Equal(before, await canvases.CountAsync());
    }

    private static async Task WaitForBlazorAsync(IPage page)
    {
        await page.WaitForFunctionAsync(
            "() => !!window.Blazor",
            null,
            new PageWaitForFunctionOptions { Timeout = (float)Wait.TotalMilliseconds });
        await Task.Delay(750);
    }

    private static async Task<string> WaitForTerminalBadgeAsync(ILocator badge, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await badge.CountAsync() > 0)
            {
                var text = (await badge.First.TextContentAsync())?.Trim();
                if (text is "Succeeded" or "Failed" or "Cancelled")
                {
                    return text;
                }
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("Job status did not reach a terminal state.");
    }
}
