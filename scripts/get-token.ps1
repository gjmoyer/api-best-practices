#Requires -Version 5.1
<#
.SYNOPSIS
  Gets a client-credentials access token for a local client (PowerShell twin of get-token.sh).
  Prints only the token, so callers can capture it: $TOKEN = ./scripts/get-token.ps1 records-reader
.EXAMPLE
  ./scripts/get-token.ps1 records-reader
#>
param([Parameter(Position = 0)][string]$Client = 'records-reader')

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot

function Read-DotEnv {
    $map = @{}
    foreach ($line in (Get-Content -Path (Join-Path $Root '.env'))) {
        $trimmed = $line.Trim()
        if ($trimmed -eq '' -or $trimmed.StartsWith('#')) { continue }
        $idx = $trimmed.IndexOf('=')
        if ($idx -gt 0) { $map[$trimmed.Substring(0, $idx).Trim()] = $trimmed.Substring($idx + 1) }
    }
    return $map
}

if (-not (Test-Path (Join-Path $Root '.env'))) {
    throw ".env is missing. Run scripts/up.ps1 first."
}

$secretByClient = @{
    'records-reader'         = 'RECORDS_READER_SECRET'
    'records-reader-limited' = 'RECORDS_READER_LIMITED_SECRET'
    'records-writer'         = 'RECORDS_WRITER_SECRET'
    'records-no-scope'       = 'RECORDS_NO_SCOPE_SECRET'
}

if (-not $secretByClient.ContainsKey($Client)) {
    throw "Unknown client '$Client'. Use records-reader, records-reader-limited, records-writer, or records-no-scope."
}

$envMap = Read-DotEnv
$secretName = $secretByClient[$Client]
$secret = $envMap[$secretName]
if ([string]::IsNullOrWhiteSpace($secret)) { throw "$secretName is empty in .env." }

$body = @{
    grant_type    = 'client_credentials'
    client_id     = $Client
    client_secret = $secret
}

$response = Invoke-RestMethod -Method Post `
    -Uri 'http://localhost:8081/realms/api-showcase/protocol/openid-connect/token' `
    -Body $body -ContentType 'application/x-www-form-urlencoded'

Write-Output $response.access_token
