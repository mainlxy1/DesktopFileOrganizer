# Run this on Windows. It checks the .NET 8 SDK and the Desktop Runtime, builds both
# configurations, runs the tests in English and in Simplified Chinese, publishes the
# single-file program, starts it once, and writes TestEvidence/TEST-REPORT-1.2.0.md.
$ErrorActionPreference = "Stop"
$reportPath = Join-Path $PSScriptRoot "TEST-REPORT-1.2.0.md"
$logPath = Join-Path $PSScriptRoot "windows-verification.log"
$repo = Split-Path -Parent $PSScriptRoot
$lines = New-Object System.Collections.Generic.List[string]
$failed = $false

function Add-Report([string]$text) {
    $lines.Add($text)
}

function Save-Report {
    $encoding = New-Object System.Text.UTF8Encoding $false
    [System.IO.File]::WriteAllLines($reportPath, $lines.ToArray(), $encoding)
}

function Add-Log([string]$text) {
    Add-Content -Path $logPath -Value $text -Encoding UTF8
}

function Invoke-DotNet([string]$name, [string[]]$arguments) {
    Add-Log ("`n===== " + $name + " =====")
    $previous = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    if (Test-Path variable:PSNativeCommandUseErrorActionPreference) {
        $PSNativeCommandUseErrorActionPreference = $false
    }
    $output = @(& dotnet @arguments 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    $ErrorActionPreference = $previous
    if ($null -eq $code) { $code = 1 }
    foreach ($row in $output) { Add-Log $row }
    return @{ Code = [int]$code; Output = $output }
}

Add-Report "# Test report for 1.2.0"
Add-Report ""
Add-Report ("Written by TestEvidence/run-verification.ps1 at " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss zzz") + ".")
$commit = "unknown"
try {
    $commit = (& git -C $repo rev-parse HEAD).Trim()
}
catch {
    $commit = "unknown"
}
Add-Report ("Commit: " + $commit)
Add-Report ""
Set-Content -Path $logPath -Value ("Started " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss zzz")) -Encoding UTF8

if ($env:OS -ne "Windows_NT") {
    Add-Report "This script did not run the suite because the machine is not Windows."
    Save-Report
    Write-Error "run-verification.ps1 has to run on Windows. The tests need the .NET 8 SDK and Microsoft.WindowsDesktop.App 8.x x64."
    exit 2
}

Set-Location $repo
$sdk = Invoke-DotNet "dotnet --list-sdks" @("--list-sdks")
$runtime = Invoke-DotNet "dotnet --list-runtimes" @("--list-runtimes")
$sdkText = $sdk.Output -join "`n"
$runtimeText = $runtime.Output -join "`n"
$hasSdk = $sdkText -match '(?m)^8\.'
$hasDesktop = $false
foreach ($row in $runtime.Output) {
    if ($row -match 'Microsoft\.WindowsDesktop\.App 8\.' -and $row -match 'x64') {
        $hasDesktop = $true
    }
}

Add-Report "## Runtime"
Add-Report ""
if ($hasSdk) {
    Add-Report "The .NET 8 SDK is installed."
}
else {
    Add-Report "The .NET 8 SDK is not installed. Install it and run this script again."
    $failed = $true
}
if ($hasDesktop) {
    Add-Report "Microsoft.WindowsDesktop.App 8.x x64 is installed."
}
else {
    Add-Report "Microsoft.WindowsDesktop.App 8.x x64 is not installed. Install the .NET 8 Desktop Runtime x64 and run this script again."
    $failed = $true
}
Add-Report ""
Add-Report '```'
Add-Report $sdkText
Add-Report $runtimeText
Add-Report '```'
Add-Report ""

if ($failed) {
    Add-Report "The build, tests, and publish were not started."
    Save-Report
    exit 2
}

function Invoke-Step([string]$name, [string[]]$arguments) {
    $result = Invoke-DotNet $name $arguments
    Add-Report ("- " + $name + ": exit " + $result.Code)
    if ($result.Code -ne 0) {
        $script:failed = $true
        Add-Report ""
        Add-Report ("The step failed: " + $name)
        Add-Report '```'
        foreach ($row in @($result.Output | Select-Object -Last 40)) { Add-Report $row }
        Add-Report '```'
    }
    return $result.Code
}

Add-Report "## Build"
Add-Report ""
$debugBuild = Invoke-Step "Debug build" @("build", "DesktopFileOrganizer\DesktopFileOrganizer.csproj", "-c", "Debug", "-p:EnableWindowsTargeting=true", "-warnaserror")
$releaseBuild = Invoke-Step "Release build" @("build", "DesktopFileOrganizer\DesktopFileOrganizer.csproj", "-c", "Release", "-p:EnableWindowsTargeting=true", "-warnaserror")
$buildFailed = ($debugBuild -ne 0 -or $releaseBuild -ne 0)
Add-Report ""

Add-Report "## Tests"
Add-Report ""
$tests = @("test", "DesktopFileOrganizer.Tests\DesktopFileOrganizer.Tests.csproj", "-c", "Debug", "-p:EnableWindowsTargeting=true", "--results-directory", $PSScriptRoot)
function Read-TrxCount([string]$fileName) {
    $path = Join-Path $PSScriptRoot $fileName
    if (-not (Test-Path $path)) {
        $found = Get-ChildItem -Path $PSScriptRoot -Filter $fileName -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($null -eq $found) { return $null }
        $path = $found.FullName
    }
    [xml]$doc = Get-Content -Path $path
    $mgr = New-Object System.Xml.XmlNamespaceManager($doc.NameTable)
    $mgr.AddNamespace("t", "http://microsoft.com/schemas/VisualStudio/TeamTest/2010")
    $node = $doc.SelectSingleNode("//t:Counters", $mgr)
    if ($null -eq $node) { return $null }
    return @{ Passed = [string]$node.passed; Failed = [string]$node.failed; Total = [string]$node.total }
}

if (-not $buildFailed) {
    $env:DFO_TEST_CULTURE = "en"
    Invoke-Step "Tests en" ($tests + @("--logger", "trx;LogFileName=windows-tests-en.trx")) | Out-Null
    $englishCounts = Read-TrxCount "windows-tests-en.trx"
    if ($null -ne $englishCounts) {
        Add-Report ("  passed " + $englishCounts.Passed + ", failed " + $englishCounts.Failed + ", total " + $englishCounts.Total)
        if ([int]$englishCounts.Failed -ne 0) { $script:failed = $true }
    }
    else {
        Add-Report "  passed/failed counts were not found in windows-tests-en.trx"
    }
    $env:DFO_TEST_CULTURE = "zh-Hans"
    Invoke-Step "Tests zh-Hans" ($tests + @("--logger", "trx;LogFileName=windows-tests-zh-Hans.trx")) | Out-Null
    $chineseCounts = Read-TrxCount "windows-tests-zh-Hans.trx"
    if ($null -ne $chineseCounts) {
        Add-Report ("  passed " + $chineseCounts.Passed + ", failed " + $chineseCounts.Failed + ", total " + $chineseCounts.Total)
        if ([int]$chineseCounts.Failed -ne 0) { $script:failed = $true }
    }
    else {
        Add-Report "  passed/failed counts were not found in windows-tests-zh-Hans.trx"
    }
    Remove-Item Env:DFO_TEST_CULTURE -ErrorAction SilentlyContinue
}
else {
    Add-Report "Tests were not started because the build failed."
}
Add-Report ""

Add-Report "## Publish"
Add-Report ""
$publish = Join-Path $repo "DesktopFileOrganizer\bin\Publish\v1.2.0-single"
$publishCode = 1
if (-not $buildFailed) {
    if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
    $publishCode = Invoke-Step "Publish SingleFile-win-x64" @("publish", "DesktopFileOrganizer\DesktopFileOrganizer.csproj", "-p:PublishProfile=SingleFile-win-x64", "-p:EnableWindowsTargeting=true")
}
if (-not $buildFailed -and $publishCode -eq 0 -and (Test-Path $publish)) {
    $files = @(Get-ChildItem -Path $publish -File)
    Add-Report ("Output file count: " + $files.Count)
    foreach ($file in $files) {
        Add-Report ("- " + $file.Name + " (" + $file.Length + " bytes)")
    }
    if ($files.Count -ne 1) {
        Add-Report "The publish folder was expected to contain one file."
        $failed = $true
    }
    else {
        $data = Join-Path $env:TEMP ("dfo-probe-" + [guid]::NewGuid().ToString("N"))
        $source = Join-Path $data "desktop"
        New-Item -ItemType Directory -Path $source -Force | Out-Null
        $mutex = "dfo-probe-" + [guid]::NewGuid().ToString("N")
        $probe = New-Object System.Diagnostics.ProcessStartInfo
        $probe.FileName = $files[0].FullName
        $probe.Arguments = "--automation --probe-instance --data-dir=`"$data`" --source=`"$source`" --mutex-name=$mutex"
        $probe.UseShellExecute = $false
        $process = $null
        $instanceOk = $false
        try {
            $process = [System.Diagnostics.Process]::Start($probe)
        }
        catch {
            Add-Report ("The published program did not start: " + $_.Exception.Message)
            $failed = $true
        }
        if ($null -ne $process) {
            if (-not $process.WaitForExit(20000)) {
                try { $process.Kill() } catch { }
                Add-Report "The published program was still running after 20 seconds."
                $failed = $true
            }
            else {
                Add-Report ("--probe-instance exit code: " + $process.ExitCode)
                if ($process.ExitCode -ne 0) { $failed = $true } else { $instanceOk = $true }
            }
        }
        if ($instanceOk) {
            $bundleInfo = New-Object System.Diagnostics.ProcessStartInfo
            $bundleInfo.FileName = $files[0].FullName
            $bundleInfo.Arguments = "--probe-bundle"
            $bundleInfo.UseShellExecute = $false
            $bundleInfo.RedirectStandardOutput = $true
            $bundleInfo.RedirectStandardError = $true
            $bundle = $null
            try {
                $bundle = [System.Diagnostics.Process]::Start($bundleInfo)
            }
            catch {
                Add-Report ("The bundle self-check did not start: " + $_.Exception.Message)
                $failed = $true
            }
            if ($null -ne $bundle) {
                $bundleText = $bundle.StandardOutput.ReadToEnd() + $bundle.StandardError.ReadToEnd()
                if (-not $bundle.WaitForExit(20000)) {
                    try { $bundle.Kill() } catch { }
                    Add-Report "The bundle self-check was still running after 20 seconds."
                    $failed = $true
                }
                else {
                    Add-Report ("--probe-bundle exit code: " + $bundle.ExitCode)
                    Add-Report ($bundleText.Trim())
                    if ($bundle.ExitCode -ne 0) { $failed = $true }
                    if ($bundleText -notmatch "resources=zh-Hans") { $failed = $true }
                    if ($bundleText -notmatch "icon=") { $failed = $true }
                }
            }
        }
    }
}
elseif (-not $buildFailed -and $publishCode -eq 0) {
    Add-Report "The publish folder was not created."
    $failed = $true
}
Add-Report ""
if ($failed) {
    Add-Report "Result: failed. See windows-verification.log."
    Save-Report
    exit 1
}

Add-Report "Result: the build, both test runs, the single-file publish, --probe-instance, and --probe-bundle succeeded."
Save-Report
Add-Log "`nFinished."
Write-Host "Verification finished. Report: $reportPath"
