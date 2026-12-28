# Scaling out from one machine

Every service keeps its state on SQL Server or PostgreSQL from its first start, so a single-machine install already has what a larger one needs. Growing is **a series of steps, each one on its own, none a reinstall**: move a state to another database, put servers on other machines, add instances of a serving group. Each step can be done days after the one before.

## 1. Move the console's state to another database

A bigger database, another server or one database shared by the install: the state moves with it.

Stop the console (the move works offline and refuses a console that is running), run the move on its data folder, then start the console again:

```
dbdatakit-console state move --to-engine postgres --to-connection "Host=db;Database=dbdatakit;Username=dbdatakit;Password=env:DBDATAKIT_STATE_PASSWORD" --yes
```

(`--to-engine sqlserver` for SQL Server.) The move copies every table, checks the copy against a snapshot and against the old database, and only then writes the `state:` section of `settings.yaml`; the old database is left as it was, and the command prints the way back. The password stays a reference (`env:`, `secret:` or `file:`); a written-out password is refused.

What moves is everything the console keeps in its state: people and sessions, the setup checklist, delivery messages, the results of data quality checks and which of them were alerted (a failure alerted before the move is not alerted again after it), and the audit. What does **not** move is files, because they were never state: the list of servers that joined the console, the console's certificates and secrets, and `settings.yaml`. They stay where they are, and the console on the new engine still lists the servers that joined it.

Do the same for each server of the machine (`dbdatakit-runner state move`, ...) when it should share a database; `state show` and `state test` say where each one is.

## 2. Put a server on another machine

Install the host service there with the services it runs, and join it to the console once: an administrator makes a single-use token for that
machine's services on the console (the Servers page, Add a server, or `sudo dbdatakit setup invite host runner gateway --machine <its name> --url <console address>`), and
root runs the `dbdatakit join` command it prints on the other machine. The host then joins each of its services at its start
([host-service.md](../../docs/host-service.md#joining-a-console-on-another-machine)).

## 3. Add an instance to a serving group

Instances of one group share one state database. Point the new instance at the same database and the same group; it serves the same published definitions, and the console lists it beside the first.

The test of the first step is `ConsoleScaleOutTests` (`DbDataKit.Server.Tests`, SQL Server and PostgreSQL): a console with a person, a skipped checklist step, a failing block check and its alert is moved with the command above to another database, and the restarted console has all of it.
