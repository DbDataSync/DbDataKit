using DbDataKit.Config.Git;

namespace DbDataKit.Recovery;

/// <summary>A server's local copy of its configuration folder in the console's configuration repository, as its recovery report names it.</summary>
public static class RecoveryConfigCopy
{
    /// <summary>
    /// The copy as one item of the report: its folders, and the central commit it holds (null before the console first sent one). A manifest that does
    /// not read is named in the note, with the commit unknown.
    /// </summary>
    public static RecoveryConfig Of(LocalConfigCopy copy, string name, IReadOnlyList<string> paths, string? note = null)
    {
        try
        {
            var held = copy.Held();
            return new RecoveryConfig(RecoveryConfigKinds.ConfigCopy, name, paths, held?.Commit,
                held is null ? Join(note, "The console has not sent it yet.") : note);
        }
        catch (ConfigCopyException e)
        {
            return new RecoveryConfig(RecoveryConfigKinds.ConfigCopy, name, paths, null, Join(note, e.Message));
        }
    }

    private static string Join(string? note, string more) => note is null ? more : $"{note} {more}";
}
