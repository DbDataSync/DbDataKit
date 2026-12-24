# Lab-only: runs the ODBC proxy's service (x64) as a domain account on srv1, on a data folder that only that account, SYSTEM and Administrators hold.
#   .\Use-ProxyAccount.ps1 -Account ssas-proxy -PasswordFile C:\ctr7\pw.txt     (a file holding only the account's password; the script deletes it)
#   .\Use-ProxyAccount.ps1 -Account 'NT SERVICE\DbDataOdbcProxy64'        (back to the service's own account; no password)
# The proxy keeps its keys for the account it runs as, so a new account starts on a new data folder: this script removes the old one, lets the service make
# its keys and files once, and leaves the service stopped for the caller to write the sources and admit the proxy (README, "Analysis Services through the proxy").
param([Parameter(Mandatory)][string]$Account, [string]$PasswordFile = '')
$ErrorActionPreference = 'Stop'
$Password = if ($PasswordFile) { (Get-Content $PasswordFile -Raw).Trim("`r","`n") } else { '' }
$service = 'DbDataOdbcProxy64'
$data = 'C:\ProgramData\DbDataKit\proxy-x64'
$logs = 'C:\ProgramData\DbDataKit\logs'
$domainAccount = $Account -notlike 'NT SERVICE\*'
$who = if ($domainAccount) { "LAB\$Account" } else { $Account }

Stop-Service $service -ErrorAction SilentlyContinue
if ($domainAccount) {
    # the right to sign in as a service (a snapshot revert loses it)
    $sid = (New-Object System.Security.Principal.NTAccount($who)).Translate([System.Security.Principal.SecurityIdentifier]).Value
    $inf = Join-Path $env:TEMP 'rights.inf'; $db = Join-Path $env:TEMP 'rights.sdb'
    secedit /export /cfg $inf /areas USER_RIGHTS | Out-Null
    $text = Get-Content $inf
    $line = $text | Where-Object { $_ -like 'SeServiceLogonRight*' }
    if ($line -notmatch [regex]::Escape("*$sid")) {
        $text = $text -replace '^SeServiceLogonRight = (.*)$', "SeServiceLogonRight = `$1,*$sid"
        Set-Content $inf $text -Encoding Unicode
        secedit /configure /db $db /cfg $inf /areas USER_RIGHTS | Out-Null
    }
}
if (Test-Path $data) { Remove-Item $data -Recurse -Force }
New-Item -ItemType Directory $data | Out-Null
$grants = @('SYSTEM:(OI)(CI)F', 'Administrators:(OI)(CI)F', "${who}:(OI)(CI)F")
icacls $data /inheritance:r /grant:r @grants | Out-Null
icacls $data /setowner $who | Out-Null
# the logs folder is shared by every service of the suite: the account of an earlier run leaves it, the one now in use gets it
foreach ($old in 'ssas-proxy', 'ssas-processor', 'ssas-dbadmin') { icacls $logs /remove "LAB\$old" 2>&1 | Out-Null }
icacls $logs /grant "${who}:(OI)(CI)M" | Out-Null
if ($domainAccount) { sc.exe config $service obj= $who password= $Password | Out-Null } else { sc.exe config $service obj= $who | Out-Null }
Start-Service $service
$deadline = (Get-Date).AddSeconds(60)
while (-not (Test-Path "$data\server.yaml") -and (Get-Date) -lt $deadline) { Start-Sleep 1 }
Start-Sleep 3
Stop-Service $service
if ($PasswordFile) { Remove-Item $PasswordFile }
Get-CimInstance Win32_Service -Filter "Name='$service'" | Select-Object Name, StartName, State | Format-Table -Auto
Get-Content "$data\server.yaml" | Select-String 'instanceId|flight_listen'
