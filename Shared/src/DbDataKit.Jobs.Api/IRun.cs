using Microsoft.Extensions.Logging;

namespace DbDataKit.Jobs.Api;

/// <summary>
/// The run a job is in: who the run is, its log, its lineage and whether it is a dry run, and the calls a job makes on its run: steps and units, counts, the status line, the answer, refused
/// records and saving progress. A job reaches it as <c>Run</c>; a library a job calls can take it.
/// </summary>
public interface IRun
{
    Guid Id { get; }

    /// <summary>The attempt number, 1 for the first run of an attempt chain.</summary>
    int Attempt { get; }

    string Channel { get; }

    string Package { get; }

    /// <summary>The task's name.</summary>
    string Task { get; }

    /// <summary>
    /// Keeps the detail of a failure the job handles itself (a read a preflight reports as a finding, an item it skips) with the run, for an administrator of the Runner: the exceptions,
    /// their stacks and a database's own message, redacted. What it gives back is what everyone else is shown: the classified words and the id. <paramref name="where"/> names what
    /// failed (a table, a step), never a value. A failure the job lets out of its body is kept without this call.
    /// </summary>
    KeptFailure KeepFailure(Exception exception, string where);

    /// <summary>The run's log: lines go to the run's log on the Runner, with secrets redacted.</summary>
    ILogger Log { get; }

    /// <summary>What this job reads and writes, for lineage. Sent to the Runner one way; the job does not wait for it.</summary>
    void Lineage(IEnumerable<string> reads, IEnumerable<string> writes);

    /// <summary>
    /// True when this run is a dry run (<c>tasks run --dry-run</c>): it reads the outside system and writes nothing. The run's own services already behave (progress is not saved, the file ledger and the inbox
    /// are not changed, a refused record is listed instead of kept); a job gives its own clients the same word.
    /// </summary>
    bool DryRun { get; }

    /// <summary>
    /// The SHA-256 of the statements a person approved for this run (<c>RunnerProtocol.ApprovedStatementsInput</c>), when the task creates, alters or drops tables and a person approved its statements; null otherwise. A runner starts
    /// such a task only with it, so a task compares it with the statements it is about to run (<c>RunnerJob.RequireApprovedStatements</c>).
    /// </summary>
    string? ApprovedStatements { get; }

    /// <summary>
    /// The name of the connection the run's channel binds the slot <paramref name="slot"/> of the package <paramref name="package"/> to, or null when it binds none: a name only, never an address or a login. A package
    /// that reads a table another package writes compares that binding with its own before it runs.
    /// </summary>
    Task<string?> SlotBindingAsync(string package, string slot, CancellationToken ct);

    /// <summary>
    /// Starts the task <paramref name="task"/> of the package <paramref name="package"/> in the run's own channel and Runner group, with <paramref name="inputs"/> as text (a list is the text of its JSON array), and
    /// returns when that run has ended. The runner allows only the starts the run's published package derives from what it depends on (a Build package: the replication mappings its models read), refuses any other naming
    /// the package and the task, and refuses a run in the sandbox. While this run waits, the started run may take its run slot; cancelling this run cancels the started one.
    /// </summary>
    Task<StartedRun> StartTaskAsync(string package, string task, IReadOnlyDictionary<string, string> inputs, CancellationToken ct);

    /// <summary>
    /// Why the runner would refuse <see cref="StartTaskAsync"/> with the same arguments now, in the sentence it would refuse it with, or null when it would start it. Nothing is started or queued. A preflight asks it for the
    /// starts its package's runs will need.
    /// </summary>
    Task<string?> StartRefusalAsync(string package, string task, IReadOnlyDictionary<string, string> inputs, CancellationToken ct);

    /// <summary>Says in the run's log what a dry run would have sent or written (nothing is written by this call but the log line); a job calls it where it skips a write because <see cref="DryRun"/> is true.</summary>
    void WouldDo(string what);

    /// <summary>A value step with this input. Choose what a crash in the middle means (<c>Repeatable</c>, <c>Ask</c> or <c>Check</c>), then <c>RunAsync</c>: without a recovery there is nothing to run.</summary>
    IStepCall<TOut> Step<TIn, TOut>(ValueStep<TIn, TOut> step, TIn input);

    /// <summary>A streaming step with this input: its result is an <see cref="IPayload"/>, written in chunks.</summary>
    IStreamStepCall Step<TIn>(StreamStep<TIn> step, TIn input);

    /// <summary>
    /// Runs the body for each item, <paramref name="parallelism"/> at a time (clamped by the task's concurrency limit). A unit that completed in this attempt chain is skipped on a retry. A unit that throws is
    /// recorded failed and the others go on, and the run ends <c>CompletedWithFailures</c>; <see cref="OnFailure.Stop"/> stops at the first.
    /// </summary>
    Task ForEachAsync<T>(Unit<T> unit, IEnumerable<T> items, int parallelism, Func<T, CancellationToken, Task> body, CancellationToken ct, UnitOptions? options = null);

    /// <summary>The same for items that are produced as they are enumerated.</summary>
    Task ForEachAsync<T>(Unit<T> unit, IAsyncEnumerable<T> items, int parallelism, Func<T, CancellationToken, Task> body, CancellationToken ct, UnitOptions? options = null);

    /// <summary>How much of something was done; counted against the unit or step it is made in, and the run.</summary>
    void Count(Counter counter, long n);

    /// <summary>What the job is doing now: one line, replacing the last.</summary>
    void Status(string text);

    /// <summary>
    /// Hands the Runner the answer a person waits for on a screen (the rows of a preview, a strategy's candidates), as JSON. The Runner keeps it in memory for the console that started the run, which takes it
    /// once; it is never written to the state, a step, the run's log or the audit, so it may hold rows of a table. A second answer replaces the first. A dry run answers too: an answer changes nothing.
    /// </summary>
    Task AnswerAsync<T>(T answer, CancellationToken ct);

    /// <summary>Keeps the record as a refused record (a payload and a dead letter), replayable in the console. The run ends <c>CompletedWithFailures</c>. A dry run lists it in the run's log instead.</summary>
    Task RejectAsync<T>(T record, string reason, CancellationToken ct);

    /// <summary>
    /// A commit point inside a long run: saves the progress changed so far (a crash then loses nothing before it). Throws <see cref="ProgressConflictException"/> when another run moved a checkpoint first; the job
    /// should stop, and the run is recorded <c>Stopped</c>. A dry run saves nothing.
    /// </summary>
    Task SaveProgressAsync(CancellationToken ct);
}

/// <summary>How a run another run started ended: the run's id (the last attempt's, when it was retried), its outcome as the run history names it (<c>succeeded</c>, <c>failed</c>, <c>stopped</c> and the others), whether it succeeded, and the failure's words when it did not.</summary>
public sealed record StartedRun(Guid RunId, string Outcome, bool Succeeded, string? Failure);
