using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SeleniumTraceViewer.Export;

namespace SeleniumTraceViewer.Tool;

/// <summary>
/// Finds the traces in the given files and folders. Every <see cref="Scan"/> looks again, so tests
/// that finish while the page is open show up; files that didn't change aren't read twice.
/// </summary>
internal sealed class TraceIndex(IReadOnlyList<string> paths)
{
    private const string TracePattern = "*.trace.zip";
    private const string RecordsPattern = "*.tests.jsonl";
    private const long MaxMetadata = 4 * 1024 * 1024;
    private const long MaxTrace = 128 * 1024 * 1024; // as for opening a trace

    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint, // links could lead out of the folder, or in circles
    };

    private readonly record struct Stamp(long Length, DateTime Written);
    private readonly ConcurrentDictionary<string, (Stamp Stamp, TraceEntry[] Entries)> _read = new(StringComparer.Ordinal);
    private volatile IReadOnlyDictionary<string, string> _files = new Dictionary<string, string>();

    /// <summary>The file behind a key of the last scan. A page can't ask for any other file.</summary>
    public string? FileFor(string key) => _files.GetValueOrDefault(key);

    public IReadOnlyList<TraceEntry> Scan()
    {
        var found = paths.SelectMany(root => Directory.Exists(root)
                ? Directory.EnumerateFiles(root, TracePattern, Recursive).Concat(Directory.EnumerateFiles(root, RecordsPattern, Recursive))
                    .Select(file => (File: Path.GetFullPath(file), Root: Path.GetFullPath(root)))
                : [(File: Path.GetFullPath(root), Root: Path.GetDirectoryName(Path.GetFullPath(root))!)])
            .DistinctBy(f => f.File)
            .ToList();

        var entries = found.AsParallel().AsOrdered().SelectMany(f => Read(f.File, f.Root)).ToList();
        _files = found.Where(f => !IsRecords(f.File)).ToDictionary(f => KeyFor(f.File), f => f.File);

        // Test runners copy attached traces to their results folder. List each trace once.
        var listed = new HashSet<string>(StringComparer.Ordinal);
        return entries.OrderBy(e => e.Key == null).ThenBy(e => e.File.Length).ThenBy(e => e.File, StringComparer.Ordinal)
            .Where(e => e.TraceId.Length == 0 || listed.Add(e.TraceId))
            .ToList();
    }

    private static bool IsRecords(string file) => file.EndsWith(".tests.jsonl", StringComparison.OrdinalIgnoreCase);

    private static string KeyFor(string file) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file)))[..16];

    private TraceEntry[] Read(string file, string root)
    {
        Stamp stamp;
        try
        {
            var info = new FileInfo(file);
            stamp = new Stamp(info.Length, info.LastWriteTimeUtc);
        }
        catch (IOException) { return []; } // deleted since it was listed
        if (_read.TryGetValue(file, out var known) && known.Stamp == stamp) return known.Entries;

        var relative = Path.GetRelativePath(root, file);
        var folder = Path.GetDirectoryName(relative) is { Length: > 0 } sub ? sub : Path.GetFileName(root) is { Length: > 0 } name ? name : root;
        var entries = (IsRecords(file) ? ReadRecords(file) : [ReadTrace(file)])
            .Select(e => e with { File = relative, Folder = folder }).ToArray();
        _read[file] = (stamp, entries);
        return entries;
    }

    private static TraceEntry ReadTrace(string file)
    {
        var key = KeyFor(file);
        try
        {
            using var zip = ZipFile.OpenRead(file);
            using var metadata = Parse(zip.GetEntry(TraceArchive.MetadataEntry), MaxMetadata);
            if (metadata != null)
            {
                var version = TraceEntry.Text(metadata.RootElement, "traceSchemaVersion");
                if (TraceSchema.HasSharedRunId(version))
                    return TraceEntry.FromMetadata(metadata.RootElement, version) with { Key = key };
            }

            // Until 1.2, metadata.json had no times or error: those are in the trace itself.
            using var trace = Parse(zip.GetEntry(TraceArchive.TraceEntry), MaxTrace) ?? throw new InvalidDataException("Missing trace.json.");
            var root = trace.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("metadata", out var inner))
                throw new InvalidDataException("Incomplete trace.json.");
            return TraceEntry.FromMetadata(inner, TraceEntry.Text(root, "schemaVersion")) with { Key = key };
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new TraceEntry
            {
                TestName = Path.GetFileName(file)[..^".trace.zip".Length] is { Length: > 0 } name ? name : file,
                Status = "unreadable",
                Error = $"This file can't be read: {ex.Message}",
                StartedAt = File.GetLastWriteTimeUtc(file),
            };
        }
    }

    private static JsonDocument? Parse(ZipArchiveEntry? entry, long limit)
    {
        if (entry == null) return null;
        if (entry.Length > limit) throw new InvalidDataException($"{entry.Name} is too large.");
        using var stream = entry.Open();
        return JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 256 });
    }

    private static IEnumerable<TraceEntry> ReadRecords(string file)
    {
        var entries = new List<TraceEntry>();
        try
        {
            // The run may still be writing to it.
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    entries.Add(TraceEntry.FromMetadata(doc.RootElement, TraceEntry.Text(doc.RootElement, "traceSchemaVersion")));
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException) { } // e.g. cut off when the process was killed
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return entries;
    }
}
