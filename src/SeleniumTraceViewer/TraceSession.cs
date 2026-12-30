using OpenQA.Selenium;
using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Export;
using SeleniumTraceViewer.Frameworks;
using SeleniumTraceViewer.Model;
using System.Collections.Concurrent;

namespace SeleniumTraceViewer;

/// <summary>
/// The recording behind a <see cref="TracedDriver"/>. It normally covers the driver's whole life;
/// <see cref="Start(string)"/>, <see cref="Stop"/> and <see cref="Record(string)"/> limit it to a piece of the code.
/// Quitting or disposing the driver stops capture.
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
    private volatile bool _recording;
    private bool _closed; // the driver was quit: nothing can be recorded any more

    // The test that created the driver. A driver shared by several tests gets one trace per test.
    private readonly TestIdentity? _owner;

    // What's being recorded, or was recorded last.
    private Recording _current;

    // Stopped recordings that wait for their test's result. Replaced, never changed: other
    // tests' threads look at it without the lock.
    private volatile Recording[] _pending = [];

    private StoredTrace? _lastStop;

    // The ID given to SetTestId, and the test it was given for (null outside a test framework).
    private (string Id, string? ForTest)? _testId;

    /// <summary>One trace in the making: a whole test, or a piece of one.</summary>
    private sealed class Recording(TraceContext context, TestIdentity? test)
    {
        public TraceContext Context { get; } = context;
        public TestIdentity? Test { get; set; } = test;
        public string? WorkDir { get; init; }
        public string? Name { get; init; }

        public TraceDetail Detail { get; init; }

        /// <summary>Begun by <see cref="Start(string)"/>, so it ends with its test and isn't continued in the next.</summary>
        public bool Manual { get; init; }

        public TestOutcome Outcome { get; set; }
        public string? ErrorMessage { get; set; }
        public string? StackTrace { get; set; }
        public Func<TestResultInfo?>? LaterResult { get; set; } // the test has ended; its result may come later
        public bool TestEnded { get; set; }

        public bool BelongsTo(TestIdentity other) => Test is { } t && t.Id == other.Id && t.Framework == other.Framework;
    }

    internal TraceOptions Options { get; }
    internal DomSnapshotCollector Dom { get; } = new();
    internal ConsoleCollector Console { get; } = new();
    internal NetworkCollector Network { get; private set; } = new();
    internal SourcePaths SourcePaths { get; }

    /// <summary>
    /// What's being recorded, or was recorded last. For a driver shared by several tests (with a
    /// test-framework package), this is the current test's part.
    /// </summary>
    public TraceContext Context => _current.Context;

    public TraceMode Mode => Options.Mode;
    /// <summary>The active recording's detail, or the driver's default between recordings.</summary>
    public TraceDetail Detail => _recording ? _current.Detail : Options.Detail;

    /// <summary>True while the session is capturing browser actions.</summary>
    public bool IsRecording => _recording;

    /// <summary>
    /// Whether typed secrets are noted. Also between recordings: a password typed there can still
    /// show up in the next one.
    /// </summary>
    internal bool TracksSecrets => Options.Mode != TraceMode.Off && !_closed;

    /// <summary>Where the most recent trace was saved. Null if none was saved.</summary>
    public StoredTrace? Result { get; private set; }

    /// <summary>
    /// Every trace saved by this driver. One, unless pieces are recorded with <see cref="Start(string)"/>,
    /// or the driver is shared by several tests and a test-framework package splits its
    /// recording into one trace per test.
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
        // Until something is recorded: an empty context, without a folder on disk.
        _current = new Recording(new TraceContext(NewRun(_owner, TestIdFor(_owner, rotated: false)), Path.Combine(Path.GetTempPath(), "selenium-trace-viewer", "off"),
            createDirectory: false) { Redactor = _redactor, DiagnosticLog = options.DiagnosticLog }, _owner);
        if (options.Mode == TraceMode.Off)
        {
            Context.Diagnose("Recording disabled by TraceMode.Off.");
            return;
        }

        if (options.RecordingNames.Count > 0) Context.Diagnose("Waiting for a matching named recording.");
        else if (options.AutoStart) Begin(_owner, name: null, manual: false);
        if (Interlocked.Exchange(ref _exitHookInstalled, 1) == 0)
            AppDomain.CurrentDomain.ProcessExit += (_, _) => StopAll();
    }

    // ── Start and stop ────────────────────────────────────────────────────────

    /// <summary>
    /// Starts recording, to trace only a piece of the code: set <see cref="TraceOptions.AutoStart"/>
    /// to false, call this where the piece begins and <see cref="Stop"/> where it ends. Can be
    /// repeated; every piece is its own trace. <see cref="TraceOptions.Mode"/> still decides
    /// whether the trace is kept. Does nothing when the mode is <see cref="TraceMode.Off"/>.
    /// </summary>
    /// <param name="name">Names the piece. Shown in the viewer and added to the file name.</param>
    /// <exception cref="InvalidOperationException">Already recording, or the driver was quit.</exception>
    public void Start(string? name = null) => StartRecording(name, null);

    /// <summary>Starts a piece with its own detail level. SELENIUM_TRACE_DETAIL still takes precedence.</summary>
    public void Start(string? name, TraceDetail detail) => StartRecording(name, detail);

    private Recording? StartRecording(string? name, TraceDetail? detail)
    {
        if (Options.Mode == TraceMode.Off) return null;
        lock (_gate)
        {
            if (_closed) throw new InvalidOperationException("The driver was quit or disposed: there is nothing left to record.");
            if (_recording) BeforeAction(); // ends a recording that an earlier test left running
            if (_recording)
                throw new InvalidOperationException("The driver is already recording. Create it with WithTracing(o => o.AutoStart = false) " +
                    "to record only what's between Start() and Stop(), or call Stop() first.");
            if (Options.RecordingNames.Count > 0 && (name == null || !Options.RecordingNames.Contains(name.Trim())))
            {
                _lastStop = null;
                Context.Diagnose("Recording skipped by the recording name filter.");
                return null;
            }
            Begin(TestFrameworks.CurrentTest, name, manual: true, detail);
            return _current;
        }
    }

    /// <summary>
    /// Records until the returned object is disposed: <c>using (driver.Trace.Record("checkout")) { ... }</c>.
    /// The same as <see cref="Start(string)"/> and <see cref="Stop"/>, also when the piece throws.
    /// </summary>
    public IDisposable Record(string? name = null) => RecordPiece(name, null);

    /// <summary>Records a piece at the requested detail level until disposal, including on exceptions.</summary>
    public IDisposable Record(string? name, TraceDetail detail) => RecordPiece(name, detail);

    private IDisposable RecordPiece(string? name, TraceDetail? detail)
        => StartRecording(name, detail) is { } recording ? new Piece(this, recording) : Inactive.Instance;

    private sealed class Inactive : IDisposable
    {
        public static readonly Inactive Instance = new();
        public void Dispose() { }
    }

    private sealed class Piece(TraceSession session, Recording recording) : IDisposable
    {
        public void Dispose()
        {
            lock (session._gate)
                if (session._current == recording) session.Stop(); // not one that was started since
        }
    }

    /// <summary>Groups the actions and WebDriver calls inside a using block. Steps can be nested.</summary>
    public IDisposable Step(string name)
    {
        if (!_recording) return Inactive.Instance;
        BeforeAction();
        if (!_recording) return Inactive.Instance;
        return Context.BeginStep(Label(name));
    }

    /// <summary>Adds a named, navigable capture of the current page. Does nothing between recordings.</summary>
    public void Bookmark(string name)
    {
        if (!_recording) return;
        using var scope = new TraceActionScope(this, _driver, Context.CurrentPageId, Label(name), "Bookmark");
        scope.Action.Category = "Bookmark";
        scope.Complete();
    }

    private static string Label(string name) => string.IsNullOrWhiteSpace(name)
        ? throw new ArgumentException("A name is required.", nameof(name)) : name.Trim();

    private void Begin(TestIdentity? test, string? name, bool manual, TraceDetail? detail = null)
    {
        _current = NewRecording(previous: null, test, name, manual, detail);
        _lastStop = null;
        Network = new NetworkCollector();
        using (Context.BeginInternal())
        {
            AttachCommandLog();
            Network.Start(_driver, Options.CaptureNetwork);
            ExplainCapture();
            var dialogOpen = Options.CaptureConsole && manual && DialogOpen();
            Console.IgnoreBefore = dialogOpen ? Clock.WallTimeMs() : 0;
            if (Options.CaptureConsole && !dialogOpen && !Console.InstallOnNewDocuments(_driver))
                Context.Diagnose("Console hook unavailable during page load. Messages will be collected at actions.");
            if (manual)
            {
                // What the browser logged before the piece isn't part of it.
                if (Options.CaptureConsole && !dialogOpen) Console.Discard(_driver);
                if (Options.CaptureNetwork) Network.Discard(_driver, Context);
            }
        }
        _recording = true;
        StartSnapshotDue = manual;
        SwitchPage();
        UpdateRegistration();
    }

    private void AttachCommandLog()
    {
        if (!CommandLogExecutor.TryAttach(_driver, Context))
            Context.Diagnose("WebDriver command log unavailable. This driver does not expose a compatible command executor.");
    }

    private void ExplainCapture()
    {
        if (Options.DiagnosticLog == null) return;
        if (_current.Detail == TraceDetail.Light)
            Context.Diagnose("Light detail omits intermediate captures and most successful lookups.");
        if (!Options.CaptureScreenshots) Context.Diagnose("Screenshots disabled by CaptureScreenshots.");
        if (!Options.CaptureDomSnapshots) Context.Diagnose("DOM snapshots disabled by CaptureDomSnapshots.");
        if (!Options.CaptureConsole) Context.Diagnose("Console capture disabled by CaptureConsole.");
        if (!Options.CaptureNetwork) Context.Diagnose("Network capture disabled by CaptureNetwork.");
        else if (!Network.Connected) Context.Diagnose("DevTools unavailable. Trying the Chromium performance log for network events.");
    }

    /// <summary>
    /// True until a piece's first "before" snapshot is taken: the page is already open then, and
    /// the viewer needs to show it as it was.
    /// </summary>
    internal bool StartSnapshotDue { get; set; }

    /// <summary>
    /// Whether a JavaScript dialog is open. Ask before sending the browser anything that the test
    /// didn't: most commands close the dialog (see <see cref="Dialogs"/>).
    /// </summary>
    internal bool DialogOpen() => OpenDialogText() != null;

    /// <summary>The open dialog's text, "" if it has none, or null when no dialog is open.</summary>
    internal string? OpenDialogText()
    {
        using var _ = Context.BeginInternal();
        return Network.Tabs.OpenDialogText(_driver, Context.CurrentWindow);
    }

    /// <summary>Makes the driver's current window the page that actions are recorded on.</summary>
    internal void SwitchPage()
    {
        if (!_recording) return;
        string handle;
        using (Context.BeginInternal())
        {
            try { handle = _driver.CurrentWindowHandle; }
            catch { handle = "unknown"; }
        }
        var page = Context.Pages.FirstOrDefault(p => p.WindowHandle == handle && p.ClosedAt == null);
        if (page == null)
        {
            page = new TracePage { PageId = Context.Ids.NextPageId(), WindowHandle = handle, CreatedAt = Clock.MonotonicMs() };
            Context.AddPage(page);
        }
        Context.CurrentPageId = page.PageId;
        Context.CurrentWindow = handle;
    }

    /// <summary>Test results and the process exit only matter while there's something to save.</summary>
    private void UpdateRegistration()
    {
        if (_recording || _pending.Length > 0)
        {
            Active[this] = 0;
            TestFrameworks.Register(this);
        }
        else
        {
            Active.TryRemove(this, out _);
            TestFrameworks.Unregister(this);
        }
    }

    /// <summary>
    /// The caller's ID for a recording of this test. Pieces of one test share it; the next test of a
    /// shared driver starts without one.
    /// </summary>
    private string TestIdFor(TestIdentity? test, bool rotated)
    {
        if (rotated && test == null) return "";
        if (_testId is { } set && set.ForTest == test?.Id) return set.Id;
        return test?.Id == _owner?.Id ? Options.TestId?.Trim() ?? "" : "";
    }

    private TraceRun NewRun(TestIdentity? test, string testId, string? name = null, TraceDetail? detail = null)
    {
        // An explicit name applies to the driver's own test; a shared driver's later traces
        // are named after the tests they belong to.
        var useOptions = test == null || test.Id == _owner?.Id;
        return new TraceRun
        {
            RunId = string.IsNullOrWhiteSpace(Options.RunId) ? SeleniumTrace.GeneratedRunId : Options.RunId!.Trim(),
            TraceId = IdGenerator.NewTraceId(),
            TestId = testId,
            TestName = (useOptions ? Options.TestName : null) ?? test?.Name ?? "",
            SuiteName = (useOptions ? Options.ClassName : null) ?? test?.ClassName ?? "",
            RecordingName = name ?? "",
            FrameworkName = Options.FrameworkName ?? test?.Framework ?? TestFrameworks.Adapter?.FrameworkName ?? "",
            StartedAtUtc = Clock.UtcNow(),
            MachineName = Options.IncludeMachineName ? Environment.MachineName : "",
            Platform = Environment.OSVersion.Platform.ToString(),
            Os = Environment.OSVersion.VersionString,
            TraceDetail = (detail ?? Options.Detail).ToString(),
            SeleniumVersion = typeof(IWebDriver).Assembly.GetName().Version?.ToString() ?? "",
        };
    }

    private Recording NewRecording(TraceContext? previous, TestIdentity? test, string? name = null,
        bool manual = false, TraceDetail? detail = null)
    {
        var effectiveDetail = Options.DetailFromEnvironment ? Options.Detail : detail ?? Options.Detail;
        var run = NewRun(test, TestIdFor(test, rotated: previous != null), name, effectiveDetail);
        var workDir = Path.Combine(Path.GetTempPath(), "selenium-trace-viewer", run.TraceId.Replace("trace-", ""));
        // Ids continue across a shared driver's traces, so pages (windows) keep their ids.
        var context = new TraceContext(run, Path.Combine(workDir, "resources"), ids: previous?.Ids)
            { Redactor = _redactor, DiagnosticLog = Options.DiagnosticLog };
        if (previous == null)
        {
            PopulateBrowserInfo(_driver, run);
        }
        else
        {
            run.BrowserName = previous.Run.BrowserName;
            run.BrowserVersion = previous.Run.BrowserVersion;
            context.CurrentPageId = previous.CurrentPageId;
            context.CurrentWindow = previous.CurrentWindow;
            foreach (var page in previous.Pages) context.AddPage(page);
        }
        return new Recording(context, test) { WorkDir = workDir, Name = name, Manual = manual, Detail = effectiveDetail };
    }

    /// <summary>
    /// Records the test's outcome. With <see cref="TraceMode.RetainOnFailure"/> this decides
    /// whether the trace is kept; the message is shown in the viewer. The test-framework
    /// packages report it for you.
    /// </summary>
    public void SetTestResult(TestOutcome outcome, string? message = null, string? stackTrace = null)
        => SetResult(_current, new TestResultInfo(outcome, message, stackTrace));

    private void SetResult(Recording recording, TestResultInfo result)
    {
        recording.Outcome = result.Outcome;
        recording.ErrorMessage = result.Message;
        recording.StackTrace = SourcePaths.CleanStackTrace(result.StackTrace);
    }

    /// <summary>Names the trace, when the name isn't known at <c>WithTracing</c> time.</summary>
    public void SetTestName(string testName, string? className = null)
    {
        Context.Run.TestName = testName ?? "";
        if (className != null) Context.Run.SuiteName = className;
    }

    /// <summary>
    /// Gives the current test your own ID, e.g. a test case number or a parameter, when it isn't
    /// known at <c>WithTracing</c> time (see <see cref="TraceOptions.TestId"/>). It applies to the
    /// whole test: also to pieces started later. An empty ID removes it.
    /// </summary>
    public void SetTestId(string? testId)
    {
        lock (_gate)
        {
            if (_recording) BeforeAction(); // a shared driver may still be on the previous test's trace
            var id = testId?.Trim() ?? "";
            _testId = (id, (TestFrameworks.CurrentTest ?? _current.Test)?.Id);
            Context.Run.TestId = id;
        }
    }

    /// <summary>
    /// Called before each traced action. When a shared driver is used by a different test than
    /// the one its recording belongs to, the recording moves on to that test.
    /// </summary>
    internal void BeforeAction()
    {
        if (TestFrameworks.Adapter == null) return;
        var current = TestFrameworks.CurrentTest;
        if (_current.TestEnded && current?.Id != _current.Test?.Id)
        {
            // The previous test ended without a result at the time: save its part now.
            Rotate(current);
            return;
        }
        if (current == null || current.Id == _current.Test?.Id) return;

        if (_current.Test != null && (Context.Actions.Count > 0 || _current.Manual))
        {
            // The previous test didn't report its end (no hook): save its part as it is.
            Rotate(current);
            return;
        }
        // Actions from before any test (e.g. a fixture's setup) become part of this test's trace.
        _current.Test = current;
        Context.Run.TestName = current.Name;
        Context.Run.SuiteName = current.ClassName ?? "";
        if (string.IsNullOrEmpty(Context.Run.FrameworkName)) Context.Run.FrameworkName = current.Framework;
    }

    /// <summary>A test has finished (see <c>TestFrameworks.TestFinished</c>).</summary>
    internal void OnTestFinished(TestIdentity test, Func<TestResultInfo?> result)
    {
        if (!_current.BelongsTo(test) && !_pending.Any(p => p.BelongsTo(test))) return;
        lock (_gate)
        {
            foreach (var waiting in _pending.Where(p => p.BelongsTo(test)).ToList())
            {
                if (SafeResult(result) is { } final) SetResult(waiting, final);
                FinishPending(waiting);
            }
            if (_recording && _current.BelongsTo(test)) FinishOpen(test, result);
            UpdateRegistration();
        }
    }

    private void FinishPending(Recording waiting)
    {
        _pending = _pending.Where(p => p != waiting).ToArray();
        var saved = Save(waiting);
        if (waiting == _current) _lastStop = saved;
    }

    private void FinishOpen(TestIdentity test, Func<TestResultInfo?> result)
    {
        var known = SafeResult(result);
        if (known == null)
        {
            // The result comes later (xUnit's hook runs before the test class is disposed, which
            // is where a test's own driver is usually quit). Saved at Quit, or when another test
            // uses this driver.
            _current.LaterResult = result;
            if (_owner?.Id != test.Id) _current.TestEnded = true;
            return;
        }
        if (_current.Outcome == TestOutcome.Unknown || known.Outcome == TestOutcome.Failed)
            SetResult(_current, known);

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

    /// <summary>
    /// Saves the current test's part of a shared driver's recording and starts the next. A piece
    /// that was started by hand and not stopped only ends: the next test starts its own.
    /// </summary>
    private void Rotate(TestIdentity? next)
    {
        lock (_gate)
        {
            if (!_recording) return;
            DrainBrowserLogs();
            var finished = _current;
            if (finished.Manual)
            {
                _recording = false;
                Detach();
                _lastStop = Save(finished);
                UpdateRegistration();
                return;
            }
            Save(finished);
            _current = NewRecording(finished.Context, next);
            using (Context.BeginInternal())
                AttachCommandLog();
        }
    }

    /// <summary>
    /// Stops recording and saves the trace if the mode says it should be kept. The browser stays
    /// open and the driver keeps working; <see cref="Start(string)"/> begins another trace.
    /// <see cref="TracedDriver.Quit"/> and <see cref="TracedDriver.Dispose"/> stop on their own. With a
    /// framework hook, retention can wait for the test outcome. Call again after completion to retrieve the result.
    /// Save failures are reported in <see cref="SaveError"/>.
    /// </summary>
    /// <returns>The saved trace, or null if discarded or awaiting a framework result.</returns>
    public StoredTrace? Stop() => StopCapture(closing: false);

    /// <summary>Stops for good, before the browser goes away.</summary>
    internal void Close() => StopCapture(closing: true);

    private StoredTrace? StopCapture(bool closing, bool exiting = false)
    {
        lock (_gate)
        {
            _closed |= closing;
            if (_recording)
            {
                _recording = false;
                DrainBrowserLogs();
                Detach();
                Context.Run.EndedAtUtc = Clock.UtcNow();
                // A using declaration unwinds before the runner catches an assertion or exception.
                // Only defer when a hook has actually promised to deliver the final result.
                if (!exiting && Mode == TraceMode.RetainOnFailure && _current.Outcome == TestOutcome.Unknown
                    && _current.Test != null && TestFrameworks.AwaitingResult(_current.Test)
                    && TestFrameworks.CurrentResult == null)
                    _pending = [.. _pending, _current];
                else
                    _lastStop = Save(_current);
            }
            if (exiting)
                foreach (var waiting in _pending) FinishPending(waiting);
            UpdateRegistration();
            return _lastStop;
        }
    }

    /// <summary>Leaves the browser and the driver as they were, so nothing is recorded or slowed down.</summary>
    private void Detach()
    {
        Network.Stop();
        CommandLogExecutor.TryDetach(_driver);
        // With a dialog open the hook stays, and a later recording uses it.
        if (!_closed && Console.HooksNewDocuments && !DialogOpen()) Console.RemoveFromNewDocuments(_driver);
    }

    /// <summary>Writes a recording and hands it to the storage, if it's kept.</summary>
    private StoredTrace? Save(Recording recording)
    {
        SettleResult(recording);
        var context = recording.Context;
        var info = BuildInfo(recording);
        FinishRun(recording, info);
        if (!IsKept(recording, info))
        {
            if (HasSomethingToTell(recording)) WriteRecord(context, info);
            TryDelete(recording.WorkDir);
            return null;
        }

        var workDir = recording.WorkDir!;
        try
        {
            var artifact = TraceFiles.Write(context, info, workDir, Options.ExportHtml);
            // Off the caller's synchronization context: Quit() is synchronous.
            var stored = Task.Run(() => Options.Storage.SaveAsync(artifact)).GetAwaiter().GetResult();
            if (stored != null) Announce(stored, recording.Test);
            TryDelete(workDir);
            return stored;
        }
        catch (Exception ex)
        {
            // The work folder keeps the trace.
            SaveError = ex;
            var zipPath = TraceFiles.ZipPath(workDir);
            var kept = File.Exists(zipPath) ? $" The trace is in {zipPath}." : "";
            System.Console.Error.WriteLine($"Selenium trace could not be saved: {ex.Message}.{kept}");
            WriteRecord(context, info, ex.Message);
            return null;
        }
    }

    /// <summary>Asks once more how the test went, if that wasn't known when the recording ended.</summary>
    private void SettleResult(Recording recording)
    {
        // Quit during the test's teardown: the framework knows by now how the test went.
        if (recording.Outcome == TestOutcome.Unknown && recording.Test != null
            && TestFrameworks.CurrentTest?.Id == recording.Test.Id && TestFrameworks.CurrentResult is { } current)
            SetResult(recording, current);
        if (recording.Outcome == TestOutcome.Unknown && recording.LaterResult != null && SafeResult(recording.LaterResult) is { } later)
            SetResult(recording, later);
    }

    /// <summary>Completes the trace's own description with what's known at the end.</summary>
    private static void FinishRun(Recording recording, TraceInfo info)
    {
        var run = recording.Context.Run;
        run.TestName = info.TestName;
        run.SuiteName = info.ClassName;
        run.RecordingName = info.RecordingName;
        run.TestId = info.TestId;
        run.TestOutcome = recording.Outcome;
        run.TestErrorMessage = recording.ErrorMessage;
        run.TestStackTrace = recording.StackTrace;
        recording.Context.Finalize(info.Failed ? TraceStatus.Failed
            : recording.Outcome == TestOutcome.Skipped ? TraceStatus.Skipped : TraceStatus.Passed);
    }

    private bool IsKept(Recording recording, TraceInfo info)
    {
        // A shared driver's recording after its last test (or between tests) with nothing in it isn't worth a file.
        // So is a skipped test that never used the browser.
        var empty = !recording.Manual && recording.Context.Actions.Count == 0
            && (SavedTraces.Count > 0 || recording.Outcome == TestOutcome.Skipped);
        return !empty && (Options.Mode == TraceMode.On || info.Failed);
    }

    /// <summary>Whether a recording that isn't kept is about a test, rather than about nothing.</summary>
    private static bool HasSomethingToTell(Recording recording)
        => recording.Context.Actions.Count > 0 || (recording.Test != null && recording.Outcome != TestOutcome.Unknown);

    /// <summary>Tells the caller, the console and the test framework where the trace is.</summary>
    private void Announce(StoredTrace stored, TestIdentity? test)
    {
        Result = stored;
        lock (_saved) _saved.Add(stored);
        if (Options.PrintLocation) System.Console.WriteLine($"Selenium trace: {stored}");
        TestFrameworks.Attach(stored, test);
    }

    /// <summary>Notes how a test went when there's no trace to tell. Like saving, it never fails the test.</summary>
    private void WriteRecord(TraceContext context, TraceInfo info, string? saveError = null)
    {
        if (!Options.RecordResults || Options.Storage is not FileSystemTraceStorage files) return;
        try
        {
            files.AppendRecord(info, TraceDocument.BuildRecordLine(context, saveError));
        }
        catch (Exception ex)
        {
            System.Console.Error.WriteLine($"Selenium trace: the test's result could not be recorded: {ex.Message}");
        }
    }

    private void DrainBrowserLogs()
    {
        try
        {
            using var _ = Context.BeginInternal();
            var lastActionId = Context.Actions.LastOrDefault()?.ActionId;
            var pageId = Context.CurrentPageId;
            var dialogOpen = DialogOpen(); // e.g. Stop() between a click and the alert it opens
            if (Options.CaptureConsole && !dialogOpen) Console.Flush(_driver, pageId, lastActionId, Context);
            if (Options.CaptureNetwork)
            {
                if (!dialogOpen || !Network.UsesDriver) Network.Flush(_driver, pageId, lastActionId, Context);
                Network.FlushPending(Context, lastActionId);
            }
        }
        catch { Context.Diagnose("Could not read the final browser logs before stopping."); }
    }

    private TraceInfo BuildInfo(Recording recording)
    {
        var run = recording.Context.Run;
        var first = recording.Context.Actions.FirstOrDefault(a => a.SourceMember != null);
        var testName = !string.IsNullOrEmpty(run.TestName) ? run.TestName
            : first?.SourceMember ?? (run.TestId.Length > 0 ? run.TestId : "trace");
        var className = !string.IsNullOrEmpty(run.SuiteName) ? run.SuiteName : first?.SourceType ?? "";

        return new TraceInfo
        {
            TestName = _redactor.Scrub(testName),
            ClassName = _redactor.Scrub(className),
            RecordingName = _redactor.Scrub(recording.Name ?? ""),
            Outcome = recording.Outcome,
            Failed = recording.Outcome switch
            {
                TestOutcome.Failed => true,
                TestOutcome.Unknown => HasUnrecoveredFailure(recording.Context.Actions),
                _ => false,
            },
            StartedAt = run.StartedAtUtc,
            RunId = run.RunId,
            TraceId = run.TraceId,
            TestId = _redactor.Scrub(run.TestId),
            Browser = run.BrowserName,
        };
    }

    /// <summary>
    /// A failed action counts unless a later action repeated it successfully, which is what a
    /// <c>WebDriverWait</c> does while it polls for an element.
    /// </summary>
    internal static bool HasUnrecoveredFailure(IReadOnlyList<TraceAction> actions) => UnrecoveredFailure(actions) != null;

    /// <summary>The first failed action that counts, or null.</summary>
    internal static TraceAction? UnrecoveredFailure(IReadOnlyList<TraceAction> actions)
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
            if (!recovered) return a;
        }
        return null;
    }

    private static void StopAll()
    {
        foreach (var session in Active.Keys) session.StopCapture(closing: true, exiting: true);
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
