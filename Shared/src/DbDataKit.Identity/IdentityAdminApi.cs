using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Identity;

/// <summary>What an admin call answered: an HTTP status and a JSON body.</summary>
public sealed record IdentityAdminResult(int Status, JsonNode Body)
{
    public static IdentityAdminResult Ok(JsonNode body) => new(200, body);
    public static IdentityAdminResult NoContent() => new(204, new JsonObject());
    public static IdentityAdminResult Problem(int status, string error) => new(status, new JsonObject { ["error"] = error });
}

/// <summary>
/// The identity home's admin API: the calls the screens make to administer people, groups, role assignments, app clients, external group and attribute mappings, access tokens and service accounts, on the
/// Gateway's management API, under <see cref="Prefix"/>. A console joins that Gateway like any server and shows
/// the screens through its relay. Each call runs one of the home's operations (<see cref="IdentityOperations"/>) through the host's pipeline as the person the console's token names: the route turns
/// the request into the operation's input and its output into the answer the screens read, and checks no role. A call without the role reaches the operation, which refuses it with the sentence an
/// agent's call gets, and the host's audit records the refusal. Transport-agnostic: a host passes the method, the path below the prefix, the body and the caller.
/// <list type="bullet">
/// <item><c>GET people</c>; <c>POST people</c> <c>{"email","role","app","server"}</c> (an invitation: its link is answered once; <c>app</c> and <c>server</c> name where the role is given when it is redeemed); <c>DELETE people/{id}</c> (disabled, its sessions and tokens ended; kept, so the audit still names it); <c>POST people/{id}/enable</c>.</item>
/// <item><c>GET groups</c> (with members); <c>POST groups</c> <c>{"name"}</c>; <c>DELETE groups/{id}</c>; <c>POST groups/{id}/members</c> <c>{"user"}</c>; <c>DELETE groups/{id}/members/{user}</c>.</item>
/// <item><c>GET assignments</c>; <c>POST assignments</c> <c>{"user"|"group", "server" [,"project"] | "app", "roles"}</c> (again replaces); <c>DELETE assignments/{id}</c>.</item>
/// <item><c>GET clients</c>; <c>POST clients</c> <c>{"name","redirect_uris","logout_redirect_uris","public"}</c> (a confidential client's secret is answered once); <c>POST clients/{id}/redirect-uris</c> <c>{"redirect_uris"}</c> (added to the ones the client has; https only; an app instance's client is refused); <c>DELETE clients/{id}</c>.</item>
/// <item><c>GET group-mappings</c>; <c>POST group-mappings</c> <c>{"source","group","server" [,"project"] | "app","roles"}</c>; <c>DELETE group-mappings/{id}</c>.</item>
/// <item><c>GET attribute-mappings</c>; <c>POST attribute-mappings</c> <c>{"source","group","attribute","value"}</c> (a group gives its members the value; the same again changes nothing; several mappings of one attribute give several values); <c>DELETE attribute-mappings/{id}</c>.</item>
/// <item><c>GET tokens[?user=]</c> (never a secret); <c>POST tokens</c> <c>{"user","name","days"}</c> (answered once); <c>DELETE tokens/{id}</c> (anyone's); <c>POST tokens/verify</c> <c>{"token"}</c>
/// (who a token signs in as, <see cref="AccessTokenVerification"/>: the one call that runs no operation, since it changes nothing and its input is a secret; any role in the caller's token is enough).</item>
/// <item><c>GET service-accounts</c>; <c>POST service-accounts</c> <c>{"name","description"}</c>; <c>DELETE service-accounts/{name}</c>; <c>POST service-accounts/{name}/tokens</c> <c>{"name","days"|"no_expiry"}</c> (answered once).</item>
/// </list>
/// A body's fields the call does not take are left out of the input; <c>roles</c> and the redirect addresses may be a list or one text with commas. An input that does not fit and a refusal of the
/// home's stores answer 400, a missing thing 404, a clash 409, a missing role 403.
/// Design: docs/agent-tools.md#the-identity-homes-tools
/// </summary>
public sealed class IdentityAdminApi(StateDatabase state, string publicUrl, AccessTokenPolicy? tokenPolicy = null)
{
    public const string Prefix = "/api/v1/identity";

    /// <summary>The home's operations: the same ones the console offers to agents.</summary>
    public IdentityOperations Operations { get; } = new(state, publicUrl, tokenPolicy);

    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path below <see cref="Prefix"/> (<c>people</c>, <c>assignments/abc</c>), with or without a query.</param>
    /// <param name="body">The request's JSON body, or null.</param>
    /// <param name="caller">Who is calling, with their roles on this host; null for a request that names no person.</param>
    /// <param name="pipeline">The host's pipeline, with its audit.</param>
    /// <param name="cancellation">Stops the call.</param>
    public async Task<IdentityAdminResult> HandleAsync(string method, string path, JsonNode? body, OperationCaller? caller, OperationPipeline pipeline, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        var query = path.Contains('?') ? System.Web.HttpUtility.ParseQueryString(path[(path.IndexOf('?') + 1)..]) : new System.Collections.Specialized.NameValueCollection();
        var parts = path.Split('?')[0].Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        var o = Operations;
        // each call: its operation, its input, and whether the screens read an empty answer (204)
        (Operation Operation, JsonObject Input, bool Empty)? call = (method.ToUpperInvariant(), parts) switch
        {
            ("GET", ["people"]) => (o.PersonList, [], false),
            ("POST", ["people"]) => (o.PersonInvite, Pick(body, "email", "role", "app", "server"), false),
            ("DELETE", ["people", var id]) => (o.PersonDisable, new JsonObject { ["id"] = id }, true),
            ("POST", ["people", var id, "enable"]) => (o.PersonEnable, new JsonObject { ["id"] = id }, true),

            ("GET", ["groups"]) => (o.GroupList, [], false),
            ("POST", ["groups"]) => (o.GroupCreate, Pick(body, "name"), false),
            ("DELETE", ["groups", var id]) => (o.GroupRemove, new JsonObject { ["id"] = id }, true),
            ("POST", ["groups", var id, "members"]) => (o.GroupMemberAdd, With(Pick(body, "user"), "group", id), true),
            ("DELETE", ["groups", var id, "members", var user]) => (o.GroupMemberRemove, new JsonObject { ["group"] = id, ["user"] = user }, true),

            ("GET", ["assignments"]) => (o.RoleAssignmentList, [], false),
            ("POST", ["assignments"]) => (o.RoleAssignmentSet, Lists(Pick(body, "user", "group", "server", "project", "app", "roles"), "roles"), false),
            ("DELETE", ["assignments", var id]) => (o.RoleAssignmentRemove, new JsonObject { ["id"] = id }, true),

            ("GET", ["clients"]) => (o.AppClientList, [], false),
            ("POST", ["clients"]) => (o.AppClientRegister, Lists(Pick(body, "name", "redirect_uris", "logout_redirect_uris", "public"), "redirect_uris", "logout_redirect_uris"), false),
            ("POST", ["clients", var id, "redirect-uris"]) => (o.AppClientRedirectAdd, With(Lists(Pick(body, "redirect_uris"), "redirect_uris"), "id", id), true),
            ("DELETE", ["clients", var id]) => (o.AppClientRemove, new JsonObject { ["id"] = id }, true),

            ("GET", ["group-mappings"]) => (o.GroupMappingList, [], false),
            ("POST", ["group-mappings"]) => (o.GroupMappingSet, Lists(Pick(body, "source", "group", "server", "project", "app", "roles"), "roles"), false),
            ("DELETE", ["group-mappings", var id]) => (o.GroupMappingRemove, new JsonObject { ["id"] = id }, true),

            ("GET", ["attribute-mappings"]) => (o.AttributeMappingList, [], false),
            ("POST", ["attribute-mappings"]) => (o.AttributeMappingAdd, Pick(body, "source", "group", "attribute", "value"), false),
            ("DELETE", ["attribute-mappings", var id]) => (o.AttributeMappingRemove, new JsonObject { ["id"] = id }, true),

            ("GET", ["tokens"]) => (o.AccessTokenList, query["user"] is { } user ? new JsonObject { ["user"] = user } : [], false),
            ("POST", ["tokens"]) => (o.AccessTokenCreate, Pick(body, "user", "name", "days"), false),
            ("DELETE", ["tokens", var id]) => (o.AccessTokenRevoke, new JsonObject { ["id"] = id }, true),

            ("GET", ["service-accounts"]) => (o.ServiceAccountList, [], false),
            ("POST", ["service-accounts"]) => (o.ServiceAccountCreate, Pick(body, "name", "description"), false),
            ("DELETE", ["service-accounts", var name]) => (o.ServiceAccountRemove, new JsonObject { ["name"] = name }, true),
            ("POST", ["service-accounts", var name, "tokens"]) => (o.ServiceAccountTokenCreate, With(Pick(body, "name", "days", "no_expiry"), "service_account", name), false),

            _ => null,
        };
        if (method.Equals("POST", StringComparison.OrdinalIgnoreCase) && string.Join('/', parts) == AccessTokenVerification.Path)
        {
            if (caller is null) return IdentityAdminResult.Problem(401, "Sign in first.");
            if (caller.Roles.Count == 0) return IdentityAdminResult.Problem(403, "A token with a role on this server is needed to ask about an access token.");
            // a token that is not a string is no token: it signs nobody in, like an unknown one
            var token = (body as JsonObject)?["token"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
            return IdentityAdminResult.Ok(AccessTokenVerification.Answer(state, token, tokenPolicy));
        }
        if (call is not { } found) return IdentityAdminResult.Problem(404, "There is no such call.");
        if (caller is null) return IdentityAdminResult.Problem(401, "Sign in first.");

        var result = await pipeline.InvokeAsync(found.Operation, caller, found.Input, cancellation: cancellation);
        if (result.Error is { } error)
        {
            var answer = error.Answer();
            answer["kind"] = error.Kind;
            return new IdentityAdminResult(StatusOf(error), answer);
        }
        return found.Empty ? IdentityAdminResult.NoContent() : IdentityAdminResult.Ok(result.Output!);
    }

    /// <summary>The status a refusal answers: 400 for an input that does not fit and for a refusal of the home's stores, 404 and 409 for a failure that says so, 403 for the decision point's refusals.</summary>
    private static int StatusOf(OperationError error) => error.Kind switch
    {
        OperationErrorKinds.Input => 400,
        OperationErrorKinds.Failed => error.Reason is null ? 400 : OperationEndpoints.StatusOf(error),
        OperationErrorKinds.Caller => 401,
        _ => 403,
    };

    /// <summary>The fields of a body the call takes, each as it was sent; a body that is not an object gives none, so the operation's input check names what is missing.</summary>
    private static JsonObject Pick(JsonNode? body, params string[] names)
    {
        var input = new JsonObject();
        if (body is not JsonObject fields) return input;
        foreach (var name in names)
            if (fields[name] is { } value) input[name] = value.DeepClone();
        return input;
    }

    private static JsonObject With(JsonObject input, string name, string value)
    {
        input[name] = value;
        return input;
    }

    /// <summary>A list given as one text with commas (<c>"operator,author"</c>) becomes the list the operation takes.</summary>
    private static JsonObject Lists(JsonObject input, params string[] names)
    {
        foreach (var name in names)
            if (input[name] is JsonValue value && value.TryGetValue<string>(out var text))
                input[name] = new JsonArray([.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => (JsonNode)JsonValue.Create(s))]);
        return input;
    }
}
