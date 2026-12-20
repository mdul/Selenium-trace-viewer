using System.Diagnostics;
using System.Reflection;

namespace SeleniumTraceViewer.Capture;

/// <summary>
/// Finds the test code that triggered a traced action by walking the stack to the first frame
/// outside the tracer and Selenium. Caller-info attributes can't do this: tests call through
/// <c>IWebElement</c>/<c>INavigation</c>, so the compiler-supplied caller is always the wrapper.
/// </summary>
internal static class SourceLocator
{
    private static readonly HashSet<string> LibraryAssemblies = new(StringComparer.Ordinal)
    {
        "SeleniumTraceViewer",
        "SeleniumTraceViewer.TestFrameworks",
        "SeleniumTraceViewer.NUnit",
        "SeleniumTraceViewer.MSTest",
        "SeleniumTraceViewer.Xunit",
        "WebDriver",
        "WebDriver.Support",
        // Selenium 4.44 renamed its assemblies.
        "Selenium.WebDriver",
        "Selenium.Support",
    };

    public static (string? File, int? Line, string? Member, string? Type) Find()
    {
        StackFrame[] frames;
        try { frames = new StackTrace(1, fNeedFileInfo: true).GetFrames(); }
        catch { return default; }

        MethodBase? firstUserMethod = null;
        foreach (var frame in frames)
        {
            var method = frame.GetMethod();
            if (method == null) continue;
            var assembly = (method.DeclaringType?.Assembly ?? method.Module.Assembly).GetName().Name;
            if (assembly == null || IsLibrary(assembly)) continue;

            var file = frame.GetFileName();
            if (!string.IsNullOrEmpty(file))
            {
                var line = frame.GetFileLineNumber();
                return (file, line > 0 ? line : null, MemberName(method), TypeName(method));
            }
            firstUserMethod ??= method;
        }

        // No PDB next to the test assembly: the member name is still useful.
        return firstUserMethod != null ? (null, null, MemberName(firstUserMethod), TypeName(firstUserMethod)) : default;
    }

    private static bool IsLibrary(string assembly)
        => LibraryAssemblies.Contains(assembly)
           || assembly is "System" or "mscorlib" or "netstandard"
           || assembly.StartsWith("System.", StringComparison.Ordinal)
           || assembly.StartsWith("Microsoft.", StringComparison.Ordinal);

    // Lambdas ("<Test>b__0_0") and async state machines ("<Test>d__3.MoveNext") carry the
    // user-visible member name between the angle brackets.
    private static string MemberName(MethodBase method)
    {
        var name = method.Name;
        if (name == "MoveNext" && method.DeclaringType?.Name is { } typeName && Bracketed(typeName) is { } asyncName)
            return asyncName;
        return Bracketed(name) ?? name;
    }

    // Lambdas and async state machines live in nested compiler-generated types ("<>c", "<Test>d__3").
    private static string? TypeName(MethodBase method)
    {
        var type = method.DeclaringType;
        while (type != null && type.Name.StartsWith("<", StringComparison.Ordinal) && type.DeclaringType != null) type = type.DeclaringType;
        return type?.Name;
    }

    private static string? Bracketed(string name)
    {
        if (!name.StartsWith("<", StringComparison.Ordinal)) return null;
        var end = name.IndexOf('>');
        return end > 1 ? name[1..end] : null;
    }
}
