using System.Collections.Concurrent;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// The console's relay (plan 13, D16 and U08): a module of the web app talks to a server it manages by sending its usual <c>/api/...</c> call to <c>/relay/{server}/api/...</c> on the console, which forwards it over the pin to
/// that server with a short-lived signed token naming the signed-in person, and answers with what the server answered. The browser never holds a credential for a server and never reaches one directly; the server decides
/// what the person may do from the roles in the token, which the console's ceiling for that server limits.
/// <para>
/// Only <c>api/...</c> and <c>hubs/...</c> are relayed, only to a registered server, and the path is not interpreted: nothing the browser sends can name another host. A runner and a Workspace server are limited further
/// (<see cref="ServerProducts.RunnerRoutes"/>, <see cref="ServerProducts.WorkspaceRoutes"/>): only the routes of their tables pass, and only for a person who holds the role asked for there; a product's reports and a webhook are not a
/// console's to make.
/// </para>
/// </summary>
public sealed class ConsoleRelay(ConsoleInstances instances, IConsoleKeys keys, CurrentUser current, ILogger<ConsoleRelay> log, DbDataKit.Identity.FederatedUsers? federated = null, RelayTimeouts? timeouts = null,
    IHostRoles? people = null, DbDataKit.Failures.IFailureDetails? failures = null) : IBuildRelay
{
    /// <summary>
    /// The edge of a relayed call: a server that did not answer goes through the one failure path, so the console's log holds the whole exception and the person is told
    /// the id an administrator of the console reads it by. A server that is down is an outside failure, written as a warning.
    /// Design: docs/error-handling.md#one-path-for-every-failure
    /// </summary>
    [DbDataKit.Failures.FailureEdge("a relayed request that got no answer")]
    private string DidNotAnswer(Exception ex, RegisteredInstance instance, string method, string path, string words) =>
        $"{words} (failure {DbDataKit.Failures.FailureLog.Fail(log, ex, $"the relay of {method} {path} to {instance.Name}", failures, LogLevel.Warning).Id})";

    private readonly RelayTimeouts _timeouts = timeouts ?? RelayTimeouts.Default;

    public const string Prefix = "/relay";

    /// <summary>
    /// Raised after a relayed call that may have changed something on a server (any method but GET and HEAD) succeeded, with the server: the server may
    /// have recorded a change of its configuration that the console takes into the central repository (<see cref="ConsoleConfigDistribution"/>).
    /// </summary>
    public event Action<RegisteredInstance>? Wrote;

    /// <summary>
    /// Called after a Workspace server took a draft's merge or abandon relayed for a person, with the server, the workspace, the draft and the person, before the person is answered:
    /// the console retires the draft's previews (<see cref="ConsolePreviewRetirement"/>). A failure is told to the log; the merge or abandon stays made.
    /// </summary>
    public Func<RegisteredInstance, string, string, RelayPerson, CancellationToken, Task>? DraftEnded { get; set; }

    /// <summary>
    /// Asked before a Runner is sent a call that moves a package's version into a channel (a publish, an activation, a switch, a rollback), with the Runner, the person, the method, the path and the body: it answers the body to send
    /// (the check may add a hold or a note) or an answer to give in place of the call (<see cref="ConsoleCompatibility"/>). Unset, every call goes as it came.
    /// </summary>
    public Func<RegisteredInstance, RelayPerson, string, string, string?, CancellationToken, Task<RelayGuard>>? MoveGuard { get; set; }

    private static readonly string[] ForwardedRequestHeaders = ["Accept", "Accept-Language", "If-Match", "If-None-Match", "Content-Type"];
    private static readonly string[] ForwardedResponseHeaders = ["ETag", "Content-Disposition", "Cache-Control", "Last-Modified", "Location", "Content-Security-Policy", "X-Content-Type-Options", "Referrer-Policy"];   // the last three are a Workspace preview's: a built app is shown in a sandbox the server describes

    private readonly ConcurrentDictionary<string, (HttpClient Client, DateTimeOffset Made)> _clients = new(StringComparer.Ordinal);

    /// <summary>What each server said it is, kept for a few minutes so a relayed call does not ask first every time (a stale answer is used when the server cannot be asked).</summary>
    private readonly ConcurrentDictionary<string, (string? Product, DateTimeOffset At)> _products = new(StringComparer.Ordinal);
    private static readonly TimeSpan ProductAge = TimeSpan.FromMinutes(5);

    public async Task<string?> ProductOfAsync(RegisteredInstance instance, CancellationToken ct)
    {
        if (_products.TryGetValue(instance.InstanceId, out var known) && DateTimeOffset.UtcNow - known.At < ProductAge) return known.Product;
        var status = await instances.StatusAsync(instance, ct);
        if (status.Product is { } product)
        {
            _products[instance.InstanceId] = (product, DateTimeOffset.UtcNow);
            return product;
        }
        // not asked successfully: what it said before, or nothing (the call then fails as it would have)
        return known.Product;
    }

    /// <summary>
    /// What <paramref name="userId"/> holds on <paramref name="instance"/>, and per project when the identity home says so: what the home assigned them there, or, for one of the console's own accounts
    /// (its break-glass administrators, who hold <c>admin</c> at the console), every role but publishing; nothing for anyone else. The server's ceiling for this console limits either.
    /// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
    /// </summary>
    private (ServerRole Roles, Dictionary<string, ServerRole>? Projects) HeldOn(RegisteredInstance instance, string userId)
    {
        // A server recorded with no ceiling is asked for reading only.
        var ceiling = instance.Ceiling == ServerRole.None ? ServerRole.Viewer : instance.Ceiling;
        // A person who signs in through the identity home holds what the home says on this server and its projects; the console's ceiling still limits it.
        if (federated?.RolesOn(userId, instance.InstanceId) is { } held)
            return (ServerRoles.Lower(held.Roles, ceiling), held.Projects.ToDictionary(p => p.Key, p => ServerRoles.Lower(p.Value, ceiling)));
        var own = people is not null && ServerRoles.Allows(people.RolesOf(userId), ServerRole.Admin) ? ServerRole.Admin : ServerRole.None;
        return (ServerRoles.Lower(own, ceiling), null);
    }

    /// <summary>
    /// The console's signed approval of one run of a DDL task on a Runner, for the person who approved the exact <paramref name="statements"/> (<see cref="DbDataKit.Runner.Api.ControlRunApprovals"/>): for this task,
    /// version and inputs, carried in the header <see cref="DbDataKit.Runner.Api.ControlRunApprovals.Header"/> of the call of <c>task run</c>, which the Runner starts only with it.
    /// Design: docs/agent-tools.md#the-runners-tools
    /// </summary>
    public async Task<string> ControlApprovalAsync(RegisteredInstance instance, string userId, string? userName, DbDataKit.Runner.TaskRef task, string? version,
        IReadOnlyDictionary<string, string> inputs, string statements, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var identity = await keys.IdentityAsync(ct);
        return DbDataKit.Runner.Api.ControlRunApprovals.Sign(identity.Id, identity.Key,
            new DbDataKit.Runner.Api.ControlRunRequest(instance.InstanceId, task, version, inputs, DbDataKit.Runner.Api.ControlRunApprovals.StatementsDigest(statements), userId, userName));
    }

    /// <summary>The token that says the signed-in person is calling <paramref name="instance"/>: signed with the console's management key, which the suite's signer signed for the hour, and the roles the person has there (the lower of their role here and what the server lets this console grant).</summary>
    /// <paramref name="signedIn"/> says the person makes the call themselves at a screen (<see cref="ConsoleTokenRequest.SignedIn"/>): only <see cref="RelayAsync"/> sets it, for a request <see cref="AtScreen"/> lets through.
    private async Task<string> TokenForAsync(RegisteredInstance instance, string userId, string? userName, CancellationToken ct, bool signedIn = false)
    {
        var identity = await keys.IdentityAsync(ct);
        var (roles, projects) = HeldOn(instance, userId);
        return identity.Issuer().Issue((projects is null
            ? new ConsoleTokenRequest(instance.InstanceId, userId, userName, roles)
            : new ConsoleTokenRequest(instance.InstanceId, userId, userName, roles, projects)) with { SignedIn = signedIn });
    }

    /// <summary>
    /// Whether a request is a person's own, made at a screen: signed in with the console's session (or, on a development host, as the development administrator), not with a token that can be handed to an agent (an MCP
    /// client's token, a personal access token) and not with a server's token. Only such a request's relayed call tells the server that the person signed in, so a server that takes an answer only from a person (the
    /// Gateway's answer to an agent's step) never takes one an agent made, even through this relay.
    /// Design: docs/serving-layer.md#the-mcp-module
    /// </summary>
    public static bool AtScreen(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return !context.User.HasClaim(c => c.Type == PasswordCredentials.MethodClaim) && !context.Request.Headers.ContainsKey(ManagementAuthentication.TokenHeader);
    }

    /// <summary>
    /// A call the console makes itself on the signed-in person's behalf: the same token a relayed call carries, so the server decides what the person may do. The answer is the status and the JSON body, or a 502 saying
    /// the server did not answer.
    /// </summary>
    public async Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> CallAsync(RegisteredInstance instance, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (current.Id is not { } userId) return (401, new System.Text.Json.Nodes.JsonObject { ["error"] = "Sign in first." });
        return await CallAsAsync(instance, userId, current.Name, method, path, body, ct);
    }

    /// <summary>
    /// A call on behalf of a named person with no request of theirs in hand (an agent's tool call runs in the background): the same token a relayed call carries, made from the person's id, name and role as they stand now, so the
    /// server decides what that person may do and the agent never has more. Nothing of the console's own authority is added.
    /// </summary>
    public async Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> CallAsAsync(RegisteredInstance instance, string userId, string? userName, HttpMethod method, string path, object? body, CancellationToken ct, IReadOnlyDictionary<string, string>? headers = null) =>
        await SendAsync(instance, await TokenForAsync(instance, userId, userName, ct), method, path, body, headers, ct);

    /// <summary>
    /// A call the console makes as itself, with no person behind it: the token says so (its kind is <c>console</c>, its subject the console's id) and
    /// claims <paramref name="roles"/> within what the server lets this console grant, so the server's audit names the console and the server decides
    /// what it may do. For the console's own upkeep of a server and for the tokens of MCP clients at the identity home: asking who
    /// a token signs in as, and making or revoking a token for a client's owner (<see cref="HomeAccessTokens"/>), which the console does only for the person
    /// signed in to it, or for a service account when an administrator of the console asks. Never for anything else a person asked for.
    /// </summary>
    public async Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> CallAsConsoleAsync(RegisteredInstance instance, ServerRole roles, HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var identity = await keys.IdentityAsync(ct);
        var ceiling = instance.Ceiling == ServerRole.None ? ServerRole.Viewer : instance.Ceiling;
        var token = identity.Issuer().Issue(new ConsoleTokenRequest(instance.InstanceId, identity.Id, ConsoleInstances.ClientName, ServerRoles.Lower(roles, ceiling), IsConsole: true));
        return await SendAsync(instance, token, method, path, body, null, ct);
    }

    /// <summary>
    /// A read the console makes of a Runner as itself, with no person signed in: a token of the console's own (its kind <c>console</c>) with the viewer
    /// role, for the routes of <see cref="ServerProducts.ConsoleReadsOnRunner"/> only (the run history and the quality checks). Anything else is refused
    /// here, before the Runner is asked, so this identity never writes and never reads beyond those.
    /// Design: docs/suite-trust.md#the-consoles-own-reads-of-a-runner
    /// </summary>
    public async Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> ReadAsConsoleAsync(RegisteredInstance instance, string path, CancellationToken ct)
    {
        if (instance.Kind != DbDataKit.Trust.SuiteKinds.Runner || !ServerProducts.ConsoleReads(path))
            return (403, new System.Text.Json.Nodes.JsonObject { ["error"] = $"The console reads only a Runner's runs and quality checks as itself; {instance.Name} {path} is not one of them." });
        return await CallAsConsoleAsync(instance, ServerRole.Viewer, HttpMethod.Get, path, null, ct);
    }

    /// <summary>
    /// The operations a server offers (<see cref="ServerOperations"/>), as it lists them: what the console offers to agents on its MCP endpoint. The console asks as itself, for reading only,
    /// because the list is the server's and the same for everyone; each call of one is made as the person (<see cref="CallOperationAsync"/>). The answer is the status and the JSON body, a 502 when
    /// the server did not answer; a server without operations answers 404.
    /// </summary>
    public Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> OperationsOfAsync(RegisteredInstance instance, CancellationToken ct) =>
        CallAsConsoleAsync(instance, ServerRole.Viewer, HttpMethod.Get, ServerOperations.Route, null, ct);

    /// <summary>
    /// Runs one of a server's operations as a named person, with the token a relayed call of theirs carries: the server checks the role the operation names against what the person holds
    /// there. The console calls it only once its own pipeline let the call through (the agent data rules, the person's approval, the audit). The answer is the server's status and body.
    /// <paramref name="client"/> is the MCP client an outside agent made the call through, or null for a person's own call: it goes with the call (<see cref="ServerOperations.ClientHeader"/>), so the
    /// server's record of the call names it; the server still decides the call as the person's own. <paramref name="provider"/> is, for the console's built-in agent, the model provider that answered the
    /// turn that asked for the call (<see cref="ServerOperations.ProviderHeader"/>), for the server's record in the same way. <paramref name="approval"/> is the console's signed approval of a run of a DDL task
    /// (<see cref="ControlApprovalAsync"/>), for the call of <c>task run</c> that starts it.
    /// </summary>
    public Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> CallOperationAsync(RegisteredInstance instance, string userId, string? userName, string noun, string verb,
        System.Text.Json.Nodes.JsonObject input, CancellationToken ct, string? client = null, string? provider = null, string? approval = null)
    {
        var headers = new Dictionary<string, string>();
        if (approval is not null) headers[DbDataKit.Runner.Api.ControlRunApprovals.Header] = approval;
        if (client is not null) headers[ServerOperations.ClientHeader] = ServerOperations.ClientHeaderValue(client);
        if (provider is not null) headers[ServerOperations.ProviderHeader] = ServerOperations.ProviderHeaderValue(provider);
        return CallAsAsync(instance, userId, userName, HttpMethod.Post, ServerOperations.RouteOf(noun, verb), input, ct, headers.Count == 0 ? null : headers);
    }

    [DbDataKit.Failures.FailureEdge("a request relayed to a managed server")]
    private async Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> SendAsync(RegisteredInstance instance, string token, HttpMethod method, string path, object? body, IReadOnlyDictionary<string, string>? headers, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(instance.Url, path));
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, token);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>()) request.Headers.TryAddWithoutValidation(name, value);
        DbDataKit.Telemetry.HostTelemetry.Inject(request.Headers);   // the trace goes on at the server (W3C traceparent; plan 22a GP29); nothing when telemetry is off
        if (body is not null) request.Content = System.Net.Http.Json.JsonContent.Create(body);
        try
        {
            using var response = await (await ClientForAsync(instance, ct: ct)).SendAsync(request, ct);
            var text = await response.Content.ReadAsStringAsync(ct);
            System.Text.Json.Nodes.JsonNode? json = null;
            try { json = text.Length > 0 ? System.Text.Json.Nodes.JsonNode.Parse(text) : null; } catch (System.Text.Json.JsonException) { }
            return ((int)response.StatusCode, json);
        }
        catch (IncompatibleServerException ex)
        {
            return (502, new System.Text.Json.Nodes.JsonObject { ["error"] = ex.Message });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return (502, new System.Text.Json.Nodes.JsonObject { ["error"] = DidNotAnswer(ex, instance, method.Method, path, $"{instance.Name} did not answer.") });
        }
    }

    /// <summary>What the person holds on <paramref name="instance"/> (what <see cref="RelayAsync"/> checks a relayed call against): the lower of their role here and what the server lets this console grant, or what the identity home says.</summary>
    public ServerRole RolesHeldOn(RegisteredInstance instance, string userId) => HeldOn(instance, userId).Roles;

    /// <summary>What the person holds in each project of <paramref name="instance"/>, as the identity home assigns it (the console's ceiling still limits it); null when the home says nothing of projects.</summary>
    public IReadOnlyDictionary<string, ServerRole>? ProjectRolesHeldOn(RegisteredInstance instance, string userId) => HeldOn(instance, userId).Projects;

    /// <summary>
    /// A call to a registered server as the signed-in person that keeps the answer a stream (plan 30 PB06: a promotion reads a package's files from one group and sends them to another, so neither the body sent nor the one read can be held as JSON in memory).
    /// <paramref name="path"/> is the server's own (<c>api/v1/...</c>, no leading slash); <paramref name="content"/> goes as it is. The caller disposes the response. The relay's rules are the same as for a screen's call: a runner takes only the calls of
    /// <see cref="ServerProducts.RunnerRoutes"/>, and only for a person who holds the role the row asks for (the runner asks again). A server that does not answer is a 502 response with its words, never an exception.
    /// </summary>
    [DbDataKit.Failures.FailureEdge("a request relayed to a managed server")]
    public async Task<HttpResponseMessage> SendAsAsync(RegisteredInstance instance, string userId, string? userName, HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        if (!(path.StartsWith("api/", StringComparison.Ordinal)) || path.Split('/').Any(s => s is ".." or ".")) return Failure(400, "Only the server's api/... calls are relayed.");
        var product = await ProductOfAsync(instance, ct);
        if (!ServerProducts.Relayable(product, method.Method, path)) return Failure(403, ServerProducts.RefusalFor(product, instance.Name));
        if (ServerProducts.RouteOf(product, method.Method, path) is { } wanted)
        {
            var held = HeldOn(instance, userId).Roles;
            if (!wanted.Allows(held))
            {
                var holds = held == ServerRole.None ? "nothing" : string.Join(" and ", ServerRoles.Names(ServerRoles.Close(held)));
                return Failure(403, $"This needs the {wanted.Needs} role on {instance.Name}, and you hold {holds} there.");
            }
        }

        if (product == ServerProducts.Runner && MoveGuard is { } guard && ConsoleCompatibility.MoveOf(method.Method, path) is not null)
        {
            var text = content is null ? null : await content.ReadAsStringAsync(ct);
            var guarded = await guard(instance, new RelayPerson(userId, userName), method.Method, path, text, ct);
            if (guarded.Status != 0) return new((System.Net.HttpStatusCode)guarded.Status) { Content = System.Net.Http.Json.JsonContent.Create(guarded.Answer) };
            if (guarded.Body is { } sent) content = new StringContent(sent, System.Text.Encoding.UTF8, "application/json");
        }
        if (product == ServerProducts.Gateway && method != HttpMethod.Get
            && ConsoleCompatibility.ConfirmedGatewayBody(path, content is null ? null : await content.ReadAsStringAsync(ct)) is { } confirmedBody)
            content = new StringContent(confirmedBody, System.Text.Encoding.UTF8, "application/json");

        var upload = method == HttpMethod.Put && path.StartsWith("api/v1/artifacts/", StringComparison.Ordinal);
        using var request = new HttpRequestMessage(method, new Uri(instance.Url, path));
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, await TokenForAsync(instance, userId, userName, ct));
        request.Content = content;
        try
        {
            return await (await ClientForAsync(instance, upload ? RelayCall.Upload : RelayCall.Call, ct)).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (IncompatibleServerException ex)
        {
            return Failure(502, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return Failure(502, DidNotAnswer(ex, instance, method.Method, path, $"{instance.Name} did not answer."));
        }
    }

    private static HttpResponseMessage Failure(int status, string error) =>
        new((System.Net.HttpStatusCode)status) { Content = System.Net.Http.Json.JsonContent.Create(new { error }) };

    /// <inheritdoc />
    Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> IBuildRelay.CallAsync(string server, RelayPerson person, HttpMethod method, string path, object? body, CancellationToken ct) =>
        // no server of the suite takes an agent's build calls, so nothing is sent
        Task.FromResult<(int, System.Text.Json.Nodes.JsonNode?)>(instances.Registry.Find(server) is not { } instance
            ? (404, new System.Text.Json.Nodes.JsonObject { ["error"] = $"No server '{server}' is registered." })
            : (409, new System.Text.Json.Nodes.JsonObject { ["error"] = $"'{instance.Name}' is not a Build server." }));

    [DbDataKit.Failures.FailureEdge("a request relayed to a managed server")]
    public async Task RelayAsync(HttpContext context, string server, string path)
    {
        if (instances.Registry.Find(server) is not { } instance)
        {
            await Refuse(context, StatusCodes.Status404NotFound, "No such server is registered.");
            return;
        }
        if (!(path.StartsWith("api/", StringComparison.Ordinal) || path.StartsWith("hubs/", StringComparison.Ordinal)) || path.Split('/').Any(s => s is ".." or "."))
        {
            await Refuse(context, StatusCodes.Status400BadRequest, "Only the server's api/... and hubs/... calls are relayed.");
            return;
        }
        if (current.Id is not { } userId)
        {
            await Refuse(context, StatusCodes.Status401Unauthorized, "Sign in first.");
            return;
        }
        // a runner has calls for its publishers and the serving layer that a console does not make: only the documented management calls pass
        var product = await ProductOfAsync(instance, context.RequestAborted);
        if (!ServerProducts.Relayable(product, context.Request.Method, path))
        {
            await Refuse(context, StatusCodes.Status403Forbidden, ServerProducts.RefusalFor(product, instance.Name));
            return;
        }
        // the person makes the call with their own roles (owner decision of 2026-11-08): a call the person's roles do not cover is refused here, before the runner is asked; the runner checks the same roles again from the token
        if (ServerProducts.RouteOf(product, context.Request.Method, path) is { } wanted)
        {
            var held = HeldOn(instance, userId).Roles;
            if (!wanted.Allows(held))
            {
                var holds = held == ServerRole.None ? "nothing" : string.Join(" and ", ServerRoles.Names(ServerRoles.Close(held)));
                await Refuse(context, StatusCodes.Status403Forbidden, $"This needs the {wanted.Needs} role on {instance.Name}, and you hold {holds} there.");
                return;
            }
        }

        // a Workspace server's routes each name the role they need: the relay checks it against what the person holds (in the route's project too) before forwarding, and the server checks it again.
        // A route the server answers through its operations is passed on unjudged: the operation decides, refuses with its own sentence and records the refusal.
        if (!ServerProducts.ServerDecides(product, context.Request.Method, path) && ServerProducts.RoleNeeded(product, context.Request.Method, path) is { } needed)
        {
            var (roles, projects) = HeldOn(instance, userId);
            if (ServerProducts.WorkspaceOf(product, context.Request.Method, path) is { } workspace && projects?.TryGetValue(workspace, out var inProject) == true) roles |= inProject;
            if (!ServerRoles.Allows(roles, needed))
            {
                await Refuse(context, StatusCodes.Status403Forbidden, $"This needs the {ServerRoles.Name(needed)} role.");
                return;
            }
        }

        // a file of a package (plan 33, UE10) can be larger than Kestrel's default limit on a request body and takes longer than a call: the runner has its own size cap and answers 413 past it
        var upload = path.StartsWith("api/v1/artifacts/", StringComparison.Ordinal) && context.Request.Method == HttpMethods.Put;
        var kind = upload ? RelayCall.Upload : RelayCall.Call;
        if (upload) context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()?.MaxRequestBodySize = null;

        var token = await TokenForAsync(instance, userId, current.Name, context.RequestAborted, signedIn: AtScreen(context));

        if (context.WebSockets.IsWebSocketRequest)
        {
            await RelayWebSocketAsync(context, instance, path, token);
            return;
        }

        // a Workspace route names files: the decoded path goes on with each part escaped again
        var forwarded = product == ServerProducts.Workspace ? ServerProducts.EscapedPath(path) : path;
        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), new Uri(instance.Url, forwarded + context.Request.QueryString));
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, token);
        DbDataKit.Telemetry.HostTelemetry.Inject(request.Headers);   // the trace goes on at the server (W3C traceparent; plan 22a GP29); nothing when telemetry is off
        foreach (var name in ForwardedRequestHeaders.Where(n => n != "Content-Type"))
            if (context.Request.Headers.TryGetValue(name, out var values)) request.Headers.TryAddWithoutValidation(name, (IEnumerable<string>)values.ToArray()!);
        if (product == ServerProducts.Runner && MoveGuard is { } guard && ConsoleCompatibility.MoveOf(context.Request.Method, path) is not null)
        {
            // a move is read whole so the check can see the version it serves; the check answers in its place or sends it on, with a hold or a note it added
            string? text = null;
            if (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                using (var reader = new StreamReader(context.Request.Body)) text = await reader.ReadToEndAsync(context.RequestAborted);
            var guarded = await guard(instance, new RelayPerson(userId, current.Name), context.Request.Method, path, text, context.RequestAborted);
            if (guarded.Status != 0)
            {
                context.Response.StatusCode = guarded.Status;
                await context.Response.WriteAsJsonAsync(guarded.Answer, context.RequestAborted);
                return;
            }
            if (guarded.Body is { } sent) request.Content = new StringContent(sent, System.Text.Encoding.UTF8, "application/json");
        }
        else if (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
        {
            request.Content = new StreamContent(context.Request.Body);
            if (context.Request.ContentType is { } type) request.Content.Headers.TryAddWithoutValidation("Content-Type", type);
        }

        try
        {
            using var response = await (await ClientForAsync(instance, kind, context.RequestAborted)).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, context.RequestAborted);
            context.Response.StatusCode = (int)response.StatusCode;
            foreach (var name in ForwardedResponseHeaders)
                if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)) context.Response.Headers[name] = values.ToArray();
            if (response.Content.Headers.ContentType is { } contentType) context.Response.ContentType = contentType.ToString();
            await response.Content.CopyToAsync(context.Response.Body, context.RequestAborted);
            if (response.IsSuccessStatusCode && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            {
                try { Wrote?.Invoke(instance); }
                catch (Exception ex)
                {
                    // recovery: the change is made and the person's answer stays a success; the listener's failure is only told to the log
                    log.LogWarning(ex, "A listener of a change relayed to {Server} failed; the change is made", instance.Name);
                }
                if (product == ServerProducts.Workspace && DraftEnded is { } ended && ConsolePreviewRetirement.DraftEndedBy(context.Request.Method, path) is { } endedDraft)
                {
                    try { await ended(instance, endedDraft.Workspace, endedDraft.Draft, new RelayPerson(userId, current.Name), context.RequestAborted); }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // recovery: the merge or abandon is made; the previews that were not retired keep their deploy records, and the log has why
                        log.LogWarning(ex, "The previews of the draft {Draft} of the workspace {Workspace} on {Server} were not retired; the draft's merge or abandon is made", endedDraft.Draft, endedDraft.Workspace, instance.Name);
                    }
                }
            }
        }
        catch (IncompatibleServerException ex)
        {
            await Refuse(context, StatusCodes.Status502BadGateway, ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            await Refuse(context, StatusCodes.Status502BadGateway, DidNotAnswer(ex, instance, context.Request.Method, path, $"{instance.Name} did not answer."));
        }
    }

    /// <summary>
    /// A WebSocket (the realtime channel of a server's screens, plan 13, U09): the browser's socket is accepted, one to the server is opened with the same token in its header, and what arrives on either is sent on
    /// to the other until one closes. The connection presents the console's suite certificate and takes only the server's, exactly as for a call.
    /// </summary>
    [DbDataKit.Failures.FailureEdge("a request relayed to a managed server")]
    private async Task RelayWebSocketAsync(HttpContext context, RegisteredInstance instance, string path, string token)
    {
        using var upstream = new System.Net.WebSockets.ClientWebSocket();
        upstream.Options.SetRequestHeader(ManagementAuthentication.TokenHeader, token);
        upstream.Options.SetRequestHeader(ManagementApi.VersionHeader, ManagementApi.Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var protocol in context.WebSockets.WebSocketRequestedProtocols) upstream.Options.AddSubProtocol(protocol);

        var address = new UriBuilder(new Uri(instance.Url, path + context.Request.QueryString)) { Scheme = "wss" }.Uri;
        try
        {
            using var invoker = new HttpMessageInvoker(await instances.SuiteHandlerAsync(instance, context.RequestAborted));
            await upstream.ConnectAsync(address, invoker, context.RequestAborted);
        }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or HttpRequestException or InvalidOperationException or TaskCanceledException && !context.RequestAborted.IsCancellationRequested)
        {
            await Refuse(context, StatusCodes.Status502BadGateway, DidNotAnswer(ex, instance, "WebSocket", path, $"{instance.Name} did not accept the connection."));
            return;
        }

        using var downstream = await context.WebSockets.AcceptWebSocketAsync(upstream.SubProtocol);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var toServer = Pump(downstream, upstream, stop);
        var toBrowser = Pump(upstream, downstream, stop);
        await Task.WhenAny(toServer, toBrowser);
        stop.Cancel();
        try { await Task.WhenAll(toServer, toBrowser); } catch (Exception ex) when (ex is OperationCanceledException or System.Net.WebSockets.WebSocketException) { /* one side closed or went away: the other is closed below */ }
        foreach (var socket in new[] { downstream, (System.Net.WebSockets.WebSocket)upstream })
            if (socket.State is System.Net.WebSockets.WebSocketState.Open or System.Net.WebSockets.WebSocketState.CloseReceived)
                try { await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch (System.Net.WebSockets.WebSocketException) { }
    }

    private static async Task Pump(System.Net.WebSockets.WebSocket from, System.Net.WebSockets.WebSocket to, CancellationTokenSource stop)
    {
        var buffer = new byte[16 * 1024];
        while (!stop.IsCancellationRequested)
        {
            var received = await from.ReceiveAsync(buffer, stop.Token);
            if (received.MessageType == System.Net.WebSockets.WebSocketMessageType.Close) return;
            await to.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, received.EndOfMessage, stop.Token);
        }
    }

    /// <summary>
    /// A client for the server, kept per server and kind of call for an hour: it presents the console's suite certificate and takes only the server's
    /// kind and group. A client made after the console renewed its certificate presents the new one.
    /// </summary>
    private async Task<HttpClient> ClientForAsync(RegisteredInstance instance, RelayCall kind = RelayCall.Call, CancellationToken ct = default)
    {
        var key = $"{kind}:{instance.Describe()}";
        if (_clients.TryGetValue(key, out var held) && DateTimeOffset.UtcNow - held.Made < ClientAge) return held.Client;
        HttpMessageHandler handler;
        try { handler = await instances.HandlerAsync(instance, ct: ct); }
        catch (InvalidOperationException ex) { throw new HttpRequestException($"The console cannot call {instance.Name}: {ex.Message}", ex); }
        var made = (new HttpClient(handler) { Timeout = kind switch { RelayCall.Upload => _timeouts.Upload, _ => _timeouts.Call } }, DateTimeOffset.UtcNow);
        // the client it replaces may still be sending; it is left to the collector, not disposed under a call
        _clients[key] = made;
        return made.Item1;
    }

    private static readonly TimeSpan ClientAge = TimeSpan.FromHours(1);

    private enum RelayCall { Call, Upload }

    private static async Task Refuse(HttpContext context, int status, string error)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { error });
    }
}

/// <summary>How long the relay waits for a server: an ordinary call and a file upload. (The long wait of a Sync owner move went with the move, plan 28c E22.)</summary>
public sealed record RelayTimeouts(TimeSpan Call, TimeSpan Upload)
{
    public static readonly RelayTimeouts Default = new(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(30));
}

public static class ConsoleRelayEndpoints
{
    /// <summary>Maps <c>/relay/{server}/{**path}</c> for every method. Any signed-in person may use it: what they may do is the server's decision, from the roles in the token.</summary>
    public static IEndpointConventionBuilder MapRelay(this IEndpointRouteBuilder endpoints) =>
        endpoints.Map($"{ConsoleRelay.Prefix}/{{server}}/{{**path}}", (HttpContext context, string server, string? path, ConsoleRelay relay) => relay.RelayAsync(context, server, path ?? ""))
            .RequireAuthorization(Policies.Viewer);
}
