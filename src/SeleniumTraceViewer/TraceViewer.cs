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
    /// More traces can be dropped on the page. It is served on this computer only, until Ctrl+C; the method
    /// returns then.
    /// </summary>
    /// <param name="path">A folder, or a <c>.trace.zip</c>. Without it, the page starts empty, to drop traces on.</param>
    /// <param name="port">The port to use, or 0 for a free one.</param>
    /// <param name="openBrowser">False to only print the address.</param>
    public static void Open(string? path = null, int port = 0, bool openBrowser = true)
    {
        if (path == null)
        {
            CheckPort(port);
            Serve(new TraceIndex(), port, openBrowser, "", "Drop .trace.zip files on the page to look at them.");
            return;
        }
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A path is required.", nameof(path));
        CheckPort(port);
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

        // One trace: skip the list.
        Serve(index, port, openBrowser, tests is [{ Key: { } key }] ? "trace/" + key : "",
            $"{tests.Count} test{(tests.Count == 1 ? "" : "s")}, {tests.Count(t => t.Status == "failed")} failed");
    }

    /// <summary>
    /// Shows what differs between two traces of the same test or script, side by side in the browser:
    /// steps, DOM, screenshots, network, console and errors. Compare a passing run with a failing one, or
    /// the same test before and after a change. The page is served on this computer only, until Ctrl+C;
    /// the method returns then.
    /// </summary>
    /// <param name="baselinePath">The <c>.trace.zip</c> to compare with, for example of a run that passed. Shown as A, on the left.</param>
    /// <param name="otherPath">The other <c>.trace.zip</c>. Shown as B, on the right.</param>
    /// <param name="port">The port to use, or 0 for a free one.</param>
    /// <param name="openBrowser">False to only print the address.</param>
    public static void Compare(string baselinePath, string otherPath, int port = 0, bool openBrowser = true)
    {
        CheckTrace(baselinePath, nameof(baselinePath));
        CheckTrace(otherPath, nameof(otherPath));
        Compare([baselinePath, otherPath], port, openBrowser);
    }

    /// <summary>
    /// Compares several runs of the same test or script: an overview shows which steps differ in which run, and
    /// any two of them can be looked at side by side.
    /// </summary>
    /// <param name="tracePaths">
    /// From 2 to 20 <c>.trace.zip</c> files. The first is the baseline that the others are compared with; the page
    /// can change that.
    /// </param>
    /// <param name="port">The port to use, or 0 for a free one.</param>
    /// <param name="openBrowser">False to only print the address.</param>
    public static void Compare(IEnumerable<string> tracePaths, int port = 0, bool openBrowser = true)
    {
        var files = CheckTraces(tracePaths).Select(Path.GetFullPath).ToArray();
        CheckPort(port);
        var index = new TraceIndex(files);
        index.Scan();
        Serve(index, port, openBrowser, "compare/" + string.Join("/", files.Select(TraceIndex.KeyFor)),
            $"Comparing {string.Join("\n     with ", files)}");
    }

    /// <summary>
    /// Writes the comparison of two traces to a self-contained HTML file, for example to attach it to a CI
    /// run or a bug report. See <see cref="Compare(string, string, int, bool)"/>.
    /// </summary>
    /// <param name="baselinePath">The <c>.trace.zip</c> to compare with. Shown as A, on the left.</param>
    /// <param name="otherPath">The other <c>.trace.zip</c>. Shown as B, on the right.</param>
    /// <param name="htmlPath">The file to write. By default <c>&lt;other trace&gt;.compare.html</c>, next to the other trace.</param>
    /// <returns>The path of the written HTML file.</returns>
    public static string ExportComparison(string baselinePath, string otherPath, string? htmlPath = null)
    {
        CheckTrace(baselinePath, nameof(baselinePath));
        CheckTrace(otherPath, nameof(otherPath));
        return ExportComparison([baselinePath, otherPath], htmlPath);
    }

    /// <summary>
    /// Writes the comparison of several runs to a self-contained HTML file. All traces are in it, with their
    /// screenshots. See <see cref="Compare(IEnumerable{string}, int, bool)"/>.
    /// </summary>
    /// <param name="tracePaths">From 2 to 20 <c>.trace.zip</c> files, the baseline first.</param>
    /// <param name="htmlPath">The file to write. By default <c>&lt;last trace&gt;.compare.html</c>, next to the last trace.</param>
    /// <returns>The path of the written HTML file.</returns>
    public static string ExportComparison(IEnumerable<string> tracePaths, string? htmlPath = null)
    {
        var files = CheckTraces(tracePaths);
        htmlPath ??= Path.ChangeExtension(DefaultHtmlPath(files[files.Length - 1]), ".compare" + FileSystemTraceStorage.ViewerExtension);
        if (files.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(htmlPath), StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Choose a different output path from the archives.", nameof(htmlPath));
        TraceArchive.ExportComparison(files, htmlPath);
        return htmlPath;
    }

    private static string[] CheckTraces(IEnumerable<string> tracePaths)
    {
        var files = (tracePaths ?? throw new ArgumentNullException(nameof(tracePaths))).ToArray();
        if (files.Length is < 2 or > TraceArchive.MaxCompared)
            throw new ArgumentException($"Compare from 2 to {TraceArchive.MaxCompared} traces, not {files.Length}.", nameof(tracePaths));
        foreach (var file in files) CheckTrace(file, nameof(tracePaths));
        return files;
    }

    private static void CheckTrace(string path, string name)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A trace path is required.", name);
        if (!File.Exists(path)) throw new FileNotFoundException($"There is no trace at {Path.GetFullPath(path)}.", path);
        if (!TraceIndex.IsTrace(path)) throw new ArgumentException($"Not a {FileSystemTraceStorage.TraceExtension} file: {path}", name);
    }

    private static void CheckPort(int port)
    {
        if (port is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Use a port from 1 to 65535, or 0 for a free one.");
    }

    /// <summary>Serves the pages and opens <paramref name="page"/>, until Ctrl+C.</summary>
    private static void Serve(TraceIndex index, int port, bool openBrowser, string page, string summary)
    {
        using var server = ViewServer.Start(index, port);
        void Stop(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            server.Dispose();
        }
        Console.CancelKeyPress += Stop;
        try
        {
            var address = new Uri(server.Address, page);
            Console.WriteLine(summary);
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
