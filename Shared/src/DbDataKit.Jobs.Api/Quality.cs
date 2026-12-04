namespace DbDataKit.Jobs.Api;

/// <summary>
/// Where an evaluation of checks reads its baselines and writes its results: the <c>quality</c> module of the state that owns the results. <c>QualityStore</c> of DbDataKit.State is the module itself, for a process that
/// holds that state; a Runner task, which holds no connection to the Runner's state, writes through the runner protocol (the job's <c>Quality</c>), and the Runner records each result with the store, so the block
/// rules are the store's whichever way a result comes.
/// </summary>
public interface IQualityResults
{
    /// <summary>The baseline of a <c>row_count_change</c> check.</summary>
    Task<decimal?> BaselineAsync(string dataset, string checkId, CancellationToken ct = default);

    /// <summary>The check's status, or null when it has none.</summary>
    Task<CheckStatusRow?> StatusAsync(string dataset, string checkId, CancellationToken ct = default);

    /// <summary>Stores the result and moves the check's status and block in one transaction; the status afterwards.</summary>
    Task<CheckStatusRow> RecordAsync(CheckResultRecord result, CancellationToken ct = default);

    /// <summary>The checks that block now, oldest block first.</summary>
    Task<IReadOnlyList<CheckStatusRow>> BlocksAsync(CancellationToken ct = default);
}

/// <summary>The status of an evaluation (<c>pass</c>, <c>fail</c>, <c>error</c>). <see cref="Error"/> is a check that could not run, not a pass and not a fail.</summary>
public enum CheckOutcome { Pass, Fail, Error }

/// <summary>One evaluation to record. <paramref name="Severity"/> (<c>warn</c> or <c>block</c>) and <paramref name="OnError"/> (<c>alert</c> or <c>block</c>) are the check's own, as the evaluator read them, and decide the block.</summary>
/// <param name="CheckId">The check's id within its definition (<c>check/1</c>).</param>
/// <param name="Dataset">The dataset's or entity's lineage identity.</param>
/// <param name="Measured">The measure in the unit of the kind: failing rows, seconds of age, percent of change.</param>
/// <param name="Threshold">What the check allows, in the same unit.</param>
/// <param name="SampleKeys">Keys of a few of the rows that failed; at most the store's limit are kept.</param>
/// <param name="RunId">The run that made the evaluation (Build's tracking id, a runner run), when there is one.</param>
/// <param name="EvaluatedAt">When it was evaluated, UTC.</param>
/// <param name="Message">Why a check is in error; never a secret.</param>
/// <param name="Observed">The raw reading behind the result where the kind has one: the row count of a <c>row_count_change</c> check, which the next evaluation compares with.</param>
public sealed record CheckResultRecord(string CheckId, string Dataset, CheckOutcome Outcome, DateTimeOffset EvaluatedAt, decimal? Measured = null, decimal? Threshold = null, IReadOnlyList<string>? SampleKeys = null,
    string? RunId = null, string Severity = "warn", string OnError = "alert", string? Message = null, decimal? Observed = null);

/// <summary>The latest result of a check, and whether it blocks now and since when.</summary>
/// <param name="ReleasedSince">When an administrator released the block this check set (the check still fails, and what depends on the dataset goes on); null when none was released or the check has passed since.</param>
/// <param name="ReleasedBy">Who released it (a person's id).</param>
public sealed record CheckStatusRow(string CheckId, string Dataset, string Severity, string OnError, CheckOutcome Outcome, DateTimeOffset StatusSince, Guid LastResultId, decimal? Measured, decimal? Threshold,
    DateTimeOffset EvaluatedAt, bool Blocking, DateTimeOffset? BlockedSince, DateTimeOffset? ReleasedSince = null, string? ReleasedBy = null);
