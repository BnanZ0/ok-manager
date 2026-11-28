# Builds the OK-Manager release packages into dist\:
#   OK-Manager-v<ver>-setup.exe   full installer (Inno Setup)
#   OK-Manager-v<ver>-update.7z   update package: files changed since the previous release (needs -BaseManifest)
#   OK-Manager-v<ver>-full.7z     the whole app; the updater's fallback and a portable copy
#   OK-Manager-v<ver>-files.json  file list with hashes; the next release diffs against it
#   SHA256SUMS.txt
# Usage:  powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 [-Version 1.2.3] [-BaseManifest prev-files.json] [-SkipSetup] [-SkipTests]
param(
    [string]$Version,
    # app-files.json of the previous release (its OK-Manager-v<prev>-files.json asset). Without it no update package is built.
    [string]$BaseManifest,
    [string]$OutputDir,
    [switch]$SkipSetup,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $OutputDir) { $OutputDir = Join-Path $repo 'dist' }

if (-not $Version) {
    [xml]$props = Get-Content -Raw -Encoding UTF8 (Join-Path $repo 'Directory.Build.props')
    $Version = @($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ })[0]
}
$Version = $Version.Trim().TrimStart('v', 'V')
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "Invalid version '$Version'. Expected X.Y.Z or X.Y.Z-suffix."
}
$tag = "v$Version"
Write-Host "Building OK-Manager $tag" -ForegroundColor Cyan

function Invoke-Checked([string]$exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "$exe $($arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

$publishDir = Join-Path $OutputDir 'publish'
if (Test-Path $OutputDir) { Remove-Item -Recurse -Force $OutputDir }
New-Item -ItemType Directory -Force $publishDir | Out-Null

if (-not $SkipTests) {
    # Build the whole solution first: the pipe test runs the real agent, which the test project does not reference.
    Invoke-Checked 'dotnet' @('build', (Join-Path $repo 'ScriptManager.sln'), '-c', 'Release', '-nologo', '-v', 'minimal')
    Invoke-Checked 'dotnet' @('test', (Join-Path $repo 'ScriptManager.sln'), '-c', 'Release', '--no-build', '-nologo', '-v', 'minimal')
}

# App and agent are both self-contained and share one folder, so the .NET runtime ships only once.
$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', "-p:Version=$Version",
            '-p:DebugType=none', '-o', $publishDir, '-nologo', '-v', 'minimal')
Invoke-Checked 'dotnet' (@('publish', (Join-Path $repo 'src\ScriptManager.App\ScriptManager.App.csproj')) + $common)
Invoke-Checked 'dotnet' (@('publish', (Join-Path $repo 'src\ScriptManager.Agent\ScriptManager.Agent.csproj')) + $common)

# Native packages (SkiaSharp, HarfBuzzSharp) ship ~100 MB of .pdb files that users never need.
Get-ChildItem -Path $publishDir -Recurse -File -Filter '*.pdb' | Remove-Item -Force

Copy-Item (Join-Path $repo 'CHANGELOG.md'), (Join-Path $repo 'CHANGELOG.zh-CN.md') $publishDir

# File list of this version. The in-app updater uses the installed copy to remove files a newer version dropped.
$files = Get-ChildItem -Path $publishDir -Recurse -File | Sort-Object FullName | ForEach-Object {
    [ordered]@{
        path   = $_.FullName.Substring($publishDir.Length + 1).Replace('\', '/')
        size   = $_.Length
        sha256 = (Get-FileHash -Algorithm SHA256 $_.FullName).Hash.ToLowerInvariant()
    }
}
$manifest = [ordered]@{ version = $Version; files = @($files) }
$utf8 = New-Object System.Text.UTF8Encoding $false
[System.IO.File]::WriteAllText((Join-Path $publishDir 'app-files.json'), ($manifest | ConvertTo-Json -Depth 4), $utf8)

# The file list doubles as a release asset: the next release diffs against it to build its update package.
Copy-Item (Join-Path $publishDir 'app-files.json') (Join-Path $OutputDir "OK-Manager-$tag-files.json")

$sevenZip = (Get-Command '7z.exe' -ErrorAction SilentlyContinue).Source
if (-not $sevenZip) {
    $sevenZip = @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe") |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $sevenZip) { throw '7-Zip (7z.exe) not found.' }

function New-7z([string]$archive, [string]$sourceDir) {
    # Solid LZMA2, the same compression as the installer.
    Push-Location $sourceDir
    try { Invoke-Checked $sevenZip @('a', '-t7z', '-m0=lzma2', '-mx=9', '-ms=on', '-mmt=on', '-bso0', '-bsp0', $archive, '*') }
    finally { Pop-Location }
}

# Full package: the whole app. The updater falls back to it when the update package is not enough
# (the user skipped a release that changed other files); it also works as a portable copy.
$fullPackage = Join-Path $OutputDir "OK-Manager-$tag-full.7z"
New-7z $fullPackage $publishDir
Write-Host "Full package: $fullPackage" -ForegroundColor Green

# Update package: only the files that differ from the previous release, plus the complete file list.
# The .NET runtime and third-party libraries are identical between releases unless they are upgraded,
# so a typical update is a few hundred KB instead of the whole app.
if ($BaseManifest -and (Test-Path $BaseManifest)) {
    $base = @{}
    (Get-Content -Raw -Encoding UTF8 $BaseManifest | ConvertFrom-Json).files | ForEach-Object { $base[$_.path] = $_.sha256 }
    $deltaDir = Join-Path $OutputDir 'delta'
    New-Item -ItemType Directory -Force $deltaDir | Out-Null
    $changed = @($files | Where-Object { $base[$_.path] -ne $_.sha256 })
    foreach ($f in $changed) {
        $dest = Join-Path $deltaDir $f.path
        New-Item -ItemType Directory -Force (Split-Path -Parent $dest) | Out-Null
        Copy-Item (Join-Path $publishDir $f.path) $dest
    }
    Copy-Item (Join-Path $publishDir 'app-files.json') $deltaDir
    $updatePackage = Join-Path $OutputDir "OK-Manager-$tag-update.7z"
    New-7z $updatePackage $deltaDir
    Remove-Item -Recurse -Force $deltaDir
    $changedMb = [math]::Round((($changed | ForEach-Object { $_.size }) | Measure-Object -Sum).Sum / 1MB, 2)
    Write-Host "Update package: $updatePackage ($($changed.Count) of $($files.Count) files changed, $changedMb MB)" -ForegroundColor Green
} else {
    Write-Host 'No previous release file list (-BaseManifest): skipping the update package; updates use the full package.' -ForegroundColor Yellow
}

if (-not $SkipSetup) {
    $iscc = (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue).Source
    if (-not $iscc) {
        $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
                  "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
            Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found. Install it or pass -SkipSetup.' }

    # The numeric VersionInfoVersion cannot carry a -suffix.
    $numericVersion = ($Version -split '-')[0]
    Invoke-Checked $iscc @('/Qp', "/DAppVersion=$Version", "/DAppNumericVersion=$numericVersion",
                           "/DSourceDir=$publishDir", "/DOutputDir=$OutputDir", "/DOutputBaseName=OK-Manager-$tag-setup",
                           (Join-Path $repo 'installer\ok-manager.iss'))
    Write-Host "Installer: $(Join-Path $OutputDir "OK-Manager-$tag-setup.exe")" -ForegroundColor Green
}

$sums = Get-ChildItem -Path $OutputDir -File | Where-Object { $_.Name -like 'OK-Manager-*' } | ForEach-Object {
    "$((Get-FileHash -Algorithm SHA256 $_.FullName).Hash.ToLowerInvariant())  $($_.Name)"
}
[System.IO.File]::WriteAllLines((Join-Path $OutputDir 'SHA256SUMS.txt'), [string[]]$sums)
Write-Host 'Done.' -ForegroundColor Green
