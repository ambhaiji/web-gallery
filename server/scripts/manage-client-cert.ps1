<#
.SYNOPSIS
    Issues, lists, revokes, or locally installs Mutual TLS (mTLS) client .p12 certificates for Web Gallery.

.EXAMPLE
    .\manage-client-cert.ps1 -Issue "Abbas-PC" -InstallLocal
    .\manage-client-cert.ps1 -Issue "Abbas-Phone"
    .\manage-client-cert.ps1 -List
    .\manage-client-cert.ps1 -Revoke "Abbas-Phone"
#>
param(
    [string]$Issue,
    [string]$Revoke,
    [switch]$List,
    [string]$Password,
    [int]$Days = 1095,
    [switch]$InstallLocal
)

$ErrorActionPreference = 'Stop'
$serverDir = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$releaseExe = Join-Path $serverDir 'bin\Release\net10.0-windows\WebGallery.exe'
$debugExe = Join-Path $serverDir 'bin\Debug\net10.0-windows\WebGallery.exe'
$exePath = if (Test-Path $releaseExe) { $releaseExe } else { $debugExe }

function Invoke-WebGalleryCli([string[]]$CliArgs) {
    Push-Location $serverDir
    try {
        if (Test-Path $exePath) {
            & $exePath @CliArgs
        } else {
            & dotnet run --no-launch-profile -- @CliArgs
        }
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    } finally {
        Pop-Location
    }
}

if ($List) {
    Invoke-WebGalleryCli @('--list-clients')
    exit 0
}

if ($Revoke) {
    Invoke-WebGalleryCli @('--revoke-client', $Revoke)
    exit 0
}

if ($Issue) {
    $pwdPlain = $Password
    if (-not $pwdPlain) {
        $sec = Read-Host -Prompt "Enter an export PIN/password for '$Issue' (.p12 import requires one on iOS/Android)" -AsSecureString
        $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($sec)
        try { $pwdPlain = [System.Runtime.InteropServices.Marshal]::PtrToStringAuto($bstr) }
        finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    }

    $output = Invoke-WebGalleryCli @('--issue-client', $Issue, '--password', $pwdPlain, '--days', "$Days")
    $output | ForEach-Object { Write-Host $_ }

    if ($InstallLocal) {
        $line = $output | Where-Object { $_ -match 'PKCS#12 file\s*:\s*(.+)$' } | Select-Object -First 1
        if ($line -and $line -match 'PKCS#12 file\s*:\s*(.+)$') {
            $p12 = $Matches[1].Trim()
            $secPwd = ConvertTo-SecureString -String $pwdPlain -Force -AsPlainText
            Import-PfxCertificate -FilePath $p12 -CertStoreLocation Cert:\CurrentUser\My -Password $secPwd | Out-Null
            Write-Host ""
            Write-Host "Installed client certificate into Windows CurrentUser\My."
            Write-Host "Restart Chrome/Edge if open; when visiting https://webgallery.local:5211 select '$Issue'."
        }
    }
    exit 0
}

Write-Host "Usage:"
Write-Host "  .\manage-client-cert.ps1 -Issue `"My-PC`" -InstallLocal"
Write-Host "  .\manage-client-cert.ps1 -Issue `"My-Phone`""
Write-Host "  .\manage-client-cert.ps1 -List"
Write-Host "  .\manage-client-cert.ps1 -Revoke `"My-Phone`""
