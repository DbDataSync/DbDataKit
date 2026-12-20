# The machine a probe runs on, for the stop probes (probe-hyperv-stop.ps1, wslc-terminate.ps1): the runner's image, the Windows build with its
# update revision, the Azure machine under it, the hypervisor's build, the processor, virtualization-based security and memory integrity (Device
# Guard's status, read with no reboot), the hypervisor's scheduler, and the Azure size when Azure's metadata service answers. Dot-source it and
# call Get-RunnerMachine.
function Get-RunnerMachine {
    $cpu = @(Get-CimInstance Win32_Processor)[0]
    $system = Get-CimInstance Win32_OperatingSystem
    $ubr = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').UBR
    $guard = Get-CimInstance -Namespace root\Microsoft\Windows\DeviceGuard -ClassName Win32_DeviceGuard -ErrorAction SilentlyContinue
    $vbs = if (-not $guard) { 'unknown' } else {
        switch ([int]$guard.VirtualizationBasedSecurityStatus) { 0 { 'off' } 1 { 'enabled, not running' } 2 { 'running' } default { "status $_" } }
    }
    $running = if ($guard -and $guard.SecurityServicesRunning) { @($guard.SecurityServicesRunning) } else { @() }
    $scheduler = try {
        $event = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Hyper-V-Hypervisor'; Id = 2 } -MaxEvents 1 -ErrorAction Stop
        switch ([int]$event.Properties[0].Value) { 1 { 'classic' } 2 { 'core' } 3 { 'classic, SMT off' } 4 { 'root' } default { "type $_" } }
    }
    catch { 'unknown' }
    $size = try {
        $meta = Invoke-RestMethod -NoProxy -TimeoutSec 3 -Headers @{ Metadata = 'true' } -Uri 'http://169.254.169.254/metadata/instance/compute?api-version=2021-02-01'
        "$($meta.vmSize) in $($meta.location)"
    }
    catch { 'unknown' }
    # the Azure machine under the runner, which Hyper-V's data exchange with Azure's host writes into the registry
    $parameters = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Virtual Machine\Guest\Parameters' -ErrorAction SilentlyContinue
    $physical = if ($parameters -and $parameters.PSObject.Properties['PhysicalHostNameFullyQualified']) { $parameters.PhysicalHostNameFullyQualified }
        elseif ($parameters -and $parameters.PSObject.Properties['PhysicalHostName']) { $parameters.PhysicalHostName } else { 'unknown' }
    # CPUID leaf 0x40000002, the hypervisor's build, as the hypervisor directly under this Windows reports it: with the Hyper-V role on, that is
    # the runner's own hypervisor, so the leaf tells Azure's only when it is passed through
    $hypervisor = try {
        $id = [System.Runtime.Intrinsics.X86.X86Base]::CpuId(0x40000002, 0)
        "build $($id.Item1), version $(($id.Item2 -shr 16) -band 0xFFFF).$($id.Item2 -band 0xFFFF), service pack $($id.Item3), branch $(($id.Item4 -shr 24) -band 0xFF), number $($id.Item4 -band 0xFFFFFF)"
    }
    catch { 'unknown' }
    [ordered]@{
        image      = if ($env:ImageVersion) { "$env:ImageOS $env:ImageVersion" } else { 'unknown' }
        host       = $physical
        hypervisor = $hypervisor
        cpu        = "$($cpu.Manufacturer) $($cpu.Name.Trim())"
        cores      = "$($cpu.NumberOfCores) cores, $($cpu.NumberOfLogicalProcessors) logical"
        windows    = "$($system.Caption) $($system.BuildNumber).$ubr"
        vbs        = $vbs
        hvci       = if ($running -contains 2) { 'running' } else { 'not running' }
        scheduler  = $scheduler
        azure      = $size
        run        = if ($env:GITHUB_RUN_ID) { "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID" } else { 'local' }
    }
}
