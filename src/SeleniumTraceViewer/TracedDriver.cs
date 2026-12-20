using OpenQA.Selenium;
using OpenQA.Selenium.DevTools;
using OpenQA.Selenium.Interactions;
using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Model;
using System.Collections;
using System.Collections.ObjectModel;

namespace SeleniumTraceViewer;

/// <summary>
/// An <see cref="IWebDriver"/> that records what the test does. Create it with
/// <see cref="SeleniumTraceExtensions.WithTracing"/>. It works with <c>Actions</c>,
/// <c>WebDriverWait</c> and <c>SelectElement</c>; use <see cref="WrappedDriver"/> where the
/// concrete driver type (e.g. <c>ChromeDriver</c>) is needed.
/// Quitting or disposing the driver stops capture. See <see cref="TraceSession.Stop"/>.
/// </summary>
public class TracedDriver : IWebDriver, IJavaScriptExecutor, ITakesScreenshot, IWrapsDriver, IActionExecutor,
    IHasCapabilities, IHasSessionId, IAllowsFileDetection, IDevTools, ISupportsPrint, ISupportsLogs
{
    private readonly IWebDriver _driver;
    private readonly TraceSession _session;

    internal TracedDriver(IWebDriver driver, TraceOptions options)
    {
        _driver = driver;
        _session = new TraceSession(driver, options);
        SwitchPage();
    }

    internal void SwitchPage()
    {
        if (!_session.IsRecording) return;
        var handle = TryGetWindowHandle();
        var page = Context.Pages.FirstOrDefault(p => p.WindowHandle == handle && p.ClosedAt == null);
        if (page == null)
        {
            page = new TracePage
            {
                PageId = Context.Ids.NextPageId(),
                WindowHandle = handle,
                CreatedAt = Clock.MonotonicMs(),
            };
            Context.AddPage(page);
        }
        Context.CurrentPageId = page.PageId;
    }

    /// <summary>The recording: outcome, test name, and where it was saved.</summary>
    public TraceSession Trace => _session;

    /// <summary>Everything recorded so far.</summary>
    public TraceContext Context => _session.Context;

    /// <summary>The driver being traced.</summary>
    public IWebDriver WrappedDriver => _driver;

    internal TraceActionScope CreateScope(string title, string seleniumCmd, Dictionary<string, object?>? @params)
        => new(_session, _driver, Context.CurrentPageId, title, seleniumCmd, @params);

    // ── Navigation ────────────────────────────────────────────────────────────

    public string Url
    {
        get => _driver.Url;
        set => Navigate().GoToUrl(value);
    }

    public INavigation Navigate() => new TracedNavigation(_driver.Navigate(), this);

    // ── Element finding ───────────────────────────────────────────────────────

    public IWebElement FindElement(By by)
    {
        var selector = $"{by.Mechanism}={by.Criteria}";
        using var scope = CreateScope($"Find element {selector}", "FindElement", new() { ["selector"] = selector });
        scope.ReadsOnly = true;
        scope.Action.DisplaySelector = selector;
        scope.CaptureBeforeArtifacts();
        try
        {
            var el = _driver.FindElement(by);
            scope.TargetElement = el;
            if (_session.IsRecording)
                using (_session.Context.BeginInternal()) scope.Action.ElementRect = GetElementRect(el);
            scope.Action.LocatorStrategy = by.Mechanism;
            scope.Action.LocatorValue = by.Criteria;
            scope.Complete();
            return new TracedElement(el, this, by.Mechanism, by.Criteria);
        }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public ReadOnlyCollection<IWebElement> FindElements(By by)
    {
        var selector = $"{by.Mechanism}={by.Criteria}";
        using var scope = CreateScope($"Find elements {selector}", "FindElements", new() { ["selector"] = selector });
        scope.ReadsOnly = true;
        scope.Action.DisplaySelector = selector;
        scope.CaptureBeforeArtifacts();
        try
        {
            var els = _driver.FindElements(by);
            scope.Action.LocatorStrategy = by.Mechanism;
            scope.Action.LocatorValue = by.Criteria;
            scope.Complete();
            return new ReadOnlyCollection<IWebElement>(
                els.Select(e => (IWebElement)new TracedElement(e, this, by.Mechanism, by.Criteria)).ToList());
        }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    // ── Script execution ──────────────────────────────────────────────────────

    public object? ExecuteScript(string script, params object?[] args)
    {
        if (script.Contains("__stConsole") || script.Contains("__seleniumTrace"))
            return ((IJavaScriptExecutor)_driver).ExecuteScript(script, args);

        using var scope = CreateScope($"Execute script: {Truncate(Context.Redactor.Scrub(script), 50)}", "ExecuteScript",
            new() { ["expression"] = script });
        scope.CaptureBeforeArtifacts();
        try
        {
            var result = ((IJavaScriptExecutor)_driver).ExecuteScript(script, args);
            scope.Complete();
            return result;
        }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public object? ExecuteScript(PinnedScript script, params object?[] args)
        => ((IJavaScriptExecutor)_driver).ExecuteScript(script, args);

    public object? ExecuteAsyncScript(string script, params object?[] args)
    {
        using var scope = CreateScope($"Execute async script: {Truncate(Context.Redactor.Scrub(script), 50)}", "ExecuteAsyncScript",
            new() { ["expression"] = script });
        scope.CaptureBeforeArtifacts();
        try
        {
            var result = ((IJavaScriptExecutor)_driver).ExecuteAsyncScript(script, args);
            scope.Complete();
            return result;
        }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    // ── Actions API (drag and drop, hover, key chords) ───────────────────────

    public bool IsActionExecutor => _driver is IActionExecutor { IsActionExecutor: true };

    public void PerformActions(IList<ActionSequence> actionSequenceList)
    {
        var executor = Require<IActionExecutor>();
        var summary = DescribeActions(actionSequenceList);
        using var scope = CreateScope($"Perform actions: {Truncate(summary, 60)}", "PerformActions",
            new() { ["actions"] = summary });
        scope.CaptureBeforeArtifacts();
        try { executor.PerformActions(actionSequenceList); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public void ResetInputState() => Require<IActionExecutor>().ResetInputState();

    // ── Window / frame switching ──────────────────────────────────────────────

    public ITargetLocator SwitchTo() => new TracedTargetLocator(_driver.SwitchTo(), this);

    // ── Lifetime: the trace is saved before the browser goes away ────────────

    /// <summary>Saves the trace (see <see cref="TraceSession.Stop"/>), then quits the browser.</summary>
    public void Quit()
    {
        _session.Stop();
        _driver.Quit();
    }

    /// <summary>Stops capture, then disposes the wrapped driver.</summary>
    public void Dispose()
    {
        _session.Stop();
        _driver.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Stops capture, then disposes the wrapped driver.</summary>
    public async ValueTask DisposeAsync()
    {
        _session.Stop();
        if (_driver is IAsyncDisposable asyncDriver) await asyncDriver.DisposeAsync().ConfigureAwait(false);
        else _driver.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Closes the current window. Closing the last one ends the session, so capture stops first.</summary>
    public void Close()
    {
        if (_session.IsRecording)
        {
            try
            {
                using var _ = _session.Context.BeginInternal();
                if (_driver.WindowHandles.Count <= 1) _session.Stop();
            }
            catch { }
        }
        _driver.Close();
        if (_session.IsRecording && Context.GetPage(Context.CurrentPageId) is { } page)
            page.ClosedAt = Clock.MonotonicMs();
    }

    // ── Standard IWebDriver ───────────────────────────────────────────────────

    public string Title => _driver.Title;
    public string CurrentWindowHandle => _driver.CurrentWindowHandle;
    public ReadOnlyCollection<string> WindowHandles => _driver.WindowHandles;
    public string PageSource => _driver.PageSource;
    public IOptions Manage() => _driver.Manage();
    public Screenshot GetScreenshot() => ((ITakesScreenshot)_driver).GetScreenshot();

    // ── Pass-through capabilities of the wrapped driver ───────────────────────

    public ICapabilities Capabilities => Require<IHasCapabilities>().Capabilities;
    public SessionId SessionId => Require<IHasSessionId>().SessionId;

    public IFileDetector FileDetector
    {
        get => Require<IAllowsFileDetection>().FileDetector;
        set => Require<IAllowsFileDetection>().FileDetector = value;
    }

    public PrintDocument Print(PrintOptions options) => Require<ISupportsPrint>().Print(options);

    public bool HasActiveDevToolsSession => _driver is IDevTools { HasActiveDevToolsSession: true };
    public DevToolsSession GetDevToolsSession() => Require<IDevTools>().GetDevToolsSession();
    public DevToolsSession GetDevToolsSession(DevToolsOptions options) => Require<IDevTools>().GetDevToolsSession(options);
    public void CloseDevToolsSession() => Require<IDevTools>().CloseDevToolsSession();

    // ── Helpers ───────────────────────────────────────────────────────────────

    private T Require<T>() where T : class
        => _driver as T ?? throw new NotSupportedException(
            $"The traced {_driver.GetType().Name} does not implement {typeof(T).Name}.");

    private string DescribeActions(IList<ActionSequence> sequences)
    {
        try
        {
            var kinds = new List<string>();
            foreach (var sequence in sequences)
            {
                // A sequence can change focus mid-command. Treat keyboard text as sensitive
                // without relying on the element that had focus before Perform().
                if (!sequence.ToDictionary().TryGetValue("actions", out var list) || list is not IEnumerable items)
                    continue;
                var keys = new System.Text.StringBuilder();
                foreach (var item in items)
                {
                    if (item is not IDictionary<string, object> d || !d.TryGetValue("type", out var type)
                        || type is not string t) continue;
                    if (t == "keyDown" && Context.Redactor.Enabled && d.TryGetValue("value", out var key))
                        keys.Append(key);
                    if (t == "pause" && keys.Length > 0)
                    {
                        Context.Redactor.AddTypedSecret(keys.ToString());
                        keys.Clear();
                    }
                    if (t != "pause" && (kinds.Count == 0 || kinds[^1] != t)) kinds.Add(t);
                }
                if (keys.Length > 0) Context.Redactor.AddTypedSecret(keys.ToString());
            }
            return kinds.Count > 0 ? string.Join(", ", kinds) : "pause";
        }
        catch { return $"{sequences.Count} sequence(s)"; }
    }

    internal static ElementRect? GetElementRect(IWebElement el)
    {
        try
        {
            var loc = el.Location;
            var sz = el.Size;
            return new ElementRect { X = loc.X, Y = loc.Y, Width = sz.Width, Height = sz.Height };
        }
        catch { return null; }
    }

    private string TryGetWindowHandle()
    {
        using var _ = _session.Context.BeginInternal();
        try { return _driver.CurrentWindowHandle; } catch { return "unknown"; }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
