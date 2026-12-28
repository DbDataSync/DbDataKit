using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.Scripting;

namespace DbDataSync.TaskRunner.Runner;

/// <summary>What the set's <c>library-validate</c> is started with: the library of <c>libraries/</c>, the connection of <c>config/connections/</c> it is validated against, and where the definition is.</summary>
public sealed record LibraryValidateInput(string Library = "", string Connection = "", string RepoDir = "repo");

/// <summary>
/// What <c>library-validate</c> answers: the library and the connection, whether the driver's own staging provider and writer staged and wrote through it, which ones, how many rows, and in <paramref name="Message"/>
/// why not when they did not. A library that does not work is an answer, not a failed run: finding that out is what the task is for.
/// </summary>
public sealed record LibraryValidateAnswer(string Library, string Connection, bool Ok, string? StagingProvider, string? Writer, long RowsWritten, string? Message);

/// <summary>
/// The set's manual task <c>library-validate</c> (Design: docs/authoring-metadata.md#a-librarys-validation-runs-on-a-runner): the deep check of an installed library against one of the set's connections, with the run login
/// the channel binds to its slot. It creates a scratch table on the connection, stages and writes a few generated rows through the connection's built-in driver with the library's assemblies, and drops the table again
/// (<see cref="LibraryValidationRunner"/>). The answer goes to the person who asked on the Libraries tab and is kept nowhere. An input that names no library or no connection of the set fails the run.
/// </summary>
[RunnerTask(TaskName)]
public sealed class LibraryValidateJob : RunnerJob<LibraryValidateInput, NoProgress, NoSlots>
{
    /// <summary>The task's name in the set's manifest.</summary>
    public const string TaskName = "library-validate";

    /// <summary>The task's inputs as the manifest declares them.</summary>
    public static IReadOnlyList<TaskInput> Inputs(string repoDir) =>
    [
        new("library", DbDataKit.State.ProgressType.Text, Default: "", Description: "The library of libraries/ to validate"),
        new("connection", DbDataKit.State.ProgressType.Text, Default: "", Description: "The connection of config/connections/ to validate it against; the run opens it with the login the channel binds"),
        new("repo_dir", DbDataKit.State.ProgressType.Text, Default: repoDir, Description: "Where the definition is in the package"),
    ];

    /// <summary>Whether <paramref name="name"/> can name a library or a connection: it never holds a separator, never starts with <c>-</c> or <c>.</c> and never leaves its folder.</summary>
    public static bool IsName(string name) => ScriptSampleTest.IsScriptName(name);

    protected override async Task RunAsync(CancellationToken ct)
    {
        var library = Input.Library.Trim();
        var connectionName = Input.Connection.Trim();
        if (!IsName(library)) throw new TaskFailureException(TaskFailureKind.Permanent, $"The input `library` names a library of libraries/ (letters, digits, `.`, `_` and `-`), not '{library}'.");
        if (!IsName(connectionName)) throw new TaskFailureException(TaskFailureKind.Permanent, $"The input `connection` names a connection of config/connections/ (letters, digits, `.`, `_` and `-`), not '{connectionName}'.");

        var (repoRoot, scratch) = PreviewTasks.Folders(Input.RepoDir);
        var configRoot = Path.Combine(repoRoot, "config");
        var (config, secrets) = await ChannelConnections.OpenAsync(Slots, configRoot, ChannelConnections.Named(ConfigRepository.ReadOnly(configRoot, SecretStore.ForProviders()), connectionName), ct).ConfigureAwait(false);
        ConnectionConfig connection;
        try { connection = config.LoadConnection(connectionName); }
        catch (FileNotFoundException ex) { throw new TaskFailureException(TaskFailureKind.Permanent, $"The set has no connection '{connectionName}'.", inner: ex); }

        var engine = EngineComposition.Compose(config, repoRoot, new ScriptCacheDirectory(Path.Combine(scratch, "script-cache")));
        var driver = engine.Drivers.All.FirstOrDefault(d => d.DriverType == connection.DriverType);
        if (LibraryValidationRunner.Refusal(driver, connection, library) is { } refusal) throw new TaskFailureException(TaskFailureKind.Permanent, refusal);

        Status($"{TaskName} {library} on {connectionName}");
        // the package carries the libraries of the set's connections; this arms the resolver so the driver's typed provider assembly loads from them
        engine.Libraries.LoadAll();
        var result = await LibraryValidationRunner.RunAsync(driver!, connection, secrets, ct).ConfigureAwait(false);
        await AnswerAsync(new LibraryValidateAnswer(library, connectionName, result.Succeeded, result.StagingProviderKind, result.WriterKind, result.RowsWritten, result.Error), ct).ConfigureAwait(false);
    }
}
