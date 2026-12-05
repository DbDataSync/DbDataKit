using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server;

/// <summary>
/// The console's operations, area by area: what a person does on the console's screens and an agent may do as that person. Each area's controller calls its operations through the
/// <see cref="OperationPipeline"/>, and the console's golden list of tools (<c>golden/mcp-tools.txt</c> in its tests) lists every one, writes included.
/// </summary>
public static class ConsoleOperations
{
    /// <summary>Every operation of the console, in the order of the golden list: users and invitations first, then the servers and their join tokens, then the knowledge projects' checks, then the releases, then the connections of outside systems, then delivery (channels, the outbox, alerts and subscriptions), then where an agent's step that waits for its person stands.</summary>
    public static IReadOnlyList<Operation> All(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return [.. services.GetRequiredService<UserOperations>().All, .. services.GetRequiredService<ServerAreaOperations>().All, .. services.GetRequiredService<KnowledgeOperations>().All, .. services.GetRequiredService<ReleaseOperations>().All, .. services.GetRequiredService<ConnectionOperations>().All, .. services.GetRequiredService<DeliveryOperations>().All, services.GetRequiredService<ConsoleMcp>().Status];
    }
}
