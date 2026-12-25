using System.Diagnostics;

namespace DbDataKit.Host;

/// <summary>
/// The lock of one service's container, the file <c>&lt;folders&gt;/&lt;service&gt;.lock</c> beside the service's host folder (outside every
/// container). A command that stops a service on purpose holds it until the service runs again: <c>dbdatakit key rotate</c> while it writes the
/// service's key ring again, and the <c>state</c> commands while they change its login's password. The host service's watch holds it while it looks
/// at the service, starts it or gives its login a password, and leaves the service alone while another process holds it. So the watch never starts a
/// service that a command stopped, and two processes never change one service's login and its store at the same time. The lock ends with the
/// process that holds it, and the file stays.
/// Design: docs/host-service.md#commands-that-stop-a-service
/// </summary>
public static class ServiceLock
{
    /// <summary>How long a command waits for the watch to finish with a service, and the host's start for a command to finish with it.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(2);

    /// <summary>The lock file of the service <paramref name="service"/> (<c>runner</c>) in <paramref name="folders"/>.</summary>
    public static string PathOf(string folders, string service) => Path.Combine(folders, service + DbDataKit.Hosting.Startup.HostFolderNames.ServiceLockExtension);

    /// <summary>Takes the lock, or returns null at once when another process, or another holder in this one, has it.</summary>
    public static IDisposable? TryTake(string folders, string service)
    {
        Directory.CreateDirectory(folders);
        try
        {
            // FileShare.None takes an exclusive flock on Linux; a second open of the file, in this process or another, cannot take it
            var stream = new FileStream(PathOf(folders, service), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(stream.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return stream;
        }
        catch (IOException e) when (e is not FileNotFoundException and not DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Takes the lock, waiting up to <paramref name="wait"/> while another holder has it; null when it is still held then.</summary>
    public static async Task<IDisposable?> TakeAsync(string folders, string service, TimeSpan wait, CancellationToken cancel)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            if (TryTake(folders, service) is { } held) return held;
            if (waited.Elapsed >= wait) return null;
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancel);
        }
    }
}
