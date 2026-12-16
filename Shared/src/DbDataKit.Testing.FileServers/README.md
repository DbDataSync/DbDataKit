# DbDataKit.Testing.FileServers

The variables of testenv's file servers and object stores, for the suites that test against them (`DbDataKit.Connections.Files.Tests`,
`DbDataKit.Connectors.Tests`, `DbDataKit.Runner.Tests`).

- `TestFileServers.Variable(name, profiles)` returns the variable's value. When it is not set, it returns null and the test skips with
  `TestFileServers.SkipReason(name, profiles)`, which names the testenv profiles to start.
- When `DBDATAKIT_TEST_REQUIRE_FILE_SERVERS` is `true`, a missing variable fails the test instead. CI sets it in the jobs that start the servers,
  so a server that did not start shows as a failure, never as a run of skipped tests.

Example: a test that signs in to the SFTP server.

```csharp
var host = TestFileServers.Variable("DBDATAKIT_TEST_SFTP_HOST", "sftp");
Assert.SkipWhen(host is null, TestFileServers.SkipReason("DBDATAKIT_TEST_SFTP_HOST", "sftp"));
```
