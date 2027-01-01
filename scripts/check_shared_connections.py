#!/usr/bin/env python3
"""Build and Sync open their database connections through the suite's shared connection code, never with a client library of their own.

The shared providers (`Shared/src/DbDataKit.Connections.*`: `IDbProvider.Create`, `FlightSqlProvider.Create`) compose a connection's string from its
definition, apply its TLS, timeouts, properties and the read-only recipe, and keep a login out of the text anyone reads. A Build or Sync source file
that writes `new SqlConnection(...)`, `new DuckDBConnection(...)`, `new FlightSqlConnection(...)` or asks a factory for a connection bypasses all of
that, so this check fails on it, naming the file and line.

Two things are not a connection to a database and pass:
- an in-memory DuckDB (`new DuckDBConnection("DataSource=:memory:")` on one line): an engine the code computes with, with no file and no address;
- a file listed in ALLOWED, with the reason.

Scanned: the C# files of `Shared/src/DbDataKit.Build*`, `Shared/src/DbDataKit.Sync*`, `DbDataBuild/src` and `DbDataSync/src`. Files come from
`repo_files.list_files`; a folder that is not a repository is walked.
Design: Shared/src/DbDataKit.Connections/README.md#who-makes-connections-with-it
Run from anywhere: python3 -I scripts/check_shared_connections.py [root]
"""
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from check_env_names import tracked_files  # noqa: E402

# the folders whose code opens Build's and Sync's database connections, as path prefixes ('/')
SCANNED = ("Shared/src/DbDataKit.Build", "Shared/src/DbDataKit.Sync", "DbDataBuild/src/", "DbDataSync/src/")

# path ('/') -> why the file may make a connection itself
ALLOWED: dict[str, str] = {
    "Shared/src/DbDataKit.Sync.Drivers.Generic/GenericDriver.cs":
        "a driver a project installs brings its own ADO.NET provider (a library descriptor); the driver makes the connection with that provider's factory",
    "Shared/src/DbDataKit.Sync.Drivers.Jdbc/Ado/JdbcProviderFactory.cs":
        "the JDBC bridge is itself an ADO.NET provider: this is its factory, which makes its own connection type",
}

# a client library's connection made directly, or a factory asked for one
DIRECT = re.compile(
    r"new\s+(?:[A-Za-z_][A-Za-z0-9_]*\.)*(?:SqlConnection|NpgsqlConnection|MySqlConnection|OracleConnection|OdbcConnection|DuckDBConnection|"
    r"FlightSqlConnection|FlightClient|FlightSqlClient|JdbcConnection)\s*\("
    r"|NpgsqlDataSource(?:Builder)?\b\s*(?:\.Create|\()|new\s+NpgsqlDataSourceBuilder\s*\("
    r"|GrpcChannel\.ForAddress\s*\("
    r"|\.CreateConnection\s*\(\s*\)")

IN_MEMORY_DUCKDB = re.compile(r"new\s+(?:[A-Za-z_][A-Za-z0-9_]*\.)*DuckDBConnection\s*\(\s*\"(?:DataSource|Data Source)=:memory:\"\s*\)")


def scanned(rel):
    return rel.endswith(".cs") and rel.startswith(SCANNED) and "/obj/" not in rel and "/bin/" not in rel


def problems_in(rel, text):
    found = []
    for number, line in enumerate(text.splitlines(), 1):
        code = line.split("//", 1)[0]
        if not DIRECT.search(code):
            continue
        rest = IN_MEMORY_DUCKDB.sub("", code)
        if not DIRECT.search(rest):
            continue
        found.append(f"{rel}:{number}: opens a database connection with a client library of its own; make it with the engine's shared provider "
                     f"(DbDataKit.Connections.*: IDbProvider.Create, FlightSqlProvider.Create), or list the file in ALLOWED in "
                     f"scripts/check_shared_connections.py with the reason")
    return found


def check(root, allowed=None):
    """Every line of a scanned file that opens a connection itself, as `path:line: ...`."""
    allowed = ALLOWED if allowed is None else allowed
    problems = []
    for rel in sorted(tracked_files(root)):
        if not scanned(rel) or rel in allowed:
            continue
        with open(os.path.join(root, *rel.split("/")), encoding="utf-8", errors="replace") as f:
            problems.extend(problems_in(rel, f.read()))
    return problems


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else os.path.abspath(os.path.join(os.path.dirname(__file__), ".."))
    problems = check(root)
    for p in problems:
        print(p)
    print(f"{len(problems)} problem(s)" if problems else "Build and Sync open their database connections through the shared connection code")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
