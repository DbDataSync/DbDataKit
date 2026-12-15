# The scripts of a product's own Scoop manifest that registers its Windows service (a dist.json with "scoopService": true, such as the ODBC proxy's two
# programs). dist/dist.py bind --meta binds the facts below, puts the helpers region of dist/suite-scripts.ps1 after them, cuts this file into the
# manifest's `post_install` and `pre_uninstall` (comment and blank lines are dropped), and puts the machine variables of `globalEnv` between the checks
# and the install. Scoop runs them with its own variables in scope: $dir (this version's folder), $global (scoop install -g), $cmd and $version.
# The service runs from a copy of the program under %ProgramData%\DbDataKit\programs\<product>\<version>, never from Scoop's app folder, which Scoop
# must be free to replace on an update. The install registers the service with the program's own `service install`, starts it and waits for its
# health check; it joins no console: the console's Add server page (or `dbdatakit-console setup invite <product>`) prints the command that does.
# Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service

# >>> bound by dist/dist.py
$Product = ''
$Exe = ''
$Service = ''
$Register = ''
$Unregister = ''
$JoinProduct = ''
$FirewallRule = ''
$FirewallName = ''
$MachineVars = @()
# <<< end bound

#region common
function Fail([string]$message) { throw "${Product}: $message" }
function Say([string]$message) { Write-Host "${Product}: $message" }
$appDir = Split-Path $dir -Parent
$programRoot = Join-Path $env:ProgramData "DbDataKit\programs\$Product"
$programThis = Join-Path $programRoot (VersionName)
$programExe = Join-Path $programThis $Exe
function Words([string]$text) { return @($text -split ' ' | Where-Object { $_ }) }
#endregion

#region post_install_check
if (-not $global) { Fail "this package registers a service, which belongs to the machine: install it with 'scoop install -g $Product' (remove this per-user install with 'scoop uninstall $Product')." }
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { Fail 'run the install from an elevated prompt: it registers a service.' }
$registered = ServicePath $Service
if ($registered -and -not (UnderFolder $registered $appDir) -and -not (UnderFolder $registered $programRoot)) {
  Fail "the service $Service is registered from '$registered', not from this package. Use one install route per machine: remove that one first ($([IO.Path]::GetFileNameWithoutExtension($Exe)) service uninstall)."
}
#endregion

#region post_install
foreach ($v in $MachineVars) { Set-Item -Path "Env:$($v.Name)" -Value (Join-Path $env:ProgramData $v.Folder) }
if (-not (Test-Path -LiteralPath $programExe)) {
  New-Item -ItemType Directory -Force -Path $programThis | Out-Null
  Copy-Item -Path (Join-Path $dir '*') -Destination $programThis -Recurse -Force
  Say "copied the program to $programThis"
}
$path = ServicePath $Service
if ($path -and $path.Equals($programExe, [StringComparison]::OrdinalIgnoreCase)) { Say "$Service is registered already" } else {
  if ($path) {
    # registered from another version's copy (an update): stopped and registered again from this one, with the same data folder
    Stopped $Service
    if (Test-Path -LiteralPath $path) { [void](Run $path (Words $Unregister)) }
    if (ServicePath $Service) { [void](Run 'sc.exe' @('delete', $Service)) }
    Say "re-pointing $Service from $path"
  }
  $result = Run $programExe (Words $Register)
  if ($result.Code -ne 0) { Fail "$([IO.Path]::GetFileNameWithoutExtension($Exe)) $Register exited $($result.Code): $($result.Output.Trim())" }
  Say "registered $Service"
}
# the inbound rule lets the console and the services on other machines reach this program's listeners, on the domain and private networks only
if ($FirewallRule) {
  Get-NetFirewallRule -Name $FirewallRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
  New-NetFirewallRule -Name $FirewallRule -DisplayName $FirewallName -Direction Inbound -Action Allow -Protocol TCP -Program $programExe -Profile Domain, Private | Out-Null
  Say "the firewall lets $FirewallName be reached on the domain and private networks (rule $FirewallRule)"
}
$service = Get-Service -Name $Service
if ($service.Status -ne 'Running') { Start-Service -Name $Service; $service.WaitForStatus('Running', '00:01:00') }
$healthy = $false
for ($i = 0; $i -lt 60 -and -not $healthy; $i++) {
  if ((Run $programExe @('health', 'check')).Code -eq 0) { $healthy = $true } else { Start-Sleep -Seconds 2 }
}
if (-not $healthy) { Fail "$Service did not answer its health check in two minutes (the service is $((Get-Service -Name $Service).Status)); look at the Application event log and run: $([IO.Path]::GetFileNameWithoutExtension($Exe)) service check" }
# the copies of other versions are not needed any more
foreach ($old in @(Get-ChildItem -LiteralPath $programRoot -Directory | Where-Object { $_.FullName -ne $programThis })) {
  try { Remove-Item -LiteralPath $old.FullName -Recurse -Force -ErrorAction Stop } catch { Write-Warning "${Product}: $($old.FullName) was not removed: $($_.Exception.Message)" }
}
Say "$Service is registered and running."
Say "To join it to a console: on the console's Add server page choose it (or run 'dbdatakit-console setup invite $JoinProduct' on the console's machine), then run the command it prints here, in an elevated prompt."
Say 'Settings, the certificate and the paired consoles stay under %ProgramData%\DbDataKit when the package is uninstalled.'
#endregion

#region pre_uninstall
if ($global) {
  # Is Scoop removing the package or replacing this version? Scoop's $cmd says so; when it says anything else, an update has extracted the next version beside this one.
  $thisVersion = Split-Path $dir -Leaf
  $newer = @(Get-ChildItem -LiteralPath $appDir -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -ne 'current' -and $_.Name -ne $thisVersion -and $_.CreationTimeUtc -gt (Get-Item -LiteralPath $dir).CreationTimeUtc })
  if ($cmd -eq 'uninstall') { $removing = $true } elseif ($cmd -eq 'update') { $removing = $false } else { $removing = ($newer.Count -eq 0) }
  if ($removing) {
    try {
      Stopped $Service
      $own = ServicePath $Service
      if ($own) {
        if (-not (Test-Path -LiteralPath $own)) { $own = Join-Path $dir $Exe }
        $removed = Run $own (Words $Unregister)
        if ($removed.Code -ne 0) { Write-Warning "${Product}: $Unregister exited $($removed.Code): $($removed.Output.Trim())" }
      }
    } catch { Write-Warning "${Product}: $($_.Exception.Message)" }
    if ($FirewallRule) { Get-NetFirewallRule -Name $FirewallRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule }
    # the copies of the program go with the uninstall (data and settings stay)
    if (Test-Path -LiteralPath $programRoot) { try { Remove-Item -LiteralPath $programRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "${Product}: $programRoot was not removed: $($_.Exception.Message)" } }
  } elseif (UnderFolder (ServicePath $Service) $programRoot) {
    # an update: the service stops here and runs the new version's copy once its install registers it
    try { Stopped $Service } catch { Write-Warning "${Product}: $($_.Exception.Message)" }
  }
}
#endregion
