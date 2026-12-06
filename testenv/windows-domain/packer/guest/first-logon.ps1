# The image build's first sign-in (autounattend.xml): installs the virtio drivers from C:\lab\drivers, so the network comes up, and turns WinRM
# on for Packer. Packer reaches the VM through QEMU's user network only, so Basic authentication over HTTP is allowed for the build; the VMs made
# from the image turn it off (clone-unattend.xml and the playbook's base role).
$ErrorActionPreference = 'Stop'
Start-Transcript -Path C:\lab\first-logon.log -Append | Out-Null

Get-ChildItem C:\lab\drivers -Recurse -Filter *.inf | ForEach-Object { & pnputil.exe /add-driver $_.FullName /install | Out-Host }

# The network comes up once its driver is in. Windows puts a network it has not seen in the Public category; Private keeps the firewall's
# defaults for a trusted network.
$deadline = (Get-Date).AddMinutes(2)
while (-not (Get-NetConnectionProfile -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 5 }
Get-NetConnectionProfile | Set-NetConnectionProfile -NetworkCategory Private

Enable-PSRemoting -Force -SkipNetworkProfileCheck | Out-Host
Set-Item WSMan:\localhost\Service\AllowUnencrypted -Value $true
Set-Item WSMan:\localhost\Service\Auth\Basic -Value $true
Set-Item WSMan:\localhost\MaxTimeoutms -Value 7200000
New-NetFirewallRule -Name 'lab-winrm-http' -DisplayName 'Lab: WinRM over HTTP' -Direction Inbound -Protocol TCP -LocalPort 5985 -Action Allow -Profile Any | Out-Null
Set-Service WinRM -StartupType Automatic
Restart-Service WinRM
Stop-Transcript | Out-Null
