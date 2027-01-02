using DbDataKit.Connections.Api.Database;

namespace DbDataKit.Build.Execution;

/// <summary>
/// The connections a Runner task opens for a project's sources behind the ODBC proxy (a connection file with an <c>odbc_proxy</c> section): the proxy holds the source's address and login, so Build opens nothing itself
/// and asks for the slot of the same name as a database connection. The task that runs a command sets the opener for the command's course; a login of such a connection made while it is set keeps it.
/// Nothing is set outside a Runner task, where opening the connection fails.
/// Design: DbDataRunner/README.md#how-a-build-tasks-open-a-source-behind-the-odbc-proxy
/// </summary>
public static class ProxySources
{
    private static readonly AsyncLocal<Func<string, CancellationToken, Task<IDatabaseConnection>>?> Current = new();

    internal static Func<string, CancellationToken, Task<IDatabaseConnection>>? Opener => Current.Value;

    /// <summary>Opens a slot by name with <paramref name="open"/> until the result is disposed.</summary>
    public static IDisposable Use(Func<string, CancellationToken, Task<IDatabaseConnection>> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        var before = Current.Value;
        Current.Value = open;
        return new Restore(before);
    }

    private sealed class Restore(Func<string, CancellationToken, Task<IDatabaseConnection>>? before) : IDisposable
    {
        public void Dispose() => Current.Value = before;
    }
}
