# Contributing

Use the .NET 10 SDK, Chrome and PowerShell 7. Windows also needs .NET Framework 4.8 to run both targets. Run from a Git checkout with tags available. Selenium Manager locates the browser driver.

```powershell
dotnet test tests/SeleniumTraceViewer.Tests -c Release --filter "Category!=Live"
dotnet test tests/SeleniumTraceViewer.Tests -c Release --filter "Category!=Live" -p:SeleniumVersion=4.55.0
```

## Rehearse a package installation

Use an empty output directory. The script restores dependencies from NuGet and restricts all five package IDs to the local feed. It checks package metadata, symbols, the packaged README and HTML viewer, then runs real test projects with the adapters installed. The core consumer exports the viewer through a shared `netstandard2.0` library with NuGet framework fallback disabled. A `net8.0` host verifies that NuGet selects the .NET Standard assembly and runs it. The host can run on a newer installed runtime. Three failures per framework and runtime are deliberate. The script passes only when their traces and attachments are present and a passing test leaves no trace. Last, it installs the `selenium-trace` tool from the feed and checks that it lists all those tests and opens a trace.

```powershell
foreach ($project in 'SeleniumTraceViewer','SeleniumTraceViewer.NUnit','SeleniumTraceViewer.MSTest','SeleniumTraceViewer.Xunit','SeleniumTraceViewer.Tool') {
    dotnet pack "src/$project" -c Release -o artifacts -p:ContinuousIntegrationBuild=true
    if ($LASTEXITCODE) { throw "Pack failed for $project" }
}
pwsh -NoProfile -File tests/PackageSmoke/Test-Packages.ps1 -Feed artifacts
```

Use synthetic fixtures and include a regression test with fixes. Keep real traces, credentials, test output and driver logs out of commits and public issues. See [SECURITY.md](SECURITY.md) for sensitive reports.
