# dbdatakit-testhost

The program a server starts to run an integration's tests: in a container of the sandbox launcher, or as a child process where no sandbox
answers and `sandbox.missing` is `allow`. It reads `request.json` in the run's folder, runs each compiled test against the package's
assemblies, and writes `result.json` beside it (`IntegrationTestRun` in `DbDataKit.Runner.Packaging`).

```
dbdatakit-testhost /work
```

It exits 0 when every test ran (a failed test is an outcome in the result), and 64 when the request cannot be read, with the reason on
standard error. It opens no connection of its own: a test reaches its slots through the connection fakes of `DbDataKit.Connectors.Hosted`.
