namespace DbDataKit.Server;   // the parent namespace of both console test projects, which compile this one file

/// <summary>
/// Deletes a test's temporary folder. The console keeps its configuration files in a git repository in its directory, and git writes its object files
/// read-only, which <see cref="Directory.Delete(string, bool)"/> refuses on Windows (<see cref="UnauthorizedAccessException"/>); the attribute is cleared first.
/// A folder still held (a file open on Windows) is left for the system's temp cleanup, and the reason is written to the test's error output.
/// The state databases of the folder and of the folders under it (<see cref="DbDataKit.Testing.State.TestFolderStates"/>) are dropped with it.
/// </summary>
internal static class TestFolders
{
    public static void Delete(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return;
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                if (File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"The test folder {path} was not removed: {ex}");
        }
        finally
        {
            DbDataKit.Testing.State.TestFolderStates.Release(path);
        }
    }
}
