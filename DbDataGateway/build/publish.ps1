<#
.SYNOPSIS
  Publishes the gateway as a standalone folder: dbdatakit-gateway.exe (64-bit, self-contained single file). No .NET runtime
  needs to be installed on the target machine.
.EXAMPLE
  ./build/publish.ps1                      # -> artifacts/publish/win-x64
#>
param(
  [string]$Runtime = 'win-x64',
  [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\publish'),
  [string]$Configuration = 'Release',
  [string]$Version = ''
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$target = Join-Path $Output $Runtime
$versionArgs = @(if ($Version) { "-p:Version=$Version" })

# The DuckDB engine of the pin (duckdb.pin), which the publish copies next to dbdatakit-gateway.exe.
& (Join-Path $root '..\scripts\fetch-duckdb.ps1') $Runtime
if ($LASTEXITCODE) { throw 'Fetching the DuckDB engine failed.' }

dotnet publish (Join-Path $root 'src\DbDataGateway.Server') -c $Configuration -r $Runtime --self-contained `
  -p:PublishSingleFile=true -p:BuildViewsRuntime=true @versionArgs -o $target
if ($LASTEXITCODE) { throw 'Publishing the gateway failed.' }

Write-Host "Published to $target"
