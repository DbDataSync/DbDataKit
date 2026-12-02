using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace DbDataKit.Operations;

/// <summary>
/// One thing a caller must hold to run an operation: a role, and, when the need is about one object, the object's kind (<c>project</c>) and the property of the input that names it (<c>project</c>,
/// as the input's JSON schema spells it). A need of an operation that spans servers also names the input property that says which server the object is on. A need with no kind is a need on the
/// server the call runs on. The caller's roles for a need are their roles on that server and on that object (<see cref="OperationRoles.Held"/>); <c>admin</c> there holds every role.
/// Design: docs/agent-tools.md#the-first-version-of-permissions
/// </summary>
/// <param name="Role">The role, by name (<c>author</c>).</param>
public sealed record OperationNeed(string Role)
{
    /// <summary>The kind of the object it is about (<c>project</c>, <c>app</c>), as a scope's kind is named; null for a need on the server.</summary>
    public string? Kind { get; init; }

    /// <summary>The property of the input that names the object, as the input schema spells it (<c>to_project</c>); null for a need on the server.</summary>
    public string? Input { get; init; }

    /// <summary>
    /// The property of the input that names the server the object is on, as the input schema spells it, for an operation of the console that spans servers; null when the object (or the server need)
    /// is on the server the call runs on.
    /// </summary>
    public string? ServerInput { get; init; }

    /// <summary>The input type the lambda that named the properties was written over; null for a need named by text (a relayed operation's). The catalog checks it is the operation's input type.</summary>
    public Type? InputType { get; init; }

    /// <summary>The need in words, as a refusal and a review read it: <c>'author' on the project named by 'project'</c>, <c>'viewer' on the server</c>.</summary>
    public override string ToString() => Kind is null
        ? ServerInput is null ? $"'{Role}' on the server" : $"'{Role}' on the server named by '{ServerInput}'"
        : $"'{Role}' on the {Kind} named by '{Input}'" + (ServerInput is null ? "" : $" on the server named by '{ServerInput}'");
}

/// <summary>
/// Makes an operation's needs: <c>Need.On("project", (FileWriteInput i) =&gt; i.Project, role: "author")</c> or <c>Need.OnServer("viewer")</c>. The lambda names a property of the input type, and the need
/// holds the name the input's JSON schema gives it (<c>to_project</c> for <c>ToProject</c>), so renaming the property renames the need with it.
/// </summary>
public static class Need
{
    /// <summary>A need on the server the call runs on.</summary>
    public static OperationNeed OnServer(string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return new OperationNeed(role);
    }

    /// <summary>A need on a server another input property names, for an operation of the console that spans servers.</summary>
    public static OperationNeed OnServer<TInput>(string role, Expression<Func<TInput, object?>> server)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return new OperationNeed(role) { ServerInput = PropertyName(server), InputType = typeof(TInput) };
    }

    /// <summary>A need on one object the input names.</summary>
    /// <param name="kind">The object's kind (<c>project</c>).</param>
    /// <param name="property">The input property that names it: <c>(FileWriteInput i) =&gt; i.Project</c>.</param>
    /// <param name="role">The role the caller must hold on it.</param>
    /// <param name="server">For an operation of the console that spans servers, the input property that names the object's server.</param>
    public static OperationNeed On<TInput>(string kind, Expression<Func<TInput, object?>> property, string role, Expression<Func<TInput, object?>>? server = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return new OperationNeed(role) { Kind = kind, Input = PropertyName(property), ServerInput = server is null ? null : PropertyName(server), InputType = typeof(TInput) };
    }

    /// <summary>A need on one object, with the input property named as text: what a relayed operation is described with.</summary>
    public static OperationNeed On(string kind, string input, string role, string? serverInput = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentException.ThrowIfNullOrWhiteSpace(input);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        return new OperationNeed(role) { Kind = kind, Input = input, ServerInput = serverInput };
    }

    /// <summary>The name a property has in the input's JSON (its <see cref="JsonPropertyNameAttribute"/>, else its name in snake_case, as <see cref="OperationJson.Options"/> writes it).</summary>
    private static string PropertyName<TInput>(Expression<Func<TInput, object?>> lambda)
    {
        ArgumentNullException.ThrowIfNull(lambda);
        var body = lambda.Body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert ? convert.Operand : lambda.Body;
        if (body is not MemberExpression { Member: PropertyInfo or FieldInfo } member || member.Expression != lambda.Parameters[0])
            throw new ArgumentException($"A need names a property of the input itself, as (i) => i.Project; '{lambda}' does not.", nameof(lambda));
        if (member.Member.GetCustomAttribute<JsonPropertyNameAttribute>() is { } named) return named.Name;
        return OperationJson.Options.PropertyNamingPolicy?.ConvertName(member.Member.Name) ?? member.Member.Name;
    }
}

/// <summary>
/// Roles a caller holds on one object, or on another server: what an identity home's assignment of scope project or app gives a person, and what the token carries. The roles are names with what they
/// imply added, as <see cref="OperationCaller.Roles"/> are.
/// </summary>
/// <param name="Kind">The object's kind (<c>project</c>, <c>app</c>), or <c>server</c> for the roles on another server.</param>
/// <param name="Name">The object's name (<c>sales</c>); for a grant of kind server, the server's.</param>
/// <param name="Roles">The roles held there, by name.</param>
public sealed record OperationGrant(string Kind, string Name, IReadOnlySet<string> Roles)
{
    /// <summary>The server the object is on, for a caller whose operation spans servers (the console's); null for an object on the server the call runs on.</summary>
    public string? Server { get; init; }

    /// <summary>A grant with these role names (compared without regard to case).</summary>
    public static OperationGrant Of(string kind, string name, IEnumerable<string> roles, string? server = null) =>
        new(kind, name, new HashSet<string>(roles, StringComparer.OrdinalIgnoreCase)) { Server = server };

    /// <summary><c>author in project 'sales'</c>.</summary>
    public override string ToString() =>
        $"{(Roles.Count == 0 ? "no role" : string.Join(", ", Roles.Order(StringComparer.Ordinal)))} in {Kind} '{Name}'{(Server is null || Kind == "server" ? "" : $" on {Server}")}";
}

/// <summary>An object a call names, as the audit records it: <c>project 'sales'</c>.</summary>
/// <param name="Kind">Its kind.</param>
/// <param name="Name">Its name, from the input.</param>
/// <param name="Server">The server it is on, when the need names one.</param>
public sealed record OperationObject(string Kind, string Name, string? Server = null)
{
    public override string ToString() => $"{Kind} '{Name}'{(Server is null ? "" : $" on {Server}")}";
}

/// <summary>What the decision point found for one call's needs: the objects the input names, in the needs' order, and the sentence of each need that does not hold.</summary>
internal sealed record NeedsChecked(IReadOnlyList<OperationObject> Objects, IReadOnlyList<string> Failed)
{
    /// <summary>
    /// Checks every need of <paramref name="operation"/> for <paramref name="caller"/>, reading each object's name from <paramref name="input"/>. An object property the input does not give (or gives as
    /// other than text or a number) leaves that need on the server alone: the input check then refuses an input that needed it.
    /// </summary>
    public static NeedsChecked Of(Operation operation, OperationCaller caller, JsonObject input)
    {
        var objects = new List<OperationObject>();
        var failed = new List<string>();
        foreach (var need in operation.Needs)
        {
            var server = need.ServerInput is null ? null : Text(input[need.ServerInput]);
            var name = need.Input is null ? null : Text(input[need.Input]);
            var kind = name is null ? null : need.Kind;
            if (kind is not null && objects.All(o => o != new OperationObject(kind, name!, server))) objects.Add(new OperationObject(kind, name!, server));
            var held = OperationRoles.Held(caller, server, kind, name);
            if (OperationRoles.Satisfies(held, need.Role)) continue;
            var holds = held.Count == 0 ? "no role" : string.Join(", ", held.Order(StringComparer.Ordinal));
            failed.Add(kind is null
                ? server is null ? $"the role '{need.Role}', and {caller.Person} holds {holds} here" : $"'{need.Role}' on {server}, and {caller.Person} holds {holds} there"
                : $"'{need.Role}' on {new OperationObject(kind, name!, server)}, and {caller.Person} holds {holds} there");
        }
        return new NeedsChecked(objects, failed);
    }

    /// <summary>The refusal: <c>'file write' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.</c>; several failed needs are joined with <c>; and</c>.</summary>
    public string Refusal(Operation operation) => $"'{operation.Name}' needs {string.Join("; and ", Failed)}. Nothing ran.";

    private static string? Text(JsonNode? node) => node is JsonValue value
        ? value.TryGetValue<string>(out var text) ? text : value.GetValueKind() is System.Text.Json.JsonValueKind.Number ? value.ToJsonString() : null
        : null;
}
