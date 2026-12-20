using System.Collections.Concurrent;

namespace SeleniumTraceViewer.Frameworks;

/// <summary>A running test, as a test-framework adapter reports it.</summary>
public sealed class TestIdentity
{
    public TestIdentity(string id, string name, string? className, string framework)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
        Name = name ?? throw new ArgumentNullException(nameof(name));
        ClassName = className;
        Framework = framework ?? "";
    }

    /// <summary>Unique for each test (and each case of a parameterized test) in the run.</summary>
    public string Id { get; }

    /// <summary>The test's name, used to name its trace.</summary>
    public string Name { get; }

    public string? ClassName { get; }
    public string Framework { get; }

    public override string ToString() => ClassName == null ? Name : $"{ClassName}.{Name}";
}

/// <summary>How a test ended.</summary>
public sealed class TestResultInfo
{
    public TestResultInfo(TestOutcome outcome, string? message = null, string? stackTrace = null)
    {
        Outcome = outcome;
        Message = message;
        StackTrace = stackTrace;
    }

    public TestOutcome Outcome { get; }
    public string? Message { get; }
    public string? StackTrace { get; }
}

/// <summary>
/// Connects the tracer to a test framework. The Selenium-trace-viewer.NUnit, .MSTest and .Xunit
/// packages implement it; implement it yourself for another framework and register it with
/// <see cref="TestFrameworks.Use"/>.
/// </summary>
public interface ITestFrameworkAdapter
{
    /// <summary>Recorded in traces, e.g. "NUnit".</summary>
    string FrameworkName { get; }

    /// <summary>The test running on the calling thread or async flow, or null outside a test.</summary>
    TestIdentity? CurrentTest { get; }

    /// <summary>
    /// The current test's result once its body has finished (e.g. during teardown), or null
    /// while it's still running or unknown.
    /// </summary>
    TestResultInfo? CurrentResult { get; }

    /// <summary>Attaches a saved trace to the current test's result. Called while the test is current.</summary>
    void AttachTrace(StoredTrace trace);
}

/// <summary>
/// The test-framework integration point. With an adapter registered:
/// <list type="bullet">
/// <item>a driver created inside a test is named after it, and the test's real outcome decides
/// whether its trace is kept;</item>
/// <item>a driver shared by several tests (created in a fixture) gets one trace per test;</item>
/// <item>saved traces are attached to the test results.</item>
/// </list>
/// The framework packages register their adapter and call <c>TestFinished</c> on their own.
/// </summary>
public static class TestFrameworks
{
    private static volatile ITestFrameworkAdapter? _adapter;
    private static readonly ConcurrentDictionary<TraceSession, byte> Sessions = new();
    private static readonly ConcurrentDictionary<(string Framework, string Id), byte> Running = new();

    /// <summary>The registered adapter, if any.</summary>
    public static ITestFrameworkAdapter? Adapter => _adapter;

    /// <summary>Registers the adapter for the test framework in use. The last registration wins.</summary>
    public static void Use(ITestFrameworkAdapter adapter) => _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));

    /// <summary>
    /// Signals that a completion hook will report this test's outcome. This lets a driver
    /// disposed inside the test stop capture immediately and wait for the verdict.
    /// </summary>
    public static void TestStarted(TestIdentity test)
    {
        if (test == null) throw new ArgumentNullException(nameof(test));
        Running[(test.Framework, test.Id)] = 0;
    }

    internal static bool AwaitingResult(TestIdentity test) => Running.ContainsKey((test.Framework, test.Id));

    /// <summary>
    /// Call when a test has finished, including its teardown, while it's still the current test.
    /// Drivers shared with other tests save this test's part of their trace now; drivers the
    /// test created take its result (their trace is saved when they're quit).
    /// </summary>
    public static void TestFinished(TestIdentity test, TestResultInfo result)
    {
        if (result == null) throw new ArgumentNullException(nameof(result));
        TestFinished(test, () => result);
    }

    /// <summary>
    /// Like <see cref="TestFinished(TestIdentity, TestResultInfo)"/>, for frameworks whose
    /// after-test hook runs before the result is known. <paramref name="result"/> returns null
    /// until it is; a shared driver then saves the test's part when the next test uses it, or
    /// when it's quit.
    /// </summary>
    public static void TestFinished(TestIdentity test, Func<TestResultInfo?> result)
    {
        if (test == null) throw new ArgumentNullException(nameof(test));
        if (result == null) throw new ArgumentNullException(nameof(result));
        Running.TryRemove((test.Framework, test.Id), out _);
        foreach (var session in Sessions.Keys)
            session.OnTestFinished(test, result);
    }

    internal static TestIdentity? CurrentTest
    {
        get
        {
            try { return _adapter?.CurrentTest; }
            catch { return null; } // an adapter must never break a test
        }
    }

    internal static TestResultInfo? CurrentResult
    {
        get
        {
            try { return _adapter?.CurrentResult; }
            catch { return null; }
        }
    }

    internal static void Attach(StoredTrace trace, TestIdentity? test)
    {
        try
        {
            var adapter = _adapter;
            if (adapter != null && test != null && adapter.CurrentTest?.Id == test.Id)
                adapter.AttachTrace(trace);
        }
        catch { }
    }

    internal static void Register(TraceSession session) => Sessions[session] = 0;
    internal static void Unregister(TraceSession session) => Sessions.TryRemove(session, out _);
}
