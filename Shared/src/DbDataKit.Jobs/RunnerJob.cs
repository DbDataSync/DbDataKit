using DbDataKit.Jobs.Api;
using DbDataKit.Runner;

namespace DbDataKit.Jobs;

/// <summary>What <see cref="JobRunner"/> needs of a job without its type arguments.</summary>
public abstract class RunnerJobBase
{
    private protected RunnerJobBase()
    {
    }

    internal abstract Type InputType { get; }

    internal abstract Type ProgressType { get; }

    internal abstract Type SlotsType { get; }

    internal abstract void Bind(object input, Progress progress, Slots slots, RunContext context);

    internal abstract Task ExecuteAsync(CancellationToken ct);
}

/// <summary>
/// A job (plan 28b section 2): a class that overrides <see cref="RunAsync"/>. Its input, progress and connection slots are types; its steps, units and counters are declared static values; everything the runner
/// provides is a member of this class, so there is nothing to construct, register or inject.
/// </summary>
/// <typeparam name="TInput">A record: what the manifest's <c>inputs</c> declares (<see cref="NoInput"/> for none).</typeparam>
/// <typeparam name="TProgress">The typed checkpoints and state, read at start and saved with the outcome (<see cref="NoProgress"/> for none).</typeparam>
/// <typeparam name="TSlots">The typed connections (<see cref="NoSlots"/> for none).</typeparam>
public abstract class RunnerJob<TInput, TProgress, TSlots> : RunnerJobBase
    where TProgress : global::DbDataKit.Jobs.Progress, new()
    where TSlots : global::DbDataKit.Jobs.Slots, new()
{
    private RunContext? _context;
    private TInput? _input;
    private TProgress? _progress;
    private TSlots? _slots;

    /// <summary>The run this job is in: its id, attempt, channel, package, task and log, and every call the job makes on it. The members below are short forms of its calls.</summary>
    protected IRun Run => Context.Run;

    /// <summary>What the manifest's <c>inputs</c> declares.</summary>
    protected TInput Input => _input!;

    /// <summary>Typed checkpoints and state: reading a member is memory; setting one marks it changed, and the changes are saved with the run's outcome.</summary>
    protected TProgress Progress => _progress!;

    /// <summary>Typed connections: <c>Slots.Warehouse</c> is already the right kind of handle.</summary>
    protected TSlots Slots => _slots!;

    /// <summary>The file ledger: a file whose content arrives twice on one connection is processed once.</summary>
    protected IFileLedger Files => new Files(Context);

    /// <summary>The Runner's durable queue of this task's own items: claims, marks and releases bound to the run, for work that outlives a process.</summary>
    protected IWorkQueue Work => new EngineWork(Context);

    /// <summary>The Runner's copy of Build's tracking for the connections this run holds.</summary>
    protected IRemoteTrackingCopy Tracking => new EngineTracking(Context);

    /// <summary>The Runner's record of the data quality checks this run evaluates: baselines read and results written in the Runner's quality module, each under this run's id.</summary>
    protected IQualityResults Quality => new EngineQuality(Context);

    /// <summary>The agents this run was given (the agent definitions its package depends on) and their models, which the Runner holds. <c>DbDataKit.Agents.Runner</c> runs an agent over it.</summary>
    protected IRunAgents Agents => Context.Backend.Agents;

    private RunContext Context => _context ?? throw new InvalidOperationException("The job is not running: start it with JobRunner.RunAsync.");

    protected abstract Task RunAsync(CancellationToken ct);

    internal override Type InputType => typeof(TInput);

    internal override Type ProgressType => typeof(TProgress);

    internal override Type SlotsType => typeof(TSlots);

    internal override void Bind(object input, global::DbDataKit.Jobs.Progress progress, global::DbDataKit.Jobs.Slots slots, RunContext context)
    {
        _input = (TInput)input;
        _progress = (TProgress)progress;
        _slots = (TSlots)slots;
        _context = context;
    }

    internal override Task ExecuteAsync(CancellationToken ct) => RunAsync(ct);

    /// <summary>A value step with this input (<see cref="IRun.Step{TIn, TOut}"/>).</summary>
    protected IStepCall<TOut> Step<TIn, TOut>(ValueStep<TIn, TOut> step, TIn input) => Run.Step(step, input);

    /// <summary>A streaming step with this input (<see cref="IRun.Step{TIn}"/>).</summary>
    protected IStreamStepCall Step<TIn>(StreamStep<TIn> step, TIn input) => Run.Step(step, input);

    /// <summary>Runs the body for each item, <paramref name="parallelism"/> at a time (<see cref="IRun.ForEachAsync{T}(Unit{T}, IEnumerable{T}, int, Func{T, CancellationToken, Task}, CancellationToken, UnitOptions?)"/>).</summary>
    protected Task ForEachAsync<T>(Unit<T> unit, IEnumerable<T> items, int parallelism, Func<T, CancellationToken, Task> body, CancellationToken ct, UnitOptions? options = null) =>
        Run.ForEachAsync(unit, items, parallelism, body, ct, options);

    /// <summary>The same for items that are produced as they are enumerated.</summary>
    protected Task ForEachAsync<T>(Unit<T> unit, IAsyncEnumerable<T> items, int parallelism, Func<T, CancellationToken, Task> body, CancellationToken ct, UnitOptions? options = null) =>
        Run.ForEachAsync(unit, items, parallelism, body, ct, options);

    /// <summary>What was received for this task (webhooks the serving layer verified and stored): each item exactly once across runners.</summary>
    protected IInbox<T> Inbox<T>() => new Inbox<T>(Context);

    /// <summary>Keeps the record as a refused record, replayable in the console (<see cref="IRun.RejectAsync{T}"/>). The run ends <c>CompletedWithFailures</c>.</summary>
    protected Task RejectAsync<T>(T record, string reason, CancellationToken ct) => Run.RejectAsync(record, reason, ct);

    /// <summary>How much of something was done; counted against the unit or step it is made in, and the run.</summary>
    protected void Count(Counter counter, long n) => Run.Count(counter, n);

    /// <summary>Hands the Runner the answer a person waits for on a screen, as JSON (<see cref="IRun.AnswerAsync{T}"/>).</summary>
    protected Task AnswerAsync<T>(T answer, CancellationToken ct) => Run.AnswerAsync(answer, ct);

    /// <summary>What I am doing now: one line, replacing the last.</summary>
    protected void Status(string text) => Run.Status(text);

    /// <summary>A commit point inside a long run: saves the progress changed so far (<see cref="IRun.SaveProgressAsync"/>).</summary>
    protected Task SaveProgressAsync(CancellationToken ct) => Run.SaveProgressAsync(ct);

    /// <summary>
    /// Fails the run for good, changing nothing, when a person approved other statements than <paramref name="statements"/> (the text <c>RunnerProtocol.StatementsText</c> makes of what the task is about to run): a task that creates,
    /// alters or drops tables calls it before it changes anything. A run with no approved statements (a dry run, or a run outside a runner) is let through: a runner starts such a task only with them.
    /// </summary>
    protected void RequireApprovedStatements(string statements)
    {
        if (Run.ApprovedStatements is not { } approved || Run.DryRun) return;
        if (!string.Equals(approved, RunnerProtocol.StatementsDigest(statements), StringComparison.Ordinal))
            throw new TaskFailureException(TaskFailureKind.Permanent, "The statements this run would make are not the ones the person approved (the tables changed since they were read), so nothing was changed. Read them again and approve what they are now.");
    }
}
