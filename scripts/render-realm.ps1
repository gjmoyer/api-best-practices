#Requires -Version 5.1
<#
.SYNOPSIS
  Renders the Keycloak realm from its template using secrets in .env (PowerShell twin of render-realm.sh).
.EXAMPLE
  ./scripts/render-realm.ps1
#>

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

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
    throw ".env is missing. Run scripts/up.ps1 or copy .env.example to .env."
}

$envMap = Read-DotEnv
$secretNames = @('RECORDS_READER_SECRET', 'RECORDS_READER_LIMITED_SECRET', 'RECORDS_WRITER_SECRET', 'RECORDS_NO_SCOPE_SECRET')
foreach ($name in $secretNames) {
    if (-not $envMap.ContainsKey($name) -or [string]::IsNullOrWhiteSpace($envMap[$name])) {
        throw "$name is empty in .env."
    }
}

$templatePath = Join-Path $Root 'deploy/keycloak/realm.template.json'
$template = [System.IO.File]::ReadAllText($templatePath)
foreach ($name in $secretNames) {
    $template = $template.Replace('${' + $name + '}', $envMap[$name])
}

$generatedDir = Join-Path $Root '.generated'
New-Item -ItemType Directory -Force -Path $generatedDir | Out-Null
$outPath = Join-Path $generatedDir 'realm.json'

# The rendered realm embeds every client secret; write it without a BOM, like the bash twin.
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($outPath, $template, $utf8NoBom)

# Validate the rendered JSON parses before Keycloak tries to import it.
$null = Get-Content -Path $outPath -Raw | ConvertFrom-Json
Write-Host "Rendered Keycloak realm to .generated/realm.json"
