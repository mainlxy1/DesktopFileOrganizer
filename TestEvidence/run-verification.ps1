# Run this on Windows. It builds both configurations and runs the test project.
# It does not change TestEvidence/TEST-REPORT-1.2.0.md. That report is the Linux result.
$ErrorActionPreference = "Stop"
if ($env:OS -ne "Windows_NT") {
    Write-Error "run-verification.ps1 has to run on Windows. The tests need the .NET 8 Desktop Runtime x64."
    exit 2
}

$repo = Split-Path -Parent $PSScriptRoot
Set-Location $repo
$log = Join-Path $PSScriptRoot "windows-verification.log"
Set-Content -Path $log -Value ("Started " + (Get-Date -Format "yyyy-MM-dd HH:mm:ss zzz"))

function Step([string]$name, [string[]]$arguments) {
    Add-Content -Path $log -Value ("`n===== " + $name + " =====`n")
    $output = & dotnet @arguments 2>&1
    $code = $LASTEXITCODE
    $output | Tee-Object -FilePath $log -Append | Out-Host
    if ($code -ne 0) {
        Add-Content -Path $log -Value ("FAILED " + $name + " exit " + $code)
        exit $code
    }
}

Step "Debug build" @("build", "DesktopFileOrganizer\DesktopFileOrganizer.csproj", "-c", "Debug", "-p:EnableWindowsTargeting=true", "-warnaserror")
Step "Release build" @("build", "DesktopFileOrganizer\DesktopFileOrganizer.csproj", "-c", "Release", "-p:EnableWindowsTargeting=true", "-warnaserror")
Step "Debug tests" @("test", "DesktopFileOrganizer.Tests\DesktopFileOrganizer.Tests.csproj", "-c", "Debug", "-p:EnableWindowsTargeting=true", "--results-directory", $PSScriptRoot, "--logger", "trx;LogFileName=windows-tests.trx")
Add-Content -Path $log -Value "`nFinished."
Write-Host "Verification finished. Log: $log"
