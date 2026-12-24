# Changelog

## Unreleased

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
