<#
.SYNOPSIS
    Installs (or removes) Web Gallery's Private Local Root CA in the Windows CurrentUser Trusted Root store.
    No Administrator privileges required. Immediately trusted by Chrome, Edge, and Windows (and Firefox with
    enterprise roots enabled).

.EXAMPLE
    .\trust-local-ca.ps1
    .\trust-local-ca.ps1 -Uninstall
#>
param(
    [string]$CaPath = (Join-Path $PSScriptRoot '..\certs\webgallery-ca.crt'),
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'

if ($Uninstall) {
    $removed = Get-ChildItem Cert:\CurrentUser\Root | Where-Object { $_.Subject -like '*CN=Web Gallery Local Root CA*' }
    if (-not $removed) {
        Write-Host 'No Web Gallery Local Root CA found in CurrentUser\Root.'
        exit 0
    }
    foreach ($c in $removed) {
        Remove-Item -Path $c.PSPath -Force
        Write-Host "Removed CA ($($c.Thumbprint)) from CurrentUser\Root."
    }
    exit 0
}

$fullPath = (Resolve-Path $CaPath -ErrorAction Stop).Path
$cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($fullPath)

$existing = Get-ChildItem Cert:\CurrentUser\Root | Where-Object { $_.Thumbprint -eq $cert.Thumbprint }
if ($existing) {
    Write-Host "Web Gallery Local Root CA is already trusted (Thumbprint: $($cert.Thumbprint))."
    exit 0
}

Import-Certificate -FilePath $fullPath -CertStoreLocation Cert:\CurrentUser\Root | Out-Null
Write-Host "Trusted Web Gallery Local Root CA in CurrentUser\Root."
Write-Host "  Subject:    $($cert.Subject)"
Write-Host "  Thumbprint: $($cert.Thumbprint)"
Write-Host "  Valid to:   $($cert.NotAfter.ToString('yyyy-MM-dd'))"
Write-Host ""
Write-Host "Restart Chrome/Edge/Firefox if open, then open https://localhost:5211"
