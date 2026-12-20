using System.Text;
using System.Text.Json;

namespace SeleniumTraceViewer.Export;

/// <summary>
/// Builds the single-file HTML viewer from the embedded Viewer/viewer.{html,css,js} templates.
/// The trace JSON and every resource (as data: URLs) are inlined, because a page opened from
/// file:// can't fetch neighbouring files and a single file is easiest to attach or share.
/// </summary>
internal static class HtmlViewerGenerator
{
    /// <summary>Writes the viewer for a trace that's in memory (e.g. read back from a zip).</summary>
    public static void Write(string htmlPath, string traceJson, IEnumerable<(string Key, Func<byte[]> Bytes)> resources)
    {
        using var writer = new StreamWriter(htmlPath, append: false, new UTF8Encoding(false));
        WriteTo(writer, w => w.Write(EscapeForScript(traceJson)), resources);
    }

    /// <summary>
    /// Writes the viewer from files: trace.json is copied through in chunks and resources are
    /// read one at a time, so a long trace isn't held in memory.
    /// </summary>
    public static void Write(string htmlPath, string traceJsonPath, string resourceDir)
    {
        var files = Directory.Exists(resourceDir)
            ? Directory.GetFiles(resourceDir).OrderBy(p => p, StringComparer.Ordinal).ToArray()
            : [];
        using var writer = new StreamWriter(htmlPath, append: false, new UTF8Encoding(false));
        WriteTo(writer, w =>
            {
                using var reader = new StreamReader(traceJsonPath, Encoding.UTF8);
                var buffer = new char[64 * 1024];
                int read;
                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                    w.Write(EscapeForScript(new string(buffer, 0, read)));
            },
            files.Select(f => (TraceArchive.ResourcePrefix + Path.GetFileName(f), (Func<byte[]>)(() => File.ReadAllBytes(f)))));
    }

    private static readonly string[] Placeholders = ["/*__VIEWER_CSS__*/", "/*__TRACE_JSON__*/", "/*__RESOURCES__*/", "/*__VIEWER_JS__*/"];

    private static void WriteTo(TextWriter output, Action<TextWriter> writeTraceJson, IEnumerable<(string Key, Func<byte[]> Bytes)> resources)
    {
        var template = ReadTemplate("viewer.html").Replace("__NONCE__", Guid.NewGuid().ToString("N"));
        var position = 0;
        while (true)
        {
            // The next placeholder in the template, whatever order they're in.
            var next = Placeholders
                .Select(p => (Name: p, Index: template.IndexOf(p, position, StringComparison.Ordinal)))
                .Where(p => p.Index >= 0)
                .OrderBy(p => p.Index)
                .FirstOrDefault();
            if (next.Name == null) break;

            output.Write(template.Substring(position, next.Index - position));
            switch (next.Name)
            {
                case "/*__VIEWER_CSS__*/": output.Write(ReadTemplate("viewer.css")); break;
                case "/*__VIEWER_JS__*/": output.Write(ReadTemplate("viewer.js")); break;
                case "/*__TRACE_JSON__*/": writeTraceJson(output); break;
                case "/*__RESOURCES__*/":
                    output.Write('{');
                    var first = true;
                    foreach (var (key, bytes) in resources)
                    {
                        if (!first) output.Write(',');
                        first = false;
                        output.Write(JsonSerializer.Serialize(key));
                        output.Write(":\"data:");
                        output.Write(MimeTypeFor(key)); output.Write(";base64,");
                        output.Write(Convert.ToBase64String(bytes())); output.Write('"');
                    }
                    output.Write('}');
                    break;
            }
            position = next.Index + next.Name.Length;
        }
        output.Write(template.Substring(position));
    }

    // Keeps "</script>", "<!--" and the like in trace data from ending the script element. '<'
    // only occurs inside JSON strings, where \u003C means the same, so this is safe for any chunk.
    private static string EscapeForScript(string json) => json.Replace("<", "\\u003C");

    internal static string MimeTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".ico" => "image/x-icon",
        ".css" => "text/css",
        ".woff" => "font/woff",
        ".woff2" => "font/woff2",
        ".ttf" => "font/ttf",
        ".otf" => "font/otf",
        ".json" => "application/json",
        ".js" => "text/javascript",
        ".html" => "text/html",
        _ => "application/octet-stream",
    };

    private static string ReadTemplate(string name)
    {
        var assembly = typeof(HtmlViewerGenerator).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(n => n.EndsWith("Viewer." + name, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
