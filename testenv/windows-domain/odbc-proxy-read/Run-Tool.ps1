# Lab-only: runs the tool with the arguments given as a scheduled task of SYSTEM and prints what it wrote. A command that WinRM starts has no user profile, and the tool
# cannot load its caller's certificate key without one.
#   .\Run-Tool.ps1 ssas srv1 budget
$ErrorActionPreference = 'Stop'
$tool = Join-Path $PSScriptRoot 'harness.exe'
$out = Join-Path $PSScriptRoot 'run.out'
Remove-Item $out -ErrorAction SilentlyContinue
$action = New-ScheduledTaskAction -Execute 'cmd.exe' -Argument "/c `"`"$tool`" $($args -join ' ') > `"$out`" 2>&1`"" -WorkingDirectory $PSScriptRoot
Register-ScheduledTask -TaskName 'proxy-tool' -Action $action -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
Start-ScheduledTask -TaskName 'proxy-tool'
$deadline = (Get-Date).AddSeconds(120)
do { Start-Sleep 2 } while ((Get-ScheduledTask -TaskName 'proxy-tool').State -eq 'Running' -and (Get-Date) -lt $deadline)
Unregister-ScheduledTask -TaskName 'proxy-tool' -Confirm:$false
if (Test-Path $out) { Get-Content $out }
