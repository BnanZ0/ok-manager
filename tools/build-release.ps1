# Builds the OK-Manager release packages into dist\:
#   OK-Manager-v<ver>-setup.exe   full installer (Inno Setup)
#   OK-Manager-v<ver>-update.zip  update-only package used by the in-app updater
#   SHA256SUMS.txt
# Usage:  powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 [-Version 1.2.3] [-SkipSetup] [-SkipTests]
param(
    [string]$Version,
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

$updateZip = Join-Path $OutputDir "OK-Manager-$tag-update.zip"
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishDir, $updateZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host "Update package: $updateZip" -ForegroundColor Green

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
