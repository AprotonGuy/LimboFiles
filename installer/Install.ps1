<#
.SYNOPSIS
    Installs LIMBOFILES for the current Windows user (no administrator rights needed).

.DESCRIPTION
    Copies the app to %LOCALAPPDATA%\Programs\LIMBOFILES, adds a Start menu shortcut (and optionally a desktop
    shortcut) and an entry under Settings → Apps so it can be uninstalled like any other app.
    Your stored files live separately in %LOCALAPPDATA%\LIMBOFILES and are never touched by installing or updating.
#>
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\LIMBOFILES'),
    [switch]$DesktopShortcut,
    [switch]$NoShortcuts,
    [switch]$NoRegistry,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'app'
$exeName = 'LIMBOFILES.exe'

function Say($text) { if (-not $Quiet) { Write-Host $text } }

if (-not (Test-Path (Join-Path $source $exeName))) { throw "The setup is incomplete: '$source\$exeName' is missing." }
if (Get-Process LIMBOFILES -ErrorAction SilentlyContinue) {
    throw 'LIMBOFILES is running. Exit it first (tray icon → Exit, or close the window), then run the installer again.'
}

# Only ever replace a folder that is empty or already holds LIMBOFILES — never someone else's files.
if (Test-Path $InstallDir) {
    $existing = Get-ChildItem $InstallDir -Force
    if ($existing.Count -gt 0 -and -not (Test-Path (Join-Path $InstallDir $exeName))) {
        throw "'$InstallDir' already contains other files. Choose another folder with -InstallDir."
    }
    Say 'Updating the existing installation…'
    Get-ChildItem $InstallDir -Force | Remove-Item -Recurse -Force
} else {
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
}

Say "Copying LIMBOFILES to $InstallDir …"
Copy-Item (Join-Path $source '*') $InstallDir -Recurse -Force
$exe = Join-Path $InstallDir $exeName
$version = (Get-Item $exe).VersionInfo.ProductVersion

if (-not $NoShortcuts) {
    $shell = New-Object -ComObject WScript.Shell
    $targets = @([Environment]::GetFolderPath('Programs'))
    if ($DesktopShortcut) { $targets += [Environment]::GetFolderPath('Desktop') }
    foreach ($folder in $targets) {
        $link = $shell.CreateShortcut((Join-Path $folder 'LIMBOFILES.lnk'))
        $link.TargetPath = $exe
        $link.WorkingDirectory = $InstallDir
        $link.Description = 'LIMBOFILES — temporary file vault'
        $link.IconLocation = "$exe,0"
        $link.Save()
        Say "Shortcut: $folder\LIMBOFILES.lnk"
    }
}

if (-not $NoRegistry) {
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LIMBOFILES'
    New-Item -Path $key -Force | Out-Null
    $uninstall = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\Uninstall.ps1`""
    $sizeKb = [int](((Get-ChildItem $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum) / 1KB)
    Set-ItemProperty $key -Name DisplayName -Value 'LIMBOFILES'
    Set-ItemProperty $key -Name DisplayVersion -Value $version
    Set-ItemProperty $key -Name Publisher -Value 'LIMBOFILES'
    Set-ItemProperty $key -Name InstallLocation -Value $InstallDir
    Set-ItemProperty $key -Name DisplayIcon -Value "$exe,0"
    Set-ItemProperty $key -Name UninstallString -Value $uninstall
    Set-ItemProperty $key -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty $key -Name NoRepair -Value 1 -Type DWord
    Set-ItemProperty $key -Name EstimatedSize -Value $sizeKb -Type DWord
    Say 'Added to Settings → Apps (for uninstalling).'
}

Say ""
Say "LIMBOFILES $version is installed. Start it from the Start menu."
Say "Your files are stored in $env:LOCALAPPDATA\LIMBOFILES (kept when you update or uninstall)."
