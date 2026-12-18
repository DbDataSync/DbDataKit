# DbDataKit.Testing.Ports

Ports for the hosts a test starts, in every suite.

- A host whose port the test does not need before it starts binds port 0 itself, and the test reads the port back from it (`app.Urls`, Kestrel's
  `IServerAddressesFeature`, a `TcpListener`'s `LocalEndpoint`).
- A host whose ports must be known before it starts takes them from `TestPorts.Free()` and starts through `TestPorts.StartAsync(build)` (a
  `WebApplication`, or any host with its own start and dispose), which builds it again on new ports when one was taken in the meantime, up to five
  times. An `HttpListener`, which cannot bind port 0, starts through `TestPorts.StartHttpListener(port => $"http://127.0.0.1:{port}/")`.
- `Free()` hands out loopback ports between 20000 and 30000, below the range the system gives outgoing connections and port-0 binds, each once per
  process.

A test never finds a port by binding port 0 and letting it go: the port is in the range outgoing connections take theirs from, so another
connection can hold it before the host binds it (`scripts/check_test_ports.py` fails on such code).

Example: a test needs a server's address in another server's settings before either starts.

```csharp
var runner = await TestPorts.StartAsync(() => RunnerServer.Build(settings with { Listen = new Uri($"https://127.0.0.1:{TestPorts.Free()}") }, certificate, log, state));
```
