<#
Shows each failed test on the page of a CI run, which can be read without signing in to GitHub. The full log can't.
Reads the .trx files in a folder.
#>
param([Parameter(Mandatory)] [string] $Results)

# https://docs.github.com/actions/reference/workflow-commands-for-github-actions
function ConvertTo-CommandText([string] $text) { $text.Replace('%', '%25').Replace("`r", '').Replace("`n", '%0A') }
function ConvertTo-CommandProperty([string] $text) { (ConvertTo-CommandText $text).Replace(':', '%3A').Replace(',', '%2C') }

$files = @(Get-ChildItem $Results -Recurse -Filter *.trx -ErrorAction SilentlyContinue)
if ($files.Count -eq 0) { Write-Output '::error title=No test results::The test run ended before it wrote its results.' }

foreach ($file in $files) {
    $trx = New-Object System.Xml.XmlDocument
    $trx.Load($file.FullName)
    $failed = @($trx.GetElementsByTagName('UnitTestResult') | Where-Object { $_.GetAttribute('outcome') -eq 'Failed' })
    if ($failed.Count -eq 0) { Write-Output "::error title=No failed test::$($file.Name) has no failed test, so the test run itself failed." }

    # GitHub shows up to 10 of these for each step.
    foreach ($test in ($failed | Select-Object -First 10)) {
        $message = "$($test.Output.ErrorInfo.Message)".Trim()
        $stack = "$($test.Output.ErrorInfo.StackTrace)".Trim()
        $text = "$message`n`n$stack`n`nTook $($test.GetAttribute('duration')), from $($test.GetAttribute('startTime'))."
        if ($text.Length -gt 3500) { $text = $text.Substring(0, 3500) + '...' }
        Write-Output "::error title=$(ConvertTo-CommandProperty $test.GetAttribute('testName'))::$(ConvertTo-CommandText $text)"
    }
    if ($failed.Count -gt 10) { Write-Output "::warning title=More failed tests::$($failed.Count) tests failed. The first 10 are shown." }
}
