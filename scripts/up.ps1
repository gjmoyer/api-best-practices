#Requires -Version 5.1
<#
.SYNOPSIS
  Bootstraps secrets, certificates, and the Keycloak realm, then starts the stack (PowerShell twin of up.sh).
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File ./scripts/up.ps1
#>

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root
$DotEnvPath = Join-Path $Root '.env'
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function New-HexSecret {
    param([int]$ByteCount)
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $bytes = New-Object byte[] $ByteCount
        $rng.GetBytes($bytes)
        return ([System.BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant())
    }
    finally { $rng.Dispose() }
}

function Test-SecretPresent {
    param([string]$Key)
    if (-not (Test-Path $DotEnvPath)) { return $false }
    foreach ($line in (Get-Content -Path $DotEnvPath)) {
        if ($line -match "^$([regex]::Escape($Key))=.+") { return $true }
    }
    return $false
}

function Ensure-Secret {
    param([string]$Key, [int]$ByteCount)
    if (-not (Test-SecretPresent $Key)) {
        [System.IO.File]::AppendAllText($DotEnvPath, "$Key=$(New-HexSecret $ByteCount)`n", $utf8NoBom)
    }
}

if (-not (Test-Path $DotEnvPath)) {
    $lines = @(
        'KEYCLOAK_ADMIN_USERNAME=admin'
        "KEYCLOAK_ADMIN_PASSWORD=$(New-HexSecret 16)"
        "RECORDS_READER_SECRET=$(New-HexSecret 24)"
        "RECORDS_READER_LIMITED_SECRET=$(New-HexSecret 24)"
        "RECORDS_WRITER_SECRET=$(New-HexSecret 24)"
        "RECORDS_NO_SCOPE_SECRET=$(New-HexSecret 24)"
    )
    [System.IO.File]::WriteAllText($DotEnvPath, (($lines -join "`n") + "`n"), $utf8NoBom)
    Write-Host "Created .env with development-only secrets."
}

Ensure-Secret 'KEYCLOAK_ADMIN_PASSWORD' 24
Ensure-Secret 'RECORDS_READER_SECRET' 24
Ensure-Secret 'RECORDS_READER_LIMITED_SECRET' 24
Ensure-Secret 'RECORDS_WRITER_SECRET' 24
Ensure-Secret 'RECORDS_NO_SCOPE_SECRET' 24

# Called scripts use return/throw rather than exit, so failures stop this script
# without killing the caller's host session.
& (Join-Path $PSScriptRoot 'gen-certs.ps1')
& (Join-Path $PSScriptRoot 'render-realm.ps1')

docker compose up --build -d
if ($LASTEXITCODE -ne 0) { throw "docker compose up failed with exit code $LASTEXITCODE." }

$curl = if (Get-Command curl.exe -ErrorAction SilentlyContinue) { 'curl.exe' } else { 'curl' }

Write-Host "Waiting for gateway readiness..."
$ready = $false
foreach ($attempt in 1..120) {
    & $curl -fsS 'http://localhost:8090/health/ready' | Out-Null
    if ($LASTEXITCODE -eq 0) { $ready = $true; break }
    Start-Sleep -Seconds 2
}

if (-not $ready) {
    [Console]::Error.WriteLine("Gateway did not become ready. Recent logs:")
    docker compose logs --tail=120
    throw "Gateway did not become ready within 120 attempts."
}

Write-Host ""
Write-Host "Gateway:  http://localhost:8090"
Write-Host "OpenAPI:  http://localhost:8090/openapi/v1.json"
Write-Host "Keycloak: http://localhost:8081 (dev-only realm: api-showcase)"
Write-Host ""
Write-Host "Get a read token:   ./scripts/get-token.ps1 records-reader"
Write-Host "Get a write token:  ./scripts/get-token.ps1 records-writer"
Write-Host 'Call the API:       curl.exe -s http://localhost:8090/v1/persons/PER-000001 -H "Authorization: Bearer $TOKEN"'
