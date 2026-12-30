# Selenium-trace-viewer

Record Selenium 4 (C#) test runs as trace files, and open them in a self-contained HTML viewer. Each traced action has interactive DOM snapshots, screenshots, network requests, console output, and the full log of WebDriver commands.

Add `.WithTracing()` where you create the driver. Install the matching [test framework adapter](#test-frameworks) to keep traces of failed assertions as well as browser errors.

![A failed test's trace: actions on the left, the DOM snapshot of the step in the middle, the test's error below](docs/images/trace-viewer.png)

*A failing login test against [the-internet.herokuapp.com](https://the-internet.herokuapp.com/login). The selected step's DOM snapshot shows the element it found, and the Errors tab shows why the test failed. In this example the tracer masks the password in page text and the form post. [Check what redaction covers](#secrets) before sharing traces.*

**[Open the live demo](https://mdul.github.io/Selenium-trace-viewer/)** to explore three Demo Shop traces. Compare four runs of [the whole test](https://mdul.github.io/Selenium-trace-viewer/#compare) or [just the checkout](https://mdul.github.io/Selenium-trace-viewer/#partial).

Or download one of these and open it:
- [`TheInternetTests.Login_WithWrongUser_FailsOnPurpose.html`](samples/traces/TheInternetTests.Login_WithWrongUser_FailsOnPurpose.html): the trace above. Chrome, `Full` detail (before, during and after every action).
- [`TheInternetTests.Login_WithValidCredentials_OpensSecureArea.html`](samples/traces/TheInternetTests.Login_WithValidCredentials_OpensSecureArea.html): a passing login on the same site, with the default `Light` detail.
- [`ShopTests.DeliveryEstimate_FailsOnPurpose.html`](samples/traces/ShopTests.DeliveryEstimate_FailsOnPurpose.html): the offline [Demo Shop sample](#samples-and-tested-configurations) on Chrome: a test that fails while it waits for an element.
- [`ShopTests.SignIn_AddToCart_PlaceOrder.html`](samples/traces/ShopTests.SignIn_AddToCart_PlaceOrder.html): Demo Shop on Chrome: a passing checkout, with `Full` detail.
- [`ShopTests.CartTotal_FailsOnPurpose.firefox.html`](samples/traces/ShopTests.CartTotal_FailsOnPurpose.firefox.html): Demo Shop on Firefox: every Selenium action succeeds, then an `Assert` on the cart total fails. Default settings, with the [NUnit package](#test-frameworks) reporting the outcome.

## Quick start

Use a C# project targeting .NET 10 or .NET Framework 4.8 and install Chrome. For a test project, choose [one adapter](#test-frameworks). Each includes the core package. For a standalone console application, install the core package:

```bash
dotnet add package TraceViewer.Selenium --prerelease
```

This example keeps the trace even when the click succeeds. It uses a local page so you can try it without a test account.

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

Open the printed HTML file to inspect the click. The ZIP and viewer land in `selenium-traces` under the working directory. Use `var` or `TracedDriver` to access `driver.Trace`. You can still pass the driver to code that takes `IWebDriver`.

For normal test runs, `using var driver = new ChromeDriver().WithTracing();` uses the defaults below. Disposal or `Quit()` stops capture. You can set options for all drivers with `SeleniumTrace.Configure(o => ...)` before creating the first driver.

### Trace only a piece of the code

Set `AutoStart = false`, then start and stop the recording around the part you want to see:

```csharp
using var driver = new ChromeDriver().WithTracing(o =>
{
    o.AutoStart = false;          // nothing is recorded until Start()
    o.Mode = TraceMode.On;        // keep every piece, not only failed ones
});

SignIn(driver);                   // not in the trace

driver.Trace.Start("checkout");
Checkout(driver);
driver.Trace.Stop();              // saves ShopTests.BuysTea.checkout.trace.zip

using (driver.Trace.Record("cancel order"))   // the same, and also stops when the code throws
    CancelOrder(driver);
```

- Every piece is its own trace. The name is optional; it's added to the file name and shown in the viewer.
- The first action of a piece also gets a "before" snapshot, so you see the page the piece started on. Console messages and requests from before the piece are left out.
- **`Mode` still applies.** With the default `RetainOnFailure`, a piece is kept when its test fails, even if the failure comes after `Stop()`. That takes a [test framework package](#test-frameworks). Without one, only a failed Selenium action inside the piece keeps it. With `Off`, `Start()` and `Stop()` do nothing.
- A piece that isn't stopped ends with its test, or when the driver is quit.
- `Start()` throws when the driver is already recording. To leave a part out of a normal recording, call `Stop()` before it and `Start()` after it. That gives two traces.
- If your variable is an `IWebDriver`, use `((TracedDriver)driver).Trace`.

#### Select recordings, name steps and bookmark the page

For a long test, put the boundary around the part you want to inspect. This example starts after sign-in and stops as soon as the checkout block ends, even if an assertion fails.

```csharp
using var driver = new ChromeDriver().WithTracing(o =>
{
    o.AutoStart = false;
    o.Mode = TraceMode.On;
    o.ExportHtml = true;
});

SignIn(driver);
using (driver.Trace.Record("checkout", TraceDetail.Full))
{
    using (driver.Trace.Step("Review cart"))
    {
        AddToCart(driver);
        driver.Trace.Bookmark("Before payment");
    }
    using (driver.Trace.Step("Pay"))
        SubmitPayment(driver);
}
SignOut(driver);
```

- `Step` groups the actions and WebDriver calls in a block. Steps can nest. `Bookmark` captures the current page with the enabled DOM and screenshot settings. Both do nothing while recording is off.
- In the viewer, use **Jump to step or bookmark** or filter by name. When comparing runs, open **Steps** for the same controls. Use the same recording name across runs to find matching checkouts.
- `Start("checkout", TraceDetail.Full)` also works with `Stop()`. A detail override ends with that recording. The next one uses the driver's default again. `SELENIUM_TRACE_DETAIL` overrides both.

To select recordings on a CI run without editing the test, set these variables before creating the driver.

```powershell
$env:SELENIUM_TRACE_RECORDINGS = "checkout,cancel order"
$env:SELENIUM_TRACE_MODE = "on"
dotnet test
```

The filter matches whole recording names, ignoring case and surrounding spaces. A nonempty filter disables automatic recording and skips unnamed or unlisted `Start` and `Record` calls. All the test code still runs. If the test has no matching blocks it produces no trace. Clear the variable to restore normal recording. In code, use `o.RecordingNames.Add("checkout")`.

Try [the four-run C# sample](samples/DemoShop.Compare/Program.cs) with `dotnet run --project samples/DemoShop.Compare`. Open the printed comparison HTML and jump to **Before payment** to see how a price change affected the total.

### Record now, look later

Recording and viewing are separate. Let a run save its traces, for example overnight, and look at them whenever you like. The site and the browser driver aren't needed any more.

**1. Record.** Give the run a name and a folder:

```powershell
$env:SELENIUM_TRACE_RUN_ID = "nightly-$(Get-Date -Format yyyy-MM-dd)"
$env:SELENIUM_TRACE_DIR    = "D:\traces\{RunId}\{Browser}"
dotnet test
```

**2. Look.** Open the whole folder, from a console app or from a test you start by hand:

```csharp
TraceViewer.Open(@"D:\traces");
```

Your browser lists the runs, with failed tests first. Filter by status, search by test ID, name or error, and click a test to open its trace. **Refresh** picks up tests that finished since. To add traces from elsewhere, such as ones downloaded from a CI run, drop the `.trace.zip` files on the page or use **Add traces…**; they're copied to a temporary folder until you stop it. `TraceViewer.Open()` without a folder starts with an empty page. The page is served on your computer only, until you press Ctrl+C or stop the test.

By default only failed tests keep a trace. Every other test leaves one line in a `.tests.jsonl` file in the same folder, so the list also shows what passed. A test that isn't listed didn't use a traced browser, or its process was killed. Set `RecordResults = false` to leave the lines out.

#### IDs

| ID | Identifies | Set it with | If you don't |
|---|---|---|---|
| **Run ID** | everything recorded in one run | `SELENIUM_TRACE_RUN_ID` or `o.RunId` | one is generated for each process |
| **Test ID** | a test, by a name of your own: a test case number, a parameter | `o.TestId` or `driver.Trace.SetTestId(...)` | the test's name is all there is |
| **Trace ID** | one trace | always generated | |

```csharp
using var driver = new ChromeDriver().WithTracing(o => o.TestId = "TC-1042");
driver.Trace.SetTestId(orderNumber);   // or later, once you know it
```

- The test ID is shown next to the test's name and starts the file name: `TC-1042.ShopTests.BuysTea.trace.zip`. It doesn't have to be unique: running the same ID twice gives two traces.
- On a driver shared by several tests, `SetTestId` applies to the current test only.
- **Set the run ID yourself when a run has several test projects.** Each is its own process and would generate its own.
- Known secrets are masked in test IDs, as in test names. Run IDs are kept as you wrote them.

### Compare runs

See what changed between runs of the same test or script: passing and failing ones, before and after a change, staging and production, or Chrome and Firefox. Compare two, or up to 20 at once.

![Four runs of a test: an overview on the left marks the steps where each run differs from the baseline. Two of the runs are side by side with the changed prices outlined, and their differences listed below](docs/images/trace-compare.png)

**From the list:** in `TraceViewer.Open(folder)`, point at a test and click **Compare…**. Its other traces are offered, those that passed first. Click one to compare with it, or tick several. Search to pick any other trace, or add files.

**From code:**

```csharp
TraceViewer.Compare("monday/BuysTea.trace.zip", "tuesday/BuysTea.trace.zip");            // opens in your browser
TraceViewer.ExportComparison("monday/BuysTea.trace.zip", "tuesday/BuysTea.trace.zip");   // writes tuesday/BuysTea.compare.html
TraceViewer.Compare(Directory.GetFiles("nightly", "*BuysTea.trace.zip", SearchOption.AllDirectories));   // up to 20 runs
```

The first trace is **A**, the baseline; the other is **B**. A test that passes leaves no trace by default, so keep one to compare with: `Mode = TraceMode.On`, or `SELENIUM_TRACE_MODE=on` for a single run.

- **With more than two runs,** the bar at the top shows how many steps of each differ from the baseline. **All runs** has a line for every step and a column for every run: click a mark to open that run at that step. The step stays open when you switch runs, also with <kbd>Shift</kbd>+<kbd>←</kbd>/<kbd>→</kbd>. Any run can be the baseline.
- **Steps** are matched up, also when one run has steps the other doesn't. Marks show where they differ: `failed`, `step`, `result` (what a command returned), `network`, `console`, `DOM` and `UI` (the screenshot). A gray mark is a difference that was already there at an earlier step.
- The page opens on the first difference. <kbd>←</kbd>/<kbd>→</kbd> go to the previous and next one, <kbd>↑</kbd>/<kbd>↓</kbd> step by step.
- **Snapshots** show both pages with the elements that differ outlined, and scroll together. <kbd>1</kbd> and <kbd>2</kbd> show only A or B, larger, and <kbd>3</kbd> both. **Pixel difference** marks what changed in the screenshots.
- **Network** pairs up the requests: status, sent data, headers, and what's only in one run. Bodies are only recorded for stylesheets, images and fonts; for others the response size is compared.

What differs in every run isn't reported: the address (such as a free port), how often a wait polled or tried a click again, GUIDs, ULIDs and timestamps, anti-forgery tokens, class names generated by Angular or Vue, analytics, and small timing differences. Analytics and the scripts of other sites are still listed under Network. Other values that change by themselves, such as an order number or a date on the page, do show up. So does a page that was captured a moment earlier in one run; “gone at step 5” then says that the difference went away by itself. A difference between two passing runs too is a hint that it isn't what broke the third.

### Settings

Set the defaults with `SeleniumTrace.Configure(...)`. Override them for one driver with `.WithTracing(o => ...)`. Environment variables override both, so CI can change behaviour without code changes.

| Option | Default | Environment variable |
|---|---|---|
| `Mode`: `Off`, `On`, `RetainOnFailure` | `RetainOnFailure` | `SELENIUM_TRACE_MODE` = `off` / `on` / `retain-on-failure` |
| `AutoStart` (`false`: [record only between `Start()` and `Stop()`](#trace-only-a-piece-of-the-code)) | `true` | |
| `RecordingNames` | empty (all) | `SELENIUM_TRACE_RECORDINGS` = comma-separated names |
| `DiagnosticLog` | none | `SELENIUM_TRACE_DIAGNOSTICS` = `on` (standard error) / `off` |
| `Detail`: `Light`, `Full` | `Light` | `SELENIUM_TRACE_DETAIL` = `light` / `full` |
| `SaveTo(path)` | `selenium-traces` | `SELENIUM_TRACE_DIR` |
| `ExportHtml` | `false` | |
| `TestName`, `ClassName` | from the calling test method | |
| `RunId`, `TestId` (see [IDs](#ids)) | generated, none | `SELENIUM_TRACE_RUN_ID` for `RunId` |
| `RecordResults` (one line for each test that keeps no trace) | `true` | |
| `CaptureScreenshots`, `CaptureDomSnapshots`, `CaptureConsole`, `CaptureNetwork` | `true` | |
| `PrintLocation` (print the saved path) | `true` | |
| `SourceRoot` (source paths are stored relative to it) | the nearest folder with `.git`, a `.sln` or a `.slnx` | |
| `KeepFullSourcePaths` | `false` | |
| `IncludeMachineName` | `false` | |
| `RedactSecrets` (see [Secrets](#secrets)) | `true` | |
| `SensitiveElements` (CSS selectors) | `input[type=password]` | |
| `SensitiveHeaders` | `Authorization`, `Cookie`, `Set-Cookie`, API key and CSRF headers | |
| `Redact("value", ...)`: known values to mask in trace text | none | |

- **`Light`** takes one DOM snapshot and one screenshot after each action that can change the page, or at the failure. Element lookups capture nothing unless they fail.
- **`Full`** captures before, during ("Action") and after every action.
- **When is a test "failed"?** If something reports the outcome, that decides: a [test framework package](#test-frameworks), or a call to `driver.Trace.SetTestResult(TestOutcome.Failed, message)`. Without that, a test counts as failed when a Selenium action failed and wasn't retried successfully. Repeated lookups while a `WebDriverWait` polls therefore don't count.

- **No local paths by default.** Source files and stack traces are stored relative to `SourceRoot`, as in `tests/Shop/LoginTests.cs`. A file outside it keeps only its name. The machine name is left out unless `IncludeMachineName` is set.

#### Diagnose missing captures

Set `o.DiagnosticLog = Console.Error.WriteLine` or `SELENIUM_TRACE_DIAGNOSTICS=on`. The log explains disabled captures, Light detail, filtered recordings, open dialogs, the network fallback and failed snapshots. Look for the action ID, such as `call-0007`, or the trace ID for recording-wide messages. Diagnostics omit page text, URLs, input values and exception messages. The callback runs synchronously. Keep it short and avoid calling the driver from it.

### Secrets

`RedactSecrets` is on by default. Traces get attached to CI runs and shared, so by default:

- **Password fields are masked in DOM snapshots.** The same applies to any element matching `SensitiveElements`. A non-input element there keeps its tag, but its content is replaced.
- **Text typed into those fields is masked** in actions and the WebDriver log, including through `ActiveElement()`. The tracer hides raw `Actions` payloads and treats keyboard sequences as sensitive because focus can move during a sequence.
- For runs of **four or more characters**, the tracer also looks for those values in saved text, including request bodies, console messages, DOM text and assertion messages.
- **`SensitiveHeaders` and cookie values are masked.** Cookie names are kept.

```csharp
SeleniumTrace.Configure(o =>
{
    o.SensitiveElements.Add("#card-number");   // more elements to mask
    o.SensitiveElements.Add("[data-sensitive]");
    o.Redact(apiKey, testUserPassword);        // known values to scrub from saved text
    // o.RedactSecrets = false;                // keep everything as captured
});
```

- `Redact()` applies even with `RedactSecrets = false`. It covers matching text in JSON values, captured CSS and SVG, and test and class names used for filenames and path tokens. Include prefilled secrets and values sent in short chunks explicitly. Transformed, split or encoded data can escape matching.
- **Screenshots and opaque binary assets remain unchanged.** Use synthetic accounts, set `CaptureScreenshots = false` where needed and review saved artifacts before sharing. Trace data in memory and temporary files can contain raw values until finalization. A crash or failed save may leave temporary files behind.
- Keep CI artifacts private. See [SECURITY.md](SECURITY.md) for private reporting guidance.

### Where traces are saved

```csharp
o.SaveTo(@"D:\artifacts\traces");                         // a folder
o.SaveTo("TestResults/traces/{Date}/{ClassName}");        // a template
o.SaveTo(info => info.Failed ? "traces/failed" : "traces/passed");   // a function
o.UseStorage(new MyStorage());                            // anything else: implement ITraceStorage
```

- Template tokens: `{TestName}`, `{ClassName}`, `{TestId}`, `{Outcome}`, `{Date}`, `{Time}`, `{RunId}`, `{TraceId}` and `{Browser}`.
- `{Date}` and `{Time}` are when that trace started, so a run that passes midnight is split over two dates. Use `{RunId}` to keep a run together.
- Relative paths resolve against the test's working directory.
- Existing files are never overwritten: `-2`, `-3`, … is appended instead.
- A trace appears in the folder once it's complete, so you can open traces while the run goes on.
- `driver.Trace.Result` tells you where the trace went.
- A failure while saving never fails the test. It's printed, and `driver.Trace.SaveError` is set.

`ITraceStorage` is the extension point for other destinations. A storage account (Azure Blob) package is planned.

### Opening a trace

- With `ExportHtml = true`, open the `.html` file. The viewer embeds captured resources and leaves unavailable assets blank. This can affect layout on pages with missing images, styles or fonts.
- To look through a folder of traces, or open a ZIP, use [`TraceViewer.Open("path")`](#record-now-look-later).
- To see what differs between two traces, use [`TraceViewer.Compare(a, b)`](#compare-runs).
- Convert a saved trace to HTML later with `TraceViewer.ExportHtml("path/to/X.trace.zip")`. Use trusted traces only. ZIP import accepts schema 1.0 to 1.2 and limits uncompressed data to 128 MiB for `trace.json`, 64 MiB per other entry and 512 MiB total.

### Compatibility

The core package targets **.NET Standard 2.0, .NET Framework 4.8 and .NET 10**. Shared automation libraries targeting `netstandard2.0` can reference `TraceViewer.Selenium` directly and call `WithTracing()` on an `IWebDriver`. Install the NUnit 4, MSTest 4 or xUnit v3 adapter in the test project that runs the browser. The adapters target `net48` and `net10.0`.

Requires **Selenium.WebDriver 4.44 or later in the 4.x series**. 4.44 renamed Selenium's assemblies, so a library built against an earlier 4.x doesn't load with it, and the other way round.

No driver options are needed. On Chrome/Edge the network is captured over the browser's DevTools connection. Some remote setups block that connection, such as some cloud grids or a chromedriver in a container. There, turn on Chrome's performance log with standard Selenium, and the trace reads the network from it instead:

```csharp
options.SetLoggingPreference("performance", LogLevel.All);   // only where DevTools can't be reached
```

`WithTracing()` returns a `TracedDriver`. It is an `IWebDriver` and also implements:
- `IJavaScriptExecutor`, `ITakesScreenshot`
- `IActionExecutor`: the `Actions` class works, and `Perform()` is traced as one action
- `IWrapsDriver`, `IHasCapabilities`, `IHasSessionId`, `IAllowsFileDetection`, `IDevTools`, `ISupportsPrint`

`WebDriverWait` and `SelectElement` work as usual. If your code needs the concrete driver (`ChromeDriver`), use `((IWrapsDriver)driver).WrappedDriver`.

### Test frameworks

Install the package for your test framework in the test project. Run only the matching command.

```bash
dotnet add package TraceViewer.Selenium.NUnit --prerelease    # NUnit 4
dotnet add package TraceViewer.Selenium.MSTest --prerelease   # MSTest 4
dotnet add package TraceViewer.Selenium.Xunit --prerelease    # xUnit v3
```

When it's installed, every traced driver:
- is named after the test that uses it,
- gets the test's real outcome, so a failed `Assert` keeps the trace even when no Selenium action failed,
- attaches the saved viewer or ZIP to the result. xUnit v3 receives the file bytes for local files. Attachment display depends on the runner.

With `RetainOnFailure`, disposing inside the test body closes the browser immediately. When the result is still unknown, the adapter finalizes the trace at test completion. `driver.Trace.Stop()` can return `null` while waiting. Use `TraceMode.On` for an immediate export, or call `SetTestResult` before stopping if your code already knows the outcome.

A driver shared by several tests, such as one created in `[OneTimeSetUp]` or an xUnit class fixture, gets **one trace per test**, each with that test's outcome. Actions run before the first test, such as signing in during fixture setup, go into the first test's trace. `driver.Trace.SavedTraces` lists all of them.

The package hooks in by adding one small source file to the test project: an NUnit `ITestAction`, an MSTest `[GlobalTestInitialize]`/`[GlobalTestCleanup]` class, or an xUnit `BeforeAfterTestAttribute`. To register the hook yourself, set `<SeleniumTraceAutoRegister>false</SeleniumTraceAutoRegister>` in the project file and apply `SeleniumTraceViewer.NUnit.SeleniumTrace` (or the MSTest/xUnit equivalent) where you want it.

Base classes are optional. They create and quit the driver for you: `NUnitTraceTestBase`, `MSTestTraceTestBase` and `XUnitTraceFixture`. Other frameworks can implement `SeleniumTraceViewer.Frameworks.ITestFrameworkAdapter` and call `TestFrameworks.Use(...)`.

### Alerts, confirms and prompts

Dialogs stay open until your test answers them. The browser can't be captured while one is open, so that step has no snapshot of its own. The viewer shows the last captured page with the dialog's text on top. Accepting, dismissing and typing are steps too. Text typed into a prompt is masked, because nothing tells whether it's a secret.

One gap remains: a dialog that opens by itself, for example after a request, can open in the few milliseconds between the tracer's check and its snapshot. The browser then closes it. To rule that out, tell the browser to leave dialogs alone when you create it:

```csharp
var options = new ChromeOptions { UnhandledPromptBehavior = UnhandledPromptBehavior.Ignore };
```

With this setting, a dialog your test forgets also stays open, and every later command fails until it's answered.

### Performance

Historical measurements on the Demo Shop in Chrome before the .NET 10 and redaction changes (see [docs/performance.md](docs/performance.md)):

| Setting | Extra time per page-changing action |
|---|---|
| `Mode = Off` | under 1 ms |
| `Light` (default) | about 57 ms, about 90% of it the screenshot |
| `Light`, `CaptureScreenshots = false` | about 7 ms |
| `Full` | about 145–170 ms |

The figures exclude the new final redaction pass over saved text resources.

## Samples and tested configurations

[`samples/`](samples) has tests against a public practice site, and one small offline web shop with the same tests written for each test framework:

| Project | Shows |
|---|---|
| [`TheInternet.NUnit`](samples/TheInternet.NUnit/TheInternetTests.cs) | Plain Selenium tests against [the-internet.herokuapp.com](https://the-internet.herokuapp.com): login, dynamic loading, a dropdown and checkboxes. Needs internet access. |
| [`DemoShop`](samples/DemoShop) | The shop (an in-process web server with an embedded site and a JSON API), browser setup for Chrome, Edge and Firefox, and page objects. |
| [`DemoShop.Compare`](samples/DemoShop.Compare/Program.cs) | A console app that records just checkout in four Chrome runs, bookmarks the price and exports the comparison. |
| [`DemoShop.NUnit`](samples/DemoShop.NUnit/ShopTests.cs) | Plain `[SetUp]`/`[TearDown]` with `TraceViewer.Selenium.NUnit`, one `[TestFixture]` per browser, and a fixture that shares one signed-in browser between tests. |
| [`DemoShop.MSTest`](samples/DemoShop.MSTest/ShopTests.cs) | `MSTestTraceTestBase`, one `[TestClass]` per browser, and a shared browser per class. |
| [`DemoShop.Xunit`](samples/DemoShop.Xunit/ShopTests.cs) | xUnit v3: a driver per test, and a class fixture that shares a signed-in browser. |

The tests cover sign-in, a failed sign-in, search with a debounced API call, a `<select>` filter (`SelectElement`), a hover menu (`Actions`), editing quantities in the cart, and placing an order. The page logs to the console and one API call returns 503, so the console and network tabs have something to show. Two tests fail on purpose and run only with `SAMPLE_INCLUDE_FAILING=1`: `DeliveryEstimate_FailsOnPurpose` waits for an element that never appears, and `CartTotal_FailsOnPurpose` fails an `Assert` after every Selenium action succeeded.

```bash
SELENIUM_TRACE_MODE=on dotnet test samples/TheInternet.NUnit   # traces in bin/.../selenium-traces/the-internet
dotnet test samples/DemoShop.NUnit                 # or DemoShop.MSTest
dotnet run --project samples/DemoShop.Xunit        # xUnit v3 test projects are executables
SAMPLE_BROWSERS=chrome SELENIUM_TRACE_MODE=on dotnet test samples/DemoShop.NUnit   # one browser, keep every trace
```

A browser that isn't installed is skipped. Selenium Manager downloads the drivers, and Chrome or Firefox if they are missing. Other switches: `SAMPLE_HEADED=1` shows the windows, and `SAMPLE_REQUIRE_BROWSERS=1` fails instead of skipping.

> **Tip for Chrome and Edge:** turn off the password manager in test profiles, as [`Browsers.cs`](samples/DemoShop/Browsers.cs) does. Otherwise, after a sign-in with a password Chrome considers leaked, its warning bubble takes the keyboard focus and later `SendKeys` text is lost.

**Tested on.** The Demo Shop suite covers normal runs and deliberate failures. Retain-on-failure keeps only the two expected failures per browser.

| | NUnit 4.6 | MSTest 4.5 | xUnit v3 4.0 |
|---|---|---|---|
| Chrome 159 | ✅ | ✅ | ✅ |
| Edge 159 | ✅ | ✅ | ✅ |
| Firefox 162 | ✅ | ✅ | ✅ |

This was run on Windows 11 with Selenium 4.55. CI exercises the library on Selenium 4.44 and 4.55. The [Compatibility workflow](.github/workflows/compatibility.yml) repeats the run on Ubuntu and Windows on pull requests, pushes to `main`, release tags and a weekly schedule, and uploads the recorded traces.

## What the viewer shows

The layout follows Playwright's trace viewer: a timeline across the top, the list of actions on the left, the selected action's snapshot in the middle (**Action**, **Before** and **After** tabs), and the details below. It has a light and a dark theme: it follows the system setting, and the ◐ button switches it. Drag the borders between the panels to resize them.

- **Actions** and **Metadata:** the action list shows each step with its locator and duration, and failed steps in red. Metadata has the test, browser, platform and trace summary.
- **Errors:** failed steps and the test's own error message. A call that failed and was retried until it passed (a wait polling for an element) isn't listed. A failed trace opens on this tab.
- **Timeline:** a film strip of screenshots with lanes for actions, WebDriver commands, network requests and console messages. Hover to preview a moment, click or drag to scrub, and press play to replay the run.
- **Interactive DOM snapshots:** each snapshot is rendered as a real page in a sandboxed frame, so you can scroll, hover and select text.
  - Form values, checkboxes, selected options, scroll positions, open dialogs and shadow DOM are restored.
  - The action's target element is highlighted, and clicks are marked with a red dot.
  - Scripts never run and links don't navigate.
- **Locator picker:** click **⌖**, then an element in the snapshot. You get a suggested Selenium locator (`By.Id`, `By.Name`, `By.LinkText` or `By.CssSelector`) and the number of matches.
- **Screenshot** and **DOM tree** views. The DOM tree can be searched by text, tag, id, class or `data-testid`.
- **WebDriver log:** every command sent to the driver (`findElement`, `clickElement`, `getElementText`, …) with its parameters, result, duration and errors.
  - The tracer's own commands (DOM capture, for example) are tagged `trace` and hidden by default.
  - Commands the test sends outside traced actions, such as reading `.Text` or `.Title`, appear in the action list.
- **Network:** a table of requests per action or for the whole test (name, method, status, type, duration, size). Click a row for the URL, timing breakdown and headers. Response bodies for stylesheets, images and fonts are saved so snapshots render offline.
- **Console:** messages and errors from the page.
- **Source:** the test file, line and method each action came from.

Keyboard:
- <kbd>←</kbd>/<kbd>→</kbd> step one snapshot, and <kbd>↑</kbd>/<kbd>↓</kbd> step one action.
- <kbd>Space</kbd> plays or pauses.
- <kbd>Home</kbd>/<kbd>End</kbd> jump to the start or end.

To deep-link to an action, add its ID to the URL: `trace.html#call-0007`, or `trace.html#call-0007/before` for a specific phase (`before`, `action` or `after`).

## Trace file

`X.trace.zip` contains, at its root:
- `trace.json`: the trace, with `schemaVersion` set.
- `metadata.json`: a summary: IDs, test, browser, times, outcome, error and counts.
- `resources/`: screenshots and captured response bodies.

Each line of a `.tests.jsonl` file is the `metadata.json` of a test whose trace wasn't kept.

Before schema 1.2, `runId` was different for every trace; that's now `traceId`.

## How it works

| Piece | What it does |
|---|---|
| `TracedDriver`, `TracedElement`, `TracedNavigation`, `TracedTargetLocator` | Wrap Selenium objects. Navigation, find, click, type, clear, submit, `Actions`, frame/window switches and scripts become **actions** with timing, errors and the test's source location. |
| `DomSnapshotCollector` | Injected script that serializes the DOM, including live state, into nested arrays. Stylesheets are inlined, URLs made absolute and scripts dropped. |
| `CommandLogExecutor` | Wraps the driver's command executor so **every** WebDriver command is logged, including ones the wrappers don't model. |
| `NetworkCollector`, `CdpConnection` | Opens its own DevTools websocket to Chrome/Edge (from `debuggerAddress`, or a Grid's `se:cdp`), attaches to every tab, and records `Network.*` events and stylesheet/image/font bodies. Selenium's version-pinned DevTools classes aren't used, so a browser newer than your Selenium release works too. If no connection can be made, the Chromium `performance` log is read instead, when the options enabled it. |
| `ConsoleCollector` | Hooks `console.*`, `error` and `unhandledrejection` in the page. On Chrome/Edge it is registered to run before page scripts. |
| `TraceSession` | Decides whether to keep the trace, writes the `.trace.zip` (and `.html`), and hands it to `ITraceStorage`. |

## Repository layout

```
src/SeleniumTraceViewer             the package: tracing, trace file, HTML viewer (Export/Viewer/*)
src/SeleniumTraceViewer.NUnit       TraceViewer.Selenium.NUnit (also .MSTest, .Xunit): test framework integration
benchmarks/                         overhead measurements (docs/performance.md)
tests/SeleniumTraceViewer.Tests     unit tests, offline browser tests (Pages/), live demo test
tests/PackageSmoke                  clean installs, README, viewer, outcomes and attachments
samples/TheInternet.NUnit           tests against the-internet.herokuapp.com
samples/DemoShop*                   Demo Shop sample app and its NUnit / MSTest / xUnit tests
samples/traces/                     pre-recorded traces of the samples
.github/workflows/                  CI (build, tests on Selenium 4.44 and newest, pack) and browser × framework compatibility
docs/performance.md                 measured overhead per setting
```

## Building and testing

Requires the .NET 10 SDK and Chrome. On Windows the tests also run on .NET Framework 4.8. Selenium Manager (part of Selenium) fetches the matching driver.

```bash
dotnet test tests/SeleniumTraceViewer.Tests --filter "Category=Unit|Category=Offline"   # offline after package and driver restore
dotnet test tests/SeleniumTraceViewer.Tests -f net48 --filter "Category!=Live"   # one target only
dotnet test tests/SeleniumTraceViewer.Tests --filter "Category=Live"   # seleniumbase.io + google.com
dotnet test tests/SeleniumTraceViewer.Tests -p:SeleniumVersion=4.55.0 --filter "Category!=Live"
for p in SeleniumTraceViewer SeleniumTraceViewer.NUnit SeleniumTraceViewer.MSTest SeleniumTraceViewer.Xunit; do dotnet pack src/$p -c Release -o out; done   # the four .nupkg files
pwsh -NoProfile -File tests/PackageSmoke/Test-Packages.ps1 -Feed out   # use a clean output folder
dotnet run -c Release --project benchmarks/SeleniumTraceViewer.Benchmarks   # overhead measurements
```

### Feedback

For feedback, [open an issue](https://github.com/mdul/Selenium-trace-viewer/issues) with a minimal synthetic example. See [Contributing](CONTRIBUTING.md) and [Changelog](CHANGELOG.md).

## Limitations

- **Selenium 4 only.**
- **Chrome/Edge only for network capture and response bodies.** They come from the browser's DevTools connection. Firefox and other browsers still get actions, snapshots, screenshots, console messages and the WebDriver log.
- **Requests a new tab makes in its first moments can be missed.** Each tab is attached as soon as the browser announces it. Requests sent before that, such as the first load of a window opened by a click, may not appear.
- **The command log relies on Selenium internals.** It swaps a private field on `WebDriver`, because Selenium 4 has no public hook. If that field changes, tracing continues without the command log. Enable [diagnostics](#diagnose-missing-captures) to see when this happens.
- **Traces contain what the page contained,** apart from what [redaction](#secrets) removes. Treat them like test logs: secrets that aren't typed into a sensitive field or passed to `Redact()` stay in, and screenshots are never altered.
- **No continuous video.** The film strip and playback are built from the screenshots, so nothing that happens between actions is captured.
- **Every snapshot stores the full DOM,** with no deduplication between snapshots. `Full` traces of long tests on heavy pages are large.
- **Some page content renders only partially:**
  - Iframes are rendered only when their `src` is a `data:` URL; other iframes appear as grey boxes.
  - Canvas content is not captured.
  - Custom elements are not upgraded, because no scripts run in the snapshot.
- **Source locations need a PDB.** The file and line of each action come from the stack trace, so the test assembly's `.pdb` must sit next to it (the default for Debug and Release builds). Without it, only the method name is recorded.
- **Console messages logged during page load are Chrome/Edge only.** There the hook is registered to run before page scripts. Other browsers get the hook at the start of each action, so messages logged while a page loads, before the next action, are missed.

## License

Apache-2.0, see [LICENSE](LICENSE).

The DOM serializer (`DomSnapshotCollector`) and the snapshot rendering/state restoration in `viewer.js` are adapted from [Playwright](https://github.com/microsoft/playwright)'s trace viewer (`snapshotterInjected.ts`, `snapshotRenderer.ts`), © Microsoft Corporation, licensed under Apache-2.0. See [NOTICE](NOTICE).
