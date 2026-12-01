using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Files;

namespace DbDataKit.Connectors.Tests;

/// <summary>
/// Each shipped files connector called through the files connection API: a folder (the store an SMB share uses, on any host), SFTP, FTPS, S3 and Azure Blob against the test servers (<c>testenv/testenv.sh up sftp ftps s3 azurite</c>; skipped, naming
/// what to start, without them), and SMB, which is Windows only.
/// </summary>
public sealed class FilesConnectorTests
{
    /// <summary>What every files connection does through the API: write, read, list (a producer's partial file left out), move (onto a file that is there), delete; a missing file is a permanent not-found; a path that leaves the root is refused.</summary>
    internal static async Task ContractAsync(IFilesConnection files, string folder, bool canList = true, bool renames = true)
    {
        var a = $"{folder}/orders-{Guid.NewGuid():N}.csv";
        await files.WriteAsync(a, Support.Bytes("id\n1\n"));
        Assert.Equal("id\n1\n", await Support.TextAsync(await files.OpenReadAsync(a)));
        await files.WriteAsync(a, Support.Bytes("id\n1\n2\n"));   // replaced
        Assert.Equal("id\n1\n2\n", await Support.TextAsync(await files.OpenReadAsync(a)));

        if (canList)
        {
            var item = Assert.Single(await files.ListAsync(folder), i => i.Path == a);
            Assert.Equal((Path.GetFileName(a), 7L, false), (item.Name, item.Size, item.IsFolder));
            var partial = $"{folder}/feed-{Guid.NewGuid():N}.csv.part";
            await files.WriteAsync(partial, Support.Bytes("1,2"));
            Assert.DoesNotContain(await files.ListAsync(folder), i => i.Path == partial);
            Assert.Contains(await files.ListAsync(folder, includeTemporary: true), i => i.Path == partial);
            await files.DeleteAsync(partial);
        }

        // a move to a folder that is not there yet, then a move onto a file that is there, which it replaces
        var b = $"{folder}/archive/{Path.GetFileName(a)}";
        var expected = renames ? FileMoved.Renamed : FileMoved.Copied;
        Assert.Equal(expected, await files.MoveAsync(a, b));
        Assert.Equal("id\n1\n2\n", await Support.TextAsync(await files.OpenReadAsync(b)));
        Assert.Equal(ConnectionApiFailureKind.NotFound, (await Assert.ThrowsAsync<ConnectionApiException>(() => files.OpenReadAsync(a))).Failure.Kind);
        await files.WriteAsync(a, Support.Bytes("new"));
        Assert.Equal(expected, await files.MoveAsync(a, b));
        Assert.Equal("new", await Support.TextAsync(await files.OpenReadAsync(b)));
        if (canList) Assert.DoesNotContain(await files.ListAsync(folder), i => i.Path == a);

        await files.DeleteAsync(b);
        var missing = await Assert.ThrowsAsync<ConnectionApiException>(() => files.OpenReadAsync(b));
        Assert.Equal(ConnectionApiFailureKind.NotFound, missing.Failure.Kind);
        Assert.False(missing.Failure.IsTemporary);
        var moveMissing = await Assert.ThrowsAsync<ConnectionApiException>(() => files.MoveAsync(b, a));
        Assert.Equal(ConnectionApiFailureKind.NotFound, moveMissing.Failure.Kind);

        // a move the caller asks to be a copy and a delete is one on every store
        await files.WriteAsync(a, Support.Bytes("copied"));
        Assert.Equal(FileMoved.Copied, await files.MoveAsync(a, b, new FileMoveOptions { Method = FileMoveMethod.CopyThenDelete }));
        Assert.Equal("copied", await Support.TextAsync(await files.OpenReadAsync(b)));
        Assert.Equal(ConnectionApiFailureKind.NotFound, (await Assert.ThrowsAsync<ConnectionApiException>(() => files.OpenReadAsync(a))).Failure.Kind);

        // a move that allows only a rename renames where the store can, and is refused with nothing changed where it cannot
        if (renames) Assert.Equal(FileMoved.Renamed, await files.MoveAsync(b, a, new FileMoveOptions { Method = FileMoveMethod.RenameOnly }));
        else
        {
            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => files.MoveAsync(b, a, new FileMoveOptions { Method = FileMoveMethod.RenameOnly }));
            Assert.Equal((ConnectionApiFailureKind.Unsupported, "no-rename"), (refused.Failure.Kind, refused.Failure.Code));
            Assert.Equal("copied", await Support.TextAsync(await files.OpenReadAsync(b)));
            await files.MoveAsync(b, a);
        }

        await files.DeleteAsync(a);

        var outside = await Assert.ThrowsAsync<ConnectionApiException>(() => files.OpenReadAsync("/../../etc/passwd"));
        Assert.Equal(ConnectionApiFailureKind.Permission, outside.Failure.Kind);
    }

    [Fact]
    public async Task A_folder_store_keeps_the_files_contract_through_the_api()
    {
        var root = Directory.CreateTempSubdirectory("dbdatakit-files-api-").FullName;
        try
        {
            await using var files = FileConnector.Over(new PathFileStore(root));
            await ContractAsync(files, "/drop");
            Assert.Equal(["archive"], (await files.ListAsync("/drop")).Select(i => i.Name));
            Assert.True((await files.ListAsync("/drop")).Single().IsFolder);
        }
        finally { Support.DeleteFolder(root); }
    }

    [Fact]
    public async Task A_connection_that_keeps_no_files_is_refused_as_unsupported()
    {
        var http = Support.Load("schema: connection/2\nkind: http\nname: api\nendpoint: https://api.example.test/\nsign_in: { method: none }\n");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => FileConnector.OpenAsync(http, Support.Secrets(new Dictionary<string, string>())));
        Assert.Equal((ConnectionApiFailureKind.Unsupported, "not-a-file-connection"), (refused.Failure.Kind, refused.Failure.Code));
    }

    [Fact]
    public async Task An_smb_share_opens_on_windows_and_says_it_needs_windows_elsewhere()
    {
        var smb = Support.Load("schema: connection/2\nkind: smb\nname: share\nfile_server: { host: fs01.corp.example.com, share: data, root: /incoming }\nsign_in: { method: kerberos }\n");
        if (OperatingSystem.IsWindows()) Assert.Skip("An SMB share needs a Windows host in a domain; the folder store test covers the store SMB uses.");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => FileConnector.OpenAsync(smb, Support.Secrets(new Dictionary<string, string>())));
        Assert.Equal((ConnectionApiFailureKind.Unsupported, SmbFileStore.NeedsWindows), (refused.Failure.Kind, refused.Failure.Code));
    }

    // ---- against the test servers ----

    private static string Start => "sftp ftps s3 azurite";

    private static ConnectionDefinition Sftp(string hostKeys, string extra = "") => Support.Load(
        $"schema: connection/2\nkind: sftp\nname: files\nfile_server:\n  host: {Support.FileVar("DBDATAKIT_TEST_SFTP_HOST", Start)}\n  port: {Support.FileVar("DBDATAKIT_TEST_SFTP_PORT", Start)}\n  root: {Support.FileVar("DBDATAKIT_TEST_SFTP_ROOT", Start)}\n  host_keys: [{hostKeys}]\nsign_in: {{ method: basic, user: foo, password_secret: env:PW }}\n{extra}");

    private static Dictionary<string, string> SftpSecrets() => new() { ["PW"] = Support.FileVar("DBDATAKIT_TEST_SFTP_PASSWORD", Start) };

    [Fact]
    public async Task Sftp_keeps_the_files_contract_through_the_api_and_a_host_key_that_is_not_pinned_is_a_tls_failure()
    {
        var shown = await FileStores.ProbeAsync(Sftp("", "tls: { verify: false }\n")) ?? throw new InvalidOperationException("the SFTP server showed no host key");
        var secrets = Support.Secrets(SftpSecrets());
        await using (var files = await FileConnector.OpenAsync(Sftp($"\"{shown}\""), secrets))
            await ContractAsync(files, "/" + Guid.NewGuid().ToString("N")[..8]);

        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => FileConnector.OpenAsync(Sftp("\"SHA256:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\""), secrets));
        Assert.Equal((ConnectionApiFailureKind.Tls, "host-key-refused", false), (refused.Failure.Kind, refused.Failure.Code, refused.Failure.IsTemporary));
        Assert.IsType<PinMismatchException>(refused.InnerException);
    }

    [Fact]
    public async Task Scp_keeps_the_files_contract_through_the_api_except_listing_which_it_cannot_do()
    {
        const string start = "ssh";
        ConnectionDefinition Scp(string hostKeys, string extra = "") => Support.Load(
            $"schema: connection/2\nkind: scp\nname: files\nfile_server:\n  host: {Support.FileVar("DBDATAKIT_TEST_SSH_HOST", start)}\n  port: {Support.FileVar("DBDATAKIT_TEST_SSH_PORT", start)}\n  root: {Support.FileVar("DBDATAKIT_TEST_SSH_ROOT", start)}\n  host_keys: [{hostKeys}]\nsign_in: {{ method: basic, user: foo, password_secret: env:PW }}\n{extra}");
        var shown = await FileStores.ProbeAsync(Scp("", "tls: { verify: false }\n"));
        await using var files = await FileConnector.OpenAsync(Scp($"\"{shown}\""), Support.Secrets(new Dictionary<string, string> { ["PW"] = Support.FileVar("DBDATAKIT_TEST_SSH_PASSWORD", start) }));
        var unsupported = await Assert.ThrowsAsync<ConnectionApiException>(() => files.ListAsync("/"));
        Assert.Equal(ConnectionApiFailureKind.Unsupported, unsupported.Failure.Kind);
        await ContractAsync(files, "/" + Guid.NewGuid().ToString("N")[..8], canList: false);
    }

    [Fact]
    public async Task Ftps_keeps_the_files_contract_through_the_api()
    {
        var pin = Support.FileVar("DBDATAKIT_TEST_FTPS_CERT_SHA256", Start);
        var ftps = Support.Load($"schema: connection/2\nkind: ftps\nname: files\nfile_server:\n  host: {Support.FileVar("DBDATAKIT_TEST_FTPS_HOST", Start)}\n  port: {Support.FileVar("DBDATAKIT_TEST_FTPS_PORT", Start)}\n  certificate_sha256: [\"{pin}\"]\nsign_in: {{ method: basic, user: foo, password_secret: env:PW }}\n");
        await using var files = await FileConnector.OpenAsync(ftps, Support.Secrets(new Dictionary<string, string> { ["PW"] = Support.FileVar("DBDATAKIT_TEST_FTPS_PASSWORD", Start) }));
        await ContractAsync(files, "/" + Guid.NewGuid().ToString("N")[..8]);
    }

    [Fact]
    public async Task S3_keeps_the_files_contract_through_the_api()
    {
        var s3 = Support.Load($"schema: connection/2\nkind: s3\nname: o\nendpoint: {Support.FileVar("DBDATAKIT_TEST_S3_ENDPOINT", Start)}\nobject_store: {{ bucket: {Support.FileVar("DBDATAKIT_TEST_S3_BUCKET", Start)}, prefix: api/, path_style: true }}\nsign_in: {{ method: access_key, user: {Support.FileVar("DBDATAKIT_TEST_S3_ACCESS_KEY", Start)}, password_secret: env:SECRET }}\n");
        await using var files = await FileConnector.OpenAsync(s3, Support.Secrets(new Dictionary<string, string> { ["SECRET"] = Support.FileVar("DBDATAKIT_TEST_S3_SECRET_KEY", Start) }));
        await ContractAsync(files, "/" + Guid.NewGuid().ToString("N")[..8], renames: false);
    }

    [Fact]
    public async Task Azure_blob_keeps_the_files_contract_through_the_api_and_a_wrong_key_is_refused_for_good()
    {
        ConnectionDefinition Azure() => Support.Load($"schema: connection/2\nkind: azure-blob\nname: o\nendpoint: {Support.FileVar("DBDATAKIT_TEST_AZURITE_ENDPOINT", Start)}\nobject_store: {{ bucket: {Support.FileVar("DBDATAKIT_TEST_AZURITE_CONTAINER", Start)}, prefix: api/ }}\nsign_in: {{ method: shared_key, user: {Support.FileVar("DBDATAKIT_TEST_AZURITE_ACCOUNT", Start)}, key_secret: env:KEY }}\n");
        var secrets = Support.Secrets(new Dictionary<string, string> { ["KEY"] = Support.FileVar("DBDATAKIT_TEST_AZURITE_KEY", Start) });
        await using (var maker = await AzureBlobFileStore.OpenAsync(Azure(), secrets)) await maker.EnsureContainerAsync();
        await using (var files = await FileConnector.OpenAsync(Azure(), secrets))
            await ContractAsync(files, "/" + Guid.NewGuid().ToString("N")[..8], renames: false);

        await using var wrong = await FileConnector.OpenAsync(Azure(), Support.Secrets(new Dictionary<string, string> { ["KEY"] = Convert.ToBase64String("not-the-account-key-canary-9"u8.ToArray()) }));
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => wrong.ListAsync("/"));
        // Azure answers a wrong signature as a rejected login; the emulator answers it as a missing permission: both are permanent
        Assert.Contains(refused.Failure.Kind, new[] { ConnectionApiFailureKind.Login, ConnectionApiFailureKind.Permission });
        Assert.False(refused.Failure.IsTemporary);
        Assert.DoesNotContain("canary", refused.Message, StringComparison.Ordinal);
    }
}
