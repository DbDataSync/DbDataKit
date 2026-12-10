# Unpacks the spike package into the target folder. The zip GitHub serves for a workflow's artifact holds the package's own zip, so a zip
# found inside is unpacked too, until spike.ps1 is found. The folder's earlier contents are replaced; the spike's results live elsewhere
# (C:\ProgramData\DbDataKitSpike).
param([Parameter(Mandatory = $true)] [string] $Zip, [Parameter(Mandatory = $true)] [string] $Target)
$ErrorActionPreference = 'Stop'
$work = Join-Path $env:TEMP "spike-package-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory $work | Out-Null
try {
    $current = $Zip
    $root = $null
    for ($level = 0; $level -lt 3 -and -not $root; $level++) {
        $dir = Join-Path $work "level$level"
        Expand-Archive -LiteralPath $current -DestinationPath $dir
        $script = Get-ChildItem $dir -Recurse -Filter spike.ps1 | Select-Object -First 1
        if ($script) { $root = $script.DirectoryName; break }
        $inner = @(Get-ChildItem $dir -Recurse -Filter *.zip)
        if ($inner.Count -ne 1) { throw "$Zip holds no spike.ps1 and not exactly one zip to look into." }
        $current = $inner[0].FullName
    }
    if (-not $root) { throw "$Zip holds no spike.ps1." }
    if (Test-Path $Target) { Remove-Item $Target -Recurse -Force }
    Copy-Item $root $Target -Recurse
} finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
$Ansible.Changed = $true
