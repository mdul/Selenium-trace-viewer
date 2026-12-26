using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace SeleniumTraceViewer.Export;

/// <summary>
/// Serves the list of tests and each trace's viewer to a browser on this computer. Viewers are made
/// when they're opened, so nothing is written next to the traces.
/// </summary>
internal sealed class ViewServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly TraceIndex _index;
    private volatile bool _stopped;

    public Uri Address { get; }

    private ViewServer(HttpListener listener, Uri address, TraceIndex index) => (_listener, Address, _index) = (listener, address, index);

    /// <summary>Starts listening, on any free port if <paramref name="port"/> is 0.</summary>
    public static ViewServer Start(TraceIndex index, int port = 0)
    {
        for (var attempt = 1; ; attempt++)
        {
            var use = port != 0 ? port : FreePort();
            var address = new Uri($"http://127.0.0.1:{use}/");
            var listener = new HttpListener();
            listener.Prefixes.Add(address.AbsoluteUri);
            try
            {
                listener.Start();
                return new ViewServer(listener, address, index);
            }
            catch (HttpListenerException) when (port == 0 && attempt < 5) { listener.Close(); } // taken in the meantime
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
        finally { probe.Stop(); }
    }

    /// <summary>Answers requests until the server is disposed.</summary>
    public async Task RunAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            // Not IsListening: that can still be true when closing the listener ends the wait.
            catch (Exception ex) when (_stopped && ex is (HttpListenerException or ObjectDisposedException or InvalidOperationException)) { return; }
            _ = Task.Run(() => Handle(context));
        }
    }

    private void Handle(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        try
        {
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
            response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";

            // Another host name means a website has pointed its own name at this computer to read traces.
            if (!string.Equals(request.Headers["Host"], Address.Authority, StringComparison.OrdinalIgnoreCase))
                Send(response, 403, "text/plain", "Open " + Address);
            else if (request.HttpMethod != "GET")
                Send(response, 405, "text/plain", "Not supported");
            else
                Route(request.Url!.AbsolutePath, response);
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { } // the browser went away
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            try { Send(response, 500, "text/plain", "Something went wrong. See the console."); } catch { }
        }
        finally
        {
            try { response.Close(); } catch { }
        }
    }

    private void Route(string path, HttpListenerResponse response)
    {
        const string trace = "/trace/";
        if (path == "/")
            Send(response, 200, "text/html", IndexPage);
        else if (path == "/api/tests")
            Send(response, 200, "application/json", ListTests());
        else if (path.StartsWith(trace, StringComparison.Ordinal) && _index.FileFor(path[trace.Length..]) is { } file)
            SendViewer(response, file);
        else
            Send(response, 404, "text/plain", "Not found. The trace may have been moved or deleted: go back and refresh the list.");
    }

    private string ListTests()
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (var test in _index.Scan()) test.WriteTo(json);
            json.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void SendViewer(HttpListenerResponse response, string file)
    {
        try
        {
            TraceArchive.ExportHtml(file, () =>
            {
                response.ContentType = "text/html; charset=utf-8";
                response.SendChunked = true;
                return new StreamWriter(response.OutputStream, new UTF8Encoding(false), 64 * 1024);
            });
        }
        catch (Exception ex) when (!response.SendChunked && ex is (InvalidDataException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException))
        {
            Send(response, 422, "text/plain", $"This trace can't be opened: {ex.Message}\n{file}");
        }
    }

    private static void Send(HttpListenerResponse response, int status, string type, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        response.StatusCode = status;
        response.ContentType = type + "; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        response.OutputStream.Write(bytes, 0, bytes.Length);
    }

    private static readonly string IndexPage = ReadIndexPage();

    private static string ReadIndexPage()
    {
        using var reader = new StreamReader(typeof(ViewServer).Assembly.GetManifestResourceStream("SeleniumTraceViewer.Export.Viewer.index.html")!);
        return reader.ReadToEnd();
    }

    public void Dispose()
    {
        _stopped = true;
        _listener.Close();
    }
}
