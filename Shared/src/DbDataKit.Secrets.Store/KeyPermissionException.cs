namespace DbDataKit.Secrets.Store;

/// <summary>A key file or the directory it is in can be read by someone it should not be (the way ssh refuses a private key): the server must not start on it.</summary>
public sealed class KeyPermissionException(string path, string problem, string fix)
    : Exception($"The secret key {(Directory.Exists(path) ? "directory" : "file")} '{path}' {problem}. {fix}")
{
    public string Path { get; } = path;

    /// <summary>
    /// The refusal of a key file or folder that another account owns, as a person reads it: who owns it, who this command runs as, and to run the
    /// command as the owner. A key ring is opened only by the account that owns it, root included, so a command run with sudo against a service's
    /// folder fails here instead of reading that service's keys.
    /// </summary>
    public static KeyPermissionException OwnedByAnother(string path, string keyFolder, string? owner, string? account)
    {
        var who = owner ?? "another account";
        var me = account ?? "this account";
        var runAs = owner is null
            ? "Run the command as the account that owns it"
            : $"Run the command as {owner}, for example with: sudo -u {owner} <the command>";
        return new KeyPermissionException(path, $"is owned by {who}, and this command runs as {me}",
            $"The key folder '{keyFolder}' is {who}'s, and a key ring is opened only by the account that owns it. {runAs}.");
    }

    /// <summary>
    /// Runs a service's command line so that a key the command may not open ends with the refusal's words on <paramref name="error"/> and the exit
    /// code of a failed command (1), not with an unhandled exception and a crash dump.
    /// </summary>
    public static async Task<int> RunRefusingCleanlyAsync(Func<Task<int>> run, TextWriter error)
    {
        try { return await run(); }
        catch (KeyPermissionException refused)
        {
            await error.WriteLineAsync(refused.Message);
            return 1;
        }
    }
}
