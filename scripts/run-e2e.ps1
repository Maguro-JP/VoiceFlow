<#
Runs the Windows end-to-end check: builds the driver in tests/VoiceFlow.E2E and lets it dictate into real
input controls through the given VoiceFlow.exe. Results, screenshots and logs go to the output folder.

On GitHub Actions the result table is added to the job summary, whether the check passed or not.
The exit code is the driver's: 0 when every required scenario passed.

Example:
  ./scripts/run-e2e.ps1 -App artifacts/VoiceFlow/VoiceFlow.exe -Model artifacts/model/ggml-small.bin `
      -Wav tests/assets/ja-sample-16k.wav -Expect <phrase the transcript must contain>
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$App,
    [Parameter(Mandatory)] [string]$Model,
    [Parameter(Mandatory)] [string]$Wav,
    [Parameter(Mandatory)] [string]$Expect,
    [string]$Output = "artifacts/e2e",
    [ValidateSet("report", "required", "skip")]
    [string]$External = "report",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot "tests/VoiceFlow.E2E/VoiceFlow.E2E.csproj"
$driver = Join-Path $repoRoot "tests/VoiceFlow.E2E/bin/$Configuration/net10.0-windows/VoiceFlow.E2E.exe"
$outputPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)

if (-not $IsWindows -and $PSVersionTable.PSVersion.Major -ge 6) {
    throw "The end-to-end check drives a Windows desktop and must run on Windows."
}

Write-Host "== Build the end-to-end driver ($Configuration) ==" -ForegroundColor Cyan
& dotnet build $project --configuration $Configuration --nologo
if ($LASTEXITCODE -ne 0) { throw "The end-to-end driver did not build." }

Write-Host "== Run the end-to-end check ==" -ForegroundColor Cyan
$startedAt = Get-Date
& $driver --app $App --wav $Wav --model $Model --expect $Expect --out $outputPath --external $External
$driverExitCode = $LASTEXITCODE

# The table belongs in the job summary most of all when something failed.
$results = Join-Path $outputPath "results.md"
if ($env:GITHUB_STEP_SUMMARY -and (Test-Path -LiteralPath $results)) {
    [System.IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, [System.IO.File]::ReadAllText($results) + "`n")
}

if ($driverExitCode -ne 0) {
    # A crash of the app or of the driver leaves its trace in the Windows application log.
    $crashes = Get-WinEvent -ErrorAction SilentlyContinue -FilterHashtable @{
        LogName = "Application"; ProviderName = ".NET Runtime", "Application Error"; StartTime = $startedAt
    }
    if ($crashes -and (Test-Path -LiteralPath $outputPath)) {
        $crashes | Format-List TimeCreated, ProviderName, Message | Out-String -Width 300 |
            Set-Content -LiteralPath (Join-Path $outputPath "windows-application-events.txt")
    }

    Write-Host "The end-to-end check did not pass (exit code $driverExitCode). See $results." -ForegroundColor Red
}
exit $driverExitCode
