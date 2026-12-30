using OpenQA.Selenium;

namespace SeleniumTraceViewer;

/// <summary>Process-wide trace settings.</summary>
public static class SeleniumTrace
{
    /// <summary><c>off</c>, <c>on</c> or <c>retain-on-failure</c>. Overrides <see cref="TraceOptions.Mode"/>.</summary>
    public const string ModeVariable = "SELENIUM_TRACE_MODE";

    /// <summary><c>light</c> or <c>full</c>. Overrides <see cref="TraceOptions.Detail"/>.</summary>
    public const string DetailVariable = "SELENIUM_TRACE_DETAIL";

    /// <summary>Comma-separated names of recordings to capture, ignoring case.</summary>
    public const string RecordingsVariable = "SELENIUM_TRACE_RECORDINGS";

    /// <summary>Set to <c>on</c> to report capture problems to standard error.</summary>
    public const string DiagnosticsVariable = "SELENIUM_TRACE_DIAGNOSTICS";

    /// <summary>
    /// Output folder (tokens allowed). Overrides the folder of the built-in file storage;
    /// a custom <see cref="ITraceStorage"/> is not affected.
    /// </summary>
    public const string DirectoryVariable = "SELENIUM_TRACE_DIR";

    /// <summary>Names the test run. Overrides <see cref="TraceOptions.RunId"/>.</summary>
    public const string RunIdVariable = "SELENIUM_TRACE_RUN_ID";

    /// <summary>The run ID when none is set: the same for every trace of this process.</summary>
    internal static readonly string GeneratedRunId = Capture.IdGenerator.NewRunId();

    private static readonly object Gate = new();
    private static TraceOptions _defaults = new();

    /// <summary>
    /// Changes the defaults used by every driver traced afterwards. Call it once, before any
    /// driver is created, e.g. in a one-time setup or the driver factory.
    /// </summary>
    public static void Configure(Action<TraceOptions> configure)
    {
        if (configure == null) throw new ArgumentNullException(nameof(configure));
        lock (Gate)
        {
            var next = _defaults.Clone();
            configure(next);
            _defaults = next;
        }
    }

    /// <summary>Restores the built-in defaults.</summary>
    public static void ResetConfiguration()
    {
        lock (Gate) _defaults = new TraceOptions();
    }

    /// <summary>Defaults, then the per-driver delegate, then environment variables.</summary>
    internal static TraceOptions Resolve(Action<TraceOptions>? configure, Func<string, string?>? getVariable = null)
    {
        TraceOptions options;
        lock (Gate) options = _defaults.Clone();
        configure?.Invoke(options);
        options.ApplyEnvironment(getVariable ?? Environment.GetEnvironmentVariable);
        return options;
    }
}

public static class SeleniumTraceExtensions
{
    /// <summary>
    /// Wraps the driver so its actions are recorded. The trace is saved when the returned driver
    /// is quit or disposed. Calling it on a driver that is already traced returns that driver.
    /// </summary>
    public static TracedDriver WithTracing(this IWebDriver driver, Action<TraceOptions>? configure = null)
    {
        if (driver == null) throw new ArgumentNullException(nameof(driver));
        if (driver is TracedDriver traced) return traced;
        return new TracedDriver(driver, SeleniumTrace.Resolve(configure));
    }
}
