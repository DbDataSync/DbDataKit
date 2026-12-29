# Code standards
<!-- reviewed: 2026-12-14 -->

Each fact the suite depends on is written once. A reader who changes it changes one place, and every part of the suite follows.

**One definition per fact.** A name, a list of known values, a default, a limit, a port or a file location is defined once, in shared code that
every part using it can reach, and everything else refers to that definition: other libraries, services, command lines, scripts and tests. That
place is often not the library of the subject the fact belongs to: it is the lowest shared library that all its users already depend on, so that
using the definition never pulls in more than it needs. A copy of the value in another place is a defect, even when it is spelled the same today.
Example: the database engine names (`sqlserver`, `postgres`, `duckdb`) and their aliases are constants in `EngineNames`, in
`DbDataKit.Dialect.Abstractions`, a library with no dependencies. Connections, dialects, Build's targets, the state settings, the host and the
tests all use those constants. They aren't in the connections library, because that library would bring configuration and secrets into the state
library and the host, which only need the names. None of them types `"sqlserver"` itself.

**The same thing has the same name everywhere.** A value keeps its name in every format, setting, command option, message and document. A new
option takes its values from the existing definition rather than choosing its own. Example: `install.sh --state-database` takes `postgres`, and
`sqlserver` later, because those are the names a connection and the state settings use. An alias, such as `mssql` for `sqlserver`, is accepted
only where the library that defines the value lists it, and the suite always writes the main name.

**Look before adding a value.** Before writing a new constant, a list of values or a `switch` over known values, search for where that set already
lives: `git grep` for the values themselves, the lowest shared library its users reach, and `docs/formats.json` for a format. Use it, or extend it there,
so the set stays in one place. When none exists and a second place needs the set, it moves to a library under `Shared/src` first (CLAUDE.md,
"Reusable libraries live under `Shared/`").

**Tests use the same definitions.** A test names a value through the definition the product uses, so a renamed value cannot leave tests passing
on the old name. A test may write a literal only where the literal is what it tests: a file a person writes by hand, a refused old name, the text
of a message.

**A fact that keeps being copied gets a check.** When a kind of value has been copied before, a repository check (`scripts/check_*.py`) refuses a
new copy outside the library that defines it, as `check_default_ports.py` does for ports, `check_secret_names.py` for secret names and
`check_run_outcome_names.py` for the outcome of a run that completed with failures, and `check_defined_sets.py` for the project kinds, the
definition kinds, the home roles, the data root, a subscription's statuses and a release's states, with the screens' TypeScript copies of them
(`projectKinds.ts`, `definitionKinds.ts`, `homeRoles.ts`, and the two in the console's `delivery.ts` and `releases.ts`) held to the C# words. The check names the file, the line and the definition to use
instead.

**Reviews look for copies.** A change that adds a value already defined elsewhere, or a second list of the same values, goes back to its author
with the definition it should use.

## Async work, threads and disposal

These are guidelines, not absolute rules. Code follows them unless there is a reason not to, and the reason is written where the code departs from
them:
- For a rule an analyzer checks: a suppression on that one place with its justification
  (`[SuppressMessage("Reliability", "CA2000", Justification = "the caller owns the stream")]`), never a rule turned off for a whole project.
- For a guideline no analyzer checks: a short comment at that place saying why.

The guidelines, each with its usual exceptions:

1. **Every started task is awaited or owned.** A task is awaited where it starts, or held by something that awaits it, so its exception is seen and
   shutdown waits for it.
   - Exception: a background loop held by a hosted service, which awaits it when the service stops, counts as owned.
   - Exception: a real fire-and-forget, such as a best-effort notice that may be lost, says so in a comment.
2. **No blocking on async code.** `.Result`, `.Wait()` and `GetAwaiter().GetResult()` tie up a thread and can deadlock, so they appear only at a
   program's entry point.
   - Exception: a constructor, a `Dispose` or a synchronous interface we do not own that must call an async-only API. A comment says so, and an
     async form (`IAsyncDisposable`, an async factory method) is used where one fits.
3. **No `async void`.** An exception thrown from `async void` cannot be caught by the caller and usually ends the process.
   - Exception: an event handler that must return `void`. It catches and logs its own errors.
4. **Whoever creates a disposable disposes it.** The code that creates an object releases it with `using` or `await using`, and a class that holds
   disposable fields disposes them, so release happens at a known time in a known order and nothing is left for the finalizer.
   - Exception: ownership is handed on. The handoff is stated where it happens: a factory whose name or comment says the caller disposes, or a
     container (dependency injection, a hosted service) that disposes what it created.
   - Exception: an object documented as needing no disposal, such as a `Task` or an `HttpClient` from `IHttpClientFactory`.
5. **Event handlers are removed where they were added.** A handler is removed in the scope that added it, or the subscription is a disposable that
   removes it, so it cannot keep its object alive or fire after a stop has begun.
   - Exception: a publisher and a subscriber that live and end together, such as a form and its own button. A comment says so.
6. **Cancellation tokens are passed on.** A method given a token passes it to every call that takes one, so a stop or a timeout reaches the work
   underneath (`CA2016` is an error).
   - Exception: cleanup that must finish even after a cancellation, such as releasing a lock or writing an audit entry. It passes
     `CancellationToken.None` or a short timeout of its own, with a comment.
7. **A lock never spans an awaited or blocking call.** Holding a lock while waiting on I/O, a native call or another task is how deadlocks and
   stalls start. Callers that must take turns over slow work use a queue with one reader (`Channel<T>`) or a `SemaphoreSlim` awaited with a timeout
   and a token.
   - Exception: a lock around a fast synchronous change to in-memory state, such as a dictionary update or a counter. That is what locks are for,
     and it needs no comment.
8. **A timeout never abandons work.** A call that cannot be cancelled is awaited to its end. A watchdog beside it only logs that it is still
   running, with how long and which step; it never starts a second attempt or carries on as if the first had stopped.
   - Exception: abandoning is the only way forward, such as a process that will not exit. The code kills or tears down what it abandoned and logs
     it as an error.
9. **Startup and shutdown are straight-line code.** One async method starts the parts in order and another stops them in the written order, and
   each step of a stop is logged with its time and any error code, so a hang shows which step it is in.
   - Exception: steps that are truly independent and slow, such as stopping unrelated containers, may run together. The method awaits them at one
     point and logs each.
10. **Native and COM objects whose threading or lifetime is not documented as safe have one owner.** This covers objects such as wslc sessions and
    containers, ODBC handles, and COM objects with apartments. One class creates and releases each object and nothing else holds it; calls into it
    go through one queue with one reader, so it is never called from two threads at once; and no `Thread`, `Task.Run` or thread-pool work runs
    around those calls, because a stuck native call would become a leaked thread.
    - Exception: the API documents itself as safe for concurrent use. Its documented model is followed.
    - Exception: the API documents how to use it safely across threads, such as one connection per thread or calls only from the creating
      thread. Those rules are followed, and a comment links the documentation.
    - Exception: the call receives, creates and keeps no handle, session, connection or stream, such as pure computation or a stateless lookup.
