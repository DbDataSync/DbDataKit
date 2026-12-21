<#
The container spike: the one command the owner runs, as an administrator, in phases (README.md beside this file says when to run each):

  .\spike.ps1 check         the prerequisites and the machine (S01); changes nothing
  .\spike.ps1 install       the spike's service DbDataKitSpike, its folders, URL reservations, certificate and firewall rules, then starts it
  .\spike.ps1 run           every check that needs no restart of the machine, in order
  .\spike.ps1 after-reboot  after the owner restarted the machine and did not sign in for a while: the service's start at boot (S03)
  .\spike.ps1 soak          leaves the service and its containers running and records them every minute (S24)
  .\spike.ps1 collect       gathers every result into results.zip beside this file
  .\spike.ps1 remove        takes everything install made away again

  -NoDomain       skips the checks that need the test domain (CI runs the spike this way)
  -Settings FILE  the settings (default: spike.settings.psd1 beside this file)
  -Only S07,S10   runs only these checks (run)
Works in Windows PowerShell 5.1 and in PowerShell 7.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [ValidateSet('check', 'install', 'run', 'after-reboot', 'soak', 'collect', 'remove')]
    [string] $Phase,
    [switch] $NoDomain,
    [string] $Settings = (Join-Path $PSScriptRoot 'spike.settings.psd1'),
    [string] $Data = 'C:\ProgramData\DbDataKitSpike',
    [string] $Only = ''
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2

$ServiceName = 'DbDataKitSpike'
$Account = "NT SERVICE\$ServiceName"
$Exe = Join-Path $Data 'program\dbdatakit-spike.exe'
$Results = Join-Path $Data 'results'
$FirewallGroup = 'DbDataKit spike'
$HttpsAppId = '{5e3c4f62-8a3b-4b8e-9d6f-2f6a1c7d0b51}'
$Titles = [ordered]@{
    S01 = 'The machine: Windows, WSL and wslc, the domain, virtualization, Defender'
    S02 = "A session from the spike's service under a virtual account, with its data folder's access list"
    S03 = 'The service started at boot with nobody signed in'
    S04 = "The service's process restarted: whether the containers survived and the session came back"
    S05 = "wsl --shutdown and a restart of WSLService: the session's end is seen and it comes back"
    S06 = "Two service images with different users: each container runs as its image's user"
    S07 = "A volume per service, owned by the image's user, kept across a session restart, apart from the other service"
    S08 = 'A host folder mounted for configuration: both directions, owner and mode inside, small-file speed'
    S09 = 'Two containers over container networking by name, and over a Unix socket on a shared volume'
    S10 = 'A folder per run: a volume per run (twenty times), and a socket in a per-run host folder'
    S11 = "A container's capabilities, seccomp, AppArmor, no_new_privs, root, and setuid files"
    S12 = "One container exhausting the session's memory"
    S13 = "Host loopback: a container reaches a listener on the host's 127.0.0.1, and what else it reaches"
    S14 = 'Outbound: DNS, TCP to the domain controllers, SQL Server and a web address, and the proxy'
    S15 = "The front: a signed header with the client's address, and an unsigned request to the container's port"
    S16 = 'The front with Windows sign-in from the second machine: Kerberos, NTLM, the person and their SIDs'
    S17 = 'Throughput through the front and directly: a download and an HTTP/2 gRPC stream'
    S18 = 'The client address a container sees on a port wslc publishes, from the second machine'
    S19 = "A keytab made from the service account's password in a container, kinit -k, and the ticket's encryption type"
    S20 = 'With that ticket from .NET in the container: SQL Server, PostgreSQL, HTTP Negotiate, LDAP tokenGroups'
    S21 = "A Negotiate endpoint in a container accepting a person's ticket for HTTP/<name>, with groups from LDAP"
    S23 = 'S19 to S21 under Docker on Linux'
    S24 = 'The soak: health, clock difference and memory, every minute'
    S25 = 'The host channel with host loopback off: a relay per container, two networks, and a run reaching the Runner through the host'
}

function Say([string] $text) { Write-Host $text }

function Assert-Administrator {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run spike.ps1 from an elevated PowerShell (Run as administrator).'
    }
}

function Read-Settings {
    if (-not (Test-Path $Settings)) { throw "The settings file $Settings is missing." }
    $s = Import-PowerShellDataFile $Settings
    if (-not $NoDomain -and -not $s.Domain) {
        throw "spike.settings.psd1 names no Domain. Fill in the test domain's settings, or run with -NoDomain to skip the checks that need it."
    }
    return $s
}

# Runs the spike's program and answers its exit code; its output goes to the screen. Native programs write to standard error, which
# Windows PowerShell 5.1 turns into a terminating error under 'Stop', so the call runs under 'Continue'.
function Invoke-Spike([string[]] $arguments, [string] $inputText = $null) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        if ($null -ne $inputText) { $inputText | & $Exe @arguments | Out-Host } else { & $Exe @arguments | Out-Host }
        return $LASTEXITCODE
    } finally { $ErrorActionPreference = $previous }
}

function Get-Status {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $text = & $Exe control status --data $Data 2>$null
        if ($LASTEXITCODE -ne 0 -or -not $text) { return $null }
        return ($text -join "`n") | ConvertFrom-Json
    } catch { return $null } finally { $ErrorActionPreference = $previous }
}

# Waits until the service answers and its session is ready, and $until (given the status) holds; answers the last status, or $null.
function Wait-Ready([int] $seconds, [scriptblock] $until = { $true }) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        $status = Get-Status
        if ($status -and $status.ready -and (& $until $status)) { return $status }
        if ($status -and $status.error) { Say "The service could not start its session: $($status.error)"; return $status }
        Start-Sleep -Seconds 3
    }
    return Get-Status
}

# The wslc sessions the service left (their end did not return), from its status and from the file it keeps in its data folder.
function Get-LeftSessions {
    $found = @()
    $status = Get-Status
    if ($status -and $status.PSObject.Properties['left']) { $found += @($status.left) }
    $file = Join-Path $Data 'sessions-left.json'
    if (Test-Path $file) {
        try { $found += @((Get-Content $file -Raw | ConvertFrom-Json).left) } catch { Say "$file could not be read: $($_.Exception.Message)" }
    }
    return , @($found | Where-Object { $_ } | Sort-Object -Unique)
}

# Restarts WSLService, waiting at most $seconds for it to stop and as long again to start (Restart-Service waits for as long as the service
# says it is stopping, which is for good while a session's virtual machine does not stop).
function Restart-WslService([int] $seconds = 120) {
    $service = Get-Service WSLService
    $limit = [TimeSpan]::FromSeconds($seconds)
    Stop-Service WSLService -Force -NoWait
    try { $service.WaitForStatus('Stopped', $limit) } catch { $service.Refresh(); throw "WSLService did not stop within $seconds s (it is $($service.Status))" }
    $service.Start()
    try { $service.WaitForStatus('Running', $limit) } catch { $service.Refresh(); throw "WSLService did not start within $seconds s (it is $($service.Status))" }
}

function Invoke-Check([string] $id, [hashtable] $arguments = @{}, [string] $password = $null, [int] $minutes = 30) {
    $list = @('control', $id, '--data', $Data, '--timeout-min', $minutes)
    foreach ($key in $arguments.Keys) { $list += @('--arg', "$key=$($arguments[$key])") }
    if ($password) { $list += '--password-stdin' }
    Say "== $id $($Titles[$id])"
    $code = Invoke-Spike $list $password
    return $code
}

# A record this script writes itself, in the shape of the service's records: <id>.script.json in the results folder.
function Save-Record([string] $id, [string] $status, $measurements, [string[]] $reasons = @(), [string[]] $details = @()) {
    New-Item -ItemType Directory -Force $Results | Out-Null
    $record = [ordered]@{
        id = $id; source = 'script'; title = $Titles[$id]; status = $status
        reasons = @($reasons); measurements = $measurements; details = @($details)
        at = (Get-Date).ToUniversalTime().ToString('o'); machine = $env:COMPUTERNAME
    }
    $record | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 (Join-Path $Results "$id.script.json")
    Say "${id} (script): $status $($reasons -join '; ')"
}

function Get-VmMemory {
    $processes = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'vmmem*' })
    $os = Get-CimInstance Win32_OperatingSystem
    return [ordered]@{
        vmmemMB = $(if ($processes.Count) { [math]::Round((($processes | Measure-Object WorkingSet64 -Sum).Sum) / 1MB) } else { 0 })
        processes = ($processes | ForEach-Object { "$($_.ProcessName) $([math]::Round($_.WorkingSet64 / 1MB)) MB" }) -join ', '
        freeMB = [math]::Round($os.FreePhysicalMemory / 1KB)
    }
}

function Invoke-MachineCheck {
    $m = [ordered]@{}
    $reasons = @()
    $os = Get-CimInstance Win32_OperatingSystem
    $cs = Get-CimInstance Win32_ComputerSystem
    $version = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $m['windows'] = "$($os.Caption) $($version.DisplayVersion) build $($version.CurrentBuild).$($version.UBR)"
    $m['memory MB'] = [math]::Round($cs.TotalPhysicalMemory / 1MB)
    $m['processors'] = $cs.NumberOfLogicalProcessors
    $m['hypervisor present'] = $cs.HypervisorPresent
    $m['domain'] = if ($cs.PartOfDomain) { "joined to $($cs.Domain)" } else { "not joined ($($cs.Workgroup))" }
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $wsl = (& wsl.exe --version 2>&1 | Out-String) -replace "`0", ''
    $wslc = (& wslc --version 2>&1 | Out-String)
    $ErrorActionPreference = $previous
    $m['wsl --version'] = ($wsl -split "`r?`n" | Where-Object { $_ } | Select-Object -First 3) -join '; '
    $m['wslc --version'] = $wslc.Trim()
    try {
        $defender = Get-MpComputerStatus
        $m['Defender real-time protection'] = $defender.RealTimeProtectionEnabled
        $m['Defender exclusions'] = ((Get-MpPreference).ExclusionPath -join ', ')
    } catch { $m['Defender'] = "not read: $($_.Exception.Message)" }
    $m['free space on C: GB'] = [math]::Round((Get-PSDrive C).Free / 1GB)
    $m['winhttp proxy'] = ((netsh winhttp show proxy) -join ' ').Trim()
    if (-not $cs.HypervisorPresent) { $reasons += 'no hypervisor: enable virtualization and install WSL (wsl --install --no-distribution), then restart' }
    if ($wsl -notmatch '(\d+)\.(\d+)\.(\d+)') { $reasons += 'wsl --version does not answer: install WSL 3.0.5 or later' }
    elseif ([version]"$($Matches[1]).$($Matches[2]).$($Matches[3])" -lt [version]'3.0.5') { $reasons += "WSL $($Matches[0]) is older than 3.0.5" }
    if (-not $NoDomain -and -not $cs.PartOfDomain) { $reasons += 'the machine is not joined to a domain (or run with -NoDomain)' }
    $status = if ($reasons.Count) { 'fail' } else { 'pass' }
    Save-Record 'S01' $status $m $reasons
    return $status -eq 'pass'
}

function Install-Spike($s) {
    Assert-Administrator
    if (-not (Invoke-MachineCheck)) { throw 'The machine does not meet the prerequisites (S01 above).' }
    $images = Join-Path $PSScriptRoot 'images\spike-images.tar'
    if (-not (Test-Path $images)) { throw "$images is missing: the package is not whole." }
    if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
        Say "The service $ServiceName is installed already; it is removed and installed again."
        Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue
        sc.exe delete $ServiceName | Out-Null
        Start-Sleep -Seconds 2
    }
    foreach ($folder in 'program', 'images', 'results', 'logs', 'config', 'runs', 'WslcData') { New-Item -ItemType Directory -Force (Join-Path $Data $folder) | Out-Null }
    Copy-Item (Join-Path $PSScriptRoot 'bin\*') (Join-Path $Data 'program') -Recurse -Force
    Copy-Item $images (Join-Path $Data 'images') -Force
    $ports = $s.Ports
    $settings = [ordered]@{
        data = $Data; sessionName = 'dbdatakit-spike'; sessionMemoryMb = $s.SessionMemoryMB; sessionCpus = $s.SessionCpus
        hostLoopbackName = $s.HostLoopbackName; noDomain = [bool]$NoDomain; ports = $ports
        domain = [ordered]@{
            domain = $s.Domain; realm = $s.Realm; serviceAccount = $s.ServiceAccount; serviceAccountKvno = $s.ServiceAccountKvno; spnHost = $s.SpnHost
            salt = $s.Salt; sqlServer = $s.SqlServer; postgresHost = $s.PostgresHost; postgresDatabase = $s.PostgresDatabase; postgresUser = $s.PostgresUser
            iisUrl = $s.IisUrl; ldapUser = $s.LdapUser
        }
    }
    $settings | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 (Join-Path $Data 'spike.json')
    $bytes = New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    $token = [Convert]::ToBase64String($bytes)
    Set-Content -NoNewline -Encoding ASCII (Join-Path $Data 'control.token') $token

    Say "== The service $ServiceName under $Account, started at boot"
    sc.exe create $ServiceName binPath= "`"$Exe`" serve --data `"$Data`"" obj= $Account start= auto DisplayName= 'DbDataKit container spike' | Out-Host
    if ($LASTEXITCODE) { throw "sc.exe create failed ($LASTEXITCODE)" }
    sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

    Say '== Access lists: SYSTEM and Administrators, and the service account (modify; full control of the wslc data)'
    icacls $Data /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "${Account}:(OI)(CI)M" | Out-Null
    icacls (Join-Path $Data 'WslcData') /grant:r "${Account}:(OI)(CI)F" | Out-Null
    icacls (Join-Path $Data 'control.token') /inheritance:r /grant:r '*S-1-5-18:F' '*S-1-5-32-544:F' "${Account}:R" | Out-Null
    icacls $Data | Out-Host

    Say '== URL reservations for HTTP.sys, for the service account by its SID'
    $sid = (New-Object Security.Principal.NTAccount $Account).Translate([Security.Principal.SecurityIdentifier]).Value
    foreach ($url in "http://+:$($ports.FrontHttp)/", "https://+:$($ports.FrontHttps)/", "http://localhost:$($ports.Control)/") {
        netsh http delete urlacl url=$url 2>&1 | Out-Null
        netsh http add urlacl url=$url "sddl=D:(A;;GX;;;$sid)" | Out-Host
        if ($LASTEXITCODE) { throw "netsh could not reserve $url for $Account ($LASTEXITCODE)" }
    }

    Say "== The front's certificate on port $($ports.FrontHttps)"
    $thumbprint = $s.CertificateThumbprint
    if (-not $thumbprint) {
        $names = @([Net.Dns]::GetHostEntry('').HostName, $env:COMPUTERNAME, 'localhost') + @($s.SpnHost | Where-Object { $_ })
        $certificate = New-SelfSignedCertificate -DnsName ($names | Select-Object -Unique) -CertStoreLocation Cert:\LocalMachine\My -FriendlyName 'DbDataKit spike front' -NotAfter (Get-Date).AddMonths(3)
        $thumbprint = $certificate.Thumbprint
        Set-Content (Join-Path $Data 'certificate.txt') $thumbprint
        Say "made a self-signed certificate $thumbprint for $($names -join ', ')"
    }
    netsh http delete sslcert ipport=0.0.0.0:$($ports.FrontHttps) 2>&1 | Out-Null
    netsh http add sslcert ipport=0.0.0.0:$($ports.FrontHttps) certhash=$thumbprint appid=$HttpsAppId | Out-Host

    Say '== Firewall rules for the front and the published ports (the second machine reaches them)'
    Remove-NetFirewallRule -Group $FirewallGroup -ErrorAction SilentlyContinue
    New-NetFirewallRule -Name 'DbDataKitSpike-front' -DisplayName 'DbDataKit spike: the front' -Group $FirewallGroup -Direction Inbound -Protocol TCP -LocalPort $ports.FrontHttp, $ports.FrontHttps -Action Allow | Out-Null
    New-NetFirewallRule -Name 'DbDataKitSpike-published' -DisplayName 'DbDataKit spike: ports wslc publishes' -Group $FirewallGroup -Direction Inbound -Protocol TCP -LocalPort $ports.ServiceAHttp, $ports.ServiceAH2c, $ports.ServiceANegotiate, $ports.ServiceBHttp -Action Allow | Out-Null

    Say '== Start the service (it loads the images into its session the first time, which takes a few minutes)'
    Start-Service $ServiceName
    $status = Wait-Ready 900
    if (-not $status -or -not $status.ready) {
        Show-ServiceLog
        throw 'The service did not get ready; its log is above.'
    }
    Say "The service is ready: session generation $($status.generation), started in $($status.lastStartMs) ms."
}

function Show-ServiceLog {
    $log = Join-Path $Data 'logs\service.log'
    if (Test-Path $log) { Say "--- the last lines of $log"; Get-Content $log -Tail 40 | Out-Host }
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-30); Level = 1, 2 } -ErrorAction SilentlyContinue |
        Select-Object -First 10 | ForEach-Object { Say "$($_.TimeCreated) $($_.ProviderName): $($_.Message)" }
}

function Test-Selected([string] $id) { return (-not $Only) -or (($Only -split ',') -contains $id) }

function Invoke-Run($s) {
    Assert-Administrator
    if (-not (Get-Service $ServiceName -ErrorAction SilentlyContinue)) { throw 'The spike is not installed: run spike.ps1 install first.' }
    if ((Get-Service $ServiceName).Status -ne 'Running') { Start-Service $ServiceName }
    $status = Wait-Ready 600
    if (-not $status -or -not $status.ready) { Show-ServiceLog; throw 'The service is not ready.' }
    $failed = New-Object System.Collections.Generic.List[string]
    function Check([string] $id, [hashtable] $arguments = @{}, [string] $password = $null) {
        if (-not (Test-Selected $id)) { return }
        if ((Invoke-Check $id $arguments $password) -ne 0) { $failed.Add($id) }
    }

    if (Test-Selected 'S01') { if (-not (Invoke-MachineCheck)) { $failed.Add('S01') } }
    foreach ($id in 'S02', 'S06', 'S07', 'S08', 'S09', 'S10', 'S11', 'S13') { Check $id }

    if (Test-Selected 'S14') {
        Check 'S14'
        $m = [ordered]@{ 'winhttp proxy' = ((netsh winhttp show proxy) -join ' ').Trim(); 'proxy variables' = "HTTP_PROXY=$env:HTTP_PROXY HTTPS_PROXY=$env:HTTPS_PROXY" }
        if (-not $NoDomain) {
            try { $m['SRV on Windows'] = ((Resolve-DnsName "_ldap._tcp.dc._msdcs.$($s.Domain)" -Type SRV | Where-Object { $_.NameTarget } | ForEach-Object { "$($_.NameTarget):$($_.Port)" }) -join '; ') }
            catch { $m['SRV on Windows'] = "failed: $($_.Exception.Message)" }
        }
        Save-Record 'S14' 'measured' $m
    }

    if ((Test-Selected 'S15') -or (Test-Selected 'S17')) {
        Say '== S15 and S17 from this machine: through the front and to the published ports'
        $p = $s.Ports
        $code = Invoke-Spike @('client', 'front', '--server', 'localhost', '--source', 'local', '--mb', "$($s.DownloadMB)", '--out', $Results,
            '--front-http', "$($p.FrontHttp)", '--front-https', "$($p.FrontHttps)", '--direct', "$($p.ServiceAHttp)", '--direct-h2c', "$($p.ServiceAH2c)")
        if ($code -ne 0) { $failed.Add('S15/S17') }
    }

    if (Test-Selected 'S04') {
        Check 'S04' @{ phase = 'before' }
        $before = Get-Status
        Say '-- restart the service (Restart-Service)'
        $watch = [Diagnostics.Stopwatch]::StartNew()
        Restart-Service $ServiceName -Force
        $after = Wait-Ready 600 { param($x) $x.pid -ne $before.pid }
        $restartMs = $watch.ElapsedMilliseconds
        Check 'S04' @{ phase = 'after-restart' }
        Say '-- stop the service process at once (Stop-Process -Force); the service manager starts it again after 5 seconds'
        $watch.Restart()
        Stop-Process -Id $after.pid -Force
        # a lab run that tries remedies of its own (testenv/windows-domain/spike-tools/remedy.py) takes over once the process is killed
        if ($env:SPIKE_S04_STOP_AFTER_KILL) { Say '-- killed; the lab takes over'; Set-Content 'C:\lab\s04-killed.txt' "$($after.pid)"; throw 'S04: stopped after the kill, as asked' }
        $m = [ordered]@{ 'Restart-Service until the service was ready again, ms' = $restartMs }
        # A killed process's session can keep its name, and the new process cannot start a session until it is free: what frees it is
        # measured in turn (a minute, then wsl --shutdown, then a restart of WSLService).
        $again = Wait-Ready 60 { param($x) $x.pid -ne $after.pid }
        $m['killed: ready within 60 s'] = [bool]($again -and $again.ready)
        foreach ($remedy in @(
                @{ label = 'wsl --shutdown'; wait = 60; action = { & wsl.exe --shutdown } },
                @{ label = 'Restart-Service WSLService'; wait = 180; action = { Restart-WslService } })) {
            if ($again -and $again.ready) { break }
            # WSLService does not stop while a session the service left is still there: the restart is not tried, and the record says why
            $leftSessions = Get-LeftSessions
            if ($remedy.label -like '*WSLService*' -and $leftSessions.Count) { $m["killed: $($remedy.label)"] = "not tried: a session left earlier keeps WSLService from stopping: $($leftSessions -join '; ')"; continue }
            if ($again -and $again.starting) { $m["killed: the new process's session, before $($remedy.label)"] = $again.starting }
            Say "-- the service is not back; $($remedy.label)"
            $previous = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try { & $remedy.action 2>&1 | Out-Host } catch { $m["$($remedy.label)"] = "failed: $($_.Exception.Message)" }
            $ErrorActionPreference = $previous
            $again = Wait-Ready $remedy.wait { param($x) $x.pid -ne $after.pid }
            $m["killed: ready after $($remedy.label)"] = [bool]($again -and $again.ready)
        }
        if (-not $again -or -not $again.ready) { Restart-Service $ServiceName -Force; $again = Wait-Ready 300 }
        $m['killed until the service was ready again, ms'] = $watch.ElapsedMilliseconds
        # with a session left earlier, the new process takes the next session when the killed process's session keeps its name
        if ($again -and $again.ready -and $again.session -ne $after.session) { $m['killed: the new process took the next session'] = "$($again.session), since $($after.session) stayed taken" }
        if (-not $again -or -not $again.ready) {
            # every later check would wait for the session up to its own limit: the run stops here, naming what the service is waiting on
            $waiting = if ($again) { "session $($again.session): $($again.starting)" } else { 'the service does not answer' }
            Save-Record 'S04' 'fail' $m @("after-kill: the service did not start its session again within 5 minutes of its own restart: $waiting")
            Show-ServiceLog
            throw "S04: the service did not start its session again after its process was killed ($waiting); the checks after S04 were not run."
        }
        Check 'S04' @{ phase = 'after-kill' }
        Save-Record 'S04' 'measured' $m
    }

    if (Test-Selected 'S05') {
        Check 'S05' @{ phase = 'before' }
        $m = [ordered]@{}
        foreach ($step in @(
                @{ name = 'after-wsl-shutdown'; label = 'wsl --shutdown'; wait = 60; action = { & wsl.exe --shutdown } },
                @{ name = 'after-wslservice-restart'; label = 'Restart-Service WSLService'; wait = 180; action = { Restart-WslService } })) {
            # WSLService does not stop while a session the service left is still there (its end did not return): that phase is recorded as
            # not tried, with the sessions that kept it, instead of a restart that waits for good
            $leftSessions = Get-LeftSessions
            if ($step.name -eq 'after-wslservice-restart' -and $leftSessions.Count) { $m["$($step.label)"] = "not tried: a session left earlier keeps WSLService from stopping: $($leftSessions -join '; ')"; continue }
            $start = Get-Status
            $at = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
            Say "-- $($step.label)"
            $previous = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            try { & $step.action 2>&1 | Out-Host } catch { $m["$($step.label)"] = "failed: $($_.Exception.Message)" }
            $ErrorActionPreference = $previous
            $back = Wait-Ready $step.wait { param($x) $x.generation -gt $start.generation -and $x.containers.'spike-svc-a' -eq 'Running' -and $x.containers.'spike-svc-b' -eq 'Running' }
            $m["$($step.label): generation before, after"] = "$($start.generation), $(if ($back) { $back.generation } else { 'no answer' })"
            $m["$($step.label): waited ms"] = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() - $at
            Check 'S05' @{ phase = $step.name; at = $at }
        }
        Save-Record 'S05' 'measured' $m
    }

    if (Test-Selected 'S12') {
        $before = Get-VmMemory
        Check 'S12'
        $after = Get-VmMemory
        Say '-- one minute for the memory to return to Windows'
        Start-Sleep -Seconds 60
        $later = Get-VmMemory
        Save-Record 'S12' 'measured' ([ordered]@{
                'VM memory before (vmmem MB, free MB)' = "$($before.vmmemMB), $($before.freeMB) ($($before.processes))"
                'VM memory right after' = "$($after.vmmemMB), $($after.freeMB) ($($after.processes))"
                'VM memory a minute later' = "$($later.vmmemMB), $($later.freeMB) ($($later.processes))"
            })
    }

    # last of the checks that need no domain: it starts and ends a second wslc session
    Check 'S25'

    if (-not $NoDomain) {
        if ((Test-Selected 'S19') -or (Test-Selected 'S20')) {
            $secure = Read-Host "The password of the service account $($s.ServiceAccount)" -AsSecureString
            $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
            Check 'S19' @{} $plain
            $plain = $null
        }
        Check 'S21'
    }

    Say ''
    Show-Summary
    if ($failed.Count) { Say "Checks that did not pass: $($failed -join ', ') (the records in $Results say why)"; exit 1 }
    Say "Every check that ran passed or recorded what it found. Next: .\spike.ps1 collect"
}

function Invoke-AfterReboot {
    Assert-Administrator
    $boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime()
    $service = Get-Service $ServiceName -ErrorAction SilentlyContinue
    $m = [ordered]@{ 'machine booted (UTC)' = $boot.ToString('o') }
    $reasons = @()
    if (-not $service) { throw 'The spike is not installed.' }
    $m['service'] = "$($service.Status), start type $($service.StartType)"
    $starts = @(Get-Content (Join-Path $Results 'starts.jsonl') -ErrorAction SilentlyContinue | ForEach-Object { $_ | ConvertFrom-Json })
    $first = $starts | Where-Object { [DateTimeOffset]::Parse($_.processStarted).UtcDateTime -gt $boot } | Select-Object -First 1
    if (-not $first) {
        $reasons += 'the service did not start after the last boot'
    } else {
        $m['service process started after boot, s'] = [math]::Round(([DateTimeOffset]::Parse($first.processStarted).UtcDateTime - $boot).TotalSeconds)
        $m['users signed in when it started (explorer processes)'] = $first.signedInUsers
        $m['account'] = $first.account
        if ($first.PSObject.Properties['sessionStartMs']) { $m['session and containers started in ms'] = $first.sessionStartMs }
        if ($first.PSObject.Properties['found']) { $m['containers found from before the restart'] = ($first.found | ConvertTo-Json -Compress) }
        if ($first.PSObject.Properties['error']) { $reasons += "the session did not start: $($first.error)" }
        if ($first.signedInUsers -gt 0) { $m['note'] = 'someone was signed in when the service started, so the start with nobody signed in is not shown' }
    }
    $status = Wait-Ready 300
    $m['ready now'] = [bool]($status -and $status.ready)
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $m['signed in now'] = ((query user 2>&1) -join ' | ')
    $ErrorActionPreference = $previous
    $state = if ($reasons.Count) { 'fail' } elseif ($first.signedInUsers -gt 0) { 'measured' } else { 'pass' }
    Save-Record 'S03' $state $m $reasons
}

function Show-Summary {
    $records = Get-Records $Results
    foreach ($group in ($records | Group-Object id | Sort-Object Name)) {
        $parts = ($group.Group | ForEach-Object { "$($_.source) $($_.status)" }) -join ', '
        Say ("{0}  {1,-9} {2}" -f $group.Name, (Get-Worst $group.Group), $parts)
    }
}

function Get-Records([string] $folder) {
    if (-not (Test-Path $folder)) { return @() }
    return @(Get-ChildItem $folder -Recurse -Filter 'S*.json' | Where-Object { $_.Name -match '^S\d\d\.[a-z]+\.json$' } |
            ForEach-Object { Get-Content $_.FullName -Raw | ConvertFrom-Json })
}

function Get-Worst($records) {
    $rank = @{ error = 5; fail = 4; pass = 3; measured = 2; skipped = 1 }
    $worst = 'skipped'
    foreach ($r in $records) { if ($rank[$r.status] -gt $rank[$worst]) { $worst = $r.status } }
    return $worst
}

function Invoke-Collect {
    Assert-Administrator
    if ((Get-Service $ServiceName -ErrorAction SilentlyContinue) -and (Get-Status)) {
        # a service still busy with a check that did not return answers no S24 in time; the results are collected without it
        Invoke-Check 'S24' -minutes 3 | Out-Null
        $previous = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        & $Exe control status --data $Data | Set-Content (Join-Path $Results 'status.json')
        $ErrorActionPreference = $previous
    }
    $stage = Join-Path ([IO.Path]::GetTempPath()) ("spike-results-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    New-Item -ItemType Directory -Force $stage | Out-Null
    if (Test-Path $Results) { Copy-Item (Join-Path $Results '*') $stage -Recurse -Force }
    foreach ($file in 'logs\service.log', 'spike.json') { if (Test-Path (Join-Path $Data $file)) { Copy-Item (Join-Path $Data $file) $stage } }
    # what the second machine and Linux sent: remote-results*.zip and linux-results*.tar.gz copied beside this script
    foreach ($zip in Get-ChildItem $PSScriptRoot -Filter 'remote-results*.zip' -ErrorAction SilentlyContinue) { Expand-Archive $zip.FullName (Join-Path $stage "remote\$($zip.BaseName)") -Force }
    foreach ($tar in Get-ChildItem $PSScriptRoot -Filter 'linux-results*.tar.gz' -ErrorAction SilentlyContinue) {
        $target = Join-Path $stage "linux\$($tar.Name -replace '\.tar\.gz$', '')"
        New-Item -ItemType Directory -Force $target | Out-Null
        tar -xzf $tar.FullName -C $target
    }
    $since = (Get-Date).AddDays(-30)
    Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Service Control Manager'; StartTime = $since } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -match 'DbDataKit|WSL' } | Select-Object -First 300 | ForEach-Object { "$($_.TimeCreated.ToString('o')) $($_.Id) $($_.Message)" } |
        Set-Content (Join-Path $stage 'events-service-manager.txt')
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $since; Level = 1, 2, 3 } -ErrorAction SilentlyContinue |
        Where-Object { $_.Message -match 'dbdatakit|wsl' } | Select-Object -First 300 | ForEach-Object { "$($_.TimeCreated.ToString('o')) $($_.ProviderName) $($_.Id) $($_.Message)" } |
        Set-Content (Join-Path $stage 'events-application.txt')

    $records = Get-Records $stage
    $checks = foreach ($id in $Titles.Keys) {
        $parts = @($records | Where-Object { $_.id -eq $id })
        [ordered]@{ id = $id; title = $Titles[$id]; status = $(if ($parts.Count) { Get-Worst $parts } else { 'not run' }); parts = $parts }
    }
    [ordered]@{ machine = $env:COMPUTERNAME; collected = (Get-Date).ToUniversalTime().ToString('o'); checks = @($checks) } |
        ConvertTo-Json -Depth 8 | Set-Content -Encoding UTF8 (Join-Path $stage 'results.json')
    $md = New-Object System.Text.StringBuilder
    [void]$md.AppendLine("# Container spike results, $env:COMPUTERNAME, $((Get-Date).ToString('yyyy-MM-dd HH:mm'))").AppendLine()
    [void]$md.AppendLine('| Id | Checks | Status | Parts |').AppendLine('| --- | --- | --- | --- |')
    foreach ($c in $checks) { [void]$md.AppendLine("| $($c.id) | $($c.title) | $($c.status) | $((@($c.parts) | ForEach-Object { "$($_.source) $($_.status)" }) -join ', ') |") }
    foreach ($c in $checks) {
        if (-not @($c.parts).Count) { continue }
        [void]$md.AppendLine().AppendLine("## $($c.id): $($c.title)").AppendLine()
        foreach ($part in $c.parts) {
            [void]$md.AppendLine("$($part.source): **$($part.status)** $(@($part.reasons) -join '; ')").AppendLine()
            foreach ($property in $part.measurements.PSObject.Properties) { [void]$md.AppendLine("- $($property.Name): $($property.Value)") }
            [void]$md.AppendLine()
        }
    }
    Set-Content -Encoding UTF8 (Join-Path $stage 'results.md') $md.ToString()
    $zip = Join-Path $PSScriptRoot 'results.zip'
    Compress-Archive (Join-Path $stage '*') $zip -Force
    Remove-Item $stage -Recurse -Force
    Say "The results are in $zip. Send it back; results.md inside it is the summary."
}

# The processes that hold any of the files, as Windows' Restart Manager names them (the holder of an attached virtual disk can be the system itself,
# which it does not name).
function Get-FileHolders([string[]] $files) {
    if (-not ('SpikeRestartManager' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class SpikeRestartManager {
    [StructLayout(LayoutKind.Sequential)]
    struct UniqueProcess { public int ProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME StartTime; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessInfo {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
        public int ApplicationType; public uint AppStatus; public uint TSSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint handle, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint handle);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint handle, uint files, string[] names, uint applications, UniqueProcess[] processes, uint services, string[] serviceNames);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint handle, out uint needed, ref uint count, [In, Out] ProcessInfo[] info, ref uint reasons);
    public static string[] Holders(string[] files) {
        uint handle;
        int rc = RmStartSession(out handle, 0, new StringBuilder(64));
        if (rc != 0) return new[] { "(Restart Manager did not start: error " + rc + ")" };
        try {
            rc = RmRegisterResources(handle, (uint)files.Length, files, 0, null, 0, null);
            if (rc != 0) return new[] { "(Restart Manager did not take the files: error " + rc + ")" };
            uint needed, count = 0, reasons = 0;
            ProcessInfo[] info = null;
            rc = RmGetList(handle, out needed, ref count, null, ref reasons);
            if (rc == 234) { info = new ProcessInfo[needed]; count = needed; rc = RmGetList(handle, out needed, ref count, info, ref reasons); }
            if (rc != 0) return new[] { "(Restart Manager did not list the holders: error " + rc + ")" };
            var list = new List<string>();
            for (int i = 0; i < count; i++) {
                var p = info[i];
                list.Add(p.AppName + " (process " + p.Process.ProcessId + (string.IsNullOrEmpty(p.ServiceShortName) ? "" : ", service " + p.ServiceShortName) + ")");
            }
            return list.ToArray();
        } finally { RmEndSession(handle); }
    }
}
'@
    }
    try { $holders = @([SpikeRestartManager]::Holders($files)) } catch { $holders = @("(Restart Manager failed: $($_.Exception.GetBaseException().Message))") }
    $vms = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'vmmem*' -or $_.ProcessName -eq 'vmwp' } | ForEach-Object { "$($_.ProcessName) ($($_.Id))" })
    $named = if ($holders.Count) { $holders -join ', ' } else { 'no process Restart Manager can name' }
    return "held by $named; virtual machine processes running: $(if ($vms.Count) { $vms -join ', ' } else { 'none' })"
}

# The files of the wslc sessions' storage folders (their disks) that a process still holds open: each is opened for writing with no sharing.
function Get-HeldSessionFiles {
    $held = @()
    foreach ($folder in @(Get-ChildItem $Data -Directory -Filter 'WslcData*' -ErrorAction SilentlyContinue)) {
        foreach ($file in @(Get-ChildItem $folder.FullName -File -Recurse -Force -ErrorAction SilentlyContinue)) {
            try { [IO.File]::Open($file.FullName, 'Open', 'ReadWrite', 'None').Dispose() }
            catch {
                $e = $_.Exception.GetBaseException()
                # a sharing or lock violation: another process has the file open
                if (($e -is [IO.IOException]) -and (($e.HResult -band 0xFFFF) -in @(32, 33))) { $held += $file.FullName }
            }
        }
    }
    return , $held
}

# Waits until no wslc session's disk in the data folder is held, looking every two seconds; answers the files still held after $seconds.
function Wait-SessionFilesReleased([int] $seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ($true) {
        $held = Get-HeldSessionFiles
        if (-not $held.Count -or (Get-Date) -ge $deadline) { return , $held }
        Start-Sleep -Seconds 2
    }
}

# The wslc sessions of the spike still running, from their memory processes (vmmem<session name>), each with its virtual machine worker
# (vmwp.exe, the memory process's parent) and whether that worker has exited while Windows still holds its machine.
function Get-LeftSessionWorkers {
    foreach ($vm in @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'vmmemdbdatakit-spike*' })) {
        $parent = Get-CimInstance Win32_Process -Filter "ProcessId = $($vm.ParentProcessId)" -ErrorAction SilentlyContinue
        $worker = if (-not $parent) { "not running ($($vm.ParentProcessId))" } else {
            $state = try { if ((Get-Process -Id $parent.ProcessId -ErrorAction Stop).HasExited) { 'exited' } else { 'running' } } catch { 'exited' }
            "$($parent.Name) ($($parent.ProcessId), $state)"
        }
        [pscustomobject]@{ Session = $vm.Name.Substring(5); Memory = $vm.ProcessId; Worker = $worker }
    }
}

# The host compute service's list of virtual machines and containers, for the record of a session left behind (hcsdiag ships with the
# Windows features WSL needs; nothing is printed where it is missing). It is ended after 20 s: it waits on the same service as a machine that
# does not stop.
function Show-ComputeSystems {
    $hcsdiag = Join-Path $env:SystemRoot 'System32\hcsdiag.exe'
    if (-not (Test-Path $hcsdiag)) { return }
    $out = [IO.Path]::GetTempFileName()
    $process = Start-Process -FilePath $hcsdiag -ArgumentList 'list' -NoNewWindow -PassThru -RedirectStandardOutput $out
    $ended = $process.WaitForExit(20000)
    Say '--- hcsdiag list'
    Get-Content $out -ErrorAction SilentlyContinue | Out-Host
    if (-not $ended) { Say '(hcsdiag did not end within 20 s and was ended)'; Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    Remove-Item $out -ErrorAction SilentlyContinue
}

# Stops the spike's service, waiting at most 90 s: a service whose session's end does not return cannot stop on its own (Stop-Service would wait
# for good), so its process is ended then.
function Stop-SpikeService {
    $service = Get-Service $ServiceName -ErrorAction SilentlyContinue
    if (-not $service -or $service.Status -eq 'Stopped') { return }
    Stop-Service $ServiceName -Force -NoWait -ErrorAction SilentlyContinue
    try { $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(90)) }
    catch {
        $process = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue).ProcessId
        Say "The service did not stop within 90 s; its process $process is ended."
        if ($process) { Stop-Process -Id $process -Force -ErrorAction SilentlyContinue }
    }
}

function Invoke-Remove {
    Assert-Administrator
    $left = @()
    if (Get-Service $ServiceName -ErrorAction SilentlyContinue) {
        $status = Get-Status
        if ($status) {
            Invoke-Spike @('control', 'remove', '--data', $Data) | Out-Null
            # the end of the session that remove asks for can leave it too, so the list is read again after it
            $after = Get-Status
            if ($after) { $status = $after }
            if ($status.PSObject.Properties['left']) { $left = @($status.left); foreach ($session in $left) { Say "The service could not end a wslc session: $session" } }
        }
        Stop-SpikeService
        sc.exe delete $ServiceName | Out-Host
    }
    # the service also writes the sessions it left to its data folder, which is read when it no longer answers (a check still waiting on one)
    $leftFile = Join-Path $Data 'sessions-left.json'
    if (Test-Path $leftFile) {
        try { $left = @(@($left) + @((Get-Content $leftFile -Raw | ConvertFrom-Json).left) | Where-Object { $_ } | Sort-Object -Unique) }
        catch { Say "$leftFile could not be read: $($_.Exception.Message)" }
    }
    # A wslc session keeps its disks (storage.vhdx and swap.vhdx in its storage folder) attached until its virtual machine has stopped, and the
    # folder cannot be deleted before. A session whose Terminate did not return (S25 records when) has a virtual machine that Windows did not
    # stop: its worker (vmwp.exe) has exited, the system (process 4) still holds the disks, and WSLService cannot stop either. Nothing the
    # spike can end releases them; restarting Windows does. Such a folder is left in place and named, and the rest is removed. A disk held
    # in any other folder, or by anything else, fails the removal.
    $held = Wait-SessionFilesReleased 60
    $kept = @()
    if ($held.Count) {
        Say "Still held 60 s after the service stopped: $($held -join ', '), $(Get-FileHolders $held)."
        Show-ComputeSystems
        foreach ($w in @(Get-LeftSessionWorkers)) { Say "The wslc session $($w.Session) is still running: its memory process $($w.Memory), its worker $($w.Worker)." }
        $leftFolders = @($left | ForEach-Object { if ($_ -match ' in (.+?): ') { $Matches[1].TrimEnd('\') } })
        $inLeft = { param($file) @($leftFolders | Where-Object { $file.StartsWith($_ + '\', [StringComparison]::OrdinalIgnoreCase) }) }
        $unexplained = @($held | Where-Object { -not @(& $inLeft $_).Count })
        if ($unexplained.Count) {
            throw "The wslc sessions' disks are still held 60 s after the service stopped, and the service reported no session left in their folders: $($unexplained -join ', '), $(Get-FileHolders $unexplained). $Data is left in place; remove it once they are released."
        }
        $kept = @($held | ForEach-Object { & $inLeft $_ } | Sort-Object -Unique)
        $message = "Left in place: $($kept -join ', '). Windows still holds the virtual machine of a wslc session that did not stop, and its disks with it; restart Windows, then delete the folder."
        Say $message
        if ($env:GITHUB_ACTIONS) { Write-Host "::warning::$message" }
    }
    $s = Import-PowerShellDataFile $Settings
    $ports = $s.Ports
    foreach ($url in "http://+:$($ports.FrontHttp)/", "https://+:$($ports.FrontHttps)/", "http://localhost:$($ports.Control)/") { netsh http delete urlacl url=$url 2>&1 | Out-Null }
    netsh http delete sslcert ipport=0.0.0.0:$($ports.FrontHttps) 2>&1 | Out-Null
    $made = Join-Path $Data 'certificate.txt'
    if (Test-Path $made) { Remove-Item "Cert:\LocalMachine\My\$((Get-Content $made).Trim())" -ErrorAction SilentlyContinue }
    Remove-NetFirewallRule -Group $FirewallGroup -ErrorAction SilentlyContinue
    if ((Test-Path $Results) -and -not (Test-Path (Join-Path $PSScriptRoot 'results.zip'))) {
        $kept = Join-Path $PSScriptRoot ("results-kept-" + (Get-Date).ToString('yyyyMMdd-HHmmss'))
        Copy-Item $Results $kept -Recurse
        Say "No results.zip was made, so the results were copied to $kept before the data folder was removed."
    }
    if (Test-Path $Data) {
        if ($kept.Count) {
            # a process that called into the session that did not stop may not end either, and keeps its files: they are named and left too
            $notRemoved = @()
            foreach ($item in @(Get-ChildItem $Data -Force | Where-Object { $kept -notcontains $_.FullName })) {
                try { Remove-Item $item.FullName -Recurse -Force -ErrorAction Stop } catch { $notRemoved += "$($item.FullName) ($($_.Exception.Message))" }
            }
            if ($notRemoved.Count) {
                $message = "Also left in place, held by a process that did not end with that session: $($notRemoved -join '; ')"
                Say $message
                if ($env:GITHUB_ACTIONS) { Write-Host "::warning::$message" }
            }
        }
        else { Remove-Item $Data -Recurse -Force }
    }
    if ($kept.Count) { Say "The spike is removed but for $($kept -join ', '): its service, URL reservations, certificate binding and firewall rules, and its other folders." }
    else { Say 'The spike is removed: its service, folders, URL reservations, certificate binding and firewall rules.' }
}

switch ($Phase) {
    'check' { [void](Read-Settings); if (Invoke-MachineCheck) { Say 'The machine is ready for the spike: .\spike.ps1 install' } else { exit 1 } }
    'install' { Install-Spike (Read-Settings) }
    'run' { Invoke-Run (Read-Settings) }
    'after-reboot' { Invoke-AfterReboot }
    'soak' { Assert-Administrator; Invoke-Spike @('control', 'soak-on', '--data', $Data) | Out-Null; Say 'The soak records the containers every minute until .\spike.ps1 collect (or control soak-off). Leave the machine running for some days.' }
    'collect' { Invoke-Collect }
    'remove' { Invoke-Remove }
}
