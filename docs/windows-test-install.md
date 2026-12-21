# Testing the suite on a Windows test server

How to run every DbDataKit service on one Windows machine under the host service, then check that each one does its main job. Use a test
machine, not a live install. Each check in step 4 is pass or fail. If one fails, write down what happened: it becomes a new row of open
work, and the rest of the checks still count.

On Windows the host service is the Windows service `DbDataKit`. It runs the suite in a Linux VM on the machine's Hyper-V, which the VM keeper
makes, and the host in the VM starts the four services' containers and joins them to the console
([host-service.md](host-service.md#on-windows-in-the-vm-keepers-vm)).

**What CI already proves.** `DbDataHost/tests/check-vm.ps1` boots the keeper's VM on Hyper-V on a Windows runner, starts the console, the Gateway
and the Runner in it, runs a sandboxed task, upgrades the VM's system, rolls it back and checks the services kept their data. Steps 1 to 3 below
are the same install by hand. Step 4 is what CI does not check yet: that each service does its main job.

## 0. What you need

- Windows with the Hyper-V role, and an elevated PowerShell. A Windows VM needs nested virtualization from its hypervisor (on ESXi, "Expose
  hardware assisted virtualization to the guest OS").
- The host's Windows program, published from a checkout into `C:\host`:
  `dotnet publish DbDataHost/src/DbDataHost -c Release -r win-x64 --self-contained -o C:\host`.
- The host's Linux release, `dbdatakit-v<version>-linux-x64.zip`, and its `images.json`, from the suite release under test.
- The pinned Hyper-V image of Fedora CoreOS, which `python -I DbDataHost\tests\fetch_os_image.py fedora-coreos <version> C:\os-images hyperv` downloads and checks
  ([vm-keeper.md](vm-keeper.md#the-operating-system-images)).
- A settings file for the host in the VM, `vm-host.yaml`, naming the four services' images from `images.json` and a state container
  ([host-service.md](host-service.md#the-settings-file)).
- A SQL Server the machine can reach (Express or Developer is enough), with a login that can create a database. Step 4 uses it.
- A browser that can register a passkey (Windows Hello, a security key or a phone).

## 1. Install

```powershell
cd C:\host
.\dbdatakit service install --os fedora-coreos --os-version <the pinned version> --image C:\os-images\fedora-coreos-<version>-hyperv.vhdx `
  --release .\dbdatakit-v<version>-linux-x64.zip --host-settings .\vm-host.yaml --cpus 4 --memory-mib 8192 --data-gib 100
```

It makes the VM, registers the Windows service `DbDataKit` and starts it. The host in the VM pulls the images, starts the state database and the
services, and joins the Gateway, the Runner and the Workspace to the console; this takes some minutes.

**Pass:** `dbdatakit status` lists the VM as running and the console, the Gateway, the Runner and the Workspace as `running, healthy`.

## 2. Sign in

Open the setup link (`https://localhost:7800/invite#<code>`) in a browser on the machine and register a passkey: you are the first administrator. The
browser warns about the certificate, because the console made a self-signed one. Accept it for `localhost`. The link works once and ends after 24 hours.
Make it with `dbdatakit setup link --url https://localhost:7800`, which the host passes to the console in the VM. <!-- retired-name-ok: the host's pass-through -->

To open the console from another machine, use the machine's name instead of `localhost` both in that command and in the browser.

**Pass:** you are signed in and the console shows its home page.

## 3. Check the servers

```powershell
dbdatakit status
```

`dbdatakit instance list`, which the host passes to the console, lists the servers the console knows. <!-- retired-name-ok: the host's pass-through -->

In the console, open **All servers** (under **Servers** in the navigation). **Setup** (under **Settings**) lists the first steps and ticks each one off by what the console actually has.

**Pass:** the three servers are listed as answering, with the same version, and all four services are `running, healthy`.

## 4. One task per service

Make a demo database first (in SSMS or `sqlcmd`):

```sql
CREATE DATABASE demo;
GO
USE demo;
CREATE TABLE dbo.customers (id int PRIMARY KEY, name nvarchar(100) NOT NULL, country nvarchar(2) NOT NULL);
CREATE TABLE dbo.orders (id int PRIMARY KEY, customer_id int NOT NULL REFERENCES dbo.customers(id), ordered_on date NOT NULL, amount decimal(10,2) NOT NULL);
INSERT dbo.customers VALUES (1, N'Ada', N'GB'), (2, N'Grace', N'US'), (3, N'Linus', N'FI'), (4, N'Margaret', N'US');
INSERT dbo.orders VALUES (1, 1, '2026-01-05', 120.00), (2, 2, '2026-01-06', 75.50), (3, 2, '2026-02-01', 210.00), (4, 3, '2026-02-03', 15.25), (5, 4, '2026-03-10', 99.99);
CREATE DATABASE demo_target;
```

Each task below names where its full description lives. The console's **Docs** has the same pages.

| # | Service | Task | Pass when | Details |
| --- | --- | --- | --- | --- |
| 4.3 | Gateway | Add `demo` as a `sqlserver` data source (the Gateway's **Data sources** screen, or `server.yaml` as the Gateway README describes) open to everyone for this test (`everyone: true`; a source that names no group and is not open is refused), make a service account and a token for it on the Gateway's identity home screens, and query it | `dbdatakit-gateway query run --insecure --address <the Gateway's Flight address> --user <account> --datasource demo --sql "SELECT count(*) FROM dbo.orders"`, run from a checkout's build with the token typed when it asks, prints 5 | `DbDataGateway/README.md` ("Quick start", "Data sources") |
| 4.5 | Workspace | Open the Workspace from **Servers**, make a project `hello` of kind **app**, and edit, commit and merge a file of a workspace of `hello` | the commit is on the project's main branch | `DbDataWorkspace/README.md` |
| 4.6 | Runner | Open the Runner from **Servers** and look at its packages, channels and runs | the Runner's pages open and say what it serves (none yet) | `DbDataRunner/README.md` |

### 4b. Build and Sync authored in the Workspace

A build project (SQL models) and a sync project (replications) are authored in the Workspace and published to the Runner, which runs them. The
Workspace server runs Build's engine in its own process for a build project, and the `dbdatasync` program the package installed for a sync
project's checks and builds.

The console publishes a build to the Runner as you, so you need the publisher role on the Runner. The Workspace never connects to the Runner.

| # | Task | Pass when |
| --- | --- | --- |
| 4.7 | In the Workspace, make a new project of kind **build**. In a workspace of it, add a connection to `demo`, import `dbo.orders` from the catalog, edit the model, run **Check** and **Compile**, commit and merge | the check has no errors and the merge is on the main branch |
| 4.8 | Build the project and publish it to the Runner on the channel `dev` | the Runner lists the package and its refresh task on `dev` |
| 4.9 | Make a new project of kind **sync**. Edit its replication to copy `dbo.orders` from `demo` to `demo_target`, run **Check**, commit, merge, build and publish it to the Runner | the Runner lists the replication set's drain task |
| 4.10 | From each project's page, find its runs on the Runner | you get there without going through **Servers**; if you have to, write down where you got lost |

What these tasks leave out, on purpose:

- **The Runner runs no task here** beyond what 4.8 and 4.9 publish: the release has no sample package of its own.
- **The Workspace does not build apps here.** Building an app needs bun and a package store (`apps.packageStore`), and the package installs neither.
  Editing, committing and merging work without them.
- **Sign-in with Windows accounts or Entra** is not part of this test.

## 5. Upgrade and remove

Upgrade the services from the console's **Servers** page to a newer release ([host-service.md](host-service.md#upgrade-from-the-console)), then
remove the Windows service:

```powershell
dbdatakit service uninstall   # stops and removes the service, the front's firewall rules and its certificate bindings; keeps the VM and its data
```

**Pass:** after an upgrade, step 3 passes again with the new version; after an uninstall, `Get-Service DbDataKit` finds no service.

## 7. Known gaps

- Step 4 is checked by hand; CI checks steps 1 and 3.
