# The image build's last step (Packer's shutdown command): returns the disk's free space to the qcow2 file, then sysprep generalizes Windows
# with C:\lab\clone-unattend.xml and shuts the VM down. /mode:vm skips the hardware detection a VM on the same hypervisor does not need.
$ErrorActionPreference = 'Stop'
# A disk that does not take TRIM only makes a larger image, so a failure here is reported and the build goes on.
try { Optimize-Volume -DriveLetter C -ReTrim } catch { Write-Warning "Optimize-Volume -ReTrim failed: $_" }
& C:\Windows\System32\Sysprep\sysprep.exe /generalize /oobe /shutdown /quiet /mode:vm /unattend:C:\lab\clone-unattend.xml
