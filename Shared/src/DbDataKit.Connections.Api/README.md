# DbDataKit.Connections.Api

What every connection API shares. A connection API is the interface author code uses to reach one sort of system: the files API
(`DbDataKit.Connections.Api.Files`), the database API (`DbDataKit.Connections.Api.Database`) and the HTTP API (`DbDataKit.Connections.Api.Http`).
Each is a contract package. It references the .NET framework and the other connection API packages, and Apache.Arrow for the database API. A
plugin or an integration can build against them without the rest of the suite. The connectors that implement them are in `DbDataKit.Connectors`.

## Versions

Each API has a name and a version, written `files/1`, `database/1`, `http/1` (`FilesApi.Id`, `DatabaseApi.Id`, `HttpApi.Id`). Once the suite
publishes a version, it does not change: a change to an API is the next version, and a package built against version 1 keeps working while
version 2 exists.

The suite is in its first development, and version 1 of each API still changes in place, with no new number. The APIs are not listed in
`docs/formats.json`, and no repository check freezes their public types yet. Rebuild a package against the current contract packages when they
change.

## Failures

A failed call throws `ConnectionApiException`. Its `Failure` has a kind and a code:

```csharp
try { await files.OpenReadAsync("/orders/2026-11-30.csv"); }
catch (ConnectionApiException e) when (e.Failure.Kind == ConnectionApiFailureKind.NotFound) { /* the file is not there yet */ }
catch (ConnectionApiException e) when (e.Failure.IsTemporary) { /* try again later */ }
```

- `Network`, `Timeout`, `RateLimited` and `Unavailable` are temporary: `IsTemporary` is true, and trying again can help.
- `Login`, `Tls`, `Permission`, `Syntax`, `Unsupported`, `NotFound` and `Other` are permanent. A retry repeats them, and a retried wrong password
  can lock an account.
- The code is short and safe to log: `http-404`, `sftp-not-found`, `host-key-refused`, `gate-readonly`.
- The message is a fixed sentence for the kind, followed by the code. It never holds the system's own message, a value, a path or a secret.

The kinds are those of the suite's connection failures (`ConnectionFailureKind` in `DbDataKit.Connections.Abstractions`), with the same names in
the same order. A connector passes what it caught as the inner exception, so the process that holds the connection can log the whole error. Only
the failure is meant to leave that process.
