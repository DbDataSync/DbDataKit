using System.Net.Sockets;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Signer;

namespace DbDataKit.Server.Tests;

/// <summary>
/// How the console reaches the signer: in its own process when no host runs a signer for it; through the host when one does, handing over the keys
/// and records it kept, once, and never making keys of its own again after that.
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
    public async Task The_console_hands_its_keys_and_records_to_the_signer_s_container_once_and_then_makes_no_keys_of_its_own()
    {
        if (OperatingSystem.IsWindows()) return;
        var console = Path.Combine(root, "console");
        using var store = ConsoleSecrets.Open(console, NoHost);
        var volume = ConsoleSettings.VolumeOf(console, NoHost);

        // with no host's signer, the signer runs in the console's process
        string fingerprint;
        long sequence;
        await using (var local = new ConsoleSignerChannel(null, store, store, volume))
        {
            var client = new SignerClient(local);
            using (var authority = await client.AuthorityAsync(Ct)) fingerprint = authority.Fingerprint;
            sequence = (await client.PublishAsync(null, null, null, Ct)).Sequence;
            Assert.NotNull(local.Local);
            Assert.Equal("the signer in the console's process", local.Where);
        }

        // the host now runs the signer in its container: the console's keys and records go there at the first call
        var container = Path.Combine(root, "signer");
        using var signerStore = ConsoleSecrets.Open(container, NoHost);
        using var signer = new SuiteSigner(signerStore, signerStore, Path.Combine(container, "records"));
        await signer.EnsureAsync(Ct);
        var open = Serve(signer, "signer.sock");
        await using (var remote = new ConsoleSignerChannel("unix:/run/host.sock", store, store, volume, open: open))
        {
            var client = new SignerClient(remote);
            using (var authority = await client.AuthorityAsync(Ct)) Assert.Equal(fingerprint, authority.Fingerprint);
            Assert.Equal(sequence, (await client.StatusAsync(Ct)).Sequence);
            Assert.Null(remote.Local);
            Assert.Equal("the signer's container, through the host", remote.Where);
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => remote.LocalAsync(Ct));
            Assert.Contains("`dbdatakit signer ...`", refused.Message);
            // in use from now on
            await client.PublishAsync(null, null, null, Ct);
        }
        Assert.False(await HoldsAsync(store, SuiteSigner.AuthorityName));
        Assert.False(await HoldsAsync(store, SuiteSigner.RootName));
        Assert.False(File.Exists(Path.Combine(volume, ConsoleSuiteTrust.SignerFolder, SignerRecords.FileName)));
        Assert.Equal(fingerprint, File.ReadAllText(Path.Combine(volume, ConsoleSuiteTrust.SignerFolder, ConsoleSignerChannel.HandedOverFile)).Trim());

        // a console that reaches it again hands nothing over and keeps working
        await using (var again = new ConsoleSignerChannel("unix:/run/host.sock", store, store, volume, open: open))
        using (var authority = await new SignerClient(again).AuthorityAsync(Ct))
            Assert.Equal(fingerprint, authority.Fingerprint);

        // a host that runs no signer now does not make the console split the suite under a second root
        await using (var gone = new ConsoleSignerChannel("unix:/run/host.sock", store, store, volume, open: (_, _) => Task.FromResult<Stream?>(null)))
        {
            var e = await Assert.ThrowsAsync<SignerUnreachableException>(() => new SignerClient(gone).AuthorityAsync(Ct));
            Assert.Contains("handed the suite's keys to the signer's container", e.Message);
        }
        await using (var none = new ConsoleSignerChannel(null, store, store, volume))
            await Assert.ThrowsAsync<SignerUnreachableException>(() => new SignerClient(none).AuthorityAsync(Ct));

        // another console's keys are refused by a signer in use, naming both roots
        var stranger = Path.Combine(root, "stranger");
        using var strangerStore = ConsoleSecrets.Open(stranger, NoHost);
        var strangerVolume = ConsoleSettings.VolumeOf(stranger, NoHost);
        await using (var own = new ConsoleSignerChannel(null, strangerStore, strangerStore, strangerVolume))
            (await new SignerClient(own).AuthorityAsync(Ct)).Dispose();
        await using (var taken = new ConsoleSignerChannel("unix:/run/host.sock", strangerStore, strangerStore, strangerVolume, open: open))
        {
            var e = await Assert.ThrowsAsync<SignerRefusedException>(() => new SignerClient(taken).AuthorityAsync(Ct));
            Assert.Contains("the signer's container holds others", e.Message);
        }
        Assert.True(await HoldsAsync(strangerStore, SuiteSigner.AuthorityName));
    }
}
