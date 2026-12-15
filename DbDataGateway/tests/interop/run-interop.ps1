<#
.SYNOPSIS
  Runs standard non-.NET Flight SQL clients (ADBC and pyarrow) against the published gateway.
.DESCRIPTION
  Needs Python 3.10-3.13 with: pip install pyarrow duckdb adbc-driver-flightsql adbc-driver-manager
  (very new Python versions may lack wheels for duckdb/adbc). Build first with ./build/publish.ps1.
  The gateway keeps its state on PostgreSQL or SQL Server: set DBDATAKIT_STATE_GATEWAY_ENGINE (postgres or sqlserver) and
  DBDATAKIT_STATE_GATEWAY_CONNECTION to an empty database of its own before running this.
.EXAMPLE
  ./tests/interop/run-interop.ps1 -Python C:\path\to\venv\Scripts\python.exe
#>
param(
  [Parameter(Mandatory)][string]$Python,
  [string]$Published = (Join-Path $PSScriptRoot '..\..\artifacts\publish\win-x64'),
  [int]$Port = 18817
)
$ErrorActionPreference = 'Stop'
if (-not $env:DBDATAKIT_STATE_GATEWAY_ENGINE -or -not $env:DBDATAKIT_STATE_GATEWAY_CONNECTION) {
  throw 'Set DBDATAKIT_STATE_GATEWAY_ENGINE (postgres or sqlserver) and DBDATAKIT_STATE_GATEWAY_CONNECTION to an empty database for the gateway''s state.'
}
$exe = Join-Path (Resolve-Path $Published) 'dbdatakit-gateway.exe'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('dbgateway-interop-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp | Out-Null
$db = Join-Path $tmp 'interop.duckdb'
& $Python (Join-Path $PSScriptRoot 'seed.py') $db

$env:DBDATAKIT_DATA_GATEWAY = $tmp
$env:DBDATAKIT_Gateway__FlightSql__Listen = "https://127.0.0.1:$Port"
$env:DBDATAKIT_Gateway__DataSources__duck__Provider = 'duckdb'
$env:DBDATAKIT_Gateway__DataSources__duck__ConnectionString = "Data Source=$db"
$env:DBDATAKIT_Gateway__DataSources__duck__AllowWrites = 'true'
# who may use a data source is a matter of the identity home's groups (P13); the client is a service account of the home, so the source is open to everyone
$env:DBDATAKIT_Gateway__DataSources__duck__Everyone = 'true'
& $exe identity service-account-add --name py --repo $tmp | Out-Null
$made = (& $exe identity token-create --account py --name interop --repo $tmp | Out-String)
$token = [regex]::Match($made, 'ddk_[A-Za-z0-9_-]+').Value
if (-not $token) { throw 'no token was made for the interop service account' }
$gateway = Start-Process $exe -ArgumentList 'server','run' -PassThru -WindowStyle Hidden `
  -RedirectStandardOutput (Join-Path $tmp 'out.log') -RedirectStandardError (Join-Path $tmp 'err.log')
try {
  Start-Sleep 5
  & $Python (Join-Path $PSScriptRoot 'interop.py') $Port py $token
  $code = $LASTEXITCODE
} finally {
  Stop-Process -Id $gateway.Id -Force
}
exit $code
