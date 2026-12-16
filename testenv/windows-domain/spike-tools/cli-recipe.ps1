# A repro with wslc's own command line and no code of the suite's service or front: a container with two published ports in a session made only to
# exist (a persistent session that its creator leaves), traffic from this machine, then `wslc system session terminate` with a time limit.
#   cli-recipe.ps1 -Piece <name of a `dbdatakit-spike client piece`> [-Limit 180]
# Needs the spike's program (for the session's creation and the client) and its image file; stop DbDataKitSpike first, it holds the same ports.
param([string] $Piece = 'grpc-direct', [int] $Limit = 180, [string] $Session = 'cli-repro')
$ErrorActionPreference = 'Continue'
$w = 'C:\Program Files\WSL\wslc.exe'
$exe = 'C:\ProgramData\DbDataKitSpike\program\dbdatakit-spike.exe'
function Run($argline, $limit) {
    $o = 'C:\lab\c-o.txt'; $e = 'C:\lab\c-e.txt'; Remove-Item $o, $e -EA SilentlyContinue
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $p = Start-Process -FilePath $w -ArgumentList $argline -PassThru -NoNewWindow -RedirectStandardOutput $o -RedirectStandardError $e
    if (-not $p.WaitForExit($limit * 1000)) { Stop-Process -Id $p.Id -Force; $r = 'TIMEOUT after ' + $limit + ' s' } else { $r = 'exit ' + $p.ExitCode + ' in ' + $sw.ElapsedMilliseconds + ' ms' }
    $text = ((Get-Content $o, $e -Raw -EA SilentlyContinue) -join ' ') -replace '\s+', ' '
    $r + ': ' + $text.Substring(0, [Math]::Min(250, $text.Length))
}
Stop-Service DbDataKitSpike -Force -EA SilentlyContinue
$h = Start-Process -FilePath $exe -ArgumentList "session-flags create $Session C:\lab\$Session 1 --hold" -PassThru -NoNewWindow -RedirectStandardOutput C:\lab\cr-hold.txt
Start-Sleep 30
Stop-Process -Id $h.Id -Force
'session: ' + (Get-Content C:\lab\cr-hold.txt -Raw).Replace("`r`n", ' ')
'load: ' + (Run "--session $Session load --input C:\ProgramData\DbDataKitSpike\images\spike-images.tar" 300)
'run: ' + (Run "--session $Session run -d --name srv -p 18490:8080 -p 18491:8081 dbdatakit-spike-service-a:1 spike-probe serve --name a --http 8080 --h2c 8081" 120)
Start-Sleep 8
$sw = [Diagnostics.Stopwatch]::StartNew()
if ($Piece -like '*+hold') {
    $name = $Piece.Split('+')[0]
    $null = Start-Process -FilePath $exe -ArgumentList "client piece --name $name --hold 300" -PassThru -WindowStyle Hidden
    Start-Sleep 20
} else { 'piece: ' + ((& $exe client piece --name $Piece 2>&1 | Out-String) -replace '\s+', ' ') }
'piece took ' + [int]$sw.Elapsed.TotalSeconds + ' s'
'connections: ' + ((Get-NetTCPConnection -ErrorAction SilentlyContinue | ? { $_.LocalPort -in 18490, 18491 -or $_.RemotePort -in 18490, 18491 } | Group-Object State | % { $_.Name + '=' + $_.Count }) -join ',')
'stop: ' + (Run "--session $Session stop srv" 60)
'remove: ' + (Run "--session $Session remove srv" 60)
'terminate: ' + (Run "--session $Session system session terminate" $Limit)
'list: ' + (Run 'system session list' 30)
