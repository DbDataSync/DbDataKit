# The environment of the tests

Every variable that only a test, a harness, a CI step or a developer sets or reads is named `DBDATAKIT_TEST_<NAME>`. No other name with a
product prefix exists (`scripts/check_env_names.py` fails on one, in every file but this page, the plan and the release notes), and nothing falls
back to an old name: a machine that still sets one has an unused variable. The refusal of a service covers the prefixes `DBGATEWAY_` and `DBPROXY_`
(settings of the Gateway) with no exception for tests: a leftover `DBGATEWAY_TEST_...` in a service's environment is refused like any other old
Gateway setting.

`testenv/testenv.sh env [product] [--dotenv]` prints the connection variables of the engines that run (one name for one meaning), and the
product's map in `testenv/env/` adds the few names a suite reads that this set does not have. The rule for a name:

- the old name without its product prefix (`DBDATA_`, `DBDATASYNC_`, `DBDATABUILD_`, `DBGATEWAY_`, `DBPROXY_`, `DBKIT_`) and without a duplicate `TEST`,
  behind `DBDATAKIT_TEST_`: `DBDATA_E2E_PG` is `DBDATAKIT_TEST_E2E_PG`, `DBGATEWAY_LIVE_USER` is `DBDATAKIT_TEST_LIVE_USER`;
- two old names with the same meaning and value are one name: the connection string of the first SQL Server is `DBDATAKIT_TEST_MSSQL` for every
  suite (it was `DBKIT_TEST_MSSQL`, `DBDATABUILD_TEST_MSSQL` and Sync's `..._MSSQL_SERVER`), its `host,port` is `DBDATAKIT_TEST_MSSQL_SERVER`;
- `DBDATAKIT_TEST_SQLSERVER` and `DBDATAKIT_TEST_SQLSERVER2022` (the engine the State suites run on) stay apart from `DBDATAKIT_TEST_MSSQL` and
  `DBDATAKIT_TEST_MSSQL2022`, because the `dbdatakit-older` map points them at SQL Server 2022 while the engines of the current release may
  run too. `DBDATAKIT_TEST_POSTGRES` is both: with `dbdatakit-older` it is PostgreSQL 16, so start only the older engines for that run
  (as `CLAUDE.md` says).

| Old name(s) | New name |
| --- | --- |
| `DBDATA_ADMIN_TESTS`, `DBGATEWAY_ADMIN_TESTS` | `DBDATAKIT_TEST_ADMIN_TESTS` |
| `DBDATA_APP_STORE` | `DBDATAKIT_TEST_APP_STORE` |
| `DBDATA_TEST_ARTIFACTS_PATH` | `DBDATAKIT_TEST_ARTIFACTS_PATH` |
| `DBDATA_BENCH` | `DBDATAKIT_TEST_BENCH` |
| `DBDATA_BENCH_MAX_ROWS` | `DBDATAKIT_TEST_BENCH_MAX_ROWS` |
| `DBDATA_BENCH_OUT` | `DBDATAKIT_TEST_BENCH_OUT` |
| `DBDATABUILD_TEST_BIGQUERY`, `DBKIT_TEST_BIGQUERY` | `DBDATAKIT_TEST_BIGQUERY` |
| `DBDATA_TEST_CHROME_SYSTEM` | `DBDATAKIT_TEST_CHROME_SYSTEM` |
| `DBDATA_TEST_CHROMIUM` | `DBDATAKIT_TEST_CHROMIUM` |
| `DBDATA_TEST_CONFIGURATION` | `DBDATAKIT_TEST_CONFIGURATION` |
| `DBDATA_CONFORMANCE_DUCKDB` | `DBDATAKIT_TEST_CONFORMANCE_DUCKDB` |
| `DBDATA_CONFORMANCE_MYSQL` | `DBDATAKIT_TEST_CONFORMANCE_MYSQL` |
| `DBDATA_CONFORMANCE_ORACLE` | `DBDATAKIT_TEST_CONFORMANCE_ORACLE` |
| `DBDATA_CONFORMANCE_POSTGRES` | `DBDATAKIT_TEST_CONFORMANCE_POSTGRES` |
| `DBDATA_CONFORMANCE_SQLSERVER` | `DBDATAKIT_TEST_CONFORMANCE_SQLSERVER` |
| `DBGATEWAY_TEST_DOES_NOT_EXIST` | `DBDATAKIT_TEST_DOES_NOT_EXIST` |
| `DBDATASYNC_DUCKDB_ENGINE_SOURCE` | `DBDATAKIT_TEST_DUCKDB_ENGINE_SOURCE` |
| `DBDATA_E12E_KEEP` | `DBDATAKIT_TEST_E12E_KEEP` |
| `DBDATA_E23_ERP_PASSWORD` | `DBDATAKIT_TEST_E23_ERP_PASSWORD` |
| `DBGATEWAY_E2E_ADDRESS` | `DBDATAKIT_TEST_E2E_ADDRESS` |
| `DBDATA_E2E_GATEWAY_DLL` | `DBDATAKIT_TEST_E2E_GATEWAY_DLL` |
| `DBGATEWAY_E2E_LOG_LINES` | `DBDATAKIT_TEST_E2E_LOG_LINES` |
| `DBGATEWAY_E2E_PASSWORD` | `DBDATAKIT_TEST_E2E_PASSWORD` |
| `DBDATA_E2E_PG` | `DBDATAKIT_TEST_E2E_PG` |
| `DBGATEWAY_E2E_PORT` | `DBDATAKIT_TEST_E2E_PORT` |
| `DBGATEWAY_E2E_REQUIRED` | `DBDATAKIT_TEST_E2E_REQUIRED` |
| `DBDATASYNC_E2E_SCREENSHOTS` | `DBDATAKIT_TEST_E2E_SCREENSHOTS` |
| `DBDATA_E2E_STORE_DLL` | `DBDATAKIT_TEST_E2E_STORE_DLL` |
| `DBGATEWAY_E2E_USER` | `DBDATAKIT_TEST_E2E_USER` |
| `DBDATABUILD_TEST_FLIGHT`, `DBKIT_TEST_FLIGHT` | `DBDATAKIT_TEST_FLIGHT` |
| `DBDATABUILD_TEST_FLIGHT_TLS`, `DBKIT_TEST_FLIGHT_TLS` | `DBDATAKIT_TEST_FLIGHT_TLS` |
| `DBDATABUILD_TEST_FLIGHT_CA`, `DBKIT_TEST_FLIGHT_TLS_CA` | `DBDATAKIT_TEST_FLIGHT_TLS_CA` |
| `DBDATASYNC_HARNESS_TABLES` | `DBDATAKIT_TEST_HARNESS_TABLES` |
| `DBDATASYNC_HARNESS_TARGET_ENGINE` | `DBDATAKIT_TEST_HARNESS_TARGET_ENGINE` |
| `DBGATEWAY_LIVE_ADDRESS` | `DBDATAKIT_TEST_LIVE_ADDRESS` |
| `DBGATEWAY_LIVE_PASSWORD` | `DBDATAKIT_TEST_LIVE_PASSWORD` |
| `DBGATEWAY_LIVE_USER` | `DBDATAKIT_TEST_LIVE_USER` |
| `DBDATASYNC_TEST_MARIADB_SERVER`, `DBKIT_TEST_MARIADB` | `DBDATAKIT_TEST_MARIADB` |
| `DBDATASYNC_MATRIX_UPDATE` | `DBDATAKIT_TEST_MATRIX_UPDATE` |
| `DBDATA_METADATA_ODBC` | `DBDATAKIT_TEST_METADATA_ODBC` |
| `DBDATA_METADATA_POSTGRES` | `DBDATAKIT_TEST_METADATA_POSTGRES` |
| `DBDATA_METADATA_POSTGRES_PROVIDER` | `DBDATAKIT_TEST_METADATA_POSTGRES_PROVIDER` |
| `DBDATA_METADATA_SQLSERVER` | `DBDATAKIT_TEST_METADATA_SQLSERVER` |
| `DBDATA_METADATA_SQLSERVER_PROVIDER` | `DBDATAKIT_TEST_METADATA_SQLSERVER_PROVIDER` |
| `DBDATABUILD_TEST_MSSQL`, `DBDATASYNC_TEST_MSSQL_SERVER`, `DBDATASYNC_TEST_MSSQL_SOURCE_SERVER`, `DBKIT_TEST_MSSQL` | `DBDATAKIT_TEST_MSSQL` |
| `DBDATABUILD_TEST_MSSQL2025`, `DBKIT_TEST_MSSQL2025` | `DBDATAKIT_TEST_MSSQL2025` |
| `DBDATA_TEST_ODBC`, `DBKIT_TEST_MSSQL_ODBC` | `DBDATAKIT_TEST_MSSQL_ODBC` |
| `DBDATA_TEST_SQLSERVER_PASSWORD`, `DBGATEWAY_TEST_SQLSERVER_PASSWORD`, `DBKIT_TEST_MSSQL_PASSWORD`, `DBPROXY_TEST_SQLSERVER_PASSWORD` | `DBDATAKIT_TEST_MSSQL_PASSWORD` |
| `DBDATA_TEST_SQLSERVER_SERVER`, `DBGATEWAY_TEST_SQLSERVER`, `DBKIT_TEST_MSSQL_SERVER` | `DBDATAKIT_TEST_MSSQL_SERVER` |
| `DBDATASYNC_TEST_MSSQL_TARGET_SERVER`, `DBKIT_TEST_MSSQL_TARGET` | `DBDATAKIT_TEST_MSSQL_TARGET` |
| `DBDATA_TEST_SQLSERVER_USER`, `DBGATEWAY_TEST_SQLSERVER_USER`, `DBKIT_TEST_MSSQL_USER` | `DBDATAKIT_TEST_MSSQL_USER` |
| `DBDATASYNC_TEST_MYSQL_SERVER`, `DBKIT_TEST_MYSQL` | `DBDATAKIT_TEST_MYSQL` |
| `DBDATASYNC_TEST_NETWORK` | `DBDATAKIT_TEST_NETWORK` |
| `DBDATA_TEST_NOSANDBOX` | `DBDATAKIT_TEST_NOSANDBOX` |
| `DBDATABUILD_TEST_ODBC_PG_DRIVER` | `DBDATAKIT_TEST_ODBC_PG_DRIVER` |
| `DBDATASYNC_TEST_ORACLE_SERVER`, `DBKIT_TEST_ORACLE` | `DBDATAKIT_TEST_ORACLE` |
| `DBDATABUILD_TEST_ORACLE`, `DBKIT_TEST_ORACLE_KV` | `DBDATAKIT_TEST_ORACLE_KV` |
| `DBDATABUILD_TEST_PG`, `DBDATA_TEST_POSTGRES`, `DBGATEWAY_TEST_POSTGRES`, `DBKIT_TEST_POSTGRES` | `DBDATAKIT_TEST_POSTGRES` |
| `DBDATA_TEST_POSTGRES16`, `DBKIT_TEST_POSTGRES16` | `DBDATAKIT_TEST_POSTGRES16` |
| `DBDATASYNC_TEST_POSTGRES_SERVER`, `DBKIT_TEST_POSTGRES_LOGICAL` | `DBDATAKIT_TEST_POSTGRES_LOGICAL` |
| `DBDATASYNC_TEST_POSTGRES_JDBC_URL`, `DBKIT_TEST_POSTGRES_LOGICAL_JDBC_URL` | `DBDATAKIT_TEST_POSTGRES_LOGICAL_JDBC_URL` |
| `DBDATA_TEST_PRINT_ASSETS` | `DBDATAKIT_TEST_PRINT_ASSETS` |
| `DBDATABUILD_TEST_PUBLISHED` | `DBDATAKIT_TEST_PUBLISHED` |
| `DBDATA_TEST_PUBLISHED_PACKAGE` | `DBDATAKIT_TEST_PUBLISHED_PACKAGE` |
| `DBDATA_REGENERATE_WIDGET_RESULTS` | `DBDATAKIT_TEST_REGENERATE_WIDGET_RESULTS` |
| `DBDATA_REQUIRE_APP_STORE` | `DBDATAKIT_TEST_REQUIRE_APP_STORE` |
| `DBDATA_REQUIRE_BUN` | `DBDATAKIT_TEST_REQUIRE_BUN` |
| `DBDATA_REQUIRE_CHROMIUM` | `DBDATAKIT_TEST_REQUIRE_CHROMIUM` |
| `DBDATA_REQUIRE_NETNS` | `DBDATAKIT_TEST_REQUIRE_NETNS` |
| `DBDATA_REQUIRE_POSTGRES`, `DBGATEWAY_REQUIRE_POSTGRES` | `DBDATAKIT_TEST_REQUIRE_POSTGRES` |
| `DBDATA_REQUIRE_POSTGRES16` | `DBDATAKIT_TEST_REQUIRE_POSTGRES16` |
| `DBDATA_REQUIRE_SQLSERVER`, `DBGATEWAY_REQUIRE_SQLSERVER`, `DBPROXY_REQUIRE_SQLSERVER` | `DBDATAKIT_TEST_REQUIRE_SQLSERVER` |
| `DBDATA_REQUIRE_SQLSERVER2022` | `DBDATAKIT_TEST_REQUIRE_SQLSERVER2022` |
| `DBDATA_REQUIRE_SSAS` | `DBDATAKIT_TEST_REQUIRE_SSAS` |
| `DBDATA_SNAPSHOT_FILE` | `DBDATAKIT_TEST_SNAPSHOT_FILE` |
| `DBDATABUILD_TEST_SPARK`, `DBKIT_TEST_SPARK` | `DBDATAKIT_TEST_SPARK` |
| `DBDATA_TEST_SQLSERVER` | `DBDATAKIT_TEST_SQLSERVER` |
| `DBDATA_TEST_SQLSERVER2022` | `DBDATAKIT_TEST_SQLSERVER2022` |
| `DBDATA_TEST_SSAS` | `DBDATAKIT_TEST_SSAS` |
| `DBDATA_TEST_SSAS_PROBE` | `DBDATAKIT_TEST_SSAS_PROBE` |
| `DBDATA_TEST_SSAS_RECORD` | `DBDATAKIT_TEST_SSAS_RECORD` |
| `DBDATA_UPDATE_GOLDEN`, `DBGATEWAY_UPDATE_GOLDEN` | `DBDATAKIT_TEST_UPDATE_GOLDEN` |
| `DBKIT_UPDATE_PROTOCOL_SNAPSHOT` | `DBDATAKIT_TEST_UPDATE_PROTOCOL_SNAPSHOT` |
| `DBDATA_UPDATE_SNAPSHOTS` | `DBDATAKIT_TEST_UPDATE_SNAPSHOTS` |
| `DBDATA_XMLA_RECORDING_DIR` | `DBDATAKIT_TEST_XMLA_RECORDING_DIR` |
| every other `DBKIT_TEST_<X>`: `BIGQUERY_IMAGE`, `CACHE`, `FLIGHT_IMAGE`, `MSSQL2022`, `MSSQL2022_IMAGE`, `MSSQL2022_PASSWORD`, `MSSQL2022_SERVER`, `MSSQL2022_USER`, `MSSQL2025_IMAGE`, `MSSQL_IMAGE`, `MSSQL_TARGET_PASSWORD`, `MSSQL_TARGET_SERVER`, `MSSQL_TARGET_USER`, `MYSQL_HOST`, `MYSQL_PORT`, `ORACLE_HOST`, `ORACLE_PASSWORD`, `ORACLE_PORT`, `ORACLE_SERVICE`, `ORACLE_USER`, `PASSWORD`, `POSTGRES16_DB`, `POSTGRES16_HOST`, `POSTGRES16_IMAGE`, `POSTGRES16_PASSWORD`, `POSTGRES16_PORT`, `POSTGRES16_USER`, `POSTGRES_DB`, `POSTGRES_HOST`, `POSTGRES_IMAGE`, `POSTGRES_LOGICAL_DB`, `POSTGRES_LOGICAL_HOST`, `POSTGRES_LOGICAL_PASSWORD`, `POSTGRES_LOGICAL_PORT`, `POSTGRES_LOGICAL_USER`, `POSTGRES_PASSWORD`, `POSTGRES_PORT`, `POSTGRES_USER`, `PULL`, `SPARK_IMAGE` | `DBDATAKIT_TEST_<X>` |

Left out on purpose: `DBDATASYNC_MSSQL_SA_PASSWORD` and `DBDATASYNC_POSTGRES_PASSWORD` (variables of a `docker-compose.yml` that is gone; the Sync dev
harness no longer refuses them: the password is `DBDATAKIT_TEST_PASSWORD`). GitHub secrets and repository variables keep their names.

## Developing on Windows

The services run in Linux containers, so develop on Windows in WSL. Keep the checkout in the distribution's own file system, such as
`~/src/DbDataKit`, and not under `/mnt/c`: a folder shared from Windows is slow for the many small files of a build, and a Unix socket in it, such as
the Runner's socket for its tasks, does not work. Build and run the tests there as on Linux (`CLAUDE.md`, "Build and test"), and run
`scripts/dev-instance.sh start` there to run the four services as processes.

## Temp files of a test run

On Linux each test run has a temp folder of its own, `dkt-<process id>` under the machine's temp folder, and removes it with everything in it
when the test process ends. So a test, and the code under test, can make files under `Path.GetTempPath()` without leaving them on the machine when
the test fails before its own cleanup. A test that makes something large still removes it itself, so that one run does not fill the disk.

The source file `Shared/testing/TestTempRoot.cs` does this: the root `Directory.Build.props` compiles it into every project under a `tests/` folder
whose name ends in `.Tests` or has `.Tests.` in it. It sets `TMPDIR` before any test runs, and child processes inherit it. A process that is killed
leaves its folder; a later test run removes a folder whose process is gone once it has not changed for 30 minutes.

On Windows and macOS the temp folder is left as it is: its path is already long, and one more folder takes some tests' socket paths over the limit
for a Unix socket. Code that asks for `/tmp` by name, or starts a process with a `TMPDIR` of its own, is outside the run's folder and cleans up
after itself.

## The state engine of a test run

Every test that keeps a state gets a database of its own from the library `DbDataKit.Testing.State`, which drops it when the test ends
(`Shared/src/DbDataKit.Testing.State/README.md` has the examples). One variable chooses the engine of a whole run:

- `DBDATAKIT_TEST_STATE_ENGINE` not set, or `postgres`: a database on the PostgreSQL that `DBDATAKIT_TEST_POSTGRES` names.
- `sqlserver`: a database on the SQL Server that `DBDATAKIT_TEST_SQLSERVER` names.
- `sqlite`: a file in a temporary folder. A service refuses a SQLite state, so the suites of the console, the Gateway, the Runner and the
  Workspace server run on `postgres` or `sqlserver`; `sqlite` is for the suites of local state (the state library, Sync, the job tests).

A test that is about the engines runs once on each. Outside the state library's own suites such a test runs on PostgreSQL and SQL Server. A test
of something a file cannot do, such as a group of two instances, runs on the run's engine when it is a server. In a SQLite run it takes
PostgreSQL, or SQL Server when only SQL Server is up.

When an engine is not running:

- On a developer's machine, the test is skipped with a message that says how to start the engine.
- With `DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true`, a test on the run's engine fails instead.
- With `DBDATAKIT_TEST_REQUIRE_POSTGRES=true` (and `..._SQLSERVER`, `..._POSTGRES16`, `..._SQLSERVER2022`), a test on that engine fails.
  `testenv/testenv.sh env` prints this variable for every engine it started.

A CI job names its state engine once, on the step that starts its engines. `testenv/testenv.sh up state` starts the engine the variable names
(nothing for `sqlite`), and `env` passes the variable and `DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true` to the steps after it:

```yaml
      - name: Start the state engine
        working-directory: .
        env:
          DBDATAKIT_TEST_STATE_ENGINE: postgres
        run: |
          testenv/testenv.sh up state
          testenv/testenv.sh env dbdatakit --dotenv >> "$GITHUB_ENV"
```

Which engine each CI job names:

- A Linux job: `postgres`, which testenv starts in a container.
- The shared libraries' suite on Windows: none. It runs the tests of the libraries the host service and the ODBC proxy use, neither of which
  keeps a state database, so a test that needs one skips there.
- The ODBC proxy's install on Windows (`scoop-windows` of `dbdataodbcproxy-ci.yml`), which joins the proxy to a console: the console's state is
  `postgres`, on the PostgreSQL that GitHub's Windows runner image comes with. A Windows runner cannot run the testenv containers, so the action
  `.github/actions/windows-postgres` starts the image's PostgreSQL and sets the variables.
- A job that starts no engine because it tests something else, such as the PDF export job `views-export` of `shared-ci.yml`: `sqlite`.

The Runner's suite also runs with its state on SQL Server, in the job `state-engines` of `dbdatarunner-ci.yml`, when a change touches the
engines. The suite runs one test at a time, so the job is split in two: part 1 runs the classes its `FIRST_PART` variable lists, part 2 all the
others.

## Where the images come from

testenv pulls every Docker Hub image through Google's mirror of Docker Hub, `mirror.gcr.io`, so a run does not meet Docker Hub's limit on anonymous
pulls (`429 Too Many Requests`) or an outage of it (`502 Bad Gateway`). This covers the engines' images, the base images of the two images testenv
builds (`postgres-logical`, `samba-ad`), the PostgreSQL of `testenv/samba-ad/postgres-gss.sh` and the `ssh-keygen` container of the `sftp` profile.
`DBDATAKIT_TEST_DOCKER_HUB=docker.io` pulls from Docker Hub itself, for a network that reaches Docker Hub and not the mirror.

The mirror has a quota too: it can answer `Quota exceeded for quota metric 'Read requests to external upstream hosts ...'` for an image it has to
fetch from Docker Hub. `testenv/images.sh` therefore pulls each image before `testenv.sh up` starts the engines. When the mirror refuses one for quota
or rate, or fails it twice, the same image comes from `docker.io` and is tagged with the mirror's name, which the compose file and the Dockerfiles use.
An image pinned by digest cannot be tagged under another registry's name, so `up` gives compose its `docker.io` reference instead. The log says which
registry served each image, for example `testenv: docker.io served docker.io/library/mysql:9, tagged mirror.gcr.io/library/mysql:9`. The same script
serves `postgres-gss.sh`, `fill-on-host.sh` and the base images in CI's package cache (`.github/actions/apt-cache`).
`DBDATAKIT_TEST_<ENGINE>_IMAGE` still names another image for one engine. SQL Server and Azurite come from `mcr.microsoft.com` and the BigQuery
emulator from `ghcr.io`, as before.

## The file servers and object stores (plan 27a IX04 to IX06)

`testenv/testenv.sh up sftp ssh ftps` starts three small servers for `DbDataKit.Connections.Files.Tests` (not part of a bare `up`): `sftp` (`atmoz/sftp`, SFTP only, port 13022, folder `/upload`, a key pair made in the cache folder; the console's SFTP form story `x-connection-form-sftp.spec.ts` signs in to it too, and CI's `playwright` job starts it), `ssh` (`linuxserver/openssh-server`, commands and `scp` allowed, port 13023, folder `/config`) and `ftps` (`stilliard/pure-ftpd`, explicit TLS required, port 13021 and passive ports 30000 to 30009, a certificate it makes for `localhost`). Variables: `DBDATAKIT_TEST_SFTP_HOST/_PORT/_USER/_PASSWORD/_ROOT/_KEY_FILE`, `DBDATAKIT_TEST_SSH_HOST/_PORT/_USER/_PASSWORD/_ROOT`, `DBDATAKIT_TEST_FTPS_HOST/_PORT/_USER/_PASSWORD/_CERT_SHA256`. `testenv/testenv.sh up s3 azurite` adds the object stores (IX06): `s3` (Adobe's S3Mock, port 13090, bucket `dbkit`, it does not check signatures) and `azurite` (Microsoft's Azure Storage emulator, blob service on port 13100, the well-known account `devstoreaccount1`, it checks every Shared Key signature): `DBDATAKIT_TEST_S3_ENDPOINT/_ACCESS_KEY/_SECRET_KEY/_BUCKET`, `DBDATAKIT_TEST_AZURITE_ENDPOINT/_ACCOUNT/_KEY/_CONTAINER`. The `sftp` server keeps OpenSSH's per-source penalties off (`testenv/sftp/no-penalties.conf`): the tests sign in with a wrong password and a wrong key on purpose, and with the penalties on, the server drops the next connections from the same address for some seconds, so the test after a wrong sign-in finds no server. The tests skip (saying what to start) without them; `DBDATAKIT_TEST_REQUIRE_FILE_SERVERS=true` makes a missing variable a failure; the suites read the variables through `DbDataKit.Testing.FileServers`, and CI's shared tests (`_shared.yml`) start the five servers and set it on Linux for the projects that need them (`DbDataKit.Connections.Files.Tests`, `DbDataKit.Connectors.Tests`, `DbDataKit.Runner.Tests`). `testenv.sh down` removes every testenv container on the machine, other sessions' included: when sharing a machine remove only yours (`docker rm -f dbkit-test-sftp ...`).

## The HTTP test API

`testenv/testenv.sh up http-api` starts the Swagger Petstore (`swaggerapi/petstore3`, pinned by digest), an HTTP API whose OpenAPI description is
known: `testenv/http-api/openapi.json` is the copy the HTTP connection's conformance suite checks it against. It listens on port 13180 and keeps
its pets in memory, so each start is the same. `DBDATAKIT_TEST_HTTP_API` is its base address, `http://127.0.0.1:13180/api/v3`, where its
description is `openapi.json`.

## The connection conformance suites

Each shipped connector has a suite that it runs through its connection API, in `DbDataKit.Connectors.Tests` and
`DbDataKit.Connections.Files.Tests`:

- **Databases:** each database connector writes batches, streams a query, runs a statement and reads the catalog on SQL Server, PostgreSQL, MySQL
  and Oracle, and the ODBC and Flight SQL connectors on their servers (`DatabaseConnectorTests`).
- **Files:** each files connector writes, lists, reads, replaces and deletes, never shows a file half written, and refuses a path that leaves its
  root, on SFTP, SCP, FTPS, S3 and Azure Blob (`FilesConnectorTests`, and the stores' own contract in `DbDataKit.Connections.Files.Tests`). The SMB
  connector is checked through the folder store it uses; a live share needs a Windows host in a domain, which no test machine has.
- **HTTP:** the HTTP connector reads the test API's description and checks it against the known copy, then creates, reads, changes, finds and
  deletes a pet, reads a missing one as a not-found failure, and is refused a path outside its connection with nothing sent
  (`HttpConformanceTests`). The same suite runs against a Petstore in memory in every run, so it needs no live system there.

Without an engine or a server, its tests skip and name what to start. The workflow **Connection conformance**
(`.github/workflows/connection-conformance.yml`) runs every suite weekly and by hand with all of them started, and sets
`DBDATAKIT_TEST_REQUIRE_CONNECTORS=true` and `DBDATAKIT_TEST_REQUIRE_FILE_SERVERS=true`, so a connector that is not tested fails the run. To run it
on a machine: `testenv/testenv.sh up mssql postgres mysql oracle flight sftp ssh ftps s3 azurite http-api`, then
`eval "$(testenv/testenv.sh env dbdatakit)"` and the two test projects.

## The test domain (Samba AD)

`testenv/testenv.sh up samba-ad` starts a test Active Directory domain: Samba 4 from Ubuntu 24.04's packages, running as a domain controller (not
part of a bare `up`). Tests of Kerberos and LDAP sign in to it: a keytab made from a password, `kinit`, HTTP Negotiate, an LDAP GSSAPI bind and a
person's groups. The container's first start makes the realm and its accounts, which takes about half a minute:

- the realm `DBKIT.TEST` (domain `dbkit.test`), and the domain controller `dc1.dbkit.test`;
- `svc-dbdatakit`, a service account with AES keys only (`msDS-SupportedEncryptionTypes` = 24), the SPN `HTTP/app.dbkit.test`, and the group
  `dbkit-services`;
- `ana`, a person in the group `dbkit-readers`;
- `bo`, a person in no group but `Domain Users`, the primary group of every account;
- one password for every account: the testenv password (`DBDATAKIT_TEST_PASSWORD`, default `DbKit_Test_Pw1`).

How a test reaches it:

- From a container on the Docker network `dbkit-test_default`: the KDC and LDAP are at `dc1.dbkit.test`. Give the container the name
  `app.dbkit.test` on that network (`docker run --network dbkit-test_default --network-alias app.dbkit.test ...`) when it serves the SPN.
- From the host: Kerberos on `127.0.0.1:10088`, over TCP only (`udp_preference_limit = 1` in krb5.conf), and LDAP on `127.0.0.1:10389`.
- The domain's DNS records answer only inside the DC's container, so a client names the KDC in its krb5.conf (`kdc = dc1.dbkit.test`). OpenLDAP
  replaces a server's name with its reverse DNS name before a GSSAPI bind unless `LDAPSASL_NOCANON=on` is set, and a container's reverse name is
  not the DC's.

Variables, from `eval "$(testenv/testenv.sh env)"`: `DBDATAKIT_TEST_SAMBA_AD_REALM`, `_DOMAIN`, `_KDC`, `_LDAP`, `_DC_NAME`, `_NETWORK`,
`_SERVICE_ACCOUNT`, `_SPN_HOST`, `_USER`, `_LONE_USER`, `_GROUP` and `_PASSWORD`.

`testenv/samba-ad/postgres-gss.sh` starts a PostgreSQL 17 beside it, `pg.dbkit.test` on the same network. It lets the role `svc-dbdatakit` in with
GSSAPI only, from a keytab the DC exports for `postgres/pg.dbkit.test`. `postgres-gss.sh down` removes it. It is a container of its own rather than
a profile, so the `postgres` profile every suite tests against stays as it is; it can become a profile when a second suite uses it.

From the host it answers on `127.0.0.1:15436`. A Kerberos client asks for a ticket for the name it connects to, so the host must reach it by the
SPN's name: add `127.0.0.1 pg.dbkit.test` to `/etc/hosts` (the script prints the line). `eval "$(testenv/testenv.sh env)"` sets
`DBDATAKIT_TEST_SAMBA_AD_POSTGRES=pg.dbkit.test:15436`.

The image is built the first time the profile starts (`testenv/samba-ad/Dockerfile`), from Ubuntu's own image and Ubuntu's own Samba packages.
Neither Samba nor a distribution publishes an image of an AD domain controller, and the ones on Docker Hub are personal projects whose contents
change when their authors change them. It installs them from `.apt-archives/samba-ad` when that folder holds them (CI
fills it from the Actions cache), and from Ubuntu's mirror otherwise. In a cloud session where apt is refused inside Docker builds, fill the folder
with the machine's own apt first (the machine must run Ubuntu 24.04), then start the profile without pulling:

```
testenv/samba-ad/fill-on-host.sh
DBDATAKIT_TEST_PULL=false testenv/testenv.sh up samba-ad
```

The spike's Kerberos checks run against this domain in CI (`Shared/tests/DbDataKit.Containers.Spike/package/linux-check.sh`, in the Shared CI job
`kerberos-domain`, after the Kerberos library's tests). SQL Server is not part of the domain: SQL Server on Linux signs in with Active Directory only after a keytab and an `mssql-conf` setup of its
own.

The Kerberos library's tests (`Shared/tests/DbDataKit.Kerberos.Tests`) sign in to this domain when its variables are set: a keytab the library makes
from `svc-dbdatakit`'s password must be accepted by MIT's `kinit -k`, and the key version the library reads must be the one in the domain's service
ticket for `HTTP/app.dbkit.test`. With the PostgreSQL above running, a connection with `kerberos_account` must open to it as `svc-dbdatakit`.
The identity home's Windows sign-in on Linux (`TestDomainWindowsSignInTests`) takes `ana`'s and `bo`'s tickets for `HTTP/app.dbkit.test` with
`svc-dbdatakit`'s keytab and reads their groups over LDAP from `dc1.dbkit.test`. An LDAP GSSAPI bind asks for a ticket for the name it connects to,
so the host reaches the controller by that name: add `127.0.0.1 dc1.dbkit.test` to `/etc/hosts`. Put it on a line of its own: a line that names
`app.dbkit.test` after `dc1.dbkit.test` makes the Kerberos library ask for `HTTP/dc1.dbkit.test`, the first name of the line.
They need MIT's tools and Cyrus SASL's GSSAPI module on the machine (`apt-get install krb5-user libsasl2-modules-gssapi-mit`). Without the variables or the tools, these tests
skip. With `DBDATAKIT_TEST_REQUIRE_SAMBA_AD=true` they fail instead, which is how the Shared CI job `kerberos-domain` runs them:

```
testenv/samba-ad/fill-on-host.sh            # in a cloud session, where apt is refused inside Docker builds
DBDATAKIT_TEST_PULL=false testenv/testenv.sh up samba-ad
testenv/samba-ad/postgres-gss.sh && echo '127.0.0.1 pg.dbkit.test' | sudo tee -a /etc/hosts
echo '127.0.0.1 dc1.dbkit.test' | sudo tee -a /etc/hosts
eval "$(testenv/testenv.sh env)"
cd Shared && DBDATAKIT_TEST_REQUIRE_SAMBA_AD=true dotnet test --project tests/DbDataKit.Kerberos.Tests
```

## The test domain on a KVM machine

`testenv/windows-domain/` builds an Active Directory domain of Windows Server 2025 VMs on a Linux machine with KVM: a domain controller and a
member server with WSL, SQL Server and IIS with Windows authentication. The container spike's checks that need Windows machines in a domain run
there: wslc on a domain member, Windows sign-in from a second machine, a restart and a soak. A fourth VM, `ssas1`, runs SQL Server Analysis Services
(Tabular) under a domain account, with a domain user and group for each kind of role, and the semantic suite runs against it from the member server
([docs/semantic/ssas-ci.md](semantic/ssas-ci.md), "In the test-domain lab"). The spike's Kerberos checks from a container also run
in CI, against the Samba AD domain above. No CI runner can run the lab, because the hosted runners do not offer nested virtualization. Its README
has the steps, from a bare Ubuntu machine to the spike's `results.zip`, what to send back when a step fails, and how to reset and remove the lab.

## Building with JDBC (`SkipJdbc`)

JDBC and IKVM are left out of every build, on a developer's machine, in CI, in the images and in a release: the IKVM packages are about 4 GB.
`DbDataKit.Sync.Engine` then does not reference `DbDataKit.Sync.Drivers.Jdbc`, that project and `.Jdbc.Tests` build nothing (a message says so),
the descriptor tests leave out the one that restores the IKVM runtime, and no IKVM package is restored. A `driver.yaml` that names the JDBC driver
does not load, and a run that asks for it says that the JDBC driver is not in this build.

To turn JDBC on, give `-p:SkipJdbc=false` or set `DBDATAKIT_TEST_SKIP_JDBC=false`. CI does not turn it on, so a change to the JDBC driver or to
something it builds against is checked only by a build and a test run with it on:

```
DBDATAKIT_TEST_SKIP_JDBC=false dotnet test --project Shared/tests/DbDataKit.Sync.Drivers.Jdbc.Tests
```

With JDBC on, the JDBC test project (`DbDataKit.Sync.Drivers.Jdbc.Tests`) downloads its two jars from Maven Central into `obj/jdbc-jars/`.
`DBDATAKIT_TEST_JDBC_JARS=<folder>` makes it read them from that folder, and download only a jar the folder lacks, into it. A CI job that turns JDBC on sets it through
`.github/actions/jdbc-cache` (`docs/ci-lessons.md`, "Maven Central answers 429").

## Fast verifier runs

A change is checked by the suites it can affect, not by all of them. What exists, from the cheapest cut to the most precise:

- **Leave out the engines and the shell-outs by category.** VSTest projects (Sync, Build unit): `dotnet test --filter "Category!=Integration"`; add `&Category!=Slow` to leave out the tests tagged `[Trait("Category","Slow")]` (a test that waits for a timeout or shells out; CI still runs them, it does not pass this filter). Microsoft.Testing.Platform projects (Shared, Gateway, the control service, Runner, Store, Workspace; xunit v3) take trait filters on the built executable: `--filter-not-trait "Category=Integration"`, `--filter-not-trait "Category=Slow"` (xunit v3 option names; run the executable with `--help` to confirm for the installed version).
- **One class or one method.** MTP: `--filter-class "*Name"`, `--filter-method "*Name*"`; the xunit v3 in-process runner: `-class` and `-method`; VSTest: `--filter FullyQualifiedName~Name`. After a build, run the executable (`tests/<Name>/bin/Debug/net10.0/<Name>`) so no second build and no test-host handshake is needed.
- **No JDBC and no IKVM** (about 4 GB of packages) is the default, see "Building with JDBC". `scripts/tests/test_skip_jdbc.py` checks that it stays so and that the projects named there keep their conditions.
- **One build at a time, no compile server left behind.** When several agents share a machine and a lock around `dotnet`, add `-p:UseSharedCompilation=false` and keep `MSBUILDDISABLENODEREUSE=1`: the Roslyn server (`VBCSCompiler`) a build starts inherits the lock's file descriptor and holds `flock` for about 10 minutes after the build ended, which starves every waiter (observed: a queue of 12 commands blocked 40 minutes behind an idle compile server).
- Delete `bin/` and `obj/` (and `node_modules/`) of a project after its run when disk is tight; `dotnet clean` leaves most of it.

### The slowest groups

Measured on all the `DbDataSync` .NET suites without JDBC (VSTest `--logger trx`; the run time is what the runner reports, the wall time is longer by the restore and the build):

| Group | Run time | How to skip it |
| --- | --- | --- |
| `ScriptTestServiceTests` | 2.3 s in total | `-class` |
| `TaskRunner.Tests` `RunExecutorTests` (many tests of 15 to 17 s each; `ExecuteWorkerAsync_*` spawn the worker) | 135 s of 150 s | `--filter "FullyQualifiedName!~RunExecutorTests"` |
| `State.Tests` `StateDatabaseFactoryTests` | 29 s | `-class` |
| `Cli.Tests` `TabWiringTests` | 14.5 s | `-class` |
| `Cli.Tests` `PackagePublishOnRealRunnerTests` | 9.4 s | `-class` |
| `TaskRunner.Tests` `DrainLoopTests` | 7 s | `-class` |
| `Libraries.Tests` `LibraryCompatibilityTests` | 5.5 s | `-class` |

Whole projects without JDBC with `Category!=Integration` (run time): `TaskRunner.Tests` 150 s (125 tests), `Cli.Tests` 103 s (347), `State.Tests` 55 s (227), everything else under 6 s. The two Jdbc projects and `Loader.Tests` have no test outside `Category=Integration` and run nothing.

Every other class of the projects above is under 5 s. Tests that shell out (cost is the child process, usually `dotnet publish` of a fixture project, a Bun bundle or a spawned host): `Shared/tests/DbDataKit.Sync.Libraries.Tests/FixturePublisher.cs` and `Shared/tests/DbDataKit.Runner.Execution.Tests/PackageFixture.cs` (`dotnet publish`; run once per class fixture), `DbDataSync.Cli.Tests` (`LauncherTests`, `PackagePublishOnRealRunnerTests`: spawn the CLI and a runner), `DbDataKit.Sync.Engine.Tests` (`RunnerWithoutItsOwnerTests`, `SyncRuntimePackageTests`: spawn the TaskRunner), `Shared/tests/DbDataKit.Apps.Bundling.Tests` (Bun), `Shared/tests/DbDataKit.Scripting.Tests/CsxCompilerTests.cs`, `DbDataBuild.Tests.Conformance` (engines) and `DbDataRunner.Tests/SamplePackage.cs`. The ones that need an engine or the network already carry `Category=Integration`.

## Sharing one machine between builds (agents and verifiers)

Run every build or test as `flock -o /tmp/build.lock <command>` and give `dotnet build` and `dotnet test` the property `-p:UseSharedCompilation=false` (and export `MSBUILDDISABLENODEREUSE=1`). Without `-o`, the Roslyn server a build starts inherits the lock's file descriptor and keeps the lock for about ten minutes after the build has ended, so every other queued command waits for an idle process.
