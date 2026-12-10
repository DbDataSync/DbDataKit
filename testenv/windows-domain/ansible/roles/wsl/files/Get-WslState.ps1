# The installed WSL's version (empty when WSL is not installed) and what `wslc --version` prints (empty when wslc is missing).
# Windows PowerShell turns a native program's standard error into errors, which would stop the script under Stop.
$ErrorActionPreference = 'Continue'
$env:WSL_UTF8 = '1'
$version = ''
if (Get-Command wsl.exe -ErrorAction SilentlyContinue) {
    $out = (& wsl.exe --version 2>&1 | Out-String) -replace "`0", ''
    if ($LASTEXITCODE -eq 0 -and $out -match '(\d+\.\d+\.\d+)') { $version = $Matches[1] }
}
$wslc = ''
if (Get-Command wslc -ErrorAction SilentlyContinue) { $wslc = (& wslc --version 2>&1 | Out-String).Trim() }
$Ansible.Result = @{ version = $version; wslc = $wslc }
$Ansible.Changed = $false
