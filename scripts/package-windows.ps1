<#
Builds the downloadable Windows package:

  <Output>/VoiceFlow                    self-contained app for 64-bit Windows, with the read-me and the licence notices
  <Output>/VoiceFlow-win-x64.zip        that folder as one archive
  <Output>/VoiceFlow-win-x64.zip.sha256 SHA-256 of the archive, in the format of sha256sum

The app is neither trimmed nor merged into a single file: WPF does not support trimming, and the
Whisper libraries have to stay separate files.

This file contains a Japanese file name and is saved as UTF-8 with a byte order mark, so that
Windows PowerShell 5.1 reads it correctly as well.

-Version stamps the files with a version such as 1.2.0 or 1.2.0-rc.1. Without it the project's default is used.
#>
[CmdletBinding()]
param(
    [string]$Output = "artifacts",
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot "src/VoiceFlow/VoiceFlow.csproj"
$packaging = Join-Path $repoRoot "packaging"
if ($Version -and $Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "'$Version' is not a version such as 1.2.0 or 1.2.0-rc.1."
}

$readMe = "はじめにお読みください.txt"
$notices = "THIRD-PARTY-NOTICES.txt"

$outputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$appFolder = Join-Path $outputRoot "VoiceFlow"
$archive = Join-Path $outputRoot "VoiceFlow-win-x64.zip"
$checksum = "$archive.sha256"

# The package is built from nothing, so that files of an earlier build cannot end up in it.
# A folder is deleted only when it is empty or recognizably an earlier package: the output folder
# is the caller's choice, and it may hold a folder named VoiceFlow that is something else entirely.
if (Test-Path -LiteralPath $appFolder) {
    $isPackage = @("VoiceFlow.deps.json", "VoiceFlow.dll", "VoiceFlow.exe") |
        Where-Object { Test-Path -LiteralPath (Join-Path $appFolder $_) -PathType Leaf }
    $isEmpty = -not (Get-ChildItem -LiteralPath $appFolder -Force | Select-Object -First 1)
    if (-not ($isPackage -or $isEmpty)) {
        throw "'$appFolder' exists and is not an earlier package built by this script. Choose another -Output folder."
    }

    Remove-Item -LiteralPath $appFolder -Recurse -Force
}
foreach ($stale in @($archive, $checksum)) {
    if (Test-Path -LiteralPath $stale -PathType Leaf) {
        Remove-Item -LiteralPath $stale -Force
    }
}

Write-Host "== Publish the app for win-x64 ==" -ForegroundColor Cyan
$versionArguments = @(if ($Version) { "-p:Version=$Version" })
& dotnet publish $project --configuration Release --runtime win-x64 --self-contained `
    --output $appFolder --nologo -p:PublishTrimmed=false -p:PublishSingleFile=false @versionArguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# The two documents are opened with Notepad by the people who download the package. They get a byte
# order mark and Windows line endings here, whatever line endings the checkout has.
$utf8WithBom = New-Object System.Text.UTF8Encoding $true
foreach ($document in @($readMe, $notices)) {
    $text = [System.IO.File]::ReadAllText((Join-Path $packaging $document)) -replace "`r?`n", "`r`n"
    [System.IO.File]::WriteAllText((Join-Path $appFolder $document), $text, $utf8WithBom)
}

# The .NET runtime and System.Speech contain material of others whose licences ask for their notices to be
# passed on. Each ships them as a file that publishing leaves out, so they are copied from the packages used.
$runtimePacks = & dotnet msbuild $project -t:ResolveFrameworkReferences -getItem:ResolvedRuntimePack `
    -p:Configuration=Release -p:RuntimeIdentifier=win-x64 -p:SelfContained=true -nologo
if ($LASTEXITCODE -ne 0) { throw "The .NET runtime packages could not be located." }
$runtimePack = ($runtimePacks | Out-String | ConvertFrom-Json).Items.ResolvedRuntimePack |
    Where-Object { $_.Identity -eq "Microsoft.NETCore.App.Runtime.win-x64" }
if (-not $runtimePack) { throw "The .NET runtime package is not among the resolved packages." }

$assets = Get-Content -LiteralPath (Join-Path $repoRoot "src/VoiceFlow/obj/project.assets.json") -Raw | ConvertFrom-Json
$packageFolder = @($assets.packageFolders.PSObject.Properties.Name)[0]
$speechPackage = @($assets.libraries.PSObject.Properties | Where-Object { $_.Name -like "System.Speech/*" })[0]
if (-not $speechPackage) { throw "System.Speech is not among the restored packages." }

$licenses = Join-Path $appFolder "licenses"
New-Item -ItemType Directory -Force -Path $licenses | Out-Null
Copy-Item -LiteralPath (Join-Path $runtimePack.PackageDirectory "THIRD-PARTY-NOTICES.TXT") `
    -Destination (Join-Path $licenses "dotnet-runtime-THIRD-PARTY-NOTICES.txt")
Copy-Item -LiteralPath (Join-Path (Join-Path $packageFolder $speechPackage.Value.path) "THIRD-PARTY-NOTICES.TXT") `
    -Destination (Join-Path $licenses "system-speech-THIRD-PARTY-NOTICES.txt")

# Without any one of these files the app does not start, cannot recognize speech or cannot record.
# The list is checked so that a change in a dependency cannot silently produce a broken package.
$required = @(
    # The app
    "VoiceFlow.exe", "VoiceFlow.dll", "VoiceFlow.deps.json", "VoiceFlow.runtimeconfig.json",
    "VoiceFlow.Core.dll", "VoiceFlow.SDK.dll",
    # .NET runtime
    "hostfxr.dll", "hostpolicy.dll", "coreclr.dll", "clrjit.dll", "System.Private.CoreLib.dll",
    # WPF and Windows Forms (the tray icon), managed and native parts
    "PresentationCore.dll", "PresentationFramework.dll", "WindowsBase.dll", "System.Xaml.dll",
    "UIAutomationClient.dll", "UIAutomationTypes.dll", "System.Windows.Forms.dll", "DirectWriteForwarder.dll",
    "wpfgfx_cor3.dll", "PresentationNative_cor3.dll", "D3DCompiler_47_cor3.dll", "PenImc_cor3.dll",
    "vcruntime140_cor3.dll",
    # Whisper: the managed binding, its dependency and the native libraries for 64-bit Windows
    "Whisper.net.dll", "Microsoft.Extensions.AI.Abstractions.dll",
    "runtimes/win-x64/whisper.dll", "runtimes/win-x64/ggml-whisper.dll",
    "runtimes/win-x64/ggml-base-whisper.dll", "runtimes/win-x64/ggml-cpu-whisper.dll",
    # Microphone recording
    "NAudio.dll", "NAudio.Core.dll", "NAudio.WinMM.dll", "NAudio.Wasapi.dll",
    "NAudio.Asio.dll", "NAudio.Midi.dll", "NAudio.WinForms.dll",
    # Windows speech recognition, used when Whisper cannot run
    "System.Speech.dll",
    # Documents for the person who downloads the package
    $readMe, $notices,
    "licenses/dotnet-runtime-THIRD-PARTY-NOTICES.txt", "licenses/system-speech-THIRD-PARTY-NOTICES.txt"
)
$missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $appFolder $_) -PathType Leaf) })
if ($missing.Count -gt 0) {
    throw "The package is incomplete. Missing files:`n  " + ($missing -join "`n  ")
}

# The notices have to name every NuGet package in the folder together with its version. A dependency
# that was added or updated without the notices being brought up to date stops the packaging here.
$noticeText = [System.IO.File]::ReadAllText((Join-Path $appFolder $notices))
$libraries = (Get-Content -LiteralPath (Join-Path $appFolder "VoiceFlow.deps.json") -Raw | ConvertFrom-Json).libraries
$shipped = @($libraries.PSObject.Properties |
    Where-Object { $_.Value.type -eq "package" } |
    ForEach-Object { $_.Name.Replace("/", " ") })
# Whisper.net.Runtime contributes only native files, which the list above leaves out. The project files name it.
$referenced = @(foreach ($name in @("VoiceFlow", "VoiceFlow.Core")) {
    $projectFile = [xml](Get-Content -LiteralPath (Join-Path $repoRoot "src/$name/$name.csproj") -Raw)
    $projectFile.SelectNodes("//PackageReference") | ForEach-Object { "$($_.Include) $($_.Version)" }
})
$unlisted = @($shipped + $referenced | Sort-Object -Unique | Where-Object { -not $noticeText.Contains($_) })
if ($unlisted.Count -gt 0) {
    throw "packaging/$notices does not name these packages and versions:`n  " + ($unlisted -join "`n  ")
}

Write-Host "== Create the archive ==" -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression.FileSystem
# The archive contains the VoiceFlow folder itself, so extracting it never scatters files.
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $appFolder, $archive, [System.IO.Compression.CompressionLevel]::Optimal, $true)

$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText($checksum, "$hash  VoiceFlow-win-x64.zip`n", [System.Text.Encoding]::ASCII)

$files = @(Get-ChildItem -LiteralPath $appFolder -Recurse -File)
$megabytes = [Math]::Round((Get-Item -LiteralPath $archive).Length / 1MB, 1)
Write-Host ""
Write-Host "Package folder: $appFolder ($($files.Count) files)" -ForegroundColor Green
Write-Host "Archive:        $archive ($megabytes MB)" -ForegroundColor Green
Write-Host "SHA-256:        $hash" -ForegroundColor Green
