using OpenQA.Selenium;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Firefox;
using OpenQA.Selenium.Support.UI;
using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Export;
using SeleniumTraceViewer.Model;

namespace SeleniumTraceViewer.Tests;

/// <summary>
/// Alerts, confirms and prompts. A browser closes an open dialog when it gets a script or a
/// screenshot command, so tracing must not send one while a dialog waits for the test.
/// </summary>
[TestFixture]
[Category("Offline")]
[NonParallelizable] // some tests change DevTools settings for the whole process
public class DialogTests
{
    private readonly List<IWebDriver> _drivers = new();
    private string _dir = "";

    [SetUp]
    public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "stv-dialog-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        foreach (var driver in _drivers) driver.Quit();
        _drivers.Clear();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private IWebDriver Start(string browser)
    {
        if (browser == "chrome") return Added(TestDrivers.Chrome());
        try
        {
            if (browser == "firefox")
            {
                var firefox = new FirefoxOptions();
                firefox.AddArgument("-headless");
                return Added(new FirefoxDriver(firefox));
            }
            var edge = new EdgeOptions();
            edge.AddArguments("--headless=new", "--no-sandbox", "--disable-dev-shm-usage");
            return Added(new EdgeDriver(edge));
        }
        catch (Exception ex) when (ex is WebDriverException or InvalidOperationException)
        {
            Assert.Ignore($"{browser} can't start here: {ex.Message}");
            throw;
        }
    }

    private T Added<T>(T driver) where T : IWebDriver
    {
        lock (_drivers) _drivers.Add(driver); // the comparison runs its browsers at the same time
        return driver;
    }

    private TracedDriver Traced(IWebDriver driver, TraceDetail detail = TraceDetail.Light, Action<TraceOptions>? configure = null)
        => Added(driver.WithTracing(o =>
        {
            o.Detail = detail;
            o.Mode = TraceMode.On;
            o.SaveTo(_dir);
            o.PrintLocation = false;
            configure?.Invoke(o);
        }));

    private TracedDriver OpenPage(TraceDetail detail = TraceDetail.Light, Action<TraceOptions>? configure = null)
    {
        var driver = Traced(TestDrivers.Chrome(), detail, configure);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("dialog-page.html"));
        return driver;
    }

    private static void Click(IWebDriver driver, string id) => driver.FindElement(By.Id(id)).Click();
    private static IAlert Dialog(IWebDriver driver) => new WebDriverWait(driver, TimeSpan.FromSeconds(5))
        { PollingInterval = TimeSpan.FromMilliseconds(20) }.Until(d =>
        {
            try { return d.SwitchTo().Alert(); }
            catch (NoAlertPresentException) { return null; }
        })!;
    private static string Result(IWebDriver driver) => driver.FindElement(By.Id("result")).Text;

    // What a test sees, step by step, whichever way it handles the dialogs.
    private static List<string> Transcript(IWebDriver driver)
    {
        var log = new List<string>();
        void Try(string name, Func<string?> step)
        {
            try { log.Add($"{name}: {step()}"); }
            catch (WebDriverException ex) { log.Add($"{name}: {ex.GetType().Name}"); }
        }
        void Reload() => driver.Navigate().GoToUrl(TestDrivers.PageUrl("dialog-page.html"));

        Reload();
        Click(driver, "btn-alert");
        Try("alert text", () => Dialog(driver).Text);
        Try("alert accepted", () => { Dialog(driver).Accept(); return Result(driver); });

        Click(driver, "btn-confirm");
        Try("confirm accepted", () => { Dialog(driver).Accept(); return Result(driver); });
        Click(driver, "btn-confirm");
        Try("confirm dismissed", () => { Dialog(driver).Dismiss(); return Result(driver); });

        Click(driver, "btn-prompt");
        Try("prompt answered", () =>
        {
            var prompt = Dialog(driver);
            prompt.SendKeys("Green tomatoes");
            prompt.Accept();
            return Result(driver);
        });

        Click(driver, "btn-two");
        Try("first of two", () => { Dialog(driver).Accept(); return Dialog(driver).Text; });
        Try("second of two", () => { Dialog(driver).Accept(); return Result(driver); });

        // A test that forgets the dialog gets an error from its next command, traced or not.
        var button = driver.FindElement(By.Id("btn-alert"));
        var note = driver.FindElement(By.Id("note"));
        Click(driver, "btn-confirm");
        Try("find with a dialog open", () => driver.FindElement(By.Id("order")).Text);
        Try("the page afterwards", () => Result(driver));
        Click(driver, "btn-confirm");
        Try("click with a dialog open", () => { button.Click(); return "clicked"; });
        Try("the page afterwards", () => Result(driver));
        Click(driver, "btn-confirm");
        Try("type with a dialog open", () => { note.SendKeys("abcd"); return "typed"; });
        Try("the page afterwards", () => Result(driver));
        Try("no dialog", () => driver.SwitchTo().Alert().Text);
        return log;
    }

    [TestCase("chrome")]
    [TestCase("edge")]
    [TestCase("firefox")]
    public void TracingDoesNotChangeWhatTheTestSees(string browser)
    {
        // Not in parallel: Selenium picks a free port for each driver, and two that start together can
        // pick the same one. Also, a missing browser skips the test from here.
        var plainDriver = Start(browser);
        var lightDriver = Start(browser);
        var fullDriver = Start(browser);
        List<string> plain = [], light = [], full = [];
        Parallel.Invoke(
            () => plain = Transcript(plainDriver),
            () => light = Transcript(Traced(lightDriver, TraceDetail.Light)),
            () => full = Transcript(Traced(fullDriver, TraceDetail.Full)));
        Assert.That(plain, Has.Some.EqualTo("confirm accepted: Order deleted"), "the page itself works");

        Assert.Multiple(() =>
        {
            Assert.That(light, Is.EqualTo(plain), "Light");
            Assert.That(full, Is.EqualTo(plain), "Full");
        });
    }

    [Test]
    public void PerformanceLogFallback_LeavesTheDialogOpen()
    {
        NetworkCollector.UseDevTools = false;
        try
        {
            var options = TestDrivers.HeadlessChromeOptions();
            options.SetLoggingPreference("performance", LogLevel.All);
            var driver = Traced(TestDrivers.Chrome(options));
            Assert.That(Transcript(driver), Has.Some.EqualTo("confirm accepted: Order deleted"));
            Assert.That(driver.Context.NetworkEntries.Select(n => n.Url), Has.Some.Contains("dialog-page.html"));
        }
        finally { NetworkCollector.UseDevTools = true; }
    }

    // ChromeDriver takes longer to answer the more often it's asked, which a long test would feel.
    [TestCase(true)]
    [TestCase(false)]
    public void ChromeDriverIsOnlyAskedWhenADialogMayBeOpen(bool network)
    {
        // A busy machine can keep the page from answering in time, and then asking ChromeDriver is right.
        var replyTimeout = DevToolsTabs.ReplyTimeout;
        DevToolsTabs.ReplyTimeout = TimeSpan.FromSeconds(10);
        try { AssertChromeDriverIsOnlyAskedWhenADialogMayBeOpen(network); }
        finally { DevToolsTabs.ReplyTimeout = replyTimeout; }
    }

    private void AssertChromeDriverIsOnlyAskedWhenADialogMayBeOpen(bool network)
    {
        var driver = OpenPage(configure: o => o.CaptureNetwork = network);
        IEnumerable<string?> AskedDuring(Action steps)
        {
            var before = driver.Context.Commands.Count;
            steps();
            return driver.Context.Commands.Skip(before).Where(c => c.Name == "getAlertText").Select(c => c.ActionId);
        }

        driver.FindElement(By.Id("order")); // the first check in a tab asks: a dialog may have been open already
        Assert.That(AskedDuring(() => { for (var i = 0; i < 5; i++) Click(driver, "order"); }), Is.Empty);

        Click(driver, "btn-confirm");
        driver.SwitchTo().Alert().Accept();
        Assert.That(AskedDuring(() => Click(driver, "order")), Is.Empty, "the dialog is gone");

        driver.SwitchTo().NewWindow(WindowType.Tab);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("dialog-page.html"));
        Click(driver, "btn-confirm");
        driver.SwitchTo().Alert().Accept();
        Assert.That(Result(driver), Is.EqualTo("Order deleted"), "in a new tab");
        Assert.That(AskedDuring(() => Click(driver, "order")), Is.Empty, "in a new tab");
        Assert.That(driver.Context.NetworkEntries.Any(), Is.EqualTo(network));
    }

    [Test]
    public void Screenshots_ShowTheWindowTheDriverIsOn()
    {
        var driver = OpenPage();
        void ClickAndCompare(string window)
        {
            Click(driver, "order");
            var file = driver.Context.Screenshots[^1].ResourcePath;
            var traced = File.ReadAllBytes(Path.Combine(driver.Context.Resources.ResourceDir, Path.GetFileName(file)));
            Assert.That(traced, Is.EqualTo(((ITakesScreenshot)driver.WrappedDriver).GetScreenshot().AsByteArray), window);
        }

        ClickAndCompare("first window");
        var first = driver.CurrentWindowHandle;
        driver.SwitchTo().NewWindow(WindowType.Tab);
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("dialog-page.html"));
        driver.ExecuteScript("document.body.style.background = 'khaki'");
        ClickAndCompare("new tab");
        driver.WrappedDriver.SwitchTo().Window(first); // the tracer only sees the command
        ClickAndCompare("back on the first window");
        Assert.That(driver.Context.Commands.Where(c => c.IsInternal).Select(c => c.Name), Has.None.EqualTo("screenshot"),
            "ChromeDriver would close a dialog that opens while it takes a picture");
    }

    [TestCase(TraceDetail.Light)]
    [TestCase(TraceDetail.Full)]
    public void DialogAfterALongScript_StaysOpen(TraceDetail detail)
    {
        var driver = OpenPage(detail);
        Click(driver, "btn-busy");
        Dialog(driver).Accept();
        Assert.That(Result(driver), Is.EqualTo("Order deleted"));
    }

    [Test]
    public void DialogAndItsAnswer_AreInTheTrace()
    {
        var driver = OpenPage();
        Click(driver, "btn-confirm");
        driver.SwitchTo().Alert().Accept();

        var actions = driver.Context.Actions;
        var click = actions.Single(a => a.SeleniumCommandName == "Click");
        var accept = actions.Single(a => a.SeleniumCommandName == "Alert.Accept");
        Assert.Multiple(() =>
        {
            Assert.That(click.AfterDialog, Is.EqualTo("Delete this order?"));
            Assert.That(click.AfterSnapshotId, Is.Null, "the page can't be captured while the dialog is open");
            Assert.That(click.AfterScreenshotId, Is.Null);
            Assert.That(accept.Title, Is.EqualTo("Accept dialog: Delete this order?"));
            Assert.That(accept.BeforeDialog, Is.EqualTo("Delete this order?"));
            Assert.That(accept.AfterDialog, Is.Null);
            Assert.That(accept.AfterSnapshotId, Is.Not.Null, "the page after the answer");
            Assert.That(accept.AfterScreenshotId, Is.Not.Null);
            Assert.That(actions.Select(a => a.Status), Is.All.EqualTo(TraceStatus.Passed));
            Assert.That(driver.Context.Commands.Where(c => c.Status == TraceStatus.Failed), Is.Empty,
                "looking for a dialog isn't an error");
        });
    }

    [TestCase(TraceDetail.Light)]
    [TestCase(TraceDetail.Full)]
    public void WaitingForADialog_LeavesThePageAlone(TraceDetail detail)
    {
        var driver = OpenPage(detail);
        Click(driver, "btn-late");
        Dialog(driver).Accept();
        Assert.That(Result(driver), Is.EqualTo("Order deleted"));

        // A script sent while the test polls would close the dialog if it opened just then.
        var lookups = driver.Context.Actions.Where(a => a.SeleniumCommandName == "SwitchTo.Alert").ToList();
        Assert.That(lookups, Has.Count.GreaterThan(1), "the test had to wait");
        var ids = lookups.Select(a => a.ActionId).ToHashSet();
        Assert.That(driver.Context.Commands.Where(c => c.IsInternal && ids.Contains(c.ActionId!)).Select(c => c.Name),
            Is.All.EqualTo("getAlertText"));
        Assert.That(lookups[^1].AfterDialog, Is.EqualTo("Delete this order?"));
    }

    [Test]
    public void ConsoleMessagesFromBeforeTheDialog_AreKept()
    {
        var driver = OpenPage();
        Click(driver, "btn-alert");
        driver.SwitchTo().Alert().Accept();
        Assert.That(driver.Context.ConsoleMessages.Select(m => m.Text), Has.One.EqualTo("before the alert"));
    }

    [Test]
    public void PromptText_IsMasked()
    {
        var driver = OpenPage();
        Click(driver, "btn-prompt");
        var prompt = driver.SwitchTo().Alert();
        prompt.SendKeys("hunter2-prompt");
        prompt.Accept();
        Assert.That(Result(driver), Is.EqualTo("New name: hunter2-prompt"));

        var json = TraceDocument.BuildTraceJson(driver.Context);
        Assert.That(json, Does.Not.Contain("hunter2-prompt"));
        Assert.That(json, Does.Contain("Type [redacted] into dialog: New name for the order?"));
    }

    [Test]
    public void PromptText_IsShownWithoutRedaction()
    {
        var driver = OpenPage(configure: o => o.RedactSecrets = false);
        Click(driver, "btn-prompt");
        driver.SwitchTo().Alert().SendKeys("Green tomatoes");
        driver.SwitchTo().Alert().Accept();
        Assert.That(driver.Context.Actions.Select(a => a.Title),
            Has.Some.EqualTo("Type \"Green tomatoes\" into dialog: New name for the order?"));
    }

    [Test]
    public void StartAndStop_LeaveTheDialogOpen()
    {
        var diagnostics = new List<string>();
        var driver = OpenPage(configure: o => { o.AutoStart = false; o.DiagnosticLog = diagnostics.Add; });
        driver.ExecuteScript("console.log('before the piece')");
        driver.Trace.Start("click");
        Click(driver, "btn-confirm");
        driver.Trace.Bookmark("Pending confirmation");
        Assert.That(diagnostics, Has.Some.Contains("open dialog"));
        Assert.That(diagnostics, Has.None.Contains("Pending confirmation"));
        driver.Trace.Stop();

        driver.Trace.Start("answer");
        driver.SwitchTo().Alert().Accept();
        Assert.That(Result(driver), Is.EqualTo("Order deleted"));
        driver.ExecuteScript("console.log('in the piece')");
        driver.Trace.Stop();

        Assert.That(driver.Trace.SavedTraces, Has.Count.EqualTo(2));
        Assert.That(driver.Context.ConsoleMessages.Select(m => m.Text), Is.EqualTo(new[] { "in the piece" }));
        var firstPossible = driver.Context.Actions.First(a => a.BeforeSnapshotId != null);
        Assert.That(firstPossible.SeleniumCommandName, Is.EqualTo("FindElement"), "the first step without a dialog");
    }

    [TestCase(TraceDetail.Light)]
    [TestCase(TraceDetail.Full)]
    public void Viewer_ShowsTheDialogOverThePage(TraceDetail detail)
    {
        var driver = OpenPage(detail, o => o.ExportHtml = true);
        Click(driver, "btn-confirm");
        driver.SwitchTo().Alert().Accept();
        driver.Quit();

        var viewer = Added(TestDrivers.Chrome());
        viewer.Navigate().GoToUrl(new Uri(driver.Trace.Result!.ViewerLocation!).AbsoluteUri);
        var dialog = viewer.FindElement(By.Id("page-dialog"));
        void Select(string title) => viewer.FindElements(By.CssSelector("#action-list .action-item"))
            .First(e => e.Text.Contains(title)).Click();

        Select("Click");
        viewer.FindElement(By.CssSelector("#phase-tabs button[data-phase=after]")).Click();
        Assert.That(dialog.Displayed, Is.True);
        Assert.That(viewer.FindElement(By.Id("page-dialog-text")).Text, Is.EqualTo("Delete this order?"));
        viewer.SwitchTo().Frame("snapshot-frame");
        Assert.That(viewer.FindElement(By.Id("result")).Text, Is.EqualTo("Nothing happened yet"), "the page behind the dialog");
        viewer.SwitchTo().DefaultContent();

        Select("Accept dialog");
        viewer.FindElement(By.CssSelector("#phase-tabs button[data-phase=after]")).Click();
        Assert.That(dialog.Displayed, Is.False);
        viewer.SwitchTo().Frame("snapshot-frame");
        Assert.That(viewer.FindElement(By.Id("result")).Text, Is.EqualTo("Order deleted"));
    }
}
