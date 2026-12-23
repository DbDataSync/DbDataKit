using DbDataKit.Authoring;
using DbDataKit.State;

namespace DbDataKit.Authoring.Server;

/// <summary>The kinds this build of the Workspace engine knows (plan 33 SC20): each row adds its kind here and its name to <see cref="WorkspaceModule.ProjectKinds"/>; a test keeps the two lists equal.</summary>
public static class StandardProjectKinds
{
    /// <summary>The kinds, with Build's engine when the host has one (<paramref name="build"/>); without it the <c>build</c> kind answers that this server cannot work on a Build project. <paramref name="buildTimeLimit"/> is how long one call of the engine may run (null: <see cref="BuildProjectKind.DefaultTimeLimit"/>). <paramref name="syncKind"/> stands in for the Sync kind (a test of what the console does with a package), else it is <see cref="SyncProjectKind"/> made with <paramref name="sync"/>.</summary>
    public static ProjectKinds Create(IBuildEngine? build = null, SyncPackageSettings? sync = null, IntegrationBuildSettings? integration = null, TimeSpan? buildTimeLimit = null, IProjectKind? syncKind = null) => new([new AppProjectKind(), new BuildProjectKind(build, buildTimeLimit), new StoreProjectKind(), syncKind ?? new SyncProjectKind(sync), new IntegrationProjectKind(integration ?? new IntegrationBuildSettings([], Path.Combine(Path.GetTempPath(), "dbdatakit-integration-cache")))]);
}
