# The image build's guest tools: the virtio drivers' installer and the QEMU guest agent. Packer starts it as a scheduled task, since the virtio
# installer resets the network card and a process of the build's WinRM session does not survive that. The log is C:\lab\guest-tools.log.
$ErrorActionPreference = 'Stop'
Start-Transcript -Path C:\lab\guest-tools.log -Force | Out-Null
foreach ($msi in 'virtio-win-gt-x64.msi', 'qemu-ga-x86_64.msi') {
    $process = Start-Process msiexec.exe -Wait -PassThru -ArgumentList "/i C:\lab\$msi /qn /norestart /l*v C:\lab\$msi.log"
    "$msi exit code: $($process.ExitCode)"
}
Stop-Transcript | Out-Null
