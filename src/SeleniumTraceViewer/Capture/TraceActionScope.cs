using OpenQA.Selenium;
using SeleniumTraceViewer.Model;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// One traced action: decides, per <see cref="TraceDetail"/>, which snapshots and screenshots to
/// take around it, and records the result. In <see cref="TraceMode.Off"/> every call is a no-op.
/// </summary>
internal sealed class TraceActionScope : IDisposable
{
    private readonly TraceSession _session;
    private readonly TraceContext _ctx;
    private readonly IWebDriver _driver;
    private readonly TraceAction _action;
    private bool _done;

    public TraceAction Action => _action;

    /// <summary>The element the action targets; highlighted in DOM snapshots.</summary>
    public IWebElement? TargetElement { get; set; }

    /// <summary>
    /// The action only reads the page (element lookups). In <see cref="TraceDetail.Light"/> it
    /// captures nothing unless it fails: the page looks as it did after the previous action.
    /// </summary>
    public bool ReadsOnly { get; set; }

    /// <summary>
    /// The test is looking for a dialog, usually over and over until it opens. A capture sent at
    /// the moment it opens would close it, so nothing is captured, not even a failure: the
    /// previous action's snapshot shows the page.
    /// </summary>
    public bool LeavesPageAlone { get; set; }

    private bool Enabled => _session.IsRecording;
    private bool Full => _session.Detail == TraceDetail.Full;

    public TraceActionScope(TraceSession session, IWebDriver driver, string pageId, string title,
        string seleniumCommand, Dictionary<string, object?>? @params = null)
    {
        if (session.IsRecording) session.BeforeAction(); // may move a shared driver on to a new test's trace
        _session = session;
        _ctx = session.Context;
        _driver = driver;

        _action = new TraceAction
        {
            PageId = pageId,
            Title = title,
            Step = _ctx.CurrentStep,
            SeleniumCommandName = seleniumCommand,
            Status = TraceStatus.Failed,
            Params = @params ?? new(),
        };
        if (!Enabled) return;

        var (file, line, member, type) = SourceLocator.Find();
        _action.ActionId = _ctx.Ids.NextActionId();
        _action.StartTime = Clock.MonotonicMs();
        _action.SourceFile = session.SourcePaths.Relativize(file);
        _action.SourceLine = line;
        _action.SourceMember = member;
        _action.SourceType = type;
        _ctx.CurrentActionId = _action.ActionId;
    }

    public void CaptureBeforeArtifacts()
    {
        if (!Enabled || LeavesPageAlone) return;
        using var _ = _ctx.BeginInternal();
        if (_session.Options.CaptureConsole && !_session.Console.HooksNewDocuments && !DialogOpen(SnapshotPhase.Before))
            _session.Console.InjectHook(_driver);
        if (!_session.StartSnapshotDue && !Full) return;
        if (DialogOpen(SnapshotPhase.Before)) return; // the start snapshot stays due
        _session.StartSnapshotDue = false;
        _action.BeforeSnapshotId = CaptureSnapshot(SnapshotPhase.Before);
        _action.BeforeScreenshotId = CaptureScreenshot(SnapshotPhase.Before);
    }

    public void CaptureInputArtifacts(ClickPoint? clickPoint = null)
    {
        if (!Enabled) return;
        _action.ClickPoint = clickPoint;
        if (!Full) return;
        using var _ = _ctx.BeginInternal();
        _action.InputSnapshotId = CaptureSnapshot(SnapshotPhase.Input);
        _action.InputScreenshotId = CaptureScreenshot(SnapshotPhase.Input);
    }

    public void Complete()
    {
        if (_done) return;
        _done = true;
        if (!Enabled) return;
        using (_ctx.BeginInternal())
        {
            // A switch's before snapshot belongs to the old page, its result to the new one.
            _action.PageId = _ctx.CurrentPageId;
            if (LeavesPageAlone)
            {
                _action.AfterDialog = _session.OpenDialogText();
            }
            else
            {
                if (Full || !ReadsOnly)
                {
                    _action.AfterSnapshotId = CaptureSnapshot(SnapshotPhase.After);
                    _action.AfterScreenshotId = CaptureScreenshot(SnapshotPhase.After);
                }
                FlushLogs();
            }
        }
        _action.Status = TraceStatus.Passed;
        Finish();
    }

    public void Fail(Exception ex)
    {
        if (_done) return;
        _done = true;
        if (!Enabled) return;
        if (!LeavesPageAlone)
        {
            using var _ = _ctx.BeginInternal();
            try
            {
                // While a wait polls, the same lookup fails repeatedly; in Light mode only the
                // first failure of such a streak is captured.
                if (Full || !RepeatsPreviousFailure())
                {
                    _action.AfterSnapshotId = CaptureSnapshot(SnapshotPhase.Failure);
                    _action.AfterScreenshotId = CaptureScreenshot(SnapshotPhase.Failure);
                }
                FlushLogs();
            }
            catch { }
        }
        _action.Status = TraceStatus.Failed;
        _action.ErrorType = ex.GetType().Name;
        _action.ErrorMessage = ex.Message;
        _action.StackTrace = _session.SourcePaths.CleanStackTrace(ex.StackTrace);
        Finish();
    }

    public void Dispose()
    {
        if (_done) return;
        _done = true;
        if (!Enabled) return;
        _action.Status = TraceStatus.Failed;
        _action.ErrorMessage = "Action scope disposed without completion or failure recording.";
        Finish();
    }

    private void Finish()
    {
        _action.EndTime = Clock.MonotonicMs();
        _ctx.CurrentActionId = null;
        _ctx.AddAction(_action);
    }

    private bool RepeatsPreviousFailure()
    {
        var previous = _ctx.Actions.LastOrDefault();
        return previous != null
               && previous.Status == TraceStatus.Failed
               && previous.SeleniumCommandName == _action.SeleniumCommandName
               && previous.DisplaySelector == _action.DisplaySelector
               && previous.Title == _action.Title;
    }

    /// <summary>
    /// Whether a JavaScript dialog is open; its text is kept with the action. Asked right before
    /// each capture rather than once per action: a page can open a dialog at any moment, and the
    /// capture would close it.
    /// </summary>
    private bool DialogOpen(SnapshotPhase phase)
    {
        if (_session.OpenDialogText() is not { } text) return false;
        if (_action.BeforeDialog == null && _action.AfterDialog == null)
            _ctx.Diagnose("Capture paused for an open dialog. Asking the driver for the page could dismiss it.");
        if (phase is SnapshotPhase.Before or SnapshotPhase.Input) _action.BeforeDialog = text;
        else _action.AfterDialog = text;
        return true;
    }

    private void FlushLogs()
    {
        // What a dialog keeps from being read now is read after a later action.
        var console = _session.Options.CaptureConsole;
        var network = _session.Options.CaptureNetwork;
        if ((console || (network && _session.Network.UsesDriver)) && DialogOpen(SnapshotPhase.After))
        {
            console = false;
            network &= !_session.Network.UsesDriver;
        }
        if (console) _session.Console.Flush(_driver, _action.PageId, _action.ActionId, _ctx);
        if (network) _session.Network.Flush(_driver, _action.PageId, _action.ActionId, _ctx);
    }

    private string? CaptureSnapshot(SnapshotPhase phase)
    {
        if (!_session.Options.CaptureDomSnapshots || DialogOpen(phase)) return null;
        var snapId = _ctx.Ids.NextSnapshotId();
        var snap = _session.Dom.Collect(_driver, snapId, _action.ActionId, phase, _action.PageId, _ctx, TargetElement);
        return snap != null ? snapId : null;
    }

    private string? CaptureScreenshot(SnapshotPhase phase)
    {
        if (!_session.Options.CaptureScreenshots || DialogOpen(phase)) return null;
        try
        {
            // ChromeDriver would close a dialog that opens while it takes the picture.
            if (_session.Network.Tabs.TryScreenshot(_ctx.CurrentWindow, out var png))
            {
                if (png == null)
                {
                    if (!DialogOpen(phase)) _ctx.Diagnose($"DevTools returned no {phase} screenshot.");
                    return null;
                }
            }
            else
            {
                if (DialogOpen(phase)) return null;
                if (_driver is not ITakesScreenshot takesScreenshot)
                {
                    _ctx.Diagnose("Screenshots unavailable. The driver does not implement ITakesScreenshot.");
                    return null;
                }
                png = takesScreenshot.GetScreenshot().AsByteArray;
            }
            var filename = _ctx.Resources.SaveBytes($"screenshot-{_action.ActionId}-{phase.ToString().ToLowerInvariant()}", ".png", png);

            var record = new TraceScreenshot
            {
                ScreenshotId = _ctx.Ids.NextScreenshotId(),
                ActionId = _action.ActionId,
                Phase = phase,
                PageId = _action.PageId,
                Timestamp = Clock.MonotonicMs(),
                MimeType = "image/png",
                ResourcePath = filename,
                Sha1 = ResourceStore.ComputeSha1(png),
            };
            _ctx.AddScreenshot(record);
            return record.ScreenshotId;
        }
        catch (Exception ex)
        {
            _ctx.Diagnose($"{phase} screenshot failed ({ex.GetType().Name}).");
            return null;
        }
    }
}
