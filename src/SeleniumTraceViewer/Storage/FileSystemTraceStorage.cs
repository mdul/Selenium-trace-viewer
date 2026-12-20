using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SeleniumTraceViewer;

/// <summary>
/// Writes <c>&lt;name&gt;.trace.zip</c> (and <c>&lt;name&gt;.html</c> when HTML export is on) to a
/// folder. Existing files are never overwritten: <c>-2</c>, <c>-3</c>, … is appended instead.
/// </summary>
public sealed class FileSystemTraceStorage : ITraceStorage
{
    public const string TraceExtension = ".trace.zip";
    public const string ViewerExtension = ".html";

    private readonly string? _template;
    private readonly Func<TraceInfo, string>? _resolve;

    /// <param name="directory">Folder path; may contain tokens (see <see cref="TraceOptions.SaveTo(string)"/>).</param>
    public FileSystemTraceStorage(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("A directory is required.", nameof(directory));
        _template = directory;
    }

    /// <param name="directory">Returns the folder for each trace.</param>
    public FileSystemTraceStorage(Func<TraceInfo, string> directory)
    {
        _resolve = directory ?? throw new ArgumentNullException(nameof(directory));
    }

    /// <summary>The folder template, or null when a delegate decides the folder.</summary>
    public string? DirectoryTemplate => _template;

    internal FileSystemTraceStorage WithDirectory(string directory) => new(directory);

    /// <summary>The folder a trace with this info is saved in.</summary>
    public string ResolveDirectory(TraceInfo info)
    {
        var dir = _resolve != null ? _resolve(info) : PathTemplate.Expand(_template!, info);
        return Path.GetFullPath(dir);
    }

    public Task<StoredTrace> SaveAsync(TraceArtifact artifact, CancellationToken cancellationToken = default)
    {
        var dir = ResolveDirectory(artifact.Info);
        Directory.CreateDirectory(dir);

        // Reserve the trace file name atomically so parallel tests never share one.
        var (basePath, traceStream) = CreateUnique(dir, artifact.Name, artifact.HasViewer);
        using (traceStream)
        using (var source = artifact.OpenTrace())
            source.CopyTo(traceStream);

        string? viewerPath = null;
        using (var viewer = artifact.OpenViewer())
        {
            if (viewer != null)
            {
                viewerPath = basePath + ViewerExtension;
                using var target = new FileStream(viewerPath, FileMode.Create, FileAccess.Write);
                viewer.CopyTo(target);
            }
        }

        return Task.FromResult(new StoredTrace(basePath + TraceExtension, viewerPath));
    }

    private static (string BasePath, FileStream Stream) CreateUnique(string dir, string name, bool withViewer)
    {
        for (var i = 1; ; i++)
        {
            var basePath = Path.Combine(dir, i == 1 ? name : $"{name}-{i}");
            if (withViewer && File.Exists(basePath + ViewerExtension)) continue;
            try
            {
                return (basePath, new FileStream(basePath + TraceExtension, FileMode.CreateNew, FileAccess.Write));
            }
            catch (IOException) when (File.Exists(basePath + TraceExtension)) { }
        }
    }
}

/// <summary>Expands <c>{Token}</c> placeholders in trace paths.</summary>
public static class PathTemplate
{
    private static readonly Regex Token = new(@"\{(\w+)\}", RegexOptions.Compiled);

    /// <summary>
    /// Replaces <c>{TestName}</c>, <c>{ClassName}</c>, <c>{Outcome}</c>, <c>{Date}</c>
    /// (yyyy-MM-dd), <c>{Time}</c> (HH-mm-ss), <c>{RunId}</c> and <c>{Browser}</c>, case-insensitively.
    /// Values are made safe for file names; unknown tokens are left as they are.
    /// </summary>
    public static string Expand(string template, TraceInfo info)
    {
        var local = info.StartedAt.ToLocalTime();
        return Token.Replace(template, m => m.Groups[1].Value.ToLowerInvariant() switch
        {
            "testname" => SafeName(info.TestName),
            "classname" => SafeName(info.ClassName),
            "outcome" => SafeName(info.Failed ? "Failed" : info.Outcome == TestOutcome.Unknown ? "Passed" : info.Outcome.ToString()),
            "date" => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "time" => local.ToString("HH-mm-ss", CultureInfo.InvariantCulture),
            "runid" => SafeName(info.RunId),
            "browser" => SafeName(info.Browser),
            _ => m.Value,
        });
    }

    // Characters Windows doesn't allow in file names. Used on every OS, so a trace folder made on
    // Linux or macOS (a CI agent) can be copied to Windows and opened there.
    private const string InvalidChars = "<>:\"/\\|?*";

    /// <summary>Replaces characters that aren't valid in a file name (including path separators).</summary>
    public static string SafeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "unnamed";
        var sb = new StringBuilder(value.Length);
        foreach (var c in value.Trim())
            sb.Append(InvalidChars.IndexOf(c) >= 0 || char.IsControl(c) ? '_' : c);
        var name = sb.ToString().TrimEnd('.', ' ');
        // Long data-driven test names: keep paths under common limits.
        return name.Length > 120 ? name[..120] : name.Length == 0 ? "unnamed" : name;
    }
}
