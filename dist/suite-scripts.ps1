# The scripts of the dbdatakit-full Scoop manifest (plan 33 section 6a, SC12 and SC13). dist/dist.py bind --suite binds the member list below, cuts the file
# into the manifest's `post_install` and `pre_uninstall` (comment and blank lines are dropped), and puts the machine variables of `globalEnv` between
# the checks and the install. Scoop runs them in Windows PowerShell 5.1 or PowerShell 7 with its own variables in scope: $dir (this version's folder), $global
# (scoop install -g) and $cmd (install, update or uninstall). The code stays plain on purpose (no ?? or ternary, native commands run through Run).
# No pairing code is ever written to a file, the log or the notes: it is read from the program's output into a variable, used once and scrubbed from any message.

# >>> bound by dist/dist.py
$Members = @()
$MachineVars = @()
# <<< end bound

#region helpers
# Shared with the scripts of a product's own manifest that registers a service (dist/service-scripts.ps1): running a program, the file a service runs, stopping one.
function Run([string]$exe, [string[]]$arguments) {
  $old = $ErrorActionPreference
  $ErrorActionPreference = 'Continue'
  try { $text = (& $exe @arguments 2>&1 | Out-String); $exitCode = $LASTEXITCODE } finally { $ErrorActionPreference = $old }
  return [pscustomobject]@{ Code = $exitCode; Output = $text }
}
function ServicePath([string]$name) {
  $service = Get-CimInstance Win32_Service -Filter "Name='$name'" -ErrorAction SilentlyContinue
  if (-not $service) { return $null }
  $path = ([string]$service.PathName).Trim()
  if ($path.StartsWith('"')) { return $path.Substring(1, $path.IndexOf('"', 1) - 1) }
  return ($path -split ' ')[0]
}
function Stopped([string]$name) {
  $service = Get-Service -Name $name -ErrorAction SilentlyContinue
  if ($service -and $service.Status -ne 'Stopped') { Stop-Service -Name $name -Force -ErrorAction Stop; $service.WaitForStatus('Stopped', '00:01:00') }
}
function UnderFolder([string]$path, [string]$folder) { return ($path -and $path.StartsWith($folder.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) }
# Scoop runs post_install with $dir naming its `current` junction: the version's name is Scoop's $version, else what the junction points at
function VersionName() {
  if ($version) { return [string]$version }
  $item = Get-Item -LiteralPath $dir
  if ($item.Target) { return (Split-Path ([string]($item.Target | Select-Object -First 1)) -Leaf) }
  return (Split-Path $dir -Leaf)
}
#endregion

#region common
function Fail([string]$message) { throw "dbdatakit-full: $message" }
function Say([string]$message) { Write-Host "dbdatakit-full: $message" }
function Scrub([string]$text, [string]$secret) { if ($secret) { return $text.Replace($secret, '***') } else { return $text } }
$appDir = Split-Path $dir -Parent
# The services run from a copy of this version's files under %ProgramData%, never from Scoop's app folder: Scoop refuses to update an app while a process runs from its folder.
$binRoot = Join-Path $env:ProgramData 'DbDataKit\bin'
# the folder of the copy is named by the version
$binThis = Join-Path $binRoot (VersionName)
$base = $binThis
function ExeOf($member, [string]$root) { return (Join-Path (Join-Path $root $member.Folder) $member.Exe) }
# the command a person types for a member (its program file without .exe, dbdatakit-gateway), which messages name
function ProgramOf($member) { return [IO.Path]::GetFileNameWithoutExtension($member.Exe) }
$consoleMember = $Members[0]
#endregion

#region post_install_check
if (-not $global) { Fail "this package registers services, which belong to the machine: install it with 'scoop install -g dbdatakit-full' (remove this per-user install with 'scoop uninstall dbdatakit-full')." }
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Fail 'run the install from an elevated prompt: it registers services.' }
foreach ($m in $Members) {
  if (-not $m.Service) { continue }
  $registered = ServicePath $m.Service
  if ($registered -and -not (UnderFolder $registered $appDir) -and -not (UnderFolder $registered $binRoot)) {
    Fail "the service $($m.Service) is registered from '$registered', not from this package. Use one install route per machine: remove that one first ($(ProgramOf $m) service uninstall, then uninstall the product)."
  }
}
#endregion

#region post_install
foreach ($v in $MachineVars) { Set-Item -Path "Env:$($v.Name)" -Value (Join-Path $env:ProgramData $v.Folder) }
$failed = New-Object System.Collections.ArrayList
# the program files of this version, copied beside the data: a member whose copy is there (a repeat of this install) is left as it is, its files may be in use
foreach ($m in $Members) {
  $from = Join-Path $dir $m.Folder
  $to = Join-Path $binThis $m.Folder
  if (-not (Test-Path -LiteralPath $from)) { continue }
  if (Test-Path -LiteralPath (Join-Path $to $m.Exe)) { Say "$($m.Product) is copied already"; continue }
  New-Item -ItemType Directory -Force -Path $to | Out-Null
  Copy-Item -Path (Join-Path $from '*') -Destination $to -Recurse -Force
  Say "copied $($m.Product) to $to"
}
$consoleExe = ExeOf $consoleMember $base
function WaitHealthy($member) {
  $exe = ExeOf $member $base
  for ($i = 0; $i -lt 60; $i++) {
    if ((Run $exe @('health', 'check')).Code -eq 0) { return }
    Start-Sleep -Seconds 2
  }
  Fail "$($member.Product) did not answer its health check in two minutes (the service is $((Get-Service -Name $member.Service).Status)); look at the Application event log and run: $(ProgramOf $member) service check"
}
function Registered($member) {
  $exe = ExeOf $member $base
  $path = ServicePath $member.Service
  if ($path -and $path.Equals($exe, [StringComparison]::OrdinalIgnoreCase)) { Say "$($member.Service) is registered already"; return }
  if ($path) {
    # registered from another version's files (an update): stopped and registered again from these, with the same data
    Stopped $member.Service
    if (Test-Path -LiteralPath $path) { [void](Run $path (@($member.Unregister -split ' ') | Where-Object { $_ })) }
    if (ServicePath $member.Service) { [void](Run 'sc.exe' @('delete', $member.Service)) }
    Say "re-pointing $($member.Service) from $path"
  }
  $result = Run $exe (@($member.Register -split ' ') | Where-Object { $_ })
  if ($result.Code -ne 0) { Fail "$(ProgramOf $member) $($member.Register) exited $($result.Code): $($result.Output.Trim())" }
  Say "registered $($member.Service)"
}
function Started($member) {
  $service = Get-Service -Name $member.Service
  if ($service.Status -ne 'Running') { Start-Service -Name $member.Service; $service.WaitForStatus('Running', '00:01:00') }
  WaitHealthy $member
}
function Listed($member) {
  $r = Run $consoleExe @('instance', 'list', '--offline')
  return ($r.Code -eq 0 -and $r.Output -match ('(^|\s)' + [regex]::Escape($member.Address) + '/?(\s|$)'))
}
function Paired($member) {
  if (Listed $member) { Say "$($member.Product) is listed by the console already"; return }
  $exe = ExeOf $member $base
  # the service starts first, so it creates its own data folder's contents as its own account before an administrator's command writes beside them
  Started $member
  $made = Run $exe @('server', 'pair', '--max-role', $member.Roles)
  $found = [regex]::Match($made.Output, 'Pairing code: (\S+)')
  if ($made.Code -ne 0 -or -not $found.Success) { Fail "$(ProgramOf $member) server pair failed (exit $($made.Code))." }
  $code = $found.Groups[1].Value
  $added = Run $consoleExe @('instance', 'add', $member.Address, '--code', $code, '--name', $member.Product)
  if ($added.Code -ne 0) { Fail "the console could not pair $($member.Product) at $($member.Address): $((Scrub $added.Output $code).Trim()). Make a new code with '$(ProgramOf $member) server pair --max-role $($member.Roles)' and run: dbdatakit-console instance add $($member.Address) --code <code>" }
  $code = $null
  Say "paired $($member.Product) with the console"
}
foreach ($m in $Members) { if ($m.Service) { try { Registered $m } catch { [void]$failed.Add("$($m.Product): $($_.Exception.Message)") } } }
if ($failed.Count -gt 0) { Fail ("registering the services failed, nothing was started or paired. " + ($failed -join ' | ')) }
Started $consoleMember
foreach ($m in $Members) {
  if ($m.Product -eq $consoleMember.Product -or -not $m.Service) { continue }
  if (-not $m.Address) { Say "$($m.Product) has no default address to pair: pair it by hand (see the notes)."; continue }
  try { Paired $m; Started $m } catch { [void]$failed.Add("$($m.Product): $($_.Exception.Message)") }
}
if ($failed.Count -gt 0) { Fail ("some members are not ready, the others are. Run this again after fixing: scoop update dbdatakit-full (or the commands named here). " + ($failed -join ' | ')) }
# the copies of other versions are not needed any more
if (Test-Path -LiteralPath $binRoot) {
  foreach ($old in @(Get-ChildItem -LiteralPath $binRoot -Directory | Where-Object { $_.FullName -ne $binThis })) {
    try { Remove-Item -LiteralPath $old.FullName -Recurse -Force -ErrorAction Stop } catch { Write-Warning "dbdatakit-full: $($old.FullName) was not removed: $($_.Exception.Message)" }
  }
}
Say 'every service is registered, running and paired with the console.'
Say "The console is on $($consoleMember.Address)."
# plan 23a FQ19: the installer prints the setup link itself (the console wrote it to FIRST-RUN.txt, whole, with its end); a console that has a user already made none
$firstRun = Join-Path $env:ProgramData 'DbDataKit\server\FIRST-RUN.txt'
$setupLink = $null
if (Test-Path $firstRun) { $found = Select-String -Path $firstRun -Pattern 'https://\S+/invite#\S+' | Select-Object -First 1; if ($found) { $setupLink = $found.Matches[0].Value } }
if ($setupLink) {
  Say "Open this link once to create the first administrator. It works once and ends after 24 hours: $setupLink"
  Say "If it ended or was lost, make a new one on this machine with: dbdatakit-console setup link --url $($consoleMember.Address) (it is also in $firstRun)."
} else {
  Say "The console has a user already, so it made no setup link. To let someone in: dbdatakit-console user invite --email <address>."
}
Say 'Settings and data stay under %ProgramData%\DbDataKit when the package is uninstalled.'
#endregion

#region pre_uninstall
if ($global) {
  $reverse = @($Members); [array]::Reverse($reverse)
  foreach ($v in $MachineVars) { Set-Item -Path "Env:$($v.Name)" -Value (Join-Path $env:ProgramData $v.Folder) }
  $exeDir = $dir
  # Is Scoop removing the package or replacing this version? Scoop's $cmd says so ('uninstall' or 'update'), but it was never seen from a pre_uninstall script, so when it says
  # anything else (or nothing) the folder of the app decides: an update has extracted the next version beside this one before it removes this one, a real uninstall has no newer version.
  function NewerThan([string]$name, [string]$than) {
    $a = $null; $b = $null
    if ([version]::TryParse(($name -replace '-.*$', ''), [ref]$a) -and [version]::TryParse(($than -replace '-.*$', ''), [ref]$b) -and $a -ne $b) { return ($a -gt $b) }
    return ((Get-Item -LiteralPath (Join-Path $appDir $name)).CreationTimeUtc -gt (Get-Item -LiteralPath (Join-Path $appDir $than)).CreationTimeUtc)
  }
  $thisVersion = Split-Path $dir -Leaf
  $newer = @(Get-ChildItem -LiteralPath $appDir -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'current' -and $_.Name -ne $thisVersion -and (NewerThan $_.Name $thisVersion) })
  if ($cmd -eq 'uninstall') { $removing = $true } elseif ($cmd -eq 'update') { $removing = $false } else { $removing = ($newer.Count -eq 0) }
  if ($removing) {
    foreach ($m in $reverse) {
      if (-not $m.Service) { continue }
      $exe = ExeOf $m $exeDir
      try {
        if ($m.Product -ne $consoleMember.Product) {
          [void](Run (ExeOf $consoleMember $exeDir) @('instance', 'remove', $m.Product))
          $listed = Run $exe @('server', 'clients', '--format', 'json')
          if ($listed.Code -eq 0) {
            # stderr is merged into the output (a warning line may come first): the JSON starts at its first brace. A pairing that cannot be removed never keeps the service from being stopped.
            try {
              $json = $listed.Output.Substring([Math]::Max(0, $listed.Output.IndexOf('{')))
              foreach ($c in @(($json | ConvertFrom-Json).data.clients | Where-Object { $_.kind -eq 'console' })) { [void](Run $exe @('server', 'unpair', $c.id)) }
            } catch { Write-Warning "dbdatakit-full: $($m.Product): the pairing with the console was not removed: $($_.Exception.Message)" }
          }
        }
        Stopped $m.Service
        if (ServicePath $m.Service) {
          $own = ServicePath $m.Service
          if (-not $own -or -not (Test-Path -LiteralPath $own)) { $own = $exe }
          $removed = Run $own (@($m.Unregister -split ' ') | Where-Object { $_ })
          if ($removed.Code -ne 0) { Write-Warning "dbdatakit-full: $(ProgramOf $m) $($m.Unregister) exited $($removed.Code): $($removed.Output.Trim())" }
        }
      } catch { Write-Warning "dbdatakit-full: $($m.Product): $($_.Exception.Message)" }
    }
    # the copy of the program files goes with the uninstall (data and settings stay)
    if (Test-Path -LiteralPath $binThis) { try { Remove-Item -LiteralPath $binThis -Recurse -Force -ErrorAction Stop } catch { Write-Warning "dbdatakit-full: $binThis was not removed: $($_.Exception.Message)" } }
    if ((Test-Path -LiteralPath $binRoot) -and -not (Get-ChildItem -LiteralPath $binRoot -Force)) { Remove-Item -LiteralPath $binRoot -Force -ErrorAction SilentlyContinue }
  } else {
    # only a service that runs from this version's files: after an update's install the services are the new version's
    foreach ($m in $reverse) { if ($m.Service -and (UnderFolder (ServicePath $m.Service) $binThis)) { try { Stopped $m.Service } catch { Write-Warning "dbdatakit-full: $($m.Product): $($_.Exception.Message)" } } }
  }
}
#endregion
