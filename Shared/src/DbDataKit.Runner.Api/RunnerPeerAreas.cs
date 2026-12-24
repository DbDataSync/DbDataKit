namespace DbDataKit.Runner.Api;

/// <summary>
/// The areas of a Runner's management API that trusted suite peers other than the console call, as the trust policy's rules name them in <c>areas</c>:
/// <see cref="Runs"/>, where a linked Gateway group asks the Runner group to run a task.
/// Design: docs/suite-trust.md#a-runner-group-and-a-gateway-group
/// </summary>
public static class RunnerPeerAreas
{
    public const string Runs = "runs";
}
