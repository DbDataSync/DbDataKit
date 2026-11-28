namespace DbDataWorkspace.Tests;

/// <summary>
/// Every class that builds a server is in one collection, so they run one at a time and their servers, builds and child processes do not compete for the machine.
/// No test here relies on it for correctness: a server reads the variables that make it announce to a console from its settings (<see cref="DbDataWorkspace.Server.WorkspaceSettings.Variables"/>), never from the process's environment.
/// </summary>
[CollectionDefinition(Name)]
public sealed class ServerCollection
{
    public const string Name = "workspace servers";
}
