# Tempo Desktop Sync - One-Click Installer
$ErrorActionPreference = "Stop"

$installDir = Join-Path $env:LOCALAPPDATA "Programs\TempoDesktop"
$sourceDir = if (Test-Path "$PSScriptRoot\..\publish\TempoDesktop.exe") {
    Resolve-Path "$PSScriptRoot\..\publish"
} else {
    $PSScriptRoot
}

Write-Host "Installing Tempo Desktop Sync to $installDir..."
if (-not (Test-Path $installDir)) {
    New-Item -ItemType Directory -Path $installDir -Force | Out-Null
}

Copy-Item -Path "$sourceDir\*" -Destination $installDir -Recurse -Force

$exePath = Join-Path $installDir "TempoDesktop.exe"
$iconPath = Join-Path $installDir "Assets\tempo_icon.ico"

# Create Desktop Shortcut
$wscript = New-Object -ComObject WScript.Shell
$desktop = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::Desktop)
$shortcutPath = Join-Path $desktop "Tempo Desktop Sync.lnk"
$shortcut = $wscript.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exePath
$shortcut.WorkingDirectory = $installDir
if (Test-Path $iconPath) {
    $shortcut.IconLocation = "$iconPath,0"
}
$shortcut.Save()

# Create Start Menu Shortcut
$startMenu = [System.Environment]::GetFolderPath([System.Environment+SpecialFolder]::StartMenu)
$programsDir = Join-Path $startMenu "Programs"
$startShortcutPath = Join-Path $programsDir "Tempo Desktop Sync.lnk"
$startShortcut = $wscript.CreateShortcut($startShortcutPath)
$startShortcut.TargetPath = $exePath
$startShortcut.WorkingDirectory = $installDir
if (Test-Path $iconPath) {
    $startShortcut.IconLocation = "$iconPath,0"
}
$startShortcut.Save()

Write-Host "Installation completed successfully!"
Write-Host "Shortcuts created on Desktop and Start Menu."
