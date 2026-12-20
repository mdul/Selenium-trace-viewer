using OpenQA.Selenium;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// A minimal Chrome DevTools Protocol client over the browser's websocket.
/// <para>
/// Selenium's own <c>DevToolsSession</c> isn't used: it refuses browsers newer than the CDP
/// versions a Selenium release ships, and on Windows it connects to <c>localhost</c>, which
/// costs about 2 s per connection while IPv6 is tried first. Only stable, version-independent
/// commands are sent here (<c>Target.*</c>, <c>Network.enable</c>, <c>Network.getResponseBody</c>).
/// </para>
/// </summary>
internal sealed class CdpConnection : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(5);

    private readonly ClientWebSocket _socket;
    private readonly CancellationTokenSource _closing = new();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _calls = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private int _nextId;

    /// <summary>Raised on the receive thread: method, params and the target session the event came from.</summary>
    public event Action<string, JsonElement, string?>? EventReceived;

    private CdpConnection(ClientWebSocket socket)
    {
        _socket = socket;
        _ = Task.Run(ReceiveLoop);
    }

    /// <summary>
    /// Connects to a local Chrome/Edge (from <c>debuggerAddress</c>) or a Grid's <c>se:cdp</c> endpoint.
    /// Returns null when neither is reachable.
    /// </summary>
    public static CdpConnection? TryConnect(ICapabilities capabilities)
    {
        foreach (var url in CandidateUrls(capabilities))
        {
            var socket = new ClientWebSocket();
            try
            {
                using var timeout = new CancellationTokenSource(ConnectTimeout);
                Task.Run(() => socket.ConnectAsync(new Uri(url), timeout.Token)).GetAwaiter().GetResult();
                return new CdpConnection(socket);
            }
            catch { socket.Dispose(); }
        }
        return null;
    }

    private static IEnumerable<string> CandidateUrls(ICapabilities capabilities)
    {
        foreach (var key in new[] { "goog:chromeOptions", "ms:edgeOptions" })
        {
            if (capabilities.GetCapability(key) is not IDictionary<string, object> options
                || options.TryGetValue("debuggerAddress", out var value) is false
                || value is not string address || address.Length == 0)
                continue;
            var url = BrowserWebSocketUrl(address);
            if (url != null) yield return url;
        }
        if (capabilities.GetCapability("se:cdp") is string cdp && cdp.Length > 0)
            yield return cdp;
    }

    /// <summary>Asks <c>/json/version</c> for the browser-level websocket, preferring 127.0.0.1 over localhost.</summary>
    private static string? BrowserWebSocketUrl(string debuggerAddress)
    {
        var colon = debuggerAddress.LastIndexOf(':');
        if (colon < 0) return null;
        var host = debuggerAddress[..colon];
        var port = debuggerAddress[(colon + 1)..];
        var hosts = host == "localhost" ? new[] { "127.0.0.1", "localhost" } : new[] { host };
        using var http = new HttpClient { Timeout = ConnectTimeout };
        foreach (var h in hosts)
        {
            try
            {
                var json = Task.Run(() => http.GetStringAsync($"http://{h}:{port}/json/version")).GetAwaiter().GetResult();
                using var doc = JsonDocument.Parse(json);
                var ws = doc.RootElement.GetProperty("webSocketDebuggerUrl").GetString();
                if (ws == null) continue;
                // The browser reports "localhost" again; keep the host that answered.
                var uri = new UriBuilder(ws) { Host = h };
                return uri.Uri.ToString();
            }
            catch { }
        }
        return null;
    }

    /// <summary>Sends a command and waits for its result. Throws on a CDP error or timeout.</summary>
    public JsonElement Send(string method, JsonObject? parameters = null, string? sessionId = null)
        => Task.Run(() => SendAsync(method, parameters, sessionId)).GetAwaiter().GetResult();

    public async Task<JsonElement> SendAsync(string method, JsonObject? parameters = null, string? sessionId = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JsonObject() };
        if (sessionId != null) message["sessionId"] = sessionId;
        var call = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _calls[id] = call;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
            await _sendLock.WaitAsync(_closing.Token).ConfigureAwait(false);
            try { await _socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _closing.Token).ConfigureAwait(false); }
            finally { _sendLock.Release(); }
            // Task.WaitAsync isn't on .NET Framework.
            var done = await Task.WhenAny(call.Task, Task.Delay(CommandTimeout, _closing.Token)).ConfigureAwait(false);
            if (done != call.Task) throw new WebDriverException($"No reply to {method} within {CommandTimeout.TotalSeconds:0} s.");
            return await call.Task.ConfigureAwait(false);
        }
        finally { _calls.TryRemove(id, out _); }
    }

    private async Task ReceiveLoop()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        try
        {
            while (_socket.State == WebSocketState.Open && !_closing.IsCancellationRequested)
            {
                var result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), _closing.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) break;
                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;
                Dispatch(message.ToArray());
                message.SetLength(0);
            }
        }
        catch { /* closed or cancelled */ }
        foreach (var call in _calls.Values) call.TrySetException(new WebDriverException("DevTools connection closed."));
    }

    private void Dispatch(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var id))
            {
                if (!_calls.TryGetValue(id, out var call)) return;
                if (root.TryGetProperty("error", out var error))
                    call.TrySetException(new WebDriverException($"CDP error: {error}"));
                else
                    call.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : default);
                return;
            }
            if (!root.TryGetProperty("method", out var methodEl) || methodEl.GetString() is not { } method) return;
            var p = root.TryGetProperty("params", out var pe) ? pe.Clone() : default;
            var session = root.TryGetProperty("sessionId", out var s) ? s.GetString() : null;
            EventReceived?.Invoke(method, p, session);
        }
        catch { /* a malformed or unexpected message is ignored */ }
    }

    public void Dispose()
    {
        if (_closing.IsCancellationRequested) return;
        _closing.Cancel();
        try { _socket.Abort(); } catch { }
        _socket.Dispose();
    }
}
