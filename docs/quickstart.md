# QuickStart

The suite is four services: the console (the web app that manages the others), the Workspace (where projects are authored), the Gateway (which
serves data) and the Runner (which runs the published work). To try it, install them on one machine with the single-server install,
[suite-single-server-install.md](suite-single-server-install.md). On Windows one command installs, starts and joins them.

## 1. Give each service a database for its state

Each service keeps its state (users, pairings, audit, runs) on SQL Server or PostgreSQL, and stops at its first start until it is told which
database to use. Make one database per service on a server you have, then name it on the machine, once for each service:

```
dbdatakit-console state init --topology service --engine postgres --connection "Host=db.example.com;Database=console;Username=console;Password=secret:state-db"
dbdatakit-gateway state init --topology service --engine postgres --connection "Host=db.example.com;Database=gateway;Username=gateway;Password=secret:state-db"
```

The Runner (`dbdatakit-runner`) and the Workspace (`dbdatakit-workspace`) take the same command.

## 2. Sign in

The console has no user yet, so the first administrator comes in through a **setup link**: an address that works once and ends after 24 hours. Make
it on the machine, with the address you will open the console at:

```
dbdatakit-console setup link --url https://localhost:7800
```

Open the link it prints (`https://localhost:7800/invite#<code>`) and register a passkey: you are the first administrator. Your browser warns about
the certificate (it is self-signed); accept it for `localhost`. If the link has ended or is lost, run the same command again: it makes a new one, and
the old one stops working. Once someone has signed up there is no setup link to make; to let another person in, make an invitation:

```
dbdatakit-console user invite --role admin --email you@example.com --url https://localhost:7800
```

After you sign in, **Setup** (under **Settings** in the navigation on the left) lists the first steps (join the servers, add a connection, make a
first project in the Workspace) and finishes each one by what the console actually has.

## 3. Check the servers

In the web app open **Servers**: each service that joined is listed as ready, with its version, and its screens open from its entry in the list. A
service that is missing joins with the command the **Add a server** screen prints. The same list from the command line:

```
dbdatakit-console instance list
```

## Planned: the container install

**Planned.** The four services will run from container images, started and joined by one small program on the machine, the host service. Its
install will replace the steps on this page. The Docker Compose quickstart, which started the console and a Gateway, is gone: its compose files
are kept only as CI's test of the images.
