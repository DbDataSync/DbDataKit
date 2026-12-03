using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Server;

namespace DbDataKit.Server.Tests;

/// <summary>The input of the demo operation <c>thing show</c>: the words a scripted model passes, as a command's arguments were.</summary>
public sealed record ThingShowInput([property: Description("The thing's name, first.")] IReadOnlyList<string> Args);

/// <summary>What <c>thing show</c> gives.</summary>
public sealed record ThingShowOutput(string Name, string Text);

/// <summary>
/// The console's operations, as a running console offers them to its agents, with one more that any caller may run, <c>thing show</c>, so a conversation with a scripted model has a tool that
/// reads and needs no role (an evaluation's run holds none).
/// </summary>
public sealed class DemoAgentOperations(IServiceProvider services) : IAgentOperations
{
    private readonly ConsoleAgentOperations _console = new(services);

    public static Operation ThingShow { get; } = new Operation<ThingShowInput, ThingShowOutput>("thing", "show", "Show a thing", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(new ThingShowOutput(input.Args.FirstOrDefault() ?? "", "a widget")))
    { Needs = [] };

    public async Task<IReadOnlyList<Operation>> OfferedAsync(CancellationToken cancellation) => [ThingShow, .. await _console.OfferedAsync(cancellation)];

    public IReadOnlyList<Operation> Known() => [ThingShow, .. _console.Known()];

    public OperationCaller CallerOn(Operation operation, OperationCaller caller) => _console.CallerOn(operation, caller);

    public OperationPipeline Pipeline(Func<Operation, OperationCaller, Prompting> prompting) => _console.Pipeline(prompting);
}
