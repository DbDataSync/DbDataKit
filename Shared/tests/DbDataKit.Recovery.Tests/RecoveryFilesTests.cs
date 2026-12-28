namespace DbDataKit.Recovery.Tests;

/// <summary>
/// The list of every file and folder the suite keeps: a file no entry names is found, every entry has a kind and the reason the kind needs, and
/// <c>docs/backup-and-recovery.md</c> holds the list word for word.
/// </summary>
public sealed class RecoveryFilesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("recovery-files-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string path)
    {
        var full = Path.Combine(_folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "x");
        return full;
    }

    [Fact]
    public void A_file_no_entry_names_is_found()
    {
        Write("secrets/secrets.yaml");
        Write("secrets/keys/active");
        Write("logs.db-wal");
        Write("cache/sample/1.0.0/package.zip");
        Write("new-feature/notes.json");
        Write("secrets/stray.txt");

        Assert.Equal(["new-feature/", "secrets/stray.txt"], RecoveryFiles.Unlisted("runner", _folder, RecoveryPlace.Volume));
    }

    [Fact]
    public void A_service_with_only_listed_files_passes()
    {
        Write("secrets/secrets.yaml");
        Write("trust/authority.pem");
        Write("projects/orders/.git/HEAD");
        Write("state.db");

        Assert.Empty(RecoveryFiles.Unlisted("workspace", _folder, RecoveryPlace.Volume));
    }

    [Fact]
    public void The_host_folder_checks_each_service_folder_against_that_service()
    {
        Write("host.yaml");
        Write("host-keys/vault-seal.json");
        Write("host-keys/suite/key.json");
        Write("runner.lock");
        Write("runner/server.yaml");
        Write("runner/unknown.yaml");
        Write("signer/records/signer-records.json");
        Write("signer/secrets/keys/active");
        Write("leftover.txt");

        Assert.Equal(["leftover.txt", "runner/unknown.yaml"], RecoveryFiles.Unlisted(RecoveryFiles.Host, _folder, RecoveryPlace.HostFolder));
    }

    [Fact]
    public void The_logs_folder_holds_only_each_services_logs()
    {
        Write("dbdatakit-gateway/startup-failure-dbdatakit-gateway.txt");
        Write("startup-failure-dbdatakit-runner.txt");
        Write("dbdatakit-unknown/log.txt");

        Assert.Equal(["dbdatakit-unknown/"], RecoveryFiles.Unlisted(RecoveryFiles.Logs, _folder, RecoveryPlace.LogsFolder));
    }

    [Fact]
    public void The_most_specific_entry_names_a_path()
    {
        Assert.Equal("host-keys/vault-node.json", RecoveryFiles.Find(RecoveryFiles.Host, "host-keys/vault-node.json", RecoveryPlace.HostFolder)?.Path);
        Assert.Equal("host-keys/suite/", RecoveryFiles.Find(RecoveryFiles.Host, "host-keys/suite/key.json", RecoveryPlace.HostFolder)?.Path);
        Assert.Equal("host-keys/", RecoveryFiles.Find(RecoveryFiles.Host, "host-keys/2f9c.key", RecoveryPlace.HostFolder)?.Path);
        Assert.Null(RecoveryFiles.Find(RecoveryFiles.Host, "host-keys", RecoveryPlace.Volume));
    }

    /// <summary>
    /// The cases of <c>matching-cases.json</c>, which the host image's check's Python copy of <see cref="RecoveryFiles.Matches"/> also passes
    /// (<c>scripts/tests/test_host_files_listed.py</c>), so the two copies of the rule stay the same.
    /// </summary>
    [Fact]
    public void A_pattern_names_the_paths_of_the_shared_cases()
    {
        using var cases = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "matching-cases.json")));
        Assert.NotEmpty(cases.RootElement.EnumerateArray());
        foreach (var c in cases.RootElement.EnumerateArray())
        {
            var (pattern, path, matches) = (c.GetProperty("pattern").GetString()!, c.GetProperty("path").GetString()!, c.GetProperty("matches").GetBoolean());
            Assert.True(RecoveryFiles.Matches(pattern, path) == matches, $"'{pattern}' should {(matches ? "" : "not ")}name '{path}'");
        }
    }

    [Fact]
    public void Every_entry_has_a_kind_and_only_those_not_backed_up_say_why()
    {
        foreach (var entry in RecoveryFiles.All)
        {
            Assert.True(RecoveryFiles.Kind(entry.Kind) is not null, $"{entry.Owner} {entry.Path} has the unknown kind {entry.Kind}");
            Assert.True((entry.Kind == RecoveryFiles.NotBackedUp) == (entry.Why is not null), $"{entry.Owner} {entry.Path}: only an entry not backed up says why");
            Assert.DoesNotContain('|', entry.Holds + entry.Why);
        }
        Assert.Equal(RecoveryFiles.All.Count, RecoveryFiles.All.Select(e => (e.Owner, e.Place, e.Path)).Distinct().Count());
    }

    [Fact]
    public void The_backup_doc_holds_the_list_word_for_word()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "DbDataKit.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var lines = File.ReadAllText(Path.Combine(folder.FullName, "docs", "backup-and-recovery.md")).ReplaceLineEndings("\n").Split('\n');
        var heading = Array.IndexOf(lines, "## Every file and folder and its backup");
        Assert.True(heading >= 0, "docs/backup-and-recovery.md has no section 'Every file and folder and its backup'");
        var table = lines.Skip(heading).SkipWhile(l => !l.StartsWith('|')).TakeWhile(l => l.StartsWith('|')).ToList();
        Assert.Equal(RecoveryFiles.Table(), table);
    }
}
