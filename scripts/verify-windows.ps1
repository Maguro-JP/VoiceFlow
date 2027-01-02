[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$hostProject = Join-Path $repoRoot "src/VoiceFlow/VoiceFlow.csproj"
$sdkSampleProject = Join-Path $repoRoot "samples/VoiceFlow.SDK.Sample/VoiceFlow.SDK.Sample.csproj"

if (-not $IsWindows -and $PSVersionTable.PSVersion.Major -ge 6) {
    throw "VoiceFlow host verification must run on Windows because the host targets WPF, Win32, and Windows Forms."
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnet) {
    throw ".NET SDK 10 is required. Install the .NET 10 SDK and rerun this script."
}

$sdkLines = & dotnet --list-sdks
if ($LASTEXITCODE -ne 0 -or -not ($sdkLines | Where-Object { $_ -match '^10\.' })) {
    throw ".NET SDK 10 was not found. Installed SDKs: $($sdkLines -join ', ')"
}

Write-Host "== Restore Windows host ==" -ForegroundColor Cyan
& dotnet restore $hostProject
if ($LASTEXITCODE -ne 0) { throw "Windows host restore failed." }

Write-Host "== Build Windows host ($Configuration) ==" -ForegroundColor Cyan
& dotnet build $hostProject --no-restore --configuration $Configuration
if ($LASTEXITCODE -ne 0) { throw "Windows host build failed." }

Write-Host "== Restore SDK sample ==" -ForegroundColor Cyan
& dotnet restore $sdkSampleProject
if ($LASTEXITCODE -ne 0) { throw "SDK sample restore failed." }

Write-Host "== Build SDK sample ($Configuration) ==" -ForegroundColor Cyan
& dotnet build $sdkSampleProject --no-restore --configuration $Configuration
if ($LASTEXITCODE -ne 0) { throw "SDK sample build failed." }

Write-Host "== Run tests ==" -ForegroundColor Cyan
& dotnet test (Join-Path $repoRoot "tests/VoiceFlow.Core.Tests") --configuration $Configuration
if ($LASTEXITCODE -ne 0) { throw "Tests failed." }

Write-Host ""
Write-Host "Build and tests passed. Runtime verification is still required:" -ForegroundColor Green
Write-Host "- Start VoiceFlow and verify tray, hotkey, settings, and overlay."
Write-Host "- Test microphone capture, stop, cancel, and Japanese recognition."
Write-Host "- Test target capture and paste in Notepad, browser, and Electron apps."
Write-Host "- Verify password/read-only/elevated targets fail closed."
