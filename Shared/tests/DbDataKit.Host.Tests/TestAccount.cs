namespace DbDataKit.Host.Tests;

/// <summary>
/// The account a test's service runs as: the test's own account, so the test can make and check the host folders it gives the services; when the
/// test runs as root, an account of its own number, since the host never runs a service as root.
/// </summary>
internal static class TestAccount
{
    /// <summary>The account as an image's <c>USER</c> names it, <c>uid:gid</c>; <paramref name="folder"/> is a folder the test made, whose group is the test's.</summary>
    public static string User(string folder)
    {
        var uid = HostFolders.OwnUid();
        if (uid == 0) return "10199:10199";
        return $"{uid}:{HostFolders.Stat(folder).Gid}";
    }
}
