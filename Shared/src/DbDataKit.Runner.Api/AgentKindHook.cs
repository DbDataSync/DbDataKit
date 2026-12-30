using DbDataKit.State;
using DbDataKit.State.Api;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The runner's rules for the agents and skills a package depends on (the kinds <c>agent</c> and <c>skill</c>): the channel must be one the host serves, the runner's own <c>require_signatures</c> requires their signatures as it does a
/// package's, and a publisher uploads and publishes and does not browse. They have no tasks, so nothing is projected or migrated when a version is served.
/// Design: docs/agent-tools.md#unattended-agents-on-a-runner
/// </summary>
internal sealed class AgentKindHook(RunnerPublishing publishing, string kind) : IDefinitionKindHook
{
    public string Kind => kind;

    public bool PublisherMayRead => false;

    public bool? SignaturesRequired => publishing.RequireSignatures;

    public string? UnsignedRefusal(string name, SignatureVerdict verdict) => RunnerPublishing.UnsignedMessage(name, verdict, kind);

    public void CheckChannel(string channel)
    {
        try { publishing.RequireChannelServed(channel); }
        catch (RunnerPublishException ex) { throw new DefinitionsRefusalException(ex.Status, ex.Message, ex); }
    }
}
