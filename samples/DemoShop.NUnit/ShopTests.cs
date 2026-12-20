using NUnit.Framework;
using OpenQA.Selenium;
using SeleniumTraceViewer;

namespace DemoShop.NUnit;

[SetUpFixture]
public sealed class SampleSetup
{
    public static DemoShopServer Shop { get; private set; } = null!;

    [OneTimeSetUp]
    public void Start()
    {
        Shop = DemoShopServer.Start();

        // Optional, once per run. Mode stays RetainOnFailure (the default): only failed tests
        // leave a trace. CI sets SELENIUM_TRACE_MODE=on to keep every trace as a build artifact.
        SeleniumTrace.Configure(o =>
        {
            o.ExportHtml = true;
            o.SaveTo(Path.Combine(TestContext.CurrentContext.WorkDirectory, "selenium-traces", "nunit", "{Browser}"));
        });
    }

    [OneTimeTearDown]
    public void Stop() => Shop.Dispose();
}

/// <summary>
/// A browser per test, created the usual way plus <c>.WithTracing()</c>. The
/// Selenium-trace-viewer.NUnit package does the rest: it names each trace after its test, keeps
/// it when the test fails (assertion failures included) and attaches it to the test result.
/// </summary>
[TestFixture(Browsers.Chrome)]
[TestFixture(Browsers.Edge)]
[TestFixture(Browsers.Firefox)]
public class ShopTests(string browser)
{
    private IWebDriver _driver = null!;

    [SetUp]
    public void StartBrowser()
    {
        try { _driver = Browsers.Create(browser).WithTracing(); }
        catch (BrowserUnavailableException ex) { Assert.Ignore(ex.Message); }
    }

    [TearDown]
    public void QuitBrowser() => _driver?.Quit(); // saves the trace if it's kept

    private LoginPage OpenShop() => new LoginPage(_driver, SampleSetup.Shop).Open();

    [Test]
    public void SignIn_AddToCart_PlaceOrder()
    {
        var products = OpenShop().SignIn("alice");
        products.AddToCart("Apples");
        products.AddToCart("Sourdough bread");
        Assert.That(products.CartCount, Is.EqualTo(2));

        var cart = products.OpenCart();
        Assert.That(cart.Lines, Is.EqualTo(new[] { "Apples", "Sourdough bread" }));
        cart.SetQuantity("Apples", 3);
        Assert.That(cart.Total, Is.EqualTo("€11.70"));

        Assert.That(cart.PlaceOrder(), Does.Match(@"^Order DS-\d+ confirmed\. Thank you, alice!$"));
    }

    [Test]
    public void SearchAndCategory_NarrowTheProducts()
    {
        var products = OpenShop().SignIn("alice");
        products.FilterBy("Bakery");
        Assert.That(products.ProductNames, Is.EqualTo(new[] { "Sourdough bread", "Croissants" }));
        Assert.That(products.IsSoldOut("Croissants"));

        products.Search("sour");
        Assert.That(products.ProductNames, Is.EqualTo(new[] { "Sourdough bread" }));
    }

    [Test]
    public void AccountMenu_OnHover_ShowsSignedInUser()
    {
        var products = OpenShop().SignIn("bob");
        Assert.That(products.HoverAccountMenu(), Is.EqualTo("bob"));
        Assert.That(products.RecommendationsStatus, Does.Contain("unavailable"));
    }

    [Test]
    public void WrongPassword_ShowsError()
        => Assert.That(OpenShop().SignInExpectingError("alice", "nope"), Is.EqualTo("Wrong username or password"));

    [Test]
    public void DeliveryEstimate_FailsOnPurpose()
    {
        if (!Browsers.IncludeFailingDemos)
            Assert.Ignore("Fails on purpose to show a failed trace. Set SAMPLE_INCLUDE_FAILING=1 to run it.");

        var products = OpenShop().SignIn("alice");
        products.AddToCart("Bananas");
        Assert.That(products.OpenCart().DeliveryEstimate, Is.Not.Empty);
    }

    /// <summary>
    /// Every browser action passes; only the assertion fails. The trace is kept because the
    /// package reports the test's real outcome.
    /// </summary>
    [Test]
    public void CartTotal_FailsOnPurpose()
    {
        if (!Browsers.IncludeFailingDemos)
            Assert.Ignore("Fails on purpose to show a failed trace. Set SAMPLE_INCLUDE_FAILING=1 to run it.");

        var products = OpenShop().SignIn("alice");
        products.AddToCart("Tomatoes");
        Assert.That(products.OpenCart().Total, Is.EqualTo("€2.50"), "expected the old price of tomatoes");
    }
}

/// <summary>
/// One browser for the whole fixture, signed in once. Each test still gets its own trace,
/// starting where the previous test left the browser.
/// </summary>
[TestFixture(Browsers.Chrome)]
[TestFixture(Browsers.Edge)]
[TestFixture(Browsers.Firefox)]
public class SharedBrowserTests(string browser)
{
    private IWebDriver _driver = null!;

    [OneTimeSetUp]
    public void SignInOnce()
    {
        try { _driver = Browsers.Create(browser).WithTracing(); }
        catch (BrowserUnavailableException ex) { Assert.Ignore(ex.Message); }
        new LoginPage(_driver, SampleSetup.Shop).Open().SignIn("carol");
    }

    [OneTimeTearDown]
    public void QuitBrowser() => _driver?.Quit();

    [Test]
    public void Search_FindsBread()
    {
        var products = ProductsPage.Open(_driver, SampleSetup.Shop);
        products.Search("bread");
        Assert.That(products.ProductNames, Is.EqualTo(new[] { "Sourdough bread" }));
    }

    [Test]
    public void Category_ShowsFruit()
    {
        var products = ProductsPage.Open(_driver, SampleSetup.Shop);
        products.FilterBy("Fruit");
        Assert.That(products.ProductNames, Is.EqualTo(new[] { "Apples", "Bananas" }));
    }
}
