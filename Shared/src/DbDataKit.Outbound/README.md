# DbDataKit.Outbound

The outbound list of a service: the destinations its own code may connect to, and the one door every outbound connection goes through.

```yaml
outbound:
  - https://api.nuget.org
  - https://*.githubusercontent.com
  - ssh://github.com
  - tcp://db.internal:5432
```

- **One list, one setting.** `outbound:` in the service's settings file (`settings.yaml` of the console, `server.yaml` of the others) is a list of `scheme://host[:port]`. The scheme gives the port its default (`http` 80, `https` 443, `ssh` 22, `git` 9418); `tcp` has none, so it needs a port. A host is a name, an address, or `*.suffix` for every name under the suffix (not the suffix itself). A path, a query, a login or an address range (`10.0.0.0/8`) in an entry is refused: an entry names a host and a port.
- **No setting, no limit.** A settings file without the line connects anywhere. `outbound: []` connects nowhere. A line with no value fails, so an emptied list is never read as either.
- **Strict.** A value that is not a list, or an entry that is not valid, fails at start naming the file, the line and the entry.

```csharp
var list = OutboundSettings.Load(Path.Combine(dataFolder, "server.yaml"));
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
gate.Replace(OutboundSettings.Write(serverYaml, ["https://api.nuget.org"]));   // an edit from the settings screen, used at once
```

- **Additions.** `Add` puts a destination on the list the gate checks, with the reason. The shared host code adds the console a server joined (`ServerJoin`) and the telemetry endpoint (`UseDbDataHost`, when the host's options carry the gate). `gate.List` is what the gate checks, the setting and the additions together; `gate.Configured` is the setting alone, and `gate.Additions` names each addition and its reason. An addition to a service with no setting changes nothing: it connects anywhere already.
- **Editing.** `OutboundSettings.Write` checks the entries, then writes the `outbound:` line into the settings file and keeps the rest of the file, its comments and its order; `null` removes the line, an empty list writes `outbound: []`. A wrong entry fails naming it, and the file is left as it was. `Replace` makes the gate check the new list; the additions stay.
- **On the management API.** `OutboundApi.Map` (`DbDataKit.Web`) serves `GET` and `PUT {prefix}/outbound` for a server's settings screen: a viewer reads the setting and the additions, an administrator writes the setting.
- **Shared host code.** The join (`console.join`), the announcement (`console.announce`) and the telemetry export (`telemetry.export`) go through the gate when the host has one. An announcement to a console that is not listed is not sent, and its refusal is written once.
