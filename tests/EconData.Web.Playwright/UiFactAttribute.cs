namespace EconData.Web.Playwright;

/// <summary>Marks a browser test that only runs when the UI harness is enabled.</summary>
public sealed class UiFactAttribute : FactAttribute
{
    public UiFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("ECONDATA_UI_TESTS") != "1")
        {
            Skip = "Browser tests are opt-in: run scripts/verify-ui.sh (installs Chromium, sets ECONDATA_UI_TESTS=1).";
        }
    }
}
