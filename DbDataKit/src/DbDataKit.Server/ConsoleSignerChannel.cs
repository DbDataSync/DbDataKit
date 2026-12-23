using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Signer;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// How the console reaches the suite's signer. On a machine whose host runs the signer in its own container, the console asks its host for it (the
/// host API's call <c>signer</c>); otherwise (a console started by hand, or under a host of a release before the signer's) the signer runs in the
/// console's process over the console's own store. The choice is made at the first call and kept.
/// The first time the console reaches a signer in its container while its own store still holds the suite's keys, it hands them over with its
/// records (the call <c>hand-over</c>), then deletes its copies and leaves a mark in its volume: from then on the console never makes keys of its own
/// again, so a host that later runs no signer stops the console's trust rather than splitting the suite under a second root.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public sealed class ConsoleSignerChannel : ISignerChannel, IAsyncDisposable, IDisposable
{
    /// <summary>The mark in the console's signer folder that the keys went to the signer's container: the root's fingerprint.</summary>
    public const string HandedOverFile = "handed-over";

    private readonly string? _endpoint;
    private readonly ISecretStore _secrets;
    private readonly ISecretProvider _provider;
    private readonly string _volume;
    private readonly TimeProvider? _clock;
    private readonly Func<string, CancellationToken, Task<Stream?>> _open;
    private readonly SemaphoreSlim _choosing = new(1, 1);
    private ISignerChannel? _chosen;
    private SuiteSigner? _local;

    /// <param name="endpoint">The host API's endpoint of the console's container, or null when no host started it.</param>
    /// <param name="secrets">The console's secret store, where a signer in its process keeps the keys.</param>
    /// <param name="provider">The same store, read.</param>
    /// <param name="volume">The console's volume, whose folder <c>signer</c> holds a signer in its process's records.</param>
    /// <param name="clock">The clock of a signer in the console's process.</param>
    /// <param name="open">Opens the signer through the host: null when the host runs none. <see cref="HostApiProtocol.OpenSignerAsync"/> by default.</param>
    public ConsoleSignerChannel(string? endpoint, ISecretStore secrets, ISecretProvider provider, string volume, TimeProvider? clock = null,
        Func<string, CancellationToken, Task<Stream?>>? open = null)
    {
        _endpoint = endpoint;
        _secrets = secrets;
        _provider = provider;
        _volume = volume;
        _clock = clock;
        _open = open ?? HostApiProtocol.OpenSignerAsync;
    }

    /// <summary>The console's channel as the host started it: the endpoint from the console's environment.</summary>
    public static ConsoleSignerChannel FromEnvironment(ISecretStore secrets, ISecretProvider provider, string volume, TimeProvider? clock = null,
        Func<string, string?>? environment = null) =>
        new((environment ?? Environment.GetEnvironmentVariable)(HostApiProtocol.VariableName) is { Length: > 0 } endpoint ? endpoint : null,
            secrets, provider, volume, clock);

    public string Where => _chosen?.Where ?? (_endpoint is null ? "the signer in the console's process" : "the signer, not reached yet");

    /// <summary>The signer in the console's process once the channel chose it; null while it has not, or when the signer runs in its container.</summary>
    public SuiteSigner? Local => _local;

    public async Task<string> CallAsync(string line, CancellationToken ct) => await (await ChooseAsync(ct)).CallAsync(line, ct);

    /// <summary>The signer in the console's process; throws <see cref="InvalidOperationException"/> when the signer runs in its own container.</summary>
    public async Task<SuiteSigner> LocalAsync(CancellationToken ct)
    {
        await ChooseAsync(ct);
        return _local ?? throw new InvalidOperationException($"The signer runs apart from the console ({Where}); run this command on the signer's machine: `dbdatakit signer ...`.");
    }

    private async Task<ISignerChannel> ChooseAsync(CancellationToken ct)
    {
        if (_chosen is { } chosen) return chosen;
        await _choosing.WaitAsync(ct);
        try
        {
            if (_chosen is not null) return _chosen;
            var folder = Path.Combine(_volume, ConsoleSuiteTrust.SignerFolder);
            Stream? first = null;
            if (_endpoint is not null)
            {
                try
                {
                    first = await _open(_endpoint, ct);
                }
                catch (Exception e) when (e is IOException or System.Net.Sockets.SocketException or InvalidOperationException or InvalidDataException)
                {
                    throw new SignerUnreachableException($"The console could not reach the signer through its host: {e.Message}", e);
                }
            }
            if (first is null)
            {
                if (File.Exists(Path.Combine(folder, HandedOverFile)))
                    throw new SignerUnreachableException(
                        $"The console handed the suite's keys to the signer's container (the mark {Path.Combine(folder, HandedOverFile)}), and its host runs no signer now; start the host service of this machine from its image again. The console makes no keys of its own.");
                _local = ConsoleSuiteTrust.LocalSigner(_secrets, _provider, _volume, _clock);
                return _chosen = new LocalSignerChannel(_local);
            }
            var endpoint = _endpoint!;
            var handed = false;
            var remote = new StreamSignerChannel("the signer's container, through the host", async c =>
            {
                if (!handed)
                {
                    handed = true;
                    return first;
                }
                return await _open(endpoint, c) ?? throw new IOException("The host runs no signer now.");
            });
            try
            {
                await HandOverAsync(new SignerClient(remote), folder, ct);
            }
            catch
            {
                await remote.DisposeAsync();
                throw;
            }
            return _chosen = remote;
        }
        finally
        {
            _choosing.Release();
        }
    }

    // the console's keys and records to the signer's container, once: then the console's copies go, and the mark stays
    private async Task HandOverAsync(SignerClient remote, string folder, CancellationToken ct)
    {
        if (await ReadAsync(SuiteSigner.AuthorityName, ct) is not { } authority) return;
        var root = await ReadAsync(SuiteSigner.RootName, ct);
        var recordsPath = Path.Combine(folder, SignerRecords.FileName);
        var records = File.Exists(recordsPath) ? await File.ReadAllTextAsync(recordsPath, ct) : null;
        string fingerprint;
        using (var held = SuiteAuthority.Load(authority)) fingerprint = held.Fingerprint;
        try
        {
            await remote.HandOverAsync(new SignerHandOver(authority, root, records), ct);
        }
        catch (SignerRefusedException e)
        {
            // a hand-over that went through before the console could delete its copies: the signer holds the same root and is in use now
            using var theirs = await remote.AuthorityAsync(ct);
            if (theirs.Fingerprint != fingerprint)
                throw new SignerRefusedException(
                    $"The console holds the suite's keys under the root {Thumbprints.Format(fingerprint)}, and the signer's container holds others under {Thumbprints.Format(theirs.Fingerprint)} and refuses the console's: {e.Message}", e);
        }
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, HandedOverFile), fingerprint + "\n", ct);
        await _secrets.DeleteAsync(SuiteSigner.RootName, ct);
        await _secrets.DeleteAsync(SuiteSigner.AuthorityName, ct);
        if (File.Exists(recordsPath)) File.Delete(recordsPath);
    }

    private async Task<string?> ReadAsync(SecretName name, CancellationToken ct)
    {
        using var value = await _provider.TryResolveAsync(name.ToRef(), ct);
        return value is null || value.IsEmpty ? null : value.RevealString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_chosen is IAsyncDisposable remote) await remote.DisposeAsync();
        _local?.Dispose();
        _choosing.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
