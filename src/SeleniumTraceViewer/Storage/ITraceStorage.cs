namespace SeleniumTraceViewer;

/// <summary>
/// Saves finished traces. The built-in <see cref="FileSystemTraceStorage"/> writes to a folder;
/// implement this to send traces elsewhere (a storage account, a share, a CI artifact API).
/// </summary>
public interface ITraceStorage
{
    /// <summary>
    /// Called once for each trace that is kept. Exceptions are caught and reported: a storage
    /// failure never fails the test.
    /// </summary>
    Task<StoredTrace> SaveAsync(TraceArtifact artifact, CancellationToken cancellationToken = default);
}

/// <summary>Where a trace ended up: file paths or URLs.</summary>
public sealed class StoredTrace
{
    public StoredTrace(string traceLocation, string? viewerLocation = null)
    {
        TraceLocation = traceLocation;
        ViewerLocation = viewerLocation;
    }

    /// <summary>The <c>.trace.zip</c>.</summary>
    public string TraceLocation { get; }

    /// <summary>The <c>.html</c> viewer, when <see cref="TraceOptions.ExportHtml"/> is on.</summary>
    public string? ViewerLocation { get; }

    public override string ToString() => ViewerLocation ?? TraceLocation;
}

/// <summary>Facts about a trace, for naming and filing it.</summary>
public sealed class TraceInfo
{
    public string TestName { get; internal set; } = "";
    public string ClassName { get; internal set; } = "";
    /// <summary>The name given to <see cref="TraceSession.Start(string)"/>. Empty for a whole test.</summary>
    public string RecordingName { get; internal set; } = "";
    public TestOutcome Outcome { get; internal set; }
    /// <summary>True when the test failed, or (outcome unknown) a Selenium action failed for good.</summary>
    public bool Failed { get; internal set; }
    public DateTimeOffset StartedAt { get; internal set; }
    /// <summary>The test run, shared by all its traces (see <see cref="TraceOptions.RunId"/>).</summary>
    public string RunId { get; internal set; } = "";
    /// <summary>Unique for every trace.</summary>
    public string TraceId { get; internal set; } = "";
    /// <summary>The caller's own ID for the test (see <see cref="TraceOptions.TestId"/>), or empty.</summary>
    public string TestId { get; internal set; } = "";
    public string Browser { get; internal set; } = "";
}

/// <summary>A finished trace, handed to <see cref="ITraceStorage.SaveAsync"/>.</summary>
public sealed class TraceArtifact
{
    private readonly string _tracePath;
    private readonly string? _htmlPath;

    internal TraceArtifact(TraceInfo info, string name, string tracePath, string? htmlPath)
    {
        Info = info;
        Name = name;
        _tracePath = tracePath;
        _htmlPath = htmlPath;
    }

    public TraceInfo Info { get; }

    /// <summary>A file-name-safe base name, e.g. <c>LoginTests.UserCanLogIn</c> (no extension).</summary>
    public string Name { get; }

    public bool HasViewer => _htmlPath != null;

    /// <summary>The <c>.trace.zip</c> content. The caller disposes the stream.</summary>
    public Stream OpenTrace() => File.OpenRead(_tracePath);

    /// <summary>The <c>.html</c> viewer content, or null when HTML export is off.</summary>
    public Stream? OpenViewer() => _htmlPath != null ? File.OpenRead(_htmlPath) : null;
}
