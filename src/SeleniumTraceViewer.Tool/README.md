# TraceViewer.Selenium.Tool

The `selenium-trace` command opens traces recorded with [TraceViewer.Selenium](https://www.nuget.org/packages/TraceViewer.Selenium): one test, a whole run, or a folder with several nights. It needs the .NET 10 SDK or later, but no browser driver, test project or internet connection.

```bash
dotnet tool install --global TraceViewer.Selenium.Tool --prerelease
selenium-trace view D:\traces
```

Your browser opens a list of the runs in that folder, with failed tests first. Filter by status, search by test ID, name or error, and click a test to open its trace. Press Ctrl+C in the terminal to stop.

| Command | |
|---|---|
| `selenium-trace view` | the traces in the current folder and its subfolders |
| `selenium-trace view <folder> <folder> ...` | several folders |
| `selenium-trace view <file.trace.zip>` | one trace |
| `--port <number>` | use this port instead of a free one |
| `--no-open` | only print the address |

The page is served on this computer only (`127.0.0.1`). Nothing is uploaded and the trace files aren't changed. Open only traces you trust, and treat them as sensitive: screenshots can contain private data.

[Recording traces and naming runs](https://github.com/mdul/Selenium-trace-viewer#record-now-look-later) · [Report a bug](https://github.com/mdul/Selenium-trace-viewer/issues)
