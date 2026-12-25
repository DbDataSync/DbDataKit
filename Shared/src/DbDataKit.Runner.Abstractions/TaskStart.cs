namespace DbDataKit.Runner;

/// <summary>The protocol version this model belongs to (plan 28a DR4).</summary>
public static class RunnerProtocol
{
    public const string V1 = "dbdatakit.runner.v1";

    /// <summary>
    /// The reserved input that makes a run a dry run (plan 27a IX16): the runner puts it among a run's inputs (<c>tasks run --dry-run</c>), and DbDataKit.Jobs takes it out again before the job's input is bound. It is not a valid
    /// input name (a manifest's inputs are identifiers), so it can never be one an author declared.
    /// </summary>
    public const string DryRunInput = "dbdatakit.dry_run";

    /// <summary>
    /// The reserved input that makes a run record its HTTP exchanges (<c>record_http</c> of a run request, the <c>task run</c> operation's <c>record_http</c>): the runner puts it among a run's inputs for a run in a channel that is not production, and the connector runtime
    /// keeps what each HTTP slot sent and got for the run's page. DbDataKit.Jobs takes it out before the job's input is bound.
    /// Design: docs/integrations.md#recordings-from-a-trial-run
    /// </summary>
    public const string RecordHttpInput = "dbdatakit.record_http";

    /// <summary>What every reserved input starts with. A manifest's inputs are identifiers, so none of them can start with it, and a caller that gives one is refused.</summary>
    public const string ReservedInputPrefix = "dbdatakit.";

    /// <summary>Whether <paramref name="name"/> is a reserved input, which only the runner sets.</summary>
    public static bool IsReserved(string name) => name.StartsWith(ReservedInputPrefix, StringComparison.Ordinal);

    /// <summary>Whether the reserved input <paramref name="name"/> is set to <c>true</c> among a run's inputs.</summary>
    public static bool IsSet(IReadOnlyDictionary<string, string> inputs, string name) =>
        inputs.TryGetValue(name, out var value) && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// What a task is given when it starts (plan 28 section 4.1). <see cref="ConnectionHandles"/> maps a connection slot of the manifest to the
/// name of a handle: only names, never a secret or a connection string; the runner resolves a handle when the task opens it.
/// <see cref="ProgressSnapshot"/> says where the progress read at start can be fetched (the task reads it once, DR5); null when the task declares none.
/// </summary>
public sealed record TaskStart(
    TaskRef Task,
    Guid RunId,
    int Attempt,
    string PackageVersion,
    IReadOnlyDictionary<string, string> Inputs,
    IReadOnlyDictionary<string, string> ConnectionHandles,
    string? ProgressSnapshot,
    TimeSpan CancellationGrace,
    string ProtocolVersion = RunnerProtocol.V1)
{
    /// <summary>What is wrong with the start message, one line each; empty when it can be sent.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (RunId == Guid.Empty) problems.Add("The run id is empty.");
        if (Attempt < 1) problems.Add($"The attempt number is {Attempt}; the first attempt is 1.");
        if (string.IsNullOrWhiteSpace(PackageVersion)) problems.Add("The package version is empty.");
        if (CancellationGrace < TimeSpan.Zero) problems.Add("The cancellation grace is negative.");
        if (string.IsNullOrWhiteSpace(ProtocolVersion)) problems.Add("The protocol version is empty.");
        foreach (var (slot, handle) in ConnectionHandles)
        {
            if (string.IsNullOrWhiteSpace(slot)) problems.Add("A connection slot has no name.");
            if (string.IsNullOrWhiteSpace(handle) || handle.Any(c => char.IsWhiteSpace(c) || c is '=' or ';' or '@' or ':'))
                problems.Add($"The handle for connection slot '{slot}' is not a plain name; a handle names a connection and never holds a connection string or a secret.");
        }
        return problems;
    }
}
