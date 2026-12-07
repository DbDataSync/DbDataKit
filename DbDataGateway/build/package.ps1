<#
.SYNOPSIS
  Publishes the gateway and zips it as dbdatakit-gateway-v<version>-win-x64.zip (the standard release package name, dist/README.md) with a SHA256SUMS file beside it.
.EXAMPLE
  ./build/package.ps1 -Version 1.2.3     # -> artifacts/release/dbdatakit-gateway-v1.2.3-win-x64.zip
#>
param(
  [Parameter(Mandatory)][string]$Version,
  [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\release')
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')

& (Join-Path $PSScriptRoot 'publish.ps1') -Version $Version
$published = Join-Path $root 'artifacts\publish\win-x64'

# Leave out debug symbols and the IIS web.config (IIS is not a supported host).
$stage = Join-Path $root "artifacts\stage\DbDataGateway-$Version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item (Join-Path $published '*') $stage -Recurse -Exclude '*.pdb', 'web.config'
Copy-Item (Join-Path $root 'README.md'), (Join-Path $root 'LICENSE') $stage

# The DuckDB engine is part of the package (the MSI is built from this zip): a data source of type DuckDB fails without it.
if (-not (Test-Path (Join-Path $stage 'duckdb.dll'))) { throw 'duckdb.dll is not in the published folder: the DuckDB engine would be missing from the package.' }

New-Item -ItemType Directory -Force -Path $Output | Out-Null
$zip = Join-Path $Output "dbdatakit-gateway-v$Version-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
# Zip the folder's contents (not the folder itself) so the installers extract straight into the install directory.
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip

$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path $zip -Leaf)" | Set-Content (Join-Path $Output 'SHA256SUMS') -Encoding ascii
Write-Host "Packaged $zip"
