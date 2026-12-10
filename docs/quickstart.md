# QuickStart

The console and a Gateway on one machine in about ten minutes, with demo data to point them at. You need Docker with Compose and a checkout of this repository. Nothing here is meant for production: the demo database has a published password and port, and the servers use their own self-signed certificates.

The suite is four services: the console, the Workspace (where projects are authored), the Gateway (which serves data) and the Runner (which runs the published work). This quickstart has the two that have a container image, the console and the Gateway; the Workspace and the Runner are installed from their packages (`docs/suite-single-server-install.md` installs all four on one machine).

## 1. Start it

From the repository root:

```
docker compose -f dist/compose/quickstart.yml up -d --build --wait
```

The first build takes several minutes (two images). It starts:

| Service | What it is | Reachable at |
| --- | --- | --- |
| `console` | the web app that manages the others | https://localhost:7800 |
| `gateway` | DbDataGateway, the Arrow Flight SQL gateway | `localhost:7821` (Flight), management inside the network |
| `demo-db` | PostgreSQL 17 with demo data | `localhost:15434`, user `demo`, password `demo` |
| `state` | PostgreSQL 17 holding the state of the console (database `console`) and of the Gateway (database `gateway`) | inside the network only |

Each server keeps its state (users, pairings, audit, runs) on SQL Server or PostgreSQL. Here the console and the Gateway each have a database of their own on `state`, named by `DBDATAKIT_STATE_SERVER_CONNECTION` and `DBDATAKIT_STATE_GATEWAY_CONNECTION` in `dist/compose/quickstart.yml`.

The demo database `demo` holds `customers` (4 rows) and `orders` (5 rows). `demo_target` is empty, for a replication to write into; `mdm` is for a master data model.

## 2. Sign in

The console has no user yet, so the first administrator comes in through a **setup link**: an address that works once and ends after 24 hours. Make it on the machine, with the address you will open the console at:

```
docker compose -f dist/compose/quickstart.yml exec console dotnet /app/dbdatakit-console.dll setup link --url https://localhost:7800
```

Open the link it prints (`https://localhost:7800/invite#<code>`) and register a passkey: you are the first administrator. Your browser warns about the certificate (it is self-signed); accept it for `localhost`. If the link has ended or is lost, run the same command again: it makes a new one, and the old one stops working. Once someone has signed up there is no setup link to make; to let another person in, make an invitation:

```
docker compose -f dist/compose/quickstart.yml exec console dotnet /app/dbdatakit-console.dll user invite --role admin --email you@example.com --url https://localhost:7800
```

After you sign in, **Setup** (under **Settings** in the navigation on the left) lists the first steps (join the servers, add a connection, make a first project in the Workspace) and finishes each one by what the console actually has.

## 3. Check the servers

The Gateway joins the console when it starts, with nothing to type or confirm. The console's settings (`dist/compose/console-settings.yaml`) list the Gateway under `setup.members`; at its first start the console writes the Gateway's join request into the shared volume `join`, and the Gateway takes it from there when it starts. In the web app open **Servers**: the Gateway is listed as ready, with its version, and its screens open from its entry in the list. The same from the command line:

```
docker compose -f dist/compose/quickstart.yml exec console dotnet /app/dbdatakit-console.dll instance list
```

```
gateway  https://gateway:7822/  dbdatakit-gateway 2026.12.10.1200  ready  generation 1  id gateway-e9ae098dd9634c2ba1ee9a9a8755fab1
```

## 4. Try something

Use the demo database from any of the products. From inside the network it is host `demo-db`, port `5432`, user `demo`, password `demo`, database `demo`; from your machine it is `localhost:15434`.

* **Look at the data** with any PostgreSQL client: `psql "host=localhost port=15434 user=demo password=demo dbname=demo" -c "select * from orders"`.
* **Serve it** through the Gateway: add `demo` as a data source (the Gateway's **Data sources** screen, from **Servers**) and connect an Arrow Flight SQL client to `localhost:7821`.
* **Replicate, model or keep master data**: a replication (a sync project), SQL models (a build project) or a master data model (a store project) is authored in the Workspace and published to a Runner, which runs it; a model's rows are written through a Gateway. Neither the Workspace nor the Runner is in this quickstart: add them from their packages, join them to this console with the command its **Add a server** screen prints, and point them at `demo-db` (from your machine, `localhost:15434`).

## 5. Stop it

```
docker compose -f dist/compose/quickstart.yml down        # keeps the data
docker compose -f dist/compose/quickstart.yml down -v     # starts from nothing next time
```

## If something does not work

* `docker compose -f dist/compose/quickstart.yml ps` shows which service is not healthy; `logs <service>` says why.
* The Gateway is not listed: its log (`logs gateway`) says why its join failed. A join request ends 15 minutes after the console wrote it; when the Gateway did not start in that time, restart the console, which writes a new request at its start, and then the Gateway:

  ```
  docker compose -f dist/compose/quickstart.yml restart console
  docker compose -f dist/compose/quickstart.yml restart gateway
  ```
* Ports 7800, 7821 and 15434 must be free on the machine. Change the left-hand number of the `ports:` entry in `dist/compose/quickstart.yml` to move one.
* The test engines of this repository use 15434 for `postgres16`: run `testenv/testenv.sh down` before you start the quickstart (it also deletes the test engines' volumes, so their databases are gone), or move the demo database's port.
* `dist/compose/check.sh dist/compose/quickstart.yml dbdatakit-gateway` starts a fresh copy, checks that the console lists the Gateway as ready with nothing typed, then removes it; CI runs the same.
