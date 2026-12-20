# Installs the Analysis Services feature of SQL Server from the mounted media's setup.exe, as a Tabular default instance whose service runs as a domain
# account, and ends with the tail of setup's summary when setup fails. Setup runs unattended (/Q) and is stopped after TimeoutSeconds, so a setup that waits
# for a message nobody sees ends in an error instead of hanging the playbook.
param(
    [Parameter(Mandatory = $true)] [string] $Iso,
    [Parameter(Mandatory = $true)] [string] $ServiceAccount,
    [Parameter(Mandatory = $true)] [string] $ServicePassword,
    [Parameter(Mandatory = $true)] [string[]] $Administrators,
    [int] $TimeoutSeconds = 2400
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

Mount-DiskImage -ImagePath $Iso -StorageType ISO | Out-Null
try {
    $drive = $null
    for ($i = 0; $i -lt 10 -and -not $drive; $i++) {
        $drive = (Get-DiskImage -ImagePath $Iso | Get-Volume -ErrorAction SilentlyContinue | Where-Object { $_.DriveLetter } | Select-Object -First 1).DriveLetter
        if (-not $drive) { Start-Sleep -Seconds 2 }
    }
    if (-not $drive) { throw "The media $Iso got no drive letter." }

    $admins = ($Administrators | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $arguments = @(
        '/Q', '/ACTION=Install', '/FEATURES=AS', '/INSTANCENAME=MSSQLSERVER', '/ASSERVERMODE=TABULAR',
        "/ASSYSADMINACCOUNTS=$admins", "/ASSVCACCOUNT=`"$ServiceAccount`"", "/ASSVCPASSWORD=`"$ServicePassword`"",
        '/UPDATEENABLED=False', '/SUPPRESSPRIVACYSTATEMENTNOTICE', '/IACCEPTSQLSERVERLICENSETERMS'
    ) -join ' '
    $process = Start-Process -FilePath "${drive}:\setup.exe" -ArgumentList $arguments -PassThru
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        Stop-Process -Id $process.Id -Force
        $code = 'timeout'
    } else {
        $code = $process.ExitCode
    }
} finally {
    Dismount-DiskImage -ImagePath $Iso | Out-Null
}

if ($code -notin 0, 3010) {
    $summary = Get-ChildItem 'C:\Program Files\Microsoft SQL Server\*\Setup Bootstrap\Log' -Filter Summary.txt -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $text = if ($summary) { (Get-Content $summary.FullName -Tail 60) -join "`n" } else { 'setup wrote no Summary.txt' }
    throw "setup ended with $code. The log is in C:\Program Files\Microsoft SQL Server\160\Setup Bootstrap\Log.`n$text"
}
$Ansible.Result = @{ exit_code = $code }
$Ansible.Changed = $true
