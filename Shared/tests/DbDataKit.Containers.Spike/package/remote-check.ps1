<#
The spike's checks from the second machine (S16, S17, S18 and S21), run as an ordinary domain user, not elevated:

  .\remote-check.ps1 -Server <the spike machine's full name>     (its computer account's HOST SPN covers the front; not the settings' SpnHost)

It signs in to the front with the signed-in Windows user, reads back the person and the address the container was told, measures throughput
through the front and directly, and, when the settings name an SPN host, signs in to the container's own Negotiate endpoint. Its results go to
remote-results.zip beside this file; copy that file beside spike.ps1 on the spike machine before .\spike.ps1 collect, or send it back with
results.zip. Works in Windows PowerShell 5.1 and in PowerShell 7.
#>
param(
    [Parameter(Mandatory = $true)] [string] $Server,
    [string] $Settings = (Join-Path $PSScriptRoot 'spike.settings.psd1')
)
$ErrorActionPreference = 'Stop'
$s = Import-PowerShellDataFile $Settings
$p = $s.Ports
$exe = Join-Path $PSScriptRoot 'bin\dbdatakit-spike.exe'
$out = Join-Path $PSScriptRoot 'remote-results'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null

$ErrorActionPreference = 'Continue'
"machine: $env:COMPUTERNAME, user: $(whoami), upn: $(whoami /upn 2>&1)" | Set-Content (Join-Path $out 'remote-machine.txt')
"--- Kerberos tickets before" | Add-Content (Join-Path $out 'remote-machine.txt')
klist 2>&1 | Add-Content (Join-Path $out 'remote-machine.txt')

& $exe client front --server $Server --source remote --mb $s.DownloadMB --out $out --front-http $p.FrontHttp --front-https $p.FrontHttps --direct $p.ServiceAHttp --direct-h2c $p.ServiceAH2c
if ($s.SpnHost) {
    & $exe client negotiate --url "http://$($s.SpnHost):$($p.ServiceANegotiate)/whoami" --out $out
} else {
    'S21 not run: no SpnHost in the settings' | Add-Content (Join-Path $out 'remote-machine.txt')
}
"--- Kerberos tickets after" | Add-Content (Join-Path $out 'remote-machine.txt')
klist 2>&1 | Add-Content (Join-Path $out 'remote-machine.txt')
$ErrorActionPreference = 'Stop'

$zip = Join-Path $PSScriptRoot 'remote-results.zip'
Compress-Archive (Join-Path $out '*') $zip -Force
"The results are in $zip. Copy it beside spike.ps1 on $Server before .\spike.ps1 collect, or send it back with results.zip."
