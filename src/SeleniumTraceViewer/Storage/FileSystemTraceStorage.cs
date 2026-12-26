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
    /// <summary>One JSON line per test whose trace wasn't kept (see <see cref="TraceOptions.RecordResults"/>).</summary>
    public const string RecordsExtension = ".tests.jsonl";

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

        // Write under a temporary name first: a trace that shows up in the folder is complete, also
        // when someone looks at the folder during the run or the process is killed while saving.
        var (basePath, target) = Reserve(dir, artifact.Name, artifact.HasViewer);
        var partialTrace = PartialPath(basePath, TraceExtension);
        var partialViewer = PartialPath(basePath, ViewerExtension);
        var saved = false;
        try
        {
            using (target)
            using (var source = artifact.OpenTrace())
                source.CopyTo(target);

            string? viewerPath = null;
            using (var viewer = artifact.OpenViewer())
            {
                if (viewer != null)
                {
                    viewerPath = basePath + ViewerExtension;
                    using var file = new FileStream(partialViewer, FileMode.Create, FileAccess.Write);
                    viewer.CopyTo(file);
                }
            }

            // From here on the trace itself keeps the name taken.
            File.Move(partialTrace, basePath + TraceExtension);
            saved = true;
            if (viewerPath != null) File.Move(partialViewer, viewerPath);
            return Task.FromResult(new StoredTrace(basePath + TraceExtension, viewerPath));
        }
        catch
        {
            File.Delete(partialViewer);
            if (!saved) File.Delete(partialTrace);
            throw;
        }
    }

    private static string PartialPath(string basePath, string extension)
        => Path.Combine(Path.GetDirectoryName(basePath)!, "." + Path.GetFileName(basePath) + extension + ".partial");

    /// <summary>
    /// Takes the first free name by creating its temporary file, which only one of several parallel
    /// tests or processes can do. Moving to a free name isn't enough: on Linux and macOS a move can
    /// replace a file that another test has just put there.
    /// </summary>
    private static (string BasePath, FileStream Target) Reserve(string dir, string name, bool withViewer)
    {
        var retries = 50;
        for (var i = 1; ; i++)
        {
            var basePath = Path.Combine(dir, i == 1 ? name : $"{name}-{i}");
            var partial = PartialPath(basePath, TraceExtension);
            bool Taken() => File.Exists(basePath + TraceExtension) || (withViewer && File.Exists(basePath + ViewerExtension));
            if (Taken()) continue;

            FileStream target;
            try { target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write); }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && (File.Exists(partial) || Taken())) { continue; }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && retries-- > 0)
            {
                // Windows refuses a name for a moment while another test's file is moved or deleted.
                Thread.Sleep(10);
                i--;
                continue;
            }
            if (!Taken()) return (basePath, target);

            // Another test finished saving under this name between the two checks.
            target.Dispose();
            File.Delete(partial);
        }
    }

    // One file per process: test projects that run at the same time never write to the same one.
    private static readonly string ProcessToken = Guid.NewGuid().ToString("N")[..8];
    private static readonly object RecordGate = new();

    /// <summary>Adds a line about a test whose trace isn't kept (see <see cref="TraceOptions.RecordResults"/>).</summary>
    internal void AppendRecord(TraceInfo info, string jsonLine)
    {
        var dir = ResolveDirectory(info);
        var path = Path.Combine(dir, $"{PathTemplate.SafeName(info.RunId)}-{ProcessToken}{RecordsExtension}");
        lock (RecordGate)
        {
            Directory.CreateDirectory(dir);
            File.AppendAllText(path, jsonLine + "\n");
        }
    }
}

/// <summary>Expands <c>{Token}</c> placeholders in trace paths.</summary>
public static class PathTemplate
{
    private static readonly Regex Token = new(@"\{(\w+)\}", RegexOptions.Compiled);

    /// <summary>
    /// Replaces <c>{TestName}</c>, <c>{ClassName}</c>, <c>{Outcome}</c>, <c>{Date}</c>
    /// (yyyy-MM-dd), <c>{Time}</c> (HH-mm-ss), <c>{RunId}</c> (the same for the whole run),
    /// <c>{TraceId}</c>, <c>{TestId}</c> (the test's name if it has none) and <c>{Browser}</c>,
    /// case-insensitively.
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
            "traceid" => SafeName(info.TraceId),
            "testid" => SafeName(info.TestId.Length > 0 ? info.TestId : info.TestName),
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
