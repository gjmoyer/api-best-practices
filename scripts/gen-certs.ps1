#Requires -Version 5.1
<#
.SYNOPSIS
  Generates the local development CA and leaf certificates (PowerShell twin of gen-certs.sh).
.EXAMPLE
  ./scripts/gen-certs.ps1
  ./scripts/gen-certs.ps1 -Force
#>
param([switch]$Force)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Certs = Join-Path $Root 'certs'

if ((Test-Path (Join-Path $Certs 'ca.crt')) -and -not $Force) {
    Write-Host "Certificates already exist in $Certs (use -Force to regenerate)."
    return
}

if (-not (Get-Command openssl -ErrorAction SilentlyContinue)) {
    throw "openssl is required. Install it with 'winget install OpenSSL.OpenSSL' or Git for Windows, then reopen PowerShell."
}

function Invoke-OpenSsl {
    param([string[]]$Arguments)
    & openssl @Arguments
    if ($LASTEXITCODE -ne 0) { throw "openssl failed with exit code $LASTEXITCODE." }
}

New-Item -ItemType Directory -Force -Path $Certs | Out-Null
$Tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("apishowcase-certs-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $Tmp | Out-Null

try {
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $serverExt = "basicConstraints=CA:FALSE`nkeyUsage=critical,digitalSignature,keyEncipherment`nextendedKeyUsage=serverAuth`nsubjectAltName=DNS:upstream,DNS:localhost,IP:127.0.0.1`n"
    $clientExt = "basicConstraints=CA:FALSE`nkeyUsage=critical,digitalSignature,keyEncipherment`nextendedKeyUsage=clientAuth`nsubjectAltName=DNS:gateway,DNS:localhost`n"
    [System.IO.File]::WriteAllText((Join-Path $Tmp 'server.ext'), $serverExt, $utf8NoBom)
    [System.IO.File]::WriteAllText((Join-Path $Tmp 'client.ext'), $clientExt, $utf8NoBom)

    $caKey = Join-Path $Certs 'ca.key'
    $caCrt = Join-Path $Certs 'ca.crt'
    Invoke-OpenSsl @('req', '-x509', '-newkey', 'rsa:2048', '-sha256', '-nodes', '-days', '3650',
        '-keyout', $caKey, '-out', $caCrt, '-subj', '/CN=API Showcase Dev CA',
        '-addext', 'basicConstraints=critical,CA:TRUE', '-addext', 'keyUsage=critical,keyCertSign,cRLSign')

    $upKey = Join-Path $Certs 'upstream.key'
    $upCrt = Join-Path $Certs 'upstream.crt'
    $upCsr = Join-Path $Tmp 'upstream.csr'
    Invoke-OpenSsl @('req', '-new', '-newkey', 'rsa:2048', '-sha256', '-nodes',
        '-keyout', $upKey, '-out', $upCsr, '-subj', '/CN=upstream')
    Invoke-OpenSsl @('x509', '-req', '-in', $upCsr, '-CA', $caCrt, '-CAkey', $caKey,
        '-CAcreateserial', '-out', $upCrt, '-days', '825', '-sha256', '-extfile', (Join-Path $Tmp 'server.ext'))

    $gwKey = Join-Path $Certs 'gateway.key'
    $gwCrt = Join-Path $Certs 'gateway.crt'
    $gwCsr = Join-Path $Tmp 'gateway.csr'
    Invoke-OpenSsl @('req', '-new', '-newkey', 'rsa:2048', '-sha256', '-nodes',
        '-keyout', $gwKey, '-out', $gwCsr, '-subj', '/CN=gateway')
    Invoke-OpenSsl @('x509', '-req', '-in', $gwCsr, '-CA', $caCrt, '-CAkey', $caKey,
        '-CAcreateserial', '-out', $gwCrt, '-days', '825', '-sha256', '-extfile', (Join-Path $Tmp 'client.ext'))

    # No chmod step: Windows ACLs replace Unix modes, and these keys stay local and dev-only.
    Remove-Item -Force -ErrorAction SilentlyContinue (Join-Path $Certs 'ca.srl')
    Get-ChildItem -Path $Certs -Filter '*.csr' -ErrorAction SilentlyContinue | Remove-Item -Force

    Write-Host "Generated development certificates in $Certs"
}
finally {
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $Tmp
}
