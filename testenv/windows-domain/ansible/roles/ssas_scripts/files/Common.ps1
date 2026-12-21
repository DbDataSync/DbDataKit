# Helpers the lab's Analysis Services scripts share (dot-source this file): ADOMD.NET loading, TMSL commands and queries.
$ErrorActionPreference = 'Stop'

# Loads ADOMD.NET from the first place that has it: a copy beside the scripts (the machines that only query), the SQL Server installation's folders
# (the VM that runs Analysis Services) or the .NET Framework's assembly cache.
function Import-Adomd {
    if ('Microsoft.AnalysisServices.AdomdClient.AdomdConnection' -as [type]) { return }
    $name = 'Microsoft.AnalysisServices.AdomdClient.dll'
    $places = @(
        (Join-Path $PSScriptRoot "adomd\$name"),
        "$env:SystemDrive\lab\ssas\adomd\$name"
    )
    foreach ($root in 'C:\Program Files\Microsoft SQL Server', "$env:windir\Microsoft.NET\assembly\GAC_MSIL", "$env:windir\assembly\GAC_MSIL") {
        if (Test-Path $root) {
            $places += (Get-ChildItem $root -Recurse -Filter $name -ErrorAction SilentlyContinue | Sort-Object FullName -Descending | ForEach-Object FullName)
        }
    }
    $found = $places | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    if (-not $found) { throw "$name was not found: install Analysis Services or copy it to C:\lab\ssas\adomd." }
    Add-Type -Path $found
    Write-Verbose "ADOMD.NET: $found"
}

# Runs TMSL or XMLA text as a command that returns no rows.
function Invoke-Tmsl {
    param([string] $ConnectionString, [string] $Text, [int] $TimeoutSeconds = 300)
    Import-Adomd
    $connection = New-Object Microsoft.AnalysisServices.AdomdClient.AdomdConnection $ConnectionString
    $connection.Open()
    try {
        $command = $connection.CreateCommand()
        $command.CommandText = $Text
        $command.CommandTimeout = $TimeoutSeconds
        [void]$command.ExecuteNonQuery()
    } finally { $connection.Dispose() }
}

# Runs a DAX or DMV query and returns its rows as objects with one property per column.
function Invoke-AsQuery {
    param([string] $ConnectionString, [string] $Text, [int] $TimeoutSeconds = 120)
    Import-Adomd
    $connection = New-Object Microsoft.AnalysisServices.AdomdClient.AdomdConnection $ConnectionString
    $connection.Open()
    try {
        $command = $connection.CreateCommand()
        $command.CommandText = $Text
        $command.CommandTimeout = $TimeoutSeconds
        $reader = $command.ExecuteReader()
        try {
            while ($reader.Read()) {
                $row = [ordered]@{}
                for ($i = 0; $i -lt $reader.FieldCount; $i++) { $row[$reader.GetName($i).Trim('[', ']')] = $reader.GetValue($i) }
                [pscustomobject]$row
            }
        } finally { $reader.Dispose() }
    } finally { $connection.Dispose() }
}
