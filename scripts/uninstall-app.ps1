<#
.SYNOPSIS
    Uninstalls Web Gallery from %LOCALAPPDATA%\Programs\WebGallery.
    Preserves %LOCALAPPDATA%\WebGallery (.env and certificates) unless -PurgeData is specified.
#>
param(
    [switch]$PurgeData
)

$ErrorActionPreference = 'Stop'

$installRoot = Join-Path $env:LOCALAPPDATA 'Programs\WebGallery'
$dataDir = Join-Path $env:LOCALAPPDATA 'WebGallery'
$shortcutPath = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Web Gallery.lnk'

foreach ($procName in @('WebGalleryApp', 'WebGallery')) {
    Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 400

Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'WebGalleryAdmin' -ErrorAction SilentlyContinue
Remove-Item -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WebGallery' -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -Path $shortcutPath -Force -ErrorAction SilentlyContinue

if (Test-Path $installRoot) {
    Remove-Item -Path $installRoot -Recurse -Force
    Write-Host "Removed application binaries: $installRoot"
}

if ($PurgeData -and (Test-Path $dataDir)) {
    Remove-Item -Path $dataDir -Recurse -Force
    Write-Host "Purged persistent data and certificates: $dataDir"
} elseif (Test-Path $dataDir) {
    Write-Host "Preserved configuration and certificates in: $dataDir (re-run with -PurgeData to remove)" -ForegroundColor Yellow
}

Write-Host "Web Gallery uninstalled." -ForegroundColor Green
