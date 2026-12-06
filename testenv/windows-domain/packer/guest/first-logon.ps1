# The image build's first sign-in (autounattend.xml): installs the virtio drivers from C:\lab\drivers, so the network comes up, and turns WinRM
# on for Packer. Packer reaches the VM through QEMU's user network only, so Basic authentication over HTTP is allowed for the build; the VMs made
# from the image turn it off (clone-unattend.xml and the playbook's base role).
$ErrorActionPreference = 'Stop'
Start-Transcript -Path C:\lab\first-logon.log -Append | Out-Null

Get-ChildItem C:\lab\drivers -Recurse -Filter *.inf | ForEach-Object { & pnputil.exe /add-driver $_.FullName /install | Out-Host }

# A network that Windows has not seen is Public, and WinRM's quick configuration refuses Public networks.
Start-Sleep -Seconds 10
Get-NetConnectionProfile | Set-NetConnectionProfile -NetworkCategory Private

& winrm.cmd quickconfig -quiet -force | Out-Host
Set-Item WSMan:\localhost\Service\AllowUnencrypted -Value $true
Set-Item WSMan:\localhost\Service\Auth\Basic -Value $true
Set-Item WSMan:\localhost\MaxTimeoutms -Value 7200000
New-NetFirewallRule -Name 'lab-winrm-http' -DisplayName 'Lab: WinRM over HTTP' -Direction Inbound -Protocol TCP -LocalPort 5985 -Action Allow -Profile Any | Out-Null
Set-Service WinRM -StartupType Automatic
Restart-Service WinRM
Stop-Transcript | Out-Null
