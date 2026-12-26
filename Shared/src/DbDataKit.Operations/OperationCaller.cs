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
/// Who calls an operation, whole: the person, their roles and groups by name, where the call acts (the scope and the channel), how it came, and for an agent the model provider or MCP client it runs
/// through. An agent acts as the person who connected it: <paramref name="Person"/>, <paramref name="Roles"/> and <see cref="Groups"/> are that person's, and <paramref name="Via"/> names what the agent runs
/// through. The adapter that received the call makes the caller; the decision point and the audit get all of it, so a condition added later reads what is already there. Only the decision point reads the roles.
/// </summary>
/// <param name="Person">The person's account name.</param>
/// <param name="Roles">The roles the person holds on the server the operation runs on, by name, with what each implies already added (an admin also holds <c>operator</c>, <c>author</c>, <c>approver</c> and <c>viewer</c>). Their roles on
/// one object of it (a project, an app) are <see cref="Grants"/>.</param>
/// <param name="Connection">How the call came.</param>
/// <param name="Via">The model provider (an embedded agent) or the MCP client (an outside agent) the agent runs through; null for a person's own call.</param>
public sealed record OperationCaller(string Person, IReadOnlySet<string> Roles, OperationConnection Connection, string? Via = null)
{
    private static readonly IReadOnlySet<string> NoGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The groups the person is in, by name (compared without regard to case). The rules of a later stage may name a group; the role check does not read them.</summary>
    public IReadOnlySet<string> Groups { get; init; } = NoGroups;

    /// <summary>
    /// The roles the person holds on objects of the server (a project, an app), and, for a caller of the console, on other servers and their objects: what the identity home assigns them there and the
    /// token carries. Only <see cref="OperationRoles.Held"/> reads them, for the needs of an operation.
    /// </summary>
    public IReadOnlyList<OperationGrant> Grants { get; init; } = [];

    /// <summary>What the call acts in: the server it reached, or a project or an app on it.</summary>
    public OperationScope Scope { get; init; } = OperationScope.Server;

    /// <summary>
    /// The channel the call acts in (<c>dev</c>, <c>prod</c>), or null when the operation has none (the console's users). The adapter sets it when its endpoint serves one channel; an operation whose input
    /// names the channel (<see cref="Operation.ChannelInput"/>) sets it from the input before the rules are read.
    /// </summary>
    public string? Channel { get; init; }

    /// <summary>
    /// The connection the agent's model is reached through, by name: for an outside agent, the external model connection its MCP client was registered through; null for a person's own call. For the built-in
    /// agent it is <see cref="Via"/>, its model provider, unless the adapter sets it. The agent data rules on <c>model-provider</c> and <c>model-location</c> match it.
    /// </summary>
    public string? ModelConnection
    {
        get => _modelConnection ?? (Connection == OperationConnection.EmbeddedAgent ? Via : null);
        init => _modelConnection = value;
    }

    private readonly string? _modelConnection;

    /// <summary>True when an agent makes the call for the person: the agent data rules apply, and the steps its traits say to ask about wait for the person.</summary>
    public bool IsAgent => Connection is OperationConnection.McpClient or OperationConnection.EmbeddedAgent;

    /// <summary>
    /// The caller in one line, as the audit and a log name it: <c>ana (roles author, viewer; groups finance) on project 'sales' in prod, through the MCP client 'claude-desktop'</c>.
    /// </summary>
    public string Describe()
    {
        var text = new System.Text.StringBuilder(Person);
        text.Append(" (roles ").Append(Roles.Count == 0 ? "none" : string.Join(", ", Roles.Order(StringComparer.Ordinal)));
        if (Groups.Count > 0) text.Append("; groups ").Append(string.Join(", ", Groups.Order(StringComparer.Ordinal)));
        text.Append(')');
        if (Grants.Count > 0) text.Append(" (").Append(string.Join("; ", Grants)).Append(')');
        text.Append(" on ").Append(Scope);
        if (Channel is not null) text.Append(" in ").Append(Channel);
        text.Append(Connection switch
        {
            OperationConnection.Web => ", on the web",
            OperationConnection.CommandLine => ", on the command line",
            OperationConnection.McpClient => (Via is null ? ", through an MCP client" : $", through the MCP client '{Via}'") + (ModelConnection is null ? "" : $" of the connection '{ModelConnection}'"),
            _ => Via is null ? ", through the built-in agent" : $", through the built-in agent on the model provider '{Via}'",
        });
        return text.ToString();
    }

    /// <summary>A caller with these role and group names (compared without regard to case).</summary>
    public static OperationCaller Of(string person, IEnumerable<string> roles, OperationConnection connection, string? via = null, IEnumerable<string>? groups = null, OperationScope? scope = null, string? channel = null) =>
        new(person, new HashSet<string>(roles, StringComparer.OrdinalIgnoreCase), connection, via)
        {
            Groups = groups is null ? NoGroups : new HashSet<string>(groups, StringComparer.OrdinalIgnoreCase),
            Scope = scope ?? OperationScope.Server,
            Channel = channel,
        };
}

/// <summary>
/// What a call acts in: the server it reached (<see cref="Server"/>), or a project or an app on it, by name. A kind is a name, as a role is, so a scope of another kind later is one more name.
/// </summary>
/// <param name="Kind"><c>server</c>, <c>project</c> or <c>app</c>.</param>
/// <param name="Name">The project's or app's name; null for the server itself.</param>
public sealed record OperationScope(string Kind, string? Name)
{
    /// <summary>The server the call reached.</summary>
    public static readonly OperationScope Server = new("server", null);

    public static OperationScope Project(string name) => new("project", name);

    public static OperationScope App(string name) => new("app", name);

    /// <summary><c>this server</c>, or <c>project 'sales'</c>.</summary>
    public override string ToString() => Name is null ? $"this {Kind}" : $"{Kind} '{Name}'";
}

/// <summary>
/// The role names the decision point compares, and the one place the server roles' names are spelt (<c>ServerRoles</c> of <c>DbDataKit.Web</c> names
/// its roles with these). The server roles are names here like any other, so a role an application or a person defines later is one more name and needs no change to an operation or
/// an adapter.
/// </summary>
public static class OperationRoles
{
    public const string Viewer = "viewer";
    public const string Operator = "operator";
    public const string Author = "author";
    public const string Approver = "approver";
    public const string Admin = "admin";

    /// <summary>The role of a server client that creates objects on a server and changes only its own; no operation needs it.</summary>
    public const string Publisher = "publisher";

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

    /// <summary>
    /// The roles a caller holds for one need: their roles on the server (<see cref="OperationCaller.Roles"/> for the server the call runs on, the grant of kind <c>server</c> for another one) and their
    /// roles on the object the need names (<see cref="OperationCaller.Grants"/>). Nothing else adds roles. The decision point of every service calls this one function.
    /// Design: docs/agent-tools.md#who-may-run-an-operation
    /// </summary>
    /// <param name="caller">Who calls.</param>
    /// <param name="server">The server the need is about, when an operation of the console names it; null for the server the call runs on.</param>
    /// <param name="kind">The object's kind; null for a need on the server.</param>
    /// <param name="name">The object's name, from the input.</param>
    public static IReadOnlySet<string> Held(OperationCaller caller, string? server, string? kind, string? name)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (server is null) held.UnionWith(caller.Roles);
        foreach (var grant in caller.Grants)
        {
            if (server is not null && grant.Kind == "server" && string.Equals(grant.Name, server, StringComparison.Ordinal)) held.UnionWith(grant.Roles);
            else if (kind is not null && grant.Kind == kind && grant.Name == name && grant.Server == server) held.UnionWith(grant.Roles);
        }
        return held;
    }

    /// <summary>Whether the roles held meet a need for <paramref name="role"/>: they name it, or they name <c>admin</c>, which includes every other role on its scope.</summary>
    public static bool Satisfies(IReadOnlySet<string> held, string role)
    {
        ArgumentNullException.ThrowIfNull(held);
        return held.Contains(role) || held.Contains(Admin);
    }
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
