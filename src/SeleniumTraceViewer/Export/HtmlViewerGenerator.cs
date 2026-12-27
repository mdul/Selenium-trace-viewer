using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SeleniumTraceViewer.Export;

/// <summary>
/// Builds the single-file HTML viewer, and the page that compares traces, from the embedded
/// templates in Export/Viewer. The trace JSON and every resource (as data: URLs) are inlined, because a page opened from
/// file:// can't fetch neighbouring files and a single file is easiest to attach or share.
/// </summary>
internal static class HtmlViewerGenerator
{
    /// <summary>Writes the viewer for a trace that's in memory (e.g. read back from a zip).</summary>
    public static void Write(TextWriter output, string traceJson, IEnumerable<(string Key, Func<byte[]> Bytes)> resources)
        => WriteTo(output, w => w.Write(EscapeForScript(traceJson)), resources);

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

    /// <summary>Writes the page that compares traces. The first is the baseline.</summary>
    public static void WriteComparison(TextWriter output, IReadOnlyList<(string File, TraceArchive.OpenTrace Trace)> runs)
        => Fill(output, "compare.html", new()
        {
            ["VIEWER_CSS"] = w => w.Write(ReadTemplate("viewer.css")),
            ["COMPARE_CSS"] = w => w.Write(ReadTemplate("compare.css")),
            ["TRACES"] = w =>
            {
                foreach (var (file, trace) in runs)
                {
                    w.Write($"<script type=\"application/json\" class=\"trace\" data-file=\"{WebUtility.HtmlEncode(file)}\">");
                    w.Write(EscapeForScript(trace.Json));
                    w.Write("</script><script type=\"application/json\">");
                    WriteResources(w, trace.Resources);
                    w.Write("</script>\n");
                }
            },
            ["TRACE_JS"] = w => w.Write(ReadTemplate("trace.js")),
            ["DIFF_JS"] = w => w.Write(ReadTemplate("diff.js")),
            ["COMPARE_JS"] = w => w.Write(ReadTemplate("compare.js")),
        });

    private static void WriteTo(TextWriter output, Action<TextWriter> writeTraceJson, IEnumerable<(string Key, Func<byte[]> Bytes)> resources)
        => Fill(output, "viewer.html", new()
        {
            ["VIEWER_CSS"] = w => w.Write(ReadTemplate("viewer.css")),
            ["TRACE_JSON"] = writeTraceJson,
            ["RESOURCES"] = w => WriteResources(w, resources),
            ["TRACE_JS"] = w => w.Write(ReadTemplate("trace.js")),
            ["VIEWER_JS"] = w => w.Write(ReadTemplate("viewer.js")),
        });

    private static readonly Regex Placeholder = new(@"/\*__([A-Z_]+)__\*/", RegexOptions.CultureInvariant);

    /// <summary>Copies the template, writing each <c>/*__NAME__*/</c> with its part. What the parts contain isn't looked at.</summary>
    private static void Fill(TextWriter output, string templateName, Dictionary<string, Action<TextWriter>> parts)
    {
        var template = ReadTemplate(templateName).Replace("__NONCE__", Guid.NewGuid().ToString("N"));
        var position = 0;
        foreach (Match placeholder in Placeholder.Matches(template))
        {
            output.Write(template.Substring(position, placeholder.Index - position));
            parts[placeholder.Groups[1].Value](output);
            position = placeholder.Index + placeholder.Length;
        }
        output.Write(template.Substring(position));
    }

    private static void WriteResources(TextWriter output, IEnumerable<(string Key, Func<byte[]> Bytes)> resources)
    {
        output.Write('{');
        var first = true;
        foreach (var (key, bytes) in resources)
        {
            if (!first) output.Write(',');
            first = false;
            output.Write('"');
            output.Write(JsonEncodedText.Encode(key).ToString());
            output.Write("\":\"data:");
            output.Write(MimeTypeFor(key)); output.Write(";base64,");
            output.Write(Convert.ToBase64String(bytes())); output.Write('"');
        }
        output.Write('}');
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
