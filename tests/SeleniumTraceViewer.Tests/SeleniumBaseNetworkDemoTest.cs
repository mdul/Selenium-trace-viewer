using NUnit.Framework;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using SeleniumTraceViewer.NUnit;

namespace SeleniumTraceViewer.Tests;

/// <summary>
/// Selenium 4 live demo: fills the SeleniumBase demo page, then navigates to google.com.
/// Plain Chrome options: network traffic is captured over DevTools.
/// Output: bin/Debug/net10.0/selenium-traces/SeleniumBaseNetworkDemoTest.SeleniumBaseDemo_FillFormThenGoogle_CapturesNetwork.html
/// </summary>
[TestFixture]
[Category("Live")]
public class SeleniumBaseNetworkDemoTest : NUnitTraceTestBase
{
    protected override IWebDriver CreateDriver()
    {
        return TestDrivers.Chrome();
    }

    protected override void ConfigureTrace(TraceOptions options)
    {
        options.Mode = TraceMode.On;
        options.Detail = TraceDetail.Full;
        options.ExportHtml = true;
    }

    [Test]
    public void SeleniumBaseDemo_FillFormThenGoogle_CapturesNetwork()
    {
        Driver.Navigate().GoToUrl("https://seleniumbase.io/demo_page");

        Driver.FindElement(By.Id("myTextInput")).SendKeys("Traced by Selenium 4");
        Driver.FindElement(By.Id("myTextarea")).SendKeys("Network tab demo");
        Driver.FindElement(By.Id("myButton")).Click();
        Driver.FindElement(By.CssSelector("#mySelect option[value='75%']")).Click();
        Driver.FindElement(By.Id("radioButton2")).Click();
        Driver.FindElement(By.Id("checkBox1")).Click();

        var readOnly = Driver.FindElement(By.Id("readOnlyText"));
        Assert.That(readOnly.GetDomProperty("value"), Does.Contain("Purple"), "Clicking the button should change the color text");

        Driver.Navigate().GoToUrl("https://www.google.com");
        Assert.That(Driver.Title, Does.Contain("Google"));

        var network = Driver.Context.NetworkEntries;
        TestContext.Out.WriteLine($"Network entries captured: {network.Count}");
        Assert.That(network, Is.Not.Empty, "network entries should be captured");
    }
}
