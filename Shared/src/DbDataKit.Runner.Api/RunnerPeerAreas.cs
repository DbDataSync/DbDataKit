using DbDataKit.RunRequests;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Http;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The areas of a Runner's management API that trusted suite peers other than the console call, as the trust policy's rules name them in <c>areas</c>:
/// <see cref="Runs"/>, where a linked Gateway group asks the Runner group to run a task and reads how its request is going (<see cref="RunnerRunRequestApi"/>).
/// Design: docs/suite-trust.md#a-runner-group-and-a-gateway-group
/// </summary>
public static class RunnerPeerAreas
{
    public const string Runs = "runs";

    /// <summary>The area of a request under <paramref name="prefix"/> that peers may call, with the role the call has there; null for a path only the console calls.</summary>
    public static Func<HttpContext, PeerArea?> Of(string prefix)
    {
        var requests = RunRequestProtocol.Route(prefix);
        return context =>
        {
            var path = context.Request.Path.Value ?? "";
            var method = context.Request.Method;
            return (method == HttpMethods.Post && path == requests) || (method == HttpMethods.Get && path.StartsWith(requests + "/", StringComparison.Ordinal) && path.IndexOf('/', requests.Length + 1) < 0)
                ? new PeerArea(Runs, ServerRole.Operator)
                : null;
        };
    }
}
