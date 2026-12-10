# Adds a group to "Allow log on locally" (SeInteractiveLogonRight) in the Default Domain Controllers Policy, so its members can sign in at a
# domain controller's screen. A domain controller grants that right only to administrators and operators, and the lab's second machine for the
# spike is a domain controller, where an ordinary domain user has to sign in. There is no cmdlet for user rights in a policy, so the script
# edits the policy's security template in SYSVOL and raises the policy's version, as the Group Policy editor does, then applies the policy.
param([Parameter(Mandatory = $true)] [string] $Group)
$ErrorActionPreference = 'Stop'

$policyGuid = '{6AC1786C-016F-11D2-945F-00C04fB984F9}'
$sid = (Get-ADGroup -Identity $Group).SID.Value
$domain = Get-ADDomain
$sysvol = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\Netlogon\Parameters').SysVol
$policyDir = Join-Path $sysvol "$($domain.DNSRoot)\Policies\$policyGuid"
$template = Join-Path $policyDir 'MACHINE\Microsoft\Windows NT\SecEdit\GptTmpl.inf'

$lines = [System.Collections.Generic.List[string]]::new([string[]](Get-Content -LiteralPath $template -Encoding Unicode))
$index = -1
for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^\s*SeInteractiveLogonRight\s*=') { $index = $i; break } }
if ($index -ge 0) {
    if ($lines[$index] -match [regex]::Escape("*$sid")) { $Ansible.Changed = $false; return }
    $lines[$index] = $lines[$index].TrimEnd() + ",*$sid"
} else {
    $section = $lines.IndexOf('[Privilege Rights]')
    if ($section -lt 0) { $lines.Add('[Privilege Rights]'); $section = $lines.Count - 1 }
    # A domain controller's defaults (Administrators, Account, Server, Print and Backup Operators, Enterprise Domain Controllers), and the group.
    $lines.Insert($section + 1, "SeInteractiveLogonRight = *S-1-5-32-544,*S-1-5-32-548,*S-1-5-32-549,*S-1-5-32-550,*S-1-5-32-551,*S-1-5-9,*$sid")
}
Set-Content -LiteralPath $template -Value $lines -Encoding Unicode

# The policy's version holds the computer part in its low 16 bits; a machine applies the policy again when the version it last applied changes.
$gptIni = Join-Path $policyDir 'GPT.INI'
$ini = @(Get-Content -LiteralPath $gptIni)
$versionLine = $ini | Where-Object { $_ -match '^Version=\d+' } | Select-Object -First 1
if (-not $versionLine) { throw "$gptIni has no Version line." }
$version = [int]($versionLine -replace '^Version=', '') + 1
$ini = $ini | ForEach-Object { if ($_ -match '^Version=\d+') { "Version=$version" } else { $_ } }
Set-Content -LiteralPath $gptIni -Value $ini -Encoding Ascii
Set-ADObject -Identity "CN=$policyGuid,CN=Policies,CN=System,$($domain.DistinguishedName)" -Replace @{ versionNumber = $version }

& gpupdate.exe /target:computer /force | Out-Null
$Ansible.Changed = $true
