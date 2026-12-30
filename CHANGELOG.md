# Changelog

## 0.2.0-preview.1 - 2026-12-30

- **Selective recording.** Choose named sections with `SELENIUM_TRACE_RECORDINGS` or `TraceOptions.RecordingNames`. Set detail per section with `Record("checkout", TraceDetail.Full)` or `Start("checkout", TraceDetail.Full)`.
- **Named steps and bookmarks.** Group actions with `using (driver.Trace.Step("Review cart"))` and capture the current page with `driver.Trace.Bookmark("Before payment")`. Jump to either in the viewer or comparison. [Compare just checkout](https://mdul.github.io/Selenium-trace-viewer/#partial) in the live demo.
- **Capture diagnostics.** Set `SELENIUM_TRACE_DIAGNOSTICS=on` or provide a `TraceOptions.DiagnosticLog` callback to find out why a capture was skipped or failed.

- **Compare runs** of the same test or script, from two up to 20: `TraceViewer.Compare(a, b)` or `Compare(files)`, **Compare…** in the list of `TraceViewer.Open(folder)`, or `TraceViewer.ExportComparison(...)` for a self-contained HTML file. Two runs are shown side by side, with marks at the steps where the DOM, screenshot, network, console, results or errors differ. With more, an overview shows which steps differ in which run.
- **Add traces in the browser:** drop `.trace.zip` files on the page of `TraceViewer.Open(folder)`, or on the empty one of `TraceViewer.Open()`.
- Keys such as `Keys.Enter` have a name in the viewer: `"tea[Enter]"` instead of an empty box.
- **Fixed: the arrows in the viewer's DOM tree** didn't collapse anything.
- **Fixed: info messages from the console** had no colour in the viewer when the test ran on a computer set to Turkish.

## 0.1.0-preview.3 - 2026-12-26

- **View a whole run later:** `TraceViewer.Open(folder)` lists the runs in a folder in your browser, failed tests first, and opens any trace.
- **Name runs and tests:** `RunId` (or `SELENIUM_TRACE_RUN_ID`) is shared by all traces of a run. `TestId`, or `driver.Trace.SetTestId(...)`, adds an ID of your own next to the test's name.
- **Changed: `{RunId}` in a save path is now the run's ID,** the same for all its traces. It used to be different for every trace; use `{TraceId}` for that.
- A test whose trace isn't kept leaves one line in a `.tests.jsonl` file, so you can see what passed. Turn it off with `RecordResults = false`.
- `metadata.json` also has the IDs, outcome, error and times (trace schema 1.2). Older traces still open.
- A trace appears in its folder only once it's complete.
- **Fixed: tracing closed alerts, confirms and prompts** before the test could answer them. The test got `NoAlertPresentException`, and the page got "cancel". Dialogs now stay open, also when they open while the test waits for them. On Chrome and Edge the trace's screenshots no longer go through the driver, which would close a dialog that opens meanwhile.
- Dialogs are part of the trace: the viewer shows them over the page, and accepting, dismissing and typing are steps. Text typed into a prompt is masked.
- Trace only a piece of the code: `driver.Trace.Start("name")` and `Stop()`, or `using (driver.Trace.Record("name"))`, with `AutoStart = false`. Each piece is its own trace.
- `driver.Trace.Stop()` no longer ends tracing for good: `Start()` begins another trace on the same driver.
- Link to the [live demo](https://mdul.github.io/Selenium-trace-viewer/) from the README and the package pages.

## 0.1.0-preview.2 - 2026-12-20

First version on nuget.org: `TraceViewer.Selenium` and its `.NUnit`, `.MSTest` and `.Xunit` adapters.

- Record Selenium 4 tests on .NET Framework 4.8 and .NET 10. Export a ZIP or a self-contained HTML viewer.
- Use the core package in .NET Standard 2.0 shared automation libraries.
- Integrate with NUnit 4, MSTest 4 and xUnit v3. Wait for the framework verdict when a test disposes its browser early in failure-only mode. Attach local files as binary data in xUnit.
- Preserve missing attribute values, trace stale clicks and asynchronous navigation, and track new windows and active elements.
- Mask keyboard sequences, sanitize trace text before truncation, preserve JSON structure and scrub matching text in captured CSS, SVG and test names.
- Keep missing resources offline and validate ZIP imports. Older HTML files need a new export to pick up viewer fixes.
