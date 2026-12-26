using Stopwatch = System.Diagnostics.Stopwatch;
using DemoShop;
using OpenQA.Selenium;
using SeleniumTraceViewer;

// Two scenarios on headless Chrome, under each configuration, interleaved so browser and
// machine drift hit all of them equally. Reports medians.
// - Typing: 20 rounds of find, clear and type into the login form, with no waits. This gives
//   the cost per action.
// - Checkout: the Demo Shop checkout (sign in, add two products, change a quantity, place the
//   order). This is a realistic test: much of its time is spent in WebDriverWait polling (250 ms
//   steps), which hides small differences.
//
//   dotnet run -c Release --project benchmarks/SeleniumTraceViewer.Benchmarks [-- runs]

var runs = args.Length > 0 ? int.Parse(args[0]) : 7;
var browser = Environment.GetEnvironmentVariable("BENCH_BROWSER") ?? Browsers.Chrome;
var outDir = Path.Combine(Path.GetTempPath(), "stv-bench-" + Guid.NewGuid().ToString("N")[..8]);

var configs = new (string Name, Action<TraceOptions>? Configure)[]
{
    ("No tracing (plain driver)", null),
    ("Mode Off", o => o.Mode = TraceMode.Off),
    ("Light, passing test (default: nothing saved)", o => { }),
    ("Light, saved", o => o.Mode = TraceMode.On),
    ("Light, saved, RedactSecrets off", o => { o.Mode = TraceMode.On; o.RedactSecrets = false; }),
    ("Light, saved, no screenshots", o => { o.Mode = TraceMode.On; o.CaptureScreenshots = false; }),
    ("Full, saved", o => { o.Mode = TraceMode.On; o.Detail = TraceDetail.Full; }),
    ("Full, saved, with HTML viewer", o => { o.Mode = TraceMode.On; o.Detail = TraceDetail.Full; o.ExportHtml = true; }),
};

using var shop = DemoShopServer.Start();
var scenarios = new (string Name, Action<IWebDriver> Body)[]
{
    ("Typing (no waits)", Typing),
    ("Checkout (realistic)", Checkout),
};
var results = scenarios.Select(_ => configs.Select(_ => new List<Sample>()).ToArray()).ToArray();

Console.WriteLine($"{browser}, {runs} runs per configuration (+1 warm-up), {Environment.ProcessorCount} CPUs, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
for (var run = 0; run <= runs; run++)
{
    for (var sc = 0; sc < scenarios.Length; sc++)
        for (var i = 0; i < configs.Length; i++)
        {
            var sample = Measure(configs[i].Configure, scenarios[sc].Body);
            if (run > 0) results[sc][i].Add(sample); // run 0 warms up drivers, JIT and the browser cache
        }
    Console.Write(run == 0 ? "warm-up done " : $"{run} ");
}
Console.WriteLine();
Console.WriteLine();

for (var sc = 0; sc < scenarios.Length; sc++)
{
    var r = results[sc];
    var baseline = Median(r[0], s => s.TestMs);
    var actions = r[2].Count > 0 ? r[2][0].Actions : 0;
    Console.WriteLine($"### {scenarios[sc].Name}: {actions} traced actions, medians of {runs} runs");
    Console.WriteLine();
    Console.WriteLine("| Configuration | Test time | Overhead per action | Quit (incl. save) | Trace zip | HTML | trace.json, uncompressed |");
    Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|");
    for (var i = 0; i < configs.Length; i++)
    {
        var test = Median(r[i], s => s.TestMs);
        var quit = Median(r[i], s => s.QuitMs);
        var perAction = actions > 0 ? (test - baseline) / actions : 0;
        Console.WriteLine($"| {configs[i].Name} | {test:F0} ms | {(i == 0 ? "–" : $"{perAction:+0.0;-0.0} ms")} | {quit:F0} ms | {Size(Median(r[i], s => s.ZipBytes))} | {Size(Median(r[i], s => s.HtmlBytes))} | {Size(Median(r[i], s => s.TraceJsonBytes))} |");
    }
    Console.WriteLine();
}
Directory.Delete(outDir, true);

void Typing(IWebDriver driver)
{
    new LoginPage(driver, shop).Open();
    for (var i = 0; i < 20; i++)
    {
        var user = driver.FindElement(By.Id("username"));
        user.Clear();
        user.SendKeys("alice");
    }
    driver.FindElement(By.Id("password")).SendKeys("secret"); // a sensitive field: redaction checks it
}

void Checkout(IWebDriver driver)
{
    var products = new LoginPage(driver, shop).Open().SignIn("alice");
    products.AddToCart("Apples");
    products.AddToCart("Sourdough bread");
    var cart = products.OpenCart();
    cart.SetQuantity("Apples", 3);
    cart.PlaceOrder();
}

Sample Measure(Action<TraceOptions>? configure, Action<IWebDriver> body)
{
    var raw = Browsers.Create(browser);
    IWebDriver driver = configure == null ? raw : raw.WithTracing(o =>
    {
        o.SaveTo(Path.Combine(outDir, "{TraceId}"));
        o.PrintLocation = false;
        o.TestName = "Checkout";
        configure(o);
    });

    var sw = Stopwatch.StartNew();
    body(driver);
    var testMs = sw.Elapsed.TotalMilliseconds;

    var traced = driver as TracedDriver;
    var actionCount = traced?.Context.Actions.Count ?? 0;
    sw.Restart();
    driver.Quit();
    var quitMs = sw.Elapsed.TotalMilliseconds;

    var result = traced?.Trace.Result;
    long Bytes(string? path) => path != null && File.Exists(path) ? new FileInfo(path).Length : 0;
    // DOM snapshots are written to disk as they're captured. Before that, this much JSON
    // (more, as parsed objects) stayed in memory until the test ended.
    double snapshotBytes = 0;
    if (result != null && File.Exists(result.TraceLocation))
    {
        using var zip = System.IO.Compression.ZipFile.OpenRead(result.TraceLocation);
        snapshotBytes = zip.GetEntry("trace.json")?.Length ?? 0;
    }
    return new Sample(testMs, quitMs, actionCount, Bytes(result?.TraceLocation), Bytes(result?.ViewerLocation), snapshotBytes);
}

static double Median(List<Sample> samples, Func<Sample, double> pick)
{
    var values = samples.Select(pick).OrderBy(v => v).ToArray();
    return values.Length == 0 ? 0 : values.Length % 2 == 1 ? values[values.Length / 2] : (values[values.Length / 2 - 1] + values[values.Length / 2]) / 2;
}

static string Size(double bytes) => bytes <= 0 ? "–" : bytes >= 1 << 20 ? $"{bytes / (1 << 20):F1} MB" : $"{bytes / 1024:F0} KB";

record Sample(double TestMs, double QuitMs, int Actions, double ZipBytes, double HtmlBytes, double TraceJsonBytes);
