using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Signer;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// How the console reaches the suite's signer. When the console's host runs the signer in its own container, the console asks its host for it (the
/// host API's call <c>signer</c>); when the console runs with no host, or under a host started by hand from its program (the development instance
/// and the checks), the signer runs in the console's process over the console's own store. The choice is made at the first call and kept.
/// A signer in its container makes its own keys at its first start: a console under such a host whose store still holds keys of a signer that ran in
/// its process is refused, naming the store, since those keys never move.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public sealed class ConsoleSignerChannel : ISignerChannel, IAsyncDisposable, IDisposable
{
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

    /// <summary>
    /// The console's start: chooses where the signer runs, and throws <see cref="SignerKeysLeftException"/> when the host runs the signer in its
    /// container while the console's store still holds keys of a signer in its process. A signer the host cannot reach now is left to the console's
    /// retries, which report it.
    /// </summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        try { await ChooseAsync(ct); }
        catch (SignerUnreachableException) { /* the trust's upkeep tries again and reports it */ }
    }

    private async Task<ISignerChannel> ChooseAsync(CancellationToken ct)
    {
        if (_chosen is { } chosen) return chosen;
        await _choosing.WaitAsync(ct);
        try
        {
            if (_chosen is not null) return _chosen;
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
                _local = ConsoleSuiteTrust.LocalSigner(_secrets, _provider, _volume, _clock);
                return _chosen = new LocalSignerChannel(_local);
            }
            if (await KeysLeftAsync(ct) is { } left)
            {
                await first.DisposeAsync();
                throw new SignerKeysLeftException(left);
            }
            var endpoint = _endpoint!;
            var given = false;
            return _chosen = new StreamSignerChannel("the signer's container, through the host", async c =>
            {
                if (!given)
                {
                    given = true;
                    return first;
                }
                return await _open(endpoint, c) ?? throw new IOException("The host runs no signer now.");
            });
        }
        finally
        {
            _choosing.Release();
        }
    }

    // keys or records a signer in the console's process left in the console's store and volume: why the console is refused, or null
    private async Task<string?> KeysLeftAsync(CancellationToken ct)
    {
        var held = new List<string>();
        foreach (var name in new[] { SuiteSigner.AuthorityName, SuiteSigner.RootName })
        {
            using var value = await _provider.TryResolveAsync(name.ToRef(), ct);
            if (value is { IsEmpty: false }) held.Add(name.ToString());
        }
        var records = Path.Combine(_volume, ConsoleSuiteTrust.SignerFolder, SignerRecords.FileName);
        var recorded = File.Exists(records);
        if (held.Count == 0 && !recorded) return null;
        var store = _secrets is EncryptedFileSecretStore file ? $" {file.FilePath}" : "";
        var what = (held.Count > 0, recorded) switch
        {
            (true, true) => $"the console's secret store{store} holds the suite's keys of a signer that ran in the console's process ({string.Join(", ", held)}), and {records} holds its records",
            (true, false) => $"the console's secret store{store} holds the suite's keys of a signer that ran in the console's process ({string.Join(", ", held)})",
            _ => $"{records} holds the records of a signer that ran in the console's process",
        };
        return $"The console's host runs the signer in a container of its own, which makes its own keys, and {what}. This release does not move them: set this install up again, and join its servers and machines to it again.";
    }

    public async ValueTask DisposeAsync()
    {
        if (_chosen is IAsyncDisposable remote) await remote.DisposeAsync();
        _local?.Dispose();
        _choosing.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}

/// <summary>
/// The console's start under a host that runs the signer in its container, while the console's store still holds keys of a signer that ran in the
/// console's process; the message names the store and says what to do.
/// </summary>
public sealed class SignerKeysLeftException(string message) : InvalidOperationException(message);
