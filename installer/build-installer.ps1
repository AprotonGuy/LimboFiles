<#
.SYNOPSIS
    Builds the LIMBOFILES setup package: a folder (and .zip) with the app plus "Install LIMBOFILES.cmd".

.DESCRIPTION
    Publishes LIMBOFILES in Release mode. By default the package is self-contained (includes .NET, ~70 MB
    download from nuget.org the first time) so it runs on any 64-bit Windows 10 (version 2004 or newer) or 11 PC.
    Use -FrameworkDependent for a small package that needs the ".NET 10 Desktop Runtime" installed.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File installer\build-installer.ps1
#>
param(
    [string]$OutDir = (Join-Path $env:USERPROFILE 'LIMBOFILES-dev-build\setup'),
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repo 'src\LimboFiles.App\LimboFiles.App.csproj'
$package = Join-Path $OutDir 'LIMBOFILES-Setup'
$appDir = Join-Path $package 'app'

if (Test-Path $package) { Remove-Item $package -Recurse -Force }
New-Item -ItemType Directory -Path $appDir -Force | Out-Null

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }
Write-Host "Publishing LIMBOFILES (self-contained: $selfContained)…"
dotnet publish $project -c Release -r win-x64 --self-contained $selfContained -o $appDir -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)." }
if (-not (Test-Path (Join-Path $appDir 'LIMBOFILES.exe'))) { throw 'LIMBOFILES.exe is missing from the publish output.' }

Copy-Item (Join-Path $PSScriptRoot 'Install.ps1') $package
Copy-Item (Join-Path $PSScriptRoot 'Uninstall.ps1') $appDir      # installed next to the app
Copy-Item (Join-Path $PSScriptRoot 'Install LIMBOFILES.cmd') $package
Copy-Item (Join-Path $PSScriptRoot 'README-INSTALL.txt') $package
Copy-Item (Join-Path $repo 'THIRD_PARTY_NOTICES.md') $package

$version = (Get-Item (Join-Path $appDir 'LIMBOFILES.exe')).VersionInfo.ProductVersion -replace '\+.*$', ''   # drop the git commit suffix (e.g. 0.2.0+cda71d9…)
Set-Content -Path (Join-Path $package 'version.txt') -Value $version -Encoding UTF8

$zip = Join-Path $OutDir "LIMBOFILES-Setup-$($version -replace '[^0-9A-Za-z.\-]','_').zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $package -DestinationPath $zip
$size = [math]::Round(((Get-ChildItem $package -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
Write-Host ""
Write-Host "Setup folder: $package ($size MB)"
Write-Host "Setup zip:    $zip"
