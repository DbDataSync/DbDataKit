#Requires -Version 7.4
<#
The host service on Windows with its services in the VM keeper's VM (docs/host-service.md, "On Windows, in the VM keeper's VM"): `dbdatakit service
install` makes the VM, registers the Windows service DbDataKit and starts it; the service starts the VM, and the Linux host inside starts the
console, the Gateway and the Runner from the images on the seed disk. The check reaches the suite the way a person on Windows does: the host's
commands (`status`, which says the sandboxed runs run on gVisor, `logs`, `config show`, the console's `instance list`) on Windows, passed to the host inside through the keeper's channel; the console's web
address through the front on this machine, with this machine's certificate; and the Runner's management listener, which the front passes through to
the Runner's own TLS. A second host, in the same VM with settings of its own, joins the console through the front with the console's join command,
which names the console's listener for trusted suite peers (7802, which the front passes through) and the fingerprint of the suite's root. It reads the service's record in the Application event log, with the host in the VM's
entries the service follows. With -Upgrade, and the service stopped, `dbdatakit upgrade --release` moves the host in the VM to a second release (a
host image and a Runner image of its own) and `dbdatakit upgrade rollback` moves it back, and the console still lists the services and the machine that
joined.
It stops the service, which shuts the VM down, and uninstalls it, which removes the front's firewall rules.

With -Scoop the program is the release's Windows package, installed the way an administrator installs it (docs/install.md, "On Windows"): the check
binds the Scoop manifest of DbDataHost/dist.json to the release files beside the Linux zip (the Windows zip, SHA256SUMS, release.sigstore.json and
images.json when there is one), serves them and gVisor's archive on this machine (the manifest names gVisor's own address, which the check replaces
with its own server's, with the same pinned hash), and runs `scoop install -g`. `dbdatakit service install` is then given no release and no gVisor:
it finds the Linux zip, its files and gVisor's archive beside the installed program. No program is given. At the end `scoop uninstall -g` removes the service, as
`dbdatakit service uninstall` does, and keeps the VM.

Run as an administrator of a machine with the Hyper-V role and nothing of an earlier install in C:\ProgramData\DbDataKit, with the images saved in
one archive, the host's Linux release packaged and the host's Windows program published:
  pwsh DbDataHost/tests/check-windows-host.ps1 -Program <the dbdatakit program> -Release <the release's zip> -OsImages <a folder for the OS images> `
    -Archive <the images' archive> -Gvisor <gVisor's archive> [-Upgrade -Second <the second release's zip> -SecondImages <its images' archive>] console=<image> gateway=<image> runner=<image> runtime=<image> state=<image>
  pwsh DbDataHost/tests/check-windows-host.ps1 -Scoop -Release <the release's zip> -OsImages <a folder for the OS images> -Archive <the images' archive> `
    -Gvisor <gVisor's archive> console=<image> gateway=<image> runner=<image> runtime=<image> state=<image>
The archive is `docker save` of the five images and the host image the release's images.json names; gVisor's archive is the one gvisor.pin pins. The second release's folder holds its
images.json, SHA256SUMS and release.sigstore.json beside the zip, signed by a test Sigstore whose trust the host image is built with; its archive
holds the Runner image and the host image its images.json names. The check boots the first release of the system pinned for Hyper-V
(Shared/src/DbDataKit.VmKeeper/os-images.json); the folder of the OS images may hold it already, from a cache.

A stop that ends in the hang of Hyper-V nested in a VM (HyperVHang.psm1: the guest shut down, and Hyper-V does not turn the VM off) fails the
check with a message naming it, like any other failure.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [string]$Program,
    [Parameter(Mandatory)][string]$Release,
    [Parameter(Mandatory)][string]$OsImages,
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$Gvisor,
    [switch]$Scoop,
    [switch]$Upgrade,
    [string]$Second,
    [string]$SecondImages,
    [Parameter(ValueFromRemainingArguments)][string[]]$Named
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot 'HyperVHang.psm1')

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..' '..')).Path
$os = 'fedora-coreos'
if ($Scoop) {
    if ($Program) { throw '-Scoop installs the program: do not give one' }
    if ($Upgrade) { throw '-Scoop checks the install; -Upgrade moves a release the program was not installed with' }
    # where Scoop puts a global install: the version's folder behind the `current` junction, which the service runs from
    $Program = Join-Path $env:ProgramData 'scoop\apps\dbdatakit\current\dbdatakit.exe'
}
else {
    if (-not $Program) { throw 'give the dbdatakit program, or -Scoop' }
    if (-not (Test-Path $Program -PathType Leaf) -and (Test-Path "$Program.exe" -PathType Leaf)) { $Program = "$Program.exe" }
    $Program = (Resolve-Path $Program).Path
}
$Release = (Resolve-Path $Release).Path
$Archive = (Resolve-Path $Archive).Path
if ($Upgrade) {
    if (-not $Second -or -not $SecondImages) { throw '-Upgrade needs -Second and -SecondImages' }
    $Second = (Resolve-Path $Second).Path
    $SecondImages = (Resolve-Path $SecondImages).Path
    $secondFiles = foreach ($file in 'images.json', 'SHA256SUMS', 'release.sigstore.json') { (Resolve-Path (Join-Path (Split-Path $Second) $file)).Path }
}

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
$fileServer = $null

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

# Stops the service, which shuts the VM down; fails naming the nested Hyper-V hang when the guest shut down and Hyper-V did not turn the VM off
function StopService {
    $fromLength = Get-ConsoleLength $consoleLog
    $stopping = Start-ThreadJob -ArgumentList $service -ScriptBlock { param($s) Stop-Service -Name $s -ErrorAction Stop }
    if (-not (Wait-Job $stopping -Timeout 300)) { throw "the service $service did not stop within 300 s" }
    Receive-Job $stopping
    Remove-Job $stopping
    $record = Recorded
    if (Test-VmOff $vmId) {
        if (-not ($record -match 'The VM \S+ (shut down|did not shut down within)')) { throw "the service stopped and the VM is off, and the event log does not say so: $($record -join ' | ')" }
        return
    }
    if (Test-HyperVHang $vmId $consoleLog $fromLength ($record -join "`n")) {
        throw ("Hyper-V did not turn the VM off when the service DbDataKit stopped, after the guest had shut down (the nested Hyper-V hang of " +
            "docs/vm-keeper.md, ""What a Windows VM needs from its machine""): $($record -join ' | ')")
    }
    throw "the service $service stopped and the VM is not off: $($record -join ' | ')"
}

# Waits until the console lists the Gateway and the Runner as ready; returns the console's list
function WaitForServices([string]$when) {
    $listed = ''
    for ($i = 0; $i -lt 150; $i++) {
        $listed = try { HostCommand 60 instance list --format json } catch { $_.Exception.Message }
        $ready = try { @((ConvertFrom-Json $listed).data.instances | Where-Object { $_.ready } | ForEach-Object { if ($_.url -match '^https://([a-z]+):') { $Matches[1] } }) } catch { @() }
        if ($ready -contains 'gateway' -and $ready -contains 'runner') { return (ConvertFrom-Json $listed) }
        Start-Sleep -Seconds 2
    }
    throw "the Gateway and the Runner are not both listed as ready by the console $($when): $listed"
}

# The ids of the instances the console lists and of the machines that joined it, which the services' data keeps across an upgrade and its rollback
function Kept {
    $instances = (WaitForServices 'after the move').data.instances | ForEach-Object id | Sort-Object
    $hosts = HostCommand 60 host list
    return "instances $($instances -join ', '); machines $(if ($hosts -match 'joincheck\.test') { 'joincheck.test' } else { 'none' })"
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

# Scoop, the release's files served as the manifest's addresses, and the package installed globally; returns the program Scoop installed
function InstallWithScoop {
    if (-not (Get-Command scoop -ErrorAction SilentlyContinue)) {
        Invoke-Expression "& {$(Invoke-RestMethod https://get.scoop.sh)} -RunAsAdmin"
        $env:Path = "$env:USERPROFILE\scoop\shims;" + $env:Path
    }
    if (-not (Get-Command scoop -ErrorAction SilentlyContinue)) { throw 'Scoop is not installed' }
    $folder = Split-Path $Release
    $releaseVersion = ([regex]::Match((Split-Path $Release -Leaf), '^dbdatakit-v(.+)-linux-x64\.zip$')).Groups[1].Value
    $serve = Join-Path $work "serve\dbdatakit\v$releaseVersion"
    New-Item -ItemType Directory -Path $serve | Out-Null
    foreach ($file in Get-ChildItem $folder -File) { Copy-Item $file.FullName $serve }
    # gVisor's archive from this machine in place of gVisor's own address; Scoop checks it against the pinned hash all the same
    $gvisorServe = Join-Path $work 'serve\gvisor'
    New-Item -ItemType Directory -Path $gvisorServe | Out-Null
    Copy-Item $Gvisor (Join-Path $gvisorServe 'gvisor.tar.bz2')
    $manifests = Join-Path $work 'manifest'
    & python -I (Join-Path $repo 'dist/dist.py') bind --meta (Join-Path $repo 'DbDataHost/dist.json') --version $releaseVersion --sums (Join-Path $folder 'SHA256SUMS') `
        --base-url 'http://127.0.0.1:8099' --pinned-base 'http://127.0.0.1:8099/gvisor' --out $manifests
    $script:fileServer = Start-Process python -ArgumentList '-I', '-m', 'http.server', '8099', '--bind', '127.0.0.1', '--directory', (Join-Path $work 'serve') -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2
    $PSNativeCommandUseErrorActionPreference = $false
    $said = (& scoop install -g (Join-Path $manifests 'dbdatakit.json') *>&1 | Out-String)
    $PSNativeCommandUseErrorActionPreference = $true
    Write-Host $said
    # Scoop exits 0 after some of its refusals; they are its ERROR lines
    if ($LASTEXITCODE -ne 0 -or $said -match '(?m)^ERROR ') { throw "scoop install -g dbdatakit failed: $said" }
    $installedBeside = Split-Path $Program
    foreach ($beside in "dbdatakit-v$releaseVersion-linux-x64.zip", 'SHA256SUMS', 'release.sigstore.json', 'images.json', 'gvisor.tar.bz2', 'relay\dbdatakit-relay.dll') {
        if (-not (Test-Path (Join-Path $installedBeside $beside))) { throw "the Scoop package put no $beside beside the program in $installedBeside" }
    }
    if (-not (Test-Path $Program)) { throw "Scoop installed no program at $Program" }
    Write-Host "scoop install -g dbdatakit put the program and the release $releaseVersion in $installedBeside"
}

try {
    if ($Scoop) { InstallWithScoop }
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

    # a second host in the same VM, with settings and folders of its own, which joins the console the way a host on another machine does: through
    # the front, at the name the front answers on, which the VM reaches at the keeper's switch address of this machine. Its join runs in the host's
    # container, which mounts the host's folders (/etc/dbdatakit, on the data disk), so a unit of the check copies its settings there once the data
    # disk is mounted
    $joinSettings = @('schema: host/1', 'prefix: ddk2', 'folders: /etc/dbdatakit/joincheck/folders', 'state:', '  engine: postgres',
        "  image: $(Get-ArchiveImageId $index $images.state)", 'services:', '  runner:', "    image: $(Get-ArchiveImageId $index $images.runner)") -join "`n"
    $copyUnit = @('[Unit]', 'RequiresMountsFor=/etc/dbdatakit', 'Before=dbdatakit-seed.service', '[Service]', 'Type=oneshot',
        "ExecStart=/bin/sh -c 'mkdir -p -m 0700 /etc/dbdatakit/joincheck/folders && cp -n /etc/dbdatakit-joincheck/host.yaml /etc/dbdatakit/joincheck/host.yaml'",
        '[Install]', 'WantedBy=multi-user.target') -join "`n"
    $extra = @{
        ignition = @{ version = '3.3.0' }
        storage  = @{
            files = @(
                @{ path = '/etc/dbdatakit-joincheck/host.yaml'; mode = 420; contents = @{ source = 'data:,' + [Uri]::EscapeDataString("$joinSettings`n") } },
                @{ path = '/etc/hosts'; append = @(@{ source = 'data:,' + [Uri]::EscapeDataString("10.78.70.1 $name`n") }) })
        }
        systemd  = @{ units = @(@{ name = 'dbdatakit-joincheck.service'; enabled = $true; contents = "$copyUnit`n" }) }
    }
    $extra | ConvertTo-Json -Depth 8 | Set-Content -Path (Join-Path $work 'extra.ign') -Encoding utf8NoBOM

    # the machine's certificate for the name the front answers on, and the host's settings on Windows
    $certificate = New-SelfSignedCertificate -DnsName $name -CertStoreLocation Cert:\LocalMachine\My -NotAfter (Get-Date).AddDays(2)
    New-Item -ItemType Directory -Path $folders | Out-Null
    Set-Content -Path $settingsFile -Encoding utf8NoBOM -Value @(
        'schema: host/1', 'platform: vm', 'front:', "  - name: $name", "    certificate: $($certificate.Thumbprint)")

    $mark = Clock
    $installed = $true
    # the release's images.json (which names the host image), SHA256SUMS and attestation beside its zip, which the keeper checks before it puts
    # them on the seed disk
    if ($Scoop) {
        # no release and no gVisor are named: the program takes the ones the package put beside it
        HostCommand 600 service install --os $os --os-version $from --image $image --host-settings (Join-Path $work 'host.yaml') `
            --load-images $Archive --ignition (Join-Path $work 'extra.ign') --cpus 2 --memory-mib 6144 --data-gib 20 | Write-Host
    }
    else {
        HostCommand 600 service install --os $os --os-version $from --image $image --release $Release --host-settings (Join-Path $work 'host.yaml') `
            --release-file (Join-Path (Split-Path $Release) 'images.json') --release-file (Join-Path (Split-Path $Release) 'SHA256SUMS') --release-file (Join-Path (Split-Path $Release) 'release.sigstore.json') --load-images $Archive --gvisor $Gvisor --ignition (Join-Path $work 'extra.ign') --cpus 2 --memory-mib 6144 --data-gib 20 | Write-Host
    }
    $took.install = (Clock) - $mark
    $registered = Get-CimInstance Win32_Service -Filter "Name = '$service'"
    if ($registered.StartMode -ne 'Auto' -or $registered.StartName -ne 'LocalSystem') { throw "the service $service starts $($registered.StartMode) as $($registered.StartName), not Auto as LocalSystem" }
    if ($registered.PathName -notmatch 'serve\W+--settings') { throw "the service $service runs $($registered.PathName), not serve" }
    if ($Scoop -and $registered.PathName -notmatch [regex]::Escape($Program)) { throw "the service $service runs $($registered.PathName), not the program Scoop installed, $Program" }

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
    $null = WaitForServices 'after the install'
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
    # the console's listener for trusted suite peers is passed through too, so a joining peer sees the console's own suite certificate
    $peers = ServedCertificate 7802 $name
    if ($peers -eq $certificate.Thumbprint) { throw 'the front ended TLS on 7802, the console''s listener for trusted suite peers, which it passes through' }
    foreach ($port in 7800, 7802, 7840) {
        if (-not (Get-NetFirewallRule -DisplayName "DbDataKit front $port" -ErrorAction SilentlyContinue)) { throw "the front made no firewall rule for $port" }
    }
    Write-Host "the front serves the console at ${name}:7800 with the machine's certificate, and passes 7802 through to the console and 7840 to the Runner"

    # the console's join command for a machine that reaches it at the front's name names the console's listener for trusted suite peers there and
    # the fingerprint of the suite's root, which that listener gives; a join pinned to the root goes through the front. The host in the VM restarts
    # after the join, so the check waits for the services again
    $rootPem = (& curl.exe -skf --resolve "${name}:7802:127.0.0.1" "https://${name}:7802/api/v1/trust/root") -join "`n"
    if ($rootPem -notmatch '-----BEGIN CERTIFICATE-----') { throw "the console's listener for trusted suite peers at ${name}:7802 gave no suite root: $rootPem" }
    $root = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem($rootPem)
    $suiteRoot = 'sha256:' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($root.RawData)).ToLowerInvariant()
    $said = HostCommand 60 setup invite host runner --machine joincheck.test --url "https://${name}:7800"
    if ($said -notmatch 'dbdatakit join --console (\S+) --token (\S+) --suite-root (\S+) --machine joincheck\.test') { throw "setup invite host printed no join command for joincheck.test: $said" }
    $invite = $Matches
    if ($invite[1] -ne "https://${name}:7802") { throw "the console's join command names $($invite[1]), not its listener for trusted suite peers https://${name}:7802" }
    if ($invite[3] -ne $suiteRoot) { throw "the console's join command names $($invite[3]), not the fingerprint $suiteRoot of the suite's root the console gives at ${name}:7802" }
    $joined = HostCommand 300 vm run --folder $vm '--' join --console $invite[1] --token $invite[2] --suite-root $invite[3] --machine joincheck.test `
        --settings /etc/dbdatakit/joincheck/host.yaml
    if ($joined -notmatch 'This machine joined the console') { throw "the join pinned to the suite's root did not go through the front: $joined" }
    $null = WaitForServices 'after the join'
    $machines = HostCommand 60 host list
    if ($machines -notmatch 'joincheck\.test') { throw "the console does not list the machine that joined through the front: $machines" }
    Write-Host "the console's join command names https://${name}:7802 and the suite's root $suiteRoot, and a host joined through the front pinned to it"

    # the host's commands on Windows reach the host in the VM
    $said = HostCommand 120 status
    if ($said -notmatch '(?m)^vm\s+\S+, running,') { throw "dbdatakit status does not report the VM running: $said" }
    if ($said -notmatch 'console') { throw "dbdatakit status does not report the host in the VM's services: $said" }
    # the seed registered gVisor's runsc from gVisor's archive before the host started, so the host runs its sandboxed runs on it
    if ($said -notmatch '(?m)^runs .*sandboxed runs on gVisor') { throw "dbdatakit status does not report the sandboxed runs on gVisor: $said" }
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

    if ($Upgrade) {
        # the host in the VM moves to the second release and back with the service stopped; the services keep their data: the console lists the same
        # instances and the machine that joined
        $kept = Kept
        $firstRelease = ([regex]::Match((Split-Path $Release -Leaf), '^dbdatakit-v(.+)-linux-x64\.zip$')).Groups[1].Value
        $secondRelease = ([regex]::Match((Split-Path $Second -Leaf), '^dbdatakit-v(.+)-linux-x64\.zip$')).Groups[1].Value
        $runnerBefore = (HostCommand 60 config show runner --json | ConvertFrom-Json).services[0].image
        # the host's own container and its image, as `dbdatakit status` in the VM says them. The host writes its record once every service runs and
        # passes its health check, which can be after the console lists them all (a service's first health check comes after its start), so the
        # line is asked for until it is there
        function HostLine {
            for ($i = 0; $i -lt 60; $i++) {
                $line = ((HostCommand 120 vm run --folder $vm '--' status) -split "`n" | Where-Object { $_ -match '^host\s' }) -join ''
                if ($line) { return $line }
                Start-Sleep -Seconds 2
            }
            return ''
        }
        $hostBefore = HostLine
        if (-not $hostBefore) { throw "dbdatakit status in the VM names no host container" }
        StopService
        $mark = Clock
        # the words are written out: PowerShell binds a splatted word that starts with a dash as a parameter of the function
        $said = HostCommand 1800 upgrade --release $Second --release-file $secondFiles[0] --release-file $secondFiles[1] --release-file $secondFiles[2] `
            --load-images $SecondImages --gvisor $Gvisor
        $took.upgrade = (Clock) - $mark
        if ($said -notmatch "Upgraded the host in the VM \S+ from release $([regex]::Escape($firstRelease)) to $([regex]::Escape($secondRelease))") { throw "the upgrade did not report the move to $($secondRelease): $said" }
        Start-Service $service
        $now = Kept
        if ($now -ne $kept) { throw "after the upgrade the console lists $now, not $kept" }
        $runnerNow = (HostCommand 60 config show runner --json | ConvertFrom-Json).services[0].image
        if ($runnerNow -notmatch '^docker\.io/library/dbdatakit-runner@sha256:' -or $runnerNow -eq $runnerBefore) { throw "after the upgrade the Runner runs $runnerNow, not the second release's image" }
        $said = HostCommand 120 status
        if ($said -notmatch "the host's release $([regex]::Escape($secondRelease))") { throw "dbdatakit status does not report the second release: $said" }
        $hostNow = HostLine
        if (-not $hostNow -or $hostNow -eq $hostBefore) { throw "after the upgrade the host in the VM still runs as before ($hostBefore), not from the second release's host image: $hostNow" }
        Write-Host "the host in the VM moved to release $secondRelease in $($took.upgrade) s ($hostNow), the Runner runs $runnerNow, and the console kept its data"

        StopService
        $mark = Clock
        $said = HostCommand 1800 upgrade rollback
        $took.rollback = (Clock) - $mark
        if ($said -notmatch "Rolled the host in the VM \S+ back from release $([regex]::Escape($secondRelease)) to $([regex]::Escape($firstRelease))") { throw "the rollback did not report the move back to $($firstRelease): $said" }
        Start-Service $service
        $now = Kept
        if ($now -ne $kept) { throw "after the rollback the console lists $now, not $kept" }
        $runnerNow = (HostCommand 60 config show runner --json | ConvertFrom-Json).services[0].image
        if ($runnerNow -ne $runnerBefore) { throw "after the rollback the Runner runs $runnerNow, not $runnerBefore" }
        $hostBack = HostLine
        if (($hostBack -replace '^host\s+\S+', '') -ne ($hostBefore -replace '^host\s+\S+', '')) { throw "after the rollback the host runs $hostBack, not from its image of before ($hostBefore)" }
        Write-Host "the host in the VM moved back to release $firstRelease in $($took.rollback) s, the Runner runs $runnerBefore again, and the console kept its data"
    }
    else { $took.upgrade = 'not run'; $took.rollback = 'not run' }

    # the service's stop shuts the VM down; the service bounds its wait for Hyper-V, so the stop ends even in the nested Hyper-V hang
    $mark = Clock
    StopService
    $took.stop = (Clock) - $mark
    Write-Host "the service stopped in $($took.stop) s and the VM is off"

    if ($Scoop) {
        # the package removes the service as `service uninstall` does; the VM and its data stay
        $PSNativeCommandUseErrorActionPreference = $false
        $said = (& scoop uninstall -g dbdatakit *>&1 | Out-String)
        $PSNativeCommandUseErrorActionPreference = $true
        Write-Host $said
        if ($said -match '(?m)^ERROR ') { throw "scoop uninstall -g dbdatakit failed: $said" }
        if (Test-Path $Program) { throw "scoop uninstall left the program at $Program" }
    }
    else { HostCommand 600 service uninstall | Write-Host }
    if (Get-Service $service -ErrorAction SilentlyContinue) { throw "the service $service is still registered after the uninstall" }
    if (Get-NetFirewallRule -DisplayName 'DbDataKit front 7800' -ErrorAction SilentlyContinue) { throw 'the uninstall left the front''s firewall rule for 7800' }
    if (-not (Test-Path (Join-Path $vm 'vm.json'))) { throw 'the uninstall removed the VM, which it keeps' }
    $installed = $false

    $summary = "| $os on Hyper-V$(if ($Scoop) { ', Scoop package' }) | $($took.fetch) s | $($took.install) s | $($took.services) s | $($took.upgrade)$(if ($Upgrade) { ' s' }) | $($took.rollback)$(if ($Upgrade) { ' s' }) | $($took.stop) s |"
    Write-Host "fetch, install, services, upgrade, rollback, stop: $summary"
    if ($env:GITHUB_STEP_SUMMARY) {
        @(
            "### The host service on Windows, with its services in the keeper's VM ($os $from)", '',
            '| System | Fetch the image | Install (the VM made) | Services joined | Release upgrade | Rollback | Service stop |', '| --- | --- | --- | --- | --- | --- | --- |', $summary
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
    if ($consoleJob) {
        $consoleStop.Cancel()
        if (-not (Wait-Job $consoleJob -Timeout 30)) { Write-Host 'the console job did not stop within 30 s' }
        Remove-Job $consoleJob -Force
    }
    if ($certificate) { Remove-Item -Path "Cert:\LocalMachine\My\$($certificate.Thumbprint)" -ErrorAction SilentlyContinue }
    if ($fileServer -and -not $fileServer.HasExited) { Stop-Process -Id $fileServer.Id -Force }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
# A query that Hyper-V never answered is still running on a thread job, and PowerShell waits for those at its end; the check has passed, so it
# ends the process
[Console]::Out.Flush()
[Environment]::Exit(0)
