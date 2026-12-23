# DbDataKit.Recovery

What restoring a service depends on, reported the same way by every service so the console's Restore page shows them alike
([docs/configuration.md](../../../docs/configuration.md#the-consoles-restore-screens)).

- `RecoveryKeys` is the one definition of each kind of key and certificate: what it protects, where it is kept, who makes it, how it rotates, when
  it expires and what losing it costs. Its texts are the bullets of the kind's section in `docs/configuration.md`, word for word, and
  `RecoveryKeysTests` fails when the two differ. Change the doc and the definition in the same commit.
- `RecoveryConfigKinds` names each kind of configuration, and marks the kinds the console's configuration repository holds as central.
- `RecoveryReports.BuildAsync` builds a service's `RecoveryReport` from what the service tells it in `RecoverySources`: its folders, its settings
  file, its key ring, its certificates, the keys it keeps as secrets, its state settings and last backup, and under the host service the host's
  report of the machine (the host API's call `config`). A part that cannot be read is named in the report with the reason and logged, and the rest
  of the report still comes.
- `MapRecoveryReport` maps `GET /api/v1/recovery` on a server the console manages. It needs the console's suite certificate and its token with the admin role.

A service adds itself in its host:

```csharp
app.MapRecoveryReport(() => new RecoverySources
{
    Service = "runner", Product = "dbdatakit-runner", Version = version,
    DataFolder = settings.Directory, Volume = volume, SettingsFile = settingsPath,
    Certificates = [new("its certificate", Path.Combine(volume, "tls.pfx"), () => certificate)],
    State = state, StateDatabase = database, RunsService = "dbdatakit-runner",
    HostEndpoint = Environment.GetEnvironmentVariable(HostApiProtocol.VariableName),
});
```

The report names files, folders, secrets and dates. It never reads a key, a password or a secret's value: a key ring is described by its files and
a secret by the date it was last set.
