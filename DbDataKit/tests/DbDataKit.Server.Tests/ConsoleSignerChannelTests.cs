using System.Net.Sockets;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Signer;

namespace DbDataKit.Server.Tests;

/// <summary>
/// How the console reaches the signer: in its own process when no host runs a signer for it; through the host when one does, where the signer makes
/// its own keys, and a console whose store still holds keys of a signer in its process is refused.
/// </summary>
public sealed class ConsoleSignerChannelTests : IDisposable
{
    // short: a Unix socket's path is limited to about 100 bytes
    private readonly string root = Directory.CreateTempSubdirectory("csc-").FullName;
    private readonly CancellationTokenSource stop = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        stop.Cancel();
        TestFolders.Delete(root);
    }

    private static Func<string, string?> NoHost => _ => null;

    // the signer in its container, answering each connection on a socket of the test's own as the host carries the console's calls to it
    private Func<string, CancellationToken, Task<Stream?>> Serve(SuiteSigner signer, string name)
    {
        var path = Path.Combine(root, name);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        _ = Task.Run(async () =>
        {
            using (listener)
                while (true)
                {
                    Socket accepted;
                    try { accepted = await listener.AcceptAsync(stop.Token); }
                    catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
                    _ = Task.Run(async () =>
                    {
                        await using var stream = new NetworkStream(accepted, ownsSocket: true);
                        try { await SignerLines.ServeAsync(signer, stream, stop.Token); }
                        catch (Exception e) when (e is IOException or OperationCanceledException) { }
                    }, CancellationToken.None);
                }
        }, CancellationToken.None);
        return async (_, ct) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct);
            return new NetworkStream(socket, ownsSocket: true);
        };
    }

    private static async Task<bool> HoldsAsync(EncryptedFileSecretStore store, SecretName name)
    {
        using var value = await store.TryResolveAsync(name.ToRef(), Ct);
        return value is { IsEmpty: false };
    }

    [Fact]
    public async Task A_console_under_a_host_that_runs_the_signer_uses_its_keys_and_is_refused_while_it_holds_keys_of_a_signer_in_its_process()
    {
        if (OperatingSystem.IsWindows()) return;
        var container = Path.Combine(root, "signer");
        using var signerStore = ConsoleSecrets.Open(container, NoHost);
        using var signer = new SuiteSigner(signerStore, signerStore, Path.Combine(container, "records"));
        await signer.EnsureAsync(Ct);
        var open = Serve(signer, "signer.sock");
        string theirs;
        using (var authority = await new SignerClient(new LocalSignerChannel(signer)).AuthorityAsync(Ct)) theirs = authority.Fingerprint;

        // a new console under that host: the signer's keys, and none in the console's store
        var console = Path.Combine(root, "console");
        using var store = ConsoleSecrets.Open(console, NoHost);
        var volume = ConsoleSettings.VolumeOf(console, NoHost);
        await using (var remote = new ConsoleSignerChannel("unix:/run/host.sock", store, store, volume, open: open))
        {
            await remote.CheckAsync(Ct);
            var client = new SignerClient(remote);
            using (var authority = await client.AuthorityAsync(Ct)) Assert.Equal(theirs, authority.Fingerprint);
            Assert.Null(remote.Local);
            Assert.Equal("the signer's container, through the host", remote.Where);
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => remote.LocalAsync(Ct));
            Assert.Contains("`dbdatakit signer ...`", refused.Message);
        }
        Assert.False(await HoldsAsync(store, SuiteSigner.AuthorityName));

        // with no host's signer (a console started by hand, or a host started by hand from its program), the signer runs in the console's process
        var earlier = Path.Combine(root, "earlier");
        using var earlierStore = ConsoleSecrets.Open(earlier, NoHost);
        var earlierVolume = ConsoleSettings.VolumeOf(earlier, NoHost);
        string own;
        await using (var local = new ConsoleSignerChannel(null, earlierStore, earlierStore, earlierVolume))
        {
            var client = new SignerClient(local);
            using (var authority = await client.AuthorityAsync(Ct)) own = authority.Fingerprint;
            await client.PublishAsync(null, null, Ct);
            Assert.NotNull(local.Local);
            Assert.Equal("the signer in the console's process", local.Where);
        }
        Assert.NotEqual(theirs, own);
        await using (var none = new ConsoleSignerChannel("unix:/run/host.sock", earlierStore, earlierStore, earlierVolume, open: (_, _) => Task.FromResult<Stream?>(null)))
        using (var authority = await new SignerClient(none).AuthorityAsync(Ct))
            Assert.Equal(own, authority.Fingerprint);

        // the same console under a host that runs the signer is refused at its start, naming its store and records; its keys never move
        await using (var refusedAtStart = new ConsoleSignerChannel("unix:/run/host.sock", earlierStore, earlierStore, earlierVolume, open: open))
        {
            var e = await Assert.ThrowsAsync<SignerKeysLeftException>(() => refusedAtStart.CheckAsync(Ct));
            Assert.Contains(earlierStore.FilePath, e.Message);
            Assert.Contains(Path.Combine(earlierVolume, ConsoleSuiteTrust.SignerFolder, SignerRecords.FileName), e.Message);
            Assert.Contains(SuiteSigner.AuthorityName.ToString(), e.Message);
            Assert.Contains("set this install up again", e.Message);
            await Assert.ThrowsAsync<SignerKeysLeftException>(() => new SignerClient(refusedAtStart).AuthorityAsync(Ct));
        }
        Assert.True(await HoldsAsync(earlierStore, SuiteSigner.AuthorityName));
        using (var authority = await new SignerClient(new LocalSignerChannel(signer)).AuthorityAsync(Ct)) Assert.Equal(theirs, authority.Fingerprint);

        // a host whose signer cannot be reached now is left to the console's retries at its start, and a call names it
        await using (var down = new ConsoleSignerChannel("unix:/run/host.sock", store, store, volume, open: (_, _) => throw new IOException("the signer does not answer")))
        {
            await down.CheckAsync(Ct);
            var e = await Assert.ThrowsAsync<SignerUnreachableException>(() => new SignerClient(down).AuthorityAsync(Ct));
            Assert.Contains("the signer does not answer", e.Message);
        }
    }

    [Fact]
    public async Task A_console_whose_signer_runs_in_its_own_container_holds_no_signing_key_and_signs_with_the_signers_keys()
    {
        if (OperatingSystem.IsWindows()) return;
        var container = Path.Combine(root, "signer");
        using var signerStore = ConsoleSecrets.Open(container, NoHost);
        using var signer = new SuiteSigner(signerStore, signerStore, Path.Combine(container, "records"));
        await signer.EnsureAsync(Ct);
        var open = Serve(signer, "keys.sock");

        var console = Path.Combine(root, "console");
        using var store = ConsoleSecrets.Open(console, NoHost);
        var volume = ConsoleSettings.VolumeOf(console, NoHost);
        await using var channel = new ConsoleSignerChannel("unix:/run/host.sock", store, store, volume, open: open);
        await channel.CheckAsync(Ct);
        using var trust = new ConsoleSuiteTrust(new SignerClient(channel), store, store, volume, () => null, () => ["127.0.0.1"]);
        await trust.EnsureAsync(Ct);

        // the console's management key: made in memory, signed by the signer's policy key for an hour, for the console its certificate names
        var identity = await trust.IdentityAsync(Ct);
        Assert.Equal(await trust.IdAsync(Ct), identity.Id);
        using (var authority = await new SignerClient(new LocalSignerChannel(signer)).AuthorityAsync(Ct))
        {
            var key = DbDataKit.Trust.ManagementKey.Verify(identity.ManagementKey!, authority.Root,
                DbDataKit.Trust.SuiteKeyList.Verify(authority.KeyList, authority.Root, "the signer's answer"), DateTimeOffset.UtcNow);
            Assert.Equal((identity.Id, identity.Key.Fingerprint), (key.Console, DbDataKit.Web.Trust.Fingerprints.Of(key.PublicKey)));
        }

        // a version is signed by the signer's publisher key, which the console never holds
        var signature = await DbDataKit.State.Api.DefinitionSigning.SignAsync(trust.Versions, "integration", "sales", "manifest", [], null, Ct);
        var publisher = (await signer.StatusAsync(Ct)).Publisher;
        Assert.StartsWith($"ed25519:{publisher}:", signature);

        // the console's store holds the key of its own certificate and nothing of the signer's, and no file of the console holds the management key
        var names = (await store.ListInfoAsync("", Ct)).Select(i => i.Name).ToList();
        Assert.Equal([DbDataKit.Trust.SecretStoreSuiteKeys.Name], names);
        var seed = DbDataKit.State.Api.Url.Encode(identity.Key.ExportSeed());
        Assert.DoesNotContain(Directory.EnumerateFiles(console, "*", SearchOption.AllDirectories), file => File.ReadAllText(file).Contains(seed, StringComparison.Ordinal));
    }
}
