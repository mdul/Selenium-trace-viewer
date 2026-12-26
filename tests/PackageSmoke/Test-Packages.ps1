# Run in a separate pwsh process. Install the exact artifacts that will be pushed.
param(
    [Parameter(Mandatory)][string]$Feed,
    [string]$ExpectedVersion
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false # The consumer tests deliberately fail.
$Feed = (Resolve-Path -LiteralPath $Feed).Path
$coreId = 'TraceViewer.Selenium'
$core = @(Get-ChildItem -LiteralPath $Feed -File | Where-Object Name -Like "$coreId.[0-9]*.nupkg")
if ($core.Count -ne 1) { throw 'Expected one core package. Use an empty output folder when packing.' }
$version = $core[0].BaseName.Substring($coreId.Length + 1)
if ($PSBoundParameters.ContainsKey('ExpectedVersion') -and $version -cne $ExpectedVersion) { throw "Expected $ExpectedVersion, found $version" }

function Read-ZipText($zip, $entry) {
    $reader = [IO.StreamReader]::new($zip.GetEntry($entry).Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

# Source Link is a module record in the portable PDB. Verify the actual URL, not
# just the RepositoryUrl in the nuspec, since these can differ on a mirror.
function Test-SourceLink($entry, $commit) {
    $stream = [IO.MemoryStream]::new()
    $source = $entry.Open()
    try { $source.CopyTo($stream) } finally { $source.Dispose() }
    $stream.Position = 0
    $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($stream)
    try {
        $reader = $provider.GetMetadataReader()
        foreach ($handle in $reader.CustomDebugInformation) {
            $data = $reader.GetCustomDebugInformation($handle)
            if ($reader.GetGuid($data.Kind) -ne [guid]'cc110556-a091-4d38-9fec-25ab9a351a6a') { continue }
            $json = [Text.Encoding]::UTF8.GetString($reader.GetBlobBytes($data.Value)) | ConvertFrom-Json
            if ($json.documents.PSObject.Properties.Value -contains "https://raw.githubusercontent.com/mdul/Selenium-trace-viewer/$commit/*") { return }
        }
        throw "Missing or incorrect Source Link for $($entry.FullName)"
    } finally { $provider.Dispose() }
}

$commit = git rev-parse HEAD
if ($LASTEXITCODE) { throw 'Run this check from the checkout used to pack.' }
$packages = @(Get-ChildItem -LiteralPath $Feed -File | Where-Object Extension -In '.nupkg','.snupkg')
if ($packages.Count -ne 10) { throw 'Expected five packages and five symbol packages.' }
foreach ($suffix in @('', '.NUnit', '.MSTest', '.Xunit')) {
    $id = "$coreId$suffix"
    $packageTargets = @('net10.0', 'net48')
    if (!$suffix) { $packageTargets += 'netstandard2.0' }
    foreach ($extension in @('nupkg','snupkg')) {
        $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $Feed "$id.$version.$extension"))
        try {
            $meta = ([xml](Read-ZipText $zip "$id.nuspec")).package.metadata
            if ($meta.id -cne $id -or $meta.version -cne $version) { throw "Wrong package identity for $id" }
            if ($meta.repository.commit -ne $commit -or $meta.repository.url -ne "https://github.com/mdul/Selenium-trace-viewer.git") {
                throw "Wrong source repository or commit in $id"
            }
            $assets = if ($extension -eq 'nupkg') { 'dll','xml' } else { 'pdb' }
            foreach ($target in $packageTargets) {
                foreach ($asset in $assets) {
                    $entry = $zip.GetEntry("lib/$target/SeleniumTraceViewer$suffix.$asset")
                    if (!$entry) { throw "Missing $target $asset for $id" }
                    if ($asset -eq 'pdb') { Test-SourceLink $entry $commit }
                }
            }
            if ($extension -eq 'nupkg') {
                foreach ($file in 'README.md','LICENSE','NOTICE','icon.png') {
                    if (!$zip.GetEntry($file)) { throw "Missing $file for $id" }
                }
                $readme = Read-ZipText $zip 'README.md'
                if (!$readme.Contains("dotnet add package $id --prerelease")) { throw "Wrong install command for $id" }
                if (!$suffix) {
                    $sample = [regex]::Match($readme, '(?s)```csharp\s+(.+?)```').Groups[1].Value
                    if (!$sample) { throw 'No quick start in the core package' }
                }
                if ($suffix) {
                    # NuGet auto-imports targets named after the installed package ID.
                    foreach ($folder in 'build', 'buildTransitive') {
                        if (!$zip.GetEntry("$folder/$id.targets")) { throw "Missing $folder/$id.targets" }
                    }
                    $deps = @($meta.dependencies.group.dependency | Where-Object id -eq $coreId)
                    if ($deps.Count -ne 2 -or ($deps | Where-Object version -ne $version)) { throw "Wrong core dependency in $id" }
                }
            }
        } finally { $zip.Dispose() }
    }
}

# The selenium-trace tool: its own layout and readme, and no Selenium inside.
$toolId = "$coreId.Tool"
foreach ($extension in 'nupkg','snupkg') {
    $zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $Feed "$toolId.$version.$extension"))
    try {
        $meta = ([xml](Read-ZipText $zip "$toolId.nuspec")).package.metadata
        if ($meta.id -cne $toolId -or $meta.version -cne $version) { throw "Wrong package identity for $toolId" }
        if ($meta.repository.commit -ne $commit) { throw "Wrong source commit in $toolId" }
        if ($extension -eq 'snupkg') {
            Test-SourceLink $zip.GetEntry('tools/net10.0/any/SeleniumTraceViewer.Tool.pdb') $commit
            continue
        }
        foreach ($file in 'README.md','LICENSE','NOTICE','icon.png','tools/net10.0/any/DotnetToolSettings.xml') {
            if (!$zip.GetEntry($file)) { throw "Missing $file for $toolId" }
        }
        if (!(Read-ZipText $zip 'README.md').Contains("dotnet tool install --global $toolId --prerelease")) { throw "Wrong install command for $toolId" }
        if ($zip.Entries | Where-Object Name -Like 'Selenium.*') { throw "$toolId contains Selenium" }
    } finally { $zip.Dispose() }
}

# A fresh packages directory avoids testing a cached build of the same version.
# The more specific source mapping resolves our IDs only from this run's feed.
# On Actions the runner owns the temp directory. Windows can still have an MSBuild
# task DLL open after the last consumer exits, so defer cleanup to job teardown.
$onRunner = $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_TEMP
$workRoot = if ($onRunner) { Join-Path $env:RUNNER_TEMP 'stv-package-smoke' } else { Join-Path $PSScriptRoot 'obj' }
$work = Join-Path $workRoot ([guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $work | Out-Null
$config = Join-Path $work 'NuGet.Config'
@"
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$([Security.SecurityElement]::Escape($Feed))" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="$coreId*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath $config
$env:SmokeVersion = $version
$env:SELENIUM_TRACE_MODE = $null
$env:SELENIUM_TRACE_DETAIL = $null
$env:NUGET_PACKAGES = Join-Path $work 'packages'
$runtimeTargets = @('net10.0')
if ($IsWindows) { $runtimeTargets += 'net48' }
foreach ($framework in 'Core','NUnit','MSTest','Xunit') {
    $targets = $runtimeTargets
    $env:SmokeFramework = $framework
    $project = Join-Path $work $framework
    New-Item -ItemType Directory -Path $project | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot/Consumer.csproj.template" -Destination "$project/Consumer.csproj"
    if ($framework -eq 'Core') {
        $targets += 'net8.0'
        # All runtime hosts exercise a shared library built against netstandard2.0.
        $shared = Join-Path $work 'Shared'
        New-Item -ItemType Directory -Path $shared | Out-Null
        Copy-Item -LiteralPath "$PSScriptRoot/SharedAutomation.csproj.template" -Destination "$shared/SharedAutomation.csproj"
        Copy-Item -LiteralPath "$PSScriptRoot/SharedAutomation.cs" -Destination $shared
        # Compile and run the actual quick start, then open a fresh export of its ZIP.
        $sample + @'

#if NET8_0
var framework = (System.Runtime.Versioning.TargetFrameworkAttribute)System.Attribute.GetCustomAttribute(
    typeof(TracedDriver).Assembly, typeof(System.Runtime.Versioning.TargetFrameworkAttribute))!;
if (framework.FrameworkName != ".NETStandard,Version=v2.0")
    throw new System.Exception("Unexpected core assembly: " + framework.FrameworkName);
#endif
var html = SharedAutomation.ExportViewer(trace);
driver.Navigate().GoToUrl(new System.Uri(html).AbsoluteUri);
var wait = new OpenQA.Selenium.Support.UI.WebDriverWait(driver, System.TimeSpan.FromSeconds(10));
wait.Until(d => ((IJavaScriptExecutor)d).ExecuteScript(
    "return document.getElementById('snapshot-frame').contentDocument?.getElementById('try')?.textContent === 'Try it'") is true);
'@ | Set-Content -LiteralPath "$project/Program.cs"
    } else {
        Copy-Item -LiteralPath "$PSScriptRoot/Lifecycle.cs" -Destination $project
    }
    dotnet restore $project --configfile $config --disable-build-servers
    if ($LASTEXITCODE) { throw "Restore failed for $framework" }
    foreach ($target in $targets) {
        $results = Join-Path $project "obj/results/$target"
        $env:SELENIUM_TRACE_DIR = Join-Path $results 'traces'
        New-Item -ItemType Directory -Path $results | Out-Null
        $log = Join-Path $results 'runner.log'
        $report = Join-Path $results 'report'
        try {
            if ($framework -eq 'Core') {
                dotnet run --project $project --no-restore --disable-build-servers -c Release -f $target *> $log
                if ($LASTEXITCODE) { throw "Quick start failed on $target" }
                Write-Output "Verified core $target quick start and netstandard2.0 shared library export for $version."
                continue
            }
            if ($framework -eq 'Xunit') {
                dotnet run --project $project --no-restore --disable-build-servers -c Release -f $target -- -noColor -result-xml "$report.xml" *> $log
                $cases = ([xml](Get-Content -Raw -LiteralPath "$report.xml")).SelectNodes('//test')
                $failed = @($cases | Where-Object result -eq 'Fail')
                $passed = @($cases | Where-Object result -eq 'Pass')
            } else {
                dotnet test $project --no-restore --disable-build-servers -c Release -f $target --logger 'trx;LogFileName=report.trx' --results-directory $results *> $log
                $cases = ([xml](Get-Content -Raw -LiteralPath "$report.trx")).TestRun.Results.UnitTestResult
                $failed = @($cases | Where-Object outcome -eq 'Failed')
                $passed = @($cases | Where-Object outcome -eq 'Passed')
            }
            $files = @(Get-ChildItem -LiteralPath $env:SELENIUM_TRACE_DIR -Filter '*.trace.zip')
            if ($failed.Count -ne 3 -or $passed.Count -ne 1 -or $files.Count -ne 3) { throw "Unexpected results for $framework $target" }
            foreach ($name in 'ThrowInBody','UsingInBody','CleanupAfterBody') {
                $filename = "Lifecycle.$name.trace.zip"
                $path = Join-Path $env:SELENIUM_TRACE_DIR $filename
                $zip = [IO.Compression.ZipFile]::OpenRead($path)
                try { $trace = (Read-ZipText $zip 'trace.json' | ConvertFrom-Json -Depth 256) } finally { $zip.Dispose() }
                if ($trace.metadata.testOutcome -ne 'Failed' -or $trace.metadata.testErrorMessage -notmatch 'deliberate' -or !$trace.snapshots) {
                    throw "Wrong verdict, error or missing snapshot for $filename"
                }
                if ($framework -eq 'Xunit') {
                    $attachment = ($failed | Where-Object method -eq $name).attachments.attachment
                    if ($attachment.name -ne $filename -or $attachment.InnerText -cne [Convert]::ToBase64String([IO.File]::ReadAllBytes($path))) {
                        throw "Missing binary attachment for $filename"
                    }
                } else {
                    $attachment = ($failed | Where-Object testName -eq $name).ResultFiles.ResultFile
                    if (!$attachment -or !$attachment.path.EndsWith($filename)) { throw "Missing TRX attachment for $filename" }
                }
            }
            Write-Output "Verified $framework $target with $version. Three failure traces attached and passing control discarded."
        } catch {
            Get-Content -LiteralPath $log -Tail 60
            throw
        }
    }
}

# The tool, installed from the feed, lists what the consumers above recorded.
$toolDir = Join-Path $work 'tool'
dotnet tool install $toolId --version $version --tool-path $toolDir --configfile $config
if ($LASTEXITCODE) { throw 'Tool installation failed' }
$command = (Get-ChildItem -LiteralPath $toolDir -File | Where-Object BaseName -eq 'selenium-trace').FullName
$toolLog = Join-Path $work 'tool.log'
$server = Start-Process $command -ArgumentList 'view', "`"$work`"", '--no-open' -RedirectStandardOutput $toolLog -PassThru
try {
    $address = $null
    for ($i = 0; $i -lt 60 -and !$address; $i++) {
        Start-Sleep -Milliseconds 500
        if ((Get-Content -Raw -LiteralPath $toolLog) -match 'http://127\.0\.0\.1:\d+/') { $address = $Matches[0] }
    }
    if (!$address) { throw 'selenium-trace did not start' }
    $tests = (Invoke-WebRequest "${address}api/tests" -UseBasicParsing).Content | ConvertFrom-Json
    $failed = @($tests | Where-Object { $_.status -eq 'failed' -and $_.key })
    $passed = @($tests | Where-Object { $_.status -eq 'passed' -and !$_.key })
    if ($failed.Count -ne 9 * $runtimeTargets.Count -or $passed.Count -ne 3 * $runtimeTargets.Count) {
        throw "selenium-trace lists $($failed.Count) failed tests and $($passed.Count) passing ones without a trace"
    }
    $viewer = (Invoke-WebRequest "${address}trace/$($failed[0].key)" -UseBasicParsing).Content
    if (!$viewer.Contains('id="trace-data"')) { throw 'selenium-trace did not open a trace' }
    Write-Output "Verified the selenium-trace tool $version."
} finally {
    Stop-Process -Id $server.Id
    $server.WaitForExit()
}
if ($onRunner) { exit 0 }

# Keep diagnostics on failure. Only remove the isolated cache created by this run.
$target = (Resolve-Path -LiteralPath $work).Path
if ($target -cne $work -or (Split-Path -Parent $target) -cne $workRoot -or
    (Get-Item -LiteralPath $workRoot).LinkType -or (Get-Item -LiteralPath $target).LinkType) {
    throw "Unexpected smoke-test output path $target"
}
try {
    Remove-Item -LiteralPath $target -Recurse -Force
} catch [System.IO.IOException], [System.UnauthorizedAccessException] {
    Write-Warning "Package checks passed. Could not fully clean $target. $($_.Exception.Message)"
}
exit 0
