using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The group's key over the management API, the calls the Runner has too (<see cref="GroupKeyApi"/>):
/// <list type="bullet">
/// <item><c>GET /api/v1/group/key</c> (viewer): <c>{"secret", "held", "group_has_key"}</c>, never the key.</item>
/// <item><c>POST /api/v1/group/key/send</c> (admin): <c>{"secret", "key"}</c>, for the console to take in place of a copy that is lost or does not open the group's state
/// (<c>dbdatakit-console group-key take</c>); 409 when this instance does not hold a key that opens the group's check value. Audited, never the key.</item>
/// </list>
/// Design: docs/configuration.md#the-group-keys
/// </summary>
public sealed class GatewayGroupKeyManagement(Func<GroupKey> key, IAuditLog? audit = null, TimeProvider? time = null)
{
    public const string Route = GatewayManagement.Prefix + "/group/key";
    public const string SendRoute = Route + "/send";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public static bool Handles(string route) => route is Route or SendRoute;

    public ManagementResult Handle(string method, string route, ManagementCaller caller)
    {
        var group = key();
        switch ((method, route))
        {
            case ("GET", Route):
                return caller.Holds(ServerRole.Viewer)
                    ? ManagementResult.Ok(new JsonObject { ["secret"] = group.Secret, ["held"] = group.Held, ["group_has_key"] = group.GroupHasKey })
                    : ManagementResult.Problem(403, "This needs the viewer role.");
            case ("POST", SendRoute):
                if (!caller.Holds(ServerRole.Admin))
                {
                    audit?.Append(caller.Audit("group key send", group.Secret, "refused: the role is not enough", _time.GetUtcNow()));
                    return ManagementResult.Problem(403, "This needs the admin role.");
                }
                var (status, body) = GroupKeyApi.Send(group, (outcome, _) => audit?.Append(caller.Audit("group key send", group.Secret, outcome == "ok" ? "sent to the console" : "refused: this instance does not hold the group's key", _time.GetUtcNow())));
                return new ManagementResult(status, body);
            default:
                return ManagementResult.Problem(405, "This call is not available with that method.");
        }
    }
}
