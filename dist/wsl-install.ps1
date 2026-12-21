# Installs the WSL release that dist/wsl.json names, for the host service on Windows (wslc runs the services' containers):
#   1. turns on the Windows features Microsoft-Windows-Subsystem-Linux and VirtualMachinePlatform, which are off on a fresh Windows Server 2025
#      (with them off, wsl.exe is a stub that answers "not installed" to every command, `wsl --install` included);
#   2. installs the release's MSI, downloaded from its address and checked against the SHA-256 in dist/wsl.json, when no WSL is installed or the
#      installed one is another version (a newer one is replaced too: the suite runs on the tested release);
#   3. says when Windows has to restart, and never restarts it.
# It uses neither `wsl --install` nor winget, which fail on Windows Server 2025. Run it from an elevated prompt.
#   dist/wsl-install.ps1 [-Release <wsl.json>] [-MsiFolder <folder that already holds the MSI>]
# The exit code is 0 when WSL is installed at the tested version and nothing more is needed, 3010 when Windows has to restart first, and 1 on an error.
# Design: docs/host-service.md#installing-wsl
param(
  [string] $Release = (Join-Path $PSScriptRoot 'wsl.json'),
  [string] $MsiFolder
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

function Get-InstalledWslVersion {
  $exe = Join-Path $env:ProgramFiles 'WSL\wsl.exe'
  if (-not (Test-Path $exe)) { return $null }
  $text = (& $exe --version 2>&1 | Out-String) -replace "`0", ''
  if ($text -match '(\d+\.\d+\.\d+(\.\d+)?)') { return [version]$Matches[1] }
  return $null
}

function ConvertTo-FourPartVersion([string] $text) {
  $v = [version]$text
  [version]::new($v.Major, $v.Minor, [Math]::Max($v.Build, 0), [Math]::Max($v.Revision, 0))
}

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
  Write-Error 'wsl-install.ps1 needs an elevated prompt.'
  exit 1
}
$wsl = Get-Content $Release -Raw | ConvertFrom-Json
$restart = $false

foreach ($name in 'Microsoft-Windows-Subsystem-Linux', 'VirtualMachinePlatform') {
  if ((Get-WindowsOptionalFeature -Online -FeatureName $name).State -ne 'Enabled') {
    Write-Host "Turning on the Windows feature $name."
    $result = Enable-WindowsOptionalFeature -Online -FeatureName $name -All -NoRestart
    if ($result.RestartNeeded) { $restart = $true }
  }
}

$installed = Get-InstalledWslVersion
$tested = ConvertTo-FourPartVersion $wsl.version
if ($null -ne $installed -and (ConvertTo-FourPartVersion $installed.ToString()) -eq $tested) {
  Write-Host "WSL $($wsl.version) is installed."
} else {
  $msi = if ($MsiFolder) { Join-Path $MsiFolder $wsl.msi } else { Join-Path ([IO.Path]::GetTempPath()) $wsl.msi }
  if (-not (Test-Path $msi)) {
    Write-Host "Downloading $($wsl.url)."
    Invoke-WebRequest -Uri $wsl.url -OutFile $msi -UseBasicParsing
  }
  $hash = (Get-FileHash $msi -Algorithm SHA256).Hash.ToLowerInvariant()
  if ($hash -ne $wsl.sha256) {
    Write-Error "$msi has the SHA-256 $hash; dist/wsl.json says $($wsl.sha256). The file is not installed."
    exit 1
  }
  Write-Host "Installing $($wsl.msi)."
  $process = Start-Process msiexec.exe -ArgumentList '/i', "`"$msi`"", '/qn', '/norestart' -Wait -PassThru
  # 3010: installed, and Windows has to restart
  if ($process.ExitCode -eq 3010) { $restart = $true }
  elseif ($process.ExitCode -ne 0) { Write-Error "msiexec ended with $($process.ExitCode) installing $msi."; exit 1 }
}

if ($restart) {
  Write-Warning 'Windows has to restart before WSL can run containers. Restart it when you can; the host service starts them after that.'
  exit 3010
}
exit 0
