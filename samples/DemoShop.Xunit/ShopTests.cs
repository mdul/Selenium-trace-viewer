using OpenQA.Selenium;
using SeleniumTraceViewer;
using Xunit;

[assembly: AssemblyFixture(typeof(DemoShop.Xunit.ShopFixture))]

namespace DemoShop.Xunit;

/// <summary>One shop server and one trace configuration for the whole test assembly.</summary>
public sealed class ShopFixture : IDisposable
{
    public DemoShopServer Shop { get; } = DemoShopServer.Start();

    public ShopFixture()
    {
        // Optional, once per run. Mode stays RetainOnFailure (the default): only failed tests
        // leave a trace. CI sets SELENIUM_TRACE_MODE=on to keep every trace as a build artifact.
        SeleniumTrace.Configure(o =>
        {
            o.ExportHtml = true;
            o.SaveTo(Path.Combine(AppContext.BaseDirectory, "selenium-traces", "xunit", "{Browser}"));
        });
    }

    public void Dispose() => Shop.Dispose();
}

public class ChromeShopTests(ShopFixture shop) : ShopTests(shop) { protected override string Browser => Browsers.Chrome; }
public class EdgeShopTests(ShopFixture shop) : ShopTests(shop) { protected override string Browser => Browsers.Edge; }
public class FirefoxShopTests(ShopFixture shop) : ShopTests(shop) { protected override string Browser => Browsers.Firefox; }

/// <summary>
/// A browser per test, created the usual way plus <c>.WithTracing()</c> and quit in
/// <see cref="Dispose"/>. The Selenium-trace-viewer.Xunit package does the rest: it names each
/// trace after its test and keeps it when the test fails (assertion failures included).
/// </summary>
public abstract class ShopTests(ShopFixture fixture) : IDisposable
{
    private IWebDriver? _driver;

    protected abstract string Browser { get; }

    private LoginPage OpenShop()
    {
        try { _driver = Browsers.Create(Browser).WithTracing(); }
        catch (BrowserUnavailableException ex) { Assert.Skip(ex.Message); }
        return new LoginPage(_driver, fixture.Shop).Open();
    }

    public void Dispose() => _driver?.Quit(); // saves the trace if it's kept

    [Fact]
    public void SignIn_AddToCart_PlaceOrder()
    {
        var products = OpenShop().SignIn("alice");
        products.AddToCart("Apples");
        products.AddToCart("Sourdough bread");
        Assert.Equal(2, products.CartCount);

        var cart = products.OpenCart();
        Assert.Equal(["Apples", "Sourdough bread"], cart.Lines);
        cart.SetQuantity("Apples", 3);
        Assert.Equal("€11.70", cart.Total);

        Assert.Matches(@"^Order DS-\d+ confirmed\. Thank you, alice!$", cart.PlaceOrder());
    }

    [Fact]
    public void SearchAndCategory_NarrowTheProducts()
    {
        var products = OpenShop().SignIn("alice");
        products.FilterBy("Bakery");
        Assert.Equal(["Sourdough bread", "Croissants"], products.ProductNames);
        Assert.True(products.IsSoldOut("Croissants"));

        products.Search("sour");
        Assert.Equal(["Sourdough bread"], products.ProductNames);
    }

    [Fact]
    public void AccountMenu_OnHover_ShowsSignedInUser()
    {
        var products = OpenShop().SignIn("bob");
        Assert.Equal("bob", products.HoverAccountMenu());
        Assert.Contains("unavailable", products.RecommendationsStatus);
    }

    [Fact]
    public void WrongPassword_ShowsError()
        => Assert.Equal("Wrong username or password", OpenShop().SignInExpectingError("alice", "nope"));

    [Fact]
    public void DeliveryEstimate_FailsOnPurpose()
    {
        Assert.SkipUnless(Browsers.IncludeFailingDemos, "Fails on purpose to show a failed trace. Set SAMPLE_INCLUDE_FAILING=1 to run it.");

        var products = OpenShop().SignIn("alice");
        products.AddToCart("Bananas");
        Assert.NotEmpty(products.OpenCart().DeliveryEstimate);
    }

    /// <summary>
    /// Every browser action passes; only the assertion fails. The trace is kept because the
    /// package reports the test's real outcome.
    /// </summary>
    [Fact]
    public void CartTotal_FailsOnPurpose()
    {
        Assert.SkipUnless(Browsers.IncludeFailingDemos, "Fails on purpose to show a failed trace. Set SAMPLE_INCLUDE_FAILING=1 to run it.");

        var products = OpenShop().SignIn("alice");
        products.AddToCart("Tomatoes");
        Assert.Equal("€2.50", products.OpenCart().Total); // the old price of tomatoes
    }
}

/// <summary>A signed-in browser shared by the tests of one class (an xUnit class fixture).</summary>
public sealed class SignedInBrowser<TBrowser> : IDisposable where TBrowser : IBrowserName, new()
{
    private readonly Lazy<IWebDriver> _driver;

    public SignedInBrowser(ShopFixture fixture)
    {
        Shop = fixture.Shop;
        _driver = new Lazy<IWebDriver>(() =>
        {
            var driver = Browsers.Create(new TBrowser().Name).WithTracing();
            new LoginPage(driver, Shop).Open().SignIn("carol");
            return driver;
        });
    }

    public DemoShopServer Shop { get; }

    public IWebDriver Driver
    {
        get
        {
            try { return _driver.Value; }
            catch (BrowserUnavailableException ex) { Assert.Skip(ex.Message); throw; }
        }
    }

    public void Dispose()
    {
        if (_driver.IsValueCreated) _driver.Value.Quit();
    }
}

public interface IBrowserName { string Name { get; } }
public sealed class Chrome : IBrowserName { public string Name => Browsers.Chrome; }
public sealed class Edge : IBrowserName { public string Name => Browsers.Edge; }
public sealed class Firefox : IBrowserName { public string Name => Browsers.Firefox; }

public class ChromeSharedBrowserTests(SignedInBrowser<Chrome> browser) : SharedBrowserTests<Chrome>(browser);
public class EdgeSharedBrowserTests(SignedInBrowser<Edge> browser) : SharedBrowserTests<Edge>(browser);
public class FirefoxSharedBrowserTests(SignedInBrowser<Firefox> browser) : SharedBrowserTests<Firefox>(browser);

/// <summary>
/// One browser for the test class, signed in once. Each test still gets its own trace,
/// starting where the previous test left the browser.
/// </summary>
public abstract class SharedBrowserTests<TBrowser>(SignedInBrowser<TBrowser> browser) : IClassFixture<SignedInBrowser<TBrowser>>
    where TBrowser : IBrowserName, new()
{
    [Fact]
    public void Search_FindsBread()
    {
        var products = ProductsPage.Open(browser.Driver, browser.Shop);
        products.Search("bread");
        Assert.Equal(["Sourdough bread"], products.ProductNames);
    }

    [Fact]
    public void Category_ShowsFruit()
    {
        var products = ProductsPage.Open(browser.Driver, browser.Shop);
        products.FilterBy("Fruit");
        Assert.Equal(["Apples", "Bananas"], products.ProductNames);
    }
}
