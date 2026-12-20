using DbDataKit.Kerberos;
using DbDataKit.Secrets;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The Gateway's Kerberos accounts on its management API (<see cref="KerberosAccountsApi"/>): <c>GET /api/v1/kerberos/accounts[/{name}]</c>,
/// <c>PUT</c> and <c>DELETE /api/v1/kerberos/accounts/{name}</c>, <c>POST /api/v1/kerberos/accounts/{name}/check</c>, for an administrator. The
/// keytab is kept in the store the Gateway's secrets are in (the group's, when the group shares one), and each call and each read of a keytab is a
/// line of the management audit with the account as its target.
/// </summary>
public sealed class GatewayKerberosAccounts(KerberosAccounts accounts, IAuditLog audit, TimeProvider? clock = null)
{
    /// <summary>The service name in the account's secrets: <c>dbdatakit:gateway:kerberos:&lt;name&gt;:...</c>.</summary>
    public const string Service = "gateway";

    private readonly KerberosAccountsApi _api = new(accounts);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The accounts over the Gateway's secret store.</summary>
    public static GatewayKerberosAccounts Over<TStore>(TStore store, IAuditLog audit) where TStore : ISecretStore, ISecretProvider =>
        new(new KerberosAccounts(Service, store, store), audit);

    /// <summary>
    /// Where this Gateway's process signs in from when a data source names one of its accounts (<see cref="KerberosProcessAccount"/>): each read of a
    /// keytab is a line of the management audit, by the Gateway itself.
    /// </summary>
    public KerberosProcessAccount.Source ProcessSource() => new(accounts, KerberosActor.System(Service),
        e => audit.Append(new AuditEntry(_clock.GetUtcNow(), "local", "the gateway", "system:" + Service, Service, false, e.Verb, e.Account, e.Outcome, "", e.Detail)));

    public static bool Handles(string route) =>
        route == GatewayManagement.Prefix + "/" + KerberosAccountsApi.Path || route.StartsWith(GatewayManagement.Prefix + "/" + KerberosAccountsApi.Path + "/", StringComparison.Ordinal);

    public async Task<ManagementResult> HandleAsync(string method, string route, string? body, ManagementCaller caller, CancellationToken ct)
    {
        var rest = route.Length > (GatewayManagement.Prefix + "/" + KerberosAccountsApi.Path).Length
            ? route[(GatewayManagement.Prefix + "/" + KerberosAccountsApi.Path + "/").Length..].Split('/').Select(Uri.UnescapeDataString).ToArray()
            : [];
        if (!caller.Holds(ServerRole.Admin))
        {
            audit.Append(caller.Audit("kerberos.account." + method.ToLowerInvariant(), rest.FirstOrDefault(), "refused", _clock.GetUtcNow()));
            return ManagementResult.Problem(403, "This call needs the admin role.");
        }
        var person = caller.Audit("", null, "", _clock.GetUtcNow());
        var answer = await _api.HandleAsync(method, rest, body, new KerberosActor("person", person.UserId), e =>
            audit.Append(caller.Audit(e.Verb, e.Account, e.Outcome, _clock.GetUtcNow()) with { Detail = e.Detail }), ct);
        return new ManagementResult(answer.Status, answer.Body);
    }
}
