using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Server;

/// <summary>
/// The Workspace server's state database (plan 22a GP31): a SQL Server or PostgreSQL database the settings name, built from the <c>trust</c> module (the server's instance id, the clients paired with it, the pairing codes waiting) and the
/// <c>workspace</c> module (projects, drafts, their history, builds, the publisher's key reference) and the <c>runs</c> module (the runs of its housekeeping, plan 35 I1). It is kept per service, so two Workspace servers on one database each have their own copy.
/// </summary>
public static class WorkspaceState
{
    public const string FileName = "state.db";

    public const string ServiceId = "dbdatakit-workspace";

    public static StateScope Scope { get; } = new(Group: "main", Service: ServiceId);

    /// <summary>The modules the server's state is built from.</summary>
    public static IReadOnlyList<StateModule> Modules { get; } = [TrustModule.Module, WorkspaceModule.Module, RunsModule.Module, AuditModule.Module];

    /// <summary>The state engine: <c>DBDATAKIT_STATE_WORKSPACE_ENGINE</c>, else <c>DBDATAKIT_STATE_ENGINE</c>.</summary>
    public static string EngineVariable => SuiteEnvironment.StateEngineVariableOf(WorkspaceSettings.ServiceName);

    /// <summary>The state connection string: <c>DBDATAKIT_STATE_WORKSPACE_CONNECTION</c>, else <c>DBDATAKIT_STATE_CONNECTION</c>.</summary>
    public static string ConnectionVariable => SuiteEnvironment.StateConnectionVariableOf(WorkspaceSettings.ServiceName);

    public static string SettingsFile(string directory) => Path.Combine(directory, "server.yaml");

    /// <summary>
    /// The state settings and where each came from (plan 29b C07): the flags, then <see cref="EngineVariable"/> and <see cref="ConnectionVariable"/>, then the <c>state:</c> section of <c>server.yaml</c> in the directory (read strictly: a setting
    /// that is not one is refused naming the file and the nearest that is); nothing named is refused when the state is opened. Nothing is created.
    /// </summary>
    public static ResolvedState Resolve(string directory, Func<string, string?>? environment = null, string? engineFlag = null, string? connectionFlag = null, string engineFlagName = "--state-engine", string connectionFlagName = "--state-connection") =>
        StateSettingsResolver.Resolve(SuiteEnvironment.StateInputs(WorkspaceSettings.ServiceName, SettingsFile(directory), engineFlag, engineFlagName, connectionFlag, connectionFlagName, environment));

    /// <summary>The resolver for the references in a server engine's connection string: the server's own secret store, then the environment.</summary>
    public static DbDataKit.Secrets.ISecretResolver Secrets(string directory, Func<string, string?>? environment = null) =>
        new DbDataKit.Secrets.SecretResolverChain([WorkspaceSecrets.Open(directory, environment), new DbDataKit.Secrets.EnvSecretProvider(environment)]);

    /// <summary>Opens the state on SQL Server or PostgreSQL; settings that name SQLite, or none, are refused naming the setting (<see cref="ServiceStateEngine"/>).</summary>
    /// <param name="settings">Where the state is; null: <see cref="Resolve"/> without flags.</param>
    public static StateDatabase Open(string directory, StateSettings? settings = null, Func<string, string?>? environment = null)
    {
        Directory.CreateDirectory(directory);
        StateSource? source = null;
        if (settings is null)
        {
            var resolved = Resolve(directory, environment);
            (settings, source) = (resolved.Settings, resolved.Sources.Engine);
        }
        ServiceStateEngine.Require(settings, WorkspaceSettings.ServiceName, "Workspace", SettingsFile(directory), source);
        return StateOpener.Open(settings, Path.Combine(WorkspaceSettings.VolumeOf(directory, environment), FileName), Modules, Scope, Secrets(directory, environment));
    }

    /// <summary>Where the server keeps what pairing needs, for the server and for the <c>server pair</c>, <c>clients</c> and <c>unpair</c> verbs.</summary>
    public static PairingFiles Pairing(string directory, Func<string, string?>? environment = null) => new(Path.Combine(directory, "server.yaml"), Group: Open(directory, environment: environment));
}
