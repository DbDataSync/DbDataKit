using System.Text.Json.Nodes;
using DbDataKit.Kerberos;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The runner's Kerberos accounts on its management API (<see cref="KerberosAccountsApi"/>): <c>GET /api/v1/kerberos/accounts[/{name}]</c>,
/// <c>PUT</c> and <c>DELETE /api/v1/kerberos/accounts/{name}</c>, <c>POST /api/v1/kerberos/accounts/{name}/check</c>, each for an administrator.
/// The keytab is kept in the store the runner group shares (<see cref="RunnerGroupSecrets"/>), so every instance of the group signs in with it.
/// Each call, and each read of a keytab, is in the runner's audit under the person, with the account as its target.
/// </summary>
public static class RunnerKerberosApi
{
    /// <summary>The service name in the account's secrets: <c>dbdatakit:runner:kerberos:&lt;name&gt;:...</c>.</summary>
    public const string Service = "runner";

    /// <summary>The runner's accounts over its group's store.</summary>
    public static KerberosAccounts Accounts(Func<ISecretStore> store, Func<ISecretProvider> reader) => new(Service, new Lazy(store), new LazyReader(reader));

    /// <summary>The audit entry of one of the accounts' calls or reads, in the runner's audit.</summary>
    public static AuditEvent Entry(KerberosAuditEntry entry, RunnerActor? person) =>
        new(entry.Actor.Kind, entry.Actor.Id, entry.Verb, entry.Outcome, ViaKind: person?.ViaKind, ViaId: person?.ViaId, TargetKind: KerberosAccounts.TargetKind, TargetId: entry.Account, Detail: entry.Detail);

    public static void Map(IEndpointRouteBuilder app, StateDatabase state, KerberosAccounts accounts, string prefix, RunnerCallerResolver callerOf, string serviceId = RunnerNames.ServiceId)
    {
        var root = prefix.TrimEnd('/') + "/" + KerberosAccountsApi.Path;
        var audit = new AuditLog(state, serviceId);
        var api = new KerberosAccountsApi(accounts);

        async Task<IResult> Handle(HttpContext context, string method, string[] rest)
        {
            var caller = callerOf(context);
            var decision = caller.Authorize(ServerRole.Admin);
            if (!decision.Allowed)
            {
                audit.Record(new AuditEvent("person", caller.Actor.Id, "kerberos.account." + method.ToLowerInvariant(), AuditEvent.Refused, ViaKind: caller.Actor.ViaKind, ViaId: caller.Actor.ViaId,
                    TargetKind: KerberosAccounts.TargetKind, TargetId: rest.FirstOrDefault(), Detail: System.Text.Json.JsonSerializer.Serialize(new { status = 403, reason = decision.Reason ?? "the role is not enough" })));
                return Results.Json(new JsonObject { ["error"] = "This needs the admin role." }, statusCode: 403);
            }
            string? body = null;
            if (method == "PUT")
            {
                using var reader = new StreamReader(context.Request.Body);
                var buffer = new char[KerberosAccountsApi.MaxBodyChars + 1];
                var read = await reader.ReadBlockAsync(buffer, context.RequestAborted);
                body = new string(buffer, 0, read);
            }
            KerberosApiResult answer;
            try
            {
                answer = await api.HandleAsync(method, rest, body, new KerberosActor("person", caller.Actor.Id), e => audit.Record(Entry(e, caller.Actor)), context.RequestAborted);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not KerberosException)
            {
                return Results.Json(new JsonObject { ["error"] = $"This runner cannot use its secret store: {ex.Message}" }, statusCode: 503);
            }
            return Results.Json(answer.Body, statusCode: answer.Status);
        }

        app.MapGet(root, (Delegate)((HttpContext context) => Handle(context, "GET", [])));
        app.MapGet(root + "/{name}", (string name, HttpContext context) => Handle(context, "GET", [name]));
        app.MapPut(root + "/{name}", (string name, HttpContext context) => Handle(context, "PUT", [name]));
        app.MapDelete(root + "/{name}", (string name, HttpContext context) => Handle(context, "DELETE", [name]));
        app.MapPost(root + "/{name}/check", (string name, HttpContext context) => Handle(context, "POST", [name, "check"]));
    }

    // the group's store is opened when a call needs it, as the secrets call opens it
    private sealed class Lazy(Func<ISecretStore> open) : ISecretStore
    {
        public Task SetAsync(SecretName name, SecretValue value, CancellationToken ct = default) => open().SetAsync(name, value, ct);
        public Task DeleteAsync(SecretName name, CancellationToken ct = default) => open().DeleteAsync(name, ct);
        public IAsyncEnumerable<SecretName> ListAsync(string prefix, CancellationToken ct = default) => open().ListAsync(prefix, ct);
    }

    private sealed class LazyReader(Func<ISecretProvider> open) : ISecretProvider
    {
        public string Name => open().Name;
        public bool CanHandle(SecretRef reference) => open().CanHandle(reference);
        public ValueTask<SecretValue?> TryResolveAsync(SecretRef reference, CancellationToken ct = default) => open().TryResolveAsync(reference, ct);
    }
}
