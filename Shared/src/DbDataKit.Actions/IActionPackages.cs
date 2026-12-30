namespace DbDataKit.Actions;

/// <summary>
/// The packages a C# action's body names (<c>#r "nuget: Id, Version"</c>), pinned the way a Sync script's are. The host that has the compiler gives it, so a server that only checks published actions needs none.
/// </summary>
public interface IActionPackages
{
    /// <summary>Whether <paramref name="code"/> names a package; <c>Problem</c> says what is wrong with a directive. Nothing is downloaded.</summary>
    (bool NamesPackages, string? Problem) Read(string code);

    /// <summary>
    /// The text of the lock file a version of the body is published with: each package resolved and compared with the pins of the file at <paramref name="lockFile"/> (named <paramref name="lockName"/> in a
    /// message) when the draft has one. <c>Lock</c> is null when the body names no package; <c>Problem</c> says why they could not be pinned.
    /// </summary>
    (string? Lock, string? Problem) Pin(string code, string lockFile, string lockName);
}
