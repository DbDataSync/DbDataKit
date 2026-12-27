using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.Tls;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The group's host bindings through the management API: <c>GET /api/v1/host-bindings</c> answers the bindings (a viewer's or a publisher's), each with why it is not served when it is not, the names of the host-name list a binding may use,
/// and whether the caller may change them; <c>PUT</c> replaces them (an administrator's). A
/// save is refused, naming the binding, when a name is bound twice, is not on the host-name list and no wildcard of it covers it, or names an instance that is not published; a refused save changes nothing.
/// Design: docs/apps.md#host-bindings
/// </summary>
public sealed class GatewayHostBindingsManagement(GatewayHostBindings bindings, Func<HostNameList> names, Func<string, string?> instanceProblem, IAuditLog audit, TimeProvider? clock = null, Action<IReadOnlyCollection<string>>? changed = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public ManagementResult Handle(string method, string? body, ManagementCaller caller)
    {
        switch (method)
        {
            case "GET":
                return ManagementResult.Ok(Describe(bindings.Current(), caller));
            case "PUT":
            {
                JsonNode? json;
                try { json = string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body); }
                // recovery: a body that is not JSON is the caller's to fix, and the answer says why
                catch (JsonException ex) { return ManagementResult.Problem(400, $"The body is not JSON: {ex.Message}"); }
                var (list, problems) = HostBindings.Parse(json);
                if (list is not null) problems = HostBindings.Check(list, names().Covers, instanceProblem, HostNames.WhereEdited);
                if (list is null || problems.Count > 0)
                {
                    audit.Append(caller.Audit("host-bindings set", null, "refused", _clock.GetUtcNow()));
                    return ManagementResult.Problem(400, string.Join(" ", problems));
                }
                var before = bindings.Current();
                bindings.Save(list, caller.Author);
                audit.Append(caller.Audit("host-bindings set", string.Join(",", list.Bindings.Select(b => $"{b.Name}={b.Instance}")), "saved", _clock.GetUtcNow()));
                // the instances whose names changed: their sign-in return addresses follow
                var touched = before.Bindings.Concat(list.Bindings).Except(before.Bindings.Intersect(list.Bindings)).Select(b => b.Instance).ToHashSet(StringComparer.Ordinal);
                if (touched.Count > 0) changed?.Invoke(touched);
                return ManagementResult.Ok(Describe(list, caller));
            }
            default:
                return ManagementResult.Problem(405, "The host bindings are read with GET and replaced with PUT.");
        }
    }

    private JsonObject Describe(HostBindingList list, ManagementCaller caller)
    {
        var current = names();
        var answer = new JsonObject
        {
            ["bindings"] = new JsonArray([.. list.Bindings.Select(b => (JsonNode)new JsonObject
            {
                ["name"] = b.Name, ["instance"] = b.Instance,
                ["problem"] = current.Covers(b.Name) ? null : $"{b.Name} is not on the host-name list, so it is not served; add it to {HostNames.WhereEdited}, or remove the binding.",
            })]),
        };
        answer["names"] = new JsonArray([.. current.Names.Select(n => (JsonNode)n.Name)]);
        answer["can_edit"] = caller.Holds(ServerRole.Admin);
        if (bindings.LastProblem is { } problem) answer["fileProblem"] = problem;
        return answer;
    }

    /// <summary>
    /// Why <paramref name="text"/> is not a <c>gateway/host-bindings.yaml</c> the Gateway can run from, naming the file; null when it is. With the host-name list of the same folder (<paramref name="hostNamesText"/>), a name the list does
    /// not cover is a problem too. Whether each instance is published is the save's to check: a folder is checked without the group's state.
    /// </summary>
    public static string? CheckFile(string text, string? hostNamesText)
    {
        var (list, problem) = HostBindings.ParseFile(text, HostBindings.FileName);
        if (list is null) return problem;
        if (hostNamesText is null) return list.Bindings.Count == 0 ? null : $"{HostBindings.FileName}: the folder has no {HostNames.FileName}, so no bound name is on the host-name list.";
        if (HostNames.ParseFile(hostNamesText, HostNames.FileName).List is not { } namesList) return null;
        var uncovered = HostBindings.Check(list, namesList.Covers, _ => null, HostNames.FileName);
        return uncovered.Count == 0 ? null : $"{HostBindings.FileName}: {string.Join(" ", uncovered)}";
    }
}
