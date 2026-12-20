using OpenQA.Selenium;

namespace SeleniumTraceViewer.Xunit;

/// <summary>
/// Optional helper for xUnit test classes: <see cref="Start"/> in the constructor, dispose it
/// in the class's <c>Dispose</c>, which quits the driver and saves the trace if it's kept.
/// Naming and the test's outcome work without it.
/// </summary>
public sealed class XUnitTraceFixture : IDisposable
{
    private TracedDriver? _driver;

    public TracedDriver Driver => _driver
        ?? throw new InvalidOperationException("Call Start first");

    public TracedDriver Start(IWebDriver driver, Action<TraceOptions>? configure = null)
        => _driver = driver.WithTracing(configure);

    public void Dispose()
    {
        if (_driver == null) return;
        try { _driver.Quit(); } catch { }
        _driver = null;
    }
}
