using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using SeleniumTraceViewer.Export;
using SeleniumTraceViewer.Model;

namespace SeleniumTraceViewer.Tests;

/// <summary>TraceViewer.Compare and ExportComparison: the page that shows what differs between two traces.</summary>
[TestFixture]
public class CompareTests
{
    private string _dir = "";
    private readonly Lazy<IWebDriver> _started = new(() => TestDrivers.Chrome()); // one for all tests here
    private IWebDriver Browser => _started.Value;

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(_dir = Path.Combine(Path.GetTempPath(), "stv-compare-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, true);

    [OneTimeTearDown]
    public void Quit()
    {
        if (_started.IsValueCreated) Browser.Dispose();
    }

    // ── A small trace, written by hand ──

    /// <summary>One run of a test. Every step takes 10 ms; times are in ms since the start.</summary>
    private sealed class Run(string address = "http://127.0.0.1:5001", string status = "Passed", string? error = null)
    {
        private readonly List<object> _actions = [], _snapshots = [], _commands = [], _network = [], _console = [];
        private double _now = 1000;
        private string Last => $"call-{_actions.Count}";

        public Run Wait(int ms = 250) { _now += ms; return this; }

        public Run Act(string title, string command = "Click", object?[]? body = null, string path = "/", string? failure = null, string selector = "")
        {
            var id = $"call-{_actions.Count + 1}";
            if (body != null)
                _snapshots.Add(new
                {
                    snapshotId = "snap-" + id, actionId = id, phase = "After", frameUrl = address + path, timestamp = _now + 9, wallTime = 5000 + _now, doctype = "html",
                    viewport = new { width = 800, height = 600 }, collectionDurationMs = 1,
                    compactDomTree = new object[] { "HTML", new { }, new object[] { "BODY", new { }, new object?[] { "MAIN", new { } }.Concat(body).ToArray() } },
                });
            _actions.Add(new
            {
                actionId = id, title, seleniumCommandName = command, displaySelector = selector, startTime = _now, endTime = _now + 10, durationMs = 10,
                status = failure == null ? "Passed" : "Failed", errorMessage = failure, afterSnapshotId = body == null ? null : "snap-" + id,
                @params = new { },
            });
            _now += 10;
            return this;
        }

        public Run Go(string path, params object?[] body) => Act($"Navigate to {address}{path}", "Navigate.GoToUrl", body is [string, ..] ? [body] : body, path); // C# spreads a single element
        public Run Find(string id, bool found = true) => Act($"Find element css selector=#{id}", "FindElement", failure: found ? null : "no such element", selector: "css selector=#" + id);
        public Run Read(string id, string? text, string name = "getElementText")
        {
            _commands.Add(new { commandId = $"cmd-{_commands.Count}", name, title = $"{name} css selector=#{id}", result = text, startTime = _now, endTime = _now + 5, durationMs = 5, status = "Passed", isInternal = false });
            _now += 5;
            return this;
        }
        public Run Request(string path, int code = 200, string method = "GET", string? sends = null, string? site = null, string type = "Fetch", string? failure = null, object? headers = null)
        {
            _network.Add(new
            {
                requestId = $"r{_network.Count}", actionId = Last, monotonicTime = _now, method, url = (site ?? address) + path, status = code, mimeType = "application/json", resourceType = type, failureText = failure,
                request = new { headers = new { }, postData = sends }, response = new { headers = headers ?? new { }, bodySize = 100 }, timings = new { wait = 5 },
            });
            return this;
        }
        public Run Log(string text, string level = "log")
        {
            _console.Add(new { messageId = $"m{_console.Count}", actionId = Last, timestamp = 5000 + _now, level, text });
            return this;
        }

        public string Json(string name) => JsonSerializer.Serialize(new
        {
            schemaVersion = "1.2",
            metadata = new { runId = name, traceId = name, testName = "BuysTea", suiteName = "Shop.CartTests", browserName = "chrome", browserVersion = "159.0", status, testErrorMessage = error },
            actions = _actions, snapshots = _snapshots, commands = _commands, network = _network, console = _console, screenshots = Array.Empty<object>(),
        });
    }

    private static object?[] El(string tag, object attrs, params object?[] children) => new object?[] { tag, attrs }.Concat(children).ToArray();

    private string Save(string name, string traceJson)
    {
        var path = Path.Combine(_dir, name + ".trace.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var writer = new StreamWriter(zip.CreateEntry("trace.json").Open());
        writer.Write(traceJson);
        return path;
    }

    private object? Js(string script) => ((IJavaScriptExecutor)Browser).ExecuteScript(script);

    /// <summary>Opens the comparison and returns what it counts as different between the first two, as "step type: text".</summary>
    private string[] Compare(params Run[] runs)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N"))).Name;
        var html = TraceViewer.ExportComparison(runs.Select((r, i) => ((char)('a' + i)).ToString()).Select((name, i) => Save(Path.Combine(folder, name), runs[i].Json(name))));
        Browser.Navigate().GoToUrl(new Uri(html).AbsoluteUri);
        new WebDriverWait(Browser, TimeSpan.FromSeconds(10)).Until(_ => Js("return typeof state !== 'undefined' && state.screenshotsDone") is true);
        return ((IEnumerable<object>)Js("return rows.flatMap(r => r.reasons.filter(counts).map(x => `${r.n} ${x.type}: ${x.text}`))")!).Cast<string>().ToArray();
    }

    // ── What counts as a difference ──

    [Test]
    [Category("Offline")]
    public void SameRunTwice_HasNoDifferences()
    {
        // Another port, other generated IDs, and waits that asked more or fewer times.
        static object?[] Page(string address, string token) => [El("INPUT", new { type = "hidden", name = "__RequestVerificationToken", value = token }), El("A", new { href = address + "/cart" }, "Cart")];
        var a = new Run().Go("/", Page("http://127.0.0.1:5001", "one")).Request("/api/items?_=1700000000001").Log("Order 7f9c24e8-3b12-4d6a-9f00-5a1c2b3d4e5f")
            .Find("status").Read("status", "2 items").Act("Click css selector=#buy", selector: "css selector=#buy");
        var b = new Run("http://127.0.0.1:62345").Go("/", Page("http://127.0.0.1:62345", "two")).Request("/api/items?_=1800000000002").Log("Order 11111111-3b12-4d6a-9f00-5a1c2b3d4e5f")
            .Find("status", found: false).Wait().Find("status").Read("status", "Loading").Wait().Find("status").Read("status", "Loading").Wait().Find("status").Read("status", "2 items")
            .Act("Click css selector=#buy", selector: "css selector=#buy");

        Assert.That(Compare(a, b), Is.Empty);
        Assert.That(Browser.FindElement(By.Id("verdict")).Text, Does.StartWith("No differences found"));
    }

    [Test]
    [Category("Offline")]
    public void FindsDifferencesInDomNetworkConsoleAndResults_AndOnlyWhereTheyStart()
    {
        static object?[] Cart(string price, string color, bool milk = false) =>
            [El("P", new { id = "price", @class = color }, price), El("UL", new { id = "lines" }, El("LI", new { }, "Tea"), milk ? El("LI", new { }, "Milk") : null)];
        var a = new Run().Go("/", Cart("€1", "red")).Request("/api/cart").Read("price", "€1").Act("Click css selector=#next", body: Cart("€1", "red")).Request("/api/orders", 201, "POST", "{\"n\":1}");
        var b = new Run().Go("/", Cart("€2", "blue", milk: true)).Request("/api/cart", 503).Log("Cart is stale", "error").Read("price", "€2")
            .Act("Click css selector=#next", body: Cart("€2", "blue", milk: true)).Request("/api/orders", 201, "POST", "{\"n\":2}").Request("/api/audit", method: "POST");

        Assert.That(Compare(a, b), Is.EqualTo(new[]
        {
            "1 network: GET /api/cart: 200 → 503",
            "1 console: Console error only in B: Cart is stale",
            "1 dom: p#price: class “red” → “blue”",
            "1 dom: p#price: text “€1” → “€2”",
            "1 dom: #lines › li only in B",
            "2 result: getElementText of #price: “€1” → “€2”",
            // The page still differs at step 3, but nothing is new there.
            "3 network: POST /api/orders: sent data differs",
            "3 network: POST /api/audit: only in B",
        }));

        // The elements are outlined on both sides. Added ones exist on one side only.
        var wait = new WebDriverWait(Browser, TimeSpan.FromSeconds(10));
        wait.Until(_ => Js("return ['a', 'b'].map(s => frameOf(s).contentDocument?.querySelectorAll('[__st_diff__]').length).join()") as string == "1,2");
        Assert.That(Js("return frameOf('b').contentDocument.getElementById('price').style.outline") as string, Does.Contain("rgb(11, 123, 220)"));
    }

    [Test]
    [Category("Offline")]
    public void StepsOnlyInOneRun_AreMatchedAroundIt_AndTheRestAfterAFailureIsOneThing()
    {
        Run Start(Run run) => run.Go("/").Act("Click css selector=#one", selector: "css selector=#one");
        var a = Start(new Run()).Act("Click css selector=#cookies", selector: "css selector=#cookies").Act("Fill css selector=#name with \"tea\"", "SendKeys", selector: "css selector=#name")
            .Find("total").Act("Click css selector=#pay", selector: "css selector=#pay").Act("Click css selector=#done", selector: "css selector=#done");
        var b = Start(new Run(status: "Failed", error: "no such element")).Act("Fill css selector=#name with \"milk\"", "SendKeys", selector: "css selector=#name").Find("total", found: false);

        Assert.That(Compare(a, b), Is.EqualTo(new[]
        {
            "3 step: Only in A: Click css selector=#cookies",
            "4 step: Fill css selector=#name with \"tea\" → Fill css selector=#name with \"milk\"",
            "5 failed: Failed in B only: no such element",
        }));
        Assert.That(Browser.FindElement(By.CssSelector("#action-list .row-note")).Text, Is.EqualTo("B failed and stopped here. 2 more steps ran in A:"));

        // The keyboard goes from difference to difference.
        Browser.FindElement(By.TagName("body")).SendKeys(Keys.ArrowRight);
        Assert.That(Browser.FindElement(By.Id("position")).Text, Is.EqualTo("Difference 2 of 3"));
    }

    [Test]
    [Category("Offline")]
    public void WhatIsNewInEveryRun_IsNoDifference()
    {
        // As on real sites: IDs in elements, times in the page, window handles, analytics and requests that get past the cache.
        static Run Start(string id, string time, string stamp, string random, string window, string size) => new Run("http://shop.test:500").Go("/",
                El("A", new { id, title = "Row " + id }, "Pay"), El("TIME", new { datetime = $"2026-12-27T{time}.123Z" }, "Order " + stamp), El("INPUT", new { __st_value_ = id }))
            .Request($"/api/items?r=0.{random}").Request($"/event?u=oeu{stamp}r0.{random}&t={stamp}&n={size}", 204, site: "https://log.analytics.test")
            .Request("/beat", 202, "POST", random, type: "Ping").Request("/tag.js", site: "https://cdn.analytics.test", headers: new Dictionary<string, string> { ["content-length"] = size })
            .Act($"Switch to window '{window}'", "SwitchTo.Window");
        var a = Start("be84ba0a-3c4f-4b58-9762-c2f5cd6c2422", "19:38:11", "1798396711254", "14791535244455467", "6C20C6D60192C2BF8A713F63F5AE063E", "18574");
        var b = Start("0e4396b3-6a38-4040-9c74-cf34f85d48e8", "19:52:47", "1798396711324", "02280499603474373", "78DA1C41A0210C4088D2B8B43900B47D", "20802")
            .Request("/late", 0, failure: "Pending at end of trace").Request("/beat", 202, "POST", type: "Ping");
        a.Request("/late");
        Assert.That(Compare(a, b), Is.Empty);
    }

    [Test]
    [Category("Offline")]
    public void SmallDifferences_AreFoundAndCanBeRead()
    {
        const string image = "https://images.shop.test/a/very/long/path/that/both/images/have/in/common/";
        static object?[] Page(string image, string start) => [El("IMG", new { id = "photo", src = image }), El("TIME", new { id = "start", datetime = start }), El("INPUT", new { id = "ratio", __st_value_ = start == "" ? "0.333333333333" : "0.666666666666" })];
        var a = new Run().Go("/", Page(image + "tea.jpg", "2026-12-27T10:00:00Z")).Read("start", null, "getElementAttribute").Read("start", "<b>1</b>", "getElementProperty")
            .Request("/find?q=tea&page=1&_=1700000000001").Request("/pay", 0, failure: "Pending at end of trace").Wait(3000).Act("Click css selector=#end");
        var b = new Run().Go("/", Page(image + "milk.jpg", "2026-12-28T10:00:00Z")).Read("start", "true", "getElementAttribute").Read("start", "<b>2</b>", "getElementProperty")
            .Request("/find?q=milk&page=1&_=1800000000002").Request("/pay").Wait(3000).Act("Click css selector=#end");

        Assert.That(Compare(a, b), Is.EqualTo(new[]
        {
            "1 network: GET /pay: Pending at end of trace → 200",
            "1 network: GET /find?q=milk&page=1&_=1800000000002: q “tea” → “milk”",
            "1 dom: img#photo: src “…have/in/common/tea.jpg” → “…have/in/common/milk.jpg”",
            "1 dom: time#start: datetime “2026-12-27T10:00:00Z” → “2026-12-28T10:00:00Z”",
            "2 result: getElementAttribute of #start: nothing → “true”",
            "3 result: getElementProperty of #start: “<b>1</b>” → “<b>2</b>”",
        }));
    }

    [Test]
    [Category("Offline")]
    public void AnotherAddress_IsReplacedOnlyWhereItIsTheWholeAddress()
    {
        var urls = new[] { "http://127.0.0.1:5009/x", "http://127.0.0.1:50099/x", "see http://127.0.0.1:5009.", "http://127.0.0.1:5009.example/", "127.0.0.1:5009/x", "10.127.0.0.1:5009", "/login?back=http%3A%2F%2F127.0.0.1%3A5009%2Fcart" };
        Compare(new Run("http://127.0.0.1:7001").Go("/"), new Run("http://127.0.0.1:5009").Go("/"));
        var read = (IEnumerable<object>)((IJavaScriptExecutor)Browser).ExecuteScript("return arguments[0].map(same.b)", new object[] { urls })!;
        Assert.That(read, Is.EqualTo(new[] { "http://127.0.0.1:7001/x", urls[1], "see http://127.0.0.1:7001.", urls[3], "127.0.0.1:7001/x", urls[5], "/login?back=http%3A%2F%2F127.0.0.1%3A7001%2Fcart" }));
    }

    [Test]
    [Category("Offline")]
    public void ManyRequests_AreSummedUp_FailedOnesFirst()
    {
        var b = new Run().Go("/");
        for (var i = 1; i <= 9; i++) b.Request("/only/" + i, i == 8 ? 500 : 200);
        var found = Compare(new Run().Go("/").Request("/both"), b.Request("/both"));
        Assert.That(found, Has.Length.EqualTo(6));
        Assert.That(found[0], Is.EqualTo("1 network: GET /only/8: only in B"));
        Assert.That(found[5], Is.EqualTo("1 network: 4 more network differences"));
        Assert.That(Browser.FindElement(By.CssSelector("[data-tab=network] .badge")).Text, Is.EqualTo("9"));
    }

    [Test]
    [Category("Offline")]
    public void Panes_ScrollTogether_AndADifferenceIsShownEvenInAHiddenOne()
    {
        static object?[] Page(int height, bool extra) => [El("DIV", new { style = $"height: {height}px" }, "Top"), extra ? El("P", new { id = "extra" }, "New") : null];
        Compare(new Run().Go("/", Page(3000, false)), new Run().Go("/", Page(1500, true)));
        var wait = new WebDriverWait(Browser, TimeSpan.FromSeconds(10));
        wait.Until(_ => Js("return ['a', 'b'].every(s => frameOf(s).contentDocument?.querySelector('main'))") is true);

        // To the end of the longer page. The shorter one stops at its own end and must not pull it back.
        ((IJavaScriptExecutor)Browser).ExecuteAsyncScript("frameOf('a').contentWindow.scrollTo(0, 2000); setTimeout(arguments[0], 300)");
        Assert.That(Js("return Math.round(frameOf('a').contentWindow.scrollY)"), Is.EqualTo(2000));
        Assert.That(Js("return frameOf('b').contentWindow.scrollY > 800 && frameOf('b').contentWindow.scrollY < 1500"), Is.True);

        // From the screenshots, with only A shown.
        Js("frameOf('b').contentWindow.scrollTo(0, 0)");
        Browser.FindElement(By.CssSelector("[data-show=a]")).Click();
        Browser.FindElement(By.CssSelector("[data-mode=screenshot]")).Click();
        Js("[...document.querySelectorAll('[data-reason]')].find(b => b.textContent.includes('p#extra')).click()");
        wait.Until(_ => Js("const p = frameOf('b').contentDocument?.getElementById('extra'), y = p && p.getBoundingClientRect().top; return state.show === 'both' && !!p && y >= 0 && y < 600 && p.getAnimations().length > 0") is true);
    }

    [Test]
    [Category("Offline")]
    public void TextFromTheTrace_StaysText()
    {
        const string evil = "<img src=x onerror=window.pwned=1></script><script>window.pwned=1</script>";
        var a = new Run().Go("/", El("P", new { id = "p" }, "fine")).Request("/a").Log("fine");
        var b = new Run(status: "Failed", error: evil).Go("/", El("P", new { id = "p", title = evil }, evil)).Request("/" + evil).Log(evil, "error").Act(evil, failure: evil);
        Compare(a, b);
        foreach (var tab in new[] { "step", "dom", "network", "console", "errors" })
            Browser.FindElement(By.CssSelector($"#detail-tabs [data-tab={tab}]")).Click();
        Js("select(last(rows))");
        Assert.That(Js("return window.pwned ?? null"), Is.Null);
        Assert.That(Js("return document.querySelectorAll('#details img, #sidebar img, #sides img').length"), Is.Zero);
    }

    // ── More than two runs ──

    [Test]
    [Category("Offline")]
    public void ManyRuns_AreComparedWithABaseline_ThatCanBeChanged()
    {
        static Run Shop(string price, bool cookies = false, bool pays = true)
        {
            var run = new Run(status: pays ? "Passed" : "Failed", error: pays ? null : "no such element").Go("/", El("P", new { id = "price" }, price));
            if (cookies) run.Act("Click css selector=#cookies", selector: "css selector=#cookies");
            run.Read("price", price).Act("Click css selector=#pay", failure: pays ? null : "no such element", selector: "css selector=#pay");
            return pays ? run.Act("Click css selector=#done", selector: "css selector=#done") : run;
        }
        Assert.That(Compare(Shop("€1"), Shop("€1"), Shop("€2", cookies: true), Shop("€2", pays: false)), Is.Empty, "the first two are the same");
        var wait = new WebDriverWait(Browser, TimeSpan.FromSeconds(10));
        string Tabs() => string.Join(" ", Browser.FindElements(By.CssSelector("#run-tabs button")).Select(b => b.Text.Replace("\r", "").Replace("\n", " ").Trim()));
        wait.Until(_ => Tabs() == "2 ✓ b same 3 ✓ c 3 4 ✕ d 3");

        // The overview: a line for each step of the baseline, a column for each other run.
        string[] Overview() => ((IEnumerable<object>)Js("return [...document.querySelectorAll('.matrix tbody tr')].map(tr => [...tr.querySelectorAll('td:not(.no)')].map(td => td.textContent || '_').join(' '))")!).Cast<string>().ToArray();
        Assert.That(Overview(), Is.EqualTo(new[] { "· ● ●", "_ _ +1 _", "· ● ●", "· · ✕", "· · _" }));

        // A click on a cell opens that run at that step, and the step stays open for the next run.
        Browser.FindElement(By.CssSelector(".cell.failed")).Click();
        string At() => (string)Js("return `${runs[state.a].name}-${runs[state.b].name} ${(state.row.b || state.row.a).title} ${location.hash}`")!;
        Assert.That(At(), Is.EqualTo("a-d Click css selector=#pay #a=1&b=4&step=3"));
        Assert.That(Browser.FindElement(By.Id("side-b")).Text, Does.Contain("failed"));
        Browser.FindElement(By.TagName("body")).SendKeys(Keys.Shift + Keys.ArrowLeft);
        Assert.That(At(), Is.EqualTo("a-c Click css selector=#pay #a=1&b=3&step=4"));

        // Another baseline: the run that is open becomes B when it was chosen itself.
        new SelectElement(Browser.FindElement(By.Id("baseline"))).SelectByValue("2");
        Assert.That(At(), Does.StartWith("c-a Click css selector=#pay"));
        wait.Until(_ => Tabs() == "1 ✓ a 3 2 ✓ b 3 4 ✕ d 2");

        // The address leads back to the same place.
        var address = Browser.Url;
        Browser.Navigate().GoToUrl("about:blank");
        Browser.Navigate().GoToUrl(address);
        Assert.That(At(), Does.StartWith("c-a Click css selector=#pay"));
    }

    [Test]
    [Category("Offline")]
    public void WhatFrameworksAndRetriesChange_IsNoDifference()
    {
        // As on practicesoftwaretesting.com: ULIDs, Angular's component numbers, a progress bar, and a click that a wait tries again.
        static Run Start(string ulid, string component, string width, int tries, int errors)
        {
            var styled = new Dictionary<string, object> { ["class"] = $"toast ng-tns-c{component}-0", [$"_ngcontent-ng-c{component}"] = "", ["style"] = $"width: {width}%;" };
            var run = new Run().Go("/", El("DIV", styled, "Added"), El("A", new { href = "/product/" + ulid }, "Pliers")).Request("/carts/" + ulid, method: "POST")
                .Request("/cdn-cgi/challenge/" + ulid.ToLowerInvariant() + component, method: "POST").Request("/g/collect?n=" + component, 204, site: "https://region1.analytics.test");
            for (var i = 1; i <= tries; i++)
                run.Find("cart").Act("Click css selector=#cart", failure: i == tries ? null : "element click intercepted", selector: "css selector=#cart").Wait();
            for (var i = 0; i < errors; i++) run.Log("ERROR {}", "error");
            return run;
        }
        Assert.That(Compare(Start("01MAWDJM8MQ9Y1XTDJ1VD72RDF", "2621549667", "69.58", 4, 1), Start("01MAWDJMBQ4KC9PQ2G69GKVRH5", "3849666243", "68.18", 2, 3)), Is.Empty);

        // But a click that worked and is repeated is one more click, and another width is another width.
        var once = new Run().Go("/", El("DIV", new { id = "bar", style = "width: 50%" })).Act("Click css selector=#more", selector: "css selector=#more");
        var twice = new Run().Go("/", El("DIV", new { id = "bar", style = "width: 52%" })).Act("Click css selector=#more", selector: "css selector=#more").Wait().Act("Click css selector=#more", selector: "css selector=#more");
        Assert.That(Compare(once, twice), Is.EqualTo(new[] { "1 dom: div#bar: style “width: 50%” → “width: 52%”", "3 step: Only in B: Click css selector=#more" }));
    }

    [Test]
    [Category("Offline")]
    public void DifferencesThatGoAwayByThemselves_SaySo_AndKeysHaveNames()
    {
        static Run Load(bool slow) => new Run().Go("/", [slow ? El("P", new { id = "spinner" }, "Loading") : null]).Act("Fill css selector=#q with \"tea\uE007\"", "SendKeys", [], selector: "css selector=#q");
        Assert.That(Compare(Load(false), Load(true)), Is.EqualTo(new[] { "1 dom: p#spinner only in B (gone at step 2)" }));
        Assert.That(Js("return rows[1].a.title") as string, Is.EqualTo("Fill css selector=#q with \"tea[Enter]\""));
    }

    [Test]
    [Category("Offline")]
    public void TracesAddedInTheBrowser_AreListedAndCompared()
    {
        var files = new[] { "mon", "tue", "wed" }.Select(n => Save(n, new Run().Go("/", El("P", new { }, n)).Json(n))).ToList();
        var notATrace = Path.Combine(_dir, "notes.zip");
        File.WriteAllText(notATrace, "hello");
        var index = new TraceIndex();
        string? folder = null;

        var server = ViewServer.Start(index);
        _ = server.RunAsync();
        try
        {
            var wait = new WebDriverWait(Browser, TimeSpan.FromSeconds(10));
            Browser.Navigate().GoToUrl(server.Address);
            wait.Until(_ => Browser.FindElement(By.Id("tests")).Text.StartsWith("No traces yet"));
            Browser.FindElement(By.Id("files")).SendKeys(string.Join("\n", files.Append(notATrace)));
            wait.Until(_ => Browser.FindElement(By.Id("pick-go")).Text == "Compare 3 runs");
            Assert.That(Browser.FindElement(By.Id("problems")).Text, Does.StartWith("notes.zip: This isn't a trace"));
            Browser.FindElement(By.Id("pick-go")).Click();
            wait.Until(_ => Js("return typeof runs !== 'undefined' && state.screenshotsDone") is true);
            Assert.That(Js("return runs.map(r => r.name).join()") as string, Is.EqualTo("mon,tue,wed"));

            // Back to the choice, with the same ones ticked. The same trace again isn't listed twice.
            Browser.FindElement(By.Id("change-runs")).Click();
            wait.Until(_ => Browser.FindElements(By.CssSelector("#pick-list input:checked")).Count == 2);
            Browser.FindElement(By.Id("files")).SendKeys(files[0]);
            wait.Until(_ => Browser.FindElement(By.Id("add")).Enabled && Browser.FindElement(By.Id("note")).Text.StartsWith("Updated"));
            Assert.That(Js("return tests.length"), Is.EqualTo(3));
            folder = index.Scan().Select(t => Path.GetDirectoryName(index.FileFor(t.Key!))).Distinct().Single();
            Assert.That(folder, Does.StartWith(Path.GetTempPath()).And.Exist);
        }
        finally { server.Dispose(); }
        Assert.That(Path.GetDirectoryName(folder), Does.Not.Exist, "the added files are removed with the server");
    }

    [Test]
    [Category("Unit")]
    public async Task Server_TakesTracesOnlyFromItsOwnPage_AndKeepsThemInItsFolder()
    {
        var bytes = File.ReadAllBytes(Save("a", new Run().Go("/").Json("a")));
        var index = new TraceIndex();
        using var server = ViewServer.Start(index);
        _ = server.RunAsync();
        using var http = new HttpClient { BaseAddress = server.Address };
        async Task<HttpStatusCode> Add(string? origin, string name, byte[] content)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/traces") { Content = new ByteArrayContent(content) };
            if (origin != null) request.Headers.Add("Origin", origin);
            request.Headers.Add("X-File-Name", Uri.EscapeDataString(name));
            using var response = await http.SendAsync(request);
            return response.StatusCode;
        }
        var own = server.Address.GetLeftPart(UriPartial.Authority);
        Assert.That(await Add("https://shop.example", "a.trace.zip", bytes), Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await Add(null, "a.trace.zip", bytes), Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((int)await Add(own, "a.trace.zip", [1, 2, 3]), Is.EqualTo(422));
        Assert.That(index.Scan(), Is.Empty);
        Assert.That(await Add(own, @"..\../..\CON.zip", bytes), Is.EqualTo(HttpStatusCode.OK));
        Assert.That(index.Scan().Select(t => $"{t.Folder}/{t.File}"), Is.EqualTo(new[] { "Added files/_CON.trace.zip" }));
    }

    [TestCase("a.trace.zip", "a")]
    [TestCase("a.zip", "a")]
    [TestCase(@"..\../b.trace.zip", "b")]
    [TestCase("a:b?.zip", "a_b_")]
    [TestCase(" .. ", "trace")]
    [TestCase("", "trace")]
    [TestCase("nul.txt.zip", "_nul.txt")]
    [TestCase("COM1.trace.zip", "_COM1")]
    [TestCase("LPT9.zip", "_LPT9")]
    [TestCase("COM10.zip", "COM10")]
    [TestCase("Contact.zip", "Contact")]
    [Category("Unit")]
    public void AddedTraces_GetASafeName(string name, string expected) => Assert.That(AddedTraces.SafeName(name), Is.EqualTo(expected));

    // ── Files, the server and the trace list ──

    [Test]
    [Category("Unit")]
    [SetCulture("tr-TR")] // where the lower case of I is ı
    public void ConsoleLevels_AreTheSameInEveryLanguage()
    {
        var context = new TraceContext(new TraceRun(), _dir, createDirectory: false);
        context.AddConsoleMessage(new TraceConsoleMessage { Level = ConsoleLevel.Info, Text = "Ready" });
        Assert.That(TraceDocument.BuildTraceJson(context), Does.Contain("\"level\": \"info\""));
    }

    [Test]
    [Category("Unit")]
    public void ExportComparison_ChecksBothTracesBeforeWriting()
    {
        var good = Save("good", new Run().Go("/").Json("good"));
        var bad = Save("bad", """{"schemaVersion":"9.0","metadata":{},"actions":[]}""");
        Assert.Throws<InvalidDataException>(() => TraceViewer.ExportComparison(good, bad));
        Assert.Throws<InvalidDataException>(() => TraceViewer.ExportComparison(bad, good));
        Assert.Throws<FileNotFoundException>(() => TraceViewer.ExportComparison(good, Path.Combine(_dir, "none.trace.zip")));
        Assert.Throws<ArgumentException>(() => TraceViewer.ExportComparison(good, good, good));
        Assert.Throws<FileNotFoundException>(() => TraceViewer.Compare(Path.Combine(_dir, "none.trace.zip"), good, openBrowser: false));
        Assert.Throws<ArgumentException>(() => TraceViewer.ExportComparison([good]));
        Assert.Throws<ArgumentException>(() => TraceViewer.ExportComparison(Enumerable.Repeat(good, 21)));
        Assert.That(Assert.Throws<InvalidDataException>(() => TraceViewer.ExportComparison([good, good, bad]))!.Message, Does.StartWith("bad.trace.zip: "));
        Assert.That(Directory.GetFiles(_dir, "*.html"), Is.Empty);
        Assert.That(TraceViewer.ExportComparison(good, good), Is.EqualTo(Path.Combine(_dir, "good.compare.html")));
    }

    [Test]
    [Category("Unit")]
    public async Task Server_ComparesOnlyTracesItListed()
    {
        var (a, b) = (Save("a", new Run().Go("/").Json("a")), Save("b", new Run().Go("/").Json("b")));
        var bad = Save("bad", """{"schemaVersion":"9.0","metadata":{},"actions":[]}""");
        var index = new TraceIndex(a, b, bad);
        index.Scan();
        using var server = ViewServer.Start(index);
        _ = server.RunAsync();
        using var http = new HttpClient { BaseAddress = server.Address };
        string Key(string file) => TraceIndex.KeyFor(Path.GetFullPath(file));

        var page = await http.GetAsync($"compare/{Key(a)}/{Key(b)}");
        Assert.That(page.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await page.Content.ReadAsStringAsync(), Does.Contain("data-file=\"b\"").And.Not.Contain("/*__"));
        Assert.That((await http.GetAsync($"compare/{Key(a)}/{Key(b)}/{Key(b)}")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((int)(await http.GetAsync($"compare/{Key(a)}/{Key(bad)}")).StatusCode, Is.EqualTo(422));
        foreach (var unknown in new[] { $"compare/{Key(a)}", $"compare/{Key(a)}/0123456789abcdef", $"compare/{Key(a)}/{Key(b)}/", "compare/" + string.Join("/", Enumerable.Repeat(Key(a), 21)) })
            Assert.That((await http.GetAsync(unknown)).StatusCode, Is.EqualTo(HttpStatusCode.NotFound), unknown);
    }

    [Test]
    [Category("Offline")]
    public void RecordedTraces_AreComparedFromTheList_IncludingTheirScreenshots()
    {
        // Recorded for real: a page that changes its color only, which no DOM or network difference shows.
        using var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            (o.Mode, o.AutoStart, o.TestName, o.ClassName, o.PrintLocation) = (TraceMode.On, false, "Buys", "Shop.CartTests", false);
            o.SaveTo(_dir);
        });
        foreach (var (outcome, color) in new[] { (TestOutcome.Passed, "white"), (TestOutcome.Failed, "salmon") })
        {
            driver.WrappedDriver.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
            ((IJavaScriptExecutor)driver.WrappedDriver).ExecuteScript($"const s = new CSSStyleSheet(); s.replaceSync('body {{ background: {color} !important }}'); window.keep = s; setTimeout(() => document.adoptedStyleSheets = [s])");
            driver.Trace.Start("cart");
            driver.FindElement(By.Id("btn-primary")).Click();
            driver.Trace.SetTestResult(outcome);
            driver.Trace.Stop();
        }

        using var server = ViewServer.Start(new TraceIndex(_dir));
        _ = server.RunAsync();
        var wait = new WebDriverWait(Browser, TimeSpan.FromSeconds(10));
        Browser.Navigate().GoToUrl(server.Address);
        // The failed one is first in the list. The one that passed becomes A.
        wait.Until(_ => Browser.FindElements(By.CssSelector(".test")).Count == 2);
        Js("document.querySelector('.test > button').click()");
        Browser.FindElement(By.CssSelector("#pick-list a")).Click();
        wait.Until(_ => Js("return typeof state !== 'undefined' && state.screenshotsDone") is true);

        Assert.That(Browser.FindElement(By.Id("side-a")).Text, Does.StartWith("A\r\npassed").Or.StartWith("A\npassed"));
        Assert.That(Browser.FindElement(By.Id("side-b")).Text, Does.Contain("failed"));
        Assert.That(Js("return last(rows).reasons.filter(counts).map(x => x.type).join()") as string, Does.Contain("ui"));

        Browser.FindElement(By.CssSelector("[data-mode=pixels]")).Click();
        wait.Until(_ => Browser.FindElement(By.Id("pixel-note")).Text.Contains("of the pixels differ"));
        Browser.FindElement(By.CssSelector("#side-b a")).Click();
        wait.Until(_ => Browser.FindElements(By.Id("test-name")).FirstOrDefault()?.Text == "Buys › cart" && Browser.FindElements(By.Id("timeline")).Count == 1);
    }
}
