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
