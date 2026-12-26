using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SeleniumTraceViewer.Tests;

[TestFixture]
public class ViewerTests
{
    private string _dir = "";

    [SetUp]
    public void Begin()
    {
        _dir = Path.Combine(Path.GetTempPath(), "stv-viewer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void End() => Directory.Delete(_dir, true);

    [TestCase("invalid", "resources/image.png")]
    [TestCase("""{"schemaVersion":"9.0","metadata":{},"actions":[]}""", "resources/image.png")]
    [TestCase("""{"schemaVersion":"1.1","metadata":{},"actions":[]}""", "resources/subdir/bad.png")]
    [Category("Unit")]
    public void Import_RejectsInvalidDocumentOrResourceBeforeWriting(string json, string name)
    {
        var path = Path.Combine(_dir, "bad.trace.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            zip.CreateEntry(name);
            using var writer = new StreamWriter(zip.CreateEntry("trace.json").Open());
            writer.Write(json);
        }
        Assert.Throws<InvalidDataException>(() => TraceViewer.ExportHtml(path));
        Assert.That(File.Exists(Path.Combine(_dir, "bad.html")), Is.False);
    }

    [Test]
    [Category("Unit")]
    public void Import_RejectsOversizeResourceBeforeWriting()
    {
        var path = Path.Combine(_dir, "large.trace.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("trace.json").Open()))
                writer.Write("""{"schemaVersion":"1.1","metadata":{},"actions":[]}""");
            using var stream = zip.CreateEntry("resources/large.css", CompressionLevel.Fastest).Open();
            var block = new byte[1024 * 1024];
            for (var i = 0; i < 64; i++) stream.Write(block, 0, block.Length);
            stream.WriteByte(0);
        }
        Assert.Throws<InvalidDataException>(() => TraceViewer.ExportHtml(path));
        Assert.That(File.Exists(Path.Combine(_dir, "large.html")), Is.False);
    }

    [Test]
    [Category("Offline")]
    public async Task MissingAssets_DoNotContactRecordedSiteWhenViewing()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var url = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        probe.Stop();
        using var listener = new HttpListener();
        listener.Prefixes.Add(url);
        listener.Start();
        var requests = 0;
        var stopping = false; // IsListening can still be true when stopping ends the wait
        var serve = Task.Run(async () =>
        {
            try
            {
                while (listener.IsListening)
                {
                    var request = await listener.GetContextAsync();
                    using var response = request.Response;
                    response.Headers.Add("Cache-Control", "no-store");
                    response.ContentType = "image/svg+xml";
                    var bytes = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'/>");
                    Interlocked.Increment(ref requests);
                    response.OutputStream.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception ex) when (Volatile.Read(ref stopping) && ex is (HttpListenerException or ObjectDisposedException or InvalidOperationException)) { }
        });
        try
        {
            var page = Path.Combine(_dir, "page.html");
            File.WriteAllText(page, $"<h1>Offline</h1><img src='{url}missing.svg'>");
            using var driver = TestDrivers.Chrome().WithTracing(o =>
            {
                o.SaveTo(_dir);
                o.Mode = TraceMode.On;
                o.CaptureNetwork = false;
                o.ExportHtml = true;
            });
            driver.Navigate().GoToUrl(new Uri(page).AbsoluteUri);
            var saved = driver.Trace.Stop()!;
            Assert.That(requests, Is.Positive, "Control request during recording");
            Interlocked.Exchange(ref requests, 0);
            driver.Navigate().GoToUrl(new Uri(saved.ViewerLocation!).AbsoluteUri);
            new WebDriverWait(driver, TimeSpan.FromSeconds(5)).Until(d =>
                ((IJavaScriptExecutor)d).ExecuteScript(
                    "const doc=document.getElementById('snapshot-frame').contentDocument;" +
                    "return doc?.readyState==='complete' && doc.querySelector('h1')?.textContent==='Offline' && doc.images[0]?.complete;") is true);
            Assert.That(requests, Is.Zero, "Snapshot fetched the original resource");
        }
        finally
        {
            Volatile.Write(ref stopping, true);
            listener.Stop();
            await serve;
        }
    }
}
