# The test-domain lab

The lab is an Active Directory domain of Windows Server 2025 virtual machines on a Linux machine with KVM. It runs the container spike's checks
(`spike.ps1`) in a real domain: Windows sign-in, Kerberos from a container, SQL Server and IIS with Windows authentication, and wslc on a domain
member. Packer builds the Windows image, `lab.sh` makes the libvirt network and the VMs, and an Ansible playbook sets up the domain. A snapshot
of every VM is taken once the lab is built, so each run can start from the same clean state.

No CI runner can build or run the lab, because GitHub's hosted runners do not offer nested virtualization. You build it on your own machine
with the steps below.

## What the lab has

| VM | Windows | Processors, memory | Address | What it does |
| --- | --- | --- | --- | --- |
| `dc1` | Server Core | 2, 4 GB | 192.168.150.10 | The domain controller and DNS server of `lab.test`. It is also the spike's second machine, where an ordinary domain user signs in. |
| `srv1` | Desktop Experience | 6, 16 GB | 192.168.150.20 | A domain member with WSL and wslc, SQL Server Developer and IIS with Windows authentication. `spike.ps1` runs here. |

- The network `dbdatakit-lab` is 192.168.150.0/24 with NAT, so the VMs reach the internet through this machine. This machine is 192.168.150.1
  on it.
- The domain is `lab.test` (NetBIOS name `LAB`). `dc1` takes its time from this machine, and every other VM takes it from `dc1`.
- The VMs boot with BIOS and have no TPM, so virtualization-based security and Credential Guard are off on them. A difference that only shows
  with Credential Guard on needs a server that has it.
- The image build installs every Windows update, and SQL Server is the 2022 Developer edition unless `lab.conf` names another installer.
- The spike's names in the domain:
  - `svc-dbdatakit` is the spike's service account. It has AES keys only (`msDS-SupportedEncryptionTypes` = 24) and the SPN
    `HTTP/spike.lab.test`. A container on `srv1` signs people in for that name with a keytab made from the account's password (check S21).
  - `spike.lab.test` is a DNS name for `srv1`, used for that container's sign-in.
  - The spike's front on `srv1` signs people in with HTTP.sys, which reads Kerberos tickets with `srv1`'s own computer account. Reach the front
    as `srv1.lab.test`: Windows covers `HTTP/srv1.lab.test` with the computer's `HOST/srv1.lab.test` SPN. A ticket for `spike.lab.test` is
    for the service account, so the front cannot read it.
  - `spike-user` is an ordinary domain user in the group `spike-users`. That group may sign in at a domain controller's screen, so the user
    can sign in at `dc1`. The playbook adds the group to "Allow log on locally" in the Default Domain Controllers Policy when a domain controller
    is the spike's second machine.
  - SQL Server on `srv1` has a login for `LAB\svc-dbdatakit`. Its sysadmins are the local Administrators and `LAB\Domain Admins`.
  - IIS on `srv1` signs people in to `http://srv1.lab.test/` with Windows authentication only.

## What you need

- Ubuntu 26.04 on a machine whose processor has virtualization (Intel VT-x or AMD-V), turned on in the firmware.
- 32 GB of memory (see "Memory").
- 200 GB free on the disk that holds `/var/lib/libvirt/images`, and 60 GB free in your home folder.
- Internet access. The VMs download Windows updates, WSL and SQL Server.

## Memory

On a machine with 32 GB of memory:

| What | Memory |
| --- | --- |
| `dc1` (Server Core) | 4 GB |
| `srv1` (Desktop Experience) | 16 GB |
| `cli1` (Server Core), when you add it | 2 GB |
| Ubuntu, libvirt and your own programs | about 10 GB is left |

- The two VMs take 20 GB, and with `cli1` 22 GB.
- An image build takes 8 GB. `lab.sh up` builds the images before it starts the VMs. Build an image again only while the VMs are stopped.
- `lab.sh preflight` checks that the memory available now covers the VMs and 2 GB more.

To add `cli1`, remove the `# ` before its line in `lab.conf`, then run `lab.sh create`, `lab.sh provision`, `lab.sh spike <zip>` and
`lab.sh snapshot`. It is a small member server that becomes the spike's second machine, where `LAB\spike-user` signs in as on any member.

## Build the lab

1. Install the tools and let your account use KVM and libvirt:

   ```
   sudo apt install qemu-system-x86 qemu-utils libvirt-daemon-system libvirt-clients virt-viewer xorriso chrony ansible-core python3-winrm
   sudo usermod -aG kvm,libvirt "$USER"
   ```

   Sign out and in again so the new groups apply. Packer comes from HashiCorp's apt repository. HashiCorp publishes Packer under the Business
   Source License 1.1, which is not an open-source licence.

   ```
   wget -O - https://apt.releases.hashicorp.com/gpg | sudo gpg --dearmor -o /usr/share/keyrings/hashicorp-archive-keyring.gpg
   echo "deb [signed-by=/usr/share/keyrings/hashicorp-archive-keyring.gpg] https://apt.releases.hashicorp.com $(. /etc/os-release && echo "$VERSION_CODENAME") main" \
     | sudo tee /etc/apt/sources.list.d/hashicorp.list
   sudo apt update && sudo apt install packer
   ```

   If `apt update` says the HashiCorp repository does not have a release for your Ubuntu version, put `noble` in place of the version's name in
   `/etc/apt/sources.list.d/hashicorp.list` and run `apt update` again.

2. Check that nested virtualization is on. WSL inside `srv1` needs it.

   ```
   cat /sys/module/kvm_intel/parameters/nested    # on AMD: /sys/module/kvm_amd/parameters/nested
   ```

   `Y` or `1` means it is on. If it prints `N` or `0`, turn it on and load the module again, with no VM running:

   ```
   echo "options kvm_intel nested=1" | sudo tee /etc/modprobe.d/kvm-nested.conf    # on AMD: options kvm_amd nested=1
   sudo modprobe -r kvm_intel && sudo modprobe kvm_intel                           # on AMD: kvm_amd
   ```

3. Make the lab's folder. `init` writes the settings and passwords, downloads the virtio drivers ISO and installs Packer's QEMU plugin and the
   Ansible collections:

   ```
   testenv/windows-domain/lab.sh init
   ```

4. Download the Windows Server 2025 evaluation ISO (English, 64-bit) from Microsoft's Evaluation Center and save it as
   `~/.local/share/dbdatakit-lab/iso/windows-server-2025.iso`, or point `WINDOWS_ISO` in `~/.local/share/dbdatakit-lab/lab.conf` at it.
   The ISO stays on your machine; never commit it.

5. Check the machine. This changes nothing, and each line it marks `FAIL` says what to do:

   ```
   testenv/windows-domain/lab.sh preflight
   ```

6. Let `dc1` take its time from this machine. This asks for `sudo`, allows the lab's network in chrony and, when ufw is on, opens NTP on the
   lab's bridge:

   ```
   testenv/windows-domain/lab.sh host-time
   ```

7. Build the lab:

   ```
   testenv/windows-domain/lab.sh up
   ```

   `up` builds the Server Core image and the Desktop Experience image, makes the network and the VMs, runs the playbook and takes the snapshot
   `clean`. It takes three to four hours, most of it in Windows updates during the image builds. While Packer builds an image it prints a
   `vnc://127.0.0.1:59xx` address where you can watch the VM's screen. You can also run the steps one by one: `image`, `create`, `provision`,
   `snapshot`. Each one can be run again after a failure.

## Run the spike in the lab

1. Download the spike package: the artifact `dbdatakit-spike` of the workflow "Sandbox wslc check". Copy it into the lab:

   ```
   testenv/windows-domain/lab.sh spike ~/Downloads/dbdatakit-spike.zip
   ```

   It unpacks the package to `C:\spike` on `srv1` and `dc1`, and fills in `spike.settings.psd1` with the lab's names: the domain, the
   service account, `SpnHost` = `spike.lab.test`, the second machine, `SqlServer` = `srv1.lab.test`, `IisUrl` = `http://srv1.lab.test/`
   and `LdapUser` = `spike-user`. The lab does not run PostgreSQL, so the PostgreSQL settings stay empty and those checks say they were
   skipped.

2. Open `srv1`'s screen and sign in as `LAB\Administrator` (the password is `lab_admin_password`, see "Passwords"):

   ```
   testenv/windows-domain/lab.sh console srv1
   ```

   Windows asks for Ctrl+Alt+Del first: send it from virt-viewer's "Send key" menu.

3. Open PowerShell as an administrator and check the machine:

   ```
   cd C:\spike
   .\spike.ps1 check
   ```

   It prints S01 and then `The machine is ready for the spike: .\spike.ps1 install`.

4. Go on with the steps in `C:\spike\README.md`. `spike.ps1 run` asks for the service account's password, `spike_service_account_password`.
   For the checks from the second machine, open `dc1`'s screen (`lab.sh console dc1`, or `cli1` when you added it), sign in as
   `LAB\spike-user` and run
   `C:\spike\remote-check.ps1 -Server srv1.lab.test`. The front answers on `srv1.lab.test`; the check of the container's own sign-in
   (S21) still goes to `spike.lab.test`, the name in `SpnHost`. Then copy `remote-results.zip` from `dc1` to `srv1` through this machine:

   ```
   testenv/windows-domain/lab.sh ansible dc1 -m ansible.builtin.fetch -a 'src=C:/spike/remote-results.zip dest=./ flat=true'
   testenv/windows-domain/lab.sh ansible srv1 -m ansible.windows.win_copy -a 'src=remote-results.zip dest=C:/spike/remote-results.zip'
   ```

5. After `.\spike.ps1 collect`, copy the results to this machine:

   ```
   testenv/windows-domain/lab.sh ansible srv1 -m ansible.builtin.fetch -a 'src=C:/spike/results.zip dest=./ flat=true'
   ```

## Passwords

`lab.sh init` makes four passwords and keeps them in `~/.local/share/dbdatakit-lab/secrets.yml`, which only your account can read. The file is
never in the repository. `lab.sh credentials` prints it.

| Name in the file | What it is |
| --- | --- |
| `lab_admin_password` | The local Administrator of every VM, and on `dc1` the domain's `LAB\Administrator` |
| `lab_safe_mode_password` | The directory services restore mode password of the domain controllers |
| `spike_service_account_password` | `LAB\svc-dbdatakit` |
| `spike_user_password` | `LAB\spike-user` |

To choose the passwords yourself, run `lab.sh init --ask` before anything else has made the file; it asks for each one. The Administrator
password is built into the Windows image, so a new one takes effect when the images are built again.

## Reset, stop and remove the lab

- `lab.sh revert` puts every VM back to the snapshot `clean` and starts them, `dc1` first. Use it before each run of the spike.
- `lab.sh snapshot NAME` shuts the VMs down, takes the snapshot `NAME` of each one and starts them again; `lab.sh revert NAME` goes back to it.
  The VMs are always snapshotted and reverted together, so the domain controller and the members agree on their machine passwords.
- `lab.sh stop` shuts the VMs down, `dc1` last. `lab.sh start` starts them, `dc1` first, and waits until each one answers.
- `lab.sh status` lists the VMs, their state, address and snapshots.
- `lab.sh destroy` removes the VMs, their disks and snapshots, and the network. `lab.sh destroy --images` also removes the images and the
  storage pool. The settings and passwords stay in `~/.local/share/dbdatakit-lab`; delete that folder to remove them too.

The evaluation edition runs for 180 days after the image is built. To start again from a new image: `lab.sh destroy`, then `lab.sh image`, then
`lab.sh up`.

## Settings

`~/.local/share/dbdatakit-lab/lab.conf` holds the settings; `lab.sh init` copies it from `testenv/windows-domain/lab.conf`. Each setting is
described in the file. `lab.sh print settings`, `lab.sh print network`, `lab.sh print vm srv1` and `lab.sh print inventory` show what `lab.sh`
would use, without changing anything.

The VMs are the lines of `VMS`. A line names the VM, its image (`core` or `desktop`), its role (`domain_controller` or `domain_member`), its
processors, memory and disk, the last number of its address, its CPU mode and its features. To add a second member server with WSL, add this
line, then run `lab.sh create` and `lab.sh provision`:

```
srv2    desktop  domain_member      4     8192       100      21       host-passthrough  wsl
```

`--dir` keeps a second lab apart from the first: `lab.sh --dir ~/labs/second init`. Give the second lab its own `NETWORK_NAME`,
`NETWORK_BRIDGE`, `NETWORK_PREFIX`, `POOL_NAME` and `POOL_PATH` before you build it.

## The parts

| File | What it does |
| --- | --- |
| `lab.sh` | Checks the machine, builds the images, makes the network and the VMs from `lab.conf`, writes the Ansible inventory, runs the playbooks, takes and reverts snapshots |
| `packer/windows-server.pkr.hcl` | Builds one generalized image of one edition (`edition`: `core` or `desktop`) from the ISO: Windows Setup with `autounattend.xml.pkrtpl`, the virtio drivers, the QEMU guest agent, Windows updates, then sysprep with `clone-unattend.xml.pkrtpl` |
| `packer/guest/` | The scripts the image build runs inside Windows: the first sign-in, Windows Update, sysprep |
| `ansible/site.yml` | Runs each role on the VMs whose role or feature names it |
| `ansible/spike.yml` | Copies the spike package to the VMs with the features `spike` and `spike_remote` |

Each role of the playbook works on its own, so another playbook can use it on VMs made from the same image:

| Role | What it does |
| --- | --- |
| `base` | Turns off WinRM's Basic authentication and unencrypted traffic, names the computer after its inventory name, gives drive C the whole disk |
| `domain_controller` | Makes the forest on the first domain controller, or joins another one to the domain; sets DNS forwarding to the lab's network and the time source |
| `domain_member` | Points DNS at the domain controllers and joins the domain |
| `spike_identity` | Makes the spike's service account with AES keys and its SPN, the test user and group, the DNS name `spike`, and lets the test group sign in at the domain controllers. Each name in `spike_identity_front_names` gets a DNS name for the spike's machine and an `HTTP/` SPN on that machine's computer account, for a front reached by a name of its own |
| `wsl` | Installs WSL with `wsl --install --no-distribution` (or an MSI named in `wsl_msi`), restarts, and checks for WSL 3.0.5 or later and wslc |
| `sql_server` | Installs SQL Server Developer, opens port 1433, makes the Windows logins, and registers SQL Server's SPNs when the service did not |
| `iis_windows_auth` | Installs IIS and makes the default site sign people in with Windows authentication only |
| `spike_package` | Unpacks the spike package and fills in its settings |

## When something fails

- **Packer waits for WinRM for a long time.** Open the `vnc://` address Packer printed. Windows Setup stops on a screen when it cannot read
  `autounattend.xml` or cannot see the disk. A disk that does not show up means the virtio drivers' folder is wrong for this Windows: set
  `VIRTIO_WINDOWS` in `lab.conf`.
- **`lab.sh create` or `start` says a VM does not answer on port 5985.** Look at its screen with `lab.sh console <vm>`. The first start after
  the image takes a few minutes while Windows finishes sysprep.
- **The playbook stops.** Fix the cause and run `lab.sh provision` again; each role checks what is already done.
- **The `wsl` role says WSL is older than 3.0.5 or wslc is missing.** Download a newer WSL MSI from github.com/microsoft/WSL/releases and run
  `lab.sh provision -e wsl_msi=https://github.com/microsoft/WSL/releases/download/<version>/<file>.msi`.
- **WSL says virtualization is not available.** Nested virtualization is off on this machine (step 2 of "Build the lab"), or `srv1`'s CPU mode
  is not `host-passthrough`.
- **Kerberos fails with a clock skew error.** `dc1` cannot reach this machine's chrony: run `lab.sh host-time`, then on `dc1`
  `w32tm /query /status` shows where it takes its time from.
- **SQL Server's installer cannot download the media.** Download the SQL Server Developer installer on this machine, set its path in
  `SQL_SERVER_INSTALLER` in `lab.conf`, and run `lab.sh provision` again.
