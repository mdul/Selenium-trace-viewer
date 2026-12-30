# {PackageId}

{Description}

[Open the live demo](https://mdul.github.io/Selenium-trace-viewer/) to compare four runs of [the whole test](https://mdul.github.io/Selenium-trace-viewer/#compare) or [just the checkout](https://mdul.github.io/Selenium-trace-viewer/#partial).

## Install

Use Selenium.WebDriver 4.44 or later in the 4.x series. The core `TraceViewer.Selenium` package supports .NET Standard 2.0 shared libraries, .NET Framework 4.8 and .NET 10. Install adapters in a .NET Framework 4.8 or .NET 10 test project.

```bash
dotnet add package {PackageId} --prerelease
```

Choose one adapter for your test framework. Each brings in the core package and registers its hook automatically.

- [NUnit 4](https://www.nuget.org/packages/TraceViewer.Selenium.NUnit)
- [MSTest 4](https://www.nuget.org/packages/TraceViewer.Selenium.MSTest)
- [xUnit v3](https://www.nuget.org/packages/TraceViewer.Selenium.Xunit)

## Record your first trace

This C# example uses Chrome and a local page. Run it in a console application or put the statements in a test. Open the printed HTML file to inspect the click.

```csharp
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using SeleniumTraceViewer;

var options = new ChromeOptions();
options.AddArgument("--headless=new");
using var driver = new ChromeDriver(options).WithTracing(o =>
{
    o.Mode = TraceMode.On;
    o.ExportHtml = true;
});

driver.Navigate().GoToUrl("data:text/html,<button id='try'>Try it</button>");
driver.FindElement(By.Id("try")).Click();
var trace = driver.Trace.Stop() ?? throw new System.Exception("Trace was not saved", driver.Trace.SaveError);
System.Console.WriteLine(trace.ViewerLocation);
```

For normal test runs, use `new ChromeDriver().WithTracing()`. The default `RetainOnFailure` saves a ZIP when a Selenium action fails without a successful retry. With an adapter, the test outcome decides, including failed assertions. If you dispose the driver in the test body, the adapter can finish saving after the runner reports the result.

To [trace only a piece of the code](https://github.com/mdul/Selenium-trace-viewer#trace-only-a-piece-of-the-code), set `o.AutoStart = false` and wrap that section in `using (driver.Trace.Record("checkout", TraceDetail.Full)) { ... }`. The block stops recording even on exceptions. Group actions with `using (driver.Trace.Step("Review cart")) { ... }` and capture the current page with `driver.Trace.Bookmark("Before payment")`.

Set `SELENIUM_TRACE_RECORDINGS=checkout` to capture only that named recording. Set `SELENIUM_TRACE_DIAGNOSTICS=on` to [diagnose missing captures](https://github.com/mdul/Selenium-trace-viewer#diagnose-missing-captures).

To look through a whole folder of traces later, for example after a nightly run, use [`TraceViewer.Open("path/to/traces")`](https://github.com/mdul/Selenium-trace-viewer#record-now-look-later). `TraceViewer.ExportHtml("path/to/test.trace.zip")` converts one trace to HTML. [`TraceViewer.Compare(a, b)`](https://github.com/mdul/Selenium-trace-viewer#compare-runs) shows what differs between two or more runs of a test. Captured resources are embedded in the viewer.

**Treat traces as sensitive.** Screenshots and binary resources can contain private information. Use synthetic data, configure `o.Redact(...)` for known secrets and review artifacts before sharing.

[Configuration and samples](https://github.com/mdul/Selenium-trace-viewer#quick-start) · [Report a bug](https://github.com/mdul/Selenium-trace-viewer/issues) · [Report a security issue privately](https://github.com/mdul/Selenium-trace-viewer/security/policy)
