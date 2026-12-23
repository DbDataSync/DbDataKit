using System.Net.Sockets;
using System.Reflection;
using DbDataKit.Connections;
using DbDataKit.Jobs.Api;

namespace DbDataKit.Jobs;

/// <summary>Turns what a job threw into the failure the runner records (plan 28b section 8; the mapping to outcomes and retries is plan 28a R02's).</summary>
internal static class ExceptionClassifier
{
    public static Exception Unwrap(Exception ex)
    {
        while (ex is AggregateException { InnerExceptions.Count: 1 } aggregate) ex = aggregate.InnerExceptions[0];
        return ex;
    }

    public static TaskFailureKind KindOf(Exception ex)
    {
        ex = Unwrap(ex);
        return ex switch
        {
            TaskFailureException t => t.Kind,
            ConnectionFailureException c => TaskFailure.KindOf(c.Failure.Kind),
            DbDataKit.Connections.Api.ConnectionApiException a => a.Failure.IsTemporary ? TaskFailureKind.Temporary : TaskFailureKind.Permanent,
            FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException => TaskFailureKind.Permanent,
            TimeoutException or IOException or HttpRequestException or SocketException or OperationCanceledException => TaskFailureKind.Temporary,
            _ when Driver(ex) is { } classified => TaskFailure.KindOf(classified),
            _ => TaskFailureKind.Permanent,
        };
    }

    /// <summary>
    /// What everyone who reads a run is told of a failure, before its id. A job's own verdict (<see cref="TaskFailureException"/>) is told in its words. A failure whose chain holds an exception from outside the
    /// process (a driver's, the network's, a file's) is told in the classified words of <paramref name="detail"/>, since an outside system's text can hold a value from a row or a path; the detail keeps that
    /// text for an administrator. Any other failure (a refusal of this library, a bug in the job) is told as its type and message (<see cref="DbDataKit.Failures.FailureDetail.ToldOf"/>).
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    public static string Words(Exception ex, DbDataKit.Failures.FailureDetail detail)
    {
        ex = Unwrap(ex);
        return ex is TaskFailureException own ? own.Message : detail.ToldOf(ex);
    }

    /// <summary>
    /// A <see cref="TaskFailureException"/> says its own kind and its words, which the job wrote for the people who read the run; a <see cref="ConnectionFailureException"/>, or a driver's exception anywhere in the
    /// chain, is classified by the connection (network and timeout are temporary); I/O, timeouts and network errors are temporary; everything else is permanent, because retrying an unknown problem only repeats it.
    /// The words are <see cref="Words"/>; the detail keeps the whole failure for an administrator, and its id goes with the failure. Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    public static TaskFailure Failure(Exception ex, string? item, DbDataKit.Failures.FailureDetail detail)
    {
        ex = Unwrap(ex);
        var failure = ex switch
        {
            TaskFailureException t => new TaskFailure(t.Kind, t.Message, t.Item ?? item),
            ConnectionFailureException c => TaskFailure.From(c.Failure, item),
            // a hosted connection's failure is told in the runtime's own words, which hold no value; a driver's failure behind it was kept by the runner, and its id is in the words
            DbDataKit.Connections.Api.ConnectionApiException a => new TaskFailure(KindOf(a), a.Message, item, a.Failure.Code),
            _ => new TaskFailure(KindOf(ex), Words(ex, detail), item, detail.Kind),
        };
        return failure with { FailureId = detail.Id };
    }

    /// <summary>The class of a driver's exception (a <see cref="System.Data.Common.DbException"/>) in the chain, as the detail of the failure classifies it; null when there is none.</summary>
    private static ConnectionFailureKind? Driver(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is System.Data.Common.DbException db) return new FailureClassifier().Classify(db, new DbDataKit.Dialect.EngineId("db")).Kind;
        return null;
    }
}

/// <summary>
/// Runs a job in this process, over the real stores (plan 28b section 12): creates it, binds its input, progress and slots, runs it, and records the outcome through R02's mapping. The checkpoint moves in the
/// transaction that finishes the run record, so a run that fails leaves it where it was.
/// </summary>
public static class JobRunner
{
    /// <summary>The task name a job class declares with <see cref="RunnerTaskAttribute"/>.</summary>
    public static string TaskNameOf(Type job) =>
        job.GetCustomAttribute<RunnerTaskAttribute>(inherit: false)?.Name ?? throw new ArgumentException($"{job.Name} has no [RunnerTask(\"name\")]: a job class names its task.", nameof(job));

    /// <summary>
    /// Runs <typeparamref name="TJob"/> once. <paramref name="chain"/> is the attempt chain (the work item and its retries): a retry passes the same chain with the next <paramref name="attempt"/>, and the steps and
    /// units of the chain answer from memory. <paramref name="input"/> is the job's input record (null: the default of its type).
    /// </summary>
    public static Task<RunResult> RunAsync<TJob>(RunnerEnvironment environment, string chain, int attempt, object? input, CancellationToken ct, Guid? runId = null)
        where TJob : RunnerJobBase, new() =>
        RunAsync(typeof(TJob), environment, chain, attempt, input, ct, runId);

    public static async Task<RunResult> RunAsync(Type jobType, RunnerEnvironment environment, string chain, int attempt, object? input, CancellationToken ct, Guid? runId = null)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentException.ThrowIfNullOrEmpty(chain);
        if (attempt < 1) throw new ArgumentOutOfRangeException(nameof(attempt), "The first attempt is 1.");
        CheckJobType(jobType);

        var task = new TaskRef(environment.Package, environment.Channel, TaskNameOf(jobType));
        var identity = new RunIdentity(runId ?? environment.Database.NewId(), attempt, chain, task);
        var backend = new InProcessRun(environment, identity);
        return await ExecuteAsync(jobType, backend, environment.Settings, environment.SlotOpener, input, ct).ConfigureAwait(false);
    }

    internal static void CheckJobType(Type jobType)
    {
        if (!typeof(RunnerJobBase).IsAssignableFrom(jobType) || jobType.IsAbstract) throw new ArgumentException($"{jobType.Name} is not a job class (a class deriving from RunnerJob<,,>).", nameof(jobType));
    }

    /// <summary>
    /// The run itself, the same over every <see cref="IRunBackend"/>: records the start, binds input, progress and slots, runs the job, classifies what it threw, and ends the run (the checkpoint moves in the
    /// transaction that finishes the run record). The log line that summarizes the run is written before the run ends, because a remote run's token stops working when it does.
    /// </summary>
    internal static async Task<RunResult> ExecuteAsync(Type jobType, IRunBackend backend, RunSettings settings, SlotOpener? slotOpener, object? input, CancellationToken ct, SlotRoleOpener? roleOpener = null)
    {
        CheckJobType(jobType);
        var identity = backend.Identity;
        var job = (RunnerJobBase)(Activator.CreateInstance(jobType, nonPublic: true) ?? throw new InvalidOperationException($"{jobType.Name} cannot be created."));
        var progress = (Progress)Activator.CreateInstance(job.ProgressType)!;
        var slots = (Slots)Activator.CreateInstance(job.SlotsType)!;
        var layout = ProgressLayout.For(job.ProgressType);
        var inputValue = input ?? DefaultInput(job.InputType, nameof(input));
        if (!job.InputType.IsInstanceOfType(inputValue)) throw new ArgumentException($"{jobType.Name} takes an input of type {job.InputType.Name}, not {inputValue.GetType().Name}.", nameof(input));

        await backend.StartAsync(ct).ConfigureAwait(false);
        var context = new RunContext(backend, settings);
        if (settings.DryRun) backend.Log("Information", "This is a dry run: the job reads what it reads and nothing is written or sent; the lines \"Dry run, would\" list what would have been. Progress is not saved.", RunFacade.DryRunItem);
        var binder = new ProgressBinder(backend, layout);
        context.Progress = binder;
        BindSlots(slots, slotOpener, roleOpener);
        job.Bind(inputValue, progress, slots, context);

        TaskEnd end;
        var ran = false;
        try
        {
            await binder.BindAsync(progress, ct).ConfigureAwait(false);
            await job.ExecuteAsync(ct).ConfigureAwait(false);
            end = Success(context);
            ran = true;
        }
        catch (SimulatedCrashException)
        {
            throw;
        }
        catch (Exception ex)
        {
            end = Classify(ex, context, ct);
        }

        await ReleaseInboxAsync(context, backend).ConfigureAwait(false);
        await context.FlushFailuresAsync().ConfigureAwait(false);
        Summarize(context, end);
        try
        {
            if (!ran || settings.DryRun) await backend.FinishAsync(end, CancellationToken.None).ConfigureAwait(false);
            else if (!await binder.SaveAsync(end, ct).ConfigureAwait(false))
            {
                end = TaskEndMapping.Cancelled("A checkpoint of this task moved since the run read it (another run got there first, or it was rewound); the run's progress was not saved.", Processed(context));
                Summarize(context, end);
                await backend.FinishAsync(end, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ran && ex is not SimulatedCrashException)
        {
            end = Classify(ex, context, ct);
            await context.FlushFailuresAsync().ConfigureAwait(false);
            Summarize(context, end);
            await backend.FinishAsync(end, CancellationToken.None).ConfigureAwait(false);
        }

        return new RunResult(identity.RunId, identity.Attempt, end, context.StepReports, context.UnitReports, context.Root.Snapshot(), context.LastStatus);
    }

    /// <summary>
    /// The progress of a job's task as stored now, bound the way a run binds it at start (for tests and tools). Members of a <see cref="Keyed{T}"/> are read from the store when first used, so they show the store at
    /// that moment.
    /// </summary>
    public static async Task<Progress> ReadProgressAsync(Type jobType, RunnerEnvironment environment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        ArgumentNullException.ThrowIfNull(environment);
        if (!typeof(RunnerJobBase).IsAssignableFrom(jobType) || jobType.IsAbstract) throw new ArgumentException($"{jobType.Name} is not a job class (a class deriving from RunnerJob<,,>).", nameof(jobType));
        var job = (RunnerJobBase)(Activator.CreateInstance(jobType, nonPublic: true) ?? throw new InvalidOperationException($"{jobType.Name} cannot be created."));
        var identity = new RunIdentity(Guid.Empty, 0, "read-progress", new TaskRef(environment.Package, environment.Channel, TaskNameOf(jobType)));
        var progress = (Progress)Activator.CreateInstance(job.ProgressType)!;
        await new ProgressBinder(new InProcessRun(environment, identity), ProgressLayout.For(job.ProgressType)).BindAsync(progress, ct).ConfigureAwait(false);
        return progress;
    }

    private static object DefaultInput(Type type, string parameter)
    {
        try
        {
            return Activator.CreateInstance(type) ?? throw new InvalidOperationException();
        }
        catch (Exception ex) when (ex is MissingMethodException or InvalidOperationException)
        {
            throw new ArgumentException($"The job takes an input of type {type.Name}, which has no parameterless constructor: pass the input.", parameter, ex);
        }
    }

    private static void BindSlots(Slots slots, SlotOpener? opener, SlotRoleOpener? roleOpener)
    {
        slots.Opener = opener ?? ((slot, _, _) => throw new InvalidOperationException($"The slot '{slot}' cannot be opened: this run has no connection binding (RunnerEnvironment.SlotOpener)."));
        slots.RoleOpener = roleOpener;
        foreach (var property in slots.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (typeof(SlotBase).IsAssignableFrom(property.PropertyType) && property.GetValue(slots) is SlotBase slot) slot.Owner = slots;
        foreach (var field in slots.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
            if (typeof(SlotBase).IsAssignableFrom(field.FieldType) && field.GetValue(slots) is SlotBase slot) slot.Owner = slots;
    }

    /// <summary>The count a run reports as processed: the counter named <c>rows</c>, else all counters added.</summary>
    private static long Processed(RunContext context)
    {
        var counts = context.Root.Snapshot();
        return counts.TryGetValue("rows", out var rows) ? rows : counts.Values.Sum();
    }

    private static TaskEnd Success(RunContext context)
    {
        var failed = context.FailedUnits + context.Rejected;
        return failed > 0
            ? new TaskEnd(TaskEndState.CompletedWithFailures, Processed(context), failed, context.FirstFailedItem)
            : new TaskEnd(TaskEndState.Succeeded, Processed(context));
    }

    /// <summary>What a run's failure is said to have failed in: the task, and the step or unit it was in when one was.</summary>
    private static string Where(RunContext context) => $"the run of {context.Backend.Identity.Task}" + (context.FirstFailedItem is { } item ? $", at {item}" : "");

    private static TaskEnd Classify(Exception thrown, RunContext context, CancellationToken ct)
    {
        var ex = ExceptionClassifier.Unwrap(thrown);
        if (ex is ProgressConflictException conflict) return TaskEndMapping.Cancelled(conflict.Message, Processed(context));
        if (ex is OperationCanceledException && ct.IsCancellationRequested) return TaskEndMapping.Cancelled(null, Processed(context));
        var failure = ExceptionClassifier.Failure(ex, context.FirstFailedItem, context.KeepFailure(thrown, Where(context)));
        return new TaskEnd(TaskEndState.Failed, Processed(context), context.FailedUnits + context.Rejected, context.FirstFailedItem, failure);
    }

    private static async Task ReleaseInboxAsync(RunContext context, IRunBackend backend)
    {
        foreach (var id in context.OpenInbox.Keys) await backend.ReleaseInboxAsync(id, CancellationToken.None).ConfigureAwait(false);
        context.OpenInbox.Clear();
    }

    private static void Summarize(RunContext context, TaskEnd end)
    {
        var counts = context.Root.Snapshot();
        var text = counts.Count == 0 ? "no counts" : string.Join(", ", counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key} {c.Value}"));
        context.Backend.Log(end.State == TaskEndState.Failed ? "Error" : "Information", $"Run ended {end.State}: {text}" + (context.LastStatus is null ? "" : $"; last status: {context.LastStatus}")
            + (end.Failure is { FailureId: { } failure } f ? $"; {f.Message} (failure {failure})" : ""));
    }
}
