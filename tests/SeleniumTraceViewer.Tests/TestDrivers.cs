using OpenQA.Selenium.Chrome;

namespace SeleniumTraceViewer.Tests;

internal static class TestDrivers
{
    public static ChromeOptions HeadlessChromeOptions()
    {
        var options = new ChromeOptions();
        options.AddArgument("--headless=new");
        options.AddArgument("--window-size=1280,720");
        options.AddArgument("--no-sandbox");
        options.AddArgument("--disable-dev-shm-usage");
        return options;
    }

    /// <summary>
    /// Headless Chrome. With STV_DRIVER_LOG_DIR set (CI does), chromedriver writes a verbose log per
    /// driver there, DevTools traffic included, so a browser that hangs on CI can be diagnosed.
    /// </summary>
    public static ChromeDriver Chrome(ChromeOptions? options = null)
    {
        options ??= HeadlessChromeOptions();
        var logDir = Environment.GetEnvironmentVariable("STV_DRIVER_LOG_DIR");
        if (string.IsNullOrEmpty(logDir)) return new ChromeDriver(options);

        Directory.CreateDirectory(logDir);
        var name = string.Concat(TestContext.CurrentContext.Test.Name.Split(Path.GetInvalidFileNameChars()));
        var service = ChromeDriverService.CreateDefaultService();
        service.LogPath = Path.Combine(logDir, $"{name}-{Guid.NewGuid():N}".Substring(0, Math.Min(name.Length + 9, 100)) + ".log");
        service.EnableVerboseLogging = true;
        return new ChromeDriver(service, options);
    }

    public static string PageUrl(string page)
    {
        var dir = Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "Pages");
        return "file:///" + Path.GetFullPath(Path.Combine(dir, page)).Replace('\\', '/');
    }
}
