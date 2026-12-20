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

    private static string DefaultHtmlPath(string traceZipPath)
    {
        var path = traceZipPath.EndsWith(FileSystemTraceStorage.TraceExtension, StringComparison.OrdinalIgnoreCase)
            ? traceZipPath[..^FileSystemTraceStorage.TraceExtension.Length]
            : Path.ChangeExtension(traceZipPath, null);
        return path + FileSystemTraceStorage.ViewerExtension;
    }
}
