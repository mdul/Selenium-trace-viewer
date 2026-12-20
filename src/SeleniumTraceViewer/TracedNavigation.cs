using OpenQA.Selenium;

namespace SeleniumTraceViewer;

public class TracedNavigation : INavigation
{
    private readonly INavigation _inner;
    private readonly TracedDriver _driver;

    public TracedNavigation(INavigation inner, TracedDriver driver)
    {
        _inner = inner;
        _driver = driver;
    }

    public Task GoToUrlAsync(string url) => NavigateAsync($"Navigate to {url}", "Navigate.GoToUrl",
        () => _inner.GoToUrlAsync(url), new() { ["url"] = url });
    public Task GoToUrlAsync(Uri url) => NavigateAsync($"Navigate to {url}", "Navigate.GoToUrl",
        () => _inner.GoToUrlAsync(url), new() { ["url"] = url?.ToString() });
    public Task BackAsync() => NavigateAsync("Navigate back", "Navigate.Back", _inner.BackAsync);
    public Task ForwardAsync() => NavigateAsync("Navigate forward", "Navigate.Forward", _inner.ForwardAsync);
    public Task RefreshAsync() => NavigateAsync("Reload page", "Navigate.Refresh", _inner.RefreshAsync);

    private async Task NavigateAsync(string title, string command, Func<Task> navigate,
        Dictionary<string, object?>? parameters = null)
    {
        using var scope = _driver.CreateScope(title, command, parameters);
        scope.CaptureBeforeArtifacts();
        try { await navigate().ConfigureAwait(false); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public void GoToUrl(string url)
    {
        using var scope = _driver.CreateScope($"Navigate to {url}", "Navigate.GoToUrl",
            new() { ["url"] = url });
        scope.CaptureBeforeArtifacts();
        try { _inner.GoToUrl(url); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public void GoToUrl(Uri url) => GoToUrl(url.ToString());

    public void Back()
    {
        using var scope = _driver.CreateScope("Navigate back", "Navigate.Back",
            null);
        scope.CaptureBeforeArtifacts();
        try { _inner.Back(); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public void Forward()
    {
        using var scope = _driver.CreateScope("Navigate forward", "Navigate.Forward",
            null);
        scope.CaptureBeforeArtifacts();
        try { _inner.Forward(); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }

    public void Refresh()
    {
        using var scope = _driver.CreateScope("Reload page", "Navigate.Refresh",
            null);
        scope.CaptureBeforeArtifacts();
        try { _inner.Refresh(); scope.Complete(); }
        catch (Exception ex) { scope.Fail(ex); throw; }
    }
}
