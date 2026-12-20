#Requires -Version 7.4
<#
The host service on Windows with its services in the VM keeper's VM (docs/host-service.md, "On Windows, in the VM keeper's VM"): `dbdatakit service
install` makes the VM, registers the Windows service DbDataKit and starts it; the service starts the VM, and the Linux host inside starts the
console, the Gateway and the Runner from the images on the seed disk. The check reaches the suite the way a person on Windows does: the host's
commands (`status`, `logs`, `config show`, the console's `instance list`) on Windows, passed to the host inside through the keeper's channel; the console's web
address through the front on this machine, with this machine's certificate; and the Runner's management listener, which the front passes through to
the Runner's own TLS. It reads the service's record in the Application event log, with the host in the VM's entries the service follows, then stops the service, which shuts the VM down, and uninstalls it,
which removes the front's firewall rules.

Run as an administrator of a machine with the Hyper-V role and nothing of an earlier install in C:\ProgramData\DbDataKit, with the images saved in
one archive, the host's Linux release packaged and the host's Windows program published:
  pwsh DbDataHost/tests/check-windows-host.ps1 <the dbdatakit program> <the release's zip> <a folder for the OS images> <the images' archive> `
    console=<image> gateway=<image> runner=<image> runtime=<image> state=<image>
The archive is `docker save` of the five images. The check boots the first release of the system pinned for Hyper-V
(Shared/src/DbDataKit.VmKeeper/os-images.json); the folder of the OS images may hold it already, from a cache.

Hyper-V on the CI runners often does not turn the VM off once its guest has shut down (HyperVHang.psm1): when the service's stop ends in that hang,
the check warns and passes, since everything before the stop was checked. Every other failure fails it.
#>
param(
    [Parameter(Mandatory, Position = 0)][string]$Program,
    [Parameter(Mandatory, Position = 1)][string]$Release,
    [Parameter(Mandatory, Position = 2)][string]$OsImages,
    [Parameter(Mandatory, Position = 3)][string]$Archive,
    [Parameter(ValueFromRemainingArguments)][string[]]$Named
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'HyperVHang.psm1')

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$os = 'fedora-coreos'
if (-not (Test-Path $Program -PathType Leaf) -and (Test-Path "$Program.exe" -PathType Leaf)) { $Program = "$Program.exe" }
$Program = (Resolve-Path $Program).Path
$Release = (Resolve-Path $Release).Path
$Archive = (Resolve-Path $Archive).Path

$images = @{}
foreach ($given in $Named) { $at = $given.IndexOf('='); $images[$given.Substring(0, $at)] = $given.Substring($at + 1) }
foreach ($needed in 'console', 'gateway', 'runner', 'runtime', 'state') {
    if (-not $images.ContainsKey($needed)) { throw "name the image $needed=<image>" }
}

$base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$work = Join-Path $base ("dbdatakit-windows-host-check-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $work | Out-Null
# the host's own folder and settings on Windows, where the service reads them when no other file is named
$folders = 'C:\ProgramData\DbDataKit'
$vm = Join-Path $folders 'vm'
$settingsFile = Join-Path $folders 'host.yaml'
if (Test-Path $folders) { throw "$folders is there already; the check installs the host on a machine without one" }
$service = 'DbDataKit'
$name = 'suite.dbdatakit.test'

$pins = Get-Content (Join-Path $repo 'Shared/src/DbDataKit.VmKeeper/os-images.json') -Raw | ConvertFrom-Json
$from = @($pins.images | Where-Object { $_.os -eq $os -and $_.platform -eq 'hyperv' } | ForEach-Object version)[0]

$took = [ordered]@{}
function Clock { [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() }
# a command of the host on Windows, given as its words; its output is returned and printed when it fails
function HostCommand([int]$seconds) {
    $out = Join-Path $work 'host.out'
    $err = Join-Path $work 'host.err'
    $process = Start-Process -FilePath $Program -ArgumentList $args -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    $null = $process.Handle
    if (-not $process.WaitForExit($seconds * 1000)) { $process.Kill($true); throw "dbdatakit $($args -join ' ') did not finish within $seconds s" }
    $said = (Get-Content $out -Raw -ErrorAction SilentlyContinue) ?? ''
    if ($process.ExitCode -ne 0) {
        throw "dbdatakit $($args -join ' ') failed with exit code $($process.ExitCode): $said$((Get-Content $err -Raw -ErrorAction SilentlyContinue) ?? '')"
    }
    return $said
}

# The serial console, copied to a file while the VM runs
$consoleLog = Join-Path $work 'console.log'
$consoleJob = $null
$consoleStop = [Threading.CancellationTokenSource]::new()
$vmId = $null
$certificate = $null
$installed = $false

# what the service wrote to the Application event log since the check began
$began = Get-Date
function Recorded {
    @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = $service; StartTime = $began } -ErrorAction SilentlyContinue |
        Sort-Object TimeCreated | ForEach-Object { "$($_.TimeCreated.ToString('HH:mm:ss')) $($_.LevelDisplayName): $($_.Message -replace '\s+', ' ')" })
}

# The certificate the server at 127.0.0.1:$port shows to a client that names $serverName (or none), as its thumbprint
function ServedCertificate([int]$port, [string]$serverName) {
    $client = [Net.Sockets.TcpClient]::new('127.0.0.1', $port)
    try {
        $tls = [Net.Security.SslStream]::new($client.GetStream(), $false, { $true })
        try {
            $tls.AuthenticateAsClient($serverName)
            return [Security.Cryptography.X509Certificates.X509Certificate2]::new($tls.RemoteCertificate).Thumbprint
        }
        finally { $tls.Dispose() }
    }
    finally { $client.Dispose() }
}

function Dump {
    $PSNativeCommandUseErrorActionPreference = $false
    $ErrorActionPreference = 'Continue'
    Write-Host '--- the service'; Get-Service $service -ErrorAction SilentlyContinue | Format-List Name, Status, StartType | Out-String | Write-Host
    Write-Host '--- what the service wrote to the Application event log'; Recorded | Write-Host
    if (Test-Path $consoleLog) { Write-Host '--- the serial console so far'; Get-Content $consoleLog -Tail 120 | Write-Host }
    Write-HyperVEvents
    if ($installed) {
        foreach ($of in 'console', 'gateway', 'runner') {
            Write-Host "--- dbdatakit logs $of"
            try { HostCommand 60 logs $of --lines 40 | Write-Host } catch { Write-Host $_.Exception.Message }
        }
    }
}

$hang = $false
try {
    $mark = Clock
    $image = (& python -I (Join-Path $repo 'DbDataHost/tests/fetch_os_image.py') $os $from $OsImages hyperv | Select-Object -Last 1)
    $took.fetch = (Clock) - $mark

    # the settings of the host in the VM: the three services and the state container from the images on the seed disk, by their ids
    $indexFolder = Join-Path $work 'index'
    New-Item -ItemType Directory -Path $indexFolder | Out-Null
    & tar -x -f $Archive -C $indexFolder index.json
    $index = Get-Content (Join-Path $indexFolder 'index.json') -Raw | ConvertFrom-Json
    $inner = @('schema: host/1', "runtime: $(Get-ArchiveImageId $index $images.runtime)", 'services:')
    foreach ($of in 'console', 'gateway', 'runner') { $inner += "  ${of}:", "    image: $(Get-ArchiveImageId $index $images[$of])" }
    # the Runner's management listener, which a console on another machine calls, published so the front passes it through
    $inner += '    publish: [7840]'
    $inner += 'state:', '  engine: postgres', "  image: $(Get-ArchiveImageId $index $images.state)", 'master_key: tpm'
    Set-Content -Path (Join-Path $work 'host.yaml') -Value $inner -Encoding utf8NoBOM

    # the machine's certificate for the name the front answers on, and the host's settings on Windows
    $certificate = New-SelfSignedCertificate -DnsName $name -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddDays(2)
    New-Item -ItemType Directory -Path $folders | Out-Null
    Set-Content -Path $settingsFile -Encoding utf8NoBOM -Value @(
        'schema: host/1', 'platform: vm', 'front:', "  - name: $name", "    certificate: $($certificate.Thumbprint)")

    $mark = Clock
    $installed = $true
    HostCommand 600 service install --os $os --os-version $from --image $image --release $Release --host-settings (Join-Path $work 'host.yaml') `
        --load-images $Archive --cpus 2 --memory-mib 6144 --data-gib 20 | Write-Host
    $took.install = (Clock) - $mark
    $registered = Get-CimInstance Win32_Service -Filter "Name = '$service'"
    if ($registered.StartMode -ne 'Auto' -or $registered.StartName -ne 'LocalSystem') { throw "the service $service starts $($registered.StartMode) as $($registered.StartName), not Auto as LocalSystem" }
    if ($registered.PathName -notmatch 'serve\W+--settings') { throw "the service $service runs $($registered.PathName), not serve" }

    # the service starts the VM; its console pipe and Hyper-V's id of it are read once it runs
    $mark = Clock
    $pipe = $null
    for ($i = 0; $i -lt 60 -and -not $pipe; $i++) {
        $status = & $Program vm status --folder $vm
        if (($status -join "`n") -match '(?m)^vm\s+\S+, running') { $pipe = ($status | Select-String '^console\s+(\S+)$').Matches[0].Groups[1].Value }
        else { Start-Sleep -Seconds 2 }
    }
    if (-not $pipe) { throw "the service did not start the VM within two minutes: $($status -join ' ')" }
    $consoleJob = Start-ConsoleCopy $pipe $consoleLog $consoleStop.Token
    $vmId = (Get-VM -Name ($pipe -replace '^\\\\\.\\pipe\\', '' -replace '-console$', '')).Id.ToString()

    # the services are up when the console lists the Gateway and the Runner as ready, asked through the host on Windows
    $listed = ''
    for ($i = 0; $i -lt 150; $i++) {
        $listed = try { HostCommand 60 instance list --format json } catch { $_.Exception.Message }
        $ready = try { @((ConvertFrom-Json $listed).data.instances | Where-Object { $_.ready } | ForEach-Object { if ($_.url -match '^https://([a-z]+):') { $Matches[1] } }) } catch { @() }
        if ($ready -contains 'gateway' -and $ready -contains 'runner') { break }
        Start-Sleep -Seconds 2
    }
    if (-not ($ready -contains 'gateway' -and $ready -contains 'runner')) { throw "the Gateway and the Runner are not both listed as ready by the console: $listed" }
    $took.services = (Clock) - $mark
    Write-Host "the service started the VM, and the console, the Gateway and the Runner joined, in $($took.services) s"

    # the console's web address, through the front, with this machine's certificate for the name and for a client that names none
    $version = ''
    for ($i = 0; $i -lt 60; $i++) {
        $PSNativeCommandUseErrorActionPreference = $false
        $version = (& curl.exe -skf --resolve "${name}:7800:127.0.0.1" "https://${name}:7800/version") -join ''
        $PSNativeCommandUseErrorActionPreference = $true
        if ($version -match '"product":"dbdatakit-console"') { break }
        Start-Sleep -Seconds 2
    }
    if ($version -notmatch '"product":"dbdatakit-console"') { throw "the console does not answer through the front at ${name}:7800: $version" }
    foreach ($asked in $name, '') {
        $served = ServedCertificate 7800 $asked
        if ($served -ne $certificate.Thumbprint) { throw "the front serves 7800 with the certificate $served to a client naming '$asked', not the machine's $($certificate.Thumbprint)" }
    }
    # the Runner's management listener is passed through: the client sees the Runner's own certificate, not the machine's
    $runner = ServedCertificate 7840 'runner'
    if ($runner -eq $certificate.Thumbprint) { throw 'the front ended TLS on 7840, which it passes through to the Runner' }
    foreach ($port in 7800, 7840) {
        if (-not (Get-NetFirewallRule -DisplayName "DbDataKit front $port" -ErrorAction SilentlyContinue)) { throw "the front made no firewall rule for $port" }
    }
    Write-Host "the front serves the console at ${name}:7800 with the machine's certificate, and passes 7840 through to the Runner"

    # the host's commands on Windows reach the host in the VM
    $said = HostCommand 120 status
    if ($said -notmatch '(?m)^vm\s+\S+, running,') { throw "dbdatakit status does not report the VM running: $said" }
    if ($said -notmatch 'console') { throw "dbdatakit status does not report the host in the VM's services: $said" }
    $logs = HostCommand 60 logs console --lines 20
    if (-not $logs.Trim()) { throw 'dbdatakit logs console printed nothing' }
    $report = HostCommand 60 config show gateway --json | ConvertFrom-Json
    if ($report.machine.settings_file -ne '/etc/dbdatakit/host.yaml' -or @($report.services).Count -ne 1 -or $report.services[0].service -ne 'gateway') {
        throw "dbdatakit config show gateway does not report the host in the VM's gateway: $($report | ConvertTo-Json -Depth 6 -Compress)"
    }
    # the service's own entries, and the host in the VM's, which the service follows through the channel
    $record = @()
    for ($i = 0; $i -lt 30; $i++) {
        $record = Recorded
        if ($record -match 'The host started the console') { break }
        Start-Sleep -Seconds 2
    }
    foreach ($expected in 'The host started the VM', 'The front answers on', 'The host started the console') {
        if (-not ($record -match [regex]::Escape($expected))) { throw "the Application event log has no entry '$expected' of the service: $($record -join ' | ')" }
    }
    Write-Host 'dbdatakit status, logs and config show answered through the channel, and the service wrote its start and the host in the VM''s to the Application event log'

    # the service's stop shuts the VM down; the service bounds its wait for Hyper-V, so the stop ends even in the runners' hang
    $mark = Clock
    $fromLength = Get-ConsoleLength $consoleLog
    $stopping = Start-ThreadJob -ArgumentList $service -ScriptBlock { param($s) Stop-Service -Name $s -ErrorAction Stop }
    if (-not (Wait-Job $stopping -Timeout 300)) { throw "the service $service did not stop within 300 s" }
    Receive-Job $stopping
    Remove-Job $stopping
    $took.stop = (Clock) - $mark
    $record = Recorded
    if (Test-VmOff $vmId) {
        if (-not ($record -match 'The VM \S+ (shut down|did not shut down within)')) { throw "the service stopped and the VM is off, and the event log does not say so: $($record -join ' | ')" }
        Write-Host "the service stopped in $($took.stop) s and the VM is off"
    }
    elseif (Test-HyperVHang $vmId $consoleLog $fromLength ($record -join "`n")) {
        $hang = $true
        Dump
        Write-Host ("::warning::Hyper-V did not turn the VM off when the service DbDataKit stopped, after the guest had shut down (the runner's nested " +
            "Hyper-V hang, CTRHOST-29). The service stopped within its bound and reported it; everything before the stop passed.")
    }
    else { throw "the service $service stopped and the VM is not off: $($record -join ' | ')" }

    HostCommand 600 service uninstall | Write-Host
    if (Get-Service $service -ErrorAction SilentlyContinue) { throw "the service $service is still registered after the uninstall" }
    if (Get-NetFirewallRule -DisplayName 'DbDataKit front 7800' -ErrorAction SilentlyContinue) { throw 'the uninstall left the front''s firewall rule for 7800' }
    if (-not (Test-Path (Join-Path $vm 'vm.json'))) { throw 'the uninstall removed the VM, which it keeps' }
    $installed = $false

    $summary = "| $os on Hyper-V | $($took.fetch) s | $($took.install) s | $($took.services) s | $($took.stop) s |"
    Write-Host "fetch, install, services, stop: $summary"
    if ($env:GITHUB_STEP_SUMMARY) {
        @(
            "### The host service on Windows, with its services in the keeper's VM ($os $from)", '',
            '| System | Fetch the image | Install (the VM made) | Services joined | Service stop |', '| --- | --- | --- | --- | --- |', $summary
        ) + @(if ($hang) { '', 'Hyper-V did not turn the VM off when the service stopped (CTRHOST-29).' }) | Add-Content -Path $env:GITHUB_STEP_SUMMARY
    }
}
catch {
    Write-Host "::error::$($_.Exception.Message)"
    Dump
    throw
}
finally {
    $PSNativeCommandUseErrorActionPreference = $false
    if ($consoleJob) {
        $consoleStop.Cancel()
        if (-not (Wait-Job $consoleJob -Timeout 30)) { Write-Host 'the console job did not stop within 30 s' }
        Remove-Job $consoleJob -Force
    }
    if ($certificate) { Remove-Item -Path "Cert:\LocalMachine\My\$($certificate.Thumbprint)" -ErrorAction SilentlyContinue }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
# A query that Hyper-V never answered is still running on a thread job, and PowerShell waits for those at its end; the check has passed, so it
# ends the process
[Console]::Out.Flush()
[Environment]::Exit(0)
