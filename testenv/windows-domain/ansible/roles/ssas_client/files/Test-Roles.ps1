# Signs in to the lab's Analysis Services as each test user (from this machine, with that user's credentials for the network) and compares what the user can
# do with what roles.json says its role gives. Ends with an error naming every user whose result differs.
param(
    [Parameter(Mandatory = $true)] [string] $UserPassword,
    [string] $Dir = 'C:\lab\ssas',
    [Parameter(Mandatory = $true)] [string] $Server
)
$ErrorActionPreference = 'Stop'
. (Join-Path $Dir 'Invoke-AsDomainUser.ps1')

$config = Get-Content (Join-Path $Dir 'roles.json') -Raw | ConvertFrom-Json
$outDir = Join-Path $Dir 'out'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null

# The users to check: each role's user, and the server administrator.
$users = @($config.roles | ForEach-Object {
    $expect = $_.expect
    foreach ($name in @($_.user) + @($_.also)) { if ($name) { [pscustomobject]@{ user = $name; expect = $expect } } }
})
$users += [pscustomobject]@{ user = $config.serverAdminUser; expect = 'write' }

function Measure-User([string] $User) {
    $out = Join-Path $outDir "$User.json"
    Remove-Item $out -ErrorAction SilentlyContinue
    $command = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$Dir\Check-Connection.ps1`" -Out `"$out`" -Server $Server -Database $($config.database)"
    $code = Invoke-AsDomainUser -User $User -Domain $config.domain -Password $UserPassword -CommandLine $command -WorkingDirectory $Dir -TimeoutSeconds 300
    if (-not (Test-Path $out)) { throw "$User : the check ended with exit code $code and wrote no result." }
    Get-Content $out -Raw | ConvertFrom-Json
}

$results = @{}
foreach ($entry in $users) { $results[$entry.user] = Measure-User $entry.user }

# Every row of the Budget table is what a user with no row filter reads.
$all = $results[$config.serverAdminUser].rows
$failures = @()
$table = foreach ($entry in $users) {
    $r = $results[$entry.user]
    $problems = @()
    switch ($entry.expect) {
        'rows'      { if (-not $r.connected -or $r.rows -ne $all -or $r.refresh -or $r.alter) { $problems += "expected to read all $all rows and change nothing" } }
        'west-only' { if (-not $r.connected -or $r.rows -le 0 -or $r.rows -ge $all -or $r.refresh -or $r.alter) { $problems += "expected to read some, not all, of the $all rows and change nothing" } }
        'process'   { if (-not $r.connected -or $r.rows -ne $all -or -not $r.refresh -or $r.alter) { $problems += 'expected to read all rows and to refresh, but not to change the database' } }
        'write'     { if (-not $r.connected -or $r.rows -ne $all -or -not $r.refresh -or -not $r.alter) { $problems += 'expected to read all rows, refresh and change the database' } }
        'refused'   { if ($r.connected -or $r.refresh -or $r.alter) { $problems += 'expected to be refused' } }
    }
    if ($entry.expect -ne 'refused' -and -not $r.kerberos) { $problems += 'no Kerberos ticket for MSOLAPSvc.3 in the sign-in' }
    if ($problems) { $failures += "$($entry.user): $($problems -join '; ') (got: $($r | ConvertTo-Json -Compress))" }
    [pscustomobject]@{
        user = $entry.user; expect = $entry.expect; connected = $r.connected; rows = $r.rows
        refresh = $r.refresh; alter = $r.alter; kerberos = $r.kerberos; ok = -not $problems
    }
}
$text = ($table | Format-Table -AutoSize | Out-String).TrimEnd()
if ($failures) { throw "The roles do not give what they should:`n$($failures -join "`n")`n$text" }
$Ansible.Result = @{ table = $text }
$Ansible.Changed = $false
