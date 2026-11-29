namespace DbDataGateway.Server.Configuration;

/// <summary>
/// Puts a file written beside its target in the target's place, while the running gateway may be reading the target.
/// <para>
/// <see cref="File.Move(string, string, bool)"/> with <c>overwrite</c> is <c>MoveFileEx</c> with <c>MOVEFILE_REPLACE_EXISTING</c> on Windows, which
/// deletes the target first. A file that is open is only marked for deletion until its last handle closes, so the rename that follows finds the
/// name still taken and fails with <see cref="UnauthorizedAccessException"/>, whatever share flags the reader used. The gateway reads its own
/// configuration while it runs (the folder's watcher reloads it a moment after any change, a management call reads <c>server.yaml</c>), so a write
/// that lands while one of those reads is open failed: the install of the PDF export component ended <c>failed</c> when its write of
/// <c>views.export</c> met the reload that pairing had started. A reader holds the file for a moment, so the replace is tried again for a few
/// seconds; on Linux the first attempt succeeds.
/// </para>
/// </summary>
public static class ConfigFileReplace
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(5);

    /// <summary>Moves <paramref name="temporary"/> over <paramref name="path"/>; an error that outlasts the budget is thrown as it came.</summary>
    public static void Replace(string temporary, string path)
    {
        var deadline = DateTime.UtcNow + Budget;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(temporary, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException && DateTime.UtcNow < deadline && File.Exists(temporary))
            {
                // a reader of a small file is done within microseconds: spin a little before sleeping, so a burst of writes stays quick
                if (attempt < 20) Thread.SpinWait(50);
                else Thread.Sleep(1);
            }
        }
    }
}
