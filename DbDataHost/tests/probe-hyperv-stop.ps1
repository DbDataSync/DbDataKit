#Requires -Version 7.4
<#
What makes Hyper-V's stop of the keeper's VM hang on a machine where Hyper-V runs nested (docs/vm-keeper.md, "What a Windows VM needs from its
machine"). The probe makes the keeper's VM as DbDataHost/tests/check-vm.ps1 does (Fedora CoreOS, the services started from the images on the seed
disk), boots it, waits for the services, and stops it, several times, with one setting changed from the keeper's own. It records each stop's
result next to the machine's processor, Windows build and virtualization-based security, as one JSON file the probe's workflow turns into a table.

A stop is:
  - clean: `dbdatakit vm stop` said the VM shut down, and Hyper-V says it is off;
  - hang: the guest's journal on the serial console reached the end of its shutdown, and Hyper-V did not turn the VM off (it refused the turn-off
    with 32775, or does not say the VM is off); the probe then waits up to $OffWithin seconds for Hyper-V to say it is off, and records how long;
  - turned off: the guest shut down and the VM was not off after the keeper's grace, so the keeper turned it off (the probe itself in the
    poweroff variants); a guest still running is never turned off, by the keeper or the probe;
  - refused: the guest still ran after the keeper's grace, and the keeper left it running;
  - other: anything else, with what the keeper said.

Every stop is made with the variant's setting. A VM whose stop hung is not turned off for many minutes, so the setting cannot wait for a first
stop: the probe has `dbdatakit vm start` define and configure the VM and stop before it starts it, by publishing a port on the loopback address,
which the keeper refuses only after the VM is defined (HyperVVirtualMachines.Publish). The probe then applies the setting with the VM off and
starts it with Hyper-V's own Start-VM, also at each later start, since `dbdatakit vm start` turns the virtual TPM on again.

Run as an administrator of a machine with the Hyper-V role:
  pwsh DbDataHost/tests/probe-hyperv-stop.ps1 <the dbdatakit program> <the release's zip> <a folder for the OS images> <the images' archive> `
    <variant> <stops> <the results' file> console=<image> gateway=<image> runner=<image> runtime=<image> state=<image>
The variants are listed in $variants below.
#>
param(
    [Parameter(Mandatory, Position = 0)][string]$Program,
    [Parameter(Mandatory, Position = 1)][string]$Release,
    [Parameter(Mandatory, Position = 2)][string]$OsImages,
    [Parameter(Mandatory, Position = 3)][string]$Archive,
    [Parameter(Mandatory, Position = 4)][string]$Variant,
    [Parameter(Mandatory, Position = 5)][int]$Stops,
    [Parameter(Mandatory, Position = 6)][string]$Results,
    [Parameter(ValueFromRemainingArguments)][string[]]$Named
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-StrictMode -Version Latest

# Each variant changes one thing from the VM the keeper defines. `Setting` is applied with the VM off after the first stop; `Kernel` is a kernel
# argument the guest has from its first boot, through Ignition's kernelArguments.
$integration = @{ 'heartbeat' = 'Heartbeat'; 'guest-service' = 'Guest Service Interface'; 'time-sync' = 'Time Synchronization'
    'kvp' = 'Key-Value Pair Exchange'; 'shutdown-service' = 'Shutdown'; 'vss' = 'VSS' }
$variants = [ordered]@{
    'baseline'            = @{ What = 'the keeper''s settings' }
    'no-tpm'              = @{ What = 'the virtual TPM off (and the host''s master key in a file)' }
    'no-secure-boot'      = @{ What = 'Secure Boot off' }
    'auto-checkpoints'    = @{ What = 'automatic checkpoints turned the other way' }
    'stop-action-turnoff' = @{ What = 'the automatic stop action TurnOff' }
    'console-ttys0'       = @{ What = 'the kernel argument console=ttyS0,115200n8'; Kernel = 'console=ttyS0,115200n8' }
    'reboot-acpi'         = @{ What = 'the kernel argument reboot=acpi'; Kernel = 'reboot=acpi' }
    # the guest powers itself off and nothing asks Hyper-V to stop the VM: whether Hyper-V turns it off by itself, and whether a turn-off
    # afterwards works
    'guest-poweroff'      = @{ What = 'the guest powers itself off, then Stop-VM -TurnOff if Hyper-V has not turned it off'; PowerOff = $true }
    # no Hyper-V socket open at the teardown: the guest's channel listener stopped before the stop, and the module unloaded as well
    'guest-channel-stopped' = @{ What = 'the guest''s channel listener stopped before the stop (no Hyper-V socket listens)'; Before = 'for u in dbdatakit-channel.service sshd-vsock.socket; do sudo systemctl stop $u 2>&1; done; sudo ss -a --vsock 2>&1; true' }
    'guest-hv-sock-unloaded' = @{ What = 'the channel listener stopped and hv_sock unloaded before the stop'; Before = 'for u in dbdatakit-channel.service sshd-vsock.socket; do sudo systemctl stop $u 2>&1; done; sudo modprobe -r vsock_diag hv_sock vsock_loopback vsock 2>&1; lsmod | grep -E "vsock|hv_sock"; true' }
    # Hyper-V sockets opened only once the guest listens, or never: the keeper's `vm run --wait` tries the channel every two seconds while the
    # guest boots, and a guest can be left with a connection on its channel port that the host no longer holds
    'channel-after-ssh'   = @{ What = 'the channel used only after the guest answers on SSH (no Hyper-V socket tried while it boots)'; Boot = 'ssh' }
    'no-channel'          = @{ What = 'no Hyper-V socket at all: the boot and the services seen over SSH'; Boot = 'ssh'; NoChannel = $true }
    # a single Hyper-V socket in the whole boot: one `vm run` once the guest listens, and the services seen over SSH
    'one-run'             = @{ What = 'one vm run once the guest answers on SSH; the services seen over SSH'; Boot = 'ssh'; ReadyOverSsh = $true; Runs = 1 }
    # more Hyper-V sockets, one after another, each a whole `vm run`
    'runs-5'              = @{ What = 'five vm runs once the guest answers on SSH; the services seen over SSH'; Boot = 'ssh'; ReadyOverSsh = $true; Runs = 5 }
    'runs-30'             = @{ What = 'thirty vm runs once the guest answers on SSH; the services seen over SSH'; Boot = 'ssh'; ReadyOverSsh = $true; Runs = 30 }
    # the keeper's connections as they are, but the stop waits until the guest holds none of them established any more
    'channel-settled'     = @{ What = 'the stop waits until the guest has no Hyper-V socket established'; Settle = $true }
    'guest-poweroff-no-shutdown-service' = @{ What = 'the integration service Shutdown off; the guest powers itself off, then Stop-VM -TurnOff'; PowerOff = $true; Flip = 'Shutdown' }
}
foreach ($key in $integration.Keys) { $variants["$key-flipped"] = @{ What = "the integration service $($integration[$key]) turned the other way" } }
if (-not $variants.Contains($Variant)) { throw "the variant $Variant is not one of $($variants.Keys -join ', ')" }
$kernel = if ($variants[$Variant].ContainsKey('Kernel')) { $variants[$Variant].Kernel } else { $null }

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
$work = Join-Path $base ("dbdatakit-vm-probe-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$vm = Join-Path $work 'vm'
New-Item -ItemType Directory -Path $work | Out-Null
New-Item -ItemType Directory -Force -Path (Split-Path $Results) | Out-Null

function Clock { [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() }

# A Hyper-V cmdlet or query, in a thread of its own: Hyper-V stuck on a VM blocks its own cmdlets, and the probe records that instead of waiting
function Bounded([int]$seconds, [scriptblock]$block, [object[]]$arguments = @()) {
    $job = Start-ThreadJob -ScriptBlock $block -ArgumentList $arguments
    if (-not (Wait-Job $job -Timeout $seconds)) { Remove-Job $job -Force; throw "Hyper-V did not answer within $seconds s" }
    try { Receive-Job $job -ErrorAction Stop } finally { Remove-Job $job -Force }
}

. (Join-Path $PSScriptRoot 'runner-machine.ps1')

$record = [ordered]@{ variant = $Variant; what = $variants[$Variant].What; machine = (Get-RunnerMachine); stops = @(); ended = $null }
function Save { $record | ConvertTo-Json -Depth 6 | Set-Content -Path $Results -Encoding utf8NoBOM }
Save
Write-Host ($record.machine | ConvertTo-Json)

# The serial console's pipe, copied to a file by a job that connects again after each start of the VM (as check-vm.ps1 does)
$consoleLog = Join-Path $work 'console.log'
# A job of its own for each start of the VM: after a turn-off the earlier job copied nothing more
$consoleStop = [Threading.CancellationTokenSource]::new()
function Start-Console([string]$pipe) {
    $script:consoleStop.Cancel()
    $script:consoleStop = [Threading.CancellationTokenSource]::new()
    Start-ThreadJob -ArgumentList $pipe, $consoleLog, $script:consoleStop.Token -ScriptBlock {
        param($pipe, $log, $stop)
        $name = $pipe -replace '^\\\\\.\\pipe\\', ''
        while (-not $stop.IsCancellationRequested) {
            try {
                $client = [IO.Pipes.NamedPipeClientStream]::new('.', $name, [IO.Pipes.PipeDirection]::In, [IO.Pipes.PipeOptions]::Asynchronous)
                try {
                    $client.ConnectAsync(2000, $stop).GetAwaiter().GetResult()
                    $file = [IO.File]::Open($log, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
                    try { $client.CopyToAsync($file, 4096, $stop).GetAwaiter().GetResult() } finally { $file.Dispose() }
                }
                finally { $client.Dispose() }
            }
            catch { if (-not $stop.IsCancellationRequested) { Start-Sleep -Milliseconds 500 } }
        }
    }
}
function ConsoleLength { if (Test-Path $consoleLog) { (Get-Item $consoleLog).Length } else { 0 } }
function ConsoleSince([long]$from) {
    if (-not (Test-Path $consoleLog)) { return '' }
    $stream = [IO.File]::Open($consoleLog, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try { $null = $stream.Seek($from, [IO.SeekOrigin]::Begin); [IO.StreamReader]::new($stream).ReadToEnd() } finally { $stream.Dispose() }
}
# the end of the guest's shutdown, as check-vm.ps1 recognises it, and the kernel's own last lines, which reach the console with console=ttyS0
$shutdownEnd = @('Stopped target sysinit.target', 'Reached target shutdown.target', 'Reached target final.target', 'Shutting down.')
$kernelEnd = @('reboot: Power down', 'System halted', 'reboot: Restarting system', 'ACPI: PM: Preparing to enter system sleep state S5')

$vmId = $null
function VmOff {
    try {
        $state = Bounded 20 { param($id) (Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "Name = '$id'").EnabledState } @($vmId)
        return ($state -eq 3)
    }
    catch { return $false }
}

$sshKey = Join-Path $work 'id'
$address = $null
$sshOptions = @('-i', $sshKey, '-o', 'StrictHostKeyChecking=no', '-o', 'UserKnownHostsFile=NUL', '-o', 'LogLevel=ERROR', '-o', 'ConnectTimeout=10', '-o', 'BatchMode=yes')
function Guest([string]$command) { & ssh -n @sshOptions "core@$address" $command }
# whether the guest's SSH port accepts a connection within a second: the guest is down when it stops answering, whatever reached the console
function GuestAnswers {
    $client = [Net.Sockets.TcpClient]::new()
    try { return $client.ConnectAsync($address, 22).Wait(1000) -and $client.Connected } catch { return $false } finally { $client.Dispose() }
}
function GuestDownSince([long]$from) { (-not (GuestAnswers)) -or ((ConsoleSince $from) | Select-String -SimpleMatch $shutdownEnd -Quiet) }

# The settings of the VM that the variants change, as Hyper-V reports them
function Settings([string]$name) {
    Bounded 60 {
        param($name)
        $vm = Get-VM -Name $name
        $services = (Get-VMIntegrationService -VM $vm | Where-Object Enabled | ForEach-Object Name | Sort-Object) -join ', '
        "TPM $((Get-VMSecurity -VM $vm).TpmEnabled); Secure Boot $((Get-VMFirmware -VM $vm).SecureBoot); automatic checkpoints " +
        "$($vm.AutomaticCheckpointsEnabled); stop action $($vm.AutomaticStopAction); integration services on: $services"
    } @($name)
}

function ApplyVariant([string]$name) {
    $flip = if ($Variant -like '*-flipped') { $integration[$Variant -replace '-flipped$', ''] } elseif ($variants[$Variant].ContainsKey('Flip')) { $variants[$Variant].Flip } else { $null }
    Bounded 120 {
        param($name, $variant, $flip)
        $ErrorActionPreference = 'Stop'
        switch ($variant) {
            'no-tpm' { Disable-VMTPM -VMName $name }
            'no-secure-boot' { Set-VMFirmware -VMName $name -EnableSecureBoot Off }
            'auto-checkpoints' { Set-VM -Name $name -AutomaticCheckpointsEnabled (-not (Get-VM -Name $name).AutomaticCheckpointsEnabled) }
            'stop-action-turnoff' { Set-VM -Name $name -AutomaticStopAction TurnOff }
        }
        # Ignition reads the VM's configuration from the key-value pairs at the first boot, so that service is turned off once the guest runs
        if ($flip -and -not ($flip -eq 'Key-Value Pair Exchange' -and (Get-VM -Name $name).State -eq 'Off')) {
            $service = Get-VMIntegrationService -VMName $name -Name $flip
            if ($service.Enabled) { Disable-VMIntegrationService -VMName $name -Name $flip }
            elseif ($flip -ne 'Key-Value Pair Exchange') { Enable-VMIntegrationService -VMName $name -Name $flip }
        }
    } @($name, $Variant, $flip)
}

# The services are up when the console lists the Gateway and the Runner as ready; the probe stops the VM either way, and records which
function ServicesReady {
    for ($i = 0; $i -lt 90; $i++) {
        $listed = if ($variants[$Variant].ContainsKey('NoChannel') -or $variants[$Variant].ContainsKey('ReadyOverSsh')) {
            try { (Guest 'sudo /opt/dbdatakit/dbdatakit instance list --format json 2>/dev/null') -join "`n" } catch { '' }
        }
        else { try { (& $Program vm run --folder $vm --wait 5 -- instance list --format json 2>$null) -join "`n" } catch { '' } }
        try {
            $ready = @((ConvertFrom-Json $listed).data.instances | Where-Object { $_.ready } | ForEach-Object { if ($_.url -match '^https://([a-z]+):') { $Matches[1] } })
            if ($ready -contains 'gateway' -and $ready -contains 'runner') { return $true }
        }
        catch { }
        Start-Sleep -Seconds 2
    }
    return $false
}

$StopWithin = 330   # the keeper's grace of 120 s, its turn-off and the 3 minutes it gives Hyper-V's job
$OffWithin = 300    # how long a hang is followed until Hyper-V says the VM is off; in the first runs none was off after 18 minutes

$OffByItself = 120   # how long the guest-poweroff variants wait for Hyper-V to turn the VM off by itself, the keeper's grace

# The guest powers itself off; the probe waits for Hyper-V to say the VM is off, and turns it off itself when Hyper-V has not and the guest was
# seen down (its SSH port closed, or its console reached the end of its shutdown)
function PowerOffOnce([int]$number, [string]$settings, [bool]$ready) {
    $from = ConsoleLength
    $began = Clock
    try { Guest 'sudo systemctl --no-block poweroff' } catch { Write-Host "the guest's poweroff: $($_.Exception.Message)" }
    $guestDown = $null
    $off = $null
    while (((Clock) - $began) -lt $OffByItself) {
        if (-not $guestDown -and (GuestDownSince $from)) { $guestDown = (Clock) - $began }
        if (VmOff) { $off = (Clock) - $began; break }
        Start-Sleep -Seconds 2
    }
    $said = ''
    $outcome = if ($off) { 'off by itself' } else { $null }
    $returned = $null
    if (-not $off -and -not $guestDown) {
        # a guest that still runs is never turned off: that would be a power cut of its disks; the VM is followed like a hang
        $outcome = 'other'
        $said = 'the guest was not seen down, so the probe did not turn the VM off'
        while (-not (VmOff) -and ((Clock) - $began) -lt ($OffByItself + 200 + $OffWithin)) { Start-Sleep -Seconds 10 }
        if (VmOff) { $off = (Clock) - $began }
    }
    elseif (-not $off) {
        try { Bounded 200 { param($n) Stop-VM -Name $n -TurnOff -Force -ErrorAction Stop } @($hyperVName) | Out-Null }
        catch { $said = $_.Exception.Message }
        $returned = (Clock) - $began
        if (VmOff) { $off = $returned; $outcome = 'turned off' }
        else {
            $outcome = if ($guestDown) { 'hang' } else { 'other' }
            while (((Clock) - $began) -lt ($OffByItself + 200 + $OffWithin)) {
                Start-Sleep -Seconds 10
                if (VmOff) { $off = (Clock) - $began; break }
            }
        }
    }
    $text = ConsoleSince $from
    $last = @($kernelEnd | Where-Object { $text.Contains($_) })
    $row = [ordered]@{
        number = $number; settings = $settings; services = $ready; how = 'systemctl poweroff in the guest, then Stop-VM -TurnOff'; outcome = $outcome
        guestDown = $guestDown; keeperReturned = $returned; off = $off
        kernel = if ($last) { $last -join ', ' } else { 'none' }
        said = $said
        console = @(($text -split "`r?`n") | Where-Object { $_ } | Select-Object -Last 12)
    }
    Write-Host "stop $number ($settings): $outcome; guest down after $guestDown s, turn-off returned after $returned s, off after $off s"
    if ($said) { Write-Host "  Stop-VM said: $said" }
    $record.stops += $row
    Save
    return [bool]$off
}

function StopOnce([int]$number, [string]$settings, [bool]$ready) {
    if ($variants[$Variant].ContainsKey('PowerOff')) { return (PowerOffOnce $number $settings $ready) }
    $from = ConsoleLength
    $began = Clock
    $how = 'vm stop'
    # the Hyper-V sockets the guest has open or listening as the stop begins; the keeper's own connections each end with their command
    $vsock = try { ((Guest 'sudo ss -a --vsock 2>&1') -join ' / ') } catch { "unread: $($_.Exception.Message)" }
    Write-Host "the guest's vsock sockets before stop $number`: $vsock"
    if ($variants[$Variant].ContainsKey('Settle')) {
        $settled = $null
        for ($waited = 0; $waited -lt 120; $waited += 2) {
            $open = try { @(Guest 'sudo ss -Hn --vsock state established 2>&1').Count } catch { -1 }
            if ($open -eq 0) { $settled = $waited; break }
            Start-Sleep -Seconds 2
        }
        $how = if ($null -ne $settled) { "vm stop once the guest held no Hyper-V socket ($settled s)" } else { 'vm stop with a Hyper-V socket still established after 120 s' }
        $vsock = "$vsock; at the stop: $(try { ((Guest 'sudo ss -a --vsock 2>&1') -join ' / ') } catch { 'unread' })"
    }
    if ($variants[$Variant].ContainsKey('Before')) {
        $how = "$($variants[$Variant].What) in the guest, then vm stop"
        $said = try { (Guest $variants[$Variant].Before) -join ' / ' } catch { $_.Exception.Message }
        Write-Host "before the stop the guest said: $said"
        $vsock = "$vsock; after: $(try { ((Guest 'sudo ss -a --vsock 2>&1') -join ' / ') } catch { 'unread' })"
    }
    if ($Variant -eq 'shutdown-service-flipped' -and $settings -notmatch 'Shutdown') {
        # with no shutdown service Hyper-V cannot ask the guest to shut down, so the guest powers itself off, as an administrator in it would
        $how = 'systemctl poweroff in the guest, then vm stop'
        try { Guest 'sudo systemctl --no-block poweroff' } catch { Write-Host "the guest's poweroff: $($_.Exception.Message)" }
    }
    $out = Join-Path $work "stop-$number.out"
    $process = Start-Process -FilePath $Program -ArgumentList @('vm', 'stop', '--folder', $vm) -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError "$out.err"
    $null = $process.Handle
    $guestDown = $null
    while (-not $process.HasExited -and ((Clock) - $began) -lt $StopWithin) {
        if (-not $guestDown -and (GuestDownSince $from)) { $guestDown = (Clock) - $began }
        Start-Sleep -Seconds 2
    }
    $stuck = -not $process.HasExited
    if ($stuck) { $process.Kill($true); $process.WaitForExit(10 * 1000) | Out-Null }
    $returned = (Clock) - $began
    # a file the keeper wrote nothing to reads as no value at all, which a cast to a string does not turn into an empty one
    $said = "$(Get-Content $out -Raw -ErrorAction SilentlyContinue)$(Get-Content "$out.err" -Raw -ErrorAction SilentlyContinue)".Trim()
    $text = ConsoleSince $from
    if (-not $guestDown -and (GuestDownSince $from)) { $guestDown = $returned }
    $off = if (VmOff) { $returned } else { $null }
    $outcome = if ($off -and -not $stuck -and $process.ExitCode -eq 0 -and $said -match 'is shut down') { 'clean' }
        elseif ($guestDown -and (-not $off -or $said -match '32775')) { 'hang' }
        elseif ($off -and $said -match 'was turned off') { 'turned off' }
        elseif ($said -match 'did not turn it off') { 'refused' }
        else { 'other' }
    if (-not $off) {
        while (((Clock) - $began) -lt ($StopWithin + $OffWithin)) {
            Start-Sleep -Seconds 10
            if (VmOff) { $off = (Clock) - $began; break }
        }
    }
    $last = @($kernelEnd | Where-Object { $text.Contains($_) })
    $row = [ordered]@{
        number = $number; settings = $settings; services = $ready; how = $how; outcome = $outcome
        guestDown = $guestDown; keeperReturned = $returned; off = $off
        kernel = if ($last) { $last -join ', ' } else { 'none' }
        said = $said; vsock = $vsock
        console = @(($text -split "`r?`n") | Where-Object { $_ } | Select-Object -Last 12)
    }
    Write-Host "stop $number ($settings): $outcome; guest shut down after $guestDown s, keeper returned after $returned s, off after $off s; kernel: $($row.kernel)"
    if ($said) { Write-Host "  the keeper said: $said" }
    $record.stops += $row
    Save
    return [bool]$off
}

$exit = 0
try {
    # the first release of the system pinned for Hyper-V, the one the check boots
    $pins = Get-Content (Join-Path $repo 'Shared/src/DbDataKit.VmKeeper/os-images.json') -Raw | ConvertFrom-Json
    $version = @($pins.images | Where-Object { $_.os -eq $os -and $_.platform -eq 'hyperv' })[0].version
    $image = (& python -I (Join-Path $repo 'DbDataHost/tests/fetch_os_image.py') $os $version $OsImages hyperv | Select-Object -Last 1)

    # the images by the ids the guest's Docker gives them (check-vm.ps1, IdOf)
    $indexFolder = Join-Path $work 'index'
    New-Item -ItemType Directory -Path $indexFolder | Out-Null
    & tar -x -f $Archive -C $indexFolder index.json
    $index = Get-Content (Join-Path $indexFolder 'index.json') -Raw | ConvertFrom-Json
    function IdOf([string]$service) {
        $name = $images[$service]
        if (-not ($name.Split('/')[-1].Contains(':'))) { $name += ':latest' }
        $first = $name.Split('/')[0]
        $full = if ($name.Contains('/') -and ($first.Contains('.') -or $first.Contains(':'))) { $name } elseif ($name.Contains('/')) { "docker.io/$name" } else { "docker.io/library/$name" }
        $found = @($index.manifests | Where-Object { $_.PSObject.Properties['annotations'] -and $_.annotations.'io.containerd.image.name' -eq $full })
        if ($found.Count -ne 1) { throw "the archive's index.json names $full $($found.Count) times, not once" }
        $found[0].digest
    }
    $settings = @('schema: host/1', "runtime: $(IdOf runtime)", 'services:')
    foreach ($service in 'console', 'gateway', 'runner') { $settings += "  ${service}:", "    image: $(IdOf $service)" }
    $settings += 'state:', '  engine: postgres', "  image: $(IdOf state)"
    # the host seals its master key to the virtual TPM as in the check, except where the variant takes the TPM away
    if ($Variant -ne 'no-tpm') { $settings += 'master_key: tpm' }
    Set-Content -Path (Join-Path $work 'host.yaml') -Value $settings -Encoding utf8NoBOM

    & ssh-keygen -q -t ed25519 -N '' -f $sshKey
    & icacls $sshKey /inheritance:r /grant:r "$($env:USERNAME):F" | Out-Null
    $extra = @{ ignition = @{ version = '3.3.0' }; passwd = @{ users = @(@{ name = 'core'; sshAuthorizedKeys = @((Get-Content "$sshKey.pub" -Raw).Trim()) }) } }
    if ($kernel) { $extra.kernelArguments = @{ shouldExist = @($kernel) } }
    Set-Content -Path (Join-Path $work 'extra.ign') -Value ($extra | ConvertTo-Json -Depth 6 -Compress) -Encoding utf8NoBOM

    & $Program vm create --folder $vm --os $os --os-version $version --image $image --release $Release --host-settings (Join-Path $work 'host.yaml') `
        --load-images $Archive --ignition (Join-Path $work 'extra.ign') --cpus 2 --memory-mib 6144 --data-gib 20 --publish 7999
    $status = & $Program vm status --folder $vm
    $address = ($status | Select-String '^address\s+(\S+),').Matches[0].Groups[1].Value
    $consolePipe = ($status | Select-String '^console\s+(\S+)$').Matches[0].Groups[1].Value
    $hyperVName = $consolePipe -replace '^\\\\\.\\pipe\\', '' -replace '-console$', ''

    # the keeper defines the VM and refuses the loopback port before it starts it (see above)
    $PSNativeCommandUseErrorActionPreference = $false
    $said = (& $Program vm start --folder $vm 2>&1 | Out-String)
    $PSNativeCommandUseErrorActionPreference = $true
    if ($said -notmatch 'does not forward the loopback address') { throw "vm start did not stop at the loopback port: $said" }
    $script:vmId = (Bounded 60 { param($n) (Get-VM -Name $n).Id.ToString() } @($hyperVName))
    if (-not (VmOff)) { throw "the VM $hyperVName runs after vm start was refused" }
    if (-not $kernel -and $Variant -ne 'baseline') { ApplyVariant $hyperVName }
    $consoleJob = $null
    for ($number = 1; $number -le $Stops; $number++) {
        $mark = Clock
        Bounded 180 { param($n) Start-VM -Name $n } @($hyperVName)
        $consoleJob = Start-Console $consolePipe
        if ($variants[$Variant].ContainsKey('Boot')) {
            $deadline = (Clock) + 300
            while (-not (GuestAnswers)) { if ((Clock) -gt $deadline) { throw 'the guest did not answer on SSH within 300 s' }; Start-Sleep -Seconds 2 }
            # sshd answers before Ignition's first boot is done; the guest's channel unit is up once the boot is
            while (-not ($(try { Guest 'systemctl is-active dbdatakit-channel.service 2>/dev/null' } catch { '' }) -eq 'active')) {
                if ((Clock) -gt $deadline) { throw 'the guest''s channel was not active within 300 s' }; Start-Sleep -Seconds 2
            }
            # the unit is active as its program starts, a moment before the program listens on port 7870 (vsock, or TCP under Hyper-V)
            while (-not ("$(try { Guest 'sudo ss -Hln --vsock 2>/dev/null; sudo ss -Hltn 2>/dev/null' } catch { '' })" -match ':7870\b')) {
                if ((Clock) -gt $deadline) { throw 'the guest''s channel did not listen within 300 s' }; Start-Sleep -Seconds 1
            }
            $runs = if ($variants[$Variant].ContainsKey('Runs')) { $variants[$Variant].Runs } else { 1 }
            if (-not $variants[$Variant].ContainsKey('NoChannel')) { for ($r = 0; $r -lt $runs; $r++) { & $Program vm run --folder $vm -- --help | Out-Null } }
        }
        else { & $Program vm run --folder $vm --wait 300 -- --help | Out-Null }
        $booted = (Clock) - $mark
        $ready = ServicesReady
        if ($number -eq 1 -or $kernel) {
            $cmdline = try { (Guest 'cat /proc/cmdline') -join ' ' } catch { 'unread' }
            Write-Host "the guest's kernel arguments: $cmdline"
            if ($kernel -and $cmdline -notmatch [regex]::Escape($kernel)) { throw "the guest's kernel arguments do not hold $kernel`: $cmdline" }
        }
        if ($Variant -eq 'kvp-flipped') { ApplyVariant $hyperVName }
        $now = Settings $hyperVName
        Write-Host "start $number booted in $booted s; services $(if ($ready) { 'ready' } else { 'not ready' }) after $((Clock) - $mark) s"
        if (-not (StopOnce $number $now $ready)) {
            $record.ended = "Hyper-V did not turn the VM off within $($StopWithin + $OffWithin) s of stop $number; no later stop could be made"
            Save
            break
        }
    }
}
catch {
    Write-Host "::error::$($_.Exception.Message)"
    $record.ended = "the probe failed: $($_.Exception.Message)"
    Save
    if (Test-Path $consoleLog) { Write-Host '--- the serial console'; Get-Content $consoleLog -Tail 80 | Write-Host }
    $exit = 1
}
finally {
    $consoleStop.Cancel()
    if (Test-Path $consoleLog) { Copy-Item $consoleLog (Join-Path (Split-Path $Results) "console-$Variant.log") -ErrorAction SilentlyContinue }
}
# a Hyper-V query that never answered is still on a thread job, and PowerShell would wait for it at its end
[Console]::Out.Flush()
[Environment]::Exit($exit)
