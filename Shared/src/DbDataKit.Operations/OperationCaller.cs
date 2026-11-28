using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>How a caller reached the operation.</summary>
public enum OperationConnection
{
    /// <summary>A person through a web page or the web API.</summary>
    Web,

    /// <summary>A person typing a command.</summary>
    CommandLine,

    /// <summary>An agent whose model runs outside the product, through an MCP client the person connected.</summary>
    McpClient,

    /// <summary>An agent the product runs, on a model provider's API.</summary>
    EmbeddedAgent,
}

/// <summary>
/// Who calls an operation. An agent acts as the person who connected it: <paramref name="Person"/> and <paramref name="Roles"/> are that person's, and <paramref name="Via"/> names the model provider or
/// MCP client it runs through. The adapter that received the call makes the caller; only the decision point reads the roles.
/// </summary>
/// <param name="Person">The person's account name.</param>
/// <param name="Roles">The roles the person holds where the operation runs, by name, with what each implies already added (an admin also holds <c>operator</c> and <c>viewer</c>).</param>
/// <param name="Connection">How the call came.</param>
/// <param name="Via">The model provider or MCP client an agent runs through; null for a person's own call.</param>
public sealed record OperationCaller(string Person, IReadOnlySet<string> Roles, OperationConnection Connection, string? Via = null)
{
    /// <summary>True when an agent makes the call for the person: the steps its traits say to ask about wait for the person.</summary>
    public bool IsAgent => Connection is OperationConnection.McpClient or OperationConnection.EmbeddedAgent;

    /// <summary>A caller with these role names (compared without regard to case).</summary>
    public static OperationCaller Of(string person, IEnumerable<string> roles, OperationConnection connection, string? via = null) =>
        new(person, new HashSet<string>(roles, StringComparer.OrdinalIgnoreCase), connection, via);
}

/// <summary>
/// The role names the decision point compares. The five server roles are names here like any other, so a role an application or a person defines later is one more name and needs no change to an operation or
/// an adapter.
/// </summary>
public static class OperationRoles
{
    public const string Viewer = "viewer";
    public const string Operator = "operator";
    public const string Author = "author";
    public const string Approver = "approver";
    public const string Admin = "admin";

    /// <summary>
    /// The role an operation of this effect class needs unless it names its own, the same table the management API uses: reading is <c>viewer</c>, changing a project's files is <c>author</c>, refreshing
    /// data is <c>operator</c>, changing the tracking tables is <c>admin</c>, and changing a target's structure or data under a plan is <c>approver</c>.
    /// </summary>
    public static string For(EffectClass effect) => effect switch
    {
        EffectClass.OfflineOnly => Viewer,
        EffectClass.TargetReadOnly => Viewer,
        EffectClass.RepoFilesOnly => Author,
        EffectClass.TargetDataWrites => Operator,
        EffectClass.TrackingTablesOnly => Admin,
        EffectClass.TargetWrites => Approver,
        _ => throw new ArgumentOutOfRangeException(nameof(effect), effect, "An effect class without a role would be allowed by accident; add it to OperationRoles.For."),
    };
}

/// <summary>
/// The kinds of rule an operation can be given. The generic kinds apply to every operation; an operation lists any other kind it accepts in <see cref="Operation.RuleKinds"/>, so a rule of a kind it does not
/// accept is refused when the rule is saved.
/// </summary>
public static class OperationRules
{
    public const string Allow = "allow";
    public const string Refuse = "refuse";
    public const string Ask = "ask";

    public static IReadOnlyList<string> Generic { get; } = [Allow, Refuse, Ask];

    /// <summary>Null when the operation accepts a rule of this kind; otherwise the sentence that refuses it, naming the kind and the operation.</summary>
    public static string? Check(Operation operation, string kind)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (Generic.Contains(kind, StringComparer.Ordinal) || operation.RuleKinds.Contains(kind, StringComparer.Ordinal)) return null;
        return $"A rule of the kind '{kind}' cannot be set on the operation '{operation.Name}': it accepts {string.Join(", ", Generic.Concat(operation.RuleKinds))}.";
    }
}
