using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SeleniumTraceViewer.Export;

/// <summary>
/// The <c>.trace.zip</c> layout: <c>trace.json</c>, <c>metadata.json</c> and <c>resources/*</c>
/// (screenshots and captured response bodies) at the root.
/// </summary>
internal static class TraceArchive
{
    public const string TraceEntry = "trace.json";
    public const string MetadataEntry = "metadata.json";
    public const string ResourcePrefix = "resources/";

    // Already-compressed formats are stored as-is; deflating them only costs time.
    private static readonly HashSet<string> Stored = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".woff", ".woff2", ".ico" };

    public static void Write(string zipPath, string traceJsonPath, string metadataJson, string resourceDir)
    {
        using var file = new FileStream(zipPath, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(traceJsonPath, TraceEntry, CompressionLevel.Optimal);
        WriteText(zip, MetadataEntry, metadataJson);
        if (!Directory.Exists(resourceDir)) return;
        foreach (var path in Directory.GetFiles(resourceDir).OrderBy(p => p, StringComparer.Ordinal))
        {
            var level = Stored.Contains(Path.GetExtension(path)) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
            zip.CreateEntryFromFile(path, ResourcePrefix + Path.GetFileName(path), level);
        }
    }

    // Only the import path accepts externally supplied archives. Bound allocations and
    // expand each resource when the viewer writer reaches it.
    private const int MiB = 1024 * 1024;

    /// <summary>The largest trace that can be opened, unpacked.</summary>
    public const long MaxSize = 512 * MiB;
    public const long MaxTraceJsonSize = 128 * MiB;
    private const long MaxResourceSize = 64 * MiB;

    private static readonly Regex ResourceName = new(@"\Aresources/[A-Za-z0-9][A-Za-z0-9._-]{0,254}\z");

    public static void ExportHtml(string zipPath, string htmlPath) => ExportHtml(zipPath, () => CreateFile(htmlPath));

    public static void ExportComparison(IReadOnlyList<string> zipPaths, string htmlPath)
        => ExportComparison(zipPaths, () => CreateFile(htmlPath));

    /// <summary>Throws if the archive isn't a trace that can be shown.</summary>
    public static void Check(string zipPath) => Open(zipPath).Dispose();

    private static StreamWriter CreateFile(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        return new StreamWriter(path, append: false, new UTF8Encoding(false));
    }

    /// <summary>Writes the viewer. <paramref name="open"/> is called once the archive was found to be valid.</summary>
    public static void ExportHtml(string zipPath, Func<TextWriter> open)
    {
        using var trace = Open(zipPath);
        using var output = open();
        HtmlViewerGenerator.Write(output, trace.Json, trace.Resources);
    }

    /// <summary>The most traces that one page compares. All of them are in it, with their pictures.</summary>
    public const int MaxCompared = 20;

    /// <summary>
    /// Writes the page that compares traces, the first being the baseline. <paramref name="open"/> is called once
    /// all were found to be valid.
    /// </summary>
    public static void ExportComparison(IReadOnlyList<string> zipPaths, Func<TextWriter> open)
    {
        var traces = new List<(string File, OpenTrace Trace)>();
        try
        {
            foreach (var path in zipPaths)
            {
                try { traces.Add((TraceIndex.NameOf(path), Open(path))); }
                catch (InvalidDataException ex) { throw new InvalidDataException($"{Path.GetFileName(path)}: {ex.Message}", ex); }
            }
            using var output = open();
            HtmlViewerGenerator.WriteComparison(output, traces);
        }
        finally
        {
            foreach (var (_, trace) in traces) trace.Dispose();
        }
    }

    /// <summary>A checked archive: its trace.json, and its resources, which are read when they're asked for.</summary>
    internal sealed class OpenTrace(ZipArchive zip, string json, IReadOnlyList<ZipArchiveEntry> resources) : IDisposable
    {
        public string Json => json;
        public IEnumerable<(string Key, Func<byte[]> Bytes)> Resources => resources
            .OrderBy(e => e.FullName, StringComparer.Ordinal)
            .Select(e => (e.FullName, (Func<byte[]>)(() => ReadEntry(e))));
        public void Dispose() => zip.Dispose();
    }

    private static OpenTrace Open(string zipPath)
    {
        var zip = ZipFile.OpenRead(zipPath);
        try { return Check(zip); }
        catch { zip.Dispose(); throw; }
    }

    private static OpenTrace Check(ZipArchive zip)
    {
        var trace = zip.GetEntry(TraceEntry) ?? throw new InvalidDataException("Missing trace.json.");
        var remaining = MaxSize;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var resources = new List<ZipArchiveEntry>();
        foreach (var entry in zip.Entries)
        {
            if (!names.Add(entry.FullName)) throw new InvalidDataException("Duplicate archive entry.");
            if (entry.Length > remaining || entry.Length > (entry == trace ? MaxTraceJsonSize : MaxResourceSize))
                throw new InvalidDataException("Trace exceeds the HTML import size limit.");
            remaining -= entry.Length;
            if (!entry.FullName.StartsWith(ResourcePrefix, StringComparison.Ordinal) || entry.FullName == ResourcePrefix)
                continue;
            if (!ResourceName.IsMatch(entry.FullName)) throw new InvalidDataException("Invalid resource name.");
            resources.Add(entry);
        }

        var bytes = ReadEntry(trace);
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 256 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.String || !TraceSchema.IsSupported(version.GetString())
                || !root.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("Unsupported or incomplete trace document.");
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid trace.json.", ex); }

        return new OpenTrace(zip, Encoding.UTF8.GetString(bytes), resources);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        var bytes = new byte[checked((int)entry.Length)];
        for (int offset = 0; offset < bytes.Length;)
        {
            var count = stream.Read(bytes, offset, bytes.Length - offset);
            if (count == 0) throw new InvalidDataException("Incomplete archive entry.");
            offset += count;
        }
        if (stream.ReadByte() != -1) throw new InvalidDataException("Incorrect archive entry length.");
        return bytes;
    }

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
