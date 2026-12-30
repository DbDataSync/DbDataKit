namespace DbDataKit.Sql.Polyglot;

/// <summary>
/// The native SQL library is on no path the program looks on. The message names the library and what puts it there, so whoever reads it can fix it; it holds no path of the machine, so a service can
/// answer a request with it.
/// </summary>
public sealed class PolyglotLibraryMissingException(string file) : DllNotFoundException(
    $"The SQL library {file} is missing. In a checkout of the repository, run scripts/fetch-polyglot.sh and build again. An installed program has the library beside it, so reinstall the program, " +
    "or set DBDATAKIT_BUILD_POLYGLOT_PATH to the library's file.");
