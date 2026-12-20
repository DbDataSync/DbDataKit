#Requires -Version 7.4
<#
Whether wslc's Session.Terminate returns on this machine, and what frees a session whose Terminate did not (docs/sandbox.md, "When a session does
not end"). Each cycle runs `wslc-probe terminate`: a session of its own name and storage folder starts, does what the variant asks, and is ended
with Terminate, bounded at 60 s (TerminateProbe.cs). When Terminate did not return, the script reads the host compute service's state of the
session's machine (hcsdiag list), asks it to end the machine (hcsdiag kill, bounded), and records whether the machine went and whether the
session's disks were released. It writes one JSON file with the machine (runner-machine.ps1) and every cycle.

  pwsh Shared/tests/DbDataKit.Sandbox.WslcProbe/wslc-terminate.ps1 -Probe <wslc-probe.exe> -Variant <idle|running|stopped-first|guest-poweroff|plan9-nat|shares|shares-bridged|long> `
    -Cycles <n> -Results <file.json>
#>
param(
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][string]$Variant,
    [Parameter(Mandatory)][int]$Cycles,
    [Parameter(Mandatory)][string]$Results
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'wslc-host.ps1')
. (Join-Path $PSScriptRoot '..' '..' '..' 'DbDataHost' 'tests' 'runner-machine.ps1')

$root = Join-Path ($env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()) 'wslc-terminate'
New-Item -ItemType Directory -Force -Path $root, (Split-Path $Results) | Out-Null
$hcsdiag = Join-Path $env:SystemRoot 'System32\hcsdiag.exe'
$record = [ordered]@{ variant = $Variant; machine = (Get-RunnerMachine); cycles = @(); ended = $null; settings = $null }
# wslc's own settings: plan9-nat asks for Plan 9 file shares and NAT networking, which keep WSL's device host (wsldevicehost) from loading
$settingsFile = Join-Path $env:LOCALAPPDATA 'wslc\settings.yaml'
if ($Variant -eq 'plan9-nat') {
    New-Item -ItemType Directory -Force -Path (Split-Path $settingsFile) | Out-Null
    Set-Content -Path $settingsFile -Value @('hostFileShareMode: plan9', 'networkingMode: nat') -Encoding utf8NoBOM
}
$record.settings = if (Test-Path $settingsFile) { (Get-Content $settingsFile) -join '; ' } else { 'none' }
function Save { $record | ConvertTo-Json -Depth 6 | Set-Content -Path $Results -Encoding utf8NoBOM }
Save
Write-Host ($record.machine | ConvertTo-Json)

# A command and what it wrote, ended at its limit; never waits on one that does not end
function Run([string]$file, [string[]]$arguments, [int]$seconds) {
    $out = [IO.Path]::GetTempFileName()
    $process = Start-Process -FilePath $file -ArgumentList ($arguments -join ' ') -NoNewWindow -PassThru -RedirectStandardOutput $out -RedirectStandardError "$out.err"
    $null = $process.Handle
    $ended = $process.WaitForExit($seconds * 1000)
    if (-not $ended) { try { $process.Kill($true) } catch { } }
    # a file a command wrote nothing to reads as no value at all, which a cast to a string does not turn into an empty one
    $text = "$(Get-Content $out -Raw -ErrorAction SilentlyContinue)$(Get-Content "$out.err" -Raw -ErrorAction SilentlyContinue)".Trim()
    [ordered]@{ ended = $ended; code = if ($ended) { $process.ExitCode } else { $null }; text = $text }
}
# the state hcsdiag gives a compute system: the line after its id, or the line that names it
function StateOf([string]$list, [string]$id) {
    $lines = $list -split "`r?`n"
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].Contains($id)) {
            $here = $lines[$i].Trim()
            if ($here -ne $id -or $i + 1 -ge $lines.Count) { return $here }
            return "$here $($lines[$i + 1].Trim())"
        }
    }
    'gone'
}
# whether every disk in the session's storage folder can be opened by this process alone
function DisksReleased([string]$storage) {
    foreach ($disk in Get-ChildItem $storage -Recurse -Filter '*.vhdx' -ErrorAction SilentlyContinue) {
        try { [IO.File]::Open($disk.FullName, 'Open', 'ReadWrite', 'None').Dispose() } catch { return "no: $($disk.Name) is held" }
    }
    'yes'
}

for ($n = 1; $n -le $Cycles; $n++) {
    $began = [Diagnostics.Stopwatch]::StartNew()
    # a cycle takes a minute or two, the long variant's ten; the limit leaves the pull and the bounded Terminate their time on top
    $run = Run $Probe @('terminate', $root, $Variant, "$n") $(if ($Variant -eq 'long') { 900 } else { 420 })
    $file = Join-Path $root "out\terminate-$n.json"
    $cycle = [ordered]@{ number = $n; probeEnded = $run.ended; probeCode = $run.code; seconds = [int]$began.Elapsed.TotalSeconds }
    $seen = if (Test-Path $file) { Get-Content $file -Raw | ConvertFrom-Json } else { $null }
    $cycle.terminate = if ($seen -and $seen.PSObject.Properties['terminate']) { $seen.terminate } elseif ($seen -and $seen.PSObject.Properties['failed']) { "failed: $($seen.failed)" } else { 'not reached' }
    $cycle.terminateMs = if ($seen -and $seen.PSObject.Properties['terminateMs']) { $seen.terminateMs } else { $null }
    $ids = if ($seen -and $seen.PSObject.Properties['computeSystems']) { @($seen.computeSystems) } else { @() }
    $cycle.computeSystems = $ids
    $cycle.deviceHost = if ($seen -and $seen.PSObject.Properties['deviceHost']) { $seen.deviceHost } else { $null }
    if (-not $run.ended) { $cycle.terminate = 'probe did not end' }
    if ($cycle.terminate -in 'hung', 'probe did not end') {
        $list = (Run $hcsdiag @('list') 20).text
        $cycle.stateAtHang = @($ids | ForEach-Object { StateOf $list $_ })
        $cycle.kill = @(foreach ($id in $ids) {
            $kill = Run $hcsdiag @('kill', $id) 60
            "$id`: $(if ($kill.ended) { "exit $($kill.code)" } else { 'did not end within 60 s' }) $($kill.text)"
        })
        Start-Sleep -Seconds 15
        $after = (Run $hcsdiag @('list') 20).text
        $cycle.stateAfterKill = @($ids | ForEach-Object { StateOf $after $_ })
        $cycle.disksReleased = DisksReleased $seen.storage
        $cycle.vmmem = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -like 'vmmem*' } | ForEach-Object { "$($_.ProcessName) $($_.Id)" })
        Show-WslcHost "after the hang of cycle $n"
    }
    Write-Host "cycle $n`: $($cycle.terminate) in $($cycle.terminateMs) ms$(if ($cycle.Contains('kill')) { "; kill: $($cycle.kill -join ' | '); after: $($cycle.stateAfterKill -join ' | '); disks released: $($cycle.disksReleased)" })"
    $record.cycles += $cycle
    Save
}
[Console]::Out.Flush()
[Environment]::Exit(0)
