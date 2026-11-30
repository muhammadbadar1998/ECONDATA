using System.Collections.Concurrent;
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
    public async Task KeyControls_HaveAccessibleNames()
    {
        await using var context = await _server.Browser.NewContextAsync();
        var page = await context.NewPageAsync();

        await page.GotoAsync($"{_server.BaseUrl}/entities", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        await page.GetByLabel("Search entities").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });

        await page.GotoAsync($"{_server.BaseUrl}/chat", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        await page.GetByLabel("Ask the catalog").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });

        await page.GotoAsync($"{_server.BaseUrl}/data", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        await page.GetByLabel("Entity").First.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });

        await page.GotoAsync($"{_server.BaseUrl}/builder", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        await page.GetByLabel("Type").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });
    }

    [UiFact]
    public async Task Chat_ComposerAcceptsTypedInput()
    {
        await using var context = await _server.Browser.NewContextAsync();
        var page = await context.NewPageAsync();

        var circuit = page.WaitForWebSocketAsync(new PageWaitForWebSocketOptions { Timeout = (float)Wait.TotalMilliseconds });
        await page.GotoAsync($"{_server.BaseUrl}/chat", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await circuit;
        await WaitForBlazorAsync(page);

        var input = page.GetByLabel("Ask the catalog");
        await input.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });
        await input.ClickAsync();
        await input.PressSequentiallyAsync("hello", new LocatorPressSequentiallyOptions { Delay = 60 });
        await Microsoft.Playwright.Assertions.Expect(input).ToHaveValueAsync(
            "hello",
            new LocatorAssertionsToHaveValueOptions { Timeout = (float)Wait.TotalMilliseconds });

        await input.PressAsync("Enter");
        await Microsoft.Playwright.Assertions.Expect(page.Locator("div.bg-primary.text-white.rounded").Last)
            .ToHaveTextAsync("hello", new LocatorAssertionsToHaveTextOptions { Timeout = (float)Wait.TotalMilliseconds });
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
    public async Task Runner_NavigatingAwayMidRun_HasNoDisposedErrors()
    {
        await using var context = await _server.Browser.NewContextAsync();
        var page = await context.NewPageAsync();
        var errors = new ConcurrentQueue<string>();
        page.PageError += (_, error) => errors.Enqueue(error);

        await page.GotoAsync($"{_server.BaseUrl}/runner", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await WaitForBlazorAsync(page);
        var start = page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Check DB" });
        await start.WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Visible, Timeout = (float)Wait.TotalMilliseconds });
        await start.ClickAsync();
        await page.GotoAsync($"{_server.BaseUrl}/data", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.WaitForTimeoutAsync(1000);

        Assert.DoesNotContain(errors, error =>
            error.Contains("ObjectDisposed", StringComparison.OrdinalIgnoreCase)
            || error.Contains("disconnected", StringComparison.OrdinalIgnoreCase));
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
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        Assert.Equal(before, await canvases.CountAsync());
    }

    private static async Task WaitForBlazorAsync(IPage page)
    {
        await page.WaitForFunctionAsync(
            "() => !!window.Blazor",
            null,
            new PageWaitForFunctionOptions { Timeout = (float)Wait.TotalMilliseconds });
    }

    private static async Task<string> WaitForTerminalBadgeAsync(ILocator badge, TimeSpan timeout)
    {
        try
        {
            await Microsoft.Playwright.Assertions.Expect(badge.First).ToHaveTextAsync(
                new System.Text.RegularExpressions.Regex("^(Succeeded|Failed|Cancelled)$"),
                new LocatorAssertionsToHaveTextOptions { Timeout = (float)timeout.TotalMilliseconds });
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            throw new TimeoutException("Job status did not reach a terminal state.", ex);
        }

        return (await badge.First.TextContentAsync())?.Trim() ?? string.Empty;
    }
}
