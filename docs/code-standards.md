# Code standards
<!-- reviewed: 2026-12-14 -->

Each fact the suite depends on is written once. A reader who changes it changes one place, and every part of the suite follows.

**One definition per fact.** A name, a list of known values, a default, a limit, a port or a file location is defined once, in the library that
owns it, and everything else refers to that definition: other libraries, services, command lines, scripts and tests. A copy of the value in another
place is a defect, even when it is spelled the same today. Example: the database engine names (`sqlserver`, `postgres`, `duckdb`) are constants in
the connections library; the Gateway's validation, Build's targets, the state settings and the tests all use those constants, and none of them
types `"sqlserver"` itself.

**The same thing has the same name everywhere.** A value keeps its name in every format, setting, command option, message and document. A new
option takes its values from the existing definition rather than choosing its own. Example: `install.sh --state-database` takes `postgres`, and
`sqlserver` later, because those are the names a connection and the state settings use. An alias, such as `mssql` for `sqlserver`, is accepted
only where the owning library lists it, and the suite always writes the main name.

**Look before adding a value.** Before writing a new constant, a list of values or a `switch` over known values, search for where that set already
lives: `git grep` for the values themselves, the library that owns the subject, and `docs/formats.json` for a format. Use it, or extend it there,
so the set stays in one place. When none exists and a second place needs the set, it moves to a library under `Shared/src` first (CLAUDE.md,
"Reusable libraries live under `Shared/`").

**Tests use the same definitions.** A test names a value through the definition the product uses, so a renamed value cannot leave tests passing
on the old name. A test may write a literal only where the literal is what it tests: a file a person writes by hand, a refused old name, the text
of a message.

**A fact that keeps being copied gets a check.** When a kind of value has been copied before, a repository check (`scripts/check_*.py`) refuses a
new copy outside its owning library, as `check_default_ports.py` does for ports and `check_secret_names.py` for secret names. The check names the
file, the line and the definition to use instead.

**Reviews look for copies.** A change that adds a value already defined elsewhere, or a second list of the same values, goes back to its author
with the definition it should use.
