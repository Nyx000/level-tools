# Builds dist/level-tools-<version>-editor.zip from committed files: Editor/ (tracked files only, so the
# editor's generated .csproj, Properties/, obj/ and bin/ stay out), LICENSE and scripts/INSTALL.txt.
# The version is the first "## x.y.z" heading of CHANGELOG.md unless -Version is given.
param([string]$Version)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not $Version) {
    $heading = Select-String -Path CHANGELOG.md -Pattern '^## (\d+\.\d+\.\d+)' | Select-Object -First 1
    if (-not $heading) { throw 'No "## x.y.z" heading in CHANGELOG.md; pass -Version.' }
    $Version = $heading.Matches[0].Groups[1].Value
}

# The zip must match a commit, or it can't be rebuilt later.
if (git status --porcelain -- Editor LICENSE scripts/INSTALL.txt) {
    throw 'Editor/, LICENSE or scripts/INSTALL.txt have uncommitted changes; commit them first.'
}

$files = @(git ls-files -- Editor LICENSE)
if ($files.Count -eq 0) { throw 'git ls-files found nothing to pack.' }

New-Item -ItemType Directory -Force dist | Out-Null
$zipPath = Join-Path $root "dist/level-tools-$Version-editor.zip"
Remove-Item -Force -ErrorAction SilentlyContinue $zipPath

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    foreach ($f in $files) {
        # Entry names use forward slashes whatever the host OS.
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $root $f), $f, 'Optimal')
    }
    [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, (Join-Path $root 'scripts/INSTALL.txt'), 'INSTALL.txt', 'Optimal')
}
finally { $zip.Dispose() }

Write-Output $zipPath
