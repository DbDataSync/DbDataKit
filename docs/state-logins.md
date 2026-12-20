# One login per service and group
<!-- reviewed: 2026-11-21 -->

Services that keep their state on one SQL Server or PostgreSQL server each connect with a login of their own. A login is granted the schemas of its service and group and nothing else, so the Gateway's login is refused on the Runner's tables and the Runner's on the Gateway's.

## The login's name

The login is `dbdatakit_<service>` or `dbdatakit_<service>_<group>`. The service is the program's name without `dbdata`.

| Service and group | Login |
| --- | --- |
| the console | `dbdatakit_console` |
| a Gateway group `sales` | `dbdatakit_gateway_sales` |
| a Runner group `main` | `dbdatakit_runner_main` |
| the Workspace server | `dbdatakit_workspace_main` |

Every instance of a group uses its group's login. A second group is a second login.

## One database, one set of schemas per login

`state init --topology install` writes the `state:` section of the service's `server.yaml` with namespaces that start with the login's name:

```yaml
state:
  engine: postgres
  connection: "Host=db;Database=dbdatakit;Username=dbdatakit_runner_main;Password=secret:state-db"
  namespaces:
    default: { schema: "dbdatakit_runner_main_{module}" }
  registry: { schema: "dbdatakit_runner_main_registry" }
```

A service in a container the host service started writes this section itself at its first start, from the database the host's settings name, with `Password=secret:dbdatakit:server:state:host` ([host-service.md](host-service.md#the-state-database)).

Each module the Runner keeps, including the modules every service has (runs, audit, payloads), is a schema named `dbdatakit_runner_main_<module>`. The Gateway's copy of the same module is `dbdatakit_gateway_main_<module>`. Each login has its own registry of modules, so two services never share a registry row.

Settings that already name a schema, a prefix, a file or a registry are kept as they are.

A login on SQL Server or PostgreSQL can sign in to the domain with a Kerberos account in place of a password: the connection says
`Kerberos Account=<name>`, and the service keeps the account's keytab in its own store ([kerberos.md](kerberos.md#the-state-login)). On PostgreSQL the
login is then the role named in `Username`, or the account's `sAMAccountName`.

## Granting

Who makes the login and its password:

- The host service starts the state database in a container of its own (`state.image`): the host makes each login and its password, and stores the
  password in the service's own store. Nothing is typed ([host-service.md](host-service.md#a-state-container-the-host-starts)).
- The host service names an external server: `dbdatakit state logins --admin <login>` makes the logins through an administrator's login, or an
  administrator makes them and gives each password to its service with `dbdatakit state password` ([host-service.md](host-service.md#an-external-server)).
- A service installed without the host: an administrator creates the login, then runs the statements `state grants` prints, and stores the password
  with `<program> secret set dbdatakit:server:state:host`. The service never prints a password.

```
$ dbdatakit-runner state grants
-- login dbdatakit_runner_main: the one login of the runner, group main; it is granted these schemas and no others
GRANT USAGE ON SCHEMA dbdatakit_runner_main_runs TO dbdatakit_runner_main;
...
```

- `--login <name>` grants another login, for example one a company's rules name.
- `--group <name>` prints the login of another group of the same service.
- `--migrate` grants the rights to create and alter tables, for the login that upgrades the database; the login a service runs as needs no more than the default.

`state init --topology install --login <name> --admin-connection <reference> --apply` creates the schemas and runs the same statements through the administrator's connection.

## Limits

- A login that is not the default name works the same way: the schemas still start with the default name.
- The topology `group` (one database for one group) writes the same per-login names as `install` (`dbdatakit_<service>_<group>_<module>` and its registry schema), and the login is granted those schemas. A group setup made earlier on the built-in names (`dbdatakit_<module>`) is not migrated: the service refuses to start and the message names the settings file and the `state:` setting.
- A service whose settings already hold data in other schemas keeps them: `state init` refuses to move them and points to `state move`.
- The console shows another service's runs, audit and notifications through that service's API. This works wherever the console can reach the service, including a service whose database the console has no network path to (SQL Server Express on its machine, a database in a private container network). The console's login reads only its own modules, and no login reads another's schemas.
