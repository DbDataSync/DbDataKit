#Requires -Version 7.4
<#
The suite in a VM the keeper runs on Hyper-V (`dbdatakit vm`, docs/vm-keeper.md, "Hyper-V on Windows"): the Windows build of the keeper boots the
vendor's Hyper-V image of Fedora CoreOS under a differencing disk, with the data disk, the seed disk and the Ignition configuration in the VM's key-value
pairs; the Linux host service inside starts the console, the Gateway and the Runner from the images on the seed disk and joins them to the console. The
check runs a sandboxed task of the sample package on the Runner on gVisor, which the seed installs from gVisor's archive, upgrades the system to the next pinned release, checks that the services kept their
data and still run a sandboxed task, rolls back to the first release and checks it again. It is check-vm.sh's check, on Windows: the commands reach the
guest over the Hyper-V socket, and the check reaches it over SSH and HTTPS at its address on the keeper's switch. It prints the time of each part, and
adds it to the job's summary.

Run as an administrator of a machine with the Hyper-V role, with the images saved in one archive, the host's Linux release packaged, the keeper's
Windows program published and the sample package published:
  pwsh DbDataHost/tests/check-vm.ps1 <the dbdatakit program> <the release's zip> <a folder for the OS images> <the sample package's folder> `
    <the images' archive> <gVisor's archive> console=<image> gateway=<image> runner=<image> runtime=<image> state=<image>
The archive is `docker save` of the five images and the host image the release's images.json names; gVisor's archive is the one gvisor.pin pins. The check boots the first release of the system pinned for Hyper-V and upgrades to the second
(Shared/src/DbDataKit.VmKeeper/os-images.json). The folder of the OS images may hold them already, from a cache: a file with the pinned hash is kept.
#>
param(
    [Parameter(Mandatory, Position = 0)][string]$Program,
    [Parameter(Mandatory, Position = 1)][string]$Release,
    [Parameter(Mandatory, Position = 2)][string]$OsImages,
    [Parameter(Mandatory, Position = 3)][string]$Package,
    [Parameter(Mandatory, Position = 4)][string]$Archive,
    [Parameter(Mandatory, Position = 5)][string]$Gvisor,
    [Parameter(ValueFromRemainingArguments)][string[]]$Named
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-StrictMode -Version Latest

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$os = 'fedora-coreos'
# the program as published, which Windows names with its extension
if (-not (Test-Path $Program -PathType Leaf) -and (Test-Path "$Program.exe" -PathType Leaf)) { $Program = "$Program.exe" }
$Program = (Resolve-Path $Program).Path
$Release = (Resolve-Path $Release).Path
$Package = (Resolve-Path $Package).Path
$Archive = (Resolve-Path $Archive).Path

$images = @{}
foreach ($given in $Named) { $at = $given.IndexOf('='); $images[$given.Substring(0, $at)] = $given.Substring($at + 1) }
foreach ($needed in 'console', 'gateway', 'runner', 'runtime', 'state') {
    if (-not $images.ContainsKey($needed)) { throw "name the image $needed=<image>" }
}

$base = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$work = Join-Path $base ("dbdatakit-vm-check-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$vm = Join-Path $work 'vm'
New-Item -ItemType Directory -Path $work | Out-Null

# the two pinned releases of the system for Hyper-V: the first boots, the second is the upgrade
$pins = Get-Content (Join-Path $repo 'Shared/src/DbDataKit.VmKeeper/os-images.json') -Raw | ConvertFrom-Json
$versions = @($pins.images | Where-Object { $_.os -eq $os -and $_.platform -eq 'hyperv' } | ForEach-Object version)
if ($versions.Count -lt 2) { throw "$os has fewer than two releases pinned for Hyper-V" }
$from, $to = $versions[0], $versions[1]

$took = [ordered]@{}
function Clock { [DateTimeOffset]::UtcNow.ToUnixTimeSeconds() }
function Keeper { & $Program vm @args --folder $vm }
# A keeper command that changes the VM, stopped after its time limit so the check fails with the diagnostics instead of the job's limit
# Hyper-V's view is also taken after 100 s, inside the keeper's grace for the guest's shutdown, while Hyper-V still answers. The command's output
# is kept in $keeperSaid as well as printed, so the check can read what the keeper reported.
$keeperSaid = ''
function KeeperWithin([int]$seconds) {
    $words = @('vm') + $args + @('--folder', $vm)
    $out = Join-Path $work 'keeper.out'
    $err = Join-Path $work 'keeper.err'
    $process = Start-Process -FilePath $Program -ArgumentList $words -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    $null = $process.Handle
    try {
        if (-not $process.WaitForExit(100 * 1000)) { HyperVView "$($args[0])-at-100s" }
        if (-not $process.WaitForExit(($seconds - 100) * 1000)) {
            HyperVView 'stuck'
            $process.Kill($true)
            throw "dbdatakit $($words -join ' ') did not finish within $seconds s"
        }
    }
    finally {
        $process.WaitForExit(10 * 1000) | Out-Null
        $script:keeperSaid = ((Get-Content $out -Raw -ErrorAction SilentlyContinue) + (Get-Content $err -Raw -ErrorAction SilentlyContinue))
        if ($keeperSaid) { Write-Host $keeperSaid.TrimEnd() }
    }
    if ($process.ExitCode -ne 0) { throw "dbdatakit $($words -join ' ') failed with exit code $($process.ExitCode)" }
}

# Hyper-V nested in a VM, as on the CI runners, did not turn a VM off after its guest shut down once Hyper-V sockets had been opened to it
# (HyperVHang.psm1); the keeper's channel runs over TCP under Hyper-V for that reason. A stop that ends in that hang again fails the check, naming
# the hang, and leaves the VM as Hyper-V has it: a second stop would wait for the same hang, and the runner is discarded.
Import-Module (Join-Path $PSScriptRoot 'HyperVHang.psm1')
$vmId = $null
$hyperVHang = $null
function VmOff { Test-VmOff $vmId }
function ConsoleLength { Get-ConsoleLength $consoleLog }
function IsHyperVHang([long]$from, [string]$said) { Test-HyperVHang $vmId $consoleLog $from $said }
# A keeper command that stops the VM. The hang above fails it with its own message; any other failure fails it as it is.
function KeeperChange([int]$seconds) {
    $from = ConsoleLength
    try { KeeperWithin $seconds @args }
    catch {
        if (-not (IsHyperVHang $from $keeperSaid)) { throw }
        $script:hyperVHang = "during vm $($args[0])"
        throw ("Hyper-V did not turn the VM off during vm $($args[0]) after the guest had shut down (the nested Hyper-V hang of " +
            "docs/vm-keeper.md, ""What a Windows VM needs from its machine""): $($_.Exception.Message)")
    }
}

# The serial console, copied to a file while the VM runs (Start-ConsoleCopy)
$consoleLog = Join-Path $work 'console.log'
$consoleJob = $null
$consoleStop = [Threading.CancellationTokenSource]::new()
function Start-Console([string]$pipe) { Start-ConsoleCopy $pipe $consoleLog $consoleStop.Token }

$sshKey = Join-Path $work 'id'
$address = $null
$sshOptions = @('-i', $sshKey, '-o', 'StrictHostKeyChecking=no', '-o', 'UserKnownHostsFile=NUL', '-o', 'LogLevel=ERROR', '-o', 'ConnectTimeout=10', '-o', 'ServerAliveInterval=5', '-o', 'ServerAliveCountMax=3', '-o', 'BatchMode=yes')
# a command in the guest, given as one line of the guest's shell
# (-n: the guest's command reads nothing of the check's input; a command that needs input names a file of the guest)
function Guest([string]$command) { & ssh -n @sshOptions "core@$address" $command }
function InRunner([string]$command) { Guest "sudo docker exec -i dbdatakit-runner $command" }

# What Hyper-V knows of the VM, for a check that failed: its state, its heartbeat, the addresses the guest reports, and a picture of its display
$diagnostics = Join-Path $base 'vm-check-diagnostics'
$hyperVViewScript = {
    param([string]$hyperVName, [string]$diagnostics, [string]$label)
    New-Item -ItemType Directory -Force -Path $diagnostics | Out-Null
    try {
        $vm = Get-VM -Name $hyperVName
        Write-Host "--- Hyper-V ($label): $($vm.State), uptime $($vm.Uptime), heartbeat $((Get-VMIntegrationService -VM $vm -Name Heartbeat).PrimaryStatusDescription)"
        Write-Host "    addresses the guest reports: $((Get-VMNetworkAdapter -VM $vm).IPAddresses -join ', ')"
        Write-Host "    firmware boot order: $((Get-VMFirmware -VM $vm).BootOrder | ForEach-Object { "$($_.BootType) $($_.Device.Name)" })"
        foreach ($job in @(Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ConcreteJob | Where-Object JobState -ne 7)) {
            Write-Host "    Hyper-V's job not done: $($job.Caption) ($($job.Description)), state $($job.JobState), $($job.PercentComplete)%, since $($job.StartTime)"
        }
        $system = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$hyperVName'"
        $settings = Get-CimAssociatedInstance -InputObject $system -ResultClassName Msvm_VirtualSystemSettingData -Association Msvm_SettingsDefineState
        $service = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_VirtualSystemManagementService
        $image = Invoke-CimMethod -InputObject $service -MethodName GetVirtualSystemThumbnailImage -Arguments @{ TargetSystem = $settings; WidthPixels = [uint16]1024; HeightPixels = [uint16]768 }
        # the display as Hyper-V gives it, 16-bit RGB565 rows from the top, written as a BMP with those bit masks
        $pixels = [byte[]]$image.ImageData
        $height = [int]($pixels.Length / 2048)
        $file = [IO.File]::Create((Join-Path $diagnostics "display-$label.bmp"))
        $writer = [IO.BinaryWriter]::new($file)
        $writer.Write([byte[]](0x42, 0x4D)); $writer.Write([uint32](66 + $pixels.Length)); $writer.Write([uint32]0); $writer.Write([uint32]66)
        $writer.Write([uint32]40); $writer.Write([int32]1024); $writer.Write([int32](-$height)); $writer.Write([uint16]1); $writer.Write([uint16]16)
        $writer.Write([uint32]3); $writer.Write([uint32]$pixels.Length); $writer.Write([int32]2835); $writer.Write([int32]2835); $writer.Write([uint32]0); $writer.Write([uint32]0)
        $writer.Write([uint32]0xF800); $writer.Write([uint32]0x07E0); $writer.Write([uint32]0x001F)
        $writer.Write($pixels)
        $writer.Dispose()
        Write-Host "    the display ($($pixels.Length) bytes) is in display-$label.bmp of the job's artifact vm-hyperv-diagnostics"
    }
    catch { Write-Host "    Hyper-V's view could not be read: $($_.Exception.Message)" }
}
# What Hyper-V knows of the VM, read in a thread of its own: a Hyper-V that is stuck on the VM blocks its own cmdlets, and the check reports that
# instead of waiting for the job's limit
function HyperVView([string]$label) {
    if (-not $hyperVName) { return }
    $job = Start-ThreadJob -ScriptBlock $hyperVViewScript -ArgumentList $hyperVName, $diagnostics, $label
    if (Wait-Job $job -Timeout 60) { Receive-Job $job; Remove-Job $job }
    else { Write-Host "--- Hyper-V ($label) did not answer about the VM within 60 s" }
}

$started = $false
$hyperVName = $null
function Dump {
    if (-not $started) { return }
    HyperVView 'failed'
    $PSNativeCommandUseErrorActionPreference = $false
    $ErrorActionPreference = 'Continue'
    if (Test-Path $consoleLog) { Write-Host '--- the serial console so far'; Get-Content $consoleLog -Tail 120 | Write-Host }
    Write-HyperVEvents
    Write-Host '--- the guest''s TPM and vsock'; Guest 'ls -l /dev/tpm* 2>&1; sudo dmesg | grep -i -E "tpm|vsock|hv_sock|hv_vmbus"; lsmod | grep -E "vsock|hv_sock"; sudo ss -a --vsock 2>&1; modinfo -n hv_sock 2>&1; ls -d /sys/module/hv* 2>&1; grep -i -E "vsock|hv_" /lib/modules/$(uname -r)/modules.builtin 2>&1; zcat /proc/config.gz 2>/dev/null | grep -i -E "VSOCK|HYPERV"; uname -r; sudo journalctl -b --no-pager -u systemd-modules-load 2>&1 | tail -n 5' 2>&1 | Write-Host
    Write-Host '--- the guest''s journal of the seed'; Guest 'sudo journalctl --no-pager -n 40 -u dbdatakit-seed.service' 2>&1 | Write-Host
    Write-Host '--- the guest''s journal of the data disk''s file system'; Guest 'sudo journalctl --no-pager -n 20 -u dbdatakit-format.service' 2>&1 | Write-Host
    Write-Host '--- the guest''s images'; Guest 'sudo docker images --no-trunc' 2>&1 | Write-Host
    Write-Host '--- the host''s container'; Guest 'sudo docker logs --tail 100 $(sudo docker ps -aq --filter label=dbdatakit.host.self | head -n 1)' 2>&1 | Write-Host
    Write-Host '--- the guest''s containers'; Guest 'sudo docker ps -a' 2>&1 | Write-Host
    foreach ($name in 'dbdatakit-console', 'dbdatakit-runner', 'dbdatakit-gateway') { Write-Host "--- $name"; Guest "sudo docker logs --tail 40 $name" 2>&1 | Write-Host }
}

$stopFailed = $false
try {
    $mark = Clock
    $fromImage = (& python -I (Join-Path $repo 'DbDataHost/tests/fetch_os_image.py') $os $from $OsImages hyperv | Select-Object -Last 1)
    $toImage = (& python -I (Join-Path $repo 'DbDataHost/tests/fetch_os_image.py') $os $to $OsImages hyperv | Select-Object -Last 1)
    $took.fetch = (Clock) - $mark

    # An image's id is the one the guest's Docker gives it when it loads the archive: Fedora CoreOS's Docker keeps its images in containerd's store,
    # which names an image by the digest of the manifest or index the archive's OCI index.json names for its tag
    $indexFolder = Join-Path $work 'index'
    New-Item -ItemType Directory -Path $indexFolder | Out-Null
    & tar -x -f $Archive -C $indexFolder index.json
    $index = Get-Content (Join-Path $indexFolder 'index.json') -Raw | ConvertFrom-Json
    function IdOf([string]$service) { Get-ArchiveImageId $index $images[$service] }

    # the host's settings inside: the three services and the state container from the images on the seed disk, by their ids, with the runtime image
    # of the sandboxed runs
    $settings = @('schema: host/1', "runtime: $(IdOf runtime)", 'services:')
    foreach ($service in 'console', 'gateway', 'runner') { $settings += "  ${service}:", "    image: $(IdOf $service)" }
    $settings += 'state:', '  engine: postgres', "  image: $(IdOf state)"
    # the host seals its master key to the VM's virtual TPM, and stops at its start when it finds none
    $settings += 'master_key: tpm'
    Set-Content -Path (Join-Path $work 'host.yaml') -Value $settings -Encoding utf8NoBOM

    # the check signs in to the guest over SSH to read the Runner's runs; the vendor's own user core gets the check's key by the extra Ignition config
    & ssh-keygen -q -t ed25519 -N '' -f $sshKey
    $publicKey = (Get-Content "$sshKey.pub" -Raw).Trim()
    # ssh refuses a key file that other accounts can read; the account is named with its domain, so a domain account is the one granted
    & icacls $sshKey /inheritance:r /grant:r "$([Security.Principal.WindowsIdentity]::GetCurrent().Name):F" | Out-Null
    $extra = @{ ignition = @{ version = '3.3.0' }; passwd = @{ users = @(@{ name = 'core'; sshAuthorizedKeys = @($publicKey) }) } } | ConvertTo-Json -Depth 6 -Compress
    Set-Content -Path (Join-Path $work 'extra.ign') -Value $extra -Encoding utf8NoBOM

    # the release's images.json (which names the host image), SHA256SUMS and attestation beside its zip, which the keeper checks before it puts
    # them on the seed disk
    & $Program vm create --folder $vm --os $os --os-version $from --image $fromImage --release $Release --host-settings (Join-Path $work 'host.yaml') `
        --release-file (Join-Path (Split-Path $Release) 'images.json') --release-file (Join-Path (Split-Path $Release) 'SHA256SUMS') --release-file (Join-Path (Split-Path $Release) 'release.sigstore.json') --load-images $Archive --gvisor $Gvisor --ignition (Join-Path $work 'extra.ign') --cpus 2 --memory-mib 6144 --data-gib 20
    $status = Keeper status
    $address = ($status | Select-String '^address\s+(\S+),').Matches[0].Groups[1].Value
    $consolePipe = ($status | Select-String '^console\s+(\S+)$').Matches[0].Groups[1].Value
    Write-Host "the VM's address on the keeper's network: $address"

    # The services are up when the console lists the Gateway and the Runner as ready; the host's commands reach the guest over the channel
    function Joined {
        $listed = ''
        for ($i = 0; $i -lt 150; $i++) {
            $listed = try { (& $Program vm run --folder $vm --wait 5 -- instance list --format json 2>$null) -join "`n" } catch { '' }
            try {
                $ready = @((ConvertFrom-Json $listed).data.instances | Where-Object { $_.ready } | ForEach-Object { if ($_.url -match '^https://([a-z]+):') { $Matches[1] } })
                if ($ready -contains 'gateway' -and $ready -contains 'runner') { return }
            }
            catch { }
            Start-Sleep -Seconds 2
        }
        throw "the Gateway and the Runner are not both listed as ready by the console: $listed"
    }

    # the host runs its sandboxed runs on gVisor: the seed registered runsc from gVisor's archive, and each boot registers it again, a fresh system
    # disk's included
    function OnGvisor([string]$when) {
        $said = (& $Program vm run --folder $vm --wait 5 -- status) -join "`n"
        if ($said -notmatch '(?m)^runs .*sandboxed runs on gVisor') { Write-Host $said; throw "$when the host in the VM does not run its sandboxed runs on gVisor" }
    }

    # a run of the sample task that succeeds only in the sandbox; the number of its succeeded runs is the Runner's data that must be kept
    function SandboxedRun([int]$expected) {
        InRunner 'dbdatakit-runner tasks run sample/dev/sandboxed' | Out-Null
        $runs = ''
        for ($i = 0; $i -lt 90; $i++) {
            $runs = (InRunner 'dbdatakit-runner runs list --package sample --channel dev --task sandboxed') -join "`n"
            if (([regex]::Matches($runs, '  succeeded  ')).Count -eq $expected) { return }
            if ($runs -match '  failed  |  interrupted  |  timed') { Write-Host $runs; throw 'the sandboxed task did not succeed on the Runner' }
            Start-Sleep -Seconds 2
        }
        Write-Host $runs
        throw "the Runner does not list $expected succeeded runs of the sandboxed task within three minutes"
    }

    # Fedora CoreOS's VERSION_ID is its major version and IMAGE_VERSION the release
    function SystemVersion { (Guest '. /etc/os-release && echo "$IMAGE_VERSION"').Trim() }
    function Booted { & $Program vm run --folder $vm --wait 300 -- --help | Out-Null }

    $mark = Clock
    Keeper start
    $started = $true
    $hyperVName = $consolePipe -replace '^\\\\\.\\pipe\\', '' -replace '-console$', ''
    $consoleJob = Start-Console $consolePipe
    Booted
    $took.boot = (Clock) - $mark
    # Hyper-V starts the VM again when Windows boots, with nobody signed in, if it ran at the shutdown; its virtual TPM is on
    $defined = Get-VM -Name $hyperVName
    $script:vmId = $defined.Id.ToString()
    if ($defined.AutomaticStartAction -ne 'StartIfRunning') { throw "Hyper-V's VM $hyperVName starts at boot as $($defined.AutomaticStartAction), not StartIfRunning" }
    if (-not (Get-VMSecurity -VM $defined).TpmEnabled) { throw "Hyper-V's VM $hyperVName has no virtual TPM" }
    # Secure Boot checked the boot loader with the template of Microsoft's UEFI certificate authority, and the guest booted under it
    $firmware = Get-VMFirmware -VM $defined
    if ($firmware.SecureBoot -ne 'On' -or $firmware.SecureBootTemplate -ne 'MicrosoftUEFICertificateAuthority') {
        throw "Hyper-V's VM $hyperVName boots with Secure Boot $($firmware.SecureBoot) and the template $($firmware.SecureBootTemplate)"
    }
    # the firmware's SecureBoot variable: four bytes of attributes, then 1 when Secure Boot is on
    $secureBoot = ((Guest 'od -An -tu1 /sys/firmware/efi/efivars/SecureBoot-8be4df61-93ca-11d2-aa0d-00e098032b8c') -join ' ').Trim() -split '\s+'
    if ($secureBoot[-1] -ne '1') { throw "the guest's firmware reports Secure Boot as $($secureBoot -join ' '), not on" }
    Joined
    $took.services = (Clock) - $mark - $took.boot
    $version = (& curl.exe -skf "https://${address}:7800/version") -join ''
    if ($version -notmatch '"product":"dbdatakit-console"') { throw "the console does not answer at ${address}:7800" }
    if ((SystemVersion) -ne $from) { throw "the guest runs $(SystemVersion), not $from" }
    Write-Host "the VM booted $os $from in $($took.boot) s; the console, the Gateway and the Runner joined $($took.services) s later"

    # the sample package, installed on the Runner's dev channel as its own account's files
    @'
schema: package/1
name: sample
launch: { kind: assembly, assembly: DbDataKit.Runner.TestPackage.dll }
built_against: { dotnet: "10.0", protocol: dbdatakit.runner.v1 }
tasks:
  - name: sandboxed
    entry: { type: DbDataKit.Runner.TestPackage.Sandboxed }
    capabilities: [hosted-connections]
'@ | Set-Content -Path (Join-Path $work 'package.yaml') -Encoding utf8NoBOM
    & tar -c -f (Join-Path $work 'sample.tar') -C $Package .
    & scp @sshOptions (Join-Path $work 'package.yaml') (Join-Path $work 'sample.tar') "core@${address}:/tmp/"
    InRunner "sh -c 'rm -rf /volume/check-vm && mkdir -p /volume/check-vm/files'"
    InRunner "sh -c 'cat > /volume/check-vm/package.yaml' < /tmp/package.yaml"
    InRunner "tar -x -C /volume/check-vm/files < /tmp/sample.tar"
    InRunner 'dbdatakit-runner package install /volume/check-vm/package.yaml /volume/check-vm/files --channel dev' | Out-Null
    OnGvisor 'at the first boot'
    $mark = Clock
    SandboxedRun 1
    $took.task = (Clock) - $mark
    Write-Host "the Runner ran the sample task in the sandbox (on gVisor, as the account 65534, with no network) in $($took.task) s"

    function Kept([string]$when, [int]$expected) {
        Joined
        OnGvisor $when
        SandboxedRun $expected
        if ((Guest 'sudo find /etc/dbdatakit -name join-request.yaml')) { throw "the host wrote a join request again $when" }
        Write-Host "$when the services kept their data: they are joined with no new request, and the Runner lists its earlier runs and ran the task again"
    }

    $mark = Clock
    KeeperChange 300 upgrade --os-version $to --image $toImage
    Booted
    $took.upgrade = (Clock) - $mark
    if ((SystemVersion) -ne $to) { throw "after the upgrade the guest runs $(SystemVersion), not $to" }
    Kept "after the upgrade to $to" 2

    $mark = Clock
    KeeperChange 300 rollback
    Booted
    $took.rollback = (Clock) - $mark
    if ((SystemVersion) -ne $from) { throw "after the rollback the guest runs $(SystemVersion), not $from" }
    Kept "after the rollback to $from" 3
    # the rollback boots the system disk the upgrade shut down, so its journal's previous boot ends with the upgrade's shutdown
    Write-Host '--- the end of the guest''s boot before the upgrade, with its shutdown'
    Guest 'sudo journalctl -b -1 --no-pager -o short-monotonic | tail -n 150' | Write-Host
    Keeper status

    function Took([string]$part) { if ($took.Contains($part)) { "$($took[$part]) s" } else { 'not checked' } }
    $summary = "| $os on Hyper-V | $(Took fetch) | $(Took boot) | $(Took services) | $(Took task) | $(Took upgrade) | $(Took rollback) |"
    Write-Host "fetch, boot, services, task, upgrade, rollback: $summary"
    if ($env:GITHUB_STEP_SUMMARY) {
        @(
            "### The suite in a VM on Hyper-V ($os $from, upgraded to $to and rolled back)", '',
            '| System | Fetch the images | Boot to the channel | Services joined | Sandboxed task | Upgrade to the channel | Rollback to the channel |',
            '| --- | --- | --- | --- | --- | --- | --- |', $summary
        ) | Add-Content -Path $env:GITHUB_STEP_SUMMARY
    }
}
catch {
    Write-Host "::error::$($_.Exception.Message)"
    Dump
    throw
}
finally {
    $PSNativeCommandUseErrorActionPreference = $false
    if ($hyperVHang) {
        # the VM Hyper-V did not turn off stays as it is: a stop would wait for the same hang, and the runner is discarded
        Write-Host "the VM is left as Hyper-V has it, since Hyper-V did not turn it off $hyperVHang"
    }
    elseif (Test-Path (Join-Path $vm 'vm.json')) {
        $mark = Clock
        $from = ConsoleLength
        $said = (& $Program vm stop --folder $vm 2>&1 | Out-String)
        Write-Host $said.TrimEnd()
        Write-Host "vm stop ended after $((Clock) - $mark) s"
        if ($vmId -and -not (VmOff)) {
            if (IsHyperVHang $from $said) {
                Write-Host ('::error::Hyper-V did not turn the VM off at vm stop at the end of the check after the guest had shut down ' +
                    '(the nested Hyper-V hang of docs/vm-keeper.md, "What a Windows VM needs from its machine")')
            }
            else { Write-Host '::error::vm stop at the end of the check left the VM running' }
            $stopFailed = $true
        }
    }
    if ($consoleJob) {
        $consoleStop.Cancel()
        if (-not (Wait-Job $consoleJob -Timeout 30)) { Write-Host 'the console job did not stop within 30 s' }
        Remove-Job $consoleJob -Force
    }
    if (Test-Path $consoleLog) {
        Write-Host '--- the end of the serial console'; Get-Content $consoleLog -Tail 80 | Write-Host
        if (Test-Path $diagnostics) { Copy-Item $consoleLog $diagnostics }
    }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
if ($stopFailed) { throw 'the VM could not be turned off at the end of the check' }
# A query that Hyper-V never answered is still running on a thread job, and PowerShell waits for those at its end; the check has passed, so it
# ends the process
[Console]::Out.Flush()
[Environment]::Exit(0)
