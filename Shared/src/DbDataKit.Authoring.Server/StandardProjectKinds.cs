using DbDataKit.Authoring;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// The kinds this build of the Workspace engine knows (plan 33 SC20), in the order a screen offers them: this list is the one place a kind is registered; the state keeps any kind's name, and the calls, the command line's usage
/// and the screens read the kinds from here. Design: DbDataWorkspace/README.md#adding-a-kind-of-project
/// </summary>
public static class StandardProjectKinds
{
    /// <summary>The kinds, with Build's engine when the host has one (<paramref name="build"/>); without it the <c>build</c> kind answers that this server cannot work on a Build project. <paramref name="buildTimeLimit"/> is how long one call of the engine may run (null: <see cref="BuildProjectKind.DefaultTimeLimit"/>). <paramref name="syncKind"/> stands in for the Sync kind (a test of what the console does with a package), else it is <see cref="SyncProjectKind"/> made with <paramref name="sync"/>. <paramref name="more"/> are kinds a test adds after these. <paramref name="actionLog"/> takes the failures of resolving an action's packages.</summary>
    public static ProjectKinds Create(IBuildEngine? build = null, SyncPackageSettings? sync = null, IntegrationBuildSettings? integration = null, TimeSpan? buildTimeLimit = null, IProjectKind? syncKind = null, IEnumerable<IProjectKind>? more = null, ILogger? actionLog = null) =>
        new([new AppProjectKind(), new BuildProjectKind(build, buildTimeLimit), new StoreProjectKind(), syncKind ?? new SyncProjectKind(sync), new IntegrationProjectKind(integration ?? new IntegrationBuildSettings([], Path.Combine(Path.GetTempPath(), "dbdatakit-integration-cache"))), new DbDataKit.Actions.ActionProject(new ActionPackages(sync?.NuGetSource, sync?.NuGetHandler, actionLog)), new AgentProjectKind(), .. more ?? []]);

    /// <summary>The names of the kinds <see cref="Create"/> registers, in its order (what the command line's usage offers).</summary>
    public static IReadOnlyList<string> Names { get; } = Create().Names;
}
