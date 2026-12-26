using OpenQA.Selenium;

namespace SeleniumTraceViewer;

public class TracedTargetLocator : ITargetLocator
{
    private readonly ITargetLocator _inner;
    private readonly TracedDriver _driver;

    public TracedTargetLocator(ITargetLocator inner, TracedDriver driver)
    {
        _inner = inner;
        _driver = driver;
    }

    public IWebDriver Frame(int frameIndex)
    {
        using var scope = _driver.CreateScope($"Switch to frame [{frameIndex}]", "SwitchTo.Frame",
            new() { ["frameIndex"] = frameIndex });
        scope.CaptureBeforeArtifacts();
        try { _inner.Frame(frameIndex); scope.Complete(); return _driver; }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public IWebDriver Frame(string frameName)
    {
        using var scope = _driver.CreateScope($"Switch to frame '{frameName}'", "SwitchTo.Frame",
            new() { ["frameName"] = frameName });
        scope.CaptureBeforeArtifacts();
        try { _inner.Frame(frameName); scope.Complete(); return _driver; }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public IWebDriver Frame(IWebElement frameElement)
    {
        using var scope = _driver.CreateScope("Switch to frame element", "SwitchTo.Frame",
            null);
        scope.CaptureBeforeArtifacts();
        try { _inner.Frame(frameElement); scope.Complete(); return _driver; }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public IWebDriver ParentFrame() { _inner.ParentFrame(); return _driver; }

    public IWebDriver Window(string windowName)
    {
        using var scope = _driver.CreateScope($"Switch to window '{windowName}'", "SwitchTo.Window",
            new() { ["windowName"] = windowName });
        scope.CaptureBeforeArtifacts();
        try { _inner.Window(windowName); _driver.SwitchPage(); scope.Complete(); return _driver; }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public IWebDriver DefaultContent() { _inner.DefaultContent(); return _driver; }
    public IWebElement ActiveElement() => new TracedElement(_inner.ActiveElement(), _driver, "css selector", ":focus");

    public IAlert Alert()
    {
        using var scope = _driver.CreateScope("Switch to alert", "SwitchTo.Alert", null);
        scope.LeavesPageAlone = true;
        scope.CaptureBeforeArtifacts();
        try { var a = _inner.Alert(); scope.Complete(); return new TracedAlert(a, _driver); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public IWebDriver NewWindow(WindowType typeHint)
    {
        using var scope = _driver.CreateScope($"New window ({typeHint})", "SwitchTo.NewWindow", null);
        scope.CaptureBeforeArtifacts();
        try { _inner.NewWindow(typeHint); _driver.SwitchPage(); scope.Complete(); return _driver; }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }
}
