using OpenQA.Selenium;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Finds open JavaScript dialogs (alert, confirm, prompt). A script, a screenshot or a DevTools
/// command makes the browser close an open dialog before the test can answer it, so the tracer
/// asks here before it sends one. Asking for the text leaves the dialog open.
/// </summary>
internal static class Dialogs
{
    /// <summary>The open dialog's text, "" if it has none, or null when no dialog is open.</summary>
    public static string? OpenText(IWebDriver driver)
    {
        try
        {
            // Straight to the executor: "no dialog" is the normal answer, and SwitchTo().Alert()
            // would throw an exception for it at every traced action.
            if (driver is WebDriver { SessionId: { } session } webDriver)
            {
                var response = webDriver.CommandExecutor.Execute(new Command(session, DriverCommand.GetAlertText, null));
                return response.Status == WebDriverResult.Success ? response.Value as string ?? "" : null;
            }
            return driver.SwitchTo().Alert().Text ?? "";
        }
        catch { return null; }
    }

    /// <summary>
    /// Call after a dialog was answered. A page can open its next dialog right away. Chrome and
    /// Edge know about it by the time they confirm the answer; Firefox doesn't, so give it a moment.
    /// </summary>
    public static void WaitForNext(IWebDriver driver)
    {
        if (driver is OpenQA.Selenium.Chromium.ChromiumDriver) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (OpenText(driver) == null && clock.ElapsedMilliseconds < 150) Thread.Sleep(10);
    }
}
