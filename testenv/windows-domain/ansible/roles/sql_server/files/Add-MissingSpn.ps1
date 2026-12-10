# Registers each SPN on the account when no account has it. SQL Server registers its own SPNs on the computer account when its service starts;
# this makes sure they are there for Kerberos even when that registration failed.
param([Parameter(Mandatory = $true)] [string] $Account, [Parameter(Mandatory = $true)] [string[]] $Spns)
$ErrorActionPreference = 'Stop'
$added = @()
foreach ($spn in $Spns) {
    # Windows PowerShell turns a native program's standard error into errors, which would stop the script under Stop.
    $ErrorActionPreference = 'Continue'
    $query = & setspn.exe -Q $spn 2>&1 | Out-String
    $ErrorActionPreference = 'Stop'
    if ($query -notmatch 'No such SPN found') { continue }
    & setspn.exe -S $spn $Account | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "setspn -S $spn $Account ended with $LASTEXITCODE" }
    $added += $spn
}
$Ansible.Result = @{ added = $added }
$Ansible.Changed = $added.Count -gt 0
