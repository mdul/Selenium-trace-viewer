using Microsoft.VisualStudio.TestTools.UnitTesting;
using SeleniumTraceViewer.Frameworks;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SeleniumTraceViewer.MSTest;

/// <summary>Tells the tracer which MSTest test is running and how it ended.</summary>
public sealed class MSTestAdapter : ITestFrameworkAdapter
{
    public static MSTestAdapter Instance { get; } = new();

    private MSTestAdapter() { }

    public string FrameworkName => "MSTest";

    public TestIdentity? CurrentTest => Identify(Current);

    public TestResultInfo? CurrentResult => Result(Current);

    public void AttachTrace(StoredTrace trace)
    {
        var path = trace.ViewerLocation ?? trace.TraceLocation;
        if (File.Exists(path)) Current?.AddResultFile(path);
    }

    // Set by the [GlobalTestInitialize] hook. A fallback for TestContext.Current, which MSTest
    // marks as experimental.
    private static readonly AsyncLocal<TestContext?> Started = new();

    internal static void TestStarting(TestContext context) => Started.Value = context;

    private static TestContext? Current
    {
        get
        {
            try
            {
#pragma warning disable MSTESTEXP // experimental in MSTest 4; the hook's context is the fallback
                return TestContext.Current ?? Started.Value;
#pragma warning restore MSTESTEXP
            }
            catch { return Started.Value; }
        }
    }

    internal static TestIdentity? Identify(TestContext? context)
    {
        // Outside a test ([AssemblyInitialize], [ClassInitialize]) there's no test name.
        if (context == null || string.IsNullOrEmpty(context.TestName)) return null;
        var className = context.FullyQualifiedTestClassName;
        // The display name tells data rows apart.
        var id = $"{className}.{context.TestName}|{context.TestDisplayName}";
        var name = string.IsNullOrEmpty(context.TestDisplayName) || context.TestDisplayName == context.TestName
            ? context.TestName!
            : context.TestDisplayName!;
        return new TestIdentity(id, name, className, "MSTest");
    }

    internal static TestResultInfo? Result(TestContext? context)
    {
        if (context == null) return null;
        TestOutcome? outcome = context.CurrentTestOutcome switch
        {
            UnitTestOutcome.Passed => TestOutcome.Passed,
            UnitTestOutcome.Failed or UnitTestOutcome.Error or UnitTestOutcome.Timeout or UnitTestOutcome.Aborted => TestOutcome.Failed,
            UnitTestOutcome.Inconclusive or UnitTestOutcome.NotRunnable => TestOutcome.Skipped,
            _ => null, // InProgress or Unknown: the test body hasn't finished
        };
        var error = context.TestException;
        return outcome == null ? null : new TestResultInfo(outcome.Value, error?.Message, error?.StackTrace);
    }

#pragma warning disable CA2255 // ModuleInitializer in a library: registering the adapter is its whole purpose
    [ModuleInitializer]
    internal static void Register() => TestFrameworks.Use(Instance);
#pragma warning restore CA2255
}

/// <summary>
/// Called by the hooks the Selenium-trace-viewer.MSTest package adds to the test project
/// (<c>[GlobalTestInitialize]</c> and <c>[GlobalTestCleanup]</c>). Set the MSBuild property
/// <c>SeleniumTraceAutoRegister</c> to <c>false</c> to leave them out and call these yourself.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class MSTestHooks
{
    public static void TestStarting(TestContext context)
    {
        TestFrameworks.Use(MSTestAdapter.Instance);
        MSTestAdapter.TestStarting(context);
        if (MSTestAdapter.Identify(context) is { } test) TestFrameworks.TestStarted(test);
    }

    public static void TestFinished(TestContext context)
    {
        var test = MSTestAdapter.Identify(context);
        if (test == null) return;
        TestFrameworks.TestFinished(test, MSTestAdapter.Result(context) ?? new TestResultInfo(TestOutcome.Unknown));
    }
}
