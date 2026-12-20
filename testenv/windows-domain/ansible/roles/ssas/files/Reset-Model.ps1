# Puts the Analysis Services instance on this machine back to a known state: every database is deleted, CI's conformance model (model.tmsl.json, the
# repository's file) is deployed and processed the way the semantic suite deploys it, and the lab's database roles (roles.json) are added to it.
# Run it as an administrator of the instance (the machine's Administrator is one).
#
# The semantic suite replaces the database with the same model when it starts, and that drops the roles: run the role checks (Test-Roles.ps1) right
# after this script, and the suite after the checks.
param([string] $Dir = 'C:\lab\ssas', [string] $Server = 'localhost')
$ErrorActionPreference = 'Stop'
. (Join-Path $Dir 'Common.ps1')

$connection = "Data Source=$Server"
$config = Get-Content (Join-Path $Dir 'roles.json') -Raw | ConvertFrom-Json
$database = $config.database
$tmsl = Get-Content (Join-Path $Dir 'model.tmsl.json') -Raw

foreach ($existing in @(Invoke-AsQuery $connection 'SELECT [CATALOG_NAME] FROM $SYSTEM.DBSCHEMA_CATALOGS')) {
    $delete = @{ delete = @{ object = @{ database = $existing.CATALOG_NAME } } } | ConvertTo-Json -Depth 5 -Compress
    Invoke-Tmsl $connection $delete
    Write-Output "deleted database $($existing.CATALOG_NAME)"
}

Invoke-Tmsl $connection $tmsl
# The model's tables are DATATABLE calculated tables, which hold no rows until they are processed.
Invoke-Tmsl $connection (@{ refresh = @{ type = 'full'; objects = @(@{ database = $database }) } } | ConvertTo-Json -Depth 5 -Compress)
Write-Output "deployed and processed $database"

foreach ($entry in $config.roles | Where-Object { $_.role }) {
    $role = [ordered]@{
        name            = $entry.role
        modelPermission = $entry.permission
        members         = @(@{ memberName = "$($config.domain)\$($entry.group)" })
    }
    if ($entry.filter) {
        $role.tablePermissions = @(@{ name = $entry.filter_table; filterExpression = $entry.filter })
    }
    $command = @{
        createOrReplace = @{
            object = @{ database = $database; role = $entry.role }
            role   = $role
        }
    } | ConvertTo-Json -Depth 8 -Compress
    Invoke-Tmsl $connection $command
    Write-Output "role $($entry.role): $($entry.permission), $($config.domain)\$($entry.group)"
}
