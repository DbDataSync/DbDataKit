<#
.SYNOPSIS
  Downloads a release from GitHub and installs (or upgrades) it. Works in Windows PowerShell 5.1 and PowerShell 7.
.DESCRIPTION
  One of the standard distribution files (dist/README.md). The copy attached to a release is bound to one product by dist/dist.py,
  from <Product>/dist.json; this is the template, and it refuses to run unbound.

  Every product's releases are in one repository, so a release is this product's only if its tag starts with <product>/v. 'latest' means
  the newest of those that is not a prerelease (GitHub's own "latest release" is one marker for the whole repository and is not used).

  The package is checked against the release's SHA256SUMS, the program files are replaced, and files the product lists as `preserve` in
  its dist.json are kept (none today). Installing again is how you upgrade.

  It installs programs only, never a Windows service: the ODBC proxy, which runs as one, installs with Scoop (docs/odbc-proxy.md), and the
  suite's services run under the host service (docs/host-service.md).
.EXAMPLE
  # Latest stable release (the one-liner on the product's release page):
  irm https://github.com/DbDataSync/DbDataKit/releases/download/<product>/dist/install.ps1 | iex
.EXAMPLE
  # A specific version, or see what would be installed without installing anything:
  ./install.ps1 -Version 2026.10.19.1200
  ./install.ps1 -DryRun -IncludePrerelease
#>
[CmdletBinding()]
param(
  [string]$Version = 'latest',
  [switch]$IncludePrerelease,
  [switch]$DryRun,
  [string]$InstallDir,
  # Install for all users (needs an elevated prompt). Each product has a default; this forces the machine-wide one.
  [switch]$Machine,
  # Leave the user's PATH alone.
  [switch]$NoPath,
  # Removed: refused with what replaces them. The suite's services run under the host service, and no product installed by this script is a service.
  [switch]$InstallService,
  [string]$AnnounceUrl,
  # Also install the PDF export component (the pinned Chromium, fonts and print page, about 420 MB, a release asset of its own), for a product that has one: runs `<program> export install`
  # for this release after the install. -ExportSource is where the release's files are (a folder, for an offline copy, or an https address) instead of the release on GitHub.
  [switch]$WithPdfExport,
  [string]$ExportSource,
  [string]$Repo,
  [string]$ApiBase = 'https://api.github.com'
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # progress rendering makes Invoke-WebRequest very slow in PS 5.1
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch { }

# >>> bound by dist/dist.py when a release is published: edit <Product>/dist.json, not this block <<<
$Bound = @{
  Product = ''
}
# <<< end bound >>>

if (-not $Bound.Product) { throw 'This copy of install.ps1 is not bound to a product. Use the one attached to a release.' }
$product = $Bound.Product
if ($InstallService) { throw "-InstallService was removed: install.ps1 registers no Windows service. On Windows the host service (dbdatakit service install) runs the suite's services in the VM keeper's VM (docs/host-service.md); the ODBC proxy installs with Scoop (scoop install -g $product, docs/odbc-proxy.md)." }
if ($AnnounceUrl) { throw "-AnnounceUrl was removed: a server joins the console with the single-use command the console's Add a server page prints (docs/install.md)." }
if ($ExportSource -and -not $WithPdfExport) { throw '-ExportSource goes with -WithPdfExport.' }
$display = $Bound.DisplayName
if (-not $Repo) { $Repo = $Bound.Repo }
$onWindows = ($PSVersionTable.PSVersion.Major -lt 6) -or $IsWindows
$rid = $Bound.Rid   # win-x64, or win-x86 for a 32-bit program, which runs on 32-bit and 64-bit Windows

# --- Find the release ---
$tagPrefix = "$product/v"
$wanted = ($Version -replace "^$product/", '') -replace '^v', ''
$candidates = @()
for ($page = 1; $page -le 5; $page++) {
  # Windows PowerShell 5.1 returns the JSON array as one object; the extra pipeline stage makes both versions yield the releases.
  $batch = @(Invoke-RestMethod "$ApiBase/repos/$Repo/releases?per_page=100&page=$page" -Headers @{ 'User-Agent' = "$product-installer"; 'Accept' = 'application/vnd.github+json' } | ForEach-Object { $_ })
  foreach ($r in $batch) {
    if ($r.draft -or -not $r.tag_name.StartsWith($tagPrefix)) { continue }
    $candidates += $r
  }
  if ($batch.Count -lt 100) { break }
}
if ($Version -eq 'latest') {
  $eligible = @($candidates | Where-Object { $IncludePrerelease -or -not $_.prerelease })
  $release = $eligible | Sort-Object { [datetime]$_.published_at } -Descending | Select-Object -First 1
  if (-not $release) {
    $hint = if ($candidates.Count -gt 0) { ' Only prereleases exist; pass -IncludePrerelease to allow one.' } else { '' }
    throw "No $display release was found in $Repo.$hint"
  }
}
else {
  $release = $candidates | Where-Object { $_.tag_name -eq ($tagPrefix + $wanted) } | Select-Object -First 1
  if (-not $release) { throw "No $display release $wanted was found in $Repo." }
}
$releaseVersion = $release.tag_name.Substring($tagPrefix.Length)
$zipName = "$product-v$releaseVersion-$rid.zip"
$zipAsset = $release.assets | Where-Object { $_.name -eq $zipName } | Select-Object -First 1
$sumsAsset = $release.assets | Where-Object { $_.name -eq 'SHA256SUMS' } | Select-Object -First 1
if (-not $zipAsset -or -not $sumsAsset) { throw "Release $($release.tag_name) has no $rid package ($zipName)." }

if ($DryRun) {
  Write-Host "$display $releaseVersion ($($release.tag_name))$(if ($release.prerelease) { ' [prerelease]' })"
  Write-Host "  package   $($zipAsset.browser_download_url)"
  Write-Host "  checksums $($sumsAsset.browser_download_url)"
  return
}

# --- Where, and with what rights ---
$machineWide = $Machine -or ($Bound.WindowsScope -eq 'machine')
if (-not $InstallDir) {
  # the folder is named for the release, as the tag and the zips are (dbdatakit-gateway), on Linux too (/opt/dbdatakit-gateway)
  # a 32-bit program goes where Windows puts them, Program Files (x86), on a 64-bit machine
  $programFiles = if ($rid -eq 'win-x86' -and ${env:ProgramFiles(x86)}) { ${env:ProgramFiles(x86)} } else { $env:ProgramFiles }
  $InstallDir = if ($machineWide) { Join-Path $programFiles $product } else { Join-Path $env:LOCALAPPDATA "Programs\$product" }
}
if ($onWindows) {
  if ($rid -eq 'win-x64' -and -not [Environment]::Is64BitOperatingSystem) { throw "$display requires 64-bit Windows." }
  if ($machineWide) {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
      throw 'Run this from an elevated (Administrator) prompt: it writes to Program Files.'
    }
  }
}
Write-Host "Installing $display $releaseVersion to $InstallDir"

# --- Download and verify ---
$work = Join-Path ([IO.Path]::GetTempPath()) ("$product-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
  $zip = Join-Path $work $zipAsset.name
  Invoke-WebRequest $zipAsset.browser_download_url -OutFile $zip -UseBasicParsing
  $sums = (Invoke-WebRequest $sumsAsset.browser_download_url -UseBasicParsing).Content
  if ($sums -is [byte[]]) { $sums = [Text.Encoding]::UTF8.GetString($sums) }   # served as octet-stream
  $line = ($sums -split "`r?`n") | Where-Object { $_ -match [regex]::Escape($zipAsset.name) } | Select-Object -First 1
  if (-not $line) { throw 'SHA256SUMS does not list the package.' }
  $expected = ($line -split '\s+')[0].ToLowerInvariant()
  $sha = [Security.Cryptography.SHA256]::Create()
  $stream = [IO.File]::OpenRead($zip)
  try { $actual = ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
  finally { $stream.Dispose(); $sha.Dispose() }
  if ($actual -ne $expected) { throw "Checksum mismatch for $($zipAsset.name): expected $expected, got $actual." }

  $extracted = Join-Path $work 'files'
  Expand-Archive $zip -DestinationPath $extracted

  # --- Copy files, keeping the administrator's configuration ---
  $kept = @()
  New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
  Get-ChildItem $extracted -Recurse -File | ForEach-Object {
    $relative = $_.FullName.Substring($extracted.Length).TrimStart('\', '/')
    $destination = Join-Path $InstallDir $relative
    if (($Bound.Preserve -contains $relative) -and (Test-Path $destination)) { $kept += $relative; return }
    New-Item -ItemType Directory -Force -Path (Split-Path $destination) | Out-Null
    Copy-Item $_.FullName $destination -Force
  }
  foreach ($k in $kept) { Write-Host "Kept your existing $k." }

  $exe = Join-Path $InstallDir $Bound.Exe
  $exportFailed = $false
  if ($WithPdfExport) {
    if (-not $Bound.ExportComponent) { Write-Warning "$display has no PDF export component; -WithPdfExport is ignored." }
    else {
      Write-Host 'Adding PDF export (the pinned Chromium, fonts and print page, about 420 MB) ...'
      $exportArgs = @('export', 'install', '--version', $releaseVersion)
      if ($ExportSource) { $exportArgs += @('--source', $ExportSource) }
      & $exe @exportArgs
      if ($LASTEXITCODE) { $exportFailed = $true; Write-Warning "$display is installed, but its PDF export was not (see the message above). Run '$($Bound.Exe) $($exportArgs -join ' ')' again when it can be reached, or use the console's Server settings." }
    }
  }

  # --- PATH (a per-user install only: a machine-wide one is left to the administrator) ---
  if ($onWindows -and -not $NoPath -and -not $machineWide) {
    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
    if (-not (($userPath -split ';') -contains $InstallDir)) {
      [Environment]::SetEnvironmentVariable('Path', ($userPath.TrimEnd(';') + ';' + $InstallDir).TrimStart(';'), 'User')
      Write-Host "Added $InstallDir to your PATH (open a new terminal to use it)."
    }
  }
}
finally {
  Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "Installed $display $releaseVersion."
if ($Bound.RequiresDotnet) {
  $runtimes = try { (& dotnet --list-runtimes 2>$null) -join "`n" } catch { '' }
  if ($runtimes -notmatch "Microsoft\.NETCore\.App $([regex]::Escape($Bound.RequiresDotnet.Split('.')[0]))\.") {
    Write-Warning "$display needs the .NET $($Bound.RequiresDotnet) runtime, which was not found. Install it from https://dotnet.microsoft.com/download"
  }
}
if ($onWindows -and $Bound.RequiresVcRuntime -and -not (Test-Path (Join-Path $env:SystemRoot 'System32\vcruntime140.dll'))) {
  Write-Warning "$display needs the Microsoft Visual C++ 2015-2022 Redistributable (x64), which was not found. Install it from https://aka.ms/vs/17/release/vc_redist.x64.exe"
}
if ($Bound.Notes) { Write-Host $Bound.Notes }
if ($exportFailed) { throw "$display is installed, but its PDF export was not." }
