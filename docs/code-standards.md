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
new copy outside the library that defines it, as `check_default_ports.py` does for ports and `check_secret_names.py` for secret names. The check names the
file, the line and the definition to use instead.

**Reviews look for copies.** A change that adds a value already defined elsewhere, or a second list of the same values, goes back to its author
with the definition it should use.

## Async work, threads and disposal

These are guidelines, not absolute rules. Code follows them unless there is a reason not to, and the reason is written where the code departs
from them: for a rule an analyzer checks, a suppression on that one place with its justification
(`[SuppressMessage("Reliability", "CA2000", Justification = "the caller owns the stream")]`), never a rule turned off for a whole project; for a
guideline no analyzer checks, a short comment at that place saying why. Each guideline below names the usual reasonable exceptions.

**Every started task is awaited or owned.** A task is awaited where it starts, or held by something that awaits it, so its exception is seen and
shutdown waits for it. A background loop held by a hosted service, which awaits it when the service stops, is owned. A real fire-and-forget, such as
a best-effort notice that may be lost, says so in a comment.

**No blocking on async code.** `.Result`, `.Wait()` and `GetAwaiter().GetResult()` tie up a thread and can deadlock; they are used only at a
program's entry point. A constructor, a `Dispose` or a synchronous interface we do not own that must call an async-only API is the usual exception;
it says so in a comment, and an async form (`IAsyncDisposable`, an async factory method) is used where one fits.

**No `async void` except event handlers.** An exception thrown from `async void` cannot be caught by the caller and usually ends the process. An
event handler that must return `void` catches and logs its own errors.

**Whoever creates a disposable disposes it.** An object is released with `using` or `await using` by the code that created it, and a class that
holds disposable fields disposes them, so release happens at a known time in a known order and nothing is left for the finalizer. When ownership is
handed on, the handoff is stated where it happens: a factory whose name or comment says the caller disposes, or a container (dependency injection,
a hosted service) that disposes what it created. Objects documented as needing no disposal, such as a `Task` or an `HttpClient` from
`IHttpClientFactory`, are left alone.

**Event handlers are removed where they were added.** A handler is removed in the scope that added it, or the subscription is a disposable that
removes it, so it cannot keep its object alive or fire after a stop has begun. A publisher and subscriber that live and end together, such as a form
and its own button, need not, and a comment says so.

**Cancellation tokens are passed on.** A method that is given a token passes it to every call that takes one, so a stop or a timeout reaches the
work underneath (`CA2016` is an error). Cleanup that must finish even after a cancellation, such as releasing a lock or writing an audit entry,
passes `CancellationToken.None` or a short timeout of its own, with a comment.

**A lock never spans an awaited or blocking call.** A lock guards a few lines of in-memory state, such as a dictionary update or a counter, and is
released at once. Callers that must take turns over slow work use a queue with one reader (`Channel<T>`) or a `SemaphoreSlim` awaited with a
timeout and a token.

**A timeout never abandons work.** A call that cannot be cancelled is awaited to its end. A watchdog beside it only logs that it is still running,
with how long and which step; it never starts a second attempt or carries on as if the first had stopped. When abandoning is the only way forward,
such as a process that will not exit, the code kills or tears down what it abandoned and logs it as an error.

**Startup and shutdown are straight-line code.** One async method starts the parts in order and another stops them in the written order, and each
step of a stop is logged with its time and any error code, so a hang shows which step it is in. Steps that are truly independent and slow, such as
stopping unrelated containers, may run together; the method awaits them at one point and logs each.

**Native and COM objects whose threading or lifetime is not documented as safe have one owner.** For objects such as wslc sessions and containers,
ODBC handles, or COM objects with apartments: one class creates and releases each object and nothing else holds it; calls into it go through one
queue with one reader, so it is never called from two threads at once; and no `Thread`, `Task.Run` or thread-pool work runs around those calls,
because a stuck native call would become a leaked thread. These three do not apply when the API documents itself as safe for concurrent use (its
documented model is followed), when it documents how to use it safely across threads, such as one connection per thread or calls only from the
creating thread (those rules are followed, and a comment links the documentation), or when a call receives, creates and keeps no handle, session,
connection or stream, such as pure computation or a stateless lookup.
