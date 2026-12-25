namespace SeleniumTraceViewer.Model;

public class TraceRun
{
    public string RunId { get; set; } = string.Empty;
    public string TestName { get; set; } = string.Empty;
    public string SuiteName { get; set; } = string.Empty;
    /// <summary>The name given to <see cref="TraceSession.Start"/>, when only a piece was recorded.</summary>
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
    public string TraceSchemaVersion { get; set; } = Export.TraceDocument.SchemaVersion;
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
