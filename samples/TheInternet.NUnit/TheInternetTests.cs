using DemoShop;
using NUnit.Framework;
using OpenQA.Selenium;
using OpenQA.Selenium.Support.UI;
using SeleniumTraceViewer;

namespace TheInternet.NUnit;

[SetUpFixture]
public sealed class SampleSetup
{
    [OneTimeSetUp]
    public void Configure() => SeleniumTrace.Configure(o =>
    {
        o.ExportHtml = true;
        o.SaveTo(Path.Combine(TestContext.CurrentContext.WorkDirectory, "selenium-traces", "the-internet", "{Browser}"));
    });
}

/// <summary>
/// Plain Selenium tests against https://the-internet.herokuapp.com. The only tracing code is
/// <c>.WithTracing()</c>; the NUnit package names, keeps and attaches the traces.
/// </summary>
[TestFixture(Browsers.Chrome)]
[TestFixture(Browsers.Edge)]
[TestFixture(Browsers.Firefox)]
public class TheInternetTests(string browser)
{
    private static readonly Uri Site = new("https://the-internet.herokuapp.com/");
    private IWebDriver _driver = null!;

    [SetUp]
    public void StartBrowser()
    {
        try { _driver = Browsers.Create(browser).WithTracing(); }
        catch (BrowserUnavailableException ex) { Assert.Ignore(ex.Message); }
    }

    [TearDown]
    public void QuitBrowser() => _driver?.Quit();

    private WebDriverWait Wait(int seconds = 10) => new(_driver, TimeSpan.FromSeconds(seconds));

    [Test]
    public void Login_WithValidCredentials_OpensSecureArea()
    {
        _driver.Navigate().GoToUrl(new Uri(Site, "login"));
        _driver.FindElement(By.Id("username")).SendKeys("tomsmith");
        _driver.FindElement(By.Id("password")).SendKeys("SuperSecretPassword!"); // masked in the trace
        _driver.FindElement(By.CssSelector("button[type='submit']")).Click();

        var flash = Wait().Until(d => d.FindElement(By.Id("flash")));
        Assert.That(flash.Text, Does.Contain("You logged into a secure area!"));
        Assert.That(_driver.Url, Does.EndWith("/secure"));
    }

    [Test]
    public void DynamicLoading_ShowsHelloWorld()
    {
        _driver.Navigate().GoToUrl(new Uri(Site, "dynamic_loading/2"));
        _driver.FindElement(By.CssSelector("#start button")).Click();

        var finish = Wait().Until(d => d.FindElement(By.CssSelector("#finish h4")));
        Assert.That(finish.Text, Is.EqualTo("Hello World!"));
    }

    [Test]
    public void Dropdown_And_Checkboxes()
    {
        _driver.Navigate().GoToUrl(new Uri(Site, "dropdown"));
        var dropdown = new SelectElement(_driver.FindElement(By.Id("dropdown")));
        dropdown.SelectByText("Option 2");
        Assert.That(dropdown.SelectedOption.Text, Is.EqualTo("Option 2"));

        _driver.Navigate().GoToUrl(new Uri(Site, "checkboxes"));
        var boxes = _driver.FindElements(By.CssSelector("#checkboxes input"));
        boxes[0].Click();
        Assert.That(boxes.Select(b => b.Selected), Is.EqualTo(new[] { true, true }));
    }

    /// <summary>
    /// Fails on purpose: the page answers "Your username is invalid!". The trace shows the
    /// typed (masked) password, the server's reply in the Network tab and the error message.
    /// </summary>
    [Test]
    public void Login_WithWrongUser_FailsOnPurpose()
    {
        if (!Browsers.IncludeFailingDemos)
            Assert.Ignore("Fails on purpose to show a failed trace. Set SAMPLE_INCLUDE_FAILING=1 to run it.");

        _driver.Navigate().GoToUrl(new Uri(Site, "login"));
        _driver.FindElement(By.Id("username")).SendKeys("tom");
        _driver.FindElement(By.Id("password")).SendKeys("SuperSecretPassword!");
        _driver.FindElement(By.CssSelector("button[type='submit']")).Click();

        var flash = Wait().Until(d => d.FindElement(By.Id("flash")));
        Assert.That(flash.Text, Does.Contain("You logged into a secure area!"));
    }
}
