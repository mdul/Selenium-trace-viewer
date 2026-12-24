using OpenQA.Selenium;
using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Model;
using System.Collections.ObjectModel;
using System.Drawing;

namespace SeleniumTraceViewer;

public class TracedElement : IWebElement, IWrapsElement
{
    private readonly IWebElement _inner;
    private readonly TracedDriver _tracedDriver;
    private readonly string _locatorStrategy;
    private readonly string _locatorValue;

    public TracedElement(IWebElement inner, TracedDriver tracedDriver, string locatorStrategy, string locatorValue)
    {
        _inner = inner;
        _tracedDriver = tracedDriver;
        _locatorStrategy = locatorStrategy;
        _locatorValue = locatorValue;
    }

    public IWebElement WrappedElement => _inner;
    public string TagName => _inner.TagName;
    public string Text => _inner.Text;
    public bool Enabled => _inner.Enabled;
    public bool Selected => _inner.Selected;
    public Point Location => _inner.Location;
    public Size Size => _inner.Size;
    public bool Displayed => _inner.Displayed;

    // ── Traced actions ───────────────────────────────────────────────────────

    public void Click()
    {
        using var scope = BeginScope($"Click {DisplaySelector()}", "Click",
            new() { ["selector"] = DisplaySelector() });
        ClickPoint? point = null;
        if (_tracedDriver.Trace.IsRecording && !_tracedDriver.Trace.DialogOpen())
        {
            using var _ = _tracedDriver.Context.BeginInternal();
            if (TracedDriver.GetElementRect(_inner) is { } rect)
            {
                scope.Action.ElementRect = rect;
                point = new ClickPoint { X = rect.X + rect.Width / 2, Y = rect.Y + rect.Height / 2 };
            }
        }

        scope.CaptureBeforeArtifacts();
        scope.CaptureInputArtifacts(point);
        try { _inner.Click(); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public void SendKeys(string text)
    {
        var secret = _tracedDriver.Trace.TracksSecrets && IsSensitive(_tracedDriver.Context);
        if (secret) _tracedDriver.Context.Redactor.AddTypedSecret(text);
        var displayText = secret ? Redactor.Mask : _tracedDriver.Context.Redactor.Scrub(text);
        var shown = secret ? Redactor.Mask : $"\"{Truncate(displayText, 30)}\"";

        using var scope = BeginScope($"Fill {DisplaySelector()} with {shown}", "SendKeys",
            new() { ["selector"] = DisplaySelector(), ["text"] = displayText });
        var ctx = _tracedDriver.Context; // after BeginScope: a shared driver may have moved to a new trace

        scope.CaptureBeforeArtifacts();
        scope.CaptureInputArtifacts();
        ctx.MaskTypedText = secret;
        try { _inner.SendKeys(text); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
        finally { ctx.MaskTypedText = null; }
    }

    private bool IsSensitive(TraceContext ctx)
    {
        if (ctx.Redactor.SensitiveSelector == null) return false;
        // The element can't be looked at now. The browser is about to refuse the typing anyway.
        if (_tracedDriver.Trace.DialogOpen()) return true;
        using var _ = ctx.BeginInternal();
        return ctx.Redactor.IsSensitive(_tracedDriver.WrappedDriver, _inner);
    }

    public void Clear()
    {
        using var scope = BeginScope($"Clear {DisplaySelector()}", "Clear",
            new() { ["selector"] = DisplaySelector() });
        scope.CaptureBeforeArtifacts();
        try { _inner.Clear(); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public void Submit()
    {
        using var scope = BeginScope($"Submit {DisplaySelector()}", "Submit",
            new() { ["selector"] = DisplaySelector() });
        scope.CaptureBeforeArtifacts();
        try { _inner.Submit(); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public IWebElement FindElement(By by)
    {
        var selector = $"{by.Mechanism}={by.Criteria}";
        using var scope = _tracedDriver.CreateScope($"Find element {selector} in {DisplaySelector()}", "FindElement",
            new() { ["selector"] = selector, ["parent"] = DisplaySelector() });
        scope.ReadsOnly = true;
        scope.Action.DisplaySelector = selector;
        scope.TargetElement = _inner;
        scope.CaptureBeforeArtifacts();
        try
        {
            var el = _inner.FindElement(by);
            scope.TargetElement = el;
            SetLocator(scope, by);
            scope.Complete();
            return new TracedElement(el, _tracedDriver, by.Mechanism, by.Criteria);
        }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public ReadOnlyCollection<IWebElement> FindElements(By by)
    {
        var selector = $"{by.Mechanism}={by.Criteria}";
        using var scope = _tracedDriver.CreateScope($"Find elements {selector} in {DisplaySelector()}", "FindElements",
            new() { ["selector"] = selector, ["parent"] = DisplaySelector() });
        scope.ReadsOnly = true;
        scope.Action.DisplaySelector = selector;
        scope.TargetElement = _inner;
        scope.CaptureBeforeArtifacts();
        try
        {
            var els = _inner.FindElements(by);
            SetLocator(scope, by);
            scope.Complete();
            return new ReadOnlyCollection<IWebElement>(
                els.Select(e => (IWebElement)new TracedElement(e, _tracedDriver, by.Mechanism, by.Criteria)).ToList());
        }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    // ── Pass-through reads (still visible in the WebDriver command log) ──────

    public string? GetAttribute(string attributeName) => _inner.GetAttribute(attributeName);
    public string? GetDomAttribute(string attributeName) => _inner.GetDomAttribute(attributeName);
    public string? GetDomProperty(string propertyName) => _inner.GetDomProperty(propertyName);
    public string GetCssValue(string propertyName) => _inner.GetCssValue(propertyName);
    public ISearchContext GetShadowRoot() => _inner.GetShadowRoot();

    // ── Helpers ──────────────────────────────────────────────────────────────

    private TraceActionScope BeginScope(string title, string command, Dictionary<string, object?> @params)
    {
        var scope = _tracedDriver.CreateScope(title, command, @params);
        scope.Action.LocatorStrategy = _locatorStrategy;
        scope.Action.LocatorValue = _locatorValue;
        scope.Action.DisplaySelector = DisplaySelector();
        scope.TargetElement = _inner;
        return scope;
    }

    private static void SetLocator(TraceActionScope scope, By by)
    {
        scope.Action.LocatorStrategy = by.Mechanism;
        scope.Action.LocatorValue = by.Criteria;
        scope.Action.DisplaySelector = $"{by.Mechanism}={by.Criteria}";
    }

    private string DisplaySelector() => $"{_locatorStrategy}={_locatorValue}";
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
