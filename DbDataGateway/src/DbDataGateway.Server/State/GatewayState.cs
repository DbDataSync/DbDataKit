using DbDataKit.State;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataGateway.Server.State;

/// <summary>
/// The gateway's own state database (Design: docs/configuration.md#the-gateway): a SQL Server or PostgreSQL database the operator names in the <c>state:</c> section of <c>server.yaml</c> (P11),
/// through <c>DbDataKit.State</c>; its tables are created on first start. It is built from modules, each applied and versioned on its own: <c>identity</c> (the identity home, plan 20 O06: its tables are there whether or not
/// the home is on), <c>notifications</c>, <c>audit</c> (the management audit), and the modules kept per group: <c>definitions</c>, <c>app_storage</c>, <c>trust</c> (the group's instance id,
/// key check and secrets) and the gateway's own <see cref="ServingModule"/> (client sessions, running instances, saved queries); and <c>scheduling</c>, whose work queue holds the outbox of run requests to the linked Runner group. A state database made by the earlier structure, one schema
/// version for the whole database with the gateway's tables interleaved among the home's, is refused with a message naming it.
/// </summary>
public static class GatewayState
{
    public const string FileName = DbDataKit.Recovery.RecoveryFiles.SqliteState;

    /// <summary>The service name the gateway records on what it writes to a database it may share (the feed's and the audit's <c>service_id</c>).</summary>
    public const string ServiceId = "dbdatakit-gateway";

    /// <summary>The group the instances of one gateway belong to when none is named: every instance that shares a database and does not say otherwise is one group.</summary>
    public const string DefaultGroup = "main";

    /// <summary>The modules the gateway's state is built from.</summary>
    public static IReadOnlyList<StateModule> Modules { get; } =
    [
        IdentityModule.Module, NotificationsModule.Module, AuditModule.Module,
        DefinitionsModule.Module, AppStorageModule.Module, DbDataKit.Web.Trust.TrustModule.Module, ServingModule.Module, UserViewsModule.Module, SemanticRunsModule.Module, TableReadsModule.Module, ServingCacheEpochModule.Module, PayloadStore.Module, AgentsModule.Module,
        DeliveryModule.Module, RunsModule.Module,   // scheduled delivery (plan 32 DBR18): the subscriptions the Gateway draws, the outbox it hands them to and the runs of its task
        DbDataKit.Scheduling.SchedulingModule.Module,   // the work queue its outbox of run requests to the linked Runner group is kept on
    ];

    public static StateScope ScopeOf(string? group = null) => new(Group: string.IsNullOrWhiteSpace(group) ? DefaultGroup : group, Service: ServiceId);

    public static string PathIn(string dataDirectory) => Path.Combine(dataDirectory, FileName);

    /// <summary>Opens the state on SQL Server or PostgreSQL; settings that name SQLite, or none, are refused naming the setting (<see cref="ServiceStateEngine"/>).</summary>
    public static StateDatabase Open(string dataDirectory, StateSettings? settings = null, Func<string, string>? resolveConnectionString = null, string? group = null, TimeProvider? time = null)
    {
        Directory.CreateDirectory(dataDirectory);
        settings = ServiceStateEngine.Require(settings, "gateway", "Gateway", DbDataGateway.Server.Configuration.GatewayConfigFile.PathIn(dataDirectory));
        // the secret reference in the connection string is resolved here, so the password is read when the store is opened and never written to the settings
        if (settings.ConnectionString is { Length: > 0 } text && resolveConnectionString is not null)
            settings = settings with { ConnectionString = resolveConnectionString(text) };
        return StateOpener.Open(settings, PathIn(dataDirectory), Modules, ScopeOf(group), appliedBy: $"{ServiceId} {typeof(GatewayState).Assembly.GetName().Version}", time: time, groupInstances: new StandardGroupInstanceSource());
    }
}

/// <summary>Opens the state database when the service starts, so a first start creates it and a store that cannot be opened stops the service there, not at the first request that needs it.</summary>
public sealed class GatewayStateStartup(StateDatabase database, ILogger<GatewayStateStartup> log, GroupSessionKey? sessionKey = null) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        using var connection = database.OpenConnection();
        log.LogInformation("State database ready ({Engine}).", database.Dialect.Engine);
        // the group's session key, checked against the state now: a wrong one stops the start here, naming the secret
        sessionKey?.Ensure();
        return Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
