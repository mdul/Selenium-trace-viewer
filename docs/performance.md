# What tracing costs

These historical measurements predate the current JSON and resource redaction passes. Rerun the benchmark on the release build before using these figures for capacity planning.

Measured with [`benchmarks/SeleniumTraceViewer.Benchmarks`](../benchmarks/SeleniumTraceViewer.Benchmarks/Program.cs) on the Demo Shop sample, with headless Chrome 159, Selenium 4.55 and .NET 8 on Windows 11 (measured before the move to .NET 10) (32 cores). Each configuration ran 5 times after a warm-up, interleaved with the others. The tables show medians. Run it yourself:

```bash
dotnet run -c Release --project benchmarks/SeleniumTraceViewer.Benchmarks -- 5
```

## Summary

- **Light (the default): about 57 ms per action that changes the page,** and far less for lookups and reads. Almost all of it is the screenshot. Without screenshots, Light costs about 7 ms per action.
- **Full: about 145–170 ms per action.** Full takes three snapshots and three screenshots per action.
- **Mode Off: no measurable cost** (0.1–0.7 ms per action, within noise).
- **Redaction: no measurable cost.** It adds one small script call per `SendKeys`.
- **Saving:** writing a trace adds 30–180 ms when the driver quits. Add about 150 ms for the HTML viewer.
- **A real test slows down less than "per action × actions" suggests.** Tests spend much of their time waiting. The checkout test below takes 1.5 times as long with Light, and the typing loop 6 times as long.

## Typing: 20 rounds of find, clear and type, no waits (63 traced actions)

This isolates the cost per action.

| Configuration | Test time | Overhead per action | Quit (incl. save) | Trace zip | HTML | trace.json, uncompressed |
|---|---:|---:|---:|---:|---:|---:|
| No tracing (plain driver) | 692 ms | – | 54 ms | – | – | – |
| Mode Off | 700 ms | +0.1 ms | 53 ms | – | – | – |
| Light, passing test (default: nothing saved) | 4269 ms | +56.8 ms | 124 ms | – | – | – |
| Light, saved | 4275 ms | +56.9 ms | 158 ms | 656 KB | – | 423 KB |
| Light, saved, RedactSecrets off | 4244 ms | +56.4 ms | 158 ms | 656 KB | – | 418 KB |
| Light, saved, no screenshots | 1157 ms | +7.4 ms | 92 ms | 22 KB | – | 392 KB |
| Full, saved | 11424 ms | +170.3 ms | 234 ms | 2.2 MB | – | 1.1 MB |
| Full, saved, with HTML viewer | 11376 ms | +169.6 ms | 390 ms | 2.2 MB | 4.0 MB | 1.1 MB |

## Checkout: sign in, add two products, change a quantity, place the order (40 traced actions)

This is a realistic test. Much of its time goes to `WebDriverWait` polling in 250 ms steps, which hides some of the tracing cost. It also makes per-action numbers less precise: they vary by a few ms between runs.

| Configuration | Test time | Overhead per action | Quit (incl. save) | Trace zip | HTML | trace.json, uncompressed |
|---|---:|---:|---:|---:|---:|---:|
| No tracing (plain driver) | 1799 ms | – | 59 ms | – | – | – |
| Mode Off | 1828 ms | +0.7 ms | 56 ms | – | – | – |
| Light, passing test (default: nothing saved) | 2666 ms | +21.7 ms | 94 ms | – | – | – |
| Light, saved | 2642 ms | +21.1 ms | 118 ms | 239 KB | – | 238 KB |
| Light, saved, RedactSecrets off | 2574 ms | +19.4 ms | 117 ms | 239 KB | – | 231 KB |
| Light, saved, no screenshots | 2103 ms | +7.6 ms | 85 ms | 24 KB | – | 234 KB |
| Full, saved | 7503 ms | +142.6 ms | 186 ms | 2.1 MB | – | 833 KB |
| Full, saved, with HTML viewer | 7630 ms | +145.8 ms | 330 ms | 2.1 MB | 3.6 MB | 833 KB |

## Where the time goes

From the WebDriver log of a Light trace, per page-changing action:

| Step | Time |
|---|---:|
| Screenshot (WebDriver PNG) | about 45–75 ms |
| DOM snapshot | about 5 ms |
| Console messages (one script) | about 2 ms |
| Element position for the click marker | about 3 ms (clicks only) |
| Network log | under 1 ms |

Notes:
- **JPEG screenshots aren't worth it.** JPEG through Chromium DevTools was tried as a faster alternative. It saved only a few ms per screenshot, because the browser producing the frame dominates, not the encoding. For typical test pages (flat colours and text) the files were bigger than PNG and the text less sharp.
- **Memory doesn't grow with test length.** DOM snapshots are written to disk as they're captured. When the trace is saved, they're copied into it one at a time, so memory use stays flat. The last column shows how much DOM data that is for the Demo Shop, which is a small page. For larger applications it's much more.

## Choosing settings

- **The default (Light, keep failed tests' traces)** fits most suites. A passing test pays the capture cost, but nothing is written.
- **`CaptureScreenshots = false`** cuts most of the cost. The trace keeps the DOM snapshots, which the viewer renders as pages, but loses the film strip and the pixel-exact view.
- **Full** is for investigating one failure in depth, for example with `SELENIUM_TRACE_DETAIL=full` on a rerun.
- **`SELENIUM_TRACE_MODE=off`** turns tracing off for a run without changing code.
