# DbDataKit.OdbcProxy

The protocol of the ODBC proxy: a program on a Windows machine that reads data sources through that machine's ODBC drivers for the suite's services,
which run in Linux containers. This library has both ends of it. A host serves the proxy with `OdbcProxyListener` and `OdbcProxyFlightServer`; a
caller reads a source with `OdbcProxyConnection`, a database connection of the database connection API. Both ends use the suite certificates, and
`OdbcProxyAccess` decides by the trust policy who reads which source.

How the protocol works, what a caller needs and what the proxy refuses is described in `docs/odbc-proxy.md`.

## Serving

```csharp
var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, port, suiteListener));
builder.Services.AddOdbcProxy(new OdbcProxyAccess(trustFolder), sources);
var app = builder.Build();
app.MapOdbcProxy();
await app.RunAsync();
```

`sources` names each source the proxy serves with its connection (`OdbcProxySource`); a source must be read-only. `trustFolder` is the
proxy's `trust` folder (the suite's root, its own certificate, the published policy): a caller is let in only with a suite certificate whose kind
and group a `read_source` rule names for the source. With `new OdbcProxyServerOptions { Audit = audit }` the server hands `audit` an `OdbcProxyRead`
for each call a caller the policy lets in makes: who, which source, the call, the run or person from `x-odbc-proxy-for`, and how it ended. The proxy's program
writes them to its `audit.log`.

## Reading

```csharp
await using var connection = await OdbcProxyConnection.OpenAsync(suiteClient, new OdbcProxyEndpoint(address, "windows"), "sales", onBehalfOf: "run:42");
await using var result = await connection.QueryAsync(new DatabaseCommand("SELECT id, name FROM customers WHERE region = @region",
    new Dictionary<string, object?> { ["region"] = "east" }));
```

A write or a statement is refused on the connection itself. A failure is a `ConnectionApiException`: a refusal of the proxy has the rule it named as
its code (`OdbcProxyRules`), and a failure of the source keeps the kind and code the proxy classified it with.
