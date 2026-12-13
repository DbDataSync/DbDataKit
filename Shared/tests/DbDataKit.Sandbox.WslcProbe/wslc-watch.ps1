# Watches the wslc job from outside the runner's process tree, so a job whose runner stops ending a step still leaves what it was doing.
#
#   -Mode start   registers this script as the scheduled task WslcWatch under SYSTEM and starts it (the job's account is an administrator)
#   -Mode run     what the task runs: every $Interval seconds a snapshot of the runner's worker and every process below it (each with its threads'
#                 states and wait reasons), the processes of wslc and the host's virtual machines, the services and hcsdiag; the runner's own
#                 diagnostic folder (_diag: the worker's log and the pages of the running step's log) copied as it grows; every $UploadEvery
#                 seconds the folder $Out uploaded as the artifact wslc-watch-<attempt>-<n> through the artifact service
#   -Mode stop    asks the task to upload once more and end, and waits for it
#
# The runtime token comes from the action .github/actions/wslc-watch (only a node action is given it). The token's file is never uploaded.
param(
    [ValidateSet('start', 'run', 'stop')] [string] $Mode = 'run',
    [string] $Out = 'C:\wslc-watch',
    [string] $TokenFile = 'C:\wslc-watch-token\runtime.json',
    [int] $Interval = 10,
    [int] $UploadEvery = 30,
    [int] $Minutes = 75
)
$ErrorActionPreference = 'Continue'
$stopFile = Join-Path $Out 'stop'
$doneFile = Join-Path $Out 'done'
$taskName = 'WslcWatch'

if ($Mode -eq 'start') {
    New-Item -ItemType Directory -Force $Out | Out-Null
    $pwsh = (Get-Command pwsh).Source
    $arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Mode run -Out `"$Out`" -TokenFile `"$TokenFile`" -Interval $Interval -UploadEvery $UploadEvery -Minutes $Minutes"
    $action = New-ScheduledTaskAction -Execute $pwsh -Argument $arguments
    $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes ($Minutes + 10)) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew
    Register-ScheduledTask -TaskName $taskName -Action $action -Principal $principal -Settings $settings -Force | Out-Null
    Start-ScheduledTask -TaskName $taskName
    Start-Sleep -Seconds 5
    $info = Get-ScheduledTaskInfo -TaskName $taskName
    "the watcher $taskName is $((Get-ScheduledTask -TaskName $taskName).State) (last result $($info.LastTaskResult)); it writes to $Out"
    exit 0
}

if ($Mode -eq 'stop') {
    New-Item -ItemType File -Force $stopFile | Out-Null
    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline -and -not (Test-Path $doneFile)) { Start-Sleep -Seconds 2 }
    if (Test-Path $doneFile) { Get-Content $doneFile } else { "the watcher did not end within 90 s" }
    Get-Content (Join-Path $Out 'watch.log') -Tail 40 -ErrorAction SilentlyContinue
    Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction SilentlyContinue
    exit 0
}

# ---- run
New-Item -ItemType Directory -Force $Out, (Join-Path $Out 'diag') | Out-Null
$log = Join-Path $Out 'watch.log'
$started = Get-Date
$hostScript = Join-Path $PSScriptRoot 'wslc-host.ps1'

function Write-Log([string] $text) { Add-Content -Path $log -Value $text -Encoding utf8 }

# Runs $code in a runspace of its own for at most $seconds and answers what it wrote (output, errors, Write-Host). A runspace that does not end
# (a call that waits on a virtual machine that does not stop) is left, and the watcher goes on.
function Invoke-Limited([string] $what, [string] $code, [int] $seconds) {
    $ps = [powershell]::Create()
    [void] $ps.AddScript($code)
    $handle = $ps.BeginInvoke()
    if (-not $handle.AsyncWaitHandle.WaitOne($seconds * 1000)) {
        [void] $ps.BeginStop($null, $null)
        return "$what did not end within $seconds s"
    }
    try {
        $result = $ps.EndInvoke($handle) | Out-String -Width 400
        $info = ($ps.Streams.Information | ForEach-Object { "$($_.MessageData)" }) -join "`n"
        $errors = ($ps.Streams.Error | ForEach-Object { "error: $_" }) -join "`n"
        return (@($info, $result, $errors) | Where-Object { $_ }) -join "`n"
    }
    catch { return "$what failed: $($_.Exception.Message)" }
    finally { $ps.Dispose() }
}

$snapshotCode = @'
$ErrorActionPreference = 'Continue'
function Threads([int] $id) {
    try {
        $p = Get-Process -Id $id -ErrorAction Stop
        $states = $p.Threads | ForEach-Object { if ("$($_.ThreadState)" -eq 'Wait') { "Wait/$($_.WaitReason)" } else { "$($_.ThreadState)" } }
        $exited = try { if ($p.HasExited) { ' HAS EXITED' } else { '' } } catch { '' }
        "threads " + (($states | Group-Object | Sort-Object Count -Descending | ForEach-Object { "$($_.Name) x$($_.Count)" }) -join ', ') + ", handles $($p.HandleCount), cpu $([math]::Round($p.TotalProcessorTime.TotalSeconds, 1)) s, ws $([math]::Round($p.WorkingSet64 / 1MB)) MB$exited"
    } catch { "not readable: $($_.Exception.Message)" }
}
$all = @(Get-CimInstance Win32_Process -OperationTimeoutSec 20)
$byParent = @{}
foreach ($p in $all) { $k = [int] $p.ParentProcessId; if (-not $byParent.ContainsKey($k)) { $byParent[$k] = [Collections.Generic.List[object]]::new() }; $byParent[$k].Add($p) }
$seen = [Collections.Generic.HashSet[int]]::new()
function Show-Tree($p, [int] $depth) {
    if (-not $seen.Add([int] $p.ProcessId)) { return }
    $line = if ($p.CommandLine) { $p.CommandLine } else { $p.ExecutablePath }
    if ($line -and $line.Length -gt 260) { $line = $line.Substring(0, 260) + '...' }
    "$('  ' * $depth)$($p.Name) ($($p.ProcessId), started $(if ($p.CreationDate) { $p.CreationDate.ToString('HH:mm:ss') })) $line"
    "$('  ' * $depth)    $(Threads $p.ProcessId)"
    foreach ($c in @($byParent[[int] $p.ProcessId])) { if ($c) { Show-Tree $c ($depth + 1) } }
}
"== the runner's worker and the processes below it"
$workers = @($all | Where-Object { $_.Name -in 'Runner.Worker.exe', 'Runner.Listener.exe' })
if (-not $workers.Count) { "  no Runner.Worker or Runner.Listener process" }
foreach ($w in $workers) { Show-Tree $w 1 }
"== wslc, the virtual machines, the sandbox and test processes elsewhere"
$pattern = '^(wsl|vmwp|vmmem|vmcompute|hcsdiag|dbdatakit|wslc|testhost|dotnet|DbDataKit|spike|pwsh|powershell)'
foreach ($p in $all | Where-Object { $_.Name -match $pattern -and -not $seen.Contains([int] $_.ProcessId) }) {
    $parentAlive = [bool] ($all | Where-Object ProcessId -eq $p.ParentProcessId)
    "  $($p.Name) ($($p.ProcessId), parent $($p.ParentProcessId)$(if (-not $parentAlive) { ' gone' }), started $(if ($p.CreationDate) { $p.CreationDate.ToString('HH:mm:ss') })) $(if ($p.CommandLine) { $p.CommandLine.Substring(0, [math]::Min(200, $p.CommandLine.Length)) })"
    "      $(Threads $p.ProcessId)"
}
"== services"
Get-Service -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'wsl|vmcompute|hns|DbDataSandbox|WslcProbe|spike' } | ForEach-Object { "  $($_.Name): $($_.Status)" }
'@

$hostCode = ". '$hostScript'; Show-WslcHost 'now'"

# Copies the runner's diagnostic folder (the worker's log, the pages of the step logs) as it grows; files the runner holds open are read shared.
$diagSizes = @{}
function Copy-Diag {
    $worker = Get-CimInstance Win32_Process -Filter "Name='Runner.Worker.exe' OR Name='Runner.Listener.exe'" -OperationTimeoutSec 20 -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $worker -or -not $worker.ExecutablePath) { return 'no runner process to find _diag from' }
    $root = Split-Path (Split-Path $worker.ExecutablePath)
    $diag = Join-Path $root '_diag'
    if (-not (Test-Path $diag)) { return "no _diag folder at $diag" }
    $copied = 0
    foreach ($file in Get-ChildItem $diag -Recurse -File -ErrorAction SilentlyContinue) {
        if ($diagSizes[$file.FullName] -eq $file.Length) { continue }
        $target = Join-Path (Join-Path $Out 'diag') $file.FullName.Substring($diag.Length).TrimStart('\')
        New-Item -ItemType Directory -Force (Split-Path $target) | Out-Null
        try {
            $in = [IO.File]::Open($file.FullName, 'Open', 'Read', [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
            try { $outStream = [IO.File]::Create($target); try { $in.CopyTo($outStream) } finally { $outStream.Dispose() } } finally { $in.Dispose() }
            $diagSizes[$file.FullName] = $file.Length
            $copied++
        } catch { Write-Log "  copying $($file.FullName): $($_.Exception.Message)" }
    }
    return "copied $copied changed files from $diag"
}

$eventsCode = @"
`$since = [datetime]::Parse('$($started.ToString('o'))')
foreach (`$name in 'System', 'Application', 'Microsoft-Windows-Hyper-V-Compute-Admin', 'Microsoft-Windows-Hyper-V-Compute-Operational', 'Microsoft-Windows-Hyper-V-Worker-Admin', 'Microsoft-Windows-Host-Network-Service-Admin') {
    "== `$name"
    Get-WinEvent -FilterHashtable @{ LogName = `$name; StartTime = `$since } -ErrorAction SilentlyContinue | Where-Object { `$_.Level -le 3 -or `$name -notin 'System', 'Application' } |
        Select-Object -First 200 | ForEach-Object { "`$(`$_.TimeCreated.ToString('HH:mm:ss')) `$(`$_.ProviderName) `$(`$_.Id) L`$(`$_.Level) `$((`$_.Message -replace '\s+', ' ').Substring(0, [math]::Min(400, (`$_.Message -replace '\s+', ' ').Length)))" }
}
"@

$uploads = 0
# Uploads the folder $Out (not the token) as one artifact through the artifact service's API (the one actions/upload-artifact calls).
function Send-Folder {
    $script:uploads++
    $runtime = Get-Content $TokenFile -Raw | ConvertFrom-Json
    $name = "wslc-watch-$($runtime.attempt)-$('{0:d2}' -f $script:uploads)"
    $events = Invoke-Limited 'reading the event logs' $eventsCode 40
    Set-Content (Join-Path $Out 'events.txt') $events -Encoding utf8
    $zip = Join-Path $env:TEMP "$name.zip"
    $stage = Join-Path $env:TEMP "wslc-watch-stage"
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
    Copy-Item $Out $stage -Recurse -Force
    Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
    $payload = $runtime.token.Split('.')[1].Replace('-', '+').Replace('_', '/')
    $payload += '=' * ((4 - $payload.Length % 4) % 4)
    $claims = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($payload)) | ConvertFrom-Json
    $scope = (($claims.scp -split ' ') | Where-Object { $_ -like 'Actions.Results:*' } | Select-Object -First 1).Split(':')
    $ids = @{ workflowRunBackendId = $scope[1]; workflowJobRunBackendId = $scope[2]; name = $name }
    if (-not $runtime.resultsUrl) { throw "the runtime file names no results service (ACTIONS_RESULTS_URL)" }
    $base = ([Uri] $runtime.resultsUrl).GetLeftPart('Authority') + '/twirp/github.actions.results.api.v1.ArtifactService/'
    $headers = @{ Authorization = "Bearer $($runtime.token)" }
    $create = $ids + @{ version = 4; expiresAt = (Get-Date).ToUniversalTime().AddDays(5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") }
    $answer = Invoke-RestMethod -Method Post -Uri ($base + 'CreateArtifact') -Headers $headers -ContentType 'application/json' -Body ($create | ConvertTo-Json) -TimeoutSec 60
    # the service answers in the proto's field names or in their JSON names
    $uploadUrl = if ($answer.signedUploadUrl) { $answer.signedUploadUrl } else { $answer.signed_upload_url }
    if (-not $uploadUrl) { throw "CreateArtifact at $base gave no upload address: $($answer | ConvertTo-Json -Compress)" }
    Invoke-RestMethod -Method Put -Uri $uploadUrl -Headers @{ 'x-ms-blob-type' = 'BlockBlob' } -ContentType 'application/zip' -InFile $zip -TimeoutSec 120 | Out-Null
    $size = (Get-Item $zip).Length
    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    $final = $ids + @{ size = "$size"; hash = "sha256:$hash" }
    $done = Invoke-RestMethod -Method Post -Uri ($base + 'FinalizeArtifact') -Headers $headers -ContentType 'application/json' -Body ($final | ConvertTo-Json) -TimeoutSec 60
    Remove-Item $zip, $stage -Recurse -Force -ErrorAction SilentlyContinue
    return "uploaded $name ($size bytes, artifact $(if ($done.artifactId) { $done.artifactId } else { $done.artifact_id }))"
}

Write-Log "the watcher started at $($started.ToString('o')) as $([Security.Principal.WindowsIdentity]::GetCurrent().Name)"
$lastUpload = Get-Date
$deadline = $started.AddMinutes($Minutes)

# A pulse every two seconds in a file of its own: a machine that stops and resumes leaves a gap in it.
$pulse = [powershell]::Create()
[void] $pulse.AddScript("while (`$true) { Add-Content -Path '$(Join-Path $Out 'pulse.log')' -Value ([DateTime]::UtcNow.ToString('HH:mm:ss.f')); Start-Sleep -Seconds 2 }")
[void] $pulse.BeginInvoke()

# A heartbeat that needs no disk: a write to C: and to D: every few seconds, each on a thread of its own and timed, and every 5 s a line in
# memory with how long each took (or how long it has been blocked) and how long ago the main loop ticked. The lines are uploaded from memory
# as the artifact wslc-beat-<attempt>-<n> as soon as a write is blocked for 5 s or the main loop has not ticked for 40 s (then at most every
# 20 s), and every 5 minutes otherwise. So a disk that stops answering shows which disk, while a machine that stops shows nothing more.
$shared = [hashtable]::Synchronized(@{ LastTick = [DateTime]::UtcNow; Runtime = (Get-Content $TokenFile -Raw | ConvertFrom-Json) })
function Start-Thread([string] $code) {
    $space = [runspacefactory]::CreateRunspace()
    $space.Open()
    $space.SessionStateProxy.SetVariable('shared', $shared)
    $ps = [powershell]::Create()
    $ps.Runspace = $space
    [void] $ps.AddScript($code)
    [void] $ps.BeginInvoke()
}
foreach ($drive in 'C', 'D') {
    if (-not (Test-Path "${drive}:\")) { continue }
    $folder = "${drive}:\wslc-watch-beat"
    New-Item -ItemType Directory -Force $folder | Out-Null
    Start-Thread @"
`$bytes = [byte[]]::new(4096)
while (`$true) {
    `$shared['${drive}start'] = [DateTime]::UtcNow; `$shared['${drive}end'] = `$null
    try { `$f = [IO.FileStream]::new('$folder\beat.bin', 'Create', 'Write', 'None', 4096, [IO.FileOptions]::WriteThrough); try { `$f.Write(`$bytes, 0, `$bytes.Length); `$f.Flush(`$true) } finally { `$f.Dispose() } }
    catch { `$shared['${drive}error'] = `$_.Exception.Message }
    `$shared['${drive}end'] = [DateTime]::UtcNow
    Start-Sleep -Seconds 2
}
"@
}
Start-Thread @'
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.IO.Compression
$lines = [Collections.Generic.List[string]]::new()
$sent = 0
$runtime = $shared.Runtime
$payload = $runtime.token.Split('.')[1].Replace('-', '+').Replace('_', '/')
$payload += '=' * ((4 - $payload.Length % 4) % 4)
$claims = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($payload)) | ConvertFrom-Json
$scope = (($claims.scp -split ' ') | Where-Object { $_ -like 'Actions.Results:*' } | Select-Object -First 1).Split(':')
$base = ([Uri] $runtime.resultsUrl).GetLeftPart('Authority') + '/twirp/github.actions.results.api.v1.ArtifactService/'
$headers = @{ Authorization = "Bearer $($runtime.token)" }
function Send-Beat([string] $why) {
    $script:sent++
    $name = "wslc-beat-$($runtime.attempt)-$('{0:d3}' -f $script:sent)"
    $ms = [IO.MemoryStream]::new()
    $zip = [IO.Compression.ZipArchive]::new($ms, [IO.Compression.ZipArchiveMode]::Create, $true)
    $w = [IO.StreamWriter]::new($zip.CreateEntry('beat.log').Open())
    $w.WriteLine("sent at $([DateTime]::UtcNow.ToString('HH:mm:ss')) because: $why")
    foreach ($l in $lines) { $w.WriteLine($l) }
    $w.Dispose(); $zip.Dispose()
    $bytes = $ms.ToArray()
    $ids = @{ workflowRunBackendId = $scope[1]; workflowJobRunBackendId = $scope[2]; name = $name }
    $create = $ids + @{ version = 4; expiresAt = [DateTime]::UtcNow.AddDays(5).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") }
    $answer = Invoke-RestMethod -Method Post -Uri ($base + 'CreateArtifact') -Headers $headers -ContentType 'application/json' -Body ($create | ConvertTo-Json) -TimeoutSec 30
    $url = if ($answer.signedUploadUrl) { $answer.signedUploadUrl } else { $answer.signed_upload_url }
    Invoke-RestMethod -Method Put -Uri $url -Headers @{ 'x-ms-blob-type' = 'BlockBlob' } -ContentType 'application/zip' -Body $bytes -TimeoutSec 30 | Out-Null
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    $final = $ids + @{ size = "$($bytes.Length)"; hash = "sha256:$hash" }
    Invoke-RestMethod -Method Post -Uri ($base + 'FinalizeArtifact') -Headers $headers -ContentType 'application/json' -Body ($final | ConvertTo-Json) -TimeoutSec 30 | Out-Null
}
$lastSend = [DateTime]::MinValue
$why = 'the first beat'
while ($true) {
    $now = [DateTime]::UtcNow
    $alarm = @()
    $parts = foreach ($d in 'C', 'D') {
        $s = $shared["${d}start"]; $e = $shared["${d}end"]
        if (-not $s) { "${d}: -" }
        elseif ($e) { "${d}: $([math]::Round(($e - $s).TotalMilliseconds)) ms$(if ($shared["${d}error"]) { " ($($shared["${d}error"]))" })" }
        else { $b = [math]::Round(($now - $s).TotalSeconds); "${d}: BLOCKED $b s"; if ($b -ge 5) { $alarm += "${d}: blocked $b s" } }
    }
    $tickAge = [math]::Round(($now - $shared.LastTick).TotalSeconds)
    if ($tickAge -ge 40) { $alarm += "the main loop has not ticked for $tickAge s" }
    $vm = (Get-Process vmmem*, vmwp -ErrorAction SilentlyContinue | ForEach-Object { "$($_.ProcessName)=$([math]::Round($_.WorkingSet64 / 1MB))MB" }) -join ' '
    $lines.Add("$($now.ToString('HH:mm:ss')) $($parts -join ', '); main tick $tickAge s ago; $vm")
    while ($lines.Count -gt 600) { $lines.RemoveAt(0) }
    if ($alarm.Count) { $why = $alarm -join '; ' }
    $wait = if ($alarm.Count) { 20 } else { 300 }
    if (($now - $lastSend).TotalSeconds -ge $wait) {
        try { Send-Beat $why; $lines.Add("$($now.ToString('HH:mm:ss')) sent ($why)") } catch { $lines.Add("$($now.ToString('HH:mm:ss')) send failed: $($_.Exception.Message)") }
        $lastSend = $now
        $why = 'every 5 minutes'
    }
    Start-Sleep -Seconds 5
}
'@

# What the network and the processors do: the results service's name resolved and a connection to it (3 s each), and the processors' load.
$runtimeHost = try { ([Uri] (Get-Content $TokenFile -Raw | ConvertFrom-Json).resultsUrl).Host } catch { 'results-receiver.actions.githubusercontent.com' }
$networkCode = @"
`$w = [Diagnostics.Stopwatch]::StartNew()
try { `$a = [Net.Dns]::GetHostAddresses('$runtimeHost'); "dns `$(`$a[0]) in `$(`$w.ElapsedMilliseconds) ms" } catch { "dns failed in `$(`$w.ElapsedMilliseconds) ms: `$(`$_.Exception.Message)" }
`$c = [Net.Sockets.TcpClient]::new(); `$w.Restart()
try { if (`$c.ConnectAsync('$runtimeHost', 443).Wait(3000)) { "tcp 443 in `$(`$w.ElapsedMilliseconds) ms" } else { "tcp 443 did not connect within 3 s" } } catch { "tcp 443 failed: `$(`$_.Exception.GetBaseException().Message)" } finally { `$c.Dispose() }
`$cpu = Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -OperationTimeoutSec 10 | ForEach-Object { "`$(`$_.Name)=`$(`$_.PercentProcessorTime)%" }
"processors: `$(`$cpu -join ' ')"
Get-NetAdapter -ErrorAction SilentlyContinue | ForEach-Object { "adapter `$(`$_.Name): `$(`$_.Status) `$(`$_.LinkSpeed)" }
"@

# When uploads keep failing, frees the machine one step at a time and says which step brought the upload back.
$remedies = @(
    @{ What = 'wsl --shutdown (every WSL and wslc virtual machine)'; Code = { & wsl.exe --shutdown 2>&1 | Out-String } },
    @{ What = 'ending wslc, wslcsession, wslrelay and wslservice'; Code = { Get-Process wslc, wslcsession, wslrelay, wslservice -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru -ErrorAction SilentlyContinue | ForEach-Object { "ended $($_.ProcessName) $($_.Id)" } } },
    @{ What = 'ending every vmmem and vmwp'; Code = { Get-Process vmwp, vmmem* -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru -ErrorAction SilentlyContinue | ForEach-Object { "ended $($_.ProcessName) $($_.Id)" } } },
    @{ What = 'restarting the network adapters'; Code = { Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Restart-NetAdapter -PassThru -ErrorAction SilentlyContinue | ForEach-Object { "restarted $($_.Name)" } } }
)
$failedUploads = 0
$remedy = 0
$lastTick = $null
while ((Get-Date) -lt $deadline -and -not (Test-Path $stopFile)) {
    $tick = Get-Date
    $shared.LastTick = [DateTime]::UtcNow
    $gap =if ($lastTick -and ($tick - $lastTick).TotalSeconds -gt 3 * $Interval) { " GAP: $([math]::Round(($tick - $lastTick).TotalSeconds)) s since the last tick" } else { '' }
    $lastTick = $tick
    Write-Log "`n======== $($tick.ToString('HH:mm:ss')) ($([math]::Round(($tick - $started).TotalMinutes, 1)) min)$gap"
    Write-Log (Invoke-Limited 'the network check' $networkCode 20)
    Write-Log (Invoke-Limited 'the snapshot' $snapshotCode 45)
    Write-Log (Invoke-Limited 'the host' $hostCode 45)
    try { Write-Log (Copy-Diag) } catch { Write-Log "copying _diag: $($_.Exception.Message)" }
    if (((Get-Date) - $lastUpload).TotalSeconds -ge $UploadEvery) {
        try { Write-Log (Send-Folder); if ($failedUploads -ge 3) { Write-Log "UPLOADS CAME BACK after $failedUploads failures; the last step taken: $(if ($remedy) { $remedies[$remedy - 1].What } else { 'none' })" }; $failedUploads = 0 }
        catch {
            $failedUploads++
            Write-Log "the upload failed ($failedUploads in a row): $($_.Exception.Message)"
            if ($failedUploads -ge 3 -and $failedUploads % 2 -eq 1 -and $remedy -lt $remedies.Count) {
                $r = $remedies[$remedy++]
                Write-Log "REMEDY $($remedy): $($r.What)"
                Write-Log (Invoke-Limited $r.What $r.Code.ToString() 60)
            }
        }
        $lastUpload = Get-Date
    }
    $rest = $Interval - ((Get-Date) - $tick).TotalSeconds
    if ($rest -gt 0) { Start-Sleep -Seconds ([int] [math]::Ceiling($rest)) }
}
Write-Log "the watcher ends at $((Get-Date).ToString('o'))$(if (Test-Path $stopFile) { ', asked to stop' })"
try { Copy-Diag | Out-Null } catch { }
$last = try { Send-Folder } catch { "the last upload failed: $($_.Exception.Message)" }
Write-Log $last
Set-Content $doneFile $last
