#Requires -Version 7.4
<#
What the checks on Hyper-V (check-vm.ps1, check-windows-host.ps1) share about the keeper's VM: the ids of the images it loads, its serial console
copied to a file, and the hang of Hyper-V on the CI runners after a guest shut down.

Hyper-V on the CI runners, which are themselves VMs, did not finish turning a VM off once its guest had shut down after Hyper-V sockets had been
opened to it: the VM stayed in a state between running and off for many minutes, refused to be turned off (32775, a state that does not allow it),
and Get-VM stopped answering. Ending the VM's worker process did not turn it off either. The keeper's channel runs over TCP under Hyper-V for that
reason, and the checks fail when the hang comes back. A check knows that hang by all of its signs, and only by them: the guest's journal on the serial
console reached the end of its shutdown since the stop began, and Hyper-V then refused the turn-off with 32775 or does not say the VM is off.
docs/ci-lessons.md has the details.
#>
Set-StrictMode -Version Latest

# The guest reached the end of its shutdown when the console shows one of these: every service stopped and systemd took down the base targets, or
# its last line before the kernel powers off. The console carries the journal, and the journal stops a little before the end, so its last line
# that arrives is one of these and not always the very last.
$script:ShutdownEnd = @('Stopped target sysinit.target', 'Reached target shutdown.target', 'Reached target final.target', 'Shutting down.')

# Whether Hyper-V says the VM with the id $VmId is off; a query Hyper-V does not answer within 20 s counts as not off
function Test-VmOff([string]$VmId) {
    $query = Start-ThreadJob -ArgumentList $VmId -ScriptBlock {
        param($id)
        (Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "Name = '$id'").EnabledState
    }
    if (-not (Wait-Job $query -Timeout 20)) { Remove-Job $query -Force; return $false }
    $state = Receive-Job $query
    Remove-Job $query -Force
    return ($state -eq 3)
}

# The length of the copy of the serial console, where a stop begins reading it
function Get-ConsoleLength([string]$Log) { if (Test-Path $Log) { (Get-Item $Log).Length } else { 0 } }

# Whether the guest reached the end of its shutdown since the copy of its console had $From bytes
function Test-GuestShutDownSince([string]$Log, [long]$From) {
    if (-not (Test-Path $Log)) { return $false }
    $stream = [IO.File]::Open($Log, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite)
    try {
        $null = $stream.Seek($From, [IO.SeekOrigin]::Begin)
        $text = [IO.StreamReader]::new($stream).ReadToEnd()
    }
    finally { $stream.Dispose() }
    foreach ($line in $script:ShutdownEnd) { if ($text.Contains($line)) { return $true } }
    return $false
}

# Whether a stop that began when the console had $From bytes, and whose command said $Said, ended in the runners' hang
function Test-HyperVHang([string]$VmId, [string]$Log, [long]$From, [string]$Said) {
    if (-not $VmId) { return $false }
    if (-not (Test-GuestShutDownSince $Log $From)) { return $false }
    return ($Said -match 'RequestStateChange returned 32775') -or (-not (Test-VmOff $VmId))
}

# The serial console is a named pipe Hyper-V serves while the VM runs; a job copies it to $Log, connecting again after each restart of the VM.
# The job copies the pipe with an asynchronous read that $Stop cancels: a synchronous read of a pipe cannot be interrupted, and kept the job, and
# the job's step, open after the check ended.
function Start-ConsoleCopy([string]$Pipe, [string]$Log, [Threading.CancellationToken]$Stop) {
    Start-ThreadJob -ArgumentList $Pipe, $Log, $Stop -ScriptBlock {
        param($pipe, $log, $stop)
        $name = $pipe -replace '^\\\\\.\\pipe\\', ''
        while (-not $stop.IsCancellationRequested) {
            try {
                $client = [IO.Pipes.NamedPipeClientStream]::new('.', $name, [IO.Pipes.PipeDirection]::In, [IO.Pipes.PipeOptions]::Asynchronous)
                try {
                    $client.ConnectAsync(2000, $stop).GetAwaiter().GetResult()
                    # unbuffered: a VM that Hyper-V leaves between running and off keeps its pipe open, and the guest's last lines, the signs of
                    # its shutdown, would wait in the file's buffer
                    $file = [IO.FileStream]::new($log, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite, 1)
                    try { $client.CopyToAsync($file, 4096, $stop).GetAwaiter().GetResult() } finally { $file.Dispose() }
                }
                finally { $client.Dispose() }
            }
            catch { if (-not $stop.IsCancellationRequested) { Start-Sleep -Milliseconds 500 } }
        }
    }
}

# Hyper-V's own logs of the VM's worker and of the management service, which answer while the service is stuck on the VM
function Write-HyperVEvents {
    foreach ($log in 'Microsoft-Windows-Hyper-V-Worker-Admin', 'Microsoft-Windows-Hyper-V-VMMS-Admin', 'Microsoft-Windows-Hyper-V-Compute-Admin') {
        Write-Host "--- $log"
        Get-WinEvent -LogName $log -MaxEvents 40 -ErrorAction SilentlyContinue | Sort-Object TimeCreated |
            ForEach-Object { Write-Host "$($_.TimeCreated.ToString('HH:mm:ss')) $($_.Id) $($_.LevelDisplayName): $($_.Message -replace '\s+', ' ')" }
    }
}

# The id the guest's Docker gives the image $Name when it loads the archive whose OCI index.json is $Index: Fedora CoreOS's Docker keeps its images
# in containerd's store, which names an image by the digest of the manifest or index the archive's index.json names for its tag
function Get-ArchiveImageId($Index, [string]$Name) {
    if (-not ($Name.Split('/')[-1].Contains(':'))) { $Name += ':latest' }
    $first = $Name.Split('/')[0]
    $full = if ($Name.Contains('/') -and ($first.Contains('.') -or $first.Contains(':'))) { $Name } elseif ($Name.Contains('/')) { "docker.io/$Name" } else { "docker.io/library/$Name" }
    $found = @($Index.manifests | Where-Object { $_.PSObject.Properties['annotations'] -and $_.annotations.'io.containerd.image.name' -eq $full })
    if ($found.Count -ne 1) { throw "the archive's index.json names $full $($found.Count) times, not once" }
    $found[0].digest
}

Export-ModuleMember -Function Get-ArchiveImageId, Test-VmOff, Get-ConsoleLength, Test-GuestShutDownSince, Test-HyperVHang, Start-ConsoleCopy, Write-HyperVEvents
