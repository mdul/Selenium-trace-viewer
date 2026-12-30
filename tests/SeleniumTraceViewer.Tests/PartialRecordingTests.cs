using OpenQA.Selenium;
using SeleniumTraceViewer.Frameworks;
using SeleniumTraceViewer.NUnit;
using System.IO.Compression;

namespace SeleniumTraceViewer.Tests;

/// <summary>Recording only a piece of the code: AutoStart = false, Start, Stop and Record.</summary>
[TestFixture]
[Category("Offline")]
[NonParallelizable] // some tests replace the process-wide adapter
public class PartialRecordingTests
{
    private sealed class FakeAdapter : ITestFrameworkAdapter
    {
        public string FrameworkName => "Fake";
        public TestIdentity? CurrentTest { get; set; }
        public TestResultInfo? CurrentResult { get; set; }
        public List<string> Attached { get; } = new();
        public void AttachTrace(StoredTrace trace) => Attached.Add(Path.GetFileName(trace.TraceLocation));
    }

    private readonly FakeAdapter _fake = new();
    private TracedDriver? _driver;
    private string _dir = "";

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "stv-piece-" + Guid.NewGuid().ToString("N"));
        _fake.CurrentTest = new TestIdentity("id-Buys", "Buys", "Shop.ShopTests", "Fake");
        _fake.CurrentResult = null;
        _fake.Attached.Clear();
        TestFrameworks.Use(_fake);
    }

    [TearDown]
    public void TearDown()
    {
        _driver?.Quit();
        TestFrameworks.Use(NUnitAdapter.Instance);
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private TracedDriver Create(TraceMode mode = TraceMode.On, Action<TraceOptions>? configure = null)
        => _driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.AutoStart = false;
            o.Mode = mode;
            o.SaveTo(_dir);
            o.PrintLocation = false;
            configure?.Invoke(o);
        });

    // Without the one-line records of pieces that kept no trace: FrameworkAdapterTests covers those.
    private string[] SavedFiles() => Directory.Exists(_dir)
        ? Directory.GetFiles(_dir).Select(f => Path.GetFileName(f)!).Where(f => !f.EndsWith(FileSystemTraceStorage.RecordsExtension)).OrderBy(f => f, StringComparer.Ordinal).ToArray() : [];

    private static string TraceJson(StoredTrace trace)
    {
        using var zip = ZipFile.OpenRead(trace.TraceLocation);
        using var reader = new StreamReader(zip.GetEntry("trace.json")!.Open());
        return reader.ReadToEnd();
    }

    private static string Page(string name) => TestDrivers.PageUrl(name);

    [Test]
    public void OnlyThePieceIsRecorded()
    {
        var driver = Create();
        Assert.That(driver.Trace.IsRecording, Is.False);
        driver.Navigate().GoToUrl(Page("static-page.html"));
        driver.ExecuteScript("console.log('before the piece')");

        driver.Trace.Start("checkout");
        Assert.That(driver.Trace.IsRecording, Is.True);
        driver.ExecuteScript("console.log('in the piece')");
        driver.FindElement(By.Id("btn-primary")).Click();
        var saved = driver.Trace.Stop();

        driver.ExecuteScript("console.log('after the piece')");
        driver.Navigate().Refresh();
        var recorded = driver.Context;
        driver.Quit();

        Assert.That(saved, Is.Not.Null);
        Assert.That(SavedFiles(), Is.EqualTo(new[] { "ShopTests.Buys.checkout.trace.zip" }));
        Assert.That(driver.Trace.Result, Is.SameAs(saved));
        Assert.That(recorded.Actions.Select(a => a.SeleniumCommandName), Is.EqualTo(new[] { "ExecuteScript", "FindElement", "Click" }));
        Assert.That(recorded.ConsoleMessages.Select(m => m.Text), Has.One.EqualTo("in the piece"));
        Assert.That(recorded.ConsoleMessages.Select(m => m.Text), Has.None.Contains("before the piece").And.None.Contains("after the piece"));
        Assert.That(recorded.Commands.Select(c => c.Name), Has.None.EqualTo("get").And.None.EqualTo("refresh").And.None.EqualTo("quit"));
        Assert.That(recorded.NetworkEntries.Select(n => n.Url), Has.None.Contains("static-page.html"));
        Assert.That(TraceJson(saved!), Does.Contain("\"recordingName\": \"checkout\""));
    }

    [Test]
    public void Filter_LeavesTheBrowserRunningAndCapturesOnlyMatchingNames()
    {
        var options = SeleniumTrace.Resolve(o =>
        {
            o.Mode = TraceMode.On;
            o.SaveTo(_dir);
        }, key => key switch
        {
            SeleniumTrace.RecordingsVariable => " checkout, cancel ",
            SeleniumTrace.DetailVariable => "light",
            _ => null
        });
        var driver = _driver = new TracedDriver(TestDrivers.Chrome(), options);
        Assert.That(driver.Trace.IsRecording, Is.False, "A filter suppresses automatic recording");
        using (driver.Trace.Record("login"))
        using (driver.Trace.Step("outside"))
        {
            driver.Navigate().GoToUrl(Page("static-page.html"));
            driver.Trace.Bookmark("skipped");
        }
        driver.Trace.Start("CHECKOUT", TraceDetail.Full);
        Assert.That(driver.Trace.Detail, Is.EqualTo(TraceDetail.Light), "The environment takes precedence");
        driver.FindElement(By.Id("btn-primary"));
        var saved = driver.Trace.Stop();
        Assert.That(driver.Context.Actions, Has.Count.EqualTo(1));
        Assert.That(TraceJson(saved!), Does.Not.Contain("skipped").And.Not.Contain("outside"));
        driver.Trace.Start();
        Assert.That(driver.Trace.Stop(), Is.Null, "An unmatched piece must not return the previous file");
        driver.Trace.Start("check");
        Assert.That(driver.Trace.IsRecording, Is.False, "Names match in full");
        driver.Trace.Stop();
        using (driver.Trace.Record("Cancel")) driver.Trace.Bookmark("selected");
        Assert.That(driver.Trace.SavedTraces, Has.Count.EqualTo(2));
        Assert.That(driver.Context.Actions.Single().Title, Is.EqualTo("selected"));
    }

    [Test]
    public void DetailOverrides_AffectArtifactsAndMetadataForOnePiece()
    {
        var driver = Create();
        driver.Navigate().GoToUrl(Page("static-page.html"));
        using (driver.Trace.Record("full", TraceDetail.Full))
        {
            Assert.That(driver.Trace.Detail, Is.EqualTo(TraceDetail.Full));
            driver.FindElement(By.Id("btn-primary"));
            Assert.That(driver.Context.Actions.Single().AfterSnapshotId, Is.Not.Null);
        }
        Assert.That(TraceJson(driver.Trace.Result!), Does.Contain("\"traceDetail\": \"Full\""));
        Assert.That(driver.Trace.Detail, Is.EqualTo(TraceDetail.Light));
        driver.Trace.Start("normal");
        driver.FindElement(By.Id("btn-primary"));
        Assert.That(driver.Context.Actions.Single().AfterSnapshotId, Is.Null);
        Assert.That(TraceJson(driver.Trace.Stop()!), Does.Contain("\"traceDetail\": \"Light\""));
    }

    [Test]
    public void StepsAndBookmarks_AreRedactedAndNavigableInBothViewers()
    {
        var driver = Create(configure: o => { o.ExportHtml = true; o.Redact("private-value"); });
        driver.Navigate().GoToUrl(Page("static-page.html"));
        using (driver.Trace.Record("checkout"))
        {
            using (driver.Trace.Step("Review"))
            {
                driver.FindElement(By.Id("btn-primary"));
                using (driver.Trace.Step("Pay private-value"))
                {
                    _ = driver.Title;
                    driver.Trace.Bookmark("<before> private-value");
                }
                driver.Trace.Bookmark("Done");
            }
            driver.FindElement(By.Id("btn-primary"));
        }
        var actions = driver.Context.Actions;
        Assert.That(actions.Select(a => a.Step), Is.EqualTo(new[] { "Review", "Review › Pay private-value", "Review", null }));
        Assert.That(actions[1].AfterSnapshotId, Is.Not.Null);
        Assert.That(actions[1].AfterScreenshotId, Is.Not.Null);
        Assert.That(driver.Context.Commands.Single(c => c.Name == "getTitle" && !c.IsInternal).Step, Is.EqualTo(actions[1].Step));
        var saved = driver.Trace.Result!;
        Assert.That(TraceJson(saved), Does.Not.Contain("private-value"));
        Assert.That(File.ReadAllText(saved.ViewerLocation!), Does.Not.Contain("private-value"));
        var comparison = TraceViewer.ExportComparison(saved.TraceLocation, saved.TraceLocation);
        var browser = driver.WrappedDriver;
        foreach (var path in new[] { saved.ViewerLocation!, comparison })
        {
            browser.Navigate().GoToUrl(new Uri(path).AbsoluteUri);
            Assert.That(browser.FindElement(By.Id("jump-to")).Displayed, Is.True);
            var search = browser.FindElement(By.Id("search"));
            search.SendKeys("Pay");
            Assert.That(browser.FindElements(By.CssSelector(".action-item")), Has.Count.EqualTo(2));
            Assert.That(browser.FindElement(By.ClassName("step-heading")).Text, Is.EqualTo("Review › Pay [redacted]"));
            var jump = new OpenQA.Selenium.Support.UI.SelectElement(browser.FindElement(By.Id("jump-to")));
            jump.SelectByText("Bookmark · <before> [redacted]");
            Assert.That(browser.FindElement(By.CssSelector(".action-item.selected .bookmark")).Text, Does.Contain("<before>"));
            jump.SelectByText("Bookmark · Done");
            Assert.That(browser.FindElement(By.CssSelector(".action-item.selected .bookmark")).Text, Does.Contain("Done"));
        }
    }

    [Test]
    public void Diagnostics_ExplainMissingCapturesWithoutLeakingDataOrFailingTheTest()
    {
        var log = new List<string>();
        var driver = Create(configure: o =>
        {
            o.CaptureScreenshots = o.CaptureDomSnapshots = o.CaptureNetwork = false;
            o.DiagnosticLog = message => { log.Add(message); throw new IOException("unavailable log"); };
        });
        using (driver.Trace.Record("private-name"))
            driver.Navigate().GoToUrl("data:text/html,private-content");
        var text = string.Join("\n", log);
        Assert.That(text, Does.Contain("CaptureScreenshots").And.Contain("CaptureDomSnapshots").And.Contain("CaptureNetwork"));
        Assert.That(text, Does.Not.Contain("private"));
        Assert.That(driver.Trace.Result, Is.Not.Null);
    }

    [Test]
    public void FirstAction_ShowsThePageThePieceStartedOn()
    {
        var driver = Create();
        driver.Navigate().GoToUrl(Page("static-page.html"));
        driver.Trace.Start();
        var button = driver.FindElement(By.Id("btn-primary"));
        button.Click();
        driver.Trace.Stop();

        var actions = driver.Context.Actions;
        Assert.That(actions[0].BeforeSnapshotId, Is.Not.Null);
        Assert.That(actions[0].BeforeScreenshotId, Is.Not.Null);
        Assert.That(actions[1].BeforeSnapshotId, Is.Null, "Light detail afterwards");
    }

    [Test]
    public void SeveralPieces_AreSeparateTraces()
    {
        var driver = Create();
        driver.Trace.Start("one");
        driver.Navigate().GoToUrl(Page("static-page.html"));
        driver.Trace.Stop();
        driver.Navigate().GoToUrl(Page("failure-page.html"));
        using (driver.Trace.Record("two"))
            driver.Navigate().GoToUrl(Page("login-page.html"));
        Assert.That(driver.Trace.IsRecording, Is.False);
        driver.Quit();

        Assert.That(SavedFiles(), Is.EqualTo(new[] { "ShopTests.Buys.one.trace.zip", "ShopTests.Buys.two.trace.zip" }));
        var second = TraceJson(driver.Trace.SavedTraces[1]);
        Assert.That(second, Does.Contain("login-page.html"));
        Assert.That(driver.Context.Actions, Has.Count.EqualTo(1));
        Assert.That(driver.Context.NetworkEntries.Select(n => n.Url), Has.Some.Contains("login-page.html").And.None.Contains("failure-page.html"));
    }

    [Test]
    public void Record_StopsWhenThePieceThrows()
    {
        var driver = Create(TraceMode.RetainOnFailure);
        driver.Navigate().GoToUrl(Page("failure-page.html"));
        Assert.Throws<NoSuchElementException>(() =>
        {
            using var piece = driver.Trace.Record("broken");
            driver.FindElement(By.Id("missing-button"));
        });
        Assert.That(driver.Trace.IsRecording, Is.False);
        Assert.That(SavedFiles(), Is.EqualTo(new[] { "ShopTests.Buys.broken.trace.zip" }));
    }

    [Test]
    public void DefaultRecording_CanLeaveAPartOut()
    {
        var driver = Create(configure: o => o.AutoStart = true);
        driver.Navigate().GoToUrl(Page("static-page.html"));
        driver.Trace.Stop();
        driver.Navigate().GoToUrl(Page("failure-page.html"));
        driver.Trace.Start("rest");
        driver.Navigate().GoToUrl(Page("login-page.html"));
        driver.Quit();

        Assert.That(SavedFiles(), Is.EqualTo(new[] { "ShopTests.Buys.rest.trace.zip", "ShopTests.Buys.trace.zip" }));
        Assert.That(driver.Trace.SavedTraces.Select(TraceJson), Has.None.Contains($"Navigate to {Page("failure-page.html")}"));
    }

    [Test]
    public void PieceInAnotherWindow_IsRecordedOnThatPage()
    {
        var driver = Create();
        driver.SwitchTo().NewWindow(WindowType.Tab);
        var handle = driver.CurrentWindowHandle;
        driver.Trace.Start();
        driver.Navigate().GoToUrl(Page("static-page.html"));
        driver.Trace.Stop();
        Assert.That(driver.Context.Pages.Single().WindowHandle, Is.EqualTo(handle));
        Assert.That(driver.Context.NetworkEntries.Select(n => n.Url), Has.Some.Contains("static-page.html"));
    }

    [Test]
    public void PasswordTypedBeforeThePiece_IsMaskedInIt()
    {
        var driver = Create();
        driver.Navigate().GoToUrl(Page("login-page.html"));
        driver.FindElement(By.CssSelector("input[type=password]")).SendKeys("hunter2-secret");
        driver.Trace.Start();
        driver.ExecuteScript("document.body.append('hello ' + document.querySelector('input[type=password]').value)");
        var saved = driver.Trace.Stop();
        Assert.That(TraceJson(saved!), Does.Contain("hello ").And.Not.Contain("hunter2-secret"));
    }

    // ── Misuse and switched off ────────────────────────────────────────────

    [Test]
    public void Start_WhileRecording_Throws_AndKeepsRecording()
    {
        var driver = Create();
        driver.Trace.Start("one");
        Assert.That(() => driver.Trace.Start("two"), Throws.InvalidOperationException.With.Message.Contains("AutoStart"));
        Assert.That(driver.Trace.IsRecording, Is.True);
    }

    [Test]
    public void Start_AfterQuit_Throws_AndStopWithoutStart_DoesNothing()
    {
        var driver = Create();
        Assert.That(driver.Trace.Stop(), Is.Null);
        driver.Quit();
        Assert.That(() => driver.Trace.Start(), Throws.InvalidOperationException);
        Assert.That(SavedFiles(), Is.Empty);
    }

    [Test]
    public void OffMode_StartAndStopDoNothing()
    {
        var driver = Create(TraceMode.Off);
        using (driver.Trace.Record("piece"))
            driver.Navigate().GoToUrl(Page("static-page.html"));
        driver.Trace.Start();
        driver.Trace.Start();
        Assert.That(driver.Trace.IsRecording, Is.False);
        Assert.That(driver.Trace.Stop(), Is.Null);
        driver.Quit();
        Assert.That(SavedFiles(), Is.Empty);
    }

    // ── With a test framework ──────────────────────────────────────────────

    [TestCase(TestOutcome.Failed)]
    [TestCase(TestOutcome.Passed)]
    public void RetainOnFailure_PiecesWaitForTheTestsResult(TestOutcome outcome)
    {
        var test = _fake.CurrentTest!;
        TestFrameworks.TestStarted(test);
        var driver = Create(TraceMode.RetainOnFailure);
        using (driver.Trace.Record("one")) driver.Navigate().GoToUrl(Page("static-page.html"));
        using (driver.Trace.Record("two")) driver.Navigate().Refresh();
        Assert.That(SavedFiles(), Is.Empty, "the verdict isn't known yet");

        // The assertion fails after both pieces; teardown then quits the driver.
        _fake.CurrentResult = new TestResultInfo(outcome, "verdict");
        driver.Quit();
        TestFrameworks.TestFinished(test, _fake.CurrentResult);

        string[] expected = outcome == TestOutcome.Failed ? ["ShopTests.Buys.one.trace.zip", "ShopTests.Buys.two.trace.zip"] : [];
        Assert.That(SavedFiles(), Is.EqualTo(expected));
        Assert.That(_fake.Attached, Is.EqualTo(expected));
        if (outcome == TestOutcome.Failed) Assert.That(TraceJson(driver.Trace.SavedTraces[0]), Does.Contain("verdict"));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void SharedDriver_PieceLeftRunning_EndsWithItsTest(bool resultKnownAtOnce)
    {
        var driver = Create();
        var first = _fake.CurrentTest!;
        // The driver outlives this test, as one made in a fixture does.
        driver.Trace.Start("open");
        driver.Navigate().GoToUrl(Page("static-page.html"));
        var result = new TestResultInfo(TestOutcome.Passed);
        TestFrameworks.TestFinished(first, () => resultKnownAtOnce ? result : null);

        _fake.CurrentTest = new TestIdentity("id-Next", "Next", "Shop.ShopTests", "Fake");
        driver.Navigate().GoToUrl(Page("failure-page.html"));
        Assert.That(driver.Trace.IsRecording, Is.False, "the next test didn't start a piece");
        driver.Trace.Start("own");
        driver.Navigate().GoToUrl(Page("login-page.html"));
        driver.Trace.Stop();

        Assert.That(SavedFiles(), Is.EqualTo(new[] { "ShopTests.Buys.open.trace.zip", "ShopTests.Next.own.trace.zip" }));
        Assert.That(driver.Trace.SavedTraces.Select(TraceJson), Has.None.Contains($"Navigate to {Page("failure-page.html")}"));
    }

    [Test]
    public void Viewer_ShowsThePiecesName()
    {
        var driver = Create(configure: o => o.ExportHtml = true);
        driver.Navigate().GoToUrl(Page("static-page.html"));
        StoredTrace saved;
        using (driver.Trace.Record("checkout")) driver.FindElement(By.Id("btn-primary"));
        saved = driver.Trace.Result!;

        driver.WrappedDriver.Navigate().GoToUrl(new Uri(saved.ViewerLocation!).AbsoluteUri);
        Assert.That(driver.WrappedDriver.FindElement(By.Id("test-name")).Text, Is.EqualTo("Buys › checkout"));
        var before = driver.WrappedDriver.FindElement(By.CssSelector("#phase-tabs [data-phase=before]"));
        Assert.That(before.Enabled, Is.True);
        Assert.That(before.GetAttribute("class"), Does.Contain("active"), "a lookup as first action shows the starting page");
        var shot = Environment.GetEnvironmentVariable("STV_SHOT");
        if (shot != null) ((ITakesScreenshot)driver.WrappedDriver).GetScreenshot().SaveAsFile(shot);
    }
}
