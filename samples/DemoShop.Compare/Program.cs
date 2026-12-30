using DemoShop;
using SeleniumTraceViewer;

// Four runs of the same script. Only the checkout section goes into the comparison.
var traces = new List<string>();
foreach (var (day, price) in new[] { ("Monday", 2.40), ("Tuesday", 2.40), ("Wednesday", 2.60), ("Thursday", 2.40) })
{
    using var shop = DemoShopServer.Start();
    using var driver = Browsers.Create(Browsers.Chrome).WithTracing(o =>
    {
        o.AutoStart = false;
        o.Mode = TraceMode.On; // Keep passing runs for comparison too.
        o.RunId = day;
        o.TestName = "Buy apples";
        o.SaveTo("selenium-traces/{RunId}");
    });

    // Set up the synthetic cart before recording. Wednesday simulates a price change.
    var products = new LoginPage(driver, shop).Open().SignIn("Ada");
    products.AddToCart("Apples");
    driver.ExecuteScript("""
        const cart = JSON.parse(localStorage.getItem('cart'));
        cart[0].price = arguments[0];
        localStorage.setItem('cart', JSON.stringify(cart));
        """, price);
    var cart = products.OpenCart();

    using (driver.Trace.Record("checkout", TraceDetail.Full))
    {
        using (driver.Trace.Step("Change the quantity"))
        {
            driver.Trace.Bookmark("Price per bag");
            cart.SetQuantity("Apples", 2);
        }
        using (driver.Trace.Step("Check the saved total"))
        {
            driver.Navigate().Refresh();
            driver.Trace.Bookmark("Before payment");
            var total = cart.Total;
            if (total == "€4.80")
            {
                cart.PlaceOrder();
                driver.Trace.SetTestResult(TestOutcome.Passed);
            }
            else
                driver.Trace.SetTestResult(TestOutcome.Failed, $"Expected €4.80 for two bags of apples, found {total}.");
        }
    }

    var saved = driver.Trace.Result ?? throw new InvalidOperationException(
        "Checkout was not saved. Check SELENIUM_TRACE_MODE and SELENIUM_TRACE_RECORDINGS.", driver.Trace.SaveError);
    traces.Add(saved.TraceLocation);
}
Console.WriteLine(TraceViewer.ExportComparison(traces));
