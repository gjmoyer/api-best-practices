#Requires -Version 5.1
<#
.SYNOPSIS
  Runs the end-to-end smoke checks against the running stack (PowerShell twin of smoke.sh).
.EXAMPLE
  ./scripts/smoke.ps1
#>

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

$BaseUrl = if ($env:GATEWAY_URL) { $env:GATEWAY_URL } else { 'http://localhost:8090' }
$curl = if (Get-Command curl.exe -ErrorAction SilentlyContinue) { 'curl.exe' } else { 'curl' }
$nullDevice = if ($env:OS -eq 'Windows_NT') { 'NUL' } else { '/dev/null' }

function Get-HttpStatus {
    param([string[]]$CurlArgs)
    $code = & $curl -s -o $nullDevice -w '%{http_code}' @CurlArgs
    return ($code | Out-String).Trim()
}

function Assert-Status {
    param([string]$Name, [string]$Expected, [string]$Actual)
    if ($Actual -ne $Expected) { throw "FAIL: $Name expected HTTP $Expected, got $Actual" }
    Write-Host "ok: $Name ($Actual)"
}

function Get-Token {
    param([string]$ClientName)
    $token = & (Join-Path $PSScriptRoot 'get-token.ps1') $ClientName
    return ($token | Out-String).Trim()
}

$READER = Get-Token 'records-reader'
$WRITER = Get-Token 'records-writer'
$LIMITED = Get-Token 'records-reader-limited'
$NOSCOPE = Get-Token 'records-no-scope'

Assert-Status 'readiness' '200' (Get-HttpStatus @("$BaseUrl/health/ready"))
Assert-Status 'openapi v1' '200' (Get-HttpStatus @("$BaseUrl/openapi/v1.json"))
Assert-Status 'openapi v2' '200' (Get-HttpStatus @("$BaseUrl/openapi/v2.json"))
Assert-Status 'scalar docs' '200' (Get-HttpStatus @('-L', "$BaseUrl/scalar"))
Assert-Status 'authorized read' '200' (Get-HttpStatus @("$BaseUrl/v1/persons/PER-000001", '-H', "Authorization: Bearer $READER"))
Assert-Status 'wrong scope' '403' (Get-HttpStatus @("$BaseUrl/v1/persons/PER-000001", '-H', "Authorization: Bearer $NOSCOPE"))
Assert-Status 'non-entitled' '404' (Get-HttpStatus @("$BaseUrl/v1/persons/PER-000100", '-H', "Authorization: Bearer $LIMITED"))
Assert-Status 'v2 exposures' '200' (Get-HttpStatus @("$BaseUrl/v2/persons/PER-000001/exposures", '-H', "Authorization: Bearer $READER"))

$KEY = "smoke-$([DateTimeOffset]::UtcNow.ToUnixTimeSeconds())-$(Get-Random -Maximum 99999)"
$BODY = '{"reason":"The exposure location on this record is incorrect."}'
$personUrl = "$BaseUrl/v1/persons/PER-000001"
$correctionUrl = "$personUrl/correction-requests"

function Send-Correction {
    param([string]$Url, [string]$Token, [string]$RequestKey, [string]$Json)
    $headers = @{ Authorization = "Bearer $Token"; 'Idempotency-Key' = $RequestKey }
    try {
        return Invoke-WebRequest -UseBasicParsing -Method Post -Uri $Url -Headers $headers -ContentType 'application/json' -Body $Json
    }
    catch {
        if ($null -eq $_.Exception.Response) { throw }
        return $_.Exception.Response
    }
}

$created = Send-Correction $correctionUrl $WRITER $KEY $BODY
Assert-Status 'correction created' '201' ([int]$created.StatusCode)
$denied = Send-Correction $correctionUrl $READER "read-only-smoke-$KEY" $BODY
Assert-Status 'read scope cannot write' '403' ([int]$denied.StatusCode)
$replayed = Send-Correction "$correctionUrl/" $WRITER $KEY $BODY
Assert-Status 'correction replay' '201' ([int]$replayed.StatusCode)

$originalId = ($created.Content | ConvertFrom-Json).requestId
if ('true' -notin $replayed.Headers['Idempotency-Replayed'] -or -not $originalId -or
    $originalId -cne ($replayed.Content | ConvertFrom-Json).requestId) {
    throw 'FAIL: expected the replay header and original request ID.'
}
Write-Host 'ok: replay returned the original request ID'

$conflict = Send-Correction $correctionUrl $WRITER $KEY '{"reason":"A different reason entirely."}'
Assert-Status 'idempotency conflict' '409' ([int]$conflict.StatusCode)

Write-Host "Smoke test passed."
