# Writes the lab's values into spike.settings.psd1: each `Key = '...'` line named in the JSON object gets the new value, and the file must
# still read as PowerShell data afterwards.
param([Parameter(Mandatory = $true)] [string] $Path, [Parameter(Mandatory = $true)] [string] $ValuesJson)
$ErrorActionPreference = 'Stop'
$values = $ValuesJson | ConvertFrom-Json
$text = [System.IO.File]::ReadAllText($Path)
$before = $text
foreach ($property in $values.PSObject.Properties) {
    if ([string]::IsNullOrEmpty($property.Value)) { continue }
    if ($property.Value -match "'") { throw "The value of $($property.Name) has a quote: $($property.Value)" }
    $pattern = "(?m)^(\s*$([regex]::Escape($property.Name))\s*=\s*)'[^']*'"
    if ($text -notmatch $pattern) { throw "$Path has no line $($property.Name) = '...'." }
    $text = [regex]::Replace($text, $pattern, { param($m) $m.Groups[1].Value + "'" + $property.Value + "'" })
}
if ($text -ne $before) { [System.IO.File]::WriteAllText($Path, $text, (New-Object System.Text.UTF8Encoding $false)) }
Import-PowerShellDataFile $Path | Out-Null
$Ansible.Changed = $text -ne $before
