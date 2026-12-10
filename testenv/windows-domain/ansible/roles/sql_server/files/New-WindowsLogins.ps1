# Makes a Windows login on the local SQL Server instance for each name that has none, connecting with Windows authentication as the caller
# (an administrator, which setup made sysadmin).
param([Parameter(Mandatory = $true)] [string] $Instance, [Parameter(Mandatory = $true)] [string[]] $Logins)
$ErrorActionPreference = 'Stop'
$server = if ($Instance -eq 'MSSQLSERVER') { 'localhost' } else { "localhost\$Instance" }
$connection = New-Object System.Data.SqlClient.SqlConnection "Server=$server;Integrated Security=true;Encrypt=false"
$connection.Open()
$made = @()
try {
    foreach ($login in $Logins) {
        $check = $connection.CreateCommand()
        $check.CommandText = 'SELECT COUNT(*) FROM sys.server_principals WHERE name = @name'
        [void]$check.Parameters.AddWithValue('@name', $login)
        if ([int]$check.ExecuteScalar() -gt 0) { continue }
        $create = $connection.CreateCommand()
        $create.CommandText = "CREATE LOGIN [$($login.Replace(']', ']]'))] FROM WINDOWS"
        [void]$create.ExecuteNonQuery()
        $made += $login
    }
} finally {
    $connection.Dispose()
}
$Ansible.Result = @{ made = $made }
$Ansible.Changed = $made.Count -gt 0
