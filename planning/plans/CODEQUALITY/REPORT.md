# CODEQUALITY-1: what the async, threading and disposal analyzers find, and how to turn them on

The trial's findings, kept for the owner and a session to walk through rule by rule (CODEQUALITY-2). The recommendation below is the trial's
proposal; nothing in it is decided or turned on.

## How it was measured

- **The build:** the whole solution (`DbDataKit.slnx`, 382 projects; the JDBC projects were left out, as in every build on a development machine),
  built on Linux with `codequality-trial/run.sh`. It adds the analyzers through the switch `-p:CodeQualityTrial=true` and turns
  warnings-as-errors off for that one build. A full build took 9 to 14 minutes on 4 cores.
- **The analyzers:** the SDK's CA2000, CA2213, CA1849 and CA2012; every rule of `Microsoft.VisualStudio.Threading.Analyzers` 18.7.139 (VSTHRD);
  every rule of `AsyncFixer` 2.1.0; the async, cancellation, blocking, lock and disposal rules of `Meziantou.Analyzer` 3.0.344 (MA; its other
  rules off); and `Microsoft.CodeAnalysis.BannedApiAnalyzers` 4.14.0 (RS0030), banning `Thread`, `Task.Run`, `TaskFactory`, `ThreadPool` and
  `Parallel` in the 10 projects that own native or COM objects.
- **The counts:** `codequality-trial/count.py` reads the build log and counts each finding once per project and place. 309 of the 382 projects
  have at least one finding. Every count is split into `src` (product code, including tools and spikes) and `tests` (test projects and their
  helpers).
- **Two runs:** the first run used every rule's defaults. The second added options to CA2000 and CA2213 (below) to see how much of CA2000 is noise
  that configuration removes. The tables give the second run's counts, and the first run's count for CA2000 and CA2213.
- **The files beside this report** (`planning/plans/CODEQUALITY/`): `counts.csv` has the count per rule, project and kind (second run), and
  `counts-run1.csv` has the first run's. `findings-recommended.tsv` lists every finding of the rules this report recommends turning on (rule,
  project, src or tests, file:line:column, message), which is the work list for the fixes. They were measured on `dev` of 2026-12-18; line numbers
  move as the code changes. `codequality-trial/run.sh` followed by `python3 -I codequality-trial/count.py` rebuilds the counts and the full list
  (`findings.tsv`, 56,103 lines, too large to commit).
- **The samples:** for each rule with findings, a random sample of its findings (up to 12 per rule in `src`, fewer for small or plainly
  uniform rules), plus the most common APIs it names. Each sampled finding was read in the code and sorted into one of three classes:
  - **real:** the code breaks a guideline of `docs/code-standards.md`, "Async work, threads and disposal", and no exception of that guideline
    applies;
  - **reasonable:** the code departs from the rule, but an exception the guidelines already allow applies;
  - **noise:** the rule is wrong about this code, or checks something no guideline asks for.

## What the guidelines need, and what can check it

| Guideline | Rule that checks it | Result |
| --- | --- | --- |
| 1. Every started task is awaited or owned | VSTHRD110, MA0134 (an unawaited call whose task is dropped) | 5 findings, all real. No rule sees an explicit discard (`_ = Task.Run(...)`, `_ = SomethingAsync()`): 14 such lines in `src` stay a matter for review |
| 2. No blocking on async code | VSTHRD002 (and its duplicates VSTHRD104, MA0045's `GetResult`, CA1849's `.Result`) | 267 findings, mostly real |
| 3. No `async void` | VSTHRD100, AsyncFixer03; VSTHRD101 for async lambdas given to a `void` delegate | 0, 0 and 1 (the guideline's event-handler exception) |
| 4. Whoever creates a disposable disposes it | CA2000, CA2213 | CA2000: about a quarter real after tuning; CA2213: mostly noise |
| 5. Event handlers are removed | none of the trialled analyzers | stays a matter for review |
| 6. Cancellation tokens are passed on | MA0040 (a token is in scope and not passed); CA2016 is already an error | 120 in `src`, nearly all real |
| 7. A lock never spans an awaited or blocking call | the compiler refuses `await` inside `lock`; no analyzer sees a blocking call under a lock | stays a matter for review |
| 8. A timeout never abandons work | none | stays a matter for review |
| 9. Startup and shutdown are straight-line code | none | stays a matter for review |
| 10. Native and COM objects have one owner | RS0030 with a list of banned APIs | 3 real findings in 11; the ban per project is too coarse |

## Counts and samples, rule by rule

Counts are from the second run. "Projects" counts the projects with at least one finding of that rule.

### Rules recommended for turning on

| Rule | What it flags | src | tests | Projects | Sample: real / reasonable / noise |
| --- | --- | --- | --- | --- | --- |
| VSTHRD002 | `.Result`, `.Wait()`, `GetAwaiter().GetResult()` | 174 | 93 | 74 | src 9 / 3 / 0 of 12; tests 0 / 5 / 0 of 5 |
| MA0040 | a call with a token overload, when a token is in scope and not passed | 120 | 5,041 | 124 | src 7 / 0 / 1 of 8 |
| CA2000 (tuned) | a disposable created and never disposed | 101 (282 untuned) | 354 (1,496 untuned) | 97 | src 3 / 4 / 7 of 14 |
| VSTHRD110 | a task-returning call whose result is dropped | 2 | 3 | 3 | 5 / 0 / 0 of 5 (all of them) |
| VSTHRD100, AsyncFixer03 | `async void` methods | 0 | 0 | 0 | none to sample |
| CA2012 | a `ValueTask` awaited twice or stored | 0 | 0 | 0 | none to sample |
| VSTHRD101 | an async lambda given to a `void` delegate | 1 | 0 | 1 | 0 / 1 / 0 of 1 |
| VSTHRD114 | `null` returned from a `Task`-returning method | 0 | 2 | 1 | 2 / 0 / 0 of 2 |
| RS0030 | a banned API (`Task.Run`, `Thread`, the thread pool) | 11 | 0 | 4 | 3 / 0 / 8 of 11 (all of them) |

**VSTHRD002 (guideline 2).** Most of the findings in `src` are synchronous command code that calls async engine code and blocks on it. Examples of
real findings:
- `Shared/src/DbDataKit.Build.Commands/InitCommand.cs:83` and `LoadSampleDataCommand.cs:123` (`DbDataBuild/src/DbDataBuild.Cli`) run
  `Task.Run(() => ...Async(...)).GetAwaiter().GetResult()`: a command of the Build command line is synchronous all the way up to `CliApp.Run`, so
  every engine call in it blocks a thread. `DbDataKit.Build.Commands` (33) and `DbDataBuild.Cli` (9) hold about a quarter of all findings in `src`,
  and fixing them means making the command interface async, not editing each line.
- `Shared/src/DbDataKit.Runner/Scheduler/RunnerScheduler.cs:946` blocks on `SupportsDryRunAsync(...)` inside the Runner's server, and
  `Shared/src/DbDataKit.Runner.Protocol.Server/RunTracking.cs:83` blocks on a store write.
- `DbDataSync/src/DbDataSync.TaskRunner/Runner/DrainJob.cs:517` (21 in that project) and `DbDataSync/src/DbDataSync.Drivers.Descriptor/DriverScriptHost.cs:34`.

Reasonable findings: `Shared/src/DbDataKit.Connections.FlightSql/FlightSqlDataReader.cs:260` (`DbDataReader.Close` is a synchronous interface we
do not own) and `Shared/src/DbDataKit.Authoring.Server/WorkspaceBuilds.cs:320` (a `Dispose` that waits up to 20 seconds for running builds). Both
are the guideline's exception and take a suppression with its reason.

In tests, the findings are fixtures that start a server in a constructor (`Shared/tests/DbDataKit.Jobs.Tests/Harness.cs:30`,
`Shared/tests/DbDataKit.Connections.Http.Tests/FakeOAuthServer.cs:58`): reasonable today, and fixed by `IAsyncLifetime`. Test methods are already
covered by xunit's own `xUnit1031`, which is on.

VSTHRD104 (3), MA0045's `GetResult` findings and CA1849's `.Result` findings flag the same places again and are not needed beside VSTHRD002.

**MA0040 (guideline 6).** CA2016, already an error, catches a token parameter that is not passed on. MA0040 also catches the tokens a method can
reach in other ways: `context.CancellationToken` of a gRPC call, `HttpContext.RequestAborted`, a class's own stop token. Examples of real findings:
- `DbDataGateway/src/DbDataGateway.Worker/WorkerFlightServer.cs:108`, `Shared/src/DbDataKit.Serving.FlightSql/ServingFlightServer.Prepared.cs:90`
  and `Shared/src/DbDataKit.Runner.Protocol.Server/RunnerProtocolService.Hosted.cs:75`: `responseStream.WriteAsync(...)` without the call's
  token, so a client that leaves does not stop the write.
- `DbDataRunner/src/DbDataRunner.Server/RunnerCli.cs:427`: `SupportsDryRunAsync(task)` with `context.Cancellation` in scope.
- `Shared/tools/DbDataKit.Tools.XmlaForwarder/TcpForwarder.cs:25`: `Task.Run(AcceptAsync)` with `_stop.Token` in scope.
- `DbDataKit/src/DbDataKit.Server/ConsoleHost.cs:288` and `:338`: a response written without `context.RequestAborted`.

The one finding outside the guideline is `Shared/src/DbDataKit.Serving.Conformance` (25 findings): a test library kept under `src`, where the
rule asks for xunit's `TestContext.Current.CancellationToken`. In tests the rule has 5,041 findings, all of this kind, and xunit's own
`xUnit1051` is the rule for that.

**CA2000 (guideline 4).** Untuned, 282 findings in `src` and 1,496 in tests. The most common types were `StringWriter` (439),
`HttpClientHandler` (112) and `HttpRequestMessage` (88): an in-memory writer has nothing to release, and a handler given to an `HttpClient` is
disposed by that client. Four options remove most of that noise, and the second run used them:

```
dotnet_code_quality.CA2000.dispose_ownership_transfer_at_constructor = true
dotnet_code_quality.CA2000.dispose_ownership_transfer_at_method_call = true
dotnet_code_quality.CA2000.excluded_type_names_with_derived_types = T:System.IO.StringWriter|T:System.IO.StringReader|T:System.IO.MemoryStream|T:System.Net.Http.HttpContent|T:System.Net.Http.HttpRequestMessage|T:Terminal.Gui.ViewBase.View
```

With them, 101 findings in `src` remain. Of 14 sampled:
- real: `DbDataKit/src/DbDataKit.Server/IdentityHost.cs:95` opens the console's encrypted secret store into a resolver chain that never disposes
  it; `Shared/src/DbDataKit.Host/ReleaseAttestation.cs:222` drops the signer certificate from `VerifySignatureForData`;
  `Shared/src/DbDataKit.Runner/Scheduler/RunnerScheduler.cs:656` acquires a runtime view and holds it in a variable for 18 lines before the
  `using` that releases it, so an exception between them leaks it. In the first run, `Shared/src/DbDataKit.Hosting.Certificates/ManagementCertificate.cs:183`
  dropped a reloaded certificate with the same thumbprint without disposing it.
- reasonable: ownership handed on after a method call the options do not follow (`Shared/src/DbDataKit.Host/HostEndpoints.cs:117`,
  `Shared/src/DbDataKit.Connections.Files/FileStores.cs:16`), and objects that a dependency-injection container disposes.
- noise: `Shared/src/DbDataKit.Connections.Files/SshStores.cs:212` (disposed in a `catch`, then returned to its owner), a `CodedInputStream`
  over a byte array, an `await using` of a value that may be `null`, `HttpMessageInvoker(inner, disposeHandler: false)`, and a spike's
  `SqlConnection`.

**VSTHRD110 (guideline 1).** All 5 are real. `Shared/src/DbDataKit.Build.Commands/PlanningSession.cs:80` and
`Shared/src/DbDataKit.Runner.Limits/OdbcCapabilities.cs:72` start `process.StandardError.ReadToEndAsync()` and drop the task (it is there so a full
error pipe does not block the child process, so the fix is to keep the task and await it), and three Build tests start `WebServer.StartAsync()`
without awaiting it. MA0134 reports the same 5 places, so only one of the two is needed.

**VSTHRD100, AsyncFixer03 and CA2012 (guidelines 3 and 1).** No findings. Turning them on costs nothing and keeps it that way.

**VSTHRD101 (guideline 3).** One finding, `Shared/src/DbDataKit.Views.Export/ChromiumExporter.cs:213`: an async handler of the browser page's
`Request` event that catches its own errors, which is the guideline's exception; it takes a suppression with that reason.

**VSTHRD114.** 2 findings, both real: a test double that returns `null` for a `Task`
(`DbDataGateway/tests/DbDataGateway.Tests/Hosting/GatewayCommandSurfaceTests.cs:23` and `:25`), which throws a `NullReferenceException` when it is
awaited. MA0022 reports the same 2.

**RS0030 (guideline 10).** All 11 findings were read:
- real (3): `Shared/src/DbDataKit.Odbc.Metadata/OdbcNativeFunctions.cs:77`, `:149` and `:161` run ODBC calls on the thread pool through `Task.Run`.
  A `SemaphoreSlim` lets only one call in at a time, but a call that hangs in the driver keeps a pool thread for good, which is what the guideline
  forbids.
- noise (8): `Task.Run` around managed async work in projects that also own native objects: socket and pipe accept loops
  (`Shared/src/DbDataKit.Sandbox/HostSandboxClient.cs:216`, `Shared/src/DbDataKit.Sandbox/SandboxLauncher.cs:256`), reading a process's output
  (`Shared/src/DbDataKit.Host/HostRuns.cs:393`), and the 32-bit worker's watchdog (`DbDataGateway/src/DbDataGateway.Worker/Program.cs:31`). A
  ban per project cannot tell these apart from native calls. `DbDataKit.Sandbox.Wslc`, the project the guideline was written for, has no
  finding: its calls already go through one owner.

### Rules not recommended

| Rule | What it flags | src | tests | Projects | Why not |
| --- | --- | --- | --- | --- | --- |
| VSTHRD111, MA0004 | an `await` without `ConfigureAwait` | 4,488; 4,786 | 21,696; 4,703 | 219; 229 | noise: no code of the suite runs under a synchronization context that `ConfigureAwait(false)` would avoid (ASP.NET Core, console hosts, xunit). No guideline asks for it, and `src` already has 2,371 `ConfigureAwait(false)` calls written by habit |
| MA0045 | a synchronous call that has an async form, in any method | 4,081 | 875 | 179 | noise: it asks to make synchronous code async. 1,634 of the findings are in `DbDataKit.State`, whose stores are synchronous by design. Its `GetResult` findings repeat VSTHRD002 |
| MA0042, CA1849, VSTHRD103, AsyncFixer02 | a synchronous call with an async form, inside an async method | 425, 301, 292, 59 | 1,291, 1,133, 1,121, 917 | 70 to 141 | mostly noise: the most common calls are `TextWriter.WriteLine` to a console or a `StringWriter` (154 of CA1849's 301), `File.ReadAllText` of a small configuration file, `DbDataReader.IsDBNull` on a row already read, and `SqlConnection.ChangeDatabase` (23), whose async form in SqlClient runs the same synchronous code. The four rules flag the same places. The real cases among them (`.Result` on a task) are VSTHRD002's |
| MA0032 | a call with a token overload when there is no token in scope | 277 | 924 | 68 | outside the guidelines: guideline 6 is about passing on a token a method has. 137 of 277 are in the synchronous Build commands, which get tokens when they become async |
| CA2213 | a disposable field a class does not dispose | 42 (36 untuned) | 57 (56 untuned) | 42 | mostly noise: `SemaphoreSlim` (30, which releases nothing unless its wait handle is used), Terminal.Gui views that their parent view disposes (15 in the first run), `TcpListener` stopped with `Stop`. Its exclusion option did not take effect, and CA1001 (already an error) catches the case that matters, a class that holds disposables and is not disposable |
| VSTHRD105 | `ContinueWith` and `StartNew` without a scheduler | 1 | 4 | 5 | noise: the ambient scheduler is the default one everywhere in the suite, which never installs its own. All 5 read (`Shared/src/DbDataKit.Views.Export/ChromiumExporter.cs:351`, four tests) |
| VSTHRD011 | `Lazy<Task<T>>.Value` | 1 | 2 | 2 | noise: the deadlock it names needs a main thread the suite does not have. All 3 read; the one in `src` (`Shared/src/DbDataKit.Sandbox/SandboxLauncher.cs:225`) also removes a finished pull, so a failed one is not cached |
| VSTHRD003 | awaiting a task started elsewhere | 36 | 61 | 36 | noise: the deadlock it guards against needs a `JoinableTaskFactory` and a main thread, which the suite does not have. The flagged code awaits a `TaskCompletionSource` or a stored start task, which is correct |
| VSTHRD200, MA0137, MA0138, MA0156, MA0157 | the `Async` suffix on method names | 292, 247, 1, 31, 54 | 648, 604, 0, 44, 1 | 24 to 144 | style, not a guideline. 108 findings are controller actions of `DbDataKit.Server`, which ASP.NET Core names without the suffix, and MA0156 and MA0157 contradict each other on `IAsyncEnumerable` methods |
| AsyncFixer01, VSTHRD202 | `async`/`await` that could return the task directly | 111, 109 | 127, 78 | 68 to 85 | noise: dropping `async` changes where an exception is thrown and when a `using` ends, for a saving too small to measure |
| AsyncFixer04 | an async operation started inside a `using` and not awaited there | 11 | 25 | 19 | mostly reasonable: a process's output read in a `using` block that waits for the process to exit before it ends |
| AsyncFixer06 | a lambda returning `Task<T>` given where `Func<Task>` is expected | 0 | 54 | 4 | noise: test helpers (`Rpc.ExpectAsync`) that wait for a refusal and do not need the result |
| MA0158 | `object` used as a lock instead of `System.Threading.Lock` | 88 | 13 | 50 | not a guideline: a modernisation with no change in behaviour |
| MA0079, MA0080 | `await foreach` without `WithCancellation` | 0, 2 | 46, 31 | 10 | tests only; xunit's `xUnit1051` is the rule for tokens in tests |
| VSTHRD104, MA0100, MA0022, MA0134 | duplicates of other rules, or one finding of noise | 3, 1, 0, 2 | 0, 0, 2, 3 | 1 to 3 | VSTHRD104 repeats VSTHRD002, MA0134 repeats VSTHRD110, MA0022 repeats VSTHRD114; MA0100's one finding (`Shared/src/DbDataKit.Hosting.Certificates.Windows/AdcsCertificateEnroller.cs:51`) disposes nothing |

## Recommendation

Every product treats warnings as errors, so a rule that is turned on at warning or at error fails the build the same way. The real choices are
which rules, in which code, and in what order. A rule goes on only once its findings are fixed or carry a suppression with its reason, so each
step below is one pull request: fix the findings, then turn the rule on.

**The rules to turn on (as errors, in the root `.editorconfig` beside the five there):**

| Step | Rules | Where | Findings to fix or justify | Effort |
| --- | --- | --- | --- | --- |
| 1 | VSTHRD100, AsyncFixer03, CA2012, VSTHRD101, VSTHRD110, VSTHRD114 | all code | 8 (one is a suppression) | small: one pull request |
| 2 | MA0040 | `src` only (product code, tools and test libraries kept under `src`) | 120 | small to medium: mostly adding a token that is already in scope |
| 3 | VSTHRD002 | all code | 267: about 50 small fixes, a few suppressions (`Dispose`, `DbDataReader.Close`), test fixtures moved to `IAsyncLifetime`, and the Build and Sync command paths made async | medium to large: the Build commands' synchronous interface (`DbDataKit.Build.Commands`, `DbDataBuild.Cli`) and `DbDataSync.TaskRunner` are each a pull request of their own |
| 4 | CA2000 with the four options above | `src` only | 101 | medium: about a quarter are leaks to fix, the rest a `using` that costs nothing or a suppression naming the owner |

**Banned APIs, narrowed:** RS0030 is kept only in the projects whose job is to wrap a native or COM object: `DbDataKit.Odbc.Metadata`,
`DbDataKit.Connections.Odbc` and `DbDataKit.Sandbox.Wslc`. In the other seven trialled projects the `Task.Run` calls are around managed work, and
the ban there is noise. The three findings in `OdbcNativeFunctions` need a design change, one thread that owns the ODBC handles and a queue of calls
to it (the way `DbDataKit.Sandbox.Wslc` works), not a suppression. They are the first findings of that step.

**What stays a matter for review:** guidelines 5, 7, 8 and 9, explicit discards of tasks (guideline 1), and locks around blocking calls. No
trialled analyzer checks them.

**How an exception is written, and the check that enforces it:**
- A suppression is `[SuppressMessage("<category>", "<id>", Justification = "<the reason>")]` on the one member, or, for a single statement,
  `#pragma warning disable <id> // <the reason>` with its matching `restore`. Today's code already follows this: its 12 `SuppressMessage` attributes all
  have a justification and nearly all of its `#pragma warning disable` lines have a comment.
- A new repository check, `scripts/check_suppressions.py`, refuses a `SuppressMessage` with no `Justification`, a `#pragma warning disable` with no
  comment on its line, a `#pragma warning disable` with no rule id, and any `dotnet_diagnostic.<id>.severity` that lowers a rule outside the root
  `.editorconfig` (a project or folder turning a rule off for itself).
- Where a rule applies (all code, or `src` only) is set once, in the root `.editorconfig`, by folder: a `[**/tests/**.cs]` section lowers MA0040
  and CA2000 for test code. This is the one place a rule is set for more than one file at a time, and it is not a project opting out; the section
  of `docs/code-standards.md` on the escape hatch would say so.

**The packages to add when step 1 lands:** `Microsoft.VisualStudio.Threading.Analyzers` and `AsyncFixer` for every project, in the root
`Directory.Build.props`, and `Microsoft.CodeAnalysis.BannedApiAnalyzers` for the three projects above. `Meziantou.Analyzer` is needed only for
MA0040; the trial measured nothing it adds beyond that one rule, and its 200 other rules would all have to be listed as off.

**The cost to every build:** the trial build with every trialled analyzer on took 9 to 14 minutes on a shared 4-core machine; a build without
them was not timed on the same machine, so the trial does not say what the analyzers add. The recommended set is a fraction of the trialled one.
Step 1's pull request times a full build before and after on one machine and records the difference.

## The trial's files

The trial's switch stays in the repository so the counts can be measured again: `-p:CodeQualityTrial=true` in the root `Directory.Build.props`
adds the analyzers (their four versions are in `Directory.Packages.props`) and `codequality-trial/trial.globalconfig`, and
`codequality-trial/BannedSymbols.txt` in the projects that own native or COM objects. A normal build does not set the switch, so none of it takes
effect there. `codequality-trial/run.sh` builds the solution with it and writes the build log; `codequality-trial/count.py` writes
`codequality-trial/counts.csv` and `findings.tsv` from that log (both left out of git).
