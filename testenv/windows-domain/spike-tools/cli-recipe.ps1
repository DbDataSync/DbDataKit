# A repro with wslc's own command line and stock software only: python's `http.server` in a stock python image, in wslc's default session (made by the
# command line, which leaves it running), one published port, traffic from curl.exe, then `wslc system session terminate` with a time limit. No
# code of the suite's service, front or host.
#   cli-recipe.ps1 -Count <concurrent downloads; 1 is one request; 0 no request; -1 no container at all> [-Mb 16] [-Limit 180] [-Load: load the image tar in this attempt]
# Needs C:\lab\python.tar (docker save of mirror.gcr.io/library/python:3-alpine); stop DbDataKitSpike first, it holds the same ports.
param([int] $Count = 50, [int] $Mb = 16, [int] $Limit = 180, [switch] $Load, [switch] $Sync, [switch] $ImagesAfter, [int] $Settle = 0)
$ErrorActionPreference = 'Continue'
$w = 'C:\Program Files\WSL\wslc.exe'
function Run($argline, $limit) {
    $o = 'C:\lab\c-o.txt'; $e = 'C:\lab\c-e.txt'; Remove-Item $o, $e -EA SilentlyContinue
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $w -ArgumentList $argline -PassThru -NoNewWindow -RedirectStandardOutput $o -RedirectStandardError $e
    if (-not $p.WaitForExit($limit * 1000)) { Stop-Process -Id $p.Id -Force; $r = 'TIMEOUT after ' + $limit + ' s' } else { $r = 'exit ' + $p.ExitCode + ' in ' + $sw.ElapsedMilliseconds + ' ms' }
    $text = ((Get-Content $o, $e -Raw -EA SilentlyContinue) -join ' ') -replace '\s+', ' '
    $r + ': ' + $text.Substring(0, [Math]::Min(250, $text.Length))
}
Stop-Service DbDataKitSpike -Force -EA SilentlyContinue
# the image stays in the default session's storage across restarts; it is loaded only when it is missing, since a load alone (no container) left the
# session's end hanging in every attempt
$have = (Run 'images' 60)
if ($Load -or $have -notlike '*python*') { 'load: ' + (Run 'load --input C:\lab\python.tar' 300) } else { 'load: not needed' }
if ($Count -ge 0) { 'run: ' + (Run "run -d --name srv -p 18490:8080 mirror.gcr.io/library/python:3-alpine sh -c ""mkdir /w && head -c $($Mb * 1048576) /dev/zero > /w/f && cd /w && exec python -m http.server 8080""" 120) }
Start-Sleep 8
if ($Sync) { 'sync in a container: ' + (Run 'run --rm mirror.gcr.io/library/python:3-alpine sync' 120) }
if ($ImagesAfter) { 'images after the load: ' + (Run 'images' 60) }
if ($Settle -gt 0) { Start-Sleep $Settle; 'settled ' + $Settle + ' s' }
$sw = [Diagnostics.Stopwatch]::StartNew()
if ($Count -ge 1) { 'one request: ' + ((& curl.exe -s -o NUL -w '%{http_code} %{size_download}' http://127.0.0.1:18490/f 2>&1) -join ' ') }
if ($Count -gt 1) {
    $procs = 1..$Count | % { Start-Process curl.exe -ArgumentList '-s', '-o', 'NUL', 'http://127.0.0.1:18490/f' -PassThru -WindowStyle Hidden }
    $null = $procs | % { $_.WaitForExit(120000) }
    'downloads: ' + $Count + ' of ' + $Mb + ' MiB, exit codes ' + (($procs | Group-Object ExitCode | % { "$($_.Name)x$($_.Count)" }) -join ',')
}
'traffic took ' + [int]$sw.Elapsed.TotalSeconds + ' s'
'connections: ' + ((Get-NetTCPConnection -ErrorAction SilentlyContinue | ? { $_.LocalPort -eq 18490 -or $_.RemotePort -eq 18490 } | Group-Object State | % { $_.Name + '=' + $_.Count }) -join ',')
if ($Count -ge 0) { 'stop: ' + (Run 'stop srv' 60); 'remove: ' + (Run 'remove srv' 60) }
'terminate: ' + (Run 'system session terminate' $Limit)
'list: ' + (Run 'system session list' 30)
