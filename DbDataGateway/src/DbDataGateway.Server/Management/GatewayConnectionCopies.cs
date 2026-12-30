using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Delivery;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The console's connections handed to this Gateway, which its own alerts are sent through: <c>GET /api/v1/connection-copies</c> (viewer), <c>PUT</c> and <c>DELETE .../&lt;name&gt;</c>
/// (admin). A copy is the definition with its secret references, never a value, kept in the group's state, and is checked as a Runner's is. <c>GET</c> says for each copy whether each reference
/// resolves here and whether the outbound list lets the Gateway send through it.
/// Design: docs/channel-bindings.md#the-runner-what-it-keeps-and-how-the-console-hands-it-a-connection
/// </summary>
/// <param name="copies">The group's copies.</param>
/// <param name="secrets">What an alert channel of this Gateway resolves its references with.</param>
/// <param name="allows">Whether the Gateway's outbound list lets it connect to a destination.</param>
public sealed class GatewayConnectionCopies(ConnectionCopies copies, ISecretResolver secrets, Func<DbDataKit.Outbound.OutboundDestination, bool> allows, IAuditLog? audit = null, TimeProvider? time = null)
{
    private const string Route = GatewayManagement.Prefix + "/connection-copies";

    public const string PutVerb = "gateway.connection.put";
    public const string DeleteVerb = "gateway.connection.delete";

    /// <summary>The group's copies in its state.</summary>
    public static ConnectionCopies In(StateDatabase state) => new(state, State.ServingModule.Name);

    /// <summary>The vault connections among the copies, which <c>vault:</c> references of an alert channel read after the files in <c>vaults/</c>.</summary>
    public static DbDataKit.Secrets.Vault.IVaultConnections Vaults(ConnectionCopies copies) => new DbDataKit.Secrets.Vault.VaultConnectionLookup(name =>
        copies.Get(name) is { } copy ? new DbDataKit.Secrets.Vault.VaultConnectionText(copy.Definition, $"the copy of the connection '{name}' (sent by {copy.SentBy})") : null);

    public static bool Handles(string route) => route == Route || route.StartsWith(Route + "/", StringComparison.Ordinal);

    public async Task<ManagementResult> HandleAsync(string method, string route, string? body, ManagementCaller caller, CancellationToken cancellationToken)
    {
        if (route == Route)
        {
            if (method != "GET") return ManagementResult.Problem(404, "There is no such call.");
            if (!caller.Holds(ServerRole.Viewer)) return ManagementResult.Problem(403, "This needs the viewer role.");
            var items = new JsonArray();
            foreach (var copy in copies.List()) items.Add(await ViewAsync(copy, cancellationToken));
            return ManagementResult.Ok(new JsonObject { ["copies"] = items });
        }

        var name = Uri.UnescapeDataString(route[(Route.Length + 1)..]);
        if (method is not ("PUT" or "DELETE")) return ManagementResult.Problem(404, "There is no such call.");
        var verb = method == "PUT" ? PutVerb : DeleteVerb;
        if (!caller.Holds(ServerRole.Admin))
        {
            Record(caller, verb, name, "refused (403)");
            return ManagementResult.Problem(403, "This needs the admin role.");
        }

        if (method == "DELETE")
        {
            if (!copies.Delete(name)) return ManagementResult.Problem(404, $"This Gateway keeps no copy of a connection '{name}'.");
            Record(caller, verb, name, "removed");
            return ManagementResult.Ok(new JsonObject { ["name"] = name, ["removed"] = true });
        }

        string? definition;
        try { definition = JsonNode.Parse(body ?? "") is JsonObject sent && sent["definition"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null; }
        catch (JsonException)
        {
            // recovery: a body that is not JSON names no definition, which the check below says
            definition = null;
        }
        var check = ConnectionCopyRules.Check(name, definition, "this Gateway");
        if (!check.Ok)
        {
            Record(caller, verb, name, $"refused ({check.Status})");
            return new ManagementResult(check.Status, new JsonObject { ["error"] = check.Error, ["diagnostics"] = new JsonArray([.. check.Diagnostics.Select(d => (JsonNode)d)]) });
        }

        var kept = copies.Put(name, check.Definition!.KindName, definition!, caller.Author.Name);
        Record(caller, verb, name, $"version {kept.Version}");
        return ManagementResult.Ok(await ViewAsync(kept, cancellationToken));
    }

    private void Record(ManagementCaller caller, string verb, string name, string outcome) =>
        audit?.Append(caller.Audit(verb, name, outcome, (time ?? TimeProvider.System).GetUtcNow()));

    private async Task<JsonObject> ViewAsync(ConnectionCopy copy, CancellationToken ct)
    {
        var checks = new JsonArray();
        string? refused = null;
        var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(copy.Definition, $"the copy of the connection '{copy.Name}'");
        if (load is { Ok: true, Definition: { } definition })
        {
            foreach (var (path, reference) in ConnectionSecretReferences.Of(definition))
            {
                string? problem = null;
                try
                {
                    using var value = await secrets.ResolveAsync(SecretRef.Parse(reference), ct);
                }
                catch (SecretNotFoundException ex)
                {
                    // recovery: the answer says which reference does not resolve here, and why
                    problem = ex.Detail ?? $"This Gateway holds no secret for '{reference}'.";
                }
                catch (Exception ex) when (ex is ArgumentException or FormatException)
                {
                    // recovery: the answer names the reference that does not parse
                    problem = $"'{reference}' is not a secret reference this Gateway can parse.";
                }
                checks.Add(new JsonObject { ["path"] = path, ["reference"] = reference, ["resolves"] = problem is null, ["problem"] = problem });
            }

            if (await DeliveryDestinations.OfAsync(definition, secrets, ct) is { } destination && !allows(destination))
                refused = $"The outbound list of this Gateway does not allow {destination}. Add it on the Gateway's Settings page.";
        }

        return new JsonObject
        {
            ["name"] = copy.Name, ["version"] = copy.Version, ["kind"] = copy.Kind, ["sent_by"] = copy.SentBy, ["sent_at"] = copy.SentAt, ["definition"] = copy.Definition,
            ["problem"] = load.Ok ? null : "The copy does not load: send it again from the console.", ["shadowed_by_file"] = false, ["secrets"] = checks, ["used_by"] = new JsonArray(),
            ["refused"] = refused,
        };
    }
}
