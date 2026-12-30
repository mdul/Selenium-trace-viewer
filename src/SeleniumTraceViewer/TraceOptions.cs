namespace SeleniumTraceViewer;

/// <summary>When a trace is recorded and kept.</summary>
public enum TraceMode
{
    /// <summary>Nothing is recorded; the traced driver only passes calls through.</summary>
    Off,
    /// <summary>Every trace is saved.</summary>
    On,
    /// <summary>
    /// The trace is saved only for failed tests. With a test-framework adapter (or an explicit
    /// <see cref="TraceSession.SetTestResult"/>) the real test outcome decides. Without one, the
    /// trace is kept when a Selenium action failed and was not recovered by a later successful
    /// retry of the same action (as happens while a <c>WebDriverWait</c> polls).
    /// </summary>
    RetainOnFailure,
}

/// <summary>How much browser state is captured per action.</summary>
public enum TraceDetail
{
    /// <summary>
    /// One DOM snapshot and one screenshot after each action that can change the page (or at
    /// the failure). Element lookups capture nothing unless they fail. The command log, console
    /// and network are always recorded.
    /// </summary>
    Light,
    /// <summary>Before, action and after snapshots and screenshots for every action.</summary>
    Full,
}

/// <summary>The outcome of the test a trace belongs to, as reported by the test framework.</summary>
public enum TestOutcome { Unknown, Passed, Failed, Skipped }

/// <summary>
/// Settings for recording traces. Set process-wide defaults with
/// <see cref="SeleniumTrace.Configure"/> and override them per driver with
/// <see cref="SeleniumTraceExtensions.WithTracing"/>. Environment variables override both
/// (see <see cref="SeleniumTrace.ModeVariable"/>).
/// </summary>
public sealed class TraceOptions
{
    /// <summary>The default output folder, relative to the test's working directory.</summary>
    public const string DefaultDirectory = "selenium-traces";

    public TraceMode Mode { get; set; } = TraceMode.RetainOnFailure;
    public TraceDetail Detail { get; set; } = TraceDetail.Light;

    /// <summary>
    /// Record from the moment the driver is traced (default). Set to false to record only what's
    /// between <see cref="TraceSession.Start(string)"/> and <see cref="TraceSession.Stop"/>.
    /// </summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// When nonempty, capture only explicitly started recordings with these names (case-insensitive).
    /// This also suppresses automatic recording. SELENIUM_TRACE_RECORDINGS overrides the set.
    /// </summary>
    public ISet<string> RecordingNames { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Optional destination for capture diagnostics, for example <c>Console.Error.WriteLine</c>.
    /// Messages omit page data, input values, URLs and exception messages.
    /// </summary>
    public Action<string>? DiagnosticLog { get; set; }

    internal bool DetailFromEnvironment { get; private set; }

    /// <summary>Also write a self-contained <c>.html</c> viewer next to the <c>.trace.zip</c>.</summary>
    public bool ExportHtml { get; set; }

    /// <summary>
    /// The test name used for the file name and shown in the viewer. When null it is taken from
    /// the test method that issued the first traced action.
    /// </summary>
    public string? TestName { get; set; }

    /// <summary>The test class (or suite). When null it is taken like <see cref="TestName"/>.</summary>
    public string? ClassName { get; set; }

    /// <summary>
    /// Your own ID for the test, e.g. a test case number or a parameter: any text. It's kept next to
    /// the test's name, not instead of it, and doesn't have to be unique. Use
    /// <see cref="TraceSession.SetTestId"/> when it isn't known yet when the driver is created.
    /// </summary>
    public string? TestId { get; set; }

    /// <summary>
    /// Names the test run, e.g. <c>nightly-2026-12-26</c> or a build number. All traces of a run share
    /// it. When null, one is generated for the process. Set it (or <c>SELENIUM_TRACE_RUN_ID</c>) when a
    /// run consists of several test projects: each is a process of its own.
    /// </summary>
    public string? RunId { get; set; }

    public string? FrameworkName { get; set; }

    public bool CaptureScreenshots { get; set; } = true;
    public bool CaptureDomSnapshots { get; set; } = true;
    public bool CaptureConsole { get; set; } = true;

    /// <summary>
    /// Record network requests (Chrome/Edge). Uses the browser's DevTools connection;
    /// no driver options are needed.
    /// </summary>
    public bool CaptureNetwork { get; set; } = true;

    /// <summary>
    /// Source file paths in the trace are made relative to this folder, so traces don't reveal
    /// local disk layout. Null (default): the nearest folder above the test file that contains
    /// <c>.git</c>, a <c>.sln</c> or a <c>.slnx</c>. Files outside it are reduced to their name.
    /// </summary>
    public string? SourceRoot { get; set; }

    /// <summary>Record absolute source paths instead (see <see cref="SourceRoot"/>).</summary>
    public bool KeepFullSourcePaths { get; set; }

    /// <summary>Record the computer name in the trace. Off by default: traces get shared.</summary>
    public bool IncludeMachineName { get; set; }

    /// <summary>
    /// Mask sensitive text by default. Screenshots and binary assets can still contain private data.
    /// When on:
    /// <list type="bullet">
    /// <item>values of <see cref="SensitiveElements"/> (password inputs by default) are masked in DOM snapshots,</item>
    /// <item>text typed into them is masked in actions and the WebDriver log, and removed from
    /// saved text (request bodies, console, page text, error messages) if it's at least 4 characters,</item>
    /// <item>raw Actions payloads are masked because focus can move during a sequence,</item>
    /// <item><see cref="SensitiveHeaders"/> and cookie values are masked.</item>
    /// </list>
    /// Screenshots are not altered: browsers draw password fields as dots, other fields as typed.
    /// </summary>
    public bool RedactSecrets { get; set; } = true;

    /// <summary>CSS selectors for elements whose values are secret. Default: <c>input[type=password]</c>.</summary>
    public IList<string> SensitiveElements { get; private set; } = new List<string> { "input[type=password]" };

    /// <summary>Request and response headers whose values are masked (case-insensitive).</summary>
    public IList<string> SensitiveHeaders { get; private set; } = new List<string>
    {
        "Authorization", "Proxy-Authorization", "Cookie", "Set-Cookie", "X-Api-Key", "X-Auth-Token", "X-CSRF-Token", "X-XSRF-Token",
    };

    /// <summary>Values to mask in trace text. Applied even when <see cref="RedactSecrets"/> is off.</summary>
    public IList<string> RedactedValues { get; private set; } = new List<string>();

    /// <summary>
    /// Masks matching text in saved trace data, CSS, SVG and test names used in paths.
    /// Screenshots, opaque binary resources and transformed values can still contain private data.
    /// </summary>
    public TraceOptions Redact(params string[] values)
    {
        foreach (var v in values ?? [])
            if (!string.IsNullOrEmpty(v)) RedactedValues.Add(v);
        return this;
    }

    /// <summary>
    /// Write one line about each test whose trace isn't kept, so a run's folder also shows what
    /// passed. The lines go to a <c>.tests.jsonl</c> file in the folder the trace would have been
    /// saved in. Applies to the built-in file storage.
    /// </summary>
    public bool RecordResults { get; set; } = true;

    /// <summary>Print where each saved trace was written to standard output.</summary>
    public bool PrintLocation { get; set; } = true;

    /// <summary>Where traces are saved. Defaults to <see cref="DefaultDirectory"/>.</summary>
    public ITraceStorage Storage { get; set; } = new FileSystemTraceStorage(DefaultDirectory);

    /// <summary>
    /// Saves traces in a folder. The path may contain tokens: <c>{TestName}</c>, <c>{ClassName}</c>,
    /// <c>{TestId}</c>, <c>{Outcome}</c>, <c>{Date}</c>, <c>{Time}</c>, <c>{RunId}</c>,
    /// <c>{TraceId}</c>, <c>{Browser}</c>.
    /// Relative paths resolve against the current working directory.
    /// </summary>
    public TraceOptions SaveTo(string directory)
    {
        Storage = new FileSystemTraceStorage(directory);
        return this;
    }

    /// <summary>Saves traces in the folder the delegate returns for each trace.</summary>
    public TraceOptions SaveTo(Func<TraceInfo, string> directory)
    {
        Storage = new FileSystemTraceStorage(directory);
        return this;
    }

    /// <summary>Saves traces through a custom storage provider.</summary>
    public TraceOptions UseStorage(ITraceStorage storage)
    {
        Storage = storage ?? throw new ArgumentNullException(nameof(storage));
        return this;
    }

    internal TraceOptions Clone()
    {
        var copy = (TraceOptions)MemberwiseClone();
        copy.RecordingNames = new HashSet<string>(RecordingNames, StringComparer.OrdinalIgnoreCase);
        copy.SensitiveElements = new List<string>(SensitiveElements);
        copy.SensitiveHeaders = new List<string>(SensitiveHeaders);
        copy.RedactedValues = new List<string>(RedactedValues);
        return copy;
    }

    /// <summary>Applies the SELENIUM_TRACE_* environment variables on top of these settings.</summary>
    internal void ApplyEnvironment(Func<string, string?> getVariable)
    {
        var mode = getVariable(SeleniumTrace.ModeVariable)?.Trim().ToLowerInvariant();
        Mode = mode switch
        {
            null or "" => Mode,
            "off" or "false" or "0" => TraceMode.Off,
            "on" or "true" or "1" or "always" => TraceMode.On,
            "retain-on-failure" or "retainonfailure" or "on-failure" or "failed" => TraceMode.RetainOnFailure,
            _ => throw new InvalidOperationException(
                $"{SeleniumTrace.ModeVariable}='{mode}' is not valid. Use off, on or retain-on-failure."),
        };

        var detail = getVariable(SeleniumTrace.DetailVariable)?.Trim().ToLowerInvariant();
        Detail = detail switch
        {
            null or "" => Detail,
            "light" => TraceDetail.Light,
            "full" => TraceDetail.Full,
            _ => throw new InvalidOperationException(
                $"{SeleniumTrace.DetailVariable}='{detail}' is not valid. Use light or full."),
        };

        DetailFromEnvironment = !string.IsNullOrEmpty(detail);

        var names = getVariable(SeleniumTrace.RecordingsVariable);
        if (!string.IsNullOrWhiteSpace(names))
        {
            RecordingNames.Clear();
            foreach (var name in names!.Split(','))
                if (!string.IsNullOrWhiteSpace(name)) RecordingNames.Add(name.Trim());
            if (RecordingNames.Count == 0)
                throw new InvalidOperationException($"{SeleniumTrace.RecordingsVariable} needs at least one recording name.");
        }

        DiagnosticLog = getVariable(SeleniumTrace.DiagnosticsVariable)?.Trim().ToLowerInvariant() switch
        {
            null or "" => DiagnosticLog,
            "on" or "true" or "1" => Console.Error.WriteLine,
            "off" or "false" or "0" => null,
            _ => throw new InvalidOperationException($"{SeleniumTrace.DiagnosticsVariable} must be on or off."),
        };

        var runId = getVariable(SeleniumTrace.RunIdVariable);
        if (!string.IsNullOrWhiteSpace(runId)) RunId = runId;

        // A custom storage provider (e.g. cloud) is left alone: the variable only redirects local output.
        var dir = getVariable(SeleniumTrace.DirectoryVariable);
        if (!string.IsNullOrWhiteSpace(dir) && Storage is FileSystemTraceStorage fs)
            Storage = fs.WithDirectory(dir!.Trim());
    }
}
