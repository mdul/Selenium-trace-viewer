using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Firefox;
using SeleniumTraceViewer;

namespace DemoShop;

/// <summary>
/// Creates the browsers the samples run on. Drivers (and, if needed, Chrome or Firefox
/// themselves) are resolved by Selenium Manager, which ships with Selenium 4.
/// </summary>
/// <remarks>
/// Environment variables:
/// <list type="bullet">
/// <item><c>SAMPLE_BROWSERS</c>: comma-separated subset of chrome, edge, firefox (default: all).</item>
/// <item><c>SAMPLE_REQUIRE_BROWSERS=1</c>: fail instead of skipping when a selected browser can't start (used in CI).</item>
/// <item><c>SAMPLE_HEADED=1</c>: show the browser windows.</item>
/// <item><c>SAMPLE_INCLUDE_FAILING=1</c>: also run the test that fails on purpose.</item>
/// <item><c>SAMPLE_DRIVER_LOG_DIR</c>: write verbose chromedriver/msedgedriver logs to this folder.</item>
/// </list>
/// </remarks>
public static class Browsers
{
    public const string Chrome = "chrome", Edge = "edge", Firefox = "firefox";

    public static bool IncludeFailingDemos => Environment.GetEnvironmentVariable("SAMPLE_INCLUDE_FAILING") == "1";
    private static bool Headed => Environment.GetEnvironmentVariable("SAMPLE_HEADED") == "1";
    private static bool RequireAvailable => Environment.GetEnvironmentVariable("SAMPLE_REQUIRE_BROWSERS") == "1";

    /// <summary>Starts the browser, or throws <see cref="BrowserUnavailableException"/> so the test is skipped.</summary>
    public static IWebDriver Create(string browser)
    {
        var selected = Environment.GetEnvironmentVariable("SAMPLE_BROWSERS");
        if (!string.IsNullOrWhiteSpace(selected)
            && !selected.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Contains(browser, StringComparer.OrdinalIgnoreCase))
            throw new BrowserUnavailableException($"{browser} is not in SAMPLE_BROWSERS={selected}.");

        try
        {
            return browser switch
            {
                Chrome => new ChromeDriver(WithLog(ChromeDriverService.CreateDefaultService(), browser), Chromium(new ChromeOptions())),
                Edge => new EdgeDriver(WithLog(EdgeDriverService.CreateDefaultService(), browser), Chromium(new EdgeOptions())),
                // Network capture uses Chrome/Edge DevTools: Firefox traces have no network tab, everything else works.
                Firefox => new FirefoxDriver(FirefoxOptions()),
                _ => throw new ArgumentOutOfRangeException(nameof(browser), browser, "Use chrome, edge or firefox."),
            };
        }
        catch (Exception ex) when (!RequireAvailable && ex is WebDriverException or InvalidOperationException or NoSuchDriverException)
        {
            throw new BrowserUnavailableException($"{browser} could not be started: {ex.Message.Split('\n')[0]}", ex);
        }
    }

    /// <summary>
    /// With SAMPLE_DRIVER_LOG_DIR set (the Compatibility workflow does), chromedriver/msedgedriver
    /// write a verbose log per browser there, DevTools traffic included.
    /// </summary>
    private static T WithLog<T>(T service, string browser) where T : OpenQA.Selenium.Chromium.ChromiumDriverService
    {
        var dir = Environment.GetEnvironmentVariable("SAMPLE_DRIVER_LOG_DIR");
        if (string.IsNullOrEmpty(dir)) return service;
        Directory.CreateDirectory(dir);
        service.LogPath = Path.Combine(dir, $"{browser}-{DateTime.UtcNow:HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.log");
        service.EnableVerboseLogging = true;
        return service;
    }

    private static T Chromium<T>(T options) where T : OpenQA.Selenium.Chromium.ChromiumOptions
    {
        if (!Headed) options.AddArgument("--headless=new");
        options.AddArgument("--window-size=1280,800");
        options.AddArgument("--no-sandbox");
        options.AddArgument("--disable-dev-shm-usage");
        // No first-run pages or default-browser prompts on a fresh CI machine (Edge on Linux
        // once hung its first navigation in a new profile).
        options.AddArgument("--no-first-run");
        options.AddArgument("--no-default-browser-check");
        // No password manager. Chrome otherwise checks sign-ins against breach lists, and its
        // "change your password" warning (carol/secret is on one) takes the keyboard: typing in
        // the page silently does nothing, even headless. Found with this project's own traces.
        options.AddUserProfilePreference("credentials_enable_service", false);
        options.AddUserProfilePreference("profile.password_manager_enabled", false);
        options.AddUserProfilePreference("profile.password_manager_leak_detection", false);
        return options;
    }

    private static FirefoxOptions FirefoxOptions()
    {
        var options = new FirefoxOptions();
        if (!Headed) options.AddArgument("-headless");
        options.AddArgument("--width=1280");
        options.AddArgument("--height=800");
        return options;
    }
}

public sealed class BrowserUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
