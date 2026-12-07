<#
.SYNOPSIS
  Installs, upgrades and removes a product's MSI on a real Windows machine and checks what each step left behind. Run by .github/workflows/dist-msi-ci.yml.
#>
param(
  [Parameter(Mandatory)][string]$Msi1,          # the older version
  [Parameter(Mandatory)][string]$Msi2,          # a newer version of the same product (its package also holds UPGRADED.txt)
  [Parameter(Mandatory)][string]$Folder,        # the Program Files folder: the release name (dbdatakit-gateway)
  [Parameter(Mandatory)][string]$DisplayName,   # the Add/Remove Programs name
  [Parameter(Mandatory)][string]$Exe,
  [string]$ServiceName = '',
  [switch]$OnPath,
  [switch]$ServiceRuns,                         # the service starts with no configuration at all
  [string]$LogDir = $env:RUNNER_TEMP,
  # Every wait has a bound of its own, so a hang fails with a line naming what it waited for, long before the job's timeout cancels the job and its
  # log is lost. A passing msiexec call takes under 20 s and a passing service start under 30 s.
  [int]$MsiTimeoutSeconds = 300,
  [int]$ServiceTimeoutSeconds = 120,
  # One phase per run, so the workflow runs each as a step of its own: when the machine stops answering (the runner then never ends the step, and
  # the job's log is lost), the job still shows which step had started. 'all' runs every phase in one go.
  [ValidateSet('all', 'no-service', 'install', 'start', 'upgrade', 'downgrade', 'removal')][string]$Phase = 'all'
)
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:ProgramFiles $Folder
$step = 0
# The same lines go to a file in $LogDir, which the workflow uploads when the step fails or is cancelled: a cancelled job's own log cannot be read.
Start-Transcript -Path (Join-Path $LogDir "$DisplayName-e2e-$Phase.log") -Force | Out-Null
# What the earlier phases measured, for the later ones.
$stateFile = Join-Path $LogDir "$DisplayName-e2e-state.json"
function Runs([string]$name) { $Phase -eq 'all' -or $Phase -eq $name }

function Say([string]$text) { Write-Host ("{0:HH:mm:ss} {1}" -f (Get-Date), $text) }
# What a hang leaves behind: the installer's processes and their command lines (a custom action that waits is a powershell.exe child of msiexec),
# the product's processes, the service's state, the end of the installer's log and the events about the service.
function ShowWhatIsRunning([string]$log) {
  Write-Host '--- the processes of the installer and of the product:'
  Get-CimInstance Win32_Process -Filter "Name='msiexec.exe' OR Name='powershell.exe' OR Name='$Exe'" | ForEach-Object {
    Write-Host ("pid {0}, parent {1}, started {2:HH:mm:ss}: {3}" -f $_.ProcessId, $_.ParentProcessId, $_.CreationDate, $_.CommandLine)
  }
  if ($ServiceName) {
    Write-Host "--- the $ServiceName service:"
    & sc.exe queryex $ServiceName 2>&1 | Write-Host
  }
  if ($log -and (Test-Path $log)) {
    Write-Host "--- the last lines of ${log}:"
    Get-Content $log -Tail 80 | Write-Host
  }
  if ($ServiceName) { EventsAbout }
}
# Runs msiexec and returns its exit code and log; fails, saying what it ran and what was still running, when it has not ended after $MsiTimeoutSeconds.
function RunMsiexec([string]$arguments) {
  $script:step++
  $log = Join-Path $LogDir ("{0}-{1}-step{2}.log" -f $DisplayName, $Phase, $script:step)
  # /l*v! writes each line of the log as it happens, so the log of a call that hangs ends where it hangs.
  $all = "$arguments /qn /norestart /l*v! `"$log`""
  $p = Start-Process msiexec.exe -ArgumentList $all -PassThru
  $null = $p.Handle   # keeps the process handle, without which ExitCode is empty once the process has ended
  if (-not $p.WaitForExit($MsiTimeoutSeconds * 1000)) {
    Say "TIMED OUT: msiexec $arguments has not ended after $MsiTimeoutSeconds s"
    ShowWhatIsRunning $log
    try { $p.Kill() } catch { Write-Host "could not end msiexec (pid $($p.Id)): $($_.Exception.Message)" }
    throw "msiexec $arguments did not end within $MsiTimeoutSeconds s (log: $log)"
  }
  Say "msiexec $arguments exited $($p.ExitCode) after $([int]((Get-Date) - $p.StartTime).TotalSeconds) s"
  return [pscustomobject]@{ Code = $p.ExitCode; Log = $log }
}
function Msi([string]$arguments) {
  $result = RunMsiexec $arguments
  if ($result.Code -notin 0, 3010) {
    Get-Content $result.Log -Tail 120 | Write-Host
    throw "msiexec $arguments exited $($result.Code) (log: $($result.Log))"
  }
}
function Assert([bool]$condition, [string]$message) { if (-not $condition) { throw "FAILED: $message" } else { Say "ok: $message" } }
function MachinePath { [Environment]::GetEnvironmentVariable('Path', 'Machine') }
function PathEntries { (MachinePath) -split ';' | ForEach-Object { $_.TrimEnd('\') } }
function OnMachinePath { (PathEntries) -contains $dir }
function ArpEntries { @(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -eq $DisplayName }) }
function Svc { if ($ServiceName) { Get-Service -Name $ServiceName -ErrorAction SilentlyContinue } }
# A service handle this process keeps open (every Get-Service result holds one) makes a deleted service linger as "marked for deletion"; ask a separate process.
function ServiceExists {
  [GC]::Collect(); [GC]::WaitForPendingFinalizers()
  for ($i = 0; $i -lt 20; $i++) {
    & sc.exe query $ServiceName 2>&1 | Out-Null
    if ($LASTEXITCODE -eq 1060) { return $false }
    Start-Sleep -Seconds 1
  }
  return $true
}
function FileCount { @(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue).Count }
function EventsAbout([int]$minutes = 10) {
  $since = (Get-Date).AddMinutes(-$minutes)
  foreach ($log in 'System', 'Application') {
    Get-WinEvent -FilterHashtable @{ LogName = $log; StartTime = $since } -ErrorAction SilentlyContinue |
      Where-Object { $_.Message -like "*$ServiceName*" -or $_.ProviderName -like "*$ServiceName*" -or $_.ProviderName -in '.NET Runtime', 'Application Error' } |
      Select-Object -First 15 | ForEach-Object { Write-Host ("[{0}] {1} {2} {3}" -f $log, $_.TimeCreated.ToString('HH:mm:ss'), $_.ProviderName, ($_.Message -replace '\s+', ' ')) }
  }
}
# Starts the service and waits for it to be running. Start-Service has no bound: it waits for as long as the service says it is starting. The
# service manager's own start call ends when the program has connected to it, or fails after its limit (30 s); the wait for Running has ours.
function StartServiceBounded {
  $started = Get-Date
  $svc = Get-Service -Name $ServiceName
  try {
    $svc.Start()
    $svc.WaitForStatus('Running', [TimeSpan]::FromSeconds($ServiceTimeoutSeconds))
  } catch {
    $message = $_.Exception.Message
    Say "TIMED OUT or FAILED: the $ServiceName service was not running $([int]((Get-Date) - $started).TotalSeconds) s after its start: $message"
    ShowWhatIsRunning ''
    throw "the $ServiceName service did not start within $ServiceTimeoutSeconds s: $message"
  } finally { $svc.Dispose() }
  Say "the $ServiceName service is running, $([int]((Get-Date) - $started).TotalSeconds) s after its start"
}
# Waits for the service to be running; when it is not, says why (a manual start's error, and the events from the last minutes) before failing.
function AssertRunning([string]$why) {
  try { (Get-Service $ServiceName).WaitForStatus('Running', '00:00:30') } catch { }
  if ((Get-Service $ServiceName).Status -ne 'Running') {
    Write-Host "--- $why : not running, status $((Get-Service $ServiceName).Status). Starting it by hand:"
    try { StartServiceBounded; Write-Host 'started by hand' } catch { Write-Host "the start by hand failed: $($_.Exception.Message)" }
    EventsAbout
  }
  Assert ((Get-Service $ServiceName).Status -eq 'Running') $why
}
# The machine at the end of a phase: memory, the busiest processes and the product's own, so a run whose machine stopped answering in a later
# phase shows how the earlier phases left it.
function ShowMachine {
  $os = Get-CimInstance Win32_OperatingSystem
  Say ("--- the machine: {0:N0} MB of {1:N0} MB memory free" -f ($os.FreePhysicalMemory / 1KB), ($os.TotalVisibleMemorySize / 1KB))
  Get-Process | Sort-Object WorkingSet64 -Descending | Select-Object -First 8 | ForEach-Object {
    Write-Host ("{0} (pid {1}): {2:N0} MB, {3:N0} s of CPU, {4} handles" -f $_.ProcessName, $_.Id, ($_.WorkingSet64 / 1MB), $_.CPU, $_.HandleCount)
  }
  Get-Process -Name ([IO.Path]::GetFileNameWithoutExtension($Exe)) -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host ("{0} (pid {1}): {2:N0} MB, {3:N0} s of CPU, {4} threads" -f $_.ProcessName, $_.Id, ($_.WorkingSet64 / 1MB), $_.CPU, $_.Threads.Count)
  }
}
function ServicePath { (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'").PathName }

if (Runs 'no-service') {
Say "=== INSTALLSERVICE=0 installs the files and no service"
Msi "/i `"$Msi1`" INSTALLSERVICE=0"
Assert (Test-Path (Join-Path $dir $Exe)) "$Exe is in $dir"
if ($ServiceName) { Assert (-not (ServiceExists)) "no service was registered" }
Msi "/x `"$Msi1`""
Assert (-not (Test-Path $dir)) "the folder is gone after removal"
}

if (Runs 'install') {
Say "=== fresh install"
Msi "/i `"$Msi1`""
Assert (Test-Path (Join-Path $dir $Exe)) "$Exe is in $dir"
Assert ((ArpEntries).Count -eq 1) "one Add/Remove Programs entry"
if ($OnPath) { Assert (OnMachinePath) "$dir is on the machine PATH" }
if ($ServiceName) {
  $svc = Svc
  Assert ($null -ne $svc) "the $ServiceName service is registered"
  Assert ($svc.StartType -eq 'Automatic') "it starts automatically"
  Assert ($svc.Status -eq 'Stopped') "it is left stopped so it can be configured first"
  Assert ((ServicePath) -like "*$Exe*") "it runs $Exe"
}
}

if (Runs 'start') {
if ($ServiceName -and $ServiceRuns) {
  Say "=== the service starts with no configuration"
  StartServiceBounded
  AssertRunning "it is running"
}
@{
  WasRunning = [bool]($ServiceName -and ((Svc).Status -eq 'Running'))
  PathBefore = if ($ServiceName) { ServicePath } else { '' }
  FilesBefore = FileCount
} | ConvertTo-Json | Set-Content -Path $stateFile -Encoding utf8
}

if (Runs 'upgrade') {
$before = Get-Content -Raw -Path $stateFile | ConvertFrom-Json
$wasRunning = $before.WasRunning; $pathBefore = $before.PathBefore; $filesBefore = [int]$before.FilesBefore
Say "=== upgrade over the running install"
Msi "/i `"$Msi2`""
Assert (Test-Path (Join-Path $dir 'UPGRADED.txt')) "the newer package's files are in place"
Assert (Test-Path (Join-Path $dir $Exe)) "$Exe is still there (the old version's removal must not take shared files with it)"
Assert ((FileCount) -eq ($filesBefore + 1)) "every file of the package is there, plus the new one ($filesBefore -> $(FileCount))"
Assert ((ArpEntries).Count -eq 1) "still one Add/Remove Programs entry"
if ($OnPath) { Assert (OnMachinePath) "still on the machine PATH" ; Assert (@(PathEntries | Where-Object { $_ -eq $dir }).Count -eq 1) "and only once" }
if ($ServiceName) {
  Assert ($null -ne (Svc)) "the service is still registered"
  Assert ((ServicePath) -eq $pathBefore) "with the same command line (an upgrade keeps the registration)"
  if ($wasRunning) { AssertRunning "it was running before, so it is running again" }
}
}

if (Runs 'downgrade') {
Say "=== a downgrade is refused"
$downgrade = RunMsiexec "/i `"$Msi1`""
Assert ($downgrade.Code -ne 0) "installing the older version over the newer one fails (exit $($downgrade.Code))"
Assert (Test-Path (Join-Path $dir 'UPGRADED.txt')) "and the newer files stay"
}

if (Runs 'removal') {
Say "=== removal"
Msi "/x `"$Msi2`""
Assert (-not (Test-Path $dir)) "the program folder is gone"
Assert ((ArpEntries).Count -eq 0) "no Add/Remove Programs entry"
if ($ServiceName) { Assert (-not (ServiceExists)) "the service is unregistered" }
if ($OnPath) { Assert (-not (OnMachinePath)) "the folder is off the machine PATH" }
Say "All checks passed for $DisplayName."
}
ShowMachine
Stop-Transcript | Out-Null
# sc.exe query exits 1060 for the service this run has just removed; that must not become the step's exit code.
$global:LASTEXITCODE = 0
exit 0
