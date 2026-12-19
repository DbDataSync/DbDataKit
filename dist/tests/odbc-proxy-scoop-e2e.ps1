<#
.SYNOPSIS
  Installs the ODBC proxy's two programs with Scoop on a real Windows machine and joins each to a console, then updates and uninstalls them.
  A per-user install is refused. A global install registers each program as its own service (DbDataOdbcProxy64, DbDataOdbcProxy32) with the name,
  account, display name and description of the suite's table, the event-log source of its program and the access list of its data folder, gives it
  an inbound firewall rule for the domain and private networks, and starts it; the 32-bit program is a 32-bit executable. The console's
  `setup invite proxy-x64` (and proxy-x32) prints a command; run on this machine it joins the proxy, and the console lists it as ready. An update
  runs the service from the new version's copy, still joined; an uninstall removes the service and its firewall rule and keeps the data folder.
  Run by the job `scoop-windows` of .github/workflows/dbdataodbcproxy-ci.yml, as an elevated user, with the console built from this commit and its
  state in the runner image's PostgreSQL (DBDATAKIT_TEST_POSTGRES).
  -Packages is a folder with the two zips (dbdatakit-proxy-x64-v<version>-win-x64.zip, dbdatakit-proxy-x32-v<version>-win-x86.zip) and SHA256SUMS.
#>
param(
  [Parameter(Mandatory)][string]$Packages,
  [Parameter(Mandatory)][string]$Version,
  [Parameter(Mandatory)][string]$ConsoleExe,
  [string]$StateConnection = $env:DBDATAKIT_TEST_POSTGRES,
  [string]$Work = (Join-Path $env:RUNNER_TEMP 'odbc-proxy-scoop'),
  [int]$Port = 8099,
  [int]$ConsolePort = 7800
)
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$data = Join-Path $env:ProgramData 'DbDataKit'
$env:DBDATAKIT_DATA = $data       # what the machine variable gives a new terminal: the commands run here read the folders the services use
$log = Join-Path $Work 'logs'
$step = 0
New-Item -ItemType Directory -Force $Work, $log | Out-Null
if (-not $StateConnection) { throw 'The console needs a state database: pass -StateConnection or set DBDATAKIT_TEST_POSTGRES (the action windows-postgres does).' }

function Assert([bool]$condition, [string]$message) { if (-not $condition) { throw "FAILED: $message" } else { Write-Host "ok: $message" } }
function Heading([string]$text) { Write-Host "=== $text" }
# A native command (or a Scoop command, whose hooks throw) with its output captured to a file and shown; returns the exit code. Never throws for a non-zero exit.
function Native([string]$name, [scriptblock]$command) {
  $script:step++
  $file = Join-Path $log ("{0:00}-{1}.txt" -f $script:step, $name)
  $old = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  $global:LASTEXITCODE = 0
  try {
    try { & $command *>&1 | Tee-Object -FilePath $file | Out-Host; $code = $LASTEXITCODE }
    catch { $said = ($_ | Out-String); Add-Content -Path $file -Value $said; Write-Host $said; $code = 1 }
  } finally { $ErrorActionPreference = $old }
  if ($null -eq $code) { $code = 0 }
  if (-not (Test-Path -LiteralPath $file)) { New-Item -ItemType File -Path $file | Out-Null }
  return [pscustomobject]@{ Code = $code; File = $file; Text = (Get-Content $file -Raw) }
}
# Scoop exits 0 after some of its refusals (an architecture the manifest lacks, a package that is not installed); they are its ERROR lines
function ScoopDone($result) { return ($result.Code -eq 0 -and $result.Text -notmatch '(?m)^ERROR ') }
function ServiceExists([string]$name) {
  & sc.exe query $name 2>&1 | Out-Null
  return ($LASTEXITCODE -ne 1060)
}
# The two programs as the suite's table has them (SuiteServices.cs, read by dist/suite_services.py)
$table = @((& python -I (Join-Path $repoRoot 'dist\suite_services.py') | Out-String) | ConvertFrom-Json | ForEach-Object { $_ })
$proxies = @(
  foreach ($x in 'x64', 'x32') {
    $entry = $table | Where-Object { $_.program -eq "dbdatakit-proxy-$x" }
    if (-not $entry) { throw "the suite's table has no dbdatakit-proxy-$x" }
    $rid = if ($x -eq 'x64') { 'win-x64' } else { 'win-x86' }
    [pscustomobject]@{ X = $x; Program = $entry.program; Rid = $rid; Name = $entry.windowsName; Account = $entry.account; DisplayName = $entry.displayName; Description = $entry.description; Folder = (Join-Path $data $entry.dataFolder); Join = "proxy-$x"; Machine = $(if ($x -eq 'x64') { 0x8664 } else { 0x14c }) }
  }
)
function ScoopExe($p) { Join-Path $env:ProgramData "scoop\apps\$($p.Program)\current\$($p.Program).exe" }
# the program of the service's command line ("C:\...\x.exe" server run --repo ...), without its arguments
function ServiceBinary($p) {
  $line = ([string](Get-CimInstance Win32_Service -Filter "Name='$($p.Name)'").PathName).Trim()
  if ($line.StartsWith('"')) { return $line.Substring(1, $line.IndexOf('"', 1) - 1) }
  return ($line -split ' ')[0]
}
# the machine type in the executable's PE header: 0x8664 for x64, 0x14c for x86
function MachineOf([string]$exe) {
  $bytes = [IO.File]::ReadAllBytes($exe)
  $pe = [BitConverter]::ToInt32($bytes, 0x3c)
  return [BitConverter]::ToUInt16($bytes, $pe + 4)
}

function AssertInstalled($p, [string]$why, [string]$forVersion) {
  $registered = Get-Service -Name $p.Name -ErrorAction SilentlyContinue
  Assert ($null -ne $registered -and $registered.Name -ceq $p.Name -and $registered.Status -eq 'Running') "$why : the service $($p.Name) is registered and running"
  $qc = Native "sc-qc-$($p.X)" { & sc.exe qc $p.Name }
  $account = [regex]::Match($qc.Text, '(?m)^\s*SERVICE_START_NAME\s*:\s*(.+?)\s*$').Groups[1].Value
  Assert ($account -eq $p.Account) "$why : $($p.Name) runs as $($p.Account) (sc qc says '$account')"
  $display = [regex]::Match($qc.Text, '(?m)^\s*DISPLAY_NAME\s*:\s*(.+?)\s*$').Groups[1].Value
  Assert ($display -ceq $p.DisplayName) "$why : $($p.Name) is listed as $($p.DisplayName)"
  $qd = Native "sc-qdescription-$($p.X)" { & sc.exe qdescription $p.Name 8192 }
  $description = [regex]::Match($qd.Text, '(?m)^\s*DESCRIPTION\s*:\s*(.+?)\s*$').Groups[1].Value
  Assert ($description -ceq $p.Description) "$why : $($p.Name) has the table's description"
  Assert ([Diagnostics.EventLog]::SourceExists($p.Program)) "$why : the event-log source $($p.Program) is registered"
  $binary = ServiceBinary $p
  $copy = Join-Path $data "programs\$($p.Program)\$forVersion"
  Assert ($binary.StartsWith($copy + '\', [StringComparison]::OrdinalIgnoreCase)) "$why : $($p.Name) runs from the copy in $copy (it runs $binary)"
  Assert ((MachineOf $binary) -eq $p.Machine) "$why : $($p.Program).exe is built for $($p.Rid)"
  # the access list as Windows keeps it (icacls in the log for a reader: it writes modify as (M) or (M,DC), so its text is not compared)
  Native "icacls-$($p.X)" { & icacls $p.Folder } | Out-Null
  $rules = @((Get-Acl -LiteralPath $p.Folder).Access | Where-Object { $_.AccessControlType -eq 'Allow' })
  $modify = [Security.AccessControl.FileSystemRights]::Modify
  $inherits = [Security.AccessControl.InheritanceFlags]'ContainerInherit, ObjectInherit'
  $mine = @($rules | Where-Object { $_.IdentityReference.Value -eq $p.Account -and ($_.FileSystemRights -band $modify) -eq $modify -and ($_.InheritanceFlags -band $inherits) -eq $inherits })
  Assert ($mine.Count -gt 0) "$why : $($p.Account) may change its data folder $($p.Folder) and everything in it"
  Assert (@($rules | Where-Object { $_.IdentityReference.Value -eq 'BUILTIN\Users' }).Count -eq 0) "$why : Users have no access to $($p.Folder)"
  # the certificate's password is in the proxy's own secret store, never in a file of its own
  Assert (Test-Path -LiteralPath (Join-Path $p.Folder 'tls.pfx')) "$why : $($p.Program) made its certificate in $($p.Folder)"
  Assert (Test-Path -LiteralPath (Join-Path $p.Folder 'secrets\secrets.yaml')) "$why : $($p.Program) keeps the certificate's password in its secret store"
  Assert (-not (Test-Path -LiteralPath (Join-Path $p.Folder 'tls-pfx-password'))) "$why : no file holds the certificate's password"
  $rule = Get-NetFirewallRule -Name $p.Name -ErrorAction SilentlyContinue
  Assert ($null -ne $rule -and $rule.Direction -eq 'Inbound' -and $rule.Action -eq 'Allow') "$why : the firewall rule $($p.Name) lets the program be reached"
  Assert ([string]$rule.Profile -match 'Domain' -and [string]$rule.Profile -match 'Private' -and [string]$rule.Profile -notmatch 'Public') "$why : the firewall rule is for the domain and private networks only (it is '$($rule.Profile)')"
  Assert ((($rule | Get-NetFirewallApplicationFilter).Program) -eq $binary) "$why : the firewall rule names the program the service runs"
  $health = Native "health-$($p.X)" { & (ScoopExe $p) health check }
  Assert ($health.Code -eq 0) "$why : $($p.Program) answers its health check"
}
function AssertJoined($p, [string]$why) {
  $listed = Native "instance-list-$($p.X)" { & $ConsoleExe instance list --repo $consoleData }
  Assert ($listed.Text -match ('(?m)\s{0}\s\S*\s+ready(\s|$)' -f [regex]::Escape($p.Program))) "$why : the console lists $($p.Program) as ready"
}

# --- the console, on this machine (it is on another machine in an install; the proxy joins it by its address all the same)
Heading 'Start a console'
$consoleData = Join-Path $Work 'console'
$consoleUrl = "https://127.0.0.1:$ConsolePort"
# the console's own variables name its state for `server run` and for the commands run beside it (setup invite, instance list); the proxies read no state
$env:DBDATAKIT_STATE_SERVER_ENGINE = 'postgres'
$env:DBDATAKIT_STATE_SERVER_CONNECTION = $StateConnection
$console = Start-Process $ConsoleExe -ArgumentList 'server', 'run', '--skip-folder-permissions-check', '--repo', "`"$consoleData`"", '--listen', $consoleUrl, '--public-url', $consoleUrl -PassThru -WindowStyle Hidden `
  -RedirectStandardOutput (Join-Path $log 'console.out') -RedirectStandardError (Join-Path $log 'console.err')

# --- Scoop, and the packages served on this machine as the manifests' urls
Heading 'Scoop'
if (-not (Get-Command scoop -ErrorAction SilentlyContinue)) {
  Invoke-Expression "& {$(Invoke-RestMethod https://get.scoop.sh)} -RunAsAdmin"
  $env:Path = "$env:USERPROFILE\scoop\shims;" + $env:Path
}
Assert ($null -ne (Get-Command scoop -ErrorAction SilentlyContinue)) 'scoop is installed'
$serve = Join-Path $Work 'serve'
# (PowerShell names are not case-sensitive: a parameter called $version would hide the script's $Version, so this one is $forVersion)
function Bind([string]$forVersion) {
  $sums = Join-Path $Work "SHA256SUMS-$forVersion"
  Remove-Item -LiteralPath $sums -ErrorAction SilentlyContinue
  foreach ($p in $proxies) {
    $zip = "$($p.Program)-v$forVersion-$($p.Rid).zip"
    $to = Join-Path $serve "$($p.Program)\v$forVersion"
    New-Item -ItemType Directory -Force $to | Out-Null
    # a second version is the same files under the second version's names
    Copy-Item (Join-Path $Packages "$($p.Program)-v$Version-$($p.Rid).zip") (Join-Path $to $zip)
    Add-Content -Path $sums -Value "$((Get-FileHash (Join-Path $to $zip) -Algorithm SHA256).Hash.ToLower())  $zip"
    & python (Join-Path $repoRoot 'dist\dist.py') bind --meta (Join-Path $repoRoot "DbDataOdbcProxy\dist-$($p.X).json") --version $forVersion --sums $sums --base-url "http://127.0.0.1:$Port" --out (Join-Path $Work 'manifest')
    if ($LASTEXITCODE -ne 0) { throw "dist.py bind exited $LASTEXITCODE" }
  }
}
function Manifest($p) { Join-Path $Work "manifest\$($p.Program).json" }
Bind $Version
$server = Start-Process python -ArgumentList '-m', 'http.server', $Port, '--bind', '127.0.0.1', '--directory', $serve -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 2

try {
  Heading 'A per-user install is refused, and leaves no service'
  $p = $proxies[0]
  $r = Native 'user-install' { scoop install (Manifest $p) }
  Assert ($r.Text -match 'scoop install -g') 'the refusal says to use scoop install -g'
  Assert (-not (ServiceExists $p.Name)) "no service $($p.Name) after the refused install"
  Native 'user-uninstall' { scoop uninstall $p.Program } | Out-Null

  Heading 'A global install registers, opens and starts each program''s service'
  foreach ($p in $proxies) {
    $install = Native "install-$($p.X)" { scoop install -g (Manifest $p) }
    Assert (ScoopDone $install) "scoop install -g $($p.Program) succeeded"
    Assert ($install.Text -match "setup invite $($p.Join)") 'the install says how to join it to a console'
    AssertInstalled $p 'after the install' $Version
  }

  Heading 'The console''s command joins each proxy'
  for ($i = 0; $i -lt 60; $i++) { if ((Native 'console-health' { & $ConsoleExe health check --url "$consoleUrl/health/live" }).Code -eq 0) { break }; Start-Sleep -Seconds 2 }
  foreach ($p in $proxies) {
    $invite = Native "invite-$($p.X)" { & $ConsoleExe setup invite $p.Join --url $consoleUrl --repo $consoleData --format json }
    Assert ($invite.Code -eq 0) "the console made a join command for $($p.Join)"
    $made = ($invite.Text.Substring($invite.Text.IndexOf('{'))) | ConvertFrom-Json
    $command = [string]$made.data.command
    $token = [string]$made.data.token
    Assert ($command.StartsWith("$($p.Program) pair ")) "the command runs $($p.Program) pair"
    Assert ($command.Contains(' --token - ') -and -not $command.Contains($token)) 'the command reads the token on standard input and does not name it'
    $words = @($command -split ' ' | Select-Object -Skip 1)
    # the token is spent once, typed in on standard input as a person pastes it when the command asks
    $joined = Native "pair-$($p.X)" { $token | & (ScoopExe $p) @words 2>&1 }
    Assert ($joined.Code -eq 0) "$($p.Program) pair joined the console"
    AssertJoined $p 'after the join'
  }

  Heading 'An update runs each service from the new version, still joined'
  $second = "$Version.1"
  Bind $second
  foreach ($p in $proxies) {
    $update = Native "update-$($p.X)" { scoop update $p.Program -g }
    Assert (ScoopDone $update) "scoop update -g $($p.Program) succeeded"
    AssertInstalled $p 'after the update' $second
    Assert (-not (Test-Path (Join-Path $data "programs\$($p.Program)\$Version"))) "the copy of version $Version of $($p.Program) is removed"
    AssertJoined $p 'after the update'
  }

  Heading 'An uninstall removes the service and its firewall rule, and keeps the data'
  foreach ($p in $proxies) {
    $remove = Native "uninstall-$($p.X)" { scoop uninstall -g $p.Program }
    Assert (ScoopDone $remove) "scoop uninstall -g $($p.Program) succeeded"
    Assert (-not (ServiceExists $p.Name)) "$($p.Name) no longer exists"
    Assert ($null -eq (Get-NetFirewallRule -Name $p.Name -ErrorAction SilentlyContinue)) "the firewall rule $($p.Name) is removed"
    Assert (-not (Test-Path (Join-Path $data "programs\$($p.Program)"))) "the copies of $($p.Program) are removed"
    Assert (Test-Path (Join-Path $p.Folder 'server.yaml')) "the settings of $($p.Program) remain in $($p.Folder)"
  }
  Write-Host 'ODBC proxy install end-to-end: OK'
}
catch {
  Write-Host '--- services'
  foreach ($p in $proxies) { & sc.exe qc $p.Name 2>&1 | Out-Host; & sc.exe query $p.Name 2>&1 | Out-Host }
  Write-Host '--- recent Application events of the proxies and the .NET runtime'
  Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-60) } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -like 'dbdatakit-proxy*' -or $_.ProviderName -like '*.NET*' -or $_.ProviderName -eq 'Application Error' } | Select-Object -First 100 |
    ForEach-Object { Write-Host ("{0} {1}: {2}" -f $_.TimeCreated.ToString('HH:mm:ss'), $_.ProviderName, ($_.Message -replace '\s+', ' ')) }
  Write-Host '--- startup-failure files'
  foreach ($f in @(Get-ChildItem -LiteralPath (Join-Path $data 'logs') -Filter 'startup-failure-*.txt' -ErrorAction SilentlyContinue)) { Write-Host "## $($f.Name)"; Get-Content -LiteralPath $f.FullName | Out-Host }
  foreach ($f in 'console.out', 'console.err') { $path = Join-Path $log $f; if (Test-Path $path) { Write-Host "--- $f"; Get-Content $path -Tail 60 | Out-Host } }
  throw
}
finally {
  if ($server -and -not $server.HasExited) { Stop-Process -Id $server.Id -Force }
  if ($console -and -not $console.HasExited) { Stop-Process -Id $console.Id -Force }
  foreach ($p in $proxies) {
    & scoop uninstall -g $p.Program 2>&1 | Out-Null
    if (ServiceExists $p.Name) { & sc.exe stop $p.Name | Out-Null; Start-Sleep -Seconds 2; & sc.exe delete $p.Name | Out-Null }
    Get-NetFirewallRule -Name $p.Name -ErrorAction SilentlyContinue | Remove-NetFirewallRule
  }
}
$global:LASTEXITCODE = 0
exit 0
