# ERRORDETAILS-10

Built: `Redactor` moved to DbDataKit.Secrets.Abstractions with `Redactor.Process`; SecretResolverChain and the two other resolvers register with it;
the hosting library (`RedactedLogging`, wired in UseDbDataHost) redacts every log line; the Gateway's own logging copy is gone. Copies moved onto it:
Connections.Http SecretRedaction (deleted), State's endpoint redaction, Sync DriverFailures, WriteGate default, Runner host, State CLI/API scrubs,
Config.Git token, agent provider key.

Choice: a static process instance rather than a DI-only one, so code without DI (resolvers in static helpers, CLIs) registers with the same one.
Example: a test host and a CLI in the same process share it; a value a test registered is hidden in every later log line of that process.

Left: build, tests, PR.
