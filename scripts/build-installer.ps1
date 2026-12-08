<#
.SYNOPSIS
    Builds distributable Windows x64 release artifacts in dist/:
      - WebGallery-Setup-v<Version>-win-x64.exe  (Inno Setup 6 installer, self-contained)
      - WebGallery-v<Version>-win-x64-portable.zip
      - SHA256SUMS.txt

.PARAMETER Version
    Release version string without leading "v" (default: 2.0.0).

.PARAMETER FrameworkDependent
    Build smaller artifacts that require .NET 10 Desktop/ASP.NET Core runtimes installed.
    Default is self-contained (zero prerequisites for end users).
#>
param(
    [string]$Version = '2.0.0',
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$distDir = Join-Path $repoRoot 'dist'
$stageDir = Join-Path $distDir 'stage'
$stageServerDir = Join-Path $stageDir 'server'

$desktopProj = Join-Path $repoRoot 'desktop\WebGalleryApp.csproj'
$serverProj = Join-Path $repoRoot 'server\WebGallery.csproj'
$issFile = Join-Path $repoRoot 'installer\WebGallery.iss'

$selfContainedArg = if ($FrameworkDependent) { '--no-self-contained' } else { '--self-contained' }

Write-Host "Building Web Gallery v$Version release artifacts ($selfContainedArg)..." -ForegroundColor Cyan

if (Test-Path $stageDir) { Remove-Item -Recurse -Force $stageDir }
New-Item -ItemType Directory -Force $stageDir, $stageServerDir | Out-Null

# 1. Publish WinUI 3 Admin & System Tray App
Write-Host "Publishing WinUI 3 Admin app..."
& dotnet publish $desktopProj -c Release -r win-x64 $selfContainedArg `
    -p:Platform=x64 `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -p:Version=$Version `
    -o $stageDir --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "Failed to publish WebGalleryApp." }

# 2. Publish headless ASP.NET Core Server
Write-Host "Publishing headless WebGallery server..."
& dotnet publish $serverProj -c Release -r win-x64 $selfContainedArg `
    -p:Version=$Version `
    -o $stageServerDir --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "Failed to publish WebGallery server." }

# Strip any leftover PDBs from third-party packages in Release
Get-ChildItem -Path $stageDir -Filter '*.pdb' -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

# 3. Build portable ZIP
$zipPath = Join-Path $distDir "WebGallery-v$Version-win-x64-portable.zip"
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
Write-Host "Creating portable ZIP: $zipPath"
$sevenZip = Get-Command '7z' -ErrorAction SilentlyContinue
if ($sevenZip) {
    Push-Location $stageDir
    try {
        & $sevenZip.Source a -tzip -mx=9 $zipPath '*' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "7z failed to create portable zip." }
    } finally {
        Pop-Location
    }
} else {
    Compress-Archive -Path (Join-Path $stageDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
}

# 4. Build Inno Setup .exe installer
$isccCandidates = @(
    (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    (Get-Command 'iscc' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
    'C:\Program Files\Inno Setup 6\ISCC.exe',
    'C:\Program Files (x86)\Inno Setup 7\ISCC.exe',
    'C:\Program Files\Inno Setup 7\ISCC.exe',
    (Join-Path $env:USERPROFILE 'scoop\apps\inno-setup\current\ISCC.exe'),
    (Join-Path $env:USERPROFILE 'scoop\apps\innosetup\current\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
) | Where-Object { $_ -and (Test-Path $_) }

$iscc = $isccCandidates | Select-Object -First 1
$exePath = Join-Path $distDir "WebGallery-Setup-v$Version-win-x64.exe"
if ($iscc) {
    Write-Host "Compiling Windows Setup installer with Inno Setup ($iscc)..."
    & $iscc "/DAppVersion=$Version" "/DStageDir=$stageDir" "/DOutDir=$distDir" $issFile
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }
} else {
    Write-Warning "Inno Setup (ISCC.exe) not found. Skipping Setup .exe (portable ZIP was created)."
}

# 5. Generate SHA256SUMS.txt
$artifacts = @()
if (Test-Path $exePath) { $artifacts += Get-Item $exePath }
if (Test-Path $zipPath) { $artifacts += Get-Item $zipPath }

$sumsPath = Join-Path $distDir 'SHA256SUMS.txt'
$sumLines = foreach ($f in $artifacts) {
    $h = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $($f.Name)"
}
Set-Content -Path $sumsPath -Value $sumLines -Encoding Ascii

Write-Host ""
Write-Host "Release artifacts ready in ${distDir}:" -ForegroundColor Green
foreach ($f in $artifacts) {
    $mb = [Math]::Round($f.Length / 1MB, 1)
    Write-Host ("  {0} ({1} MB)" -f $f.Name, $mb)
}
Write-Host "  SHA256SUMS.txt"
