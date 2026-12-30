namespace SeleniumTraceViewer.Model;

public class TraceRun
{
    /// <summary>The test run this trace belongs to. Shared by all traces of the run (see <see cref="TraceOptions.RunId"/>).</summary>
    public string RunId { get; set; } = string.Empty;
    /// <summary>Unique for every trace, also when a test runs twice in one run.</summary>
    public string TraceId { get; set; } = string.Empty;
    /// <summary>The caller's own ID for the test (see <see cref="TraceOptions.TestId"/>). Empty when none was given.</summary>
    public string TestId { get; set; } = string.Empty;
    public string TestName { get; set; } = string.Empty;
    public string SuiteName { get; set; } = string.Empty;
    /// <summary>The name given to <see cref="TraceSession.Start(string)"/>, when only a piece was recorded.</summary>
    public string RecordingName { get; set; } = string.Empty;
    public string FrameworkName { get; set; } = string.Empty;
    public string SeleniumVersion { get; set; } = string.Empty;
    public string BrowserName { get; set; } = string.Empty;
    public string BrowserVersion { get; set; } = string.Empty;
    public string DriverName { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string Os { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public DateTimeOffset StartedAtUtc { get; set; }
    public DateTimeOffset? EndedAtUtc { get; set; }
    public string BaseUrl { get; set; } = string.Empty;
    public ViewportSize Viewport { get; set; } = new();
    public double DeviceScaleFactor { get; set; } = 1;
    public string UserAgent { get; set; } = string.Empty;
    public string TraceSchemaVersion { get; set; } = Export.TraceSchema.Version;
    public TraceStatus Status { get; set; }
    public TestOutcome TestOutcome { get; set; }
    public string? TestErrorMessage { get; set; }
    public string? TestStackTrace { get; set; }
    public string TraceDetail { get; set; } = string.Empty;
}

public class ViewportSize
{
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
}
