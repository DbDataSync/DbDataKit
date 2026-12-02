# SANDBOX-5 work in progress

Branch `backup/sandbox-5`, from `origin/next` 281c265f6.

## Plan

- The manifest marker: a task declares the capability `hosted-connections` (a free label of `package/1`, so the frozen reader does not change);
  a .NET job assembly marks it with `[assembly: HostedConnections]` and the manifest generator writes it.
- Which code is the suite's: a package run by a runtime (`launch.runtime`), the built-in packages, and an executable whose command is a
  program of the suite on the Runner (not a file of the package). Everything else is author code.
- A run of author code: a task that declares `hosted-connections` runs in the sandbox launcher's container with the task host inside it
  (the task host's folder and the package are shared once under their hashes), and reaches the Runner's socket through a relay socket in its
  run folder; the run is given no login (ResolveConnection refused, no slot variables). Any other task runs only when an administrator allowed
  its version: a posture choice `unsandboxed` with the scope `<package>@<version>`, audited by the guard.
- Labels on the run (`runs.run.isolation`, `isolation_note`), the definitions listing per version, and the Runner's Packages and Runs screens.
- `sandbox run` becomes `trial run`; `package require-sandbox-run` becomes `package require-trial-run`, the old verb warns.

## Built so far

- Executor: suite code as before (labelled), hosted author code in the launcher's container (task host and package shared by hash, relay
  socket in the run folder, no login), other author code only with the `unsandboxed` allowance of its version; refusals name the version and
  the screen, or `sandbox.missing`; audit rows `runner.run.unsandboxed`. Tests: `SandboxedTaskTests` (6 on SQLite, the container one with Docker).
- Server: `sandbox:` section into the host; API: run `isolation`, version `isolation`, `waiting_versions`, the allowance's scope check;
  screens: Packages (Runs as, Allow unsandboxed, waiting line), Runs (Runs as). `SandboxRuleTests` written, not yet run.
- Trial run rename: verb, API route, docs; `scripts/tests/test_trial_run_word.py`.
- Docs: integrations.md "How a package runs", sandbox.md, Runner README, ui-editors row, release notes.

## Open questions and defaults

Written as SANDBOX-P55 to SANDBOX-P63 in the subject file.
