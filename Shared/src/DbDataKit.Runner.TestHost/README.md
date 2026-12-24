# dbdatakit-testhost

The program a server starts to run the tests of author code: in a container of the sandbox launcher, or as a child process where no
sandbox answers and `sandbox.missing` is `allow`. It runs one of two kinds of request from the run's folder:

- **An integration's tests:** it reads `request.json`, runs each compiled test against the package's assemblies, and writes `result.json`
  beside it (`IntegrationTestRun` in `DbDataKit.Runner.Packaging`).
- **A Sync script's test:** when the folder holds `script-test.json`, it compiles the script from the configuration folder's copy, with its
  packages from the run's package store and no network, runs it against generated input, and writes `script-test-result.json`
  (`ScriptTestRun` in `DbDataKit.Sync.Scripting`).

```
dbdatakit-testhost /work
```

It exits 0 when it ran (a failed test is an outcome in the result), and 64 when the request cannot be read, with the reason on standard
error. It opens no connection of its own: an integration's test reaches its slots through the connection fakes of
`DbDataKit.Connectors.Hosted`, and a script's test uses none.
