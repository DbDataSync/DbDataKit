# QuickStart

The suite is four services: the console (the web app that manages the others), the Workspace (where projects are authored), the Gateway (which
serves data) and the Runner (which runs the published work). They run in containers under the host service, `dbdatakit`, which starts them on one
machine, gives them a state database and joins them to the console.

## 1. Install the host service

On Linux, with Docker or rootful Podman on the machine, one command installs the host service and starts the suite, with its state in a PostgreSQL
container the host starts:

```
curl -fsSL https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit/dist/install.sh | sudo bash -s -- --system
```

It ends by printing each service's health. [host-service.md](host-service.md#install-it-on-linux) says what it does, and how to keep the state on a
database server of your own instead.

On Windows, `dbdatakit service install` runs the suite in a Linux VM on the machine's Hyper-V
([host-service.md](host-service.md#on-windows-in-the-vm-keepers-vm)).

## 2. Sign in

The console has no user yet, so the first administrator comes in through a **setup link**: an address that works once and ends after 24 hours. Make
it on the machine, with the address you will open the console at, by running the console's program in its container:

```
sudo docker exec dbdatakit-console dbdatakit-console setup link --url https://localhost:7800
```

Open the link it prints (`https://localhost:7800/invite#<code>`) and register a passkey: you are the first administrator. Your browser warns about
the certificate (it is self-signed); accept it for `localhost`. If the link has ended or is lost, run the same command again: it makes a new one, and
the old one stops working. Once someone has signed up there is no setup link to make; to let another person in, make an invitation:

```
sudo docker exec dbdatakit-console dbdatakit-console user invite --role admin --email you@example.com --url https://localhost:7800
```

After you sign in, **Setup** (under **Settings** in the navigation on the left) lists the first steps (join the servers, add a connection, make a
first project in the Workspace) and finishes each one by what the console actually has.

## 3. Check the servers

In the web app open **Servers**: each service the host joined is listed as ready, with its version, and its screens open from its entry in the list.
The same list from the command line:

```
sudo docker exec dbdatakit-console dbdatakit-console instance list
```

`sudo dbdatakit status` shows whether each service's container runs and its health.
