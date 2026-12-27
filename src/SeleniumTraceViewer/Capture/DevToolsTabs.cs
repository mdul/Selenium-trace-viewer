using OpenQA.Selenium;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// The browser's tabs on the tracer's own DevTools connection (Chrome and Edge). Nothing sent here
/// closes a JavaScript dialog; the same commands sent by ChromeDriver do.
/// </summary>
internal sealed class DevToolsTabs
{
    private static readonly TimeSpan ScreenshotTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long the page gets to answer before the driver is asked instead. Only tests change it.</summary>
    internal static TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromMilliseconds(250);

    private readonly ConcurrentDictionary<string, Tab> _tabs = new(); // by CDP target id

    private sealed class Tab(CdpConnection cdp, string targetId, string session)
    {
        public readonly string TargetId = targetId;
        public readonly CdpConnection Cdp = cdp;
        public readonly string Session = session;
        public volatile TaskCompletionSource<bool> Opened = NewSignal();
        public volatile bool Announces; // dialogs are announced from now on
        public volatile bool Trusted;   // and none was open before that

        public bool DialogOpen => Opened.Task.IsCompleted;
        public static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Adds a tab and has it announce its dialogs.</summary>
    public async Task AddAsync(CdpConnection cdp, string targetId, string session)
    {
        var tab = new Tab(cdp, targetId, session);
        _tabs[targetId] = tab;
        await cdp.SendAsync("Page.enable", new JsonObject(), session).ConfigureAwait(false);
        tab.Announces = true;
    }

    /// <summary>Called on the DevTools receive thread, in the order the browser sent the events.</summary>
    public void OnEvent(string method, string? session)
    {
        if (method is not ("Page.javascriptDialogOpening" or "Page.javascriptDialogClosed")) return;
        foreach (var tab in _tabs.Values)
        {
            if (tab.Session != session) continue;
            if (method == "Page.javascriptDialogOpening") tab.Opened.TrySetResult(true);
            else if (tab.DialogOpen) tab.Opened = Tab.NewSignal();
        }
    }

    public void Remove(string targetId) => _tabs.TryRemove(targetId, out _);

    public void Clear() => _tabs.Clear();

    /// <summary>
    /// The open dialog's text, "" if it has none, or null when no dialog is open.
    /// <para>
    /// Nearly every answer is "none", and only that one comes from here. ChromeDriver could say it
    /// too, but it takes longer the more often it is asked (about 1 ms more per 100 questions).
    /// When a dialog may be open, the driver has the final say.
    /// </para>
    /// </summary>
    public string? OpenDialogText(IWebDriver driver, string? window)
    {
        if (Find(window) is not { Announces: true } tab) return Dialogs.OpenText(driver);

        // The page gets to this after the script it's running now. If that script opens a dialog,
        // the event comes instead of a reply.
        var reply = tab.Trusted && !AnyOpen
            ? Send(tab, "Runtime.evaluate", new JsonObject { ["expression"] = "0" }, ReplyTimeout) : null;
        if (reply is { Status: TaskStatus.RanToCompletion } && !AnyOpen) return null;

        var text = Dialogs.OpenText(driver);
        if (text == null)
        {
            // The driver gets its answer from the page too. If it had one and the connection still
            // has none, the connection is no longer talking to this page: leave it to the driver.
            if (reply is { IsCompleted: false }) Remove(tab.TargetId);
            else tab.Trusted = true;
        }
        return text;
    }

    private bool AnyOpen => _tabs.Values.Any(t => t.DialogOpen);

    /// <summary>
    /// Takes a PNG screenshot the way ChromeDriver does. Returns false when it has to be asked
    /// instead. <paramref name="png"/> is null when a dialog opened before the picture was ready.
    /// </summary>
    public bool TryScreenshot(string? window, out byte[]? png)
    {
        png = null;
        if (Find(window) is not { Trusted: true } tab) return false;
        if (tab.DialogOpen) return true;
        try
        {
            // A tab in the background doesn't paint.
            tab.Cdp.Send("Target.activateTarget", new JsonObject { ["targetId"] = tab.TargetId });
            var reply = Send(tab, "Page.captureScreenshot", new JsonObject(), ScreenshotTimeout);
            if (reply.Status == TaskStatus.RanToCompletion) png = reply.Result.GetProperty("data").GetBytesFromBase64();
            else if (!reply.IsCompleted && !tab.DialogOpen) Remove(tab.TargetId); // not worth waiting for again
        }
        catch { /* the tab is gone, or the browser refuses */ }
        return png != null || tab.DialogOpen;
    }

    private Tab? Find(string? window)
    {
        // A window handle is the tab's target id, with a prefix in older ChromeDrivers.
        const string prefix = "CDwindow-";
        if (window == null) return null;
        if (window.StartsWith(prefix, StringComparison.Ordinal)) window = window.Substring(prefix.Length);
        return _tabs.TryGetValue(window, out var tab) ? tab : null;
    }

    /// <summary>
    /// Sends a command and waits for the reply, but no longer than until a dialog opens: the page
    /// stands still then, and the reply comes after the dialog is closed.
    /// </summary>
    private static Task<JsonElement> Send(Tab tab, string method, JsonObject parameters, TimeSpan timeout)
    {
        var reply = Task.Run(() => tab.Cdp.SendAsync(method, parameters, tab.Session));
        _ = reply.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted); // nobody may be waiting any more
        Task.WhenAny(reply, tab.Opened.Task, Task.Delay(timeout)).GetAwaiter().GetResult();
        return reply;
    }
}
