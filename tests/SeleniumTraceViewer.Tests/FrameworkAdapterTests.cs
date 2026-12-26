using OpenQA.Selenium;
using SeleniumTraceViewer.Frameworks;
using SeleniumTraceViewer.NUnit;
using System.IO.Compression;
using System.Text.Json;

namespace SeleniumTraceViewer.Tests;

/// <summary>
/// The test-framework integration, driven by a fake adapter so each scenario (a test starting,
/// failing, ending) is under the test's control.
/// </summary>
[TestFixture]
[Category("Offline")]
[NonParallelizable] // the adapter registration is process-wide
public class FrameworkAdapterTests
{
    private sealed class FakeAdapter : ITestFrameworkAdapter
    {
        public string FrameworkName => "Fake";
        public TestIdentity? CurrentTest { get; set; }
        public TestResultInfo? CurrentResult { get; set; }
        public List<(string Test, string Path)> Attached { get; } = new();
        public void AttachTrace(StoredTrace trace) => Attached.Add((CurrentTest!.Name, trace.TraceLocation));
    }

    private static TestIdentity Test(string name) => new($"id-{name}", name, "Shop.CheckoutTests", "Fake");

    private FakeAdapter _fake = null!;
    private string _dir = "";

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "stv-fw-" + Guid.NewGuid().ToString("N"));
        _fake = new FakeAdapter();
        TestFrameworks.Use(_fake);
    }

    private readonly List<TracedDriver> _drivers = new();

    [TearDown]
    public void TearDown()
    {
        // A test that failed before Quit leaves its session registered: it would see the next
        // test's start and end events too. Unregister it and close its browser.
        foreach (var driver in _drivers)
        {
            TestFrameworks.Unregister(driver.Trace);
            try { driver.WrappedDriver.Quit(); } catch { }
        }
        _drivers.Clear();
        TestFrameworks.Use(NUnitAdapter.Instance);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private TracedDriver Start(TraceMode mode)
    {
        var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.Mode = mode;
            o.SaveTo(_dir);
            o.PrintLocation = false;
        });
        _drivers.Add(driver);
        return driver;
    }

    private static JsonElement Metadata(StoredTrace trace)
    {
        using var zip = ZipFile.OpenRead(trace.TraceLocation);
        using var reader = new StreamReader(zip.GetEntry("metadata.json")!.Open());
        return JsonDocument.Parse(reader.ReadToEnd()).RootElement.Clone();
    }

    // With no ambient test, the core library must still detect failures on its own.
    [Test]
    public void RetainOnFailure_FailedAction_SavesTraceZip()
    {
        var driver = Start(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("failure-page.html"));
        Assert.Throws<NoSuchElementException>(() => driver.FindElement(By.Id("missing-button")));
        driver.Quit();

        Assert.That(Directory.GetFiles(_dir).Select(Path.GetFileName),
            Is.EqualTo(new[] { "FrameworkAdapterTests.RetainOnFailure_FailedAction_SavesTraceZip.trace.zip" }));
        using var zip = ZipFile.OpenRead(driver.Trace.Result!.TraceLocation);
        var names = zip.Entries.Select(e => e.FullName).ToList();
        Assert.That(names, Does.Contain("trace.json").And.Contain("metadata.json"));
        Assert.That(names.Any(n => n.StartsWith("resources/screenshot-")), "failure screenshot");
    }

    [Test]
    public void StaleClick_FailsInsideActionAndRetainsCoreTrace()
    {
        var driver = Start(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        var button = driver.FindElement(By.Id("btn-primary"));
        driver.Navigate().Refresh();
        Assert.Throws<StaleElementReferenceException>(button.Click);
        driver.Quit();
        Assert.That(driver.Context.Actions.Last().ErrorType, Is.EqualTo(nameof(StaleElementReferenceException)));
        Assert.That(driver.Trace.Result, Is.Not.Null);
    }

    [TestCase(TestOutcome.Failed)]
    [TestCase(TestOutcome.Passed)]
    public void DisposeBeforeVerdict_WaitsForHookAndFinalizesOnce(TestOutcome outcome)
    {
        var test = _fake.CurrentTest = Test("Unwind");
        TestFrameworks.TestStarted(test);
        var driver = Start(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        if (outcome == TestOutcome.Passed)
            Assert.Throws<NoSuchElementException>(() => driver.FindElement(By.Id("expected-missing")));
        driver.Dispose();
        Assert.That(driver.Trace.IsRecording, Is.False);
        Assert.That(driver.Trace.Stop(), Is.Null);
        TestFrameworks.TestFinished(test, new TestResultInfo(outcome, "final verdict"));
        TestFrameworks.TestFinished(test, new TestResultInfo(outcome));
        Assert.That(driver.Context.Run.TestOutcome, Is.EqualTo(outcome));
        Assert.That(driver.Trace.SavedTraces, Has.Count.EqualTo(outcome == TestOutcome.Failed ? 1 : 0));
        Assert.That(_fake.Attached.Count, Is.EqualTo(driver.Trace.SavedTraces.Count));
        Assert.That(Directory.Exists(Path.GetDirectoryName(driver.Context.DomDir)), Is.False);
    }

    [Test]
    public void DriverCreatedInATest_IsNamedAfterIt_AndKeptWhenTheTestFails()
    {
        _fake.CurrentTest = Test("Pays_with_card");
        var driver = Start(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.FindElement(By.Id("btn-primary")).Click(); // every action passes: only the test's result can fail it

        _fake.CurrentResult = new TestResultInfo(TestOutcome.Failed, "Expected total 10 but was 12");
        driver.Quit(); // in the test's teardown

        var saved = driver.Trace.Result;
        Assert.That(saved, Is.Not.Null, "an assertion failure keeps the trace");
        Assert.That(Path.GetFileName(saved!.TraceLocation), Is.EqualTo("CheckoutTests.Pays_with_card.trace.zip"));
        Assert.That(driver.Context.Run.TestErrorMessage, Is.EqualTo("Expected total 10 but was 12"));
        Assert.That(driver.Context.Run.FrameworkName, Is.EqualTo("Fake"));
        Assert.That(_fake.Attached, Is.EqualTo(new[] { ("Pays_with_card", saved.TraceLocation) }));
    }

    [Test]
    public void DriverCreatedInATest_PassingTest_DiscardsTrace()
    {
        _fake.CurrentTest = Test("Pays_with_card");
        var driver = Start(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("failure-page.html"));
        Assert.Throws<NoSuchElementException>(() => driver.FindElement(By.Id("missing-button"))); // expected by the test

        _fake.CurrentResult = new TestResultInfo(TestOutcome.Passed);
        driver.Quit();

        Assert.That(driver.Trace.Result, Is.Null);
        var record = Records().Single(); // the only file: one line that says the test passed
        Assert.That(Directory.GetFiles(_dir), Has.Length.EqualTo(1));
        Assert.That(record.GetProperty("testName").GetString(), Is.EqualTo("Pays_with_card"));
        Assert.That(record.GetProperty("testOutcome").GetString(), Is.EqualTo("Passed"));
        Assert.That(record.TryGetProperty("errorMessage", out _), Is.False, "the expected failure isn't the test's error");
    }

    private JsonElement[] Records() => Directory.GetFiles(_dir, "*" + FileSystemTraceStorage.RecordsExtension)
        .SelectMany(File.ReadAllLines).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToArray();

    [Test]
    public void SharedDriver_RecordsEachPassingTestOnce_AndNothingAfterTheLast()
    {
        var driver = Start(TraceMode.RetainOnFailure);
        foreach (var name in new[] { "First", "Second" })
        {
            _fake.CurrentTest = Test(name);
            driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
            TestFrameworks.TestFinished(_fake.CurrentTest, new TestResultInfo(TestOutcome.Passed));
        }
        _fake.CurrentTest = null;
        driver.Quit();

        Assert.That(Records().Select(r => r.GetProperty("testName").GetString()), Is.EqualTo(new[] { "First", "Second" }));
    }

    [Test]
    public void RecordResults_Off_WritesNothingForAPassingTest()
    {
        _fake.CurrentTest = Test("Pays_with_card");
        var driver = TestDrivers.Chrome().WithTracing(o => { o.Mode = TraceMode.RetainOnFailure; o.RecordResults = false; o.SaveTo(_dir); });
        _drivers.Add(driver);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        _fake.CurrentResult = new TestResultInfo(TestOutcome.Passed);
        driver.Quit();

        Assert.That(Directory.Exists(_dir), Is.False);
    }

    [Test]
    public void SameTestIdTwice_GivesTwoTracesOfOneRun_ThatKeepTheTestName()
    {
        var traces = new List<StoredTrace>();
        for (var i = 0; i < 2; i++)
        {
            _fake.CurrentTest = Test("Pays_with_card");
            var driver = TestDrivers.Chrome().WithTracing(o => { o.Mode = TraceMode.On; o.TestId = " TC-1042 "; o.SaveTo(_dir); o.PrintLocation = false; });
            _drivers.Add(driver);
            driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
            driver.Quit();
            traces.Add(driver.Trace.Result!);
        }

        Assert.That(traces.Select(t => Path.GetFileName(t.TraceLocation)), Is.EqualTo(new[]
            { "TC-1042.CheckoutTests.Pays_with_card.trace.zip", "TC-1042.CheckoutTests.Pays_with_card-2.trace.zip" }));
        var (a, b) = (Metadata(traces[0]), Metadata(traces[1]));
        Assert.That(a.GetProperty("testId").GetString(), Is.EqualTo("TC-1042"));
        Assert.That(a.GetProperty("testName").GetString(), Is.EqualTo("Pays_with_card"));
        Assert.That(a.GetProperty("runId").GetString(), Is.Not.Empty.And.EqualTo(b.GetProperty("runId").GetString()));
        Assert.That(a.GetProperty("traceId").GetString(), Is.Not.EqualTo(b.GetProperty("traceId").GetString()));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SharedDriver_SetTestId_AppliesToThatTestOnly(bool resultKnownAtTheHook)
    {
        var driver = Start(TraceMode.On);
        foreach (var (name, id) in new[] { ("First", "TC-1"), ("Second", "TC-2"), ("Third", null) })
        {
            _fake.CurrentTest = Test(name);
            if (id != null) driver.Trace.SetTestId(id); // before the test's first action
            driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
            TestFrameworks.TestFinished(_fake.CurrentTest, () => resultKnownAtTheHook ? new TestResultInfo(TestOutcome.Passed) : null);
        }
        _fake.CurrentTest = null;
        driver.Quit();

        Assert.That(driver.Trace.SavedTraces.Select(t => Path.GetFileName(t.TraceLocation)), Is.EqualTo(new[]
            { "TC-1.CheckoutTests.First.trace.zip", "TC-2.CheckoutTests.Second.trace.zip", "CheckoutTests.Third.trace.zip" }));
    }

    [Test]
    public void FailedTest_MetadataSaysWhyAndWhen()
    {
        _fake.CurrentTest = Test("Pays_with_card");
        var driver = Start(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        _fake.CurrentResult = new TestResultInfo(TestOutcome.Failed, "Expected total 10 but was 12");
        driver.Quit();

        var metadata = Metadata(driver.Trace.Result!);
        Assert.That(metadata.GetProperty("errorMessage").GetString(), Is.EqualTo("Expected total 10 but was 12"));
        Assert.That(metadata.GetProperty("endedAtUtc").GetDateTimeOffset(), Is.GreaterThan(metadata.GetProperty("startedAtUtc").GetDateTimeOffset()));
    }

    [Test]
    public void SharedDriver_GetsOneTracePerTest_WithEachTestsOutcome()
    {
        // Created outside any test, e.g. in [OneTimeSetUp]; its first actions belong to no test yet.
        var driver = Start(TraceMode.On);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));

        _fake.CurrentTest = Test("First");
        driver.FindElement(By.Id("btn-primary")).Click();
        TestFrameworks.TestFinished(_fake.CurrentTest, new TestResultInfo(TestOutcome.Passed));

        _fake.CurrentTest = Test("Second");
        driver.FindElement(By.Id("btn-primary")).Click();
        TestFrameworks.TestFinished(_fake.CurrentTest, new TestResultInfo(TestOutcome.Failed, "boom"));

        _fake.CurrentTest = null; // [OneTimeTearDown]
        driver.Quit();

        var names = driver.Trace.SavedTraces.Select(t => Path.GetFileName(t.TraceLocation)).ToList();
        Assert.That(names, Is.EqualTo(new[] { "CheckoutTests.First.trace.zip", "CheckoutTests.Second.trace.zip" }),
            "one trace per test, nothing for the empty recording after the last test");
        Assert.That(Metadata(driver.Trace.SavedTraces[0]).GetProperty("actionCount").GetInt32(), Is.EqualTo(3),
            "the set-up navigation is part of the first test's trace");
        Assert.That(Metadata(driver.Trace.SavedTraces[1]).GetProperty("status").GetString(), Is.EqualTo("Failed"));
        Assert.That(_fake.Attached.Select(a => a.Test), Is.EqualTo(new[] { "First", "Second" }));
    }

    [Test]
    public void SharedDriver_ResultKnownOnlyAfterTheTest_DecidesWhenTheNextTestStarts()
    {
        var driver = Start(TraceMode.RetainOnFailure);
        TestResultInfo? laterResult = null;

        _fake.CurrentTest = Test("First");
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        TestFrameworks.TestFinished(_fake.CurrentTest, () => laterResult); // like xUnit's After hook

        laterResult = new TestResultInfo(TestOutcome.Failed, "late failure");
        _fake.CurrentTest = Test("Second");
        driver.FindElement(By.Id("btn-primary")).Click();
        TestFrameworks.TestFinished(_fake.CurrentTest, new TestResultInfo(TestOutcome.Passed));

        _fake.CurrentTest = null;
        driver.Quit();

        Assert.That(driver.Trace.SavedTraces.Select(t => Path.GetFileName(t.TraceLocation)),
            Is.EqualTo(new[] { "CheckoutTests.First.trace.zip" }), "only the failed test's trace is kept");
    }

    [Test]
    public void DriverCreatedInATest_AndKeptForTheNext_IsSplitAtTheEndOfTheFirst()
    {
        _fake.CurrentTest = Test("First"); // created lazily by the first test that needs it
        var driver = Start(TraceMode.On);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        TestFrameworks.TestFinished(_fake.CurrentTest, new TestResultInfo(TestOutcome.Passed));

        _fake.CurrentTest = Test("Second");
        driver.FindElement(By.Id("btn-primary")).Click();
        TestFrameworks.TestFinished(_fake.CurrentTest, new TestResultInfo(TestOutcome.Passed));
        _fake.CurrentTest = null;
        driver.Quit();

        Assert.That(driver.Trace.SavedTraces.Select(t => Path.GetFileName(t.TraceLocation)),
            Is.EqualTo(new[] { "CheckoutTests.First.trace.zip", "CheckoutTests.Second.trace.zip" }));
        Assert.That(_fake.Attached.Select(a => a.Test), Is.EqualTo(new[] { "First", "Second" }), "each attached to its own test");
    }

    [Test]
    public void DriverQuitAfterTheHook_ResultKnownLater_IsOneTrace()
    {
        // xUnit: the After hook runs before the test class's Dispose, which quits the driver.
        _fake.CurrentTest = Test("Pays_with_card");
        var driver = Start(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        TestFrameworks.TestFinished(_fake.CurrentTest, () => _fake.CurrentResult); // not known yet
        driver.FindElement(By.Id("btn-primary")).Click(); // e.g. cleanup steps in Dispose
        _fake.CurrentResult = new TestResultInfo(TestOutcome.Failed, "assertion");
        driver.Quit();

        Assert.That(driver.Trace.SavedTraces, Has.Count.EqualTo(1));
        Assert.That(driver.Context.Actions, Has.Count.EqualTo(3), "the steps after the hook are in the same trace");
    }

    [Test]
    public void ExplicitTestName_StillWins()
    {
        _fake.CurrentTest = Test("Pays_with_card");
        var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.Mode = TraceMode.On;
            o.SaveTo(_dir);
            o.PrintLocation = false;
            o.TestName = "Custom";
            o.ClassName = "My.Suite";
        });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.Quit();

        Assert.That(Path.GetFileName(driver.Trace.Result!.TraceLocation), Is.EqualTo("Suite.Custom.trace.zip"));
    }
}
