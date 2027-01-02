<#
Downloads the Whisper "small" model for tests and for the Windows end-to-end check, and verifies it.

This script is for tests and continuous integration only. The app itself never downloads a model
unless the user asks for it in Settings.

The download is skipped when the destination already holds the verified model.
A download that fails verification is deleted, and the script fails. A file that is already at the
destination is replaced only once a verified download is ready to take its place.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Destination
)

$ErrorActionPreference = "Stop"

# These three values must stay equal to SmallModelUrl, SmallModelSha256 and SmallModelSize in
# src/VoiceFlow.Core/Recognition/WhisperModelManager.cs, so that the checks run with the model the app installs.
$modelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/0b364b566045a405be7225ee1e415a073e04da77/ggml-small.bin"
$modelSha256 = "1be3a9b2063867b937e64e2ec7483364a79917e157fa98c5d94b5c1fffea987b"
$modelSize = 487601967

# Returns an empty string when the file is the expected model, otherwise what is wrong with it.
function Get-ModelProblem([string]$Path) {
    $length = (Get-Item -LiteralPath $Path).Length
    if ($length -ne $modelSize) {
        return "it is $length bytes instead of $modelSize"
    }

    $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $modelSha256) {
        return "its SHA-256 is $hash instead of $modelSha256"
    }

    return ""
}

$destinationPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$partialPath = "$destinationPath.download"

if (Test-Path -LiteralPath $destinationPath -PathType Leaf) {
    $problem = Get-ModelProblem $destinationPath
    if (-not $problem) {
        Write-Host "The model is already present and verified: $destinationPath"
        return
    }

    Write-Host "The existing file will be replaced because $problem."
}

$folder = Split-Path -Parent $destinationPath
if ($folder) {
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
}

# The progress display slows large downloads down considerably.
$ProgressPreference = "SilentlyContinue"

# Without limits a stalled connection would wait forever and never reach the next attempt. Both limits
# cover silence only, not the length of the download. Windows PowerShell 5.1 does not have them.
$limits = @{}
if ($PSVersionTable.PSVersion -ge [version]"7.4") {
    $limits = @{ ConnectionTimeoutSeconds = 30; OperationTimeoutSeconds = 30 }
}

$attempts = 3
for ($attempt = 1; $attempt -le $attempts; $attempt++) {
    try {
        Write-Host "Downloading the model (about 488 MB), attempt $attempt of $attempts ..."
        Invoke-WebRequest -Uri $modelUrl -OutFile $partialPath -UseBasicParsing @limits
        $problem = Get-ModelProblem $partialPath
        if ($problem) {
            throw "the file was rejected because $problem"
        }
        break
    }
    catch {
        if (Test-Path -LiteralPath $partialPath) {
            Remove-Item -LiteralPath $partialPath -Force
        }
        if ($attempt -eq $attempts) {
            throw "The model could not be downloaded from ${modelUrl}: $($_.Exception.Message)"
        }

        Write-Host "The download failed: $($_.Exception.Message). Trying again in 5 seconds."
        Start-Sleep -Seconds 5
    }
}

if (Test-Path -LiteralPath $destinationPath) {
    Remove-Item -LiteralPath $destinationPath -Force
}
Move-Item -LiteralPath $partialPath -Destination $destinationPath
Write-Host "The model was downloaded and verified: $destinationPath"
