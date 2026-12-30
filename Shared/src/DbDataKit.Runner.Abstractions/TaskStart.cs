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
    /// The reserved input that makes a run record its HTTP exchanges (<c>record_http</c> of a run request, the <c>task run</c> operation's <c>record_http</c>): the runner puts it among a run's inputs, and the connector runtime
    /// keeps what each HTTP slot sent and got for the run's page. DbDataKit.Jobs takes it out before the job's input is bound.
    /// Design: docs/integrations.md#recordings-of-a-run
    /// </summary>
    public const string RecordHttpInput = "dbdatakit.record_http";

    /// <summary>
    /// The reserved input that carries the SHA-256 of the statements a person approved for a run of a task that creates, alters or drops tables (the capability <c>ddl</c>): the runner puts it among the run's inputs from the
    /// control service's signed approval, and the task compares it with <see cref="StatementsDigest"/> of the statements it is about to run, so it runs exactly what the person read or nothing.
    /// Design: docs/agent-tools.md#the-runners-tools
    /// </summary>
    public const string ApprovedStatementsInput = "dbdatakit.approved_statements";

    /// <summary>The SHA-256 of <paramref name="statements"/> (UTF-8), in lower-case hex: what a person's approval of a DDL run names and what the task checks.</summary>
    public static string StatementsDigest(string statements) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(statements))).ToLowerInvariant();

    /// <summary>The text a person approves of a list of statements: each statement as it runs, in order, one after the other with a line break between them.</summary>
    public static string StatementsText(IEnumerable<string> statements) => string.Join("\n", statements);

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
    /// <summary>The slots of <see cref="ConnectionHandles"/> that read the binding of a production channel because the task's channel leaves them unbound: a task asking for one is given its read login only.</summary>
    public IReadOnlyCollection<string> ReadLoginOnlySlots { get; init; } = [];

    /// <summary>
    /// The definitions the run may read and use, as <c>kind:name</c> to the version active in the run's channel when the run started: the agents the package depends on and the skills and subagents those depend on
    /// (the scheduler resolves them when it starts the run). A run reads only these, and opens the model of only these agents.
    /// </summary>
    public IReadOnlyDictionary<string, int> Definitions { get; init; } = new Dictionary<string, int>();

    /// <summary>
    /// The model each agent of <see cref="Definitions"/> is bound to in the run's channel when the run started: the agent's name to the binding's text (<c>connection/model</c>, then the models that take over, separated by
    /// commas). Names only, never a key: the runner opens the model when the task asks for it, with the key it holds.
    /// </summary>
    public IReadOnlyDictionary<string, string> AgentModels { get; init; } = new Dictionary<string, string>();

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
