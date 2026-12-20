using SeleniumTraceViewer.Frameworks;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;
using Xunit.v3;

namespace SeleniumTraceViewer.Xunit;

/// <summary>Tells the tracer which xUnit v3 test is running and how it ended.</summary>
public sealed class XunitAdapter : ITestFrameworkAdapter
{
    public static XunitAdapter Instance { get; } = new();

    private XunitAdapter() { }

    public string FrameworkName => "xUnit";

    public TestIdentity? CurrentTest => Identify(TestContext.Current);

    public TestResultInfo? CurrentResult => Result(TestContext.Current);

    public void AttachTrace(StoredTrace trace)
    {
        var path = trace.ViewerLocation ?? trace.TraceLocation;
        if (File.Exists(path))
            TestContext.Current.AddAttachment(Path.GetFileName(path), File.ReadAllBytes(path),
                trace.ViewerLocation == null ? "application/zip" : "text/html");
        else
            TestContext.Current.AddAttachment("Selenium trace", path);
    }

    internal static TestIdentity? Identify(ITestContext context)
    {
        var test = context.Test;
        if (test == null) return null; // outside a test, e.g. a fixture's constructor
        var method = context.TestMethod?.MethodName ?? test.TestDisplayName;
        // Theories: keep the data part of the display name, so each case gets its own trace name.
        var display = test.TestDisplayName;
        var paren = display.IndexOf('(');
        var name = paren > 0 && context.TestMethod != null ? method + display[paren..] : method;
        return new TestIdentity(test.UniqueID, name, context.TestClass?.TestClassName, "xUnit");
    }

    internal static TestResultInfo? Result(ITestContext context)
    {
        var state = context.TestState;
        if (state == null) return null; // the test hasn't finished
        TestOutcome? outcome = state.Result switch
        {
            TestResult.Passed => TestOutcome.Passed,
            TestResult.Failed => TestOutcome.Failed,
            TestResult.Skipped or TestResult.NotRun => TestOutcome.Skipped,
            _ => null,
        };
        if (outcome == null) return null;
        var message = state.ExceptionMessages is { Length: > 0 } m ? string.Join(Environment.NewLine, m) : null;
        var stack = state.ExceptionStackTraces is { Length: > 0 } s ? string.Join(Environment.NewLine, s.Where(x => x != null)) : null;
        return new TestResultInfo(outcome.Value, message, stack);
    }

#pragma warning disable CA2255 // ModuleInitializer in a library: registering the adapter is its whole purpose
    [ModuleInitializer]
    internal static void Register() => TestFrameworks.Use(Instance);
#pragma warning restore CA2255
}

/// <summary>
/// Reports the end of every test to the tracer. The Selenium-trace-viewer.Xunit package adds
/// <c>[assembly: SeleniumTrace]</c> to the test project; set the MSBuild property
/// <c>SeleniumTraceAutoRegister</c> to <c>false</c> to leave it out and apply it yourself.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class SeleniumTraceAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
        TestFrameworks.Use(XunitAdapter.Instance);
        if (XunitAdapter.Instance.CurrentTest is { } current) TestFrameworks.TestStarted(current);
    }

    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        var context = TestContext.Current;
        var current = XunitAdapter.Identify(context);
        if (current == null) return;
        // The result may not be known yet: read it later from this test's context.
        TestFrameworks.TestFinished(current, () => XunitAdapter.Result(context));
    }
}
