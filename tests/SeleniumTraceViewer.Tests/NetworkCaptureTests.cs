using NUnit.Framework;
using OpenQA.Selenium;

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
        var traced = TestDrivers.Chrome(options)
            .WithTracing(o => { o.Mode = TraceMode.On; o.SaveTo(dir); o.TestName = "Fallback"; });
        try
        {
            traced.Navigate().GoToUrl(TestDrivers.PageUrl("static-page.html"));
            traced.FindElement(By.Id("btn-primary")).Click();

            var urls = traced.Context.NetworkEntries.Select(e => e.Url).ToList();
            Assert.That(urls.Any(u => u.EndsWith("static-page.html")), $"got: {string.Join(", ", urls)}");
        }
        finally
        {
            Capture.NetworkCollector.UseDevTools = true;
            traced.Quit();
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
