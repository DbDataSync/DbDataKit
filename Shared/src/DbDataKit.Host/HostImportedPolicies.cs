using DbDataKit.Trust;

namespace DbDataKit.Host;

/// <summary>
/// The parts of the suite's policy imported on a machine from a file (<c>dbdatakit policy import</c>), for a machine whose peers cannot reach the
/// console: each part is kept in the folder <c>imported/</c> beside the host's suite certificate, one file a part, and the services of that group
/// take it through the host API (the call <c>policy</c>) at their next check. A part for the hosts is also kept as the host's own policy.
/// Design: docs/suite-trust.md#a-peer-that-cannot-reach-the-console
/// </summary>
public sealed class HostImportedPolicies(HostSettings settings)
{
    /// <summary>The folder of the imported parts.</summary>
    public string Folder => Path.Combine(settings.KeyFolder, DbDataKit.Hosting.Startup.HostFolderNames.SuiteFolder, DbDataKit.Hosting.Startup.HostFolderNames.ImportedPolicyFolder);

    // a part's key (runner/eu) as a file name: a group has no '/', so the kind and the group stay apart
    private string FileOf(string part) => Path.Combine(Folder, part.Replace('/', '_') + ".json");

    /// <summary>
    /// Checks the policy in <paramref name="text"/> (from <paramref name="source"/>) against the suite's root this machine holds and keeps it: a part of
    /// the policy, not older than the part of the same group kept before. A part for the hosts is also the host's own policy from then on. Returns the
    /// part kept; throws <see cref="PublishedPolicyException"/> naming <paramref name="source"/> and what is wrong.
    /// </summary>
    public PublishedPolicy Import(string text, string source, DateTimeOffset now)
    {
        var folder = settings.SuiteTrust();
        var root = folder.Root() ?? throw new PublishedPolicyException($"The policy {source} cannot be checked: this machine has joined no console, so it holds no suite root.");
        SuiteKeyList? keys;
        try { keys = folder.Keys(); }
        catch (SuiteKeyListException ex) { throw new PublishedPolicyException($"The policy {source} cannot be checked: {ex.Message}", ex); }
        var policy = PublishedPolicy.Verify(text, root, source, now, keys);
        if (policy.For is not { } part)
            throw new PublishedPolicyException($"The policy {source} is the whole policy, which only the console holds; export a group's part with `dbdatakit signer export-policy <part> <file>` on the console's machine.");
        if (Read(part) is { } held && PublishedPolicy.Verify(held, root, $"'{FileOf(part)}'", now) is var kept
            && (policy.Sequence < kept.Sequence || (policy.Sequence == kept.Sequence && policy.Issued < kept.Issued)))
            throw new PublishedPolicyException($"The policy {source} is number {policy.Sequence} of {policy.Issued:u}, older than number {kept.Sequence} of {kept.Issued:u} imported here before; it is not used.");
        if (part == PolicyParts.Hosts) folder.KeepPolicy(text, source);
        Directory.CreateDirectory(Folder);
        var temporary = FileOf(part) + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, FileOf(part), overwrite: true);
        return policy;
    }

    /// <summary>The text of the part <paramref name="part"/> imported here; null when none was.</summary>
    public string? Read(string part)
    {
        var file = FileOf(part);
        return File.Exists(file) ? File.ReadAllText(file) : null;
    }
}
