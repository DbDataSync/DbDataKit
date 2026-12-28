# Hardening an install
<!-- reviewed: 2026-11-21 -->

What an administrator sets up and checks so that each service's files can be read and changed only by that service, and so that a server joins
the right console. The steps of an install are in [install.md](install.md); the risks the design answers are in [security.md](security.md).

## Each service owns its folder

Each service runs in a container of its own under the host service, as the account of its image, and keeps its data in a host folder of its own,
`/etc/dbdatakit/<service>/`, mounted at `/data` in its container ([host-service.md](host-service.md#the-host-folders)):

| Service | Host folder |
| --- | --- |
| Console | `/etc/dbdatakit/console` |
| Gateway | `/etc/dbdatakit/gateway` |
| Runner | `/etc/dbdatakit/runner` |
| Workspace | `/etc/dbdatakit/workspace` |

The host makes each folder, owned by the image's account with mode `0700`, and checks it before every start of its service: a folder that is a link,
belongs to another account or lets other accounts read or write it is not used, and the host says how to fix it. On Windows the same folders are in
the VM keeper's VM, whose disks are in `C:\ProgramData\DbDataKit\vm`, a folder of SYSTEM and the Administrators group alone.

When the service starts, it creates whatever is missing inside its folder, as its own account: its keys, its certificate, its settings and its
logs. Its state is in the SQL Server or PostgreSQL database its settings name, not in the folder. Each file it creates is owned by the service's
account.

## The service checks its folder at every start

Before a service opens anything, it checks its folder too. The start stops when the service's account does not own the folder, or every account on
the machine can write to it.

When a start stops, the service writes the reason to `logs/<program>/startup-failure-<program>.txt` in its folder, mode `0600`, and exits. The file names the
folder, its owner, the account the service runs as and what is wrong; `dbdatakit status` shows the service as stopped, and `dbdatakit logs
<service>` prints its output. The file is deleted when a start succeeds.

The ODBC proxy, a Windows service installed with Scoop, keeps its folder the Windows way: the Administrators group owns it, the service's account
may change it, and its `service check` prints the failure file ([odbc-proxy.md](odbc-proxy.md)).

### Starting on a folder that fails the check

A test or a developer's checkout (`scripts/dev-instance.sh`) may need a folder that fails the check. For those, start the server with
`--skip-folder-permissions-check`, or set it in the server's settings file:

```yaml
startup:
  skip_folder_permissions_check: true
```

Use it only on machines that hold no real data. A server that skips the check says so in three places, so it is never forgotten:

- a warning at every start, which a Windows service also writes to the Application event log;
- the line `startup.folder-permissions` of the ODBC proxy's `service check`;
- the console's Bindings page, under "Posture choices", which names every server that skips the check.

## Joining a server to the console

A server joins a console by a command that the console generates. The command works once, for one kind of server, with a role limit and a group you
choose. You can make it on the console's **Add a server** page or with `sudo dbdatakit console setup invite`:

```
$ sudo dbdatakit console setup invite runner --group nightly --minutes 15
Run this on the runner's machine, as an administrator, before 2026-11-21 14:15:00Z. It works once:
    dbdatakit-runner pair --host https://console.example.com:7802 --token <token> --suite-root sha256:4f1c...
```

On the server's machine, the command writes a small join request into the service's folder. At its next start the service joins the console and
deletes the request.

A machine whose services run in containers under the host service joins once with `sudo dbdatakit join` and a token made for the machine
(`dbdatakit setup invite host --machine <name>`), whose name the host's certificate carries, and the host then joins each service at its start
([host-service.md](host-service.md#joining-a-console-on-another-machine)).

What protects the join:

- The token works once and expires after 15 minutes unless you choose a longer time, up to 24 hours. Five refused tries cancel it.
- The token never crosses the network. The server sends a proof made from it, and the console keeps only what it needs to check that proof, so a copy
  of the console's database cannot be used to join a server.
- The server checks the console's certificate against the thumbprint in the command before it sends anything, so a machine that pretends to be the
  console is refused.
- After the join, the console and the server each remember the other's certificate and refuse any other.
- Every token made, used, refused or cancelled is recorded in the console's audit, with who made it and never its value.
- A machine's token names the machine, and the machine's certificate carries that name, so the holder of one token cannot take the name of a machine
  that holds a zone's vault node and get that zone's certificates or seal key. A machine that holds a certificate joins again only once it is
  forgotten on the console.

What you do:

- Choose the smallest role limit the server needs. The command cannot give the server more than that.
- Choose a short time. Make the command when you are ready to run it.
- Treat the command like a password until it is used. Do not paste it into a ticket or a chat. Once it has run, the token is spent. To keep it
  out of the shell history anyway, give `--token -` and paste the token when the command asks for it.
- Cancel a command you will not use. The **Add a server** page lists the commands still waiting, without their tokens, each with a Cancel button.

When a join is refused, the service does not start, and its failure file says why: the token was already used, it expired, it was made for another
kind of server or another group, or the console's certificate does not match the thumbprint.

## Passwords and secrets on the command line

No command of the suite takes a password, a passphrase or a secret value as an argument, since a process list, a shell history and a log keep
arguments. At a terminal, the command asks for the value and reads it without echo. A new value that would lock something out if it were mistyped,
such as a secret stored with `secret set` or a state login's password given with `dbdatakit state password`, is asked twice:

```
$ sudo dbdatakit runner secret kerberos state --account svc --domain corp.example.com
Password of svc@CORP.EXAMPLE.COM:
made the keytab of svc@CORP.EXAMPLE.COM (key version 2) as dbdatakit:server:kerberos:state:keytab; the state login names it with 'Kerberos Account=state'
```

When standard input is not a terminal, the command reads the value from it instead. Scripts use this, and so does the host service when it stores a
password in a service's store by running the service's `secret set` in its container. Pipe from a file or a secret manager, not from `echo` with the
value written in the script.

These commands work this way: `secret set`, `secret protect`, `secret kerberos`, and the passphrase of `secret export`, `secret import`,
`secret key-backup` and `secret key-restore` in every program; `service install` with a `DOMAIN\user` account; the host's `state logins --admin`,
`state reset --admin`, `upgrade --admin`, `state password` and `key export|import`; and the Gateway's `query run`. `--stdin`,
`--passphrase-stdin` and `--password-stdin` are refused, and so are the Gateway's `--password` and `--password-secret`, each naming the option.

A join token is the exception: it works once and only for a few minutes, so the console prints it inside the command it makes. `--token -` asks
for it without echo instead, for whoever wants it out of the shell history.

## Planned changes

- **Planned.** Administration commands such as `secret set` ask the running service to make the change, so an administrator's account never writes a
  file in a service's folder. Opening the files directly becomes a recovery mode, allowed only while the service is stopped.
