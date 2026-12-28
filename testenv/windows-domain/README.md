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
| `srv1` | Desktop Experience | 6, 16 GB | 192.168.150.20 | A domain member with WSL and wslc, SQL Server Express and IIS with Windows authentication. `spike.ps1` runs here. |
| `ssas1` | Server Core | 2, 4 GB | 192.168.150.40 | A domain member with SQL Server Analysis Services (Tabular), added after the spike's lab. The semantic suite runs against it from `srv1`: "Analysis Services" below. |

- The network `dbdatakit-lab` is 192.168.150.0/24 with NAT, so the VMs reach the internet through this machine. This machine is 192.168.150.1
  on it.
- The domain is `lab.test` (NetBIOS name `LAB`). `dc1` takes its time from this machine, and every other VM takes it from `dc1`.
- The VMs boot with BIOS and have no TPM, so Credential Guard and memory integrity are off on them. Windows still reports
  `VirtualizationBasedSecurityStatus` 2 ("Running") in a VM whose hypervisor is up (WSL and the Hyper-V role start one), with no security service
  running; the status cannot be lowered while a hypervisor runs. A difference that only shows with Credential Guard on needs a server that has it.
- `srv1` can run Hyper-V (`Install-WindowsFeature Hyper-V -IncludeManagementTools`, then a restart) because the VMs have `host-passthrough` and
  the host's nested virtualization is on. The keeper's VM runs there (`docs/vm-keeper.md`, "What a Windows VM needs from its machine" has the
  counts). `HYPERV_MODE` in `lab.conf` is the set of Hyper-V enlightenments libvirt gives the VMs: `custom` (the default, a short list) or
  `passthrough` (everything QEMU and KVM offer); the lab's counts were made with `custom`.
- `WINDOWS_UPDATES` in `lab.conf` chooses whether the image build installs every Windows update. With `true`, which is the default, an image
  build takes up to an hour longer. With `false` the images have the patches of the ISO and nothing newer.
- SQL Server is the 2022 Express edition, from Microsoft's full package `SQLEXPR_x64_ENU.exe` (280 MB), which `srv1` downloads itself. Name
  another copy in `lab.conf` (`SQL_SERVER_PACKAGE` for a file on this machine, `SQL_SERVER_PACKAGE_URL` for another address).
- The spike's names in the domain:
  - `svc-dbdatakit` is the spike's service account. It has AES keys only (`msDS-SupportedEncryptionTypes` = 24) and the SPN
    `HTTP/spike-app.lab.test`. A container on `srv1` signs people in for that name with a keytab made from the account's password (check S21).
  - `spike-app.lab.test` is a DNS name for `srv1`, used for that container's sign-in.
  - The spike's front on `srv1` signs people in with HTTP.sys, which reads Kerberos tickets with `srv1`'s own computer account. Reach the front
    as `srv1.lab.test`: Windows covers `HTTP/srv1.lab.test` with the computer's `HOST/srv1.lab.test` SPN. A ticket for `spike-app.lab.test` is
    for the service account, so the front cannot read it.
  - `spike-user` is an ordinary domain user in the group `spike-users`. That group may sign in at a domain controller's screen, so the user
    can sign in at `dc1`. The playbook adds the group to "Allow log on locally" in the Default Domain Controllers Policy when a domain controller
    is the spike's second machine.
  - SQL Server on `srv1` has a login for `LAB\svc-dbdatakit`. Its sysadmins are the local Administrators and `LAB\Domain Admins`. It takes at most
    4 GB of memory, so the spike's wslc sessions fit beside it in `srv1`'s 16 GB: 4 GB for the spike's session, and 2 GB more while S25 runs a
    second one.
  - IIS on `srv1` signs people in to `http://srv1.lab.test/` with Windows authentication only.

## What you need

- Ubuntu 26.04 on a machine whose processor has virtualization (Intel VT-x or AMD-V), turned on in the firmware.
- 32 GB of memory (see "Memory").
- 200 GB free on the disk that holds `/var/lib/libvirt/images`, and 60 GB free in your home folder. The two images and two VMs use about
  120 GB of the first, and an image build writes up to 40 GB of the second. "A machine with less disk or memory" below moves both and
  makes the VMs smaller.
- Internet access. The VMs download WSL (an MSI of about 370 MB from github.com/microsoft/WSL) and SQL Server Express, and Windows updates when
  `WINDOWS_UPDATES` is `true`.

## Memory

On a machine with 32 GB of memory:

| What | Memory |
| --- | --- |
| `dc1` (Server Core) | 4 GB |
| `srv1` (Desktop Experience) | 16 GB |
| `cli1` (Server Core), when you add it | 2 GB |
| `ssas1` (Server Core), when you add it | 4 GB |
| Ubuntu, libvirt and your own programs | about 10 GB is left |

- The two VMs take 20 GB, and with `cli1` 22 GB.
- With `ssas1` the VMs take 24 GB (22 GB with `srv1` at 14 GB, as in "A machine with less disk or memory"), which leaves about 4 GB free on a 32 GB
  machine. A VM that `srv1` starts inside itself (a nested one, such as a 4 GB VM of the host service's keeper) takes its memory from `srv1`'s, and that
  memory comes out of this machine's. Run `ssas1` and such a VM at different times: `lab.sh stop ssas1` shuts `ssas1` down and `lab.sh start ssas1`
  starts it again.
- An image build takes 8 GB. `lab.sh up` builds the images before it starts the VMs. Build an image again only while the VMs are stopped.
- `lab.sh preflight` checks that the memory available now covers the VMs and 2 GB more.

To add `cli1`, remove the `# ` before its line in `lab.conf`, then run `lab.sh create`, `lab.sh provision`, `lab.sh spike <zip>` and
`lab.sh snapshot`. It is a small member server that becomes the spike's second machine, where `LAB\spike-user` signs in as on any member.

A container cannot reach the machine it runs on by that machine's name (`Invalid argument` to `srv1.lab.test:1433`), so the spike's SQL Server and
IIS checks (S14 and S20) need those servers on another machine. To run them against `cli1`, give its line the features
`sql_server,iis_windows_auth` and 4096 MB, and run `lab.sh create` and `lab.sh provision --limit cli1`. `create` reserves `cli1`'s address on the
lab's network. Then name `cli1.lab.test` and `http://cli1.lab.test/` in `SqlServer` and `IisUrl` of `C:\spike\spike.settings.psd1` on `srv1`, and run
`.\spike.ps1 install` again: the service keeps the settings it was installed with. `lab.sh snapshot` replaces every VM's `clean` snapshot, so take
`cli1`'s alone with `virsh -c qemu:///system snapshot-create-as cli1 clean`.

## Analysis Services

`ssas1` is a Server Core member server that runs SQL Server Analysis Services in Tabular mode, so the semantic suite can run against an instance that is
in the domain: the service runs under a domain account, clients sign in with Kerberos, and each kind of user is a domain user in a domain group of its
own. CI's job `semantic-ssas` installs Analysis Services on a fresh Windows runner as its local administrator and cannot test any of that. The suite runs
from `srv1`, as a domain user.

What the playbook builds on `ssas1` (the feature `ssas` in `lab.conf`):

- Analysis Services of SQL Server 2022 Developer edition, from the full media named by `SSAS_ISO_URL` in `lab.conf` and checked against `SSAS_ISO_SHA256`,
  with only the feature `AS`, as the default instance, in Tabular mode. The media is a 1.1 GB ISO, which `ssas1` downloads itself. Using the address
  accepts the licence terms of the SQL Server Developer edition for the lab. The small SQL Server installers are not used, for the reason given under
  "When something fails". Setup is stopped and its log shown when it runs longer than 40 minutes.
- The service `MSSQLServerOLAPService` runs as `LAB\svc-ssas` (`SSAS_SERVICE_ACCOUNT`; its password is `ssas_service_account_password`). The account has the
  SPNs `MSOLAPSvc.3/ssas1.lab.test` and `MSOLAPSvc.3/ssas1`, and the instance listens on port 2383.
- The server's administrators are the local Administrators, `LAB\Domain Admins` and the group `LAB\ssas-admins`, which has the user `ssas-admin`.
- The model is the file `Shared/tests/DbDataKit.Semantic.Tests/conformance/ssas/model.tmsl.json` of the checkout, deployed as the database `qis_budget` and
  processed as the semantic suite deploys it, with the database roles below.

The test users all have the password `ssas_user_password`. Each user is in one group, and the group is the member of one database role:

| User | Group | Database role | What the user can do |
| --- | --- | --- | --- |
| `ssas-reader`, `ssas-proxy` | `ssas-readers` | `reader`, read | Reads every row. `ssas-proxy` is the account for the ODBC proxy on `srv1` to read the model with. |
| `ssas-rls-user` | `ssas-rls` | `rls`, read | Reads the rows of the West region only (the filter `[Region] = "West"` on the table `Budget`). |
| `ssas-processor` | `ssas-processors` | `processor`, read and process | Reads every row and may process the model. |
| `ssas-dbadmin` | `ssas-dbadmins` | `dbadmin`, administrator | Reads every row and may process and change the database. |
| `ssas-admin` | `ssas-admins` | none; a server administrator | May do everything, including deploying a database. The semantic suite runs as this user. |
| `ssas-norole` | none | none | Is refused: the database does not exist for this user. |

The groups, the users and the roles are one list, `ssas_roles` in `ansible/group_vars/all/ssas.yml`. The playbook makes the accounts from it, and the
scripts read it from `C:\lab\ssas\roles.json`.

Build `ssas1`, then take its snapshot alone (`lab.sh snapshot` replaces the snapshot of every VM):

1. Add the line of `ssas1` and the settings `SSAS_ISO_URL`, `SSAS_ISO_SHA256` and `SSAS_SERVICE_ACCOUNT` from `testenv/windows-domain/lab.conf` to your copy of
   `lab.conf`, and give `srv1` the feature `ssas_client`. Run `lab.sh init` once more: it adds the two new passwords to `secrets.yml` and keeps the others.
2. Make the VM and run the playbook on it. `create ssas1` makes only that VM, so a `cli1` you keep shut down stays shut down:

   ```
   testenv/windows-domain/lab.sh create ssas1
   testenv/windows-domain/lab.sh provision --limit ssas1
   virsh -c qemu:///system snapshot-create-as ssas1 clean
   ```

   The playbook makes the accounts on `dc1`, joins `ssas1` to the domain, downloads the media, runs setup and ends with a reset. Setup takes about
   15 minutes.

Before each run of the semantic suite, put the instance back to the checkout's model and the lab's roles, then run the checks and the suite:

```
testenv/windows-domain/lab.sh ssas-reset
testenv/windows-domain/lab.sh ssas-check
testenv/windows-domain/lab.sh ssas-suite
```

- `ssas-reset` copies the checkout's model to `ssas1` and runs `Reset-Model.ps1` there. It deletes every database, deploys and processes the model, and adds
  the roles. A run of the suite replaces the database with the same model, and the roles with it, so the reset is what brings them back.
- `ssas-check` runs on `srv1`. It signs in to `ssas1` as each user in the table, with that user's credentials for the network: `Invoke-AsDomainUser.ps1` starts
  a process the way `runas /netonly` does, so the user needs no right to sign in on `srv1`. It reads the `Budget` table, tries a processing command and tries to
  create a role, and requires of each user what the table says. It also requires a ticket for `MSOLAPSvc.3/ssas1.lab.test` in the user's ticket cache
  (`klist`), which shows the sign-in used Kerberos. It ends with a table:

  ```
  user           expect    connected rows refresh alter kerberos   ok
  ssas-reader    rows           True   12   False False     True True
  ssas-proxy     rows           True   12   False False     True True
  ssas-rls-user  west-only      True    6   False False     True True
  ssas-processor process        True   12    True False     True True
  ssas-dbadmin   write          True   12    True  True     True True
  ssas-norole    refused       False        False False     True True
  ssas-admin     write          True   12    True  True     True True
  ```

- `ssas-suite` publishes `Shared/tests/DbDataKit.Semantic.Tests` for `win-x64` on this machine (it needs the .NET SDK, and downloads the pinned DuckDB engine for
  Windows), packs it, copies it to `srv1` and runs it there as `ssas-admin` with `DBDATAKIT_TEST_SSAS=Data Source=ssas1.lab.test` and
  `DBDATAKIT_TEST_REQUIRE_SSAS=true`, so a test that needs Analysis Services fails and is not skipped. `srv1` needs no .NET installed, because the published suite
  carries its runtime. The suite's log and TRX file stay in `C:\lab\ssas-suite\results` on `srv1`. `ssas-suite --zip FILE` runs a suite packed earlier.

The suite gives the same results as CI's job `semantic-ssas`: every test that needs Analysis Services passes, and the fixtures of the SQL Server and PostgreSQL
engines are skipped because those engines are not set up on `srv1`.

## A machine with less disk or memory

The disk sizes in `lab.conf` are the largest a disk can grow to. The files take the space Windows writes. With these values `lab.sh preflight`
passes on a machine with 31 GB of memory and 200 GB of free disk:

| Setting in `lab.conf` | Default | Smaller |
| --- | --- | --- |
| `IMAGE_DISK_GB` | 80 | 60 |
| `dc1`, the `disk_gb` column | 80 | 60 |
| `srv1`, the `disk_gb` column | 120 | 100 |
| `srv1`, the `memory_mb` column | 16384 | 14336 |
| `POOL_PATH` | `/var/lib/libvirt/images/dbdatakit-lab` | a folder on the disk that has room |

- A `dc1` disk is never smaller than `IMAGE_DISK_GB`, and `lab.sh` stops with a message when it is.
- With these values the VMs take 18 GB of memory, and `lab.sh preflight` needs 2 GB more. Another virtual machine or a container of your own
  that takes 4 GB leaves little room: stop it while the lab runs.
- Give `lab.sh` a folder for the settings, passwords, ISOs and logs on the same disk with `--dir`, such as
  `lab.sh --dir /mnt/data/dbdatakit-lab/lab init`, and use that `--dir` for every command; or export `LAB_DIR=/mnt/data/dbdatakit-lab/lab` once and
  leave `--dir` out.
- A pool folder under a folder only you can enter gives `Permission denied` when a VM starts; see "When something fails".

## Build the lab

Run every command from the repository's folder, as your own user. `lab.sh` asks for `sudo` only in step 7.

1. Install git and get the repository:

   ```
   sudo apt install git
   git clone https://github.com/DbDataSync/DbDataKit.git
   cd DbDataKit
   ```

2. Install the tools and let your account use KVM and libvirt:

   ```
   sudo apt install qemu-system-x86 qemu-utils libvirt-daemon-system libvirt-clients virt-viewer xorriso chrony curl ansible-core python3-winrm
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

3. Check that nested virtualization is on. WSL inside `srv1` needs it.

   ```
   cat /sys/module/kvm_intel/parameters/nested    # on AMD: /sys/module/kvm_amd/parameters/nested
   ```

   `Y` or `1` means it is on. If it prints `N` or `0`, turn it on and load the module again, with no VM running:

   ```
   echo "options kvm_intel nested=1" | sudo tee /etc/modprobe.d/kvm-nested.conf    # on AMD: options kvm_amd nested=1
   sudo modprobe -r kvm_intel && sudo modprobe kvm_intel                           # on AMD: kvm_amd
   ```

4. Make the lab's folder. By default it is `~/.local/share/dbdatakit-lab`; to keep it elsewhere, export `LAB_DIR=<folder>` in your shell
   profile once (every `lab.sh` command and the tools in `spike-tools/` read it), or give `--dir <folder>` to each command, which wins over
   `LAB_DIR`. `init` writes the settings and passwords, downloads the virtio drivers ISO and installs Packer's QEMU plugin and the
   Ansible collections:

   ```
   testenv/windows-domain/lab.sh init
   ```

   It ends with `Next: lab.sh preflight`.

5. Download the Windows Server 2025 evaluation ISO (English, 64-bit) from Microsoft's Evaluation Center and save it as
   `~/.local/share/dbdatakit-lab/iso/windows-server-2025.iso`, or point `WINDOWS_ISO` in `~/.local/share/dbdatakit-lab/lab.conf` at it.
   The ISO stays on your machine; never commit it.

6. Check the machine. This changes nothing, and each line it marks `FAIL` says what to do:

   ```
   testenv/windows-domain/lab.sh preflight
   ```

   On a ready machine every line starts with `ok` (a `warn` about chrony goes away in the next step), and the last line is
   `This machine is ready for the lab.`

7. Let `dc1` take its time from this machine. This asks for `sudo`, allows the lab's network in chrony and, when ufw is on, opens NTP on the
   lab's bridge:

   ```
   testenv/windows-domain/lab.sh host-time
   ```

8. Build the lab:

   ```
   testenv/windows-domain/lab.sh up
   ```

   `up` builds the Server Core image and the Desktop Experience image, makes the network and the VMs, runs the playbook and takes the snapshot
   `clean`. With `WINDOWS_UPDATES=false` each image build took about 25 minutes on a 24-thread machine. The Windows updates of
   `WINDOWS_UPDATES=true` add to that; how long they take is not measured. While Packer builds an image it prints a
   `vnc://127.0.0.1:59xx` address where you can watch the VM's screen. You can also run the steps one by one: `image`, `create`, `provision`,
   `snapshot`. Each one can be run again after a failure.

   A finished build looks like this:

   - The playbook's `PLAY RECAP` shows `failed=0` and `unreachable=0` for each VM.
   - The `wsl` role prints `srv1: WSL <version>, wslc <version>`.
   - `up` ends with `The lab is built:` and a table where each VM is `running` and has the snapshot `clean`:

     ```
     VM       state      role               address          image     snapshots
     dc1      running    domain_controller  192.168.150.10   core      clean
     srv1     running    domain_member      192.168.150.20   desktop   clean
     ```

## Run the spike in the lab

The spike package's own README (`C:\spike\README.md` once the package is in the lab) has the spike's steps. In the lab, `srv1` is the spike
machine and `dc1` is the second machine. The steps below are those steps with the lab's names, plus the commands that move files between the
VMs and this machine.

1. Put every VM back to the clean snapshot:

   ```
   testenv/windows-domain/lab.sh revert
   ```

2. Download the spike package: the artifact `dbdatakit-spike` of the latest successful run of the workflow "Sandbox wslc check (Windows
   Server 2025)" on `main` (the repository's Actions page, the run's Artifacts). GitHub keeps the artifact for 30 days; when the latest run
   is older, start the workflow on `main` with "Run workflow". Copy the package into the lab:

   ```
   testenv/windows-domain/lab.sh spike ~/Downloads/dbdatakit-spike.zip
   ```

   It unpacks the package to `C:\spike` on `srv1` and `dc1`, and fills in `spike.settings.psd1` with the lab's names: the domain, the
   service account, `SpnHost` = `spike-app.lab.test`, the second machine, `SqlServer` = `srv1.lab.test`, `IisUrl` = `http://srv1.lab.test/`
   and `LdapUser` = `spike-user`.

3. Open `srv1`'s screen and sign in as `LAB\Administrator` (the password is `lab_admin_password`, see "Passwords"):

   ```
   testenv/windows-domain/lab.sh console srv1
   ```

   Windows asks for Ctrl+Alt+Del first: send it from virt-viewer's "Send key" menu.

4. Open PowerShell as an administrator and check the machine:

   ```
   cd C:\spike
   .\spike.ps1 check
   ```

   It prints S01 and then `The machine is ready for the spike: .\spike.ps1 install`.

5. Install the spike's service, then run the checks. `run` asks for the service account's password, `spike_service_account_password`
   (`lab.sh credentials` prints it), and takes about fifteen minutes:

   ```
   .\spike.ps1 install
   .\spike.ps1 run
   ```

6. Run the checks from the second machine. Open `dc1`'s screen (`lab.sh console dc1`, or `cli1` when you added it) and sign in as
   `LAB\spike-user` with `spike_user_password`. If a menu (SConfig) opens, choose "Exit to command line (PowerShell)". Then run:

   ```
   C:\spike\remote-check.ps1 -Server srv1.lab.test
   ```

   The front answers on `srv1.lab.test`. The check of the container's own sign-in (S21) goes to `spike-app.lab.test`, the name in `SpnHost`.
   `dc1` has no browser, and `remote-check.ps1` does not need one. Copy `remote-results.zip` from `dc1` to `srv1` through this machine:

   ```
   testenv/windows-domain/lab.sh ansible dc1 -m ansible.builtin.fetch -a "src=C:/spike/remote-results.zip dest=$HOME/ flat=true"
   testenv/windows-domain/lab.sh ansible srv1 -m ansible.windows.win_copy -a "src=$HOME/remote-results.zip dest=C:/spike/remote-results.zip"
   ```

7. Restart `srv1` and do not sign in for five minutes:

   ```
   testenv/windows-domain/lab.sh ansible srv1 -m ansible.windows.win_reboot
   ```

   Then sign in on `srv1`'s screen as `LAB\Administrator` and, in PowerShell as an administrator, run `.\spike.ps1 after-reboot` in
   `C:\spike`.

8. Start the soak with `.\spike.ps1 soak` and leave the lab running for some days. Do not run `lab.sh revert`, `stop` or `snapshot` until the
   soak is over: each one stops `srv1`.

9. Gather the results with `.\spike.ps1 collect`, then copy them to this machine:

   ```
   testenv/windows-domain/lab.sh ansible srv1 -m ansible.builtin.fetch -a "src=C:/spike/results.zip dest=$HOME/ flat=true"
   ```

   Send back `~/results.zip`. `results.md` inside it lists each check with its result: `pass`, `fail`, `measured`, `skipped` or `error`.

10. Remove the spike with `.\spike.ps1 remove`, or put the lab back with `lab.sh revert`.

What the lab leaves out, so those checks say `skipped` or are missing from `results.md`:

- The lab has no PostgreSQL, so S20's PostgreSQL sign-in is skipped. CI signs in to a PostgreSQL with GSSAPI from a container on every run
  of the Shared CI job `kerberos-domain`, against testenv's Samba domain.
- The lab does not run `linux-check.sh` (S23, step 7 of the spike's README). CI runs it in the same job, against the Samba domain.

## The host service on srv1

The host service on Windows (`docs/host-service.md`, "On Windows, in the VM keeper's VM") runs on `srv1`: the keeper's VM needs Hyper-V in `srv1` and the memory for it (`srv1` with 14 GB and a keeper's VM of 4 GB; run `ssas1` and `cli1` at another time). The steps, from `srv1` as
`LAB\Administrator`:

1. Take a snapshot of the lab (`lab.sh snapshot NAME` starts every VM again, `cli1` and `ssas1` too: stop them with `lab.sh stop cli1 ssas1`).
2. Install Scoop on `srv1` as an administrator (`irm https://get.scoop.sh` with `-RunAsAdmin`), and the host's Windows package from the release
   (`scoop install -g <the release's dbdatakit.json>`). To check a build that is not released, make a release as CI's job `vm-inputs` does
   (`dist/tests/sign_release.py trust` for a test trust; the host image `dist/images/Dockerfile.host` from a program published with
   `-p:ReleaseTrustFile=<the test trust>`, and the services' images, saved together with `docker save` as the images' archive;
   `DbDataHost/scripts/package.sh` for `linux-x64` and, with `--rid win-x64 --release-trust <the test trust>`, for Windows; `images.json` written by
   `dist/release_images.py write` with the digest each image has in the archive's `index.json`, the host image's among them; `SHA256SUMS`;
   `dist/tests/sign_release.py sign` over the zips, `images.json`, `SHA256SUMS` and each image), bind its manifest with `dist/dist.py bind --meta DbDataHost/dist.json --version <version> --sums <SHA256SUMS> --base-url http://192.168.150.1:8099
   --out <folder>`, and serve the files and the manifest from this machine (`python3 -I -m http.server 8099 --bind 192.168.150.1`, a folder with
   `dbdatakit/v<version>/<each file>` and the manifest) for `scoop install -g http://192.168.150.1:8099/<manifest>`.
3. Make a certificate for `srv1.lab.test` with `New-SelfSignedCertificate -Subject CN=srv1.lab.test -DnsName srv1.lab.test,srv1 -CertStoreLocation Cert:\LocalMachine\My`,
   write `C:\ProgramData\DbDataKit\host.yaml` as the page's example with `front:` naming it, and run `dbdatakit service install` with the images'
   archive and no `--release`, which takes the release beside the installed program. A file `--ignition` names that gives the VM's user `core` an SSH key lets
   `ssh core@<the VM's address>` (`dbdatakit vm status`) edit the Gateway's `/etc/dbdatakit/gateway/config/server.yaml`.
4. Add `identity: { windows: { enabled: true } }` to that file and run `Restart-Service DbDataKit`.
5. From `dc1`, sign in as `LAB\spike-user`: `spike-tools/front-sign-in.ps1` through `Invoke-AsDomainUser.ps1` (`Invoke-AsDomainUser -User spike-user -Domain LAB
   -Password ... -CommandLine 'powershell.exe -File C:\ctr8\front-sign-in.ps1'`), then `klist` in the same session shows the ticket for `HTTP/srv1.lab.test`.
   Read the person at the home with `docker exec -i dbdatakit-state psql -U postgres -d dbdatakit` in the VM (the tables of
   `dbdatakit_gateway_main_identity`: `account`, `credential`, `external_membership`).
6. `Restart-Computer` on `srv1` and wait: the service, the VM and the services come back with nobody signed in. `Stop-Service DbDataKit` takes under a
   minute, and `dbdatakit service uninstall` (or `scoop uninstall -g dbdatakit`) removes the service and keeps the VM.

A command of `dbdatakit` that a WinRM session starts reads its standard input to the end when the input is not a terminal: start it with its input
redirected from a file, or it waits.

## The ODBC proxy on srv1

A Runner task reads a source through the ODBC proxy (`docs/odbc-proxy.md`, "Reading through the proxy"). The trust policy decides who may read a source; the lab tool below stands in for the console as the suite's authority. The check reads the lab's SQL Server through the proxy's Windows service:

1. Install the proxy on `srv1` with Scoop as an administrator, from its release (`scoop install -g <the release's dbdatakit-proxy-x64.json>`); for a build that is not released, pack it (`DbDataOdbcProxy/scripts/package.sh win-x64 <version> <folder>`, `SHA256SUMS`), bind it (`dist/dist.py bind --meta DbDataOdbcProxy/dist-x64.json ... --base-url http://192.168.150.1:8099`) and serve it from this machine as for the host service. The service is `DbDataOdbcProxy64`; its Flight listener is `flight_listen` of `C:\ProgramData\DbDataKit\proxy-x64\server.yaml` (7881).
2. Let the service sign in to SQL Server: `CREATE LOGIN [NT SERVICE\DbDataOdbcProxy64] FROM WINDOWS`.
3. Write the source `C:\ProgramData\DbDataKit\proxy-x64\sources\sales.yaml` (`engine: odbc`, `access: readonly`, `connection_string: 'Driver={ODBC Driver 17 for SQL Server};Server=localhost;Database=master;Trusted_Connection=yes'`, and `tls: { trust_server_certificate: true }`, since the lab's SQL Server has a certificate of its own making).
4. Admit the proxy into a lab suite: `testenv/windows-domain/odbc-proxy-read` holds the tool (a console project with `Program.cs.txt` as its `Program.cs` and references to `DbDataKit.Runner.Connectors` and `DbDataOdbcProxy`). On `srv1`, as an administrator, stop the service, run `harness.exe admit C:\ProgramData\DbDataKit\proxy-x64 <the proxy's instanceId>` and start the service. `srv1` has no .NET SDK: on a machine with the repository, copy `Program.cs.txt` and `harness.csproj.txt` to a folder as `Program.cs` and `harness.csproj` (with `<the repository>` replaced by its path), run `dotnet publish -c Release -r win-x64 --self-contained true -o out`, and copy `out` to `srv1` with the two scripts. The tool is the suite's authority for the check: it gives the proxy a suite certificate of the group `lab`, makes three callers in `lab-callers` beside it (a Runner of the group `lab`, one of the group `other` and a Gateway of the group `lab`), and publishes a policy in which the Runner group `lab` reads `sales` and the Gateway group `lab` reads `budget`. The policy lists the proxy as joined under the name `srv1`, with its Flight listener at `https://srv1.lab.test:7881`, as a console lists the proxies that joined it.
5. On `srv1` run `.\Run-Tool.ps1 read srv1 sales` (`Run-Tool.ps1` runs the tool as a scheduled task of SYSTEM, and prints what it wrote; see the next section). It opens a connection that names the proxy only as `proxy: srv1` through the Runner's connector runtime, which finds the proxy's address in the policy, reads `sys.objects`, and shows what is refused: a proxy name no proxy joined under (`odbc-proxy-unknown`), a proxy that is not on the outbound list, a runner with no suite certificate, a write, and a Runner of the group `other`, which the policy does not list (`not-allowed`, naming the source and the group).

### Analysis Services through the proxy

A source of the proxy whose engine is `ssas` reads `ssas1` as the account the proxy runs as (`docs/odbc-proxy.md`, "Analysis Services through the proxy"). Steps on `srv1`, after the Analysis Services setup above and with the proxy installed and the tool in place as in the section before. `lab.sh start ssas1` starts the server and `lab.sh stop ssas1` stops it afterwards. `Use-ProxyAccount.ps1` and `Run-Tool.ps1` are in `odbc-proxy-read/`; copy them to `srv1` beside the tool.

1. Run the proxy's service as the domain account of the role (`LAB\ssas-proxy` reads): `.\Use-ProxyAccount.ps1 -Account ssas-proxy -PasswordFile <a file that holds only the password in the lab's `ssas_user_password`>`. It stops the service, gives the account the right to sign in as a service (a snapshot revert loses it), removes the proxy's data folder and makes it again for that account alone (SYSTEM, Administrators and the account, the account as owner), gives the account the logs folder, sets the service's account with `sc.exe config`, starts the service once so it makes its keys, stops it, and prints the proxy's instance id. The proxy refuses to start on a folder that another account may write or that an account it does not know holds, and it keeps its keys for the account it runs as, so each account starts on a new folder and is admitted again.
2. Write `sources\budget.yaml` in the data folder (`C:\ProgramData\DbDataKit\proxy-x64`) with `engine: ssas`, `access: readonly` and `connection_string: 'Data Source=ssas1.lab.test;Catalog=qis_budget'`, admit the proxy as in the section before (`harness.exe admit C:\ProgramData\DbDataKit\proxy-x64 <the instance id>`) and start the service.
3. Run `.\Run-Tool.ps1 ssas srv1 budget`. It runs the tool as a scheduled task of SYSTEM: a command that WinRM starts has no user profile, and the tool cannot load its caller's certificate key there (`Access denied`). The tool acts as the Gateway of the group `lab`, which the policy lets read `budget`. It finds the proxy `srv1` in the policy, runs a DAX query through the Gateway's executor (`ProxySsasExecutor`), and sends a TMSL command, an XMLA command, a DMV query, a DAX query and `EVALUATE 'Budget'`.
4. For the next role, run step 1 with `-Account ssas-processor` or `-Account ssas-dbadmin`, then steps 2 and 3. To put the proxy back on its own account, run `.\Use-ProxyAccount.ps1 -Account 'NT SERVICE\DbDataOdbcProxy64'`.

What the roles give, as the check showed it:

| Account | What the check showed |
| --- | --- |
| `ssas-proxy` (read) | The DAX query counts 12 rows of `Budget` (about 5 seconds the first time, since the proxy asks the server what the account may do), `EVALUATE 'Budget'` reads the 12 rows, and the DMV query and `EVALUATE ROW("x", 1)` run. The TMSL command is refused with `not-a-query`: `The ODBC proxy runs a DAX, MDX or DMV query on an Analysis Services source, and this statement is not one: it is a TMSL command, which can process or change a model.` The XMLA command is refused the same way, with `it is an XMLA command`. |
| `ssas-processor` (read and process), `ssas-dbadmin` (administrator) | Every query is refused with `read-only` before it runs: `The source 'budget' signs in to Analysis Services with an account that may process or change the database, and the ODBC proxy serves only an account that can read: give the source a role that reads.` The TMSL and XMLA commands are refused with `not-a-query`, since the statement is checked first. |

## Passwords

`lab.sh init` makes six passwords and keeps them in `~/.local/share/dbdatakit-lab/secrets.yml`, which only your account can read. The file is
never in the repository. `lab.sh credentials` prints it.

| Name in the file | What it is |
| --- | --- |
| `lab_admin_password` | The local Administrator of every VM, and on `dc1` the domain's `LAB\Administrator` |
| `lab_safe_mode_password` | The directory services restore mode password of the domain controllers |
| `spike_service_account_password` | `LAB\svc-dbdatakit` |
| `spike_user_password` | `LAB\spike-user` |
| `ssas_service_account_password` | `LAB\svc-ssas` |
| `ssas_user_password` | Every test user of Analysis Services (`LAB\ssas-reader` and the others in "Analysis Services") |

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

## Repeat a check

`.\spike.ps1 run` asks for the service account's password at the console, so it cannot run over a plain WinRM command. The scripts in `spike-tools/`
run a phase as a scheduled task of `LAB\Administrator` on `srv1` and answer that prompt from `secrets.yml`. They need `pywinrm` (installed in step 2)
and read the lab's folder from `LAB_DIR`:

```
export LAB_DIR=~/.local/share/dbdatakit-lab
python3 -I testenv/windows-domain/spike-tools/spiketask.py start 192.168.150.20 run -Only "'S05'"
python3 -I testenv/windows-domain/spike-tools/spiketask.py wait 192.168.150.20 run 300
python3 -I testenv/windows-domain/spike-tools/spiketask.py log 192.168.150.20 run 40
```

`bench.py` repeats one check: it restarts `srv1`, waits for the service's session, runs the check, and writes one line per repetition to
`bench-<label>.jsonl` in `SPIKE_BENCH_OUT` (the current folder when it is not set). A run that does not finish in seven minutes counts as hung, and its
line holds the state of the service. S04 hangs only after the checks that use the session have run, so repeat it with them:

```
SPIKE_BENCH_OUT=~/bench python3 -I testenv/windows-domain/spike-tools/bench.py wslc305 \
  "S04:S02,S06,S07,S08,S09,S10,S11,S13,S14,S15,S17,S04" 5
python3 -I testenv/windows-domain/spike-tools/summ.py wslc305
```

Run it in the background (`nohup`): five hung repetitions take about 45 minutes. To compare wslc versions, install the other version's MSI on `srv1`,
restart it, run `.\spike.ps1 install`, and repeat. `sessions-left.json` in `C:\ProgramData\DbDataKitSpike` survives a restart of Windows and keeps S05
from restarting WSLService; move it aside before repeating S05.

## The parts

| File | What it does |
| --- | --- |
| `lab.sh` | Checks the machine, builds the images, makes the network and the VMs from `lab.conf`, writes the Ansible inventory, runs the playbooks, takes and reverts snapshots |
| `packer/windows-server.pkr.hcl` | Builds one generalized image of one edition (`edition`: `core` or `desktop`) from the ISO: Windows Setup with `autounattend.xml.pkrtpl`, the virtio drivers, the QEMU guest agent, Windows updates, then sysprep with `clone-unattend.xml.pkrtpl` |
| `packer/guest/` | The scripts the image build runs inside Windows: the first sign-in, the virtio and QEMU guest tools, Windows Update, sysprep |
| `ansible/site.yml` | Runs each role on the VMs whose role or feature names it |
| `ansible/spike.yml` | Copies the spike package to the VMs with the features `spike` and `spike_remote` |
| `ansible/ssas-reset.yml`, `ansible/ssas-check.yml`, `ansible/ssas-suite.yml` | The playbooks of `lab.sh ssas-reset`, `ssas-check` and `ssas-suite` |
| `spike-tools/` | Python scripts that run a spike phase as a scheduled task on `srv1` (`spiketask.py`) and repeat one check with a restart of `srv1` before each run, recording whether it hung (`bench.py`, `summ.py`) |

Each role of the playbook works on its own, so another playbook can use it on VMs made from the same image:

| Role | What it does |
| --- | --- |
| `base` | Turns off WinRM's Basic authentication and unencrypted traffic, names the computer after its inventory name, gives drive C the whole disk |
| `domain_controller` | Makes the forest on the first domain controller, or joins another one to the domain; sets DNS forwarding to the lab's network and the time source |
| `domain_member` | Points DNS at the domain controllers and joins the domain |
| `spike_identity` | Makes the spike's service account with AES keys and its SPN, the test user and group, the DNS name `spike-app` (the settings' `SpnHost`), and lets the test group sign in at the domain controllers. Each name in `spike_identity_front_names` gets a DNS name for the spike's machine and an `HTTP/` SPN on that machine's computer account, for a front reached by a name of its own |
| `wsl` | Turns on the Windows features `Microsoft-Windows-Subsystem-Linux` and `VirtualMachinePlatform` and restarts when Windows asks, installs WSL from the MSI named in `wsl_msi` (the 3.0.5 x64 release of github.com/microsoft/WSL by default), restarts, and checks for WSL 3.0.5 or later and wslc |
| `sql_server` | Installs SQL Server Express as the default instance, opens port 1433, makes the Windows logins, and registers SQL Server's SPNs when the service did not |
| `iis_windows_auth` | Installs IIS and makes the default site sign people in with Windows authentication only |
| `ssas_identity` | Makes the Analysis Services service account with its `MSOLAPSvc.3` SPNs, the test users and their groups (delegated to the domain controller) |
| `ssas_scripts` | Puts the helper script and `roles.json` in `C:\lab\ssas`; the two roles below use it |
| `ssas` | Downloads SQL Server Developer's media, installs Analysis Services under the service account, opens port 2383, and resets the model and the roles |
| `ssas_client` | Puts ADOMD.NET and the scripts that sign in as the test users (`Check-Connection.ps1`, `Test-Roles.ps1`, `Run-Suite.ps1`) on the machine with the feature `ssas_client` |
| `spike_package` | Unpacks the spike package and fills in its settings |

## When something fails

Each `lab.sh` command except `init`, `host-time`, `destroy`, `status`, `console` and `credentials` writes what it prints to a log in
`~/.local/share/dbdatakit-lab/logs/`, named by the time and the command, such as `20261210-093000-up.log`. An image build also writes
Packer's detailed log beside it (`20261210-093000-packer-core.log`). `lab.sh` replaces every password of `secrets.yml` with its name, on the
screen and in the logs, so the logs can be sent as they are. When a command stops with an error, its last line names the log.

What to send back when a step fails:

- **`lab.sh preflight`**: its output.
- **`lab.sh up`, `image`, `create`, `provision` or `spike`**: the log the last line names, the Packer log beside it when the image build
  failed, the output of `lab.sh status`, and a screenshot of the VM's screen (`lab.sh console <vm>`) when a VM does not answer.
- **A role of the playbook**: the log; the failed task's name and message are just above `PLAY RECAP`. To see more, run that part again with
  more detail: `lab.sh provision --limit srv1 -vvv`.
- **`spike.ps1`**: run `.\spike.ps1 collect` anyway and send `results.zip` (step 9 of "Run the spike in the lab"). The service's log is
  `C:\ProgramData\DbDataKitSpike\logs\service.log` on `srv1`; `collect` puts it in `results.zip`.

Failures and their fixes:


- **Packer waits for WinRM for a long time.** Open the `vnc://` address Packer printed. Windows Setup stops on a screen when it cannot read
  `autounattend.xml` or cannot see the disk. A disk that does not show up means the virtio drivers' folder is wrong for this Windows: set
  `VIRTIO_WINDOWS` in `lab.conf`.
- **`lab.sh create` or `start` says a VM does not answer on port 5985.** Look at its screen with `lab.sh console <vm>`. The first start after
  the image takes a few minutes while Windows finishes sysprep.
- **The playbook stops.** Fix the cause and run `lab.sh provision` again; each role checks what is already done.
- **The `wsl` role says WSL is older than 3.0.5 or wslc is missing.** Download a newer WSL MSI from github.com/microsoft/WSL/releases and run
  `lab.sh provision -e wsl_msi=https://github.com/microsoft/WSL/releases/download/<version>/<file>.msi`.
- **`wsl.exe` on `srv1` answers "The Windows Subsystem for Linux is not installed" to every command, `--install` included.** On Windows Server
  2025 `wsl.exe` is a stub until WSL is installed from its MSI, which the role does. The Windows features it needs must be on first; a
  `provision` that stopped before the `wsl` role's first task leaves them off, so run `lab.sh provision` again.
- **WSL says virtualization is not available.** Nested virtualization is off on this machine (step 3 of "Build the lab"), or `srv1`'s CPU mode
  is not `host-passthrough`.
- **Kerberos fails with a clock skew error.** `dc1` cannot reach this machine's chrony: run `lab.sh host-time`, then on `dc1`
  `w32tm /query /status` shows where it takes its time from.
- **SQL Server's download is slow or blocked.** Download `SQLEXPR_x64_ENU.exe` on this machine, set its path in `SQL_SERVER_PACKAGE` in
  `lab.conf`, and run `lab.sh provision` again. The small SQL Server installers (`SSEI`) are not used: when Microsoft stops supporting a
  version, it shows a message in a window that no one sees, and the playbook waits for it without end. `winget` cannot be used either: on
  Windows Server 2025 it fails opening its package index with `0x8a15000f`.
- **Setup of Analysis Services fails or is stopped after 40 minutes.** The error shows the end of setup's `Summary.txt`; the whole log is in
  `C:\Program Files\Microsoft SQL Server\160\Setup Bootstrap\Log` on `ssas1`. A download that fails the SHA-256 check means `SSAS_ISO_SHA256` and `SSAS_ISO_URL`
  in `lab.conf` do not match. Run `lab.sh provision --limit ssas1` again after the fix; the media is downloaded again only when the file is missing or its
  hash differs.
- **`ssas-check` says a user got a different result than its role gives.** The message lists each user's result. Run `lab.sh ssas-reset` first: a run of the
  suite replaces the database and with it the roles, and a database with no roles refuses every user but the administrators.
- **`lab.sh create` or `start` says `Cannot access storage file '.../dc1.qcow2' (as uid:64055 ...): Permission denied`.** QEMU runs as the user
  `libvirt-qemu`, and it has to pass through every folder on the way to `POOL_PATH`. A folder that only you can enter, such as a mounted disk's
  top folder that is `drwx------`, stops it, whatever the pool folder allows. Give `libvirt-qemu` the right to pass through that one folder:

  ```
  setfacl -m u:libvirt-qemu:x /mnt/data
  ```

  The entry lets `libvirt-qemu` enter `/mnt/data` and read nothing in it, and `setfacl -x u:libvirt-qemu /mnt/data` removes it. Then run
  `lab.sh create` again; the images and the VMs it already made are kept.
- **The spike service cannot start its session and logs `0x8007271D` over and over.** Something listens on one of the ports wslc publishes on
  the host's loopback (18490 to 18493), such as a `netsh interface portproxy` rule on `0.0.0.0:18492`. Every failed attempt leaves a `wslcsession`
  process. Remove the rule (`netsh interface portproxy delete v4tov4 listenport=18492 listenaddress=0.0.0.0`) and the next attempt starts the
  session; forward from a different port when you need to reach a published port from another machine.
- **An image build stays on its provisioning step for hours and prints nothing.** The virtio guest tools reset the VM's network card, which cuts
  the connection of any command that is running. The build starts them as a scheduled task and restarts the VM; the task's log is
  `C:\lab\guest-tools.log` in the VM, and a build that gets past the restart prints it. When it does not get past, open the `vnc://` address
  and read that file.
