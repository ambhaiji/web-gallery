<#
.SYNOPSIS
    Publishes and installs Web Gallery (WinUI 3 Admin + Tray app + headless HTTPS server)
    into %LOCALAPPDATA%\Programs\WebGallery with persistent data in %LOCALAPPDATA%\WebGallery.

.PARAMETER Launch
    Launch Web Gallery Admin immediately after installing.

.PARAMETER StartWithWindows
    Register Web Gallery Admin to start minimized to the System Tray when you sign in.

.PARAMETER SkipFirewall
    Skip checking/adding Windows Firewall rules for the installed server binary.
#>
param(
    [switch]$Launch,
    [switch]$StartWithWindows,
    [switch]$SkipFirewall
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$serverProj = Join-Path $repoRoot 'server\WebGallery.csproj'
$desktopProj = Join-Path $repoRoot 'desktop\WebGalleryApp.csproj'

$installRoot = Join-Path $env:LOCALAPPDATA 'Programs\WebGallery'
$installServerDir = Join-Path $installRoot 'server'
$dataDir = Join-Path $env:LOCALAPPDATA 'WebGallery'

Write-Host "Installing Web Gallery to $installRoot ..." -ForegroundColor Cyan

# 1. Stop any running instances so files aren't locked
foreach ($procName in @('WebGalleryApp', 'WebGallery')) {
    $procs = Get-Process -Name $procName -ErrorAction SilentlyContinue
    if ($procs) {
        Write-Host "Stopping running $procName..."
        $procs | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 500
    }
}

# 2. Publish WinUI 3 Admin + Tray App (Release, x64, WinAppSDK self-contained)
Write-Host "Publishing WinUI 3 Admin app (Release, win-x64)..."
New-Item -ItemType Directory -Force $installRoot | Out-Null
& dotnet publish $desktopProj -c Release -r win-x64 --no-self-contained `
    -p:Platform=x64 `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -o $installRoot --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "Failed to publish WebGalleryApp." }

# 3. Publish headless ASP.NET Core Server (Release, win-x64, includes wwwroot)
Write-Host "Publishing Web Gallery server (Release, win-x64)..."
New-Item -ItemType Directory -Force $installServerDir | Out-Null
& dotnet publish $serverProj -c Release -r win-x64 --no-self-contained `
    -o $installServerDir --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "Failed to publish WebGallery server." }

# Copy uninstall script alongside installed binaries so Settings -> Installed Apps can run it
Copy-Item (Join-Path $PSScriptRoot 'uninstall-app.ps1') (Join-Path $installRoot 'uninstall-app.ps1') -Force

# 4. Create persistent AppData directory and migrate existing server/.env & server/certs once
New-Item -ItemType Directory -Force $dataDir | Out-Null
$repoEnv = Join-Path $repoRoot 'server\.env'
$targetEnv = Join-Path $dataDir '.env'
if ((Test-Path $repoEnv) -and -not (Test-Path $targetEnv)) {
    Copy-Item $repoEnv $targetEnv
    Write-Host "Migrated existing .env to $targetEnv" -ForegroundColor Green
}

$repoCerts = Join-Path $repoRoot 'server\certs'
$targetCerts = Join-Path $dataDir 'certs'
if ((Test-Path $repoCerts) -and -not (Test-Path (Join-Path $targetCerts 'webgallery-ca.pfx'))) {
    New-Item -ItemType Directory -Force $targetCerts | Out-Null
    Copy-Item (Join-Path $repoCerts '*') $targetCerts -Recurse -Force
    Write-Host "Migrated existing Local Root CA and client certificates to $targetCerts" -ForegroundColor Green
}

# 5. Start Menu shortcut
$appExe = Join-Path $installRoot 'WebGalleryApp.exe'
$iconPath = Join-Path $installRoot 'Assets\webgallery.ico'
$startMenuDir = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs'
$shortcutPath = Join-Path $startMenuDir 'Web Gallery.lnk'
$wsh = New-Object -ComObject WScript.Shell
$lnk = $wsh.CreateShortcut($shortcutPath)
$lnk.TargetPath = $appExe
$lnk.WorkingDirectory = $installRoot
$lnk.IconLocation = "$iconPath,0"
$lnk.Description = "Web Gallery Admin & Media Server"
$lnk.Save()

# 6. Register in Windows Settings -> Apps -> Installed Apps (per-user, no admin required)
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WebGallery'
New-Item -Path $uninstallKey -Force | Out-Null
Set-ItemProperty -Path $uninstallKey -Name 'DisplayName' -Value 'Web Gallery'
Set-ItemProperty -Path $uninstallKey -Name 'DisplayVersion' -Value '2.0.0'
Set-ItemProperty -Path $uninstallKey -Name 'Publisher' -Value 'Web Gallery'
Set-ItemProperty -Path $uninstallKey -Name 'DisplayIcon' -Value $iconPath
Set-ItemProperty -Path $uninstallKey -Name 'InstallLocation' -Value $installRoot
Set-ItemProperty -Path $uninstallKey -Name 'NoModify' -Value 1 -Type DWord
Set-ItemProperty -Path $uninstallKey -Name 'NoRepair' -Value 1 -Type DWord
$uninstallCmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$installRoot\uninstall-app.ps1`""
Set-ItemProperty -Path $uninstallKey -Name 'UninstallString' -Value $uninstallCmd

# 7. Optional Startup registration
if ($StartWithWindows) {
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' `
        -Name 'WebGalleryAdmin' -Value "`"$appExe`" --minimized"
    Write-Host "Enabled Start with Windows (minimized to System Tray)." -ForegroundColor Green
}

# 8. Windows Firewall rule guidance / auto-setup if elevated
$serverExe = Join-Path $installServerDir 'WebGallery.exe'
if (-not $SkipFirewall) {
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    if ($isAdmin) {
        foreach ($proto in @('TCP', 'UDP')) {
            $ruleName = "WebGallery Installed ($proto)"
            $existing = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
            if (-not $existing) {
                New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Action Allow `
                    -Protocol $proto -Program $serverExe | Out-Null
            }
        }
        Write-Host "Added Windows Firewall inbound TCP/UDP rules for $serverExe" -ForegroundColor Green
    } else {
        Write-Host ""
        Write-Host "Firewall note (one-time, run in elevated PowerShell for LAN/phone access):" -ForegroundColor Yellow
        Write-Host "  New-NetFirewallRule -DisplayName 'WebGallery Installed (TCP)' -Direction Inbound -Action Allow -Protocol TCP -Program '$serverExe'"
        Write-Host "  New-NetFirewallRule -DisplayName 'WebGallery Installed (UDP)' -Direction Inbound -Action Allow -Protocol UDP -Program '$serverExe'"
    }
}

Write-Host ""
Write-Host "Web Gallery installed successfully!" -ForegroundColor Green
Write-Host "  App binary : $appExe"
Write-Host "  Server bin : $serverExe"
Write-Host "  Data dir   : $dataDir"
Write-Host "  Start Menu : $shortcutPath"

if ($Launch) {
    Start-Process -FilePath $appExe -WorkingDirectory $installRoot
}
