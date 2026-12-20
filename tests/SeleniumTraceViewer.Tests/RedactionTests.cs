using OpenQA.Selenium;
using OpenQA.Selenium.Interactions;
using System.Text.Json;
using SeleniumTraceViewer.Capture;
using SeleniumTraceViewer.Model;
using System.IO.Compression;

namespace SeleniumTraceViewer.Tests;

[TestFixture]
[Category("Unit")]
public class RedactorTests
{
    [Test]
    public void SensitiveHeaders_AreMasked_OthersKept()
    {
        var redactor = new Redactor(new TraceOptions());
        var entry = new TraceNetworkEntry
        {
            RequestHeaders = new() { ["authorization"] = "Bearer abc", ["Accept"] = "text/html", ["Cookie"] = "sid=1" },
            ResponseHeaders = new() { ["Set-Cookie"] = "sid=2; HttpOnly", ["Content-Type"] = "text/html" },
        };
        redactor.MaskHeaders(entry);

        Assert.That(entry.RequestHeaders["authorization"], Is.EqualTo(Redactor.Mask));
        Assert.That(entry.RequestHeaders["Cookie"], Is.EqualTo(Redactor.Mask));
        Assert.That(entry.RequestHeaders["Accept"], Is.EqualTo("text/html"));
        Assert.That(entry.ResponseHeaders["Set-Cookie"], Is.EqualTo(Redactor.Mask));
        Assert.That(entry.ResponseHeaders["Content-Type"], Is.EqualTo("text/html"));
    }

    [Test]
    public void RedactSecretsOff_KeepsHeaders_ButExplicitValuesAreStillRemoved()
    {
        var options = new TraceOptions { RedactSecrets = false }.Redact("tok-123");
        var redactor = new Redactor(options);
        var entry = new TraceNetworkEntry { RequestHeaders = new() { ["Authorization"] = "Bearer abc" } };
        redactor.MaskHeaders(entry);

        Assert.That(entry.RequestHeaders["Authorization"], Is.EqualTo("Bearer abc"));
        Assert.That(redactor.SensitiveSelector, Is.Null);
        Assert.That(redactor.Scrub("""{"url":"https://x/?t=tok-123"}"""), Is.EqualTo("""{"url":"https://x/?t=[redacted]"}"""));
    }

    [Test]
    public void Scrub_FindsUrlEncodedForms_InFormPostsAndQueryStrings()
    {
        var redactor = new Redactor(new TraceOptions());
        redactor.AddTypedSecret("Super Secret!");
        var json = redactor.Scrub("""{"postData":"user=tom&password=Super+Secret%21","url":"https://x/?p=Super%20Secret%21","raw":"Super Secret!"}""");
        Assert.That(json, Is.EqualTo("""{"postData":"user=tom&password=[redacted]","url":"https://x/?p=[redacted]","raw":"[redacted]"}"""));
    }

    [Test]
    public void Scrub_FindsJsonEscapedForms()
    {
        var redactor = new Redactor(new TraceOptions().Redact("p<\"ss"));
        // System.Text.Json escapes < and " as < and "; JSON.stringify writes \".
        var bs = "\\";
        var json = $"[\"p{bs}u003C{bs}u0022ss\", \"p<{bs}\"ss\"]";
        Assert.That(redactor.Scrub(json), Is.EqualTo("[\"[redacted]\", \"[redacted]\"]"));
    }

    [Test]
    public void TypedSecrets_SplitOnKeyCodes_AndShortOnesAreNotScrubbedEverywhere()
    {
        var redactor = new Redactor(new TraceOptions());
        redactor.AddTypedSecret("hunter2" + Keys.Enter);
        redactor.AddTypedSecret("abc"); // too short to replace everywhere
        Assert.That(redactor.Scrub("x hunter2 abc"), Is.EqualTo("x [redacted] abc"));
    }

    [Test]
    public void Redaction_PreservesJsonStructureAndIdentifiers()
    {
        var redactor = new Redactor(new TraceOptions().Redact("true", "test", "1234", "call", "resources"));
        var json = redactor.ScrubJson("""{"testName":"test true 1234","flag":true,"count":1234,"actionId":"call-1234","resourcePath":"resources/a.png"}""");
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.That(root.GetProperty("testName").GetString(), Is.EqualTo("[redacted] [redacted] [redacted]"));
        Assert.That(root.GetProperty("flag").GetBoolean(), Is.True);
        Assert.That(root.GetProperty("count").GetInt32(), Is.EqualTo(1234));
        Assert.That(root.GetProperty("actionId").GetString(), Is.EqualTo("call-1234"));
        Assert.That(root.GetProperty("resourcePath").GetString(), Is.EqualTo("resources/a.png"));
    }

    [Test]
    public void Redaction_ScrubsUserValuesEvenWhenAHeaderHasAStructuralName()
    {
        var redactor = new Redactor(new TraceOptions().Redact("sensitive-text"));
        var json = redactor.ScrubJson("""{"network":[{"request":{"headers":{"status":"sensitive-text"}}}]}""");
        Assert.That(json, Does.Contain(Redactor.Mask).And.Not.Contain("sensitive-text"));
    }

    [Test]
    public void OptionsClone_DoesNotShareLists()
    {
        var defaults = new TraceOptions();
        var copy = defaults.Clone();
        copy.SensitiveElements.Add("#card");
        copy.Redact("x");
        Assert.That(defaults.SensitiveElements, Is.EqualTo(new[] { "input[type=password]" }));
        Assert.That(defaults.RedactedValues, Is.Empty);
    }
}

[TestFixture]
[Category("Offline")]
public class RedactionTraceTests
{
    private const string Typed = "hunter2-secret";
    private string _dir = "";

    [SetUp]
    public void SetUp() => _dir = Path.Combine(Path.GetTempPath(), "stv-redact-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private string RecordLogin(Action<TraceOptions>? configure = null)
    {
        var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.Mode = TraceMode.On;
            o.Detail = TraceDetail.Full;
            o.ExportHtml = true;
            o.PrintLocation = false;
            o.SaveTo(_dir);
            o.SensitiveElements.Add("[data-sensitive]");
            o.Redact("api-key-42");
            configure?.Invoke(o);
        });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("login-page.html"));
        driver.FindElement(By.Id("user")).SendKeys("alice");
        var pass = driver.FindElement(By.Id("pass"));
        pass.SendKeys(Typed + Keys.Tab);
        driver.FindElement(By.Id("go")).Click();
        Assert.That(pass.GetAttribute("value"), Is.EqualTo(Typed), "the test still sees the real value");
        ((IJavaScriptExecutor)driver).ExecuteScript("console.log('key: api-key-42')");
        driver.Trace.SetTestResult(TestOutcome.Failed, $"Expected the password '{Typed}' to be rejected");
        driver.Quit();

        // Everything that was saved: the zip's text entries and the HTML viewer.
        var text = new System.Text.StringBuilder();
        using (var zip = ZipFile.OpenRead(driver.Trace.Result!.TraceLocation))
            foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".json")))
                using (var reader = new StreamReader(entry.Open()))
                    text.Append(reader.ReadToEnd());
        text.Append(File.ReadAllText(driver.Trace.Result.ViewerLocation!));
        return text.ToString();
    }

    [Test]
    public void SecretsMatchingJsonTokens_KeepTheArchiveAndViewerReadable()
    {
        using var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.Mode = TraceMode.On;
            o.SaveTo(_dir);
            o.CaptureScreenshots = false;
        });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("login-page.html"));
        var password = driver.FindElement(By.Id("pass"));
        password.SendKeys("true");
        password.Clear();
        password.SendKeys("test");
        var saved = driver.Trace.Stop()!;
        using (var zip = ZipFile.OpenRead(saved.TraceLocation))
        {
            foreach (var name in new[] { "trace.json", "metadata.json" })
            {
                using var stream = zip.GetEntry(name)!.Open();
                using var json = JsonDocument.Parse(stream);
                Assert.That(json.RootElement.TryGetProperty("testName", out _) ||
                    json.RootElement.GetProperty("metadata").TryGetProperty("testName", out _), Is.True);
                if (name == "trace.json")
                    Assert.That(json.RootElement.GetProperty("snapshots")[0].GetProperty("isMainFrame").GetBoolean(), Is.True);
            }
        }
        var html = TraceViewer.ExportHtml(saved.TraceLocation);
        driver.Navigate().GoToUrl(new Uri(html).AbsoluteUri);
        Assert.That(((IJavaScriptExecutor)driver).ExecuteScript("return items.length > 0"), Is.True);
    }

    [TestCase("active")]
    [TestCase("actions")]
    [TestCase("chained")]
    public void AlternateKeyboardPaths_MaskCommandsAndEchoedValues(string path)
    {
        const string token = "synthetic-keys-492";
        using var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.Mode = TraceMode.On;
            o.ExportHtml = true;
            o.CaptureScreenshots = false;
            o.SaveTo(_dir);
        });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("login-page.html"));
        var input = driver.FindElement(By.Id("pass"));
        if (path == "chained") new Actions(driver).Click(input).SendKeys(token).Perform();
        else
        {
            input.Click();
            if (path == "active") driver.SwitchTo().ActiveElement().SendKeys(token);
            else new Actions(driver).SendKeys(token).Perform();
        }
        driver.FindElement(By.Id("go")).Click();
        Assert.That(driver.Context.ConsoleMessages.Any(m => m.Text.Contains(token)), Is.True);
        driver.Quit();
        var trace = driver.Trace.Result!;
        using var zip = ZipFile.OpenRead(trace.TraceLocation);
        using var reader = new StreamReader(zip.GetEntry("trace.json")!.Open());
        var json = reader.ReadToEnd();
        Assert.That(json, Does.Not.Contain(token));
        Assert.That(File.ReadAllText(trace.ViewerLocation!), Does.Not.Contain(token));
        Assert.That(driver.Context.Commands.Any(c => c.Params == Redactor.Mask && !c.IsInternal), Is.True);
    }

    [Test]
    public void ExplicitSecrets_AreRemovedBeforeTruncationAndFromFileNamesAndResources()
    {
        const string token = "long-synthetic-placeholder-1234567890-abcdefghijklmnopqrstuvwxyz";
        using var driver = TestDrivers.Chrome().WithTracing(o =>
        {
            o.Mode = TraceMode.On;
            o.SaveTo(Path.Combine(_dir, "{TestName}"));
            o.ExportHtml = true;
            o.CaptureScreenshots = false;
            o.TestName = "case-" + token;
            o.Redact(token);
        });
        driver.Navigate().GoToUrl(TestDrivers.PageUrl("login-page.html"));
        driver.FindElement(By.Id("user")).SendKeys(token);
        var css = driver.Context.Resources.SaveText("body", ".css", "/*" + token + "*/");
        driver.Quit();
        var trace = driver.Trace.Result!;
        Assert.That(trace.TraceLocation, Does.Not.Contain(token));
        using var zip = ZipFile.OpenRead(trace.TraceLocation);
        using var reader = new StreamReader(zip.GetEntry("resources/" + css)!.Open());
        Assert.That(reader.ReadToEnd(), Is.EqualTo("/*[redacted]*/"));
        var html = File.ReadAllText(trace.ViewerLocation!);
        Assert.That(html, Does.Not.Contain("long-synthetic-placeholder-"));
        Assert.That(html, Does.Contain(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("/*[redacted]*/"))));
    }

    [Test]
    public void ByDefault_SecretsAppearNowhereInTheSavedTrace()
    {
        var saved = RecordLogin();

        Assert.That(saved, Does.Not.Contain(Typed), "typed password (action, WebDriver log, console, page text, error message)");
        Assert.That(saved, Does.Not.Contain("preset-hunter2"), "password value already in the page");
        Assert.That(saved, Does.Not.Contain("4111 2222"), "element matched by SensitiveElements");
        Assert.That(saved, Does.Not.Contain("api-key-42"), "value passed to Redact()");
        Assert.That(saved, Does.Contain(Redactor.Mask));
        Assert.That(saved, Does.Contain("alice"), "ordinary input is kept");
    }

    [Test]
    public void RedactSecretsOff_KeepsTypedValues_ButStillRemovesExplicitValues()
    {
        var saved = RecordLogin(o => o.RedactSecrets = false);

        Assert.That(saved, Does.Contain(Typed));
        Assert.That(saved, Does.Contain("4111 2222"));
        Assert.That(saved, Does.Not.Contain("api-key-42"));
    }
}
