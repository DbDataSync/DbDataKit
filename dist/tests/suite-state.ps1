<#
.SYNOPSIS
  The state database of the Windows install tests (dist/tests/suite-scoop-e2e.ps1, suite-single-server-e2e.ps1), named for each service as an administrator
  names it before the services' first start (docs/install.md, "The state database of a service installed on its own"):
  - a database per service on the PostgreSQL the job started (.github/actions/windows-postgres: PGBIN, PGUSER and PGPASSWORD name it);
  - the machine variables DBDATAKIT_STATE_<SERVICE>_ENGINE and _CONNECTION, which every service reads at its start, with the password as a reference to
    the service's own secret store (Password=secret:dbdatakit:server:state:host), never in a variable;
  - the password stored in each service's own store with `<program> secret set dbdatakit:server:state:host`, the password piped in, run by the administrator.
  Dot-source it; the functions read $data (the data root, %ProgramData%\DbDataKit) from the caller.
#>

# what the services' connections reference: the secret each service keeps the password of its state login under
$StateSecret = 'dbdatakit:server:state:host'
# each service by its data folder (SuiteServices: the console's is `server`), with the database it keeps its state in
$StateDatabases = [ordered]@{ server = 'dbdatakit_console'; gateway = 'dbdatakit_gateway'; runner = 'dbdatakit_runner'; workspace = 'dbdatakit_workspace' }

function StatePsql([string]$sql) {
  $psql = Join-Path $env:PGBIN 'psql.exe'
  $old = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try { $said = (& $psql -h 127.0.0.1 -p 5432 -U $env:PGUSER -d postgres -v ON_ERROR_STOP=1 -qc $sql 2>&1 | Out-String); $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
  if ($code -ne 0) { throw "psql refused '$sql' (exit $code): $said" }
}

# An empty database for each service, as for a machine that never ran the suite: a state the services kept before is dropped with them.
function ResetStateDatabases {
  if (-not $env:PGBIN -or -not $env:PGUSER -or -not $env:PGPASSWORD) { throw 'PGBIN, PGUSER and PGPASSWORD name no PostgreSQL: the job starts one with .github/actions/windows-postgres first.' }
  foreach ($database in $StateDatabases.Values) {
    StatePsql "DROP DATABASE IF EXISTS $database WITH (FORCE)"
    StatePsql "CREATE DATABASE $database"
  }
  Write-Host "   an empty state database for each service: $($StateDatabases.Values -join ', ')"
}

# The machine variables that name each service's state database (and the same in this process, as a new elevated terminal would have them)
function SetStateVariables {
  foreach ($folder in $StateDatabases.Keys) {
    $upper = $folder.ToUpperInvariant()
    $values = @{
      "DBDATAKIT_STATE_${upper}_ENGINE" = 'postgres'
      "DBDATAKIT_STATE_${upper}_CONNECTION" = "Host=127.0.0.1;Port=5432;Database=$($StateDatabases[$folder]);Username=$($env:PGUSER);Password=secret:$StateSecret"
    }
    foreach ($name in $values.Keys) {
      [Environment]::SetEnvironmentVariable($name, $values[$name], 'Machine')
      Set-Item -Path "Env:$name" -Value $values[$name]
    }
  }
  Write-Host '   the machine variables DBDATAKIT_STATE_<SERVICE>_ENGINE and _CONNECTION name each service''s database'
}

function RemoveStateVariables {
  foreach ($folder in $StateDatabases.Keys) {
    foreach ($suffix in 'ENGINE', 'CONNECTION') {
      $name = "DBDATAKIT_STATE_$($folder.ToUpperInvariant())_$suffix"
      [Environment]::SetEnvironmentVariable($name, $null, 'Machine')
      Remove-Item -Path "Env:$name" -ErrorAction SilentlyContinue
    }
  }
}

# The state login's password in the service's own secret store, set by the administrator with the service's program (its folder is $data\<folder>)
function SetStatePassword([string]$exe, [string]$folder) {
  if (-not $env:DBDATAKIT_DATA) { throw 'DBDATAKIT_DATA is not set: secret set would write to another folder than the service reads.' }
  $old = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try { $said = ($env:PGPASSWORD | & $exe secret set $StateSecret 2>&1 | Out-String); $code = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
  if ($code -ne 0) { throw "$([IO.Path]::GetFileNameWithoutExtension($exe)) secret set $StateSecret exited $($code): $said" }
  Write-Host "   $([IO.Path]::GetFileNameWithoutExtension($exe)) keeps its state login's password in $(Join-Path $env:DBDATAKIT_DATA $folder)\secrets"
}
