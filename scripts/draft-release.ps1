<#
Creates the draft GitHub release for a version tag and attaches the Windows package and its SHA-256.

The release stays a draft: publishing it is a deliberate manual step after the files were checked.
A draft that already exists for the tag gets its files replaced; a published release is never changed.

Needs the GitHub CLI (gh) with GH_TOKEN, and GH_REPO or a checkout of the repository.

This file contains Japanese text and is saved as UTF-8 with a byte order mark, so that
Windows PowerShell 5.1 reads it correctly as well.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Tag,
    [string]$Output = "artifacts"
)

$ErrorActionPreference = "Stop"
$outputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$archive = Join-Path $outputRoot "VoiceFlow-win-x64.zip"
$checksum = "$archive.sha256"

foreach ($file in @($archive, $checksum)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "The package file '$file' does not exist. Run scripts/package-windows.ps1 first."
    }
}

# The value must be the one of the archive that is attached, not just whatever the file says.
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
$recorded = ([System.IO.File]::ReadAllText($checksum) -split "\s+")[0]
if ($recorded -ne $hash) {
    throw "The SHA-256 in '$checksum' ($recorded) does not match the archive ($hash)."
}

# Shown on the release page. It tells a first-time user what to download and how to check it.
$notes = @'
Windows 用の VoiceFlow です。

1. 下の Assets から「VoiceFlow-win-x64.zip」をダウンロードします。
2. zip を右クリックして「すべて展開」を選びます。
3. 展開してできた「VoiceFlow」フォルダーの中の「VoiceFlow.exe」を起動します。

くわしい手順は、zip の中の「はじめにお読みください.txt」にあります。

VoiceFlow-win-x64.zip の SHA-256:

    {sha256}
'@.Replace("{sha256}", $hash)

$notesFile = Join-Path ([System.IO.Path]::GetTempPath()) "voiceflow-release-notes-$([System.Guid]::NewGuid().ToString('N')).md"
[System.IO.File]::WriteAllText($notesFile, $notes)
try {
    # gh writes to the error stream when there is no release yet; that is an answer, not a failure.
    $ErrorActionPreference = "Continue"
    $existing = & gh release view $Tag --json isDraft 2>$null
    $found = $LASTEXITCODE -eq 0
    $ErrorActionPreference = "Stop"

    if ($found) {
        if (-not ($existing | ConvertFrom-Json).isDraft) {
            throw "A published release for '$Tag' already exists. It is left unchanged."
        }

        Write-Host "A draft release for '$Tag' already exists; replacing its files and its text."
        & gh release upload $Tag $archive $checksum --clobber
        if ($LASTEXITCODE -ne 0) { throw "The files could not be attached to the draft release for '$Tag'." }

        # The text carries the SHA-256, which changes with every build of the archive.
        & gh release edit $Tag --notes-file $notesFile
        if ($LASTEXITCODE -ne 0) { throw "The text of the draft release for '$Tag' could not be updated." }
    }
    else {
        & gh release create $Tag --draft --verify-tag --title "VoiceFlow $Tag" --notes-file $notesFile $archive $checksum
        if ($LASTEXITCODE -ne 0) { throw "The draft release for '$Tag' could not be created." }
    }
}
finally {
    Remove-Item -LiteralPath $notesFile -Force -ErrorAction SilentlyContinue
}

Write-Host "Draft release for '$Tag' is ready. Publish it on GitHub after checking the files." -ForegroundColor Green
