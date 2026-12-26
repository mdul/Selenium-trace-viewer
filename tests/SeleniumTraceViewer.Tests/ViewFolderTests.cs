using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using SeleniumTraceViewer.Export;

namespace SeleniumTraceViewer.Tests;

/// <summary>TraceViewer.Open: finding the traces in a folder, and the page that lists them.</summary>
[TestFixture]
public class ViewFolderTests
{
    private string _dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(_dir = Path.Combine(Path.GetTempPath(), "stv-view-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, true);

    private static string Meta(string name, string status = "Passed", string run = "nightly", string id = "", string? error = null, int minute = 0) =>
        JsonSerializer.Serialize(new
        {
            traceSchemaVersion = "1.2", runId = run, traceId = "trace-" + name, testId = id, testName = name, suiteName = "Shop.CartTests",
            browserName = "chrome", browserVersion = "159.0.1", status, errorMessage = error,
            startedAtUtc = $"2026-12-26T23:{minute:D2}:00Z", endedAtUtc = $"2026-12-26T23:{minute:D2}:02.5Z",
        });

    private string Zip(string path, string metadata, string traceJson = """{"schemaVersion":"1.2","metadata":{"testName":"T"},"actions":[]}""")
    {
        path = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in new[] { ("metadata.json", metadata), ("trace.json", traceJson) })
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        return path;
    }

    [Test]
    [Category("Unit")]
    public void Scan_CombinesTracesAndRecords_AndPicksUpNewOnes()
    {
        Zip("chrome/a.trace.zip", Meta("Fails", "Failed", id: "TC-7", error: "boom"));
        var records = Path.Combine(_dir, "chrome", "nightly-1.tests.jsonl");
        File.WriteAllText(records, Meta("Passes") + "\n" + """{"testName":"cut o""");
        var index = new TraceIndex(_dir);

        var tests = index.Scan();
        Assert.That(tests.Select(t => (t.TestName, t.TestId, t.Status, t.RunId, t.Error)), Is.EquivalentTo(new[]
            { ("Fails", "TC-7", "failed", "nightly", "boom"), ("Passes", "", "passed", "nightly", (string?)null) }));
        var fails = tests.Single(t => t.TestName == "Fails");
        Assert.That((fails.DurationMs, fails.Browser), Is.EqualTo((2500d, "chrome 159")));
        Assert.That(tests.Single(t => t.TestName == "Passes").Key, Is.Null, "nothing to open");

        File.WriteAllText(records, Meta("Passes") + "\n" + Meta("Later") + "\n");
        Assert.That(index.Scan().Select(t => t.TestName), Is.EquivalentTo(new[] { "Fails", "Passes", "Later" }));
    }

    [Test]
    [Category("Unit")]
    public void Scan_OlderTrace_IsGroupedByFolder_WithDetailsFromTheTrace()
    {
        // Before 1.2 every trace had its own runId, and metadata.json had no error or times.
        Zip("monday/old.trace.zip", """{"traceSchemaVersion":"1.1","testName":"Old","status":"Failed"}""",
            """{"schemaVersion":"1.1","metadata":{"runId":"run-1","testName":"Old","status":"Failed","testErrorMessage":"why","startedAtUtc":"2026-12-20T10:00:00Z"},"actions":[]}""");
        var test = new TraceIndex(_dir).Scan().Single();
        Assert.That((test.RunId, test.Folder, test.Error, test.StartedAt?.Hour), Is.EqualTo(((string?)null, "monday", "why", (int?)10)));
    }

    [Test]
    [Category("Unit")]
    public void Scan_CopiedTrace_IsListedOnce()
    {
        // As "dotnet test --logger trx" does with attachments.
        var trace = Zip("chrome/a.trace.zip", Meta("New", "Failed"));
        var old = Zip("chrome/b.trace.zip", """{"traceSchemaVersion":"1.1"}""",
            """{"schemaVersion":"1.1","metadata":{"runId":"run-1","testName":"Old"},"actions":[]}""");
        var copies = Directory.CreateDirectory(Path.Combine(_dir, "results", "In", "machine")).FullName;
        foreach (var file in new[] { trace, old }) File.Copy(file, Path.Combine(copies, Path.GetFileName(file)));

        Assert.That(new TraceIndex(_dir).Scan().Select(t => (t.TestName, t.Folder)), Is.EquivalentTo(new[] { ("New", "chrome"), ("Old", "chrome") }));
    }

    [Test]
    [Category("Unit")]
    public void Scan_DamagedFile_IsListedAndDoesNotHideTheOthers()
    {
        File.WriteAllText(Path.Combine(_dir, "broken.trace.zip"), "not a zip");
        Zip("list.trace.zip", "[]", "[]");
        Zip("good.trace.zip", Meta("Good"));
        Assert.That(new TraceIndex(_dir).Scan().Select(t => (t.TestName, t.Status)), Is.EquivalentTo(new[]
            { ("broken", "unreadable"), ("list", "unreadable"), ("Good", "passed") }));
    }

    [Test]
    [Category("Unit")]
    public void Open_WithoutATrace_SaysWhy()
    {
        var other = Path.Combine(_dir, "notes.txt");
        File.WriteAllText(other, "");
        Assert.Throws<FileNotFoundException>(() => TraceViewer.Open(Path.Combine(_dir, "no-such-folder")));
        Assert.Throws<ArgumentException>(() => TraceViewer.Open(other));
        Assert.Throws<ArgumentOutOfRangeException>(() => TraceViewer.Open(_dir, port: 70000));
        TraceViewer.Open(_dir); // an empty folder: prints that and returns
    }

    [Test]
    [Category("Unit")]
    public async Task Server_ServesOnlyTheTracesItListed_AndOnlyUnderItsOwnName()
    {
        Zip("good.trace.zip", Meta("Good"));
        var bad = Zip("bad.trace.zip", Meta("Bad"), """{"schemaVersion":"9.0","metadata":{},"actions":[]}""");
        var index = new TraceIndex(_dir);
        var keys = index.Scan().ToDictionary(t => t.TestName, t => t.Key);
        using var server = ViewServer.Start(index);
        var running = server.RunAsync();
        using var http = new HttpClient { BaseAddress = server.Address };

        var viewer = await http.GetAsync("trace/" + keys["Good"]);
        Assert.That(viewer.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await viewer.Content.ReadAsStringAsync(), Does.Contain("id=\"trace-data\"").And.EndWith("</html>").Or.EndWith("</html>\n").Or.EndWith("</html>\r\n"));
        Assert.That((int)(await http.GetAsync("trace/" + keys["Bad"])).StatusCode, Is.EqualTo(422));
        Assert.That((await http.GetAsync("trace/" + Uri.EscapeDataString(bad))).StatusCode, Is.EqualTo(HttpStatusCode.NotFound));

        // DNS rebinding: a website that makes its own name point here must not get the traces.
        using var foreign = new HttpRequestMessage(HttpMethod.Get, "api/tests") { Headers = { Host = "evil.example" } };
        var refused = await http.SendAsync(foreign);
        Assert.That(refused.IsSuccessStatusCode, Is.False);
        Assert.That(await refused.Content.ReadAsStringAsync(), Does.Not.Contain("Good"));

        server.Dispose();
        Assert.That(await Task.WhenAny(running, Task.Delay(5000)), Is.SameAs(running));
        await running;
    }

    [Test]
    [Category("Offline")]
    public void Page_ShowsFailuresFirst_Filters_AndOpensATrace()
    {
        // A trace recorded for real, so opening it shows a working viewer.
        using var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            (o.Mode, o.RunId, o.TestId, o.TestName, o.ClassName, o.PrintLocation) = (TraceMode.On, "tonight", "TC-1042", "Buys", "Shop.CartTests", false);
            o.SaveTo(_dir);
        });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
        driver.Trace.SetTestResult(TestOutcome.Failed, "Total <img src=x onerror=window.pwned=1> was wrong");
        driver.Trace.Stop();
        File.WriteAllText(Path.Combine(_dir, "x.tests.jsonl"),
            Meta("Passes", run: "tonight", minute: 1) + "\n" + Meta("<b>Odd</b> name", run: "tonight", minute: 2) + "\n" + Meta("Earlier", run: "yesterday") + "\n");

        using var server = ViewServer.Start(new TraceIndex(_dir));
        _ = server.RunAsync();
        var browser = driver.WrappedDriver;
        var wait = new WebDriverWait(browser, TimeSpan.FromSeconds(10));
        string[] Names() => browser.FindElements(By.CssSelector(".test .name b")).Select(e => e.Text).ToArray();
        browser.Navigate().GoToUrl(server.Address);
        wait.Until(_ => browser.FindElements(By.CssSelector(".run")).Count == 2);

        browser.FindElement(By.XPath("//button[contains(@class,'run')][contains(.,'tonight')]")).Click();
        Assert.That(Names(), Is.EqualTo(new[] { "Buys", "Passes", "<b>Odd</b> name" }), "the failure first, and text stays text");
        Assert.That(((IJavaScriptExecutor)browser).ExecuteScript("return window.pwned ?? null"), Is.Null);
        Assert.That(browser.FindElement(By.CssSelector(".test .error")).Text, Does.StartWith("Total <img"));

        browser.FindElement(By.Id("search")).SendKeys("tc-1042");
        Assert.That(Names(), Is.EqualTo(new[] { "Buys" }));

        browser.FindElement(By.CssSelector(".test a")).Click();
        wait.Until(_ => browser.FindElements(By.Id("test-name")).FirstOrDefault()?.Text == "TC-1042 · Buys");
        wait.Until(d => ((IJavaScriptExecutor)d).ExecuteScript(
            "return document.getElementById('snapshot-frame').contentDocument?.getElementById('btn-primary') != null") is true);

        browser.Navigate().Back();
        wait.Until(_ => Names() is ["Buys"]); // the search is still there
    }
}
