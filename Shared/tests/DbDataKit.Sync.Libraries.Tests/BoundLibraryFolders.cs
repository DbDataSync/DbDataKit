namespace DbDataKit.Sync.Libraries.Tests;

/// <summary>
/// Folders for the tests that load a library through <see cref="LibraryRegistry"/>. Loading binds the library's assemblies into the process's
/// default load context, and the first folder bound for an assembly name is the one every later load in the process reads (<c>DefaultContextBinder</c>),
/// so a test that deleted its folder when it ended would leave a binding to files that are gone for whichever test loads the assembly next.
/// These folders are deleted when the process ends instead.
/// </summary>
internal static class BoundLibraryFolders
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), $"dbdatakit-sync-libraries-tests-{Guid.NewGuid():N}");

    static BoundLibraryFolders() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        // Windows keeps a loaded assembly's file open, so what cannot be deleted is left to the temporary folder's own cleanup.
        try { Directory.Delete(Root, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    };

    /// <summary>A new empty folder that lives until the process ends.</summary>
    public static string Create(string name)
    {
        var folder = Path.Combine(Root, $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        return folder;
    }
}
