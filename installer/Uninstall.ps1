<#
.SYNOPSIS
    Removes LIMBOFILES (program, shortcuts, Settings → Apps entry, start-with-Windows entry).

.DESCRIPTION
    Your stored files in %LOCALAPPDATA%\LIMBOFILES are KEPT unless you pass -RemoveData and confirm it,
    so uninstalling never deletes anything you still need.
#>
param(
    [string]$InstallDir = $PSScriptRoot,
    [switch]$RemoveData,
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
function Say($text) { if (-not $Quiet) { Write-Host $text } }

if (-not (Test-Path (Join-Path $InstallDir 'LIMBOFILES.exe'))) { throw "No LIMBOFILES installation found in '$InstallDir'." }
if (Get-Process LIMBOFILES -ErrorAction SilentlyContinue) {
    throw 'LIMBOFILES is running. Exit it first (tray icon → Exit, or close the window), then uninstall again.'
}

foreach ($folder in @([Environment]::GetFolderPath('Programs'), [Environment]::GetFolderPath('Desktop'))) {
    $link = Join-Path $folder 'LIMBOFILES.lnk'
    if (Test-Path $link) {
        $target = (New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath
        if ($target -like "$InstallDir*") { Remove-Item $link -Force; Say "Removed shortcut $link" }
    }
}

$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$value = (Get-ItemProperty $run -Name LIMBOFILES -ErrorAction SilentlyContinue).LIMBOFILES
if ($value -and $value -like "*$InstallDir*") { Remove-ItemProperty $run -Name LIMBOFILES; Say 'Removed "start with Windows".' }
# LIMBOFILES' own small marker ("start with Windows" was offered once); a reinstall offers it again.
if (Test-Path 'HKCU:\Software\LIMBOFILES') { Remove-Item 'HKCU:\Software\LIMBOFILES' -Recurse -Force }

$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\LIMBOFILES'
if ((Get-ItemProperty $key -ErrorAction SilentlyContinue).InstallLocation -eq $InstallDir) { Remove-Item $key -Recurse -Force; Say 'Removed from Settings → Apps.' }

# The script lives inside the folder it removes: delete the files, then the folder once PowerShell has let go.
Get-ChildItem $InstallDir -Force | Where-Object Name -ne 'Uninstall.ps1' | Remove-Item -Recurse -Force
Start-Process -WindowStyle Hidden cmd.exe -ArgumentList "/c timeout /t 2 /nobreak >nul & rmdir /s /q `"$InstallDir`""
Say "LIMBOFILES was removed from $InstallDir."

$data = Join-Path $env:LOCALAPPDATA 'LIMBOFILES'
if ($RemoveData -and (Test-Path $data)) {
    $answer = Read-Host "Also delete ALL files stored in LIMBOFILES ($data)? This can't be undone. Type DELETE to confirm"
    if ($answer -ceq 'DELETE') { Remove-Item $data -Recurse -Force; Say 'Stored files deleted.' }
    else { Say "Kept your stored files in $data." }
} elseif (Test-Path $data) {
    Say "Your stored files were kept in $data. Delete that folder yourself if you no longer need them."
}
