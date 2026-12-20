using NUnit.Framework;
using NUnit.Framework.Interfaces;
using SeleniumTraceViewer.Frameworks;
using System.Runtime.CompilerServices;
using TestContext = NUnit.Framework.TestContext;

namespace SeleniumTraceViewer.NUnit;

/// <summary>Tells the tracer which NUnit test is running and how it ended.</summary>
public sealed class NUnitAdapter : ITestFrameworkAdapter
{
    public static NUnitAdapter Instance { get; } = new();

    private NUnitAdapter() { }

    public string FrameworkName => "NUnit";

    public TestIdentity? CurrentTest
    {
        get
        {
            var test = TestContext.CurrentContext.Test;
            // Outside a test (e.g. [OneTimeSetUp]) the context is the fixture's: it has no method.
            if (string.IsNullOrEmpty(test.MethodName) || string.IsNullOrEmpty(test.ID)) return null;
            return new TestIdentity(test.ID, test.Name, test.ClassName, FrameworkName);
        }
    }

    public TestResultInfo? CurrentResult
    {
        get
        {
            var result = TestContext.CurrentContext.Result;
            var outcome = result.Outcome.Status switch
            {
                TestStatus.Passed or TestStatus.Warning => TestOutcome.Passed,
                TestStatus.Failed => TestOutcome.Failed,
                TestStatus.Skipped => TestOutcome.Skipped,
                _ => (TestOutcome?)null, // Inconclusive: still running, or Assert.Inconclusive
            };
            return outcome == null ? null : new TestResultInfo(outcome.Value, result.Message, result.StackTrace);
        }
    }

    public void AttachTrace(StoredTrace trace)
    {
        var path = trace.ViewerLocation ?? trace.TraceLocation;
        if (File.Exists(path)) TestContext.AddTestAttachment(path, "Selenium trace");
    }

    // Registered as soon as the package's assembly loads, i.e. when NUnit reads the
    // [assembly: SeleniumTrace] attribute the package adds to the test project.
#pragma warning disable CA2255 // ModuleInitializer in a library: registering the adapter is its whole purpose
    [ModuleInitializer]
    internal static void Register() => TestFrameworks.Use(Instance);
#pragma warning restore CA2255
}

/// <summary>
/// Reports the end of every test to the tracer. The Selenium-trace-viewer.NUnit package adds
/// <c>[assembly: SeleniumTrace]</c> to the test project; set the MSBuild property
/// <c>SeleniumTraceAutoRegister</c> to <c>false</c> to leave it out and apply it yourself.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class SeleniumTraceAttribute : Attribute, ITestAction
{
    public ActionTargets Targets => ActionTargets.Test;

    public void BeforeTest(ITest test)
    {
        TestFrameworks.Use(NUnitAdapter.Instance);
        if (NUnitAdapter.Instance.CurrentTest is { } current) TestFrameworks.TestStarted(current);
    }

    public void AfterTest(ITest test)
    {
        var current = NUnitAdapter.Instance.CurrentTest;
        if (current == null) return;
        TestFrameworks.TestFinished(current, NUnitAdapter.Instance.CurrentResult ?? new TestResultInfo(TestOutcome.Unknown));
    }
}
