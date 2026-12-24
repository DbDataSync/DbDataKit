# The container spike

The spike checks, on a real Windows server, what running the suite's services as Linux containers through wslc depends on: a wslc session kept by
a Windows service under a virtual account, a volume and a user per service, a Windows front on HTTP.sys with Windows sign-in, and Kerberos inside a
container. It installs one Windows service, runs each check in order, and writes every result into one file, `results.zip`, to send back.

The spike is a test: nothing in it is used by the suite's services. `.\spike.ps1 remove` takes away everything it installed.

## What you need

- A domain-joined Windows Server 2025 (or 2022) with virtualization enabled, WSL 3.0.5 or later (`wsl --install --no-distribution`, then a
  restart) and an administrator account. The package carries its images, so the machine does not need to reach a container registry.
- A second domain-joined Windows machine on the same network, with a browser, signed in as an ordinary domain user.
- A service account in the test domain with a password you know and AES enabled (`msDS-SupportedEncryptionTypes` = 24), and an SPN registered
  on it for S21 only, the Negotiate endpoint in the container on port 18492: `setspn -S HTTP/spike-app.test.example.com svc-dbdatakit`. That
  name (`SpnHost` in the settings) is a DNS A record of its own that points to the spike machine; a CNAME does not work, because Windows asks for
  the SPN of the name a CNAME points to.
- The front needs no SPN of its own when the second machine uses the spike machine's own name: HTTP.sys decrypts the ticket with the computer
  account, whose `HOST` SPN covers `HTTP/<the machine's name>`. To reach the front by another name, register that name on the computer account:
  `setspn -S HTTP/front.test.example.com SPIKE01$`.
- Optional, each check is skipped when its setting is empty: a SQL Server with a login for the service account, a PostgreSQL with GSSAPI, an IIS
  site with Windows authentication, and a Linux machine with Docker.

## Steps

1. Unzip the package on the spike machine, for example to `C:\spike`. Open PowerShell as an administrator in that folder.
2. Fill in `spike.settings.psd1`: the domain, the service account's name, `SpnHost` (the name with the SPN on the service account, for S21) and
   the optional servers. The password is not written there;
   step 5 asks for it.
3. Check the machine. This changes nothing:

   ```
   .\spike.ps1 check
   ```

4. Install the spike's service. It takes a few minutes the first time, while the service loads the images into its wslc session:

   ```
   .\spike.ps1 install
   ```

5. Run the checks. It takes about fifteen minutes, asks once for the service account's password, and prints one line per check:

   ```
   .\spike.ps1 run
   ```

   The service restarts itself and WSL during the run (S04, S05) and fills the session's memory on purpose (S12).
6. On the second machine, as a domain user (not elevated), unzip the same package and run:

   ```
   .\remote-check.ps1 -Server spike01.test.example.com
   ```

   Give the spike machine's own full name (or a front name registered on its computer account), not `SpnHost`. Copy the `remote-results.zip`
   it makes beside `spike.ps1` on the spike machine.
7. Optional, on the Linux machine with Docker, from the unzipped package:

   ```
   ./linux-check.sh --realm TEST.EXAMPLE.COM --account svc-dbdatakit --spn-host linuxhost.test.example.com --sql sql.test.example.com
   ```

   With `--spn-host`, it waits while you open `http://linuxhost.test.example.com:18492/whoami` from a domain machine. That name needs an SPN on
   the service account too, and must resolve to the Linux machine. Copy the `linux-results.tar.gz` it makes beside `spike.ps1` on the spike machine.
8. Restart the spike machine and do not sign in for five minutes. Then sign in and run:

   ```
   .\spike.ps1 after-reboot
   ```

9. Start the soak and leave the machine running for some days:

   ```
   .\spike.ps1 soak
   ```

10. Gather everything into `results.zip` beside `spike.ps1`, and send that file back:

    ```
    .\spike.ps1 collect
    ```

    `results.md` inside it lists each check with its result.
11. Remove the spike:

    ```
    .\spike.ps1 remove
    ```

    `remove` deletes the data folder only after the wslc sessions' disks in it are released. A session whose end did not return (S25 records
    when) has a virtual machine that Windows did not stop: its worker process (`vmwp.exe`) has exited, but the system still holds the machine
    and its disks, and WSLService cannot stop either. Only a restart of Windows releases them. When the service reported such a session,
    `remove` waits 60 seconds, then leaves that session's storage folder in place, names it and removes everything else; delete the folder
    after the restart. Files that a process of the spike still holds because it waited on that session are left and named too. A disk
    still held in any other folder stops `remove`, which names what holds it and leaves the data folder in place. The service lists the
    sessions it left in its status and in `sessions-left.json` in its data folder; while there is one, S04 and S05 do not restart WSLService,
    which cannot stop then, and their records say so. A killed process of the service does not end its session, which keeps its name until
    WSLService restarts; while a session is left, the service's next process takes the next name and folder instead (S04 records it as
    `killed: the new process took the next session`).

## The checks

Each check writes a record with one of these results:

- `pass`: what it checks holds.
- `fail`: it ran, and what it checks did not hold.
- `measured`: it records what it found, which is the result.
- `skipped`: a setting it needs is empty, or the run had `-NoDomain`.
- `error`: it could not run, and the record says why.

| Id | Checks | Runs in |
| --- | --- | --- |
| S01 | The machine: Windows, WSL and wslc, the domain, virtualization, Defender | `check`, `run` |
| S02 | A session from the spike's service under a virtual account, with its data folder's access list | `run` |
| S03 | The service started at boot with nobody signed in | `after-reboot` |
| S04 | The service's process restarted and killed: whether the containers survived and the session came back | `run` |
| S05 | `wsl --shutdown` and a restart of `WSLService`: the session's end is seen and it comes back | `run` |
| S06 | Two service images with different users: each container runs as its image's user | `run` |
| S07 | A volume per service, owned by the image's user, kept across a session restart, apart from the other service | `run` |
| S08 | A host folder mounted for configuration: both directions, owner and mode inside, small-file speed | `run` |
| S09 | Two containers over container networking by name, and over a Unix socket on a shared volume | `run` |
| S10 | A folder per run: a volume per run (twenty times), and a socket in a per-run host folder | `run` |
| S11 | A container's capabilities, seccomp, AppArmor, `no_new_privs`, root, and setuid files | `run`, `linux-check.sh` |
| S12 | One container exhausting the session's memory | `run` |
| S13 | Host loopback: a container reaches a listener on the host's 127.0.0.1, and what else it reaches | `run` |
| S14 | Outbound: DNS, TCP to the domain controllers, SQL Server and a web address, and the proxy | `run` |
| S15 | The front: a signed header with the client's address, and an unsigned request to the container's port | `run` |
| S16 | The front with Windows sign-in from the second machine: Kerberos, NTLM, the person and their SIDs | `remote-check.ps1` |
| S17 | Throughput through the front and directly: a download and an HTTP/2 gRPC stream | `run`, `remote-check.ps1` |
| S18 | The client address a container sees on a port wslc publishes, from the second machine | `remote-check.ps1` |
| S19 | A keytab made from the service account's password in a container, `kinit -k`, and the ticket's encryption type | `run` |
| S20 | With that ticket from .NET in the container: SQL Server, PostgreSQL, HTTP Negotiate, LDAP `tokenGroups` | `run` |
| S21 | A Negotiate endpoint in a container accepting a person's ticket for `HTTP/<SpnHost>` (the SPN on the service account), with groups from LDAP | `run`, `remote-check.ps1` |
| S23 | S19 to S21 under Docker on Linux | `linux-check.sh` |
| S24 | The soak: health, clock difference and memory, every minute | `soak`, `collect` |
| S25 | The host channel, in a second wslc session with host loopback off: a relay the service starts in each container, two container networks, and a run on its own volume reaching the Runner through the service | `run`, and `spike-probe host-check` under Docker |

## What install changes on the machine

- The Windows service `DbDataKitSpike`, running as `NT SERVICE\DbDataKitSpike` and started at boot. The service manager restarts it five seconds
  after it stops unexpectedly.
- The folder `C:\ProgramData\DbDataKitSpike`: the program, the images, the wslc sessions' data (`WslcData`, and `WslcData-s25` for S25's
  session), the results, the service's log and its settings. Only SYSTEM, the administrators and the service's account can open it.
- URL reservations for HTTP.sys on ports 18480 (the front), 18443 (the front with TLS) and `localhost:18481` (the control port `spike.ps1` uses).
- A self-signed certificate in `LocalMachine\My`, bound to port 18443, unless `CertificateThumbprint` names one of your own.
- Inbound firewall rules in the group "DbDataKit spike": the front's two ports, and the ports wslc publishes for the first service (18490 to
  18492) and the second (18493), which the second machine reaches.

## When a check fails

- The record of each check is in `C:\ProgramData\DbDataKitSpike\results`, and what the probe printed inside the container is in its `raw`
  folder.
- The service writes its log to `C:\ProgramData\DbDataKitSpike\logs\service.log`.
- `.\spike.ps1 run -Only S07,S10` runs those checks again.
- `.\spike.ps1 install` again removes the service and installs it afresh. The results stay.

## How CI runs the spike

The workflow "Sandbox wslc check" (`sandbox-wslc.yml`) runs the spike on GitHub's Windows Server 2025 runner. It builds the images on Linux, makes
the package, and runs `spike.ps1 install -NoDomain`, `run -NoDomain`, `collect` and `remove`. The runner has no domain and no second machine, so
S03, S16, S18 to S23 and the soak do not run there. The run's artifacts hold the package (`dbdatakit-spike`) and the results
(`dbdatakit-spike-results`). The package to send to a test domain is that artifact. The Linux job that builds the images runs S25 under Docker
(`spike-probe host-check` on the runner itself, with Docker's command line in place of wslc), and its record is the artifact `spike-s25-linux`.

The Shared CI job `kerberos-domain` (`shared-ci.yml`) runs `linux-check.sh` against a Samba AD domain controller (testenv's profile `samba-ad`), so
S19, S20 (PostgreSQL, HTTP and LDAP) and S21 run in a container on every run of that job. A pull request runs it when it changes the Kerberos
library, the connections, the identity module, testenv's `samba-ad` or the spike's files. Its records are the artifact
`spike-linux-results`.

## Building the package yourself

From the repository, on Linux with Docker:

```
Shared/tests/DbDataKit.Containers.Spike/package/images/build-images.sh /tmp/spike-images.tar
```

Then on Windows, with the .NET SDK:

```
Shared\tests\DbDataKit.Containers.Spike\package\make-package.ps1 -Images C:\temp\spike-images.tar -Out C:\spike -Zip C:\dbdatakit-spike.zip
```
