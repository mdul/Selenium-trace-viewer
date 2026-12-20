using OpenQA.Selenium;
using OpenQA.Selenium.Interactions;
using OpenQA.Selenium.Support.UI;

namespace DemoShop;

// Page objects for the Demo Shop. Plain Selenium: nothing here knows about tracing. The traced
// driver records every step they take.

public sealed class LoginPage(IWebDriver driver, DemoShopServer shop)
{
    public LoginPage Open()
    {
        driver.Navigate().GoToUrl(shop.BaseUrl);
        return this;
    }

    public ProductsPage SignIn(string username, string password = DemoShopServer.Password)
    {
        SubmitCredentials(username, password);
        var products = new ProductsPage(driver);
        products.WaitUntilLoaded();
        return products;
    }

    public string SignInExpectingError(string username, string password)
    {
        SubmitCredentials(username, password);
        return Wait.For(driver).Until(d =>
        {
            var error = d.FindElement(By.Id("login-error"));
            return error.Displayed ? error.Text : null;
        })!;
    }

    private void SubmitCredentials(string username, string password)
    {
        driver.FindElement(By.Id("username")).SendKeys(username);
        driver.FindElement(By.Id("password")).SendKeys(password);
        driver.FindElement(By.CssSelector("[data-testid='login']")).Click();
    }
}

public sealed class ProductsPage(IWebDriver driver)
{
    private const string Cards = "#products .product";

    /// <summary>Opens the product list directly, for a browser that's already signed in.</summary>
    public static ProductsPage Open(IWebDriver driver, DemoShopServer shop)
    {
        driver.Navigate().GoToUrl(shop.Url("products.html"));
        var page = new ProductsPage(driver);
        page.WaitUntilLoaded();
        return page;
    }

    public void WaitUntilLoaded()
        => Wait.For(driver).Until(d => d.FindElement(By.Id("status")).Text.EndsWith("products") || d.FindElement(By.Id("status")).Text.StartsWith("No products"));

    public IReadOnlyList<string> ProductNames
        => driver.FindElements(By.CssSelector($"{Cards} h3")).Select(e => e.Text).ToList();

    public int CartCount => int.Parse(driver.FindElement(By.Id("cart-count")).Text);

    public void Search(string text)
    {
        var box = driver.FindElement(By.Id("search"));
        box.Clear();
        box.SendKeys(text);
        WaitForResults(names => names.All(n => n.Contains(text, StringComparison.OrdinalIgnoreCase)));
    }

    public void FilterBy(string category)
    {
        new SelectElement(driver.FindElement(By.Id("category"))).SelectByText(category);
        WaitForResults(_ => driver.FindElements(By.CssSelector($"{Cards} .category")).All(c => c.Text == category));
    }

    public void AddToCart(string productName)
    {
        var before = CartCount;
        Card(productName).FindElement(By.TagName("button")).Click();
        Wait.For(driver).Until(_ => CartCount > before);
    }

    public bool IsSoldOut(string productName) => !Card(productName).FindElement(By.TagName("button")).Enabled;

    /// <summary>The account menu opens on hover: uses the Actions API.</summary>
    public string HoverAccountMenu()
    {
        new Actions(driver).MoveToElement(driver.FindElement(By.Id("account"))).Perform();
        var menu = Wait.For(driver).Until(d => d.FindElement(By.Id("account-menu")) is { Displayed: true } m ? m : null);
        return menu!.FindElement(By.Id("account-name")).Text;
    }

    public string RecommendationsStatus
        => Wait.For(driver).Until(d => d.FindElement(By.Id("reco-status")) is { Text: var t } && t != "Loading…" ? t : null)!;

    public CartPage OpenCart()
    {
        driver.FindElement(By.CssSelector("[data-testid='cart']")).Click();
        return new CartPage(driver);
    }

    private IWebElement Card(string productName)
        => driver.FindElements(By.CssSelector(Cards)).First(c => c.FindElement(By.TagName("h3")).Text == productName);

    private void WaitForResults(Func<IReadOnlyList<string>, bool> done)
        => Wait.For(driver).Until(_ =>
        {
            var status = driver.FindElement(By.Id("status")).Text;
            return !status.StartsWith("Loading") && done(ProductNames);
        });
}

public sealed class CartPage(IWebDriver driver)
{
    public IReadOnlyList<string> Lines
        => driver.FindElements(By.CssSelector("#cart-table tbody .name")).Select(e => e.Text).ToList();

    public string Total => driver.FindElement(By.Id("total")).Text;

    public void SetQuantity(string productName, int quantity)
    {
        var input = driver.FindElements(By.CssSelector("#cart-table tbody tr"))
            .First(r => r.FindElement(By.ClassName("name")).Text == productName)
            .FindElement(By.ClassName("qty"));
        var totalBefore = Total;
        input.Clear();
        input.SendKeys(quantity + Keys.Tab); // change fires on blur
        Wait.For(driver).Until(_ => Total != totalBefore);
    }

    public string PlaceOrder()
    {
        driver.FindElement(By.CssSelector("[data-testid='checkout']")).Click();
        return Wait.For(driver).Until(d => d.FindElement(By.Id("confirmation")) is { Displayed: true } c ? c.Text : null)!;
    }

    /// <summary>The shop has no delivery estimate: waiting for one times out. Used to show a failing trace.</summary>
    public string DeliveryEstimate
        => Wait.For(driver, TimeSpan.FromSeconds(3)).Until(d => d.FindElement(By.Id("delivery-estimate")).Text);
}

internal static class Wait
{
    public static WebDriverWait For(IWebDriver driver, TimeSpan? timeout = null)
    {
        var wait = new WebDriverWait(driver, timeout ?? TimeSpan.FromSeconds(10)) { PollingInterval = TimeSpan.FromMilliseconds(250) };
        wait.IgnoreExceptionTypes(typeof(NoSuchElementException), typeof(StaleElementReferenceException));
        return wait;
    }
}
