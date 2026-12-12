#Requires -Version 5.1
<#
.SYNOPSIS
  Stops the local stack and preserves volumes (PowerShell twin of down.sh).
.EXAMPLE
  ./scripts/down.ps1
#>

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
Set-Location $Root

docker compose down
if ($LASTEXITCODE -ne 0) { throw "docker compose down failed with exit code $LASTEXITCODE." }
Write-Host "Local stack stopped. Volumes were preserved; use 'docker compose down -v' to remove them."
