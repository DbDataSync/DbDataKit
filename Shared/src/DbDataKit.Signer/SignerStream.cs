using System.Text;

namespace DbDataKit.Signer;

/// <summary>
/// The signer's protocol on a stream: one request line, one answer line, each ended by a newline and at most <see cref="SignerProtocol.MaxLine"/>
/// bytes. The signer in its own container answers each connection the host opens to its socket this way, and the console's side keeps one connection.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
/// <param name="stream">The connection.</param>
/// <param name="maxLine">The longest line read: <see cref="SignerProtocol.MaxLine"/>, or longer for the commands of the signer's machine.</param>
public sealed class SignerLines(Stream stream, int maxLine = SignerProtocol.MaxLine)
{
    private readonly byte[] _buffer = new byte[64 * 1024];
    private int _start;
    private int _end;

    /// <summary>
    /// The next line, without its newline; null when the stream ended before one began. Throws <see cref="InvalidDataException"/> for a line longer
    /// than <see cref="SignerProtocol.MaxLine"/> bytes, or a stream that ends inside a line.
    /// </summary>
    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (_start == _end)
            {
                _start = 0;
                _end = await stream.ReadAsync(_buffer, ct);
                if (_end == 0)
                {
                    if (line.Length == 0) return null;
                    throw new InvalidDataException("the connection ended inside a line");
                }
            }
            var newline = Array.IndexOf(_buffer, (byte)'\n', _start, _end - _start);
            var take = (newline < 0 ? _end : newline) - _start;
            if (line.Length + take > maxLine) throw new InvalidDataException($"a line is longer than {maxLine} bytes");
            line.Write(_buffer, _start, take);
            _start += take;
            if (newline < 0) continue;
            _start++;
            return Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
        }
    }

    /// <summary>Writes <paramref name="line"/> and a newline, and flushes.</summary>
    public async Task WriteAsync(string line, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>Answers each request line read from <paramref name="stream"/> with <paramref name="signer"/>'s answer line, until the stream ends.</summary>
    public static async Task ServeAsync(SuiteSigner signer, Stream stream, CancellationToken ct)
    {
        var lines = new SignerLines(stream);
        while (await lines.ReadAsync(ct) is { } line)
            await lines.WriteAsync(await signer.HandleAsync(line, ct), ct);
    }
}

/// <summary>
/// A signer reached over a connection another part opens, such as the host's API in the console's container: one connection is kept for the calls in
/// turn, and opened again when it broke. A call on a kept connection that turns out to be broken is sent again once on a new one; the signer's rules
/// make that safe, since a token is spent once and a policy's number grows only when it changes.
/// </summary>
/// <param name="where">Where the signer is, for messages.</param>
/// <param name="open">Opens a new connection to the signer.</param>
/// <param name="answerWait">How long a call waits for the connection and the answer: <see cref="AnswerWait"/>, or shorter in a test.</param>
public sealed class StreamSignerChannel(string where, Func<CancellationToken, Task<Stream>> open, TimeSpan? answerWait = null) : ISignerChannel, IAsyncDisposable
{
    /// <summary>
    /// How long a call waits for the signer's answer before it fails: the signer answers each call in well under a second, so a call that waits this
    /// long found a signer or a connection that hangs, and the caller is told so instead of waiting with it.
    /// </summary>
    public static readonly TimeSpan AnswerWait = TimeSpan.FromSeconds(60);

    private readonly TimeSpan _answerWait = answerWait ?? AnswerWait;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Stream? _stream;
    private SignerLines? _lines;
    private int _disposed;

    public string Where => where;

    public async Task<string> CallAsync(string line, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var kept = _lines is not null;
                using var waited = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waited.CancelAfter(_answerWait);
                try
                {
                    if (_lines is null)
                    {
                        _stream = await open(waited.Token);
                        _lines = new SignerLines(_stream);
                    }
                    await _lines.WriteAsync(line, waited.Token);
                    if (await _lines.ReadAsync(waited.Token) is { } answer) return answer;
                    throw new IOException("the connection ended before the signer answered");
                }
                catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
                {
                    // the wait ran out, not the caller: the connection may carry the answer later, so the next call starts on a new one
                    await DropAsync();
                    throw new SignerUnreachableException($"{where} did not answer within {_answerWait.TotalSeconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} s", e);
                }
                catch (OperationCanceledException)
                {
                    // a call stopped halfway leaves its answer on the connection, so the next call starts on a new one
                    await DropAsync();
                    throw;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or System.Net.Sockets.SocketException)
                {
                    await DropAsync();
                    if (!kept || attempt > 0) throw new SignerUnreachableException($"{where} could not be reached: {ex.Message}", ex);
                }
            }
        }
        finally { _gate.Release(); }
    }

    private async Task DropAsync()
    {
        _lines = null;
        if (_stream is { } stream)
        {
            _stream = null;
            await stream.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await _gate.WaitAsync();
        try { await DropAsync(); }
        finally { _gate.Release(); }
        _gate.Dispose();
    }
}
