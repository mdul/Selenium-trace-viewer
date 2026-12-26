using OpenQA.Selenium;
using OpenQA.Selenium.Chromium;
using SeleniumTraceViewer.Model;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Collects network traffic on Chrome/Edge from CDP <c>Network.*</c> events.
/// <para>
/// <see cref="Start"/> opens its own DevTools connection (<see cref="CdpConnection"/>) and attaches
/// to every tab, so the driver needs no special options and pop-up windows are covered too.
/// If no connection can be made (e.g. a cloud grid that blocks it), the Chromium "performance" log
/// is read instead, when the user's options enabled it
/// (<c>options.SetLoggingPreference("performance", LogLevel.All)</c>). No-ops when neither is available.
/// </para>
/// </summary>
internal class NetworkCollector
{
    public const string PerformanceLogType = "performance";

    // Bodies kept so DOM snapshots can render offline (scripts are never replayed).
    private static readonly HashSet<string> BodyResourceTypes = new(StringComparer.OrdinalIgnoreCase)
        { "Stylesheet", "Image", "Font" };
    private const int MaxBodyBytes = 5 * 1024 * 1024;

    private readonly Dictionary<string, Pending> _pending = new();
    private readonly ConcurrentQueue<(string Method, JsonElement Params, string? Session)> _events = new();
    private readonly ConcurrentDictionary<string, byte> _attachedTargets = new();
    private CdpConnection? _cdp;
    private bool _unavailable;
    private bool _capture;

    private class Pending
    {
        public required TraceNetworkEntry Entry;
        public required string CdpRequestId;
        public string? Session;           // the tab's CDP session, for getResponseBody
        public double RequestTs;          // CDP monotonic seconds
        public double ResponseTs;
    }

    /// <summary>True when events come over the DevTools connection rather than the performance log.</summary>
    public bool Connected => _cdp != null;

    /// <summary>
    /// Events and bodies are read with WebDriver commands. Some of those close an open JavaScript
    /// dialog; the DevTools connection doesn't.
    /// </summary>
    public bool UsesDriver => _cdp == null && !_unavailable;

    /// <summary>The same connection, for what must not disturb an open dialog.</summary>
    public DevToolsTabs Tabs { get; } = new();

    /// <summary>Tests only: skip the DevTools connection to exercise the performance-log fallback.</summary>
    internal static bool UseDevTools { get; set; } = true;

    /// <summary>
    /// Connects to Chrome/Edge's DevTools endpoint, attaches to every tab (and to tabs opened later)
    /// and enables the Network domain there. Other browsers, and failures, fall back to the performance log.
    /// Without <paramref name="capture"/> it only watches for dialogs.
    /// </summary>
    public void Start(IWebDriver driver, bool capture = true)
    {
        _capture = capture;
        if (!UseDevTools || !IsChromium(driver) || (driver as IHasCapabilities)?.Capabilities is not { } caps) return;
        var cdp = CdpConnection.TryConnect(caps);
        if (cdp == null) return;
        try
        {
            cdp.EventReceived += OnEvent;
            _cdp = cdp;
            // Tabs opened later are announced as targetCreated and attached in OnEvent.
            cdp.Send("Target.setDiscoverTargets", new JsonObject { ["discover"] = true });
            var targets = cdp.Send("Target.getTargets");
            foreach (var t in targets.GetProperty("targetInfos").EnumerateArray())
                if (t.GetProperty("type").GetString() == "page")
                    Attach(t.GetProperty("targetId").GetString()!, wait: true);
        }
        catch
        {
            // Not fatal: the performance log may still be there.
            Stop();
        }
    }

    private void Attach(string targetId, bool wait)
    {
        var cdp = _cdp;
        if (cdp == null || !_attachedTargets.TryAdd(targetId, 0)) return;
        var attach = Task.Run(async () =>
        {
            var result = await cdp.SendAsync("Target.attachToTarget",
                new JsonObject { ["targetId"] = targetId, ["flatten"] = true }).ConfigureAwait(false);
            var session = result.GetProperty("sessionId").GetString();
            if (_capture) await cdp.SendAsync("Network.enable", new JsonObject(), session).ConfigureAwait(false);
            if (session != null) await Tabs.AddAsync(cdp, targetId, session).ConfigureAwait(false);
        });
        // At start-up the first page must be ready before the first action; later tabs are attached
        // from the receive thread, which must not block on its own replies.
        if (wait) attach.GetAwaiter().GetResult();
    }

    /// <summary>Closes the DevTools connection.</summary>
    public void Stop()
    {
        var cdp = Interlocked.Exchange(ref _cdp, null);
        if (cdp == null) return;
        cdp.EventReceived -= OnEvent;
        Tabs.Clear();
        cdp.Dispose();
    }

    private void OnEvent(string method, JsonElement p, string? session)
    {
        if (method == "Target.targetCreated")
        {
            var info = p.GetProperty("targetInfo");
            if (info.GetProperty("type").GetString() == "page")
                Attach(info.GetProperty("targetId").GetString()!, wait: false);
            return;
        }
        if (method == "Target.targetDestroyed") Tabs.Remove(p.GetProperty("targetId").GetString()!);
        Tabs.OnEvent(method, session);
        if (method.StartsWith("Network.")) _events.Enqueue((method, p, session));
    }

    private static bool IsChromium(IWebDriver driver)
    {
        if (driver is ChromiumDriver) return true;
        var name = (driver as IHasCapabilities)?.Capabilities?.GetCapability("browserName") as string ?? "";
        return name is "chrome" or "chromium" or "msedge" or "MicrosoftEdge";
    }

    /// <summary>
    /// Processes the events received so far. Requests that finished (or failed) are attributed
    /// to <paramref name="actionId"/> and added to the trace; in-flight ones are kept.
    /// </summary>
    public void Flush(IWebDriver driver, string pageId, string? actionId, TraceContext ctx)
    {
        if (_cdp != null)
        {
            while (_events.TryDequeue(out var ev))
            {
                try { Handle(driver, ev.Method, ev.Params, ev.Session, pageId, actionId, ctx); }
                catch { }
            }
            return;
        }
        if (_unavailable) return;

        IEnumerable<OpenQA.Selenium.LogEntry> entries;
        try { entries = driver.Manage().Logs.GetLog(PerformanceLogType); }
        catch { _unavailable = true; return; }

        foreach (var logEntry in entries)
        {
            try
            {
                using var doc = JsonDocument.Parse(logEntry.Message);
                var message = doc.RootElement.GetProperty("message");
                var method = message.GetProperty("method").GetString();
                if (method != null) Handle(driver, method, message.GetProperty("params"), null, pageId, actionId, ctx);
            }
            catch { }
        }
    }

    /// <summary>Drops what the performance log holds from before the recording. The DevTools connection has no history.</summary>
    public void Discard(IWebDriver driver)
    {
        if (_cdp != null) return;
        try { driver.Manage().Logs.GetLog(PerformanceLogType); }
        catch { _unavailable = true; }
    }

    /// <summary>Adds requests still in flight at the end of the run.</summary>
    public void FlushPending(TraceContext ctx, string? actionId)
    {
        foreach (var p in _pending.Values)
        {
            p.Entry.ActionId = actionId;
            p.Entry.FailureText ??= p.Entry.Status == 0 ? "Pending at end of trace" : null;
            ctx.AddNetworkEntry(p.Entry);
        }
        _pending.Clear();
    }

    private void Handle(IWebDriver driver, string method, JsonElement p, string? session, string pageId, string? actionId, TraceContext ctx)
    {
        if (!method.StartsWith("Network.")) return;
        if (!p.TryGetProperty("requestId", out var idEl)) return;
        var cdpRequestId = idEl.GetString() ?? "";
        var requestId = session + "/" + cdpRequestId;

        switch (method)
        {
            case "Network.requestWillBeSent":
                {
                    var request = p.GetProperty("request");
                    var url = request.GetProperty("url").GetString() ?? "";
                    if (url.StartsWith("data:")) return;

                    // A redirect reuses the requestId: complete the previous hop first.
                    if (_pending.TryGetValue(requestId, out var prev) && p.TryGetProperty("redirectResponse", out var redirect))
                    {
                        ApplyResponse(prev, redirect);
                        Complete(prev, Num(p, "timestamp"), actionId, ctx);
                        _pending.Remove(requestId);
                    }

                    var ts = Num(p, "timestamp");
                    var wallMs = Num(p, "wallTime") * 1000;
                    var entry = new TraceNetworkEntry
                    {
                        RequestId = ctx.Ids.NextNetworkId(),
                        PageId = pageId,
                        StartedDateTime = DateTimeOffset.FromUnixTimeMilliseconds((long)wallMs).ToString("o"),
                        MonotonicTime = Clock.WallToMonotonicMs(wallMs),
                        Method = request.GetProperty("method").GetString() ?? "GET",
                        Url = url,
                        RequestHeaders = Headers(request, "headers"),
                        RequestPostData = request.TryGetProperty("postData", out var pd) ? pd.GetString() : null,
                        ResourceType = p.TryGetProperty("type", out var type) ? type.GetString() ?? "" : "",
                    };
                    _pending[requestId] = new Pending { Entry = entry, CdpRequestId = cdpRequestId, Session = session, RequestTs = ts };
                    break;
                }
            case "Network.responseReceived":
                {
                    if (!_pending.TryGetValue(requestId, out var pending)) return;
                    ApplyResponse(pending, p.GetProperty("response"));
                    pending.ResponseTs = Num(p, "timestamp");
                    break;
                }
            case "Network.loadingFinished":
                {
                    if (!_pending.Remove(requestId, out var pending)) return;
                    pending.Entry.BodySize = (long)Num(p, "encodedDataLength");
                    CaptureBody(driver, pending, ctx);
                    Complete(pending, Num(p, "timestamp"), actionId, ctx);
                    break;
                }
            case "Network.loadingFailed":
                {
                    if (!_pending.Remove(requestId, out var pending)) return;
                    pending.Entry.FailureText = p.TryGetProperty("errorText", out var err) ? err.GetString() : "Failed";
                    Complete(pending, Num(p, "timestamp"), actionId, ctx);
                    break;
                }
        }
    }

    private void CaptureBody(IWebDriver driver, Pending pending, TraceContext ctx)
    {
        var e = pending.Entry;
        if (!BodyResourceTypes.Contains(e.ResourceType)) return;
        if (e.Status < 200 || e.Status >= 300 || e.BodySize > MaxBodyBytes) return;
        try
        {
            string? body;
            bool base64;
            if (_cdp is { } cdp)
            {
                // In the tab's own session: Network is enabled there, not in the driver's CDP session.
                var result = cdp.Send("Network.getResponseBody",
                    new JsonObject { ["requestId"] = pending.CdpRequestId }, pending.Session);
                if (!result.TryGetProperty("body", out var b)) return;
                body = b.GetString();
                base64 = result.TryGetProperty("base64Encoded", out var enc) && enc.ValueKind == JsonValueKind.True;
            }
            else
            {
                if (driver is not ChromiumDriver chromium) return;
                var result = chromium.ExecuteCdpCommand("Network.getResponseBody",
                    new Dictionary<string, object?> { ["requestId"] = pending.CdpRequestId }) as Dictionary<string, object>;
                body = result?.GetValueOrDefault("body") as string;
                base64 = result?.GetValueOrDefault("base64Encoded") is true;
            }
            if (body == null) return;
            var bytes = base64 ? Convert.FromBase64String(body) : System.Text.Encoding.UTF8.GetBytes(body);
            if (bytes.Length > MaxBodyBytes) return;
            var extension = ExtensionFor(e.MimeType.Split(';')[0].Trim());
            if (e.ResourceType == "Stylesheet") extension = ".css";
            e.BodySha1 = ctx.Resources.SaveBytes("body", extension, bytes);
        }
        catch { /* evicted or unavailable; omit the missing asset */ }
    }

    private static string ExtensionFor(string mimeType) => mimeType.ToLowerInvariant() switch
    {
        "text/css" => ".css",
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/webp" => ".webp",
        "image/svg+xml" => ".svg",
        "image/x-icon" or "image/vnd.microsoft.icon" => ".ico",
        "font/woff2" => ".woff2",
        "font/woff" => ".woff",
        "font/ttf" => ".ttf",
        _ => ".bin",
    };

    private static void ApplyResponse(Pending pending, JsonElement response)
    {
        var e = pending.Entry;
        e.Status = (int)Num(response, "status");
        e.StatusText = response.TryGetProperty("statusText", out var st) ? st.GetString() ?? "" : "";
        e.ResponseHeaders = Headers(response, "headers");
        e.MimeType = response.TryGetProperty("mimeType", out var mt) ? mt.GetString() ?? "" : "";
        e.FromCache = (response.TryGetProperty("fromDiskCache", out var dc) && dc.GetBoolean())
                   || (response.TryGetProperty("fromServiceWorker", out var sw) && sw.GetBoolean());
        if (response.TryGetProperty("timing", out var timing) && timing.ValueKind == JsonValueKind.Object)
        {
            var sendStart = Num(timing, "sendStart");
            var sendEnd = Num(timing, "sendEnd");
            var headersEnd = Num(timing, "receiveHeadersEnd");
            e.Timings.Send = Math.Max(0, sendEnd - sendStart);
            e.Timings.Wait = Math.Max(0, headersEnd - sendEnd);
        }
    }

    private static void Complete(Pending pending, double endTs, string? actionId, TraceContext ctx)
    {
        var e = pending.Entry;
        var startOfBody = pending.ResponseTs > 0 ? pending.ResponseTs : pending.RequestTs;
        e.Timings.Receive = Math.Max(0, (endTs - startOfBody) * 1000);
        var total = Math.Max(0, (endTs - pending.RequestTs) * 1000);
        // Anything not explained by send/wait/receive is queueing, DNS, connect, etc.
        e.Timings.Blocked = Math.Max(0, total - e.Timings.Send - e.Timings.Wait - e.Timings.Receive);
        e.ActionId = actionId;
        ctx.AddNetworkEntry(e);
    }

    private static Dictionary<string, string> Headers(JsonElement parent, string name)
    {
        var result = new Dictionary<string, string>();
        if (!parent.TryGetProperty(name, out var headers) || headers.ValueKind != JsonValueKind.Object) return result;
        foreach (var h in headers.EnumerateObject())
            result[h.Name] = h.Value.ValueKind == JsonValueKind.String ? h.Value.GetString() ?? "" : h.Value.ToString();
        return result;
    }

    private static double Num(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
}
