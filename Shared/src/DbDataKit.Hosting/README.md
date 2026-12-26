# DbDataKit.Hosting

ASP.NET Core glue over `DbDataKit.Hosting.Abstractions`. Depends on the shared framework plus `Microsoft.Extensions.Hosting.WindowsServices` and `.Systemd`.

```csharp
var mode = builder.UseDbDataHost(o => { o.Product = "DbDataGateway"; o.Version = v; o.Commit = c; o.SchemaVersions["config"] = "3"; });
var app = builder.Build();
app.UseDbDataPipeline();   // forwarded headers (only if configured), timeouts, concurrency cap, drain
app.MapDbDataEndpoints();  // /health, /health/live, /health/ready, /version
```

Decisions: Windows service / systemd integration is enabled only when detected (and never with `--console`); `ApplicationStopping` blocks (bounded by `DrainTimeout`) while in-flight requests finish and `HostOptions.ShutdownTimeout` is raised to cover it; `/health` and `/version` are exempt from drain and the concurrency cap so the updater can poll through a drain; register `IReadinessProbe` services for component checks.

Every logger of the host passes its message and its exception's whole text through the process's redactor (`Redactor.Process`, `RedactedLogging`), and the redactor is registered as `IRedactor`: a secret the process resolved never reaches a log line (`docs/error-handling.md`).

With a log folder (`LogFolder`), the host keeps the service's log (`DbDataKit.Logs`) and decides which entries every logging provider writes from the log's levels: the `logs:` section's, and the levels an administrator sets while the service runs (`ServiceLogLevels`). Every rule of the framework's `Logging` settings is replaced, a rule that names a provider as well as one that does not; the Windows event log keeps a rule of its own on top, warnings and errors only (`docs/error-handling.md`, "The level set while a service runs").

A service writes one line for each entry to its error stream with `LineLoggerProvider`, which has no level of its own. A part it makes before its host takes its logger from `EarlyLoggers`, given to the host as `EarlyLoggers`: the entries wait until the host's logger factory is made and are then written through it. A listener it runs as a web host of its own sends its entries to the service's factory with `ServiceLogging.ForwardTo`. So the service's levels decide every entry (`docs/error-handling.md`, "The log a service keeps").

A request that ends in an exception is kept with an id (`FailureDetailMiddleware`, the first step of `UseDbDataPipeline`, and `IFailureDetails`, registered by `UseDbDataHost`): the caller gets a 500 with `{"error": "<classified words> (failure <id>)", "failure": "<id>"}`, and the log line names the same id (`DbDataKit.Failures`, `docs/error-handling.md`).
