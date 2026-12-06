<#
Makes the spike package from the repository: the Windows program (self-contained, win-x64), the scripts and settings, and the images.

  ./make-package.ps1 -Images <spike-images.tar> -Out <folder> [-Zip <file>]

<spike-images.tar> is what images/build-images.sh saved on Linux (CI's job "The container spike's images" uploads it). The folder that results is
the package the owner unzips: README.md says what to do with it.
#>
param(
    [Parameter(Mandatory = $true)] [string] $Images,
    [Parameter(Mandatory = $true)] [string] $Out,
    [string] $Zip = ''
)
$ErrorActionPreference = 'Stop'
$project = Resolve-Path (Join-Path $PSScriptRoot '..')
if (Test-Path $Out) { Remove-Item $Out -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $Out 'images') | Out-Null
dotnet publish $project -c Release -r win-x64 --self-contained -o (Join-Path $Out 'bin')
if ($LASTEXITCODE) { throw "dotnet publish failed ($LASTEXITCODE)" }
foreach ($file in 'spike.ps1', 'spike.settings.psd1', 'remote-check.ps1', 'linux-check.sh', 'linux-results.py', 'README.md') { Copy-Item (Join-Path $PSScriptRoot $file) $Out }
Copy-Item (Join-Path $PSScriptRoot 'images\*') (Join-Path $Out 'images')
Copy-Item $Images (Join-Path $Out 'images\spike-images.tar')
Get-ChildItem $Out | Format-Table Name, Length -AutoSize | Out-Host
if ($Zip) { Compress-Archive (Join-Path $Out '*') $Zip -Force; "made $Zip" }
