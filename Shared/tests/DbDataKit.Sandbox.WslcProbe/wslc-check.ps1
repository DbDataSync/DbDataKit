# Checks wslc on this machine with the probe (wslc-probe.exe), run as an administrator:
#   1. as the account that runs this script;
#   2. as a Windows service under a local account with a profile, which the script creates;
#   3. as the same service under a virtual service account (NT SERVICE\WslcProbeVa), which is recorded and not required;
#   4. with the policy AllowWSLContainerPrivileged set to 0, a privileged container and an added capability (and once without the policy).
# Each run writes <Root>\out\<mode>-<account>.txt; the script prints every file and fails when a run that must pass did not.
# The script removes the services, the account and the policy value it set when it ends.
param(
    [Parameter(Mandatory)] [string] $Probe,       # the published wslc-probe.exe (self-contained: a service account finds no .NET of its own)
    [string] $Root = 'C:\wslcprobe',
    [string] $Account = 'wslcprobe'
)
$ErrorActionPreference = 'Stop'
$failures = [System.Collections.Generic.List[string]]::new()

function Show([string] $file) {
    if (Test-Path $file) { "--- $file"; Get-Content $file } else { "--- ${file}: not written" }
}

function Result([string] $file) {
    if (-not (Test-Path $file)) { return $null }
    $line = Get-Content $file | Where-Object { $_ -like 'result: *' } | Select-Object -Last 1
    if ($line) { $line.Substring(8) } else { $null }
}

function Wait-Service([string] $name, [string] $file, [int] $seconds = 600) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (Result $file) { break }
        $service = Get-Service $name -ErrorAction SilentlyContinue
        if ($service -and $service.Status -eq 'Stopped') { Start-Sleep -Seconds 2; break }
        Start-Sleep -Seconds 2
    }
    sc.exe queryex $name
}

function Show-Events([datetime] $since) {
    "--- service manager and application events since $since"
    Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = $since } -ErrorAction SilentlyContinue |
        Select-Object -First 10 | ForEach-Object { "$($_.TimeCreated) $($_.Id) $($_.Message)" }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $since; Level = 1, 2, 3 } -ErrorAction SilentlyContinue |
        Select-Object -First 10 | ForEach-Object { "$($_.TimeCreated) $($_.ProviderName) $($_.Id) $($_.Message)" }
}

# Grants "Log on as a service" (SeServiceLogonRight), which an account needs before the service manager starts a service under it.
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
public static class ServiceLogonRight {
    [StructLayout(LayoutKind.Sequential)] struct LsaString { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)] struct LsaObjectAttributes { public int Length; public IntPtr RootDirectory, ObjectName; public uint Attributes; public IntPtr SecurityDescriptor, SecurityQualityOfService; }
    [DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(IntPtr system, ref LsaObjectAttributes attributes, uint access, out IntPtr policy);
    [DllImport("advapi32.dll")] static extern uint LsaAddAccountRights(IntPtr policy, byte[] sid, LsaString[] rights, uint count);
    [DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr policy);
    [DllImport("advapi32.dll")] static extern int LsaNtStatusToWinError(uint status);
    public static void Grant(string account) {
        var sid = (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
        var bytes = new byte[sid.BinaryLength]; sid.GetBinaryForm(bytes, 0);
        var attributes = new LsaObjectAttributes { Length = Marshal.SizeOf(typeof(LsaObjectAttributes)) };
        IntPtr policy;
        var status = LsaOpenPolicy(IntPtr.Zero, ref attributes, 0x00000800 | 0x00000010, out policy); // POLICY_CREATE_ACCOUNT | POLICY_LOOKUP_NAMES
        if (status != 0) throw new System.ComponentModel.Win32Exception(LsaNtStatusToWinError(status));
        try {
            const string right = "SeServiceLogonRight";
            var name = new LsaString { Length = (ushort)(right.Length * 2), MaximumLength = (ushort)(right.Length * 2 + 2), Buffer = Marshal.StringToHGlobalUni(right) };
            try {
                status = LsaAddAccountRights(policy, bytes, new[] { name }, 1);
                if (status != 0) throw new System.ComponentModel.Win32Exception(LsaNtStatusToWinError(status));
            } finally { Marshal.FreeHGlobal(name.Buffer); }
        } finally { LsaClose(policy); }
    }
}
'@

# The folders: the run's folder (writable in the container), a shared folder (read-only in it), a file outside both, the probe's output, and one
# storage folder per account for its wslc session.
foreach ($folder in 'work', 'shared', 'out') { New-Item -ItemType Directory -Force (Join-Path $Root $folder) | Out-Null }
Set-Content (Join-Path $Root 'shared\in.txt') 'shared file' -NoNewline
Set-Content (Join-Path $Root 'secret.txt') 'do not read'

function Grant-Folders([string] $who) {
    icacls (Split-Path $Probe) /grant "${who}:(OI)(CI)RX" | Out-Null
    icacls (Join-Path $Root 'shared') /grant "${who}:(OI)(CI)RX" | Out-Null
    icacls (Join-Path $Root 'work') /grant "${who}:(OI)(CI)M" | Out-Null
    icacls (Join-Path $Root 'out') /grant "${who}:(OI)(CI)M" | Out-Null
    $store = Join-Path $Root "store-$($who.Split('\')[-1])"
    New-Item -ItemType Directory -Force $store | Out-Null
    icacls $store /grant "${who}:(OI)(CI)F" | Out-Null
}

function Start-ProbeService([string] $name) {
    $since = Get-Date
    sc.exe start $name | Out-Host
    "start exit code $LASTEXITCODE" | Out-Host
    return $since
}

# Runs the probe as the service $name (registered under the account $account) with its session's storage in <Root> ("folder") or under the
# account's profile ("profile"), prints what it wrote, and says whether it passed.
function Invoke-ServiceProbe([string] $name, [string] $account, [string] $storage) {
    "-- $name, storage in its $storage" | Out-Host
    sc.exe config $name binPath= "`"$Probe`" probe $Root $storage" | Out-Null
    $since = Start-ProbeService $name
    $file = Join-Path $Root ("out\probe-" + $(if ($storage -eq 'profile') { 'profile-' } else { '' }) + "$account.txt")
    Wait-Service $name $file | Out-Host
    Show $file | Out-Host
    $passed = (Result $file) -eq 'pass'
    if (-not $passed) { Show-Events $since | Out-Host }
    sc.exe stop $name 2>&1 | Out-Null
    return $passed
}

try {
    "== 1. As $([Security.Principal.WindowsIdentity]::GetCurrent().Name), elevated"
    & $Probe probe $Root
    $file = Join-Path $Root "out\probe-$env:USERNAME.txt"
    Show $file
    if ((Result $file) -ne 'pass') { $failures.Add("the probe as $env:USERNAME") }

    "== 2. As a service under the local account .\$Account"
    $password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24)) + 'a1!'
    if ($env:GITHUB_ACTIONS) { "::add-mask::$password" }
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    New-LocalUser -Name $Account -Password $secure -PasswordNeverExpires -AccountNeverExpires -Description 'wslc probe' | Out-Null
    $qualified = "$env:COMPUTERNAME\$Account"
    [ServiceLogonRight]::Grant($qualified)
    Grant-Folders $qualified
    $credential = [pscredential]::new($qualified, $secure)
    New-Service -Name WslcProbe -BinaryPathName "`"$Probe`" probe $Root folder" -Credential $credential -StartupType Manual | Out-Null
    foreach ($storage in 'folder', 'profile') {
        if (-not (Invoke-ServiceProbe WslcProbe $Account $storage)) { $failures.Add("the probe as a service under $qualified, storage in its $storage") }
    }
    $sid = (New-Object Security.Principal.NTAccount($qualified)).Translate([Security.Principal.SecurityIdentifier]).Value
    $profilePath = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid" -ErrorAction SilentlyContinue).ProfileImagePath
    "profile of $qualified ($sid): $profilePath, exists $(if ($profilePath) { Test-Path $profilePath } else { $false })"
    sc.exe delete WslcProbe | Out-Null

    "== 3. As a service under the virtual account NT SERVICE\WslcProbeVa"
    sc.exe create WslcProbeVa binPath= "`"$Probe`" probe $Root folder" obj= 'NT SERVICE\WslcProbeVa' start= demand | Out-Host
    Grant-Folders 'NT SERVICE\WslcProbeVa'
    foreach ($storage in 'folder', 'profile') {
        if (Invoke-ServiceProbe WslcProbeVa WslcProbeVa $storage) {
            "wslc ran under the virtual service account NT SERVICE\WslcProbeVa (storage in its $storage)"
        }
    }
    $profilePath = 'C:\Windows\ServiceProfiles\WslcProbeVa'
    "profile of NT SERVICE\WslcProbeVa: $profilePath, exists $(Test-Path $profilePath)"
    sc.exe delete WslcProbeVa | Out-Null

    "== 4. Privileged containers, first without the policy, then with AllowWSLContainerPrivileged = 0"
    & $Probe privileged $Root
    $file = Join-Path $Root "out\privileged-$env:USERNAME.txt"
    Show $file
    "(without the policy both are expected to be created: this run shows what they get)"
    Move-Item $file (Join-Path $Root "out\privileged-without-policy-$env:USERNAME.txt") -Force
    reg.exe add HKLM\Software\Policies\WSL /v AllowWSLContainerPrivileged /t REG_DWORD /d 0 /f | Out-Host
    & $Probe privileged $Root
    Show $file
    if ((Result $file) -ne 'pass') { $failures.Add('the policy refusing an added capability and a privileged container') }
}
finally {
    reg.exe delete HKLM\Software\Policies\WSL /v AllowWSLContainerPrivileged /f 2>&1 | Out-Null
    foreach ($name in 'WslcProbe', 'WslcProbeVa') {
        if (Get-Service $name -ErrorAction SilentlyContinue) { sc.exe stop $name 2>&1 | Out-Null; sc.exe delete $name 2>&1 | Out-Null }
    }
    Remove-LocalUser -Name $Account -ErrorAction SilentlyContinue
}

if ($failures.Count) { "Failed: $($failures -join '; ')"; exit 1 }
"Every check passed"
