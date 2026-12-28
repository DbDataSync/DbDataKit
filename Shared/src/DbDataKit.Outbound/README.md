# DbDataKit.Outbound

The outbound list of a service: the destinations its own code may connect to, and the one door every outbound connection goes through.

```yaml
outbound:
  - https://api.nuget.org
  - https://*.githubusercontent.com
  - ssh://github.com
  - tcp://db.internal:5432
```

- **One list per group.** A service keeps its list where every instance of its group reads it (`GroupOutboundList` in `DbDataKit.Web`): the Runner in its group's `runner.yaml`, in its copy of the console's configuration (`GroupConfigFile`); the Workspace in its group's state. Every instance checks the same list; `OutboundSettings.RefuseInFile` stops the start of a service whose settings file still has an `outbound:` line. The list is a list of `scheme://host[:port]`, and the same form can be read from a file (`OutboundSettings.Load`). The scheme gives the port its default (`http` 80, `https` 443, `ssh` 22, `git` 9418); `tcp` has none, so it needs a port. A host is a name, an address, or `*.suffix` for every name under the suffix (not the suffix itself). A path, a query, a login or an address range (`10.0.0.0/8`) in an entry is refused: an entry names a host and a port.
- **No list, no limit.** A group without a list connects anywhere. An empty list connects only to the destinations the service adds itself. In a file, a line with no value fails, so an emptied list is never read as either.
- **Strict.** A value that is not a list, or an entry that is not valid, fails at start naming the file, the line and the entry.
- **The list alone is a library of its own.** `OutboundList`, `OutboundEntry` and `OutboundSettings` are in `DbDataKit.Outbound.List`, which needs
  no ASP.NET Core, so the host service reads the same form for its gateway network ([host-service.md](../../../docs/host-service.md#the-gateway-network)).
  `OutboundList.Items` gives each entry's host, whether it is a wildcard, and its port, for code that enforces the list somewhere else than the gate.

```csharp
var list = new GroupOutboundList(new GroupSettings(state)).Load();
services.AddOutboundGate(list, "workspace");                                   // IOutboundAudit, when the host registered one, receives the refusals
services.AddHttpClient("packages").AddOutboundGate("package.fetch");           // every connection of the client, redirects included, is checked first

gate.Check("git.fetch", "git@github.com:org/repo.git");                        // CheckGitRemote: a folder on this machine passes
gate.Check("runner.call", new Uri("https://runner.internal:7840/api/v1/runs"));
```

- **Refused before connecting.** `OutboundRefusedException` names the service, the operation and the destination. The same facts are logged as a warning and passed to `IOutboundAudit.Refused` as an `OutboundRefusal` (time, service, operation, host, port); a failing audit does not hide the refusal.
- **Only host and port.** The log and the audit never hold a path, a query, a login or a header of the request.
- **What it sees.** The handler checks each connection the client opens, so a redirect to an address that is not listed is refused. Behind an HTTP proxy the connection goes to the proxy, so the proxy's address is the destination that is checked. A program the service starts (git, `dotnet restore`) opens connections of its own: the caller checks that operation's destinations with `Check` before it starts it, and only the operating system stops the program itself.

## Destinations a service adds itself, and an edited list

```csharp
gate.Add(OutboundReasons.Console, new Uri("https://console.internal:8790"));   // the console it joined: allowed without an entry
gate.Replace(new GroupOutboundList(settings).Save(["https://api.nuget.org"]));  // an edit from the settings screen, used at once
```

- **Additions.** `Add` puts a destination on the list the gate checks, with the reason. The shared host code adds the console a server joined (`ServerJoin`) and the telemetry endpoint (`UseDbDataHost`, when the host's options carry the gate). Each instance adds its own; an addition is never stored in the group's list. `gate.List` is what the gate checks, the list and the additions together; `gate.Configured` is the group's list alone, and `gate.Additions` names each addition and its reason. An addition to a service with no list changes nothing: it connects anywhere already.
- **Editing.** `GroupOutboundList.Save` checks the entries and stores them in the group's settings; `null` removes the list, an empty list stores none. A wrong entry fails naming it, and nothing is stored. `Replace` makes the gate check the new list; the additions stay. `GroupOutboundRefresh` reads the stored list again at an interval, so the other instances of the group apply a change. The interval is `outbound_refresh_seconds` of the service's settings file (`OutboundSettings.ReadRefresh`: 1 to 3600, 10 when the line is absent, anything else fails naming the file and the line). In a settings file the list is the line `outbound:`; the line absent is no list. In the group's state it is one JSON value, `outbound-list`: `{"entries": [...]}`, or `{"entries": null}` for no list. A list kept in a file is saved with the author of the change, which the copy records for the console's repository.
- **On the management API and the command line.** `OutboundApi.Map` (`DbDataKit.Web`) serves `GET` and `PUT {prefix}/outbound` for a server's settings screen: a viewer reads the list and the additions, an administrator stores the list. `OutboundCommand` is the `outbound show|set|clear` noun of a service's command line over the same list.
- **Shared host code.** The join (`console.join`) and the telemetry export (`telemetry.export`) go through the gate when the host has one.

## Lists kept in a file of their own

The console and the Gateway each keep their list in a file that holds the list and nothing else (`OutboundListFile` in `DbDataKit.Web`):

| Service | File | Format |
| --- | --- | --- |
| the console | `outbound.yml` at the root of its configuration repository | `console-outbound/1` |
| the Gateway | `gateway/outbound.yaml` in its configuration folder in the console's repository (`servers/<instance id>/gateway/outbound.yaml`) | `gateway-outbound/1` |

```yaml
schema: gateway-outbound/1
outbound:
  - https://login.example.com
  - tcp://erp-db.internal:1433
```

- **Read strictly.** The file has the line `schema:` and the line `outbound:`. Any other line, or an entry that is not valid, fails naming the file, the line and the entry.
- **Edited as operations.** `OutboundOperations` (`DbDataKit.Web`) are `outbound show` (a viewer), `outbound check` and `outbound set` (an administrator), run through the operation pipeline, which checks the role and records the call. `set` refuses a list that cuts off a connection of the service until `confirm` is true, and makes the gate use the new list at once. The console's Trust policy page and the Gateway's Settings page show the shell's `OutboundList` card over them, and an agent calls them as tools.
- **A reason's additions replaced together.** `gate.Reset(reason, destinations)` replaces every addition of one reason and keeps the others. The console calls it with `OutboundReasons.ManagedServer` for the servers it manages, so a server it forgets leaves its list.
- **An audit set after start.** `OutboundAuditLater` passes each refusal to the audit it is given once the service's audit exists. A server writes its refusals to its management audit with `ManagementOutboundAudit` (`DbDataKit.State.Api`), as the command `outbound.refused`: the destination as the target, the operation in the outcome.

## Connections and data sources

A service's database connections are checked against its list by `ConnectionDestinations` (`DbDataKit.Connections`), the same code in the Runner and the Gateway, and `OutboundConnectionChecks` (`DbDataKit.Web`) runs the check at start, after a reload and after a change of the list.

- **Where a connection goes.** The host and port stored in its `address:` (the engine's usual port when none is given). A connection given by a string has them read from the string when it is saved (`ConnectionDestinations.WithAddress`, with the engine's `IConnectionStringComposer.ReadEndpoint`), so the address is visible in the file. With no stored address, the address in the string is used.
- **A string that names another address.** When the connection string, or the secret that holds it, names another host or port than the one stored, the connection is flagged whatever the list says, and refused where it connects. The message names both addresses.
- **What is not checked.** A DuckDB connection opens a local file (`IConnectionStringComposer.OpensLocalFile`), so it has no destination. An engine the service has no provider for is left to the service that opens it.
- **The flags.** A connection off the list, or whose string names another address, is shown on the Outbound list card (`OutboundApiOptions.Flagged`), reported by the readiness probe `OutboundConnectionsProbe` as degraded, and written to the audit as `outbound.connection.check` with the problem as the detail.

```yaml
schema: connection/2
name: erp
engine: sqlserver
address: { host: sql01.internal, port: 1433 }   # read from the string when the connection was saved
connection_string_secret: vault:db/erp#string
```

Example: the secret above later says `Server=sql09.internal`. At the next check the connection is flagged: its secret goes to `sql09.internal:1433` and the connection stores `sql01.internal:1433`. It is refused when it connects until it is saved again or the secret is corrected.
