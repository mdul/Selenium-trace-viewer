namespace SeleniumTraceViewer.Export;

/// <summary>
/// Traces that were added in the browser. They're kept in a temporary folder, which is made for the first one
/// and deleted on <see cref="Dispose"/>.
/// </summary>
internal sealed class AddedTraces(TraceIndex index) : IDisposable
{
    private const string FolderName = "Added files"; // the list shows it for traces without a run ID
    private const int MaxNameLength = 100;

    private readonly object _gate = new();
    private string? _folder;
    private bool _disposed;

    /// <summary>Saves a trace under the given name, or a similar one if that's taken, and returns the file.</summary>
    /// <exception cref="InvalidDataException">It isn't a trace that can be shown, or it's too large.</exception>
    public string Save(Stream content, string name)
    {
        var folder = OpenFolder();
        var part = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part"); // the list doesn't look at these
        try
        {
            Copy(content, part);
            TraceArchive.Check(part);
            lock (_gate)
            {
                ThrowIfDisposed();
                var file = FreePath(folder, SafeName(name));
                File.Move(part, file);
                return file;
            }
        }
        finally { File.Delete(part); }
    }

    private string OpenFolder()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_folder != null) return _folder;
            var folder = Path.Combine(Path.GetTempPath(), "selenium-traces-" + Guid.NewGuid().ToString("N"), FolderName);
            Directory.CreateDirectory(folder);
            index.Add(folder);
            return _folder = folder;
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(AddedTraces));
    }

    private static void Copy(Stream content, string path)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        var buffer = new byte[81920];
        long size = 0;
        for (int read; (read = content.Read(buffer, 0, buffer.Length)) > 0;)
        {
            size += read;
            if (size > TraceArchive.MaxSize) throw new InvalidDataException("The file is too large.");
            file.Write(buffer, 0, read);
        }
    }

    private static string FreePath(string folder, string name)
    {
        var path = Path.Combine(folder, name + FileSystemTraceStorage.TraceExtension);
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(folder, $"{name} ({n}){FileSystemTraceStorage.TraceExtension}");
        return path;
    }

    /// <summary>The name without its extension. Only what can't lead out of the folder, or be a device, is kept.</summary>
    internal static string SafeName(string name)
    {
        name = WithoutExtension(name.Split('/', '\\').Last());
        name = new string(name.Take(MaxNameLength).Select(c => IsSafe(c) ? c : '_').ToArray()).Trim(' ', '.');
        if (name.Length == 0) return "trace";
        return IsDevice(name) ? "_" + name : name;
    }

    private static string WithoutExtension(string name)
    {
        if (TraceIndex.IsTrace(name)) return TraceIndex.NameOf(name);
        return name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? name[..^".zip".Length] : name;
    }

    private static bool IsSafe(char c) => char.IsLetterOrDigit(c) || " ._-()".IndexOf(c) >= 0;

    /// <summary>Whether Windows takes the name for a device, which it does with any extension: NUL, COM1.txt.</summary>
    private static bool IsDevice(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && stem[3] is >= '1' and <= '9' && stem[..3] is "COM" or "LPT");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_folder == null) return;
            try { Directory.Delete(Path.GetDirectoryName(_folder)!, recursive: true); }
            // Still being read: it's in the temporary folder.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            _folder = null;
        }
    }
}
