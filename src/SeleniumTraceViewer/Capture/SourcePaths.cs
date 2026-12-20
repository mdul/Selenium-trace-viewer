using System.Collections.Concurrent;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Keeps local disk layout out of traces: source paths become relative to the source root
/// (forward slashes), and the root is stripped from stack traces. A file outside the root is
/// reduced to its file name.
/// </summary>
internal sealed class SourcePaths
{
    private static readonly ConcurrentDictionary<string, string?> DetectedRoots = new(PathComparer);
    private static bool IsWindows => Path.DirectorySeparatorChar == '\\';

    private static StringComparer PathComparer => IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    /// <summary>" in C:\repo\X.cs:line 12" as .NET writes stack frames.</summary>
    private static readonly System.Text.RegularExpressions.Regex FramePath =
        new(@"( in )(.+?)(:line \d+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static StringComparison PathComparison => IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly string? _configuredRoot;
    private readonly bool _keepFullPaths;
    private string? _lastRoot;

    public SourcePaths(string? sourceRoot, bool keepFullPaths)
    {
        _configuredRoot = string.IsNullOrWhiteSpace(sourceRoot) ? null : WithSeparator(Path.GetFullPath(sourceRoot!));
        _keepFullPaths = keepFullPaths;
    }

    public string? Relativize(string? file)
    {
        if (string.IsNullOrEmpty(file) || _keepFullPaths || !Path.IsPathRooted(file)) return file;
        var root = _configuredRoot ?? DetectRoot(file!);
        if (root != null) _lastRoot = root;
        if (root != null && file!.StartsWith(root, PathComparison))
            return file[root.Length..].Replace('\\', '/');
        return Path.GetFileName(file);
    }

    /// <summary>Strips the source root from "in C:\repo\Tests\X.cs:line 12" frames.</summary>
    public string? CleanStackTrace(string? stackTrace)
    {
        if (string.IsNullOrEmpty(stackTrace) || _keepFullPaths) return stackTrace;
        // Each frame's own file decides its root, so this works before any action was recorded.
        var cleaned = FramePath.Replace(stackTrace!, m => m.Groups[1].Value + Relativize(m.Groups[2].Value) + m.Groups[3].Value);
        var root = _configuredRoot ?? _lastRoot;
        if (root == null) return cleaned;
        cleaned = Replace(cleaned, root, "");
        // The same root with the other separator style, as it can appear in some frames.
        var alternate = root.Contains('\\') ? root.Replace('\\', '/') : root.Replace('/', '\\');
        return alternate == root ? cleaned : Replace(cleaned, alternate, "");
    }

    /// <summary>The nearest folder above the file that holds .git, a .sln or a .slnx.</summary>
    internal static string? DetectRoot(string file)
    {
        var dir = Path.GetDirectoryName(file);
        if (dir == null) return null;
        return DetectedRoots.GetOrAdd(dir, static start =>
        {
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            {
                try
                {
                    if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git"))
                        || d.EnumerateFiles("*.sln").Any() || d.EnumerateFiles("*.slnx").Any())
                        return WithSeparator(d.FullName);
                }
                catch { return null; } // no access: stop looking
            }
            return null;
        });
    }

    private static string WithSeparator(string dir)
        => dir.Length > 0 && (dir[dir.Length - 1] == Path.DirectorySeparatorChar || dir[dir.Length - 1] == Path.AltDirectorySeparatorChar) ? dir : dir + Path.DirectorySeparatorChar;

    private static string Replace(string text, string value, string replacement)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        int start = 0, i;
        while ((i = text.IndexOf(value, start, PathComparison)) >= 0)
        {
            sb.Append(text, start, i - start).Append(replacement);
            start = i + value.Length;
        }
        return sb.Append(text, start, text.Length - start).ToString();
    }
}
