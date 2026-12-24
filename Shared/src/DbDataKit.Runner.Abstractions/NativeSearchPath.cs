namespace DbDataKit.Runner;

/// <summary>
/// The variable the system's loader reads, when a process starts, for the folders where it looks for a native library's own dependencies before the system's: <c>LD_LIBRARY_PATH</c> on Linux,
/// <c>DYLD_LIBRARY_PATH</c> on macOS, <c>PATH</c> on Windows. A task's process gets the folder of its package's assemblies first in it, so a native library the package carries finds a library of the package
/// that it needs (a system library the Runner's image lacks) by its plain name. Design: docs/integrations.md#archives-that-are-not-nuget-packages
/// </summary>
public static class NativeSearchPath
{
    /// <summary>The variable's name for a platform (a runtime identifier such as <c>linux-x64</c>).</summary>
    public static string Variable(string platform) =>
        platform.StartsWith("win", StringComparison.Ordinal) ? "PATH" : platform.StartsWith("osx", StringComparison.Ordinal) ? "DYLD_LIBRARY_PATH" : "LD_LIBRARY_PATH";

    /// <summary>Puts <paramref name="folder"/> first in the variable of <paramref name="platform"/> in <paramref name="environment"/>, keeping what the variable held after it.</summary>
    public static void Prepend(IDictionary<string, string> environment, string folder, string platform)
    {
        var windows = platform.StartsWith("win", StringComparison.Ordinal);
        var name = Variable(platform);
        // Windows names its variables without regard to case: an inherited "Path" is the same variable
        var existing = windows ? environment.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) : environment.ContainsKey(name) ? name : null;
        var current = existing is null ? null : environment[existing];
        if (existing is not null && existing != name) environment.Remove(existing);
        environment[name] = string.IsNullOrEmpty(current) ? folder : folder + (windows ? ';' : ':') + current;
    }
}
