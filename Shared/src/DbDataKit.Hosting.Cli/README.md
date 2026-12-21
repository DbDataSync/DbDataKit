# DbDataKit.Hosting.Cli

Plain command classes, no CLI framework: `Execute(string[] args, IConsole console)` returns an exit code (0 ok, 1 failure, 2 usage, 3 not elevated).

- `ServiceCommand`: `install|uninstall|start|stop|restart|status|check|unit|run`. `check` checks the registration, the account and the directory permissions, and prints the startup-failure file of a suite service. Options: `--account`, `--allow-localsystem`, `--data-dir`, `--dry-run`, `--allow-downgrade --installed-version`. The password of a `DOMAIN\user` account is asked for without echo at a terminal, or is the first line of stdin when piped; `--password` and `--password-stdin` are refused. Mutating verbs need elevation (`IElevationChecker`, default `Environment.IsPrivilegedProcess`); dry run does not.
- `CertCommand`: `status`/`show` (read-only; reports an unreadable certificate instead of throwing), `ensure` (create/rotate if needed), `renew` (replace the managed self-signed certificate now, for a service that has not joined a console: a console renews the certificate of a server that joined it, and a certificate renewed here is not on its list), `check` (exit 1 when rotation is due).
- Products provide a `ServiceCommandContext` (name, binary, layout, principal resolver, optional systemd unit) and inject the real `WindowsServiceControlManager`, `FileSystemAclService` and a `WindowsPrincipalResolver`.

UAC relaunch is not implemented (message only).

`ServiceCommandContext` also takes `StartMode`, `Failure` (restart delays and reset period), `Dependencies`, `SidType`, `RequiredPrivileges`, and `DataDirectoryArgument` (how `--data-dir` reaches the service command line when the host reads its data directory from configuration rather than a `--data-dir` option).

`HostingNouns.Service(ServiceCommand)` and `HostingNouns.Cert(CertCommand)` expose these commands as the shared `service` and `cert` nouns of `DbDataKit.Cli`'s `NounRouter`, so a product's command line has
`<program> service install` and `<program> cert show` under the same names as every other product's.


`SuiteServiceRegistration` is how the ODBC proxy registers its Windows service: `Context(service, program, data folder, ...)` gives its command line,
start mode, failure actions and folders, and the proxy's `service install` calls it (`docs/odbc-proxy.md`, "The proxy as a Windows service").

The suite's four services register no service: the host service runs them in containers. `ContainerServiceCommands` holds what their command lines
answer instead: `service`, and the console's `setup single-server`, are refused through `NounRouter`'s removed commands with a message that names the
host service, exit code 2, and are left out of the help.
