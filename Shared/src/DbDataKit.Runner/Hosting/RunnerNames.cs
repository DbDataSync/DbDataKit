using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.State.Tracking;

namespace DbDataKit.Runner;

/// <summary>The names the runner writes to a state database under, which every host of the engine shares (<c>dbdatakit-runner</c> and the console's embedded runner).</summary>
public static class RunnerNames
{
    /// <summary>The service name recorded on what a <c>dbdatakit-runner</c> writes to a database it may share (the audit's <c>service_id</c>, the instance's service).</summary>
    public const string ServiceId = "dbdatakit-runner";

    /// <summary>The service name of the work queue, the run records and the job state: the engine's default, the same for every instance of a group.</summary>
    public const string EngineService = "runner";

    public const string DefaultGroup = "main";

    /// <summary>The modules the runner needs of a state database besides the ones its host brings (<c>identity</c>, <c>trust</c>, ...): the engine's own.</summary>
    public static IReadOnlyList<StateModule> EngineModules { get; } =
    [
        RunnerModule.Module, RunsModule.Module, ProgressModule.Module, SchedulingModule.Module, DefinitionsModule.Module,
        PayloadStore.Module, AuditModule.Module, NotificationsModule.Module,
        // the outbox the runner sends its own alerts through, and what each alert last sent
        DeliveryModule.Module,
        // the HTTP exchanges a recorded run kept, for its page
        HttpRecordingsModule.Module,
        // Build's tracking copy: the runner hosts it for the tasks that read a target's tracking tables (plan 28c E16)
        DbDataKit.Tracking.Build.BuildTrackingModule.Module, TrackingModule.Module,
        // the results of the data quality checks its tasks evaluate, the group's own (plan 35 I3; GET /api/v1/quality)
        QualityModule.GroupModule,
        // the conversations and turns of the agents its tasks run, and the evaluation runs of its built-in package dbdatakit-agents, the group's own
        AgentsModule.GroupModule,
    ];
}
