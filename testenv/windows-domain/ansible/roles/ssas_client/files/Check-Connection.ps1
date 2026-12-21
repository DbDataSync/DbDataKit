# What one signed-in user can do on the lab's Analysis Services model, written as JSON to -Out. Test-Roles.ps1 runs it once for each test user, under that
# user's network credentials (Invoke-AsDomainUser.ps1), and compares the result with what the user's role should give.
#   connected   the user could open a connection to the server and the database
#   rows        rows the user reads from the Budget table (row-level security shows in this number)
#   refresh     a calculate refresh of the database was accepted
#   alter       a database role could be created (and is deleted again)
#   kerberos    the ticket cache holds a ticket for the service's MSOLAPSvc.3 SPN
#   error       the first error text of a step that failed
param(
    [Parameter(Mandatory = $true)] [string] $Out,
    [Parameter(Mandatory = $true)] [string] $Server,
    [Parameter(Mandatory = $true)] [string] $Database
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Common.ps1')

$result = [ordered]@{ connected = $false; rows = $null; refresh = $false; alter = $false; kerberos = $false; error = $null }
$connection = "Data Source=$Server;Catalog=$Database"
$errors = @()

try {
    $rows = @(Invoke-AsQuery $connection "EVALUATE ROW(""n"", COUNTROWS('Budget'))")
    $result.connected = $true
    $result.rows = [int]$rows[0].n
} catch { $errors += "read: $($_.Exception.Message)" }

if ($result.connected) {
    try {
        Invoke-Tmsl $connection (@{ refresh = @{ type = 'calculate'; objects = @(@{ database = $Database }) } } | ConvertTo-Json -Depth 5 -Compress)
        $result.refresh = $true
    } catch { $errors += "refresh: $($_.Exception.Message)" }

    try {
        $probe = @{ createOrReplace = @{ object = @{ database = $Database; role = 'lab-probe' }; role = @{ name = 'lab-probe'; modelPermission = 'read' } } } | ConvertTo-Json -Depth 6 -Compress
        Invoke-Tmsl $connection $probe
        $result.alter = $true
        Invoke-Tmsl $connection (@{ delete = @{ object = @{ database = $Database; role = 'lab-probe' } } } | ConvertTo-Json -Depth 6 -Compress)
    } catch { $errors += "alter: $($_.Exception.Message)" }
}

$result.kerberos = [bool](& klist.exe tickets 2>$null | Select-String 'MSOLAPSvc\.3')
$result.error = if ($errors.Count) { $errors -join ' | ' } else { $null }
$result | ConvertTo-Json -Compress | Set-Content -Path $Out -Encoding UTF8
