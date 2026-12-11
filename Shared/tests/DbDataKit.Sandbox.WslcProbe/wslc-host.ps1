# Functions the job's wslc checks dot-source: a command run with a time limit, and what the host's virtual machines hold.
#
# A wslc session's virtual machine sometimes does not stop on the hosted runner: its worker process (vmwp.exe) exits while Windows still holds
# the machine and its disks, and every call that waits on it (Terminate, a wslc command, WSLService stopping) waits for good. A command run
# through Invoke-Bounded is ended at its limit, and what the host holds at that moment is printed, so the step fails naming the command
# instead of holding the job until its limit.

# One argument quoted for a Windows command line, the way CommandLineToArgvW reads it back.
function ConvertTo-Argument([string] $argument) {
    if ($argument -and $argument -notmatch '[\s"]') { return $argument }
    return '"' + (($argument -replace '(\\*)"', '$1$1\"') -replace '(\\+)$', '$1$1') + '"'
}

# Prints the host's free memory and commit, each virtual machine's memory process (vmmem<session>), the virtual machine workers and wslc's own
# processes, with those that have exited while Windows still holds them, and the host compute service's list (hcsdiag, itself bounded: it
# waits on the same service as a machine that does not stop). A diagnostic that fails prints why and lets the check go on.
function Show-WslcHost([string] $when) {
    try { Show-WslcHostState $when } catch { Write-Host "--- the host $($when): not read ($($_.Exception.Message))" }
}

function Show-WslcHostState([string] $when) {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    if ($os) {
        $mb = { param($kb) [math]::Round($kb / 1KB) }
        Write-Host "--- the host $($when): $(& $mb $os.FreePhysicalMemory) of $(& $mb $os.TotalVisibleMemorySize) MB of memory free, $(& $mb ($os.TotalVirtualMemorySize - $os.FreeVirtualMemory)) of $(& $mb $os.TotalVirtualMemorySize) MB committed"
    }
    $names = 'vmwp', 'wslc', 'wslcsession', 'wslservice', 'wslrelay'
    $processes = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'vmmem*' -or $names -contains $_.ProcessName })
    if (-not $processes.Count) { Write-Host '  no virtual machine or wslc process is running' }
    foreach ($p in $processes) {
        $exited = try { if ($p.HasExited) { ', has exited but Windows still holds it' } else { '' } } catch { '' }
        Write-Host "  $($p.ProcessName) ($($p.Id)): working set $([math]::Round($p.WorkingSet64 / 1MB)) MB, private $([math]::Round($p.PrivateMemorySize64 / 1MB)) MB$exited"
    }
    $hcsdiag = Join-Path $env:SystemRoot 'System32\hcsdiag.exe'
    if (Test-Path $hcsdiag) {
        try { [void](Invoke-Bounded 'hcsdiag list' $hcsdiag @('list') 20 -NoState) } catch { Write-Host "  $($_.Exception.Message)" }
    }
}

# Runs $file with $arguments for at most $seconds and prints its output (standard output, then standard error) when it ends; answers its exit
# code. A run that has not ended in time is printed as far as it got, with what the host holds (Show-WslcHost), then ended with its child
# processes, and the function throws a message naming it.
function Invoke-Bounded([string] $what, [string] $file, [string[]] $arguments, [int] $seconds, [switch] $NoState) {
    $out = [IO.Path]::GetTempFileName()
    $err = [IO.Path]::GetTempFileName()
    $start = @{ FilePath = $file; NoNewWindow = $true; PassThru = $true; RedirectStandardOutput = $out; RedirectStandardError = $err }
    $line = (@($arguments) | ForEach-Object { ConvertTo-Argument $_ }) -join ' '
    if ($line) { $start.ArgumentList = $line }
    $process = Start-Process @start
    $null = $process.Handle  # keeps the handle, so the exit code can be read once it has ended
    $ended = $process.WaitForExit($seconds * 1000)
    if ($ended) { $process.WaitForExit() }
    foreach ($f in $out, $err) { Get-Content $f -ErrorAction SilentlyContinue | Out-Host }
    if ($ended) {
        Remove-Item $out, $err -ErrorAction SilentlyContinue
        return $process.ExitCode
    }
    Write-Host "--- $what did not end within $seconds s; what it wrote is above"
    if (-not $NoState) { Show-WslcHost "when $what did not end" }
    try { $process.Kill($true) } catch { Write-Host "  ending it: $($_.Exception.GetBaseException().Message)" }
    $gone = $process.WaitForExit(15000)
    Remove-Item $out, $err -ErrorAction SilentlyContinue
    throw "$what did not end within $seconds s; it was ended$(if (-not $gone) { ', but its process was still there 15 s later' })"
}
