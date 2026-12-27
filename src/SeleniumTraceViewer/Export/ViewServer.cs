using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace SeleniumTraceViewer.Export;

/// <summary>
/// Serves the list of tests, each trace's viewer and comparisons to a browser on this computer. Pages are made
/// when they're opened, so nothing is written next to the traces. Traces added in the browser are kept in a
/// temporary folder until the server stops.
/// </summary>
internal sealed class ViewServer : IDisposable
{
    private readonly HttpListener _listener;
    private readonly TraceIndex _index;
    private volatile bool _stopped;
    private readonly object _adding = new();
    private string? _added; // the temporary folder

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
            else if (request.HttpMethod == "POST" && request.Url!.AbsolutePath == "/api/traces")
                AddTrace(request, response);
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
        const string trace = "/trace/", compare = "/compare/";
        if (path == "/")
            Send(response, 200, "text/html", IndexPage);
        else if (path == "/api/tests")
            Send(response, 200, "application/json", ListTests());
        else if (path.StartsWith(trace, StringComparison.Ordinal) && _index.FileFor(path[trace.Length..]) is { } file)
            SendPage(response, open => TraceArchive.ExportHtml(file, open), file);
        else if (path.StartsWith(compare, StringComparison.Ordinal)
                 && path[compare.Length..].Split('/').Select(_index.FileFor).ToArray() is { Length: >= 2 and <= TraceArchive.MaxCompared } files && files.All(f => f != null))
            SendPage(response, open => TraceArchive.ExportComparison(files!, open), string.Join("\n", files));
        else
            Send(response, 404, "text/plain", "Not found. The trace may have been moved or deleted: go back and refresh the list.");
    }

    private const long MaxAdded = 512L * 1024 * 1024; // as for opening a trace

    /// <summary>Saves a trace that was chosen or dropped in the browser, and answers with its key.</summary>
    private void AddTrace(HttpListenerRequest request, HttpListenerResponse response)
    {
        // Any website can send a request here, but the browser says which one it was.
        if (request.Headers["Origin"] != Address.GetLeftPart(UriPartial.Authority))
        {
            Send(response, 403, "text/plain", "Open " + Address);
            return;
        }

        string folder;
        lock (_adding)
        {
            if (_added == null)
            {
                // The list shows the folder's name for traces without a run ID.
                var made = Path.Combine(Path.GetTempPath(), "selenium-traces-" + Guid.NewGuid().ToString("N"), "Added files");
                Directory.CreateDirectory(made);
                _index.Add(made);
                _added = made;
            }
            folder = _added;
        }

        var part = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part"); // the list doesn't look at these
        try
        {
            using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = new byte[81920];
                long size = 0;
                for (int read; (read = request.InputStream.Read(buffer, 0, buffer.Length)) > 0;)
                {
                    if ((size += read) > MaxAdded) throw new InvalidDataException("The file is too large.");
                    file.Write(buffer, 0, read);
                }
            }
            TraceArchive.Check(part);

            string saved;
            lock (_adding)
            {
                if (_stopped) return;
                var name = SafeName(request.Headers["X-File-Name"]);
                saved = Path.Combine(folder, name + FileSystemTraceStorage.TraceExtension);
                for (var n = 2; File.Exists(saved); n++) saved = Path.Combine(folder, $"{name} ({n}){FileSystemTraceStorage.TraceExtension}");
                File.Move(part, saved);
            }
            Send(response, 200, "application/json", $"{{\"key\":\"{_index.ListedKeyFor(saved)}\"}}");
        }
        catch (InvalidDataException ex) { Send(response, 422, "text/plain", $"This isn't a trace that can be opened. ({ex.Message})"); }
        finally { File.Delete(part); }
    }

    // The name comes from the browser: only what can't lead out of the folder, or be a device, is kept.
    private static string SafeName(string? encoded)
    {
        var name = Uri.UnescapeDataString(encoded ?? "").Split('/', '\\').Last();
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) name = TraceIndex.IsTrace(name) ? TraceIndex.NameOf(name) : name[..^4];
        name = new string(name.Select(c => char.IsLetterOrDigit(c) || " ._-()".Contains(c) ? c : '_').Take(100).ToArray()).Trim(' ', '.');
        return name.Length == 0 ? "trace" : Path.GetFileNameWithoutExtension(name).ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" ? "_" + name : name;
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

    private static void SendPage(HttpListenerResponse response, Action<Func<TextWriter>> write, string files)
    {
        try
        {
            write(() =>
            {
                response.ContentType = "text/html; charset=utf-8";
                response.SendChunked = true;
                return new StreamWriter(response.OutputStream, new UTF8Encoding(false), 64 * 1024);
            });
        }
        catch (Exception ex) when (!response.SendChunked && ex is (InvalidDataException or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException))
        {
            Send(response, 422, "text/plain", $"This trace can't be opened: {ex.Message}\n{files}");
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
        lock (_adding)
        {
            if (_added == null) return;
            try { Directory.Delete(Path.GetDirectoryName(_added)!, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // still being read: it's in the temporary folder
            _added = null;
        }
    }
}
