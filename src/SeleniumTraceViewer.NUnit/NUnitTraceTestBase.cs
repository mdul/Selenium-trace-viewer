using NUnit.Framework;
using OpenQA.Selenium;

namespace SeleniumTraceViewer.NUnit;

/// <summary>
/// Optional base class: creates a traced driver before each test and quits it after. Naming,
/// the test's outcome and attaching the trace work without it; it only saves the driver
/// set-up code. Override <see cref="ConfigureTrace"/> to change options for these tests.
/// </summary>
public abstract class NUnitTraceTestBase
{
    private TracedDriver? _driver;

    protected TracedDriver Driver => _driver
        ?? throw new InvalidOperationException("Test has not started yet");

    protected abstract IWebDriver CreateDriver();

    /// <summary>Adjusts the options on top of <see cref="SeleniumTrace.Configure"/> defaults.</summary>
    protected virtual void ConfigureTrace(TraceOptions options) { }

    [SetUp]
    public virtual void TraceSetUp() => _driver = CreateDriver().WithTracing(ConfigureTrace);

    /// <summary>Quits the driver, which saves the trace if it's kept.</summary>
    [TearDown]
    public virtual void TraceTearDown()
    {
        if (_driver == null) return;
        try { _driver.Quit(); } catch { }
        _driver = null;
    }
}
