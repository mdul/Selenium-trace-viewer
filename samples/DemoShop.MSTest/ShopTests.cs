using Microsoft.VisualStudio.TestTools.UnitTesting;
using OpenQA.Selenium;
using SeleniumTraceViewer;
using SeleniumTraceViewer.MSTest;

namespace DemoShop.MSTest;

[TestClass]
public static class SampleSetup
{
    public static DemoShopServer Shop { get; private set; } = null!;

    [AssemblyInitialize]
    public static void Start(TestContext _)
    {
        Shop = DemoShopServer.Start();

        // Optional, once per run. Mode stays RetainOnFailure (the default): only failed tests
        // leave a trace. CI sets SELENIUM_TRACE_MODE=on to keep every trace as a build artifact.
        SeleniumTrace.Configure(o =>
        {
            o.ExportHtml = true;
            o.SaveTo(Path.Combine(AppContext.BaseDirectory, "selenium-traces", "mstest", "{Browser}"));
        });
    }

    [AssemblyCleanup]
    public static void Stop() => Shop.Dispose();
}

[TestClass] public class ChromeShopTests : ShopTests { protected override string Browser => Browsers.Chrome; }
[TestClass] public class EdgeShopTests : ShopTests { protected override string Browser => Browsers.Edge; }
[TestClass] public class FirefoxShopTests : ShopTests { protected override string Browser => Browsers.Firefox; }

/// <summary>
/// The same tests on each browser. A browser that isn't installed is reported as inconclusive.
/// Uses the optional base class from Selenium-trace-viewer.MSTest, which creates and quits a
/// traced driver per test. The package names each trace after its test, keeps it when the
/// test fails (assertion failures included) and attaches it to the test result.
/// </summary>
public abstract class ShopTests : MSTestTraceTestBase
{
    protected abstract string Browser { get; }

    protected override IWebDriver CreateDriver()
    {
        try { return Browsers.Create(Browser); }
        catch (BrowserUnavailableException ex) { Assert.Inconclusive(ex.Message); throw; }
    }

    private LoginPage OpenShop() => new LoginPage(Driver, SampleSetup.Shop).Open();

    [TestMethod]
    public void SignIn_AddToCart_PlaceOrder()
    {
        var products = OpenShop().SignIn("alice");
        products.AddToCart("Apples");
        products.AddToCart("Sourdough bread");
        Assert.AreEqual(2, products.CartCount);

        var cart = products.OpenCart();
        CollectionAssert.AreEqual(new[] { "Apples", "Sourdough bread" }, cart.Lines.ToArray());
        cart.SetQuantity("Apples", 3);
        Assert.AreEqual("€11.70", cart.Total);

        Assert.MatchesRegex(@"^Order DS-\d+ confirmed\. Thank you, alice!$", cart.PlaceOrder());
    }

    [TestMethod]
    public void SearchAndCategory_NarrowTheProducts()
    {
        var products = OpenShop().SignIn("alice");
        products.FilterBy("Bakery");
        CollectionAssert.AreEqual(new[] { "Sourdough bread", "Croissants" }, products.ProductNames.ToArray());
        Assert.IsTrue(products.IsSoldOut("Croissants"));

        products.Search("sour");
        CollectionAssert.AreEqual(new[] { "Sourdough bread" }, products.ProductNames.ToArray());
    }

    [TestMethod]
    public void AccountMenu_OnHover_ShowsSignedInUser()
    {
        var products = OpenShop().SignIn("bob");
        Assert.AreEqual("bob", products.HoverAccountMenu());
        Assert.Contains("unavailable", products.RecommendationsStatus);
    }

    [TestMethod]
    public void WrongPassword_ShowsError()
        => Assert.AreEqual("Wrong username or password", OpenShop().SignInExpectingError("alice", "nope"));

    [TestMethod]
    public void DeliveryEstimate_FailsOnPurpose()
    {
        if (!Browsers.IncludeFailingDemos)
            Assert.Inconclusive("Fails on purpose to show a failed trace. Set SAMPLE_INCLUDE_FAILING=1 to run it.");

        var products = OpenShop().SignIn("alice");
        products.AddToCart("Bananas");
        Assert.IsFalse(string.IsNullOrEmpty(products.OpenCart().DeliveryEstimate));
    }

    /// <summary>
    /// Every browser action passes; only the assertion fails. The trace is kept because the
    /// package reports the test's real outcome.
    /// </summary>
    [TestMethod]
    public void CartTotal_FailsOnPurpose()
    {
        if (!Browsers.IncludeFailingDemos)
            Assert.Inconclusive("Fails on purpose to show a failed trace. Set SAMPLE_INCLUDE_FAILING=1 to run it.");

        var products = OpenShop().SignIn("alice");
        products.AddToCart("Tomatoes");
        Assert.AreEqual("€2.50", products.OpenCart().Total, "expected the old price of tomatoes");
    }
}

[TestClass] public class ChromeSharedBrowserTests : SharedBrowserTests { protected override string Browser => Browsers.Chrome; }
[TestClass] public class EdgeSharedBrowserTests : SharedBrowserTests { protected override string Browser => Browsers.Edge; }
[TestClass] public class FirefoxSharedBrowserTests : SharedBrowserTests { protected override string Browser => Browsers.Firefox; }

/// <summary>
/// One browser per test class, signed in once. Each test still gets its own trace, starting
/// where the previous test left the browser.
/// </summary>
public abstract class SharedBrowserTests
{
    // MSTest creates a new instance per test: keep the browser per derived class.
    private static readonly Dictionary<Type, IWebDriver> Drivers = new();

    protected abstract string Browser { get; }

    private IWebDriver Driver
    {
        get
        {
            lock (Drivers)
            {
                if (Drivers.TryGetValue(GetType(), out var driver)) return driver;
                try { driver = Browsers.Create(Browser).WithTracing(); }
                catch (BrowserUnavailableException ex) { Assert.Inconclusive(ex.Message); throw; }
                new LoginPage(driver, SampleSetup.Shop).Open().SignIn("carol");
                return Drivers[GetType()] = driver;
            }
        }
    }

    [ClassCleanup(InheritanceBehavior.BeforeEachDerivedClass)]
    public static void QuitBrowsers()
    {
        lock (Drivers)
        {
            foreach (var driver in Drivers.Values) driver.Quit();
            Drivers.Clear();
        }
    }

    [TestMethod]
    public void Search_FindsBread()
    {
        var products = ProductsPage.Open(Driver, SampleSetup.Shop);
        products.Search("bread");
        CollectionAssert.AreEqual(new[] { "Sourdough bread" }, products.ProductNames.ToArray());
    }

    [TestMethod]
    public void Category_ShowsFruit()
    {
        var products = ProductsPage.Open(Driver, SampleSetup.Shop);
        products.FilterBy("Fruit");
        CollectionAssert.AreEqual(new[] { "Apples", "Bananas" }, products.ProductNames.ToArray());
    }
}
