using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Interactions;
using OpenQA.Selenium.Support.UI;
using SeleniumTraceViewer.Model;
using System.IO.Compression;

namespace SeleniumTraceViewer.Tests;

/// <summary>Modes, detail levels, saving and Selenium compatibility of the traced driver.</summary>
[TestFixture]
[Category("Offline")]
public class TracingBehaviorTests
{
    private string _dir = "";

    [SetUp]
    public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "stv-behavior-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private TracedDriver Start(Action<TraceOptions>? configure = null) => TestDrivers.Chrome().WithTracing(o =>
    {
        o.SaveTo(_dir);
        o.PrintLocation = false;
        configure?.Invoke(o);
    });

    // Without the one-line records of tests that kept no trace: FrameworkAdapterTests covers those.
    private string[] SavedFiles() => Directory.Exists(_dir)
        ? Directory.GetFiles(_dir).Select(f => Path.GetFileName(f)!).Where(f => !f.EndsWith(FileSystemTraceStorage.RecordsExtension)).ToArray() : [];

    // ── Retention ──────────────────────────────────────────────────────────

    [Test]
    public void RetainOnFailure_PassingRun_SavesNothing()
    {
        var driver = Start();
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.FindElement(By.Id("btn-primary")).Click();
        driver.Quit();

        Assert.That(driver.Trace.Result, Is.Null);
        Assert.That(SavedFiles(), Is.Empty);
    }

    [Test]
    public void RetainOnFailure_ReportedPassingOutcome_WinsOverFailedAction()
    {
        var driver = Start();
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("failure-page.html"));
        Assert.Throws<NoSuchElementException>(() => driver.FindElement(By.Id("missing-button")));
        driver.Trace.SetTestResult(TestOutcome.Passed); // e.g. the test expected the exception
        driver.Quit();

        Assert.That(SavedFiles(), Is.Empty);
    }

    [Test]
    public void RetainOnFailure_ReportedFailure_SavesEvenWithoutFailedActions()
    {
        var driver = Start();
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.Trace.SetTestResult(TestOutcome.Failed, "Expected 3 items but was 2");
        driver.Quit();

        Assert.That(SavedFiles(), Has.Length.EqualTo(1));
        Assert.That(driver.Context.Run.Status, Is.EqualTo(TraceStatus.Failed));
        Assert.That(driver.Context.Run.TestErrorMessage, Is.EqualTo("Expected 3 items but was 2"));
    }

    [Test]
    public void SavedTrace_ContainsNoLocalPathsOrMachineName()
    {
        var driver = Start(o => o.Mode = TraceMode.On);
        driver.Navigate().GoToUrl("data:text/html,<p>no paths</p>");
        Assert.Throws<NoSuchElementException>(() => driver.FindElement(By.Id("missing")));
        driver.Trace.SetTestResult(TestOutcome.Failed, "boom", new System.Diagnostics.StackTrace(true).ToString());
        driver.Quit();

        using var zip = ZipFile.OpenRead(driver.Trace.Result!.TraceLocation);
        using var reader = new StreamReader(zip.GetEntry("trace.json")!.Open());
        var json = reader.ReadToEnd();
        var repoRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", ".."));
        Assert.That(json, Does.Not.Contain(repoRoot.Replace("\\", "\\\\")).IgnoreCase, "absolute repository path");
        Assert.That(json, Does.Not.Contain(Environment.MachineName), "computer name");
        Assert.That(json, Does.Contain("tests/SeleniumTraceViewer.Tests/TracingBehaviorTests.cs"));
    }

    [Test]
    public void DomSnapshots_AreStreamedFromDisk_IntoTheSavedTrace()
    {
        var driver = Start(o => { o.Mode = TraceMode.On; o.Detail = TraceDetail.Full; });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.FindElement(By.Id("btn-primary")).Click();
        var workDir = Path.GetDirectoryName(driver.Context.DomDir)!;
        Assert.That(Directory.GetFiles(driver.Context.DomDir, "*.json"), Is.Not.Empty, "snapshots are on disk while recording");
        Assert.That(driver.Context.Snapshots.All(s => s.CompactDomTree == null), "and not in memory");
        driver.Quit();

        using var zip = ZipFile.OpenRead(driver.Trace.Result!.TraceLocation);
        using var reader = new StreamReader(zip.GetEntry("trace.json")!.Open());
        using var doc = System.Text.Json.JsonDocument.Parse(reader.ReadToEnd());
        var snapshots = doc.RootElement.GetProperty("snapshots").EnumerateArray().ToList();
        Assert.That(snapshots, Has.Count.EqualTo(driver.Context.Snapshots.Count));
        Assert.That(snapshots.All(s => s.GetProperty("compactDomTree").ValueKind == System.Text.Json.JsonValueKind.Array),
            "every snapshot has its DOM tree");
        Assert.That(Directory.Exists(workDir), Is.False, "the work folder is removed after saving");
    }

    private sealed class Storage(Func<StoredTrace?> save) : ITraceStorage
    {
        public Task<StoredTrace> SaveAsync(TraceArtifact artifact, CancellationToken cancellationToken = default) => Task.FromResult(save()!);
    }

    private TracedDriver RecordAndQuit(Action<TraceOptions> configure)
    {
        var driver = Start(o => { o.Mode = TraceMode.On; configure(o); });
        driver.Navigate().GoToUrl("data:text/html,<p>saved</p>");
        driver.Quit();
        return driver;
    }

    [Test]
    public void SavingFails_TheTestGoesOn_AndTheTraceStaysInTheWorkFolder()
    {
        var driver = RecordAndQuit(o => o.UseStorage(new Storage(() => throw new IOException("disk full"))));
        var workDir = Path.GetDirectoryName(driver.Context.DomDir)!;
        try
        {
            Assert.That(driver.Trace.SaveError?.Message, Is.EqualTo("disk full"));
            Assert.That(driver.Trace.Result, Is.Null);
            Assert.That(driver.Trace.SavedTraces, Is.Empty);
            using var zip = ZipFile.OpenRead(Path.Combine(workDir, "trace.zip"));
            Assert.That(zip.Entries.Select(e => e.FullName), Is.SupersetOf(new[] { "trace.json", "metadata.json" }));
        }
        finally { Directory.Delete(workDir, true); }
    }

    [Test]
    public void SavingFails_TheRecordOfTheTestSaysWhy()
    {
        var calls = 0;
        var driver = RecordAndQuit(o => o.SaveTo(_ => calls++ == 0 ? throw new IOException("disk full") : _dir));
        Directory.Delete(Path.GetDirectoryName(driver.Context.DomDir)!, true);

        Assert.That(SavedFiles(), Is.Empty);
        var record = File.ReadAllText(Directory.GetFiles(_dir, "*" + FileSystemTraceStorage.RecordsExtension).Single());
        Assert.That(record, Does.Contain("\"saveError\":\"disk full\""));
    }

    [Test]
    public void AStorageThatKeepsNothing_IsNotAnError()
    {
        var driver = RecordAndQuit(o => o.UseStorage(new Storage(() => null)));
        Assert.That(driver.Trace.SaveError, Is.Null);
        Assert.That(driver.Trace.Result, Is.Null);
        Assert.That(driver.Trace.SavedTraces, Is.Empty);
        Assert.That(Directory.Exists(Path.GetDirectoryName(driver.Context.DomDir)), Is.False, "the work folder is removed");
    }

    [Test]
    public void OffMode_RecordsNothing_AndDriverStillWorks()
    {
        var driver = Start(o => o.Mode = TraceMode.Off);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.FindElement(By.Id("username")).SendKeys("x");
        Assert.That(driver.FindElement(By.Id("username")).GetDomProperty("value"), Is.EqualTo("x"));
        driver.Quit();

        Assert.That(driver.Context.Actions, Is.Empty);
        Assert.That(driver.Context.Commands, Is.Empty);
        Assert.That(SavedFiles(), Is.Empty);
    }

    [Test]
    public void Dispose_AlsoSavesTheTrace()
    {
        using (var driver = Start(o => o.Mode = TraceMode.On))
            driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));

        Assert.That(SavedFiles(), Has.Length.EqualTo(1));
    }

    // ── Detail levels ──────────────────────────────────────────────────────

    [Test]
    public void LightDetail_CapturesOnceAfterPageChangingActions_AndNotForLookups()
    {
        var driver = Start(o => o.Mode = TraceMode.On);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        var button = driver.FindElement(By.Id("btn-primary"));
        button.Click();
        driver.Quit();

        var (nav, find, click) = (driver.Context.Actions[0], driver.Context.Actions[1], driver.Context.Actions[2]);
        Assert.That(driver.Context.Snapshots, Has.Count.EqualTo(2), "navigate + click");
        Assert.That(driver.Context.Screenshots, Has.Count.EqualTo(2));
        Assert.That(find.AfterSnapshotId, Is.Null);
        Assert.That(click.BeforeSnapshotId, Is.Null);
        Assert.That(click.InputSnapshotId, Is.Null);
        Assert.That(click.AfterSnapshotId, Is.Not.Null);
        Assert.That(click.ClickPoint, Is.Not.Null, "click point is kept for the viewer marker");
        Assert.That(nav.AfterSnapshotId, Is.Not.Null);
    }

    [Test]
    public void FullDetail_CapturesBeforeActionAndAfter()
    {
        var driver = Start(o => { o.Mode = TraceMode.On; o.Detail = TraceDetail.Full; });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.FindElement(By.Id("btn-primary")).Click();
        driver.Quit();

        var click = driver.Context.Actions[2];
        Assert.That(new[] { click.BeforeSnapshotId, click.InputSnapshotId, click.AfterSnapshotId }, Has.None.Null);
        Assert.That(driver.Context.Snapshots, Has.Count.EqualTo(2 + 2 + 3), "navigate 2, find 2, click 3");
    }

    [Test]
    public void WaitPolling_CapturesFirstFailureOnly_AndDoesNotRetainPassingRun()
    {
        var driver = Start();
        driver.Navigate().GoToUrl("data:text/html,<div id='host'></div><script>setTimeout(function(){document.getElementById('host').innerHTML=\"<b id='late'>late</b>\"},4000)</script>"); // time for two polls on a slow machine
        var wait = new WebDriverWait(driver, TimeSpan.FromSeconds(15)) { PollingInterval = TimeSpan.FromMilliseconds(200) };
        wait.Until(d => d.FindElement(By.Id("late")));
        driver.Quit();

        var finds = driver.Context.Actions.Where(a => a.SeleniumCommandName == "FindElement").ToList();
        Assert.That(finds.Count(a => a.Status == TraceStatus.Failed), Is.GreaterThan(1), "the wait polled");
        Assert.That(finds.Count(a => a.AfterSnapshotId != null), Is.EqualTo(1), "only the first failed poll is captured");
        Assert.That(SavedFiles(), Is.Empty, "the wait succeeded, so the run passed");
    }

    // ── Selenium compatibility ─────────────────────────────────────────────

    [TestCase(TraceMode.Off)]
    [TestCase(TraceMode.On)]
    public void MissingAttributesAndProperties_KeepSeleniumNulls(TraceMode mode)
    {
        using var driver = Start(o => o.Mode = mode);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        var button = driver.FindElement(By.Id("btn-primary"));
        Assert.That(button.GetAttribute("not-present"), Is.Null);
        Assert.That(button.GetDomAttribute("not-present"), Is.Null);
        Assert.That(button.GetDomProperty("notPresent"), Is.Null);
    }

    [Test]
    public async Task AsyncNavigation_RecordsEveryStep()
    {
        using var driver = Start(o => o.Mode = TraceMode.On);
        var nav = driver.Navigate();
        await nav.GoToUrlAsync(TestDrivers.PageUrl("static-page.html"));
        await nav.GoToUrlAsync(new Uri(TestDrivers.PageUrl("login-page.html")));
        await nav.BackAsync();
        await nav.ForwardAsync();
        await nav.RefreshAsync();
        Assert.That(driver.Context.Actions.Select(a => a.SeleniumCommandName), Is.EqualTo(new[]
        {
            "Navigate.GoToUrl", "Navigate.GoToUrl", "Navigate.Back", "Navigate.Forward", "Navigate.Refresh"
        }));
        Assert.That(driver.Context.Actions.All(a => a.AfterSnapshotId != null), Is.True);
    }

    [Test]
    public void NewWindow_KeepsWrapperAndTracksPageAcrossSwitches()
    {
        using var driver = Start(o => o.Mode = TraceMode.On);
        var first = driver.CurrentWindowHandle;
        var tab = driver.SwitchTo().NewWindow(WindowType.Tab);
        Assert.That(tab, Is.SameAs(driver));
        tab.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        Assert.That(driver.Context.Pages, Has.Count.EqualTo(2));
        Assert.That(driver.Context.Actions.Last().PageId, Is.EqualTo(driver.Context.Pages[1].PageId));
        driver.Close();
        driver.SwitchTo().Window(first);
        Assert.That(driver.Context.Actions.Last().PageId, Is.EqualTo(driver.Context.Pages[0].PageId));
        Assert.That(driver.Context.Pages[1].ClosedAt, Is.Not.Null);
    }

    [Test]
    public void ActionsApi_WorksAndIsTracedAsOneAction()
    {
        var driver = Start(o => o.Mode = TraceMode.On);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        var input = driver.FindElement(By.Id("username"));

        new Actions(driver).Click(input).SendKeys("typed via Actions").Perform();

        Assert.That(input.GetDomProperty("value"), Is.EqualTo("typed via Actions"));
        var perform = driver.Context.Actions.Single(a => a.SeleniumCommandName == "PerformActions");
        Assert.That(perform.Status, Is.EqualTo(TraceStatus.Passed));
        Assert.That(perform.Title, Does.Contain("pointerDown").And.Contain("keyDown"));
        driver.Quit();
    }

    [Test]
    public void SelectElement_WorksOnTracedElements()
    {
        var driver = Start(o => o.Mode = TraceMode.On);
        driver.Navigate().GoToUrl("data:text/html,<select id='s'><option value='a'>Apple</option><option value='b'>Banana</option></select>");
        var select = new SelectElement(driver.FindElement(By.Id("s")));
        select.SelectByText("Banana");

        Assert.That(select.SelectedOption.Text, Is.EqualTo("Banana"));
        Assert.That(driver.Context.Actions.Any(a => a.SeleniumCommandName == "Click"), "option click is traced");
        driver.Quit();
    }

    [Test]
    public void TracedElements_CanBePassedToScripts_AndDriverUnwraps()
    {
        var driver = Start(o => o.Mode = TraceMode.On);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        var input = driver.FindElement(By.Id("username"));

        var id = driver.ExecuteScript("return arguments[0].id", input);

        Assert.That(id, Is.EqualTo("username"));
        Assert.That(((IWrapsDriver)driver).WrappedDriver, Is.InstanceOf<ChromeDriver>());
        Assert.That(driver.Capabilities.GetCapability("browserName"), Is.EqualTo("chrome"));
        Assert.That(driver.SessionId, Is.Not.Null);
        driver.Quit();
    }

    // ── Viewer ─────────────────────────────────────────────────────────────

    [Test]
    public void HtmlViewer_IsSelfContained_AndRendersWithoutErrors()
    {
        var driver = Start(o => { o.Mode = TraceMode.On; o.Detail = TraceDetail.Full; });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.FindElement(By.Id("btn-primary")).Click();
        driver.Quit();

        // Exported later from the zip, the way TraceViewer.ExportHtml is meant to be used.
        var html = TraceViewer.ExportHtml(driver.Trace.Result!.TraceLocation);
        Assert.That(html, Does.EndWith("HtmlViewer_IsSelfContained_AndRendersWithoutErrors.html"));
        Assert.That(File.ReadAllText(html), Does.Contain("\"resources/screenshot-").And.Contain("data:image/png;base64,"));

        using var viewer = TestDrivers.Chrome();
        viewer.Navigate().GoToUrl("file:///" + html.Replace('\\', '/'));
        var js = (IJavaScriptExecutor)viewer;
        var errors = viewer.Manage().Logs.GetLog(LogType.Browser).Where(l => l.Level == LogLevel.Severe).Select(l => l.Message).ToList();
        Assert.That(errors, Is.Empty);
        Assert.That(viewer.FindElement(By.Id("status-badge")).GetDomAttribute("class"), Is.EqualTo("status-passed"));
        Assert.That(viewer.Title, Is.EqualTo("HtmlViewer_IsSelfContained_AndRendersWithoutErrors"));
        Assert.That(viewer.FindElements(By.CssSelector("#action-list .action-item")), Is.Not.Empty);
        var shot = js.ExecuteScript("var i = document.querySelector('#tl-film img'); return i ? i.src : null") as string;
        Assert.That(shot, Does.StartWith("data:image/png;base64,"), "film strip uses inlined screenshots");
    }
}
