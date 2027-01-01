using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Runner.Api;

/// <summary>The id of a runner group: one for every instance of the group, and another for every group, whatever the groups are named.</summary>
public static class RunnerIdentity
{
    /// <summary>The group's instance id (<c>runner-&lt;guid&gt;</c>), made the first time it is asked for and kept in the group's state.</summary>
    public static string InstanceId(StateDatabase state) => GroupIdentity.InstanceId(new GroupSettings(state), SuiteKinds.Runner);
}
