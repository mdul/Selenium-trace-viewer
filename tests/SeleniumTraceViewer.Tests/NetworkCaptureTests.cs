using NUnit.Framework;
using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SeleniumTraceViewer.Tests;

/// <summary>Network capture needs nothing but <c>WithTracing()</c>: no special Chrome options.</summary>
[TestFixture]
[Category("Offline")]
[NonParallelizable]
public class NetworkCaptureTests
{
    [Test]
    public void PlainChromeOptions_StillCaptureTheNetwork()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stv-network-" + Guid.NewGuid().ToString("N"));
        var traced = TestDrivers.Chrome()   // plain options
            .WithTracing(o => { o.Mode = TraceMode.On; o.SaveTo(dir); o.TestName = "Network"; });
        try
        {
            var url = TestDrivers.PageUrl("static-page.html");
            traced.Navigate().GoToUrl(url);
            traced.FindElement(By.Id("btn-primary")).Click();

            var entries = traced.Context.NetworkEntries;
            Assert.That(entries.Any(e => e.Url.EndsWith("static-page.html")),
                $"the page load should be captured; got: {string.Join(", ", entries.Select(e => e.Url))}");
        }
        finally
        {
            traced.Quit();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Test]
    public void RequestsInAWindowOpenedLater_AreCaptured()
    {
        var dir = Path.Combine(Path.GetTempPath(), "stv-network-" + Guid.NewGuid().ToString("N"));
        var traced = TestDrivers.Chrome()
            .WithTracing(o => { o.Mode = TraceMode.On; o.SaveTo(dir); o.TestName = "Popup"; });
        try
        {
            traced.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
            traced.SwitchTo().NewWindow(WindowType.Tab);
            Thread.Sleep(300);   // the new tab is attached as it's announced
            traced.Navigate().GoToUrl(TestDrivers.PageUrl("dynamic-page.html"));
            traced.FindElement(By.TagName("body")).Click();

            var urls = traced.Context.NetworkEntries.Select(e => e.Url).ToList();
            Assert.That(urls.Any(u => u.EndsWith("dynamic-page.html")), $"got: {string.Join(", ", urls)}");
        }
        finally
        {
            traced.Quit();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Test]
    public void WithoutDevTools_ThePerformanceLogEnabledInTheOptions_IsUsed()
    {
        // As on a cloud grid that blocks the DevTools connection.
        Capture.NetworkCollector.UseDevTools = false;
        var dir = Path.Combine(Path.GetTempPath(), "stv-network-" + Guid.NewGuid().ToString("N"));
        var options = TestDrivers.HeadlessChromeOptions();
        options.SetLoggingPreference("performance", LogLevel.All);
        var diagnostics = new List<string>();
        var traced = TestDrivers.Chrome(options)
            .WithTracing(o => { o.Mode = TraceMode.On; o.SaveTo(dir); o.TestName = "Fallback"; o.DiagnosticLog = diagnostics.Add; });
        try
        {
            traced.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
            traced.FindElement(By.Id("btn-primary")).Click();

            var urls = traced.Context.NetworkEntries.Select(e => e.Url).ToList();
            Assert.That(urls.Any(u => u.EndsWith("static-page.html")), $"got: {string.Join(", ", urls)}");
            Assert.That(diagnostics, Has.Some.Contains("performance log"));
            Assert.That(diagnostics, Has.None.Contains("Network capture unavailable"));
        }
        finally
        {
            Capture.NetworkCollector.UseDevTools = true;
            traced.Quit();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void EveryKindOfRequest_IsRecordedOnceWithItsOutcome(bool devTools)
    {
        const string css = "p { color: red }";
        const string page = "<link rel=stylesheet href=/style.css><p>Shop</p>";
        using var site = Site((path, response) =>
        {
            if (path == "/start") response.Redirect("/page");
            else if (path == "/page") { Thread.Sleep(100); Answer(response, "text/html", page); }
            else if (path == "/style.css") Answer(response, "text/css", css);
            else if (path == "/echo") Answer(response, "text/plain", "ok");
            else if (path == "/never") return;
            else response.StatusCode = 404;
            response.Close();
        }, out var address);
        var refused = FreeAddress() + "/refused"; // nobody listens there

        var dir = Path.Combine(Path.GetTempPath(), "stv-network-" + Guid.NewGuid().ToString("N"));
        var options = TestDrivers.HeadlessChromeOptions();
        options.SetLoggingPreference("performance", LogLevel.All);
        Capture.NetworkCollector.UseDevTools = devTools;
        TracedDriver? traced = null;
        try
        {
            traced = TestDrivers.Chrome(options).WithTracing(o => { o.Mode = TraceMode.On; o.SaveTo(dir); o.PrintLocation = false; });
            traced.Navigate().GoToUrl(address + "/start");
            traced.ExecuteScript($$"""
                fetch('/never');
                Promise.allSettled([fetch('/echo', { method: 'POST', body: 'n=1' }).then(r => r.text()), fetch('/missing'), fetch('{{refused}}')])
                    .then(() => window.settled = true);
                """);
            new WebDriverWait(traced.WrappedDriver, TimeSpan.FromSeconds(10))
                .Until(d => ((IJavaScriptExecutor)d).ExecuteScript("return window.settled") is true);
            traced.Quit();

            var entries = traced.Context.NetworkEntries.Where(e => e.Url.StartsWith(address, StringComparison.Ordinal)).ToList();
            Model.TraceNetworkEntry Entry(string path) => entries.Single(e => e.Url == address + path);
            Assert.Multiple(() =>
            {
                Assert.That(Entry("/start").Status, Is.EqualTo(302));
                Assert.That(Entry("/page").Status, Is.EqualTo(200));
                Assert.That(Entry("/page").MimeType, Is.EqualTo("text/html"));
                Assert.That(Entry("/page").ResourceType, Is.EqualTo("Document"));
                Assert.That(Entry("/page").Timings.Wait, Is.GreaterThan(80));
                Assert.That(Entry("/page").ResponseHeaders, Is.Not.Empty);
                Assert.That(Entry("/page").BodySha1, Is.Null, "only what a snapshot needs is kept");
                Assert.That(Entry("/echo").Method, Is.EqualTo("POST"));
                Assert.That(Entry("/echo").RequestPostData, Is.EqualTo("n=1"));
                Assert.That(Entry("/echo").FailureText, Is.Null);
                Assert.That(Entry("/missing").Status, Is.EqualTo(404));
                var failed = traced.Context.NetworkEntries.Single(e => e.Url == refused);
                Assert.That(failed.FailureText, Does.StartWith("net::ERR_"));
                Assert.That(failed.Status, Is.EqualTo(0));
                Assert.That(Entry("/never").FailureText, Is.EqualTo("Pending at end of trace"));
                Assert.That(entries.Select(e => e.ActionId), Has.None.Null);
                Assert.That(entries.Select(e => e.RequestId), Is.Unique);
                Assert.That(Entry("/start").ActionId, Is.EqualTo(traced.Context.Actions[0].ActionId));
            });

            using var zip = ZipFile.OpenRead(traced.Trace.Result!.TraceLocation);
            var body = Entry("/style.css").BodySha1;
            Assert.That(body, Does.EndWith(".css"));
            using var reader = new StreamReader(zip.GetEntry("resources/" + body)!.Open());
            Assert.That(reader.ReadToEnd(), Is.EqualTo(css));
        }
        finally
        {
            Capture.NetworkCollector.UseDevTools = true;
            traced?.Quit();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    private static void Answer(HttpListenerResponse response, string type, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        response.ContentType = type;
        response.OutputStream.Write(bytes, 0, bytes.Length);
    }

    private static string FreeAddress()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        try { return $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}"; }
        finally { probe.Stop(); }
    }

    /// <summary>A website on a free port of this computer.</summary>
    private static IDisposable Site(Action<string, HttpListenerResponse> answer, out string address)
    {
        address = FreeAddress();
        var listener = new HttpListener();
        listener.Prefixes.Add(address + "/");
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var context = await listener.GetContextAsync(); // throws when the listener is closed
                _ = Task.Run(() => answer(context.Request.Url!.AbsolutePath, context.Response));
            }
        });
        return listener;
    }
}
