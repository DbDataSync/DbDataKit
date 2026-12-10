# One round of Windows Update during the image build: every software update that is not installed, downloaded and installed. Packer runs it as
# a scheduled task, since Windows Update refuses a remote session, and restarts the VM after each round.
param([string] $Enabled = 'true')
$ErrorActionPreference = 'Stop'
if ($Enabled -ne 'true') { 'Windows Update is turned off for this build (WINDOWS_UPDATES in lab.conf).'; exit 0 }

$session = New-Object -ComObject Microsoft.Update.Session
$found = $session.CreateUpdateSearcher().Search("IsInstalled=0 and Type='Software' and IsHidden=0")
if ($found.Updates.Count -eq 0) { 'No updates are left to install.'; exit 0 }

$updates = New-Object -ComObject Microsoft.Update.UpdateColl
foreach ($update in $found.Updates) {
    if (-not $update.EulaAccepted) { $update.AcceptEula() }
    [void]$updates.Add($update)
    "To install: $($update.Title)"
}
$downloader = $session.CreateUpdateDownloader()
$downloader.Updates = $updates
[void]$downloader.Download()
$installer = $session.CreateUpdateInstaller()
$installer.Updates = $updates
$result = $installer.Install()
# 2: succeeded, 3: succeeded with errors; 4 and 5 are a failure and an abort.
"Windows Update result: $($result.ResultCode), restart needed: $($result.RebootRequired)"
if ($result.ResultCode -ne 2 -and $result.ResultCode -ne 3) { throw "Windows Update ended with result code $($result.ResultCode)." }
