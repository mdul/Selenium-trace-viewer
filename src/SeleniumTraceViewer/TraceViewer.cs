using System.Diagnostics;
using SeleniumTraceViewer.Export;

namespace SeleniumTraceViewer;

/// <summary>The HTML viewer, as a separate step from recording.</summary>
public static class TraceViewer
{
    /// <summary>
    /// Writes a self-contained HTML viewer for a saved <c>.trace.zip</c>. Use it for traces
    /// recorded without <see cref="TraceOptions.ExportHtml"/>.
    /// </summary>
    /// <returns>The path of the written HTML file.</returns>
    public static string ExportHtml(string traceZipPath, string? htmlPath = null)
    {
        if (string.IsNullOrWhiteSpace(traceZipPath)) throw new ArgumentException("A trace path is required.", nameof(traceZipPath));
        htmlPath ??= DefaultHtmlPath(traceZipPath);
        if (string.Equals(Path.GetFullPath(traceZipPath), Path.GetFullPath(htmlPath), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a different output path from the archive.", nameof(htmlPath));
        TraceArchive.ExportHtml(traceZipPath, htmlPath);
        return htmlPath;
    }

    /// <summary>
    /// Shows the traces in a folder and its subfolders in the browser, for example those of a nightly
    /// run: failed tests first, and a click opens a test's trace. Also opens a single <c>.trace.zip</c>.
    /// The page is served on this computer only, until Ctrl+C; the method returns then.
    /// </summary>
    /// <param name="path">A folder, or a <c>.trace.zip</c>.</param>
    /// <param name="port">The port to use, or 0 for a free one.</param>
    /// <param name="openBrowser">False to only print the address.</param>
    public static void Open(string path, int port = 0, bool openBrowser = true)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A path is required.", nameof(path));
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port), port, "Use a port from 1 to 65535, or 0 for a free one.");
        if (!Directory.Exists(path))
        {
            if (!File.Exists(path)) throw new FileNotFoundException($"There is no folder or trace at {Path.GetFullPath(path)}.", path);
            if (!TraceIndex.IsTrace(path)) throw new ArgumentException($"Not a {FileSystemTraceStorage.TraceExtension} file: {path}", nameof(path));
        }

        var index = new TraceIndex(path);
        var tests = index.Scan();
        if (tests.Count == 0)
        {
            Console.WriteLine($"No traces found in {Path.GetFullPath(path)}.");
            return;
        }

        using var server = ViewServer.Start(index, port);
        void Stop(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            server.Dispose();
        }
        Console.CancelKeyPress += Stop;
        try
        {
            // One trace: skip the list.
            var address = tests is [{ Key: { } key }] ? new Uri(server.Address, "trace/" + key) : server.Address;
            Console.WriteLine($"{tests.Count} test{(tests.Count == 1 ? "" : "s")}, {tests.Count(t => t.Status == "failed")} failed");
            Console.WriteLine($"{address}  (Ctrl+C to stop)");
            if (openBrowser) OpenBrowser(address);
            // Not on the calling thread: a UI or STA test thread would wait for itself.
            Task.Run(server.RunAsync).GetAwaiter().GetResult();
        }
        finally { Console.CancelKeyPress -= Stop; }
    }

    private static void OpenBrowser(Uri address)
    {
        try { Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Console.WriteLine($"Couldn't open the browser ({ex.Message}). Open the address yourself."); }
    }

    private static string DefaultHtmlPath(string traceZipPath)
    {
        var path = traceZipPath.EndsWith(FileSystemTraceStorage.TraceExtension, StringComparison.OrdinalIgnoreCase)
            ? traceZipPath[..^FileSystemTraceStorage.TraceExtension.Length]
            : Path.ChangeExtension(traceZipPath, null);
        return path + FileSystemTraceStorage.ViewerExtension;
    }
}
