using OpenQA.Selenium;
using SeleniumTraceViewer.Model;
using System.Text.Json;

namespace SeleniumTraceViewer.Capture;

internal class ConsoleCollector
{
    private static readonly string HookScript = @"/*trace:console-hook*/
(function() {
  // A separate flag: the read script resets __stConsole on pages where the hook isn't installed.
  if (window.__stConsoleHooked) return 'already';
  window.__stConsoleHooked = true;
  window.__stConsole = window.__stConsole || [];
  var lvls = ['log','info','warn','error','debug'];
  lvls.forEach(function(l) {
    var orig = console[l].bind(console);
    console[l] = function() {
      var msg = Array.prototype.slice.call(arguments).map(function(a) {
        try { return typeof a === 'object' ? JSON.stringify(a) : String(a); } catch(e) { return String(a); }
      }).join(' ');
      window.__stConsole.push({ t: Date.now(), l: l === 'warn' ? 'warning' : l, m: msg });
      orig.apply(console, arguments);
    };
  });
  window.addEventListener('error', function(e) {
    window.__stConsole.push({ t: Date.now(), l: 'error', m: e.message, url: e.filename, line: e.lineno, col: e.colno });
  });
  window.addEventListener('unhandledrejection', function(e) {
    var msg = e.reason && e.reason.message ? e.reason.message : String(e.reason);
    window.__stConsole.push({ t: Date.now(), l: 'error', m: 'Unhandled rejection: ' + msg });
  });
  return 'ok';
})()";

    private static readonly string ReadScript = @"
(function() {
  var msgs = window.__stConsole || [];
  window.__stConsole = [];
  return JSON.stringify(msgs);
})()";

    // Reading also installs the hook when it's missing (e.g. the page that was open before
    // tracing started), so it's in place for the next action without a separate script call.
    private static readonly string HookAndReadScript = "/*trace:console-read*/"
        + HookScript[HookScript.IndexOf('\n')..] + ";\nreturn (" + ReadScript.TrimStart() + ")";

    /// <summary>True when the hook runs before page scripts on every new document (Chromium).</summary>
    public bool HooksNewDocuments { get; private set; }
    private string? _newDocumentScript;

    /// <summary>
    /// Messages logged before this time (wall clock, ms) are dropped. For a recording that starts
    /// while a dialog is open, when <see cref="Discard"/> can't run.
    /// </summary>
    public double IgnoreBefore { get; set; }

    /// <summary>
    /// Installs the hook on the current page if it isn't there yet. Skipped where
    /// <see cref="HooksNewDocuments"/>: there every page already has it, or gets it at the next read.
    /// </summary>
    public void InjectHook(IWebDriver driver)
    {
        if (HooksNewDocuments) return;
        try { ((IJavaScriptExecutor)driver).ExecuteScript(HookScript); }
        catch { }
    }

    /// <summary>
    /// On Chromium drivers, registers the hook to run before any page script on every new
    /// document, so messages logged during page load are captured too. Elsewhere this is a
    /// no-op and <see cref="InjectHook"/> at the start of each action is the only mechanism.
    /// </summary>
    public bool InstallOnNewDocuments(IWebDriver driver)
    {
        if (HooksNewDocuments) return true; // left in place by an earlier recording
        if (driver is not OpenQA.Selenium.Chromium.ChromiumDriver chromium) return false;
        try
        {
            var added = chromium.ExecuteCdpCommand("Page.addScriptToEvaluateOnNewDocument",
                new Dictionary<string, object?> { ["source"] = HookScript });
            _newDocumentScript = (added as IDictionary<string, object>)?.TryGetValue("identifier", out var id) == true ? id as string : null;
            HooksNewDocuments = true;
            return true;
        }
        catch { return false; }
    }

    /// <summary>Undoes <see cref="InstallOnNewDocuments"/> when recording stops and the browser stays open.</summary>
    public void RemoveFromNewDocuments(IWebDriver driver)
    {
        if (!HooksNewDocuments) return;
        HooksNewDocuments = false;
        if (_newDocumentScript == null || driver is not OpenQA.Selenium.Chromium.ChromiumDriver chromium) return;
        try
        {
            chromium.ExecuteCdpCommand("Page.removeScriptToEvaluateOnNewDocument",
                new Dictionary<string, object?> { ["identifier"] = _newDocumentScript });
        }
        catch { /* the browser may already be gone */ }
    }

    /// <summary>Drops what the page logged so far, and hooks it if it isn't yet.</summary>
    public void Discard(IWebDriver driver)
    {
        try { ((IJavaScriptExecutor)driver).ExecuteScript(HookAndReadScript); }
        catch { }
    }

    public List<TraceConsoleMessage> Flush(IWebDriver driver, string pageId,
        string? actionId, TraceContext ctx)
    {
        var collected = new List<TraceConsoleMessage>();
        try
        {
            var js = (IJavaScriptExecutor)driver;
            var raw = js.ExecuteScript(HookAndReadScript) as string;
            if (raw == null) return collected;

            var items = JsonSerializer.Deserialize<JsonElement[]>(raw);
            if (items == null) return collected;

            foreach (var item in items)
            {
                var time = item.TryGetProperty("t", out var t) ? t.GetDouble() : Clock.WallTimeMs();
                if (time < IgnoreBefore) continue;
                var msg = new TraceConsoleMessage
                {
                    MessageId = ctx.Ids.NextConsoleId(),
                    PageId = pageId,
                    ActionId = actionId,
                    Timestamp = time,
                    Text = item.TryGetProperty("m", out var m) ? m.GetString() ?? "" : "",
                    Level = ParseLevel(item.TryGetProperty("l", out var l) ? l.GetString() : null),
                    Url = item.TryGetProperty("url", out var u) ? u.GetString() : null,
                    Line = item.TryGetProperty("line", out var ln) ? ln.GetInt32() : null,
                    Column = item.TryGetProperty("col", out var col) ? col.GetInt32() : null,
                };
                collected.Add(msg);
                ctx.AddConsoleMessage(msg);
            }
        }
        catch { ctx.Diagnose("Console messages could not be read from the current page."); }
        return collected;
    }

    private static ConsoleLevel ParseLevel(string? s) => s switch
    {
        "info" => ConsoleLevel.Info,
        "warning" => ConsoleLevel.Warning,
        "error" => ConsoleLevel.Error,
        "debug" => ConsoleLevel.Debug,
        _ => ConsoleLevel.Log
    };
}
