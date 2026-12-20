using OpenQA.Selenium;
using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Export;
using SeleniumTraceViewer.Frameworks;
using SeleniumTraceViewer.Model;
using System.Collections.Concurrent;

namespace SeleniumTraceViewer;

/// <summary>
/// The recording behind a <see cref="TracedDriver"/>. Quitting or disposing the driver stops capture.
/// A framework hook can finalize retention later when the test result is known.
/// </summary>
public sealed class TraceSession
{
    private static readonly ConcurrentDictionary<TraceSession, byte> Active = new();
    private static int _exitHookInstalled;

    private readonly object _gate = new();
    private readonly IWebDriver _driver;
    private readonly Redactor _redactor;
    private readonly List<StoredTrace> _saved = new();
    private bool _stopped;
    private bool _awaitingResult;

    // The test that created the driver, and the test the current recording belongs to. They
    // differ for a driver shared by several tests: each test then gets its own trace.
    private readonly TestIdentity? _owner;
    private TestIdentity? _segmentTest;

    // The current recording ("segment"): one per test for shared drivers, otherwise one.
    private string? _workDir;
    private TestOutcome _outcome;
    private string? _errorMessage;
    private string? _stackTrace;
    private Func<TestResultInfo?>? _laterResult; // the segment's test has ended; its result may come later
    private bool _segmentEnded;

    internal TraceOptions Options { get; }
    internal DomSnapshotCollector Dom { get; } = new();
    internal ConsoleCollector Console { get; } = new();
    internal NetworkCollector Network { get; } = new();
    internal ScreenshotTaker Screenshots { get; } = new();
    internal SourcePaths SourcePaths { get; }

    /// <summary>
    /// What's being recorded. For a driver shared by several tests (with a test-framework
    /// package), this is the current test's part.
    /// </summary>
    public TraceContext Context { get; private set; }

    public TraceMode Mode => Options.Mode;
    public TraceDetail Detail => Options.Detail;

    /// <summary>True while the session is capturing browser actions.</summary>
    public bool IsRecording => Options.Mode != TraceMode.Off && !_stopped;

    /// <summary>Where the most recent trace was saved. Null if none was saved.</summary>
    public StoredTrace? Result { get; private set; }

    /// <summary>
    /// Every trace saved by this driver. One, unless the driver is shared by several tests and
    /// a test-framework package splits its recording into one trace per test.
    /// </summary>
    public IReadOnlyList<StoredTrace> SavedTraces { get { lock (_saved) return _saved.ToArray(); } }

    /// <summary>Set when saving failed. The trace zip is then left in the temp folder.</summary>
    public Exception? SaveError { get; private set; }

    internal TraceSession(IWebDriver driver, TraceOptions options)
    {
        _driver = driver;
        Options = options;
        SourcePaths = new SourcePaths(options.SourceRoot, options.KeepFullSourcePaths);
        _redactor = options.Mode == TraceMode.Off ? Redactor.None : new Redactor(options);
        _owner = TestFrameworks.CurrentTest;
        _segmentTest = _owner;

        if (options.Mode == TraceMode.Off)
        {
            Context = new TraceContext(NewRun(), Path.Combine(Path.GetTempPath(), "selenium-trace-viewer", "off"), createDirectory: false);
            return;
        }

        Context = NewContext(previous: null);
        using (Context.BeginInternal())
        {
            CommandLogExecutor.TryAttach(driver, Context);
            if (options.CaptureNetwork) Network.Start(driver);
            if (options.CaptureConsole) Console.InstallOnNewDocuments(driver);
        }

        Active[this] = 0;
        TestFrameworks.Register(this);
        if (Interlocked.Exchange(ref _exitHookInstalled, 1) == 0)
            AppDomain.CurrentDomain.ProcessExit += (_, _) => StopAll();
    }

    private TraceRun NewRun()
    {
        // An explicit name applies to the driver's own test; a shared driver's later traces
        // are named after the tests they belong to.
        var test = _segmentTest;
        var useOptions = test == null || test.Id == _owner?.Id;
        return new TraceRun
        {
            RunId = IdGenerator.NewRunId(),
            TestName = (useOptions ? Options.TestName : null) ?? test?.Name ?? "",
            SuiteName = (useOptions ? Options.ClassName : null) ?? test?.ClassName ?? "",
            FrameworkName = Options.FrameworkName ?? test?.Framework ?? TestFrameworks.Adapter?.FrameworkName ?? "",
            StartedAtUtc = Clock.UtcNow(),
            MachineName = Options.IncludeMachineName ? Environment.MachineName : "",
            Platform = Environment.OSVersion.Platform.ToString(),
            Os = Environment.OSVersion.VersionString,
            TraceDetail = Options.Detail.ToString(),
            SeleniumVersion = typeof(IWebDriver).Assembly.GetName().Version?.ToString() ?? "",
        };
    }

    private TraceContext NewContext(TraceContext? previous)
    {
        var run = NewRun();
        _workDir = Path.Combine(Path.GetTempPath(), "selenium-trace-viewer", run.RunId.Replace("run-", ""));
        // Ids continue across a shared driver's traces, so pages (windows) keep their ids.
        var context = new TraceContext(run, Path.Combine(_workDir, "resources"), ids: previous?.Ids) { Redactor = _redactor };
        if (previous == null)
        {
            PopulateBrowserInfo(_driver, run);
        }
        else
        {
            run.BrowserName = previous.Run.BrowserName;
            run.BrowserVersion = previous.Run.BrowserVersion;
            context.CurrentPageId = previous.CurrentPageId;
            foreach (var page in previous.Pages) context.AddPage(page);
        }
        _outcome = TestOutcome.Unknown;
        _errorMessage = null;
        _stackTrace = null;
        _laterResult = null;
        _segmentEnded = false;
        return context;
    }

    /// <summary>
    /// Records the test's outcome. With <see cref="TraceMode.RetainOnFailure"/> this decides
    /// whether the trace is kept; the message is shown in the viewer. The test-framework
    /// packages report it for you.
    /// </summary>
    public void SetTestResult(TestOutcome outcome, string? message = null, string? stackTrace = null)
    {
        _outcome = outcome;
        _errorMessage = message;
        _stackTrace = SourcePaths.CleanStackTrace(stackTrace);
    }

    /// <summary>Names the trace, when the name isn't known at <c>WithTracing</c> time.</summary>
    public void SetTestName(string testName, string? className = null)
    {
        Context.Run.TestName = testName ?? "";
        if (className != null) Context.Run.SuiteName = className;
    }

    /// <summary>
    /// Called before each traced action. When a shared driver is used by a different test than
    /// the one its recording belongs to, the recording moves on to that test.
    /// </summary>
    internal void BeforeAction()
    {
        if (TestFrameworks.Adapter == null) return;
        var current = TestFrameworks.CurrentTest;
        if (_segmentEnded && current?.Id != _segmentTest?.Id)
        {
            // The previous test ended without a result at the time: save its part now.
            Rotate(current);
            return;
        }
        if (current == null || current.Id == _segmentTest?.Id) return;

        if (_segmentTest != null && Context.Actions.Count > 0)
        {
            // The previous test didn't report its end (no hook): save its part as it is.
            Rotate(current);
            return;
        }
        // Actions from before any test (e.g. a fixture's setup) become part of this test's trace.
        _segmentTest = current;
        Context.Run.TestName = current.Name;
        Context.Run.SuiteName = current.ClassName ?? "";
        if (string.IsNullOrEmpty(Context.Run.FrameworkName)) Context.Run.FrameworkName = current.Framework;
    }

    /// <summary>A test has finished (see <c>TestFrameworks.TestFinished</c>).</summary>
    internal void OnTestFinished(TestIdentity test, Func<TestResultInfo?> result)
    {
        if (_segmentTest is not { } current || current.Id != test.Id || current.Framework != test.Framework) return;
        lock (_gate)
        {
            if (_segmentTest != current) return;
            if (_awaitingResult)
            {
                if (SafeResult(result) is { } final) SetTestResult(final.Outcome, final.Message, final.StackTrace);
                FinishStopped();
                return;
            }
            if (IsRecording) FinishOpen(test, result);
        }
    }

    private void FinishOpen(TestIdentity test, Func<TestResultInfo?> result)
    {
        var known = SafeResult(result);
        if (known == null)
        {
            // The result comes later (xUnit's hook runs before the test class is disposed, which
            // is where a test's own driver is usually quit). Saved at Quit, or when another test
            // uses this driver.
            _laterResult = result;
            if (_owner?.Id != test.Id) _segmentEnded = true;
            return;
        }
        if (_outcome == TestOutcome.Unknown || known.Outcome == TestOutcome.Failed)
            SetTestResult(known.Outcome, known.Message, known.StackTrace);

        // A known result means the hook ran after the test's teardown (NUnit, MSTest). A driver
        // still open now is kept for later tests, even if this test created it: save this
        // test's part while the test is current, so it's attached to the right result.
        Rotate(next: null);
    }

    private static TestResultInfo? SafeResult(Func<TestResultInfo?> result)
    {
        try { return result(); }
        catch { return null; }
    }

    /// <summary>Saves the current test's part of a shared driver's recording and starts the next.</summary>
    private void Rotate(TestIdentity? next)
    {
        lock (_gate)
        {
            if (_stopped) return;
            DrainBrowserLogs();
            SaveSegment();
            var previous = Context;
            _segmentTest = next;
            Context = NewContext(previous);
            using (Context.BeginInternal())
                CommandLogExecutor.TryAttach(_driver, Context);
        }
    }

    /// <summary>
    /// Stops recording and saves the trace if the mode says it should be kept. Called by
    /// <see cref="TracedDriver.Quit"/> and <see cref="TracedDriver.Dispose"/>. With a framework hook,
    /// retention can wait for the test outcome. Call again after completion to retrieve the result.
    /// Save failures are reported in <see cref="SaveError"/>.
    /// </summary>
    /// <returns>The saved trace, or null if discarded or awaiting a framework result.</returns>
    public StoredTrace? Stop() => StopCapture(exiting: false);

    private StoredTrace? StopCapture(bool exiting)
    {
        lock (_gate)
        {
            if (exiting && _awaitingResult) return FinishStopped();
            if (_stopped) return _lastStop;
            _stopped = true;
            if (Options.Mode == TraceMode.Off) return null;

            DrainBrowserLogs();
            Network.Stop();
            CommandLogExecutor.TryDetach(_driver);
            // A using declaration unwinds before the runner catches an assertion or exception.
            // Only defer when a hook has actually promised to deliver the final result.
            if (!exiting && Mode == TraceMode.RetainOnFailure && _outcome == TestOutcome.Unknown
                && _segmentTest != null && TestFrameworks.AwaitingResult(_segmentTest)
                && TestFrameworks.CurrentResult == null)
            {
                _awaitingResult = true;
                return null;
            }
            return FinishStopped();
        }
    }

    private StoredTrace? FinishStopped()
    {
        _awaitingResult = false;
        Active.TryRemove(this, out _);
        TestFrameworks.Unregister(this);
        return _lastStop = SaveSegment();
    }

    private StoredTrace? _lastStop;

    /// <summary>Writes the current recording and hands it to the storage, if it's kept.</summary>
    private StoredTrace? SaveSegment()
    {
        // Quit during the test's teardown: the framework knows by now how the test went.
        if (_outcome == TestOutcome.Unknown && _segmentTest != null
            && TestFrameworks.CurrentTest?.Id == _segmentTest.Id && TestFrameworks.CurrentResult is { } current)
            SetTestResult(current.Outcome, current.Message, current.StackTrace);
        if (_outcome == TestOutcome.Unknown && _laterResult != null && SafeResult(_laterResult) is { } later)
            SetTestResult(later.Outcome, later.Message, later.StackTrace);

        var info = BuildInfo();
        var run = Context.Run;
        run.TestName = info.TestName;
        run.SuiteName = info.ClassName;
        run.TestOutcome = _outcome;
        run.TestErrorMessage = _errorMessage;
        run.TestStackTrace = _stackTrace;
        Context.Finalize(info.Failed ? TraceStatus.Failed
            : _outcome == TestOutcome.Skipped ? TraceStatus.Skipped : TraceStatus.Passed);

        // A shared driver's recording after its last test (or between tests) with nothing in it isn't worth a file.
        // So is a skipped test that never used the browser.
        var empty = Context.Actions.Count == 0 && (SavedTraces.Count > 0 || _outcome == TestOutcome.Skipped);
        var keep = !empty && (Options.Mode == TraceMode.On || info.Failed);
        string? zipPath = null;
        var failed = false;
        try
        {
            if (!keep) return null;
            zipPath = Path.Combine(_workDir!, "trace.zip");
            var htmlPath = Options.ExportHtml ? Path.Combine(_workDir!, "trace.html") : null;

            var traceJsonPath = Path.Combine(_workDir!, "trace.json");
            using (var writer = new StreamWriter(traceJsonPath, append: false, new System.Text.UTF8Encoding(false)))
                TraceDocument.WriteTraceJson(Context, writer);
            var metadataJson = TraceDocument.BuildMetadataJson(Context);
            _redactor.ScrubResources(Context.Resources.ResourceDir);
            TraceArchive.Write(zipPath, traceJsonPath, metadataJson, Context.Resources.ResourceDir);
            if (htmlPath != null)
                HtmlViewerGenerator.Write(htmlPath, traceJsonPath, Context.Resources.ResourceDir);

            var artifact = new TraceArtifact(info, ArtifactName(info), zipPath, htmlPath);
            // Off the caller's synchronization context: Quit() is synchronous.
            var stored = Task.Run(() => Options.Storage.SaveAsync(artifact)).GetAwaiter().GetResult();
            if (stored == null) return null;
            Result = stored;
            lock (_saved) _saved.Add(stored);
            if (Options.PrintLocation)
                System.Console.WriteLine($"Selenium trace: {stored}");
            TestFrameworks.Attach(stored, _segmentTest);
            return stored;
        }
        catch (Exception ex)
        {
            failed = true;
            SaveError = ex;
            var kept = zipPath != null && File.Exists(zipPath) ? $" The trace is in {zipPath}." : "";
            System.Console.Error.WriteLine($"Selenium trace could not be saved: {ex.Message}.{kept}");
            return null;
        }
        finally
        {
            if (!failed) TryDelete(_workDir); // on failure the work folder keeps the trace
        }
    }

    private void DrainBrowserLogs()
    {
        try
        {
            using var _ = Context.BeginInternal();
            var lastActionId = Context.Actions.LastOrDefault()?.ActionId;
            var pageId = Context.CurrentPageId;
            if (Options.CaptureConsole) Console.Flush(_driver, pageId, lastActionId, Context);
            if (Options.CaptureNetwork)
            {
                Network.Flush(_driver, pageId, lastActionId, Context);
                Network.FlushPending(Context, lastActionId);
            }
        }
        catch { /* the browser may already be gone */ }
    }

    private TraceInfo BuildInfo()
    {
        var run = Context.Run;
        var first = Context.Actions.FirstOrDefault(a => a.SourceMember != null);
        var testName = !string.IsNullOrEmpty(run.TestName) ? run.TestName : first?.SourceMember ?? "trace";
        var className = !string.IsNullOrEmpty(run.SuiteName) ? run.SuiteName : first?.SourceType ?? "";

        return new TraceInfo
        {
            TestName = _redactor.Scrub(testName),
            ClassName = _redactor.Scrub(className),
            Outcome = _outcome,
            Failed = _outcome switch
            {
                TestOutcome.Failed => true,
                TestOutcome.Unknown => HasUnrecoveredFailure(Context.Actions),
                _ => false,
            },
            StartedAt = run.StartedAtUtc,
            RunId = run.RunId,
            Browser = run.BrowserName,
        };
    }

    /// <summary>
    /// A failed action counts unless a later action repeated it successfully, which is what a
    /// <c>WebDriverWait</c> does while it polls for an element.
    /// </summary>
    internal static bool HasUnrecoveredFailure(IReadOnlyList<TraceAction> actions)
    {
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            if (a.Status != TraceStatus.Failed) continue;
            var recovered = false;
            for (var j = i + 1; j < actions.Count && !recovered; j++)
            {
                var b = actions[j];
                recovered = b.Status == TraceStatus.Passed && b.SeleniumCommandName == a.SeleniumCommandName
                            && b.DisplaySelector == a.DisplaySelector && b.Title == a.Title;
            }
            if (!recovered) return true;
        }
        return false;
    }

    private static string ArtifactName(TraceInfo info)
    {
        // Test frameworks report full class names; the short name keeps file names readable.
        var cls = info.ClassName;
        var dot = cls.LastIndexOf('.');
        if (dot >= 0) cls = cls[(dot + 1)..];
        return PathTemplate.SafeName(string.IsNullOrEmpty(cls) ? info.TestName : $"{cls}.{info.TestName}");
    }

    private static void StopAll()
    {
        foreach (var session in Active.Keys) session.StopCapture(exiting: true);
    }

    private static void PopulateBrowserInfo(IWebDriver driver, TraceRun run)
    {
        try
        {
            if (driver is IHasCapabilities { Capabilities: var caps })
            {
                run.BrowserName = caps.GetCapability("browserName") as string ?? "";
                run.BrowserVersion = caps.GetCapability("browserVersion") as string
                    ?? caps.GetCapability("version") as string ?? "";
            }
        }
        catch { }
    }

    private static void TryDelete(string? dir)
    {
        if (dir == null) return;
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }
}
