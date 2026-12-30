using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host;

/// <summary>
/// A machine that is to join a console on another machine and has not yet (<see cref="HostFolderNames.JoinPendingFile"/> in the host's folders): the
/// host runs no service of the settings, so no console starts on a machine that joins one elsewhere. <c>dbdatakit join</c> removes the mark once the
/// machine joined, and the host then reads its settings again and starts the services they name.
/// Design: docs/host-service.md#installing-a-machine-that-joins-a-console
/// </summary>
public static class HostJoinPending
{
    /// <summary>The mark's path in the host's folders <paramref name="folders"/>.</summary>
    public static string PathIn(string folders) => Path.Combine(folders, HostFolderNames.JoinPendingFile);

    /// <summary>Whether the machine of <paramref name="settings"/> has a join to make.</summary>
    public static bool IsPending(HostSettings settings) => File.Exists(PathIn(settings.Folders));

    /// <summary>The settings the host serves: those of the file, with no service while the machine has a join to make.</summary>
    public static HostSettings Apply(HostSettings settings) => IsPending(settings) ? settings with { Services = [] } : settings;

    /// <summary>Removes the mark, once the machine joined.</summary>
    public static void Clear(string folders) => File.Delete(PathIn(folders));
}
